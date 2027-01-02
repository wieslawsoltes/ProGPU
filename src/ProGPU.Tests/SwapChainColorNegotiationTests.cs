using System;
using ProGPU.Backend;
using ProGPU.Browser;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class SwapChainColorNegotiationTests
{
    private static readonly TextureFormat[] AllModernFormats =
    [
        TextureFormat.Bgra8Unorm,
        TextureFormat.Bgra8UnormSrgb,
        TextureFormat.Rgba8Unorm,
        TextureFormat.Rgba8UnormSrgb,
        TextureFormat.Rgb10A2Unorm,
        TextureFormat.Rgba16float
    ];

    private static readonly TextureFormat[] SdrOnlyFormats =
    [
        TextureFormat.Bgra8Unorm,
        TextureFormat.Rgba8Unorm
    ];

    [Fact]
    public void LegacySrgbPresetPreservesExactBackwardCompatibleBehavior()
    {
        var fmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.LegacySrgb);
        Assert.Equal(TextureFormat.Bgra8Unorm, fmt);

        var state = SwapChainColorNegotiator.ResolveState(fmt, SwapChainColorConfiguration.LegacySrgb);
        Assert.False(state.EnableLinearBlending);
        Assert.False(state.IsHdrActive);
        Assert.False(state.IsWideGamutActive);
        Assert.False(state.FellBackToSdr);
        Assert.False(state.RequiresColorManagedResolve(ProGpuColorSpace.Srgb));
        Assert.Equal("kCGColorSpaceSRGB", state.AppleColorSpaceName);
        Assert.Equal("srgb", state.WebGpuColorSpaceName);
        Assert.Equal("standard", state.WebGpuToneMappingModeName);
    }

    [Fact]
    public void SdrLinearDisplayP3AndRec2020PresetsNegotiateExpectedFormats()
    {
        // SdrLinearSrgb prefers Bgra8UnormSrgb when available
        var linearSrgbFmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.SdrLinearSrgb);
        Assert.Equal(TextureFormat.Bgra8UnormSrgb, linearSrgbFmt);
        var linearSrgbState = SwapChainColorNegotiator.ResolveState(linearSrgbFmt, SwapChainColorConfiguration.SdrLinearSrgb);
        Assert.True(linearSrgbState.EnableLinearBlending);
        Assert.True(linearSrgbState.IsSrgbHardwareFormat);
        Assert.False(linearSrgbState.IsHdrActive);

        // DisplayP3 prefers Rgba16float (avoids 8-bit banding on wide gamut)
        var p3Fmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.DisplayP3);
        Assert.Equal(TextureFormat.Rgba16float, p3Fmt);
        var p3State = SwapChainColorNegotiator.ResolveState(p3Fmt, SwapChainColorConfiguration.DisplayP3);
        Assert.True(p3State.IsWideGamutActive);
        Assert.Equal("display-p3", p3State.WebGpuColorSpaceName);

        // Rec2020 prefers Rgb10A2Unorm
        var rec2020Fmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.Rec2020);
        Assert.Equal(TextureFormat.Rgb10A2Unorm, rec2020Fmt);
        var rec2020State = SwapChainColorNegotiator.ResolveState(rec2020Fmt, SwapChainColorConfiguration.Rec2020);
        Assert.True(rec2020State.IsWideGamutActive);
    }

    [Fact]
    public void HdrPresetsNegotiateFp16And10BitFormatsAndAppleWebGpuDescriptors()
    {
        // Apple XDR Extended Linear Display P3 -> Rgba16float
        var xdrFmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.HdrExtendedLinearDisplayP3);
        Assert.Equal(TextureFormat.Rgba16float, xdrFmt);
        var xdrState = SwapChainColorNegotiator.ResolveState(xdrFmt, SwapChainColorConfiguration.HdrExtendedLinearDisplayP3);
        Assert.True(xdrState.IsHdrActive);
        Assert.True(xdrState.IsWideGamutActive);
        Assert.True(xdrState.IsLinearHardwareFormat);
        Assert.False(xdrState.FellBackToSdr);
        Assert.Equal("kCGColorSpaceExtendedLinearDisplayP3", xdrState.AppleColorSpaceName);
        Assert.Equal("display-p3", xdrState.WebGpuColorSpaceName);
        Assert.Equal("extended", xdrState.WebGpuToneMappingModeName);

        // Windows scRGB -> Rgba16float
        var scRgbFmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.HdrScRgb);
        Assert.Equal(TextureFormat.Rgba16float, scRgbFmt);
        var scRgbState = SwapChainColorNegotiator.ResolveState(scRgbFmt, SwapChainColorConfiguration.HdrScRgb);
        Assert.True(scRgbState.IsHdrActive);
        Assert.Equal(ProGpuColorSpace.ScRgbLinear, scRgbState.OutputColorSpace);
        Assert.Equal("kCGColorSpaceExtendedLinearSRGB", scRgbState.AppleColorSpaceName);

        // HDR10 PQ -> Rgb10A2Unorm
        var pqFmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.Hdr10Pq);
        Assert.Equal(TextureFormat.Rgb10A2Unorm, pqFmt);
        var pqState = SwapChainColorNegotiator.ResolveState(pqFmt, SwapChainColorConfiguration.Hdr10Pq);
        Assert.True(pqState.IsHdrActive);
        Assert.Equal(ProGpuColorSpace.Hdr10PqRec2020, pqState.OutputColorSpace);
        Assert.Equal("kCGColorSpaceITUR_2100_PQ", pqState.AppleColorSpaceName);

        // HLG -> Rgb10A2Unorm
        var hlgFmt = SwapChainColorNegotiator.ChooseSurfaceFormat(AllModernFormats, SwapChainColorConfiguration.HdrHlg);
        Assert.Equal(TextureFormat.Rgb10A2Unorm, hlgFmt);
        var hlgState = SwapChainColorNegotiator.ResolveState(hlgFmt, SwapChainColorConfiguration.HdrHlg);
        Assert.True(hlgState.IsHdrActive);
        Assert.Equal(ProGpuColorSpace.HlgRec2020, hlgState.OutputColorSpace);
        Assert.Equal("kCGColorSpaceITUR_2100_HLG", hlgState.AppleColorSpaceName);
    }

    [Fact]
    public void HdrPresetFallsBackGracefullyToToneMappedSdrWhenOnly8BitFormatsExist()
    {
        var fmt = SwapChainColorNegotiator.ChooseSurfaceFormat(SdrOnlyFormats, SwapChainColorConfiguration.HdrExtendedLinearDisplayP3);
        Assert.Equal(TextureFormat.Bgra8Unorm, fmt);

        var state = SwapChainColorNegotiator.ResolveState(fmt, SwapChainColorConfiguration.HdrExtendedLinearDisplayP3);
        Assert.False(state.IsHdrActive);
        Assert.True(state.FellBackToSdr);
        Assert.Equal(ProGpuColorSpace.DisplayP3, state.OutputColorSpace);
        Assert.NotEqual(ToneMappingOperator.None, state.EffectiveToneMapping.Operator);
        Assert.Equal(GamutMappingMode.SoftDesaturate, state.EffectiveToneMapping.GamutMapping);
        Assert.True(state.EffectiveToneMapping.EnableDithering);
        Assert.True(state.RequiresColorManagedResolve(ProGpuColorSpace.LinearDisplayP3));
    }

    [Fact]
    public void AppleMetalLayerMappingCoversAllStandardWideGamutAndHdrFormats()
    {
        Assert.Equal(AppleMetalLayerColorManagement.MtlPixelFormatRgba16Float,
            AppleMetalLayerColorManagement.ResolveMetalPixelFormat(TextureFormat.Rgba16float));
        Assert.Equal(AppleMetalLayerColorManagement.MtlPixelFormatRgb10A2Unorm,
            AppleMetalLayerColorManagement.ResolveMetalPixelFormat(TextureFormat.Rgb10A2Unorm));
        Assert.Equal(AppleMetalLayerColorManagement.MtlPixelFormatBgra8UnormSrgb,
            AppleMetalLayerColorManagement.ResolveMetalPixelFormat(TextureFormat.Bgra8UnormSrgb));
        Assert.Equal(AppleMetalLayerColorManagement.MtlPixelFormatBgra8Unorm,
            AppleMetalLayerColorManagement.ResolveMetalPixelFormat(TextureFormat.Bgra8Unorm));

        Assert.Equal("kCGColorSpaceExtendedLinearDisplayP3",
            AppleMetalLayerColorManagement.ResolveAppleColorSpaceName(ProGpuColorSpace.LinearDisplayP3, isHdrActive: true, isLinearFormat: true));
        Assert.Equal("kCGColorSpaceITUR_2100_PQ",
            AppleMetalLayerColorManagement.ResolveAppleColorSpaceName(ProGpuColorSpace.Hdr10PqRec2020, isHdrActive: true, isLinearFormat: false));
        Assert.Equal("kCGColorSpaceITUR_2100_HLG",
            AppleMetalLayerColorManagement.ResolveAppleColorSpaceName(ProGpuColorSpace.HlgRec2020, isHdrActive: true, isLinearFormat: false));
        Assert.Equal("kCGColorSpaceDisplayP3",
            AppleMetalLayerColorManagement.ResolveAppleColorSpaceName(ProGpuColorSpace.DisplayP3, isHdrActive: false, isLinearFormat: false));
        Assert.Equal("kCGColorSpaceAdobeRGB1998",
            AppleMetalLayerColorManagement.ResolveAppleColorSpaceName(ProGpuColorSpace.AdobeRgb, isHdrActive: false, isLinearFormat: false));

        // On non-Apple OSes, TryConfigureMetalLayer safely returns false
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsIOS())
        {
            var state = SwapChainColorState.CreateLegacy(TextureFormat.Bgra8Unorm);
            Assert.False(AppleMetalLayerColorManagement.TryConfigureMetalLayer(0x1234, in state));
        }
    }

    [Fact]
    public void BrowserGpuCapabilitiesAndCompositorColorOptionsDeriveCleanlyFromSwapChainState()
    {
        var caps = new BrowserGpuCapabilities
        {
            IsSupported = true,
            CanvasFormat = "rgba16float",
            ColorSpace = "display-p3",
            ToneMappingMode = "extended",
            SupportsHdr = true,
            SupportsDisplayP3 = true
        };
        Assert.True(caps.SupportsHdr);
        Assert.True(caps.SupportsDisplayP3);
        Assert.Equal("rgba16float", caps.CanvasFormat);
        Assert.Equal("display-p3", caps.ColorSpace);
        Assert.Equal("extended", caps.ToneMappingMode);

        var xdrState = SwapChainColorNegotiator.ResolveState(
            TextureFormat.Rgba16float,
            SwapChainColorConfiguration.HdrExtendedLinearDisplayP3);
        var cmOpts = ProGPU.Scene.CompositorColorManagementOptions.FromSwapChainState(in xdrState);
        Assert.True(cmOpts.EnableLinearBlending);
        Assert.Equal(ProGpuColorSpace.LinearDisplayP3, cmOpts.WorkingColorSpace);
        Assert.Equal(ProGpuColorSpace.LinearDisplayP3, cmOpts.OutputColorSpace);
        Assert.Equal(TextureFormat.Rgba16float, cmOpts.WorkingFormat);
    }
}
