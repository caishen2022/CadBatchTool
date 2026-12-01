using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace ZwcadBatchPlot;

public sealed class ClosedLoopAreaResult
{
    public double Area { get; set; }
    public string DominantLayer { get; set; } = "0";
    public int EdgeCount { get; set; }
}

/// <summary>
/// 多线段/曲线围合闭合图形面积分析器：
/// 将选中的开放直线、圆弧、开放多段线、椭圆弧、样条曲线构造成 2D 平面图，
/// 自动处理端点容差吸附、T 型接点与直线相交切分、度为 1 悬空枝剪枝，
/// 通过半边平面面遍历提取所有极小闭合区域并精确计算面积（直线用鞋带公式，圆弧用解析弓形公式，样条/椭圆高密度采样）。
/// 全程纯内存几何计算，不修改 CAD 图纸数据库。
/// </summary>
public static class ClosedLoopAreaAnalyzer
{
    private const double VertexTolerance = 1e-3;
    private const double MinSegmentLength = 1e-6;
    private const double MinFaceArea = 1e-6;
    private const int MaxStraightEdgesForFullIntersection = 3000;

    private enum EdgeKind
    {
        Straight = 0,
        CircularArc = 1,
        PolylineChain = 2
    }

    private sealed class PrimitiveEdge
    {
        public EdgeKind Kind;
        public string Layer = "0";
        public double X1, Y1, X2, Y2;
        public double Length;

        // CircularArc 专用
        public double Radius;
        public double SignedSweep; // CCW 为正，CW 为负
        public double StartOutAngle;
        public double EndOutAngle; // 从终点反向离开的切线角

        // PolylineChain 专用（从起点到终点的 2D 采样点）
        public List<(double X, double Y)>? Points;
    }

    private sealed class GraphEdge
    {
        public int U;
        public int V;
        public EdgeKind Kind;
        public string Layer = "0";
        public double Length;
        public double Radius;
        public double SignedSweep;
        public double OutAngleFromU;
        public double OutAngleFromV;
        public double CurvatureFromU;
        public double CurvatureFromV;
        public List<(double X, double Y)>? Points; // U -> V 方向
        public bool Active = true;
    }

