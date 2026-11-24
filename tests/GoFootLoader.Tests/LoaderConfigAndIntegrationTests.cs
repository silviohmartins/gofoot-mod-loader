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

        DiscoveryResult discovery = ModDiscovery.Discover(modsDir, new Version(1, 0, 0), "0.4.0");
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
