using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace ZwcadBatchPlot;

/// <summary>
/// 逐点批量编号命令（BNUM）：
/// 支持自定义起始值、递增/递减、步长、补零位数、前缀/后缀、字高与外框（无框/圆圈/方框），
/// 逐点点击放置，支持命令行实时撤销(U)与重新设置(S)。
/// </summary>
public static class BatchNumberCommands
{
    public static void Execute(Document document)
    {
        if (document == null)
        {
            return;
        }

        var settings = AppSettingsStore.Load();
        var options = settings.TextNumbering.Clone();

        if (!PromptSettingsLoop(document, ref options))
        {
            return;
        }

        SaveOptions(settings, options);

        var editor = document.Editor;
        var currentIndex = 0;
        var undoStack = new Stack<(int Index, List<ObjectId> EntityIds)>();

        while (true)
        {
            var label = options.Rule.FormatAt(currentIndex);
            var pointOptions = new PromptPointOptions($"\n指定编号 [{label}] 放置点 [撤销(U)/设置(S)] <结束>: ")
            {
                AllowNone = true
            };
            pointOptions.Keywords.Add("U", "U", "撤销(U)");
            pointOptions.Keywords.Add("S", "S", "设置(S)");

            var res = editor.GetPoint(pointOptions);
            if (res.Status == PromptStatus.Keyword)
            {
                if (string.Equals(res.StringResult, "U", StringComparison.OrdinalIgnoreCase))
                {
                    if (undoStack.Count == 0)
                    {
                        editor.WriteMessage("\n没有可撤销的编号。");
                        continue;
                    }

                    var last = undoStack.Pop();
                    EraseEntities(document, last.EntityIds);
                    currentIndex = last.Index;
                    editor.WriteMessage($"\n已撤销，当前待放置编号恢复为 [{options.Rule.FormatAt(currentIndex)}]。");
                    continue;
                }

                if (string.Equals(res.StringResult, "S", StringComparison.OrdinalIgnoreCase))
                {
                    // 重新打开设置窗体时，以当前尚未放置的值作为起始值方便续编
                    var resume = options.Clone();
                    resume.Rule.StartNumber = options.Rule.ValueAt(currentIndex);
                    if (PromptSettingsLoop(document, ref resume))
                    {
                        options = resume;
                        currentIndex = 0;
                        SaveOptions(settings, options);
                    }

                    continue;
                }
            }

            if (res.Status != PromptStatus.OK)
            {
                break;
            }

            var createdIds = PlaceNumberEntity(document, res.Value, label, options);
            if (createdIds.Count > 0)
            {
                undoStack.Push((currentIndex, createdIds));
                currentIndex++;
            }
        }

        if (undoStack.Count > 0)
        {
            editor.WriteMessage($"\n逐点批量编号完成，共放置 {undoStack.Count} 个编号。");
        }
    }

    private static bool PromptSettingsLoop(Document document, ref TextNumberingOptions options)
    {
        while (true)
        {
            var dialog = new BatchNumberDialog(options);
            if (CadDialog.ShowModal(dialog) != true)
            {
                return false;
            }

            options = dialog.ResultOptions;
            if (!dialog.RequestPickHeight)
            {
                return true;
            }

            var distOpts = new PromptDistanceOptions("\n在图中指定两点距离作为字高: ")
            {
                AllowNegative = false,
                AllowZero = false,
                AllowNone = true
            };
            var distRes = document.Editor.GetDistance(distOpts);
            if (distRes.Status == PromptStatus.OK && distRes.Value > 1e-6)
            {
                options.TextHeight = Math.Round(distRes.Value, 3);
            }
        }
    }

    private static void SaveOptions(AppSettings settings, TextNumberingOptions options)
    {
        settings.TextNumbering = options.Clone();
        AppSettingsStore.TrySave(settings);
    }

