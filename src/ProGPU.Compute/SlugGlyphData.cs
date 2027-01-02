using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using ProGPU.Text;
using ProGPU.Vector;

namespace ProGPU.Compute;

/// <summary>
/// Sampling mode for GPU-evaluated band-accelerated curve glyphs (Slug architecture).
/// </summary>
public enum SlugGlyphSampleMode : uint
{
    /// <summary>Dual-axis analytical pixel-footprint coverage using screen-space Jacobians.</summary>
    Analytic = 0u,
    /// <summary>Crisp 1-sample aliased center winding.</summary>
    Aliased = 1u,
    /// <summary>2x2 rotated-grid supersampled analytical coverage for grazing 3D angles and tiny text.</summary>
    Supersampled2x2 = 2u
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SlugUniforms
{
    public Matrix4x4 ViewProjection;
    public Vector2 ViewportSize;
    public float DpiScale;
    public uint InstanceCount;
    public uint TargetWidth;
    public uint TargetHeight;
    public uint Flags;
    public uint Pad0;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SlugCurve
{
    public Vector2 P0;
    public Vector2 P1;
    public Vector2 P2;
    public Vector2 P3;
    public Vector2 MinBounds;
    public Vector2 MaxBounds;
    public uint CurveKind; // 0 = Line, 1 = Quad, 2 = Cubic
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct SlugBand
{
    public uint CurveOffset;
    public uint CurveCount;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SlugGlyphHeader
{
    public Vector2 BoundsMin;
    public Vector2 BoundsMax;
    public uint HBandOffset;
    public uint HBandCount;
    public uint VBandOffset;
    public uint VBandCount;
    public uint CurveOffset;
    public uint CurveCount;
    public uint FillRule; // 0 = NonZero, 1 = EvenOdd
    public uint Flags;
}

[StructLayout(LayoutKind.Sequential, Pack = 16)]
public struct SlugGlyphInstance
{
    public Matrix4x4 Transform;
    public Matrix4x4 InvTransform;
    public Vector4 Color;
    public Vector2 BoundsMin;
    public Vector2 BoundsMax;
    public uint GlyphIndex;
    public uint SampleMode;
    public uint Flags;
    public uint ClipEnabled;
    public Vector4 ClipRect;
    public Vector4 Extra; // x = coverageGamma, y = dilationPx, z = stemBoost, w = reserved
}

/// <summary>
/// Resolution-independent cache of band-partitioned glyph curve outlines.
/// Each unique (font, glyphIndex) or PathGeometry outline is compiled into horizontal and
/// vertical spatial bands once in font-local coordinates; subsequent pinch-zoom, DPI scale,
/// rotation, or 3D perspective camera updates perform zero outline rebuilds or atlas uploads.
/// </summary>
public sealed class SlugGlyphCache
{
    public const uint CurveKindLine = 0u;
    public const uint CurveKindQuad = 1u;
    public const uint CurveKindCubic = 2u;
    public const uint MaxBandsPerAxis = 16u;

    private readonly Dictionary<(TtfFont Font, ushort GlyphIndex), uint> _fontGlyphMap = new();
    private readonly Dictionary<int, uint> _pathGlyphMap = new();

    private readonly List<SlugGlyphHeader> _headers = new();
    private readonly List<SlugBand> _bands = new();
    private readonly List<uint> _bandIndices = new();
    private readonly List<SlugCurve> _curves = new();

    private uint _generation = 1u;

    public uint Generation => _generation;
    public int GlyphCount => _headers.Count;
    public int BandCount => _bands.Count;
    public int BandIndexCount => _bandIndices.Count;
    public int CurveCount => _curves.Count;

    public ReadOnlySpan<SlugGlyphHeader> Headers => CollectionsMarshal.AsSpan(_headers);
    public ReadOnlySpan<SlugBand> Bands => CollectionsMarshal.AsSpan(_bands);
    public ReadOnlySpan<uint> BandIndices => CollectionsMarshal.AsSpan(_bandIndices);
    public ReadOnlySpan<SlugCurve> Curves => CollectionsMarshal.AsSpan(_curves);

    public SlugGlyphHeader GetHeader(uint glyphIndex) => _headers[(int)glyphIndex];

    /// <summary>
    /// Clears all cached glyph curves and increments <see cref="Generation"/>.
    /// </summary>
    public void Clear()
    {
        if (_headers.Count == 0)
        {
            return;
        }
        _fontGlyphMap.Clear();
        _pathGlyphMap.Clear();
        _headers.Clear();
        _bands.Clear();
        _bandIndices.Clear();
        _curves.Clear();
        _generation++;
    }

    /// <summary>
    /// Gets or compiles the band-accelerated curve representation for a TrueType/OpenType glyph.
    /// </summary>
    public bool TryGetOrAddGlyph(
        TtfFont font,
        ushort glyphId,
        out uint headerIndex,
        out Vector2 boundsMin,
        out Vector2 boundsMax)
    {
        ArgumentNullException.ThrowIfNull(font);
        if (_fontGlyphMap.TryGetValue((font, glyphId), out headerIndex))
        {
            SlugGlyphHeader cached = _headers[(int)headerIndex];
            boundsMin = cached.BoundsMin;
            boundsMax = cached.BoundsMax;
            return true;
        }

        PathGeometry? outline = font.GetGlyphOutline(glyphId);
        if (outline == null)
        {
            headerIndex = 0u;
            boundsMin = default;
            boundsMax = default;
            return false;
        }

        if (!TryAddOutline(outline, out headerIndex, out boundsMin, out boundsMax))
        {
            return false;
        }

        _fontGlyphMap[(font, glyphId)] = headerIndex;
        return true;
    }

    /// <summary>
    /// Gets or compiles a band-accelerated curve representation for an arbitrary PathGeometry outline.
    /// </summary>
    public bool TryGetOrAddOutline(
        PathGeometry outline,
        out uint headerIndex,
        out Vector2 boundsMin,
        out Vector2 boundsMax)
    {
        ArgumentNullException.ThrowIfNull(outline);
        int contentHash = PathAtlas.ComputeHash(outline);
        if (_pathGlyphMap.TryGetValue(contentHash, out headerIndex))
        {
            SlugGlyphHeader cached = _headers[(int)headerIndex];
            boundsMin = cached.BoundsMin;
            boundsMax = cached.BoundsMax;
            return true;
        }

        if (!TryAddOutline(outline, out headerIndex, out boundsMin, out boundsMax))
        {
            return false;
        }

        _pathGlyphMap[contentHash] = headerIndex;
        return true;
    }

    /// <summary>
    /// Directly adds a list of curves (lines, quadratics, cubics) as a resolution-independent glyph entry.
    /// </summary>
    public bool TryAddCurves(
        ReadOnlySpan<SlugCurve> rawCurves,
        uint fillRule,
        out uint headerIndex,
        out Vector2 boundsMin,
        out Vector2 boundsMax)
    {
        if (rawCurves.IsEmpty)
        {
            headerIndex = 0u;
            boundsMin = default;
            boundsMax = default;
            return false;
        }

        uint curveOffset = (uint)_curves.Count;
        float minX = float.MaxValue;
        float minY = float.MaxValue;
        float maxX = float.MinValue;
        float maxY = float.MinValue;

        for (int i = 0; i < rawCurves.Length; i++)
        {
            SlugCurve c = NormalizeCurveBounds(rawCurves[i]);
            _curves.Add(c);
            minX = MathF.Min(minX, c.MinBounds.X);
            minY = MathF.Min(minY, c.MinBounds.Y);
            maxX = MathF.Max(maxX, c.MaxBounds.X);
            maxY = MathF.Max(maxY, c.MaxBounds.Y);
        }

        uint curveCount = (uint)rawCurves.Length;
        boundsMin = new Vector2(minX, minY);
        boundsMax = new Vector2(maxX, maxY);

        uint bandCount = Math.Clamp(Math.Max(1u, curveCount / 2u), 1u, MaxBandsPerAxis);
        float extentX = MathF.Max(maxX - minX, 1.0e-5f);
        float extentY = MathF.Max(maxY - minY, 1.0e-5f);
        float epsX = extentX * 1.0e-4f + 1.0e-5f;
        float epsY = extentY * 1.0e-4f + 1.0e-5f;

        uint hBandOffset = (uint)_bands.Count;
        var tempIndices = new List<uint>();

        // Horizontal bands: partition Y, exclude strictly horizontal lines, sort descending by maxX.
        for (uint h = 0u; h < bandCount; h++)
        {
            float yLo = minY + (extentY * h) / bandCount - epsY;
            float yHi = minY + (extentY * (h + 1u)) / bandCount + epsY;
            tempIndices.Clear();

            for (uint localIdx = 0u; localIdx < curveCount; localIdx++)
            {
                uint globalIdx = curveOffset + localIdx;
                SlugCurve c = _curves[(int)globalIdx];
                if (c.CurveKind == CurveKindLine && c.P0.Y == c.P1.Y)
                {
                    continue;
                }
                if (c.MaxBounds.Y >= yLo && c.MinBounds.Y <= yHi)
                {
                    tempIndices.Add(globalIdx);
                }
            }

            tempIndices.Sort((a, b) =>
            {
                int cmp = _curves[(int)b].MaxBounds.X.CompareTo(_curves[(int)a].MaxBounds.X);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            uint bandIndexStart = (uint)_bandIndices.Count;
            _bandIndices.AddRange(tempIndices);
            _bands.Add(new SlugBand
            {
                CurveOffset = bandIndexStart,
                CurveCount = (uint)tempIndices.Count
            });
        }

        uint vBandOffset = (uint)_bands.Count;

        // Vertical bands: partition X, exclude strictly vertical lines, sort descending by maxY.
        for (uint v = 0u; v < bandCount; v++)
        {
            float xLo = minX + (extentX * v) / bandCount - epsX;
            float xHi = minX + (extentX * (v + 1u)) / bandCount + epsX;
            tempIndices.Clear();

            for (uint localIdx = 0u; localIdx < curveCount; localIdx++)
            {
                uint globalIdx = curveOffset + localIdx;
                SlugCurve c = _curves[(int)globalIdx];
                if (c.CurveKind == CurveKindLine && c.P0.X == c.P1.X)
                {
                    continue;
                }
                if (c.MaxBounds.X >= xLo && c.MinBounds.X <= xHi)
                {
                    tempIndices.Add(globalIdx);
                }
            }

            tempIndices.Sort((a, b) =>
            {
                int cmp = _curves[(int)b].MaxBounds.Y.CompareTo(_curves[(int)a].MaxBounds.Y);
                return cmp != 0 ? cmp : a.CompareTo(b);
            });

            uint bandIndexStart = (uint)_bandIndices.Count;
            _bandIndices.AddRange(tempIndices);
            _bands.Add(new SlugBand
            {
                CurveOffset = bandIndexStart,
                CurveCount = (uint)tempIndices.Count
            });
        }

        headerIndex = (uint)_headers.Count;
        _headers.Add(new SlugGlyphHeader
        {
            BoundsMin = boundsMin,
            BoundsMax = boundsMax,
            HBandOffset = hBandOffset,
            HBandCount = bandCount,
            VBandOffset = vBandOffset,
            VBandCount = bandCount,
            CurveOffset = curveOffset,
            CurveCount = curveCount,
            FillRule = fillRule,
            Flags = 0u
        });
        _generation++;
        return true;
    }

    private bool TryAddOutline(
        PathGeometry outline,
        out uint headerIndex,
        out Vector2 boundsMin,
        out Vector2 boundsMax)
    {
        var extracted = new List<SlugCurve>();
        ExtractPathCurves(outline, extracted);
        if (extracted.Count == 0)
        {
            headerIndex = 0u;
            boundsMin = default;
            boundsMax = default;
            return false;
        }

        uint encodedFillRule = outline.FillRule == FillRule.EvenOdd ? 1u : 0u;
        return TryAddCurves(
            CollectionsMarshal.AsSpan(extracted),
            encodedFillRule,
            out headerIndex,
            out boundsMin,
            out boundsMax);
    }

    public static void ExtractPathCurves(PathGeometry path, List<SlugCurve> output)
    {
        foreach (PathFigure figure in path.Figures)
        {
            if (figure.Segments.Count == 0)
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
                        output.Add(MakeLine(current, line.Point));
                    }
                    current = line.Point;
                }
                else if (segment is QuadraticBezierSegment quad)
                {
                    output.Add(MakeQuad(current, quad.ControlPoint, quad.Point));
                    current = quad.Point;
                }
                else if (segment is CubicBezierSegment cubic)
                {
                    output.Add(MakeCubic(current, cubic.ControlPoint1, cubic.ControlPoint2, cubic.Point));
                    current = cubic.Point;
                }
                else if (segment is ArcSegment arc)
                {
                    AppendArcAsCubics(current, arc, output);
                    current = arc.Point;
                }
                else if (segment is RationalQuadraticBezierSegment rquad)
                {
                    AppendRationalQuadAsQuads(current, rquad, output);
                    current = rquad.Point;
                }
                else if (segment is RationalCubicBezierSegment rcubic)
                {
                    AppendRationalCubicAsCubics(current, rcubic, output);
                    current = rcubic.Point;
                }
            }

            if (figure.IsClosed && current != figure.StartPoint)
            {
                output.Add(MakeLine(current, figure.StartPoint));
            }
        }
    }

    public static SlugCurve MakeLine(Vector2 p0, Vector2 p1) => new()
    {
        P0 = p0,
        P1 = p1,
        MinBounds = Vector2.Min(p0, p1),
        MaxBounds = Vector2.Max(p0, p1),
        CurveKind = CurveKindLine
    };

    public static SlugCurve MakeQuad(Vector2 p0, Vector2 p1, Vector2 p2) => new()
    {
        P0 = p0,
        P1 = p1,
        P2 = p2,
        MinBounds = Vector2.Min(p0, Vector2.Min(p1, p2)),
        MaxBounds = Vector2.Max(p0, Vector2.Max(p1, p2)),
        CurveKind = CurveKindQuad
    };

    public static SlugCurve MakeCubic(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3) => new()
    {
        P0 = p0,
        P1 = p1,
        P2 = p2,
        P3 = p3,
        MinBounds = Vector2.Min(Vector2.Min(p0, p1), Vector2.Min(p2, p3)),
        MaxBounds = Vector2.Max(Vector2.Max(p0, p1), Vector2.Max(p2, p3)),
        CurveKind = CurveKindCubic
    };

    private static SlugCurve NormalizeCurveBounds(SlugCurve c) => c.CurveKind switch
    {
        CurveKindLine => MakeLine(c.P0, c.P1),
        CurveKindQuad => MakeQuad(c.P0, c.P1, c.P2),
        CurveKindCubic => MakeCubic(c.P0, c.P1, c.P2, c.P3),
        _ => c
    };

    private static void AppendArcAsCubics(Vector2 start, ArcSegment arc, List<SlugCurve> output)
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
                output.Add(MakeLine(start, arc.Point));
            }
            return;
        }

        int segments = Math.Max(1, (int)MathF.Ceiling(MathF.Abs(deltaTheta) / (MathF.PI * 0.5f)));
        float step = deltaTheta / segments;
        float phi = arc.RotationAngle * (MathF.PI / 180f);
        float cosPhi = MathF.Cos(phi);
        float sinPhi = MathF.Sin(phi);
        float alpha = (4f / 3f) * MathF.Tan(step * 0.25f);

        Vector2 EvalPoint(float angle)
        {
            float ca = MathF.Cos(angle) * rx;
            float sa = MathF.Sin(angle) * ry;
            return new Vector2(
                center.X + cosPhi * ca - sinPhi * sa,
                center.Y + sinPhi * ca + cosPhi * sa);
        }

        Vector2 EvalDeriv(float angle)
        {
            float da = -MathF.Sin(angle) * rx;
            float db = MathF.Cos(angle) * ry;
            return new Vector2(
                cosPhi * da - sinPhi * db,
                sinPhi * da + cosPhi * db);
        }

        Vector2 p0 = start;
        for (int i = 0; i < segments; i++)
        {
            float a0 = theta1 + i * step;
            float a1 = i == segments - 1 ? theta1 + deltaTheta : theta1 + (i + 1) * step;
            Vector2 p3 = i == segments - 1 ? arc.Point : EvalPoint(a1);
            Vector2 p1 = p0 + alpha * EvalDeriv(a0);
            Vector2 p2 = p3 - alpha * EvalDeriv(a1);
            output.Add(MakeCubic(p0, p1, p2, p3));
            p0 = p3;
        }
    }

