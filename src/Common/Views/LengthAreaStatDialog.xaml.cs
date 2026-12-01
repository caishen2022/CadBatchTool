using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;

namespace ZwcadBatchPlot;

public enum StatDialogAction
{
    Close = 0,
    WriteToDrawing = 1,
    Reselect = 2,
    PickHeight = 3
}

public sealed partial class LengthAreaStatDialog : Window
{
    private sealed class LayerRowView
    {
        public string LayerName { get; set; } = "";
        public int ObjectCount { get; set; }
        public string LengthDisplay { get; set; } = "";
        public int ClosedCount { get; set; }
        public string AreaDisplay { get; set; } = "";
    }

    private readonly LengthAreaStatSummary _summary;
    private bool _initializing;

    public LengthAreaStatOptions ResultOptions { get; private set; }
    public StatDialogAction RequestedAction { get; private set; } = StatDialogAction.Close;

    public LengthAreaStatDialog(LengthAreaStatSummary summary, LengthAreaStatOptions initialOptions)
    {
        _summary = summary;
        ResultOptions = initialOptions.Clone();
        ResultOptions.Normalize();

        _initializing = true;
        InitializeComponent();

        for (var i = 0; i <= 6; i++)
        {
            _decimalsCombo.Items.Add($"{i} 位小数");
        }

        _unitCombo.SelectedIndex = (int)ResultOptions.UnitPreset;
        _decimalsCombo.SelectedIndex = Math.Max(0, Math.Min(6, ResultOptions.DecimalPlaces));
        _heightBox.Text = ResultOptions.WriteTextHeight.ToString("0.###", CultureInfo.InvariantCulture);
        _includeLayersCheck.IsChecked = ResultOptions.IncludeLayerBreakdownWhenWriting;

        _initializing = false;
        RefreshDisplay();
    }

    private void UnitOrDecimals_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing) return;
        CaptureFormatOptions();
        RefreshDisplay();
    }

    private void CaptureFormatOptions()
    {
        ResultOptions.UnitPreset = _unitCombo.SelectedIndex switch
        {
            1 => StatUnitPreset.MillimeterToMeter,
            2 => StatUnitPreset.CentimeterToMeter,
            _ => StatUnitPreset.Raw
        };
        ResultOptions.DecimalPlaces = Math.Max(0, Math.Min(6, _decimalsCombo.SelectedIndex));
        ResultOptions.IncludeLayerBreakdownWhenWriting = _includeLayersCheck.IsChecked == true;
        if (double.TryParse((_heightBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
            && h > 0d && !double.IsNaN(h) && !double.IsInfinity(h))
        {
            ResultOptions.WriteTextHeight = h;
        }
    }

    private string FormatLength(double raw)
    {
        var val = raw * ResultOptions.LengthFactor;
        var fmt = "F" + ResultOptions.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        return val.ToString(fmt, CultureInfo.InvariantCulture) + ResultOptions.LengthUnitSuffix;
    }

    private string FormatArea(double raw)
    {
        var val = raw * ResultOptions.AreaFactor;
        var fmt = "F" + ResultOptions.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        return val.ToString(fmt, CultureInfo.InvariantCulture) + ResultOptions.AreaUnitSuffix;
    }

    private string FormatNumericOnly(double raw, double factor)
    {
        var val = raw * factor;
        var fmt = "F" + ResultOptions.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        return val.ToString(fmt, CultureInfo.InvariantCulture);
    }

    private void RefreshDisplay()
    {
        var compHint = _summary.CompositeClosedCount > 0
            ? $"（含多线段围合 {_summary.CompositeClosedCount} 个）"
            : "";
        _countSummaryText.Text =
            $"共统计 {_summary.TotalObjectCount} 个有效对象（其中曲线 {_summary.CurveCount} 个，闭合图形 {_summary.ClosedObjectCount} 个{compHint}，涉及 {_summary.Layers.Count} 个图层）";
        _totalLengthText.Text = FormatLength(_summary.TotalLength);
        _totalAreaText.Text = FormatArea(_summary.TotalArea);

        var rows = _summary.Layers.Select(l => new LayerRowView
        {
            LayerName = l.LayerName,
            ObjectCount = l.ObjectCount,
            LengthDisplay = FormatLength(l.TotalLength),
            ClosedCount = l.ClosedObjectCount,
            AreaDisplay = FormatArea(l.TotalArea)
        }).ToList();

        _layerGrid.ItemsSource = rows;
    }

    private void CopyLength_Click(object sender, RoutedEventArgs e)
    {
        CaptureFormatOptions();
        TrySetClipboard(FormatNumericOnly(_summary.TotalLength, ResultOptions.LengthFactor), "总长度数值已复制到剪贴板。");
    }

    private void CopyArea_Click(object sender, RoutedEventArgs e)
    {
        CaptureFormatOptions();
        TrySetClipboard(FormatNumericOnly(_summary.TotalArea, ResultOptions.AreaFactor), "闭合总面积数值已复制到剪贴板。");
    }

    private void CopyAll_Click(object sender, RoutedEventArgs e)
    {
        CaptureFormatOptions();
        var sb = new StringBuilder();
        sb.AppendLine($"图层\t对象数\t长度{ResultOptions.LengthUnitSuffix}\t闭合数\t面积{ResultOptions.AreaUnitSuffix}");
        foreach (var l in _summary.Layers)
        {
            sb.AppendLine(
                $"{l.LayerName}\t{l.ObjectCount}\t{FormatNumericOnly(l.TotalLength, ResultOptions.LengthFactor)}\t{l.ClosedObjectCount}\t{FormatNumericOnly(l.TotalArea, ResultOptions.AreaFactor)}");
        }

        sb.AppendLine(
            $"合计\t{_summary.TotalObjectCount}\t{FormatNumericOnly(_summary.TotalLength, ResultOptions.LengthFactor)}\t{_summary.ClosedObjectCount}\t{FormatNumericOnly(_summary.TotalArea, ResultOptions.AreaFactor)}");

        TrySetClipboard(sb.ToString(), "全部按图层明细已复制（可直接粘贴至 Excel）。");
    }

    private void TrySetClipboard(string text, string successMessage)
    {
        try
        {
            Clipboard.SetText(text);
            MessageBox.Show(successMessage, Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("复制到剪贴板失败：" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void PickHeight_Click(object sender, RoutedEventArgs e)
    {
        CaptureFormatOptions();
        RequestedAction = StatDialogAction.PickHeight;
        DialogResult = true;
        Close();
    }

    private void Reselect_Click(object sender, RoutedEventArgs e)
    {
        CaptureFormatOptions();
        RequestedAction = StatDialogAction.Reselect;
        DialogResult = true;
        Close();
    }

    private void WriteToDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (!double.TryParse((_heightBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var h)
            || h <= 0d || double.IsNaN(h) || double.IsInfinity(h))
        {
            MessageBox.Show("写入字高必须是大于 0 的数字。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        CaptureFormatOptions();
        ResultOptions.WriteTextHeight = h;
        RequestedAction = StatDialogAction.WriteToDrawing;
        DialogResult = true;
        Close();
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        CaptureFormatOptions();
        RequestedAction = StatDialogAction.Close;
        DialogResult = false;
        Close();
    }
}
