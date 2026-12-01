using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace ZwcadBatchPlot;

public sealed class LayerStatItem
{
    public string LayerName { get; set; } = "";
    public int ObjectCount { get; set; }
    public int CurveCount { get; set; }
    public double TotalLength { get; set; }
    public int ClosedObjectCount { get; set; }
    public double TotalArea { get; set; }
}

public sealed class LengthAreaStatSummary
{
    public int TotalObjectCount { get; set; }
    public int CurveCount { get; set; }
    public double TotalLength { get; set; }
    public int ClosedObjectCount { get; set; }
    public int CompositeClosedCount { get; set; }
    public double TotalArea { get; set; }
    public List<LayerStatItem> Layers { get; set; } = new();
}

/// <summary>
/// 长度与闭合面积统计命令（BSTAT）：
/// 框选直线、多段线、圆弧、圆、椭圆、样条曲线、面域与填充，
/// 统计总长度、闭合图形总面积及按图层分类明细，支持单位换算、复制与写入 CAD 图纸。
/// </summary>
public static class LengthAreaStatCommands
{
    private static SelectionFilter CreateFilter()
    {
        return new SelectionFilter(new[]
        {
            new TypedValue((int)DxfCode.Start, "LINE,LWPOLYLINE,POLYLINE,ARC,CIRCLE,ELLIPSE,SPLINE,REGION,HATCH")
        });
    }

    public static void Execute(Document document)
    {
        if (document == null)
        {
            return;
        }

        var settings = AppSettingsStore.Load();
        var options = settings.LengthAreaStat.Clone();
        var editor = document.Editor;

        while (true)
        {
            var selOpts = new PromptSelectionOptions
            {
                MessageForAdding = "\n请选择要统计长度与闭合面积的对象（直线/多段线/圆弧/圆/椭圆/样条/面域/填充）: "
            };
            var selRes = editor.GetSelection(selOpts, CreateFilter());
            if (selRes.Status != PromptStatus.OK || selRes.Value == null || selRes.Value.Count == 0)
            {
                return;
            }

            var summary = ComputeStatistics(document.Database, selRes.Value.GetObjectIds());
            if (summary.TotalObjectCount == 0)
            {
                editor.WriteMessage("\n未在所选对象中检测到可统计的长度或面积。");
                return;
            }

            // 命令行同时打印一行快捷结果
            PrintCommandLineSummary(editor, summary, options);

            // 弹窗交互循环（支持图中量取字高、写入图纸、重新框选）
            var reselectRequested = false;
            while (true)
            {
                var dialog = new LengthAreaStatDialog(summary, options);
                CadDialog.ShowModal(dialog);

                options = dialog.ResultOptions.Clone();
                options.Normalize();
                settings.LengthAreaStat = options.Clone();
                AppSettingsStore.TrySave(settings);

                if (dialog.RequestedAction == StatDialogAction.PickHeight)
                {
                    var distOpts = new PromptDistanceOptions("\n在图中指定两点距离作为写入字高: ")
                    {
                        AllowNegative = false,
                        AllowZero = false,
                        AllowNone = true
                    };
                    var distRes = editor.GetDistance(distOpts);
                    if (distRes.Status == PromptStatus.OK && distRes.Value > 1e-6)
                    {
                        options.WriteTextHeight = Math.Round(distRes.Value, 3);
                        settings.LengthAreaStat = options.Clone();
                        AppSettingsStore.TrySave(settings);
                    }

                    continue;
                }

                if (dialog.RequestedAction == StatDialogAction.WriteToDrawing)
                {
                    var ptRes = editor.GetPoint(new PromptPointOptions("\n指定统计结果文字插入点: ") { AllowNone = true });
                    if (ptRes.Status == PromptStatus.OK)
                    {
                        WriteSummaryToDrawing(document, ptRes.Value, summary, options);
                        editor.WriteMessage("\n已将长度与面积统计结果写入图纸。");
                    }

                    break;
                }

                if (dialog.RequestedAction == StatDialogAction.Reselect)
                {
                    reselectRequested = true;
                    break;
                }

                break;
            }

            if (!reselectRequested)
            {
                break;
            }
        }
    }

