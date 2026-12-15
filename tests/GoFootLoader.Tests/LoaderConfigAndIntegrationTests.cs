using System.Reflection;
using System.Runtime.Loader;
using GoFootLoader.Api;
using GoFootLoader.Runtime;
using Xunit;

namespace GoFootLoader.Tests;

public sealed class LoaderConfigAndIntegrationTests : IDisposable
{
    private readonly string _tempDir;

    public LoaderConfigAndIntegrationTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GoFootLoaderCfg_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void LoaderConfig_CreatesDefaultAndResolvesModsDir()
    {
        LoaderConfig cfg = LoaderConfig.LoadOrCreate(_tempDir);

        Assert.True(File.Exists(Path.Combine(_tempDir, "loader.json")));
        Assert.True(cfg.Enabled);
        Assert.Equal(LogLevel.Info, cfg.ParsedLogLevel);
        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "mods")), cfg.ResolveModsDirectory(_tempDir));
    }

    [Theory]
    [InlineData("0.3.2.0", "0.3.0", true)]
    [InlineData("v0.3.2", "0.3.2.0", true)]
    [InlineData("0.3.2.0", "0.4.0", false)]
    [InlineData("1.0.0-rc1", "1.0.0", true)]
    public void VersionComparer_ComparesNormalizedVersions(string actual, string required, bool expected)
    {
        bool ok = VersionComparer.IsAtLeast(actual, required, out _, out _);
        Assert.Equal(expected, ok);
    }

    [RequiresDistFact]
    public void BootstrapAssembly_HasZeroReferencesToGameGodotHarmonyOrCore()
    {
        string bootstrapDll = Path.Combine(TestEnvironment.DistDir, "GoFootLoader.Bootstrap.dll");
        Assert.True(File.Exists(bootstrapDll), $"Esperado: {bootstrapDll}");

        AssemblyName[] refs = Assembly.LoadFrom(bootstrapDll).GetReferencedAssemblies();
        string[] forbidden = { "BrasfootRevival", "GodotSharp", "0Harmony", "GoFootLoader.Core" };
        foreach (string name in forbidden)
        {
            Assert.DoesNotContain(refs, r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    [RequiresGameFact]
    public void RealDistMods_DiscoverAndBindIGoFootModInsideIsolatedAlc()
    {
        string distDir = TestEnvironment.DistDir;
        string modsDir = Path.Combine(distDir, "mods");
        string coreDll = Path.Combine(distDir, "GoFootLoader.Core.dll");
        string harmonyDll = Path.Combine(distDir, "0Harmony.dll");
        string bootstrapDll = Path.Combine(distDir, "GoFootLoader.Bootstrap.dll");
        string gameDataDir = TestEnvironment.GameDataDir;

        Assert.True(File.Exists(bootstrapDll), $"Esperado: {bootstrapDll}");
        Assert.True(File.Exists(coreDll), $"Esperado: {coreDll}");
        Assert.True(File.Exists(harmonyDll), $"Esperado: {harmonyDll}");

        DiscoveryResult discovery = ModDiscovery.Discover(modsDir, new Version(1, 0, 2), "0.6.4");
        Assert.Contains(discovery.LoadOrder, m => m.Manifest.Id == "com.gofoot.numeracao-camisa");
        Assert.Contains(discovery.LoadOrder, m => m.Manifest.Id == "com.gofoot.mod-menu");

        // Simula o IsolatedComponentLoadContext do Godot e verifica que os mods compilados em dist/mods
        // vinculam IGoFootMod à cópia de GoFootLoader.Core carregada dentro do ALC isolado.
        var isolated = new FakeIsolatedGameAlc(gameDataDir, distDir);
        try
        {
            Assembly coreInGame = isolated.LoadFromAssemblyPath(coreDll);
            Type ifaceInGame = coreInGame.GetType("GoFootLoader.Api.IGoFootMod", throwOnError: true)!;

            foreach (ModLoadInfo mod in discovery.LoadOrder)
            {
                string dllPath = Path.Combine(mod.Manifest.ModDirectory, mod.Manifest.EntryAssembly);
                Assembly modAsm = isolated.LoadFromAssemblyPath(dllPath);
                Type[] impls = modAsm.GetTypes()
                    .Where(t => !t.IsAbstract && !t.IsInterface && ifaceInGame.IsAssignableFrom(t))
                    .ToArray();

                Assert.NotEmpty(impls);
                foreach (Type impl in impls)
                {
                    Type boundIface = impl.GetInterfaces().Single(i => i.FullName == "GoFootLoader.Api.IGoFootMod");
                    Assert.Same(ifaceInGame, boundIface);
                    Assert.Same(isolated, AssemblyLoadContext.GetLoadContext(boundIface.Assembly));
                }
            }
        }
        finally
        {
            isolated.Unload();
        }
    }

    [RequiresGameFact]
    public void LoaderPatchesAndGameContracts_ResolveAgainstInstalledGame()
    {
        string distDir = TestEnvironment.DistDir;
        string coreDll = Path.Combine(distDir, "GoFootLoader.Core.dll");
        string gameDataDir = TestEnvironment.GameDataDir;

        var isolated = new FakeIsolatedGameAlc(gameDataDir, distDir);
        try
        {
            Assembly gameAsm = isolated.LoadFromAssemblyPath(Path.Combine(gameDataDir, "BrasfootRevival.dll"));
            Assembly coreInGame = isolated.LoadFromAssemblyPath(coreDll);

            // 1. Todos os HarmonyPatch internos do loader resolvem métodos existentes em BrasfootRevival.dll.
            Type loaderPatches = coreInGame.GetType("GoFootLoader.Runtime.LoaderPatches", throwOnError: true)!;
            FieldInfo patchClassesField = loaderPatches.GetField("PatchClasses", BindingFlags.NonPublic | BindingFlags.Static)!;
            Type[] patchClasses = Assert.IsType<Type[]>(patchClassesField.GetValue(null));
            Assert.NotEmpty(patchClasses);

            const BindingFlags AnyMember = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
            foreach (Type patchClass in patchClasses)
            {
                object? harmonyAttr = patchClass.GetCustomAttributes(inherit: false)
                    .FirstOrDefault(a => a.GetType().FullName == "HarmonyLib.HarmonyPatch");
                Assert.NotNull(harmonyAttr);

                object? info = harmonyAttr!.GetType().GetField("info")?.GetValue(harmonyAttr);
                Assert.NotNull(info);

                Type? declaringType = info!.GetType().GetField("declaringType")?.GetValue(info) as Type;
                string? methodName = info.GetType().GetField("methodName")?.GetValue(info) as string;
                Assert.NotNull(declaringType);
                Assert.False(string.IsNullOrWhiteSpace(methodName));

                MethodInfo[] matchingMethods = declaringType!
                    .GetMethods(AnyMember)
                    .Where(m => m.Name == methodName)
                    .ToArray();
                Assert.NotEmpty(matchingMethods);
            }

            // 2. Contratos usados por OnlineGuard, ModContextImpl e ModsManagerModal.
            Type gameManager = gameAsm.GetType("GameManager", throwOnError: true)!;
            Assert.NotNull(gameManager.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static));
            Assert.NotNull(gameManager.GetProperty("CurrentSaveData", BindingFlags.Public | BindingFlags.Instance));

            Type saveManager = gameAsm.GetType("SaveManager", throwOnError: true)!;
            FieldInfo? currentSavePath = saveManager.GetField("_currentSavePath", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert.NotNull(currentSavePath);
            Assert.Equal(typeof(string), currentSavePath!.FieldType);
            Assert.NotNull(saveManager.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static));
            Assert.NotNull(saveManager.GetProperty("SaveData", BindingFlags.Public | BindingFlags.Instance));

            Type onlineService = gameAsm.GetType("OnlineService", throwOnError: true)!;
            Assert.NotNull(onlineService.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static));
            Assert.NotNull(onlineService.GetProperty("IsActive", BindingFlags.Public | BindingFlags.Instance));
            Assert.NotNull(onlineService.GetProperty("Lobby", BindingFlags.Public | BindingFlags.Instance));
            Assert.NotNull(onlineService.GetProperty("Replica", BindingFlags.Public | BindingFlags.Instance));

            Type gameSession = gameAsm.GetType("GameSession", throwOnError: true)!;
            Assert.NotNull(gameSession.GetProperty("IsOnline", BindingFlags.Public | BindingFlags.Static));

            Type multiplayerSaves = gameAsm.GetType("MultiplayerSaves", throwOnError: true)!;
            Assert.NotNull(multiplayerSaves.GetMethod("Contains", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string) }));

            Type matchCtrl = gameAsm.GetType("MatchSimulationController", throwOnError: true)!;
            Assert.NotNull(matchCtrl.GetProperty("IsRemote", BindingFlags.Public | BindingFlags.Instance));
            Assert.NotNull(matchCtrl.GetEvent("PostMatchCompleted", BindingFlags.Public | BindingFlags.Instance));

            Type toastManager = gameAsm.GetType("ToastManager", throwOnError: true)!;
            Assert.NotNull(toastManager.GetProperty("Instance", BindingFlags.Public | BindingFlags.Static));
            foreach (string toastMethod in new[] { "ShowSuccess", "ShowWarning", "ShowDanger", "ShowNeutral" })
            {
                Assert.NotNull(toastManager.GetMethod(toastMethod, BindingFlags.Public | BindingFlags.Static));
            }

            Type uiTheme = gameAsm.GetType("UiTheme", throwOnError: true)!;
            foreach (string colorProp in new[] { "Background", "Surface", "SurfaceAlt", "Border", "Text", "Muted", "Positive", "Negative", "Warning", "Info" })
            {
                Assert.NotNull(uiTheme.GetProperty(colorProp, BindingFlags.Public | BindingFlags.Static));
            }
        }
        finally
        {
            isolated.Unload();
        }
    }

    private sealed class FakeIsolatedGameAlc : AssemblyLoadContext
    {
        private readonly string _gameDataDir;
        private readonly string _distDir;

        public FakeIsolatedGameAlc(string gameDataDir, string distDir)
            : base("FakeGodotIsolatedAlc", isCollectible: true)
        {
            _gameDataDir = gameDataDir;
            _distDir = distDir;
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            if (string.IsNullOrEmpty(assemblyName.Name))
            {
                return null;
            }

            if (assemblyName.Name is "BrasfootRevival" or "GodotSharp")
            {
                string gameCandidate = Path.Combine(_gameDataDir, assemblyName.Name + ".dll");
                if (File.Exists(gameCandidate))
                {
                    return LoadFromAssemblyPath(gameCandidate);
                }
            }

            string loaderCandidate = Path.Combine(_distDir, assemblyName.Name + ".dll");
            if (File.Exists(loaderCandidate))
            {
                return LoadFromAssemblyPath(loaderCandidate);
            }

            return null;
        }
    }
}
