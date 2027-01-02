using System;
using System.Threading;

namespace FerroUI.Host.Interop;

/// <summary>
/// Abstraction over a native FerroUI Host renderer supporting Host C ABI v1.5 zero-copy
/// external texture import, lease update, and deterministic release.
/// Implemented directly by <see cref="FerroRenderer"/> and mockable for unit tests.
/// </summary>
public interface IFerroExternalTextureHost
{
    /// <summary>
    /// Returns <see langword="true"/> when the host supports zero-copy external texture import
    /// (Host C ABI v1.5, slots 77..79). Returns <see langword="false"/> on older v1.0..v1.4 binaries.
    /// </summary>
    bool SupportsExternalTextures { get; }

    /// <summary>
    /// Imports a native GPU surface into the host renderer with zero CPU readback.
    /// Returns <see langword="false"/> cleanly when unsupported so callers can fall back.
    /// </summary>
    bool TryImportExternalTexture(in FerroHostExternalTextureDesc desc, out ulong bitmapHandle);

    /// <summary>
    /// Updates an existing imported external texture bitmap handle in place with a new native lease/fence.
    /// Returns <see langword="false"/> cleanly when unsupported.
    /// </summary>
    bool TryUpdateExternalTextureLease(ulong bitmapHandle, in FerroHostExternalTextureDesc desc);

    /// <summary>
    /// Releases an imported external texture bitmap handle on the host renderer.
    /// </summary>
    bool TryReleaseExternalTexture(ulong bitmapHandle);
}

/// <summary>
/// Deterministic RAII ownership lease for a zero-copy external texture imported into a
/// FerroUI Host renderer via Host C ABI v1.5. Releases the native host bitmap handle before
/// disposing any producer-owned backing lease so the GPU never reads recycled memory.
/// </summary>
public sealed class FerroExternalTextureLease : IDisposable
{
    private readonly IFerroExternalTextureHost _host;
    private long _bitmapHandle;
    private FerroHostExternalTextureDesc _descriptor;
    private IDisposable? _ownerLease;

    internal FerroExternalTextureLease(
        IFerroExternalTextureHost host,
        ulong bitmapHandle,
        in FerroHostExternalTextureDesc descriptor,
        IDisposable? ownerLease)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        if (bitmapHandle == FerroHostConstants.HandleNull)
        {
            throw new ArgumentException("Imported bitmap handle must not be null (0).", nameof(bitmapHandle));
        }