    /// <summary>
    /// 从开放曲线集合中识别所有多线段围合的闭合区域及其精确面积。
    /// </summary>
    public static List<ClosedLoopAreaResult> ExtractClosedLoops(IReadOnlyList<(Curve Curve, string Layer)> openCurves)
    {
        var results = new List<ClosedLoopAreaResult>();
        if (openCurves == null || openCurves.Count < 2)
        {
            return results;
        }

        // 1. 将所有开放曲线拆解为 2D 基础几何边
        var straightEdges = new List<PrimitiveEdge>();
        var curvedEdges = new List<PrimitiveEdge>();

        foreach (var (curve, layer) in openCurves)
        {
            var lay = string.IsNullOrWhiteSpace(layer) ? "0" : layer;
            ExtractPrimitiveEdges(curve, lay, straightEdges, curvedEdges);
        }

        if (straightEdges.Count + curvedEdges.Count < 2)
        {
            return results;
        }

        // 2. 切分直线段的 T 型接点与交点
        var splitStraights = SplitStraightEdges(straightEdges, curvedEdges);

        var allPrimitives = new List<PrimitiveEdge>(splitStraights.Count + curvedEdges.Count);
        allPrimitives.AddRange(splitStraights);
        allPrimitives.AddRange(curvedEdges);

        if (allPrimitives.Count < 2)
        {
            return results;
        }

        // 3. 端点容差吸附构造顶点表 + 去重边
        var vertices = new List<(double X, double Y)>();
        var cellMap = new Dictionary<(long, long), List<int>>();

        int GetOrCreateVertex(double x, double y)
        {
            var gx = (long)Math.Floor(x / VertexTolerance);
            var gy = (long)Math.Floor(y / VertexTolerance);
            var bestIdx = -1;
            var bestDistSq = VertexTolerance * VertexTolerance;

            for (var dx = -1; dx <= 1; dx++)
            {
                for (var dy = -1; dy <= 1; dy++)
                {
                    if (!cellMap.TryGetValue((gx + dx, gy + dy), out var bucket)) continue;
                    foreach (var idx in bucket)
                    {
                        var vx = vertices[idx].X - x;
                        var vy = vertices[idx].Y - y;
                        var d2 = vx * vx + vy * vy;
                        if (d2 <= bestDistSq)
                        {
                            bestDistSq = d2;
                            bestIdx = idx;
                        }
                    }
                }
            }

            if (bestIdx >= 0)
            {
                return bestIdx;
            }

            var newIdx = vertices.Count;
            vertices.Add((x, y));
            if (!cellMap.TryGetValue((gx, gy), out var list))
            {
                list = new List<int>(2);
                cellMap[(gx, gy)] = list;
            }
            list.Add(newIdx);
            return newIdx;
        }

        var edges = new List<GraphEdge>(allPrimitives.Count);
        var straightDedup = new HashSet<(int, int)>();
        var curvedDedup = new HashSet<(int, int, long, long)>();

        foreach (var prim in allPrimitives)
        {
            var u = GetOrCreateVertex(prim.X1, prim.Y1);
            var v = GetOrCreateVertex(prim.X2, prim.Y2);

            if (prim.Kind == EdgeKind.Straight)
            {
                if (u == v) continue;
                var key = u < v ? (u, v) : (v, u);
                if (!straightDedup.Add(key)) continue;

                var pU = vertices[u];
                var pV = vertices[v];
                var len = Math.Sqrt((pV.X - pU.X) * (pV.X - pU.X) + (pV.Y - pU.Y) * (pV.Y - pU.Y));
                if (len < MinSegmentLength) continue;

                edges.Add(new GraphEdge
                {
                    U = u,
                    V = v,
                    Kind = EdgeKind.Straight,
                    Layer = prim.Layer,
                    Length = len,
                    OutAngleFromU = NormalizeAngle(Math.Atan2(pV.Y - pU.Y, pV.X - pU.X)),
                    OutAngleFromV = NormalizeAngle(Math.Atan2(pU.Y - pV.Y, pU.X - pV.X)),
                    CurvatureFromU = 0d,
                    CurvatureFromV = 0d
                });
            }
            else if (prim.Kind == EdgeKind.CircularArc)
            {
                if (u == v) continue;
                var mid = ComputeArcMidpoint(prim);
                var qx = (long)Math.Round(mid.X / VertexTolerance);
                var qy = (long)Math.Round(mid.Y / VertexTolerance);
                var minV = Math.Min(u, v);
                var maxV = Math.Max(u, v);
                if (!curvedDedup.Add((minV, maxV, qx, qy))) continue;

                var invR = prim.Radius > 1e-9 ? 1.0 / prim.Radius : 0d;
                var curvU = prim.SignedSweep >= 0 ? invR : -invR;
                var curvV = -curvU;

                edges.Add(new GraphEdge
                {
                    U = u,
                    V = v,
                    Kind = EdgeKind.CircularArc,
                    Layer = prim.Layer,
                    Length = prim.Length,
                    Radius = prim.Radius,
                    SignedSweep = prim.SignedSweep,
                    OutAngleFromU = NormalizeAngle(prim.StartOutAngle),
                    OutAngleFromV = NormalizeAngle(prim.EndOutAngle),
                    CurvatureFromU = curvU,
                    CurvatureFromV = curvV
                });
            }
            else if (prim.Kind == EdgeKind.PolylineChain && prim.Points != null && prim.Points.Count >= 2)
            {
                if (u == v) continue;
                var mid = prim.Points[prim.Points.Count / 2];
                var qx = (long)Math.Round(mid.X / VertexTolerance);
                var qy = (long)Math.Round(mid.Y / VertexTolerance);
                var minV = Math.Min(u, v);
                var maxV = Math.Max(u, v);
                if (!curvedDedup.Add((minV, maxV, qx, qy))) continue;

                // 用吸附后的精确顶点替换首尾点，确保闭环无微小缝隙
                var pts = new List<(double X, double Y)>(prim.Points);
                pts[0] = vertices[u];
                pts[pts.Count - 1] = vertices[v];

                edges.Add(new GraphEdge
                {
                    U = u,
                    V = v,
                    Kind = EdgeKind.PolylineChain,
                    Layer = prim.Layer,
                    Length = prim.Length,
                    OutAngleFromU = NormalizeAngle(prim.StartOutAngle),
                    OutAngleFromV = NormalizeAngle(prim.EndOutAngle),
                    CurvatureFromU = 0d,
                    CurvatureFromV = 0d,
                    Points = pts
                });
            }
        }

        if (edges.Count < 2)
        {
            return results;
        }

        // 4. 迭代裁剪度 <= 1 的悬空枝（2-core 提取）
        var adj = new List<int>[vertices.Count];
        for (var i = 0; i < vertices.Count; i++) adj[i] = new List<int>();
        var degree = new int[vertices.Count];

        for (var eIdx = 0; eIdx < edges.Count; eIdx++)
        {
            var e = edges[eIdx];
            adj[e.U].Add(eIdx);
            adj[e.V].Add(eIdx);
            degree[e.U]++;
            degree[e.V]++;
        }

        var pruneQueue = new Queue<int>();
        for (var v = 0; v < vertices.Count; v++)
        {
            if (degree[v] == 1) pruneQueue.Enqueue(v);
        }

        while (pruneQueue.Count > 0)
        {
            var v = pruneQueue.Dequeue();
            if (degree[v] != 1) continue;

            foreach (var eIdx in adj[v])
            {
                var e = edges[eIdx];
                if (!e.Active) continue;
                e.Active = false;
                var other = e.U == v ? e.V : e.U;
                degree[v]--;
                degree[other]--;
                if (degree[other] == 1)
                {
                    pruneQueue.Enqueue(other);
                }
                break;
            }
        }

        // 5. 为剩余有效边构造半边并在每个顶点按逆时针切线角排序
        // 半边编码：he = edgeIndex * 2 + dir (dir=0: U->V, dir=1: V->U), twin = he ^ 1
        var outgoing = new List<int>[vertices.Count];
        for (var i = 0; i < vertices.Count; i++) outgoing[i] = new List<int>();

        var activeEdgeCount = 0;
        for (var eIdx = 0; eIdx < edges.Count; eIdx++)
        {
            if (!edges[eIdx].Active) continue;
            activeEdgeCount++;
            outgoing[edges[eIdx].U].Add(eIdx * 2);
            outgoing[edges[eIdx].V].Add(eIdx * 2 + 1);
        }

        if (activeEdgeCount < 2)
        {
            return results;
        }

        (double Angle, double Curv) GetHalfEdgeKey(int he)
        {
            var e = edges[he >> 1];
            return (he & 1) == 0
                ? (e.OutAngleFromU, e.CurvatureFromU)
                : (e.OutAngleFromV, e.CurvatureFromV);
        }

        var posInOutgoing = new Dictionary<int, int>(activeEdgeCount * 2);
        for (var v = 0; v < vertices.Count; v++)
        {
            var list = outgoing[v];
            if (list.Count == 0) continue;

            list.Sort((a, b) =>
            {
                var ka = GetHalfEdgeKey(a);
                var kb = GetHalfEdgeKey(b);
                var diff = ka.Angle - kb.Angle;
                if (Math.Abs(diff) > 1e-7) return diff < 0 ? -1 : 1;
                var cDiff = ka.Curv - kb.Curv;
                if (Math.Abs(cDiff) > 1e-9) return cDiff < 0 ? -1 : 1;
                return a.CompareTo(b);
            });

            for (var k = 0; k < list.Count; k++)
            {
                posInOutgoing[list[k]] = k;
            }
        }

        // 6. 半边面遍历：在目标顶点处取 twin 顺时针方向下一条出边 -> 内部有界极小面为逆时针（有向面积 > 0）
        var visited = new bool[edges.Count * 2];
        var maxSteps = activeEdgeCount * 2 + 4;

        for (var startHe = 0; startHe < visited.Length; startHe++)
        {
            var startEdge = edges[startHe >> 1];
            if (!startEdge.Active || visited[startHe]) continue;

            var cycle = new List<int>();
            var cur = startHe;
            var closedProperly = false;

            for (var step = 0; step < maxSteps; step++)
            {
                if (visited[cur])
                {
                    closedProperly = cur == startHe;
                    break;
                }

                visited[cur] = true;
                cycle.Add(cur);

                var e = edges[cur >> 1];
                var targetV = (cur & 1) == 0 ? e.V : e.U;
                var twin = cur ^ 1;
                var outList = outgoing[targetV];
                if (outList.Count == 0 || !posInOutgoing.TryGetValue(twin, out var twinIdx))
                {
                    break;
                }

                var nextIdx = (twinIdx - 1 + outList.Count) % outList.Count;
                cur = outList[nextIdx];
                if (cur == startHe)
                {
                    closedProperly = true;
                    break;
                }
            }

            if (!closedProperly || cycle.Count < 2) continue;

            var signedArea = ComputeCycleSignedArea(cycle, edges, vertices);
            if (signedArea <= MinFaceArea)
            {
                // <= 0 为外部无界面或零面积退化面，自动剔除
                continue;
            }

            // 排除双侧都被同一面经过的桥边，按实际围合边界的最长图层归属
            var edgeVisitCount = new Dictionary<int, int>();
            foreach (var he in cycle)
            {
                var eIdx = he >> 1;
                edgeVisitCount[eIdx] = edgeVisitCount.TryGetValue(eIdx, out var c) ? c + 1 : 1;
            }

            var layerLengths = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var boundaryEdgeCount = 0;
            foreach (var kv in edgeVisitCount)
            {
                if (kv.Value != 1) continue; // 桥边跳过
                boundaryEdgeCount++;
                var e = edges[kv.Key];
                layerLengths[e.Layer] = layerLengths.TryGetValue(e.Layer, out var len)
                    ? len + e.Length
                    : e.Length;
            }

            if (boundaryEdgeCount < 2) continue;

            var dominantLayer = layerLengths
                .OrderByDescending(kv => kv.Value)
                .Select(kv => kv.Key)
                .FirstOrDefault() ?? "0";

            results.Add(new ClosedLoopAreaResult
            {
                Area = signedArea,
                DominantLayer = dominantLayer,
                EdgeCount = boundaryEdgeCount
            });
        }

        return results;
    }

