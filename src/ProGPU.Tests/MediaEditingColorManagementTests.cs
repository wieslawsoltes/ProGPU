using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Threading.Tasks;
using ProGPU.Backend;
using ProGPU.Media.Containers;
using ProGPU.Media.Editing;
using ProGPU.Media.Effects;
using ProGPU.Media.Playback;
using ProGPU.Media.Rendering;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using Silk.NET.WebGPU;
using SkiaSharp;
using Windows.Media.Editing;
using Windows.Storage;
using Xunit;

namespace ProGPU.Tests;

public sealed class MediaEditingColorManagementTests
{
    [Fact]
    public async Task MediaCompositionColorPipelineAndHdrClipRoundTripThroughJsonProject()
    {
        var comp = new MediaComposition
        {
            ProGpuColorPipeline = MediaCompositionColorPipeline.HdrAppleXdr with
            {
                ToneMapping = ToneMappingOptions.HdrAppleXdrBt2390,
                OutputIccProfileBytes = IccColorProfile.DisplayP3.ToBytes()
            }
        };

        var hdrClip = MediaClip.CreateFromHdrColor(
            new Vector4(2.5f, 1.25f, 0.5f, 1.0f),
            TimeSpan.FromSeconds(2),
            ProGpuColorSpace.LinearDisplayP3);
        hdrClip.ProGpuHdrMetadata = HdrDisplayMetadata.AppleXdr;
        hdrClip.VideoEffectDefinitions.Add(
            MediaCompositionColorEffects.CreateToneMappingEffect(ToneMappingOptions.SdrAgX));
        hdrClip.VideoEffectDefinitions.Add(
            MediaCompositionColorEffects.CreateColorSpaceTransformEffect(
                ProGpuColorSpace.Hdr10PqRec2020,
                ProGpuColorSpace.LinearDisplayP3,
                linearLightEffects: true,
                HdrDisplayMetadata.AppleXdr));
        hdrClip.VideoEffectDefinitions.Add(
            MediaCompositionColorEffects.CreateIccProfileEffect(
                IccColorProfile.DisplayP3.ToBytes(),
                IccColorProfile.Srgb.ToBytes(),
                IccRenderingIntent.Perceptual,
                blackPointCompensation: true));
        comp.Clips.Add(hdrClip);

        // Clone preserves color pipeline and HDR clip state
        var cloned = comp.Clone();
        Assert.Equal(comp.ProGpuColorPipeline.EnableLinearCompositing, cloned.ProGpuColorPipeline.EnableLinearCompositing);
        Assert.Equal(comp.ProGpuColorPipeline.WorkingColorSpace, cloned.ProGpuColorPipeline.WorkingColorSpace);
        Assert.Equal(comp.ProGpuColorPipeline.OutputBitDepth, cloned.ProGpuColorPipeline.OutputBitDepth);
        Assert.Equal(new Vector4(2.5f, 1.25f, 0.5f, 1.0f), cloned.Clips[0].ProGpuHdrColor);
        Assert.Equal(ProGpuColorSpace.LinearDisplayP3, cloned.Clips[0].ProGpuColorSpace);
        Assert.Equal(HdrDisplayMetadata.AppleXdr, cloned.Clips[0].ProGpuHdrMetadata);

        // JSON SaveAsync -> LoadAsync round-trip
        string tempFile = Path.Combine(Path.GetTempPath(), $"progpu_cm_project_{Guid.NewGuid():N}.json");
        try
        {
            var storageFile = await StorageFile.GetFileFromPathAsync(tempFile);
            await comp.SaveAsync(storageFile);
            var reloaded = await MediaComposition.LoadAsync(storageFile);

            Assert.True(reloaded.ProGpuColorPipeline.EnableLinearCompositing);
            Assert.Equal(ProGpuColorSpace.LinearDisplayP3, reloaded.ProGpuColorPipeline.WorkingColorSpace);
            Assert.Equal(ProGpuColorSpace.LinearDisplayP3, reloaded.ProGpuColorPipeline.OutputColorSpace);
            Assert.Equal(ToneMappingOperator.Bt2390Eetf, reloaded.ProGpuColorPipeline.ToneMapping.Operator);
            Assert.Equal(16u, reloaded.ProGpuColorPipeline.OutputBitDepth);
            Assert.NotNull(reloaded.ProGpuColorPipeline.OutputIccProfileBytes);
            Assert.Single(reloaded.Clips);
            Assert.Equal(new Vector4(2.5f, 1.25f, 0.5f, 1.0f), reloaded.Clips[0].ProGpuHdrColor);
            Assert.Equal(ProGpuColorSpace.LinearDisplayP3, reloaded.Clips[0].ProGpuColorSpace);
            Assert.Equal(3, reloaded.Clips[0].VideoEffectDefinitions.Count);
        }
        finally
        {
            if (File.Exists(tempFile)) File.Delete(tempFile);
        }
    }

