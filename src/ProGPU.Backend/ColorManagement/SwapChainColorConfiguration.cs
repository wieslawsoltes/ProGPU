using System;
using System.Numerics;
using Silk.NET.WebGPU;

namespace ProGPU.Backend;

/// <summary>
/// High-level presentation color space and dynamic range preset for ProGPU swapchains.
/// </summary>
public enum SwapChainColorPreset
{
    /// <summary>Legacy 8-bit UNORM sRGB presentation (default; preserves existing pixel output bit-for-bit).</summary>
    LegacySrgb = 0,
    /// <summary>Linear-light working composition resolved to SDR sRGB (prefers *UnormSrgb or FP16 + resolve).</summary>
    SdrSrgbLinear = 1,
    /// <summary>Wide-gamut Display P3 presentation (Apple OLED / P3 monitors; prefers FP16 / 10-bit / P3 surface).</summary>
    WideGamutDisplayP3 = 2,
    /// <summary>Ultra-wide-gamut ITU-R BT.2020 presentation (prefers 10-bit / FP16 surface).</summary>
    WideGamutRec2020 = 3,
    /// <summary>Extended linear FP16 HDR presentation (Apple XDR EDR Extended Linear Display P3 or Windows scRGB).</summary>
    HdrExtendedLinear = 4,
    /// <summary>HDR10 SMPTE ST.2084 PQ BT.2020 presentation (prefers Rgb10A2Unorm, falls back to FP16 or tone-mapped SDR).</summary>
    Hdr10PqRec2020 = 5,
    /// <summary>ITU-R BT.2100 Hybrid Log-Gamma (HLG) BT.2020 presentation (prefers Rgb10A2Unorm or FP16).</summary>
    HdrHlgRec2020 = 6,
    /// <summary>Explicit caller-specified working/output color spaces, ICC profile, and tone mapping.</summary>
    Custom = 7
}

/// <summary>
/// Requested swapchain color management, gamut, HDR headroom, ICC output profile, and tone-mapping policy.
/// </summary>
public sealed record SwapChainColorConfiguration
{
    public static SwapChainColorConfiguration LegacySrgb { get; } = new()
    {
        Preset = SwapChainColorPreset.LegacySrgb,
        EnableLinearBlending = false,
        WorkingColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.Srgb,
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        ToneMapping = ToneMappingOptions.None,
        PreferExtendedDynamicRange = false
    };

    public static SwapChainColorConfiguration SdrLinearSrgb { get; } = new()
    {
        Preset = SwapChainColorPreset.SdrSrgbLinear,
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearSrgb,
        OutputColorSpace = ProGpuColorSpace.Srgb,
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        PreferExtendedDynamicRange = false
    };

    public static SwapChainColorConfiguration DisplayP3 { get; } = new()
    {
        Preset = SwapChainColorPreset.WideGamutDisplayP3,
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        OutputColorSpace = ProGpuColorSpace.DisplayP3,
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        PreferExtendedDynamicRange = false
    };

    public static SwapChainColorConfiguration Rec2020 { get; } = new()
    {
        Preset = SwapChainColorPreset.WideGamutRec2020,
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearRec2020,
        OutputColorSpace = ProGpuColorSpace.Rec2020,
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        PreferExtendedDynamicRange = false
    };

    /// <summary>
    /// Apple Liquid Retina XDR / Pro Display XDR extended linear Display P3 FP16 swapchain preset.
    /// </summary>
    public static SwapChainColorConfiguration HdrExtendedLinearDisplayP3 { get; } = new()
    {
        Preset = SwapChainColorPreset.HdrExtendedLinear,
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        OutputColorSpace = ProGpuColorSpace.LinearDisplayP3,
        DisplayMetadata = HdrDisplayMetadata.AppleXdr,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
        PreferExtendedDynamicRange = true
    };

    /// <summary>
    /// Windows DXGI scRGB FP16 HDR swapchain preset (linear sRGB primaries, 1.0 = 80 nits, extended wide gamut).
    /// </summary>
    public static SwapChainColorConfiguration HdrScRgb { get; } = new()
    {
        Preset = SwapChainColorPreset.HdrExtendedLinear,
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        OutputColorSpace = ProGpuColorSpace.ScRgbLinear,
        DisplayMetadata = HdrDisplayMetadata.WindowsScRgb,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
        PreferExtendedDynamicRange = true
    };

