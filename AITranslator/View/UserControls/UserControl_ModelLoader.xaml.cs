using AITranslator.Exceptions;
using AITranslator.Translator.Communicator;
using AITranslator.Translator.Models;
using AITranslator.Translator.Persistent;
using AITranslator.Translator.Tools;
using AITranslator.View.Models;
using AITranslator.View.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace AITranslator.View.UserControls
{
    /// <summary>
    /// UserControl_ModelLoader.xaml 的交互逻辑
    /// </summary>
    [ObservableObject]
    public partial class UserControl_ModelLoader : UserControl
    {
        /// <summary>
        /// 当前通讯器参数模板
        /// </summary>
        [ObservableProperty]
        private Template? currentCommunicatorParam;
        /// <summary>
        /// 等待页面的文本
        /// </summary>
        [NotifyPropertyChangedFor(nameof(ShowWaitView))]
        [ObservableProperty]
        private string waitViewStr;
        /// <summary>
        /// 将模型加载页面设为等待中
        /// </summary>
        public bool ShowWaitView => !string.IsNullOrWhiteSpace(WaitViewStr);

        private readonly LlamaServerVersions serverStore = new(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AITranslator", "llama-server-versions.json"));
        private readonly System.Windows.Threading.DispatcherTimer serverTimer = new() { Interval = TimeSpan.FromSeconds(1) };
        private bool refreshingVersions;
        private bool initialized;
        private CancellationTokenSource? serverLoad;
        private double legacyHeight;
        private const double LegacyLoadedHeightReduction = 95;

        public UserControl_ModelLoader()
        {
            InitializeComponent();
            serverTimer.Tick += (_, _) =>
            {
                var vm = ViewModelManager.ViewModel.Communicator;
                if (vm.ModelLoaded && vm.CommunicatorType == CommunicatorType.LlamaServer
                    && !CommunicatorFactory.LocalServer.IsReady)
                {
                    CommunicatorFactory.LocalServer.Stop();
                    vm.ModelLoaded = false;
                    serverStatus.Text = "llama-server 已退出。请重新加载模型。";
                }
            };
        }

        private void RefreshVersions()
        {
            refreshingVersions = true;
            try
            {
                var state = serverStore.Read();
                serverVersions.ItemsSource = state.Versions;
                serverVersions.SelectedItem = state.Versions.FirstOrDefault(v => v.Id == state.Selected);
                serverStatus.Text = state.Selected == null ? "先导入解压好的官方 llama-server，再选择版本。" : "选择 GGUF 后即可加载。";
            }
            finally { refreshingVersions = false; }
        }

        private void RunVersionAction(Action action)
        {
            try { action(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
                or ArgumentException or InvalidOperationException)
            {
                serverStatus.Text = ex.Message;
            }
        }

        private void ServerVersion_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (refreshingVersions || serverVersions.SelectedItem is not LlamaServerVersion version) return;
            RunVersionAction(() =>
            {
                try { serverStore.Select(version.Id); RefreshVersions(); }
                catch { RefreshVersions(); throw; }
            });
        }

        private void ImportServer_Click(object sender, RoutedEventArgs e) => RunVersionAction(() =>
        {
            var picker = new OpenFileDialog { Title = "导入官方 llama-server", Filter = "llama-server|llama-server.exe" };
            var owner = Window.GetWindow(this);
            if (picker.ShowDialog(owner) != true) return;
            if (MessageBox.Show(owner, $"导入后，加载模型时会运行这个程序。确认它来自你信任的来源？\n{picker.FileName}",
                "导入 llama-server", MessageBoxButton.OKCancel, MessageBoxImage.Question,
                MessageBoxResult.Cancel) != MessageBoxResult.OK) return;
            var version = serverStore.Import(picker.FileName, new DirectoryInfo(Path.GetDirectoryName(picker.FileName)!).Name);
            serverStore.Select(version.Id);
            RefreshVersions();
        });

        private void RollbackServer_Click(object sender, RoutedEventArgs e) => RunVersionAction(() =>
        {
            serverStore.Rollback();
            RefreshVersions();
        });

        private void SelectServerModel_Click(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog { Title = "选择 GGUF 模型", Filter = "GGUF 模型|*.gguf" };
            if (picker.ShowDialog(Window.GetWindow(this)) == true)
                ViewModelManager.ViewModel.Communicator.ModelPath = picker.FileName;
        }

        private async void ToggleServer_Click(object sender, RoutedEventArgs e)
        {
            var vm = ViewModelManager.ViewModel.Communicator;
            var server = CommunicatorFactory.LocalServer;
            if (serverLoad != null)
            {
                serverLoad.Cancel();
                return;
            }
            try
            {
                if (vm.ModelLoaded)
                {
                    server.Stop();
                    vm.ModelLoaded = false;
                    serverStatus.Text = "模型已卸载。";
                    return;
                }
                if (!vm.ValidateError()) throw new KnownException(vm.ErrorMessage);
                if (vm.ContextSize < 1 || vm.GpuLayerCount < -1)
                    throw new KnownException("上下文需大于 0，GPU 层数需为 -1 或非负整数。");
                var state = serverStore.Read();
                var version = state.Versions.FirstOrDefault(v => v.Id == state.Selected)
                    ?? throw new KnownException("请先导入并选择一个 llama-server 版本。");
                using var cts = new CancellationTokenSource();
                serverLoad = cts;
                vm.ModelLoading = true;
                serverStatus.Text = "正在启动 llama-server 并加载模型…";
                await server.LoadAsync(version.Executable, vm.ModelPath, vm.GpuLayerCount, vm.ContextSize, cts.Token);
                vm.ModelLoaded = true;
                serverStatus.Text = "模型已就绪，可以开始翻译。";
            }
            catch (OperationCanceledException) { serverStatus.Text = "已取消加载。"; }
            catch (Exception ex) when (ex is KnownException or IOException or InvalidDataException
                or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                serverStatus.Text = ex.Message;
            }
            finally { serverLoad = null; vm.ModelLoading = false; }
        }

        private async void UserControl_Loaded(object sender, RoutedEventArgs e)
        {
            if (initialized) return;
            initialized = true;
            legacyHeight = gd_LLama.Height;
            RunVersionAction(RefreshVersions);
            serverTimer.Start();
            ViewModel vm = ViewModelManager.ViewModel;
            if (vm.Communicator.CommunicatorType == CommunicatorType.LLama && vm.Communicator.AutoLoadModel)
            {
                gd_LLama.Height = legacyHeight - LegacyLoadedHeightReduction;
                string result = await LLamaLoader.LoadModel(ViewModelManager.ViewModel.Communicator.CurrentInstructTemplate?.Name);
                if (string.IsNullOrWhiteSpace(result))
                    Window_Message.ShowDialog("提示", "加载模型成功");
                else
                {
                    gd_LLama.Height = legacyHeight;
                    Window_Message.ShowDialog("错误", result);
                }
            }
        }
        private void Button_Select_Click(object sender, RoutedEventArgs e)
        {
            OpenFileDialog openFileDialog = new OpenFileDialog()
            {
                Title = "请选择要加载的模型",
                Multiselect = false,
                FileName = "Select a gguf file",
                Filter = "模型文件(*.gguf)|*.gguf",
            };

            if (!openFileDialog.ShowDialog()!.Value)
                return;

            if (!openFileDialog.FileName.IsEnglishPath())
            {
                Window_Message.ShowDialog("错误", "请将模型文件放在全英文路径下");
                return;
            }

            ViewModelManager.ViewModel.Communicator.ModelPath = openFileDialog.FileName;
        }

        private async void Button_Load_Click(object sender, RoutedEventArgs e)
        {
            //卸载模型
            ViewModel_Communicator vm = ViewModelManager.ViewModel.Communicator;
            if (vm.ModelLoaded)
            {
                LLamaLoader.Unload();
                vm.ModelLoaded = false;
                gd_LLama.Height = legacyHeight;
                Window_Message.ShowDialog("提示", "卸载模型成功");
            }
            else
            {
                if (vm.ModelLoading)
                    LLamaLoader.StopLoadModel();
                else
                {
                    gd_LLama.Height = legacyHeight - LegacyLoadedHeightReduction;
                    string result = await LLamaLoader.LoadModel(ViewModelManager.ViewModel.Communicator.CurrentInstructTemplate?.Name);
                    if (string.IsNullOrWhiteSpace(result))
                        Window_Message.ShowDialog("提示", "加载模型成功");
                    else
                    {
                        gd_LLama.Height = legacyHeight;
                        Window_Message.ShowDialog("错误", result);
                    }
                }
            }
        }


        private void ComboBox_CommunicatorParams_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ViewModel vm = ViewModelManager.ViewModel;
            if (CurrentCommunicatorParam is null)
            {
                vm.Communicator = new ViewModel_Communicator();
                return;
            }

            string path = PublicParams.GetTemplateFilePath(TemplateType.Communicator, CurrentCommunicatorParam.Name);
            if (!File.Exists(path))
            {
                vm.Communicator = new ViewModel_Communicator();
                return;
            }

            ConfigSave_Communicator configSave_Communicator = JsonPersister.Load<ConfigSave_Communicator>(path);
            configSave_Communicator.CopyToViewModel(ViewModelManager.ViewModel.Communicator);
        }
    }
}
