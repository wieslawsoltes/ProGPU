using System;
using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

/// <summary>
/// Configures end-to-end linear-light compositing, working/output color spaces,
/// ICC output profiling, HDR headroom, and shader-based tone mapping for <see cref="Compositor"/>.
/// </summary>
public sealed record CompositorColorManagementOptions
{
    /// <summary>
    /// Legacy sRGB direct compositing (default). Preserves established non-linear
    /// sRGB channel blending and existing pixel output bit-for-bit.
    /// </summary>
    public static CompositorColorManagementOptions LegacySrgb { get; } = new()
    {
        EnableLinearBlending = false,
        WorkingColorSpace = ProGpuColorSpace.Srgb,
        InputColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = null,
        WorkingFormat = null,
        ToneMapping = null,
        DisplayMetadata = null,
        OutputIccProfile = null,
        EnableLinearTextureConversion = false
    };

    /// <summary>
    /// Linear-light FP16 (<c>Rgba16float</c>) compositing in Linear sRGB resolved to sRGB output.
    /// Eliminates dark-edge alpha blending seams and 8-bit gradient banding.
    /// </summary>
    public static CompositorColorManagementOptions LinearSrgb { get; } = new()
    {
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearSrgb,
        InputColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.Srgb,
        WorkingFormat = TextureFormat.Rgba16float,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        EnableLinearTextureConversion = true
    };

    /// <summary>
    /// Wide-gamut linear-light FP16 compositing in Linear Display P3 for OLED and Apple P3 displays.
    /// </summary>
    public static CompositorColorManagementOptions LinearDisplayP3 { get; } = new()
    {
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        InputColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.DisplayP3,
        WorkingFormat = TextureFormat.Rgba16float,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        EnableLinearTextureConversion = true
    };

    /// <summary>
    /// Ultra-wide-gamut linear-light FP16 compositing in Linear Rec.2020.
    /// </summary>
    public static CompositorColorManagementOptions LinearRec2020 { get; } = new()
    {
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearRec2020,
        InputColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.Rec2020,
        WorkingFormat = TextureFormat.Rgba16float,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.SoftDesaturate, EnableDithering = true },
        DisplayMetadata = HdrDisplayMetadata.Sdr,
        EnableLinearTextureConversion = true
    };

    /// <summary>
    /// Apple Liquid Retina XDR / Pro Display XDR extended linear Display P3 HDR compositing preset.
    /// </summary>
    public static CompositorColorManagementOptions HdrAppleXdr { get; } = new()
    {
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        InputColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.LinearDisplayP3,
        WorkingFormat = TextureFormat.Rgba16float,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
        DisplayMetadata = HdrDisplayMetadata.AppleXdr,
        EnableLinearTextureConversion = true
    };

    /// <summary>
    /// Windows DXGI scRGB FP16 HDR compositing preset (linear Display P3 working -> scRGB 80-nit output).
    /// </summary>
    public static CompositorColorManagementOptions HdrScRgb { get; } = new()
    {
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearDisplayP3,
        InputColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.ScRgbLinear,
        WorkingFormat = TextureFormat.Rgba16float,
        ToneMapping = ToneMappingOptions.None with { GamutMapping = GamutMappingMode.None, EnableDithering = false },
        DisplayMetadata = HdrDisplayMetadata.WindowsScRgb,
        EnableLinearTextureConversion = true
    };

    /// <summary>
    /// HDR10 ST.2084 PQ BT.2020 compositing preset with BT.2390 EETF highlight roll-off.
    /// </summary>
    public static CompositorColorManagementOptions Hdr10Pq { get; } = new()
    {
        EnableLinearBlending = true,
        WorkingColorSpace = ProGpuColorSpace.LinearRec2020,
        InputColorSpace = ProGpuColorSpace.Srgb,
        OutputColorSpace = ProGpuColorSpace.Hdr10PqRec2020,
        WorkingFormat = TextureFormat.Rgba16float,
        ToneMapping = ToneMappingOptions.HdrOledBt2390,
        DisplayMetadata = HdrDisplayMetadata.OledHdr1000,
        EnableLinearTextureConversion = true
    };

    /// <summary>
    /// Derives compositor color management options directly from a negotiated <see cref="SwapChainColorState"/>.
    /// </summary>
    public static CompositorColorManagementOptions FromSwapChainState(in SwapChainColorState state)
    {
        if (state.RequestedPreset == SwapChainColorPreset.LegacySrgb &&
            !state.EnableLinearBlending &&
            state.OutputIccProfile is null &&
            !state.EffectiveToneMapping.IsActive)
        {
            return LegacySrgb;
        }

        return new CompositorColorManagementOptions
        {
            EnableLinearBlending = state.EnableLinearBlending || state.IsHdrActive || state.IsWideGamutActive,
            WorkingColorSpace = state.WorkingColorSpace.ToLinearSpace(),
            InputColorSpace = ProGpuColorSpace.Srgb,
            OutputColorSpace = state.OutputColorSpace,
            WorkingFormat = TextureFormat.Rgba16float,
            ToneMapping = state.EffectiveToneMapping,
            DisplayMetadata = state.DisplayMetadata,
            OutputIccProfile = state.OutputIccProfile,
            EnableLinearTextureConversion = true
        };
    }

    public bool EnableLinearBlending { get; init; }
    public ProGpuColorSpace WorkingColorSpace { get; init; } = ProGpuColorSpace.LinearSrgb;
    public ProGpuColorSpace InputColorSpace { get; init; } = ProGpuColorSpace.Srgb;
    public ProGpuColorSpace? OutputColorSpace { get; init; }
    public TextureFormat? WorkingFormat { get; init; }
    public ToneMappingOptions? ToneMapping { get; init; }
    public HdrDisplayMetadata? DisplayMetadata { get; init; }
    public IccColorProfile? OutputIccProfile { get; init; }
    public bool EnableLinearTextureConversion { get; init; } = true;

    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(WorkingColorSpace);
        ArgumentNullException.ThrowIfNull(InputColorSpace);
        if (WorkingFormat is { } fmt &&
            fmt is not (TextureFormat.Rgba16float or TextureFormat.Rgba32float or
                        TextureFormat.Bgra8Unorm or TextureFormat.Bgra8UnormSrgb or
                        TextureFormat.Rgba8Unorm or TextureFormat.Rgba8UnormSrgb or
                        TextureFormat.Rgb10A2Unorm))
        {
            throw new ArgumentOutOfRangeException(
                nameof(WorkingFormat),
                fmt,
                "Compositor working format must be a renderable color attachment format.");
        }
    }
}
