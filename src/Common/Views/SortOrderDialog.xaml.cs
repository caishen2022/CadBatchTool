using System;

namespace ZwcadBatchPlot;

/// <summary>
/// 排序方式选择对话框 — WPF 窗口承载 SortOrderControl。
/// </summary>
public sealed partial class SortOrderDialog : System.Windows.Window
{
    private readonly SortOrderControl? _wpfControl;

    /// <summary>true = 从左到右，从上到下；false = 从上到下，从左到右。</summary>
    public bool HorizontalFirst => _wpfControl?.HorizontalFirst ?? true;

    public SortOrderDialog(bool horizontalFirst = true)
    {
        try
        {
            InitializeComponent();
            _wpfControl = new SortOrderControl(horizontalFirst);
            _wpfControl.OkRequested += () => { DialogResult = true; Close(); };
            _wpfControl.CancelRequested += () => { DialogResult = false; Close(); };
            Content = _wpfControl;
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"排序设置对话框初始化失败:\n{ex.Message}", "错误",
                System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
        }
    }
}