    private static List<ObjectId> PlaceNumberEntity(
        Document document,
        Point3d ucsPoint,
        string label,
        TextNumberingOptions options)
    {
        var ids = new List<ObjectId>();
        var db = document.Database;
        var ucsToWorld = document.Editor.CurrentUserCoordinateSystem;
        var wcsPoint = ucsPoint.TransformBy(ucsToWorld);

        // 从当前 UCS 提取 X 轴方向用于旋转对齐文字与方框
        var ucsX = Vector3d.XAxis.TransformBy(ucsToWorld);
        var rotation = Math.Atan2(ucsX.Y, ucsX.X);

        using (document.LockDocument())
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

            var text = new DBText
            {
                TextString = label,
                Height = options.TextHeight,
                Rotation = rotation,
                HorizontalMode = TextHorizontalMode.TextMid,
                VerticalMode = TextVerticalMode.TextVerticalMid,
                Position = wcsPoint,
                AlignmentPoint = wcsPoint,
                TextStyleId = db.Textstyle
            };
            text.SetDatabaseDefaults(db);
            text.AdjustAlignment(db);

            var textId = space.AppendEntity(text);
            tr.AddNewlyCreatedDBObject(text, true);
            ids.Add(textId);

            if (options.FrameStyle != NumberFrameStyle.None)
            {
                var (contentWidth, contentHeight) = MeasureTextSpan(text, label, options.TextHeight);
                var padding = options.TextHeight * options.FramePaddingFactor;

                if (options.FrameStyle == NumberFrameStyle.Circle)
                {
                    var halfW = contentWidth * 0.5d;
                    var halfH = contentHeight * 0.5d;
                    var radius = Math.Sqrt(halfW * halfW + halfH * halfH) + padding;
                    var circle = new Circle(wcsPoint, Vector3d.ZAxis, Math.Max(radius, options.TextHeight * 0.8d));
                    circle.SetDatabaseDefaults(db);
                    var circleId = space.AppendEntity(circle);
                    tr.AddNewlyCreatedDBObject(circle, true);
                    ids.Add(circleId);
                }
                else if (options.FrameStyle == NumberFrameStyle.Box)
                {
                    var halfW = contentWidth * 0.5d + padding;
                    var halfH = contentHeight * 0.5d + padding;
                    var cos = Math.Cos(rotation);
                    var sin = Math.Sin(rotation);
                    Point2d ToCorner(double lx, double ly) =>
                        new(wcsPoint.X + lx * cos - ly * sin, wcsPoint.Y + lx * sin + ly * cos);

                    var box = new Polyline(4) { Closed = true };
                    box.AddVertexAt(0, ToCorner(-halfW, -halfH), 0, 0, 0);
                    box.AddVertexAt(1, ToCorner(halfW, -halfH), 0, 0, 0);
                    box.AddVertexAt(2, ToCorner(halfW, halfH), 0, 0, 0);
                    box.AddVertexAt(3, ToCorner(-halfW, halfH), 0, 0, 0);
                    box.SetDatabaseDefaults(db);
                    var boxId = space.AppendEntity(box);
                    tr.AddNewlyCreatedDBObject(box, true);
                    ids.Add(boxId);
                }
            }

            tr.Commit();
        }

        return ids;
    }

    private static (double Width, double Height) MeasureTextSpan(DBText text, string label, double textHeight)
    {
        try
        {
            var ext = text.GeometricExtents;
            var w = Math.Abs(ext.MaxPoint.X - ext.MinPoint.X);
            var h = Math.Abs(ext.MaxPoint.Y - ext.MinPoint.Y);
            if (w > 1e-6 && h > 1e-6)
            {
                return (w, h);
            }
        }
        catch
        {
        }

        // 兜底估算宽度（中文字符约 1.0 倍字高，ASCII 字符约 0.72 倍字高）
        double units = 0d;
        foreach (var ch in label ?? "")
        {
            units += ch > 127 ? 1.0d : 0.72d;
        }

        return (Math.Max(units, 0.8d) * textHeight, textHeight);
    }

    private static void EraseEntities(Document document, IEnumerable<ObjectId> ids)
    {
        var db = document.Database;
        using (document.LockDocument())
        using (var tr = db.TransactionManager.StartTransaction())
        {
            foreach (var id in ids)
            {
                if (id.IsNull || id.IsErased)
                {
                    continue;
                }

                try
                {
                    var obj = tr.GetObject(id, OpenMode.ForWrite, false);
                    obj.Erase(true);
                }
                catch
                {
                }
            }

            tr.Commit();
        }
    }
}
