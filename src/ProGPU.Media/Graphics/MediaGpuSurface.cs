using ProGPU.Backend;

namespace ProGPU.Media.Playback;

public enum MediaTransferMode
{
    NativeZeroCopy,
    GpuCopy,
    CpuUpload
}

public enum MediaVideoPixelFormat
{
    Unknown,
    Rgba8,
    Bgra8,
    Nv12,
    P010,
    Rgba16Float,
    Rgb10a2
}

public enum MediaColorPrimaries
{
    Unknown,
    Bt709,
    Bt2020,
    DisplayP3,
    Bt601,
    AdobeRgb
}

public enum MediaTransferFunction
{
    Unknown,
    Srgb,
    Bt709,
    Pq,
    Hlg,
    Linear
}

public enum MediaMatrixCoefficients
{
    Unknown,
    Identity,
    Bt601,
    Bt709,
    Bt2020NonConstantLuminance
}

/// <summary>
/// Mastering display and content light level HDR metadata (SMPTE ST.2086 / CTA-861.3).
/// </summary>
public readonly record struct MediaHdrMetadata(
    float MaxMasteringLuminanceNits = 1000f,
    float MinMasteringLuminanceNits = 0.005f,
    float MaxContentLightLevelNits = 1000f,
    float MaxFrameAverageLightLevelNits = 400f,
    float PaperWhiteNits = HdrDisplayMetadata.DefaultPaperWhiteNits)
{
    public HdrDisplayMetadata ToHdrDisplayMetadata() => new(
        MaxLuminanceNits: MaxMasteringLuminanceNits > 0f ? MaxMasteringLuminanceNits : 1000f,
        MinLuminanceNits: MathF.Max(0f, MinMasteringLuminanceNits),
        MaxContentLightLevelNits: MaxContentLightLevelNits,
        MaxFrameAverageLightLevelNits: MaxFrameAverageLightLevelNits,
        PaperWhiteNits: PaperWhiteNits > 0f ? PaperWhiteNits : HdrDisplayMetadata.DefaultPaperWhiteNits);
}

