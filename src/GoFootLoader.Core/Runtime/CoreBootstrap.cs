using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Godot;
using HarmonyLib;
using GoFootLoader.UI;

namespace GoFootLoader.Runtime;

internal static class CoreBootstrap
{
    public const string LoaderHarmonyId = "com.gofoot.loader.core";

    private static int _initialized;
    private static int _startupToastShown;
    private static int _exitHookAttached;
    private static Harmony? _loaderHarmony;

    public static string LoaderDir { get; private set; } = string.Empty;
    public static string ModsDir { get; private set; } = string.Empty;
    public static string GameVersion { get; private set; } = string.Empty;
    public static string GameAssemblyVersion { get; private set; } = string.Empty;
    public static Version LoaderVersion { get; private set; } = new(1, 0, 0, 0);
    public static LoaderConfig Config { get; private set; } = new();
    public static bool IsSafeMode { get; private set; }
    public static string SafeModeReason { get; private set; } = string.Empty;
    public static string EntryMode { get; private set; } = string.Empty;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void InitializeInGameAlc(string loaderDir, string coreAssemblyPath, string logPath)
    {
        if (Interlocked.Exchange(ref _initialized, 1) != 0)
        {
            return;
        }

        LoaderDir = loaderDir;
        LoaderLogger.AttachExisting(logPath);

        try
        {
            Config = LoaderConfig.LoadOrCreate(loaderDir, LoaderLogger.Warn);
            LoaderLogger.SetMinLevel(Config.ParsedLogLevel);
            ModsDir = Config.ResolveModsDirectory(loaderDir);
            LoaderVersion = VersionComparer.Normalize(typeof(CoreBootstrap).Assembly.GetName().Version ?? new Version(1, 0, 0, 0));

            AssemblyLoadContext gameAlc = AssemblyLoadContext.GetLoadContext(typeof(GameManager).Assembly)
                ?? AssemblyLoadContext.GetLoadContext(typeof(CoreBootstrap).Assembly)
                ?? AssemblyLoadContext.Default;

            Assembly gameAsm = typeof(GameManager).Assembly;
            GameAssemblyVersion = ReadAssemblyProductVersion(gameAsm);
            GameVersion = ReadGodotGameVersion();
            EntryMode = ResolveEntryMode(System.Environment.GetEnvironmentVariable("GOFOOT_LOADER_ENTRY"));

            string entryPart = string.IsNullOrEmpty(EntryMode) ? string.Empty : $", Entry={EntryMode}";
            LoaderLogger.Info(
                $"CoreBootstrap ativo no ALC '{gameAlc.Name}'. " +
                $"GoFootLoader=v{LoaderVersion.ToString(3)}, GoFoot={(string.IsNullOrEmpty(GameVersion) ? "desconhecida" : "v" + GameVersion)}, " +
                $"BrasfootRevival={GameAssemblyVersion}{entryPart}");
            LoaderLogger.Info($"ModsDir={ModsDir}");

            (IsSafeMode, SafeModeReason) = EvaluateSafeMode(Config);
            if (IsSafeMode)
            {
                LoaderLogger.Warn($"MODO SEGURO ATIVO ({SafeModeReason}). Nenhum mod ou patch será aplicado.");
                ModHost.LoadAll(gameAlc, loaderDir, ModsDir, Config, LoaderVersion, GameVersion, safeMode: true);
                return;
            }

            // Injeção via diagnóstico .NET (hot-attach) roda numa thread do runtime, não na do Godot.
            // Com o jogo já em execução, patches e OnLoad dos mods são aplicados entre frames na thread principal.
            if (GameManager.Instance != null && !IsOnGodotMainThread())
            {
                LoaderLogger.Info("Injeção fora da thread principal com o jogo em execução; carregando mods na thread principal.");
                Callable.From(() => LoadModsAndHookGame(gameAlc, loaderDir)).CallDeferred();
                return;
            }

            LoadModsAndHookGame(gameAlc, loaderDir);
        }
        catch (Exception ex)
        {
            LoaderLogger.Error("Falha crítica em CoreBootstrap.InitializeInGameAlc", ex);
        }
    }

