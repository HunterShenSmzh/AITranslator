using System.Net;
using System.Net.Http.Headers;
using AITranslator.Exceptions;
using AITranslator.Translator.Communicator;
using AITranslator.Translator.PostData;
using AITranslator.Translator.Models;
using AITranslator.Translator.Tools;
using Newtonsoft.Json.Linq;

if (args is ["--published-template-smoke"])
{
    TranslationRecoverySmoke.RunPublishedTemplates();
    return;
}

const string Address = "https://example.test/gateway/v1/";
const string SuccessJson = """{"choices":[{"message":{"content":" translated "}}],"usage":{"completion_tokens":12}}""";

Check(OpenAIConnection.GetEndpoint("http://localhost:11434").AbsoluteUri == "http://localhost:11434/v1/chat/completions", "bare host");
Check(OpenAIConnection.GetEndpoint(" https://example.test/api/v7/?opt=a%2Fb ").AbsoluteUri ==
    "https://example.test/api/v7/chat/completions?opt=a%2Fb", "prefix, trailing slash and query");
Check(OpenAIConnection.GetEndpoint("https://example.test/chat/completions/").AbsoluteUri ==
    "https://example.test/chat/completions", "full route");
Check(OpenAIConnection.GetEndpoint("https://example.test/tenant%2Fid/v1").AbsoluteUri ==
    "https://example.test/tenant%2Fid/v1/chat/completions", "escaped path");
ExpectKnown(() => OpenAIConnection.GetEndpoint("ftp://example.test/v1"), "HTTP");
ExpectKnown(() => OpenAIConnection.GetEndpoint("https://name:pass@example.test/v1"), "用户名");
ExpectKnown(() => OpenAIConnection.ParseExtra("""{"model":"different"}"""), "不能覆盖");
ExpectKnown(() => OpenAIConnection.ParseExtra("""{"stream":true}"""), "不能覆盖");
ExpectKnown(() => OpenAIConnection.ParseExtra("""{"temperature":0,"temperature":1}"""), "重复键");
ExpectKnown(() => OpenAIConnection.ParseExtra("{not json}"), "JSON");

using (var api = Create(null, "\"mode\":\"instruct\",\"frequency_penalty\":null,\"temperature\":0.4", async (request, token) =>
{
    Check(request.Method == HttpMethod.Post, "POST");
    Check(request.RequestUri?.AbsoluteUri == "https://example.test/gateway/v1/chat/completions", "request URL");
    Check(request.Headers.Authorization is null, "no empty authorization header");
    var body = JObject.Parse(await request.Content!.ReadAsStringAsync(token));
    Check(body["model"]?.Value<string>() == "example-model", "model is trimmed and transmitted");
    Check(body["messages"]?[0]?["content"]?.Value<string>() == "test text", "input is transmitted");
    Check(body["mode"]?.Value<string>() == "instruct", "legacy JSON fragment");
    Check(body["temperature"]?.Value<double>() == 0.4, "extra overrides built-in value once");
    Check(!body.ContainsKey("frequency_penalty") && !body.ContainsKey("stop"), "omit unsupported or empty fields");
    return Response(HttpStatusCode.OK, SuccessJson);
}))
{
    Check(api.Translate(new PostDataBase(), [], [], "test text", out var speed) == "translated" && speed > 0, "translation + speed");
}

int calls = 0;
using (var api = Create("example-key", null, (request, _) =>
{
    Check(request.Headers.Authorization?.ToString() == "Bearer example-key", "bearer header");
    calls++;
    return Task.FromResult(Response(calls == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK, SuccessJson));
}))
{
    Check(Run(api) == "translated" && calls == 2, "503 is retried once on recovery");
}

calls = 0;
using (var api = Create(null, null, (_, _) =>
{
    calls++;
    return Task.FromResult(Response(HttpStatusCode.Unauthorized, """{"message":"untrusted response"}"""));
}))
{
    ExpectKnown(() => Run(api), "HTTP 401");
    Check(calls == 1, "401 is not retried");
}

