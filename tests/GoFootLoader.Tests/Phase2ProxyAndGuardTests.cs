extern alias launcher;

using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using GoFootLoader.Runtime;
using Xunit;
using LauncherProgram = launcher::GoFootLoader.Launcher.Program;

namespace GoFootLoader.Tests;

public sealed class Phase2ProxyAndGuardTests : IDisposable
{
    private readonly string _tempDir;

    public Phase2ProxyAndGuardTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GoFootLoaderP2_" + Guid.NewGuid().ToString("N"));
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

    [Theory]
    [InlineData("enabled=1", true, "GoFootLoader")]
    [InlineData("enabled=true", true, "GoFootLoader")]
    [InlineData("enabled=0", false, "GoFootLoader")]
    [InlineData("enabled=false", false, "GoFootLoader")]
    [InlineData("enabled=off", false, "GoFootLoader")]
    [InlineData("enabled=no", false, "GoFootLoader")]
    [InlineData("[GoFootLoader]\n; comentario\n# outro\nenabled = \"0\"\ndir=CustomDir", false, "CustomDir")]
    [InlineData("[GoFootLoader]\nenabled = 0\nenabled = 1\ndir = \"Meu Loader\"", true, "Meu Loader")]
    [InlineData("dir=GoFootLoader", true, "GoFootLoader")]
    public void Launcher_ReadProxyIni_ParsesEnabledAndDir(string content, bool expectedEnabled, string expectedDir)
    {
        string iniPath = Path.Combine(_tempDir, "gofoot_loader.ini");
        File.WriteAllText(iniPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        (bool enabled, string dir) = LauncherProgram.ReadProxyIni(iniPath);
        Assert.Equal(expectedEnabled, enabled);
        Assert.Equal(expectedDir, dir);
    }

    [Fact]
    public void Launcher_IgnoresNonLoaderWinmmDll()
    {
        string gameDir = Path.Combine(_tempDir, "Gofoot");
        Directory.CreateDirectory(gameDir);
        string exePath = Path.Combine(gameDir, "Gofoot.exe");
        File.WriteAllBytes(exePath, Array.Empty<byte>());
        // Arquivo winmm.dll que não tem metadados do GoFoot Mod Loader.
        File.WriteAllBytes(Path.Combine(gameDir, "winmm.dll"), new byte[] { 0x4D, 0x5A, 0x90, 0x00 });

        Assert.False(LauncherProgram.IsLoaderProxyActiveInGameDir(exePath, out string? detected, out string? warning));
        Assert.Null(detected);
        Assert.Null(warning);
    }

    [Fact]
    public void Launcher_DetectsRealProxyDllRespectsIniAndRequiresBootstrap()
    {
        string builtProxy = Path.Combine(TestEnvironment.RepoRoot, "src", "GoFootLoader.Proxy", "build", "Release", "winmm.dll");
        if (!File.Exists(builtProxy))
        {
            return;
        }

        string gameDir = Path.Combine(_tempDir, "Gofoot");
        Directory.CreateDirectory(gameDir);
        string exePath = Path.Combine(gameDir, "Gofoot.exe");
        File.WriteAllBytes(exePath, Array.Empty<byte>());
        string installedProxy = Path.Combine(gameDir, "winmm.dll");
        File.Copy(builtProxy, installedProxy);

        string iniPath = Path.Combine(gameDir, "gofoot_loader.ini");
        File.WriteAllText(iniPath, "[GoFootLoader]\nenabled=1\ndir=GoFootLoader\n");

        // 1. Proxy + .ini habilitado + pasta GoFootLoader ausente -> inativo com aviso.
        Assert.False(LauncherProgram.IsLoaderProxyActiveInGameDir(exePath, out string? missingDetected, out string? missingWarning));
        Assert.Null(missingDetected);
        Assert.NotNull(missingWarning);
        Assert.Contains("GoFootLoader.Bootstrap.dll", missingWarning);

        // 2. Proxy + .ini habilitado + Bootstrap presente -> ativo.
        string defaultLoaderDir = Path.Combine(gameDir, "GoFootLoader");
        Directory.CreateDirectory(defaultLoaderDir);
        File.WriteAllBytes(Path.Combine(defaultLoaderDir, "GoFootLoader.Bootstrap.dll"), Array.Empty<byte>());

        Assert.True(LauncherProgram.IsLoaderProxyActiveInGameDir(exePath, out string? detected, out string? activeWarning));
        Assert.Equal(installedProxy, detected);
        Assert.Null(activeWarning);

        // 3. Com enabled=0 (mesmo com Bootstrap presente) -> inativo sem aviso.
        File.WriteAllText(iniPath, "[GoFootLoader]\nenabled=0\ndir=GoFootLoader\n");
        Assert.False(LauncherProgram.IsLoaderProxyActiveInGameDir(exePath, out string? disabledDetected, out string? disabledWarning));
        Assert.Null(disabledDetected);
        Assert.Null(disabledWarning);

        // 4. dir customizado (relativo) apontando para outra pasta com Bootstrap -> ativo.
        string customRelDir = Path.Combine(gameDir, "CustomLoader");
        Directory.CreateDirectory(customRelDir);
        File.WriteAllBytes(Path.Combine(customRelDir, "GoFootLoader.Bootstrap.dll"), Array.Empty<byte>());
        File.WriteAllText(iniPath, "[GoFootLoader]\nenabled=1\ndir=CustomLoader\n");
        Assert.True(LauncherProgram.IsLoaderProxyActiveInGameDir(exePath, out string? customRelDetected, out string? customRelWarning));
        Assert.Equal(installedProxy, customRelDetected);
        Assert.Null(customRelWarning);

        // 5. dir customizado (absoluto) apontando para pasta externa com Bootstrap -> ativo.
        string customAbsDir = Path.Combine(_tempDir, "ExternalLoader");
        Directory.CreateDirectory(customAbsDir);
        File.WriteAllBytes(Path.Combine(customAbsDir, "GoFootLoader.Bootstrap.dll"), Array.Empty<byte>());
        File.WriteAllText(iniPath, $"[GoFootLoader]\nenabled=1\ndir=\"{customAbsDir}\"\n");
        Assert.True(LauncherProgram.IsLoaderProxyActiveInGameDir(exePath, out string? customAbsDetected, out string? customAbsWarning));
        Assert.Equal(installedProxy, customAbsDetected);
        Assert.Null(customAbsWarning);
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("proxy", "proxy")]
    [InlineData("PROXY", "proxy")]
    [InlineData("launcher", "launcher")]
    [InlineData("Launcher", "launcher")]
    [InlineData("custom", "custom")]
    public void CoreBootstrap_ResolveEntryMode_NormalizesValues(string? raw, string expected)
    {
        Assert.Equal(expected, CoreBootstrap.ResolveEntryMode(raw));
    }

    [RequiresDistFact]
    public void Bootstrap_ProcessGuard_PreventsSecondCopyFromRunningOrClobberingLog()
    {
        string distBootstrap = Path.Combine(TestEnvironment.DistDir, "GoFootLoader.Bootstrap.dll");
        string loaderDir1 = Path.Combine(_tempDir, "copy1");
        string loaderDir2 = Path.Combine(_tempDir, "copy2");
        Directory.CreateDirectory(Path.Combine(loaderDir1, "logs"));
        Directory.CreateDirectory(Path.Combine(loaderDir2, "logs"));

        string boot1 = Path.Combine(loaderDir1, "GoFootLoader.Bootstrap.dll");
        string boot2 = Path.Combine(loaderDir2, "GoFootLoader.Bootstrap.dll");
        File.Copy(distBootstrap, boot1);
        File.Copy(distBootstrap, boot2);

        string existingLog = Path.Combine(loaderDir2, "logs", "loader.log");
        File.WriteAllText(existingLog, "SENTINEL_FIRST_SESSION\n");

        var alc1 = new AssemblyLoadContext("BootGuardTest1", isCollectible: true);
        var alc2 = new AssemblyLoadContext("BootGuardTest2", isCollectible: true);
        Mutex? acquiredMutex = null;
        try
        {
            Assembly asm1 = alc1.LoadFromAssemblyPath(boot1);
            Assembly asm2 = alc2.LoadFromAssemblyPath(boot2);

            Type hook1 = asm1.GetType("StartupHook", throwOnError: true)!;
            Type hook2 = asm2.GetType("StartupHook", throwOnError: true)!;

            MethodInfo tryGuard1 = hook1.GetMethod("TryAcquireProcessGuard", BindingFlags.NonPublic | BindingFlags.Static)!;
            MethodInfo init2 = hook2.GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static)!;

            object?[] args1 = { loaderDir1, null };
            bool firstAcquired = (bool)tryGuard1.Invoke(null, args1)!;
            Assert.True(firstAcquired);

            FieldInfo mutexField = hook1.GetField("_processGuardMutex", BindingFlags.NonPublic | BindingFlags.Static)!;
            acquiredMutex = mutexField.GetValue(null) as Mutex;

            // Segunda cópia do Bootstrap em outro ALC tenta inicializar: deve ser bloqueada
            // sem rotacionar/truncar loader.log existente.
            init2.Invoke(null, null);

            string logAfter = File.ReadAllText(existingLog);
            Assert.Contains("SENTINEL_FIRST_SESSION", logAfter);
            Assert.Contains("ignorando injeção duplicada", logAfter);
            Assert.False(File.Exists(Path.Combine(loaderDir2, "logs", "loader.prev.log")));
        }
        finally
        {
            AppDomain.CurrentDomain.SetData("GoFootLoader.Active", null);
            try
            {
                acquiredMutex?.ReleaseMutex();
            }
            catch
            {
            }
            acquiredMutex?.Dispose();
            alc1.Unload();
            alc2.Unload();
        }
    }

