using System.Text.Json;
using GoFootLoader.Api;

namespace GoFootLoader.Runtime;

internal sealed class DiscoveryResult
{
    public List<ModLoadInfo> AllMods { get; } = new();
    public List<ModLoadInfo> LoadOrder { get; } = new();
}

internal static class ModDiscovery
{
    public static DiscoveryResult Discover(string modsDir, Version loaderVersion, string? gameVersion)
    {
        var result = new DiscoveryResult();
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
        {
            return result;
        }

        string[] subdirs = Directory.GetDirectories(modsDir);
        Array.Sort(subdirs, StringComparer.OrdinalIgnoreCase);

        Dictionary<string, ModLoadInfo> byId = new(StringComparer.OrdinalIgnoreCase);
        List<ModLoadInfo> candidates = new();

        foreach (string dir in subdirs)
        {
            string folderName = Path.GetFileName(dir);
            string manifestPath = Path.Combine(dir, "mod.json");
            if (!File.Exists(manifestPath))
            {
                continue;
            }

            ModManifest manifest;
            try
            {
                string json = File.ReadAllText(manifestPath);
                manifest = JsonSerializer.Deserialize<ModManifest>(json, ManifestFile.ReadOptions)
                    ?? throw new InvalidDataException("mod.json desserializou como null.");
            }
            catch (Exception ex)
            {
                var broken = new ModManifest
                {
                    Id = $"invalid:{folderName}",
                    Name = folderName,
                    Enabled = false,
                    ModDirectory = dir,
                    ManifestPath = manifestPath
                };
                var info = new ModLoadInfo(broken, folderName, ModLoadStatus.Failed)
                {
                    ErrorMessage = $"Erro ao ler mod.json: {ex.Message}"
                };
                result.AllMods.Add(info);
                continue;
            }

            manifest.Id = manifest.Id?.Trim() ?? string.Empty;
            manifest.Name = manifest.Name?.Trim() ?? string.Empty;
            manifest.Version = string.IsNullOrWhiteSpace(manifest.Version) ? "1.0.0" : manifest.Version.Trim();
            manifest.Author = manifest.Author?.Trim() ?? string.Empty;
            manifest.Description = manifest.Description?.Trim() ?? string.Empty;
            manifest.EntryAssembly = manifest.EntryAssembly?.Trim() ?? string.Empty;
            manifest.Dependencies = NormalizeIdList(manifest.Dependencies);
            manifest.LoadAfter = NormalizeIdList(manifest.LoadAfter);
            manifest.ModDirectory = dir;
            manifest.ManifestPath = manifestPath;

            if (string.IsNullOrWhiteSpace(manifest.Id))
            {
                manifest.Id = $"invalid:{folderName}";
                var info = new ModLoadInfo(manifest, folderName, ModLoadStatus.Failed)
                {
                    ErrorMessage = "Campo obrigatório 'id' ausente em mod.json."
                };
                result.AllMods.Add(info);
                continue;
            }

            if (byId.ContainsKey(manifest.Id))
            {
                var info = new ModLoadInfo(manifest, folderName, ModLoadStatus.Failed)
                {
                    ErrorMessage = $"ID duplicado '{manifest.Id}' (já registrado em outra pasta)."
                };
                result.AllMods.Add(info);
                continue;
            }

            if (!manifest.Enabled)
            {
                var disabled = new ModLoadInfo(manifest, folderName, ModLoadStatus.Disabled);
                byId[manifest.Id] = disabled;
                result.AllMods.Add(disabled);
                continue;
            }

            if (string.IsNullOrWhiteSpace(manifest.EntryAssembly))
            {
                var info = new ModLoadInfo(manifest, folderName, ModLoadStatus.Failed)
                {
                    ErrorMessage = "Campo obrigatório 'entryAssembly' ausente em mod.json."
                };
                byId[manifest.Id] = info;
                result.AllMods.Add(info);
                continue;
            }

            string entryPath = Path.GetFullPath(Path.Combine(dir, manifest.EntryAssembly));
            if (!IsInsideDirectory(entryPath, dir))
            {
                var info = new ModLoadInfo(manifest, folderName, ModLoadStatus.Failed)
                {
                    ErrorMessage = $"'entryAssembly' deve apontar para um arquivo dentro da pasta do mod: {manifest.EntryAssembly}"
                };
                byId[manifest.Id] = info;
                result.AllMods.Add(info);
                continue;
            }

            if (!File.Exists(entryPath))
            {
                var info = new ModLoadInfo(manifest, folderName, ModLoadStatus.Failed)
                {
                    ErrorMessage = $"Assembly principal não encontrado: {manifest.EntryAssembly}"
                };
                byId[manifest.Id] = info;
                result.AllMods.Add(info);
                continue;
            }

            if (!VersionComparer.IsAtLeast(loaderVersion, manifest.MinLoaderVersion, out Version reqLoader))
            {
                var info = new ModLoadInfo(manifest, folderName, ModLoadStatus.Incompatible)
                {
                    ErrorMessage = $"Requer GoFootLoader >= {reqLoader} (atual: {VersionComparer.Normalize(loaderVersion)})."
                };
                byId[manifest.Id] = info;
                result.AllMods.Add(info);
                continue;
            }

            if (!VersionComparer.IsAtLeast(gameVersion, manifest.MinGameVersion, out Version actualGame, out Version reqGame))
            {
                var info = new ModLoadInfo(manifest, folderName, ModLoadStatus.Incompatible)
                {
                    ErrorMessage = $"Requer GoFoot >= {reqGame} (atual: {actualGame})."
                };
                byId[manifest.Id] = info;
                result.AllMods.Add(info);
                continue;
            }

            var runnable = new ModLoadInfo(manifest, folderName, ModLoadStatus.Pending)
            {
                WarningMessage = BuildTestedVersionWarning(gameVersion, manifest.TestedGameVersion)
            };
            byId[manifest.Id] = runnable;
            result.AllMods.Add(runnable);
            candidates.Add(runnable);
        }

        // Propaga falhas de dependências obrigatórias até atingir ponto fixo.
        HashSet<string> runnableIds = new(candidates.Select(c => c.Manifest.Id), StringComparer.OrdinalIgnoreCase);
        bool changed;
        do
        {
            changed = false;
            foreach (ModLoadInfo mod in candidates)
            {
                if (!runnableIds.Contains(mod.Manifest.Id))
                {
                    continue;
                }

                List<string> missing = new();
                foreach (string depId in mod.Manifest.Dependencies)
                {
                    if (!runnableIds.Contains(depId))
                    {
                        missing.Add(depId);
                    }
                }

                if (missing.Count > 0)
                {
                    mod.Status = ModLoadStatus.MissingDependency;
                    mod.MissingDependencies = missing;
                    mod.ErrorMessage = $"Dependência(s) ausente(s) ou inativa(s): {string.Join(", ", missing)}";
                    runnableIds.Remove(mod.Manifest.Id);
                    changed = true;
                }
            }
        }
        while (changed);

        List<ModLoadInfo> active = candidates.Where(c => runnableIds.Contains(c.Manifest.Id)).ToList();
        SortTopologically(active, result.LoadOrder);

        return result;
    }

