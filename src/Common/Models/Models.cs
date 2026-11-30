using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace ZwcadBatchPlot;

/// <summary>打印输出目标类型：PDF 文件或实体打印机直打。</summary>
public enum PlotOutputMode
{
    Pdf = 0,
    PhysicalPrinter = 1
}

/// <summary>逐点批量编号外框样式。</summary>
public enum NumberFrameStyle
{
    None = 0,
    Circle = 1,
    Box = 2
}

/// <summary>坐标标注轴向映射方式。</summary>
public enum CoordinateAxisMode
{
    /// <summary>CAD 原生坐标：图纸 X 标为 X，图纸 Y 标为 Y。</summary>
    CadNative = 0,
    /// <summary>国内工程/测量坐标：图纸 Y 标为 X（北向），图纸 X 标为 Y（东向）。</summary>
    SurveySwapXY = 1
}

/// <summary>坐标值读取来源。</summary>
public enum CoordinateSystemSource
{
    /// <summary>世界坐标系 (WCS)。</summary>
    Wcs = 0,
    /// <summary>当前用户坐标系 (UCS)。</summary>
    CurrentUcs = 1
}

/// <summary>引线起点符号样式。</summary>
public enum LeaderStartStyle
{
    Arrow = 0,
    Dot = 1,
    None = 2
}

/// <summary>坐标引线标注（BCOORD）配置。</summary>
public sealed class CoordLabelOptions
{
    public CoordinateAxisMode AxisMode { get; set; } = CoordinateAxisMode.CadNative;
    public CoordinateSystemSource CoordSource { get; set; } = CoordinateSystemSource.Wcs;
    /// <summary>坐标单位缩放系数（例如 1=原值，0.001=毫米转米）。</summary>
    public double UnitScale { get; set; } = 1.0d;
    /// <summary>小数位数（0-6，默认 3）。</summary>
    public int DecimalPlaces { get; set; } = 3;
    public string XPrefix { get; set; } = "X=";
    public string YPrefix { get; set; } = "Y=";
    public double TextHeight { get; set; } = 300d;
    public LeaderStartStyle StartStyle { get; set; } = LeaderStartStyle.Arrow;

    public (string TopLine, string BottomLine) FormatCoordinates(double rawX, double rawY)
    {
        var scale = UnitScale > 0 && !double.IsNaN(UnitScale) && !double.IsInfinity(UnitScale) ? UnitScale : 1.0d;
        var decimals = Math.Max(0, Math.Min(6, DecimalPlaces));
        var fmt = "F" + decimals.ToString(CultureInfo.InvariantCulture);

        double displayX;
        double displayY;
        if (AxisMode == CoordinateAxisMode.SurveySwapXY)
        {
            displayX = rawY * scale;
            displayY = rawX * scale;
        }
        else
        {
            displayX = rawX * scale;
            displayY = rawY * scale;
        }

        // 消除 -0.000
        if (Math.Abs(displayX) < Math.Pow(10, -(decimals + 1))) displayX = 0d;
        if (Math.Abs(displayY) < Math.Pow(10, -(decimals + 1))) displayY = 0d;

        var top = (XPrefix ?? "X=") + displayX.ToString(fmt, CultureInfo.InvariantCulture);
        var bottom = (YPrefix ?? "Y=") + displayY.ToString(fmt, CultureInfo.InvariantCulture);
        return (top, bottom);
    }

    public CoordLabelOptions Clone() => new()
    {
        AxisMode = AxisMode,
        CoordSource = CoordSource,
        UnitScale = UnitScale,
        DecimalPlaces = DecimalPlaces,
        XPrefix = XPrefix ?? "X=",
        YPrefix = YPrefix ?? "Y=",
        TextHeight = TextHeight,
        StartStyle = StartStyle
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(typeof(CoordinateAxisMode), AxisMode))
            AxisMode = CoordinateAxisMode.CadNative;
        if (!Enum.IsDefined(typeof(CoordinateSystemSource), CoordSource))
            CoordSource = CoordinateSystemSource.Wcs;
        if (!Enum.IsDefined(typeof(LeaderStartStyle), StartStyle))
            StartStyle = LeaderStartStyle.Arrow;
        if (UnitScale <= 0d || double.IsNaN(UnitScale) || double.IsInfinity(UnitScale))
            UnitScale = 1.0d;
        if (DecimalPlaces < 0 || DecimalPlaces > 6)
            DecimalPlaces = 3;
        XPrefix ??= "X=";
        YPrefix ??= "Y=";
        if (TextHeight <= 0d || double.IsNaN(TextHeight) || double.IsInfinity(TextHeight))
            TextHeight = 300d;
    }
}

