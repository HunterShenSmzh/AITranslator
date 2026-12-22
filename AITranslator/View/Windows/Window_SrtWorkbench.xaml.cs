using AITranslator.Translator.TranslateData;
using AITranslator.View.Models;
using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AITranslator.View.Windows;

public partial class Window_SrtWorkbench : Window
{
    private readonly TranslationTask _task;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private SrtWorkbenchSnapshot? _shown;
    private bool _savedReadAttempted;
    private ObservableCollection<SrtWorkbenchRow> _visible = new();

    public Window_SrtWorkbench(TranslationTask task)
    {
        _task = task;
        InitializeComponent();
        TitleText.Text = task.FileName;
        CueGrid.ItemsSource = _visible;
        Loaded += (_, _) => { Refresh(); _timer.Start(); };
        Closed += (_, _) => _timer.Stop();
        _timer.Tick += (_, _) => Refresh();
    }

    private void Refresh()
    {
        var state = _task.State;
        StateText.Text = state switch
        {
            TaskState.Initialized => "尚未开始",
            TaskState.Cleaning => "清理字幕",
            TaskState.WaitTranslate => "排队等待",
            TaskState.Translating => $"翻译中 · {_task.Speed:0.##} Tokens/s",
            TaskState.WaitPause => "正在暂停",
            TaskState.Pause => "已暂停",
            TaskState.WaitMerge => "待修正 / 合并",
            TaskState.Merging => "正在导出",
            TaskState.Completed => "已结束",
            _ => ""
        };
        var snapshot = _task.SrtSnapshot;
        if (snapshot is null && !_savedReadAttempted && (state is TaskState.Initialized or TaskState.Pause or TaskState.WaitMerge or TaskState.Completed))
        {
            _savedReadAttempted = true;
            // UI preview only when inactive; never open live persistence files on a timer.
            try { snapshot = SrtWorkbenchSnapshot.ReadSaved(_task.DicName, _task.FileName, _task.PreserveSrtIds, state == TaskState.Completed); }
            catch (Exception) { Note.Text = "目前无法读取保存的字幕；开始任务后将显示实时结果。"; return; }
        }
        if (snapshot is null || ReferenceEquals(snapshot, _shown)) return;
        _shown = snapshot;
        Summary.Text = $"原始 {snapshot.SourceCount}  ·  有效 {snapshot.EligibleCount}  ·  已校验 {snapshot.VerifiedCount}  ·  待修正 {snapshot.FailedCount}  ·  待处理 {snapshot.PendingCount}  ·  过滤 {snapshot.FilteredCount}";
        ProgressLabel.Text = snapshot.IsCleaned
            ? $"已处理 {snapshot.ProcessedPercent:0.0}%   已校验 {snapshot.VerifiedPercent:0.0}%"
            : "清理完成后确定有效字幕数量";
        VerifiedBar.Value = snapshot.VerifiedPercent;
        ExportText.Text = snapshot.Exported ? "已导出（待修正项不等于校验通过）"
            : snapshot.FilteredCount == snapshot.SourceCount && snapshot.IsCleaned ? "没有需要翻译的字幕" : "尚未导出";
        Note.Text = snapshot.PreservesIds ? "待修正的译文是尝试结果，并非已校验译文。"
            : "旧任务使用清理后的编号和文本；不按原始编号猜测字幕对应关系。";
        ApplyFilter();
    }

    private void FilterChanged(object sender, SelectionChangedEventArgs args)
    {
        if (_shown is not null && CueGrid is not null) ApplyFilter();
    }

    private void ApplyFilter()
    {
        if (_shown is null) return;
        var selectedId = (CueGrid.SelectedItem as SrtWorkbenchRow)?.Id;
        var rows = _shown.Rows.Where(row => Filter.SelectedIndex switch
        {
            1 => row.Status == SrtCueStatus.NeedsReview,
            2 => row.Status is SrtCueStatus.Pending or SrtCueStatus.Translating or SrtCueStatus.Retrying,
            3 => row.Status == SrtCueStatus.Verified,
            4 => row.Status == SrtCueStatus.Filtered,
            _ => true
        }).ToArray();
        if (_visible.Count != rows.Length || !_visible.Select(row => row.Id).SequenceEqual(rows.Select(row => row.Id)))
        {
            _visible = new ObservableCollection<SrtWorkbenchRow>(rows);
            CueGrid.ItemsSource = _visible;
        }
        else
        {
            // Keep scroll/selection stable when only one result changes.
            for (int i = 0; i < rows.Length; i++)
                if (_visible[i] != rows[i]) _visible[i] = rows[i];
        }
        var active = Follow.IsChecked == true ? _visible.FirstOrDefault(r =>
            r.Status is SrtCueStatus.Translating or SrtCueStatus.Retrying) : null;
        var selected = active ?? _visible.FirstOrDefault(r => r.Id == selectedId);
        if (!ReferenceEquals(CueGrid.SelectedItem, selected)) CueGrid.SelectedItem = selected;
        if (active is not null) CueGrid.ScrollIntoView(active);
    }
}