        _bitmapHandle = unchecked((long)bitmapHandle);
        _descriptor = descriptor;
        _ownerLease = ownerLease;
    }

    /// <summary>Returns <see langword="true"/> once this external texture lease has been released.</summary>
    public bool IsDisposed => Volatile.Read(ref _bitmapHandle) == 0L;

    /// <summary>
    /// Live 64-bit <c>FerroHostHandle</c> usable directly with <see cref="FerroSceneWriter.DrawBitmap(ulong, float, float, float, float, float, float, float, float, float)"/>.
    /// </summary>
    public ulong BitmapHandle
    {
        get
        {
            long raw = Volatile.Read(ref _bitmapHandle);
            ObjectDisposedException.ThrowIf(raw == 0L, this);
            return unchecked((ulong)raw);
        }
    }

    /// <summary>Most recently imported or updated external texture descriptor.</summary>
    public FerroHostExternalTextureDesc Descriptor => _descriptor;

    /// <summary>Texture width in pixels.</summary>
    public uint Width => _descriptor.Width;

    /// <summary>Texture height in pixels.</summary>
    public uint Height => _descriptor.Height;

    /// <summary>
    /// Updates this live external texture lease in place with a new native surface/fence descriptor
    /// (zero allocation, zero CPU readback, preserves <see cref="BitmapHandle"/> across retained draw lists).
    /// When <paramref name="nextOwnerLease"/> is supplied, the previous owner lease is disposed only
    /// after the native update succeeds; <paramref name="nextOwnerLease"/> is left untouched on failure.
    /// </summary>
    public bool TryUpdateLease(in FerroHostExternalTextureDesc nextDesc, IDisposable? nextOwnerLease = null)
    {
        ulong handle = BitmapHandle;
        FerroHostExternalTextureDesc normalized = FerroExternalTextureBridge.NormalizeAndValidate(nextDesc);

        if (!_host.TryUpdateExternalTextureLease(handle, normalized))
        {
            return false;
        }

        _descriptor = normalized;
        if (!ReferenceEquals(_ownerLease, nextOwnerLease))
        {
            IDisposable? previous = Interlocked.Exchange(ref _ownerLease, nextOwnerLease);
            previous?.Dispose();
        }
        return true;
    }

    /// <summary>
    /// Encodes a zero-copy <see cref="FerroHostSceneOp.DrawBitmap"/> command sampling this external texture.
    /// </summary>
    public void Draw(
        FerroSceneWriter writer,
        float dstX,
        float dstY,
        float dstWidth,
        float dstHeight,
        float opacity = 1f)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.DrawBitmap(
            BitmapHandle,
            0f,
            0f,
            _descriptor.Width,
            _descriptor.Height,
            dstX,
            dstY,
            dstWidth,
            dstHeight,
            opacity);
    }

    /// <summary>
    /// Encodes a zero-copy <see cref="FerroHostSceneOp.DrawBitmap"/> command with explicit source rectangle.
    /// </summary>
    public void Draw(
        FerroSceneWriter writer,
        float srcX,
        float srcY,
        float srcWidth,
        float srcHeight,
        float dstX,
        float dstY,
        float dstWidth,
        float dstHeight,
        float opacity = 1f)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.DrawBitmap(
            BitmapHandle,
            srcX,
            srcY,
            srcWidth,
            srcHeight,
            dstX,
            dstY,
            dstWidth,
            dstHeight,
            opacity);
    }

    public void Dispose()
    {
        long raw = Interlocked.Exchange(ref _bitmapHandle, 0L);
        if (raw == 0L)
        {
            return;
        }

        try
        {
            _ = _host.TryReleaseExternalTexture(unchecked((ulong)raw));
        }
        finally
        {
            IDisposable? owner = Interlocked.Exchange(ref _ownerLease, null);
            owner?.Dispose();
        }
    }
}

/// <summary>
/// Zero-dependency Host C ABI v1.5 external texture descriptor builder, validator, and lifecycle bridge.
/// Imports native OS/GPU handles (IOSurface, Linux DMA-BUF, Android AHardwareBuffer, Windows DXGI
/// SharedHandle + KeyedMutex, Dawn SharedTextureMemory, same-device WebGPU Texture/View, and Browser
/// WebGPU VideoFrame) into a <see cref="FerroRenderer"/> with zero CPU RGBA8 readback and graceful
/// capability fallback when running against older v1.0..v1.4 native host libraries.
/// </summary>
public static class FerroExternalTextureBridge
{
    /// <summary>
    /// Sentinel value representing an absent or invalid POSIX file descriptor (<c>u64::MAX</c> / <c>(ulong)-1</c>).
    /// Distinct from <c>0</c>, which is a valid POSIX file descriptor (<c>fd == 0</c>).
    /// </summary>
    public const ulong InvalidNativeHandle = ulong.MaxValue;

    /// <summary>Sentinel value representing an invalid POSIX file descriptor (<c>-1</c>).</summary>
    public const ulong InvalidFd = InvalidNativeHandle;

    /// <summary>Maximum number of IOSurface planes supported by the native external texture contract (<c>0..3</c>).</summary>
    public const uint MaxIOSurfacePlanes = 4u;

    /// <summary>Returns <see langword="true"/> when <paramref name="handle"/> encodes a valid non-negative POSIX file descriptor (including <c>0</c>).</summary>
    public static bool IsValidPosixFd(ulong handle)
        => handle <= (ulong)int.MaxValue;

