using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace ZwcadBatchPlot;

/// <summary>加长图图名格式配置。</summary>
public enum LongPaperNameFormat
{
    Fraction = 0,
    Decimal = 1,
    Multiplier = 2,
}

public sealed class AppSettings
{
    public PlotOutputMode OutputMode { get; set; } = PlotOutputMode.Pdf;
    public string LastPlotDevice { get; set; } = "";
    public string LastPhysicalPrinter { get; set; } = "";
    public string LastStyleSheet { get; set; } = "";

    /// <summary>比例模式：false=自动匹配标准纸张/比例，true=统一纸张布满图纸(Fit)。</summary>
    public bool UseFitToPaperMode { get; set; }
    /// <summary>布满图纸模式下的目标纸张名（如 A3、A4 或打印机介质名）。</summary>
    public string FitPaperName { get; set; } = "A3";

    public double PaperMatchToleranceMm { get; set; } = 1.0;
    public double LongPaperSnapToleranceMm { get; set; } = 3.0;
    public LongPaperNameFormat LongPaperNameFormat { get; set; } = LongPaperNameFormat.Fraction;

    /// <summary>是否识别 4 条独立直线或直线型开放多段线组成的矩形。</summary>
    public bool RecognizeFourLineRectangleFrames { get; set; } = true;
    /// <summary>布满图纸模式下是否也收纳非标准长宽比的矩形。</summary>
    public bool IncludeNonStandardRectanglesInFitMode { get; set; } = true;

    public bool HideFrameBoundaryWhenPlotting { get; set; } = false;
    public bool AddSequenceWhenPdfExists { get; set; } = false;
    public bool MergePdf { get; set; }
    public bool UseFileNameAsPdfBookmark { get; set; } = true;
    public bool MergePdfByPaperSize { get; set; }
    public bool OpenOutputDirectoryAfterBatchPrint { get; set; } = true;
    public bool OpenMergedPdfAfterMerge { get; set; } = true;
    public bool KeepIndividualPdfsWhenMerging { get; set; }

    /// <summary>0=源文件路径，1=源文件路径/PDF，2=指定文件夹。</summary>
    public int SavePathMode { get; set; } = 1;
    public string CustomOutputDirectoryPath { get; set; } = "";

    public bool GeneratePrintLog { get; set; }
    public bool ConvertTextToGeometryWhenPlotting { get; set; }
    public bool PlotTransparency { get; set; } = true;
    public bool PlotObjectLineweights { get; set; }
    public bool LeavePaperMargin { get; set; }
    public double PaperMarginMm { get; set; } = 1;

    /// <summary>空间排序方向：true=从左到右从上到下，false=从上到下从左到右。</summary>
    public bool SortOrderHorizontalFirst { get; set; } = true;

    /// <summary>PDF 批量输出文件名编号规则。</summary>
    public NumberingOptions PdfNumbering { get; set; } = new()
    {
        Prefix = "",
        Suffix = "",
        StartNumber = 1,
        Step = 1,
        Descending = false,
        ZeroPadDigits = 3
    };

    /// <summary>图纸内逐点批量编号（BNUM）配置。</summary>
    public TextNumberingOptions TextNumbering { get; set; } = new();

    /// <summary>图纸内坐标引线标注（BCOORD）配置。</summary>
    public CoordLabelOptions CoordLabel { get; set; } = new();

    /// <summary>长度与闭合面积统计（BSTAT）配置。</summary>
    public LengthAreaStatOptions LengthAreaStat { get; set; } = new();

    /// <summary>图纸 DWG → DXF → DWG 自动清洗（BCLEAN）配置。</summary>
    public DwgCleanOptions DwgClean { get; set; } = new();

    public List<double> CustomScales { get; set; } = new();
    public List<double> RemovedBuiltInScales { get; set; } = new();
    public Dictionary<string, string> CommandAliases { get; set; } = new();
}