    private static double ComputeCycleSignedArea(
        List<int> cycle,
        List<GraphEdge> edges,
        List<(double X, double Y)> vertices)
    {
        var area = 0d;

        foreach (var he in cycle)
        {
            var e = edges[he >> 1];
            var forward = (he & 1) == 0;
            var p1 = forward ? vertices[e.U] : vertices[e.V];
            var p2 = forward ? vertices[e.V] : vertices[e.U];

            switch (e.Kind)
            {
                case EdgeKind.Straight:
                    area += 0.5 * (p1.X * p2.Y - p2.X * p1.Y);
                    break;

                case EdgeKind.CircularArc:
                {
                    area += 0.5 * (p1.X * p2.Y - p2.X * p1.Y);
                    var sweep = forward ? e.SignedSweep : -e.SignedSweep;
                    area += 0.5 * e.Radius * e.Radius * (sweep - Math.Sin(sweep));
                    break;
                }

                case EdgeKind.PolylineChain:
                {
                    var pts = e.Points;
                    if (pts != null && pts.Count >= 2)
                    {
                        if (forward)
                        {
                            for (var i = 0; i < pts.Count - 1; i++)
                            {
                                area += 0.5 * (pts[i].X * pts[i + 1].Y - pts[i + 1].X * pts[i].Y);
                            }
                        }
                        else
                        {
                            for (var i = pts.Count - 1; i > 0; i--)
                            {
                                area += 0.5 * (pts[i].X * pts[i - 1].Y - pts[i - 1].X * pts[i].Y);
                            }
                        }
                    }
                    break;
                }
            }
        }

        return area;
    }