public readonly record struct MediaColorInfo(
    MediaColorPrimaries Primaries,
    MediaTransferFunction TransferFunction,
    MediaMatrixCoefficients Matrix,
    bool FullRange)
{
    public MediaHdrMetadata? HdrMetadata { get; init; }
    public byte[]? IccProfile { get; init; }

    public bool IsHdr =>
        TransferFunction is MediaTransferFunction.Pq or MediaTransferFunction.Hlg ||
        HdrMetadata.HasValue;

    public bool IsWideGamut =>
        Primaries is MediaColorPrimaries.DisplayP3 or MediaColorPrimaries.Bt2020 or MediaColorPrimaries.AdobeRgb;

    public bool RequiresColorManagement =>
        IsHdr ||
        IsWideGamut ||
        TransferFunction is MediaTransferFunction.Linear or MediaTransferFunction.Bt709 ||
        IccProfile is { Length: > 0 };

    public ProGpuColorSpace ToProGpuColorSpace()
    {
        if (IccProfile is { Length: > 0 } iccBytes &&
            IccColorProfile.TryParse(iccBytes, out var parsed) &&
            parsed is not null &&
            ProGpuColorSpace.FromIccProfile(parsed) is { } iccSpace)
        {
            return iccSpace;
        }

        ColorGamut gamut = Primaries switch
        {
            MediaColorPrimaries.DisplayP3 => ColorGamut.DisplayP3,
            MediaColorPrimaries.Bt2020 => ColorGamut.Rec2020,
            MediaColorPrimaries.AdobeRgb => ColorGamut.AdobeRgb,
            _ => ColorGamut.Srgb
        };

        float paperWhite = HdrMetadata?.PaperWhiteNits is > 0f and float pw
            ? pw
            : HdrDisplayMetadata.DefaultPaperWhiteNits;
        float peakNits = HdrMetadata?.MaxMasteringLuminanceNits is > 0f and float pk
            ? pk
            : 1000f;

        return (gamut, TransferFunction) switch
        {
            (ColorGamut.Srgb, MediaTransferFunction.Linear) => ProGpuColorSpace.LinearSrgb,
            (ColorGamut.DisplayP3, MediaTransferFunction.Linear) => ProGpuColorSpace.LinearDisplayP3,
            (ColorGamut.Rec2020, MediaTransferFunction.Linear) => ProGpuColorSpace.LinearRec2020,
            (ColorGamut.AdobeRgb, MediaTransferFunction.Linear) => ProGpuColorSpace.LinearAdobeRgb,
            (ColorGamut.DisplayP3, MediaTransferFunction.Srgb or MediaTransferFunction.Unknown) => ProGpuColorSpace.DisplayP3,
            (ColorGamut.Rec2020, MediaTransferFunction.Pq) =>
                MathF.Abs(paperWhite - HdrDisplayMetadata.DefaultPaperWhiteNits) < 0.5f
                    ? ProGpuColorSpace.Hdr10PqRec2020
                    : ProGpuColorSpace.CreateRgb(
                        ColorTransferParameters.CreatePq(paperWhite),
                        ColorMatrix3x3.Rec2020ToXyzD50,
                        $"HDR10 PQ Rec.2020 ({paperWhite:0} nits)",
                        isExtendedRange: true),
            (ColorGamut.Rec2020, MediaTransferFunction.Hlg) =>
                MathF.Abs(paperWhite - HdrDisplayMetadata.DefaultPaperWhiteNits) < 0.5f &&
                MathF.Abs(peakNits - 1000f) < 1f
                    ? ProGpuColorSpace.HlgRec2020
                    : ProGpuColorSpace.CreateRgb(
                        ColorTransferParameters.CreateHlg(peakNits, paperWhite),
                        ColorMatrix3x3.Rec2020ToXyzD50,
                        $"HLG Rec.2020 ({peakNits:0} nits)",
                        isExtendedRange: true),
            (ColorGamut.Rec2020, MediaTransferFunction.Srgb or MediaTransferFunction.Unknown) => ProGpuColorSpace.Rec2020,
            (ColorGamut.Rec2020, MediaTransferFunction.Bt709) => ProGpuColorSpace.CreateRgb(
                ColorTransferParameters.Bt709,
                ColorMatrix3x3.Rec2020ToXyzD50,
                "Rec.2020 BT.709 TRC"),
            (ColorGamut.DisplayP3, MediaTransferFunction.Pq) => ProGpuColorSpace.CreateRgb(
                ColorTransferParameters.CreatePq(paperWhite),
                ColorMatrix3x3.DisplayP3ToXyzD50,
                "Display P3 PQ",
                isExtendedRange: true),
            (ColorGamut.DisplayP3, MediaTransferFunction.Hlg) => ProGpuColorSpace.CreateRgb(
                ColorTransferParameters.CreateHlg(peakNits, paperWhite),
                ColorMatrix3x3.DisplayP3ToXyzD50,
                "Display P3 HLG",
                isExtendedRange: true),
            (ColorGamut.DisplayP3, MediaTransferFunction.Bt709) => ProGpuColorSpace.CreateRgb(
                ColorTransferParameters.Bt709,
                ColorMatrix3x3.DisplayP3ToXyzD50,
                "Display P3 BT.709 TRC"),
            (ColorGamut.AdobeRgb, _) => ProGpuColorSpace.AdobeRgb,
            (_, MediaTransferFunction.Pq) => ProGpuColorSpace.CreateRgb(
                ColorTransferParameters.CreatePq(paperWhite),
                ColorMatrix3x3.SrgbToXyzD50,
                "BT.709 PQ",
                isExtendedRange: true),
            (_, MediaTransferFunction.Hlg) => ProGpuColorSpace.CreateRgb(
                ColorTransferParameters.CreateHlg(peakNits, paperWhite),
                ColorMatrix3x3.SrgbToXyzD50,
                "BT.709 HLG",
                isExtendedRange: true),
            (_, MediaTransferFunction.Bt709) => ProGpuColorSpace.Bt709,
            _ => ProGpuColorSpace.Srgb
        };
    }

    public HdrDisplayMetadata? ToHdrDisplayMetadata() => HdrMetadata?.ToHdrDisplayMetadata();
}

public readonly record struct MediaGpuFrameDescriptor(
    long Sequence,
    TimeSpan PresentationTime,
    TimeSpan Duration,
    uint Width,
    uint Height,
    MediaVideoPixelFormat PixelFormat,
    MediaTransferMode TransferMode,
    MediaColorInfo ColorInfo);

/// <summary>
/// Owns a decoded frame until disposal. Implementations must make texture
/// acquisition safe against concurrent disposal and keep native decoder
/// storage alive for every returned texture lease.
/// </summary>
public interface IMediaGpuFrame :
    IProGpuTextureLeaseSource,
    IDisposable
{
    MediaGpuFrameDescriptor Descriptor { get; }
}

/// <summary>
/// Optional two-plane frame contract for native NV12 and P010 decoder
/// allocations. Both leases must be acquired atomically and belong to the
/// requested WebGPU device domain.
/// </summary>
public interface IMediaGpuPlanarFrame :
    IMediaGpuFrame,
    IProGpuPlanarTextureLeaseSource
{
}

