using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ProGPU.Vector;

namespace ProGPU.Compute;

public static class SparseStripConstants
{
    public const uint SegmentLine = 0u;
    public const uint SegmentQuad = 1u;
    public const uint SegmentCubic = 2u;

    public const uint FillNonZero = 0u;
    public const uint FillEvenOdd = 1u;

    public const uint PaintSolid = 0u;
    public const uint PaintLinearGradient = 1u;
    public const uint PaintRadialGradient = 2u;

    public const uint MaxSubdiv = 32u;
    public const float FlattenTolerance = 0.25f;
    public const uint FlagSolidSpan = 0x10000u;

    public const uint OverflowFlatLines = 1u;
    public const uint OverflowTileSegs = 2u;
    public const uint OverflowActiveTiles = 4u;
    public const uint OverflowActiveRows = 8u;
    public const uint OverflowStrips = 16u;
    public const uint OverflowAlphaCols = 32u;

    public const uint IndirectBin = 0u;
    public const uint IndirectPad = 1u;
    public const uint IndirectSortLocal = 2u;
    public const uint IndirectScanTilesLocal = 3u;
    public const uint IndirectScanTilesBlocks = 4u;
    public const uint IndirectScatterTiles = 5u;
    public const uint IndirectRasterizeTiles = 6u;
    public const uint IndirectCountRows = 7u;
    public const uint IndirectScanRowsLocal = 8u;
    public const uint IndirectScanRowsBlocks = 9u;
    public const uint IndirectEmitStrips = 10u;
    public const uint IndirectSortStepsBase = 12u;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseStripUniforms
{
    public uint ViewportWidth;
    public uint ViewportHeight;
    public uint TileCols;
    public uint TileRows;
    public uint PathCount;
    public uint RawSegmentCount;
    public uint MaxFlatLines;
    public uint MaxTileSegments;
    public uint MaxActiveTiles;
    public uint MaxActiveRows;
    public uint MaxStrips;
    public uint MaxAlphaCols;
    public float DpiScale;
    public float ClearR;
    public float ClearG;
    public float ClearB;
    public float ClearA;
    public uint SortStepCount;
    public uint Pad0;
    public uint Pad1;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseCompositeUniforms
{
    public uint ViewportWidth;
    public uint ViewportHeight;
    public uint MaxAlphaCols;
    public uint Pad0;
    public float DpiScale;
    public float Pad1;
    public float Pad2;
    public float Pad3;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparsePathDescriptor
{
    public Matrix4x4 Transform;
    public Vector4 Color;
    public Vector4 ClipRect;
    public Vector4 PaintParams0;
    public Vector4 PaintParams1;
    public uint FillRule;
    public uint PaintType;
    public uint StopOffset;
    public uint StopCount;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseCurveSegment
{
    public Vector2 P0;
    public Vector2 P1;
    public Vector2 P2;
    public Vector2 P3;
    public uint SegmentType;
    public uint PathIndex;
    public uint Flags;
    public uint Pad0;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseFlatLine
{
    public Vector2 P0;
    public Vector2 P1;
    public uint PathIndex;
    public uint DirFlag;
    public uint Pad0;
    public uint Pad1;
}

[StructLayout(LayoutKind.Sequential, Pack = 8)]
public struct SparseTileSegment
{
    public Vector2 P0;
    public Vector2 P1;
    public uint DirFlag;
    public uint Pad0;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseTileSortEntry
{
    public uint PathIndex;
    public uint TileXy;
    public uint SegIndex;
    public uint Pad0;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseActiveTile
{
    public uint PathIndex;
    public uint TileXy;
    public uint SegStart;
    public uint SegEnd;
    public Vector4 RowDelta;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseActiveRow
{
    public uint PathIndex;
    public uint TileY;
    public uint TileStart;
    public uint TileEnd;
    public uint StripCount;
    public uint AlphaCount;
    public uint StripOffset;
    public uint AlphaOffset;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseStripRecord
{
    public uint PathIndex;
    public uint TileXAndY;
    public uint TileCountFlags;
    public uint AlphaOrOffset;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseGradientStop
{
    public Vector4 Color;
    public float Offset;
    public float Pad0;
    public float Pad1;
    public float Pad2;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseCounters
{
    public uint FlatLineCount;
    public uint TileSegCount;
    public uint ActiveTileSegCount;
    public uint PaddedSortCount;
    public uint ActiveTileCount;
    public uint ActiveRowCount;
    public uint StripCount;
    public uint AlphaColCount;
    public uint OverflowFlags;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseDispatchIndirectSlot
{
    public uint X;
    public uint Y;
    public uint Z;
    public uint Pad;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseDrawIndirectArgs
{
    public uint VertexCount;
    public uint InstanceCount;
    public uint FirstVertex;
    public uint FirstInstance;
}

[StructLayout(LayoutKind.Sequential, Size = 256)]
public struct SparseSortStepUniformAligned
{
    public uint StageK;
    public uint StepJ;
    public uint Pad0;
    public uint Pad1;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SparseSortStepSpec
{
    public uint StageK;
    public uint StepJ;
    public uint IsLocalMerge;
    public uint Pad0;
}

/// <summary>
/// Extracts resolution-independent analytic curves from <see cref="PathGeometry"/> into
/// <see cref="SparseCurveSegment"/> records without CPU flattening or tessellation.
/// </summary>
public static class SparseStripPathExtractor
{
    public static int ExtractFillCurves(PathGeometry path, uint pathIndex, List<SparseCurveSegment> output)
    {
        ArgumentNullException.ThrowIfNull(path);
        int startCount = output.Count;
        foreach (PathFigure figure in path.Figures)
        {
            if (!figure.IsFilled || figure.Segments.Count == 0)
            {
                continue;
            }

            Vector2 current = figure.StartPoint;
            foreach (PathSegment segment in figure.Segments)
            {
                if (segment is LineSegment line)
                {
                    if (current != line.Point)
                    {
                        output.Add(new SparseCurveSegment
                        {
                            P0 = current,
                            P1 = line.Point,
                            SegmentType = SparseStripConstants.SegmentLine,
                            PathIndex = pathIndex
                        });
                    }
                    current = line.Point;
                }
                else if (segment is QuadraticBezierSegment quad)
                {
                    output.Add(new SparseCurveSegment
                    {
                        P0 = current,
                        P1 = quad.ControlPoint,
                        P2 = quad.Point,
                        SegmentType = SparseStripConstants.SegmentQuad,
                        PathIndex = pathIndex
                    });
                    current = quad.Point;
                }
                else if (segment is CubicBezierSegment cubic)
                {
                    output.Add(new SparseCurveSegment
                    {
                        P0 = current,
                        P1 = cubic.ControlPoint1,
                        P2 = cubic.ControlPoint2,
                        P3 = cubic.Point,
                        SegmentType = SparseStripConstants.SegmentCubic,
                        PathIndex = pathIndex
                    });
                    current = cubic.Point;
                }
                else if (segment is ArcSegment arc)
                {
                    AppendArcAsCubics(current, arc, pathIndex, output);
                    current = arc.Point;
                }
                else if (segment is RationalQuadraticBezierSegment rquad)
                {
                    AppendRationalQuad(current, rquad, pathIndex, output);
                    current = rquad.Point;
                }
                else if (segment is RationalCubicBezierSegment rcubic)
                {
                    AppendRationalCubic(current, rcubic, pathIndex, output);
                    current = rcubic.Point;
                }
            }

            if (current != figure.StartPoint)
            {
                output.Add(new SparseCurveSegment
                {
                    P0 = current,
                    P1 = figure.StartPoint,
                    SegmentType = SparseStripConstants.SegmentLine,
                    PathIndex = pathIndex
                });
            }
        }

        return output.Count - startCount;
    }

    private static void AppendArcAsCubics(Vector2 start, ArcSegment arc, uint pathIndex, List<SparseCurveSegment> output)
    {
        if (!ArcSegmentGeometry.TryGetArcCenter(
            start,
            arc.Point,
            arc.Size,
            arc.RotationAngle,
            arc.IsLargeArc,
            arc.SweepDirection,
            out Vector2 center,
            out float theta1,
            out float deltaTheta,
            out float rx,
            out float ry))
        {
            if (start != arc.Point)
            {
                output.Add(new SparseCurveSegment
                {
                    P0 = start,
                    P1 = arc.Point,
                    SegmentType = SparseStripConstants.SegmentLine,
                    PathIndex = pathIndex
                });
            }
            return;
        }

        int segments = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(deltaTheta) / (MathF.PI * 0.5f)));
        float step = deltaTheta / segments;
        float phi = arc.RotationAngle * (MathF.PI / 180f);
        float cosPhi = MathF.Cos(phi);
        float sinPhi = MathF.Sin(phi);
        float alpha = (4f / 3f) * MathF.Tan(step * 0.25f);

        Vector2 EvalPt(float a)
        {
            float ca = MathF.Cos(a) * rx;
            float sa = MathF.Sin(a) * ry;
            return new Vector2(center.X + cosPhi * ca - sinPhi * sa, center.Y + sinPhi * ca + cosPhi * sa);
        }

        Vector2 EvalDr(float a)
        {
            float da = -MathF.Sin(a) * rx;
            float db = MathF.Cos(a) * ry;
            return new Vector2(cosPhi * da - sinPhi * db, sinPhi * da + cosPhi * db);
        }

        Vector2 p0 = start;
        for (int i = 0; i < segments; i++)
        {
            float a0 = theta1 + i * step;
            float a1 = i == segments - 1 ? theta1 + deltaTheta : theta1 + (i + 1) * step;
            Vector2 p3 = i == segments - 1 ? arc.Point : EvalPt(a1);
            output.Add(new SparseCurveSegment
            {
                P0 = p0,
                P1 = p0 + alpha * EvalDr(a0),
                P2 = p3 - alpha * EvalDr(a1),
                P3 = p3,
                SegmentType = SparseStripConstants.SegmentCubic,
                PathIndex = pathIndex
            });
            p0 = p3;
        }
    }

    private static void AppendRationalQuad(Vector2 start, RationalQuadraticBezierSegment rquad, uint pathIndex, List<SparseCurveSegment> output)
    {
        const int spans = 8;
        float w = rquad.Weight > 0f && float.IsFinite(rquad.Weight) ? rquad.Weight : 1f;
        Vector2 Eval(float t)
        {
            float omt = 1f - t;
            float b0 = omt * omt;
            float b1 = 2f * omt * t * w;
            float b2 = t * t;
            return (b0 * start + b1 * rquad.ControlPoint + b2 * rquad.Point) / (b0 + b1 + b2);
        }

        Vector2 prev = start;
        for (int i = 0; i < spans; i++)
        {
            float t0 = (float)i / spans;
            float t1 = (float)(i + 1) / spans;
            Vector2 end = i == spans - 1 ? rquad.Point : Eval(t1);
            Vector2 mid = Eval(0.5f * (t0 + t1));
            output.Add(new SparseCurveSegment
            {
                P0 = prev,
                P1 = 2f * mid - 0.5f * (prev + end),
                P2 = end,
                SegmentType = SparseStripConstants.SegmentQuad,
                PathIndex = pathIndex
            });
            prev = end;
        }
    }

    private static void AppendRationalCubic(Vector2 start, RationalCubicBezierSegment rcubic, uint pathIndex, List<SparseCurveSegment> output)
    {
        const int spans = 8;
        float w1 = rcubic.Weight1 > 0f && float.IsFinite(rcubic.Weight1) ? rcubic.Weight1 : 1f;
        float w2 = rcubic.Weight2 > 0f && float.IsFinite(rcubic.Weight2) ? rcubic.Weight2 : 1f;
        Vector2 Eval(float t)
        {
            float omt = 1f - t;
            float b0 = omt * omt * omt;
            float b1 = 3f * omt * omt * t * w1;
            float b2 = 3f * omt * t * t * w2;
            float b3 = t * t * t;
            return (b0 * start + b1 * rcubic.ControlPoint1 + b2 * rcubic.ControlPoint2 + b3 * rcubic.Point) / (b0 + b1 + b2 + b3);
        }

        Vector2 prev = start;
        for (int i = 0; i < spans; i++)
        {
            float t1 = (float)(i + 1) / spans;
            Vector2 end = i == spans - 1 ? rcubic.Point : Eval(t1);
            output.Add(new SparseCurveSegment
            {
                P0 = prev,
                P1 = end,
                SegmentType = SparseStripConstants.SegmentLine,
                PathIndex = pathIndex
            });
            prev = end;
        }
    }

    /// <summary>
    /// Builds a <see cref="SparsePathDescriptor"/> from a managed brush, transform, fill rule,
    /// opacity, and clip rectangle, appending any gradient stops to <paramref name="stops"/>.
    /// </summary>
    public static SparsePathDescriptor CreatePathDescriptor(
        in Matrix4x4 transform,
        Brush brush,
        FillRule fillRule,
        float activeOpacity,
        Vector4 clipRect,
        List<SparseGradientStop> stops)
    {
        uint encodedFillRule = fillRule == FillRule.EvenOdd
            ? SparseStripConstants.FillEvenOdd
            : SparseStripConstants.FillNonZero;
        float opacity = Math.Clamp(activeOpacity * brush.Opacity, 0f, 1f);

        if (brush is SolidColorBrush solid)
        {
            return new SparsePathDescriptor
            {
                Transform = transform,
                Color = new Vector4(solid.Color.X, solid.Color.Y, solid.Color.Z, solid.Color.W * opacity),
                ClipRect = clipRect,
                PaintParams1 = new Vector4(0f, 0f, 0f, opacity),
                FillRule = encodedFillRule,
                PaintType = SparseStripConstants.PaintSolid
            };
        }

        if (brush is LinearGradientBrush linear)
        {
            uint stopOffset = (uint)stops.Count;
            GradientStop[] linearStops = linear.Stops ?? [];
            foreach (GradientStop s in linearStops)
            {
                stops.Add(new SparseGradientStop { Color = s.Color, Offset = s.Offset });
            }
            Vector2 startPt = Vector2.Transform(linear.StartPoint, transform);
            Vector2 endPt = Vector2.Transform(linear.EndPoint, transform);
            return new SparsePathDescriptor
            {
                Transform = transform,
                Color = Vector4.One,
                ClipRect = clipRect,
                PaintParams0 = new Vector4(startPt.X, startPt.Y, endPt.X, endPt.Y),
                PaintParams1 = new Vector4((float)linear.SpreadMethod, 0f, 0f, opacity),
                FillRule = encodedFillRule,
                PaintType = SparseStripConstants.PaintLinearGradient,
                StopOffset = stopOffset,
                StopCount = (uint)linearStops.Length
            };
        }

        if (brush is RadialGradientBrush radial)
        {
            uint stopOffset = (uint)stops.Count;
            GradientStop[] radialStops = radial.Stops ?? [];
            foreach (GradientStop s in radialStops)
            {
                stops.Add(new SparseGradientStop { Color = s.Color, Offset = s.Offset });
            }
            Vector2 center = Vector2.Transform(radial.Center, transform);
            float scale = TransformMetrics.GetStrokeScale(transform);
            return new SparsePathDescriptor
            {
                Transform = transform,
                Color = Vector4.One,
                ClipRect = clipRect,
                PaintParams0 = new Vector4(center.X, center.Y, radial.Radius * scale, 0f),
                PaintParams1 = new Vector4((float)radial.SpreadMethod, 0f, 0f, opacity),
                FillRule = encodedFillRule,
                PaintType = SparseStripConstants.PaintRadialGradient,
                StopOffset = stopOffset,
                StopCount = (uint)radialStops.Length
            };
        }

        return new SparsePathDescriptor
        {
            Transform = transform,
            Color = new Vector4(1f, 1f, 1f, opacity),
            ClipRect = clipRect,
            PaintParams1 = new Vector4(0f, 0f, 0f, opacity),
            FillRule = encodedFillRule,
            PaintType = SparseStripConstants.PaintSolid
        };
    }
}

/// <summary>
/// Result of CPU sparse-strip generation (shared by the hybrid GPU-fragment fallback,
/// the intrinsic-SIMD CPU renderer, and the scalar reference oracle).
/// </summary>
public sealed class SparseStripBuildOutput
{
    public List<SparseStripRecord> Strips { get; } = new();
    public List<uint> AlphaColumns { get; } = new();
    public int FlatLineCount { get; internal set; }
    public int TileSegmentCount { get; internal set; }
    public int ActiveTileCount { get; internal set; }

    public void Clear()
    {
        Strips.Clear();
        AlphaColumns.Clear();
        FlatLineCount = 0;
        TileSegmentCount = 0;
        ActiveTileCount = 0;
    }
}

/// <summary>
/// Complete CPU scalar reference oracle and intrinsic-SIMD (<see cref="Vector128{T}"/>)
/// implementation of the canonical <c>SparseStripCompute.wgsl</c> / <c>SparseStripComposite.wgsl</c>
/// sparse-strip vector algorithm.
/// </summary>
public static class SparseStripCpuRasterizer
{
    private readonly struct CpuTileSeg
    {
        public readonly uint PathIndex;
        public readonly uint TileXy;
        public readonly uint Order;
        public readonly Vector2 P0;
        public readonly Vector2 P1;
        public readonly uint DirFlag;

        public CpuTileSeg(uint pathIndex, uint tileXy, uint order, Vector2 p0, Vector2 p1, uint dirFlag)
        {
            PathIndex = pathIndex;
            TileXy = tileXy;
            Order = order;
            P0 = p0;
            P1 = p1;
            DirFlag = dirFlag;
        }
    }

    public static void BuildStripsScalar(
        ReadOnlySpan<SparsePathDescriptor> paths,
        ReadOnlySpan<SparseCurveSegment> segments,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        SparseStripBuildOutput output)
    {
        BuildStripsCore(paths, segments, viewportWidth, viewportHeight, dpiScale, useSimd: false, output);
    }

    public static void BuildStripsSimd(
        ReadOnlySpan<SparsePathDescriptor> paths,
        ReadOnlySpan<SparseCurveSegment> segments,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        SparseStripBuildOutput output)
    {
        BuildStripsCore(paths, segments, viewportWidth, viewportHeight, dpiScale, useSimd: true, output);
    }

    public static void RenderScalar(
        ReadOnlySpan<SparsePathDescriptor> paths,
        ReadOnlySpan<SparseCurveSegment> segments,
        ReadOnlySpan<SparseGradientStop> stops,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        Vector4 clearColor,
        Span<uint> rgbaPixels,
        SparseStripBuildOutput? scratch = null)
    {
        SparseStripBuildOutput strips = scratch ?? new SparseStripBuildOutput();
        BuildStripsScalar(paths, segments, viewportWidth, viewportHeight, dpiScale, strips);
        CompositeStripsScalar(paths, stops, strips, viewportWidth, viewportHeight, dpiScale, clearColor, rgbaPixels);
    }

    public static void RenderSimd(
        ReadOnlySpan<SparsePathDescriptor> paths,
        ReadOnlySpan<SparseCurveSegment> segments,
        ReadOnlySpan<SparseGradientStop> stops,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        Vector4 clearColor,
        Span<uint> rgbaPixels,
        SparseStripBuildOutput? scratch = null)
    {
        SparseStripBuildOutput strips = scratch ?? new SparseStripBuildOutput();
        BuildStripsSimd(paths, segments, viewportWidth, viewportHeight, dpiScale, strips);
        CompositeStripsSimd(paths, stops, strips, viewportWidth, viewportHeight, dpiScale, clearColor, rgbaPixels);
    }

    private static void BuildStripsCore(
        ReadOnlySpan<SparsePathDescriptor> paths,
        ReadOnlySpan<SparseCurveSegment> segments,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        bool useSimd,
        SparseStripBuildOutput output)
    {
        output.Clear();
        if (paths.IsEmpty || segments.IsEmpty || viewportWidth == 0u || viewportHeight == 0u)
        {
            return;
        }

        uint tileCols = (viewportWidth + 3u) >> 2;
        uint tileRows = (viewportHeight + 3u) >> 2;
        var flatLines = new List<SparseFlatLine>(segments.Length * 2);

        for (int s = 0; s < segments.Length; s++)
        {
            ref readonly SparseCurveSegment seg = ref segments[s];
            ref readonly SparsePathDescriptor path = ref paths[(int)seg.PathIndex];
            if (seg.SegmentType == SparseStripConstants.SegmentLine)
            {
                Vector2 p0 = TransformPoint(in path.Transform, seg.P0, dpiScale);
                Vector2 p1 = TransformPoint(in path.Transform, seg.P1, dpiScale);
                EmitFlatLineClipped(p0, p1, seg.PathIndex, path.ClipRect, viewportWidth, viewportHeight, flatLines);
            }
            else if (seg.SegmentType == SparseStripConstants.SegmentQuad)
            {
                Vector2 p0 = TransformPoint(in path.Transform, seg.P0, dpiScale);
                Vector2 p1 = TransformPoint(in path.Transform, seg.P1, dpiScale);
                Vector2 p2 = TransformPoint(in path.Transform, seg.P2, dpiScale);
                float dev = 0.25f * (p0 - 2f * p1 + p2).Length();
                uint count = Math.Clamp((uint)MathF.Ceiling(MathF.Sqrt(MathF.Max(dev, 0f) / SparseStripConstants.FlattenTolerance)), 1u, SparseStripConstants.MaxSubdiv);
                Vector2 prev = p0;
                float inv = 1f / count;
                for (uint i = 1u; i <= count; i++)
                {
                    float t = i * inv;
                    float omt = 1f - t;
                    Vector2 cur = i == count ? p2 : omt * omt * p0 + 2f * omt * t * p1 + t * t * p2;
                    EmitFlatLineClipped(prev, cur, seg.PathIndex, path.ClipRect, viewportWidth, viewportHeight, flatLines);
                    prev = cur;
                }
            }
            else if (seg.SegmentType == SparseStripConstants.SegmentCubic)
            {
                Vector2 p0 = TransformPoint(in path.Transform, seg.P0, dpiScale);
                Vector2 p1 = TransformPoint(in path.Transform, seg.P1, dpiScale);
                Vector2 p2 = TransformPoint(in path.Transform, seg.P2, dpiScale);
                Vector2 p3 = TransformPoint(in path.Transform, seg.P3, dpiScale);
                float d0 = (p0 - 2f * p1 + p2).Length();
                float d1 = (p1 - 2f * p2 + p3).Length();
                float dev = 0.75f * MathF.Max(d0, d1);
                uint count = Math.Clamp((uint)MathF.Ceiling(MathF.Sqrt(MathF.Max(dev, 0f) / SparseStripConstants.FlattenTolerance)), 1u, SparseStripConstants.MaxSubdiv);
                Vector2 prev = p0;
                float inv = 1f / count;
                for (uint i = 1u; i <= count; i++)
                {
                    float t = i * inv;
                    float omt = 1f - t;
                    float omt2 = omt * omt;
                    float t2 = t * t;
                    Vector2 cur = i == count ? p3 : omt2 * omt * p0 + 3f * omt2 * t * p1 + 3f * omt * t2 * p2 + t2 * t * p3;
                    EmitFlatLineClipped(prev, cur, seg.PathIndex, path.ClipRect, viewportWidth, viewportHeight, flatLines);
                    prev = cur;
                }
            }
        }

        output.FlatLineCount = flatLines.Count;
        if (flatLines.Count == 0)
        {
            return;
        }

        var tileSegs = new List<CpuTileSeg>(flatLines.Count * 2);
        for (int i = 0; i < flatLines.Count; i++)
        {
            SparseFlatLine line = flatLines[i];
            BinFlatLine(line, tileCols, tileRows, tileSegs);
        }

        output.TileSegmentCount = tileSegs.Count;
        if (tileSegs.Count == 0)
        {
            return;
        }

        tileSegs.Sort(static (a, b) =>
        {
            int cmp = a.PathIndex.CompareTo(b.PathIndex);
            if (cmp != 0) return cmp;
            cmp = a.TileXy.CompareTo(b.TileXy);
            if (cmp != 0) return cmp;
            return a.Order.CompareTo(b.Order);
        });

        Span<Vector4> tileAreas = stackalloc Vector4[4];
        int activeTileCount = 0;
        int cursor = 0;

        while (cursor < tileSegs.Count)
        {
            uint pathIndex = tileSegs[cursor].PathIndex;
            uint tileY = tileSegs[cursor].TileXy >> 16;
            uint fillRule = paths[(int)pathIndex].FillRule;
            Vector4 backdrop = Vector4.Zero;

            bool hasPrev = false;
            uint prevTx = 0u;

            // Process one (pathIndex, tileY) scanline row from left to right.
            while (cursor < tileSegs.Count &&
                   tileSegs[cursor].PathIndex == pathIndex &&
                   (tileSegs[cursor].TileXy >> 16) == tileY)
            {
                uint firstTx = tileSegs[cursor].TileXy & 0xFFFFu;
                if (hasPrev && firstTx > prevTx + 1u)
                {
                    uint solidWord = PackCov4(FillRuleCov4(backdrop, fillRule));
                    if (solidWord != 0u)
                    {
                        output.Strips.Add(new SparseStripRecord
                        {
                            PathIndex = pathIndex,
                            TileXAndY = (tileY << 16) | (prevTx + 1u),
                            TileCountFlags = (firstTx - prevTx - 1u) | SparseStripConstants.FlagSolidSpan,
                            AlphaOrOffset = solidWord
                        });
                    }
                }

                uint runColStart = (uint)output.AlphaColumns.Count;
                uint runLen = 0u;
                uint expectedTx = firstTx;

                while (cursor < tileSegs.Count &&
                       tileSegs[cursor].PathIndex == pathIndex &&
                       (tileSegs[cursor].TileXy >> 16) == tileY &&
                       (tileSegs[cursor].TileXy & 0xFFFFu) == expectedTx)
                {
                    uint curTileXy = tileSegs[cursor].TileXy;
                    int segStart = cursor;
                    while (cursor < tileSegs.Count &&
                           tileSegs[cursor].PathIndex == pathIndex &&
                           tileSegs[cursor].TileXy == curTileXy)
                    {
                        cursor++;
                    }
                    activeTileCount++;

                    tileAreas[0] = Vector4.Zero;
                    tileAreas[1] = Vector4.Zero;
                    tileAreas[2] = Vector4.Zero;
                    tileAreas[3] = Vector4.Zero;
                    Vector4 delta = Vector4.Zero;

                    for (int sIdx = segStart; sIdx < cursor; sIdx++)
                    {
                        CpuTileSeg ts = tileSegs[sIdx];
                        float segDy = ts.P1.Y - ts.P0.Y;
                        if (segDy <= 0f) continue;
                        float dir = ts.DirFlag != 0u ? 1f : -1f;
                        float invSegDy = 1f / segDy;

                        for (int row = 0; row < 4; row++)
                        {
                            float ya = MathF.Max(ts.P0.Y, row);
                            float yb = MathF.Min(ts.P1.Y, row + 1f);
                            float dy = yb - ya;
                            if (dy <= 0f) continue;

                            float xa = ts.P0.X + (ts.P1.X - ts.P0.X) * ((ya - ts.P0.Y) * invSegDy);
                            float xb = ts.P0.X + (ts.P1.X - ts.P0.X) * ((yb - ts.P0.Y) * invSegDy);
                            tileAreas[row] += useSimd
                                ? AccumulateRowTrapezoidSimd(xa, xb, dy, dir)
                                : AccumulateRowTrapezoidScalar(xa, xb, dy, dir);
                            delta[row] += dir * dy;
                        }
                    }

                    Vector4 cov0 = FillRuleCov4(tileAreas[0] + new Vector4(backdrop.X), fillRule);
                    Vector4 cov1 = FillRuleCov4(tileAreas[1] + new Vector4(backdrop.Y), fillRule);
                    Vector4 cov2 = FillRuleCov4(tileAreas[2] + new Vector4(backdrop.Z), fillRule);
                    Vector4 cov3 = FillRuleCov4(tileAreas[3] + new Vector4(backdrop.W), fillRule);

                    output.AlphaColumns.Add(PackCov4(new Vector4(cov0.X, cov1.X, cov2.X, cov3.X)));
                    output.AlphaColumns.Add(PackCov4(new Vector4(cov0.Y, cov1.Y, cov2.Y, cov3.Y)));
                    output.AlphaColumns.Add(PackCov4(new Vector4(cov0.Z, cov1.Z, cov2.Z, cov3.Z)));
                    output.AlphaColumns.Add(PackCov4(new Vector4(cov0.W, cov1.W, cov2.W, cov3.W)));

                    backdrop += delta;
                    prevTx = expectedTx;
                    hasPrev = true;
                    expectedTx++;
                    runLen++;
                }

                output.Strips.Add(new SparseStripRecord
                {
                    PathIndex = pathIndex,
                    TileXAndY = (tileY << 16) | firstTx,
                    TileCountFlags = runLen,
                    AlphaOrOffset = runColStart
                });
            }

            if (hasPrev && prevTx + 1u < tileCols)
            {
                uint tailWord = PackCov4(FillRuleCov4(backdrop, fillRule));
                if (tailWord != 0u)
                {
                    output.Strips.Add(new SparseStripRecord
                    {
                        PathIndex = pathIndex,
                        TileXAndY = (tileY << 16) | (prevTx + 1u),
                        TileCountFlags = (tileCols - prevTx - 1u) | SparseStripConstants.FlagSolidSpan,
                        AlphaOrOffset = tailWord
                    });
                }
            }
        }

        output.ActiveTileCount = activeTileCount;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 AccumulateRowTrapezoidSimd(float xa, float xb, float dy, float dir)
    {
        float xMin = MathF.Min(xa, xb);
        float xMax = MathF.Max(xa, xb);
        float absDx = MathF.Abs(xb - xa);

        Vector128<float> px0 = Vector128.Create(0f, 1f, 2f, 3f);
        Vector128<float> px1 = Vector128.Create(1f, 2f, 3f, 4f);
        Vector128<float> vXMin = Vector128.Create(xMin);
        Vector128<float> vXMax = Vector128.Create(xMax);
        Vector128<float> vDy = Vector128.Create(dy);
        Vector128<float> vZero = Vector128<float>.Zero;

        Vector128<float> contrib;
        if (absDx < 1.0e-6f)
        {
            Vector128<float> cx = Vector128.Min(px1, Vector128.Max(px0, Vector128.Create(0.5f * (xa + xb))));
            contrib = vDy * (px1 - cx);
        }
        else
        {
            Vector128<float> vInvDx = Vector128.Create(1f / absDx);
            Vector128<float> leftSpan = Vector128.Max(vZero, px0 - vXMin);
            Vector128<float> dyLeft = vDy * (leftSpan * vInvDx);
            Vector128<float> c0 = Vector128.Min(px1, Vector128.Max(px0, vXMin));
            Vector128<float> c1 = Vector128.Min(px1, Vector128.Max(px0, vXMax));
            Vector128<float> dyIn = vDy * ((c1 - c0) * vInvDx);
            Vector128<float> areaIn = dyIn * (px1 - Vector128.Create(0.5f) * (c0 + c1));
            contrib = dyLeft + areaIn;
        }

        // Exact mask selection: xMax <= px0 -> dy; xMin >= px1 -> 0; else contrib.
        contrib = Vector128.ConditionalSelect(Vector128.LessThanOrEqual(vXMax, px0), vDy, contrib);
        contrib = Vector128.ConditionalSelect(Vector128.GreaterThanOrEqual(vXMin, px1), vZero, contrib);
        Vector128<float> signedArea = contrib * Vector128.Create(dir);
        return signedArea.AsVector4();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector4 AccumulateRowTrapezoidScalar(float xa, float xb, float dy, float dir)
    {
        float xMin = MathF.Min(xa, xb);
        float xMax = MathF.Max(xa, xb);
        float absDx = MathF.Abs(xb - xa);
        Vector4 result = Vector4.Zero;
        for (int col = 0; col < 4; col++)
        {
            float px0 = col;
            float px1 = col + 1f;
            float contrib = 0f;
            if (xMax <= px0)
            {
                contrib = dy;
            }
            else if (xMin < px1)
            {
                if (absDx < 1.0e-6f)
                {
                    float cx = Math.Clamp(0.5f * (xa + xb), px0, px1);
                    contrib = dy * (px1 - cx);
                }
                else
                {
                    float invDx = 1f / absDx;
                    float leftSpan = MathF.Max(0f, px0 - xMin);
                    float dyLeft = dy * (leftSpan * invDx);
                    float c0 = Math.Clamp(xMin, px0, px1);
                    float c1 = Math.Clamp(xMax, px0, px1);
                    float dyIn = dy * ((c1 - c0) * invDx);
                    float areaIn = dyIn * (px1 - 0.5f * (c0 + c1));
                    contrib = dyLeft + areaIn;
                }
            }
            result[col] = dir * contrib;
        }
        return result;
    }

    private static void CompositeStripsScalar(
        ReadOnlySpan<SparsePathDescriptor> paths,
        ReadOnlySpan<SparseGradientStop> stops,
        SparseStripBuildOutput built,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        Vector4 clearColor,
        Span<uint> rgbaPixels)
    {
        int total = checked((int)(viewportWidth * viewportHeight));
        uint clearWord = PackRgba8(new Vector4(clearColor.X * clearColor.W, clearColor.Y * clearColor.W, clearColor.Z * clearColor.W, clearColor.W));
        rgbaPixels.Slice(0, total).Fill(clearWord);

        ReadOnlySpan<SparseStripRecord> strips = CollectionsMarshal.AsSpan(built.Strips);
        ReadOnlySpan<uint> alphas = CollectionsMarshal.AsSpan(built.AlphaColumns);

        for (int i = 0; i < strips.Length; i++)
        {
            ref readonly SparseStripRecord strip = ref strips[i];
            ref readonly SparsePathDescriptor path = ref paths[(int)strip.PathIndex];
            uint tileX = strip.TileXAndY & 0xFFFFu;
            uint tileY = strip.TileXAndY >> 16;
            uint tileCnt = strip.TileCountFlags & 0xFFFFu;
            bool isSolid = (strip.TileCountFlags & SparseStripConstants.FlagSolidSpan) != 0u;

            uint x0 = tileX * 4u;
            uint x1 = Math.Min(viewportWidth, x0 + tileCnt * 4u);
            uint y0 = tileY * 4u;
            uint y1 = Math.Min(viewportHeight, y0 + 4u);

            for (uint py = y0; py < y1; py++)
            {
                float cy = py + 0.5f;
                if (cy < path.ClipRect.Y || cy > path.ClipRect.W) continue;
                int shift = (int)((py & 3u) * 8u);
                int rowBase = (int)(py * viewportWidth);

                for (uint px = x0; px < x1; px++)
                {
                    float cx = px + 0.5f;
                    if (cx < path.ClipRect.X || cx > path.ClipRect.Z) continue;
                    uint word = isSolid ? strip.AlphaOrOffset : alphas[(int)(strip.AlphaOrOffset + (px - x0))];
                    uint covByte = (word >> shift) & 255u;
                    if (covByte == 0u) continue;

                    float cov = covByte / 255f;
                    Vector4 paint = EvalPaint(in path, stops, new Vector2(cx, cy), dpiScale);
                    float srcA = paint.W * cov;
                    float invA = 1f - srcA;
                    int pixelIdx = rowBase + (int)px;
                    Vector4 dst = UnpackRgba8(rgbaPixels[pixelIdx]);
                    dst = new Vector4(
                        paint.X * srcA + dst.X * invA,
                        paint.Y * srcA + dst.Y * invA,
                        paint.Z * srcA + dst.Z * invA,
                        srcA + dst.W * invA);
                    rgbaPixels[pixelIdx] = PackRgba8(dst);
                }
            }
        }
    }

    private static void CompositeStripsSimd(
        ReadOnlySpan<SparsePathDescriptor> paths,
        ReadOnlySpan<SparseGradientStop> stops,
        SparseStripBuildOutput built,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        Vector4 clearColor,
        Span<uint> rgbaPixels)
    {
        int total = checked((int)(viewportWidth * viewportHeight));
        uint clearWord = PackRgba8(new Vector4(clearColor.X * clearColor.W, clearColor.Y * clearColor.W, clearColor.Z * clearColor.W, clearColor.W));
        rgbaPixels.Slice(0, total).Fill(clearWord);

        ReadOnlySpan<SparseStripRecord> strips = CollectionsMarshal.AsSpan(built.Strips);
        ReadOnlySpan<uint> alphas = CollectionsMarshal.AsSpan(built.AlphaColumns);

        Vector128<uint> vMaskFF = Vector128.Create(255u);
        Vector128<float> vZero = Vector128<float>.Zero;
        Vector128<float> v255 = Vector128.Create(255f);
        Vector128<float> vHalf = Vector128.Create(0.5f);

        for (int i = 0; i < strips.Length; i++)
        {
            ref readonly SparseStripRecord strip = ref strips[i];
            ref readonly SparsePathDescriptor path = ref paths[(int)strip.PathIndex];
            uint tileX = strip.TileXAndY & 0xFFFFu;
            uint tileY = strip.TileXAndY >> 16;
            uint tileCnt = strip.TileCountFlags & 0xFFFFu;
            bool isSolid = (strip.TileCountFlags & SparseStripConstants.FlagSolidSpan) != 0u;

            uint x0 = tileX * 4u;
            uint x1 = Math.Min(viewportWidth, x0 + tileCnt * 4u);
            uint y0 = tileY * 4u;
            uint y1 = Math.Min(viewportHeight, y0 + 4u);

            bool fastSolidUnclipped = path.PaintType == SparseStripConstants.PaintSolid &&
                (x0 + 0.5f) >= path.ClipRect.X && (x1 - 0.5f) <= path.ClipRect.Z;

            for (uint py = y0; py < y1; py++)
            {
                float cy = py + 0.5f;
                if (cy < path.ClipRect.Y || cy > path.ClipRect.W) continue;
                int shift = (int)((py & 3u) * 8u);
                int rowBase = (int)(py * viewportWidth);

                if (fastSolidUnclipped && isSolid)
                {
                    uint covByte = (strip.AlphaOrOffset >> shift) & 255u;
                    if (covByte == 0u) continue;
                    float srcA = path.Color.W * (covByte * (1f / 255f));
                    if (srcA >= 1f - 1e-6f)
                    {
                        uint opaqueWord = PackRgba8(new Vector4(path.Color.X, path.Color.Y, path.Color.Z, 1f));
                        rgbaPixels.Slice(rowBase + (int)x0, (int)(x1 - x0)).Fill(opaqueWord);
                        continue;
                    }

                    float sr255 = path.Color.X * srcA * 255f;
                    float sg255 = path.Color.Y * srcA * 255f;
                    float sb255 = path.Color.Z * srcA * 255f;
                    float sa255 = srcA * 255f;
                    float invA = 1f - srcA;

                    Vector128<float> vSr = Vector128.Create(sr255);
                    Vector128<float> vSg = Vector128.Create(sg255);
                    Vector128<float> vSb = Vector128.Create(sb255);
                    Vector128<float> vSa = Vector128.Create(sa255);
                    Vector128<float> vInvA = Vector128.Create(invA);

                    ref uint rowPtr = ref MemoryMarshal.GetReference(rgbaPixels);
                    uint px = x0;
                    uint vecEnd = x1 >= 4u ? x1 - 3u : 0u;
                    for (; px < vecEnd; px += 4u)
                    {
                        ref uint dstRef = ref Unsafe.Add(ref rowPtr, rowBase + (int)px);
                        Vector128<uint> dw = Vector128.LoadUnsafe(ref dstRef);
                        Vector128<float> dr = Vector128.ConvertToSingle(dw & vMaskFF);
                        Vector128<float> dg = Vector128.ConvertToSingle((dw >>> 8) & vMaskFF);
                        Vector128<float> db = Vector128.ConvertToSingle((dw >>> 16) & vMaskFF);
                        Vector128<float> da = Vector128.ConvertToSingle(dw >>> 24);

                        Vector128<uint> rr = Vector128.ConvertToUInt32(Vector128.Min(v255, Vector128.Max(vZero, vSr + dr * vInvA)) + vHalf);
                        Vector128<uint> rg = Vector128.ConvertToUInt32(Vector128.Min(v255, Vector128.Max(vZero, vSg + dg * vInvA)) + vHalf);
                        Vector128<uint> rb = Vector128.ConvertToUInt32(Vector128.Min(v255, Vector128.Max(vZero, vSb + db * vInvA)) + vHalf);
                        Vector128<uint> ra = Vector128.ConvertToUInt32(Vector128.Min(v255, Vector128.Max(vZero, vSa + da * vInvA)) + vHalf);

                        Vector128<uint> packed = rr | (rg << 8) | (rb << 16) | (ra << 24);
                        packed.StoreUnsafe(ref dstRef);
                    }
                    for (; px < x1; px++)
                    {
                        int pixelIdx = rowBase + (int)px;
                        uint dw = rgbaPixels[pixelIdx];
                        uint r = (uint)(Math.Clamp(sr255 + (dw & 255u) * invA, 0f, 255f) + 0.5f);
                        uint g = (uint)(Math.Clamp(sg255 + ((dw >> 8) & 255u) * invA, 0f, 255f) + 0.5f);
                        uint b = (uint)(Math.Clamp(sb255 + ((dw >> 16) & 255u) * invA, 0f, 255f) + 0.5f);
                        uint a = (uint)(Math.Clamp(sa255 + ((dw >> 24) & 255u) * invA, 0f, 255f) + 0.5f);
                        rgbaPixels[pixelIdx] = r | (g << 8) | (b << 16) | (a << 24);
                    }
                    continue;
                }

                for (uint px = x0; px < x1; px++)
                {
                    float cx = px + 0.5f;
                    if (cx < path.ClipRect.X || cx > path.ClipRect.Z) continue;
                    uint word = isSolid ? strip.AlphaOrOffset : alphas[(int)(strip.AlphaOrOffset + (px - x0))];
                    uint covByte = (word >> shift) & 255u;
                    if (covByte == 0u) continue;

                    Vector4 paint = EvalPaint(in path, stops, new Vector2(cx, cy), dpiScale);
                    float srcA = paint.W * (covByte * (1f / 255f));
                    float invA = 1f - srcA;
                    int pixelIdx = rowBase + (int)px;
                    uint dw = rgbaPixels[pixelIdx];
                    uint r = (uint)(Math.Clamp(paint.X * srcA * 255f + (dw & 255u) * invA, 0f, 255f) + 0.5f);
                    uint g = (uint)(Math.Clamp(paint.Y * srcA * 255f + ((dw >> 8) & 255u) * invA, 0f, 255f) + 0.5f);
                    uint b = (uint)(Math.Clamp(paint.Z * srcA * 255f + ((dw >> 16) & 255u) * invA, 0f, 255f) + 0.5f);
                    uint a = (uint)(Math.Clamp(srcA * 255f + ((dw >> 24) & 255u) * invA, 0f, 255f) + 0.5f);
                    rgbaPixels[pixelIdx] = r | (g << 8) | (b << 16) | (a << 24);
                }
            }
        }
    }

    private static Vector2 TransformPoint(in Matrix4x4 m, Vector2 p, float dpi)
    {
        Vector4 hp = Vector4.Transform(new Vector4(p.X, p.Y, 0f, 1f), m);
        float w = MathF.Abs(hp.W) < 1.0e-5f ? 1.0e-5f : hp.W;
        return new Vector2(hp.X / w, hp.Y / w) * dpi;
    }

    private static void EmitFlatLineClipped(
        Vector2 rawA,
        Vector2 rawB,
        uint pathIndex,
        Vector4 clipRect,
        uint vpW,
        uint vpH,
        List<SparseFlatLine> output)
    {
        if (rawA.Y == rawB.Y) return;

        Vector2 a = rawA;
        Vector2 b = rawB;
        uint dirFlag = 1u;
        if (a.Y > b.Y)
        {
            (a, b) = (b, a);
            dirFlag = 0u;
        }

        float minY = MathF.Max(0f, clipRect.Y);
        float maxY = MathF.Min(vpH, clipRect.W);
        if (b.Y <= minY || a.Y >= maxY || maxY <= minY) return;

        float dyFull = b.Y - a.Y;
        if (a.Y < minY)
        {
            float t = (minY - a.Y) / dyFull;
            a = new Vector2(a.X + (b.X - a.X) * t, minY);
        }
        if (b.Y > maxY)
        {
            float t = (maxY - a.Y) / (b.Y - a.Y);
            b = new Vector2(a.X + (b.X - a.X) * t, maxY);
        }
        if (b.Y <= a.Y) return;

        float fVpW = vpW;
        if (MathF.Min(a.X, b.X) >= fVpW) return;

        if (MathF.Max(a.X, b.X) > fVpW)
        {
            float t = (fVpW - a.X) / (b.X - a.X);
            float yCross = a.Y + (b.Y - a.Y) * t;
            if (a.X > fVpW) a = new Vector2(fVpW, yCross);
            else b = new Vector2(fVpW, yCross);
            if (b.Y <= a.Y) return;
        }

        if (MathF.Max(a.X, b.X) <= 0f)
        {
            output.Add(new SparseFlatLine { P0 = new Vector2(0f, a.Y), P1 = new Vector2(0f, b.Y), PathIndex = pathIndex, DirFlag = dirFlag });
            return;
        }

        if (MathF.Min(a.X, b.X) < 0f)
        {
            float t = (0f - a.X) / (b.X - a.X);
            float yCross = a.Y + (b.Y - a.Y) * t;
            Vector2 leftA, leftB, inA, inB;
            if (a.X < 0f)
            {
                leftA = new Vector2(0f, a.Y);
                leftB = new Vector2(0f, yCross);
                inA = new Vector2(0f, yCross);
                inB = b;
            }
            else
            {
                inA = a;
                inB = new Vector2(0f, yCross);
                leftA = new Vector2(0f, yCross);
                leftB = new Vector2(0f, b.Y);
            }
            if (leftB.Y > leftA.Y)
                output.Add(new SparseFlatLine { P0 = leftA, P1 = leftB, PathIndex = pathIndex, DirFlag = dirFlag });
            if (inB.Y > inA.Y)
                output.Add(new SparseFlatLine { P0 = inA, P1 = inB, PathIndex = pathIndex, DirFlag = dirFlag });
            return;
        }

        output.Add(new SparseFlatLine { P0 = a, P1 = b, PathIndex = pathIndex, DirFlag = dirFlag });
    }

    private static void BinFlatLine(SparseFlatLine line, uint tileCols, uint tileRows, List<CpuTileSeg> output)
    {
        Vector2 p0 = line.P0;
        Vector2 p1 = line.P1;
        if (p1.Y <= p0.Y || tileCols == 0u || tileRows == 0u) return;

        uint tyMin = Math.Min(tileRows - 1u, (uint)MathF.Floor(MathF.Max(p0.Y, 0f) * 0.25f));
        uint tyMax = Math.Min(tileRows - 1u, (uint)MathF.Floor(MathF.Max(p1.Y - 1.0e-5f, p0.Y) * 0.25f));
        float invDy = 1f / (p1.Y - p0.Y);

        for (uint ty = tyMin; ty <= tyMax; ty++)
        {
            float rowY0 = ty * 4f;
            float ya = MathF.Max(p0.Y, rowY0);
            float yb = MathF.Min(p1.Y, rowY0 + 4f);
            if (yb <= ya) continue;

            float xa = p0.X + (p1.X - p0.X) * ((ya - p0.Y) * invDy);
            float xb = p0.X + (p1.X - p0.X) * ((yb - p0.Y) * invDy);
            float leftX = MathF.Min(xa, xb);
            float rightX = MathF.Max(xa, xb);
            uint txMin = Math.Min(tileCols - 1u, (uint)MathF.Floor(MathF.Max(leftX, 0f) * 0.25f));
            uint txMax = Math.Min(tileCols - 1u, (uint)MathF.Floor(MathF.Max(rightX - 1.0e-5f, leftX) * 0.25f));

            if (txMin == txMax)
            {
                float ox = txMin * 4f;
                var la = new Vector2(Math.Clamp(xa - ox, 0f, 4f), Math.Clamp(ya - rowY0, 0f, 4f));
                var lb = new Vector2(Math.Clamp(xb - ox, 0f, 4f), Math.Clamp(yb - rowY0, 0f, 4f));
                if (lb.Y > la.Y)
                {
                    output.Add(new CpuTileSeg(line.PathIndex, (ty << 16) | txMin, (uint)output.Count, la, lb, line.DirFlag));
                }
            }
            else
            {
                float invDx = 1f / (xb - xa);
                for (uint tx = txMin; tx <= txMax; tx++)
                {
                    float ox = tx * 4f;
                    float cx0 = Math.Clamp(xa, ox, ox + 4f);
                    float cx1 = Math.Clamp(xb, ox, ox + 4f);
                    if (cx0 == cx1) continue;
                    float cy0 = ya + (cx0 - xa) * invDx * (yb - ya);
                    float cy1 = ya + (cx1 - xa) * invDx * (yb - ya);
                    Vector2 la, lb;
                    if (cy0 <= cy1)
                    {
                        la = new Vector2(Math.Clamp(cx0 - ox, 0f, 4f), Math.Clamp(cy0 - rowY0, 0f, 4f));
                        lb = new Vector2(Math.Clamp(cx1 - ox, 0f, 4f), Math.Clamp(cy1 - rowY0, 0f, 4f));
                    }
                    else
                    {
                        la = new Vector2(Math.Clamp(cx1 - ox, 0f, 4f), Math.Clamp(cy1 - rowY0, 0f, 4f));
                        lb = new Vector2(Math.Clamp(cx0 - ox, 0f, 4f), Math.Clamp(cy0 - rowY0, 0f, 4f));
                    }
                    if (lb.Y > la.Y)
                    {
                        output.Add(new CpuTileSeg(line.PathIndex, (ty << 16) | tx, (uint)output.Count, la, lb, line.DirFlag));
                    }
                }
            }
        }
    }

    private static Vector4 FillRuleCov4(Vector4 winding, uint fillRule)
    {
        if (fillRule == SparseStripConstants.FillEvenOdd)
        {
            return new Vector4(
                FoldEvenOdd(winding.X),
                FoldEvenOdd(winding.Y),
                FoldEvenOdd(winding.Z),
                FoldEvenOdd(winding.W));
        }
        return new Vector4(
            Math.Clamp(MathF.Abs(winding.X), 0f, 1f),
            Math.Clamp(MathF.Abs(winding.Y), 0f, 1f),
            Math.Clamp(MathF.Abs(winding.Z), 0f, 1f),
            Math.Clamp(MathF.Abs(winding.W), 0f, 1f));
    }

    private static float FoldEvenOdd(float v)
    {
        float a = MathF.Abs(v);
        float m = a - 2f * MathF.Floor(a * 0.5f);
        return Math.Clamp(1f - MathF.Abs(1f - m), 0f, 1f);
    }

    private static uint PackCov4(Vector4 cov)
    {
        uint a0 = (uint)MathF.Round(Math.Clamp(cov.X, 0f, 1f) * 255f);
        uint a1 = (uint)MathF.Round(Math.Clamp(cov.Y, 0f, 1f) * 255f);
        uint a2 = (uint)MathF.Round(Math.Clamp(cov.Z, 0f, 1f) * 255f);
        uint a3 = (uint)MathF.Round(Math.Clamp(cov.W, 0f, 1f) * 255f);
        return a0 | (a1 << 8) | (a2 << 16) | (a3 << 24);
    }

    private static Vector4 EvalGradient(in SparsePathDescriptor path, ReadOnlySpan<SparseGradientStop> stops, float tRaw)
    {
        if (path.StopCount == 0u) return path.Color;
        uint spread = (uint)MathF.Round(path.PaintParams1.X);
        float t = tRaw;
        if (spread == 1u)
        {
            float period = (t * 0.5f - MathF.Floor(t * 0.5f)) * 2f;
            t = period > 1f ? 2f - period : period;
        }
        else if (spread == 2u)
        {
            t = t - MathF.Floor(t);
        }
        else
        {
            t = Math.Clamp(t, 0f, 1f);
        }

        SparseGradientStop first = stops[(int)path.StopOffset];
        if (t <= first.Offset || path.StopCount == 1u) return first.Color;
        for (uint i = 1u; i < path.StopCount; i++)
        {
            SparseGradientStop prev = stops[(int)(path.StopOffset + i - 1u)];
            SparseGradientStop cur = stops[(int)(path.StopOffset + i)];
            if (t <= cur.Offset)
            {
                float span = MathF.Max(cur.Offset - prev.Offset, 1.0e-6f);
                return Vector4.Lerp(prev.Color, cur.Color, Math.Clamp((t - prev.Offset) / span, 0f, 1f));
            }
        }
        return stops[(int)(path.StopOffset + path.StopCount - 1u)].Color;
    }

    private static Vector4 EvalPaint(in SparsePathDescriptor path, ReadOnlySpan<SparseGradientStop> stops, Vector2 pixelPos, float dpi)
    {
        if (path.PaintType == SparseStripConstants.PaintSolid) return path.Color;
        Vector2 logical = pixelPos / MathF.Max(dpi, 1.0e-5f);
        if (path.PaintType == SparseStripConstants.PaintLinearGradient)
        {
            var a = new Vector2(path.PaintParams0.X, path.PaintParams0.Y);
            var b = new Vector2(path.PaintParams0.Z, path.PaintParams0.W);
            Vector2 ab = b - a;
            float t = Vector2.Dot(logical - a, ab) / MathF.Max(Vector2.Dot(ab, ab), 1.0e-6f);
            Vector4 c = EvalGradient(in path, stops, t);
            return new Vector4(c.X, c.Y, c.Z, c.W * path.PaintParams1.W);
        }
        if (path.PaintType == SparseStripConstants.PaintRadialGradient)
        {
            var center = new Vector2(path.PaintParams0.X, path.PaintParams0.Y);
            float radius = MathF.Max(path.PaintParams0.Z, 1.0e-5f);
            float t = Vector2.Distance(logical, center) / radius;
            Vector4 c = EvalGradient(in path, stops, t);
            return new Vector4(c.X, c.Y, c.Z, c.W * path.PaintParams1.W);
        }
        return path.Color;
    }

    private static uint PackRgba8(Vector4 c)
    {
        uint r = (uint)MathF.Round(Math.Clamp(c.X, 0f, 1f) * 255f);
        uint g = (uint)MathF.Round(Math.Clamp(c.Y, 0f, 1f) * 255f);
        uint b = (uint)MathF.Round(Math.Clamp(c.Z, 0f, 1f) * 255f);
        uint a = (uint)MathF.Round(Math.Clamp(c.W, 0f, 1f) * 255f);
        return r | (g << 8) | (b << 16) | (a << 24);
    }

    private static Vector4 UnpackRgba8(uint word) => new(
        (word & 255u) / 255f,
        ((word >> 8) & 255u) / 255f,
        ((word >> 16) & 255u) / 255f,
        ((word >> 24) & 255u) / 255f);
}