/// <summary>长度与面积统计（BSTAT）单位预设。</summary>
public enum StatUnitPreset
{
    /// <summary>原值输出（长度×1，面积×1）。</summary>
    Raw = 0,
    /// <summary>毫米转米（长度×0.001，面积×1e-6）。</summary>
    MillimeterToMeter = 1,
    /// <summary>厘米转米（长度×0.01，面积×1e-4）。</summary>
    CentimeterToMeter = 2
}

/// <summary>长度与闭合面积统计（BSTAT）配置。</summary>
public sealed class LengthAreaStatOptions
{
    public StatUnitPreset UnitPreset { get; set; } = StatUnitPreset.Raw;
    public int DecimalPlaces { get; set; } = 3;
    public double WriteTextHeight { get; set; } = 3d;
    public bool IncludeLayerBreakdownWhenWriting { get; set; }

    public double LengthFactor => UnitPreset switch
    {
        StatUnitPreset.MillimeterToMeter => 0.001d,
        StatUnitPreset.CentimeterToMeter => 0.01d,
        _ => 1.0d
    };

    public double AreaFactor => LengthFactor * LengthFactor;

    public string LengthUnitSuffix => UnitPreset switch
    {
        StatUnitPreset.MillimeterToMeter => " m",
        StatUnitPreset.CentimeterToMeter => " m",
        _ => ""
    };

    public string AreaUnitSuffix => UnitPreset switch
    {
        StatUnitPreset.MillimeterToMeter => " m²",
        StatUnitPreset.CentimeterToMeter => " m²",
        _ => ""
    };

    public LengthAreaStatOptions Clone() => new()
    {
        UnitPreset = UnitPreset,
        DecimalPlaces = DecimalPlaces,
        WriteTextHeight = WriteTextHeight,
        IncludeLayerBreakdownWhenWriting = IncludeLayerBreakdownWhenWriting
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(typeof(StatUnitPreset), UnitPreset))
            UnitPreset = StatUnitPreset.Raw;
        if (DecimalPlaces < 0 || DecimalPlaces > 6)
            DecimalPlaces = 3;
        if (WriteTextHeight <= 0d || double.IsNaN(WriteTextHeight) || double.IsInfinity(WriteTextHeight))
            WriteTextHeight = 3d;
    }
}

/// <summary>图纸清洗（BCLEAN）输出保存方式。</summary>
public enum DwgCleanOutputMode
{
    /// <summary>默认：在原文件夹加后缀另存（如 A.dwg -> A_clean.dwg），原图不动。</summary>
    SuffixInSourceFolder = 0,
    /// <summary>覆盖原图（覆盖前自动备份原图到同级 Backup 子文件夹）。</summary>
    OverwriteWithBackup = 1,
    /// <summary>另存到指定文件夹。</summary>
    CustomDirectory = 2
}

/// <summary>图纸清洗（BCLEAN）目标 DWG 保存版本。</summary>
public enum DwgCleanTargetVersion
{
    /// <summary>AutoCAD 2004 DWG (AC1800) —— 默认，兼容 2004–2024。</summary>
    AutoCad2004 = 0,
    /// <summary>AutoCAD 2007 DWG (AC1021)。</summary>
    AutoCad2007 = 1,
    /// <summary>AutoCAD 2010 DWG (AC1024)。</summary>
    AutoCad2010 = 2,
    /// <summary>AutoCAD 2013 DWG (AC1027)。</summary>
    AutoCad2013 = 3,
    /// <summary>AutoCAD 2018 DWG (AC1032，低版本 CAD 自动回退为当前版本)。</summary>
    AutoCad2018 = 4,
    /// <summary>保持原图版本不变。</summary>
    KeepOriginal = 5
}

/// <summary>图纸 DWG → DXF → DWG 自动清洗（BCLEAN）配置。</summary>
public sealed class DwgCleanOptions
{
    public DwgCleanOutputMode OutputMode { get; set; } = DwgCleanOutputMode.SuffixInSourceFolder;
    public string FileNameSuffix { get; set; } = "_clean";
    public string CustomOutputDirectory { get; set; } = "";
    public DwgCleanTargetVersion TargetVersion { get; set; } = DwgCleanTargetVersion.AutoCad2004;
    public bool RunPurge { get; set; } = true;
    public bool RunAudit { get; set; } = true;
    public bool DeleteTempDxf { get; set; } = true;
    public bool IncludeSubfolders { get; set; } = false;
    public bool OpenCurrentOutputAfterClean { get; set; } = false;

