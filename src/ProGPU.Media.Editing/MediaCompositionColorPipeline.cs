using System.Numerics;
using ProGPU.Backend;
using ProGPU.Media.Effects;
using Windows.Foundation.Collections;
using Windows.Media.Effects;

namespace Windows.Media.Editing;

/// <summary>
/// Configures end-to-end linear-light compositing, wide-gamut working/output spaces,
/// HDR mastering luminance metadata, ICC profiling, and shader-based tone mapping for
/// a <see cref="MediaComposition"/> timeline and export pipeline.
/// </summary>
public sealed record MediaCompositionColorPipeline
{
    public static MediaCompositionColorPipeline SdrSrgb { get; } = new()
    {
        EnableLinearCompositing = false,
        WorkingColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.Srgb,
        ToneMapping = ToneMappingOptions.None,
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        OutputBitDepth = 8
    };

    public static MediaCompositionColorPipeline LinearSrgb { get; } = new()
    {
        EnableLinearCompositing = true,
        WorkingColorSpace = ProGpuColorSpace.LinearSrgb,
        OutputColorSpace = ProGpuColorSpace.Srgb,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        OutputBitDepth = 8
    };

    public static MediaCompositionColorPipeline LinearDisplayP3 { get; } = new()
    {
        EnableLinearCompositing = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        OutputColorSpace = ProGpuColorSpace.DisplayP3,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        OutputBitDepth = 10
    };

    public static MediaCompositionColorPipeline HdrAppleXdr { get; } = new()
    {
        EnableLinearCompositing = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        OutputColorSpace = ProGpuColorSpace.LinearDisplayP3,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
        DisplayMetadata = HdrDisplayMetadata.AppleXdr,
        OutputBitDepth = 16
    };

    public static MediaCompositionColorPipeline HdrScRgb { get; } = new()
    {
        EnableLinearCompositing = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        OutputColorSpace = ProGpuColorSpace.ScRgbLinear,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
        DisplayMetadata = HdrDisplayMetadata.WindowsScRgb,
        OutputBitDepth = 16
    };

    public static MediaCompositionColorPipeline Hdr10PqRec2020 { get; } = new()
    {
        EnableLinearCompositing = true,
        WorkingColorSpace = ProGpuColorSpace.LinearRec2020,
        OutputColorSpace = ProGpuColorSpace.Hdr10PqRec2020,
        ToneMapping = ToneMappingOptions.HdrOledBt2390,
        DisplayMetadata = HdrDisplayMetadata.OledHdr1000,
        OutputBitDepth = 10
    };

    public static MediaCompositionColorPipeline HdrHlgRec2020 { get; } = new()
    {
        EnableLinearCompositing = true,
        WorkingColorSpace = ProGpuColorSpace.LinearRec2020,
        OutputColorSpace = ProGpuColorSpace.HlgRec2020,
        ToneMapping = ToneMappingOptions.HdrOledBt2390,
        DisplayMetadata = HdrDisplayMetadata.OledHdr1000,
        OutputBitDepth = 10
    };

    public bool EnableLinearCompositing { get; init; }
    public ProGpuColorSpace WorkingColorSpace { get; init; } = ProGpuColorSpace.LinearSrgb;
    public ProGpuColorSpace OutputColorSpace { get; init; } = ProGpuColorSpace.Srgb;
    public ToneMappingOptions ToneMapping { get; init; } = ToneMappingOptions.None;
    public HdrDisplayMetadata DisplayMetadata { get; init; } = HdrDisplayMetadata.Sdr;
    public byte[]? OutputIccProfileBytes { get; init; }
    public uint OutputBitDepth { get; init; } = 8;

    public bool IsDefaultSdr =>
        !EnableLinearCompositing &&
        WorkingColorSpace.Equals(ProGpuColorSpace.Srgb) &&
        OutputColorSpace.Equals(ProGpuColorSpace.Srgb) &&
        !ToneMapping.IsActive &&
        OutputIccProfileBytes is null &&
        OutputBitDepth == 8;
}

/// <summary>
/// Typed WinUI-compatible video effect definition builders for tone mapping,
/// wide-gamut color-space conversion, and ICC v2/v4 profile transforms in <see cref="MediaComposition"/>.
/// </summary>
public static class MediaCompositionColorEffects
{
    public static VideoEffectDefinition CreateToneMappingEffect(
        ToneMappingOptions options,
        string activatableClassId = MediaVideoToneMappingEffectFactory.DefaultActivatableClassId)
    {
        var sanitized = options.Sanitize();
        var props = new PropertySet
        {
            [MediaVideoToneMappingEffectFactory.OperatorPropertyName] = sanitized.Operator.ToString(),
            [MediaVideoToneMappingEffectFactory.GamutMappingPropertyName] = sanitized.GamutMapping.ToString(),
            [MediaVideoToneMappingEffectFactory.ExposureEvPropertyName] = (double)sanitized.ExposureEv,
            [MediaVideoToneMappingEffectFactory.WhitePointPropertyName] = (double)sanitized.WhitePoint,
            [MediaVideoToneMappingEffectFactory.ContrastPropertyName] = (double)sanitized.Contrast,
            [MediaVideoToneMappingEffectFactory.SaturationPropertyName] = (double)sanitized.Saturation,
            [MediaVideoToneMappingEffectFactory.PaperWhiteNitsPropertyName] = (double)sanitized.PaperWhiteNits,
            [MediaVideoToneMappingEffectFactory.SourcePeakLuminanceNitsPropertyName] = (double)sanitized.SourcePeakLuminanceNits,
            [MediaVideoToneMappingEffectFactory.DisplayPeakLuminanceNitsPropertyName] = (double)sanitized.DisplayPeakLuminanceNits,
            [MediaVideoToneMappingEffectFactory.EnableDitheringPropertyName] = sanitized.EnableDithering
        };
        return new VideoEffectDefinition(activatableClassId, props);
    }