    private static void ExtractPrimitiveEdges(
        Curve curve,
        string layer,
        List<PrimitiveEdge> straightEdges,
        List<PrimitiveEdge> curvedEdges)
    {
        try
        {
            if (curve is Line line)
            {
                AddStraightEdge(straightEdges, layer, line.StartPoint.X, line.StartPoint.Y, line.EndPoint.X, line.EndPoint.Y);
                return;
            }

            if (curve is Arc arc)
            {
                AddCircularArcFromCurve(curvedEdges, straightEdges, layer, arc, arc.Radius);
                return;
            }

            if (curve is Polyline pl)
            {
                var segCount = pl.Closed ? pl.NumberOfVertices : Math.Max(0, pl.NumberOfVertices - 1);
                for (var i = 0; i < segCount; i++)
                {
                    var segType = pl.GetSegmentType(i);
                    if (segType == SegmentType.Line)
                    {
                        var seg = pl.GetLineSegmentAt(i);
                        AddStraightEdge(straightEdges, layer, seg.StartPoint.X, seg.StartPoint.Y, seg.EndPoint.X, seg.EndPoint.Y);
                    }
                    else if (segType == SegmentType.Arc)
                    {
                        var d0 = pl.GetDistanceAtParameter(i);
                        var d1 = pl.GetDistanceAtParameter(i + 1);
                        var segLen = Math.Abs(d1 - d0);
                        var pStart = pl.GetPointAtParameter(i);
                        var pEnd = pl.GetPointAtParameter(i + 1);
                        var pMid = pl.GetPointAtDist(0.5 * (d0 + d1));
                        using var arc3d = pl.GetArcSegmentAt(i);
                        AddCircularArcFrom3Points(curvedEdges, straightEdges, layer, pStart, pMid, pEnd, arc3d.Radius, segLen);
                    }
                }
                return;
            }

            // 其他开放曲线（Polyline2d / Polyline3d / Ellipse 弧 / Spline）：按参数高密度采样为 2D 折线边
            AddSampledCurveEdge(curvedEdges, straightEdges, layer, curve);
        }
        catch
        {
        }
    }

