using System.Reflection;
using System.Runtime.Loader;
using HarmonyLib;
using GoFootLoader.Api;

namespace GoFootLoader.Runtime;

internal static class ModHost
{
    private sealed class LoadedModRecord
    {
        public required ModLoadInfo Info { get; init; }
        public required ModContextImpl Context { get; init; }
        public List<IGoFootMod> Instances { get; } = new();
        public bool GameReadyNotified { get; set; }
        public HarmonyPatchSnapshot? SuspendedPatches { get; set; }
    }

    private static readonly HashSet<string> BlockedModLocalAssemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "BrasfootRevival",
        "GodotSharp",
        "GodotSharpEditor",
        "Steamworks.NET",
        "Microsoft.Data.Sqlite",
        "SQLitePCLRaw.core",
        "SQLitePCLRaw.batteries_v2",
        "SQLitePCLRaw.provider.e_sqlite3",
        "System.IO.Hashing",
        "0Harmony",
        "GoFootLoader.Core"
    };

    private static readonly object Sync = new();
    private static readonly List<ModLoadInfo> _allMods = new();
    private static readonly List<LoadedModRecord> _loadedRecords = new();
    private static readonly List<string> _modSearchDirs = new();
    private static readonly HashSet<string> _versionConflictsWarned = new(StringComparer.OrdinalIgnoreCase);
    private static string? _activeLoadingDir;
    private static bool _resolverRegistered;

    public static IReadOnlyList<ModLoadInfo> AllMods => _allMods;

    public static int LoadedCount => _allMods.Count(m => m.Status == ModLoadStatus.Loaded);
    public static int DisabledCount => _allMods.Count(m => m.Status == ModLoadStatus.Disabled);
    public static int ErrorCount => _allMods.Count(m =>
        m.Status is ModLoadStatus.Failed or ModLoadStatus.Incompatible or ModLoadStatus.MissingDependency);

    public static void LoadAll(
        AssemblyLoadContext gameAlc,
        string loaderDir,
        string modsDir,
        LoaderConfig config,
        Version loaderVersion,
        string gameVersion,
        bool safeMode)
    {
        Directory.CreateDirectory(modsDir);
        DiscoveryResult discovery = ModDiscovery.Discover(modsDir, loaderVersion, gameVersion);

        lock (Sync)
        {
            _allMods.Clear();
            _allMods.AddRange(discovery.AllMods);
        }

        if (safeMode)
        {
            foreach (ModLoadInfo info in discovery.LoadOrder)
            {
                info.Status = ModLoadStatus.SkippedSafeMode;
                info.ErrorMessage = "Ignorado porque o Modo Seguro está ativo.";
            }
            LogSummary();
            return;
        }

        EnsureModDependencyResolver(gameAlc);

        HashSet<string> loadedIds = new(StringComparer.OrdinalIgnoreCase);

        foreach (ModLoadInfo info in discovery.LoadOrder)
        {
            // Verifica se alguma dependência obrigatória falhou durante a fase de carga (OnLoad).
            List<string> failedDeps = info.Manifest.Dependencies
                .Where(dep => !loadedIds.Contains(dep))
                .ToList();

            if (failedDeps.Count > 0)
            {
                info.Status = ModLoadStatus.MissingDependency;
                info.MissingDependencies = failedDeps;
                info.ErrorMessage = $"Dependência(s) falhou(aram) ao carregar: {string.Join(", ", failedDeps)}";
                LoaderLogger.Warn($"Pulando mod '{info.Manifest.Id}': {info.ErrorMessage}");
                continue;
            }

            if (LoadSingleMod(gameAlc, loaderDir, info, config, loaderVersion))
            {
                loadedIds.Add(info.Manifest.Id);
            }
        }

        LogSummary();
    }

    public static void NotifyGameReady(GameManager gameManager)
    {
        List<LoadedModRecord> snapshot;
        lock (Sync)
        {
            snapshot = _loadedRecords.ToList();
        }

        foreach (LoadedModRecord record in snapshot)
        {
            if (record.GameReadyNotified)
            {
                continue;
            }
            record.GameReadyNotified = true;

            foreach (IGoFootMod instance in record.Instances)
            {
                try
                {
                    instance.OnGameReady(record.Context, gameManager);
                }
                catch (Exception ex)
                {
                    record.Context.Log.Error($"Erro em OnGameReady ({instance.GetType().FullName})", ex);
                    record.Info.ErrorMessage = $"Erro em OnGameReady: {ex.Message}";
                }
            }
        }
    }

    /// <summary>
    /// Aplica a transição de sessão (deve rodar na thread principal). Em sessão online/remota remove todos os
    /// patches dos mods com allowOnline=false; ao voltar para offline reaplica-os. Retorna quantos mods mudaram.
    /// </summary>
    public static int ApplySessionMode(bool onlineOrRemote)
    {
        int changed = 0;
        foreach (LoadedModRecord record in SnapshotRecords())
        {
            bool offlineOnly = !record.Info.Manifest.AllowOnline;

            if (onlineOrRemote)
            {
                if (offlineOnly && !record.Info.SuspendedForOnline)
                {
                    // Avisa primeiro para o mod desfazer efeitos que não sejam patches (UI, timers...).
                    NotifySessionMode(record, onlineOrRemote: true);
                    SuspendRecord(record);
                    changed++;
                }
                else if (!offlineOnly)
                {
                    NotifySessionMode(record, onlineOrRemote: true);
                }
            }
            else if (record.Info.SuspendedForOnline)
            {
                ResumeRecord(record);
                NotifySessionMode(record, onlineOrRemote: false);
                changed++;
            }
            else if (!offlineOnly)
            {
                NotifySessionMode(record, onlineOrRemote: false);
            }
        }
        return changed;
    }

    /// <summary>
    /// Chamado periodicamente durante sessão online: se um mod suspenso aplicou novos patches
    /// (ex.: patch tardio), remove-os também e os guarda para reaplicar ao voltar para offline.
    /// </summary>
    public static void EnforceSuspension()
    {
        foreach (LoadedModRecord record in SnapshotRecords())
        {
            if (!record.Info.SuspendedForOnline)
            {
                continue;
            }

            Harmony harmony = record.Context.Harmony;
            try
            {
                if (!harmony.GetPatchedMethods().Any())
                {
                    continue;
                }

                HarmonyPatchSnapshot extra = HarmonyPatchSnapshot.Capture(harmony);
                harmony.UnpatchAll(harmony.Id);
                record.SuspendedPatches = record.SuspendedPatches?.Merge(extra) ?? extra;
                record.Context.Log.Warn(
                    $"Patches aplicados durante sessão online foram removidos ({extra.PatchCount}); serão reaplicados no modo offline.");
            }
            catch (Exception ex)
            {
                record.Context.Log.Error("Falha ao reforçar suspensão online do mod", ex);
            }
        }
    }

    private static List<LoadedModRecord> SnapshotRecords()
    {
        lock (Sync)
        {
            return _loadedRecords.ToList();
        }
    }

    private static void SuspendRecord(LoadedModRecord record)
    {
        Harmony harmony = record.Context.Harmony;

        // Marca como suspenso mesmo se algo falhar: EnforceSuspension tentará remover o que sobrou.
        record.Info.SuspendedForOnline = true;

        HarmonyPatchSnapshot snapshot;
        try
        {
            snapshot = HarmonyPatchSnapshot.Capture(harmony);
        }
        catch (Exception ex)
        {
            record.Context.Log.Error("Falha ao capturar patches antes da suspensão online", ex);
            return;
        }

        record.SuspendedPatches = record.SuspendedPatches?.Merge(snapshot) ?? snapshot;

        try
        {
            harmony.UnpatchAll(harmony.Id);
            record.Context.Log.Info(
                $"Sessão online/remota: mod suspenso ({snapshot.PatchCount} patch(es) em {snapshot.MethodCount} método(s) removidos).");
        }
        catch (Exception ex)
        {
            record.Context.Log.Error("FALHA ao remover patches para sessão online; nova tentativa no próximo ciclo", ex);
        }
    }

    private static void ResumeRecord(LoadedModRecord record)
    {
        Harmony harmony = record.Context.Harmony;
        HarmonyPatchSnapshot? snapshot = record.SuspendedPatches;
        record.SuspendedPatches = null;

        if (snapshot != null)
        {
            List<string> errors = snapshot.Restore(harmony);
            foreach (string err in errors)
            {
                record.Context.Log.Error($"Falha ao reaplicar patch após sessão online: {err}");
            }

            record.Context.Log.Info(
                $"Sessão offline: mod reativado ({snapshot.PatchCount - errors.Count}/{snapshot.PatchCount} patch(es) reaplicados).");
        }

        record.Info.SuspendedForOnline = false;
    }

    private static void NotifySessionMode(LoadedModRecord record, bool onlineOrRemote)
    {
        foreach (IGoFootMod instance in record.Instances)
        {
            try
            {
                instance.OnSessionModeChanged(record.Context, onlineOrRemote);
            }
            catch (Exception ex)
            {
                record.Context.Log.Error($"Erro em OnSessionModeChanged ({instance.GetType().FullName})", ex);
            }
        }
    }

    /// <summary>
    /// Chama OnUnload de todos os mods (ordem inversa de carga). Com <paramref name="unpatch"/>=false
    /// (encerramento do jogo) os patches não são removidos, evitando recompilar métodos durante o shutdown.
    /// </summary>
    public static void UnloadAll(bool unpatch = true)
    {
        List<LoadedModRecord> snapshot;
        lock (Sync)
        {
            snapshot = _loadedRecords.ToList();
            _loadedRecords.Clear();
        }

        for (int i = snapshot.Count - 1; i >= 0; i--)
        {
            LoadedModRecord record = snapshot[i];
            foreach (IGoFootMod instance in record.Instances)
            {
                try
                {
                    instance.OnUnload();
                }
                catch (Exception ex)
                {
                    record.Context.Log.Error($"Erro em OnUnload ({instance.GetType().FullName})", ex);
                }
            }

            if (!unpatch)
            {
                continue;
            }

            try
            {
                record.Context.Harmony.UnpatchAll(record.Context.Harmony.Id);
            }
            catch (Exception ex)
            {
                record.Context.Log.Error("Erro ao remover patches Harmony em OnUnload", ex);
            }
        }
    }

    public static bool ToggleModEnabled(ModLoadInfo info, bool enabled, out string? error)
    {
        bool ok = ModDiscovery.SetModEnabled(info.Manifest.ManifestPath, enabled, out error);
        if (ok)
        {
            info.CurrentEnabled = enabled;
            info.Manifest.Enabled = enabled;
            LoaderLogger.Info($"Mod '{info.Manifest.Id}' alterado em mod.json: enabled={enabled} (efeito ao reiniciar).");
        }
        else
        {
            LoaderLogger.Warn($"Falha ao alterar enabled de '{info.Manifest.Id}': {error}");
        }
        return ok;
    }

    private static bool LoadSingleMod(
        AssemblyLoadContext gameAlc,
        string loaderDir,
        ModLoadInfo info,
        LoaderConfig config,
        Version loaderVersion)
    {
        ModManifest manifest = info.Manifest;
        string entryPath = Path.Combine(manifest.ModDirectory, manifest.EntryAssembly);
        IModLogger modLog = LoaderLogger.CreateModLogger(manifest.Id);
        string configDir = Path.Combine(loaderDir, "config", SanitizeFolderName(manifest.Id));
        var harmony = new Harmony(manifest.Id);

        if (File.Exists(Path.Combine(manifest.ModDirectory, "0Harmony.dll")))
        {
            modLog.Warn("Pasta do mod contém 0Harmony.dll própria — ignorando para usar a cópia única compartilhada do loader.");
        }

        RegisterModSearchDir(manifest.ModDirectory);
        _activeLoadingDir = manifest.ModDirectory;

        // Instâncias cujo OnLoad já rodou; se uma instância seguinte falhar, recebem OnUnload.
        var started = new List<IGoFootMod>();

        try
        {
            LoaderLogger.Info($"Carregando mod '{manifest.DisplayName}' ({manifest.Id} v{manifest.Version}) de {entryPath}...");
            Assembly modAssembly = gameAlc.LoadFromAssemblyPath(entryPath);

            List<Type> modTypes = FindModEntryTypes(modAssembly);
            if (modTypes.Count > 0)
            {
                var ctx = new ModContextImpl(info, configDir, harmony, modLog, loaderVersion);
                var record = new LoadedModRecord
                {
                    Info = info,
                    Context = ctx
                };

                foreach (Type modType in modTypes)
                {
                    if (Activator.CreateInstance(modType) is not IGoFootMod instance)
                    {
                        throw new InvalidOperationException($"Não foi possível instanciar '{modType.FullName}'.");
                    }

                    started.Add(instance);
                    instance.OnLoad(ctx);
                    record.Instances.Add(instance);
                }

                info.Kind = ModLoadKind.Managed;
                info.Status = ModLoadStatus.Loaded;
                info.PatchedMethodCount = harmony.GetPatchedMethods().Count();

                lock (Sync)
                {
                    _loadedRecords.Add(record);
                }

                LoaderLogger.Info(
                    $"[OK] {manifest.Id} v{manifest.Version} carregado (IGoFootMod, {info.PatchedMethodCount} patch(es)).");
                return true;
            }

            if (config.EnableLegacyMods && TryInvokeLegacyMod(modAssembly, modLog, out string legacyEntry))
            {
                info.Kind = ModLoadKind.Legacy;
                info.Status = ModLoadStatus.Loaded;
                LoaderLogger.Info($"[OK] {manifest.Id} v{manifest.Version} carregado em modo legado ({legacyEntry}).");
                if (!manifest.AllowOnline)
                {
                    LoaderLogger.Warn(
                        $"Mod legado '{manifest.Id}' tem allowOnline=false, mas o loader não controla seus patches: " +
                        "ele NÃO será suspenso automaticamente em sessões online. Migre para IGoFootMod.");
                }
                return true;
            }

            info.Status = ModLoadStatus.Failed;
            info.ErrorMessage = config.EnableLegacyMods
                ? "Nenhuma implementação de IGoFootMod (nem ModBootstrap/StartupHook legado) encontrada na DLL."
                : "Nenhuma implementação de IGoFootMod encontrada na DLL (modo legado desativado).";
            LoaderLogger.Error($"[FAILED] {manifest.Id}: {info.ErrorMessage}");
            return false;
        }
        catch (Exception ex)
        {
            Exception actual = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
            info.Status = ModLoadStatus.Failed;
            info.ErrorMessage = actual.InnerException != null
                ? $"{actual.GetType().Name}: {actual.Message} ({actual.InnerException.GetType().Name}: {actual.InnerException.Message})"
                : $"{actual.GetType().Name}: {actual.Message}";
            LoaderLogger.Error($"[FAILED] Erro ao carregar mod '{manifest.Id}'", actual);

            for (int i = started.Count - 1; i >= 0; i--)
            {
                try
                {
                    started[i].OnUnload();
                }
                catch (Exception unloadEx)
                {
                    modLog.Error($"Erro em OnUnload durante rollback ({started[i].GetType().FullName})", unloadEx);
                }
            }

            try
            {
                harmony.UnpatchAll(harmony.Id);
            }
            catch
            {
            }

            return false;
        }
        finally
        {
            _activeLoadingDir = null;
        }
    }

    private static List<Type> FindModEntryTypes(Assembly modAssembly)
    {
        IEnumerable<Type> allTypes;
        try
        {
            allTypes = modAssembly.GetTypes();
        }
        catch (ReflectionTypeLoadException rtle)
        {
            allTypes = rtle.Types.Where(t => t != null)!;
            foreach (Exception? loaderEx in rtle.LoaderExceptions)
            {
                if (loaderEx != null)
                {
                    LoaderLogger.Warn($"Aviso ao inspecionar tipos de {modAssembly.GetName().Name}: {loaderEx.Message}");
                }
            }
        }

        return allTypes
            .Where(t => !t.IsAbstract && !t.IsInterface && typeof(IGoFootMod).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();
    }

    private static bool TryInvokeLegacyMod(Assembly modAssembly, IModLogger modLog, out string entryName)
    {
        entryName = string.Empty;
        Type[] types;
        try
        {
            types = modAssembly.GetTypes();
        }
        catch (ReflectionTypeLoadException rtle)
        {
            types = rtle.Types.Where(t => t != null).Cast<Type>().ToArray();
        }

        // Prefere *.ModBootstrap.Install() pois já estamos dentro do ALC do jogo.
        foreach (Type t in types)
        {
            if (!string.Equals(t.Name, "ModBootstrap", StringComparison.Ordinal))
            {
                continue;
            }

            MethodInfo? install = t.GetMethod(
                "Install",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                binder: null,
                types: Type.EmptyTypes,
                modifiers: null);

            if (install != null)
            {
                entryName = $"{t.FullName}.Install()";
                modLog.Info($"Invocando entrypoint legado {entryName}");
                install.Invoke(null, null);
                return true;
            }
        }

        Type? hookType = types.FirstOrDefault(t => string.Equals(t.FullName, "StartupHook", StringComparison.Ordinal));
        MethodInfo? init = hookType?.GetMethod(
            "Initialize",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);

        if (init != null)
        {
            entryName = "StartupHook.Initialize()";
            modLog.Info($"Invocando entrypoint legado {entryName}");
            init.Invoke(null, null);
            return true;
        }

        return false;
    }

    private static void EnsureModDependencyResolver(AssemblyLoadContext gameAlc)
    {
        lock (Sync)
        {
            if (_resolverRegistered)
            {
                return;
            }
            _resolverRegistered = true;
            gameAlc.Resolving += ResolveFromModDirs;
        }
    }

    private static void RegisterModSearchDir(string dir)
    {
        lock (Sync)
        {
            if (!_modSearchDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
            {
                _modSearchDirs.Add(dir);
            }
        }
    }

    private static Assembly? ResolveFromModDirs(AssemblyLoadContext context, AssemblyName assemblyName)
    {
        if (string.IsNullOrEmpty(assemblyName.Name) || BlockedModLocalAssemblies.Contains(assemblyName.Name))
        {
            return null;
        }

        Assembly? existing = context.Assemblies.FirstOrDefault(
            a => string.Equals(a.GetName().Name, assemblyName.Name, StringComparison.OrdinalIgnoreCase));
        if (existing != null)
        {
            // Todos os mods compartilham o ALC do jogo: só existe uma cópia de cada DLL por nome.
            Version? have = existing.GetName().Version;
            if (assemblyName.Version != null && have != null && have < assemblyName.Version)
            {
                lock (Sync)
                {
                    if (_versionConflictsWarned.Add(assemblyName.Name))
                    {
                        LoaderLogger.Warn(
                            $"Conflito de versão: '{assemblyName.Name}' v{assemblyName.Version} solicitada, mas v{have} já está carregada " +
                            $"por outro mod. Pode causar MissingMethodException; alinhe as versões entre os mods.");
                    }
                }
            }
            return existing;
        }

        List<string> dirsToSearch = new();
        string? active = _activeLoadingDir;
        if (!string.IsNullOrEmpty(active))
        {
            dirsToSearch.Add(active);
        }

        lock (Sync)
        {
            foreach (string d in _modSearchDirs)
            {
                if (!dirsToSearch.Contains(d, StringComparer.OrdinalIgnoreCase))
                {
                    dirsToSearch.Add(d);
                }
            }
        }

        foreach (string dir in dirsToSearch)
        {
            string candidate = Path.Combine(dir, assemblyName.Name + ".dll");
            if (!File.Exists(candidate))
            {
                continue;
            }

            try
            {
                LoaderLogger.Debug($"Resolvendo dependência de mod em '{context.Name}': {candidate}");
                return context.LoadFromAssemblyPath(candidate);
            }
            catch (Exception ex)
            {
                LoaderLogger.Error($"Falha ao carregar dependência local de mod: {candidate}", ex);
                return null;
            }
        }

        return null;
    }

    private static string SanitizeFolderName(string id)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        char[] chars = id.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static void LogSummary()
    {
        LoaderLogger.Info("----- Resumo de Mods -----");
        if (_allMods.Count == 0)
        {
            LoaderLogger.Info("Nenhum mod encontrado na pasta de mods.");
        }
        else
        {
            foreach (ModLoadInfo m in _allMods)
            {
                string statusText = m.Status switch
                {
                    ModLoadStatus.Loaded when m.Kind == ModLoadKind.Legacy => "OK (LEGACY)",
                    ModLoadStatus.Loaded => $"OK ({m.PatchedMethodCount} patches)",
                    ModLoadStatus.Disabled => "DISABLED",
                    ModLoadStatus.Incompatible => "INCOMPATIBLE",
                    ModLoadStatus.MissingDependency => "MISSING_DEP",
                    ModLoadStatus.SkippedSafeMode => "SAFE_MODE",
                    ModLoadStatus.Pending => "PENDING",
                    _ => "FAILED"
                };

                string detail = string.IsNullOrWhiteSpace(m.ErrorMessage) ? string.Empty : $" — {m.ErrorMessage}";
                if (!string.IsNullOrWhiteSpace(m.WarningMessage))
                {
                    detail += $" [AVISO: {m.WarningMessage}]";
                }
                LoaderLogger.Info($"  [{statusText}] {m.Manifest.Id} v{m.Manifest.Version} ({m.Manifest.DisplayName}){detail}");
            }
        }
        LoaderLogger.Info($"Total: {_allMods.Count} | Ativos: {LoadedCount} | Desativados: {DisabledCount} | Erros: {ErrorCount}");
        LoaderLogger.Info("--------------------------");
    }
}