    [Fact]
    public void MediaCompositionVideoEffectResolverResolvesColorManagementToneMappingAndIccEffects()
    {
        var registry = new MediaEffectRegistry();
        using var tmReg = registry.Register(new MediaVideoToneMappingEffectFactory());
        using var csReg = registry.Register(new MediaVideoColorSpaceEffectFactory());
        using var iccReg = registry.Register(new MediaVideoIccProfileEffectFactory());

        var defs = new MediaCompositionEffectDefinition[]
        {
            ToCompDef(MediaCompositionColorEffects.CreateColorSpaceTransformEffect(
                ProGpuColorSpace.Hdr10PqRec2020,
                ProGpuColorSpace.LinearDisplayP3,
                linearLightEffects: true,
                HdrDisplayMetadata.AppleXdr)),
            ToCompDef(MediaCompositionColorEffects.CreateToneMappingEffect(
                ToneMappingOptions.SdrAgX with { ExposureEv = 0.5f })),
            ToCompDef(MediaCompositionColorEffects.CreateIccProfileEffect(
                IccColorProfile.DisplayP3.ToBytes(),
                IccColorProfile.Srgb.ToBytes(),
                IccRenderingIntent.RelativeColorimetric,
                blackPointCompensation: true))
        };

        Assert.True(MediaCompositionVideoEffectResolver.TryCapturePlan(registry, defs, out var plan));
        Assert.True(plan.HasColorManagement);
        Assert.True(plan.ColorManagement.HasValue);
        Assert.Equal(ProGpuColorSpace.Hdr10PqRec2020, plan.ColorManagement!.Value.SourceColorSpace);
        Assert.Equal(ProGpuColorSpace.LinearDisplayP3, plan.ColorManagement.Value.TargetColorSpace);
        Assert.True(plan.ColorManagement.Value.LinearLightEffects);
        Assert.True(plan.ToneMapping.HasValue);
        Assert.Equal(ToneMappingOperator.AgX, plan.ToneMapping!.Value.ToneMapping.Operator);
        Assert.InRange(MathF.Abs(plan.ToneMapping.Value.ToneMapping.ExposureEv - 0.5f), 0f, 1e-3f);
        Assert.True(plan.IccProfile.HasValue);
        Assert.NotNull(plan.IccProfile!.Value.SourceIccProfile);
        Assert.NotNull(plan.IccProfile.Value.TargetIccProfile);
    }

