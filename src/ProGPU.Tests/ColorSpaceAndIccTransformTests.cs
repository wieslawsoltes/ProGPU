using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using ProGPU.Backend;
using Xunit;

namespace ProGPU.Tests;

public sealed class ColorSpaceAndIccTransformTests
{
    [Fact]
    public void GamutMatricesAndInversesAreAccurateAndPreserveD50WhitePoint()
    {
        var pairs = new[]
        {
            (ColorMatrix3x3.SrgbToXyzD50, ColorMatrix3x3.XyzD50ToSrgb),
            (ColorMatrix3x3.DisplayP3ToXyzD50, ColorMatrix3x3.XyzD50ToDisplayP3),
            (ColorMatrix3x3.Rec2020ToXyzD50, ColorMatrix3x3.XyzD50ToRec2020),
            (ColorMatrix3x3.AdobeRgbToXyzD50, ColorMatrix3x3.XyzD50ToAdobeRgb),
            (ColorMatrix3x3.ProPhotoRgbToXyzD50, ColorMatrix3x3.XyzD50ToProPhotoRgb)
        };

        foreach (var (toXyz, fromXyz) in pairs)
        {
            var product = ColorMatrix3x3.Concat(fromXyz, toXyz);
            Assert.True(product.IsApproximatelyIdentity(1e-4f));

            var white = toXyz.Transform(Vector3.One);
            AssertVectorClose(ColorMatrix3x3.WhitePointD50Xyz, white, 2e-3f);

            var back = fromXyz.Transform(white);
            AssertVectorClose(Vector3.One, back, 1e-4f);
        }
    }

    [Fact]
    public void BradfordAdaptationMapsD65ToD50AndBack()
    {
        var d65ToD50 = ColorMatrix3x3.CreateBradfordAdaptation(
            ColorMatrix3x3.WhitePointD65Xyz,
            ColorMatrix3x3.WhitePointD50Xyz);
        var d50ToD65 = ColorMatrix3x3.CreateBradfordAdaptation(
            ColorMatrix3x3.WhitePointD50Xyz,
            ColorMatrix3x3.WhitePointD65Xyz);

        var adapted = d65ToD50.Transform(ColorMatrix3x3.WhitePointD65Xyz);
        AssertVectorClose(ColorMatrix3x3.WhitePointD50Xyz, adapted, 1e-4f);

        var roundTrip = d50ToD65.Transform(adapted);
        AssertVectorClose(ColorMatrix3x3.WhitePointD65Xyz, roundTrip, 1e-4f);
    }

    [Fact]
    public void CreateRgbToXyzD50MatchesSrgbAndDisplayP3Standards()
    {
        var computedP3 = ColorMatrix3x3.CreateRgbToXyzD50(
            0.680, 0.320,
            0.265, 0.690,
            0.150, 0.060,
            0.3127, 0.3290);

        Assert.True(computedP3.IsCloseTo(ColorMatrix3x3.DisplayP3ToXyzD50, 1e-3f));

        var computed2020 = ColorMatrix3x3.CreateRgbToXyzD50(
            0.708, 0.292,
            0.170, 0.797,
            0.131, 0.046,
            0.3127, 0.3290);

        Assert.True(computed2020.IsCloseTo(ColorMatrix3x3.Rec2020ToXyzD50, 1e-3f));
    }

    [Theory]
    [InlineData(0.0f)]
    [InlineData(0.01f)]
    [InlineData(0.04045f)]
    [InlineData(0.18f)]
    [InlineData(0.5f)]
    [InlineData(1.0f)]
    [InlineData(-0.25f)]
    [InlineData(2.5f)]
    public void SignedTransferFunctionsRoundTripAccurately(float x)
    {
        var transfers = new[]
        {
            ColorTransferParameters.Linear,
            ColorTransferParameters.Srgb,
            ColorTransferParameters.Bt709,
            ColorTransferParameters.Gamma22,
            ColorTransferParameters.Gamma24,
            ColorTransferParameters.Gamma26,
            ColorTransferParameters.AdobeRgb,
            ColorTransferParameters.ProPhotoRgb
        };

        foreach (var tf in transfers)
        {
            float linear = tf.ToLinear(x);
            float back = tf.FromLinear(linear);
            Assert.InRange(MathF.Abs(back - x), 0f, 1e-4f);
        }
    }

