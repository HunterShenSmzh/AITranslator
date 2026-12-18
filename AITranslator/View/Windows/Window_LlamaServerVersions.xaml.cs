using AITranslator.Translator.Tools;
using Microsoft.Win32;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;

namespace AITranslator.View.Windows;

public partial class Window_LlamaServerVersions : Window
{
    private readonly LlamaServerVersions store = new(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AITranslator", "llama-server-versions.json"));

    public Window_LlamaServerVersions()
    {
        InitializeComponent();
        Run(() => Refresh());
    }

    private void Refresh(Guid? focus = null)
    {
        var state = store.Read();
        versionList.ItemsSource = state.Versions;
        versionList.SelectedItem = state.Versions.FirstOrDefault(v => v.Id == (focus ?? state.Selected));
        var active = state.Versions.FirstOrDefault(v => v.Id == state.Selected);
        var previous = state.Versions.FirstOrDefault(v => v.Id == state.Previous);
        selectedStatus.Text = $"所选版本：{active?.Name ?? "无"}；上一版本：{previous?.Name ?? "无"}。";
    }

    private void Import_Click(object sender, RoutedEventArgs e) => Run(() =>
    {
        var picker = new OpenFileDialog
        {
            Title = "选择已完整解压的 llama-server.exe",
            Filter = "llama-server (llama-server.exe)|llama-server.exe",
            CheckFileExists = true
        };
        if (picker.ShowDialog(this) != true) return;
        var name = string.IsNullOrWhiteSpace(versionName.Text)
            ? new DirectoryInfo(Path.GetDirectoryName(picker.FileName)!).Name
            : versionName.Text;
        var added = store.Import(picker.FileName, name);
        versionName.Clear();
        Refresh(added.Id);
    });

    private void Select_Click(object sender, RoutedEventArgs e) => Run(() =>
    {
        if (versionList.SelectedItem is not LlamaServerVersion version)
            throw new InvalidOperationException("请先在列表中选择版本。");
        store.Select(version.Id);
        Refresh();
    });

    private void Rollback_Click(object sender, RoutedEventArgs e) => Run(() =>
    {
        store.Rollback();
        Refresh();
    });

    private void Start_Click(object sender, RoutedEventArgs e) => Run(() =>
    {
        var state = store.Read();
        var version = state.Versions.FirstOrDefault(v => v.Id == state.Selected)
            ?? throw new InvalidOperationException("请先设定要启动的版本。");
        string executable = LlamaServerVersions.ValidateExecutable(version.Executable);
        var picker = new OpenFileDialog { Title = "选择 GGUF 模型", Filter = "GGUF 模型|*.gguf", CheckFileExists = true };
        if (picker.ShowDialog(this) != true) return;
        if (!string.Equals(Path.GetExtension(picker.FileName), ".gguf", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择 GGUF 模型文件。");
        if (MessageBox.Show(this,
                $"只运行来自你信任的来源且已验证的版本。\n\n程序：{executable}\n模型：{picker.FileName}\n\n仅监听本机 127.0.0.1:8080。确认旧服务器已经停止？",
                "运行本地 llama-server", MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) != MessageBoxResult.OK)
            return;
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(executable)!
        };
        foreach (var arg in new[] { "--host", "127.0.0.1", "--port", "8080", "--alias", "local-model", "-m", picker.FileName })
            info.ArgumentList.Add(arg);
        string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        info.Environment["LLAMA_API_KEY"] = key;
        using var process = Process.Start(info) ?? throw new InvalidOperationException("没有启动服务器进程。");
        sessionKey.Text = key;
        sessionKey.Visibility = Visibility.Visible;
        selectedStatus.Text = "已请求启动。请等服务器窗口显示就绪，并把上方临时密钥填入 API 密钥栏；不要保存为模板。";
    });

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException or Win32Exception)
        {
            MessageBox.Show(this, ex.Message, "llama-server 版本管理", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
