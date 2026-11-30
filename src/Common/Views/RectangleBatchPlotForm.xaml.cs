using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ZwcadBatchPlot;

/// <summary>
/// 通用型批量打印面板（WPF 非模态窗口，命令 BPLOT）。
/// 支持：框选/全图自动识别矩形图框（闭合多段线/四直线/块参照外框）、
/// 实体打印机直打 + PDF 输出（单页/合并书签）、
/// 标准比例自动匹配 + 布满图纸(Fit)双策略、以及自定义 PDF 编号命名规则。
/// </summary>
public sealed partial class RectangleBatchPlotForm : Window
{
    private sealed class MarginOption
    {
        public double Value { get; set; }
        public override string ToString() => Value > 0
            ? $"+{Value:0.#}"
            : $"-{Math.Abs(Value):0.#}";
    }

    private sealed class Row : INotifyPropertyChanged
    {
        private string _sequenceText = "";
        private string _outputDisplayName = "";
        private string _paperChoice = "";
        private bool _allowPerRowPaperChoice = true;
        private IReadOnlyList<PaperDetection> _options = Array.Empty<PaperDetection>();
        private IReadOnlyList<string> _paperOptions = Array.Empty<string>();

        public event PropertyChangedEventHandler? PropertyChanged;

        public PlotJob Job { get; set; } = new();

        public IReadOnlyList<PaperDetection> Options
        {
            get => _options;
            set
            {
                _options = value ?? Array.Empty<PaperDetection>();
                _paperOptions = _options.Select(PaperSizeDetector.FormatOption).ToList();
                OnPropertyChanged(nameof(PaperOptions));
            }
        }

        public IReadOnlyList<string> PaperOptions => _paperOptions;

        public bool Selected
        {
            get => Job.Selected;
            set
            {
                if (Job.Selected == value) return;
                Job.Selected = value;
                OnPropertyChanged(nameof(Selected));
            }
        }

        public string SequenceText
        {
            get => _sequenceText;
            set
            {
                if (string.Equals(_sequenceText, value, StringComparison.Ordinal)) return;
                _sequenceText = value;
                OnPropertyChanged(nameof(SequenceText));
            }
        }

        public string OutputDisplayName
        {
            get => _outputDisplayName;
            set
            {
                if (string.Equals(_outputDisplayName, value, StringComparison.Ordinal)) return;
                _outputDisplayName = value;
                OnPropertyChanged(nameof(OutputDisplayName));
            }
        }

        public string SpaceName => Job.SpaceName;
        public string SizeText => Job.SizeText;

        public string PaperChoice
        {
            get => _paperChoice;
            set
            {
                if (string.Equals(_paperChoice, value, StringComparison.Ordinal)) return;
                _paperChoice = value;
                OnPropertyChanged(nameof(PaperChoice));
            }
        }

        public bool AllowPerRowPaperChoice
        {
            get => _allowPerRowPaperChoice;
            set
            {
                if (_allowPerRowPaperChoice == value) return;
                _allowPerRowPaperChoice = value;
                OnPropertyChanged(nameof(AllowPerRowPaperChoice));
            }
        }

        public void SetFitDisplay(string fitText)
        {
            _paperOptions = new[] { fitText };
            OnPropertyChanged(nameof(PaperOptions));
            PaperChoice = fitText;
            AllowPerRowPaperChoice = false;
        }