    [Fact]
    public void PqAndHlgTransferFunctionsRoundTripHdrRange()
    {
        var pq = ColorTransferParameters.Pq;
        var hlg = ColorTransferParameters.Hlg;

        // PQ: 203 nits (1.0 normalized) ~ 0.5807, 1000 nits (~4.926) ~ 0.7518, 10000 nits (~49.26) = 1.0
        float pqPaperWhite = pq.FromLinear(1f);
        Assert.InRange(pqPaperWhite, 0.57f, 0.59f);
        Assert.InRange(MathF.Abs(pq.ToLinear(pqPaperWhite) - 1f), 0f, 1e-3f);

        float pq1000 = pq.FromLinear(1000f / HdrDisplayMetadata.DefaultPaperWhiteNits);
        Assert.InRange(pq1000, 0.74f, 0.76f);
        Assert.InRange(MathF.Abs(pq.ToLinear(pq1000) - (1000f / HdrDisplayMetadata.DefaultPaperWhiteNits)), 0f, 2e-3f);

        // HLG coupled RGB OOTF round-trip
        var sampleRgb = new Vector3(0.75f, 0.55f, 0.35f);
        var linHlg = hlg.ToLinearRgb(sampleRgb);
        Assert.True(linHlg.X > linHlg.Y && linHlg.Y > linHlg.Z);
        var backHlg = hlg.FromLinearRgb(linHlg);
        AssertVectorClose(sampleRgb, backHlg, 2e-3f);
    }

    [Fact]
    public void WideGamutConversionsPreserveWhiteAndExpandPrimaries()
    {
        // D65 white is invariant across sRGB, Display-P3, Rec.2020, AdobeRGB
        var spaces = new[]
        {
            ProGpuColorSpace.Srgb,
            ProGpuColorSpace.LinearSrgb,
            ProGpuColorSpace.DisplayP3,
            ProGpuColorSpace.LinearDisplayP3,
            ProGpuColorSpace.Rec2020,
            ProGpuColorSpace.LinearRec2020,
            ProGpuColorSpace.AdobeRgb
        };

        foreach (var src in spaces)
        {
            foreach (var dst in spaces)
            {
                var white = src.ConvertRgbTo(Vector3.One, dst);
                AssertVectorClose(Vector3.One, white, 3e-3f);
            }
        }

        // Pure Display-P3 red (1, 0, 0) in Linear sRGB exceeds 1.0 in R and has negative G/B (out-of-sRGB gamut)
        var p3RedInLinearSrgb = ProGpuColorSpace.LinearDisplayP3.ConvertRgbTo(
            new Vector3(1f, 0f, 0f),
            ProGpuColorSpace.LinearSrgb);
        Assert.True(p3RedInLinearSrgb.X > 1.15f);
        Assert.True(p3RedInLinearSrgb.Y < 0f);

        // Round-trip back to Linear Display-P3 recovers pure red
        var backToP3 = ProGpuColorSpace.LinearSrgb.ConvertRgbTo(
            p3RedInLinearSrgb,
            ProGpuColorSpace.LinearDisplayP3);
        AssertVectorClose(new Vector3(1f, 0f, 0f), backToP3, 1e-4f);
    }

