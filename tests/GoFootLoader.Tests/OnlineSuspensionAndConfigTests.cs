using System.Runtime.CompilerServices;
using GoFootLoader.Runtime;
using HarmonyLib;
using Xunit;

namespace GoFootLoader.Tests;

public sealed class OnlineSuspensionAndConfigTests : IDisposable
{
    private readonly string _tempDir;

    public OnlineSuspensionAndConfigTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GoFootLoaderSusp_" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void LoaderConfig_CorruptedFileIsPreservedAndDefaultsUsedInMemory()
    {
        string path = Path.Combine(_tempDir, "loader.json");
        const string broken = "{ \"safeMode\": true, \"gameExePath\": \"X:\\\\custom\\\\Gofoot.exe\" ,,, ";
        File.WriteAllText(path, broken);
        var warnings = new List<string>();

        LoaderConfig cfg = LoaderConfig.LoadOrCreate(_tempDir, warnings.Add);

        Assert.Equal(broken, File.ReadAllText(path));
        Assert.NotNull(cfg.LoadError);
        Assert.Single(warnings);
        Assert.False(cfg.TrySave());
        Assert.Equal(broken, File.ReadAllText(path));
    }

    [Fact]
    public void LoaderConfig_ValidFileIsLoadedWithoutError()
    {
        File.WriteAllText(Path.Combine(_tempDir, "loader.json"), "{ \"safeMode\": true, // comentário\n }");

        LoaderConfig cfg = LoaderConfig.LoadOrCreate(_tempDir);

        Assert.True(cfg.SafeMode);
        Assert.Null(cfg.LoadError);
    }

    [Fact]
    public void HarmonyPatchSnapshot_SuspendsAndRestoresOnlyOwnPatches()
    {
        var modHarmony = new Harmony("test.mod." + Guid.NewGuid().ToString("N"));
        var otherHarmony = new Harmony("test.other." + Guid.NewGuid().ToString("N"));
        var target = AccessTools.Method(typeof(PatchTarget), nameof(PatchTarget.Value));
        var addTen = AccessTools.Method(typeof(PatchTarget), nameof(PatchTarget.AddTenPostfix));
        var double_ = AccessTools.Method(typeof(PatchTarget), nameof(PatchTarget.DoublePostfix));

        try
        {
            modHarmony.Patch(target, postfix: new HarmonyMethod(addTen, priority: Priority.High));
            otherHarmony.Patch(target, postfix: new HarmonyMethod(double_, priority: Priority.Low));
            Assert.Equal(22, PatchTarget.Value()); // (1 + 10) * 2

            HarmonyPatchSnapshot snapshot = HarmonyPatchSnapshot.Capture(modHarmony);
            Assert.Equal(1, snapshot.PatchCount);

            modHarmony.UnpatchAll(modHarmony.Id);
            Assert.Equal(2, PatchTarget.Value()); // patch de outro dono continua

            List<string> errors = snapshot.Restore(modHarmony);
            Assert.Empty(errors);
            Assert.Equal(22, PatchTarget.Value()); // prioridade preservada
        }
        finally
        {
            modHarmony.UnpatchAll(modHarmony.Id);
            otherHarmony.UnpatchAll(otherHarmony.Id);
        }
    }

    public static class PatchTarget
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Value() => 1;

        public static void AddTenPostfix(ref int __result) => __result += 10;

        public static void DoublePostfix(ref int __result) => __result *= 2;
    }
}