    /// <summary>
    /// Packs primary and secondary IOSurface plane indices (<c>0..3</c>) into
    /// <see cref="FerroHostExternalTextureDesc.SecondaryHandle"/> (low 32 bits = primary plane,
    /// high 32 bits = secondary plane) without clobbering <see cref="FerroHostExternalTextureDesc.PrimaryStride"/>.
    /// </summary>
    public static ulong PackIOSurfacePlaneIndices(uint primaryPlaneIndex, uint secondaryPlaneIndex = 0u)
        => ((ulong)secondaryPlaneIndex << 32) | primaryPlaneIndex;

    /// <summary>Extracts the primary IOSurface plane index encoded in <see cref="FerroHostExternalTextureDesc.SecondaryHandle"/>.</summary>
    public static uint GetIOSurfacePrimaryPlaneIndex(in FerroHostExternalTextureDesc desc)
        => (uint)(desc.SecondaryHandle & 0xFFFF_FFFFul);

    /// <summary>Extracts the secondary IOSurface plane index encoded in <see cref="FerroHostExternalTextureDesc.SecondaryHandle"/>.</summary>
    public static uint GetIOSurfaceSecondaryPlaneIndex(in FerroHostExternalTextureDesc desc)
        => (uint)(desc.SecondaryHandle >> 32);

    /// <summary>Returns <see langword="true"/> when <paramref name="format"/> is a 4:2:0 dual-plane YCbCr format (NV12 or P010).</summary>
    public static bool IsPlanarFormat(FerroHostExternalPixelFormat format)
        => format is FerroHostExternalPixelFormat.Nv12 or FerroHostExternalPixelFormat.P010;

    /// <summary>Maps an external pixel format to its canonical DRM fourcc code.</summary>
    public static uint GetDefaultDrmFourcc(FerroHostExternalPixelFormat format, bool hasAlpha = true) => format switch
    {
        FerroHostExternalPixelFormat.Rgba8 => hasAlpha ? FerroHostDrmFormats.Abgr8888 : FerroHostDrmFormats.Xbgr8888,
        FerroHostExternalPixelFormat.Bgra8 => hasAlpha ? FerroHostDrmFormats.Argb8888 : FerroHostDrmFormats.Xrgb8888,
        FerroHostExternalPixelFormat.Nv12 => FerroHostDrmFormats.Nv12,
        FerroHostExternalPixelFormat.P010 => FerroHostDrmFormats.P010,
        FerroHostExternalPixelFormat.Rgba16F => FerroHostDrmFormats.Abgr16161616F,
        _ => 0u,
    };

    /// <summary>Extracts rotation quarter-turns (<c>0..3</c>) from <see cref="FerroHostExternalTextureFlags"/>.</summary>
    public static uint GetRotationQuarterTurns(FerroHostExternalTextureFlags flags)
        => ((uint)flags >> 7) & 0x3u;

    /// <summary>Encodes rotation quarter-turns (<c>0..3</c>) into <see cref="FerroHostExternalTextureFlags"/>.</summary>
    public static FerroHostExternalTextureFlags WithRotationQuarterTurns(
        FerroHostExternalTextureFlags flags,
        int quarterTurns)
    {
        uint cleared = (uint)flags & ~(uint)FerroHostExternalTextureFlags.RotationMask;
        uint normalized = (uint)(quarterTurns & 0x3);
        return (FerroHostExternalTextureFlags)(cleared | (normalized << 7));
    }