    /// <summary>
    /// HDR10 ST.2084 PQ BT.2020 10-bit OLED/TV swapchain preset.
    /// </summary>
    public static SwapChainColorConfiguration Hdr10Pq { get; } = new()
    {
        Preset = SwapChainColorPreset.Hdr10PqRec2020,
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearRec2020,
        OutputColorSpace = ProGpuColorSpace.Hdr10PqRec2020,
        DisplayMetadata = HdrDisplayMetadata.OledHdr1000,
        ToneMapping = ToneMappingOptions.HdrOledBt2390,
        PreferExtendedDynamicRange = true
    };

    /// <summary>
    /// ITU-R BT.2100 Hybrid Log-Gamma (HLG) BT.2020 swapchain preset.
    /// </summary>
    public static SwapChainColorConfiguration HdrHlg { get; } = new()
    {
        Preset = SwapChainColorPreset.HdrHlgRec2020,
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearRec2020,
        OutputColorSpace = ProGpuColorSpace.HlgRec2020,
        DisplayMetadata = HdrDisplayMetadata.OledHdr1000,
        ToneMapping = ToneMappingOptions.HdrOledBt2390,
        PreferExtendedDynamicRange = true
    };

    public SwapChainColorPreset Preset { get; init; } = SwapChainColorPreset.LegacySrgb;
    public bool EnableLinearBlending { get; init; }
    public ProGpuColorSpace WorkingColorSpace { get; init; } = ProGpuColorSpace.Srgb;
    public ProGpuColorSpace OutputColorSpace { get; init; } = ProGpuColorSpace.Srgb;
    public HdrDisplayMetadata DisplayMetadata { get; init; } = HdrDisplayMetadata.Sdr;
    public ToneMappingOptions ToneMapping { get; init; } = ToneMappingOptions.None;
    public IccColorProfile? OutputIccProfile { get; init; }
    public bool PreferExtendedDynamicRange { get; init; }
    public TextureFormat[]? PreferredFormats { get; init; }
    public bool AllowSrgbViewAliasing { get; init; }
}

