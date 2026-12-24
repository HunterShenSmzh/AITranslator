using AITranslator.Translator.TranslateData;
using AITranslator.View.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AITranslator.View.Windows;

public partial class Window_TextWorkbench : Window
{
    private readonly TranslationTask _task;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly TextWorkbenchProjection _projection = new();
    private TextWorkbench? _shown, _saved;
    private long _cursor = -1;
    private bool _savedReadAttempted;

    public Window_TextWorkbench(TranslationTask task)
    {
        _task = task;
        InitializeComponent();
        TitleText.Text = task.FileName;
        CueGrid.ItemsSource = _projection.Visible;
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => Refresh();
    }

    private void Refresh()
    {
        var state = _task.State;
        StateText.Text = state switch
        {
            TaskState.Initialized => "尚未开始", TaskState.Cleaning => "清理文本",
            TaskState.WaitTranslate => "排队等待", TaskState.Translating => $"翻译中 · {_task.Speed:0.##} Tokens/s",
            TaskState.WaitPause => "正在暂停", TaskState.Pause => "已暂停",
            TaskState.WaitMerge => "待修正 / 合并", TaskState.Merging => "正在导出",
            TaskState.Completed => "已结束", _ => ""
        };

        // Live work always supplies a store; only inactive tasks without one need a
        // one-time, non-mutating read of the primary checkpoint.
        var workbench = _task.TextWorkbench;
        if (workbench is null && !_savedReadAttempted && (state is TaskState.Initialized or TaskState.Pause or TaskState.WaitMerge or TaskState.Completed))
        {
            _savedReadAttempted = true;
            try { _saved = TextWorkbench.ReadSaved(_task.DicName, _task.FileName, _task.TranslateType); }
            catch (Exception) { _saved = null; }
        }
        if (workbench is not null) { _saved = null; _savedReadAttempted = true; }
        workbench ??= _saved;
        if (workbench is null)
        {
            Summary.Text = "暂无可用对照数据";
            ProgressLabel.Text = "";
            VerifiedBar.Value = 0;
            ExportText.Text = "";
            Note.Text = "尚未取得有效清理/翻译记录；开始任务后显示实时内容。";
            if (_shown is not null)
            {
                _shown = null; _cursor = -1;
                _projection.Apply(new(0, true, Array.Empty<TextWorkbenchRow>()));
                CueGrid.ItemsSource = _projection.Visible;
            }
            return;
        }
        if (!ReferenceEquals(workbench, _shown)) { _shown = workbench; _cursor = -1; }
        var delta = workbench.ReadSince(_cursor);
        _cursor = delta.Version;
        if (delta.Reset || delta.Rows.Count > 0)
        {
            string? selected = (CueGrid.SelectedItem as TextWorkbenchRow)?.Key;
            _projection.Apply(delta);
            if (delta.Reset) CueGrid.ItemsSource = _projection.Visible;
            var active = Follow.IsChecked == true
                ? delta.Rows.FirstOrDefault(row => row.Status is TextRowStatus.Translating or TextRowStatus.Retrying) : null;
            var target = _projection.FindVisible(active?.Key) ?? _projection.FindVisible(selected);
            if (!ReferenceEquals(CueGrid.SelectedItem, target)) CueGrid.SelectedItem = target;
            if (active is not null && target?.Key == active.Key) CueGrid.ScrollIntoView(target);
        }
        var progress = _task.ProgressSummary;
        Summary.Text = workbench.IsCleaned && progress is not null ? progress.StatusText :
            workbench.IsCleaned ? "已读取保存的条目" : "清理后显示有效文本";
        ProgressLabel.Text = progress is { IsCleaned: true } ?
            $"已处理 {progress.ProcessedPercent:0.0}%   已校验 {(progress.Eligible == 0 ? 100 : 100.0 * progress.Verified / progress.Eligible):0.0}%" : "";
        VerifiedBar.Value = progress is { IsCleaned: true } ? (progress.Eligible == 0 ? 100 : 100.0 * progress.Verified / progress.Eligible) : 0;
        ExportText.Text = progress?.Exported == true ? "已导出（待修正项不等于校验通过）" : "尚未导出";
        Note.Text = _task.TranslateType switch
        {
            TranslateDataType.Txt => "按清理后的行号显示，同文不合并；待修正的译文为未通过校验的尝试。",
            TranslateDataType.Tpp => "按文件和原始键区分条目；待修正的译文为未通过校验的尝试。",
            _ => "原始键与清理后原文分别显示；待修正的译文为未通过校验的尝试。"
        };
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs args)
    {
        if (CueGrid is null || Filter is null) return;
        string? selected = (CueGrid.SelectedItem as TextWorkbenchRow)?.Key;
        _projection.SetFilter(Filter.SelectedIndex);
        CueGrid.ItemsSource = _projection.Visible;
        CueGrid.SelectedItem = _projection.FindVisible(selected);
    }
}