    [Fact]
    public void MediaPngEncoderWritesPng3rdEditionColorAndHdrChunksAnd16BitRgba()
    {
        // 1. 8-bit Display-P3 PNG with cICP + iCCP + mDCv + cLLi chunks
        byte[] rgba8 = [255, 64, 32, 255, 0, 200, 100, 255];
        var opts = new MediaPngColorOptions(
            ColorSpace: ProGpuColorSpace.DisplayP3,
            HdrMetadata: HdrDisplayMetadata.AppleXdr,
            IccProfileBytes: IccColorProfile.DisplayP3.ToBytes(),
            IccProfileName: "Display P3");
        byte[] pngBytes = MediaPngEncoder.Encode(rgba8, 2, 1, 8, MediaPngPixelOrder.Rgba, opts);

        var chunks = ParsePngChunkNames(pngBytes);
        Assert.Contains("cICP", chunks);
        Assert.Contains("iCCP", chunks);
        Assert.Contains("mDCv", chunks);
        Assert.Contains("cLLi", chunks);
        Assert.True(chunks.IndexOf("cICP") < chunks.IndexOf("IDAT"));
        Assert.True(chunks.IndexOf("iCCP") < chunks.IndexOf("IDAT"));

        // Verify SkiaSharp SKEncodedImageDecoder decodes the cICP/iCCP color space from this PNG!
        using var decoded = SKBitmap.Decode(pngBytes);
        Assert.NotNull(decoded);
        Assert.Equal(2, decoded!.Width);
        Assert.Equal(1, decoded.Height);
        Assert.NotNull(decoded.ColorSpace);
        Assert.False(decoded.ColorSpace!.IsSrgb);
        var xyz = decoded.ColorSpace.ToColorSpaceXyz();
        Assert.InRange(MathF.Abs(xyz[0, 0] - SKColorSpaceXyz.DisplayP3[0, 0]), 0f, 0.02f);

        // 2. 16-bit HDR10 PQ Rec.2020 PNG (IHDR bitDepth == 16, cICP = (9, 16, 0, 1))
        ushort[] rgba16 = [38000, 38000, 38000, 65535, 49000, 32000, 16000, 65535];
        byte[] png16 = MediaPngEncoder.EncodeRgba16(
            rgba16,
            2,
            1,
            new MediaPngColorOptions(ProGpuColorSpace.Hdr10PqRec2020, HdrDisplayMetadata.OledHdr1000));
        // IHDR starts at byte 8 (4 len + 4 type + 8 W/H + 1 bitDepth = offset 24)
        Assert.Equal(16, png16[24]);
        var chunks16 = ParsePngChunkNames(png16);
        Assert.Contains("cICP", chunks16);
        Assert.Contains("mDCv", chunks16);
        Assert.Contains("cLLi", chunks16);
    }

    [Fact]
    public void IsoBmffDemuxerAndMetadataReaderParseColrNclxMdcvAndClliHdrMetadata()
    {
        byte[] mp4 = BuildSyntheticHdr10Mp4();
        using var ms = new MemoryStream(mp4);
        var metadata = MediaFileMetadataReader.ReadIsoBmff(ms);

        Assert.Single(metadata.VideoStreams);
        var video = metadata.VideoStreams[0];
        Assert.True(video.ColorInfo.HasValue);
        Assert.Equal(MediaColorPrimaries.Bt2020, video.ColorInfo!.Value.Primaries);
        Assert.Equal(MediaTransferFunction.Pq, video.ColorInfo.Value.TransferFunction);
        Assert.Equal(MediaMatrixCoefficients.Bt2020NonConstantLuminance, video.ColorInfo.Value.Matrix);
        Assert.True(video.ColorInfo.Value.IsHdr);
        Assert.True(video.ColorInfo.Value.IsWideGamut);
        Assert.Equal(ProGpuColorSpace.Hdr10PqRec2020, video.ColorInfo.Value.ToProGpuColorSpace());

        Assert.True(video.HdrMetadata.HasValue);
        Assert.InRange(MathF.Abs(video.HdrMetadata!.Value.MaxMasteringLuminanceNits - 1000f), 0f, 1f);
        Assert.InRange(MathF.Abs(video.HdrMetadata.Value.MinMasteringLuminanceNits - 0.005f), 0f, 0.001f);
        Assert.InRange(MathF.Abs(video.HdrMetadata.Value.MaxContentLightLevelNits - 1200f), 0f, 1f);
        Assert.InRange(MathF.Abs(video.HdrMetadata.Value.MaxFrameAverageLightLevelNits - 400f), 0f, 1f);
    }

