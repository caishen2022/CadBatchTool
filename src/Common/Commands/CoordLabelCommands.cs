using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace ZwcadBatchPlot;

/// <summary>
/// 坐标引线标注命令（BCOORD）：
/// 两点法连续标注：第 1 点选目标坐标点，第 2 点选引线拐点位置，
/// 绘制经典工程双行引线（斜线 + 水平横线，上行 X= / 下行 Y=），
/// 支持 CAD 原生 XY 与测量坐标 XY 互换、WCS/UCS、单位系数、起点样式与实时撤销(U)/重设(S)。
/// </summary>
public static class CoordLabelCommands
{
    public static void Execute(Document document)
    {
        if (document == null)
        {
            return;
        }

        var settings = AppSettingsStore.Load();
        var options = settings.CoordLabel.Clone();

        if (!PromptSettingsLoop(document, ref options))
        {
            return;
        }

        SaveOptions(settings, options);

        var editor = document.Editor;
        var undoStack = new Stack<List<ObjectId>>();

        while (true)
        {
            var modeTag = options.AxisMode == CoordinateAxisMode.SurveySwapXY ? "测量XY互换" : "CAD原生XY";
            var p1Opts = new PromptPointOptions($"\n指定待标注坐标点 ({modeTag}) [撤销(U)/设置(S)] <结束>: ")
            {
                AllowNone = true
            };
            p1Opts.Keywords.Add("U", "U", "撤销(U)");
            p1Opts.Keywords.Add("S", "S", "设置(S)");

            var p1Res = editor.GetPoint(p1Opts);
            if (p1Res.Status == PromptStatus.Keyword)
            {
                if (string.Equals(p1Res.StringResult, "U", StringComparison.OrdinalIgnoreCase))
                {
                    if (undoStack.Count == 0)
                    {
                        editor.WriteMessage("\n没有可撤销的坐标标注。");
                        continue;
                    }

                    EraseEntities(document, undoStack.Pop());
                    editor.WriteMessage($"\n已撤销上一个坐标标注（当前已保留 {undoStack.Count} 处）。");
                    continue;
                }

                if (string.Equals(p1Res.StringResult, "S", StringComparison.OrdinalIgnoreCase))
                {
                    var next = options.Clone();
                    if (PromptSettingsLoop(document, ref next))
                    {
                        options = next;
                        SaveOptions(settings, options);
                    }

                    continue;
                }
            }

            if (p1Res.Status != PromptStatus.OK)
            {
                break;
            }

            var p1Ucs = p1Res.Value;
            var p2Opts = new PromptPointOptions("\n指定引线拐点位置: ")
            {
                UseBasePoint = true,
                BasePoint = p1Ucs,
                UseDashedLine = true,
                AllowNone = false
            };

            var p2Res = editor.GetPoint(p2Opts);
            if (p2Res.Status != PromptStatus.OK)
            {
                // 取消第 2 点时回到第 1 点继续循环，不退出命令
                continue;
            }

            var createdIds = PlaceCoordinateLeader(document, p1Ucs, p2Res.Value, options);
            if (createdIds.Count > 0)
            {
                undoStack.Push(createdIds);
            }
        }

        if (undoStack.Count > 0)
        {
            editor.WriteMessage($"\n坐标引线标注完成，共标注 {undoStack.Count} 处。");
        }
    }