    private static void PrintCommandLineSummary(Editor editor, LengthAreaStatSummary summary, LengthAreaStatOptions options)
    {
        var fmt = "F" + options.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        var lenStr = (summary.TotalLength * options.LengthFactor).ToString(fmt, CultureInfo.InvariantCulture) + options.LengthUnitSuffix;
        var areaStr = (summary.TotalArea * options.AreaFactor).ToString(fmt, CultureInfo.InvariantCulture) + options.AreaUnitSuffix;
        var compHint = summary.CompositeClosedCount > 0 ? $"（含多线段围合 {summary.CompositeClosedCount} 个）" : "";
        editor.WriteMessage($"\n[BSTAT] 共 {summary.TotalObjectCount} 个对象 | 总长度 = {lenStr} | 闭合图形 {summary.ClosedObjectCount} 个{compHint}，总面积 = {areaStr}");
    }

    private static LengthAreaStatSummary ComputeStatistics(Database db, ObjectId[] objectIds)
    {
        var byLayer = new Dictionary<string, LayerStatItem>(StringComparer.OrdinalIgnoreCase);
        var openCurves = new List<(Curve Curve, string Layer)>();

        LayerStatItem GetLayer(string layerName)
        {
            var key = string.IsNullOrWhiteSpace(layerName) ? "0" : layerName;
            if (!byLayer.TryGetValue(key, out var item))
            {
                item = new LayerStatItem { LayerName = key };
                byLayer[key] = item;
            }

            return item;
        }

        using var tr = db.TransactionManager.StartTransaction();
        foreach (var id in objectIds)
        {
            if (id.IsNull) continue;
            Entity? entity;
            try
            {
                entity = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
            }
            catch
            {
                continue;
            }

            if (entity == null) continue;

            var counted = false;
            var length = 0d;
            var hasLength = false;
            var area = 0d;
            var hasArea = false;

            if (entity is Curve curve)
            {
                if (TryGetCurveLength(curve, out length))
                {
                    hasLength = true;
                    counted = true;
                }

                if (IsClosedCurveForArea(curve) && TryGetCurveArea(curve, out area))
                {
                    hasArea = true;
                    counted = true;
                }
                else if (hasLength)
                {
                    // 非独立闭合的开放线段/圆弧/多段线，纳入多线段围合闭合区域分析
                    openCurves.Add((curve, entity.Layer));
                }
            }
            else if (entity is Region region)
            {
                try
                {
                    var regArea = Math.Abs(region.Area);
                    if (regArea > 0d && !double.IsNaN(regArea) && !double.IsInfinity(regArea))
                    {
                        area = regArea;
                        hasArea = true;
                        counted = true;
                    }
                }
                catch
                {
                }
            }
            else if (entity is Hatch hatch)
            {
                try
                {
                    var hatchArea = Math.Abs(hatch.Area);
                    if (hatchArea > 0d && !double.IsNaN(hatchArea) && !double.IsInfinity(hatchArea))
                    {
                        area = hatchArea;
                        hasArea = true;
                        counted = true;
                    }
                }
                catch
                {
                }
            }

            if (!counted) continue;

            var layer = GetLayer(entity.Layer);
            layer.ObjectCount++;
            if (hasLength)
            {
                layer.CurveCount++;
                layer.TotalLength += length;
            }

            if (hasArea)
            {
                layer.ClosedObjectCount++;
                layer.TotalArea += area;
            }
        }

        // 分析多条开放线段/圆弧/多段线首尾围合形成的闭合图形面积
        var compositeLoops = ClosedLoopAreaAnalyzer.ExtractClosedLoops(openCurves);
        foreach (var loop in compositeLoops)
        {
            var layer = GetLayer(loop.DominantLayer);
            layer.ClosedObjectCount++;
            layer.TotalArea += loop.Area;
        }

        tr.Commit();

        var layers = byLayer.Values
            .OrderByDescending(l => l.TotalLength)
            .ThenByDescending(l => l.TotalArea)
            .ThenBy(l => l.LayerName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new LengthAreaStatSummary
        {
            TotalObjectCount = layers.Sum(l => l.ObjectCount),
            CurveCount = layers.Sum(l => l.CurveCount),
            TotalLength = layers.Sum(l => l.TotalLength),
            ClosedObjectCount = layers.Sum(l => l.ClosedObjectCount),
            CompositeClosedCount = compositeLoops.Count,
            TotalArea = layers.Sum(l => l.TotalArea),
            Layers = layers
        };
    }

    private static bool TryGetCurveLength(Curve curve, out double length)
    {
        length = 0d;
        try
        {
            var d = curve.GetDistanceAtParameter(curve.EndParam);
            if (d >= 0d && !double.IsNaN(d) && !double.IsInfinity(d))
            {
                length = d;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private static bool IsClosedCurveForArea(Curve curve)
    {
        if (curve is Circle) return true;
        if (curve is Ellipse ellipse) return ellipse.Closed;
        if (curve is Spline spline) return spline.Closed;
        if (curve is Polyline pl)
        {
            if (pl.Closed) return true;
            return pl.NumberOfVertices >= 3
                && pl.StartPoint.DistanceTo(pl.EndPoint) <= 1e-4;
        }

        if (curve is Polyline2d pl2d)
        {
            if (pl2d.Closed) return true;
            try
            {
                return pl2d.StartPoint.DistanceTo(pl2d.EndPoint) <= 1e-4;
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    private static bool TryGetCurveArea(Curve curve, out double area)
    {
        area = 0d;
        try
        {
            var a = Math.Abs(curve.Area);
            if (a > 0d && !double.IsNaN(a) && !double.IsInfinity(a))
            {
                area = a;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    private static void WriteSummaryToDrawing(
        Document document,
        Point3d ucsPoint,
        LengthAreaStatSummary summary,
        LengthAreaStatOptions options)
    {
        var db = document.Database;
        var ucsToWorld = document.Editor.CurrentUserCoordinateSystem;
        var wcsPoint = ucsPoint.TransformBy(ucsToWorld);
        var ucsX = Vector3d.XAxis.TransformBy(ucsToWorld);
        var rotation = Math.Atan2(ucsX.Y, ucsX.X);

        var fmt = "F" + options.DecimalPlaces.ToString(CultureInfo.InvariantCulture);
        string FmtLen(double raw) => (raw * options.LengthFactor).ToString(fmt, CultureInfo.InvariantCulture) + options.LengthUnitSuffix;
        string FmtArea(double raw) => (raw * options.AreaFactor).ToString(fmt, CultureInfo.InvariantCulture) + options.AreaUnitSuffix;

        var lines = new List<string>
        {
            $"总长度: {FmtLen(summary.TotalLength)} (共 {summary.TotalObjectCount} 个对象)",
            $"闭合面积: {FmtArea(summary.TotalArea)} (闭合 {summary.ClosedObjectCount} 个)"
        };

        if (options.IncludeLayerBreakdownWhenWriting && summary.Layers.Count > 0)
        {
            lines.Add("--- 按图层明细 ---");
            foreach (var layer in summary.Layers)
            {
                lines.Add($"[{layer.LayerName}] 长度={FmtLen(layer.TotalLength)}, 面积={FmtArea(layer.TotalArea)} ({layer.ObjectCount}个)");
            }
        }

        using (document.LockDocument())
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
            var mtext = new MText
            {
                Location = wcsPoint,
                TextHeight = options.WriteTextHeight,
                Rotation = rotation,
                Attachment = AttachmentPoint.TopLeft,
                Contents = string.Join("\\P", lines),
                TextStyleId = db.Textstyle
            };
            mtext.SetDatabaseDefaults(db);

            space.AppendEntity(mtext);
            tr.AddNewlyCreatedDBObject(mtext, true);
            tr.Commit();
        }
    }
}
