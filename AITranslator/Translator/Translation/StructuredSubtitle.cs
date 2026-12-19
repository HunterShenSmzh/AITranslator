using AITranslator.Exceptions;
using AITranslator.Translator.TranslateData;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System.Text.Json;

namespace AITranslator.Translator.Translation;

internal sealed class InvalidSubtitleReplyException(string message) : KnownException(message);

internal static class StructuredSubtitle
{
    internal const string InvalidLayout = "返回的字幕编号或行数不匹配，或译文行包含额外换行。";
    internal const string Instruction =
        "Translate each lines item’s text to the target language specified by the translation task. " +
        "Return only one JSON object with the same cue_id and line numbers, in order; replace only each text value. " +
        "Never merge, split, reorder or omit lines. Do not put line breaks inside strings.";

    internal static string[] Split(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    internal static string Input(int id, string[] lines) =>
        new JObject { ["cue_id"] = id, ["lines"] = new JArray(lines.Select((text, i) => new JObject { ["line"] = i + 1, ["text"] = text })) }.ToString(Formatting.None);

    internal static JObject Format() => JObject.Parse("""
        {"type":"json_schema","json_schema":{"name":"subtitle_cue","strict":true,"schema":{
          "type":"object","additionalProperties":false,"required":["cue_id","lines"],
          "properties":{"cue_id":{"type":"integer"},"lines":{"type":"array","items":{"type":"object","additionalProperties":false,"required":["line","text"],
            "properties":{"line":{"type":"integer"},"text":{"type":"string"}}}}}
        }}}
        """);

    internal static string Decode(string json, int id, int count)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var value = doc.RootElement;
            if (value.ValueKind == JsonValueKind.Object && value.EnumerateObject().Count() == 2
                && ReadInt(value, "cue_id", id) && value.TryGetProperty("lines", out var lines)
                && lines.ValueKind == JsonValueKind.Array && lines.GetArrayLength() == count)
            {
                var translated = new List<string>();
                foreach (var line in lines.EnumerateArray())
                {
                    if (line.ValueKind != JsonValueKind.Object || line.EnumerateObject().Count() != 2
                        || !ReadInt(line, "line", translated.Count + 1) || !line.TryGetProperty("text", out var text)
                        || text.ValueKind != JsonValueKind.String || text.GetString() is not { } str
                        || string.IsNullOrWhiteSpace(str) || str.IndexOfAny(['\r','\n','\u0085','\u2028','\u2029']) >= 0)
                        throw new InvalidSubtitleReplyException(InvalidLayout);
                    translated.Add(str);
                }
                return string.Join('\n', translated);
            }
        }
        catch (System.Text.Json.JsonException) { }
        throw new InvalidSubtitleReplyException(InvalidLayout);
    }

    private static bool ReadInt(JsonElement value, string key, int expected) =>
        value.TryGetProperty(key, out var id) && id.ValueKind == JsonValueKind.Number
        && id.TryGetInt32(out int actual) && actual == expected;

    internal readonly record struct Result(bool Success, string Text, string? Error);

    internal static Result Translate(int id, string[] lines, string original, Func<bool, string> request,
        Func<string, string?> verify, Action<string> onRetry)
    {
        Result TranslateOnce(bool retry)
        {
            try
            {
                var text = Decode(request(retry), id, lines.Length);
                var error = verify(text);
                return new(error is null, text, error);
            }
            catch (InvalidSubtitleReplyException ex)
            {
                // Keep failed files valid SRT so they can be edited or manually merged.
                return new(false, original, ex.Message);
            }
        }

        var answer = TranslateOnce(false);
        if (answer.Success) return answer;
        onRetry(answer.Error!);
        return TranslateOnce(true);
    }

    internal static Dictionary<int, SrtData> Merge(Dictionary<int, SrtData> source,
        Dictionary<int, SrtData> successful, Dictionary<int, SrtData> failed)
    {
        var merged = new Dictionary<int, SrtData>();
        foreach (var (id, original) in source)
        {
            var cue = original.Clone();
            if (successful.TryGetValue(id, out var translated) || failed.TryGetValue(id, out translated))
                cue.Text = translated.Text;
            merged.Add(id, cue);
        }
        return merged;
    }
}