    private static void AddStraightEdge(
        List<PrimitiveEdge> straightEdges,
        string layer,
        double x1, double y1, double x2, double y2)
    {
        var dx = x2 - x1;
        var dy = y2 - y1;
        var len = Math.Sqrt(dx * dx + dy * dy);
        if (len < MinSegmentLength) return;

        straightEdges.Add(new PrimitiveEdge
        {
            Kind = EdgeKind.Straight,
            Layer = layer,
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Length = len
        });
    }

    private static void AddCircularArcFromCurve(
        List<PrimitiveEdge> curvedEdges,
        List<PrimitiveEdge> straightEdges,
        string layer,
        Curve arc,
        double radius)
    {
        var totalLen = arc.GetDistanceAtParameter(arc.EndParam);
        if (totalLen < MinSegmentLength || radius < MinSegmentLength) return;

        var pStart = arc.StartPoint;
        var pEnd = arc.EndPoint;
        var pMid = arc.GetPointAtDist(totalLen * 0.5);
        AddCircularArcFrom3Points(curvedEdges, straightEdges, layer, pStart, pMid, pEnd, radius, totalLen);
    }

    private static void AddCircularArcFrom3Points(
        List<PrimitiveEdge> curvedEdges,
        List<PrimitiveEdge> straightEdges,
        string layer,
        Point3d pStart,
        Point3d pMid,
        Point3d pEnd,
        double radius,
        double arcLength)
    {
        if (arcLength < MinSegmentLength || radius < MinSegmentLength) return;

        var absSweep = arcLength / radius;
        if (absSweep < 1e-5)
        {
            AddStraightEdge(straightEdges, layer, pStart.X, pStart.Y, pEnd.X, pEnd.Y);
            return;
        }

        // 用 (Mid - Start) x (End - Mid) 判定 2D 投影下实际 CCW / CW 方向（自动免疫镜像 OCS 法向）
        var v1x = pMid.X - pStart.X;
        var v1y = pMid.Y - pStart.Y;
        var v2x = pEnd.X - pMid.X;
        var v2y = pEnd.Y - pMid.Y;
        var cross = v1x * v2y - v1y * v2x;
        var signedSweep = cross >= 0d ? absSweep : -absSweep;

        var chordAngle = Math.Atan2(pEnd.Y - pStart.Y, pEnd.X - pStart.X);
        var startOutAngle = NormalizeAngle(chordAngle - signedSweep * 0.5);
        var endOutAngle = NormalizeAngle(chordAngle + Math.PI + signedSweep * 0.5);

        curvedEdges.Add(new PrimitiveEdge
        {
            Kind = EdgeKind.CircularArc,
            Layer = layer,
            X1 = pStart.X,
            Y1 = pStart.Y,
            X2 = pEnd.X,
            Y2 = pEnd.Y,
            Length = arcLength,
            Radius = radius,
            SignedSweep = signedSweep,
            StartOutAngle = startOutAngle,
            EndOutAngle = endOutAngle
        });
    }