    /// <summary>Validates all ABI, geometry, format, handle, planar, and fence invariants of <paramref name="desc"/>.</summary>
    public static bool TryValidate(in FerroHostExternalTextureDesc desc, out string? error)
    {
        if (desc.StructSize != FerroHostExternalTextureDesc.ExpectedStructSize)
        {
            error = $"Invalid StructSize {desc.StructSize}; expected {FerroHostExternalTextureDesc.ExpectedStructSize}.";
            return false;
        }

        if (desc.HandleKind is < FerroHostExternalTextureHandleKind.IOSurface
            or > FerroHostExternalTextureHandleKind.WebGpuVideoFrame)
        {
            error = $"Unsupported HandleKind '{desc.HandleKind}'.";
            return false;
        }

        if (desc.PixelFormat is < FerroHostExternalPixelFormat.Rgba8
            or > FerroHostExternalPixelFormat.Rgba16F)
        {
            error = $"Unsupported PixelFormat '{desc.PixelFormat}'.";
            return false;
        }

        if (desc.ColorSpace > FerroHostExternalColorSpace.Bt2020PqFull)
        {
            error = $"Unsupported ColorSpace '{desc.ColorSpace}'.";
            return false;
        }

        if (desc.Width == 0 || desc.Height == 0)
        {
            error = $"External texture dimensions must be positive (got {desc.Width}x{desc.Height}).";
            return false;
        }

        bool isPlanar = IsPlanarFormat(desc.PixelFormat);
        if (isPlanar)
        {
            if (desc.Width < 2 || desc.Height < 2 || (desc.Width & 1u) != 0u || (desc.Height & 1u) != 0u)
            {
                error = $"Planar 4:2:0 format '{desc.PixelFormat}' requires even dimensions >= 2 (got {desc.Width}x{desc.Height}).";
                return false;
            }
        }
        else if ((desc.Flags & FerroHostExternalTextureFlags.UnfilterablePlanar) != 0)
        {
            error = "UnfilterablePlanar flag is only valid for planar NV12/P010 pixel formats.";
            return false;
        }

        if (!float.IsFinite(desc.HdrMaxLuminanceNits) || desc.HdrMaxLuminanceNits < 0f)
        {
            error = $"HdrMaxLuminanceNits must be finite and non-negative (got {desc.HdrMaxLuminanceNits}).";
            return false;
        }

        if (desc.HandleKind == FerroHostExternalTextureHandleKind.DmaBuf)
        {
            if (!IsValidPosixFd(desc.PrimaryHandle))
            {
                error = "DMA-BUF PrimaryHandle (fd) must be a valid non-negative POSIX file descriptor (0..int.MaxValue).";
                return false;
            }
            if (desc.SecondaryHandle != InvalidNativeHandle && !IsValidPosixFd(desc.SecondaryHandle))
            {
                error = "DMA-BUF SecondaryHandle (fd) must be a valid non-negative POSIX file descriptor or InvalidNativeHandle (ulong.MaxValue).";
                return false;
            }
            if (desc.DrmFourcc == 0)
            {
                error = "DMA-BUF descriptor requires a non-zero DrmFourcc.";
                return false;
            }
            if (desc.PrimaryStride == 0)
            {
                error = "DMA-BUF descriptor requires a non-zero PrimaryStride.";
                return false;
            }
            if (isPlanar && desc.SecondaryStride == 0)
            {
                error = $"Planar DMA-BUF format '{desc.PixelFormat}' requires a non-zero SecondaryStride.";
                return false;
            }
        }
        else if (desc.PrimaryHandle == 0)
        {
            error = $"HandleKind '{desc.HandleKind}' requires a non-zero PrimaryHandle.";
            return false;
        }

        if (desc.HandleKind == FerroHostExternalTextureHandleKind.IOSurface)
        {
            uint primaryPlane = GetIOSurfacePrimaryPlaneIndex(desc);
            uint secondaryPlane = GetIOSurfaceSecondaryPlaneIndex(desc);
            if (primaryPlane >= MaxIOSurfacePlanes || secondaryPlane >= MaxIOSurfacePlanes)
            {
                error = $"IOSurface plane indices must be < {MaxIOSurfacePlanes} (got primary={primaryPlane}, secondary={secondaryPlane}).";
                return false;
            }
        }

        if (desc.HandleKind == FerroHostExternalTextureHandleKind.SameDeviceView && isPlanar && desc.SecondaryHandle == 0)
        {
            error = $"Planar SameDeviceView format '{desc.PixelFormat}' requires a non-zero SecondaryHandle (chroma view).";
            return false;
        }

        if (desc.FenceKind > FerroHostExternalFenceKind.DawnSharedFence)
        {
            error = $"Unsupported FenceKind '{desc.FenceKind}'.";
            return false;
        }

        bool usesKeyedMutexFlag = (desc.Flags & FerroHostExternalTextureFlags.UsesKeyedMutex) != 0;
        if (usesKeyedMutexFlag && desc.HandleKind != FerroHostExternalTextureHandleKind.DxgiSharedHandle)
        {
            error = "UsesKeyedMutex flag is only valid for DxgiSharedHandle.";
            return false;
        }

        if (desc.FenceKind == FerroHostExternalFenceKind.DxgiKeyedMutex
            && desc.HandleKind != FerroHostExternalTextureHandleKind.DxgiSharedHandle)
        {
            error = "DxgiKeyedMutex fence is only valid for DxgiSharedHandle.";
            return false;
        }

        if (desc.FenceKind == FerroHostExternalFenceKind.SyncFd)
        {
            if (!IsValidPosixFd(desc.FenceHandle))
            {
                error = "SyncFd fence requires a valid non-negative POSIX file descriptor (0..int.MaxValue).";
                return false;
            }
        }
        else if (desc.FenceKind != FerroHostExternalFenceKind.None
            && desc.FenceKind != FerroHostExternalFenceKind.DxgiKeyedMutex
            && desc.FenceHandle == 0)
        {
            error = $"FenceKind '{desc.FenceKind}' requires a non-zero FenceHandle.";
            return false;
        }

        error = null;
        return true;
    }