    private static void AppendRationalQuadAsQuads(
        Vector2 start,
        RationalQuadraticBezierSegment rquad,
        List<SlugCurve> output)
    {
        const int spans = 8;
        float w = rquad.Weight > 0f && float.IsFinite(rquad.Weight) ? rquad.Weight : 1f;
        Vector2 Eval(float t)
        {
            float omt = 1f - t;
            float b0 = omt * omt;
            float b1 = 2f * omt * t * w;
            float b2 = t * t;
            float denom = b0 + b1 + b2;
            return (b0 * start + b1 * rquad.ControlPoint + b2 * rquad.Point) / denom;
        }

        Vector2 prev = start;
        for (int i = 0; i < spans; i++)
        {
            float t0 = (float)i / spans;
            float t1 = (float)(i + 1) / spans;
            float tm = 0.5f * (t0 + t1);
            Vector2 end = i == spans - 1 ? rquad.Point : Eval(t1);
            Vector2 mid = Eval(tm);
            Vector2 ctrl = 2f * mid - 0.5f * (prev + end);
            output.Add(MakeQuad(prev, ctrl, end));
            prev = end;
        }
    }

    private static void AppendRationalCubicAsCubics(
        Vector2 start,
        RationalCubicBezierSegment rcubic,
        List<SlugCurve> output)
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
            float denom = b0 + b1 + b2 + b3;
            return (b0 * start + b1 * rcubic.ControlPoint1 + b2 * rcubic.ControlPoint2 + b3 * rcubic.Point) / denom;
        }

        Vector2 prev = start;
        for (int i = 0; i < spans; i++)
        {
            float t1 = (float)(i + 1) / spans;
            Vector2 next = i == spans - 1 ? rcubic.Point : Eval(t1);
            output.Add(MakeLine(prev, next));
            prev = next;
        }
    }

    /// <summary>
    /// Computes the exact 3x3 inverse planar homography mapping NDC (x, y, 1) onto glyph-local
    /// plane z = 0 for an arbitrary 3D projective MVP matrix (transform * viewProjection),
    /// packed into a 4x4 matrix consumed by <c>cs_slug_glyph</c> and CPU fallbacks.
    /// </summary>
    public static Matrix4x4 ComputePlanarInverseHomography(in Matrix4x4 modelToClip)
    {
        // C# Matrix4x4 is row-vector: clip = (u, v, 0, 1) * modelToClip
        // clip.x = u*M11 + v*M21 + M41
        // clip.y = u*M12 + v*M22 + M42
        // clip.w = u*M14 + v*M24 + M44
        double a00 = modelToClip.M11, a01 = modelToClip.M21, a02 = modelToClip.M41;
        double a10 = modelToClip.M12, a11 = modelToClip.M22, a12 = modelToClip.M42;
        double a20 = modelToClip.M14, a21 = modelToClip.M24, a22 = modelToClip.M44;

        double c00 = a11 * a22 - a12 * a21;
        double c01 = -(a10 * a22 - a12 * a20);
        double c02 = a10 * a21 - a11 * a20;

        double c10 = -(a01 * a22 - a02 * a21);
        double c11 = a00 * a22 - a02 * a20;
        double c12 = -(a00 * a21 - a01 * a20);

        double c20 = a01 * a12 - a02 * a11;
        double c21 = -(a00 * a12 - a02 * a10);
        double c22 = a00 * a11 - a01 * a10;

        double det = a00 * c00 + a01 * c01 + a02 * c02;
        if (Math.Abs(det) < 1e-18 || !double.IsFinite(det))
        {
            return Matrix4x4.Identity;
        }

        double invDet = 1.0 / det;
        // H_inv columns are the rows of adjugate divided by det:
        // H_inv[row][col] = c[col][row] * invDet
        float h00 = (float)(c00 * invDet), h01 = (float)(c10 * invDet), h02 = (float)(c20 * invDet);
        float h10 = (float)(c01 * invDet), h11 = (float)(c11 * invDet), h12 = (float)(c21 * invDet);
        float h20 = (float)(c02 * invDet), h21 = (float)(c12 * invDet), h22 = (float)(c22 * invDet);

        // Pack into C# row-major rows (which WGSL reads as columns 0, 1, 2, 3):
        return new Matrix4x4(
            h00, h10, 0f, h20,
            h01, h11, 0f, h21,
            0f,  0f,  1f, 0f,
            h02, h12, 0f, h22);
    }
}