    private static void AddSampledCurveEdge(
        List<PrimitiveEdge> curvedEdges,
        List<PrimitiveEdge> straightEdges,
        string layer,
        Curve curve)
    {
        var totalLen = curve.GetDistanceAtParameter(curve.EndParam);
        if (totalLen < MinSegmentLength) return;

        var pStart = curve.StartPoint;
        var pEnd = curve.EndPoint;
        const int steps = 64;
        var pts = new List<(double X, double Y)>(steps + 1);
        var startParam = curve.StartParam;
        var endParam = curve.EndParam;

        for (var i = 0; i <= steps; i++)
        {
            var param = startParam + (endParam - startParam) * i / steps;
            var pt = curve.GetPointAtParameter(param);
            pts.Add((pt.X, pt.Y));
        }

        double startAngle;
        double endAngle;
        try
        {
            var dStart = curve.GetFirstDerivative(startParam);
            var dEnd = curve.GetFirstDerivative(endParam);
            startAngle = (dStart.X * dStart.X + dStart.Y * dStart.Y) > 1e-12
                ? Math.Atan2(dStart.Y, dStart.X)
                : Math.Atan2(pts[1].Y - pts[0].Y, pts[1].X - pts[0].X);
            endAngle = (dEnd.X * dEnd.X + dEnd.Y * dEnd.Y) > 1e-12
                ? Math.Atan2(-dEnd.Y, -dEnd.X)
                : Math.Atan2(pts[pts.Count - 2].Y - pts[pts.Count - 1].Y, pts[pts.Count - 2].X - pts[pts.Count - 1].X);
        }
        catch
        {
            startAngle = Math.Atan2(pts[1].Y - pts[0].Y, pts[1].X - pts[0].X);
            endAngle = Math.Atan2(pts[pts.Count - 2].Y - pts[pts.Count - 1].Y, pts[pts.Count - 2].X - pts[pts.Count - 1].X);
        }

        curvedEdges.Add(new PrimitiveEdge
        {
            Kind = EdgeKind.PolylineChain,
            Layer = layer,
            X1 = pStart.X,
            Y1 = pStart.Y,
            X2 = pEnd.X,
            Y2 = pEnd.Y,
            Length = totalLen,
            StartOutAngle = NormalizeAngle(startAngle),
            EndOutAngle = NormalizeAngle(endAngle),
            Points = pts
        });
    }