    internal static FerroHostExternalTextureDesc NormalizeAndValidate(in FerroHostExternalTextureDesc desc)
    {
        FerroHostExternalTextureDesc normalized = desc;
        if (normalized.StructSize == 0)
        {
            normalized.StructSize = FerroHostExternalTextureDesc.ExpectedStructSize;
        }

        if (!TryValidate(normalized, out string? error))
        {
            throw new ArgumentException(error, nameof(desc));
        }

        return normalized;
    }

    /// <summary>
    /// Creates a Host C ABI v1.5 descriptor for an Apple <c>IOSurfaceRef</c> (macOS/iOS).
    /// Encodes <paramref name="primaryPlaneIndex"/> (low 32 bits) and <paramref name="secondaryPlaneIndex"/>
    /// (high 32 bits) in <see cref="FerroHostExternalTextureDesc.SecondaryHandle"/> so
    /// <see cref="FerroHostExternalTextureDesc.PrimaryStride"/> remains strictly a byte stride (0 = surface default).
    /// </summary>
    public static FerroHostExternalTextureDesc CreateIOSurfaceDescriptor(
        nint ioSurfaceRef,
        uint width,
        uint height,
        FerroHostExternalPixelFormat pixelFormat = FerroHostExternalPixelFormat.Bgra8,
        FerroHostExternalColorSpace colorSpace = FerroHostExternalColorSpace.Srgb,
        uint primaryPlaneIndex = 0u,
        uint secondaryPlaneIndex = 0u,
        nint metalSharedEvent = 0,
        ulong signaledValue = 0ul,
        float hdrMaxLuminanceNits = 0f,
        FerroHostExternalTextureFlags flags = FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.IsInitialized)
    {
        var desc = FerroHostExternalTextureDesc.CreateDefault(
            FerroHostExternalTextureHandleKind.IOSurface,
            pixelFormat,
            width,
            height,
            unchecked((ulong)ioSurfaceRef),
            colorSpace);
        desc.SecondaryHandle = PackIOSurfacePlaneIndices(primaryPlaneIndex, secondaryPlaneIndex);
        desc.PrimaryStride = 0u;
        desc.SecondaryStride = 0u;
        desc.HdrMaxLuminanceNits = hdrMaxLuminanceNits;
        desc.Flags = flags;
        if (metalSharedEvent != 0)
        {
            desc.FenceKind = FerroHostExternalFenceKind.MetalSharedEvent;
            desc.FenceHandle = unchecked((ulong)metalSharedEvent);
            desc.AcquireKey = signaledValue;
        }
        return desc;
    }