/// <summary>
/// CPU reference (scalar oracle) and intrinsic-SIMD (<see cref="Vector128{T}"/>/<see cref="Vector256{T}"/>)
/// implementations of the canonical <c>SlugGlyph.wgsl</c> band-accelerated curve glyph evaluator.
/// </summary>
public static class SlugGlyphCpuRasterizer
{
    private const uint CubicRootSteps = 8u;

    public static void RenderScalar(
        SlugGlyphCache cache,
        ReadOnlySpan<SlugGlyphInstance> instances,
        uint width,
        uint height,
        Span<uint> rgbaPixels,
        uint clearColor = 0u)
    {
        int count = checked((int)(width * height));
        rgbaPixels.Slice(0, count).Fill(clearColor);
        if (instances.IsEmpty || width == 0u || height == 0u)
        {
            return;
        }

        ReadOnlySpan<SlugGlyphHeader> headers = cache.Headers;
        ReadOnlySpan<SlugBand> bands = cache.Bands;
        ReadOnlySpan<uint> bandIndices = cache.BandIndices;
        ReadOnlySpan<SlugCurve> curves = cache.Curves;

        for (uint py = 0u; py < height; py++)
        {
            for (uint px = 0u; px < width; px++)
            {
                int pixelIdx = (int)(py * width + px);
                Vector4 dst = UnpackRgba8(rgbaPixels[pixelIdx]);
                var centerPx = new Vector2(px + 0.5f, py + 0.5f);

                for (int i = 0; i < instances.Length; i++)
                {
                    ref readonly SlugGlyphInstance inst = ref instances[i];
                    if (inst.ClipEnabled != 0u &&
                        (centerPx.X < inst.ClipRect.X || centerPx.Y < inst.ClipRect.Y ||
                         centerPx.X > inst.ClipRect.Z || centerPx.Y > inst.ClipRect.W))
                    {
                        continue;
                    }

                    Vector2 localPos = UnprojectPixel(inst.InvTransform, centerPx, width, height);
                    Vector2 localDx = UnprojectPixel(inst.InvTransform, centerPx + new Vector2(1f, 0f), width, height) - localPos;
                    Vector2 localDy = UnprojectPixel(inst.InvTransform, centerPx + new Vector2(0f, 1f), width, height) - localPos;
                    float footprintX = MathF.Max(1.0e-6f, MathF.Sqrt(localDx.X * localDx.X + localDy.X * localDy.X));
                    float footprintY = MathF.Max(1.0e-6f, MathF.Sqrt(localDx.Y * localDx.Y + localDy.Y * localDy.Y));

                    if (localPos.X < inst.BoundsMin.X - footprintX || localPos.X > inst.BoundsMax.X + footprintX ||
                        localPos.Y < inst.BoundsMin.Y - footprintY || localPos.Y > inst.BoundsMax.Y + footprintY)
                    {
                        continue;
                    }

                    var invFootprint = new Vector2(1f / footprintX, 1f / footprintY);
                    ref readonly SlugGlyphHeader hdr = ref headers[(int)inst.GlyphIndex];
                    float rawCov = EvaluateInstanceCoverage(
                        localPos, localDx, localDy, invFootprint, in hdr, bands, bandIndices, curves, inst.SampleMode);
                    float coverage = FinalizeCoverage(rawCov, inst.Extra.X, inst.Flags, inst.Extra.Z);
                    if (coverage > 0f)
                    {
                        float srcA = inst.Color.W * coverage;
                        float invA = 1f - srcA;
                        dst = new Vector4(
                            inst.Color.X * srcA + dst.X * invA,
                            inst.Color.Y * srcA + dst.Y * invA,
                            inst.Color.Z * srcA + dst.Z * invA,
                            srcA + dst.W * invA);
                    }
                }

                rgbaPixels[pixelIdx] = PackRgba8(dst);
            }
        }
    }