    [Fact]
    public void MediaVideoPresentationRendersHdrPqVideoWithShaderToneMappingOnGpu()
    {
        var context = HeadlessWindow.Shared.Context;
        // Create an HDR10 PQ Rec.2020 packed frame with PQ-encoded bright highlight (0.75 PQ ≈ 1000 nits)
        using var frameTex = new GpuTexture(
            context, 16, 16, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Hdr10TestVideoFrame",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: ProGpuColorSpace.Hdr10PqRec2020);
        byte[] bytes = new byte[16 * 16 * 4];
        for (int i = 0; i < 16 * 16; i++)
        {
            bytes[i * 4 + 0] = 192; // ~0.753 PQ -> ~1000 nits red
            bytes[i * 4 + 1] = 148; // ~0.580 PQ -> ~203 nits green
            bytes[i * 4 + 2] = 128; // ~0.502 PQ -> ~92 nits blue
            bytes[i * 4 + 3] = 255;
        }
        frameTex.WritePixels<byte>(bytes);

        var colorInfo = new MediaColorInfo(
            MediaColorPrimaries.Bt2020,
            MediaTransferFunction.Pq,
            MediaMatrixCoefficients.Identity,
            FullRange: true)
        {
            HdrMetadata = new MediaHdrMetadata(MaxMasteringLuminanceNits: 1000f, MaxContentLightLevelNits: 1000f, PaperWhiteNits: 203f)
        };
        var descriptor = new MediaGpuFrameDescriptor(
            Sequence: 1,
            PresentationTime: TimeSpan.Zero,
            Duration: TimeSpan.FromMilliseconds(33),
            Width: 16,
            Height: 16,
            PixelFormat: MediaVideoPixelFormat.Rgba8,
            TransferMode: MediaTransferMode.CpuUpload,
            ColorInfo: colorInfo);

        var effects = new MediaVideoEffectOptions(
            toneMapping: ToneMappingOptions.HdrToSdrBt2390 with { EnableDithering = false },
            targetColorSpace: ProGpuColorSpace.Srgb,
            displayMetadata: HdrDisplayMetadata.Sdr);

        var cm = MediaGpuSurfaceDrawingExtensions.ResolveFrameColorManagement(descriptor, in effects);
        Assert.True(cm.HasValue);
        Assert.Equal(ProGpuColorSpace.Hdr10PqRec2020, cm!.Value.SourceColorSpace);
        Assert.Equal(ProGpuColorSpace.Srgb, cm.Value.TargetColorSpace);
        Assert.Equal(ToneMappingOperator.Bt2390Eetf, cm.Value.ToneMapping?.Operator);

        // Execute through Compositor + ImageEffectExtensionPipeline (ColorManagedImageEffect.wgsl) on GPU!
        var visual = new ImageEffectVisual(frameTex, cm.Value);
        using var compositor = new Compositor(
            context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false,
                PrimarySampleCount = 1
            });
        using var target = new GpuTexture(
            context, 32, 32, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "HdrVideoResolveTarget");
        compositor.RenderOffscreen(visual, 32u, 32u, target, 0f, 1f);
        byte[] outPx = target.ReadPixels();
        int o = (16 * 32 + 16) * 4;
        // 1000-nit red + 203-nit green + 92-nit blue tone-mapped to SDR sRGB: bright warm orange-red, R > G > B
        Assert.True(outPx[o] > outPx[o + 1] && outPx[o + 1] > outPx[o + 2],
            $"Expected HDR PQ warm highlight R>G>B after tone mapping, got ({outPx[o]},{outPx[o + 1]},{outPx[o + 2]})");
        Assert.InRange(outPx[o], 220, 255);
    }

    [Fact]
    public void SkiaSharpFp16SurfaceAndWideGamutPaintPreserveColorSpaceAndFloatPrecision()
    {
        // 1. SKPaint.SetColor converts Display-P3 color accurately via SKColorSpaceBridge
        var p3Space = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, SKColorSpaceXyz.DisplayP3)!;
        using var paint = new SKPaint();
        paint.SetColor(new SKColorF(0f, 0.7f, 0f, 1f), p3Space);
        // Display-P3 green has higher green / lower red in sRGB than identical sRGB code value
        Assert.True(paint.Color.G >= 175);