    /// <summary>
    /// Creates a Host C ABI v1.5 descriptor for a Linux DMA-BUF handle (single-plane XR24/AR24/RGBA8/RGBA16F
    /// or dual-plane NV12/P010 with optional DRM modifier and <c>sync_fd</c>).
    /// Absent POSIX file descriptors (<c>&lt; 0</c>) are encoded as <see cref="InvalidNativeHandle"/>
    /// (<c>ulong.MaxValue</c>) so valid <c>fd == 0</c> is preserved unambiguously.
    /// </summary>
    public static FerroHostExternalTextureDesc CreateDmaBufDescriptor(
        int primaryFd,
        uint width,
        uint height,
        uint primaryStride,
        uint drmFourcc,
        FerroHostExternalPixelFormat pixelFormat = FerroHostExternalPixelFormat.Bgra8,
        ulong drmModifier = 0ul,
        int secondaryFd = -1,
        uint secondaryStride = 0u,
        FerroHostExternalColorSpace colorSpace = FerroHostExternalColorSpace.Srgb,
        int syncFd = -1,
        float hdrMaxLuminanceNits = 0f,
        FerroHostExternalTextureFlags flags = FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.IsInitialized)
    {
        var desc = FerroHostExternalTextureDesc.CreateDefault(
            FerroHostExternalTextureHandleKind.DmaBuf,
            pixelFormat,
            width,
            height,
            primaryFd >= 0 ? (ulong)primaryFd : InvalidNativeHandle,
            colorSpace);
        desc.SecondaryHandle = secondaryFd >= 0 ? (ulong)secondaryFd : InvalidNativeHandle;
        desc.PrimaryStride = primaryStride;
        desc.SecondaryStride = secondaryStride;
        desc.DrmFourcc = drmFourcc;
        desc.DrmModifier = drmModifier;
        desc.HdrMaxLuminanceNits = hdrMaxLuminanceNits;
        desc.Flags = flags;
        if (syncFd >= 0)
        {
            desc.FenceKind = FerroHostExternalFenceKind.SyncFd;
            desc.FenceHandle = (ulong)syncFd;
        }
        return desc;
    }

    /// <summary>Creates a Host C ABI v1.5 descriptor for an Android <c>AHardwareBuffer*</c>.</summary>
    public static FerroHostExternalTextureDesc CreateAndroidHardwareBufferDescriptor(
        nint aHardwareBufferPtr,
        uint width,
        uint height,
        FerroHostExternalPixelFormat pixelFormat = FerroHostExternalPixelFormat.Rgba8,
        FerroHostExternalColorSpace colorSpace = FerroHostExternalColorSpace.Srgb,
        int syncFd = -1,
        float hdrMaxLuminanceNits = 0f,
        FerroHostExternalTextureFlags flags = FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.IsInitialized)
    {
        var desc = FerroHostExternalTextureDesc.CreateDefault(
            FerroHostExternalTextureHandleKind.AHardwareBuffer,
            pixelFormat,
            width,
            height,
            unchecked((ulong)aHardwareBufferPtr),
            colorSpace);
        desc.HdrMaxLuminanceNits = hdrMaxLuminanceNits;
        desc.Flags = flags;
        if (syncFd >= 0)
        {
            desc.FenceKind = FerroHostExternalFenceKind.SyncFd;
            desc.FenceHandle = (ulong)syncFd;
        }
        return desc;
    }

