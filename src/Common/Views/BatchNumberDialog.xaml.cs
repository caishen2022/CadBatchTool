using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace ZwcadBatchPlot;

public sealed partial class BatchNumberDialog : Window
{
    private bool _initializing;

    public TextNumberingOptions ResultOptions { get; private set; }
    public bool RequestPickHeight { get; private set; }

    public BatchNumberDialog(TextNumberingOptions initial)
    {
        ResultOptions = initial.Clone();
        ResultOptions.Normalize();

        _initializing = true;
        InitializeComponent();

        _padDigitsCombo.Items.Add("0 (不补零)");
        for (var i = 1; i <= 8; i++)
        {
            _padDigitsCombo.Items.Add($"{i} 位 (如 {1.ToString(CultureInfo.InvariantCulture).PadLeft(i, '0')})");
        }

        _startBox.Text = ResultOptions.Rule.StartNumber.ToString(CultureInfo.InvariantCulture);
        _stepBox.Text = ResultOptions.Rule.Step.ToString(CultureInfo.InvariantCulture);
        _directionCombo.SelectedIndex = ResultOptions.Rule.Descending ? 1 : 0;
        _padDigitsCombo.SelectedIndex = Math.Max(0, Math.Min(8, ResultOptions.Rule.ZeroPadDigits));
        _prefixBox.Text = ResultOptions.Rule.Prefix;
        _suffixBox.Text = ResultOptions.Rule.Suffix;
        _heightBox.Text = ResultOptions.TextHeight.ToString("0.###", CultureInfo.InvariantCulture);
        _frameStyleCombo.SelectedIndex = (int)ResultOptions.FrameStyle;

        _initializing = false;
        UpdatePreview();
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
            UpdatePreview();
        }
    }

    private void UpdatePreview()
    {
        var rule = BuildRuleFromInputs(out var valid);
        _previewText.Text = valid
            ? rule.FormatPreview(4)
            : "请输入有效的整数起始值与正整数步长";
    }

    private NumberingOptions BuildRuleFromInputs(out bool valid)
    {
        var okStart = int.TryParse((_startBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start);
        var okStep = int.TryParse((_stepBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var step) && step >= 1;
        valid = okStart && okStep;

        return new NumberingOptions
        {
            Prefix = _prefixBox.Text ?? "",
            Suffix = _suffixBox.Text ?? "",
            StartNumber = okStart ? start : 1,
            Step = okStep ? step : 1,
            Descending = _directionCombo.SelectedIndex == 1,
            ZeroPadDigits = Math.Max(0, _padDigitsCombo.SelectedIndex)
        };
    }

    private bool TryCaptureOptions(out TextNumberingOptions options, out string error)
    {
        options = ResultOptions.Clone();
        error = "";

        var rule = BuildRuleFromInputs(out var ruleValid);
        if (!ruleValid)
        {
            error = "起始值必须为整数，步长必须为大于等于 1 的正整数。";
            return false;
        }

        if (!double.TryParse((_heightBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var height)
            || height <= 0d
            || double.IsNaN(height)
            || double.IsInfinity(height))
        {
            error = "字高必须是大于 0 的数字。";
            return false;
        }

        options.Rule = rule;
        options.TextHeight = height;
        options.FrameStyle = _frameStyleCombo.SelectedIndex switch
        {
            1 => NumberFrameStyle.Circle,
            2 => NumberFrameStyle.Box,
            _ => NumberFrameStyle.None
        };
        options.Normalize();
        return true;
    }

    private void PickHeight_Click(object sender, RoutedEventArgs e)
    {
        // 先保留当前其他输入项，再返回 CAD 量取字高
        var rule = BuildRuleFromInputs(out _);
        ResultOptions.Rule = rule;
        ResultOptions.FrameStyle = _frameStyleCombo.SelectedIndex switch
        {
            1 => NumberFrameStyle.Circle,
            2 => NumberFrameStyle.Box,
            _ => NumberFrameStyle.None
        };
        RequestPickHeight = true;
        DialogResult = true;
        Close();
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (!TryCaptureOptions(out var options, out var error))
        {
            MessageBox.Show(error, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        ResultOptions = options;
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
