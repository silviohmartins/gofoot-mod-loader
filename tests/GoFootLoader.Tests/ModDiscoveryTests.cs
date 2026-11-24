using System.Text.Json;
using System.Text.Json.Nodes;
using GoFootLoader.Api;
using GoFootLoader.Runtime;
using Xunit;

namespace GoFootLoader.Tests;

public sealed class ModDiscoveryTests : IDisposable
{
    private readonly string _tempDir;

    public ModDiscoveryTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GoFootLoaderTests_" + Guid.NewGuid().ToString("N"));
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

    private string CreateFakeMod(
        string folder,
        string id,
        bool enabled = true,
        string? minLoader = "1.0.0",
        string? minGame = "0.3.0",
        string[]? deps = null,
        string[]? loadAfter = null,
        bool createDll = true,
        Dictionary<string, object>? extraFields = null)
    {
        string modDir = Path.Combine(_tempDir, folder);
        Directory.CreateDirectory(modDir);

        string dllName = $"{folder}.dll";
        if (createDll)
        {
            File.WriteAllBytes(Path.Combine(modDir, dllName), Array.Empty<byte>());
        }

        var payload = new Dictionary<string, object?>
        {
            ["id"] = id,
            ["name"] = $"Mod {id}",
            ["version"] = "1.0.0",
            ["author"] = "Test",
            ["entryAssembly"] = dllName,
            ["minLoaderVersion"] = minLoader,
            ["minGameVersion"] = minGame,
            ["enabled"] = enabled,
            ["allowOnline"] = false,
            ["dependencies"] = deps ?? Array.Empty<string>(),
            ["loadAfter"] = loadAfter ?? Array.Empty<string>()
        };

        if (extraFields != null)
        {
            foreach (KeyValuePair<string, object> kv in extraFields)
            {
                payload[kv.Key] = kv.Value;
            }
        }

        string manifestPath = Path.Combine(modDir, "mod.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
        return manifestPath;
    }

    [Fact]
    public void Discover_SortsByDependenciesAndLoadAfterDeterministically()
    {
        CreateFakeMod("mod-c", "c", deps: new[] { "b" });
        CreateFakeMod("mod-b", "b", loadAfter: new[] { "a", "non-existent-optional" });
        CreateFakeMod("mod-a", "a");

        DiscoveryResult res = ModDiscovery.Discover(_tempDir, new Version(1, 0, 0), "0.3.2.0");

        Assert.Equal(3, res.LoadOrder.Count);
        Assert.Equal(new[] { "a", "b", "c" }, res.LoadOrder.Select(m => m.Manifest.Id).ToArray());
    }

    [Fact]
    public void Discover_PropagatesMissingAndDisabledDependencies()
    {
        CreateFakeMod("base", "base.lib", enabled: false);
        CreateFakeMod("mid", "mid.mod", deps: new[] { "base.lib" });
        CreateFakeMod("top", "top.mod", deps: new[] { "mid.mod" });
        CreateFakeMod("ok", "ok.mod");

        DiscoveryResult res = ModDiscovery.Discover(_tempDir, new Version(1, 0, 0), "0.3.2.0");

        Assert.Single(res.LoadOrder);
        Assert.Equal("ok.mod", res.LoadOrder[0].Manifest.Id);
        Assert.Equal(ModLoadStatus.Disabled, res.AllMods.Single(m => m.Manifest.Id == "base.lib").Status);
        Assert.Equal(ModLoadStatus.MissingDependency, res.AllMods.Single(m => m.Manifest.Id == "mid.mod").Status);
        Assert.Equal(ModLoadStatus.MissingDependency, res.AllMods.Single(m => m.Manifest.Id == "top.mod").Status);
    }

    [Fact]
    public void Discover_DetectsCircularDependenciesWithoutBreakingAcyclicMods()
    {
        CreateFakeMod("alpha", "alpha", deps: new[] { "beta" });
        CreateFakeMod("beta", "beta", deps: new[] { "alpha" });
        CreateFakeMod("clean", "clean");

        DiscoveryResult res = ModDiscovery.Discover(_tempDir, new Version(1, 0, 0), "0.3.2.0");

        Assert.Single(res.LoadOrder);
        Assert.Equal("clean", res.LoadOrder[0].Manifest.Id);
        Assert.Equal(ModLoadStatus.Failed, res.AllMods.Single(m => m.Manifest.Id == "alpha").Status);
        Assert.Equal(ModLoadStatus.Failed, res.AllMods.Single(m => m.Manifest.Id == "beta").Status);
    }

    [Fact]
    public void Discover_EnforcesMinLoaderAndMinGameVersions()
    {
        CreateFakeMod("too-new-loader", "new.loader", minLoader: "2.0.0", minGame: "0.3.0");
        CreateFakeMod("too-new-game", "new.game", minLoader: "1.0.0", minGame: "0.4.0");
        CreateFakeMod("compatible", "ok.ver", minLoader: "1.0.0", minGame: "0.3.2");

        DiscoveryResult res = ModDiscovery.Discover(_tempDir, new Version(1, 0, 0), "0.3.2.0");

        Assert.Single(res.LoadOrder);
        Assert.Equal("ok.ver", res.LoadOrder[0].Manifest.Id);
        Assert.Equal(ModLoadStatus.Incompatible, res.AllMods.Single(m => m.Manifest.Id == "new.loader").Status);
        Assert.Equal(ModLoadStatus.Incompatible, res.AllMods.Single(m => m.Manifest.Id == "new.game").Status);
    }

    [Fact]
    public void Discover_HandlesDuplicateIdsMissingDllAndBrokenJson()
    {
        CreateFakeMod("a-first", "dup.id");
        CreateFakeMod("b-second", "dup.id");
        CreateFakeMod("missing-dll", "no.dll", createDll: false);

        string brokenDir = Path.Combine(_tempDir, "broken-json");
        Directory.CreateDirectory(brokenDir);
        File.WriteAllText(Path.Combine(brokenDir, "mod.json"), "{ invalid json");

        DiscoveryResult res = ModDiscovery.Discover(_tempDir, new Version(1, 0, 0), "0.3.2.0");

        Assert.Single(res.LoadOrder);
        Assert.Equal("dup.id", res.LoadOrder[0].Manifest.Id);
        Assert.Equal("a-first", res.LoadOrder[0].FolderName);
        Assert.Equal(ModLoadStatus.Failed, res.AllMods.Single(m => m.FolderName == "b-second").Status);
        Assert.Equal(ModLoadStatus.Failed, res.AllMods.Single(m => m.Manifest.Id == "no.dll").Status);
        Assert.Equal(ModLoadStatus.Failed, res.AllMods.Single(m => m.FolderName == "broken-json").Status);
    }

    [Fact]
    public void SetModEnabled_UpdatesOnlyEnabledAndPreservesCustomFields()
    {
        string path = CreateFakeMod(
            "custom",
            "com.test.custom",
            enabled: true,
            extraFields: new Dictionary<string, object> { ["customSetting"] = "keep-me" });

        bool ok = ModDiscovery.SetModEnabled(path, false, out string? error);

        Assert.True(ok, error);
        JsonObject? obj = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        Assert.NotNull(obj);
        Assert.False(obj!["enabled"]!.GetValue<bool>());
        Assert.Equal("keep-me", obj["customSetting"]!.GetValue<string>());
    }
}