    /// <summary>
    /// Creates a Host C ABI v1.5 descriptor for a Windows DXGI NT shared handle with optional
    /// <c>IDXGIKeyedMutex</c> keys or D3D12 shared fence NT handle.
    /// </summary>
    public static FerroHostExternalTextureDesc CreateDxgiSharedHandleDescriptor(
        nint dxgiSharedHandle,
        uint width,
        uint height,
        FerroHostExternalPixelFormat pixelFormat = FerroHostExternalPixelFormat.Bgra8,
        FerroHostExternalColorSpace colorSpace = FerroHostExternalColorSpace.Srgb,
        bool usesKeyedMutex = false,
        ulong acquireKey = 0ul,
        ulong releaseKey = 0ul,
        nint d3d12FenceNtHandle = 0,
        float hdrMaxLuminanceNits = 0f,
        FerroHostExternalTextureFlags flags = FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.IsInitialized)
    {
        var desc = FerroHostExternalTextureDesc.CreateDefault(
            FerroHostExternalTextureHandleKind.DxgiSharedHandle,
            pixelFormat,
            width,
            height,
            unchecked((ulong)dxgiSharedHandle),
            colorSpace);
        desc.AcquireKey = acquireKey;
        desc.ReleaseKey = releaseKey;
        desc.HdrMaxLuminanceNits = hdrMaxLuminanceNits;
        desc.Flags = usesKeyedMutex
            ? (flags | FerroHostExternalTextureFlags.UsesKeyedMutex)
            : (flags & ~FerroHostExternalTextureFlags.UsesKeyedMutex);

        if (usesKeyedMutex)
        {
            desc.FenceKind = FerroHostExternalFenceKind.DxgiKeyedMutex;
            desc.FenceHandle = unchecked((ulong)dxgiSharedHandle);
        }
        else if (d3d12FenceNtHandle != 0)
        {
            desc.FenceKind = FerroHostExternalFenceKind.D3D12FenceNtHandle;
            desc.FenceHandle = unchecked((ulong)d3d12FenceNtHandle);
        }

        return desc;
    }

    /// <summary>Creates a Host C ABI v1.5 descriptor for a Dawn <c>WGPUSharedTextureMemory</c> handle.</summary>
    public static FerroHostExternalTextureDesc CreateDawnSharedMemoryDescriptor(
        nint sharedTextureMemoryHandle,
        uint width,
        uint height,
        FerroHostExternalPixelFormat pixelFormat = FerroHostExternalPixelFormat.Bgra8,
        FerroHostExternalColorSpace colorSpace = FerroHostExternalColorSpace.Srgb,
        nint sharedFenceHandle = 0,
        ulong signaledValue = 0ul,
        float hdrMaxLuminanceNits = 0f,
        FerroHostExternalTextureFlags flags = FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.IsInitialized)
    {
        var desc = FerroHostExternalTextureDesc.CreateDefault(
            FerroHostExternalTextureHandleKind.DawnSharedMemory,
            pixelFormat,
            width,
            height,
            unchecked((ulong)sharedTextureMemoryHandle),
            colorSpace);
        desc.HdrMaxLuminanceNits = hdrMaxLuminanceNits;
        desc.Flags = flags;
        if (sharedFenceHandle != 0)
        {
            desc.FenceKind = FerroHostExternalFenceKind.DawnSharedFence;
            desc.FenceHandle = unchecked((ulong)sharedFenceHandle);
            desc.AcquireKey = signaledValue;
        }
        return desc;
    }