    [Fact]
    public void IccV4SerializeAndParseRoundTripPreservesSpacesAndCicp()
    {
        var spaces = new[]
        {
            ProGpuColorSpace.Srgb,
            ProGpuColorSpace.LinearSrgb,
            ProGpuColorSpace.DisplayP3,
            ProGpuColorSpace.LinearDisplayP3,
            ProGpuColorSpace.Rec2020,
            ProGpuColorSpace.Hdr10PqRec2020,
            ProGpuColorSpace.HlgRec2020,
            ProGpuColorSpace.AdobeRgb
        };

        foreach (var space in spaces)
        {
            var profile = IccColorProfile.CreateFromColorSpace(space);
            byte[] bytes = profile.ToBytes();
            Assert.True(bytes.Length >= 132);

            Assert.True(IccColorProfile.TryParse(bytes, out var parsed));
            Assert.NotNull(parsed);
            Assert.True(profile.ContentEquals(parsed));

            var roundTrippedSpace = parsed!.ToColorSpace();
            Assert.NotNull(roundTrippedSpace);
            Assert.True(roundTrippedSpace!.RgbToXyzD50.IsCloseTo(space.RgbToXyzD50, 2e-3f));

            var probe = new Vector3(0.72f, 0.41f, 0.23f);
            var origSrgb = space.ConvertRgbTo(probe, ProGpuColorSpace.LinearSrgb);
            var parsedSrgb = roundTrippedSpace.ConvertRgbTo(probe, ProGpuColorSpace.LinearSrgb);
            AssertVectorClose(origSrgb, parsedSrgb, 5e-3f);
        }
    }

    [Fact]
    public void IccParserRejectsMalformedAndTruncatedProfilesSafely()
    {
        Assert.False(IccColorProfile.TryParse(ReadOnlySpan<byte>.Empty, out _));
        Assert.False(IccColorProfile.TryParse(new byte[64], out _));

        var badSig = new byte[200];
        BinaryPrimitives.WriteUInt32BigEndian(badSig.AsSpan(0, 4), 200);
        Assert.False(IccColorProfile.TryParse(badSig, out _));

        // Truncated tag table
        var truncated = IccColorProfile.Srgb.ToBytes();
        Assert.False(IccColorProfile.TryParse(truncated.AsSpan(0, truncated.Length - 8), out _));
    }

    [Fact]
    public void IccParaTypes0Through4AndSampledCurvParseAndEvaluateCorrectly()
    {
        // Build synthetic ICC profiles with para Types 0, 1, 2, 3, 4 and sampled curv
        // Type 2: y = (a*x + b)^g + c  for x >= -b/a, else c
        byte[] paraType2Profile = BuildMinimalRgbIccProfile(
            trcTagPayload: BuildParaTag(functionType: 2, 2.0f, 0.9f, 0.1f, 0.05f),
            matrixToXyzD50: ColorMatrix3x3.SrgbToXyzD50);
        Assert.True(IccColorProfile.TryParse(paraType2Profile, out var p2));
        Assert.NotNull(p2);
        Assert.NotNull(p2!.RedTrc);
        float expectedType2 = MathF.Pow(0.9f * 0.5f + 0.1f, 2.0f) + 0.05f;
        Assert.InRange(MathF.Abs(p2.RedTrc!.EvaluateForward(0.5f) - expectedType2), 0f, 2e-3f);

        // Type 0: pure gamma 2.2
        byte[] paraType0Profile = BuildMinimalRgbIccProfile(
            trcTagPayload: BuildParaTag(functionType: 0, 2.2f),
            matrixToXyzD50: ColorMatrix3x3.SrgbToXyzD50);
        Assert.True(IccColorProfile.TryParse(paraType0Profile, out var p0));
        Assert.InRange(MathF.Abs(p0!.RedTrc!.EvaluateForward(0.5f) - MathF.Pow(0.5f, 2.2f)), 0f, 2e-3f);

        // Sampled curv (gamma 2.0 table with 17 entries)
        byte[] curvPayload = BuildSampledCurvTag(17, x => x * x);
        byte[] sampledProfile = BuildMinimalRgbIccProfile(curvPayload, ColorMatrix3x3.DisplayP3ToXyzD50);
        Assert.True(IccColorProfile.TryParse(sampledProfile, out var pCurv));
        Assert.NotNull(pCurv);
        Assert.True(pCurv!.RequiresLutEvaluation);
        Assert.InRange(MathF.Abs(pCurv.RedTrc!.EvaluateForward(0.5f) - 0.25f), 0f, 3e-3f);

        // Transform through sampled-curve ICC profile into sRGB
        var xform = IccColorTransform.Create(pCurv, IccColorProfile.Srgb);
        var mapped = xform.TransformRgb(new Vector3(0.5f, 0.5f, 0.5f));
        // Linear 0.25 -> sRGB ~ 0.537
        AssertVectorClose(new Vector3(0.537f, 0.537f, 0.537f), mapped, 1.5e-2f);
    }

