extern alias launcher;

using System.Text.Json;
using GoFootLoader.Api;
using GoFootLoader.Runtime;
using Xunit;
using LauncherProgram = launcher::GoFootLoader.Launcher.Program;
using LauncherConfig = launcher::GoFootLoader.Runtime.LoaderConfig;
using SteamLocator = launcher::GoFootLoader.Launcher.SteamLocator;

namespace GoFootLoader.Tests;

public sealed class LauncherAndDiscoveryHardeningTests : IDisposable
{
    private readonly string _tempDir;

    public LauncherAndDiscoveryHardeningTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "GoFootLoaderHard_" + Guid.NewGuid().ToString("N"));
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

    private string WriteMod(string folder, object manifest, string? dllName = null)
    {
        string dir = Path.Combine(_tempDir, "mods", folder);
        Directory.CreateDirectory(dir);
        if (dllName != null)
        {
            File.WriteAllBytes(Path.Combine(dir, dllName), Array.Empty<byte>());
        }
        string path = Path.Combine(dir, "mod.json");
        File.WriteAllText(path, JsonSerializer.Serialize(manifest));
        return path;
    }

    [Fact]
    public void Launcher_ParsesSteamLaunchWrapperKeepingGameArgs()
    {
        var cfg = new LauncherConfig();
        string[] args = { "--launch", "\"C:\\Games\\Gofoot.exe\"", "-windowed", "--foo=bar" };

        var parsed = LauncherProgram.ParseArguments(args, _tempDir, cfg);

        Assert.True(parsed.LaunchWrapper);
        Assert.Equal(@"C:\Games\Gofoot.exe", parsed.LaunchExe);
        Assert.Equal(new[] { "-windowed", "--foo=bar" }, parsed.LaunchArgs);
    }

    [Fact]
    public void Launcher_ParsesPathOptionsInBothForms()
    {
        var cfg = new LauncherConfig();
        string[] args = { "--mods-dir", "outros-mods", "--core=custom\\Core.dll", "--no-mods" };

        var parsed = LauncherProgram.ParseArguments(args, _tempDir, cfg);

        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "outros-mods")), parsed.ModsDir);
        Assert.Equal(parsed.ModsDir, parsed.ModsDirOverride);
        Assert.Equal(Path.GetFullPath(Path.Combine(_tempDir, "custom", "Core.dll")), parsed.CoreDllPath);
        Assert.True(parsed.NoMods);
        Assert.False(parsed.LaunchWrapper);
    }

    [Fact]
    public void Discover_RejectsEntryAssemblyOutsideModFolder()
    {
        File.WriteAllBytes(Path.Combine(_tempDir, "evil.dll"), Array.Empty<byte>());
        WriteMod("escape", new { id = "escape.mod", entryAssembly = "..\\..\\evil.dll" });

        DiscoveryResult res = ModDiscovery.Discover(Path.Combine(_tempDir, "mods"), new Version(1, 0, 0), "0.4.1");

        Assert.Empty(res.LoadOrder);
        ModLoadInfo info = res.AllMods.Single();
        Assert.Equal(ModLoadStatus.Failed, info.Status);
        Assert.Contains("dentro da pasta do mod", info.ErrorMessage);
    }

    [Fact]
    public void Discover_MarksRunnableModsAsPendingAndWarnsAboutNewerGame()
    {
        WriteMod("old", new { id = "old.mod", entryAssembly = "old.dll", testedGameVersion = "0.4.0" }, "old.dll");
        WriteMod("fresh", new { id = "fresh.mod", entryAssembly = "fresh.dll", testedGameVersion = "0.4.1" }, "fresh.dll");

        DiscoveryResult res = ModDiscovery.Discover(Path.Combine(_tempDir, "mods"), new Version(1, 0, 0), "0.4.1");

        Assert.Equal(2, res.LoadOrder.Count);
        Assert.All(res.LoadOrder, m => Assert.Equal(ModLoadStatus.Pending, m.Status));
        Assert.Contains("0.4.0", res.AllMods.Single(m => m.Manifest.Id == "old.mod").WarningMessage);
        Assert.Null(res.AllMods.Single(m => m.Manifest.Id == "fresh.mod").WarningMessage);
    }

    [Fact]
    public void ManifestFile_SetEnabledKeepsAccentsReadable()
    {
        string path = WriteMod("acento", new { id = "acento.mod", name = "Numeração da Camisa", entryAssembly = "a.dll" });

        Assert.True(ManifestFile.SetEnabled(path, false, out string? error), error);

        string text = File.ReadAllText(path);
        Assert.Contains("Numeração da Camisa", text);
        Assert.DoesNotContain("\\u00E7", text, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public void SteamLocator_FindsGameThroughAppManifest()
    {
        string library = Path.Combine(_tempDir, "SteamLibrary");
        string gameDir = Path.Combine(library, "steamapps", "common", "Gofoot Playtest");
        Directory.CreateDirectory(gameDir);
        File.WriteAllBytes(Path.Combine(gameDir, "Gofoot.exe"), Array.Empty<byte>());
        File.WriteAllText(
            Path.Combine(library, "steamapps", "appmanifest_5314620.acf"),
            "\"AppState\"\n{\n\t\"appid\"\t\t\"5314620\"\n\t\"installdir\"\t\t\"Gofoot Playtest\"\n}\n");

        string? exe = SteamLocator.FindInLibrary(library, "5314620", "Gofoot.exe");

        Assert.Equal(Path.Combine(gameDir, "Gofoot.exe"), exe);
        Assert.Null(SteamLocator.FindInLibrary(library, "999", "Gofoot.exe"));
    }

    [Fact]
    public void SteamLocator_ReadsExtraLibrariesFromVdf()
    {
        string steam = Path.Combine(_tempDir, "Steam");
        Directory.CreateDirectory(Path.Combine(steam, "steamapps"));
        string extra = Path.Combine(_tempDir, "Extra Lib");
        File.WriteAllText(
            Path.Combine(steam, "steamapps", "libraryfolders.vdf"),
            "\"libraryfolders\"\n{\n\t\"1\"\n\t{\n\t\t\"path\"\t\t\"" + extra.Replace("\\", "\\\\") + "\"\n\t}\n}\n");

        List<string> libs = SteamLocator.GetLibraryFolders(steam).ToList();

        Assert.Equal(new[] { Path.GetFullPath(steam), Path.GetFullPath(extra) }, libs);
    }
}
