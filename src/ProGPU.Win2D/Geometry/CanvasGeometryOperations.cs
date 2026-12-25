using System.Collections.Generic;
using System.Numerics;
using Microsoft.Graphics.Canvas.Text;
using ProGPU.Text;
using ProGPU.Vector;
using Windows.Foundation;

namespace Microsoft.Graphics.Canvas.Geometry;

public enum CanvasGeometryRelation
{
    Disjoint = 0,
    Contained = 1,
    Contains = 2,
    Overlap = 3
}

public enum CanvasGeometrySimplification
{
    CubicsAndLines = 0,
    Lines = 1
}

public struct CanvasTriangleVertices
{
    public Vector2 Vertex1;
    public Vector2 Vertex2;
    public Vector2 Vertex3;
}

/// <summary>
/// Analytic geometry flattening, bounds, area, path length, point sampling,
/// hit-testing, spatial comparison, tessellation, and glyph-outline extraction.
/// </summary>
internal static class CanvasGeometryMath
{
    internal sealed class FlattenedContour
    {
        public List<Vector2> Points { get; } = new();
        public bool IsClosed { get; set; }
        public bool IsFilled { get; set; } = true;
    }

    public static PathGeometry ResolvePath(PathGeometry path)
    {
        if (!path.IsCombined)
        {
            return path;
        }
        if (path.PathA is not null && path.PathB is not null)
        {
            PathGeometry resolvedA = ResolvePath(path.PathA);
            PathGeometry resolvedB = ResolvePath(path.PathB);
            return PathOpGeometrySolver.Combine(resolvedA, resolvedB, path.Op);
        }
        return new PathGeometry { FillRule = path.FillRule };
    }

    public static List<FlattenedContour> Flatten(
        PathGeometry source,
        Matrix3x2 transform,
        float tolerance)
    {
        PathGeometry resolved = ResolvePath(source);
        float tol = MathF.Max(1e-4f, tolerance);
        var contours = new List<FlattenedContour>(resolved.Figures.Count);

        for (int fi = 0; fi < resolved.Figures.Count; fi++)
        {
            PathFigure fig = resolved.Figures[fi];
            var contour = new FlattenedContour
            {
                IsClosed = fig.IsClosed,
                IsFilled = fig.IsFilled
            };
            Vector2 current = Vector2.Transform(fig.StartPoint, transform);
            contour.Points.Add(current);

            for (int si = 0; si < fig.Segments.Count; si++)
            {
                PathSegment seg = fig.Segments[si];
                switch (seg)
                {
                    case LineSegment line:
                    {
                        Vector2 p1 = Vector2.Transform(line.Point, transform);
                        AppendPoint(contour.Points, p1);
                        current = p1;
                        break;
                    }
                    case QuadraticBezierSegment quad:
                    {
                        Vector2 c = Vector2.Transform(quad.ControlPoint, transform);
                        Vector2 p2 = Vector2.Transform(quad.Point, transform);
                        FlattenQuadratic(current, c, p2, tol, contour.Points, 0);
                        current = p2;
                        break;
                    }
                    case CubicBezierSegment cubic:
                    {
                        Vector2 c1 = Vector2.Transform(cubic.ControlPoint1, transform);
                        Vector2 c2 = Vector2.Transform(cubic.ControlPoint2, transform);
                        Vector2 p3 = Vector2.Transform(cubic.Point, transform);
                        FlattenCubic(current, c1, c2, p3, tol, contour.Points, 0);
                        current = p3;
                        break;
                    }
                    case ArcSegment arc:
                    {
                        Vector2 localStart = si == 0 ? fig.StartPoint : GetSegmentEndPoint(fig.Segments[si - 1]);
                        FlattenArc(localStart, arc, transform, tol, contour.Points);
                        current = Vector2.Transform(arc.Point, transform);
                        break;
                    }
                }
            }

            contours.Add(contour);
        }

        return contours;
    }

    public static Rect ComputeBounds(PathGeometry path, Matrix3x2 transform, float tolerance)
    {
        List<FlattenedContour> contours = Flatten(path, transform, tolerance);
        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;
        bool any = false;

        for (int ci = 0; ci < contours.Count; ci++)
        {
            List<Vector2> pts = contours[ci].Points;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector2 p = pts[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                any = true;
            }
        }

        return any ? new Rect(minX, minY, maxX - minX, maxY - minY) : Rect.Empty;
    }