    private static (double X, double Y) ComputeArcMidpoint(PrimitiveEdge arc)
    {
        var mx = 0.5 * (arc.X1 + arc.X2);
        var my = 0.5 * (arc.Y1 + arc.Y2);
        var dx = arc.X2 - arc.X1;
        var dy = arc.Y2 - arc.Y1;
        var chord = Math.Sqrt(dx * dx + dy * dy);
        if (chord < 1e-9) return (mx, my);

        var sagitta = 0.5 * chord * Math.Tan(arc.SignedSweep * 0.25);
        // CCW 圆弧中点偏向弦的右侧 (dy/chord, -dx/chord)
        return (mx + sagitta * (dy / chord), my - sagitta * (dx / chord));
    }

    /// <summary>
    /// 切分直线段上的 T 型接点（其他线段/弧端点落在直线内部）及直线间交点。
    /// </summary>
    private static List<PrimitiveEdge> SplitStraightEdges(
        List<PrimitiveEdge> straightEdges,
        List<PrimitiveEdge> curvedEdges)
    {
        var n = straightEdges.Count;
        if (n == 0) return straightEdges;

        var splitParams = new List<double>[n];
        for (var i = 0; i < n; i++) splitParams[i] = new List<double>();

        // 预先缓存包围盒，加速过滤
        var minX = new double[n];
        var maxX = new double[n];
        var minY = new double[n];
        var maxY = new double[n];
        for (var i = 0; i < n; i++)
        {
            var s = straightEdges[i];
            minX[i] = Math.Min(s.X1, s.X2) - VertexTolerance;
            maxX[i] = Math.Max(s.X1, s.X2) + VertexTolerance;
            minY[i] = Math.Min(s.Y1, s.Y2) - VertexTolerance;
            maxY[i] = Math.Max(s.Y1, s.Y2) + VertexTolerance;
        }

        // A. 曲线端点落在直线内部（T 型接点）
        foreach (var c in curvedEdges)
        {
            ProjectPointOntoStraightEdges(c.X1, c.Y1, straightEdges, minX, maxX, minY, maxY, splitParams);
            ProjectPointOntoStraightEdges(c.X2, c.Y2, straightEdges, minX, maxX, minY, maxY, splitParams);
        }

        // B. 直线与直线相交 / T 型接点 / 共线重叠切分（X 轴扫描线加速）
        if (n <= MaxStraightEdgesForFullIntersection)
        {
            var order = Enumerable.Range(0, n).OrderBy(i => minX[i]).ToArray();
            for (var aPos = 0; aPos < n; aPos++)
            {
                var i = order[aPos];
                var si = straightEdges[i];
                var iMaxX = maxX[i];

                for (var bPos = aPos + 1; bPos < n; bPos++)
                {
                    var j = order[bPos];
                    if (minX[j] > iMaxX) break;
                    if (maxY[j] < minY[i] || minY[j] > maxY[i]) continue;

                    var sj = straightEdges[j];
                    FindStraightPairSplits(si, sj, splitParams[i], splitParams[j]);
                }
            }
        }

        // 生成切分后的直线段
        var result = new List<PrimitiveEdge>(n);
        for (var i = 0; i < n; i++)
        {
            var s = straightEdges[i];
            var ts = splitParams[i];
            if (ts.Count == 0)
            {
                result.Add(s);
                continue;
            }

            ts.Sort();
            var prevT = 0d;
            var epsT = Math.Max(1e-7, VertexTolerance / Math.Max(s.Length, 1e-6));

            foreach (var t in ts)
            {
                if (t <= prevT + epsT || t >= 1.0 - epsT) continue;
                var ax = s.X1 + (s.X2 - s.X1) * prevT;
                var ay = s.Y1 + (s.Y2 - s.Y1) * prevT;
                var bx = s.X1 + (s.X2 - s.X1) * t;
                var by = s.Y1 + (s.Y2 - s.Y1) * t;
                AddStraightEdge(result, s.Layer, ax, ay, bx, by);
                prevT = t;
            }

            var lx = s.X1 + (s.X2 - s.X1) * prevT;
            var ly = s.Y1 + (s.Y2 - s.Y1) * prevT;
            AddStraightEdge(result, s.Layer, lx, ly, s.X2, s.Y2);
        }

        return result;
    }

