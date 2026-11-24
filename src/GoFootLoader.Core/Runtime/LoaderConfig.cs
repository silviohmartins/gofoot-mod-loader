using System.Text.Json;
using System.Text.Json.Serialization;
using GoFootLoader.Api;

namespace GoFootLoader.Runtime;

public sealed class LoaderConfig
{
    public const string DefaultGameExePath = @"C:\Program Files (x86)\Steam\steamapps\common\Gofoot Playtest\Gofoot.exe";
    public const string DefaultSteamAppId = "5314620";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("modsDir")]
    public string ModsDir { get; set; } = "mods";

    [JsonPropertyName("logLevel")]
    public string LogLevel { get; set; } = "Info";

    [JsonPropertyName("safeMode")]
    public bool SafeMode { get; set; }

    [JsonPropertyName("safeModeHoldShift")]
    public bool SafeModeHoldShift { get; set; } = true;

    [JsonPropertyName("enableLegacyMods")]
    public bool EnableLegacyMods { get; set; } = true;

    [JsonPropertyName("showMainMenuButton")]
    public bool ShowMainMenuButton { get; set; } = true;

    [JsonPropertyName("showStartupToast")]
    public bool ShowStartupToast { get; set; } = true;

    [JsonPropertyName("gameExePath")]
    public string GameExePath { get; set; } = DefaultGameExePath;

    [JsonPropertyName("steamAppId")]
    public string SteamAppId { get; set; } = DefaultSteamAppId;

    [JsonIgnore]
    public string ConfigPath { get; private set; } = string.Empty;

    /// <summary>
    /// Preenchido quando loader.json existe mas não pôde ser lido. Nesse caso a configuração padrão
    /// é usada apenas em memória e o arquivo do usuário é preservado intacto.
    /// </summary>
    [JsonIgnore]
    public string? LoadError { get; private set; }

    public LogLevel ParsedLogLevel =>
        Enum.TryParse<LogLevel>(LogLevel, ignoreCase: true, out LogLevel level)
            ? level
            : Api.LogLevel.Info;

    public string ResolveModsDirectory(string loaderDir)
    {
        string? envOverride = Environment.GetEnvironmentVariable("GOFOOT_LOADER_MODS_DIR");
        string raw = !string.IsNullOrWhiteSpace(envOverride)
            ? envOverride.Trim()
            : string.IsNullOrWhiteSpace(ModsDir) ? "mods" : ModsDir.Trim();

        return Path.IsPathRooted(raw)
            ? Path.GetFullPath(raw)
            : Path.GetFullPath(Path.Combine(loaderDir, raw));
    }

    public static LoaderConfig LoadOrCreate(string loaderDir, Action<string>? warn = null)
    {
        string path = Path.Combine(loaderDir, "loader.json");

        if (!File.Exists(path))
        {
            var created = new LoaderConfig { ConfigPath = path };
            created.TrySave(warn);
            return created;
        }

        string error;
        try
        {
            string json = File.ReadAllText(path);
            LoaderConfig? loaded = JsonSerializer.Deserialize<LoaderConfig>(json, JsonOptions);
            if (loaded != null)
            {
                loaded.ConfigPath = path;
                return loaded;
            }
            error = "conteúdo vazio ou nulo";
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        // Nunca sobrescreve um loader.json existente: o usuário pode corrigir o erro de sintaxe
        // sem perder as configurações. ConfigPath vazio impede qualquer TrySave posterior.
        warn?.Invoke($"Falha ao ler {path}; usando configuração padrão apenas nesta sessão (arquivo preservado). ({error})");
        return new LoaderConfig { LoadError = error };
    }

    public bool TrySave(Action<string>? warn = null)
    {
        if (string.IsNullOrWhiteSpace(ConfigPath))
        {
            return false;
        }

        try
        {
            string? dir = Path.GetDirectoryName(ConfigPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string json = JsonSerializer.Serialize(this, JsonOptions);
            File.WriteAllText(ConfigPath, json + Environment.NewLine);
            return true;
        }
        catch (Exception ex)
        {
            warn?.Invoke($"Falha ao salvar {ConfigPath}: {ex.Message}");
            return false;
        }
    }
}