    /// <summary>
    /// Intrinsic-SIMD CPU implementation processing 4 horizontal pixels per lane group using
    /// <see cref="Vector128{T}"/> for projective unprojection, bounds culling, and premultiplied blending,
    /// with an exact bounded scalar tail matching <see cref="RenderScalar"/>.
    /// </summary>
    public static void RenderSimd(
        SlugGlyphCache cache,
        ReadOnlySpan<SlugGlyphInstance> instances,
        uint width,
        uint height,
        Span<uint> rgbaPixels,
        uint clearColor = 0u)
    {
        int total = checked((int)(width * height));
        rgbaPixels.Slice(0, total).Fill(clearColor);
        if (instances.IsEmpty || width == 0u || height == 0u)
        {
            return;
        }

        ReadOnlySpan<SlugGlyphHeader> headers = cache.Headers;
        ReadOnlySpan<SlugBand> bands = cache.Bands;
        ReadOnlySpan<uint> bandIndices = cache.BandIndices;
        ReadOnlySpan<SlugCurve> curves = cache.Curves;

        Vector128<float> laneOffsets = Vector128.Create(0.5f, 1.5f, 2.5f, 3.5f);
        float invW2 = 2f / width;
        float invH2 = 2f / height;
        Vector128<float> vInvW2 = Vector128.Create(invW2);
        Vector128<float> vOne = Vector128.Create(1f);
        Vector128<float> vEps = Vector128.Create(1.0e-5f);
        Vector128<float> vMinFoot = Vector128.Create(1.0e-6f);

        for (int instIdx = 0; instIdx < instances.Length; instIdx++)
        {
            ref readonly SlugGlyphInstance inst = ref instances[instIdx];
            ref readonly SlugGlyphHeader hdr = ref headers[(int)inst.GlyphIndex];
            Matrix4x4 invM = inst.InvTransform;

            // Compute conservative screen-space pixel bounding box from the 4 transformed corners.
            ComputeScreenBounds(in inst, width, height, out int minPx, out int minPy, out int maxPx, out int maxPy);
            if (minPx > maxPx || minPy > maxPy)
            {
                continue;
            }

            Vector128<float> m11 = Vector128.Create(invM.M11);
            Vector128<float> m12 = Vector128.Create(invM.M12);
            Vector128<float> m14 = Vector128.Create(invM.M14);
            Vector128<float> m21 = Vector128.Create(invM.M21);
            Vector128<float> m22 = Vector128.Create(invM.M22);
            Vector128<float> m24 = Vector128.Create(invM.M24);
            Vector128<float> m41 = Vector128.Create(invM.M41);
            Vector128<float> m42 = Vector128.Create(invM.M42);
            Vector128<float> m44 = Vector128.Create(invM.M44);

            Vector128<float> vBMinX = Vector128.Create(inst.BoundsMin.X);
            Vector128<float> vBMaxX = Vector128.Create(inst.BoundsMax.X);
            Vector128<float> vBMinY = Vector128.Create(inst.BoundsMin.Y);
            Vector128<float> vBMaxY = Vector128.Create(inst.BoundsMax.Y);

            for (int py = minPy; py <= maxPy; py++)
            {
                float cy = py + 0.5f;
                if (inst.ClipEnabled != 0u && (cy < inst.ClipRect.Y || cy > inst.ClipRect.W))
                {
                    continue;
                }

                float ndcY = 1f - cy * invH2;
                float ndcYNext = 1f - (cy + 1f) * invH2;
                Vector128<float> vNdcY = Vector128.Create(ndcY);
                Vector128<float> vNdcYNext = Vector128.Create(ndcYNext);

                int rowBase = py * (int)width;
                int px = minPx;
                int simdLimit = maxPx - 3;

                for (; px <= simdLimit; px += 4)
                {
                    Vector128<float> vPx = Vector128.Create((float)px) + laneOffsets;
                    Vector128<float> vNdcX = vPx * vInvW2 - vOne;
                    Vector128<float> vNdcXNext = (vPx + vOne) * vInvW2 - vOne;

                    // Unproject 4 pixel centers simultaneously with Vector128.
                    Vector128<float> w0 = vNdcX * m14 + vNdcY * m24 + m44;
                    Vector128<float> safeW0 = Vector128.ConditionalSelect(
                        Vector128.LessThan(Vector128.Abs(w0), vEps), vEps, w0);
                    Vector128<float> lx0 = (vNdcX * m11 + vNdcY * m21 + m41) / safeW0;
                    Vector128<float> ly0 = (vNdcX * m12 + vNdcY * m22 + m42) / safeW0;

                    Vector128<float> wDx = vNdcXNext * m14 + vNdcY * m24 + m44;
                    Vector128<float> safeWDx = Vector128.ConditionalSelect(
                        Vector128.LessThan(Vector128.Abs(wDx), vEps), vEps, wDx);
                    Vector128<float> dxx = (vNdcXNext * m11 + vNdcY * m21 + m41) / safeWDx - lx0;
                    Vector128<float> dxy = (vNdcXNext * m12 + vNdcY * m22 + m42) / safeWDx - ly0;

                    Vector128<float> wDy = vNdcX * m14 + vNdcYNext * m24 + m44;
                    Vector128<float> safeWDy = Vector128.ConditionalSelect(
                        Vector128.LessThan(Vector128.Abs(wDy), vEps), vEps, wDy);
                    Vector128<float> dyx = (vNdcX * m11 + vNdcYNext * m21 + m41) / safeWDy - lx0;
                    Vector128<float> dyy = (vNdcX * m12 + vNdcYNext * m22 + m42) / safeWDy - ly0;

                    Vector128<float> footX = Vector128.Max(vMinFoot, Vector128.Sqrt(dxx * dxx + dyx * dyx));
                    Vector128<float> footY = Vector128.Max(vMinFoot, Vector128.Sqrt(dxy * dxy + dyy * dyy));

                    // Vectorized AABB rejection across all 4 lanes at once.
                    Vector128<float> inside =
                        Vector128.GreaterThanOrEqual(lx0, vBMinX - footX) &
                        Vector128.LessThanOrEqual(lx0, vBMaxX + footX) &
                        Vector128.GreaterThanOrEqual(ly0, vBMinY - footY) &
                        Vector128.LessThanOrEqual(ly0, vBMaxY + footY);
                    uint insideMask = inside.ExtractMostSignificantBits();
                    if (insideMask == 0u)
                    {
                        continue;
                    }

                    for (int lane = 0; lane < 4; lane++)
                    {
                        if ((insideMask & (1u << lane)) == 0u)
                        {
                            continue;
                        }
                        float cx = px + lane + 0.5f;
                        if (inst.ClipEnabled != 0u && (cx < inst.ClipRect.X || cx > inst.ClipRect.Z))
                        {
                            continue;
                        }

                        var localPos = new Vector2(lx0.GetElement(lane), ly0.GetElement(lane));
                        var localDx = new Vector2(dxx.GetElement(lane), dxy.GetElement(lane));
                        var localDy = new Vector2(dyx.GetElement(lane), dyy.GetElement(lane));
                        var invFootprint = new Vector2(1f / footX.GetElement(lane), 1f / footY.GetElement(lane));
                        float rawCov = EvaluateInstanceCoverage(
                            localPos, localDx, localDy, invFootprint, in hdr, bands, bandIndices, curves, inst.SampleMode);
                        float coverage = FinalizeCoverage(rawCov, inst.Extra.X, inst.Flags, inst.Extra.Z);
                        if (coverage > 0f)
                        {
                            int pixelIdx = rowBase + px + lane;
                            Vector4 dst = UnpackRgba8(rgbaPixels[pixelIdx]);
                            float srcA = inst.Color.W * coverage;
                            float invA = 1f - srcA;
                            dst = new Vector4(
                                inst.Color.X * srcA + dst.X * invA,
                                inst.Color.Y * srcA + dst.Y * invA,
                                inst.Color.Z * srcA + dst.Z * invA,
                                srcA + dst.W * invA);
                            rgbaPixels[pixelIdx] = PackRgba8(dst);
                        }
                    }
                }

                // Bounded scalar tail (< 4 pixels)
                for (; px <= maxPx; px++)
                {
                    var centerPx = new Vector2(px + 0.5f, cy);
                    if (inst.ClipEnabled != 0u && (centerPx.X < inst.ClipRect.X || centerPx.X > inst.ClipRect.Z))
                    {
                        continue;
                    }

                    Vector2 localPos = UnprojectPixel(invM, centerPx, width, height);
                    Vector2 localDx = UnprojectPixel(invM, centerPx + new Vector2(1f, 0f), width, height) - localPos;
                    Vector2 localDy = UnprojectPixel(invM, centerPx + new Vector2(0f, 1f), width, height) - localPos;
                    float fx = MathF.Max(1.0e-6f, MathF.Sqrt(localDx.X * localDx.X + localDy.X * localDy.X));
                    float fy = MathF.Max(1.0e-6f, MathF.Sqrt(localDx.Y * localDx.Y + localDy.Y * localDy.Y));
                    if (localPos.X < inst.BoundsMin.X - fx || localPos.X > inst.BoundsMax.X + fx ||
                        localPos.Y < inst.BoundsMin.Y - fy || localPos.Y > inst.BoundsMax.Y + fy)
                    {
                        continue;
                    }

                    float rawCov = EvaluateInstanceCoverage(
                        localPos, localDx, localDy, new Vector2(1f / fx, 1f / fy), in hdr, bands, bandIndices, curves, inst.SampleMode);
                    float coverage = FinalizeCoverage(rawCov, inst.Extra.X, inst.Flags, inst.Extra.Z);
                    if (coverage > 0f)
                    {
                        int pixelIdx = rowBase + px;
                        Vector4 dst = UnpackRgba8(rgbaPixels[pixelIdx]);
                        float srcA = inst.Color.W * coverage;
                        float invA = 1f - srcA;
                        dst = new Vector4(
                            inst.Color.X * srcA + dst.X * invA,
                            inst.Color.Y * srcA + dst.Y * invA,
                            inst.Color.Z * srcA + dst.Z * invA,
                            srcA + dst.W * invA);
                        rgbaPixels[pixelIdx] = PackRgba8(dst);
                    }
                }
            }
        }
    }