    private static void ProjectPointOntoStraightEdges(
        double px, double py,
        List<PrimitiveEdge> straightEdges,
        double[] minX, double[] maxX, double[] minY, double[] maxY,
        List<double>[] splitParams)
    {
        var tolSq = VertexTolerance * VertexTolerance;
        for (var i = 0; i < straightEdges.Count; i++)
        {
            if (px < minX[i] || px > maxX[i] || py < minY[i] || py > maxY[i]) continue;
            var s = straightEdges[i];
            if (TryProjectPointStrictlyInsideSegment(px, py, s, tolSq, out var t))
            {
                splitParams[i].Add(t);
            }
        }
    }

    private static void FindStraightPairSplits(
        PrimitiveEdge a,
        PrimitiveEdge b,
        List<double> splitsA,
        List<double> splitsB)
    {
        var tolSq = VertexTolerance * VertexTolerance;

        // 1. 端点落对方内部（处理 T 型接点与共线重叠）
        if (TryProjectPointStrictlyInsideSegment(b.X1, b.Y1, a, tolSq, out var tb1)) splitsA.Add(tb1);
        if (TryProjectPointStrictlyInsideSegment(b.X2, b.Y2, a, tolSq, out var tb2)) splitsA.Add(tb2);
        if (TryProjectPointStrictlyInsideSegment(a.X1, a.Y1, b, tolSq, out var ta1)) splitsB.Add(ta1);
        if (TryProjectPointStrictlyInsideSegment(a.X2, a.Y2, b, tolSq, out var ta2)) splitsB.Add(ta2);

        // 2. 严格 X 型交点
        var dax = a.X2 - a.X1;
        var day = a.Y2 - a.Y1;
        var dbx = b.X2 - b.X1;
        var dby = b.Y2 - b.Y1;
        var denom = dax * dby - day * dbx;
        if (Math.Abs(denom) < 1e-10 * a.Length * b.Length)
        {
            return; // 平行或共线（共线端点已在上面处理）
        }

        var qpx = b.X1 - a.X1;
        var qpy = b.Y1 - a.Y1;
        var tA = (qpx * dby - qpy * dbx) / denom;
        var tB = (qpx * day - qpy * dax) / denom;

        var epsA = Math.Max(1e-7, VertexTolerance / Math.Max(a.Length, 1e-6));
        var epsB = Math.Max(1e-7, VertexTolerance / Math.Max(b.Length, 1e-6));

        if (tA >= -epsA && tA <= 1.0 + epsA && tB >= -epsB && tB <= 1.0 + epsB)
        {
            if (tA > epsA && tA < 1.0 - epsA) splitsA.Add(tA);
            if (tB > epsB && tB < 1.0 - epsB) splitsB.Add(tB);
        }
    }

    private static bool TryProjectPointStrictlyInsideSegment(
        double px, double py,
        PrimitiveEdge seg,
        double tolSq,
        out double t)
    {
        t = 0d;
        var dx = seg.X2 - seg.X1;
        var dy = seg.Y2 - seg.Y1;
        var lenSq = dx * dx + dy * dy;
        if (lenSq < 1e-12) return false;

        var proj = ((px - seg.X1) * dx + (py - seg.Y1) * dy) / lenSq;
        var epsT = Math.Max(1e-7, VertexTolerance / Math.Max(seg.Length, 1e-6));
        if (proj <= epsT || proj >= 1.0 - epsT) return false;

        var cx = seg.X1 + dx * proj;
        var cy = seg.Y1 + dy * proj;
        var distSq = (px - cx) * (px - cx) + (py - cy) * (py - cy);
        if (distSq <= tolSq)
        {
            t = proj;
            return true;
        }

        return false;
    }

    private static double NormalizeAngle(double rad)
    {
        const double twoPi = Math.PI * 2.0;
        var a = rad % twoPi;
        if (a < 0d) a += twoPi;
        if (a >= twoPi - 1e-12) a = 0d;
        return a;
    }
}
