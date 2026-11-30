using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;

namespace ZwcadBatchPlot;

public sealed partial class ScaleSettingsDialog : Window
{
    private sealed class ScaleItem
    {
        public double Value { get; set; }
        public bool IsBuiltIn { get; set; }
        public override string ToString()
            => IsBuiltIn ? PaperSizeDetector.ToScaleText(Value) : $"{PaperSizeDetector.ToScaleText(Value)}  (自定义)";
    }

    private readonly AppSettings _settings;
    private bool _loading;

    public bool Changed { get; private set; }

    public ScaleSettingsDialog(AppSettings settings)
    {
        _settings = settings;
        _loading = true;
        InitializeComponent();

        _fourLineCheck.IsChecked = _settings.RecognizeFourLineRectangleFrames;
        _hideFrameCheck.IsChecked = _settings.HideFrameBoundaryWhenPlotting;
        _transparencyCheck.IsChecked = _settings.PlotTransparency;
        _objectLineweightCheck.IsChecked = _settings.PlotObjectLineweights;
        _toleranceBox.Text = _settings.PaperMatchToleranceMm.ToString("0.##", CultureInfo.InvariantCulture);

        RefreshScaleList();
        _loading = false;
    }

    private void RefreshScaleList()
    {
        _scaleList.Items.Clear();
        var items = new List<ScaleItem>();
        foreach (var scale in PaperSizeDetector.BuiltInScales)
        {
            if (_settings.RemovedBuiltInScales.Any(x => Math.Abs(x - scale) < 1e-6))
            {
                continue;
            }

            items.Add(new ScaleItem { Value = scale, IsBuiltIn = true });
        }

        foreach (var scale in _settings.CustomScales)
        {
            if (!items.Any(x => Math.Abs(x.Value - scale) < 1e-6))
            {
                items.Add(new ScaleItem { Value = scale, IsBuiltIn = false });
            }
        }

        foreach (var item in items.OrderBy(x => x.Value))
        {
            _scaleList.Items.Add(item);
        }
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        _settings.RecognizeFourLineRectangleFrames = _fourLineCheck.IsChecked == true;
        _settings.HideFrameBoundaryWhenPlotting = _hideFrameCheck.IsChecked == true;
        _settings.PlotTransparency = _transparencyCheck.IsChecked == true;
        _settings.PlotObjectLineweights = _objectLineweightCheck.IsChecked == true;
        AppSettingsStore.TrySave(_settings);
        Changed = true;
    }

    private void Tolerance_LostFocus(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (double.TryParse((_toleranceBox.Text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var mm)
            && mm > 0d && mm <= 50d)
        {
            _settings.PaperMatchToleranceMm = mm;
            AppSettingsStore.TrySave(_settings);
            Changed = true;
        }
        else
        {
            _toleranceBox.Text = _settings.PaperMatchToleranceMm.ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    private void AddScale_Click(object sender, RoutedEventArgs e)
    {
        if (!PaperSizeDetector.TryParseScale(_newScaleBox.Text ?? "", out var scale) || scale <= 0)
        {
            MessageBox.Show("无法识别比例。请输入如 1:125、125 或 2:1。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _settings.RemovedBuiltInScales.RemoveAll(x => Math.Abs(x - scale) < 1e-6);
        var isBuiltIn = PaperSizeDetector.BuiltInScales.Any(x => Math.Abs(x - scale) < 1e-6);
        if (!isBuiltIn && !_settings.CustomScales.Any(x => Math.Abs(x - scale) < 1e-6))
        {
            _settings.CustomScales.Add(scale);
        }

        AppSettingsStore.TrySave(_settings);
        _newScaleBox.Text = "";
        RefreshScaleList();
        Changed = true;
    }

    private void RemoveScale_Click(object sender, RoutedEventArgs e)
    {
        var selected = _scaleList.SelectedItems.Cast<ScaleItem>().ToList();
        if (selected.Count == 0)
        {
            return;
        }

        foreach (var item in selected)
        {
            if (item.IsBuiltIn)
            {
                if (!_settings.RemovedBuiltInScales.Any(x => Math.Abs(x - item.Value) < 1e-6))
                {
                    _settings.RemovedBuiltInScales.Add(item.Value);
                }
            }
            else
            {
                _settings.CustomScales.RemoveAll(x => Math.Abs(x - item.Value) < 1e-6);
            }
        }

        AppSettingsStore.TrySave(_settings);
        RefreshScaleList();
        Changed = true;
    }

    private void ResetScales_Click(object sender, RoutedEventArgs e)
    {
        _settings.RemovedBuiltInScales.Clear();
        _settings.CustomScales.Clear();
        AppSettingsStore.TrySave(_settings);
        RefreshScaleList();
        Changed = true;
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = Changed;
        Close();
    }
}
