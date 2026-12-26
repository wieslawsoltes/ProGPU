using System;
using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace ProGPU.Text;

public unsafe partial class GlyphAtlas
{
    private static readonly Vector128<float> s_simdLaneIndices128 =
        Vector128.Create(0F, 1F, 2F, 3F);

    private static readonly Vector256<float> s_simdLaneIndices256 =
        Vector256.Create(0F, 1F, 2F, 3F, 4F, 5F, 6F, 7F);

    internal static byte[] RasterizeGlyphCoverageCpu(
        ReadOnlySpan<GpuSegment> segments,
        GpuGlyphRecord record,
        int xStart,
        int yStart,
        float scale,
        float subpixelX,
        uint width,
        uint height,
        bool useSimd)
    {
        byte[] coverage = new byte[checked((int)(width * height))];
        bool useIntrinsicSimd = useSimd &&
            Vector128.IsHardwareAccelerated;
        if (!useIntrinsicSimd)
        {
            RasterizeGlyphCoverageScalar(
                segments,
                record,
                xStart,
                yStart,
                scale,
                subpixelX,
                width,
                height,
                coverage);
            return coverage;
        }

        int maximumCrossingsPerScanline =
            checked((int)record.SegmentCount * 3);
        int maximumCrossings = checked(maximumCrossingsPerScanline * 8);
        float[] crossingArray =
            ArrayPool<float>.Shared.Rent(Math.Max(maximumCrossings, 1));
        try
        {
            float inverseScale = 1f / scale;
            float glyphSampleStep = 0.125f * inverseScale;
            Vector256<float> sampleOffsets256 = default;
            Vector128<float> sampleOffsetsLow128 = default;
            Vector128<float> sampleOffsetsHigh128 = default;
            if (Vector256.IsHardwareAccelerated)
            {
                sampleOffsets256 = s_simdLaneIndices256 *
                    Vector256.Create(glyphSampleStep);
            }
            else
            {
                sampleOffsetsLow128 = s_simdLaneIndices128 *
                    Vector128.Create(glyphSampleStep);
                sampleOffsetsHigh128 = sampleOffsetsLow128 +
                    Vector128.Create(4F * glyphSampleStep);
            }
            Span<int> positiveCrossingCounts = stackalloc int[8];
            Span<int> negativeCrossingStarts = stackalloc int[8];
            ref float crossingArrayStart = ref System.Runtime.InteropServices
                .MemoryMarshal.GetArrayDataReference(crossingArray);
            for (uint y = 0; y < height; y++)
            {
                float pixelY = yStart + y;
                Span<byte> coveredRow = coverage.AsSpan(
                    checked((int)(y * width)),
                    checked((int)width));
                for (uint sampleY = 0; sampleY < 8; sampleY++)
                {
                    int sampleIndex = checked((int)sampleY);
                    int scanlineStart = checked(
                        sampleIndex * maximumCrossingsPerScanline);
                    float glyphY = -(
                        pixelY + 0.0625f + sampleY * 0.125f) * inverseScale;
                    CollectGlyphCrossingsCpu(
                        glyphY,
                        record,
                        segments,
                        crossingArray.AsSpan(
                            scanlineStart,
                            maximumCrossingsPerScanline),
                        out positiveCrossingCounts[sampleIndex],
                        out int negativeCrossingStart);
                    negativeCrossingStarts[sampleIndex] = checked(
                        scanlineStart + negativeCrossingStart);
                }

                for (uint x = 0; x < width; x++)
                {
                    float firstGlyphX = (
                        xStart + x + 0.0625f - subpixelX) * inverseScale;
                    uint coveredSamples = 0;
                    if (Vector256.IsHardwareAccelerated)
                    {
                        Vector256<float> sampleXs =
                            Vector256.Create(firstGlyphX) + sampleOffsets256;
                        for (int sampleY = 0; sampleY < 8; sampleY++)
                        {
                            int scanlineStart = checked(
                                sampleY * maximumCrossingsPerScanline);
                            coveredSamples += CountCoveredSamplesSimd256(
                                sampleXs,
                                ref crossingArrayStart,
                                scanlineStart,
                                positiveCrossingCounts[sampleY],
                                negativeCrossingStarts[sampleY],
                                scanlineStart +
                                    maximumCrossingsPerScanline -
                                    negativeCrossingStarts[sampleY]);
                        }
                    }
                    else
                    {
                        Vector128<float> firstSample =
                            Vector128.Create(firstGlyphX);
                        Vector128<float> samplesLow =
                            firstSample + sampleOffsetsLow128;
                        Vector128<float> samplesHigh =
                            firstSample + sampleOffsetsHigh128;
                        for (int sampleY = 0; sampleY < 8; sampleY++)
                        {
                            int scanlineStart = checked(
                                sampleY * maximumCrossingsPerScanline);
                            coveredSamples += CountCoveredSamplesSimd128(
                                samplesLow,
                                samplesHigh,
                                ref crossingArrayStart,
                                scanlineStart,
                                positiveCrossingCounts[sampleY],
                                negativeCrossingStarts[sampleY],
                                scanlineStart +
                                    maximumCrossingsPerScanline -
                                    negativeCrossingStarts[sampleY]);
                        }
                    }

                    coveredRow[checked((int)x)] = CoverageFromSampleCount(
                        checked((byte)coveredSamples));
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(crossingArray);
        }

        return coverage;
    }

    private static uint CountCoveredSamplesSimd256(
        Vector256<float> sampleXs,
        ref float crossings,
        int positiveCrossingStart,
        int positiveCrossingCount,
        int negativeCrossingStart,
        int negativeCrossingCount)
    {
        Vector256<int> windings = Vector256<int>.Zero;
        int positiveCrossingEnd = checked(
            positiveCrossingStart + positiveCrossingCount);
        for (int index = positiveCrossingStart;
             index < positiveCrossingEnd;
             index++)
        {
            float crossingX = Unsafe.Add(ref crossings, index);
            Vector256<int> mask = Vector256.LessThan(
                sampleXs,
                Vector256.Create(crossingX)).AsInt32();
            windings -= mask;
        }
        int negativeCrossingEnd = checked(
            negativeCrossingStart + negativeCrossingCount);
        for (int index = negativeCrossingStart;
             index < negativeCrossingEnd;
             index++)
        {
            float crossingX = Unsafe.Add(ref crossings, index);
            Vector256<int> mask = Vector256.LessThan(
                sampleXs,
                Vector256.Create(crossingX)).AsInt32();
            windings += mask;
        }

        uint zeroMask = Vector256.ExtractMostSignificantBits(
            Vector256.Equals(windings, Vector256<int>.Zero));
        return 8U - (uint)BitOperations.PopCount(zeroMask);
    }

    private static uint CountCoveredSamplesSimd128(
        Vector128<float> samplesLow,
        Vector128<float> samplesHigh,
        ref float crossings,
        int positiveCrossingStart,
        int positiveCrossingCount,
        int negativeCrossingStart,
        int negativeCrossingCount)
    {
        Vector128<int> windingsLow = Vector128<int>.Zero;
        Vector128<int> windingsHigh = Vector128<int>.Zero;
        int positiveCrossingEnd = checked(
            positiveCrossingStart + positiveCrossingCount);
        for (int index = positiveCrossingStart;
             index < positiveCrossingEnd;
             index++)
        {
            float crossingX = Unsafe.Add(ref crossings, index);
            Vector128<int> lowMask = Vector128.LessThan(
                samplesLow,
                Vector128.Create(crossingX)).AsInt32();
            Vector128<int> highMask = Vector128.LessThan(
                samplesHigh,
                Vector128.Create(crossingX)).AsInt32();
            windingsLow -= lowMask;
            windingsHigh -= highMask;
        }
        int negativeCrossingEnd = checked(
            negativeCrossingStart + negativeCrossingCount);
        for (int index = negativeCrossingStart;
             index < negativeCrossingEnd;
             index++)
        {
            float crossingX = Unsafe.Add(ref crossings, index);
            Vector128<int> lowMask = Vector128.LessThan(
                samplesLow,
                Vector128.Create(crossingX)).AsInt32();
            Vector128<int> highMask = Vector128.LessThan(
                samplesHigh,
                Vector128.Create(crossingX)).AsInt32();
            windingsLow += lowMask;
            windingsHigh += highMask;
        }

        uint lowZeroMask = Vector128.ExtractMostSignificantBits(
            Vector128.Equals(windingsLow, Vector128<int>.Zero));
        uint highZeroMask = Vector128.ExtractMostSignificantBits(
            Vector128.Equals(windingsHigh, Vector128<int>.Zero));
        return 8U - (uint)BitOperations.PopCount(
            lowZeroMask | (highZeroMask << 4));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte CoverageFromSampleCount(byte coveredSamples)
    {
        // Positive round-away-from-zero for coveredSamples * 255 / 64.
        // The integer form is bit-identical for the bounded [0, 64] domain.
        return (byte)((coveredSamples * 255U + 32U) >> 6);
    }

    private static void CollectGlyphCrossingsCpu(
        float sampleY,
        GpuGlyphRecord record,
        ReadOnlySpan<GpuSegment> segments,
        Span<float> crossings,
        out int positiveCrossingCount,
        out int negativeCrossingStart)
    {
        positiveCrossingCount = 0;
        negativeCrossingStart = crossings.Length;
        uint end = checked(record.StartSegment + record.SegmentCount);
        for (uint index = record.StartSegment; index < end; index++)
        {
            GpuSegment segment = segments[checked((int)index)];
            Vector2 a = segment.P0;
            Vector2 b = segment.P1;
            if (segment.SegmentType == 0U)
            {
                if (a.Y <= sampleY && b.Y > sampleY)
                {
                    float t = (sampleY - a.Y) / (b.Y - a.Y);
                    crossings[positiveCrossingCount++] =
                        a.X + t * (b.X - a.X);
                }
                else if (a.Y > sampleY && b.Y <= sampleY)
                {
                    float t = (sampleY - a.Y) / (b.Y - a.Y);
                    crossings[--negativeCrossingStart] =
                        a.X + t * (b.X - a.X);
                }
                continue;
            }

            Vector2 c = segment.P2;
            if (segment.SegmentType == 1U)
            {
                int rootCount = SolveQuadraticCpu(
                    a.Y - 2f * b.Y + c.Y,
                    2f * (b.Y - a.Y),
                    a.Y - sampleY,
                    out float root0,
                    out float root1);
                for (int rootIndex = 0; rootIndex < rootCount; rootIndex++)
                {
                    float t = rootIndex == 0 ? root0 : root1;
                    if (t < -0.01f || t > 1.01f)
                    {
                        continue;
                    }
                    float evaluatedT = Math.Clamp(t, 0.00001f, 0.99999f);
                    float derivativeY =
                        2f * (1f - evaluatedT) * (b.Y - a.Y) +
                        2f * evaluatedT * (c.Y - b.Y);
                    if (!IsWindingRootValid(
                            t, derivativeY, sampleY, a.Y, c.Y))
                    {
                        continue;
                    }
                    float clampedT = Math.Clamp(t, 0f, 1f);
                    float oneMinusT = 1f - clampedT;
                    float crossingX =
                        oneMinusT * oneMinusT * a.X +
                        2f * oneMinusT * clampedT * b.X +
                        clampedT * clampedT * c.X;
                    int direction = derivativeY > 0f
                        ? 1
                        : derivativeY < 0f ? -1 : 0;
                    if (direction != 0)
                    {
                        AddGlyphCrossing(
                            crossingX,
                            direction,
                            crossings,
                            ref positiveCrossingCount,
                            ref negativeCrossingStart);
                    }
                }
                continue;
            }

            int cubicCrossingCount = CubicRowCrossingsCpu(
                a, b, c, segment.P3, sampleY, out Vector3 cubicCrossings, out int cubicDirections);
            for (int crossingIndex = 0; crossingIndex < cubicCrossingCount; crossingIndex++)
            {
                AddGlyphCrossing(
                    cubicCrossings[crossingIndex],
                    (cubicDirections >> crossingIndex & 1) != 0 ? 1 : -1,
                    crossings,
                    ref positiveCrossingCount,
                    ref negativeCrossingStart);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void AddGlyphCrossing(
        float crossingX,
        int direction,
        Span<float> crossings,
        ref int positiveCrossingCount,
        ref int negativeCrossingStart)
    {
        if (direction > 0)
        {
            crossings[positiveCrossingCount++] = crossingX;
        }
        else
        {
            crossings[--negativeCrossingStart] = crossingX;
        }
    }

    private static void RasterizeGlyphCoverageScalar(
        ReadOnlySpan<GpuSegment> segments,
        GpuGlyphRecord record,
        int xStart,
        int yStart,
        float scale,
        float subpixelX,
        uint width,
        uint height,
        Span<byte> coverage)
    {
        for (uint y = 0; y < height; y++)
        {
            for (uint x = 0; x < width; x++)
            {
                uint coveredSamples = 0;
                float pixelX = xStart + x;
                float pixelY = yStart + y;
                for (uint sampleY = 0; sampleY < 8; sampleY++)
                {
                    float glyphY = -(
                        pixelY + 0.0625f + sampleY * 0.125f) / scale;
                    for (uint sampleX = 0; sampleX < 8; sampleX++)
                    {
                        float glyphX = (
                            pixelX + 0.0625f + sampleX * 0.125f -
                            subpixelX) / scale;
                        if (GlyphWindingCpu(
                                glyphX,
                                glyphY,
                                record,
                                segments) != 0)
                        {
                            coveredSamples++;
                        }
                    }
                }

                uint value = (uint)MathF.Round(
                    coveredSamples * 3.984375f,
                    MidpointRounding.AwayFromZero);
                coverage[checked((int)(y * width + x))] =
                    (byte)Math.Min(value, 255U);
            }
        }
    }

    private static int GlyphWindingCpu(
        float sampleX,
        float sampleY,
        GpuGlyphRecord record,
        ReadOnlySpan<GpuSegment> segments)
    {
        int winding = 0;
        uint end = checked(record.StartSegment + record.SegmentCount);
        for (uint index = record.StartSegment; index < end; index++)
        {
            GpuSegment segment = segments[checked((int)index)];
            Vector2 a = segment.P0;
            Vector2 b = segment.P1;
            if (segment.SegmentType == 0U)
            {
                if (a.Y == b.Y)
                {
                    continue;
                }

                if (a.Y <= sampleY && b.Y > sampleY)
                {
                    float t = (sampleY - a.Y) / (b.Y - a.Y);
                    float crossingX = a.X + t * (b.X - a.X);
                    winding += sampleX < crossingX ? 1 : 0;
                }
                else if (a.Y > sampleY && b.Y <= sampleY)
                {
                    float t = (sampleY - a.Y) / (b.Y - a.Y);
                    float crossingX = a.X + t * (b.X - a.X);
                    winding -= sampleX < crossingX ? 1 : 0;
                }
                continue;
            }

            Vector2 c = segment.P2;
            if (segment.SegmentType == 1U)
            {
                int rootCount = SolveQuadraticCpu(
                    a.Y - 2f * b.Y + c.Y,
                    2f * (b.Y - a.Y),
                    a.Y - sampleY,
                    out float quadraticRoot0,
                    out float quadraticRoot1);
                for (int rootIndex = 0; rootIndex < rootCount; rootIndex++)
                {
                    float t = rootIndex == 0
                        ? quadraticRoot0
                        : quadraticRoot1;
                    if (t < -0.01f || t > 1.01f)
                    {
                        continue;
                    }
                    float evaluatedT = Math.Clamp(t, 0.00001f, 0.99999f);
                    float derivativeY =
                        2f * (1f - evaluatedT) * (b.Y - a.Y) +
                        2f * evaluatedT * (c.Y - b.Y);
                    if (!IsWindingRootValid(
                            t,
                            derivativeY,
                            sampleY,
                            a.Y,
                            c.Y))
                    {
                        continue;
                    }
                    float clampedT = Math.Clamp(t, 0f, 1f);
                    float oneMinusT = 1f - clampedT;
                    float crossingX =
                        oneMinusT * oneMinusT * a.X +
                        2f * oneMinusT * clampedT * b.X +
                        clampedT * clampedT * c.X;
                    winding += sampleX < crossingX
                        ? derivativeY > 0f ? 1 : derivativeY < 0f ? -1 : 0
                        : 0;
                }
                continue;
            }

            int cubicCrossingCount = CubicRowCrossingsCpu(
                a, b, c, segment.P3, sampleY, out Vector3 cubicCrossings, out int cubicDirections);
            for (int crossingIndex = 0; crossingIndex < cubicCrossingCount; crossingIndex++)
            {
                if (sampleX < cubicCrossings[crossingIndex])
                {
                    winding += (cubicDirections >> crossingIndex & 1) != 0 ? 1 : -1;
                }
            }
        }

        return winding;
    }

    private static int SolveQuadraticCpu(
        float a,
        float b,
        float c,
        out float root0,
        out float root1)
    {
        root0 = 0f;
        root1 = 0f;
        if (MathF.Abs(a) < 0.00001f)
        {
            if (MathF.Abs(b) <= 0.00001f)
            {
                return 0;
            }
            root0 = -c / b;
            return 1;
        }

        float discriminant = b * b - 4f * a * c;
        if (discriminant == 0f)
        {
            root0 = -b / (2f * a);
            return 1;
        }
        if (discriminant <= 0f)
        {
            return 0;
        }
        float root = MathF.Sqrt(discriminant);
        root0 = (-b - root) / (2f * a);
        root1 = (-b + root) / (2f * a);
        return 2;
    }

    private const int CurveRootSteps = 8;

    // A cubic crosses the sample row where the cubic with these Bernstein values of y - sampleY
    // is zero. Closed-form roots lose the crossings of nearly straight curves to rounding, which
    // leaves a row's winding open and draws a line across the glyph. The curve is split where it
    // turns in y instead: whether a part crosses the row follows from the side of its two ends
    // alone, neighbouring parts share an end, and the ends of the curve are compared as those of
    // a line are (upward [0,1), downward (0,1]). The crossings of a closed contour therefore
    // cancel whatever the rounding is. Bit i of directions is set when crossing i goes upward.
    private static int CubicRowCrossingsCpu(
        Vector2 a,
        Vector2 b,
        Vector2 c,
        Vector2 d,
        float sampleY,
        out Vector3 crossings,
        out int directions)
    {
        crossings = default;
        directions = 0;
        var ky = new Vector4(a.Y - sampleY, b.Y - sampleY, c.Y - sampleY, d.Y - sampleY);
        if ((ky.X < 0f && ky.Y < 0f && ky.Z < 0f && ky.W < 0f) ||
            (ky.X > 0f && ky.Y > 0f && ky.Z > 0f && ky.W > 0f))
        {
            return 0;
        }
        var kx = new Vector4(a.X, b.X, c.X, d.X);
        CubicTurnsCpu(ky, out float firstTurn, out float secondTurn);
        int count = 0;
        float start = 0f;
        bool startBelow = a.Y <= sampleY;
        for (int part = 0; part < 3; part++)
        {
            bool isLast = part == 2;
            float end = isLast ? 1f : part == 1 ? secondTurn : firstTurn;
            if (end <= start)
            {
                continue;
            }
            bool endBelow = isLast ? d.Y <= sampleY : CubicValueCpu(ky, end) <= 0f;
            if (startBelow != endBelow)
            {
                // An end of the curve that lies on the row is the crossing itself, as for a line.
                float t = start == 0f && ky.X == 0f
                    ? 0f
                    : isLast && ky.W == 0f
                        ? 1f
                        : CubicRootBetweenCpu(ky, start, end, startBelow);
                crossings[count] = CubicValueCpu(kx, t);
                if (startBelow)
                {
                    directions |= 1 << count;
                }
                count++;
            }
            start = end;
            startBelow = endBelow;
        }
        return count;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float CubicValueCpu(Vector4 k, float t)
    {
        float s = 1f - t;
        return ((k.X * s + 3f * k.Y * t) * s + 3f * k.Z * t * t) * s + k.W * t * t * t;
    }

    // The parameters where the cubic turns, in order. One that is absent is 0.
    private static void CubicTurnsCpu(Vector4 k, out float first, out float second)
    {
        first = 0f;
        second = 0f;
        float d0 = k.Y - k.X;
        float d1 = k.Z - k.Y;
        float d2 = k.W - k.Z;
        float discriminant = d1 * d1 - d0 * d2;
        if (discriminant <= 0f)
        {
            return;
        }
        // Roots of d0 (1-t)^2 + 2 d1 t (1-t) + d2 t^2 as t / (1-t), without cancellation.
        float q = -(d1 + (d1 >= 0f ? 1f : -1f) * MathF.Sqrt(discriminant));
        float x = q * d2 > 0f ? q / (q + d2) : 0f;
        float y = q * d0 > 0f ? d0 / (d0 + q) : 0f;
        first = MathF.Min(x, y);
        second = MathF.Max(x, y);
    }

    // The crossing between two parameters whose values lie on different sides of zero.
    private static float CubicRootBetweenCpu(Vector4 k, float start, float end, bool rising)
    {
        float low = start;
        float high = end;
        float t = 0.5f * (start + end);
        for (int step = 0; step < CurveRootSteps; step++)
        {
            float value = CubicValueCpu(k, t);
            if ((value <= 0f) == rising)
            {
                low = t;
            }
            else
            {
                high = t;
            }
            float s = 1f - t;
            float slope = 3f * ((k.Y - k.X) * s * s + 2f * (k.Z - k.Y) * s * t + (k.W - k.Z) * t * t);
            float next = t - value / (slope == 0f ? 1f : slope);
            t = slope != 0f && next >= low && next <= high ? next : 0.5f * (low + high);
        }
        return t;
    }

    private static bool IsWindingRootValid(
        float t,
        float derivativeY,
        float sampleY,
        float startY,
        float endY)
    {
        if (t < 0.005f)
        {
            return derivativeY > 0f
                ? sampleY >= startY
                : derivativeY < 0f && sampleY < startY;
        }
        if (t > 0.995f)
        {
            return derivativeY > 0f
                ? sampleY < endY
                : derivativeY < 0f && sampleY >= endY;
        }
        return true;
    }
}
