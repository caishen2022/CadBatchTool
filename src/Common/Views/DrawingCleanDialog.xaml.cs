using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ZwcadBatchPlot;

public sealed partial class DrawingCleanDialog : Window
{
    private sealed class CleanFileRow : INotifyPropertyChanged
    {
        private string _cleanedSizeText = "-";
        private string _statusText = "待清洗";

        public string FullPath { get; set; } = "";
        public string FileName { get; set; } = "";
        public string Directory { get; set; } = "";
        public long OriginalSizeBytes { get; set; }
        public string OriginalSizeText { get; set; } = "-";

        public string CleanedSizeText
        {
            get => _cleanedSizeText;
            set
            {
                if (_cleanedSizeText != value)
                {
                    _cleanedSizeText = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CleanedSizeText)));
                }
            }
        }

        public string StatusText
        {
            get => _statusText;
            set
            {
                if (_statusText != value)
                {
                    _statusText = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StatusText)));
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private readonly ObservableCollection<CleanFileRow> _rows = new();
    private bool _initializing;
    private bool _isRunning;
    private bool _cancelRequested;
    private string _lastOutputDirectory = "";

    public DwgCleanOptions ResultOptions { get; private set; }

    public DrawingCleanDialog(DwgCleanOptions initialOptions)
    {
        ResultOptions = initialOptions.Clone();
        ResultOptions.Normalize();

        _initializing = true;
        InitializeComponent();

        _fileGrid.ItemsSource = _rows;

        _suffixBox.Text = string.IsNullOrWhiteSpace(ResultOptions.FileNameSuffix) ? "_clean" : ResultOptions.FileNameSuffix;
        _customDirBox.Text = ResultOptions.CustomOutputDirectory ?? "";

        switch (ResultOptions.OutputMode)
        {
            case DwgCleanOutputMode.OverwriteWithBackup:
                _modeOverwriteRadio.IsChecked = true;
                break;
            case DwgCleanOutputMode.CustomDirectory:
                _modeCustomDirRadio.IsChecked = true;
                break;
            default:
                _modeSuffixRadio.IsChecked = true;
                break;
        }

        _versionCombo.SelectedIndex = Math.Max(0, Math.Min(5, (int)ResultOptions.TargetVersion));
        _purgeCheck.IsChecked = ResultOptions.RunPurge;
        _auditCheck.IsChecked = ResultOptions.RunAudit;
        _deleteDxfCheck.IsChecked = ResultOptions.DeleteTempDxf;
        _subfoldersCheck.IsChecked = ResultOptions.IncludeSubfolders;
        _openCurrentCheck.IsChecked = ResultOptions.OpenCurrentOutputAfterClean;

        _initializing = false;

        RefreshActiveDocumentBanner();
        UpdateOutputModeUiState();
        UpdateSuffixPreview();

        Closing += OnDialogClosing;
    }

    private void OnDialogClosing(object? sender, CancelEventArgs e)
    {
        if (_isRunning)
        {
            _cancelRequested = true;
            e.Cancel = true;
            _statusText.Text = "正在停止当前批处理，请稍候...";
            return;
        }

        CaptureOptions();
    }

    private void RefreshActiveDocumentBanner()
    {
        var activePath = DrawingCleanCommands.GetActiveDocumentFilePath();
        if (string.IsNullOrWhiteSpace(activePath))
        {
            _activeDocText.Text = "（当前无已保存的活动图纸；请先保存后再清洗当前图，或直接在下方批量添加 DWG）";
        }
        else
        {
            _activeDocText.Text = activePath;
        }
    }

    private void OutputMode_Changed(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        UpdateOutputModeUiState();
        UpdateSuffixPreview();
    }

    private void SuffixBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_initializing) return;
        UpdateSuffixPreview();
    }

    private void UpdateOutputModeUiState()
    {
        var isSuffix = _modeSuffixRadio.IsChecked == true;
        var isCustom = _modeCustomDirRadio.IsChecked == true;
        _suffixBox.IsEnabled = !_isRunning && (isSuffix || isCustom);
        _customDirBox.IsEnabled = !_isRunning && isCustom;
        _browseCustomDirBtn.IsEnabled = !_isRunning && isCustom;
        _openCurrentCheck.IsEnabled = !_isRunning && (isSuffix || isCustom);
    }

    private void UpdateSuffixPreview()
    {
        var suffix = (_suffixBox.Text ?? "").Trim();
        if (_modeSuffixRadio.IsChecked == true && suffix.Length == 0)
        {
            suffix = "_clean";
        }

        _suffixPreviewText.Text = $"示例: 图纸{suffix}.dwg";
    }

    private void CaptureOptions()
    {
        if (_modeOverwriteRadio.IsChecked == true)
        {
            ResultOptions.OutputMode = DwgCleanOutputMode.OverwriteWithBackup;
        }
        else if (_modeCustomDirRadio.IsChecked == true)
        {
            ResultOptions.OutputMode = DwgCleanOutputMode.CustomDirectory;
        }
        else
        {
            ResultOptions.OutputMode = DwgCleanOutputMode.SuffixInSourceFolder;
        }

        ResultOptions.FileNameSuffix = (_suffixBox.Text ?? "").Trim();
        ResultOptions.CustomOutputDirectory = (_customDirBox.Text ?? "").Trim();
        ResultOptions.TargetVersion = (DwgCleanTargetVersion)Math.Max(0, Math.Min(5, _versionCombo.SelectedIndex));
        ResultOptions.RunPurge = _purgeCheck.IsChecked == true;
        ResultOptions.RunAudit = _auditCheck.IsChecked == true;
        ResultOptions.DeleteTempDxf = _deleteDxfCheck.IsChecked == true;
        ResultOptions.IncludeSubfolders = _subfoldersCheck.IsChecked == true;
        ResultOptions.OpenCurrentOutputAfterClean = _openCurrentCheck.IsChecked == true;
        ResultOptions.Normalize();
    }

    private bool ValidateOptionsBeforeRun()
    {
        CaptureOptions();
        if (ResultOptions.OutputMode == DwgCleanOutputMode.CustomDirectory
            && string.IsNullOrWhiteSpace(ResultOptions.CustomOutputDirectory))
        {
            MessageBox.Show("请先选择“另存到指定文件夹”的输出目录。", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        return true;
    }

    private void SetRunningState(bool running)
    {
        _isRunning = running;
        _cleanCurrentBtn.IsEnabled = !running;
        _addCurrentBtn.IsEnabled = !running;
        _addFilesBtn.IsEnabled = !running;
        _addFolderBtn.IsEnabled = !running;
        _subfoldersCheck.IsEnabled = !running;
        _removeBtn.IsEnabled = !running;
        _clearBtn.IsEnabled = !running;
        _modeSuffixRadio.IsEnabled = !running;
        _modeOverwriteRadio.IsEnabled = !running;
        _modeCustomDirRadio.IsEnabled = !running;
        _versionCombo.IsEnabled = !running;
        _purgeCheck.IsEnabled = !running;
        _auditCheck.IsEnabled = !running;
        _deleteDxfCheck.IsEnabled = !running;
        _closeBtn.IsEnabled = !running;
        _openOutDirBtn.IsEnabled = !running && !string.IsNullOrWhiteSpace(_lastOutputDirectory) && Directory.Exists(_lastOutputDirectory);

        _startBatchBtn.Content = running ? "停止清洗" : "开始批量清洗";
        UpdateOutputModeUiState();
    }

    private int AddFilePaths(IEnumerable<string> paths)
    {
        var existing = new HashSet<string>(_rows.Select(r => r.FullPath), StringComparer.OrdinalIgnoreCase);
        var added = 0;

        foreach (var raw in paths)
        {
            if (string.IsNullOrWhiteSpace(raw) || !File.Exists(raw)) continue;
            if (!raw.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)) continue;

            var full = Path.GetFullPath(raw);
            if (!existing.Add(full)) continue;

            long size = 0;
            try
            {
                size = new FileInfo(full).Length;
            }
            catch
            {
            }

            _rows.Add(new CleanFileRow
            {
                FullPath = full,
                FileName = Path.GetFileName(full),
                Directory = Path.GetDirectoryName(full) ?? "",
                OriginalSizeBytes = size,
                OriginalSizeText = DrawingCleanCommands.FormatFileSize(size),
                CleanedSizeText = "-",
                StatusText = "待清洗"
            });
            added++;
        }

        if (added > 0)
        {
            _statusText.Text = $"已加入 {added} 个 DWG 文件，当前列表共 {_rows.Count} 个文件。";
        }

        return added;
    }

    private void AddCurrent_Click(object sender, RoutedEventArgs e)
    {
        var activePath = DrawingCleanCommands.GetActiveDocumentFilePath();
        if (string.IsNullOrWhiteSpace(activePath))
        {
            MessageBox.Show("当前没有已保存到磁盘的活动图纸，请先保存图纸后再添加。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var added = AddFilePaths(new[] { activePath! });
        if (added == 0)
        {
            _statusText.Text = "当前图纸已在列表中。";
        }
    }

    private void AddFiles_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "选择要清洗的 DWG 图纸（可多选）",
            Filter = "AutoCAD 图纸 (*.dwg)|*.dwg",
            Multiselect = true
        };
        if (dlg.ShowDialog() == true && dlg.FileNames.Length > 0)
        {
            AddFilePaths(dlg.FileNames);
        }
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择包含 DWG 图纸的文件夹"
        };
        if (dlg.ShowDialog() != System.Windows.Forms.DialogResult.OK || string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            return;
        }

        var option = _subfoldersCheck.IsChecked == true
            ? SearchOption.AllDirectories
            : SearchOption.TopDirectoryOnly;

        try
        {
            var files = Directory.GetFiles(dlg.SelectedPath, "*.dwg", option)
                .Where(f => !IsInsideBackupFolder(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var added = AddFilePaths(files);
            if (added == 0)
            {
                MessageBox.Show("该文件夹内未找到新的 DWG 文件。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show("扫描文件夹失败：" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool IsInsideBackupFolder(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath) ?? "";
        var parts = dir.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);
        return parts.Any(p => string.Equals(p, "Backup", StringComparison.OrdinalIgnoreCase));
    }

    private void RemoveSelected_Click(object sender, RoutedEventArgs e)
    {
        var selected = _fileGrid.SelectedItems.Cast<CleanFileRow>().ToList();
        foreach (var item in selected)
        {
            _rows.Remove(item);
        }

        _statusText.Text = $"已移除 {selected.Count} 项，当前列表共 {_rows.Count} 个文件。";
    }

    private void ClearList_Click(object sender, RoutedEventArgs e)
    {
        _rows.Clear();
        _progressBar.Value = 0;
        _progressText.Text = "";
        _statusText.Text = "已清空待清洗列表。";
    }

    private void BrowseCustomDir_Click(object sender, RoutedEventArgs e)
    {
        using var dlg = new System.Windows.Forms.FolderBrowserDialog
        {
            Description = "选择清洗后 DWG 的输出文件夹",
            SelectedPath = Directory.Exists(_customDirBox.Text) ? _customDirBox.Text : ""
        };
        if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            _customDirBox.Text = dlg.SelectedPath;
            _modeCustomDirRadio.IsChecked = true;
        }
    }

    private void FileGrid_PreviewDragOver(object sender, DragEventArgs e)
    {
        if (!_isRunning && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void FileGrid_Drop(object sender, DragEventArgs e)
    {
        if (_isRunning || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] dropped || dropped.Length == 0) return;

        var searchOpt = _subfoldersCheck.IsChecked == true ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        var collected = new List<string>();
        foreach (var item in dropped)
        {
            if (File.Exists(item) && item.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase))
            {
                collected.Add(item);
            }
            else if (Directory.Exists(item))
            {
                try
                {
                    collected.AddRange(Directory.GetFiles(item, "*.dwg", searchOpt).Where(f => !IsInsideBackupFolder(f)));
                }
                catch
                {
                }
            }
        }

        AddFilePaths(collected);
    }

    private void CleanCurrent_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning) return;
        if (!ValidateOptionsBeforeRun()) return;

        if (!DrawingCleanCommands.PrepareActiveDocumentForClean(out var activePath, out var err))
        {
            if (!string.IsNullOrWhiteSpace(err))
            {
                MessageBox.Show(err, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return;
        }

        if (ResultOptions.OutputMode == DwgCleanOutputMode.OverwriteWithBackup)
        {
            var confirm = MessageBox.Show(
                $"即将覆盖当前图纸：\n{activePath}\n\n覆盖前会自动备份原图到同级 Backup 文件夹，并在清洗后重新打开。确定继续吗？",
                Title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        // 确保该行也在列表里便于直观展示前后大小变化
        AddFilePaths(new[] { activePath! });
        var row = _rows.FirstOrDefault(r => string.Equals(r.FullPath, activePath, StringComparison.OrdinalIgnoreCase));

        SetRunningState(true);
        _progressBar.Maximum = 1;
        _progressBar.Value = 0;
        _progressText.Text = "0 / 1";
        _statusText.Text = $"正在清洗当前图纸：{Path.GetFileName(activePath)}...";
        if (row != null) row.StatusText = "正在清洗...";
        PumpUi();

        try
        {
            var res = DrawingCleanCommands.CleanSingleFile(activePath!, ResultOptions, isCurrentDrawingAction: true);
            _progressBar.Value = 1;
            _progressText.Text = "1 / 1";

            if (row != null)
            {
                row.CleanedSizeText = res.Success ? DrawingCleanCommands.FormatFileSize(res.CleanedSizeBytes) : "-";
                row.StatusText = res.Message;
            }

            if (res.Success)
            {
                _lastOutputDirectory = Path.GetDirectoryName(res.OutputPath) ?? "";
                var savedDelta = res.OriginalSizeBytes - res.CleanedSizeBytes;
                var deltaHint = savedDelta > 0
                    ? $"，体积减少 {DrawingCleanCommands.FormatFileSize(savedDelta)}"
                    : "";
                _statusText.Text = $"当前图纸清洗完成：{Path.GetFileName(res.OutputPath)}{deltaHint}";
                RefreshActiveDocumentBanner();

                var msg = $"当前图纸清洗完成！\n\n输出文件：\n{res.OutputPath}\n\n原大小：{DrawingCleanCommands.FormatFileSize(res.OriginalSizeBytes)}\n清洗后：{DrawingCleanCommands.FormatFileSize(res.CleanedSizeBytes)}";
                if (!string.IsNullOrWhiteSpace(res.BackupPath))
                {
                    msg += $"\n原图备份：{res.BackupPath}";
                }
                MessageBox.Show(msg, Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                _statusText.Text = "当前图纸清洗失败：" + res.Message;
                MessageBox.Show("当前图纸清洗失败：\n" + res.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            SetRunningState(false);
        }
    }

    private void StartOrStopBatch_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            _cancelRequested = true;
            _statusText.Text = "正在停止批量清洗（等待当前文件完成）...";
            return;
        }

        if (_rows.Count == 0)
        {
            MessageBox.Show("请先添加要清洗的 DWG 文件或文件夹（也可点击上方「一键清洗当前图纸」）。", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!ValidateOptionsBeforeRun()) return;

        if (ResultOptions.OutputMode == DwgCleanOutputMode.OverwriteWithBackup)
        {
            var confirm = MessageBox.Show(
                $"即将批量清洗 {_rows.Count} 张图纸并覆盖原文件。\n\n每张图纸覆盖前均会自动备份到各自所在目录的 Backup 子文件夹。确定继续吗？",
                Title,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes) return;
        }

        _cancelRequested = false;
        SetRunningState(true);
        _progressBar.Maximum = Math.Max(1, _rows.Count);
        _progressBar.Value = 0;

        var successCount = 0;
        var failCount = 0;
        long totalOriginalBytes = 0;
        long totalCleanedBytes = 0;
        var processed = 0;

        try
        {
            for (var i = 0; i < _rows.Count; i++)
            {
                if (_cancelRequested)
                {
                    break;
                }

                var row = _rows[i];
                row.StatusText = "正在清洗...";
                _statusText.Text = $"正在清洗 ({i + 1}/{_rows.Count})：{row.FileName}";
                _progressText.Text = $"{i} / {_rows.Count}";
                _fileGrid.ScrollIntoView(row);
                PumpUi();

                var res = DrawingCleanCommands.CleanSingleFile(row.FullPath, ResultOptions, isCurrentDrawingAction: false);
                processed++;

                if (res.Success)
                {
                    successCount++;
                    totalOriginalBytes += res.OriginalSizeBytes;
                    totalCleanedBytes += res.CleanedSizeBytes;
                    row.CleanedSizeText = DrawingCleanCommands.FormatFileSize(res.CleanedSizeBytes);
                    row.StatusText = res.Message;
                    if (!string.IsNullOrWhiteSpace(res.OutputPath))
                    {
                        _lastOutputDirectory = Path.GetDirectoryName(res.OutputPath) ?? _lastOutputDirectory;
                    }
                }
                else
                {
                    failCount++;
                    row.CleanedSizeText = "-";
                    row.StatusText = res.Message;
                }

                _progressBar.Value = processed;
                _progressText.Text = $"{processed} / {_rows.Count}";
                PumpUi();
            }

            var savedBytes = totalOriginalBytes - totalCleanedBytes;
            var savedText = savedBytes > 0
                ? $"，累计瘦身 {DrawingCleanCommands.FormatFileSize(savedBytes)}"
                : "";
            var prefix = _cancelRequested ? "已手动停止" : "批量清洗完成";
            _statusText.Text = $"{prefix}：成功 {successCount}，失败 {failCount}{savedText}";
            RefreshActiveDocumentBanner();

            MessageBox.Show(
                $"{prefix}！\n\n成功：{successCount} 张\n失败：{failCount} 张\n清洗前总大小：{DrawingCleanCommands.FormatFileSize(totalOriginalBytes)}\n清洗后总大小：{DrawingCleanCommands.FormatFileSize(totalCleanedBytes)}",
                Title,
                MessageBoxButton.OK,
                failCount > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }
        finally
        {
            SetRunningState(false);
        }
    }

    private void OpenOutputDir_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastOutputDirectory) || !Directory.Exists(_lastOutputDirectory))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = "explorer.exe",
                Arguments = $"\"{_lastOutputDirectory}\"",
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show("无法打开目录：" + ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_isRunning)
        {
            _cancelRequested = true;
            return;
        }

        CaptureOptions();
        DialogResult = true;
        Close();
    }

    private static void PumpUi()
    {
        try
        {
            System.Windows.Forms.Application.DoEvents();
        }
        catch
        {
        }
    }
}
