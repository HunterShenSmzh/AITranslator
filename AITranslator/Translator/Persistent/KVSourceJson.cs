using System.IO;
using System.Text.Json;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AITranslator.Translator.Persistent;

/// <summary>
/// MTool's reserved metadata is not a translation row. Keep its JSON token opaque and
/// preserve source key order; only ordinary entries use the existing string conversion.
/// </summary>
public sealed class KVSourceJson
{
    private const string MetadataPrefix = "MTool_Meta_DO_NOT_REMOVE";
    private readonly JObject _source = new();
    public Dictionary<string, string> Text { get; } = new(StringComparer.Ordinal);

    public static bool IsMetadata(string key) => key.StartsWith(MetadataPrefix, StringComparison.Ordinal);

    private static KVSourceJson Parse(string json, bool captureSource)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip
            });
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                throw new JsonReaderException("Expected a JSON object.");
            var result = new KVSourceJson();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                string key = property.Name;
                if (IsMetadata(key))
                {
                    // Raw JSON avoids converting dates, large integers or precise decimals.
                    // The source parser has already validated this token.
                    if (captureSource) result._source[key] = new JRaw(property.Value.GetRawText());
                    continue;
                }

                string value = property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()!
                    : JsonConvert.DeserializeObject<string>(property.Value.GetRawText())!;
                result.Text[key] = value;
                if (captureSource) result._source[key] = new JValue(value);
            }
            return result;
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new JsonReaderException("Invalid KV JSON.", ex);
        }
    }

    public static KVSourceJson Load(string path) => JsonPersister.Load(path, json => Parse(json, true));
    public void Save(string path) => JsonPersister.Save(_source, path);

    public static Dictionary<string, string> LoadText(string path) =>
        JsonPersister.Load(path, json => Parse(json, false).Text);

    public static Dictionary<string, string> ReadText(string path) => Parse(File.ReadAllText(path), false).Text;

    public void SaveMerged(string path, Dictionary<string, string> successful, Dictionary<string, string> failed)
    {
        var merged = new JObject();
        foreach (var property in _source.Properties())
        {
            string key = property.Name;
            if (IsMetadata(key))
                merged[key] = property.Value.DeepClone();
            else if (successful.TryGetValue(key, out var ok))
                merged[key] = new JValue(ok);
            else if (failed.TryGetValue(key, out var bad))
                merged[key] = new JValue(bad);
        }
        JsonPersister.Save(merged, path);
    }
}