/// <summary>
/// Lock-free latest-frame surface. Publishing transfers frame ownership.
/// Rendering acquires a typed GPU lease and never reads pixels back to the CPU.
/// </summary>
public sealed class MediaGpuSurface :
    IProGpuContextTextureLeaseSource,
    IProGpuInvalidatingTextureSource,
    IProGpuPlanarTextureLeaseSource,
    IDisposable
{
    private IMediaGpuFrame? _current;
    private long _version;
    private int _disposed;

    public event EventHandler? FrameAvailable;

    event EventHandler? IProGpuInvalidatingTextureSource.TextureChanged
    {
        add => FrameAvailable += value;
        remove => FrameAvailable -= value;
    }

    public long Version => Volatile.Read(ref _version);

    public MediaGpuFrameDescriptor CurrentDescriptor =>
        Volatile.Read(ref _current)?.Descriptor ?? default;

    public void Publish(IMediaGpuFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);

        IMediaGpuFrame? previous =
            Interlocked.Exchange(ref _current, frame);
        if (ReferenceEquals(previous, frame))
        {
            return;
        }
        Interlocked.Increment(ref _version);
        previous?.Dispose();
        FrameAvailable?.Invoke(this, EventArgs.Empty);
    }

    public void Clear()
    {
        IMediaGpuFrame? previous =
            Interlocked.Exchange(ref _current, null);
        if (previous is null)
        {
            return;
        }

        Interlocked.Increment(ref _version);
        previous.Dispose();
        FrameAvailable?.Invoke(this, EventArgs.Empty);
    }

    public bool TryGetGpuTexture(out GpuTexture texture)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            IMediaGpuFrame? frame = Volatile.Read(ref _current);
            if (frame is null)
            {
                break;
            }

            try
            {
                if (frame.TryGetGpuTexture(out texture))
                {
                    return true;
                }
            }
            catch (ObjectDisposedException)
            {
                // A newer frame won publication. Retry against that frame.
            }
        }

        texture = null!;
        return false;
    }

    public bool TryAcquireGpuTextureLease(
        out IProGpuTextureLease lease)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            IMediaGpuFrame? frame = Volatile.Read(ref _current);
            if (frame is null)
            {
                break;
            }

            try
            {
                if (frame.TryAcquireGpuTextureLease(out lease))
                {
                    return true;
                }
            }
            catch (ObjectDisposedException)
            {
                // A newer frame won publication. Retry against that frame.
            }
        }

        lease = null!;
        return false;
    }

    public bool TryGetGpuTexture(
        WgpuContext requiredContext,
        out GpuTexture texture)
    {
        ArgumentNullException.ThrowIfNull(requiredContext);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            IMediaGpuFrame? frame = Volatile.Read(ref _current);
            if (frame is null)
            {
                break;
            }

            try
            {
                bool found =
                    frame is IProGpuContextTextureLeaseSource contextSource
                        ? contextSource.TryGetGpuTexture(
                            requiredContext,
                            out texture)
                        : frame.TryGetGpuTexture(out texture);
                if (found)
                {
                    return true;
                }
            }
            catch (ObjectDisposedException)
            {
                // A newer frame won publication. Retry against that frame.
            }
        }

        texture = null!;
        return false;
    }

    public bool TryAcquireGpuTextureLease(
        WgpuContext requiredContext,
        out IProGpuTextureLease lease)
    {
        ArgumentNullException.ThrowIfNull(requiredContext);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            IMediaGpuFrame? frame = Volatile.Read(ref _current);
            if (frame is null)
            {
                break;
            }

            try
            {
                bool found =
                    frame is IProGpuContextTextureLeaseSource contextSource
                        ? contextSource.TryAcquireGpuTextureLease(
                            requiredContext,
                            out lease)
                        : frame.TryAcquireGpuTextureLease(out lease);
                if (found)
                {
                    return true;
                }
            }
            catch (ObjectDisposedException)
            {
                // A newer frame won publication. Retry against that frame.
            }
        }

        lease = null!;
        return false;
    }

    public bool TryAcquireGpuPlaneTextureLeases(
        WgpuContext requiredContext,
        out IProGpuTextureLease lumaLease,
        out IProGpuTextureLease chromaLease)
    {
        ArgumentNullException.ThrowIfNull(requiredContext);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            IMediaGpuFrame? frame =
                Volatile.Read(ref _current);
            if (frame is not IMediaGpuPlanarFrame planarFrame)
            {
                break;
            }

            try
            {
                if (planarFrame.TryAcquireGpuPlaneTextureLeases(
                        requiredContext,
                        out lumaLease,
                        out chromaLease))
                {
                    return true;
                }
            }
            catch (ObjectDisposedException)
            {
                // A newer frame won publication. Retry against that frame.
            }
        }

        lumaLease = null!;
        chromaLease = null!;
        return false;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            Clear();
        }
    }
}