public static class AppSettingsStore
{
    public static string ConfigDirectory =>
        System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "CadBatchTool");

    public static string Path => System.IO.Path.Combine(ConfigDirectory, "Settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(Path))
            {
                return LoadFrom(Path);
            }

            var backupPath = Path + ".bak";
            return File.Exists(backupPath) ? LoadFrom(backupPath) : Normalize(new AppSettings());
        }
        catch
        {
            var backupPath = Path + ".bak";
            if (File.Exists(backupPath))
            {
                try
                {
                    return LoadFrom(backupPath);
                }
                catch
                {
                }
            }

            return Normalize(new AppSettings());
        }
    }

    public static void Save(AppSettings settings)
    {
        Directory.CreateDirectory(ConfigDirectory);
        var json = JsonConvert.SerializeObject(Normalize(settings), Formatting.Indented);
        AtomicFileWriter.Write(Path, json);
    }

    public static bool TrySave(AppSettings settings, out Exception? error)
    {
        try
        {
            Save(settings);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex;
            try
            {
                BatchPlotLogger.AddPending("WARN", $"保存设置失败（已忽略）: {Path}: {ex.Message}");
            }
            catch
            {
            }

            return false;
        }
    }

    public static bool TrySave(AppSettings settings) => TrySave(settings, out _);

    public static string FormatSaveError(Exception error)
        => $"设置保存失败：{error?.Message}\n设置文件可能被杀毒软件或另一个 CAD 占用，请稍后重试。";

    public static AppSettings Default() => Normalize(new AppSettings());

    private static AppSettings Normalize(AppSettings settings)
    {
        if (!Enum.IsDefined(typeof(PlotOutputMode), settings.OutputMode))
        {
            settings.OutputMode = PlotOutputMode.Pdf;
        }

        if (settings.PaperMatchToleranceMm <= 0)
        {
            settings.PaperMatchToleranceMm = 1.0;
        }

        if (settings.LongPaperSnapToleranceMm <= 0)
        {
            settings.LongPaperSnapToleranceMm = 3.0;
        }

        if (settings.PaperMarginMm == 0)
        {
            settings.PaperMarginMm = 1;
        }

        if (settings.SavePathMode < 0 || settings.SavePathMode > 2)
        {
            settings.SavePathMode = 1;
        }

        settings.CustomOutputDirectoryPath ??= "";
        settings.FitPaperName = string.IsNullOrWhiteSpace(settings.FitPaperName)
            ? "A3"
            : settings.FitPaperName.Trim();

        settings.PdfNumbering ??= new NumberingOptions();
        settings.PdfNumbering.Normalize();

        settings.TextNumbering ??= new TextNumberingOptions();
        settings.TextNumbering.Normalize();

        settings.CoordLabel ??= new CoordLabelOptions();
        settings.CoordLabel.Normalize();

        settings.LengthAreaStat ??= new LengthAreaStatOptions();
        settings.LengthAreaStat.Normalize();

        settings.DwgClean ??= new DwgCleanOptions();
        settings.DwgClean.Normalize();

        settings.CommandAliases = CommandAliasManager.NormalizeAliases(settings.CommandAliases);
        settings.RemovedBuiltInScales = NormalizeRemovedBuiltInScales(settings.RemovedBuiltInScales);
        settings.CustomScales = NormalizeCustomScales(settings.CustomScales, settings.RemovedBuiltInScales);
        return settings;
    }

    private static List<double> NormalizeRemovedBuiltInScales(List<double>? scales)
    {
        var normalized = new List<double>();
        if (scales != null)
        {
            foreach (var scale in scales)
            {
                if (scale <= 0
                    || normalized.Any(x => Math.Abs(x - scale) < 1e-6)
                    || !PaperSizeDetector.BuiltInScales.Any(x => Math.Abs(x - scale) < 1e-6))
                {
                    continue;
                }

                normalized.Add(scale);
            }
        }

        normalized.Sort();
        return normalized;
    }

    private static List<double> NormalizeCustomScales(List<double>? scales, List<double>? removedBuiltInScales = null)
    {
        var removed = removedBuiltInScales ?? new List<double>();
        bool IsRemovedBuiltIn(double scale) => removed.Any(x => Math.Abs(x - scale) < 1e-6);
        var normalized = new List<double>();
        if (scales != null)
        {
            foreach (var scale in scales)
            {
                if (scale <= 0
                    || normalized.Any(x => Math.Abs(x - scale) < 1e-6)
                    || (PaperSizeDetector.BuiltInScales.Any(x => Math.Abs(x - scale) < 1e-6) && !IsRemovedBuiltIn(scale)))
                {
                    continue;
                }

                normalized.Add(scale);
            }
        }

        normalized.Sort();
        return normalized;
    }

    private static AppSettings LoadFrom(string path)
    {
        var json = File.ReadAllText(path);
        return Normalize(JsonConvert.DeserializeObject<AppSettings>(json) ?? new AppSettings());
    }
}