    public static bool SetModEnabled(string manifestPath, bool enabled, out string? error)
        => ManifestFile.SetEnabled(manifestPath, enabled, out error);

    private static void SortTopologically(List<ModLoadInfo> active, List<ModLoadInfo> output)
    {
        Dictionary<string, ModLoadInfo> map = active.ToDictionary(m => m.Manifest.Id, StringComparer.OrdinalIgnoreCase);
        Dictionary<string, HashSet<string>> dependents = new(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, int> inDegree = new(StringComparer.OrdinalIgnoreCase);

        foreach (ModLoadInfo mod in active)
        {
            dependents[mod.Manifest.Id] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            inDegree[mod.Manifest.Id] = 0;
        }

        foreach (ModLoadInfo mod in active)
        {
            HashSet<string> mustPrecede = new(StringComparer.OrdinalIgnoreCase);
            foreach (string dep in mod.Manifest.Dependencies)
            {
                if (map.ContainsKey(dep) && !string.Equals(dep, mod.Manifest.Id, StringComparison.OrdinalIgnoreCase))
                {
                    mustPrecede.Add(dep);
                }
            }

            foreach (string after in mod.Manifest.LoadAfter)
            {
                if (map.ContainsKey(after) && !string.Equals(after, mod.Manifest.Id, StringComparison.OrdinalIgnoreCase))
                {
                    mustPrecede.Add(after);
                }
            }

            foreach (string prereq in mustPrecede)
            {
                if (dependents[prereq].Add(mod.Manifest.Id))
                {
                    inDegree[mod.Manifest.Id]++;
                }
            }
        }

        // Determinístico: entre nós prontos (inDegree == 0), escolhe sempre por ordem alfabética do ID.
        SortedSet<string> ready = new(StringComparer.OrdinalIgnoreCase);
        foreach (KeyValuePair<string, int> kvp in inDegree)
        {
            if (kvp.Value == 0)
            {
                ready.Add(kvp.Key);
            }
        }

        while (ready.Count > 0)
        {
            string nextId = ready.Min!;
            ready.Remove(nextId);
            output.Add(map[nextId]);

            foreach (string dependentId in dependents[nextId])
            {
                inDegree[dependentId]--;
                if (inDegree[dependentId] == 0)
                {
                    ready.Add(dependentId);
                }
            }
        }

        if (output.Count < active.Count)
        {
            HashSet<string> ordered = new(output.Select(m => m.Manifest.Id), StringComparer.OrdinalIgnoreCase);
            foreach (ModLoadInfo mod in active)
            {
                if (!ordered.Contains(mod.Manifest.Id))
                {
                    mod.Status = ModLoadStatus.Failed;
                    mod.ErrorMessage = "Dependência circular detectada em dependencies/loadAfter.";
                }
            }
        }
    }

    internal static bool IsInsideDirectory(string fullPath, string directory)
    {
        string root = Path.GetFullPath(directory);
        if (!root.EndsWith(Path.DirectorySeparatorChar))
        {
            root += Path.DirectorySeparatorChar;
        }
        return fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    internal static string? BuildTestedVersionWarning(string? gameVersion, string? testedGameVersion)
    {
        if (!VersionComparer.TryParse(gameVersion, out Version actual)
            || !VersionComparer.TryParse(testedGameVersion, out Version tested)
            || actual <= tested)
        {
            return null;
        }

        return $"Testado até GoFoot {tested.ToString(3)} (atual: {actual.ToString(3)}). Se algo falhar, aguarde uma atualização do mod.";
    }

    private static List<string> NormalizeIdList(List<string>? raw)
    {
        if (raw == null || raw.Count == 0)
        {
            return new List<string>();
        }

        List<string> result = new(raw.Count);
        HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (string item in raw)
        {
            string trimmed = item?.Trim() ?? string.Empty;
            if (!string.IsNullOrEmpty(trimmed) && seen.Add(trimmed))
            {
                result.Add(trimmed);
            }
        }
        return result;
    }
}