    public DwgCleanOptions Clone() => new()
    {
        OutputMode = OutputMode,
        FileNameSuffix = FileNameSuffix ?? "_clean",
        CustomOutputDirectory = CustomOutputDirectory ?? "",
        TargetVersion = TargetVersion,
        RunPurge = RunPurge,
        RunAudit = RunAudit,
        DeleteTempDxf = DeleteTempDxf,
        IncludeSubfolders = IncludeSubfolders,
        OpenCurrentOutputAfterClean = OpenCurrentOutputAfterClean
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(typeof(DwgCleanOutputMode), OutputMode))
            OutputMode = DwgCleanOutputMode.SuffixInSourceFolder;
        if (!Enum.IsDefined(typeof(DwgCleanTargetVersion), TargetVersion))
            TargetVersion = DwgCleanTargetVersion.AutoCad2004;
        FileNameSuffix = (FileNameSuffix ?? "_clean").Trim();
        if (OutputMode == DwgCleanOutputMode.SuffixInSourceFolder && FileNameSuffix.Length == 0)
            FileNameSuffix = "_clean";
        CustomOutputDirectory = (CustomOutputDirectory ?? "").Trim();
    }
}

/// <summary>
/// 统一编号规则配置（供 PDF 批量输出命名与图纸内逐点批量编号共用）。
/// 支持自定义起始值、递增/递减、步长、补零位数、前缀与后缀。
/// </summary>
public sealed class NumberingOptions
{
    public string Prefix { get; set; } = "";
    public string Suffix { get; set; } = "";
    public int StartNumber { get; set; } = 1;
    public int Step { get; set; } = 1;
    public bool Descending { get; set; }
    /// <summary>补零位数；0 表示不补零（例如 3 表示 001、002）。</summary>
    public int ZeroPadDigits { get; set; } = 3;

    public int ValueAt(int zeroBasedIndex)
    {
        var step = Math.Max(1, Step);
        var delta = zeroBasedIndex * step;
        return Descending ? StartNumber - delta : StartNumber + delta;
    }

    public string FormatValue(int number)
    {
        var digits = Math.Max(0, Math.Min(10, ZeroPadDigits));
        string core;
        if (digits > 0)
        {
            var absText = Math.Abs((long)number).ToString(CultureInfo.InvariantCulture).PadLeft(digits, '0');
            core = number < 0 ? "-" + absText : absText;
        }
        else
        {
            core = number.ToString(CultureInfo.InvariantCulture);
        }

        return (Prefix ?? "") + core + (Suffix ?? "");
    }

    public string FormatAt(int zeroBasedIndex) => FormatValue(ValueAt(zeroBasedIndex));

    public string FormatPreview(int count = 3, string extension = "")
    {
        var samples = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            samples.Add(FormatAt(i) + extension);
        }

        return string.Join(" → ", samples);
    }

    public NumberingOptions Clone() => new()
    {
        Prefix = Prefix ?? "",
        Suffix = Suffix ?? "",
        StartNumber = StartNumber,
        Step = Math.Max(1, Step),
        Descending = Descending,
        ZeroPadDigits = Math.Max(0, Math.Min(10, ZeroPadDigits))
    };

    public void Normalize()
    {
        Prefix ??= "";
        Suffix ??= "";
        if (Step < 1) Step = 1;
        if (ZeroPadDigits < 0 || ZeroPadDigits > 10) ZeroPadDigits = 3;
    }
}

/// <summary>图纸内逐点批量编号配置。</summary>
public sealed class TextNumberingOptions
{
    public NumberingOptions Rule { get; set; } = new();
    public double TextHeight { get; set; } = 3d;
    public NumberFrameStyle FrameStyle { get; set; } = NumberFrameStyle.None;
    /// <summary>外框边距系数（相对字高）。</summary>
    public double FramePaddingFactor { get; set; } = 0.35d;

    public TextNumberingOptions Clone() => new()
    {
        Rule = Rule?.Clone() ?? new NumberingOptions(),
        TextHeight = TextHeight > 0 ? TextHeight : 3d,
        FrameStyle = Enum.IsDefined(typeof(NumberFrameStyle), FrameStyle) ? FrameStyle : NumberFrameStyle.None,
        FramePaddingFactor = FramePaddingFactor > 0 ? FramePaddingFactor : 0.35d
    };

    public void Normalize()
    {
        Rule ??= new NumberingOptions();
        Rule.Normalize();
        if (TextHeight <= 0 || double.IsNaN(TextHeight) || double.IsInfinity(TextHeight))
        {
            TextHeight = 3d;
        }

        if (!Enum.IsDefined(typeof(NumberFrameStyle), FrameStyle))
        {
            FrameStyle = NumberFrameStyle.None;
        }

        if (FramePaddingFactor < 0.05d || FramePaddingFactor > 2.0d)
        {
            FramePaddingFactor = 0.35d;
        }
    }
}

