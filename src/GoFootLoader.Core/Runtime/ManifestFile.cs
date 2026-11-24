using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using GoFootLoader.Api;

namespace GoFootLoader.Runtime;

/// <summary>
/// Leitura/escrita de mod.json compartilhada entre Core e Launcher (o Launcher compila este arquivo via link,
/// pois não pode referenciar GoFootLoader.Core, que depende dos assemblies do jogo).
/// </summary>
public static class ManifestFile
{
    public const string FileName = "mod.json";

    public static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>
    /// Escrita legível: mantém acentos (ç, ã...) em vez de ç.
    /// </summary>
    public static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ModManifest? Read(string manifestPath)
    {
        return JsonSerializer.Deserialize<ModManifest>(File.ReadAllText(manifestPath), ReadOptions);
    }

    /// <summary>
    /// Lê apenas o campo "id" (null se ausente ou inválido).
    /// </summary>
    public static string? ReadId(string manifestPath)
    {
        JsonNode? root = JsonNode.Parse(File.ReadAllText(manifestPath), documentOptions: DocumentOptions);
        return root is JsonObject obj && obj["id"] is JsonValue v && v.TryGetValue(out string? id) ? id?.Trim() : null;
    }

    /// <summary>
    /// Altera somente "enabled", preservando os demais campos (inclusive desconhecidos), com escrita atômica.
    /// Comentários do arquivo original não são preservados.
    /// </summary>
    public static bool SetEnabled(string manifestPath, bool enabled, out string? error)
    {
        error = null;
        try
        {
            if (string.IsNullOrWhiteSpace(manifestPath) || !File.Exists(manifestPath))
            {
                error = "mod.json não encontrado.";
                return false;
            }

            JsonNode? root = JsonNode.Parse(File.ReadAllText(manifestPath), documentOptions: DocumentOptions);
            if (root is not JsonObject obj)
            {
                error = "Formato inválido de mod.json.";
                return false;
            }

            obj["enabled"] = enabled;
            WriteAtomic(manifestPath, obj.ToJsonString(WriteOptions) + Environment.NewLine);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public static void WriteAtomic(string path, string contents)
    {
        string tempPath = path + ".tmp";
        File.WriteAllText(tempPath, contents);
        File.Move(tempPath, path, overwrite: true);
    }
}