/// <summary>
/// Authoritative negotiated swapchain color state after matching a <see cref="SwapChainColorConfiguration"/>
/// against actual surface capabilities and display HDR headroom.
/// </summary>
public readonly record struct SwapChainColorState(
    SwapChainColorPreset RequestedPreset,
    TextureFormat ConfiguredFormat,
    ProGpuColorSpace WorkingColorSpace,
    ProGpuColorSpace OutputColorSpace,
    HdrDisplayMetadata DisplayMetadata,
    ToneMappingOptions EffectiveToneMapping,
    IccColorProfile? OutputIccProfile,
    bool EnableLinearBlending,
    bool IsHdrActive,
    bool IsWideGamutActive,
    bool IsLinearHardwareFormat,
    bool IsSrgbHardwareFormat,
    bool FellBackToSdr,
    string AppleColorSpaceName,
    string WebGpuColorSpaceName,
    string WebGpuToneMappingModeName)
{
    public static SwapChainColorState CreateLegacy(TextureFormat format) => new(
        RequestedPreset: SwapChainColorPreset.LegacySrgb,
        ConfiguredFormat: format,
        WorkingColorSpace: ProGpuColorSpace.Srgb,
        OutputColorSpace: ProGpuColorSpace.Srgb,
        DisplayMetadata: HdrDisplayMetadata.Sdr,
        EffectiveToneMapping: ToneMappingOptions.None,
        OutputIccProfile: null,
        EnableLinearBlending: false,
        IsHdrActive: false,
        IsWideGamutActive: false,
        IsLinearHardwareFormat: format is TextureFormat.Rgba16float or TextureFormat.Rgba32float,
        IsSrgbHardwareFormat: format is TextureFormat.Bgra8UnormSrgb or TextureFormat.Rgba8UnormSrgb,
        FellBackToSdr: false,
        AppleColorSpaceName: "kCGColorSpaceSRGB",
        WebGpuColorSpaceName: "srgb",
        WebGpuToneMappingModeName: "standard");

    /// <summary>
    /// Returns true if presenting a texture in <paramref name="sourceColorSpace"/> to this
    /// swapchain requires running <see cref="GpuColorManagementProcessor"/> (for EOTF/OETF,
    /// gamut conversion, ICC output transform, tone mapping, or scRGB/EDR scaling).
    /// </summary>
    public bool RequiresColorManagedResolve(ProGpuColorSpace sourceColorSpace)
    {
        ArgumentNullException.ThrowIfNull(sourceColorSpace);

        if (RequestedPreset == SwapChainColorPreset.LegacySrgb &&
            !EnableLinearBlending &&
            OutputIccProfile is null &&
            !EffectiveToneMapping.IsActive &&
            sourceColorSpace.Equals(OutputColorSpace))
        {
            return false;
        }

        if (OutputIccProfile is not null || EffectiveToneMapping.IsActive)
        {
            return true;
        }

        // Direct linear FP16 match with identical primaries and 1.0 output scale needs no resolve pass
        if (IsLinearHardwareFormat &&
            sourceColorSpace.IsLinear &&
            sourceColorSpace.Equals(OutputColorSpace) &&
            MathF.Abs(DisplayMetadata.LinearOutputScale - 1f) < 1e-4f)
        {
            return false;
        }

        // Hardware *UnormSrgb target automatically encodes Linear sRGB -> sRGB
        if (IsSrgbHardwareFormat &&
            sourceColorSpace.Equals(ProGpuColorSpace.LinearSrgb) &&
            OutputColorSpace.Equals(ProGpuColorSpace.Srgb))
        {
            return false;
        }

        return !sourceColorSpace.Equals(OutputColorSpace) || EnableLinearBlending;
    }

    public ColorManagementResolveRequest CreateResolveRequest(
        ProGpuColorSpace sourceColorSpace,
        bool sourceIsPremultiplied = true,
        bool outputPremultiplied = true,
        Vector4? sourceUvRect = null)
    {
        IccColorTransform? iccTransform = null;
        if (OutputIccProfile is not null)
        {
            var srcIcc = sourceColorSpace.IccProfile ?? IccColorProfile.CreateFromColorSpace(sourceColorSpace);
            iccTransform = IccColorTransform.Create(srcIcc, OutputIccProfile);
        }

        return ColorManagementResolveRequest.Create(
            sourceColorSpace,
            OutputColorSpace,
            ConfiguredFormat,
            toneMapping: EffectiveToneMapping,
            displayMetadata: DisplayMetadata,
            sourceIsPremultiplied: sourceIsPremultiplied,
            outputPremultiplied: outputPremultiplied,
            iccTransform: iccTransform,
            sourceUvRect: sourceUvRect);
    }
}

/// <summary>
/// Format, color-space, and HDR fallback negotiation logic shared across SilkNative,
/// Dawn, Browser WebGPU, and Apple Metal swapchain hosts.
/// </summary>
public static class SwapChainColorNegotiator
{
    public static TextureFormat ChooseSurfaceFormat(
        ReadOnlySpan<TextureFormat> advertisedFormats,
        SwapChainColorConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (advertisedFormats.IsEmpty)
        {
            throw new ArgumentException("At least one surface format is required.", nameof(advertisedFormats));
        }

        if (configuration.PreferredFormats is { Length: > 0 } customPreferred)
        {
            foreach (var candidate in customPreferred)
            {
                if (ContainsFormat(advertisedFormats, candidate))
                {
                    return candidate;
                }
            }
        }

        ReadOnlySpan<TextureFormat> preferred = configuration.Preset switch
        {
            SwapChainColorPreset.LegacySrgb =>
                [TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm],
            SwapChainColorPreset.SdrSrgbLinear =>
                [TextureFormat.Bgra8UnormSrgb, TextureFormat.Rgba8UnormSrgb, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm],
            SwapChainColorPreset.WideGamutDisplayP3 =>
                [TextureFormat.Rgba16float, TextureFormat.Rgb10A2Unorm, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm],
            SwapChainColorPreset.WideGamutRec2020 =>
                [TextureFormat.Rgb10A2Unorm, TextureFormat.Rgba16float, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm],
            SwapChainColorPreset.HdrExtendedLinear =>
                [TextureFormat.Rgba16float, TextureFormat.Rgb10A2Unorm, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm],
            SwapChainColorPreset.Hdr10PqRec2020 =>
                [TextureFormat.Rgb10A2Unorm, TextureFormat.Rgba16float, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm],
            SwapChainColorPreset.HdrHlgRec2020 =>
                [TextureFormat.Rgb10A2Unorm, TextureFormat.Rgba16float, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm],
            _ => SelectCustomPreferredFormats(configuration)
        };

        for (int i = 0; i < preferred.Length; i++)
        {
            if (ContainsFormat(advertisedFormats, preferred[i]))
            {
                return preferred[i];
            }
        }

        return advertisedFormats[0];
    }