    private static void LoadModsAndHookGame(AssemblyLoadContext gameAlc, string loaderDir)
    {
        try
        {
            HashSet<Type> failedPatches = ApplyLoaderPatches();
            if (failedPatches.Contains(LoaderPatches.MainMenuReadyPatchType) && Config.ShowMainMenuButton)
            {
                LoaderLogger.Warn("Patch de MainMenu._Ready indisponível; o botão 'Mods' só aparecerá no menu ativo na inicialização.");
            }

            ModHost.LoadAll(gameAlc, loaderDir, ModsDir, Config, LoaderVersion, GameVersion, safeMode: false);

            // Suporte a hot-attach: se GameManager.Instance já está ativo, dispara OnGameReady e injeta botão no MainMenu atual.
            if (failedPatches.Contains(LoaderPatches.GameManagerReadyPatchType))
            {
                StartGameReadyFallbackPolling();
            }
            else if (GameManager.Instance != null)
            {
                LoaderLogger.Info("GameManager.Instance já ativo (hot-attach); agendando OnGameReady e UI do MainMenu.");
                Callable.From(() =>
                {
                    OnGameManagerReady(GameManager.Instance);
                    if (Config.ShowMainMenuButton)
                    {
                        MainMenuModsButton.AttachToActiveMainMenus(GameManager.Instance);
                    }
                }).CallDeferred();
            }
            else
            {
                LoaderLogger.Info("Aguardando GameManager._Ready para disparar OnGameReady dos mods.");
            }
        }
        catch (Exception ex)
        {
            LoaderLogger.Error("Falha crítica ao carregar mods", ex);
        }
    }

    private static bool IsOnGodotMainThread()
    {
        try
        {
            return OS.GetThreadCallerId() == OS.GetMainThreadId();
        }
        catch
        {
            return false;
        }
    }

    internal static void OnGameManagerReady(GameManager gameManager)
    {
        try
        {
            if (string.IsNullOrEmpty(GameVersion))
            {
                GameVersion = ReadGodotGameVersion();
            }

            ModHost.NotifyGameReady(gameManager);
            OnlineEnforcer.Start(gameManager);
            AttachExitHook(gameManager);

            if (Config.ShowStartupToast && Interlocked.Exchange(ref _startupToastShown, 1) == 0)
            {
                ScheduleStartupToast(gameManager);
            }
        }
        catch (Exception ex)
        {
            LoaderLogger.Error("Erro em CoreBootstrap.OnGameManagerReady", ex);
        }
    }

    /// <summary>
    /// GameManager é autoload: sai da árvore apenas no encerramento do jogo. Dá aos mods a chance de
    /// salvar configuração/estado via OnUnload (sem remover patches durante o shutdown).
    /// </summary>
    private static void AttachExitHook(GameManager gameManager)
    {
        if (Interlocked.Exchange(ref _exitHookAttached, 1) != 0)
        {
            return;
        }

        gameManager.TreeExiting += () =>
        {
            LoaderLogger.Info("Jogo encerrando; chamando OnUnload dos mods.");
            ModHost.UnloadAll(unpatch: false);
        };
    }

    /// <summary>
    /// Aplica cada classe de patch interna isoladamente. Retorna as classes que falharam.
    /// </summary>
    private static HashSet<Type> ApplyLoaderPatches()
    {
        var failed = new HashSet<Type>();
        try
        {
            _loaderHarmony = new Harmony(LoaderHarmonyId);
        }
        catch (Exception ex)
        {
            LoaderLogger.Error("Falha ao criar instância Harmony do loader", ex);
            failed.UnionWith(LoaderPatches.PatchClasses);
            return failed;
        }

        foreach (Type patchClass in LoaderPatches.PatchClasses)
        {
            try
            {
                _loaderHarmony.CreateClassProcessor(patchClass).Patch();
            }
            catch (Exception ex)
            {
                failed.Add(patchClass);
                LoaderLogger.Error($"Falha ao aplicar patch interno '{patchClass.Name}' (provável mudança no jogo)", ex);
            }
        }

        int count = 0;
        try
        {
            count = _loaderHarmony.GetPatchedMethods().Count();
        }
        catch
        {
        }

        if (failed.Count == 0)
        {
            LoaderLogger.Info($"Patches internos do loader aplicados ({count} método(s)).");
        }
        else
        {
            LoaderLogger.Warn(
                $"Patches internos aplicados parcialmente ({count} método(s)); falharam: " +
                string.Join(", ", failed.Select(t => t.Name)) + ".");
        }

        return failed;
    }

