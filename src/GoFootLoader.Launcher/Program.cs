using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using GoFootLoader.Api;
using GoFootLoader.Runtime;
using Microsoft.Diagnostics.NETCore.Client;

namespace GoFootLoader.Launcher;

internal static class Program
{
    private const int VkShift = 0x10;
    private const int AttachParentProcess = -1;
    private const string GameProcessName = "Gofoot";
    private const string GameExeName = "Gofoot.exe";

    private static string _logPath = string.Empty;
    private static bool _headless;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public static int Main(string[] args)
    {
        // O launcher é WinExe (sem janela de console piscando no modo Steam). Fora do modo --launch,
        // reaproveita o console de quem chamou (cmd/PowerShell) para --list, --help etc.
        _headless = args.Any(a => string.Equals(a, "--launch", StringComparison.OrdinalIgnoreCase));
        if (!_headless)
        {
            TryAttachParentConsole();
        }

        string loaderDir = AppContext.BaseDirectory;
        string logsDir = Path.Combine(loaderDir, "logs");
        Directory.CreateDirectory(logsDir);
        _logPath = Path.Combine(logsDir, "launcher.log");

        string? settingsWarning = null;
        LoaderConfig settings = LoaderConfig.LoadOrCreate(loaderDir, w => settingsWarning = w);
        if (settingsWarning != null && !_headless)
        {
            Console.Error.WriteLine($"[AVISO] {settingsWarning}");
        }

        ParsedArgs parsed = ParseArguments(args, loaderDir, settings);
        if (parsed.ShowHelp)
        {
            PrintUsage(settings.SteamAppId);
            return 0;
        }

        if (parsed.ListMods)
        {
            return RunListMods(parsed.ModsDir);
        }

        if (!string.IsNullOrEmpty(parsed.EnableModId))
        {
            return RunToggleMod(parsed.ModsDir, parsed.EnableModId, enabled: true);
        }

        if (!string.IsNullOrEmpty(parsed.DisableModId))
        {
            return RunToggleMod(parsed.ModsDir, parsed.DisableModId, enabled: false);
        }

        ResetLog();

        Log($"GoFootLoader Launcher iniciado. LoaderDir={loaderDir}");
        Log($"Args: {string.Join(" | ", args)}");
        if (settingsWarning != null)
        {
            LogError(settingsWarning);
        }

        string safeReason = EvaluateSafeMode(parsed, settings);
        bool safeMode = !string.IsNullOrEmpty(safeReason);
        bool skipInjection = safeMode;
        if (safeMode)
        {
            Log($"Modo Seguro ativo ({safeReason}) — iniciando o jogo sem injetar mods.");
        }

        bool proxyActive = false;
        Process? launchedProcess = null;
        bool launchedFresh = false;

        if (parsed.LaunchWrapper)
        {
            if (string.IsNullOrWhiteSpace(parsed.LaunchExe) || !File.Exists(parsed.LaunchExe))
            {
                LogError($"Executável informado em --launch não encontrado: '{parsed.LaunchExe}'");
                return 3;
            }

            if (!skipInjection)
            {
                if (IsLoaderProxyActiveInGameDir(parsed.LaunchExe, out string? proxyPath, out string? proxyWarning))
                {
                    proxyActive = true;
                    skipInjection = true;
                    Log($"Proxy nativo winmm.dll do GoFoot Mod Loader detectado em '{proxyPath}'; pulando injeção pelo launcher para evitar duplicidade.");
                }
                else if (proxyWarning != null)
                {
                    Log(proxyWarning);
                }
            }

            if (!skipInjection && !ValidateLoaderDlls(parsed))
            {
                skipInjection = true;
            }

            launchedFresh = true;
            Log($"Iniciando jogo (Steam wrapper): {parsed.LaunchExe}");
            launchedProcess = StartGame(parsed.LaunchExe, parsed, safeMode, proxyActive, parsed.LaunchArgs);
            if (launchedProcess == null)
            {
                LogError("Process.Start retornou null ao iniciar o jogo.");
                return 3;
            }
            Log($"Jogo iniciado com PID {launchedProcess.Id}.");
        }
        else
        {
            Process? existing = FindGameProcess();
            if (existing == null)
            {
                if (parsed.AttachOnly)
                {
                    LogError("Gofoot.exe não está em execução (--attach-only).");
                    return 2;
                }

                string? targetGameExe = null;
                if (!parsed.UseSteam)
                {
                    if (!File.Exists(parsed.GameExePath))
                    {
                        string? detected = SteamLocator.FindGameExecutable(settings.SteamAppId, GameExeName);
                        if (detected == null)
                        {
                            LogError($"Executável do jogo não encontrado: {parsed.GameExePath} (e não localizado nas bibliotecas da Steam).");
                            return 3;
                        }

                        Log($"gameExePath configurado não existe; usando instalação detectada na Steam: {detected}");
                        parsed.GameExePath = detected;
                    }
                    targetGameExe = parsed.GameExePath;
                }
                else
                {
                    targetGameExe = File.Exists(parsed.GameExePath)
                        ? parsed.GameExePath
                        : SteamLocator.FindGameExecutable(settings.SteamAppId, GameExeName);
                }

                if (!skipInjection)
                {
                    if (IsLoaderProxyActiveInGameDir(targetGameExe, out string? proxyPath, out string? proxyWarning))
                    {
                        proxyActive = true;
                        skipInjection = true;
                        Log($"Proxy nativo winmm.dll do GoFoot Mod Loader detectado em '{proxyPath}'; pulando injeção pelo launcher para evitar duplicidade.");
                    }
                    else if (proxyWarning != null)
                    {
                        Log(proxyWarning);
                    }
                }

                if (!skipInjection && !ValidateLoaderDlls(parsed))
                {
                    return 1;
                }

                launchedFresh = true;
                if (parsed.UseSteam)
                {
                    string steamUrl = $"steam://rungameid/{settings.SteamAppId}";
                    Log($"Iniciando GoFoot via Steam ({steamUrl})...");
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = steamUrl,
                        UseShellExecute = true
                    });
                }
                else
                {
                    Log($"Iniciando Gofoot.exe: {parsed.GameExePath}");
                    launchedProcess = StartGame(parsed.GameExePath, parsed, safeMode, proxyActive, Array.Empty<string>());
                }
            }
            else
            {
                string? existingExe = TryGetProcessExePath(existing) ?? parsed.GameExePath;
                string? proxyWarning = null;
                if (!skipInjection && IsLoaderProxyActiveInGameDir(existingExe, out string? proxyPath, out proxyWarning))
                {
                    proxyActive = true;
                    skipInjection = true;
                    Log($"Gofoot.exe já está aberto (PID {existing.Id}) e proxy nativo winmm.dll foi detectado em '{proxyPath}'; pulando hot-attach para evitar duplicidade.");
                }
                else
                {
                    if (proxyWarning != null)
                    {
                        Log(proxyWarning);
                    }
                    if (!skipInjection && !ValidateLoaderDlls(parsed))
                    {
                        return 1;
                    }
                    Log($"Gofoot.exe já está aberto (PID {existing.Id}). Fazendo hot-attach...");
                }
            }
        }

        if (skipInjection)
        {
            if (parsed.LaunchWrapper && launchedProcess != null)
            {
                return WaitForGameExit(launchedProcess, launchedProcess.Id);
            }
            return 0;
        }

        int? pid = WaitForDiagnosticEndpoint(launchedProcess, timeoutMs: 30000);
        if (pid == null)
        {
            LogError("Tempo esgotado aguardando o pipe de diagnóstico .NET do Gofoot.exe.");
            return WaitIfWrapper(parsed.LaunchWrapper, launchedProcess, fallbackExitCode: 4);
        }

        if (launchedFresh)
        {
            // Aguarda BrasfootRevival.dll e o runtime do Godot estabilizarem após o pipe subir.
            Thread.Sleep(1000);
        }

        bool injected = InjectBootstrap(pid.Value, parsed.BootstrapDllPath);
        Log(injected
            ? $"GoFootLoader.Bootstrap.dll injetado com sucesso no PID {pid.Value}."
            : $"Falha ao injetar GoFootLoader.Bootstrap.dll no PID {pid.Value}.");

        if (parsed.LaunchWrapper)
        {
            // Mantém o wrapper ativo até o jogo fechar para a Steam rastrear "Em execução",
            // tempo de jogo, overlay e nuvem normalmente.
            return WaitForGameExit(launchedProcess, pid.Value);
        }

        return injected ? 0 : 5;
    }

    private static void TryAttachParentConsole()
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                AttachConsole(AttachParentProcess);
            }
        }
        catch
        {
        }
    }

    private static bool ValidateLoaderDlls(ParsedArgs parsed)
    {
        if (!File.Exists(parsed.BootstrapDllPath))
        {
            LogError($"GoFootLoader.Bootstrap.dll não encontrado em: {parsed.BootstrapDllPath}");
            return false;
        }

        if (!File.Exists(parsed.CoreDllPath))
        {
            LogError($"GoFootLoader.Core.dll não encontrado em: {parsed.CoreDllPath}");
            return false;
        }

        return true;
    }

    private static string? TryGetProcessExePath(Process proc)
    {
        try
        {
            return proc.MainModule?.FileName;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Detecta se o proxy nativo winmm.dll do GoFoot Mod Loader está instalado, habilitado
    /// e com GoFootLoader.Bootstrap.dll presente na pasta configurada.
    /// </summary>
    internal static bool IsLoaderProxyActiveInGameDir(string? gameExeOrDir, out string? proxyPath, out string? warning)
    {
        proxyPath = null;
        warning = null;
        if (string.IsNullOrWhiteSpace(gameExeOrDir))
        {
            return false;
        }

        string? gameDir = Directory.Exists(gameExeOrDir)
            ? gameExeOrDir
            : Path.GetDirectoryName(gameExeOrDir);
        if (string.IsNullOrWhiteSpace(gameDir) || !Directory.Exists(gameDir))
        {
            return false;
        }

        string candidate = Path.Combine(gameDir, "winmm.dll");
        if (!File.Exists(candidate))
        {
            return false;
        }

        if (!IsGoFootLoaderProxyBinary(candidate))
        {
            return false;
        }

        string iniPath = Path.Combine(gameDir, "gofoot_loader.ini");
        (bool enabled, string dir) = File.Exists(iniPath)
            ? ReadProxyIni(iniPath)
            : (true, "GoFootLoader");

        if (!enabled)
        {
            return false;
        }

        string loaderDir = ResolvePath(gameDir, string.IsNullOrWhiteSpace(dir) ? "GoFootLoader" : dir);
        string bootstrapPath = Path.Combine(loaderDir, "GoFootLoader.Bootstrap.dll");
        if (!File.Exists(bootstrapPath))
        {
            warning = $"Proxy winmm.dll encontrado, mas {bootstrapPath} não existe; o launcher fará a injeção.";
            return false;
        }

        proxyPath = candidate;
        return true;
    }

    internal static bool IsGoFootLoaderProxyBinary(string dllPath)
    {
        try
        {
            FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(dllPath);
            if (string.Equals(fvi.InternalName?.Trim(), "GoFootLoader.Proxy", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(fvi.ProductName)
                && fvi.ProductName.Contains("GoFoot Mod Loader", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    internal static (bool Enabled, string Dir) ReadProxyIni(string iniPath)
    {
        bool enabled = true;
        string dir = "GoFootLoader";
        try
        {
            foreach (string rawLine in File.ReadLines(iniPath))
            {
                string line = rawLine.Trim().TrimStart('\uFEFF');
                if (line.Length == 0 || line[0] is ';' or '#' or '[')
                {
                    continue;
                }

                int eq = line.IndexOf('=');
                if (eq <= 0)
                {
                    continue;
                }

                string key = line[..eq].Trim();
                string val = line[(eq + 1)..].Trim();
                if (val.Length >= 2 && val[0] == '"' && val[^1] == '"')
                {
                    val = val[1..^1];
                }

                if (string.Equals(key, "enabled", StringComparison.OrdinalIgnoreCase))
                {
                    if (val.Equals("0", StringComparison.OrdinalIgnoreCase)
                        || val.Equals("false", StringComparison.OrdinalIgnoreCase)
                        || val.Equals("no", StringComparison.OrdinalIgnoreCase)
                        || val.Equals("off", StringComparison.OrdinalIgnoreCase))
                    {
                        enabled = false;
                    }
                    else if (val.Equals("1", StringComparison.OrdinalIgnoreCase)
                        || val.Equals("true", StringComparison.OrdinalIgnoreCase)
                        || val.Equals("yes", StringComparison.OrdinalIgnoreCase)
                        || val.Equals("on", StringComparison.OrdinalIgnoreCase))
                    {
                        enabled = true;
                    }
                }
                else if (string.Equals(key, "dir", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(val))
                {
                    dir = val;
                }
            }
        }
        catch
        {
        }
        return (enabled, dir);
    }

    private static Process? StartGame(string exePath, ParsedArgs parsed, bool safeMode, bool proxyActive, IEnumerable<string> extraArgs)
    {
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false
        };

        if (!string.IsNullOrWhiteSpace(parsed.ModsDirOverride))
        {
            psi.Environment["GOFOOT_LOADER_MODS_DIR"] = parsed.ModsDirOverride;
        }

        if (!string.IsNullOrWhiteSpace(parsed.CoreDllOverride))
        {
            psi.Environment["GOFOOT_LOADER_CORE_PATH"] = parsed.CoreDllOverride;
        }

        if (safeMode)
        {
            psi.Environment["GOFOOT_LOADER_SAFE_MODE"] = "1";
        }
        else if (!proxyActive)
        {
            psi.Environment["GOFOOT_LOADER_ENTRY"] = "launcher";
        }

        foreach (string extraArg in extraArgs)
        {
            psi.ArgumentList.Add(extraArg);
        }

        return Process.Start(psi);
    }

    internal static ParsedArgs ParseArguments(string[] args, string loaderDir, LoaderConfig settings)
    {
        var result = new ParsedArgs
        {
            BootstrapDllPath = Path.Combine(loaderDir, "GoFootLoader.Bootstrap.dll"),
            CoreDllPath = Path.Combine(loaderDir, "GoFootLoader.Core.dll"),
            GameExePath = string.IsNullOrWhiteSpace(settings.GameExePath) ? LoaderConfig.DefaultGameExePath : settings.GameExePath,
            ModsDir = ResolvePath(loaderDir, string.IsNullOrWhiteSpace(settings.ModsDir) ? "mods" : settings.ModsDir)
        };

        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            if (arg is "--help" or "-h" or "/?")
            {
                result.ShowHelp = true;
                return result;
            }
            else if (string.Equals(arg, "--attach-only", StringComparison.OrdinalIgnoreCase))
            {
                result.AttachOnly = true;
            }
            else if (string.Equals(arg, "--steam", StringComparison.OrdinalIgnoreCase))
            {
                result.UseSteam = true;
            }
            else if (string.Equals(arg, "--no-mods", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(arg, "--safe-mode", StringComparison.OrdinalIgnoreCase))
            {
                result.NoMods = true;
            }
            else if (string.Equals(arg, "--list", StringComparison.OrdinalIgnoreCase))
            {
                result.ListMods = true;
            }
            else if (string.Equals(arg, "--enable", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                result.EnableModId = args[++i].Trim();
            }
            else if (string.Equals(arg, "--disable", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                result.DisableModId = args[++i].Trim();
            }
            else if (TryReadPathOption(args, ref i, "--mods-dir", loaderDir, out string? modsDir))
            {
                result.ModsDir = modsDir!;
                result.ModsDirOverride = modsDir;
            }
            else if (TryReadPathOption(args, ref i, "--core", loaderDir, out string? core))
            {
                result.CoreDllPath = core!;
                result.CoreDllOverride = core;
            }
            else if (TryReadPathOption(args, ref i, "--bootstrap", loaderDir, out string? bootstrap))
            {
                result.BootstrapDllPath = bootstrap!;
            }
            else if (TryReadPathOption(args, ref i, "--game", loaderDir, out string? game))
            {
                result.GameExePath = game!;
            }
            else if (string.Equals(arg, "--launch", StringComparison.OrdinalIgnoreCase))
            {
                result.LaunchWrapper = true;
                if (i + 1 < args.Length)
                {
                    result.LaunchExe = args[++i].Trim('"');
                    for (int j = i + 1; j < args.Length; j++)
                    {
                        result.LaunchArgs.Add(args[j]);
                    }
                }
                break;
            }
        }

        return result;
    }

    /// <summary>
    /// Aceita "--opcao valor" e "--opcao=valor".
    /// </summary>
    private static bool TryReadPathOption(string[] args, ref int i, string option, string loaderDir, out string? value)
    {
        string arg = args[i];
        if (string.Equals(arg, option, StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
        {
            value = ResolvePath(loaderDir, args[++i]);
            return true;
        }

        string prefix = option + "=";
        if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            value = ResolvePath(loaderDir, arg[prefix.Length..]);
            return true;
        }

        value = null;
        return false;
    }

    private static string EvaluateSafeMode(ParsedArgs parsed, LoaderConfig settings)
    {
        if (parsed.NoMods)
        {
            return "--no-mods";
        }
        if (!settings.Enabled)
        {
            return "loader.json enabled=false";
        }
        if (settings.SafeMode)
        {
            return "loader.json safeMode=true";
        }
        if (settings.SafeModeHoldShift && IsShiftHeld())
        {
            return "Shift pressionado ao iniciar";
        }
        return string.Empty;
    }

    private static bool IsShiftHeld()
    {
        try
        {
            return OperatingSystem.IsWindows() && (GetAsyncKeyState(VkShift) & 0x8000) != 0;
        }
        catch
        {
            return false;
        }
    }

    private static bool InjectBootstrap(int pid, string bootstrapDllPath)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                Log($"Injetando {bootstrapDllPath} no PID {pid} (tentativa {attempt})...");
                var client = new DiagnosticsClient(pid);
                client.ApplyStartupHook(bootstrapDllPath);
                Log($"[OK] ApplyStartupHook enviado: {Path.GetFileName(bootstrapDllPath)}");
                return true;
            }
            catch (Exception ex)
            {
                LogError($"Falha ao injetar Bootstrap (tentativa {attempt}): {ex.GetType().Name}: {ex.Message}");
                if (attempt < 3)
                {
                    Thread.Sleep(500);
                }
            }
        }
        return false;
    }

    private static int RunListMods(string modsDir)
    {
        Console.WriteLine($"GoFoot Mod Loader — Pasta de mods: {modsDir}");
        if (!Directory.Exists(modsDir))
        {
            Console.WriteLine("  (pasta de mods ainda não existe)");
            return 0;
        }

        string[] dirs = Directory.GetDirectories(modsDir);
        Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);

        int count = 0;
        foreach (string dir in dirs)
        {
            string manifestPath = Path.Combine(dir, ManifestFile.FileName);
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            count++;
            string folder = Path.GetFileName(dir);
            try
            {
                ModManifest? mod = ManifestFile.Read(manifestPath);
                if (mod == null)
                {
                    Console.WriteLine($"  [ERRO] {folder}: mod.json inválido");
                    continue;
                }

                string state = mod.Enabled ? "ON " : "OFF";
                string online = mod.AllowOnline ? "Online OK" : "Offline";
                string dllPath = Path.Combine(dir, mod.EntryAssembly ?? string.Empty);
                string dllStatus = !string.IsNullOrWhiteSpace(mod.EntryAssembly) && File.Exists(dllPath)
                    ? string.Empty
                    : " [DLL AUSENTE]";
                string name = string.IsNullOrWhiteSpace(mod.Name) ? mod.Id : mod.Name;
                Console.WriteLine($"  [{state}] {mod.Id} v{mod.Version} — {name} ({online}){dllStatus}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  [ERRO] {folder}: {ex.Message}");
            }
        }

        if (count == 0)
        {
            Console.WriteLine("  Nenhum mod encontrado.");
        }
        return 0;
    }

    private static int RunToggleMod(string modsDir, string targetId, bool enabled)
    {
        if (!Directory.Exists(modsDir))
        {
            Console.Error.WriteLine($"Pasta de mods não encontrada: {modsDir}");
            return 1;
        }

        foreach (string dir in Directory.GetDirectories(modsDir))
        {
            string manifestPath = Path.Combine(dir, ManifestFile.FileName);
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            string folder = Path.GetFileName(dir);
            string? id;
            try
            {
                id = ManifestFile.ReadId(manifestPath);
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"Ignorando {manifestPath}: {ex.Message}");
                continue;
            }

            if (!string.Equals(id, targetId, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(folder, targetId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!ManifestFile.SetEnabled(manifestPath, enabled, out string? error))
            {
                Console.Error.WriteLine($"Erro ao atualizar {manifestPath}: {error}");
                return 1;
            }

            Console.WriteLine($"Mod '{id ?? folder}' atualizado: enabled={enabled} ({manifestPath})");
            return 0;
        }

        Console.Error.WriteLine($"Mod '{targetId}' não encontrado em {modsDir}.");
        return 1;
    }

    private static string ResolvePath(string baseDir, string raw)
    {
        string trimmed = raw.Trim().Trim('"');
        return Path.IsPathRooted(trimmed)
            ? Path.GetFullPath(trimmed)
            : Path.GetFullPath(Path.Combine(baseDir, trimmed));
    }

    private static Process? FindGameProcess()
    {
        Process[] procs = Process.GetProcessesByName(GameProcessName);
        Process? found = null;
        foreach (Process p in procs)
        {
            bool alive;
            try
            {
                alive = !p.HasExited;
            }
            catch
            {
                alive = false;
            }

            if (alive && found == null)
            {
                found = p;
            }
            else
            {
                p.Dispose();
            }
        }
        return found;
    }

    private static int? WaitForDiagnosticEndpoint(Process? preferredProcess, int timeoutMs)
    {
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            try
            {
                int[] published = DiagnosticsClient.GetPublishedProcesses().ToArray();

                if (preferredProcess != null)
                {
                    // Processo iniciado por este launcher: nunca injeta em outra instância do jogo.
                    if (preferredProcess.HasExited)
                    {
                        LogError($"Gofoot.exe (PID {preferredProcess.Id}) encerrou antes de publicar pipe .NET (exitCode={preferredProcess.ExitCode}).");
                        return null;
                    }

                    if (published.Contains(preferredProcess.Id))
                    {
                        return preferredProcess.Id;
                    }
                }
                else
                {
                    using Process? proc = FindGameProcess();
                    if (proc != null && published.Contains(proc.Id))
                    {
                        return proc.Id;
                    }
                }
            }
            catch
            {
            }

            Thread.Sleep(250);
        }
        return null;
    }

    private static int WaitIfWrapper(bool launchWrapper, Process? proc, int fallbackExitCode)
    {
        if (!launchWrapper || proc == null)
        {
            return fallbackExitCode;
        }
        return WaitForGameExit(proc, proc.Id);
    }

    private static int WaitForGameExit(Process? launchedProcess, int targetPid)
    {
        try
        {
            Process? tracked = launchedProcess;
            if (tracked == null || tracked.Id != targetPid)
            {
                tracked = Process.GetProcessById(targetPid);
            }
            tracked.WaitForExit();
            Log($"Gofoot.exe (PID {targetPid}) encerrado com código {tracked.ExitCode}.");
            return tracked.ExitCode;
        }
        catch (Exception ex)
        {
            Log($"Encerrando wrapper após saída do jogo: {ex.Message}");
            return 0;
        }
    }

    private static void PrintUsage(string steamAppId)
    {
        Console.WriteLine(
            $"""
            GoFoot Mod Loader v{typeof(Program).Assembly.GetName().Version?.ToString(3)}

            Uso:
              GoFootLoader.exe --launch %command%     Wrapper oficial para Opções de Inicialização da Steam
              GoFootLoader.exe                        Abre o GoFoot (ou faz hot-attach se já estiver aberto)
              GoFootLoader.exe --attach-only          Injeta no Gofoot.exe já aberto sem iniciar novo processo
              GoFootLoader.exe --steam                Abre pela Steam (steam://rungameid/{steamAppId}) e injeta
              GoFootLoader.exe --no-mods              Abre em Modo Seguro (vanilla, sem carregar mods)
              GoFootLoader.exe --list                 Lista todos os mods encontrados em mods/
              GoFootLoader.exe --enable <id|pasta>    Ativa um mod no mod.json
              GoFootLoader.exe --disable <id|pasta>   Desativa um mod no mod.json

            Opções adicionais:
              --mods-dir <caminho>   Sobrescreve a pasta de mods nesta execução
              --core <caminho>       Sobrescreve o caminho de GoFootLoader.Core.dll
              --game <caminho>       Sobrescreve o caminho de Gofoot.exe
            """);
    }

    private static void ResetLog()
    {
        try
        {
            // Preserva a sessão anterior (útil após crash) em launcher.prev.log.
            if (File.Exists(_logPath) && new FileInfo(_logPath).Length > 0)
            {
                File.Move(_logPath, Path.Combine(Path.GetDirectoryName(_logPath)!, "launcher.prev.log"), overwrite: true);
            }

            using var fs = new FileStream(_logPath, FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(fs, new UTF8Encoding(false));
            writer.WriteLine($"=== GoFootLoader Launcher Session ({DateTime.Now:yyyy-MM-dd HH:mm:ss}) ===");
        }
        catch
        {
        }
    }

    private static void Log(string message)
    {
        if (!_headless)
        {
            Console.WriteLine(message);
        }
        AppendLog("INFO", message);
    }

    private static void LogError(string message)
    {
        if (!_headless)
        {
            Console.Error.WriteLine($"[ERRO] {message}");
        }
        AppendLog("ERROR", message);
    }

    private static void AppendLog(string level, string message)
    {
        try
        {
            using var fs = new FileStream(_logPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            using var writer = new StreamWriter(fs, new UTF8Encoding(false));
            writer.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}");
        }
        catch
        {
        }
    }

    internal sealed class ParsedArgs
    {
        public bool ShowHelp { get; set; }
        public bool AttachOnly { get; set; }
        public bool UseSteam { get; set; }
        public bool NoMods { get; set; }
        public bool ListMods { get; set; }
        public bool LaunchWrapper { get; set; }
        public string? LaunchExe { get; set; }
        public List<string> LaunchArgs { get; } = new();
        public string BootstrapDllPath { get; set; } = string.Empty;
        public string CoreDllPath { get; set; } = string.Empty;
        public string? CoreDllOverride { get; set; }
        public string GameExePath { get; set; } = LoaderConfig.DefaultGameExePath;
        public string ModsDir { get; set; } = string.Empty;
        public string? ModsDirOverride { get; set; }
        public string? EnableModId { get; set; }
        public string? DisableModId { get; set; }
    }
}
