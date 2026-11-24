using System.Reflection;
using HarmonyLib;

namespace GoFootLoader.Runtime;

/// <summary>
/// Captura todos os patches de um Harmony ID para poder removê-los (UnpatchAll) e reaplicá-los
/// depois com a mesma prioridade/before/after. Usado para suspender mods offline em sessões online.
/// </summary>
internal sealed class HarmonyPatchSnapshot
{
    private enum PatchKind
    {
        Prefix,
        Postfix,
        Transpiler,
        Finalizer
    }

    private sealed record Entry(MethodBase Original, PatchKind Kind, MethodInfo PatchMethod, int Priority, string[] Before, string[] After, bool Debug);

    private readonly List<Entry> _entries;

    private HarmonyPatchSnapshot(List<Entry> entries)
    {
        _entries = entries;
    }

    public int PatchCount => _entries.Count;

    public int MethodCount => _entries.Select(e => e.Original).Distinct().Count();

    public HarmonyPatchSnapshot Merge(HarmonyPatchSnapshot other)
    {
        var merged = new List<Entry>(_entries);
        foreach (Entry e in other._entries)
        {
            if (!merged.Any(m => m.Original == e.Original && m.Kind == e.Kind && m.PatchMethod == e.PatchMethod))
            {
                merged.Add(e);
            }
        }
        return new HarmonyPatchSnapshot(merged);
    }

    public static HarmonyPatchSnapshot Capture(Harmony harmony)
    {
        var entries = new List<Entry>();
        foreach (MethodBase original in harmony.GetPatchedMethods().ToList())
        {
            Patches? info = Harmony.GetPatchInfo(original);
            if (info == null)
            {
                continue;
            }

            Add(entries, original, PatchKind.Prefix, info.Prefixes, harmony.Id);
            Add(entries, original, PatchKind.Postfix, info.Postfixes, harmony.Id);
            Add(entries, original, PatchKind.Transpiler, info.Transpilers, harmony.Id);
            Add(entries, original, PatchKind.Finalizer, info.Finalizers, harmony.Id);
        }

        return new HarmonyPatchSnapshot(entries);
    }

    /// <summary>
    /// Reaplica os patches capturados. Retorna as mensagens de erro dos patches que falharam.
    /// </summary>
    public List<string> Restore(Harmony harmony)
    {
        var errors = new List<string>();

        // Um Patch() por entrada: Harmony.Patch aceita só um método por tipo (prefix/postfix/...) por chamada.
        foreach (Entry e in _entries)
        {
            try
            {
                var hm = new HarmonyMethod(e.PatchMethod, e.Priority, e.Before, e.After, e.Debug);
                harmony.Patch(
                    e.Original,
                    prefix: e.Kind == PatchKind.Prefix ? hm : null,
                    postfix: e.Kind == PatchKind.Postfix ? hm : null,
                    transpiler: e.Kind == PatchKind.Transpiler ? hm : null,
                    finalizer: e.Kind == PatchKind.Finalizer ? hm : null);
            }
            catch (Exception ex)
            {
                errors.Add($"{e.Kind} {e.PatchMethod.DeclaringType?.FullName}.{e.PatchMethod.Name} -> " +
                           $"{e.Original.DeclaringType?.FullName}.{e.Original.Name}: {ex.Message}");
            }
        }

        return errors;
    }

    private static void Add(List<Entry> entries, MethodBase original, PatchKind kind, IEnumerable<Patch> patches, string ownerId)
    {
        foreach (Patch p in patches.OrderBy(p => p.index))
        {
            if (!string.Equals(p.owner, ownerId, StringComparison.Ordinal) || p.PatchMethod == null)
            {
                continue;
            }

            entries.Add(new Entry(original, kind, p.PatchMethod, p.priority, p.before, p.after, p.debug));
        }
    }
}