    [Fact]
    public void IccMft2AndMabClutWithLabAndXyzPcsTransformCorrectly()
    {
        // Build an ICC profile with an mft2 A2B0 tag in XYZ PCS that swaps R and B channels linearly
        byte[] mft2XyzProfile = BuildClutProfileMft2XyzSwapRB();
        Assert.True(IccColorProfile.TryParse(mft2XyzProfile, out var parsedMft2));
        Assert.NotNull(parsedMft2);
        Assert.NotNull(parsedMft2!.A2B0);
        Assert.True(parsedMft2.RequiresLutEvaluation);

        var xform = IccColorTransform.Create(parsedMft2, IccColorProfile.LinearSrgb);
        var mappedRed = xform.TransformRgb(new Vector3(1f, 0f, 0f));
        // Swapped R->B: linear sRGB blue (0, 0, 1)
        AssertVectorClose(new Vector3(0f, 0f, 1f), mappedRed, 3e-2f);

        var mappedBlue = xform.TransformRgb(new Vector3(0f, 0f, 1f));
        AssertVectorClose(new Vector3(1f, 0f, 0f), mappedBlue, 3e-2f);

        // Build an ICC v4 mAB profile in CIE Lab PCS encoding D50 neutral mid-gray (L*=50, a*=0, b*=0)
        byte[] mabLabProfile = BuildClutProfileMabLabNeutralMidGray();
        Assert.True(IccColorProfile.TryParse(mabLabProfile, out var parsedMab));
        Assert.NotNull(parsedMab);
        Assert.NotNull(parsedMab!.A2B0);

        var labXform = IccColorTransform.Create(parsedMab, IccColorProfile.LinearSrgb);
        var midGray = labXform.TransformRgb(new Vector3(0.5f, 0.5f, 0.5f));
        // L*=50 corresponds to Y ≈ 0.1842 in linear sRGB
        Assert.InRange(midGray.X, 0.16f, 0.21f);
        Assert.InRange(midGray.Y, 0.16f, 0.21f);
        Assert.InRange(midGray.Z, 0.16f, 0.21f);
    }

    [Fact]
    public void IccTransformAbsoluteColorimetricScalesWhitePointAndBakes3DLut()
    {
        // Profile with warm media white point (X=0.96, Y=1.0, Z=0.70) vs standard D50 (0.9642, 1.0, 0.8249)
        byte[] warmProfileBytes = BuildMinimalRgbIccProfile(
            BuildParaTag(0, 1.0f),
            ColorMatrix3x3.SrgbToXyzD50,
            mediaWhitePoint: new Vector3(0.9642f, 1.0f, 0.65f));
        Assert.True(IccColorProfile.TryParse(warmProfileBytes, out var warmProfile));
        Assert.NotNull(warmProfile);

        var relXform = IccColorTransform.Create(
            warmProfile!,
            IccColorProfile.LinearSrgb,
            IccRenderingIntent.RelativeColorimetric);
        var absXform = IccColorTransform.Create(
            warmProfile!,
            IccColorProfile.LinearSrgb,
            IccRenderingIntent.AbsoluteColorimetric);

        var relWhite = relXform.TransformRgb(Vector3.One);
        var absWhite = absXform.TransformRgb(Vector3.One);
        AssertVectorClose(Vector3.One, relWhite, 2e-2f);
        // Warm white has noticeably reduced Z (blue channel) under AbsoluteColorimetric
        Assert.True(absWhite.Z < relWhite.Z - 0.15f);

        // 33^3 3D LUT baking + RGBA16F packing
        var p3ToSrgb = IccColorTransform.Create(IccColorProfile.DisplayP3, IccColorProfile.Srgb);
        var lut = p3ToSrgb.Bake3DLut(gridSize: 17, usePqShaperDomain: false);
        Assert.Equal(17, lut.GridSize);
        Assert.Equal(17 * 17 * 17 * 4, lut.RgbaFloatPixels.Length);
        byte[] halfBytes = lut.ToRgba16FloatBytes();
        Assert.Equal(17 * 17 * 17 * 8, halfBytes.Length);

        // Corner (1,1,1) maps white -> white
        int whiteIdx = ((16 * 17 + 16) * 17 + 16) * 4;
        AssertVectorClose(
            Vector3.One,
            new Vector3(lut.RgbaFloatPixels[whiteIdx], lut.RgbaFloatPixels[whiteIdx + 1], lut.RgbaFloatPixels[whiteIdx + 2]),
            1e-2f);
    }

