using Godot;
using HarmonyLib;
using GoFootLoader.Api;

namespace GoFootLoader.Runtime;

internal sealed class ModContextImpl : IModContext
{
    public ModManifest Manifest { get; }
    public string ModDirectory { get; }
    public string ConfigDirectory { get; }
    public Harmony Harmony { get; }
    public IModLogger Log { get; }
    public Version LoaderVersion { get; }
    public string GameVersion => CoreBootstrap.GameVersion;
    public IReadOnlyList<ModLoadInfo> LoadedMods => ModHost.AllMods;
    public bool IsSuspendedForOnline => _info.SuspendedForOnline;

    private readonly ModLoadInfo _info;

    public ModContextImpl(
        ModLoadInfo info,
        string configDirectory,
        Harmony harmony,
        IModLogger logger,
        Version loaderVersion)
    {
        _info = info;
        ModManifest manifest = info.Manifest;
        Manifest = manifest;
        ModDirectory = manifest.ModDirectory;
        ConfigDirectory = configDirectory;
        Harmony = harmony;
        Log = logger;
        LoaderVersion = loaderVersion;
    }

    public bool IsOnlineOrRemote() => OnlineGuard.IsOnlineOrRemote();

    public bool CanRunInCurrentSession() => Manifest.AllowOnline || !OnlineGuard.IsOnlineOrRemote();

    public void RunOnMainThread(Action action)
    {
        if (action == null)
        {
            return;
        }

        try
        {
            Callable.From(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Log.Error("Exceção em callback RunOnMainThread", ex);
                }
            }).CallDeferred();
        }
        catch (Exception ex)
        {
            Log.Error("Falha ao agendar ação na thread principal do Godot", ex);
        }
    }

    public void ShowToast(string message, ToastKind kind = ToastKind.Success)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        RunOnMainThread(() => DispatchToast(message, kind, Log));
    }

    internal static void DispatchToast(string message, ToastKind kind, IModLogger? logger = null)
    {
        try
        {
            if (ToastManager.Instance == null)
            {
                return;
            }

            switch (kind)
            {
                case ToastKind.Success:
                    ToastManager.ShowSuccess(message);
                    break;
                case ToastKind.Warning:
                    ToastManager.ShowWarning(message);
                    break;
                case ToastKind.Danger:
                    ToastManager.ShowDanger(message);
                    break;
                default:
                    ToastManager.ShowNeutral(message);
                    break;
            }
        }
        catch (Exception ex)
        {
            if (logger != null)
            {
                logger.Warn($"Falha ao exibir toast '{message}': {ex.Message}");
            }
            else
            {
                LoaderLogger.Warn($"Falha ao exibir toast '{message}': {ex.Message}");
            }
        }
    }
}