        public void RestoreStandardOptions()
        {
            _paperOptions = _options.Select(PaperSizeDetector.FormatOption).ToList();
            OnPropertyChanged(nameof(PaperOptions));
            AllowPerRowPaperChoice = true;
            var current = _options.FirstOrDefault(x =>
                string.Equals(x.PaperName, Job.PaperName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(x.ScaleText, Job.ScaleText, StringComparison.OrdinalIgnoreCase))
                ?? _options.FirstOrDefault();
            if (current != null)
            {
                PaperChoice = PaperSizeDetector.FormatOption(current);
            }
        }

        private void OnPropertyChanged(string propertyName)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private readonly Document _document;
    private readonly AppSettings _settings;
    private readonly TemporarySequenceOverlay _overlay;
    private readonly BindingList<Row> _rows = new();

    private IReadOnlyList<PlotterService.PlotDeviceEntry> _allDevices = Array.Empty<PlotterService.PlotDeviceEntry>();
    private IReadOnlyList<PlotterService.DeviceMediaEntry> _currentDeviceMedia = Array.Empty<PlotterService.DeviceMediaEntry>();
    private CancellationTokenSource? _printCts;
    private DispatcherTimer? _highlightTimer;
    private PlotJob? _highlightedJob;
    private PlotJob? _appliedHighlightJob;
    private bool _suppressUiEvents;
    private bool _suppressPaperEvents;
    private bool _isPrinting;

    private bool IsPhysicalPrinterMode => _outputModeCombo.SelectedIndex == 1;
    private bool IsFitToPaperMode => _scaleModeCombo.SelectedIndex == 1;

    public RectangleBatchPlotForm(Document document)
    {
        _document = document;
        _settings = AppSettingsStore.Load();
        _overlay = new TemporarySequenceOverlay(document);

        _suppressUiEvents = true;
        InitializeComponent();
        _grid.ItemsSource = _rows;

        InitMarginCombo();
        InitPdfPadCombo();
        RestoreSettingsToUi();
        LoadDevicesAndStyles();
        ApplyOutputModeUi();
        ApplyScaleModeUi();
        ApplySavePathModeUi();
        UpdatePdfNamingPreview();
        UpdateStatusBar();

        _suppressUiEvents = false;

        Closing += (_, _) => _printCts?.Cancel();
    }

    protected override void OnClosed(EventArgs e)
    {
        _highlightTimer?.Stop();
        try
        {
            _overlay.Dispose();
        }
        catch
        {
        }

        base.OnClosed(e);
    }

    // ── 初始化 ──

    private void InitMarginCombo()
    {
        var values = new[] { 1d, 2d, 3d, 5d, 10d, -1d, -2d, -3d, -5d, -10d };
        _marginCombo.Items.Clear();
        var selectedIndex = 0;
        for (var i = 0; i < values.Length; i++)
        {
            _marginCombo.Items.Add(new MarginOption { Value = values[i] });
            if (Math.Abs(values[i] - _settings.PaperMarginMm) < 1e-6)
            {
                selectedIndex = i;
            }
        }

        _marginCombo.SelectedIndex = selectedIndex;
    }

    private void InitPdfPadCombo()
    {
        _pdfPadCombo.Items.Clear();
        _pdfPadCombo.Items.Add("0 (无)");
        for (var i = 1; i <= 8; i++)
        {
            _pdfPadCombo.Items.Add($"{i} 位");
        }
    }

    private void RestoreSettingsToUi()
    {
        _outputModeCombo.SelectedIndex = _settings.OutputMode == PlotOutputMode.PhysicalPrinter ? 1 : 0;
        _scaleModeCombo.SelectedIndex = _settings.UseFitToPaperMode ? 1 : 0;
        _leaveMarginCheck.IsChecked = _settings.LeavePaperMargin;
        _marginCombo.IsEnabled = _settings.LeavePaperMargin && !_settings.UseFitToPaperMode;
        _includeNonStdCheck.IsChecked = _settings.IncludeNonStandardRectanglesInFitMode;

        _savePathModeCombo.SelectedIndex = Math.Max(0, Math.Min(2, _settings.SavePathMode));
        _mergePdfCheck.IsChecked = _settings.MergePdf;

        var rule = _settings.PdfNumbering;
        _pdfPrefixBox.Text = rule.Prefix;
        _pdfSuffixBox.Text = rule.Suffix;
        _pdfStartBox.Text = rule.StartNumber.ToString(CultureInfo.InvariantCulture);
        _pdfStepBox.Text = rule.Step.ToString(CultureInfo.InvariantCulture);
        _pdfDirCombo.SelectedIndex = rule.Descending ? 1 : 0;
        _pdfPadCombo.SelectedIndex = Math.Max(0, Math.Min(8, rule.ZeroPadDigits));
    }

    private void LoadDevicesAndStyles()
    {
        _allDevices = PlotterService.GetAvailablePlotDevices();
        PopulateDeviceCombo();

        var styles = PlotStyleManager.GetAvailableCtbStyles();
        _styleCombo.Items.Clear();
        _styleCombo.Items.Add("无");
        foreach (var style in styles)
        {
            _styleCombo.Items.Add(style);
        }

        var preferredStyle = PlotStyleManager.FindSavedStyle(styles, _settings.LastStyleSheet)
            ?? styles.FirstOrDefault(s => string.Equals(s, "monochrome.ctb", StringComparison.OrdinalIgnoreCase))
            ?? styles.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(preferredStyle))
        {
            var idx = _styleCombo.Items.IndexOf(preferredStyle);
            _styleCombo.SelectedIndex = idx >= 0 ? idx : 0;
        }
        else
        {
            _styleCombo.SelectedIndex = 0;
        }

        _styleSettingsButton.IsEnabled = _styleCombo.SelectedIndex > 0;
    }

    private void PopulateDeviceCombo()
    {
        _deviceCombo.Items.Clear();
        var filtered = IsPhysicalPrinterMode
            ? _allDevices.Where(d => !d.IsPdfDevice).ToList()
            : _allDevices.Where(d => d.IsPdfDevice).OrderBy(d => GetPdfDevicePriority(d.Name)).ToList();

        foreach (var dev in filtered)
        {
            _deviceCombo.Items.Add(dev);
        }

        if (_deviceCombo.Items.Count == 0)
        {
            _currentDeviceMedia = Array.Empty<PlotterService.DeviceMediaEntry>();
            PopulateFitPaperCombo();
            return;
        }

        var savedName = IsPhysicalPrinterMode ? _settings.LastPhysicalPrinter : _settings.LastPlotDevice;
        var matchedIndex = -1;
        if (!string.IsNullOrWhiteSpace(savedName))
        {
            for (var i = 0; i < filtered.Count; i++)
            {
                if (string.Equals(filtered[i].Name, savedName, StringComparison.OrdinalIgnoreCase))
                {
                    matchedIndex = i;
                    break;
                }
            }
        }

        _deviceCombo.SelectedIndex = matchedIndex >= 0 ? matchedIndex : 0;
        LoadDeviceMediaForFit();
    }

    private static int GetPdfDevicePriority(string name)
    {
        if (string.Equals(name, AcadPlotterInstaller.PreferredPdfPlotter, StringComparison.OrdinalIgnoreCase)) return 0;
        if (string.Equals(name, "DWG To PDF.pc3", StringComparison.OrdinalIgnoreCase)) return 1;
        if (name.IndexOf("AutoCAD PDF", StringComparison.OrdinalIgnoreCase) >= 0) return 2;
        return 3;
    }

    private void LoadDeviceMediaForFit()
    {
        var deviceName = GetSelectedDeviceName();
        _currentDeviceMedia = string.IsNullOrWhiteSpace(deviceName)
            ? Array.Empty<PlotterService.DeviceMediaEntry>()
            : PlotterService.GetDeviceMediaEntries(deviceName);
        PopulateFitPaperCombo();
    }

