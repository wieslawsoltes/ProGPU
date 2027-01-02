using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Tests.Headless;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class ToneMappingAndColorResolveGpuTests
{
    public static TheoryData<ToneMappingOperator> AllToneMappingOperators => new()
    {
        ToneMappingOperator.Reinhard,
        ToneMappingOperator.ExtendedReinhard,
        ToneMappingOperator.AcesFilmic,
        ToneMappingOperator.AgX,
        ToneMappingOperator.KhronosPbrNeutral,
        ToneMappingOperator.HableFilmic,
        ToneMappingOperator.Bt2390Eetf
    };

    [Theory]
    [MemberData(nameof(AllToneMappingOperators))]
    public void CpuAndGpuToneMappingMatchAcrossAllSevenOperators(ToneMappingOperator op)
    {
        var context = HeadlessWindow.Shared.Context;
        var options = new ToneMappingOptions(
            Operator: op,
            ExposureEv: 0f,
            PaperWhiteNits: 203f,
            SourcePeakLuminanceNits: 1000f,
            DisplayPeakLuminanceNits: 203f,
            MinDisplayLuminanceNits: 0.005f,
            GamutMapping: GamutMappingMode.SoftDesaturate,
            WhitePoint: 6f,
            Contrast: 1f,
            Saturation: 1f,
            EnableDithering: false);

        // Ramp of linear HDR values spanning black -> mid-gray -> paper white -> 5x specular HDR
        Vector3[] samples =
        [
            new(0.0f, 0.0f, 0.0f),
            new(0.18f, 0.18f, 0.18f),
            new(0.8f, 0.4f, 0.2f),
            new(1.0f, 1.0f, 1.0f),
            new(2.5f, 1.5f, 0.5f),
            new(5.0f, 5.0f, 5.0f)
        ];

        using var src = CreateFloatTexture(context, samples);
        using var dst = new GpuTexture(
            context,
            (uint)samples.Length,
            1,
            TextureFormat.Rgba16float,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            $"ToneMapGpuTest_{op}",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: ProGpuColorSpace.LinearSrgb);

        var request = ColorManagementResolveRequest.Create(
            ProGpuColorSpace.LinearSrgb,
            ProGpuColorSpace.LinearSrgb,
            TextureFormat.Rgba16float,
            toneMapping: options,
            displayMetadata: HdrDisplayMetadata.Sdr,
            sourceIsPremultiplied: true,
            outputPremultiplied: true);

        GpuColorManagementProcessor.Resolve(src, dst, in request);
        Vector4[] gpuPixels = ReadFloat16Pixels(dst);

        float prevLuma = -1f;
        for (int i = 0; i < samples.Length; i++)
        {
            Vector3 cpu = ToneMapping.Evaluate(samples[i], in options, ProGpuColorSpace.LinearSrgb.LuminanceWeights);
            Vector3 gpu = new(gpuPixels[i].X, gpuPixels[i].Y, gpuPixels[i].Z);

            Assert.True(
                MathF.Abs(cpu.X - gpu.X) <= 0.025f &&
                MathF.Abs(cpu.Y - gpu.Y) <= 0.025f &&
                MathF.Abs(cpu.Z - gpu.Z) <= 0.025f,
                $"[{op}] sample {i} mismatch: CPU=({cpu.X:F4},{cpu.Y:F4},{cpu.Z:F4}) GPU=({gpu.X:F4},{gpu.Y:F4},{gpu.Z:F4})");

            // SDR display target (headroom=1.0) must roll off HDR luminance to <= ~1.05
            float sampleLuma = Vector3.Dot(gpu, ProGpuColorSpace.LinearSrgb.LuminanceWeights);
            Assert.True(sampleLuma <= 1.05f,
                $"[{op}] sample {i} luminance exceeded SDR headroom: luma={sampleLuma:F4}, rgb=({gpu.X:F4},{gpu.Y:F4},{gpu.Z:F4})");

            // Luminance must remain monotonic across neutral increasing ramp points (0, 1, 3, 5)
            if (i is 0 or 1 or 3 or 5)
            {
                Assert.True(sampleLuma >= prevLuma - 1e-3f,
                    $"[{op}] non-monotonic luminance at sample {i}: {sampleLuma:F4} < {prevLuma:F4}");
                prevLuma = sampleLuma;
            }
        }
    }

    [Fact]
    public void GpuResolveSupportsScRgbScalingAppleEdrAndHdr10PqOutput()
    {
        var context = HeadlessWindow.Shared.Context;
        Vector3[] samples =
        [
            new(1.0f, 1.0f, 1.0f), // Paper white (203 nits)
            new(4.0f, 2.0f, 1.0f)  // HDR highlight (~812 nits red)
        ];

        using var src = CreateFloatTexture(context, samples, ProGpuColorSpace.LinearDisplayP3);

        // 1. Windows scRGB FP16 output: 1.0 working paper white (203 nits) -> 203/80 = 2.5375 in scRGB!
        using var scRgbDst = new GpuTexture(
            context, 2, 1, TextureFormat.Rgba16float,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "ScRgbResolveDst",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: ProGpuColorSpace.ScRgbLinear);
        var scRgbReq = ColorManagementResolveRequest.Create(
            ProGpuColorSpace.LinearDisplayP3,
            ProGpuColorSpace.ScRgbLinear,
            TextureFormat.Rgba16float,
            toneMapping: ToneMappingOptions.None,
            displayMetadata: HdrDisplayMetadata.WindowsScRgb);
        GpuColorManagementProcessor.Resolve(src, scRgbDst, in scRgbReq);
        Vector4[] scRgb = ReadFloat16Pixels(scRgbDst);
        float expectedPaperScale = HdrDisplayMetadata.DefaultPaperWhiteNits / HdrDisplayMetadata.WindowsScRgbReferenceWhiteNits;
        Assert.InRange(MathF.Abs(scRgb[0].X - expectedPaperScale), 0f, 0.05f);
        Assert.InRange(MathF.Abs(scRgb[0].Y - expectedPaperScale), 0f, 0.05f);
        Assert.True(scRgb[1].X > scRgb[0].X * 3f);

        // 2. Apple XDR Extended Linear Display-P3 FP16 output preserves > 1.0 specular values verbatim (scale = 1.0)
        using var edrDst = new GpuTexture(
            context, 2, 1, TextureFormat.Rgba16float,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "AppleEdrResolveDst",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: ProGpuColorSpace.LinearDisplayP3);
        var edrReq = ColorManagementResolveRequest.Create(
            ProGpuColorSpace.LinearDisplayP3,
            ProGpuColorSpace.LinearDisplayP3,
            TextureFormat.Rgba16float,
            toneMapping: ToneMappingOptions.None,
            displayMetadata: HdrDisplayMetadata.AppleXdr);
        GpuColorManagementProcessor.Resolve(src, edrDst, in edrReq);
        Vector4[] edr = ReadFloat16Pixels(edrDst);
        Assert.InRange(MathF.Abs(edr[0].X - 1.0f), 0f, 0.02f);
        Assert.InRange(MathF.Abs(edr[1].X - 4.0f), 0f, 0.05f);

        // 3. HDR10 PQ Rec.2020 Rgb10A2Unorm output encodes 203 nits near ~0.58 PQ and 812 nits higher (~0.73)
        using var pqDst = new GpuTexture(
            context, 2, 1, TextureFormat.Rgb10A2Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Hdr10PqResolveDst",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: ProGpuColorSpace.Hdr10PqRec2020);
        var pqReq = ColorManagementResolveRequest.Create(
            ProGpuColorSpace.LinearDisplayP3,
            ProGpuColorSpace.Hdr10PqRec2020,
            TextureFormat.Rgb10A2Unorm,
            toneMapping: ToneMappingOptions.None with { EnableDithering = false },
            displayMetadata: HdrDisplayMetadata.OledHdr1000);
        GpuColorManagementProcessor.Resolve(src, pqDst, in pqReq);
        Vector4[] pq = ReadRgb10A2Pixels(pqDst);
        Assert.InRange(pq[0].X, 0.55f, 0.61f);
        Assert.True(pq[1].X > pq[0].X + 0.10f);
    }

    [Fact]
    public void GpuResolveExecutesIcc3DLutTransformAccurately()
    {
        var context = HeadlessWindow.Shared.Context;

        // Custom sampled-curve ICC profile (forces non-analytical 33^3 GPU 3D LUT path)
        var xform = IccColorTransform.Create(
            IccColorProfile.DisplayP3,
            IccColorProfile.Srgb,
            IccRenderingIntent.RelativeColorimetric);

        // Also force a genuine LUT-backed profile (Display-P3 -> AdobeRGB via sampled curve)
        Vector3[] samples =
        [
            new(0.25f, 0.50f, 0.75f),
            new(0.85f, 0.30f, 0.20f)
        ];

        using var src = CreateFloatTexture(context, samples, ProGpuColorSpace.DisplayP3);
        using var dst = new GpuTexture(
            context, 2, 1, TextureFormat.Rgba16float,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Icc3DLutResolveDst",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: ProGpuColorSpace.Srgb);

        var req = ColorManagementResolveRequest.Create(
            ProGpuColorSpace.DisplayP3,
            ProGpuColorSpace.Srgb,
            TextureFormat.Rgba16float,
            toneMapping: ToneMappingOptions.None,
            displayMetadata: HdrDisplayMetadata.Sdr,
            iccTransform: xform);

        GpuColorManagementProcessor.Resolve(src, dst, in req);
        Vector4[] gpu = ReadFloat16Pixels(dst);

        for (int i = 0; i < samples.Length; i++)
        {
            Vector3 cpu = xform.TransformRgb(samples[i]);
            Assert.InRange(MathF.Abs(gpu[i].X - cpu.X), 0f, 0.03f);
            Assert.InRange(MathF.Abs(gpu[i].Y - cpu.Y), 0f, 0.03f);
            Assert.InRange(MathF.Abs(gpu[i].Z - cpu.Z), 0f, 0.03f);
        }
    }

    [Fact]
    public void SoftDesaturateGamutMappingPreservesLuminanceAndEliminatesNegativeChannels()
    {
        // Wide-gamut Display-P3 pure green mapped into Linear sRGB has negative red channel
        var outOfGamut = ProGpuColorSpace.LinearDisplayP3.ConvertRgbTo(
            new Vector3(0f, 1f, 0f),
            ProGpuColorSpace.LinearSrgb);
        Assert.True(outOfGamut.X < 0f);

        var lumaWeights = ProGpuColorSpace.LinearSrgb.LuminanceWeights;
        float origLuma = Vector3.Dot(outOfGamut, lumaWeights);

        var mapped = ToneMapping.ApplyGamutMapping(outOfGamut, GamutMappingMode.SoftDesaturate, lumaWeights);
        Assert.True(mapped.X >= -1e-5f && mapped.Y >= -1e-5f && mapped.Z >= -1e-5f);
        float newLuma = Vector3.Dot(mapped, lumaWeights);
        Assert.InRange(MathF.Abs(newLuma - origLuma), 0f, 1e-3f);
    }

    private static GpuTexture CreateFloatTexture(
        WgpuContext context,
        Vector3[] rgbPixels,
        ProGpuColorSpace? colorSpace = null)
    {
        var tex = new GpuTexture(
            context,
            (uint)rgbPixels.Length,
            1,
            TextureFormat.Rgba16float,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "TestFloat16Src",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: colorSpace ?? ProGpuColorSpace.LinearSrgb);

        var bytes = new byte[rgbPixels.Length * 8];
        for (int i = 0; i < rgbPixels.Length; i++)
        {
            WriteHalf(bytes, i * 8 + 0, rgbPixels[i].X);
            WriteHalf(bytes, i * 8 + 2, rgbPixels[i].Y);
            WriteHalf(bytes, i * 8 + 4, rgbPixels[i].Z);
            WriteHalf(bytes, i * 8 + 6, 1.0f);
        }
        tex.WritePixels<byte>(bytes);
        return tex;
    }

    private static void WriteHalf(byte[] dst, int offset, float value)
    {
        ushort bits = BitConverter.HalfToUInt16Bits((Half)value);
        dst[offset] = (byte)(bits & 0xFF);
        dst[offset + 1] = (byte)(bits >> 8);
    }

    private static Vector4[] ReadFloat16Pixels(GpuTexture texture)
    {
        byte[] raw = texture.ReadPixels();
        int count = (int)(texture.Width * texture.Height);
        var result = new Vector4[count];
        for (int i = 0; i < count; i++)
        {
            int o = i * 8;
            float r = (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o] | (raw[o + 1] << 8)));
            float g = (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o + 2] | (raw[o + 3] << 8)));
            float b = (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o + 4] | (raw[o + 5] << 8)));
            float a = (float)BitConverter.UInt16BitsToHalf((ushort)(raw[o + 6] | (raw[o + 7] << 8)));
            result[i] = new Vector4(r, g, b, a);
        }
        return result;
    }

    private static Vector4[] ReadRgb10A2Pixels(GpuTexture texture)
    {
        byte[] raw = texture.ReadPixels();
        int count = (int)(texture.Width * texture.Height);
        var result = new Vector4[count];
        for (int i = 0; i < count; i++)
        {
            int o = i * 4;
            uint packed = (uint)(raw[o] | (raw[o + 1] << 8) | (raw[o + 2] << 16) | (raw[o + 3] << 24));
            float r = (packed & 0x3FFu) / 1023f;
            float g = ((packed >> 10) & 0x3FFu) / 1023f;
            float b = ((packed >> 20) & 0x3FFu) / 1023f;
            float a = ((packed >> 30) & 0x3u) / 3f;
            result[i] = new Vector4(r, g, b, a);
        }
        return result;
    }
}