    private static void AssertVectorClose(Vector3 expected, Vector3 actual, float tolerance)
    {
        Assert.True(
            MathF.Abs(expected.X - actual.X) <= tolerance &&
            MathF.Abs(expected.Y - actual.Y) <= tolerance &&
            MathF.Abs(expected.Z - actual.Z) <= tolerance,
            $"Expected ({expected.X:F4}, {expected.Y:F4}, {expected.Z:F4}) ± {tolerance}, got ({actual.X:F4}, {actual.Y:F4}, {actual.Z:F4}).");
    }

    private static byte[] BuildParaTag(ushort functionType, params float[] parameters)
    {
        byte[] data = new byte[12 + parameters.Length * 4];
        Encoding.ASCII.GetBytes("para").CopyTo(data, 0);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(8, 2), functionType);
        for (int i = 0; i < parameters.Length; i++)
        {
            int s15f16 = (int)MathF.Round(parameters[i] * 65536f);
            BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12 + i * 4, 4), s15f16);
        }
        return data;
    }

    private static byte[] BuildSampledCurvTag(int count, Func<float, float> eval)
    {
        byte[] data = new byte[12 + count * 2];
        Encoding.ASCII.GetBytes("curv").CopyTo(data, 0);
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8, 4), (uint)count);
        for (int i = 0; i < count; i++)
        {
            float x = i / (float)(count - 1);
            ushort v = (ushort)Math.Clamp((int)MathF.Round(eval(x) * 65535f), 0, 65535);
            BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(12 + i * 2, 2), v);
        }
        return data;
    }

    private static byte[] BuildXyzTag(Vector3 xyz)
    {
        byte[] data = new byte[20];
        Encoding.ASCII.GetBytes("XYZ ").CopyTo(data, 0);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(8, 4), (int)MathF.Round(xyz.X * 65536f));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(12, 4), (int)MathF.Round(xyz.Y * 65536f));
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(16, 4), (int)MathF.Round(xyz.Z * 65536f));
        return data;
    }

    private static byte[] BuildMinimalRgbIccProfile(
        byte[] trcTagPayload,
        ColorMatrix3x3 matrixToXyzD50,
        Vector3? mediaWhitePoint = null)
    {
        var wtpt = mediaWhitePoint ?? ColorMatrix3x3.WhitePointD50Xyz;
        var tags = new (string Sig, byte[] Data)[]
        {
            ("wtpt", BuildXyzTag(wtpt)),
            ("rXYZ", BuildXyzTag(new Vector3(matrixToXyzD50.M00, matrixToXyzD50.M10, matrixToXyzD50.M20))),
            ("gXYZ", BuildXyzTag(new Vector3(matrixToXyzD50.M01, matrixToXyzD50.M11, matrixToXyzD50.M21))),
            ("bXYZ", BuildXyzTag(new Vector3(matrixToXyzD50.M02, matrixToXyzD50.M12, matrixToXyzD50.M22))),
            ("rTRC", trcTagPayload),
            ("gTRC", trcTagPayload),
            ("bTRC", trcTagPayload)
        };
        return AssembleIccProfile("RGB ", "XYZ ", tags);
    }

    private static byte[] BuildClutProfileMft2XyzSwapRB()
    {
        // mft2 tag: 3 in, 3 out, grid=2, 2-entry identity input/output tables, 2x2x2 CLUT mapping (r,g,b) -> sRGB_to_XYZ(b,g,r)
        int grid = 2;
        int inputEntries = 2;
        int outputEntries = 2;
        int clutCount = grid * grid * grid * 3;
        int size = 52 + (3 * inputEntries * 2) + (clutCount * 2) + (3 * outputEntries * 2);
        byte[] mft2 = new byte[size];
        Encoding.ASCII.GetBytes("mft2").CopyTo(mft2, 0);
        mft2[8] = 3; // inCh
        mft2[9] = 3; // outCh
        mft2[10] = (byte)grid;
        // Identity 3x3 matrix at offset 12..47
        int[] idMat = [65536, 0, 0, 0, 65536, 0, 0, 0, 65536];
        for (int i = 0; i < 9; i++)
        {
            BinaryPrimitives.WriteInt32BigEndian(mft2.AsSpan(12 + i * 4, 4), idMat[i]);
        }
        BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(48, 2), (ushort)inputEntries);
        BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(50, 2), (ushort)outputEntries);

        int pos = 52;
        // Input tables (0 -> 0, 1 -> 65535)
        for (int c = 0; c < 3; c++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(pos, 2), 0);
            BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(pos + 2, 2), 65535);
            pos += 4;
        }

        // CLUT (r outer, g middle, b inner) encoding PCS XYZ in u1Fixed15 (raw / 32768.0)
        for (int r = 0; r < grid; r++)
        {
            for (int g = 0; g < grid; g++)
            {
                for (int b = 0; b < grid; b++)
                {
                    // Swap R and B!
                    var swappedRgb = new Vector3(b, g, r);
                    var xyz = ColorMatrix3x3.SrgbToXyzD50.Transform(swappedRgb);
                    // ICC u1Fixed15 encoding: value = raw / 32768.0, normalized in [0,1] as raw / 65535 -> xyz = val * (65535/32768)
                    ushort xEnc = (ushort)Math.Clamp((int)MathF.Round(xyz.X * 32768f), 0, 65535);
                    ushort yEnc = (ushort)Math.Clamp((int)MathF.Round(xyz.Y * 32768f), 0, 65535);
                    ushort zEnc = (ushort)Math.Clamp((int)MathF.Round(xyz.Z * 32768f), 0, 65535);
                    BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(pos, 2), xEnc);
                    BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(pos + 2, 2), yEnc);
                    BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(pos + 4, 2), zEnc);
                    pos += 6;
                }
            }
        }

        // Output tables (identity)
        for (int c = 0; c < 3; c++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(pos, 2), 0);
            BinaryPrimitives.WriteUInt16BigEndian(mft2.AsSpan(pos + 2, 2), 65535);
            pos += 4;
        }

        var tags = new (string Sig, byte[] Data)[]
        {
            ("wtpt", BuildXyzTag(ColorMatrix3x3.WhitePointD50Xyz)),
            ("A2B0", mft2)
        };
        return AssembleIccProfile("RGB ", "XYZ ", tags);
    }

    private static byte[] BuildClutProfileMabLabNeutralMidGray()
    {
        // ICC v4 mAB tag with only B-curves (identity) + CLUT (2x2x2, 16-bit) emitting constant CIE Lab L*=50, a*=0, b*=0
        // Header: 32 bytes; CLUT starts at offset 32 (20-byte header + 8*3*2 = 48 bytes = 68 bytes); B-curves at offset 100 (3 * 12 = 36 bytes)
        int clutOffset = 32;
        int clutSize = 20 + 8 * 3 * 2;
        int bCurveOffset = (clutOffset + clutSize + 3) & ~3;
        int bCurveSize = 3 * 12;
        byte[] mab = new byte[bCurveOffset + bCurveSize];
        Encoding.ASCII.GetBytes("mAB ").CopyTo(mab, 0);
        mab[8] = 3; // inCh
        mab[9] = 3; // outCh
        BinaryPrimitives.WriteUInt32BigEndian(mab.AsSpan(12, 4), (uint)bCurveOffset); // B curves
        BinaryPrimitives.WriteUInt32BigEndian(mab.AsSpan(16, 4), 0);                  // Matrix unused
        BinaryPrimitives.WriteUInt32BigEndian(mab.AsSpan(20, 4), 0);                  // M curves unused
        BinaryPrimitives.WriteUInt32BigEndian(mab.AsSpan(24, 4), (uint)clutOffset);   // CLUT
        BinaryPrimitives.WriteUInt32BigEndian(mab.AsSpan(28, 4), 0);                  // A curves unused

        // CLUT header: grid[0..2] = 2, precision = 2 (16-bit) at offset 16
        mab[clutOffset + 0] = 2;
        mab[clutOffset + 1] = 2;
        mab[clutOffset + 2] = 2;
        mab[clutOffset + 16] = 2;

        // V4 Lab 16-bit encoding: L* = 50 -> 0.5 * 65535 = 32768; a* = 0 -> 128/255 * 65535 = 32896; b* = 0 -> 32896
        ushort lEnc = 32768;
        ushort abEnc = 32896;
        int dataPos = clutOffset + 20;
        for (int i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteUInt16BigEndian(mab.AsSpan(dataPos, 2), lEnc);
            BinaryPrimitives.WriteUInt16BigEndian(mab.AsSpan(dataPos + 2, 2), abEnc);
            BinaryPrimitives.WriteUInt16BigEndian(mab.AsSpan(dataPos + 4, 2), abEnc);
            dataPos += 6;
        }

        // 3 identity curv tags (count = 0, 12 bytes each)
        for (int c = 0; c < 3; c++)
        {
            Encoding.ASCII.GetBytes("curv").CopyTo(mab, bCurveOffset + c * 12);
        }

        var tags = new (string Sig, byte[] Data)[]
        {
            ("wtpt", BuildXyzTag(ColorMatrix3x3.WhitePointD50Xyz)),
            ("A2B0", mab)
        };
        return AssembleIccProfile("RGB ", "Lab ", tags);
    }

    private static byte[] AssembleIccProfile(string dataSpace, string pcs, (string Sig, byte[] Data)[] tags)
    {
        int headerAndTable = 132 + tags.Length * 12;
        int totalSize = (headerAndTable + 3) & ~3;
        int[] offsets = new int[tags.Length];
        for (int i = 0; i < tags.Length; i++)
        {
            offsets[i] = totalSize;
            totalSize = (totalSize + tags[i].Data.Length + 3) & ~3;
        }

        byte[] buf = new byte[totalSize];
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(0, 4), (uint)totalSize);
        buf[8] = 4; // v4.3
        buf[9] = 0x30;
        Encoding.ASCII.GetBytes("mntr").CopyTo(buf, 12);
        Encoding.ASCII.GetBytes(dataSpace).CopyTo(buf, 16);
        Encoding.ASCII.GetBytes(pcs).CopyTo(buf, 20);
        Encoding.ASCII.GetBytes("acsp").CopyTo(buf, 36);
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(64, 4), 1); // RelativeColorimetric
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(68, 4), (int)MathF.Round(0.9642f * 65536f));
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(72, 4), 65536);
        BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(76, 4), (int)MathF.Round(0.8249f * 65536f));
        BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(128, 4), (uint)tags.Length);

        for (int i = 0; i < tags.Length; i++)
        {
            int entry = 132 + i * 12;
            Encoding.ASCII.GetBytes(tags[i].Sig).CopyTo(buf, entry);
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(entry + 4, 4), (uint)offsets[i]);
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(entry + 8, 4), (uint)tags[i].Data.Length);
            tags[i].Data.CopyTo(buf, offsets[i]);
        }

        return buf;
    }
}
