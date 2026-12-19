using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using AITranslator.Exceptions;
using AITranslator.Translator.Models;
using AITranslator.Translator.PostData;
using AITranslator.View.Models;
using Newtonsoft.Json.Linq;

namespace AITranslator.Translator.Communicator;

internal class OpenAICommunicator : ICommunicator
{
    private const int MaxAttempts = 3;
    private readonly HttpClient _client;
    private readonly Uri _endpoint;
    private readonly string _model;
    private readonly JObject? _extra;
    private readonly CancellationTokenSource _cts = new();
    private readonly Action<string> _log;

    public OpenAICommunicator(string? address, string? apiKey, string? model, string? extra,
        HttpMessageHandler? handler = null, Action<string>? log = null)
    {
        _endpoint = OpenAIConnection.GetEndpoint(address);
        _extra = OpenAIConnection.ParseExtra(extra);
        _model = model?.Trim() ?? string.Empty;
        _log = log ?? (message => ViewModelManager.WriteLine(message));
        // An empty key is valid for a local server. Do not send an empty Bearer header.
        var authorization = string.IsNullOrWhiteSpace(apiKey) ? null
            : new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        _client = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        _client.DefaultRequestHeaders.Authorization = authorization;
    }

    public string Translate(PostDataBase postData, ExampleDialogue[] headers, ExampleDialogue[] histories,
        string inputText, out double speed)
    {
        speed = 0;
        postData.messages = [.. headers, .. histories, new ExampleDialogue("user", inputText)];
        postData.model = _model;
        string payload = OpenAIConnection.BuildPayload(postData, _extra, postData.StructuredFormat);
        try
        {
            var result = TranslateAsync(payload, postData.StructuredFormat is not null, _cts.Token).GetAwaiter().GetResult();
            speed = result.Speed;
            return result.Content;
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested)
        {
            throw new KnownException("按下暂停按钮");
        }
    }

    private async Task<(string Content, double Speed)> TranslateAsync(string payload, bool structured, CancellationToken token)
    {
        for (int attempt = 1; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            TimeSpan delay = TimeSpan.FromSeconds(attempt);
            string error;
            try
            {
                using var body = new StringContent(payload, Encoding.UTF8, "application/json");
                var watch = Stopwatch.StartNew();
                using var response = await _client.PostAsync(_endpoint, body, token).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    string json = await response.Content.ReadAsStringAsync(token).ConfigureAwait(false);
                    var result = OpenAIConnection.ParseReply(json, structured);
                    return (result.Content, result.CompletionTokens / Math.Max(0.001, watch.Elapsed.TotalSeconds));
                }

                error = OpenAIConnection.StatusMessage(response.StatusCode);
                if (structured && response.StatusCode == System.Net.HttpStatusCode.BadRequest)
                    error += " 若此模型不支持 JSON Schema，请关闭任务设置里的「保留字幕换行」。";
                if (!OpenAIConnection.ShouldRetry(response.StatusCode))
                    throw new KnownException(error);

                var retryAfter = response.Headers.RetryAfter;
                var requested = retryAfter?.Delta ?? (retryAfter?.Date is DateTimeOffset time ? time - DateTimeOffset.UtcNow : TimeSpan.Zero);
                if (requested > TimeSpan.FromSeconds(30))
                    throw new KnownException($"{error} 服务要求至少等待 {Math.Ceiling(requested.TotalSeconds)} 秒。");
                if (requested > delay)
                    delay = requested;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                error = "等待翻译服务响应超时；请检查网络或降低单批文本长度。";
            }
            catch (HttpRequestException)
            {
                error = "连接翻译服务失败；请检查服务是否启动，以及网络和证书是否正常。";
            }

            if (attempt >= MaxAttempts)
                throw new KnownException(error);
            _log($"{error} {delay.TotalSeconds:0} 秒后重试（{attempt}/{MaxAttempts - 1}）。");
            await Task.Delay(delay, token).ConfigureAwait(false);
        }
    }

    public void Cancel() => _cts.Cancel();

    public void Dispose()
    {
        _client.Dispose();
        _cts.Dispose();
    }
}
