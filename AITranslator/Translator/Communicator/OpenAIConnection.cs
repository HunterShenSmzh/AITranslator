using System.Net;
using AITranslator.Exceptions;
using AITranslator.Translator.Translation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AITranslator.Translator.Communicator;

internal static class OpenAIConnection
{
    private const string ChatPath = "/chat/completions";
    private const string InvalidUrl = "请输入有效的 HTTP 或 HTTPS 地址（不要在链接内填写用户名或密码）。";

    public static bool TryGetEndpoint(string? address, out Uri? endpoint)
    {
        endpoint = null;
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
            uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            return false;

        string path = uri.AbsolutePath.TrimEnd('/');
        if (!path.EndsWith(ChatPath, StringComparison.Ordinal))
            path = (path.Length == 0 ? "/v1" : path) + ChatPath;
        return Uri.TryCreate(uri.GetLeftPart(UriPartial.Authority) + path + uri.Query, UriKind.Absolute, out endpoint);
    }

    public static Uri GetEndpoint(string? address) =>
        TryGetEndpoint(address, out var endpoint) ? endpoint! : throw new KnownException(InvalidUrl);

    public static string? ValidateAddress(string? address) =>
        TryGetEndpoint(address, out _) ? null : InvalidUrl;

    public static JObject? ParseExtra(string? extra)
    {
        if (string.IsNullOrWhiteSpace(extra))
            return null;

        string text = extra.Trim();
        JObject parsed;
        try
        {
            // Existing profiles often store object members without outer braces.
            parsed = JObject.Parse(text.StartsWith('{') ? text : "{" + text + "}",
                new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        }
        catch (JsonException)
        {
            throw new KnownException("额外参数必须是有效的 JSON 对象，不能包含重复键。");
        }

        foreach (var field in parsed.Properties())
        {
            if (new[] { "messages", "model", "stream" }.Contains(field.Name, StringComparer.OrdinalIgnoreCase))
                throw new KnownException("额外参数不能覆盖 messages、model 或 stream。");
        }
        return parsed;
    }

    public static string BuildPayload(object data, JObject? extra, JObject? structuredFormat = null)
    {
        var payload = JObject.FromObject(data);
        if (payload["stop"] is JArray { Count: 0 })
            payload.Remove("stop");
        if (extra is not null)
        {
            foreach (var field in extra.Properties())
            {
                if (field.Value.Type == JTokenType.Null)
                    payload.Remove(field.Name);
                else
                    payload[field.Name] = field.Value.DeepClone();
            }
        }
        if (structuredFormat is not null)
        {
            // Legacy stop sequences can truncate the JSON. Keep other provider parameters.
            foreach (var field in payload.Properties().Where(p =>
                p.Name.Equals("response_format", StringComparison.OrdinalIgnoreCase) ||
                p.Name.Equals("stop", StringComparison.OrdinalIgnoreCase)).ToArray())
                field.Remove();
            payload["response_format"] = structuredFormat.DeepClone();
        }
        return payload.ToString(Formatting.None);
    }

    public static (string Content, int CompletionTokens) ParseReply(string json, bool structured = false)
    {
        try
        {
            var reply = JObject.Parse(json);
            var firstChoice = (reply["choices"] as JArray)?.First as JObject;
            var message = firstChoice?["message"] as JObject;
            var content = message?["content"];
            if (structured && ((firstChoice?["finish_reason"] is JValue { Type: JTokenType.String } reason
                && reason.Value<string>() != "stop") || message?["refusal"] is JToken { Type: not JTokenType.Null }))
                throw new InvalidSubtitleReplyException("结构化字幕输出被截断或拒绝。");
            string? translated = content?.Type == JTokenType.String ? content.Value<string>()?.Trim() : null;
            if (structured && string.IsNullOrWhiteSpace(translated))
                throw new InvalidSubtitleReplyException("未收到结构化字幕译文。");
            if (string.IsNullOrWhiteSpace(translated))
                throw new KnownException("服务没有返回可用的翻译文本；请检查模型和接口类型。");
            var tokens = (reply["usage"] as JObject)?["completion_tokens"];
            return (translated, int.TryParse(tokens?.ToString(), out var value) && value > 0 ? value : 0);
        }
        catch (JsonException)
        {
            if (structured)
                throw new InvalidSubtitleReplyException("字幕服务未返回有效的 JSON。");
            throw new KnownException("服务没有返回有效的 JSON；请检查请求地址和接口类型。");
        }
    }

    public static bool ShouldRetry(HttpStatusCode status) => (int)status is 408 or 429 or 500 or 502 or 503 or 504;

    public static string StatusMessage(HttpStatusCode status) => (int)status switch
    {
        400 => "请求参数无效（HTTP 400）；请检查模型和额外参数。",
        401 or 403 => $"认证或权限失败（HTTP {(int)status}）；请检查此服务的 API 密钥。",
        404 => "找不到接口或模型（HTTP 404）；请检查请求地址和模型名称。",
        429 => "请求被限流或额度不足（HTTP 429）；请稍后再试或检查服务额度。",
        _ => $"翻译服务请求失败（HTTP {(int)status}）。"
    };
}
