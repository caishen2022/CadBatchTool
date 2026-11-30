using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace ZwcadBatchPlot;

public sealed partial class CoordLabelDialog : Window
{
    private bool _initializing;

    public CoordLabelOptions ResultOptions { get; private set; }
    public bool RequestPickHeight { get; private set; }

    public CoordLabelDialog(CoordLabelOptions initial)
    {
        ResultOptions = initial.Clone();
        ResultOptions.Normalize();

        _initializing = true;
        InitializeComponent();

        for (var i = 0; i <= 6; i++)
        {
            _decimalsCombo.Items.Add($"{i} 位小数");
        }

        _unitScaleCombo.Items.Add("1 (原值)");
        _unitScaleCombo.Items.Add("0.001 (毫米 → 米)");
        _unitScaleCombo.Items.Add("1000 (米 → 毫米)");

        _axisModeCombo.SelectedIndex = ResultOptions.AxisMode == CoordinateAxisMode.SurveySwapXY ? 1 : 0;
        _coordSourceCombo.SelectedIndex = ResultOptions.CoordSource == CoordinateSystemSource.CurrentUcs ? 1 : 0;
        _decimalsCombo.SelectedIndex = Math.Max(0, Math.Min(6, ResultOptions.DecimalPlaces));
        _unitScaleCombo.Text = FormatUnitScaleDisplay(ResultOptions.UnitScale);
        _xPrefixBox.Text = ResultOptions.XPrefix;
        _yPrefixBox.Text = ResultOptions.YPrefix;
        _heightBox.Text = ResultOptions.TextHeight.ToString("0.###", CultureInfo.InvariantCulture);
        _startStyleCombo.SelectedIndex = (int)ResultOptions.StartStyle;

        _initializing = false;
        UpdatePreview();
    }

    private static string FormatUnitScaleDisplay(double scale)
    {
        if (Math.Abs(scale - 1.0d) < 1e-9) return "1 (原值)";
        if (Math.Abs(scale - 0.001d) < 1e-9) return "0.001 (毫米 → 米)";
        if (Math.Abs(scale - 1000.0d) < 1e-9) return "1000 (米 → 毫米)";
        return scale.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static bool TryParseUnitScale(string? text, out double value)
    {
        value = 1.0d;
        var raw = (text ?? "").Trim();
        if (raw.Length == 0) return false;
        var spaceIdx = raw.IndexOf(' ');
        if (spaceIdx > 0)
        {
            raw = raw.Substring(0, spaceIdx).Trim();
        }

        return double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && value > 0d
            && !double.IsNaN(value)
            && !double.IsInfinity(value);
    }

    private void Input_Changed(object sender, TextChangedEventArgs e)
    {
        if (!_initializing)
        {
            UpdatePreview();
        }
    }

    private void Combo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_initializing)
        {
            // ComboBox SelectionChanged 时 Text 尚未同步更新，显式取选中项文本
            if (ReferenceEquals(sender, _unitScaleCombo) && _unitScaleCombo.SelectedItem is string selectedText)
            {
                _unitScaleCombo.Text = selectedText;
            }

            UpdatePreview();
        }
    }

    private CoordLabelOptions BuildOptionsFromUi(out bool scaleValid)
    {
        scaleValid = TryParseUnitScale(_unitScaleCombo.Text, out var scale);
        return new CoordLabelOptions
        {
            AxisMode = _axisModeCombo.SelectedIndex == 1
                ? CoordinateAxisMode.SurveySwapXY
                : CoordinateAxisMode.CadNative,
            CoordSource = _coordSourceCombo.SelectedIndex == 1
                ? CoordinateSystemSource.CurrentUcs
                : CoordinateSystemSource.Wcs,
            UnitScale = scaleValid ? scale : 1.0d,
            DecimalPlaces = Math.Max(0, Math.Min(6, _decimalsCombo.SelectedIndex)),
            XPrefix = _xPrefixBox.Text ?? "",
            YPrefix = _yPrefixBox.Text ?? "",
            TextHeight = ResultOptions.TextHeight,
            StartStyle = _startStyleCombo.SelectedIndex switch
            {
                1 => LeaderStartStyle.Dot,
                2 => LeaderStartStyle.None,
                _ => LeaderStartStyle.Arrow
            }
        };
    }

    private void UpdatePreview()
    {
        var opts = BuildOptionsFromUi(out var valid);
        if (!valid)
        {
            _previewTopText.Text = "请输入大于 0 的有效单位系数";
            _previewBottomText.Text = "";
            return;
        }

        var (top, bottom) = opts.FormatCoordinates(500123.456d, 3123456.789d);
        _previewTopText.Text = top;
        _previewBottomText.Text = bottom;
    }

    private void PickHeight_Click(object sender, RoutedEventArgs e)
    {
        var opts = BuildOptionsFromUi(out _);
        ResultOptions = opts;
        RequestPickHeight = true;
        DialogResult = true;
        Close();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var opts = BuildOptionsFromUi(out var scaleValid);
        if (!scaleValid)
        {
            MessageBox.Show("单位系数必须是大于 0 的数字（例如 1 或 0.001）。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (!double.TryParse((_heightBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
            || height <= 0d
            || double.IsNaN(height)
            || double.IsInfinity(height))
        {
            MessageBox.Show("字高必须是大于 0 的数字。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        opts.TextHeight = height;
        opts.Normalize();
        ResultOptions = opts;
        RequestPickHeight = false;
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