    private void PopulateFitPaperCombo()
    {
        _fitPaperCombo.Items.Clear();
        if (_currentDeviceMedia.Count == 0)
        {
            // 设备未返回介质时提供常用标准图幅兜底
            foreach (var fallback in new[]
            {
                new PlotterService.DeviceMediaEntry { CanonicalName = "", DisplayName = "A4 (297×210mm)", WidthMm = 297, HeightMm = 210 },
                new PlotterService.DeviceMediaEntry { CanonicalName = "", DisplayName = "A3 (420×297mm)", WidthMm = 420, HeightMm = 297 },
                new PlotterService.DeviceMediaEntry { CanonicalName = "", DisplayName = "A2 (594×420mm)", WidthMm = 594, HeightMm = 420 },
                new PlotterService.DeviceMediaEntry { CanonicalName = "", DisplayName = "A1 (841×594mm)", WidthMm = 841, HeightMm = 594 },
                new PlotterService.DeviceMediaEntry { CanonicalName = "", DisplayName = "A0 (1189×841mm)", WidthMm = 1189, HeightMm = 841 }
            })
            {
                _fitPaperCombo.Items.Add(fallback);
            }

            _fitPaperCombo.SelectedIndex = 1;
            return;
        }

        // 优先把含 A4/A3/A2/A1/A0 的常用介质排在前面
        var ordered = _currentDeviceMedia
            .OrderBy(m => GetCommonPaperRank(m))
            .ThenBy(m => m.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var item in ordered)
        {
            _fitPaperCombo.Items.Add(item);
        }

        var target = _settings.FitPaperName ?? "A3";
        var bestIdx = ordered.FindIndex(m =>
            string.Equals(m.CanonicalName, target, StringComparison.OrdinalIgnoreCase)
            || string.Equals(m.DisplayName, target, StringComparison.OrdinalIgnoreCase)
            || m.DisplayName.IndexOf(target, StringComparison.OrdinalIgnoreCase) >= 0);
        if (bestIdx < 0)
        {
            bestIdx = ordered.FindIndex(m => m.DisplayName.IndexOf("A3", StringComparison.OrdinalIgnoreCase) >= 0);
        }
        if (bestIdx < 0)
        {
            bestIdx = ordered.FindIndex(m => m.DisplayName.IndexOf("A4", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        _fitPaperCombo.SelectedIndex = bestIdx >= 0 ? bestIdx : 0;
    }

    private static int GetCommonPaperRank(PlotterService.DeviceMediaEntry m)
    {
        var text = (m.DisplayName + " " + m.CanonicalName).ToUpperInvariant();
        var fullBleedBonus = text.Contains("FULL_BLEED") || text.Contains("FULL BLEED") || text.Contains("无边距") ? 0 : 10;
        if (text.Contains("A3")) return 0 + fullBleedBonus;
        if (text.Contains("A4")) return 1 + fullBleedBonus;
        if (text.Contains("A2")) return 2 + fullBleedBonus;
        if (text.Contains("A1")) return 3 + fullBleedBonus;
        if (text.Contains("A0")) return 4 + fullBleedBonus;
        return 50;
    }

    private string GetSelectedDeviceName()
        => (_deviceCombo.SelectedItem as PlotterService.PlotDeviceEntry)?.Name ?? "";

    private string GetSelectedStyleSheet()
    {
        var raw = _styleCombo.SelectedItem?.ToString() ?? "";
        return string.Equals(raw, "无", StringComparison.Ordinal) ? "" : raw;
    }

    private PlotterService.DeviceMediaEntry? GetSelectedFitPaper()
        => _fitPaperCombo.SelectedItem as PlotterService.DeviceMediaEntry;

    // ── UI 状态联动 ──

    private void ApplyOutputModeUi()
    {
        _pdfSection.Visibility = IsPhysicalPrinterMode
            ? System.Windows.Visibility.Collapsed
            : System.Windows.Visibility.Visible;
        _printButton.Content = _isPrinting
            ? "停止打印"
            : (IsPhysicalPrinterMode ? "直接打印" : "开始出 PDF");
        RefreshRowOutputNamesAndOverlay();
    }

    private void ApplyScaleModeUi()
    {
        var fit = IsFitToPaperMode;
        _fitPaperPanel.Visibility = fit
            ? System.Windows.Visibility.Visible
            : System.Windows.Visibility.Collapsed;
        _leaveMarginCheck.IsEnabled = !fit;
        _marginCombo.IsEnabled = !fit && _leaveMarginCheck.IsChecked == true;
        RefreshRowPaperDisplay();
    }

    private void ApplySavePathModeUi()
    {
        var mode = _savePathModeCombo.SelectedIndex;
        var sourceDir = GetSourceDrawingDirectory();
        if (mode == 0)
        {
            _outputDirectoryBox.Text = sourceDir;
            _outputDirectoryBox.IsReadOnly = true;
            _browseBtn.IsEnabled = false;
        }
        else if (mode == 1)
        {
            _outputDirectoryBox.Text = string.IsNullOrWhiteSpace(sourceDir) ? "" : Path.Combine(sourceDir, "PDF");
            _outputDirectoryBox.IsReadOnly = true;
            _browseBtn.IsEnabled = false;
        }
        else
        {
            var custom = string.IsNullOrWhiteSpace(_settings.CustomOutputDirectoryPath)
                ? (string.IsNullOrWhiteSpace(sourceDir) ? "" : Path.Combine(sourceDir, "PDF"))
                : _settings.CustomOutputDirectoryPath;
            _outputDirectoryBox.Text = custom;
            _outputDirectoryBox.IsReadOnly = false;
            _browseBtn.IsEnabled = true;
        }

        RefreshRowOutputNamesAndOverlay();
    }

    private string GetSourceDrawingDirectory()
    {
        try
        {
            var file = _document.Database.Filename;
            if (!string.IsNullOrWhiteSpace(file))
            {
                return Path.GetDirectoryName(file) ?? "";
            }
        }
        catch
        {
        }

        return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
    }

    private NumberingOptions ReadPdfNumberingFromUi()
    {
        var okStart = int.TryParse((_pdfStartBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start);
        var okStep = int.TryParse((_pdfStepBox.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var step) && step >= 1;
        return new NumberingOptions
        {
            Prefix = _pdfPrefixBox.Text ?? "",
            Suffix = _pdfSuffixBox.Text ?? "",
            StartNumber = okStart ? start : 1,
            Step = okStep ? step : 1,
            Descending = _pdfDirCombo.SelectedIndex == 1,
            ZeroPadDigits = Math.Max(0, _pdfPadCombo.SelectedIndex)
        };
    }

    private void UpdatePdfNamingPreview()
    {
        var rule = ReadPdfNumberingFromUi();
        _pdfNamingPreview.Text = "示例: " + rule.FormatPreview(2, ".pdf");
    }

    private void RefreshRowPaperDisplay()
    {
        _suppressPaperEvents = true;
        try
        {
            var fit = IsFitToPaperMode;
            var fitMedia = GetSelectedFitPaper();
            var fitText = fitMedia != null ? $"布满图纸 | {fitMedia.DisplayName}" : "布满图纸 (Fit)";

            foreach (var row in _rows)
            {
                if (fit)
                {
                    row.SetFitDisplay(fitText);
                }
                else
                {
                    row.RestoreStandardOptions();
                }
            }
        }
        finally
        {
            _suppressPaperEvents = false;
        }
    }

    private void RefreshRowOutputNamesAndOverlay()
    {
        var rule = ReadPdfNumberingFromUi();
        var outDir = (_outputDirectoryBox.Text ?? "").Trim();
        var printSeq = 0;

        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            if (row.Selected)
            {
                var label = rule.FormatAt(printSeq);
                row.SequenceText = label;
                row.Job.DrawingNumber = label;
                if (IsPhysicalPrinterMode)
                {
                    row.OutputDisplayName = $"[直打] {label}";
                    row.Job.DisplayOutputFileName = label;
                    row.Job.OutputPath = "";
                }
                else
                {
                    var safeStem = FileNameSanitizer.Clean(label);
                    if (string.IsNullOrWhiteSpace(safeStem))
                    {
                        safeStem = (printSeq + 1).ToString("D3", CultureInfo.InvariantCulture);
                    }

                    var fileName = safeStem + ".pdf";
                    row.OutputDisplayName = fileName;
                    row.Job.DisplayOutputFileName = fileName;
                    row.Job.OutputPath = string.IsNullOrWhiteSpace(outDir) ? fileName : Path.Combine(outDir, fileName);
                }

                printSeq++;
            }
            else
            {
                row.SequenceText = "-";
                row.OutputDisplayName = "(已跳过)";
            }
        }

        UpdateStatusBar();
        RefreshCadOverlay();
    }

    private void UpdateStatusBar()
    {
        var total = _rows.Count;
        var selected = _rows.Count(r => r.Selected);
        var modeText = IsPhysicalPrinterMode ? "实体打印" : "输出 PDF";
        var scaleText = IsFitToPaperMode ? "布满图纸(Fit)" : "自动匹配标准比例";
        _status.Text = total == 0
            ? $"就绪 | {modeText} · {scaleText} — 请点击「框选图框扫描」或「扫描当前图」开始"
            : $"共识别 {total} 个矩形图框，已勾选打印 {selected} 张 | {modeText} · {scaleText}";
    }

    private void RefreshCadOverlay()
    {
        try
        {
            var jobs = _rows.Select(r => r.Job).ToList();
            if (jobs.Count == 0)
            {
                _overlay.Clear();
                return;
            }

            _overlay.Show(jobs, _highlightedJob, (job, idx) =>
                string.IsNullOrWhiteSpace(job.DrawingNumber) ? (idx + 1).ToString() : job.DrawingNumber);
            _appliedHighlightJob = _highlightedJob;
        }
        catch
        {
        }
    }

    // ── 扫描逻辑 ──

    private void ScanSelectedObjects_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting) return;

        Hide();
        try
        {
            CadWindowFocus.ActivateCadWindow();
            var filter = ObjectSelectionPrompt.RectangleFrameFilter(_settings.RecognizeFourLineRectangleFrames);
            var prompt = ObjectSelectionPrompt.Prompt(
                _document.Editor,
                "\n请选择矩形图框对象（闭合多段线/四直线/图块），未选时右键可选范围: ",
                filter);

            if (prompt.Cancelled)
            {
                return;
            }

            var includeNonStd = _includeNonStdCheck.IsChecked == true || IsFitToPaperMode;
            List<RectangleFrameScanner.Result> scanned;
            using (var session = RectangleScanProgressSession.Start(this))
            {
                scanned = prompt.Scope is { } scope
                    ? RectangleFrameScanner.ScanScope(
                        _document,
                        scope,
                        progress: session.Progress,
                        cancellationToken: session.Token,
                        includeNonStandardRectangles: includeNonStd)
                    : RectangleFrameScanner.ScanSelection(
                        _document,
                        prompt.SelectedIds,
                        progress: session.Progress,
                        cancellationToken: session.Token,
                        includeNonStandardRectangles: includeNonStd);
            }

            ApplyScanResults(scanned);
        }
        catch (OperationCanceledException)
        {
            _status.Text = "已取消扫描。";
        }
        catch (Exception ex)
        {
            MessageBox.Show("扫描图框失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Show();
            Activate();
        }
    }

    private void ScanCurrentDrawing_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting) return;

        var scope = BatchPlotCommands.PromptScanScope(this);
        if (scope == null)
        {
            return;
        }

        try
        {
            var includeNonStd = _includeNonStdCheck.IsChecked == true || IsFitToPaperMode;
            List<RectangleFrameScanner.Result> scanned;
            using (var session = RectangleScanProgressSession.Start(this))
            {
                scanned = RectangleFrameScanner.ScanScope(
                    _document,
                    scope.Value,
                    progress: session.Progress,
                    cancellationToken: session.Token,
                    includeNonStandardRectangles: includeNonStd);
            }

            ApplyScanResults(scanned);
        }
        catch (OperationCanceledException)
        {
            _status.Text = "已取消扫描。";
        }
        catch (Exception ex)
        {
            MessageBox.Show("扫描当前图失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ApplyScanResults(List<RectangleFrameScanner.Result> results)
    {
        if (results.Count == 0)
        {
            MessageBox.Show(
                "未识别到符合条件的矩形图框。\n\n提示：如果是自定义非标准长宽比矩形，可勾选「包含非标比例矩形」或切换至「布满图纸 (Fit)」模式后重新扫描。",
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var byJob = results.ToDictionary(r => r.Job);
        var sortedJobs = SpatialSorter.SortByLayout(
            results.Select(r => r.Job).ToList(),
            _settings.SortOrderHorizontalFirst);

        _rows.Clear();
        _highlightedJob = null;
        _appliedHighlightJob = null;

        foreach (var job in sortedJobs)
        {
            var res = byJob[job];
            var row = new Row
            {
                Job = job,
                Options = res.PaperOptions
            };
            if (res.PaperOptions.Count > 0)
            {
                row.PaperChoice = PaperSizeDetector.FormatOption(res.PaperOptions[0]);
            }

            _rows.Add(row);
        }

        RefreshRowPaperDisplay();
        RefreshRowOutputNamesAndOverlay();
    }

    private void ClearRows_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting || _rows.Count == 0) return;
        _rows.Clear();
        _highlightedJob = null;
        _appliedHighlightJob = null;
        RefreshCadOverlay();
        UpdateStatusBar();
    }

    // ── 工具按钮 ──

    private void BatchNumber_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting) return;
        Hide();
        try
        {
            CadWindowFocus.ActivateCadWindow();
            BatchNumberCommands.Execute(_document);
        }
        catch (Exception ex)
        {
            MessageBox.Show("逐点批量编号执行失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Show();
            Activate();
        }
    }

    private void CoordLabel_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting) return;
        Hide();
        try
        {
            CadWindowFocus.ActivateCadWindow();
            CoordLabelCommands.Execute(_document);
        }
        catch (Exception ex)
        {
            MessageBox.Show("坐标引线标注执行失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Show();
            Activate();
        }
    }

    private void LengthAreaStat_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting) return;
        Hide();
        try
        {
            CadWindowFocus.ActivateCadWindow();
            LengthAreaStatCommands.Execute(_document);
        }
        catch (Exception ex)
        {
            MessageBox.Show("长度与面积统计执行失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            Show();
            Activate();
        }
    }

    private void SortSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new SortOrderDialog(_settings.SortOrderHorizontalFirst) { Owner = this };
        if (CadDialog.ShowModal(dialog) != true)
        {
            return;
        }

        _settings.SortOrderHorizontalFirst = dialog.HorizontalFirst;
        AppSettingsStore.TrySave(_settings);

        if (_rows.Count > 1)
        {
            var byJob = _rows.ToDictionary(r => r.Job);
            var sorted = SpatialSorter.SortByLayout(_rows.Select(r => r.Job).ToList(), _settings.SortOrderHorizontalFirst);
            _rows.Clear();
            foreach (var job in sorted)
            {
                _rows.Add(byJob[job]);
            }

            RefreshRowOutputNamesAndOverlay();
        }
    }

