using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;

// DOTNET_STARTUP_HOOKS / DiagnosticsClient.ApplyStartupHook exigem StartupHook no namespace global.
//
// Este assembly minúsculo (~6 KB) roda no AssemblyLoadContext.Default e NÃO referencia
// BrasfootRevival, GodotSharp, 0Harmony nem GoFootLoader.Core.
// Ele localiza o IsolatedComponentLoadContext do Godot e carrega 0Harmony.dll + GoFootLoader.Core.dll
// EXCLUSIVAMENTE dentro do ALC do jogo — garantindo que exista apenas 1 cópia de GoFootLoader.Core
// no AppDomain (evitando conflitos no Harmony quando múltiplos mods/loader fazem patch no mesmo método).
internal static class StartupHook
{
    private const string GameAssemblyName = "BrasfootRevival";
    private const string CoreDllName = "GoFootLoader.Core.dll";

    // Únicos assemblies que o resolver do loader pode injetar no ALC do jogo a partir da pasta do loader.
    // Dependências do launcher (Microsoft.Diagnostics.*, Microsoft.Extensions.*) também ficam nessa pasta
    // e NÃO devem vazar para o jogo; dependências de mods são resolvidas pelo ModHost (pasta de cada mod).
    private static readonly HashSet<string> SharedLoaderAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "0Harmony",
        "GoFootLoader.Core"
    };

    private static readonly object LogSync = new();

    private static Mutex? _processGuardMutex;
    private static int _initCalled;
    private static int _bridged;
    private static string _loaderDir = string.Empty;
    private static string _corePath = string.Empty;
    private static string _logPath = string.Empty;

    public static void Initialize()
    {
        if (Interlocked.Exchange(ref _initCalled, 1) != 0)
        {
            LogInfo("StartupHook.Initialize() já executado nesta sessão; ignorando chamada repetida.");
            return;
        }

        try
        {
            string selfPath = typeof(StartupHook).Assembly.Location;
            _loaderDir = !string.IsNullOrEmpty(selfPath)
                ? Path.GetDirectoryName(selfPath) ?? AppContext.BaseDirectory
                : AppContext.BaseDirectory;

            if (!TryAcquireProcessGuard(_loaderDir, out string? existingDir))
            {
                AppendWithoutRotation(_loaderDir, "INFO",
                    $"GoFootLoader já está ativo neste processo (origem: {existingDir ?? "outra instância"}); ignorando injeção duplicada.");
                return;
            }

            string? coreOverride = Environment.GetEnvironmentVariable("GOFOOT_LOADER_CORE_PATH");
            _corePath = !string.IsNullOrWhiteSpace(coreOverride)
                ? Path.GetFullPath(coreOverride.Trim())
                : Path.Combine(_loaderDir, CoreDllName);

            InitLogFile(_loaderDir);

            LogInfo($"GoFootLoader.Bootstrap v{typeof(StartupHook).Assembly.GetName().Version} iniciado.");
            LogInfo($"LoaderDir={_loaderDir}");
            LogInfo($"ALC de entrada: {DescribeAlc(typeof(StartupHook).Assembly)}");

            if (!File.Exists(_corePath))
            {
                LogError($"GoFootLoader.Core.dll não encontrado em: {_corePath}");
                return;
            }

            Assembly? game = FindGameAssembly();
            if (game != null)
            {
                BridgeToGameAlc(game);
                return;
            }

            LogInfo($"{GameAssemblyName} ainda não carregado; aguardando evento AssemblyLoad.");
            AppDomain.CurrentDomain.AssemblyLoad += OnAssemblyLoad;
        }
        catch (Exception ex)
        {
            LogError("Falha crítica em StartupHook.Initialize", ex);
        }
    }

    /// <summary>
    /// Guard entre cópias do assembly (ex.: proxy winmm.dll + launcher --launch simultâneos).
    /// Executado antes de InitLogFile para não truncar nem rotacionar o loader.log ativo.
    /// </summary>
    internal static bool TryAcquireProcessGuard(string loaderDir, out string? existingLoaderDir)
    {
        existingLoaderDir = AppDomain.CurrentDomain.GetData("GoFootLoader.Active") as string;
        if (!string.IsNullOrEmpty(existingLoaderDir))
        {
            return false;
        }

        string mutexName = $@"Local\GoFootLoader-{Environment.ProcessId}";
        try
        {
            var mutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                existingLoaderDir = AppDomain.CurrentDomain.GetData("GoFootLoader.Active") as string;
                return false;
            }

            _processGuardMutex = mutex;
        }
        catch
        {
            // Fallback para AppDomain.SetData se o mutex nomeado não estiver disponível.
            if (AppDomain.CurrentDomain.GetData("GoFootLoader.Active") is string active && !string.IsNullOrEmpty(active))
            {
                existingLoaderDir = active;
                return false;
            }
        }

        AppDomain.CurrentDomain.SetData("GoFootLoader.Active", loaderDir);
        existingLoaderDir = null;
        return true;
    }

    private static void AppendWithoutRotation(string loaderDir, string level, string message)
    {
        try
        {
            string logPath = Path.Combine(loaderDir, "logs", "loader.log");
            if (!File.Exists(logPath))
            {
                return;
            }

            lock (LogSync)
            {
                using var fs = new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(fs, new UTF8Encoding(false));
                writer.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] [Bootstrap] {message}");
            }
        }
        catch
        {
        }
    }

    private static string DescribeAlc(Assembly asm)
    {
        AssemblyLoadContext? ctx = AssemblyLoadContext.GetLoadContext(asm);
        return ctx == null ? "(null)" : $"{ctx.Name ?? ctx.GetType().Name} [{ctx.GetType().FullName}]";
    }

    private static Assembly? FindGameAssembly()
    {
        Assembly? fallback = null;
        foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!string.Equals(assembly.GetName().Name, GameAssemblyName, StringComparison.Ordinal))
            {
                continue;
            }

            // Prefere a cópia carregada pelo Godot fora do ALC Default.
            if (AssemblyLoadContext.GetLoadContext(assembly) != AssemblyLoadContext.Default)
            {
                return assembly;
            }
            fallback ??= assembly;
        }
        return fallback;
    }

    private static void OnAssemblyLoad(object? sender, AssemblyLoadEventArgs args)
    {
        if (string.Equals(args.LoadedAssembly.GetName().Name, GameAssemblyName, StringComparison.Ordinal))
        {
            AppDomain.CurrentDomain.AssemblyLoad -= OnAssemblyLoad;
            BridgeToGameAlc(args.LoadedAssembly);
        }
    }

    private static Assembly? ResolveFromLoaderDir(AssemblyLoadContext context, AssemblyName assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName.Name))
        {
            return null;
        }

        if (!SharedLoaderAssemblies.Contains(assemblyName.Name))
        {
            return null;
        }

        Assembly? alreadyInContext = context.Assemblies.FirstOrDefault(
            a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
        if (alreadyInContext != null)
        {
            return alreadyInContext;
        }

        string candidate = Path.Combine(_loaderDir, assemblyName.Name + ".dll");
        if (!File.Exists(candidate))
        {
            return null;
        }

        try
        {
            return context.LoadFromAssemblyPath(candidate);
        }
        catch (Exception ex)
        {
            LogError($"Erro ao carregar dependência compartilhada {candidate}", ex);
            return null;
        }
    }

    private static void EnsureSharedHarmonyLoaded(AssemblyLoadContext gameCtx)
    {
        bool alreadyInGame = gameCtx.Assemblies.Any(
            a => string.Equals(a.GetName().Name, "0Harmony", StringComparison.OrdinalIgnoreCase));
        if (alreadyInGame)
        {
            return;
        }

        bool alreadyInDefault = AssemblyLoadContext.Default.Assemblies.Any(
            a => string.Equals(a.GetName().Name, "0Harmony", StringComparison.OrdinalIgnoreCase));
        if (alreadyInDefault)
        {
            LogInfo("0Harmony já presente no ALC Default; reutilizando instância existente.");
            return;
        }

        string harmonyPath = Path.Combine(_loaderDir, "0Harmony.dll");
        if (!File.Exists(harmonyPath))
        {
            LogError($"0Harmony.dll não encontrado em {_loaderDir}.");
            return;
        }

        try
        {
            Assembly harmonyAsm = gameCtx.LoadFromAssemblyPath(harmonyPath);
            LogInfo($"0Harmony compartilhado carregado no ALC do jogo: v{harmonyAsm.GetName().Version}");
        }
        catch (Exception ex)
        {
            LogError($"Falha ao pré-carregar 0Harmony.dll de {harmonyPath}", ex);
        }
    }

    private static void BridgeToGameAlc(Assembly gameAssembly)
    {
        if (Interlocked.Exchange(ref _bridged, 1) != 0)
        {
            return;
        }

        try
        {
            AssemblyLoadContext gameCtx = AssemblyLoadContext.GetLoadContext(gameAssembly)
                ?? AssemblyLoadContext.Default;
            LogInfo($"{GameAssemblyName} localizado em ALC: {DescribeAlc(gameAssembly)}");

            gameCtx.Resolving += ResolveFromLoaderDir;
            EnsureSharedHarmonyLoaded(gameCtx);

            Assembly coreAssembly = gameCtx.LoadFromAssemblyPath(_corePath);
            LogInfo($"GoFootLoader.Core carregado exclusivamente no ALC do jogo: {DescribeAlc(coreAssembly)}");

            Type? bootstrapType = coreAssembly.GetType("GoFootLoader.Runtime.CoreBootstrap", throwOnError: true);
            MethodInfo? entryMethod = bootstrapType!.GetMethod(
                "InitializeInGameAlc",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

            if (entryMethod == null)
            {
                LogError("Método CoreBootstrap.InitializeInGameAlc não encontrado.");
                return;
            }

            entryMethod.Invoke(null, new object[] { _loaderDir, _corePath, _logPath });
        }
        catch (Exception ex)
        {
            Exception inner = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            LogError("Falha ao inicializar GoFootLoader.Core no ALC do jogo", inner);
        }
    }

    private static void InitLogFile(string loaderDir)
    {
        try
        {
            string logsDir = Path.Combine(loaderDir, "logs");
            Directory.CreateDirectory(logsDir);
            _logPath = Path.Combine(logsDir, "loader.log");
            RotateLog(_logPath);
            lock (LogSync)
            {
                using var fs = new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(fs, new UTF8Encoding(false));
                writer.WriteLine($"=== GoFoot Mod Loader Session ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
            }
        }
        catch
        {
        }
    }

    /// <summary>
    /// Preserva o log da sessão anterior (ex.: crash) em loader.prev.log antes de iniciar um novo.
    /// </summary>
    private static void RotateLog(string logPath)
    {
        try
        {
            if (File.Exists(logPath) && new FileInfo(logPath).Length > 0)
            {
                string prev = Path.Combine(Path.GetDirectoryName(logPath)!, Path.GetFileNameWithoutExtension(logPath) + ".prev.log");
                File.Move(logPath, prev, overwrite: true);
            }
        }
        catch
        {
        }
    }

    private static void LogInfo(string message) => WriteLog("INFO", message);

    private static void LogError(string message, Exception? ex = null)
    {
        if (ex == null)
        {
            WriteLog("ERROR", message);
            return;
        }

        var sb = new StringBuilder();
        sb.Append(message);
        Exception? cur = ex;
        while (cur != null)
        {
            sb.Append($" | {cur.GetType().FullName}: {cur.Message}{Environment.NewLine}{cur.StackTrace}");
            cur = cur.InnerException;
            if (cur != null)
            {
                sb.Append($"{Environment.NewLine}---> InnerException:");
            }
        }
        WriteLog("ERROR", sb.ToString());
    }

    private static void WriteLog(string level, string message)
    {
        if (string.IsNullOrEmpty(_logPath))
        {
            return;
        }

        try
        {
            lock (LogSync)
            {
                using var fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                using var writer = new StreamWriter(fs, new UTF8Encoding(false));
                writer.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] [Bootstrap] {message}");
            }
        }
        catch
        {
        }
    }
}