    private static bool PromptSettingsLoop(Document document, ref CoordLabelOptions options)
    {
        while (true)
        {
            var dialog = new CoordLabelDialog(options);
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

    private static void SaveOptions(AppSettings settings, CoordLabelOptions options)
    {
        settings.CoordLabel = options.Clone();
        AppSettingsStore.TrySave(settings);
    }

    private static List<ObjectId> PlaceCoordinateLeader(
        Document document,
        Point3d p1Ucs,
        Point3d p2Ucs,
        CoordLabelOptions options)
    {
        var ids = new List<ObjectId>();
        var db = document.Database;
        var ucsToWorld = document.Editor.CurrentUserCoordinateSystem;
        var p1Wcs = p1Ucs.TransformBy(ucsToWorld);

        // 读取待标注的坐标值（WCS 或当前 UCS）
        var rawX = options.CoordSource == CoordinateSystemSource.CurrentUcs ? p1Ucs.X : p1Wcs.X;
        var rawY = options.CoordSource == CoordinateSystemSource.CurrentUcs ? p1Ucs.Y : p1Wcs.Y;
        var (topLine, bottomLine) = options.FormatCoordinates(rawX, rawY);

        var h = options.TextHeight;
        var ucsXAxis = Vector3d.XAxis.TransformBy(ucsToWorld);
        var textRotation = Math.Atan2(ucsXAxis.Y, ucsXAxis.X);

        // 根据第 2 点相对第 1 点的左右关系确定水平横线朝向（+1 向右，-1 向左）
        var goRight = p2Ucs.X >= p1Ucs.X - 1e-6;
        var dir = goRight ? 1.0d : -1.0d;

        using (document.LockDocument())
        using (var tr = db.TransactionManager.StartTransaction())
        {
            var space = (BlockTableRecord)tr.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);

            // 先构造上下两行文字以测量精确宽度（先放临时原点，随后更新准确位置）
            var topText = CreateLabelText(db, topLine, h, textRotation);
            var bottomText = CreateLabelText(db, bottomLine, h, textRotation);

            var topW = MeasureTextWidth(topText, topLine, h);
            var bottomW = MeasureTextWidth(bottomText, bottomLine, h);
            var maxTextWidth = Math.Max(topW, bottomW);

            var textMarginX = h * 0.25d;
            var textGapY = h * 0.25d;
            var landingLen = Math.Max(maxTextWidth + textMarginX * 2.2d, h * 3.0d);

            var p3Ucs = new Point3d(p2Ucs.X + dir * landingLen, p2Ucs.Y, p2Ucs.Z);
            var p2Wcs = p2Ucs.TransformBy(ucsToWorld);
            var p3Wcs = p3Ucs.TransformBy(ucsToWorld);

            // 文字统一左对齐排在横线区间内，确保 X= 与 Y= 等号上下对齐
            var textStartX = goRight
                ? p2Ucs.X + textMarginX
                : p3Ucs.X + textMarginX;
            var topPosWcs = new Point3d(textStartX, p2Ucs.Y + textGapY, p2Ucs.Z).TransformBy(ucsToWorld);
            var bottomPosWcs = new Point3d(textStartX, p2Ucs.Y - textGapY - h, p2Ucs.Z).TransformBy(ucsToWorld);

            topText.Position = topPosWcs;
            bottomText.Position = bottomPosWcs;

            // 1. 经典双行引线主线（P1 -> P2 -> P3 一体多段线）
            var leader = new Polyline(3);
            leader.AddVertexAt(0, new Point2d(p1Wcs.X, p1Wcs.Y), 0d, 0d, 0d);
            leader.AddVertexAt(1, new Point2d(p2Wcs.X, p2Wcs.Y), 0d, 0d, 0d);
            leader.AddVertexAt(2, new Point2d(p3Wcs.X, p3Wcs.Y), 0d, 0d, 0d);
            leader.Elevation = p1Wcs.Z;
            leader.SetDatabaseDefaults(db);

            ids.Add(space.AppendEntity(leader));
            tr.AddNewlyCreatedDBObject(leader, true);

            // 2. 起点符号（实心箭头 / 实心圆点 / 无）
            if (options.StartStyle == LeaderStartStyle.Arrow)
            {
                var arrow = TryCreateArrowMarker(db, p1Wcs, p2Wcs, h);
                if (arrow != null)
                {
                    ids.Add(space.AppendEntity(arrow));
                    tr.AddNewlyCreatedDBObject(arrow, true);
                }
            }
            else if (options.StartStyle == LeaderStartStyle.Dot)
            {
                var dot = CreateDotMarker(db, p1Wcs, h);
                ids.Add(space.AppendEntity(dot));
                tr.AddNewlyCreatedDBObject(dot, true);
            }

            // 3. 添加上行与下行文字
            ids.Add(space.AppendEntity(topText));
            tr.AddNewlyCreatedDBObject(topText, true);

            ids.Add(space.AppendEntity(bottomText));
            tr.AddNewlyCreatedDBObject(bottomText, true);

            tr.Commit();
        }

        return ids;
    }

    private static DBText CreateLabelText(Database db, string content, double height, double rotation)
    {
        var text = new DBText
        {
            TextString = content,
            Height = height,
            Rotation = rotation,
            HorizontalMode = TextHorizontalMode.TextLeft,
            VerticalMode = TextVerticalMode.TextBase,
            TextStyleId = db.Textstyle
        };
        text.SetDatabaseDefaults(db);
        return text;
    }

    private static double MeasureTextWidth(DBText text, string content, double height)
    {
        try
        {
            var ext = text.GeometricExtents;
            var dx = ext.MaxPoint.X - ext.MinPoint.X;
            // 无旋转时直接取 X 宽；有旋转时回退字符估算避免斜包络放大
            if (Math.Abs(text.Rotation) < 1e-4 && dx > 1e-6)
            {
                return dx;
            }
        }
        catch
        {
        }

        double units = 0d;
        foreach (var ch in content ?? "")
        {
            if (ch > 127) units += 1.0d;
            else if (ch == '.' || ch == ',' || ch == ':') units += 0.35d;
            else units += 0.68d;
        }

        return Math.Max(units, 2.0d) * height;
    }

    /// <summary>绘制从 P1 指向 P2 方向的经典实心箭头（渐变宽多段线）。</summary>
    private static Polyline? TryCreateArrowMarker(Database db, Point3d p1, Point3d p2, double textHeight)
    {
        var dx = p2.X - p1.X;
        var dy = p2.Y - p1.Y;
        var segLen = Math.Sqrt(dx * dx + dy * dy);
        if (segLen < 1e-6)
        {
            return null;
        }

        var arrowLen = Math.Min(textHeight * 0.95d, segLen * 0.5d);
        var arrowWidth = arrowLen * 0.34d;
        var ux = dx / segLen;
        var uy = dy / segLen;

        var tip = new Point2d(p1.X, p1.Y);
        var tail = new Point2d(p1.X + ux * arrowLen, p1.Y + uy * arrowLen);

        var pl = new Polyline(2);
        pl.AddVertexAt(0, tip, 0d, 0d, arrowWidth);
        pl.AddVertexAt(1, tail, 0d, 0d, 0d);
        pl.Elevation = p1.Z;
        pl.SetDatabaseDefaults(db);
        return pl;
    }

    /// <summary>绘制实心圆点（等价于 CAD 经典 DONUT 闭合宽多段线）。</summary>
    private static Polyline CreateDotMarker(Database db, Point3d center, double textHeight)
    {
        var diameter = textHeight * 0.36d;
        var r = diameter * 0.25d;
        var pl = new Polyline(2) { Closed = true };
        pl.AddVertexAt(0, new Point2d(center.X - r, center.Y), 1.0d, diameter * 0.5d, diameter * 0.5d);
        pl.AddVertexAt(1, new Point2d(center.X + r, center.Y), 1.0d, diameter * 0.5d, diameter * 0.5d);
        pl.Elevation = center.Z;
        pl.SetDatabaseDefaults(db);
        return pl;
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