    public static float EvaluateSinglePointCoverage(
        Vector2 localPos,
        Vector2 invFootprint,
        in SlugGlyphHeader hdr,
        ReadOnlySpan<SlugBand> bands,
        ReadOnlySpan<uint> bandIndices,
        ReadOnlySpan<SlugCurve> curves,
        bool aliased)
    {
        float extX = MathF.Max(hdr.BoundsMax.X - hdr.BoundsMin.X, 1.0e-5f);
        float extY = MathF.Max(hdr.BoundsMax.Y - hdr.BoundsMin.Y, 1.0e-5f);
        float footX = 1f / MathF.Max(invFootprint.X, 1.0e-6f);
        float footY = 1f / MathF.Max(invFootprint.Y, 1.0e-6f);

        float xCov = 0f;
        float xWgt = 0f;
        if (hdr.HBandCount > 0u)
        {
            float normY = Math.Clamp((localPos.Y - hdr.BoundsMin.Y) / extY, 0f, 0.999999f);
            uint hIdx = Math.Min(hdr.HBandCount - 1u, (uint)(normY * hdr.HBandCount));
            SlugBand hBand = bands[(int)(hdr.HBandOffset + hIdx)];
            float xCutoff = localPos.X - (aliased ? 0f : 0.5f * footX);
            for (uint i = 0u; i < hBand.CurveCount; i++)
            {
                uint cIdx = bandIndices[(int)(hBand.CurveOffset + i)];
                ref readonly SlugCurve c = ref curves[(int)cIdx];
                if (c.MaxBounds.X < xCutoff)
                {
                    break;
                }
                Vector2 res = EvalCurveRayX(
                    c.P0 - localPos, c.P1 - localPos, c.P2 - localPos, c.P3 - localPos,
                    c.CurveKind, invFootprint.X, 1f, aliased);
                xCov += res.X;
                xWgt = MathF.Max(xWgt, res.Y);
            }
        }

        if (aliased)
        {
            return ApplyFillRule(xCov, hdr.FillRule) >= 0.5f ? 1f : 0f;
        }

        float yCov = 0f;
        float yWgt = 0f;
        if (hdr.VBandCount > 0u)
        {
            float normX = Math.Clamp((localPos.X - hdr.BoundsMin.X) / extX, 0f, 0.999999f);
            uint vIdx = Math.Min(hdr.VBandCount - 1u, (uint)(normX * hdr.VBandCount));
            SlugBand vBand = bands[(int)(hdr.VBandOffset + vIdx)];
            float yCutoff = localPos.Y - 0.5f * footY;
            for (uint i = 0u; i < vBand.CurveCount; i++)
            {
                uint cIdx = bandIndices[(int)(vBand.CurveOffset + i)];
                ref readonly SlugCurve c = ref curves[(int)cIdx];
                if (c.MaxBounds.Y < yCutoff)
                {
                    break;
                }
                Vector2 d0 = c.P0 - localPos;
                Vector2 d1 = c.P1 - localPos;
                Vector2 d2 = c.P2 - localPos;
                Vector2 d3 = c.P3 - localPos;
                Vector2 res = EvalCurveRayX(
                    new Vector2(d0.Y, d0.X),
                    new Vector2(d1.Y, d1.X),
                    new Vector2(d2.Y, d2.X),
                    new Vector2(d3.Y, d3.X),
                    c.CurveKind, invFootprint.Y, -1f, false);
                yCov += res.X;
                yWgt = MathF.Max(yWgt, res.Y);
            }
        }

        float cx = ApplyFillRule(xCov, hdr.FillRule);
        float cy = ApplyFillRule(yCov, hdr.FillRule);
        float denom = MathF.Max(xWgt + yWgt, 1f / 65536f);
        float weighted = (cx * xWgt + cy * yWgt) / denom;
        return Math.Clamp(MathF.Max(weighted, MathF.Min(cx, cy)), 0f, 1f);
    }

