using System.Text.Json.Serialization;

namespace GoFootLoader.Api;

/// <summary>
/// Metadados lidos de <c>mods/&lt;pasta&gt;/mod.json</c>.
/// </summary>
public sealed class ModManifest
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("version")]
    public string Version { get; set; } = "1.0.0";

    [JsonPropertyName("author")]
    public string Author { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string Description { get; set; } = string.Empty;

    [JsonPropertyName("entryAssembly")]
    public string EntryAssembly { get; set; } = string.Empty;

    [JsonPropertyName("minLoaderVersion")]
    public string? MinLoaderVersion { get; set; }

    [JsonPropertyName("minGameVersion")]
    public string? MinGameVersion { get; set; }

    /// <summary>
    /// Opcional: última versão do GoFoot em que o mod foi testado. Versões mais novas do jogo
    /// carregam o mod normalmente, mas exibem um aviso (patches podem ter quebrado com o update).
    /// </summary>
    [JsonPropertyName("testedGameVersion")]
    public string? TestedGameVersion { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("allowOnline")]
    public bool AllowOnline { get; set; }

    [JsonPropertyName("dependencies")]
    public List<string> Dependencies { get; set; } = new();

    [JsonPropertyName("loadAfter")]
    public List<string> LoadAfter { get; set; } = new();

    [JsonIgnore]
    public string ModDirectory { get; internal set; } = string.Empty;

    [JsonIgnore]
    public string ManifestPath { get; internal set; } = string.Empty;

    [JsonIgnore]
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? Id : Name;
}