    [Fact]
    public void NativeProxy_ForwardsRealWinmmFunctionsWhenDisabledInIni()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        string builtProxy = Path.Combine(TestEnvironment.RepoRoot, "src", "GoFootLoader.Proxy", "build", "Release", "winmm.dll");
        if (!File.Exists(builtProxy))
        {
            return;
        }

        string isolatedDir = Path.Combine(_tempDir, "proxy_fwd");
        Directory.CreateDirectory(isolatedDir);
        string proxyCopy = Path.Combine(isolatedDir, "winmm.dll");
        File.Copy(builtProxy, proxyCopy);
        File.WriteAllText(Path.Combine(isolatedDir, "gofoot_loader.ini"), "[GoFootLoader]\nenabled=0\ndir=GoFootLoader\n");

        nint handle = NativeLibrary.Load(proxyCopy);
        try
        {
            Assert.True(NativeLibrary.TryGetExport(handle, "timeGetTime", out nint timeGetTimePtr));
            Assert.True(NativeLibrary.TryGetExport(handle, "timeBeginPeriod", out nint timeBeginPtr));
            Assert.True(NativeLibrary.TryGetExport(handle, "timeEndPeriod", out nint timeEndPtr));
            Assert.True(NativeLibrary.TryGetExport(handle, "midiInGetNumDevs", out nint midiPtr));
            Assert.NotEqual(nint.Zero, timeGetTimePtr);
            Assert.NotEqual(nint.Zero, timeBeginPtr);
            Assert.NotEqual(nint.Zero, timeEndPtr);
            Assert.NotEqual(nint.Zero, midiPtr);

            var timeGetTime = Marshal.GetDelegateForFunctionPointer<TimeGetTimeDelegate>(timeGetTimePtr);
            uint ticks = timeGetTime();
            Assert.True(ticks > 0);
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate uint TimeGetTimeDelegate();
}