calls = 0;
using (var api = Create(null, null, (_, _) =>
{
    calls++;
    var reply = Response(HttpStatusCode.TooManyRequests, "");
    reply.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(60));
    return Task.FromResult(reply);
}))
{
    ExpectKnown(() => Run(api), "60 秒");
    Check(calls == 1, "long Retry-After is not cut short");
}

calls = 0;
using (var api = Create(null, null, (_, _) =>
{
    calls++;
    return Task.FromResult(Response(HttpStatusCode.OK, "null"));
}))
{
    ExpectKnown(() => Run(api), "JSON");
    Check(calls == 1, "malformed success does not loop");
}

using (var api = Create(null, null, (_, _) => Task.FromResult(Response(HttpStatusCode.OK, """{"choices":[{"message":{"content":null}}]}"""))))
    ExpectKnown(() => Run(api), "翻译文本");

calls = 0;
using (var api = Create(null, null, (_, _) =>
{
    calls++;
    return Task.FromResult(Response(HttpStatusCode.BadGateway, ""));
}))
{
    ExpectKnown(() => Run(api), "HTTP 502");
    Check(calls == 3, "bounded attempts");
}

using (var started = new ManualResetEventSlim())
using (var api = Create(null, null, async (_, token) =>
{
    started.Set();
    await Task.Delay(Timeout.InfiniteTimeSpan, token);
    return Response(HttpStatusCode.OK, SuccessJson);
}))
{
    var run = Task.Run(() => ExpectKnown(() => Run(api), "暂停"));
    Check(started.Wait(TimeSpan.FromSeconds(5)), "request started");
    api.Cancel();
    await run.WaitAsync(TimeSpan.FromSeconds(5));
}
CheckVersionStore();
SubtitleSmoke.Run();
TranslationRecoverySmoke.Run();
BufferedLogSmoke.Run();
Console.WriteLine("API and version store smoke checks passed.");

if (args is ["--managed-llama", var executable, var modelPath])
{
    await CheckManagedServer(executable, modelPath);
    await SubtitleSmoke.RunLive(executable, modelPath);
}
else if (args.Length > 0)
{
    if (args.Length != 2 || args[0] != "--llama-port" || !int.TryParse(args[1], out int port)
        || port is < 1 or > 65535)
        throw new ArgumentException("Expected --llama-port <loopback port>.");

    using var api = new OpenAICommunicator($"http://127.0.0.1:{port}/v1",
        Environment.GetEnvironmentVariable("AIT_LLAMA_API_KEY"), "local-model",
        """{"chat_template_kwargs":{"enable_thinking":false}}""", log: Console.Error.WriteLine);
    var prompt = new[] { new ExampleDialogue
    {
        role = "system",
        content = "将日语翻译成简体中文，只输出译文，不要解释。"
    }};
    foreach (var line in new[] { "駅はどこですか？", "橋を渡ってください。" })
    {
        var translated = api.Translate(new PostDataBase { temperature = 0, top_p = 1, max_tokens = 192 },
            prompt, [], line, out _);
        Check(!string.IsNullOrWhiteSpace(translated) && translated != line
            && !translated.Contains("<think", StringComparison.OrdinalIgnoreCase)
            && !translated.Contains("</think", StringComparison.OrdinalIgnoreCase), "loopback response");
        Console.WriteLine($"{line} => {translated}");
    }
}