    /// <summary>
    /// Fallback quando o patch de GameManager._Ready não pôde ser aplicado: verifica a cada frame
    /// até GameManager.Instance existir e estar pronto, então dispara OnGameReady normalmente.
    /// </summary>
    private static void StartGameReadyFallbackPolling()
    {
        LoaderLogger.Warn("Usando detecção por polling de GameManager.Instance (patch de _Ready indisponível).");
        Callable.From(() =>
        {
            if (Engine.GetMainLoop() is not SceneTree tree)
            {
                LoaderLogger.Error("SceneTree indisponível; OnGameReady dos mods não será disparado.");
                return;
            }

            void Poll()
            {
                GameManager? gm = GameManager.Instance;
                if (gm == null || !GodotObject.IsInstanceValid(gm) || !gm.IsNodeReady())
                {
                    return;
                }

                tree.ProcessFrame -= Poll;
                OnGameManagerReady(gm);
                if (Config.ShowMainMenuButton)
                {
                    MainMenuModsButton.AttachToActiveMainMenus(gm);
                }
            }

            tree.ProcessFrame += Poll;
        }).CallDeferred();
    }

    private static void ScheduleStartupToast(GameManager gameManager)
    {
        try
        {
            int loaded = ModHost.LoadedCount;
            int errors = ModHost.ErrorCount;

            string msg = errors > 0
                ? $"GoFoot Mod Loader: {loaded} ativo(s), {errors} com erro (veja Mods no menu)."
                : loaded > 0
                    ? $"GoFoot Mod Loader: {loaded} mod(s) carregado(s)."
                    : "GoFoot Mod Loader ativo (nenhum mod habilitado).";

            if (Config.LoadError != null)
            {
                msg += " loader.json inválido: usando padrões (veja loader.log).";
            }

            ToastKind kind = errors > 0 || Config.LoadError != null ? ToastKind.Warning : ToastKind.Success;

            if (ToastManager.Instance != null)
            {
                ModContextImpl.DispatchToast(msg, kind);
                return;
            }

            SceneTree? tree = gameManager.GetTree();
            if (tree == null)
            {
                return;
            }

            SceneTreeTimer timer = tree.CreateTimer(0.6);
            timer.Timeout += () => ModContextImpl.DispatchToast(msg, kind);
        }
        catch (Exception ex)
        {
            LoaderLogger.Warn($"Não foi possível agendar toast inicial do loader: {ex.Message}");
        }
    }

    private static (bool SafeMode, string Reason) EvaluateSafeMode(LoaderConfig config)
    {
        if (!config.Enabled)
        {
            return (true, "loader.json enabled=false");
        }

        if (config.SafeMode)
        {
            return (true, "loader.json safeMode=true");
        }

        string? envSafe = System.Environment.GetEnvironmentVariable("GOFOOT_LOADER_SAFE_MODE");
        if (string.Equals(envSafe, "1", StringComparison.Ordinal)
            || string.Equals(envSafe, "true", StringComparison.OrdinalIgnoreCase))
        {
            return (true, "variável GOFOOT_LOADER_SAFE_MODE / Shift / --no-mods");
        }

        // A tecla Shift (safeModeHoldShift) é verificada no arranque pelo proxy nativo ou launcher.
        // Verificar aqui (segundos depois, com GetAsyncKeyState global) ativava o modo seguro por acidente.

        return (false, string.Empty);
    }

    internal static string ResolveEntryMode(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        string trimmed = raw.Trim();
        if (string.Equals(trimmed, "proxy", StringComparison.OrdinalIgnoreCase))
        {
            return "proxy";
        }
        if (string.Equals(trimmed, "launcher", StringComparison.OrdinalIgnoreCase))
        {
            return "launcher";
        }
        return trimmed;
    }

    private static string ReadAssemblyProductVersion(Assembly gameAsm)
    {
        try
        {
            if (!string.IsNullOrEmpty(gameAsm.Location) && File.Exists(gameAsm.Location))
            {
                FileVersionInfo fvi = FileVersionInfo.GetVersionInfo(gameAsm.Location);
                if (!string.IsNullOrWhiteSpace(fvi.ProductVersion))
                {
                    return fvi.ProductVersion;
                }
            }
        }
        catch
        {
        }

        return gameAsm.GetName().Version?.ToString() ?? "desconhecida";
    }

    private static string ReadGodotGameVersion()
    {
        try
        {
            Variant val = ProjectSettings.GetSetting("application/config/version");
            string text = val.AsString();
            return string.IsNullOrWhiteSpace(text) ? string.Empty : text.Trim();
        }
        catch
        {
            return string.Empty;
        }
    }
}