    public static float ComputeArea(PathGeometry path, Matrix3x2 transform, float tolerance)
    {
        List<FlattenedContour> contours = Flatten(path, transform, tolerance);
        double totalSigned = 0d;
        double totalEvenOdd = 0d;
        bool evenOdd = path.FillRule == FillRule.EvenOdd;

        for (int ci = 0; ci < contours.Count; ci++)
        {
            FlattenedContour c = contours[ci];
            if (!c.IsFilled || c.Points.Count < 3)
            {
                continue;
            }
            double signed = SignedPolygonArea(c.Points);
            totalSigned += signed;
            if (evenOdd)
            {
                Vector2 probe = c.Points[0];
                int nesting = 0;
                for (int other = 0; other < contours.Count; other++)
                {
                    if (other == ci || !contours[other].IsFilled || contours[other].Points.Count < 3)
                    {
                        continue;
                    }
                    if (PointInRing(probe, contours[other].Points))
                    {
                        nesting++;
                    }
                }
                totalEvenOdd += (nesting & 1) == 0 ? Math.Abs(signed) : -Math.Abs(signed);
            }
        }

        return (float)Math.Abs(evenOdd ? totalEvenOdd : totalSigned);
    }

    public static float ComputePathLength(PathGeometry path, Matrix3x2 transform, float tolerance)
    {
        List<FlattenedContour> contours = Flatten(path, transform, tolerance);
        double total = 0d;
        for (int ci = 0; ci < contours.Count; ci++)
        {
            FlattenedContour c = contours[ci];
            List<Vector2> pts = c.Points;
            for (int i = 1; i < pts.Count; i++)
            {
                total += Vector2.Distance(pts[i - 1], pts[i]);
            }
            if (c.IsClosed && pts.Count > 1)
            {
                total += Vector2.Distance(pts[^1], pts[0]);
            }
        }
        return (float)total;
    }

    public static Vector2 ComputePointOnPath(
        PathGeometry path,
        float distance,
        Matrix3x2 transform,
        float tolerance,
        out Vector2 tangent)
    {
        List<FlattenedContour> contours = Flatten(path, transform, tolerance);
        Vector2 lastPoint = Vector2.Zero;
        Vector2 lastTangent = Vector2.UnitX;
        double remaining = Math.Max(0f, distance);
        bool hasAny = false;

        for (int ci = 0; ci < contours.Count; ci++)
        {
            FlattenedContour c = contours[ci];
            List<Vector2> pts = c.Points;
            if (pts.Count == 0) continue;
            if (!hasAny)
            {
                lastPoint = pts[0];
                hasAny = true;
            }

            int segCount = c.IsClosed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < segCount; i++)
            {
                Vector2 a = pts[i];
                Vector2 b = pts[(i + 1) % pts.Count];
                Vector2 d = b - a;
                float segLen = d.Length();
                if (segLen <= 1e-7f) continue;

                Vector2 unit = d / segLen;
                lastPoint = b;
                lastTangent = unit;

                if (remaining <= segLen)
                {
                    float t = (float)(remaining / segLen);
                    tangent = unit;
                    return Vector2.Lerp(a, b, t);
                }
                remaining -= segLen;
            }
        }

