using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace GoFootLoader.Launcher;

/// <summary>
/// Localiza a instalação de um jogo Steam pelo AppID: lê SteamPath no registro, percorre as bibliotecas
/// de steamapps/libraryfolders.vdf e usa o "installdir" de appmanifest_&lt;appid&gt;.acf.
/// </summary>
internal static class SteamLocator
{
    private static readonly Regex PathEntry = new("\"path\"\\s+\"(?<v>[^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex InstallDirEntry = new("\"installdir\"\\s+\"(?<v>[^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static string? FindGameExecutable(string appId, string exeName)
    {
        try
        {
            string? steamPath = GetSteamPath();
            if (string.IsNullOrWhiteSpace(steamPath))
            {
                return null;
            }

            foreach (string library in GetLibraryFolders(steamPath))
            {
                string? exe = FindInLibrary(library, appId, exeName);
                if (exe != null)
                {
                    return exe;
                }
            }
        }
        catch
        {
        }
        return null;
    }

    internal static string? FindInLibrary(string library, string appId, string exeName)
    {
        string manifest = Path.Combine(library, "steamapps", $"appmanifest_{appId}.acf");
        if (!File.Exists(manifest))
        {
            return null;
        }

        Match m = InstallDirEntry.Match(File.ReadAllText(manifest));
        if (!m.Success)
        {
            return null;
        }

        string exe = Path.Combine(library, "steamapps", "common", Unescape(m.Groups["v"].Value), exeName);
        return File.Exists(exe) ? exe : null;
    }

    internal static IEnumerable<string> GetLibraryFolders(string steamPath)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string main = Path.GetFullPath(steamPath);
        if (seen.Add(main))
        {
            yield return main;
        }

        string vdf = Path.Combine(main, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf))
        {
            yield break;
        }

        foreach (Match m in PathEntry.Matches(File.ReadAllText(vdf)))
        {
            string lib = Path.GetFullPath(Unescape(m.Groups["v"].Value));
            if (seen.Add(lib))
            {
                yield return lib;
            }
        }
    }

    private static string? GetSteamPath()
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        string? path = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string;
        if (string.IsNullOrWhiteSpace(path))
        {
            path = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string;
        }
        return path;
    }

    // Arquivos VDF escapam barras invertidas ("D:\\SteamLibrary").
    private static string Unescape(string raw) => raw.Replace("\\\\", "\\");
}
