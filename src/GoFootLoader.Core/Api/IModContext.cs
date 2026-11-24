using HarmonyLib;

namespace GoFootLoader.Api;

public interface IModContext
{
    ModManifest Manifest { get; }
    string ModDirectory { get; }
    string ConfigDirectory { get; }
    Harmony Harmony { get; }
    IModLogger Log { get; }

    Version LoaderVersion { get; }
    string GameVersion { get; }
    IReadOnlyList<ModLoadInfo> LoadedMods { get; }

    bool IsOnlineOrRemote();
    bool CanRunInCurrentSession();

    /// <summary>
    /// true enquanto o loader mantém os patches deste mod removidos por causa de sessão online
    /// (somente mods com <c>allowOnline=false</c>).
    /// </summary>
    bool IsSuspendedForOnline { get; }
    void RunOnMainThread(Action action);
    void ShowToast(string message, ToastKind kind = ToastKind.Success);
}