public sealed class LocalRectangle
{
    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }

    /// <summary>矩形实际宽度（旋转 UCS 下与包围盒宽度不同），0 表示用 MaxX-MinX。</summary>
    public double ActualWidth { get; set; }
    /// <summary>矩形实际高度，同上。</summary>
    public double ActualHeight { get; set; }
    /// <summary>矩形 4 个实际角点（WCS），格式 [x0,y0,x1,y1,x2,y2,x3,y3]。null 表示无。</summary>
    public double[]? CornerPoints { get; set; }

    public static LocalRectangle FromPoints(double x1, double y1, double x2, double y2)
    {
        return new LocalRectangle
        {
            MinX = Math.Min(x1, x2),
            MinY = Math.Min(y1, y2),
            MaxX = Math.Max(x1, x2),
            MaxY = Math.Max(y1, y2)
        };
    }

    public bool Contains(double x, double y, double tolerance = 1e-6)
    {
        return x >= MinX - tolerance
            && x <= MaxX + tolerance
            && y >= MinY - tolerance
            && y <= MaxY + tolerance;
    }

    public bool HasArea(double tolerance = 1e-6)
    {
        return Math.Abs(MaxX - MinX) > tolerance
            && Math.Abs(MaxY - MinY) > tolerance;
    }
}

public sealed class PlotJob
{
    public bool Selected { get; set; } = true;
    public bool IsManualWindow { get; set; } = true;
    public string SourceFile { get; set; } = "";
    public string OutputFileName => Path.GetFileName(OutputPath);
    public string DisplayOutputFileName { get; set; } = "";
    public long SortPriority { get; set; }
    public string SpaceName { get; set; } = "";
    public bool IsPaperSpace { get; set; }
    public int LayoutTabOrder { get; set; } = int.MaxValue;
    public string BlockName { get; set; } = "";
    public string BlockHandle { get; set; } = "";
    public int MatchIndex { get; set; }
    public string DrawingNumber { get; set; } = "";
    public string Title { get; set; } = "";
    public string CadDrawingNumber { get; set; } = "";
    public string CadTitle { get; set; } = "";
    public string Date { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Phase { get; set; } = "";
    public string Info1 { get; set; } = "";
    public string Info2 { get; set; } = "";
    public string PaperName { get; set; } = "";
    public string ScaleText { get; set; } = "";
    public string SizeText { get; set; } = "";
    public string PaperSizeText { get; set; } = "";
    public string DetectionNote { get; set; } = "";
    public double PaperWidthMm { get; set; }
    public double PaperHeightMm { get; set; }
    public double MinX { get; set; }
    public double MinY { get; set; }
    public double MaxX { get; set; }
    public double MaxY { get; set; }
    public bool UsesUserCoordinateSystem { get; set; }
    public double UcsMinX { get; set; }
    public double UcsMinY { get; set; }
    public double UcsMaxX { get; set; }
    public double UcsMaxY { get; set; }
    public double UcsOriginX { get; set; }
    public double UcsOriginY { get; set; }
    public double UcsOriginZ { get; set; }
    public double UcsXAxisX { get; set; } = 1d;
    public double UcsXAxisY { get; set; }
    public double UcsXAxisZ { get; set; }
    public double UcsYAxisX { get; set; }
    public double UcsYAxisY { get; set; } = 1d;
    public double UcsYAxisZ { get; set; }
    public string OutputPath { get; set; } = "";

    /// <summary>true = 强制采用“布满图纸(ScaleToFit)”模式打印。</summary>
    public bool UseFitToPaper { get; set; }
    /// <summary>指定设备的精确介质名（布满图纸/实体打印机模式直通使用，空则按尺寸/纸名自动匹配）。</summary>
    public string FixedMediaName { get; set; } = "";
    /// <summary>是否按纸张短边预留边距。</summary>
    public bool LeavePaperMargin { get; set; }
    public double PaperMarginMm { get; set; } = 1d;
    public double EffectivePaperWidthMm { get; set; }
    public double EffectivePaperHeightMm { get; set; }

    public bool IsDcsWindow { get; set; }
    public bool RequireExactPaperSize { get; set; }
    public bool UseExactWindowScale { get; set; }
    public bool CustomPaperWasAdded { get; set; }
    public bool DetectedRequiresCustomPaperRegistration { get; set; }
    public bool RequiresCustomPaperRegistration { get; set; }
    public string StyleSheet { get; set; } = "";
    public double[]? CornerPoints { get; set; }
}

public enum TitleBlockScanScope
{
    AllSpaces,
    PaperLayouts,
    CurrentSpace,
    ModelSpace
}

public sealed class PaperDetection
{
    public string PaperName { get; set; } = "未知";
    public string ScaleText { get; set; } = "未知";
    public double ScaleValue { get; set; }
    public bool IsLong { get; set; }
    public double PaperWidthMm { get; set; }
    public double PaperHeightMm { get; set; }
    public string Note { get; set; } = "";
    public bool RequiresCustomPaper { get; set; }
}