static async Task CheckManagedServer(string executable, string modelPath)
{
    using var server = new ManagedLlamaServer();
    ExpectKnown(() => server.Connect(), "先加载");
    using (var cancel = new CancellationTokenSource())
    {
        cancel.CancelAfter(TimeSpan.FromMilliseconds(5));
        try
        {
            await server.LoadAsync(executable, modelPath, 0, 2048, cancel.Token);
            throw new Exception("Expected cancellation.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
    }
    Check(!server.IsReady, "cancelled startup leaves no active connection");
    await server.LoadAsync(executable, modelPath, 0, 2048, CancellationToken.None);
    Check(server.IsReady, "authenticated local server ready");
    using (var api = server.Connect())
    {
        var prompt = new[] { ExampleDialogue.System("将日语翻译成简体中文，只输出译文，不要解释。") };
        foreach (var line in new[] { "駅はどこですか？", "橋を渡ってください。" })
        {
            var translated = api.Translate(new PostDataBase { temperature = 0, top_p = 1, max_tokens = 512 },
                prompt, [], line, out _);
            Check(translated.Any(c => c >= '\u4e00' && c <= '\u9fff') && translated != line,
                "managed translation returns text");
            Console.WriteLine($"{line} => {translated}");
        }
    }
    server.Stop();
    Check(!server.IsReady, "unload clears readiness");
    ExpectKnown(() => server.Connect(), "先加载");
    // Catch stale port/child ownership on subsequent load.
    await server.LoadAsync(executable, modelPath, 0, 2048, CancellationToken.None);
    Check(server.IsReady, "second startup succeeds");
    server.Stop();
    Console.WriteLine("Managed llama-server startup, cancellation, translation, unload and reload passed.");
}

static void CheckVersionStore()
{
    var root = Directory.CreateTempSubdirectory("ait-llama-");
    try
    {
        var file = Path.Combine(root.FullName, "state", "versions.json");
        var store = new LlamaServerVersions(file);
        Check(store.Read().Selected == null, "fresh store");
        string Fixture(string folder)
        {
            var dir = root.CreateSubdirectory(folder);
            string path = Path.Combine(dir.FullName, "llama-server.exe");
            File.WriteAllText(path, "fixture only; never executable");
            return path;
        }
        var first = store.Import(Fixture("previous CPU"), "b1 CPU");
        var second = store.Import(Fixture("new Vulkan"), "b2 Vulkan");
        Check(store.Import(first.Executable, "duplicate").Id == first.Id, "duplicate import");
        Check(store.Read().Selected == null, "import does not switch");
        store.Select(first.Id);
        store.Select(second.Id);
        Check(new LlamaServerVersions(file).Read().Selected == second.Id, "selection persists");
        store.Rollback();
        Check(new LlamaServerVersions(file).Read().Selected == first.Id, "rollback persists");
        File.Delete(second.Executable);
        ExpectMissing(() => store.Import(second.Executable, "missing"));
        ExpectMissing(() => store.Select(second.Id));
        ExpectMissing(store.Rollback);
        Check(store.Read().Selected == first.Id, "failed changes preserve selection");
        File.WriteAllText(file, "{malformed");
        try
        {
            store.Import(first.Executable, "invalid store");
            throw new Exception("Invalid store was accepted.");
        }
        catch (InvalidDataException) { }
        Check(File.ReadAllText(file) == "{malformed", "corrupt store is not overwritten");
    }
    finally { root.Delete(recursive: true); }
}

static void ExpectMissing(Action run)
{
    try { run(); }
    catch (System.IO.FileNotFoundException) { return; }
    throw new Exception("Expected missing executable.");
}

static OpenAICommunicator Create(string? key, string? extra, Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    => new(Address, key, " example-model ", extra, new FakeHttp(send), _ => { });
static string Run(OpenAICommunicator api) => api.Translate(new PostDataBase(), [], [], "example", out _);
static HttpResponseMessage Response(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json) };
static void Check(bool condition, string scenario)
{
    if (!condition)
        throw new Exception("Failed: " + scenario);
}
static void ExpectKnown(Action run, string contained)
{
    try { run(); }
    catch (KnownException ex) when (ex.Message.Contains(contained)) { return; }
    throw new Exception("Expected KnownException containing " + contained);
}

sealed class FakeHttp(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => send(request, token);
}