        // 2. SKSurface with SKColorType.RgbaF16 allocates FP16 texture and preserves HDR float readback through SKPixmap
        var f16Info = new SKImageInfo(8, 8, SKColorType.RgbaF16, SKAlphaType.Premul, SKColorSpace.CreateSrgbLinear());
        using var surface = SKSurface.Create(f16Info);
        Assert.NotNull(surface);
        surface.Canvas.Clear(new SKColor(128, 64, 255, 255));
        using var snapshot = surface.Snapshot();
        Assert.Equal(8, snapshot.Width);
        Assert.Equal(8, snapshot.Height);

        // 3. Direct SKPixmap float-to-float ReadPixels preserves HDR > 1.0 values without 8-bit quantization
        var srcF32 = new float[4 * 4]; // 2x2 RGBA32F
        srcF32[0] = 3.25f; srcF32[1] = 1.50f; srcF32[2] = 0.25f; srcF32[3] = 1.0f;
        var dstF16 = new Half[4 * 4];
        unsafe
        {
            fixed (float* pSrc = srcF32)
            fixed (Half* pDst = dstF16)
            {
                using var srcPixmap = new SKPixmap(
                    new SKImageInfo(2, 2, SKColorType.RgbaF32, SKAlphaType.Premul, SKColorSpace.CreateSrgbLinear()),
                    (IntPtr)pSrc,
                    2 * 16);
                Assert.True(srcPixmap.ReadPixels(
                    new SKImageInfo(2, 2, SKColorType.RgbaF16, SKAlphaType.Premul, SKColorSpace.CreateSrgbLinear()),
                    (IntPtr)pDst,
                    2 * 8));
            }
        }
        Assert.InRange(MathF.Abs((float)dstF16[0] - 3.25f), 0f, 0.01f);
        Assert.InRange(MathF.Abs((float)dstF16[1] - 1.50f), 0f, 0.01f);
        Assert.InRange(MathF.Abs((float)dstF16[2] - 0.25f), 0f, 0.01f);
    }

    private static MediaCompositionEffectDefinition ToCompDef(Windows.Media.Effects.IVideoEffectDefinition def)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var kv in def.Properties)
        {
            dict[kv.Key] = kv.Value;
        }
        return new MediaCompositionEffectDefinition(def.ActivatableClassId, dict);
    }

    private static List<string> ParsePngChunkNames(byte[] png)
    {
        var names = new List<string>();
        int offset = 8; // skip PNG signature
        while (offset + 12 <= png.Length)
        {
            uint len = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(offset, 4));
            string name = Encoding.ASCII.GetString(png, offset + 4, 4);
            names.Add(name);
            offset += 12 + (int)len;
        }
        return names;
    }

    private static byte[] BuildSyntheticHdr10Mp4()
    {
        // Minimal valid ISO-BMFF with ftyp + moov(mvhd + trak(tkhd + mdia(mdhd + hdlr(vide) + minf(stbl(stsd(hvc1(colr + mdcv + clli)) + stts + stsc + stsz + stco)))))
        byte[] colr = Box("colr",
            "nclx"u8.ToArray(),
            U16(9),  // BT.2020 primaries
            U16(16), // SMPTE ST.2084 PQ
            U16(9),  // BT.2020 NCL matrix
            new byte[] { 0x00 }); // limited range

        byte[] mdcv = Box("mdcv",
            U16(8500), U16(39850),  // G (0.170, 0.797)
            U16(6550), U16(2300),   // B (0.131, 0.046)
            U16(35400), U16(14600), // R (0.708, 0.292)
            U16(15635), U16(16450), // W D65
            U32(10_000_000),        // 1000 nits (0.0001 cd/m^2 units)
            U32(50));               // 0.005 nits

        byte[] clli = Box("clli", U16(1200), U16(400));

        // Visual sample entry hvc1: 78 bytes header + child boxes (colr, mdcv, clli)
        byte[] visHdr = new byte[78];
        BinaryPrimitives.WriteUInt16BigEndian(visHdr.AsSpan(6, 2), 1);   // data_reference_index
        BinaryPrimitives.WriteUInt16BigEndian(visHdr.AsSpan(24, 2), 3840); // width
        BinaryPrimitives.WriteUInt16BigEndian(visHdr.AsSpan(26, 2), 2160); // height
        byte[] hvc1 = Box("hvc1", visHdr, colr, mdcv, clli);

        byte[] stsd = FullBox("stsd", 0, 0, U32(1), hvc1);
        byte[] stts = FullBox("stts", 0, 0, U32(1), U32(1), U32(1000));
        byte[] stsc = FullBox("stsc", 0, 0, U32(1), U32(1), U32(1), U32(1));
        byte[] stsz = FullBox("stsz", 0, 0, U32(16), U32(1));
        byte[] stco = FullBox("stco", 0, 0, U32(1), U32(0));
        byte[] stbl = Box("stbl", stsd, stts, stsc, stsz, stco);
        byte[] minf = Box("minf", stbl);

        byte[] mdhd = FullBox("mdhd", 0, 0, U32(0), U32(0), U32(30000), U32(1000), U32(0));
        byte[] hdlr = FullBox("hdlr", 0, 0, U32(0), "vide"u8.ToArray(), new byte[12], new byte[] { 0 });
        byte[] mdia = Box("mdia", mdhd, hdlr, minf);

        byte[] tkhd = FullBox("tkhd", 0, 3, new byte[80]);
        BinaryPrimitives.WriteUInt32BigEndian(tkhd.AsSpan(20, 4), 1); // track_id
        byte[] trak = Box("trak", tkhd, mdia);

        byte[] mvhd = FullBox("mvhd", 0, 0, U32(0), U32(0), U32(1000), U32(1000), new byte[80]);
        byte[] moov = Box("moov", mvhd, trak);
        byte[] ftyp = Box("ftyp", "isom"u8.ToArray(), U32(512), "isom"u8.ToArray(), "mp41"u8.ToArray());

        return Concat(ftyp, moov);
    }

    private static byte[] U16(ushort v) { byte[] b = new byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); return b; }
    private static byte[] U32(uint v) { byte[] b = new byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); return b; }

    private static byte[] Box(string type, params byte[][] parts)
    {
        int len = 8;
        foreach (var p in parts) len += p.Length;
        byte[] b = new byte[len];
        BinaryPrimitives.WriteUInt32BigEndian(b.AsSpan(0, 4), (uint)len);
        Encoding.ASCII.GetBytes(type).CopyTo(b, 4);
        int pos = 8;
        foreach (var p in parts) { p.CopyTo(b, pos); pos += p.Length; }
        return b;
    }

    private static byte[] FullBox(string type, byte version, uint flags, params byte[][] parts)
    {
        byte[] vf = new byte[4];
        vf[0] = version;
        vf[1] = (byte)((flags >> 16) & 0xFF);
        vf[2] = (byte)((flags >> 8) & 0xFF);
        vf[3] = (byte)(flags & 0xFF);
        var all = new byte[parts.Length + 1][];
        all[0] = vf;
        Array.Copy(parts, 0, all, 1, parts.Length);
        return Box(type, all);
    }

    private static byte[] Concat(params byte[][] parts)
    {
        int len = 0;
        foreach (var p in parts) len += p.Length;
        byte[] b = new byte[len];
        int pos = 0;
        foreach (var p in parts) { p.CopyTo(b, pos); pos += p.Length; }
        return b;
    }

    private sealed class ImageEffectVisual : Visual
    {
        private readonly GpuTexture _texture;
        private readonly ImageEffectColorManagement _cm;

        public ImageEffectVisual(GpuTexture texture, ImageEffectColorManagement cm)
        {
            Size = new Vector2(32, 32);
            _texture = texture;
            _cm = cm;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawImageWithEffect(
                _texture,
                new Rect(0, 0, 32, 32),
                colorManagement: _cm);
        }
    }
}
