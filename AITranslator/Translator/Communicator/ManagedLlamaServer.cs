using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text.Json;
using AITranslator.Exceptions;
using AITranslator.Translator.Tools;

namespace AITranslator.Translator.Communicator;

// Bound to the app's lifetime. Never borrows or stops an external server.
internal sealed class ManagedLlamaServer : IDisposable
{
    internal const string Model = "local-model";
    private Process? process;
    private string? key;
    private string? address;
    private bool ready;
    public bool IsReady => ready && process is { HasExited: false };

    internal static HttpClientHandler LoopbackHandler() => new() { UseProxy = false, AllowAutoRedirect = false };

    public async Task LoadAsync(string executable, string modelPath, int gpuLayers, uint context, CancellationToken ct)
    {
        if (process != null) throw new InvalidOperationException("请先卸载当前模型。");
        executable = LlamaServerVersions.ValidateExecutable(executable);
        if (!Path.IsPathFullyQualified(modelPath) || !File.Exists(modelPath)
            || !Path.GetExtension(modelPath).Equals(".gguf", StringComparison.OrdinalIgnoreCase))
            throw new KnownException("请选择一个存在的本地 GGUF 模型。");
        using var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "--host", "127.0.0.1", "--port", port.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "--alias", Model, "-m", modelPath, "-c", context.ToString(System.Globalization.CultureInfo.InvariantCulture) })
            info.ArgumentList.Add(arg);
        if (gpuLayers >= 0)
        {
            info.ArgumentList.Add("-ngl");
            info.ArgumentList.Add(gpuLayers.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        info.Environment["LLAMA_API_KEY"] = secret;
        info.Environment.Remove("LLAMA_ARG_API_KEY_FILE");
        ct.ThrowIfCancellationRequested();
        reservation.Stop();
        try
        {
            var child = process = Process.Start(info) ?? throw new KnownException("无法启动 llama-server。");
            child.BeginOutputReadLine();
            child.BeginErrorReadLine();
            string root = $"http://127.0.0.1:{port}";
            using var probe = new HttpClient(LoopbackHandler()) { Timeout = TimeSpan.FromSeconds(2) };
            probe.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(3));
            while (true)
            {
                limit.Token.ThrowIfCancellationRequested();
                if (child.HasExited) throw new KnownException($"llama-server 启动失败（退出码 {child.ExitCode}）。请检查模型、驱动和运行库。");
                if (await AcceptsModelAsync(probe, root, limit.Token) && !child.HasExited)
                {
                    key = secret;
                    address = root + "/v1";
                    ready = true;
                    return;
                }
                await Task.Delay(300, limit.Token);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            Stop();
            throw new KnownException("模型加载超时，请检查模型或调整显存参数。");
        }
        catch { Stop(); throw; }
    }

    internal static async Task<bool> AcceptsModelAsync(HttpClient probe, string root, CancellationToken ct)
    {
        try
        {
            using var health = await probe.GetAsync(root + "/health", ct);
            if (!health.IsSuccessStatusCode) return false;
            using var models = await probe.GetAsync(root + "/v1/models", ct);
            if (!models.IsSuccessStatusCode) return false;
            using var json = JsonDocument.Parse(await models.Content.ReadAsStringAsync(ct));
            return json.RootElement.TryGetProperty("data", out var data)
                && data.ValueKind == JsonValueKind.Array
                && data.EnumerateArray().Any(item => item.ValueKind == JsonValueKind.Object
                    && item.TryGetProperty("id", out var id) && id.ValueKind == JsonValueKind.String && id.GetString() == Model);
        }
        catch (HttpRequestException) { return false; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
        catch (JsonException) { return false; }
    }

    public ICommunicator Connect()
    {
        if (!IsReady) throw new KnownException("请在模型页先加载 llama-server 模型。");
        return new OpenAICommunicator(address, key, Model,
            """{"chat_template_kwargs":{"enable_thinking":false}}""", LoopbackHandler());
    }

    public void Stop()
    {
        ready = false;
        address = key = null;
        var owned = process;
        process = null;
        if (owned == null) return;
        using (owned)
        {
            if (owned.HasExited) return;
            try { owned.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) when (owned.HasExited) { }
        }
    }

    public void Dispose() => Stop();
}