        tangent = lastTangent;
        return lastPoint;
    }

    public static bool FillContainsPoint(
        PathGeometry path,
        Vector2 point,
        Matrix3x2 transform,
        float tolerance)
    {
        List<FlattenedContour> contours = Flatten(path, transform, tolerance);
        return ContoursContainPoint(contours, point, path.FillRule);
    }

    public static bool StrokeContainsPoint(
        PathGeometry path,
        Vector2 point,
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle,
        Matrix3x2 transform,
        float tolerance)
    {
        if (strokeWidth <= 0f)
        {
            return false;
        }

        PathGeometry resolved = ResolvePath(path);
        PathGeometry transformed = transform == Matrix3x2.Identity
            ? resolved
            : resolved.CreateTransformed(ToMatrix4x4(transform));
        Pen pen = CreatePen(strokeWidth, strokeStyle);
        if (StrokePathGeometry.TryContains(transformed, pen, point, out bool hit))
        {
            return hit;
        }

        // Fallback distance-to-polyline check
        float half = strokeWidth * 0.5f;
        float halfSq = half * half;
        List<FlattenedContour> contours = Flatten(transformed, Matrix3x2.Identity, tolerance);
        for (int ci = 0; ci < contours.Count; ci++)
        {
            FlattenedContour c = contours[ci];
            List<Vector2> pts = c.Points;
            int segCount = c.IsClosed ? pts.Count : pts.Count - 1;
            for (int i = 0; i < segCount; i++)
            {
                if (DistancePointToSegmentSquared(point, pts[i], pts[(i + 1) % pts.Count]) <= halfSq)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static CanvasGeometryRelation CompareWith(
        PathGeometry self,
        PathGeometry other,
        Matrix3x2 otherTransform,
        float tolerance)
    {
        List<FlattenedContour> a = Flatten(self, Matrix3x2.Identity, tolerance);
        List<FlattenedContour> b = Flatten(other, otherTransform, tolerance);

        Rect boundsA = BoundsOfContours(a);
        Rect boundsB = BoundsOfContours(b);
        if (boundsA.IsEmpty || boundsB.IsEmpty || boundsA.Intersect(boundsB).IsEmpty)
        {
            return CanvasGeometryRelation.Disjoint;
        }

        bool edgesCross = ContoursIntersect(a, b);
        if (edgesCross)
        {
            return CanvasGeometryRelation.Overlap;
        }

        bool anyAInB = false;
        bool anyAOutB = false;
        EvaluateSamples(a, b, other.FillRule, ref anyAInB, ref anyAOutB);

        bool anyBInA = false;
        bool anyBOutA = false;
        EvaluateSamples(b, a, self.FillRule, ref anyBInA, ref anyBOutA);

        if (anyAInB && !anyAOutB)
        {
            return CanvasGeometryRelation.Contained;
        }
        if (anyBInA && !anyBOutA)
        {
            return CanvasGeometryRelation.Contains;
        }
        if (anyAInB || anyBInA)
        {
            return CanvasGeometryRelation.Overlap;
        }
        return CanvasGeometryRelation.Disjoint;
    }

    public static PathGeometry Simplify(
        PathGeometry path,
        CanvasGeometrySimplification simplification,
        Matrix3x2 transform,
        float tolerance)
    {
        PathGeometry resolved = ResolvePath(path);
        if (simplification == CanvasGeometrySimplification.CubicsAndLines)
        {
            return ConvertToCubicsAndLines(resolved, transform);
        }

        List<FlattenedContour> contours = Flatten(resolved, transform, tolerance);
        var simplified = new PathGeometry { FillRule = resolved.FillRule };
        for (int ci = 0; ci < contours.Count; ci++)
        {
            FlattenedContour c = contours[ci];
            if (c.Points.Count == 0) continue;
            var fig = new PathFigure(c.Points[0], c.IsClosed) { IsFilled = c.IsFilled };
            for (int i = 1; i < c.Points.Count; i++)
            {
                fig.Segments.Add(new LineSegment(c.Points[i]));
            }
            simplified.Figures.Add(fig);
        }
        return simplified;
    }

    public static PathGeometry Outline(PathGeometry path, Matrix3x2 transform, float tolerance)
    {
        PathGeometry resolved = ResolvePath(path);
        PathGeometry transformed = transform == Matrix3x2.Identity
            ? resolved
            : resolved.CreateTransformed(ToMatrix4x4(transform));
        // Union with empty resolves self-intersections and normalizes winding to an outline.
        return PathOpGeometrySolver.Combine(transformed, new PathGeometry(), 2);
    }

    public static PathGeometry Stroke(
        PathGeometry path,
        float strokeWidth,
        CanvasStrokeStyle? strokeStyle,
        Matrix3x2 transform,
        float tolerance)
    {
        if (strokeWidth <= 0f)
        {
            return new PathGeometry();
        }
        PathGeometry resolved = ResolvePath(path);
        PathGeometry transformed = transform == Matrix3x2.Identity
            ? resolved
            : resolved.CreateTransformed(ToMatrix4x4(transform));
        Pen pen = CreatePen(strokeWidth, strokeStyle);
        if (StrokePathGeometry.TryCreateWidenedPath(transformed, pen, out PathGeometry widened))
        {
            return widened;
        }
        return Simplify(transformed, CanvasGeometrySimplification.Lines, Matrix3x2.Identity, tolerance);
    }

    public static CanvasTriangleVertices[] Tessellate(
        PathGeometry path,
        Matrix3x2 transform,
        float tolerance)
    {
        List<FlattenedContour> contours = Flatten(path, transform, tolerance);
        var triangles = new List<CanvasTriangleVertices>();

        for (int ci = 0; ci < contours.Count; ci++)
        {
            FlattenedContour c = contours[ci];
            if (!c.IsFilled || c.Points.Count < 3)
            {
                continue;
            }
            TriangulateRing(c.Points, triangles);
        }

        return triangles.ToArray();
    }

    public static void SendPathTo(PathGeometry path, ICanvasPathReceiver receiver)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        PathGeometry resolved = ResolvePath(path);
        receiver.SetFilledRegionDetermination(
            resolved.FillRule == FillRule.Nonzero
                ? CanvasFilledRegionDetermination.Winding
                : CanvasFilledRegionDetermination.Alternate);

        for (int fi = 0; fi < resolved.Figures.Count; fi++)
        {
            PathFigure fig = resolved.Figures[fi];
            receiver.BeginFigure(
                fig.StartPoint,
                fig.IsFilled ? CanvasFigureFill.Default : CanvasFigureFill.DoesNotAffectFills);

            for (int si = 0; si < fig.Segments.Count; si++)
            {
                PathSegment seg = fig.Segments[si];
                CanvasFigureSegmentOptions opts = CanvasFigureSegmentOptions.None;
                if (!seg.IsStroked) opts |= CanvasFigureSegmentOptions.ForceUnstroked;
                if (seg.IsSmoothJoin) opts |= CanvasFigureSegmentOptions.ForceRoundLineJoin;
                receiver.SetSegmentOptions(opts);

                switch (seg)
                {
                    case LineSegment line:
                        receiver.AddLine(line.Point);
                        break;
                    case QuadraticBezierSegment quad:
                        receiver.AddQuadraticBezier(quad.ControlPoint, quad.Point);
                        break;
                    case CubicBezierSegment cubic:
                        receiver.AddCubicBezier(cubic.ControlPoint1, cubic.ControlPoint2, cubic.Point);
                        break;
                    case ArcSegment arc:
                        receiver.AddArc(
                            arc.Point,
                            arc.Size.X,
                            arc.Size.Y,
                            arc.RotationAngle * MathF.PI / 180f,
                            arc.SweepDirection == SweepDirection.Clockwise
                                ? CanvasSweepDirection.Clockwise
                                : CanvasSweepDirection.CounterClockwise,
                            arc.IsLargeArc ? CanvasArcSize.Large : CanvasArcSize.Small);
                        break;
                }
            }

            receiver.EndFigure(fig.IsClosed ? CanvasFigureLoop.Closed : CanvasFigureLoop.Open);
        }
    }

    public static PathGeometry CreateTextPath(CanvasTextLayout textLayout)
    {
        var result = new PathGeometry { FillRule = FillRule.Nonzero };
        IReadOnlyList<CanvasTextLayout.LaidOutLine> lines = textLayout.GetLinesInternal();
        for (int li = 0; li < lines.Count; li++)
        {
            CanvasTextLayout.LaidOutLine line = lines[li];
            for (int ri = 0; ri < line.Runs.Count; ri++)
            {
                CanvasTextLayout.LaidOutRun run = line.Runs[ri];
                if (run.InlineObject is not null) continue;
                AppendGlyphRunOutlines(
                    result,
                    run.Font,
                    run.FontSize,
                    new Vector2(run.X, run.BaselineY),
                    run.Glyphs);
            }
        }
        return result;
    }

    public static PathGeometry CreateGlyphRunPath(
        CanvasFontFace fontFace,
        float fontSize,
        Vector2 origin,
        CanvasGlyph[] glyphs)
    {
        var result = new PathGeometry { FillRule = FillRule.Nonzero };
        AppendGlyphRunOutlines(result, fontFace.Font, fontSize, origin, glyphs);
        return result;
    }

    private static void AppendGlyphRunOutlines(
        PathGeometry target,
        TtfFont font,
        float fontSize,
        Vector2 origin,
        CanvasGlyph[] glyphs)
    {
        float upem = font.UnitsPerEm > 0 ? font.UnitsPerEm : 1000f;
        float scale = fontSize / upem;
        float penX = origin.X;

        for (int i = 0; i < glyphs.Length; i++)
        {
            CanvasGlyph g = glyphs[i];
            ushort gi = (ushort)Math.Clamp(g.Index, 0, ushort.MaxValue);
            PathGeometry? outline = font.GetFlippedGlyphOutline(gi);
            if (outline is not null && outline.Figures.Count > 0)
            {
                Matrix4x4 xform =
                    Matrix4x4.CreateScale(scale, scale, 1f) *
                    Matrix4x4.CreateTranslation(
                        penX + g.AdvanceOffset,
                        origin.Y - g.AscenderOffset,
                        0f);
                PathGeometry transformed = outline.CreateTransformed(xform);
                for (int fi = 0; fi < transformed.Figures.Count; fi++)
                {
                    target.Figures.Add(transformed.Figures[fi]);
                }
            }
            penX += g.Advance > 0f ? g.Advance : font.GetAdvanceWidth(gi, fontSize);
        }
    }

    private static Pen CreatePen(float strokeWidth, CanvasStrokeStyle? strokeStyle)
    {
        var dummyBrush = new SolidColorBrush(Vector4.One);
        return strokeStyle is not null
            ? strokeStyle.GetOrCreatePen(dummyBrush, strokeWidth)
            : new Pen(dummyBrush, strokeWidth) { ClipMiterAtLimit = true };
    }

    private static PathGeometry ConvertToCubicsAndLines(PathGeometry source, Matrix3x2 transform)
    {
        var result = new PathGeometry { FillRule = source.FillRule };
        for (int fi = 0; fi < source.Figures.Count; fi++)
        {
            PathFigure srcFig = source.Figures[fi];
            Vector2 current = Vector2.Transform(srcFig.StartPoint, transform);
            var dstFig = new PathFigure(current, srcFig.IsClosed) { IsFilled = srcFig.IsFilled };

            for (int si = 0; si < srcFig.Segments.Count; si++)
            {
                PathSegment seg = srcFig.Segments[si];
                switch (seg)
                {
                    case LineSegment line:
                    {
                        Vector2 p = Vector2.Transform(line.Point, transform);
                        dstFig.Segments.Add(new LineSegment(p, line.IsSmoothJoin, line.IsStroked));
                        current = p;
                        break;
                    }
                    case CubicBezierSegment cubic:
                    {
                        Vector2 c1 = Vector2.Transform(cubic.ControlPoint1, transform);
                        Vector2 c2 = Vector2.Transform(cubic.ControlPoint2, transform);
                        Vector2 p = Vector2.Transform(cubic.Point, transform);
                        dstFig.Segments.Add(new CubicBezierSegment(c1, c2, p, cubic.IsSmoothJoin, cubic.IsStroked));
                        current = p;
                        break;
                    }
                    case QuadraticBezierSegment quad:
                    {
                        Vector2 q = Vector2.Transform(quad.ControlPoint, transform);
                        Vector2 p = Vector2.Transform(quad.Point, transform);
                        Vector2 c1 = current + (2f / 3f) * (q - current);
                        Vector2 c2 = p + (2f / 3f) * (q - p);
                        dstFig.Segments.Add(new CubicBezierSegment(c1, c2, p, quad.IsSmoothJoin, quad.IsStroked));
                        current = p;
                        break;
                    }
                    case ArcSegment arc:
                    {
                        Vector2 localStart = si == 0 ? srcFig.StartPoint : GetSegmentEndPoint(srcFig.Segments[si - 1]);
                        var pts = new List<Vector2> { current };
                        FlattenArc(localStart, arc, transform, 0.25f, pts);
                        for (int k = 1; k < pts.Count; k++)
                        {
                            dstFig.Segments.Add(new LineSegment(pts[k], arc.IsSmoothJoin, arc.IsStroked));
                        }
                        current = Vector2.Transform(arc.Point, transform);
                        break;
                    }
                }
            }
            result.Figures.Add(dstFig);
        }
        return result;
    }

    private static Vector2 GetSegmentEndPoint(PathSegment segment) => segment switch
    {
        LineSegment l => l.Point,
        QuadraticBezierSegment q => q.Point,
        CubicBezierSegment c => c.Point,
        ArcSegment a => a.Point,
        _ => Vector2.Zero
    };

    private static void AppendPoint(List<Vector2> pts, Vector2 p)
    {
        if (pts.Count == 0 || Vector2.DistanceSquared(pts[^1], p) > 1e-10f)
        {
            pts.Add(p);
        }
    }

    private static void FlattenQuadratic(
        Vector2 p0, Vector2 p1, Vector2 p2,
        float tol, List<Vector2> pts, int depth)
    {
        Vector2 mid = (p0 + p2) * 0.5f;
        if (depth >= 10 || Vector2.Distance(p1, mid) <= tol)
        {
            AppendPoint(pts, p2);
            return;
        }
        Vector2 q0 = (p0 + p1) * 0.5f;
        Vector2 q1 = (p1 + p2) * 0.5f;
        Vector2 r = (q0 + q1) * 0.5f;
        FlattenQuadratic(p0, q0, r, tol, pts, depth + 1);
        FlattenQuadratic(r, q1, p2, tol, pts, depth + 1);
    }

    private static void FlattenCubic(
        Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3,
        float tol, List<Vector2> pts, int depth)
    {
        float d1 = MathF.Sqrt(DistancePointToSegmentSquared(p1, p0, p3));
        float d2 = MathF.Sqrt(DistancePointToSegmentSquared(p2, p0, p3));
        if (depth >= 10 || MathF.Max(d1, d2) <= tol)
        {
            AppendPoint(pts, p3);
            return;
        }
        Vector2 p01 = (p0 + p1) * 0.5f;
        Vector2 p12 = (p1 + p2) * 0.5f;
        Vector2 p23 = (p2 + p3) * 0.5f;
        Vector2 p012 = (p01 + p12) * 0.5f;
        Vector2 p123 = (p12 + p23) * 0.5f;
        Vector2 p0123 = (p012 + p123) * 0.5f;
        FlattenCubic(p0, p01, p012, p0123, tol, pts, depth + 1);
        FlattenCubic(p0123, p123, p23, p3, tol, pts, depth + 1);
    }

    private static void FlattenArc(
        Vector2 start,
        ArcSegment arc,
        Matrix3x2 transform,
        float tol,
        List<Vector2> pts)
    {
        Vector2 end = arc.Point;
        double rx = Math.Abs(arc.Size.X);
        double ry = Math.Abs(arc.Size.Y);
        if (rx <= 1e-6 || ry <= 1e-6 || Vector2.DistanceSquared(start, end) <= 1e-10f)
        {
            AppendPoint(pts, Vector2.Transform(end, transform));
            return;
        }

        double phi = arc.RotationAngle * Math.PI / 180.0;
        double cosPhi = Math.Cos(phi);
        double sinPhi = Math.Sin(phi);
        double dx2 = (start.X - end.X) * 0.5;
        double dy2 = (start.Y - end.Y) * 0.5;
        double x1p = cosPhi * dx2 + sinPhi * dy2;
        double y1p = -sinPhi * dx2 + cosPhi * dy2;

        double lambda = (x1p * x1p) / (rx * rx) + (y1p * y1p) / (ry * ry);
        if (lambda > 1.0)
        {
            double s = Math.Sqrt(lambda);
            rx *= s;
            ry *= s;
        }

        double num = Math.Max(0.0, rx * rx * ry * ry - rx * rx * y1p * y1p - ry * ry * x1p * x1p);
        double den = rx * rx * y1p * y1p + ry * ry * x1p * x1p;
        double coef = den > 1e-12 ? Math.Sqrt(num / den) : 0.0;
        bool sweepCw = arc.SweepDirection == SweepDirection.Clockwise;
        if (arc.IsLargeArc == sweepCw) coef = -coef;

        double cxp = coef * (rx * y1p / ry);
        double cyp = coef * -(ry * x1p / rx);
        double cx = cosPhi * cxp - sinPhi * cyp + (start.X + end.X) * 0.5;
        double cy = sinPhi * cxp + cosPhi * cyp + (start.Y + end.Y) * 0.5;

        double ux = (x1p - cxp) / rx;
        double uy = (y1p - cyp) / ry;
        double vx = (-x1p - cxp) / rx;
        double vy = (-y1p - cyp) / ry;

        double theta1 = Math.Atan2(uy, ux);
        double dTheta = Math.Atan2(ux * vy - uy * vx, ux * vx + uy * vy);
        if (!sweepCw && dTheta > 0) dTheta -= 2.0 * Math.PI;
        else if (sweepCw && dTheta < 0) dTheta += 2.0 * Math.PI;

        double maxR = Math.Max(rx, ry);
        double stepAngle = Math.Acos(Math.Clamp(1.0 - tol / Math.Max(maxR, tol), -1.0, 1.0)) * 2.0;
        int steps = Math.Clamp((int)Math.Ceiling(Math.Abs(dTheta) / Math.Max(stepAngle, 0.05)), 4, 128);

        for (int i = 1; i <= steps; i++)
        {
            double ang = theta1 + dTheta * i / steps;
            double ex = rx * Math.Cos(ang);
            double ey = ry * Math.Sin(ang);
            float px = (float)(cosPhi * ex - sinPhi * ey + cx);
            float py = (float)(sinPhi * ex + cosPhi * ey + cy);
            AppendPoint(pts, Vector2.Transform(new Vector2(px, py), transform));
        }
    }

    private static double SignedPolygonArea(List<Vector2> pts)
    {
        double area2 = 0d;
        for (int i = 0; i < pts.Count; i++)
        {
            Vector2 a = pts[i];
            Vector2 b = pts[(i + 1) % pts.Count];
            area2 += (double)a.X * b.Y - (double)b.X * a.Y;
        }
        return area2 * 0.5d;
    }

    private static bool ContoursContainPoint(
        List<FlattenedContour> contours,
        Vector2 point,
        FillRule fillRule)
    {
        int winding = 0;
        for (int ci = 0; ci < contours.Count; ci++)
        {
            FlattenedContour c = contours[ci];
            if (!c.IsFilled || c.Points.Count < 3) continue;
            winding += WindingNumber(point, c.Points);
        }
        return fillRule == FillRule.EvenOdd ? (winding & 1) != 0 : winding != 0;
    }

    private static bool PointInRing(Vector2 point, List<Vector2> ring) =>
        (WindingNumber(point, ring) & 1) != 0;

    private static int WindingNumber(Vector2 p, List<Vector2> pts)
    {
        int wn = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            Vector2 a = pts[i];
            Vector2 b = pts[(i + 1) % pts.Count];
            if (a.Y <= p.Y)
            {
                if (b.Y > p.Y && Cross(b - a, p - a) > 0f) wn++;
            }
            else
            {
                if (b.Y <= p.Y && Cross(b - a, p - a) < 0f) wn--;
            }
        }
        return wn;
    }

    private static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static float DistancePointToSegmentSquared(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq <= 1e-12f)
        {
            return Vector2.DistanceSquared(p, a);
        }
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f);
        Vector2 proj = a + ab * t;
        return Vector2.DistanceSquared(p, proj);
    }

    private static Rect BoundsOfContours(List<FlattenedContour> contours)
    {
        float minX = float.PositiveInfinity, minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity, maxY = float.NegativeInfinity;
        bool any = false;
        for (int ci = 0; ci < contours.Count; ci++)
        {
            List<Vector2> pts = contours[ci].Points;
            for (int i = 0; i < pts.Count; i++)
            {
                Vector2 p = pts[i];
                if (p.X < minX) minX = p.X;
                if (p.Y < minY) minY = p.Y;
                if (p.X > maxX) maxX = p.X;
                if (p.Y > maxY) maxY = p.Y;
                any = true;
            }
        }
        return any ? new Rect(minX, minY, maxX - minX, maxY - minY) : Rect.Empty;
    }

    private static bool ContoursIntersect(List<FlattenedContour> a, List<FlattenedContour> b)
    {
        for (int ai = 0; ai < a.Count; ai++)
        {
            List<Vector2> pa = a[ai].Points;
            int na = pa.Count;
            if (na < 2) continue;
            int sa = a[ai].IsClosed ? na : na - 1;
            for (int i = 0; i < sa; i++)
            {
                Vector2 a0 = pa[i];
                Vector2 a1 = pa[(i + 1) % na];
                for (int bi = 0; bi < b.Count; bi++)
                {
                    List<Vector2> pb = b[bi].Points;
                    int nb = pb.Count;
                    if (nb < 2) continue;
                    int sb = b[bi].IsClosed ? nb : nb - 1;
                    for (int j = 0; j < sb; j++)
                    {
                        if (SegmentsProperlyIntersect(a0, a1, pb[j], pb[(j + 1) % nb]))
                        {
                            return true;
                        }
                    }
                }
            }
        }
        return false;
    }

    private static bool SegmentsProperlyIntersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
    {
        float d1 = Cross(b - a, c - a);
        float d2 = Cross(b - a, d - a);
        float d3 = Cross(d - c, a - c);
        float d4 = Cross(d - c, b - c);
        return ((d1 > 1e-6f && d2 < -1e-6f) || (d1 < -1e-6f && d2 > 1e-6f)) &&
               ((d3 > 1e-6f && d4 < -1e-6f) || (d3 < -1e-6f && d4 > 1e-6f));
    }

    private static void EvaluateSamples(
        List<FlattenedContour> subject,
        List<FlattenedContour> target,
        FillRule targetRule,
        ref bool anyIn,
        ref bool anyOut)
    {
        for (int ci = 0; ci < subject.Count; ci++)
        {
            List<Vector2> pts = subject[ci].Points;
            if (pts.Count == 0) continue;
            Vector2 centroid = Vector2.Zero;
            for (int i = 0; i < pts.Count; i++)
            {
                centroid += pts[i];
                bool inside = ContoursContainPoint(target, pts[i], targetRule);
                anyIn |= inside;
                anyOut |= !inside;
            }
            centroid /= pts.Count;
            bool cIn = ContoursContainPoint(target, centroid, targetRule);
            anyIn |= cIn;
            anyOut |= !cIn;
        }
    }

    private static void TriangulateRing(List<Vector2> source, List<CanvasTriangleVertices> output)
    {
        var poly = new List<Vector2>(source.Count);
        for (int i = 0; i < source.Count; i++)
        {
            if (poly.Count == 0 || Vector2.DistanceSquared(poly[^1], source[i]) > 1e-10f)
            {
                poly.Add(source[i]);
            }
        }
        if (poly.Count > 1 && Vector2.DistanceSquared(poly[0], poly[^1]) <= 1e-10f)
        {
            poly.RemoveAt(poly.Count - 1);
        }
        if (poly.Count < 3) return;

        // Normalize winding to positive (CCW in standard coordinates) for ear clipping.
        if (SignedPolygonArea(poly) < 0d)
        {
            poly.Reverse();
        }

        int guard = poly.Count * poly.Count + 16;
        while (poly.Count > 3 && guard-- > 0)
        {
            bool clipped = false;
            int n = poly.Count;
            for (int i = 0; i < n; i++)
            {
                Vector2 prev = poly[(i + n - 1) % n];
                Vector2 curr = poly[i];
                Vector2 next = poly[(i + 1) % n];
                if (Cross(curr - prev, next - prev) <= 1e-7f) continue;

                bool containsOther = false;
                for (int j = 0; j < n; j++)
                {
                    if (j == i || j == (i + n - 1) % n || j == (i + 1) % n) continue;
                    if (PointInTriangle(poly[j], prev, curr, next))
                    {
                        containsOther = true;
                        break;
                    }
                }
                if (containsOther) continue;

                output.Add(new CanvasTriangleVertices
                {
                    Vertex1 = prev,
                    Vertex2 = curr,
                    Vertex3 = next
                });
                poly.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped)
            {
                // Degenerate polygon fallback: fan from vertex 0
                for (int i = 1; i + 1 < poly.Count; i++)
                {
                    output.Add(new CanvasTriangleVertices
                    {
                        Vertex1 = poly[0],
                        Vertex2 = poly[i],
                        Vertex3 = poly[i + 1]
                    });
                }
                return;
            }
        }

        if (poly.Count == 3)
        {
            output.Add(new CanvasTriangleVertices
            {
                Vertex1 = poly[0],
                Vertex2 = poly[1],
                Vertex3 = poly[2]
            });
        }
    }

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float c1 = Cross(b - a, p - a);
        float c2 = Cross(c - b, p - b);
        float c3 = Cross(a - c, p - c);
        return c1 >= -1e-6f && c2 >= -1e-6f && c3 >= -1e-6f;
    }

    private static Matrix4x4 ToMatrix4x4(in Matrix3x2 value) => new(
        value.M11, value.M12, 0f, 0f,
        value.M21, value.M22, 0f, 0f,
        0f, 0f, 1f, 0f,
        value.M31, value.M32, 0f, 1f);
}
