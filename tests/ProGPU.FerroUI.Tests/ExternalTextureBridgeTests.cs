using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FerroUI.Host.Interop;
using ProGPU.Backend;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.FerroUI.Tests;

public sealed class ExternalTextureBridgeTests
{
    [Fact]
    public unsafe void FerroHostExternalTextureDesc_MatchesFrozen96ByteCApiLayout()
    {
        Assert.Equal(96, Unsafe.SizeOf<FerroHostExternalTextureDesc>());
        Assert.Equal(96, Marshal.SizeOf<FerroHostExternalTextureDesc>());
        Assert.Equal(96u, FerroHostExternalTextureDesc.ExpectedStructSize);

        Assert.Equal((nint)0, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.StructSize)));
        Assert.Equal((nint)4, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.HandleKind)));
        Assert.Equal((nint)8, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.PixelFormat)));
        Assert.Equal((nint)12, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.ColorSpace)));
        Assert.Equal((nint)16, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.Width)));
        Assert.Equal((nint)20, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.Height)));
        Assert.Equal((nint)24, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.PrimaryHandle)));
        Assert.Equal((nint)32, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.SecondaryHandle)));
        Assert.Equal((nint)40, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.PrimaryStride)));
        Assert.Equal((nint)44, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.SecondaryStride)));
        Assert.Equal((nint)48, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.DrmFourcc)));
        Assert.Equal((nint)52, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.FenceKind)));
        Assert.Equal((nint)56, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.DrmModifier)));
        Assert.Equal((nint)64, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.FenceHandle)));
        Assert.Equal((nint)72, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.AcquireKey)));
        Assert.Equal((nint)80, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.ReleaseKey)));
        Assert.Equal((nint)88, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.HdrMaxLuminanceNits)));
        Assert.Equal((nint)92, Marshal.OffsetOf<FerroHostExternalTextureDesc>(nameof(FerroHostExternalTextureDesc.Flags)));

        // Capability bit 31 and FerroHostApi v1.5 table size (header 8 bytes + 80 function pointers).
        Assert.Equal(1UL << 31, (ulong)FerroHostCapabilities.ExternalTextures);
        Assert.Equal(8 + 80 * sizeof(nint), sizeof(FerroHostApi));

        // Enum ABI discriminants matching progpu_native_external_texture.h & video.rs.
        Assert.Equal(1u, (uint)FerroHostExternalTextureHandleKind.IOSurface);
        Assert.Equal(2u, (uint)FerroHostExternalTextureHandleKind.DmaBuf);
        Assert.Equal(3u, (uint)FerroHostExternalTextureHandleKind.AHardwareBuffer);
        Assert.Equal(4u, (uint)FerroHostExternalTextureHandleKind.DxgiSharedHandle);
        Assert.Equal(5u, (uint)FerroHostExternalTextureHandleKind.DawnSharedMemory);
        Assert.Equal(6u, (uint)FerroHostExternalTextureHandleKind.SameDeviceView);
        Assert.Equal(7u, (uint)FerroHostExternalTextureHandleKind.WebGpuVideoFrame);

        Assert.Equal(1u, (uint)FerroHostExternalFenceKind.MetalSharedEvent);
        Assert.Equal(2u, (uint)FerroHostExternalFenceKind.SyncFd);
        Assert.Equal(3u, (uint)FerroHostExternalFenceKind.DxgiKeyedMutex);
        Assert.Equal(4u, (uint)FerroHostExternalFenceKind.D3D12FenceNtHandle);
        Assert.Equal(5u, (uint)FerroHostExternalFenceKind.DawnSharedFence);

        Assert.Equal(1u, (uint)FerroHostExternalPixelFormat.Rgba8);
        Assert.Equal(2u, (uint)FerroHostExternalPixelFormat.Bgra8);
        Assert.Equal(3u, (uint)FerroHostExternalPixelFormat.Nv12);
        Assert.Equal(4u, (uint)FerroHostExternalPixelFormat.P010);
        Assert.Equal(5u, (uint)FerroHostExternalPixelFormat.Rgba16F);

        Assert.Equal(0u, (uint)FerroHostExternalColorSpace.Srgb);
        Assert.Equal(1u, (uint)FerroHostExternalColorSpace.Bt601Limited);
        Assert.Equal(2u, (uint)FerroHostExternalColorSpace.Bt601Full);
        Assert.Equal(3u, (uint)FerroHostExternalColorSpace.Bt709Limited);
        Assert.Equal(4u, (uint)FerroHostExternalColorSpace.Bt709Full);
        Assert.Equal(5u, (uint)FerroHostExternalColorSpace.Bt2020PqLimited);
        Assert.Equal(6u, (uint)FerroHostExternalColorSpace.Bt2020PqFull);
    }

    [Fact]
    public void BridgeTranslatesAllSevenHandleKindsIncludingProGpuBackendDescriptors()
    {
        // 1. Apple IOSurface (translated from ProGpuExternalTextureDescriptor)
        var backendIos = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.IOSurface,
            new nint(0x1111_0001),
            1920,
            1080,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true);
        var iosDesc = TranslateFromBackend(backendIos, metalSharedEvent: new nint(0x2222_0001), signaledValue: 9);
        Assert.True(FerroExternalTextureBridge.TryValidate(iosDesc, out string? err), err);
        Assert.Equal(FerroHostExternalTextureHandleKind.IOSurface, iosDesc.HandleKind);
        Assert.Equal(FerroHostExternalPixelFormat.Bgra8, iosDesc.PixelFormat);
        Assert.Equal(FerroHostExternalFenceKind.MetalSharedEvent, iosDesc.FenceKind);
        Assert.Equal(9ul, iosDesc.AcquireKey);

        // 2a. Linux DMA-BUF XR24 (single-plane)
        var backendDmaXr24 = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.DmaBuf,
            new nint(12),
            1280,
            720,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Straight,
            IsInitialized: true)
        {
            DmaBuf = new ProGpuDmaBufDescriptor(
                FerroHostDrmFormats.Xrgb8888,
                DrmModifier: 0x0100_0000_0000_0001UL,
                PlaneCount: 1,
                Plane0: new ProGpuDmaBufPlane(FileDescriptor: 12, Offset: 0, Stride: 1280 * 4)),
        };
        var dmaXr24 = TranslateFromBackend(backendDmaXr24, syncFd: 19);
        Assert.True(FerroExternalTextureBridge.TryValidate(dmaXr24, out err), err);
        Assert.Equal(FerroHostExternalTextureHandleKind.DmaBuf, dmaXr24.HandleKind);
        Assert.Equal(FerroHostDrmFormats.Xrgb8888, dmaXr24.DrmFourcc);
        Assert.Equal(1280u * 4u, dmaXr24.PrimaryStride);
        Assert.Equal(FerroHostExternalFenceKind.SyncFd, dmaXr24.FenceKind);
        Assert.Equal(19ul, dmaXr24.FenceHandle);

        // 2b. Linux DMA-BUF NV12 (dual-plane BT.709 limited)
        var dmaNv12 = FerroExternalTextureBridge.CreateDmaBufDescriptor(
            primaryFd: 21,
            width: 1920,
            height: 1080,
            primaryStride: 1920,
            drmFourcc: FerroHostDrmFormats.Nv12,
            pixelFormat: FerroHostExternalPixelFormat.Nv12,
            drmModifier: 0UL,
            secondaryFd: 21,
            secondaryStride: 1920,
            colorSpace: FerroHostExternalColorSpace.Bt709Limited,
            syncFd: 22);
        Assert.True(FerroExternalTextureBridge.TryValidate(dmaNv12, out err), err);
        Assert.True(FerroExternalTextureBridge.IsPlanarFormat(dmaNv12.PixelFormat));
        Assert.Equal(1920u, dmaNv12.SecondaryStride);

        // 2c. Linux DMA-BUF P010 (dual-plane BT.2020 PQ HDR10)
        var dmaP010 = FerroExternalTextureBridge.CreateDmaBufDescriptor(
            primaryFd: 23,
            width: 3840,
            height: 2160,
            primaryStride: 7680,
            drmFourcc: FerroHostDrmFormats.P010,
            pixelFormat: FerroHostExternalPixelFormat.P010,
            secondaryFd: 24,
            secondaryStride: 7680,
            colorSpace: FerroHostExternalColorSpace.Bt2020PqLimited,
            hdrMaxLuminanceNits: 1000f);
        Assert.True(FerroExternalTextureBridge.TryValidate(dmaP010, out err), err);
        Assert.Equal(1000f, dmaP010.HdrMaxLuminanceNits);

        // 3. Android AHardwareBuffer
        var backendAhb = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.AndroidHardwareBuffer,
            new nint(0x3333_0001),
            1080,
            2400,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true);
        var ahbDesc = TranslateFromBackend(backendAhb, syncFd: 31);
        Assert.True(FerroExternalTextureBridge.TryValidate(ahbDesc, out err), err);
        Assert.Equal(FerroHostExternalTextureHandleKind.AHardwareBuffer, ahbDesc.HandleKind);
        Assert.Equal(FerroHostExternalFenceKind.SyncFd, ahbDesc.FenceKind);

        // 4. Windows DXGI SharedHandle + KeyedMutex
        var backendDxgi = new ProGpuExternalTextureDescriptor(
            ProGpuExternalTextureHandleKind.DxgiSharedHandle,
            new nint(0x4444_0001),
            2560,
            1440,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding,
            GpuTextureAlphaMode.Premultiplied,
            IsInitialized: true)
        {
            UsesKeyedMutex = true,
        };
        var dxgiDesc = TranslateFromBackend(backendDxgi, acquireKey: 1, releaseKey: 2);
        Assert.True(FerroExternalTextureBridge.TryValidate(dxgiDesc, out err), err);
        Assert.Equal(FerroHostExternalTextureHandleKind.DxgiSharedHandle, dxgiDesc.HandleKind);
        Assert.True(dxgiDesc.Flags.HasFlag(FerroHostExternalTextureFlags.UsesKeyedMutex));
        Assert.Equal(FerroHostExternalFenceKind.DxgiKeyedMutex, dxgiDesc.FenceKind);
        Assert.Equal(1ul, dxgiDesc.AcquireKey);
        Assert.Equal(2ul, dxgiDesc.ReleaseKey);

        // 5. Dawn SharedTextureMemory
        var dawnDesc = FerroExternalTextureBridge.CreateDawnSharedMemoryDescriptor(
            new nint(0x5555_0001),
            1920,
            1080,
            FerroHostExternalPixelFormat.Rgba16F,
            FerroHostExternalColorSpace.Bt2020PqFull,
            sharedFenceHandle: new nint(0x5555_0002),
            signaledValue: 77,
            hdrMaxLuminanceNits: 4000f);
        Assert.True(FerroExternalTextureBridge.TryValidate(dawnDesc, out err), err);
        Assert.Equal(FerroHostExternalFenceKind.DawnSharedFence, dawnDesc.FenceKind);

        // 6. Same-device WebGPU Texture/View (e.g. SharedGpuTextureSource handle)
        var sameDevDesc = FerroExternalTextureBridge.CreateSameDeviceTextureDescriptor(
            new nint(0x6666_0001),
            1920,
            1080,
            FerroHostExternalPixelFormat.Nv12,
            chromaViewHandle: new nint(0x6666_0002),
            colorSpace: FerroHostExternalColorSpace.Bt709Limited,
            flags: FerroHostExternalTextureFlags.PremultipliedAlpha
                | FerroHostExternalTextureFlags.IsInitialized
                | FerroHostExternalTextureFlags.UnfilterablePlanar);
        Assert.True(FerroExternalTextureBridge.TryValidate(sameDevDesc, out err), err);

        // 7. Browser WebGPU VideoFrame
        var webDesc = FerroExternalTextureBridge.CreateWebGpuVideoFrameDescriptor(
            videoFrameOrMediaId: 42ul,
            width: 1920,
            height: 1080,
            colorSpace: FerroHostExternalColorSpace.Srgb,
            flipY: true);
        Assert.True(FerroExternalTextureBridge.TryValidate(webDesc, out err), err);
        Assert.True(webDesc.Flags.HasFlag(FerroHostExternalTextureFlags.FlipY));
    }

    [Fact]
    public void BridgeLifecycle_ImportsUpdatesDrawsAndReleasesNativeHandleBeforeOwner()
    {
        var events = new List<string>();
        var host = new MockExternalTextureHost(events, supported: true);
        var owner1 = new TrackingDisposable("owner1", events);
        var owner2 = new TrackingDisposable("owner2", events);
        var owner3 = new TrackingDisposable("owner3", events);

        var desc1 = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
            new nint(0xAAA1),
            1920,
            1080,
            FerroHostExternalPixelFormat.Bgra8);

        Assert.True(FerroExternalTextureBridge.TryImport(host, desc1, out FerroExternalTextureLease? lease, owner1));
        Assert.NotNull(lease);
        ulong handle = lease!.BitmapHandle;
        Assert.NotEqual(0ul, handle);
        Assert.Equal(1920u, lease.Width);
        Assert.Equal(1080u, lease.Height);
        Assert.Equal(0, owner1.DisposeCount);

        // Encode zero-copy DrawBitmap directly into FHS1 command ring.
        using (var writer = new FerroSceneWriter(256))
        {
            lease.Draw(writer, dstX: 10f, dstY: 20f, dstWidth: 640f, dstHeight: 360f, opacity: 0.9f);
            ReadOnlySpan<byte> ring = writer.GetWrittenSpan();
            Assert.True(ring.Length >= 16 + 48);
        }

        // In-place lease update swaps owner ONLY after native update succeeds.
        var desc2 = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
            new nint(0xAAA2),
            1920,
            1080,
            FerroHostExternalPixelFormat.Bgra8);
        Assert.True(lease.TryUpdateLease(desc2, owner2));
        Assert.Equal(handle, lease.BitmapHandle);
        Assert.Equal(0xAAA2ul, lease.Descriptor.PrimaryHandle);
        Assert.Equal(1, owner1.DisposeCount);
        Assert.Equal(0, owner2.DisposeCount);

        // Failed update leaves previous descriptor and owner intact and does NOT dispose rejected owner3.
        host.FailNextUpdate = true;
        var desc3 = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
            new nint(0xAAA3),
            1920,
            1080,
            FerroHostExternalPixelFormat.Bgra8);
        Assert.False(lease.TryUpdateLease(desc3, owner3));
        Assert.Equal(0xAAA2ul, lease.Descriptor.PrimaryHandle);
        Assert.Equal(0, owner2.DisposeCount);
        Assert.Equal(0, owner3.DisposeCount);

        // Deterministic release: native bitmap released strictly BEFORE producer owner2 is disposed.
        lease.Dispose();
        lease.Dispose(); // idempotent
        Assert.True(lease.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => _ = lease.BitmapHandle);
        Assert.Equal(1, owner2.DisposeCount);

        int releaseIdx = events.IndexOf($"release:{handle}");
        int owner2Idx = events.IndexOf("dispose:owner2");
        Assert.True(releaseIdx >= 0 && owner2Idx > releaseIdx, string.Join(", ", events));
    }

    [Fact]
    public void BridgeFallsBackGracefullyWhenOlderHostLacksV15Exports()
    {
        var events = new List<string>();
        var legacyHost = new MockExternalTextureHost(events, supported: false);
        var owner = new TrackingDisposable("legacy-owner", events);
        var desc = FerroExternalTextureBridge.CreateDxgiSharedHandleDescriptor(
            new nint(0x7777),
            1280,
            720,
            usesKeyedMutex: true,
            acquireKey: 0,
            releaseKey: 1);

        Assert.False(FerroExternalTextureBridge.TryImport(legacyHost, desc, out FerroExternalTextureLease? lease, owner));
        Assert.Null(lease);
        Assert.Equal(0, owner.DisposeCount);

        // Host reporting SupportsExternalTextures=true but returning false (Unsupported status) also degrades cleanly.
        var rejectingHost = new MockExternalTextureHost(events, supported: true) { FailNextImport = true };
        Assert.False(FerroExternalTextureBridge.TryImport(rejectingHost, desc, out lease, owner));
        Assert.Null(lease);
        Assert.Equal(0, owner.DisposeCount);

        // Throwing Import API surfaces FerroHostStatus.Unsupported cleanly.
        var ex = Assert.Throws<FerroHostException>(() => FerroExternalTextureBridge.Import(legacyHost, desc, owner));
        Assert.Equal(FerroHostStatus.Unsupported, ex.Status);
        Assert.Equal(0, owner.DisposeCount);
    }

    [Fact]
    public void BridgeValidationRejectsInvalidDescriptorsFailClosed()
    {
        var valid = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(new nint(0x100), 1920, 1080);

        var badSize = valid;
        badSize.StructSize = 64;
        Assert.False(FerroExternalTextureBridge.TryValidate(badSize, out _));

        var badKind = valid;
        badKind.HandleKind = FerroHostExternalTextureHandleKind.None;
        Assert.False(FerroExternalTextureBridge.TryValidate(badKind, out _));

        var badFormat = valid;
        badFormat.PixelFormat = FerroHostExternalPixelFormat.Unknown;
        Assert.False(FerroExternalTextureBridge.TryValidate(badFormat, out _));

        var badOddPlanar = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
            new nint(0x100), 1921, 1080, FerroHostExternalPixelFormat.Nv12);
        Assert.False(FerroExternalTextureBridge.TryValidate(badOddPlanar, out _));

        var badUnfilterableRgba = valid;
        badUnfilterableRgba.Flags |= FerroHostExternalTextureFlags.UnfilterablePlanar;
        Assert.False(FerroExternalTextureBridge.TryValidate(badUnfilterableRgba, out _));

        var badHdr = valid;
        badHdr.HdrMaxLuminanceNits = -10f;
        Assert.False(FerroExternalTextureBridge.TryValidate(badHdr, out _));

        var badKeyedMutexNonDxgi = valid;
        badKeyedMutexNonDxgi.Flags |= FerroHostExternalTextureFlags.UsesKeyedMutex;
        Assert.False(FerroExternalTextureBridge.TryValidate(badKeyedMutexNonDxgi, out _));

        var badDmaNoFourcc = FerroExternalTextureBridge.CreateDmaBufDescriptor(
            primaryFd: 5, width: 64, height: 64, primaryStride: 256, drmFourcc: 0);
        Assert.False(FerroExternalTextureBridge.TryValidate(badDmaNoFourcc, out _));

        var badDmaInvalidFd = FerroExternalTextureBridge.CreateDmaBufDescriptor(
            primaryFd: -1, width: 64, height: 64, primaryStride: 256, drmFourcc: FerroHostDrmFormats.Xrgb8888);
        Assert.False(FerroExternalTextureBridge.TryValidate(badDmaInvalidFd, out _));

        var badSameDevicePlanar = FerroExternalTextureBridge.CreateSameDeviceTextureDescriptor(
            new nint(0x100), 1280, 720, FerroHostExternalPixelFormat.P010, chromaViewHandle: 0);
        Assert.False(FerroExternalTextureBridge.TryValidate(badSameDevicePlanar, out _));

        var badFence = valid;
        badFence.FenceKind = FerroHostExternalFenceKind.MetalSharedEvent;
        badFence.FenceHandle = 0;
        Assert.False(FerroExternalTextureBridge.TryValidate(badFence, out _));

        // Rotation encoding helper round-trip
        var rotated = FerroExternalTextureBridge.WithRotationQuarterTurns(
            FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.OriginBottomLeft,
            3);
        Assert.Equal(3u, FerroExternalTextureBridge.GetRotationQuarterTurns(rotated));
        Assert.True(rotated.HasFlag(FerroHostExternalTextureFlags.OriginBottomLeft));
    }

    [Fact]
    public void IOSurfaceDescriptor_PacksPlaneIndicesWithoutClobberingPrimaryStride()
    {
        var desc = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
            new nint(0x4000_0001),
            1920,
            1080,
            FerroHostExternalPixelFormat.Nv12,
            FerroHostExternalColorSpace.Bt709Limited,
            primaryPlaneIndex: 1u,
            secondaryPlaneIndex: 2u);

        Assert.True(FerroExternalTextureBridge.TryValidate(desc, out string? err), err);
        Assert.Equal(0u, desc.PrimaryStride);
        Assert.Equal(0u, desc.SecondaryStride);
        Assert.Equal(FerroExternalTextureBridge.PackIOSurfacePlaneIndices(1u, 2u), desc.SecondaryHandle);
        Assert.Equal(1u, FerroExternalTextureBridge.GetIOSurfacePrimaryPlaneIndex(desc));
        Assert.Equal(2u, FerroExternalTextureBridge.GetIOSurfaceSecondaryPlaneIndex(desc));

        // Explicit byte strides remain completely independent of packed plane indices.
        desc.PrimaryStride = 1920u;
        desc.SecondaryStride = 1920u;
        Assert.True(FerroExternalTextureBridge.TryValidate(desc, out err), err);
        Assert.Equal(1u, FerroExternalTextureBridge.GetIOSurfacePrimaryPlaneIndex(desc));
        Assert.Equal(2u, FerroExternalTextureBridge.GetIOSurfaceSecondaryPlaneIndex(desc));

        // Plane indices >= MaxIOSurfacePlanes (4) are rejected fail-closed.
        var badPrimaryPlane = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
            new nint(0x4000_0001), 1920, 1080, primaryPlaneIndex: FerroExternalTextureBridge.MaxIOSurfacePlanes);
        Assert.False(FerroExternalTextureBridge.TryValidate(badPrimaryPlane, out _));

        var badSecondaryPlane = FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
            new nint(0x4000_0001), 1920, 1080, FerroHostExternalPixelFormat.Nv12, secondaryPlaneIndex: 4u);
        Assert.False(FerroExternalTextureBridge.TryValidate(badSecondaryPlane, out _));
    }

    [Fact]
    public void DmaBufAndSyncFd_AcceptValidFdZeroAndUseUlongMaxSentinelForAbsentFd()
    {
        Assert.Equal(ulong.MaxValue, FerroExternalTextureBridge.InvalidNativeHandle);
        Assert.Equal(ulong.MaxValue, FerroExternalTextureBridge.InvalidFd);
        Assert.True(FerroExternalTextureBridge.IsValidPosixFd(0ul));
        Assert.True(FerroExternalTextureBridge.IsValidPosixFd((ulong)int.MaxValue));
        Assert.False(FerroExternalTextureBridge.IsValidPosixFd(FerroExternalTextureBridge.InvalidNativeHandle));
        Assert.False(FerroExternalTextureBridge.IsValidPosixFd((ulong)int.MaxValue + 1ul));

        // Valid POSIX fd == 0 for both DMA-BUF primary and SyncFd; absent secondaryFd uses InvalidNativeHandle (not 0).
        var fdZeroSingle = FerroExternalTextureBridge.CreateDmaBufDescriptor(
            primaryFd: 0,
            width: 64,
            height: 64,
            primaryStride: 256,
            drmFourcc: FerroHostDrmFormats.Argb8888,
            secondaryFd: -1,
            syncFd: 0);
        Assert.Equal(0ul, fdZeroSingle.PrimaryHandle);
        Assert.Equal(FerroExternalTextureBridge.InvalidNativeHandle, fdZeroSingle.SecondaryHandle);
        Assert.Equal(FerroHostExternalFenceKind.SyncFd, fdZeroSingle.FenceKind);
        Assert.Equal(0ul, fdZeroSingle.FenceHandle);
        Assert.True(FerroExternalTextureBridge.TryValidate(fdZeroSingle, out string? err), err);

        // Dual-plane NV12 with explicit secondaryFd == 0 stays distinct from absent InvalidNativeHandle.
        var fdZeroDual = FerroExternalTextureBridge.CreateDmaBufDescriptor(
            primaryFd: 0,
            width: 128,
            height: 128,
            primaryStride: 128,
            drmFourcc: FerroHostDrmFormats.Nv12,
            pixelFormat: FerroHostExternalPixelFormat.Nv12,
            secondaryFd: 0,
            secondaryStride: 128,
            syncFd: 0);
        Assert.Equal(0ul, fdZeroDual.PrimaryHandle);
        Assert.Equal(0ul, fdZeroDual.SecondaryHandle);
        Assert.True(FerroExternalTextureBridge.TryValidate(fdZeroDual, out err), err);

        // Negative primaryFd encodes InvalidNativeHandle and fails validation.
        var badPrimaryNeg = FerroExternalTextureBridge.CreateDmaBufDescriptor(
            primaryFd: -2,
            width: 64,
            height: 64,
            primaryStride: 256,
            drmFourcc: FerroHostDrmFormats.Argb8888);
        Assert.Equal(FerroExternalTextureBridge.InvalidNativeHandle, badPrimaryNeg.PrimaryHandle);
        Assert.False(FerroExternalTextureBridge.TryValidate(badPrimaryNeg, out _));

        // Out-of-range DMA-BUF secondary fd (neither 0..int.MaxValue nor InvalidNativeHandle) fails validation.
        var badSecondaryRange = fdZeroSingle;
        badSecondaryRange.SecondaryHandle = (ulong)int.MaxValue + 1ul;
        Assert.False(FerroExternalTextureBridge.TryValidate(badSecondaryRange, out _));

        // SyncFd with InvalidNativeHandle fails validation; AHardwareBuffer with syncFd == 0 passes.
        var badSyncFd = fdZeroSingle;
        badSyncFd.FenceKind = FerroHostExternalFenceKind.SyncFd;
        badSyncFd.FenceHandle = FerroExternalTextureBridge.InvalidNativeHandle;
        Assert.False(FerroExternalTextureBridge.TryValidate(badSyncFd, out _));

        var ahbSyncZero = FerroExternalTextureBridge.CreateAndroidHardwareBufferDescriptor(
            new nint(0x5000_0001), 64, 64, syncFd: 0);
        Assert.Equal(FerroHostExternalFenceKind.SyncFd, ahbSyncZero.FenceKind);
        Assert.Equal(0ul, ahbSyncZero.FenceHandle);
        Assert.True(FerroExternalTextureBridge.TryValidate(ahbSyncZero, out err), err);
    }

    private static FerroHostExternalTextureDesc TranslateFromBackend(
        in ProGpuExternalTextureDescriptor backend,
        nint metalSharedEvent = 0,
        ulong signaledValue = 0,
        int syncFd = -1,
        ulong acquireKey = 0,
        ulong releaseKey = 0)
    {
        FerroHostExternalPixelFormat fmt = backend.Format switch
        {
            TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb => FerroHostExternalPixelFormat.Bgra8,
            TextureFormat.Rgba16float => FerroHostExternalPixelFormat.Rgba16F,
            _ => FerroHostExternalPixelFormat.Rgba8,
        };
        FerroHostExternalTextureFlags flags = FerroHostExternalTextureFlags.None;
        if (backend.AlphaMode == GpuTextureAlphaMode.Premultiplied)
        {
            flags |= FerroHostExternalTextureFlags.PremultipliedAlpha;
        }
        if (backend.IsInitialized)
        {
            flags |= FerroHostExternalTextureFlags.IsInitialized;
        }

        return backend.HandleKind switch
        {
            ProGpuExternalTextureHandleKind.IOSurface => FerroExternalTextureBridge.CreateIOSurfaceDescriptor(
                backend.Handle,
                backend.Width,
                backend.Height,
                fmt,
                metalSharedEvent: metalSharedEvent,
                signaledValue: signaledValue,
                flags: flags),
            ProGpuExternalTextureHandleKind.DmaBuf => FerroExternalTextureBridge.CreateDmaBufDescriptor(
                primaryFd: backend.DmaBuf.PlaneCount > 0 ? backend.DmaBuf.Plane0.FileDescriptor : (int)backend.Handle,
                width: backend.Width,
                height: backend.Height,
                primaryStride: backend.DmaBuf.Plane0.Stride,
                drmFourcc: backend.DmaBuf.DrmFormat,
                pixelFormat: fmt,
                drmModifier: backend.DmaBuf.DrmModifier,
                secondaryFd: backend.DmaBuf.PlaneCount > 1 ? backend.DmaBuf.Plane1.FileDescriptor : -1,
                secondaryStride: backend.DmaBuf.PlaneCount > 1 ? backend.DmaBuf.Plane1.Stride : 0u,
                syncFd: syncFd,
                flags: flags),
            ProGpuExternalTextureHandleKind.AndroidHardwareBuffer => FerroExternalTextureBridge.CreateAndroidHardwareBufferDescriptor(
                backend.Handle,
                backend.Width,
                backend.Height,
                fmt,
                syncFd: syncFd,
                flags: flags),
            ProGpuExternalTextureHandleKind.DxgiSharedHandle => FerroExternalTextureBridge.CreateDxgiSharedHandleDescriptor(
                backend.Handle,
                backend.Width,
                backend.Height,
                fmt,
                usesKeyedMutex: backend.UsesKeyedMutex,
                acquireKey: acquireKey,
                releaseKey: releaseKey,
                flags: flags),
            _ => throw new ArgumentOutOfRangeException(nameof(backend)),
        };
    }

    private sealed class TrackingDisposable(string name, List<string> log) : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            DisposeCount++;
            log.Add($"dispose:{name}");
        }
    }

    private sealed class MockExternalTextureHost(List<string> log, bool supported) : IFerroExternalTextureHost
    {
        private ulong _nextHandle = 0x0001_0000_0000_0001UL;

        public bool SupportsExternalTextures => supported;
        public bool FailNextImport { get; set; }
        public bool FailNextUpdate { get; set; }

        public bool TryImportExternalTexture(in FerroHostExternalTextureDesc desc, out ulong bitmapHandle)
        {
            if (!supported || FailNextImport)
            {
                FailNextImport = false;
                bitmapHandle = 0;
                return false;
            }
            bitmapHandle = _nextHandle++;
            log.Add($"import:{bitmapHandle}:{desc.HandleKind}");
            return true;
        }

        public bool TryUpdateExternalTextureLease(ulong bitmapHandle, in FerroHostExternalTextureDesc desc)
        {
            if (!supported || FailNextUpdate)
            {
                FailNextUpdate = false;
                return false;
            }
            log.Add($"update:{bitmapHandle}:{desc.PrimaryHandle}");
            return true;
        }

        public bool TryReleaseExternalTexture(ulong bitmapHandle)
        {
            log.Add($"release:{bitmapHandle}");
            return true;
        }
    }
}
