namespace GoFootLoader.Api;

public enum ModLoadStatus
{
    Loaded,
    Disabled,
    Failed,
    Incompatible,
    MissingDependency,
    SkippedSafeMode,

    /// <summary>Validado na descoberta e aguardando carga (ainda não executou OnLoad).</summary>
    Pending
}

public enum ModLoadKind
{
    Managed,
    Legacy
}

public sealed class ModLoadInfo
{
    public ModManifest Manifest { get; }
    public string FolderName { get; }
    public ModLoadStatus Status { get; internal set; }
    public ModLoadKind Kind { get; internal set; } = ModLoadKind.Managed;
    public string? ErrorMessage { get; internal set; }

    /// <summary>Aviso não fatal (ex.: jogo mais novo que testedGameVersion).</summary>
    public string? WarningMessage { get; internal set; }
    public int PatchedMethodCount { get; internal set; }
    public IReadOnlyList<string> MissingDependencies { get; internal set; } = Array.Empty<string>();
    public bool InitialEnabled { get; }
    public bool CurrentEnabled { get; internal set; }
    public bool PendingRestart => InitialEnabled != CurrentEnabled;

    /// <summary>
    /// true enquanto os patches do mod estão removidos porque a sessão é online/remota e o mod tem allowOnline=false.
    /// </summary>
    public bool SuspendedForOnline { get; internal set; }

    internal ModLoadInfo(ModManifest manifest, string folderName, ModLoadStatus initialStatus)
    {
        Manifest = manifest;
        FolderName = folderName;
        Status = initialStatus;
        InitialEnabled = manifest.Enabled;
        CurrentEnabled = manifest.Enabled;
    }
}
