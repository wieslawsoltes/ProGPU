using System;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Browser;
using ProGPU.Media.Playback;
using ProGPU.Media.Rendering;
using ProGPU.Scene;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class ExternalTextureCompositingTests
{
    private const uint DrmFourccXr24 = 0x34325258u;
    private const uint DrmFourccNv12 = 0x3231564Eu;
    private const uint DrmFourccP010 = 0x30313050u;

    [Fact]
    public void BrowserOpcode75_EncodesAndDecodesZeroCopyImportWithColorSpaceAndFallbackFlags()
    {
        var pool = new BrowserGpuHandlePool();
        BrowserGpuHandle externalTex = pool.Allocate();
        BrowserGpuHandle fallbackTex = pool.Allocate();

        using var encoder = new BrowserGpuCommandEncoder(1024);

        uint srgbFallbackFlags =
            BrowserExternalVideoProtocol.ColorSpaceSrgb |
            BrowserExternalVideoProtocol.FlagAllowCopyFallback;
        BrowserExternalVideoProtocol.EncodeImportExternalVideoFrame(
            encoder,
            frameId: 17u,
            externalTextureHandle: externalTex,
            colorSpaceFlags: srgbFallbackFlags);

        uint p3StrictFlags =
            BrowserExternalVideoProtocol.ColorSpaceDisplayP3 |
            BrowserExternalVideoProtocol.FlagFlipY |
            BrowserExternalVideoProtocol.FlagRequireZeroCopy;
        BrowserExternalVideoProtocol.EncodeImportExternalVideoFrame(
            encoder,
            frameId: 42u,
            externalTextureHandle: externalTex,
            colorSpaceFlags: p3StrictFlags,
            fallbackTextureHandle: fallbackTex);

        encoder.Seal();

        var reader = new BrowserGpuPacketReader(encoder.WrittenSpan);
        Assert.Equal(2, reader.CommandCount);

        Assert.True(reader.TryRead(out BrowserGpuCommand cmd1));
        Assert.Equal(BrowserExternalVideoProtocol.ImportExternalVideoFrameOpcode, (ushort)cmd1.Opcode);
        Assert.True(BrowserExternalVideoProtocol.TryDecodeImportExternalVideoFrame(
            cmd1,
            out uint frameId1,
            out uint extHandle1,
            out uint flags1,
            out uint fbHandle1));
        Assert.Equal(17u, frameId1);
        Assert.Equal(externalTex.Value, extHandle1);
        Assert.Equal(srgbFallbackFlags, flags1);
        Assert.Equal(0u, fbHandle1);

        Assert.True(reader.TryRead(out BrowserGpuCommand cmd2));
        Assert.Equal(BrowserExternalVideoProtocol.ImportExternalVideoFrameOpcode, (ushort)cmd2.Opcode);
        Assert.True(BrowserExternalVideoProtocol.TryDecodeImportExternalVideoFrame(
            cmd2,
            out uint frameId2,
            out uint extHandle2,
            out uint flags2,
            out uint fbHandle2));
        Assert.Equal(42u, frameId2);
        Assert.Equal(externalTex.Value, extHandle2);
        Assert.Equal(p3StrictFlags, flags2);
        Assert.Equal(fallbackTex.Value, fbHandle2);

        Assert.False(reader.TryRead(out _));
    }

    [Fact]
    public void BrowserOpcode75_RejectsInvalidArgumentsAndTruncatedPayloads()
    {
        var pool = new BrowserGpuHandlePool();
        BrowserGpuHandle externalTex = pool.Allocate();
        using var encoder = new BrowserGpuCommandEncoder(256);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BrowserExternalVideoProtocol.EncodeImportExternalVideoFrame(encoder, 0u, externalTex));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BrowserExternalVideoProtocol.EncodeImportExternalVideoFrame(encoder, 1u, default));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            BrowserExternalVideoProtocol.EncodeImportExternalVideoFrame(encoder, 1u, externalTex, colorSpaceFlags: 0xFFu));

        // Mismatched opcode (opcode 74) and truncated opcode 75 payloads fail closed.
        var opcode74Cmd = new BrowserGpuCommand(BrowserGpuOpcode.CopyExternalMediaFrame, 0, new byte[16]);
        Assert.False(BrowserExternalVideoProtocol.TryDecodeImportExternalVideoFrame(
            opcode74Cmd, out _, out _, out _, out _));

        var truncatedCmd = new BrowserGpuCommand(
            (BrowserGpuOpcode)BrowserExternalVideoProtocol.ImportExternalVideoFrameOpcode,
            0,
            new byte[8]);
        Assert.False(BrowserExternalVideoProtocol.TryDecodeImportExternalVideoFrame(
            truncatedCmd, out _, out _, out _, out _));
    }

    [Fact]
    public void BrowserExternalVideoProtocol_ResolvesNativeZeroCopyOnWebGpuAndFallsBackOnWebGl2()
    {
        var webgpuCaps = new BrowserGpuCapabilities
        {
            IsSupported = true,
            BackendKind = "webgpu",
        };
        var webgl2Caps = new BrowserGpuCapabilities
        {
            IsSupported = true,
            BackendKind = "webgl2",
        };
        var unsupportedCaps = new BrowserGpuCapabilities
        {
            IsSupported = false,
            BackendKind = "webgpu",
        };

        Assert.Equal(
            MediaTransferMode.NativeZeroCopy,
            BrowserExternalVideoProtocol.ResolveTransferMode(webgpuCaps, supportsExternalTexture: true));
        Assert.Equal(
            MediaTransferMode.GpuCopy,
            BrowserExternalVideoProtocol.ResolveTransferMode(webgpuCaps, supportsExternalTexture: false));
        Assert.Equal(
            MediaTransferMode.GpuCopy,
            BrowserExternalVideoProtocol.ResolveTransferMode(webgl2Caps, supportsExternalTexture: true));
        Assert.Equal(
            MediaTransferMode.GpuCopy,
            BrowserExternalVideoProtocol.ResolveTransferMode(unsupportedCaps, supportsExternalTexture: true));
        Assert.Equal(
            MediaTransferMode.GpuCopy,
            BrowserExternalVideoProtocol.ResolveTransferMode(null, supportsExternalTexture: true));
    }

    [Fact]
    public void ExternalTextureDescriptors_SupportIOSurfaceDmaBufAhbAndDxgiKeyedMutex()
    {
        var iosurface = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.IOSurface,
            new nint(0x1001),
            1920,
            1080,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true);
        Assert.Equal(ProGpuExternalTextureHandleKind.IOSurface, iosurface.HandleKind);
        Assert.False(iosurface.UsesKeyedMutex);

        var dmaXr24 = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.DmaBuf,
            new nint(11),
            1280,
            720,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Straight,
            IsInitialized: true)
        {
            DmaBuf = new ProGpuDmaBufDescriptor(
                DrmFourccXr24,
                DrmModifier: 0x0100_0000_0000_0001UL,
                PlaneCount: 1,
                Plane0: new ProGpuDmaBufPlane(11, 0, 1280 * 4)),
        };
        Assert.Equal(DrmFourccXr24, dmaXr24.DmaBuf.DrmFormat);
        Assert.Equal(11, dmaXr24.DmaBuf.GetPlane(0).FileDescriptor);
        Assert.Throws<ArgumentOutOfRangeException>(() => dmaXr24.DmaBuf.GetPlane(4));

        var dmaNv12 = new ProGpuDmaBufDescriptor(
            DrmFourccNv12,
            DrmModifier: 0UL,
            PlaneCount: 2,
            Plane0: new ProGpuDmaBufPlane(12, 0, 1920),
            Plane1: new ProGpuDmaBufPlane(12, 1920UL * 1080UL, 1920));
        Assert.Equal(2u, dmaNv12.PlaneCount);
        Assert.Equal(1920UL * 1080UL, dmaNv12.GetPlane(1).Offset);

        var dmaP010 = new ProGpuDmaBufDescriptor(
            DrmFourccP010,
            DrmModifier: 0UL,
            PlaneCount: 2,
            Plane0: new ProGpuDmaBufPlane(13, 0, 7680),
            Plane1: new ProGpuDmaBufPlane(14, 0, 7680));
        Assert.Equal(DrmFourccP010, dmaP010.DrmFormat);
        Assert.Equal(14, dmaP010.GetPlane(1).FileDescriptor);

        var ahb = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.AndroidHardwareBuffer,
            new nint(0x2002),
            1080,
            2400,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true);
        Assert.Equal(ProGpuExternalTextureHandleKind.AndroidHardwareBuffer, ahb.HandleKind);

        var dxgi = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.DxgiSharedHandle,
            new nint(0x3003),
            2560,
            1440,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true)
        {
            UsesKeyedMutex = true,
        };
        Assert.True(dxgi.UsesKeyedMutex);
    }

    [Fact]
    public void ExternalMediaAndPlanarMediaGpuFrames_ValidateGeometryAndReleaseNativeOwnerOnce()
    {
        var owner = new CountingDisposable();
        var frameDesc = new MediaGpuFrameDescriptor(
            Sequence: 1,
            PresentationTime: TimeSpan.FromMilliseconds(33),
            Duration: TimeSpan.FromMilliseconds(33),
            Width: 1920,
            Height: 1080,
            PixelFormat: MediaVideoPixelFormat.Bgra8,
            TransferMode: MediaTransferMode.NativeZeroCopy,
            ColorInfo: new MediaColorInfo(
                MediaColorPrimaries.Bt709,
                MediaTransferFunction.Bt709,
                MediaMatrixCoefficients.Identity,
                FullRange: true));
        var extDesc = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.IOSurface,
            new nint(0xA001),
            1920,
            1080,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true);

        var frame = new ExternalMediaGpuFrame(frameDesc, extDesc, owner);
        Assert.Equal(MediaTransferMode.NativeZeroCopy, frame.Descriptor.TransferMode);
        frame.Dispose();
        frame.Dispose();
        Assert.Equal(1, owner.DisposeCount);

        // Mismatched external dimensions fail closed.
        var badExtDesc = extDesc with { Width = 1280 };
        Assert.Throws<ArgumentException>(() => new ExternalMediaGpuFrame(frameDesc, badExtDesc, new CountingDisposable()));

        // Planar NV12 & P010 frames validate half-resolution chroma plane dimensions and owner disposal.
        var planarOwner = new CountingDisposable();
        var p010FrameDesc = new MediaGpuFrameDescriptor(
            Sequence: 2,
            PresentationTime: TimeSpan.FromMilliseconds(66),
            Duration: TimeSpan.FromMilliseconds(33),
            Width: 3840,
            Height: 2160,
            PixelFormat: MediaVideoPixelFormat.P010,
            TransferMode: MediaTransferMode.NativeZeroCopy,
            ColorInfo: new MediaColorInfo(
                MediaColorPrimaries.Bt2020,
                MediaTransferFunction.Pq,
                MediaMatrixCoefficients.Bt2020NonConstantLuminance,
                FullRange: false));
        var lumaDesc = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.DxgiSharedHandle,
            new nint(0xB001),
            3840,
            2160,
            ProGpuTextureFormats.R16Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Straight,
            IsInitialized: true);
        var chromaDesc = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.DxgiSharedHandle,
            new nint(0xB002),
            1920,
            1080,
            ProGpuTextureFormats.RG16Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Straight,
            IsInitialized: true);

        var planarFrame = new ExternalPlanarMediaGpuFrame(p010FrameDesc, lumaDesc, chromaDesc, planarOwner);
        Assert.Equal(MediaVideoPixelFormat.P010, planarFrame.Descriptor.PixelFormat);
        planarFrame.Dispose();
        planarFrame.Dispose();
        Assert.Equal(1, planarOwner.DisposeCount);

        // Non-planar pixel format or mismatched chroma dimensions rejected.
        Assert.Throws<ArgumentException>(() =>
            new ExternalPlanarMediaGpuFrame(frameDesc, extDesc, chromaDesc, new CountingDisposable()));
        Assert.Throws<ArgumentException>(() =>
            new ExternalPlanarMediaGpuFrame(p010FrameDesc, lumaDesc, chromaDesc with { Width = 1000 }, new CountingDisposable()));
    }

    [Fact]
    public void MediaVideoPresentation_YuvConversionMatchesNv12AndP010ColorMatrices()
    {
        // NV12 limited range white (Y=235/255, U=128/255, V=128/255) -> (1, 1, 1) across BT.601, BT.709, BT.2020.
        foreach (MediaMatrixCoefficients matrix in new[]
        {
            MediaMatrixCoefficients.Bt601,
            MediaMatrixCoefficients.Bt709,
            MediaMatrixCoefficients.Bt2020NonConstantLuminance,
        })
        {
            var nv12Desc = new MediaGpuFrameDescriptor(
                1, TimeSpan.Zero, TimeSpan.Zero, 1920, 1080,
                MediaVideoPixelFormat.Nv12,
                MediaTransferMode.NativeZeroCopy,
                new MediaColorInfo(MediaColorPrimaries.Bt709, MediaTransferFunction.Bt709, matrix, FullRange: false));
            var yuv = MediaGpuSurfaceDrawingExtensions.GetYuvConversion(nv12Desc);
            Vector3 white = EvaluateYuv(yuv, 235f / 255f, 128f / 255f, 128f / 255f);
            Vector3 black = EvaluateYuv(yuv, 16f / 255f, 128f / 255f, 128f / 255f);
            Assert.InRange(white.X, 0.999f, 1.001f);
            Assert.InRange(white.Y, 0.999f, 1.001f);
            Assert.InRange(white.Z, 0.999f, 1.001f);
            Assert.InRange(black.X, -0.001f, 0.001f);
            Assert.InRange(black.Y, -0.001f, 0.001f);
            Assert.InRange(black.Z, -0.001f, 0.001f);
        }

        // P010 10-bit MSB-in-16-bit limited white (Y=(940<<6)/65535, U=(512<<6)/65535, V=(512<<6)/65535) -> (1, 1, 1).
        var p010Desc = new MediaGpuFrameDescriptor(
            2, TimeSpan.Zero, TimeSpan.Zero, 3840, 2160,
            MediaVideoPixelFormat.P010,
            MediaTransferMode.NativeZeroCopy,
            new MediaColorInfo(
                MediaColorPrimaries.Bt2020,
                MediaTransferFunction.Pq,
                MediaMatrixCoefficients.Bt2020NonConstantLuminance,
                FullRange: false));
        var p010Yuv = MediaGpuSurfaceDrawingExtensions.GetYuvConversion(p010Desc);
        Vector3 white10 = EvaluateYuv(p010Yuv, (940f * 64f) / 65535f, (512f * 64f) / 65535f, (512f * 64f) / 65535f);
        Vector3 black10 = EvaluateYuv(p010Yuv, (64f * 64f) / 65535f, (512f * 64f) / 65535f, (512f * 64f) / 65535f);
        Assert.InRange(white10.X, 0.999f, 1.001f);
        Assert.InRange(white10.Y, 0.999f, 1.001f);
        Assert.InRange(white10.Z, 0.999f, 1.001f);
        Assert.InRange(black10.X, -0.001f, 0.001f);
        Assert.InRange(black10.Y, -0.001f, 0.001f);
        Assert.InRange(black10.Z, -0.001f, 0.001f);
    }

    private static Vector3 EvaluateYuv(ImageEffectYuvConversion yuv, float yRaw, float cbRaw, float crRaw)
    {
        float y = (yRaw - yuv.Range.X) * yuv.Range.Y;
        float cb = (cbRaw - yuv.Range.Z) * yuv.Range.W;
        float cr = (crRaw - yuv.Range.Z) * yuv.Range.W;
        return new Vector3(
            yuv.Red.X * y + yuv.Red.Y * cb + yuv.Red.Z * cr,
            yuv.Green.X * y + yuv.Green.Y * cb + yuv.Green.Z * cr,
            yuv.Blue.X * y + yuv.Blue.Y * cb + yuv.Blue.Z * cr);
    }

    private sealed class CountingDisposable : IDisposable
    {
        public int DisposeCount { get; private set; }
        public void Dispose() => DisposeCount++;
    }
}