    private static float EvaluateInstanceCoverage(
        Vector2 localPos,
        Vector2 localDx,
        Vector2 localDy,
        Vector2 invFootprint,
        in SlugGlyphHeader hdr,
        ReadOnlySpan<SlugBand> bands,
        ReadOnlySpan<uint> bandIndices,
        ReadOnlySpan<SlugCurve> curves,
        uint sampleMode)
    {
        if (sampleMode == (uint)SlugGlyphSampleMode.Aliased)
        {
            return EvaluateSinglePointCoverage(localPos, invFootprint, in hdr, bands, bandIndices, curves, aliased: true);
        }
        if (sampleMode == (uint)SlugGlyphSampleMode.Supersampled2x2)
        {
            Vector2 halfInv = invFootprint * 2f;
            Vector2 o0 = localDx * -0.375f + localDy * -0.125f;
            Vector2 o1 = localDx *  0.125f + localDy * -0.375f;
            Vector2 o2 = localDx *  0.375f + localDy *  0.125f;
            Vector2 o3 = localDx * -0.125f + localDy *  0.375f;
            return 0.25f * (
                EvaluateSinglePointCoverage(localPos + o0, halfInv, in hdr, bands, bandIndices, curves, aliased: false) +
                EvaluateSinglePointCoverage(localPos + o1, halfInv, in hdr, bands, bandIndices, curves, aliased: false) +
                EvaluateSinglePointCoverage(localPos + o2, halfInv, in hdr, bands, bandIndices, curves, aliased: false) +
                EvaluateSinglePointCoverage(localPos + o3, halfInv, in hdr, bands, bandIndices, curves, aliased: false));
        }
        return EvaluateSinglePointCoverage(localPos, invFootprint, in hdr, bands, bandIndices, curves, aliased: false);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector2 EvalCurveRayX(
        Vector2 q0, Vector2 q1, Vector2 q2, Vector2 q3,
        uint kind, float invPixelX, float dirSign, bool aliased)
    {
        float cov = 0f;
        float wgt = 0f;

        if (kind == SlugGlyphCache.CurveKindLine)
        {
            bool s0 = q0.Y > 0f;
            bool s1 = q1.Y > 0f;
            if (s0 != s1)
            {
                float denom = q1.Y - q0.Y;
                if (denom != 0f)
                {
                    float t = Math.Clamp(-q0.Y / denom, 0f, 1f);
                    float xCross = q0.X + (q1.X - q0.X) * t;
                    float dir = s1 ? dirSign : -dirSign;
                    if (aliased)
                    {
                        if (xCross > 0f) cov += dir;
                    }
                    else
                    {
                        cov += dir * Math.Clamp(xCross * invPixelX + 0.5f, 0f, 1f);
                        wgt = MathF.Max(wgt, MathF.Max(0f, 1f - MathF.Abs(xCross * invPixelX) * 2f));
                    }
                }
            }
            return new Vector2(cov, wgt);
        }

        if (kind == SlugGlyphCache.CurveKindQuad)
        {
            uint code = (q0.Y > 0f ? 1u : 0u) | (q1.Y > 0f ? 2u : 0u) | (q2.Y > 0f ? 4u : 0u);
            if (code == 0u || code == 7u)
            {
                return Vector2.Zero;
            }

            float a = q0.Y - 2f * q1.Y + q2.Y;
            float b = q0.Y - q1.Y;
            float c = q0.Y;
            float disc = b * b - a * c;
            if ((code == 2u || code == 5u) && disc < 0f)
            {
                return Vector2.Zero;
            }

            float sqrtD = MathF.Sqrt(MathF.Max(disc, 0f));
            float tDown;
            float tUp;
            if (MathF.Abs(a) < 1.0e-6f)
            {
                float lt = MathF.Abs(b) > 1.0e-7f ? Math.Clamp(c / (2f * b), 0f, 1f) : 0f;
                tDown = lt;
                tUp = lt;
            }
            else
            {
                tDown = Math.Clamp((b - sqrtD) / a, 0f, 1f);
                tUp = Math.Clamp((b + sqrtD) / a, 0f, 1f);
            }

            float ax = q0.X - 2f * q1.X + q2.X;
            float bx = q0.X - q1.X;
            float cx = q0.X;

            if (code is 1u or 2u or 3u or 5u)
            {
                float xd = (ax * tDown - 2f * bx) * tDown + cx;
                if (aliased)
                {
                    if (xd > 0f) cov -= dirSign;
                }
                else
                {
                    cov -= dirSign * Math.Clamp(xd * invPixelX + 0.5f, 0f, 1f);
                    wgt = MathF.Max(wgt, MathF.Max(0f, 1f - MathF.Abs(xd * invPixelX) * 2f));
                }
            }

            if (code is 2u or 4u or 5u or 6u)
            {
                float xu = (ax * tUp - 2f * bx) * tUp + cx;
                if (aliased)
                {
                    if (xu > 0f) cov += dirSign;
                }
                else
                {
                    cov += dirSign * Math.Clamp(xu * invPixelX + 0.5f, 0f, 1f);
                    wgt = MathF.Max(wgt, MathF.Max(0f, 1f - MathF.Abs(xu * invPixelX) * 2f));
                }
            }

            return new Vector2(cov, wgt);
        }

        if (kind == SlugGlyphCache.CurveKindCubic)
        {
            if ((q0.Y <= 0f && q1.Y <= 0f && q2.Y <= 0f && q3.Y <= 0f) ||
                (q0.Y > 0f && q1.Y > 0f && q2.Y > 0f && q3.Y > 0f))
            {
                return Vector2.Zero;
            }

            Vector4 ky = new(q0.Y, q1.Y, q2.Y, q3.Y);
            Vector4 kx = new(q0.X, q1.X, q2.X, q3.X);
            Vector2 turns = CubicTurns(ky);
            float startT = 0f;
            bool startBelow = q0.Y <= 0f;
            for (uint part = 0u; part < 3u; part++)
            {
                bool isLast = part == 2u;
                float endT = isLast ? 1f : (part == 1u ? turns.Y : turns.X);
                if (endT <= startT)
                {
                    continue;
                }
                bool endBelow = isLast ? (q3.Y <= 0f) : (CubicValue(ky, endT) <= 0f);
                if (startBelow != endBelow)
                {
                    float t = CubicRootBetween(ky, startT, endT, startBelow);
                    if (startT == 0f && q0.Y == 0f) t = 0f;
                    else if (isLast && q3.Y == 0f) t = 1f;
                    float xc = CubicValue(kx, t);
                    float dir = startBelow ? dirSign : -dirSign;
                    if (aliased)
                    {
                        if (xc > 0f) cov += dir;
                    }
                    else
                    {
                        cov += dir * Math.Clamp(xc * invPixelX + 0.5f, 0f, 1f);
                        wgt = MathF.Max(wgt, MathF.Max(0f, 1f - MathF.Abs(xc * invPixelX) * 2f));
                    }
                }
                startT = endT;
                startBelow = endBelow;
            }
        }

        return new Vector2(cov, wgt);
    }

    private static float CubicValue(Vector4 k, float t)
    {
        float s = 1f - t;
        return ((k.X * s + 3f * k.Y * t) * s + 3f * k.Z * t * t) * s + k.W * t * t * t;
    }

    private static Vector2 CubicTurns(Vector4 k)
    {
        float d0 = k.Y - k.X;
        float d1 = k.Z - k.Y;
        float d2 = k.W - k.Z;
        float disc = d1 * d1 - d0 * d2;
        if (disc <= 0f)
        {
            return Vector2.Zero;
        }
        float q = -(d1 + (d1 >= 0f ? 1f : -1f) * MathF.Sqrt(disc));
        float t0 = q * d2 > 0f ? q / (q + d2) : 0f;
        float t1 = q * d0 > 0f ? d0 / (d0 + q) : 0f;
        return new Vector2(MathF.Min(t0, t1), MathF.Max(t0, t1));
    }

    private static float CubicRootBetween(Vector4 k, float start, float end, bool rising)
    {
        float low = start;
        float high = end;
        float t = 0.5f * (start + end);
        for (uint step = 0u; step < CubicRootSteps; step++)
        {
            float val = CubicValue(k, t);
            bool before = (val <= 0f) == rising;
            if (before) low = t;
            else high = t;
            float s = 1f - t;
            float slope = 3f * ((k.Y - k.X) * s * s + 2f * (k.Z - k.Y) * s * t + (k.W - k.Z) * t * t);
            float next = slope != 0f ? t - val / slope : -1f;
            t = slope != 0f && next >= low && next <= high ? next : 0.5f * (low + high);
        }
        return t;
    }

    private static float ApplyFillRule(float rawCov, uint fillRule)
    {
        if (fillRule == 1u)
        {
            float a = MathF.Abs(rawCov);
            float m = a - 2f * MathF.Floor(a * 0.5f);
            return Math.Clamp(1f - MathF.Abs(1f - m), 0f, 1f);
        }
        return Math.Clamp(MathF.Abs(rawCov), 0f, 1f);
    }

    private static float FinalizeCoverage(float rawCov, float coverageGamma, uint flags, float stemBoost)
    {
        float cov = Math.Clamp(rawCov, 0f, 1f);
        if ((flags & 1u) != 0u && stemBoost > 0f)
        {
            float boosted = MathF.Sqrt(cov);
            cov = cov + (boosted - cov) * Math.Clamp(stemBoost, 0f, 1f);
        }
        if (coverageGamma < 0f)
        {
            float encoding = -coverageGamma;
            float exponent = encoding > 13.5f ? 0.5f + (encoding - 14f) / 32f : 1f / (1f + (encoding - 1f) / 10f);
            float bg = MathF.Pow(Math.Clamp(1f - cov, 0f, 1f), exponent);
            cov = (255f - MathF.Floor(bg * 255f + 0.5f)) / 255f;
        }
        else if (coverageGamma > 0f && coverageGamma != 1f)
        {
            cov = MathF.Pow(cov, coverageGamma);
        }
        return Math.Clamp(cov, 0f, 1f);
    }

    private static Vector2 UnprojectPixel(in Matrix4x4 invMvp, Vector2 screenPx, uint width, uint height)
    {
        float ndcX = (screenPx.X / width) * 2f - 1f;
        float ndcY = 1f - (screenPx.Y / height) * 2f;
        Vector4 p = Vector4.Transform(new Vector4(ndcX, ndcY, 0f, 1f), invMvp);
        float w = MathF.Abs(p.W) < 1.0e-5f ? 1.0e-5f : p.W;
        return new Vector2(p.X / w, p.Y / w);
    }

    private static void ComputeScreenBounds(
        in SlugGlyphInstance inst,
        uint width,
        uint height,
        out int minPx,
        out int minPy,
        out int maxPx,
        out int maxPy)
    {
        // Recover forward homography from InvTransform? Use conservative full-viewport fallback
        // if non-invertible, otherwise project the 4 glyph corners to pixel coordinates.
        minPx = 0;
        minPy = 0;
        maxPx = (int)width - 1;
        maxPy = (int)height - 1;

        Matrix4x4 invH = inst.InvTransform;
        Matrix4x4 forwardH = SlugGlyphCache.ComputePlanarInverseHomography(in invH);
        if (forwardH == Matrix4x4.Identity && invH != Matrix4x4.Identity)
        {
            return;
        }

        Span<Vector2> corners = stackalloc Vector2[4]
        {
            inst.BoundsMin,
            new Vector2(inst.BoundsMax.X, inst.BoundsMin.Y),
            new Vector2(inst.BoundsMin.X, inst.BoundsMax.Y),
            inst.BoundsMax
        };

        float xLo = float.MaxValue, yLo = float.MaxValue;
        float xHi = float.MinValue, yHi = float.MinValue;
        for (int c = 0; c < 4; c++)
        {
            Vector4 hp = Vector4.Transform(new Vector4(corners[c].X, corners[c].Y, 0f, 1f), forwardH);
            if (hp.W <= 1.0e-4f || !float.IsFinite(hp.W))
            {
                return;
            }
            float sx = (hp.X / hp.W * 0.5f + 0.5f) * width;
            float sy = (0.5f - hp.Y / hp.W * 0.5f) * height;
            xLo = MathF.Min(xLo, sx);
            yLo = MathF.Min(yLo, sy);
            xHi = MathF.Max(xHi, sx);
            yHi = MathF.Max(yHi, sy);
        }

        minPx = Math.Clamp((int)MathF.Floor(xLo) - 2, 0, (int)width - 1);
        minPy = Math.Clamp((int)MathF.Floor(yLo) - 2, 0, (int)height - 1);
        maxPx = Math.Clamp((int)MathF.Ceiling(xHi) + 2, 0, (int)width - 1);
        maxPy = Math.Clamp((int)MathF.Ceiling(yHi) + 2, 0, (int)height - 1);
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