    private void ScaleSettings_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ScaleSettingsDialog(_settings) { Owner = this };
        CadDialog.ShowModal(dialog);
    }

    private void UninstallPlugin_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting) return;
        new BatchPlotCommands().UninstallPlugin();
    }

    // ── 选项联动事件 ──

    private void OutputMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.OutputMode = IsPhysicalPrinterMode ? PlotOutputMode.PhysicalPrinter : PlotOutputMode.Pdf;
        AppSettingsStore.TrySave(_settings);

        _suppressUiEvents = true;
        PopulateDeviceCombo();
        _suppressUiEvents = false;

        ApplyOutputModeUi();
        RefreshRowPaperDisplay();
    }

    private void Device_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        var dev = GetSelectedDeviceName();
        if (IsPhysicalPrinterMode)
        {
            _settings.LastPhysicalPrinter = dev;
        }
        else
        {
            _settings.LastPlotDevice = dev;
        }

        AppSettingsStore.TrySave(_settings);
        _suppressUiEvents = true;
        LoadDeviceMediaForFit();
        _suppressUiEvents = false;
        RefreshRowPaperDisplay();
    }

    private void Style_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _styleSettingsButton.IsEnabled = _styleCombo.SelectedIndex > 0;
        if (_suppressUiEvents) return;
        _settings.LastStyleSheet = GetSelectedStyleSheet();
        AppSettingsStore.TrySave(_settings);
    }

    private void StyleSettings_Click(object sender, RoutedEventArgs e)
    {
        var style = GetSelectedStyleSheet();
        if (!string.IsNullOrWhiteSpace(style))
        {
            PlotStyleManager.EditSelectedStyle(this, style);
        }
    }

    private void ScaleMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.UseFitToPaperMode = IsFitToPaperMode;
        AppSettingsStore.TrySave(_settings);
        ApplyScaleModeUi();
        UpdateStatusBar();
    }

    private void FitPaper_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        var media = GetSelectedFitPaper();
        if (media != null)
        {
            _settings.FitPaperName = string.IsNullOrWhiteSpace(media.CanonicalName) ? media.DisplayName : media.CanonicalName;
            AppSettingsStore.TrySave(_settings);
        }

        RefreshRowPaperDisplay();
    }

    private void LeaveMargin_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.LeavePaperMargin = _leaveMarginCheck.IsChecked == true;
        _marginCombo.IsEnabled = _settings.LeavePaperMargin && !IsFitToPaperMode;
        AppSettingsStore.TrySave(_settings);
    }

    private void Margin_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (_marginCombo.SelectedItem is MarginOption opt)
        {
            _settings.PaperMarginMm = opt.Value;
            AppSettingsStore.TrySave(_settings);
        }
    }

    private void IncludeNonStd_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.IncludeNonStandardRectanglesInFitMode = _includeNonStdCheck.IsChecked == true;
        AppSettingsStore.TrySave(_settings);
    }

    private void SavePathMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.SavePathMode = Math.Max(0, _savePathModeCombo.SelectedIndex);
        AppSettingsStore.TrySave(_settings);
        ApplySavePathModeUi();
    }

    private void OutputDirectory_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        if (_savePathModeCombo.SelectedIndex == 2)
        {
            _settings.CustomOutputDirectoryPath = (_outputDirectoryBox.Text ?? "").Trim();
            AppSettingsStore.TrySave(_settings);
        }

        RefreshRowOutputNamesAndOverlay();
    }

    private void BrowseOutputDirectory_Click(object sender, RoutedEventArgs e)
    {
        using var dialog = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择 PDF 输出文件夹",
            SelectedPath = Directory.Exists(_outputDirectoryBox.Text) ? _outputDirectoryBox.Text : GetSourceDrawingDirectory()
        };

        if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dialog.SelectedPath))
        {
            _settings.SavePathMode = 2;
            _settings.CustomOutputDirectoryPath = dialog.SelectedPath;
            AppSettingsStore.TrySave(_settings);
            _suppressUiEvents = true;
            _savePathModeCombo.SelectedIndex = 2;
            _outputDirectoryBox.Text = dialog.SelectedPath;
            _outputDirectoryBox.IsReadOnly = false;
            _browseBtn.IsEnabled = true;
            _suppressUiEvents = false;
            RefreshRowOutputNamesAndOverlay();
        }
    }

    private void MergePdf_Changed(object sender, RoutedEventArgs e)
    {
        if (_suppressUiEvents) return;
        _settings.MergePdf = _mergePdfCheck.IsChecked == true;
        AppSettingsStore.TrySave(_settings);
    }

    private void PdfNumbering_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        SavePdfNumberingAndRefresh();
    }

    private void PdfNumberingCombo_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUiEvents) return;
        SavePdfNumberingAndRefresh();
    }

    private void SavePdfNumberingAndRefresh()
    {
        var rule = ReadPdfNumberingFromUi();
        _settings.PdfNumbering = rule;
        AppSettingsStore.TrySave(_settings);
        UpdatePdfNamingPreview();
        RefreshRowOutputNamesAndOverlay();
    }

    // ── 表格与高亮交互 ──

    private void Grid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var selectedRow = _grid.SelectedItem as Row;
        _highlightedJob = selectedRow?.Job;

        if (_highlightTimer == null)
        {
            _highlightTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            _highlightTimer.Tick += (_, _) =>
            {
                _highlightTimer.Stop();
                if (!ReferenceEquals(_appliedHighlightJob, _highlightedJob))
                {
                    try
                    {
                        _overlay.SetHighlight(_highlightedJob);
                        _appliedHighlightJob = _highlightedJob;
                    }
                    catch
                    {
                    }
                }
            };
        }

        _highlightTimer.Stop();
        _highlightTimer.Start();
    }

    private void PrintCheck_Click(object sender, RoutedEventArgs e)
    {
        RefreshRowOutputNamesAndOverlay();
    }

    private void PaperChoice_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPaperEvents || IsFitToPaperMode) return;
        if (sender is not ComboBox combo || combo.DataContext is not Row row) return;
        var selectedText = combo.SelectedItem?.ToString();
        if (string.IsNullOrWhiteSpace(selectedText)) return;

        var matched = row.Options.FirstOrDefault(x =>
            string.Equals(PaperSizeDetector.FormatOption(x), selectedText, StringComparison.Ordinal));
        if (matched != null)
        {
            ApplyPaperDetectionToJob(row.Job, matched);
        }
    }

    private static void ApplyPaperDetectionToJob(PlotJob job, PaperDetection paper)
    {
        job.PaperName = paper.PaperName;
        job.ScaleText = paper.ScaleText;
        job.PaperWidthMm = paper.PaperWidthMm;
        job.PaperHeightMm = paper.PaperHeightMm;
        job.PaperSizeText = $"{paper.PaperWidthMm:0.##} x {paper.PaperHeightMm:0.##} mm";
        job.DetectedRequiresCustomPaperRegistration = paper.RequiresCustomPaper;
        job.RequiresCustomPaperRegistration = paper.RequiresCustomPaper;
    }

    private void Grid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        _batchPaperItem.IsEnabled = !IsFitToPaperMode && _grid.SelectedItems.Count > 0;
    }

    private void BatchChangePaper_Click(object sender, RoutedEventArgs e)
    {
        if (IsFitToPaperMode) return;
        var selectedRows = _grid.SelectedItems.Cast<Row>().ToList();
        if (selectedRows.Count == 0) return;

        var firstOptions = selectedRows[0].Options;
        if (firstOptions.Count == 0) return;

        var dialog = new Window
        {
            Title = "批量修改纸张/比例",
            Width = 360,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Owner = this,
            FontFamily = new System.Windows.Media.FontFamily("Microsoft YaHei UI"),
            FontSize = 11
        };

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = $"为选中的 {selectedRows.Count} 个图框统一选择目标图幅：", Margin = new Thickness(0, 0, 0, 8) });
        var combo = new ComboBox { Height = 26 };
        foreach (var opt in firstOptions)
        {
            combo.Items.Add(PaperSizeDetector.FormatOption(opt));
        }

        combo.SelectedIndex = 0;
        panel.Children.Add(combo);

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        var cancel = new Button { Content = "取消", Width = 72, Height = 26, Margin = new Thickness(0, 0, 8, 0), IsCancel = true };
        var ok = new Button { Content = "确定", Width = 72, Height = 26, IsDefault = true };
        ok.Click += (_, _) => { dialog.DialogResult = true; dialog.Close(); };
        btnRow.Children.Add(cancel);
        btnRow.Children.Add(ok);
        panel.Children.Add(btnRow);
        dialog.Content = panel;

        if (CadDialog.ShowModal(dialog) != true || combo.SelectedIndex < 0)
        {
            return;
        }

        var chosenPaperName = firstOptions[combo.SelectedIndex].PaperName;
        _suppressPaperEvents = true;
        try
        {
            foreach (var row in selectedRows)
            {
                var target = row.Options.FirstOrDefault(x =>
                    string.Equals(x.PaperName, chosenPaperName, StringComparison.OrdinalIgnoreCase));
                if (target != null)
                {
                    ApplyPaperDetectionToJob(row.Job, target);
                    row.PaperChoice = PaperSizeDetector.FormatOption(target);
                }
            }
        }
        finally
        {
            _suppressPaperEvents = false;
        }
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.Selected = true;
        RefreshRowOutputNamesAndOverlay();
    }

    private void InvertSelect_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.Selected = !r.Selected;
        RefreshRowOutputNamesAndOverlay();
    }

    private void MarkNotPrint_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _grid.SelectedItems.Cast<Row>().ToList()) r.Selected = false;
        RefreshRowOutputNamesAndOverlay();
    }

    private void DeleteHighlighted_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _grid.SelectedItems.Cast<Row>().ToList()) _rows.Remove(r);
        RefreshRowOutputNamesAndOverlay();
    }

    // ── 预览与正式批量打印 ──

    private void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting) return;
        if (sender is not Button btn || btn.DataContext is not Row row) return;

        var deviceName = GetSelectedDeviceName();
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            MessageBox.Show("请先选择可用的打印设备。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var job = CloneJobForExecution(row.Job, isPdf: !IsPhysicalPrinterMode);
        if (!IsPhysicalPrinterMode && !job.UseFitToPaper && job.RequiresCustomPaperRegistration)
        {
            CustomPaperBatchPreparer.Prepare(new[] { job }, deviceName);
        }

        Hide();
        try
        {
            PendingPlotPreview.Start(new PendingPlotPreview.Request
            {
                Job = job,
                DeviceName = deviceName,
                StyleSheet = GetSelectedStyleSheet(),
                Document = _document,
                OnError = ex => Dispatcher.BeginInvoke(new Action(() =>
                    MessageBox.Show("打印预览失败：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error))),
                OnFinally = () => Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (IsLoaded)
                    {
                        Show();
                        Activate();
                    }
                }))
            }, Dispatcher);
        }
        catch (Exception ex)
        {
            Show();
            Activate();
            MessageBox.Show("无法启动打印预览：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void PrintOrStop_Click(object sender, RoutedEventArgs e)
    {
        if (_isPrinting)
        {
            _printCts?.Cancel();
            return;
        }

        RunBatchPrint();
    }

    private PlotJob CloneJobForExecution(PlotJob source, bool isPdf)
    {
        var fitMode = IsFitToPaperMode;
        var fitMedia = GetSelectedFitPaper();

        var job = new PlotJob
        {
            Selected = source.Selected,
            IsManualWindow = source.IsManualWindow,
            SourceFile = source.SourceFile,
            DisplayOutputFileName = source.DisplayOutputFileName,
            SpaceName = source.SpaceName,
            IsPaperSpace = source.IsPaperSpace,
            LayoutTabOrder = source.LayoutTabOrder,
            DrawingNumber = source.DrawingNumber,
            Title = source.Title,
            PaperName = source.PaperName,
            ScaleText = source.ScaleText,
            SizeText = source.SizeText,
            PaperSizeText = source.PaperSizeText,
            PaperWidthMm = source.PaperWidthMm,
            PaperHeightMm = source.PaperHeightMm,
            MinX = source.MinX,
            MinY = source.MinY,
            MaxX = source.MaxX,
            MaxY = source.MaxY,
            UsesUserCoordinateSystem = source.UsesUserCoordinateSystem,
            UcsMinX = source.UcsMinX,
            UcsMinY = source.UcsMinY,
            UcsMaxX = source.UcsMaxX,
            UcsMaxY = source.UcsMaxY,
            UcsOriginX = source.UcsOriginX,
            UcsOriginY = source.UcsOriginY,
            UcsOriginZ = source.UcsOriginZ,
            UcsXAxisX = source.UcsXAxisX,
            UcsXAxisY = source.UcsXAxisY,
            UcsXAxisZ = source.UcsXAxisZ,
            UcsYAxisX = source.UcsYAxisX,
            UcsYAxisY = source.UcsYAxisY,
            UcsYAxisZ = source.UcsYAxisZ,
            OutputPath = source.OutputPath,
            IsDcsWindow = source.IsDcsWindow,
            DetectedRequiresCustomPaperRegistration = source.DetectedRequiresCustomPaperRegistration,
            RequiresCustomPaperRegistration = source.RequiresCustomPaperRegistration,
            CornerPoints = source.CornerPoints == null ? null : (double[])source.CornerPoints.Clone(),
            UseFitToPaper = fitMode
        };

        if (fitMode && fitMedia != null)
        {
            job.FixedMediaName = fitMedia.CanonicalName;
            job.PaperName = fitMedia.DisplayName;
            if (fitMedia.WidthMm > 0 && fitMedia.HeightMm > 0)
            {
                job.PaperWidthMm = fitMedia.WidthMm;
                job.PaperHeightMm = fitMedia.HeightMm;
            }

            job.RequiresCustomPaperRegistration = false;
            job.LeavePaperMargin = false;
        }
        else
        {
            var leaveMargin = _leaveMarginCheck.IsChecked == true;
            var marginMm = (_marginCombo.SelectedItem as MarginOption)?.Value ?? 1d;
            job.LeavePaperMargin = leaveMargin;
            job.PaperMarginMm = marginMm;
            if (leaveMargin && marginMm > 0d && isPdf && job.PaperWidthMm > 0 && job.PaperHeightMm > 0)
            {
                job.EffectivePaperWidthMm = job.PaperWidthMm + marginMm * 2d;
                job.EffectivePaperHeightMm = job.PaperHeightMm + marginMm * 2d;
                job.RequiresCustomPaperRegistration = true;
            }
        }

        return job;
    }

    private void RunBatchPrint()
    {
        var selectedRows = _rows.Where(r => r.Selected).ToList();
        if (selectedRows.Count == 0)
        {
            MessageBox.Show("当前没有勾选任何待打印的图框。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var deviceName = GetSelectedDeviceName();
        if (string.IsNullOrWhiteSpace(deviceName))
        {
            MessageBox.Show(
                IsPhysicalPrinterMode
                    ? "未检测到可用的实体打印机。"
                    : "未检测到可用的 PDF 打印设备。",
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        var plotToFile = !IsPhysicalPrinterMode;
        var outDir = (_outputDirectoryBox.Text ?? "").Trim();
        if (plotToFile)
        {
            if (string.IsNullOrWhiteSpace(outDir))
            {
                MessageBox.Show("请先指定有效的 PDF 输出文件夹。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                Directory.CreateDirectory(outDir);
            }
            catch (Exception ex)
            {
                MessageBox.Show("无法创建输出文件夹：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
        }

        var mergePdf = plotToFile && _mergePdfCheck.IsChecked == true;
        var tempMergeDir = mergePdf ? Path.Combine(Path.GetTempPath(), "CadBatchTool_Merge_" + Guid.NewGuid().ToString("N")) : "";
        if (mergePdf)
        {
            Directory.CreateDirectory(tempMergeDir);
        }

        var jobs = new List<PlotJob>(selectedRows.Count);
        var reservedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < selectedRows.Count; i++)
        {
            var job = CloneJobForExecution(selectedRows[i].Job, isPdf: plotToFile);
            if (plotToFile)
            {
                var stem = Path.GetFileNameWithoutExtension(job.DisplayOutputFileName);
                if (string.IsNullOrWhiteSpace(stem))
                {
                    stem = (i + 1).ToString("D3", CultureInfo.InvariantCulture);
                }

                if (mergePdf)
                {
                    job.OutputPath = Path.Combine(tempMergeDir, $"{i + 1:D4}_{FileNameSanitizer.Clean(stem)}.pdf");
                }
                else
                {
                    job.OutputPath = FileNameSanitizer.MakeUnique(
                        outDir,
                        stem,
                        reservedPaths,
                        avoidExistingFile: _settings.AddSequenceWhenPdfExists,
                        extension: ".pdf",
                        createDirectory: false);
                }
            }

            jobs.Add(job);
        }

        _isPrinting = true;
        _printCts = new CancellationTokenSource();
        _printButton.Content = "停止打印";
        var styleSheet = GetSelectedStyleSheet();

        try
        {
            // 先临时隐藏 CAD 红色序号覆盖层，避免打印进图纸
            _overlay.Clear(repaint: true);

            if (plotToFile && !IsFitToPaperMode)
            {
                CustomPaperBatchPreparer.Prepare(jobs, deviceName);
            }

            List<PlotterService.PlotJobResult> results;
            using (var progress = BatchPrintProgressSession.Start(this, jobs.Count, () => _printCts?.Cancel()))
            {
                var doneCount = 0;
                results = PlotterService.PlotMany(
                    jobs,
                    deviceName,
                    styleSheet,
                    _document,
                    _settings,
                    beforeJob: job =>
                    {
                        doneCount++;
                        var label = string.IsNullOrWhiteSpace(job.DisplayOutputFileName) ? job.DrawingNumber : job.DisplayOutputFileName;
                        progress.Report(doneCount - 1, jobs.Count, $"正在打印 ({doneCount}/{jobs.Count}): {label}");
                    },
                    cancellationToken: _printCts.Token,
                    plotToFile: plotToFile);

                var succeeded = results.Where(r => r.Succeeded).ToList();
                var failed = results.Where(r => !r.Succeeded).ToList();
                string? mergedPath = null;

                if (mergePdf && succeeded.Count > 0)
                {
                    progress.SetPhase("正在合并 PDF…", $"共 {succeeded.Count} 页");
                    var dwgStem = Path.GetFileNameWithoutExtension(_document.Name);
                    if (string.IsNullOrWhiteSpace(dwgStem)) dwgStem = "BatchPlot";
                    var targetMergePath = FileNameSanitizer.MakeUnique(
                        outDir,
                        dwgStem + "_合并",
                        reservedPaths: null,
                        avoidExistingFile: true,
                        extension: ".pdf",
                        createDirectory: false);
                    var mergeInputs = succeeded.Select(r => new PdfMergeInput(
                        r.Job.OutputPath,
                        Path.GetFileNameWithoutExtension(r.Job.DisplayOutputFileName),
                        r.Job.PaperName,
                        r.Job.PaperWidthMm,
                        r.Job.PaperHeightMm)).ToList();
                    PdfDocumentService.Merge(mergeInputs, targetMergePath, addFileNameBookmarks: true);
                    mergedPath = targetMergePath;
                }

                progress.Report(jobs.Count, jobs.Count, "打印完成");

                var summary = plotToFile
                    ? (mergedPath != null
                        ? $"批量出图完成！成功 {succeeded.Count} 张，失败 {failed.Count} 张。\n\n合并 PDF：\n{mergedPath}"
                        : $"批量出图完成！成功 {succeeded.Count} 张，失败 {failed.Count} 张。\n\n输出目录：\n{outDir}")
                    : $"已向实体打印机 [{deviceName}] 发送 {succeeded.Count} 张图纸，失败 {failed.Count} 张。";

                if (failed.Count > 0)
                {
                    var errorPreview = string.Join("\n", failed.Take(5).Select(f =>
                        $"• {f.Job.DrawingNumber}: {f.Error?.Message}"));
                    summary += "\n\n失败详情：\n" + errorPreview;
                }

                MessageBox.Show(summary, Title, MessageBoxButton.OK,
                    failed.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

                if (plotToFile && succeeded.Count > 0)
                {
                    if (mergedPath != null && File.Exists(mergedPath))
                    {
                        TryOpenPath(mergedPath);
                    }
                    else if (Directory.Exists(outDir))
                    {
                        TryOpenPath(outDir);
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            MessageBox.Show("已停止批量打印。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show("批量打印出错：\n" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isPrinting = false;
            _printCts?.Dispose();
            _printCts = null;
            ApplyOutputModeUi();
            RefreshCadOverlay();

            if (!string.IsNullOrWhiteSpace(tempMergeDir) && Directory.Exists(tempMergeDir))
            {
                try
                {
                    Directory.Delete(tempMergeDir, true);
                }
                catch
                {
                }
            }
        }
    }

    private static void TryOpenPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }
}