    private static TextureFormat[] SelectCustomPreferredFormats(SwapChainColorConfiguration cfg)
    {
        if (cfg.OutputColorSpace.IsLinear || cfg.PreferExtendedDynamicRange)
        {
            return [TextureFormat.Rgba16float, TextureFormat.Rgb10A2Unorm, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm];
        }
        if (cfg.OutputColorSpace.Transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg)
        {
            return [TextureFormat.Rgb10A2Unorm, TextureFormat.Rgba16float, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm];
        }
        if (cfg.OutputColorSpace.IsWideGamut)
        {
            return [TextureFormat.Rgba16float, TextureFormat.Rgb10A2Unorm, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm];
        }
        return [TextureFormat.Bgra8UnormSrgb, TextureFormat.Rgba8UnormSrgb, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm];
    }

    /// <summary>
    /// Computes the authoritative <see cref="SwapChainColorState"/> for a negotiated surface format,
    /// automatically enabling tone-mapped SDR fallback when an HDR preset could only acquire an 8-bit format.
    /// </summary>
    public static SwapChainColorState ResolveState(
        TextureFormat negotiatedFormat,
        SwapChainColorConfiguration configuration,
        HdrDisplayMetadata? probedDisplayMetadata = null)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration.Preset == SwapChainColorPreset.LegacySrgb &&
            !configuration.EnableLinearBlending &&
            configuration.OutputIccProfile is null &&
            !configuration.ToneMapping.IsActive)
        {
            return SwapChainColorState.CreateLegacy(negotiatedFormat);
        }

        bool isLinearHw = negotiatedFormat is TextureFormat.Rgba16float or TextureFormat.Rgba32float;
        bool isSrgbHw = negotiatedFormat is TextureFormat.Bgra8UnormSrgb or TextureFormat.Rgba8UnormSrgb;
        bool is10Bit = negotiatedFormat == TextureFormat.Rgb10A2Unorm;
        bool formatCapableOfHdr = isLinearHw || is10Bit;

        bool requestedHdr = configuration.Preset is
            SwapChainColorPreset.HdrExtendedLinear or
            SwapChainColorPreset.Hdr10PqRec2020 or
            SwapChainColorPreset.HdrHlgRec2020 ||
            configuration.PreferExtendedDynamicRange ||
            configuration.OutputColorSpace.Transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg;

        var meta = (probedDisplayMetadata ?? configuration.DisplayMetadata).Sanitize();
        bool displaySupportsHdr = formatCapableOfHdr && (!probedDisplayMetadata.HasValue || meta.IsHdr);
        bool isHdrActive = requestedHdr && displaySupportsHdr;
        bool fellBackToSdr = requestedHdr && !isHdrActive;

        ProGpuColorSpace effectiveWorking = configuration.EnableLinearBlending
            ? configuration.WorkingColorSpace.ToLinearSpace()
            : configuration.WorkingColorSpace;

        ProGpuColorSpace effectiveOutput = configuration.OutputColorSpace;
        ToneMappingOptions effectiveToneMapping = configuration.ToneMapping.Sanitize();

        if (fellBackToSdr)
        {
            // Graceful HDR -> SDR fallback: preserve wide gamut if Display-P3, otherwise sRGB,
            // and ensure HDR highlights tone-map cleanly instead of clipping.
            effectiveOutput = configuration.OutputColorSpace.Gamut == ColorGamut.DisplayP3
                ? ProGpuColorSpace.DisplayP3
                : ProGpuColorSpace.Srgb;
            meta = meta with
            {
                MaxLuminanceNits = meta.PaperWhiteNits,
                OutputReferenceWhiteNits = meta.PaperWhiteNits
            };
            var fallbackOp = effectiveToneMapping.Operator != ToneMappingOperator.None
                ? effectiveToneMapping.Operator
                : ToneMappingOperator.Bt2390Eetf;
            effectiveToneMapping = effectiveToneMapping with
            {
                Operator = fallbackOp,
                PaperWhiteNits = meta.PaperWhiteNits,
                DisplayPeakLuminanceNits = meta.PaperWhiteNits,
                GamutMapping = GamutMappingMode.SoftDesaturate,
                EnableDithering = true
            };
        }
        else if (isHdrActive)
        {
            // Match output transfer to the negotiated HDR format
            if (isLinearHw && effectiveOutput.Transfer.Kind is ColorTransferFunction.Pq or ColorTransferFunction.Hlg)
            {
                effectiveOutput = effectiveOutput.Gamut == ColorGamut.Rec2020
                    ? ProGpuColorSpace.LinearRec2020
                    : ProGpuColorSpace.LinearDisplayP3;
            }
            else if (is10Bit && effectiveOutput.IsLinear)
            {
                effectiveOutput = ProGpuColorSpace.Hdr10PqRec2020;
            }

            effectiveToneMapping = effectiveToneMapping with
            {
                PaperWhiteNits = meta.PaperWhiteNits,
                DisplayPeakLuminanceNits = meta.MaxLuminanceNits,
                MinDisplayLuminanceNits = meta.MinLuminanceNits,
                EnableDithering = is10Bit && effectiveToneMapping.EnableDithering
            };
        }
        else
        {
            // SDR linear or wide-gamut path
            if (isLinearHw && !effectiveOutput.IsLinear)
            {
                effectiveOutput = effectiveOutput.ToLinearSpace();
            }
            else if (!isLinearHw && effectiveOutput.IsLinear)
            {
                effectiveOutput = effectiveOutput.Gamut switch
                {
                    ColorGamut.DisplayP3 => ProGpuColorSpace.DisplayP3,
                    ColorGamut.Rec2020 => ProGpuColorSpace.Rec2020,
                    _ => ProGpuColorSpace.Srgb
                };
            }
            effectiveToneMapping = effectiveToneMapping with
            {
                PaperWhiteNits = meta.PaperWhiteNits,
                DisplayPeakLuminanceNits = meta.PaperWhiteNits,
                EnableDithering = !isLinearHw && effectiveToneMapping.EnableDithering
            };
        }

        bool isWideGamutActive = effectiveOutput.IsWideGamut || (isLinearHw && effectiveOutput.IsExtendedRange);

        string appleCs = AppleMetalLayerColorManagement.ResolveAppleColorSpaceName(effectiveOutput, isHdrActive, isLinearHw);
        string webGpuCs = effectiveOutput.Gamut == ColorGamut.DisplayP3 || effectiveOutput.Gamut == ColorGamut.Rec2020
            ? "display-p3"
            : "srgb";
        string webGpuTm = isHdrActive && isLinearHw ? "extended" : "standard";

        return new SwapChainColorState(
            RequestedPreset: configuration.Preset,
            ConfiguredFormat: negotiatedFormat,
            WorkingColorSpace: effectiveWorking,
            OutputColorSpace: effectiveOutput,
            DisplayMetadata: meta,
            EffectiveToneMapping: effectiveToneMapping,
            OutputIccProfile: configuration.OutputIccProfile,
            EnableLinearBlending: configuration.EnableLinearBlending,
            IsHdrActive: isHdrActive,
            IsWideGamutActive: isWideGamutActive,
            IsLinearHardwareFormat: isLinearHw,
            IsSrgbHardwareFormat: isSrgbHw,
            FellBackToSdr: fellBackToSdr,
            AppleColorSpaceName: appleCs,
            WebGpuColorSpaceName: webGpuCs,
            WebGpuToneMappingModeName: webGpuTm);
    }

    public static bool TryGetSrgbAliasFormat(TextureFormat format, out TextureFormat aliasFormat)
    {
        switch (format)
        {
            case TextureFormat.Bgra8Unorm:
                aliasFormat = TextureFormat.Bgra8UnormSrgb;
                return true;
            case TextureFormat.Bgra8UnormSrgb:
                aliasFormat = TextureFormat.Bgra8Unorm;
                return true;
            case TextureFormat.Rgba8Unorm:
                aliasFormat = TextureFormat.Rgba8UnormSrgb;
                return true;
            case TextureFormat.Rgba8UnormSrgb:
                aliasFormat = TextureFormat.Rgba8Unorm;
                return true;
            default:
                aliasFormat = TextureFormat.Undefined;
                return false;
        }
    }

    private static bool ContainsFormat(ReadOnlySpan<TextureFormat> formats, TextureFormat target)
    {
        for (int i = 0; i < formats.Length; i++)
        {
            if (formats[i] == target) return true;
        }
        return false;
    }
}