    public static VideoEffectDefinition CreateColorSpaceTransformEffect(
        ProGpuColorSpace? sourceColorSpace,
        ProGpuColorSpace? targetColorSpace,
        bool linearLightEffects = true,
        HdrDisplayMetadata? displayMetadata = null,
        string activatableClassId = MediaVideoColorSpaceEffectFactory.DefaultActivatableClassId)
    {
        var props = new PropertySet
        {
            [MediaVideoColorSpaceEffectFactory.LinearLightEffectsPropertyName] = linearLightEffects
        };
        if (sourceColorSpace is not null)
        {
            props[MediaVideoColorSpaceEffectFactory.SourceColorSpacePropertyName] = FormatColorSpaceToken(sourceColorSpace);
        }
        if (targetColorSpace is not null)
        {
            props[MediaVideoColorSpaceEffectFactory.TargetColorSpacePropertyName] = FormatColorSpaceToken(targetColorSpace);
        }
        if (displayMetadata is { } meta)
        {
            props[MediaVideoColorSpaceEffectFactory.PaperWhiteNitsPropertyName] = (double)meta.PaperWhiteNits;
            props[MediaVideoColorSpaceEffectFactory.DisplayPeakLuminanceNitsPropertyName] = (double)meta.MaxLuminanceNits;
        }
        return new VideoEffectDefinition(activatableClassId, props);
    }

    public static VideoEffectDefinition CreateIccProfileEffect(
        byte[]? sourceIccBytes,
        byte[]? targetIccBytes = null,
        IccRenderingIntent intent = IccRenderingIntent.RelativeColorimetric,
        bool blackPointCompensation = false,
        string activatableClassId = MediaVideoIccProfileEffectFactory.DefaultActivatableClassId)
    {
        if (sourceIccBytes is null && targetIccBytes is null)
        {
            throw new ArgumentException("At least one ICC profile must be provided.");
        }

        var props = new PropertySet
        {
            [MediaVideoIccProfileEffectFactory.RenderingIntentPropertyName] = intent.ToString(),
            [MediaVideoIccProfileEffectFactory.BlackPointCompensationPropertyName] = blackPointCompensation
        };
        if (sourceIccBytes is { Length: > 0 })
        {
            props[MediaVideoIccProfileEffectFactory.SourceIccProfileBase64PropertyName] = Convert.ToBase64String(sourceIccBytes);
        }
        if (targetIccBytes is { Length: > 0 })
        {
            props[MediaVideoIccProfileEffectFactory.TargetIccProfileBase64PropertyName] = Convert.ToBase64String(targetIccBytes);
        }
        return new VideoEffectDefinition(activatableClassId, props);
    }

    internal static string FormatColorSpaceToken(ProGpuColorSpace cs)
    {
        if (cs.Equals(ProGpuColorSpace.Srgb)) return "srgb";
        if (cs.Equals(ProGpuColorSpace.LinearSrgb)) return "linearsrgb";
        if (cs.Equals(ProGpuColorSpace.ScRgbLinear)) return "scrgb";
        if (cs.Equals(ProGpuColorSpace.DisplayP3)) return "displayp3";
        if (cs.Equals(ProGpuColorSpace.LinearDisplayP3)) return "lineardisplayp3";
        if (cs.Equals(ProGpuColorSpace.Rec2020)) return "rec2020";
        if (cs.Equals(ProGpuColorSpace.LinearRec2020)) return "linearrec2020";
        if (cs.Equals(ProGpuColorSpace.Hdr10PqRec2020)) return "hdr10pqrec2020";
        if (cs.Equals(ProGpuColorSpace.HlgRec2020)) return "hlgrec2020";
        if (cs.Equals(ProGpuColorSpace.Bt709)) return "bt709";
        if (cs.Equals(ProGpuColorSpace.AdobeRgb)) return "adobergb";
        if (cs.Equals(ProGpuColorSpace.LinearAdobeRgb)) return "linearadobergb";
        return cs.Gamut switch
        {
            ColorGamut.DisplayP3 => cs.IsLinear ? "lineardisplayp3" : "displayp3",
            ColorGamut.Rec2020 => cs.Transfer.Kind switch
            {
                ColorTransferFunction.Pq => "hdr10pqrec2020",
                ColorTransferFunction.Hlg => "hlgrec2020",
                ColorTransferFunction.Linear => "linearrec2020",
                _ => "rec2020"
            },
            ColorGamut.AdobeRgb => cs.IsLinear ? "linearadobergb" : "adobergb",
            _ => cs.IsLinear ? "linearsrgb" : "srgb"
        };
    }

    internal static ProGpuColorSpace ParseColorSpaceToken(string? token, ProGpuColorSpace fallback)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return fallback;
        }
        return MediaVideoColorSpaceEffectFactory.ParseColorSpaceName(token) ?? fallback;
    }
}
