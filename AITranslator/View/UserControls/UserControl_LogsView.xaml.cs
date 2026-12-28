using AITranslator.View.Models;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AITranslator.View.UserControls;

public partial class UserControl_LogsView : UserControl
{
    public UserControl_LogsView()
    {
        InitializeComponent();
        followCheck.Checked += (_, _) => ViewToItem();
        IsVisibleChanged += (_, _) => ViewToItem();
        logView.SelectionChanged += (_, e) =>
        {
            // Selecting a row to read/copy should not jump to the tail on the next batch.
            if (e.AddedItems.Count > 0) followCheck.IsChecked = false;
            copyButton.IsEnabled = logView.SelectedItems.Count > 0;
            status.Text = logView.SelectedItems.Count > 0 ? $"选中 {logView.SelectedItems.Count} 条" : "最多 1000 条";
        };
        copyButton.Click += (_, _) => CopySelected();
        logView.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && logView.SelectedItems.Count > 0)
            {
                CopySelected();
                e.Handled = true;
            }
        };
    }

    // IsVisible reflects both the collapsed tab and the hidden tray window.
    public void ViewToItem()
    {
        if (BufferedLog.ShouldFollow(IsVisible, followCheck.IsChecked == true, logView.Items.Count))
            logView.ScrollToBottom();
    }

    private void CopySelected()
    {
        var rows = logView.SelectedItems.Cast<LogEntry>().ToArray();
        if (rows.Length == 0) return;
        try
        {
            Clipboard.SetText(BufferedLog.CopyText(rows));
            status.Text = $"已复制 {rows.Length} 条";
        }
        catch (ExternalException)
        {
            status.Text = "剪贴板忙，请重试";
        }
    }
}