    /// <summary>
    /// Creates a Host C ABI v1.5 descriptor for a zero-copy same-device WebGPU <c>WGPUTextureView</c>
    /// (or paired luma + chroma views for planar NV12/P010).
    /// </summary>
    public static FerroHostExternalTextureDesc CreateSameDeviceTextureDescriptor(
        nint primaryTextureOrViewHandle,
        uint width,
        uint height,
        FerroHostExternalPixelFormat pixelFormat = FerroHostExternalPixelFormat.Rgba8,
        nint chromaViewHandle = 0,
        FerroHostExternalColorSpace colorSpace = FerroHostExternalColorSpace.Srgb,
        float hdrMaxLuminanceNits = 0f,
        FerroHostExternalTextureFlags flags = FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.IsInitialized)
    {
        var desc = FerroHostExternalTextureDesc.CreateDefault(
            FerroHostExternalTextureHandleKind.SameDeviceView,
            pixelFormat,
            width,
            height,
            unchecked((ulong)primaryTextureOrViewHandle),
            colorSpace);
        desc.SecondaryHandle = unchecked((ulong)chromaViewHandle);
        desc.HdrMaxLuminanceNits = hdrMaxLuminanceNits;
        desc.Flags = flags;
        return desc;
    }

    /// <summary>Creates a Host C ABI v1.5 descriptor for a Browser WebGPU <c>GPUExternalTexture</c> / <c>VideoFrame</c> lease ID.</summary>
    public static FerroHostExternalTextureDesc CreateWebGpuVideoFrameDescriptor(
        ulong videoFrameOrMediaId,
        uint width,
        uint height,
        FerroHostExternalColorSpace colorSpace = FerroHostExternalColorSpace.Srgb,
        bool flipY = false,
        float hdrMaxLuminanceNits = 0f)
    {
        var flags = FerroHostExternalTextureFlags.PremultipliedAlpha | FerroHostExternalTextureFlags.IsInitialized;
        if (flipY)
        {
            flags |= FerroHostExternalTextureFlags.FlipY;
        }

        var desc = FerroHostExternalTextureDesc.CreateDefault(
            FerroHostExternalTextureHandleKind.WebGpuVideoFrame,
            FerroHostExternalPixelFormat.Rgba8,
            width,
            height,
            videoFrameOrMediaId,
            colorSpace);
        desc.HdrMaxLuminanceNits = hdrMaxLuminanceNits;
        desc.Flags = flags;
        return desc;
    }

    /// <summary>
    /// Attempts to import an external GPU texture into <paramref name="host"/> with zero CPU readback.
    /// Returns <see langword="false"/> cleanly (without throwing and without disposing <paramref name="ownerLease"/>)
    /// when the native host predates C ABI v1.5 or reports <see cref="FerroHostStatus.Unsupported"/>.
    /// </summary>
    public static bool TryImport(
        IFerroExternalTextureHost host,
        in FerroHostExternalTextureDesc desc,
        out FerroExternalTextureLease? lease,
        IDisposable? ownerLease = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        FerroHostExternalTextureDesc normalized = NormalizeAndValidate(desc);

        if (!host.SupportsExternalTextures)
        {
            lease = null;
            return false;
        }

        if (!host.TryImportExternalTexture(normalized, out ulong bitmapHandle)
            || bitmapHandle == FerroHostConstants.HandleNull)
        {
            lease = null;
            return false;
        }

        lease = new FerroExternalTextureLease(host, bitmapHandle, normalized, ownerLease);
        return true;
    }

    /// <summary>
    /// Imports an external GPU texture into <paramref name="host"/> with zero CPU readback,
    /// throwing <see cref="FerroHostException"/> with <see cref="FerroHostStatus.Unsupported"/>
    /// if the host does not support Host C ABI v1.5.
    /// </summary>
    public static FerroExternalTextureLease Import(
        IFerroExternalTextureHost host,
        in FerroHostExternalTextureDesc desc,
        IDisposable? ownerLease = null)
    {
        if (!TryImport(host, desc, out FerroExternalTextureLease? lease, ownerLease) || lease == null)
        {
            throw new FerroHostException(
                FerroHostStatus.Unsupported,
                "external_texture_import",
                "FerroUI host does not support zero-copy external texture import (Host C ABI v1.5).");
        }
        return lease;
    }
}
