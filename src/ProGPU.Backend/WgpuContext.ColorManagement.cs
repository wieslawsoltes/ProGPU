using System;
using Silk.NET.WebGPU;

namespace ProGPU.Backend;

public unsafe partial class WgpuContext
{
    private SwapChainColorConfiguration _swapChainColorConfiguration = SwapChainColorConfiguration.LegacySrgb;
    private SwapChainColorState _swapChainColorState = SwapChainColorState.CreateLegacy(TextureFormat.Bgra8Unorm);
    private nint _nativeMetalLayerHandle;

    /// <summary>
    /// Gets the requested swapchain color-management and HDR configuration.
    /// Defaults to <see cref="SwapChainColorConfiguration.LegacySrgb"/>.
    /// </summary>
    public SwapChainColorConfiguration SwapChainColorConfiguration => _swapChainColorConfiguration;

    /// <summary>
    /// Gets the actual negotiated swapchain color state (format, working/output color spaces,
    /// HDR headroom, and effective tone mapping).
    /// </summary>
    public SwapChainColorState SwapChainColorState => _swapChainColorState;

    /// <summary>
    /// Raised whenever the negotiated <see cref="SwapChainColorState"/> changes after
    /// swapchain configuration or dynamic color-space reconfiguration.
    /// </summary>
    public event Action<SwapChainColorState>? SwapChainColorStateChanged;

    /// <summary>
    /// Selects the preferred surface format for the given <paramref name="configuration"/>
    /// from the formats advertised by the surface.
    /// </summary>
    public static TextureFormat ChooseSurfaceFormat(
        ReadOnlySpan<TextureFormat> formats,
        SwapChainColorConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        if (configuration.Preset == SwapChainColorPreset.LegacySrgb &&
            configuration.PreferredFormats is null or { Length: 0 })
        {
            return ChooseSurfaceFormat(formats);
        }
        return SwapChainColorNegotiator.ChooseSurfaceFormat(formats, configuration);
    }

    /// <summary>
    /// Queries live display HDR capabilities when available (e.g., Apple XDR EDR headroom on macOS),
    /// falling back to the configured <see cref="SwapChainColorConfiguration.DisplayMetadata"/>.
    /// </summary>
    public HdrDisplayMetadata QueryDisplayHdrMetadata()
    {
        if (AppleMetalLayerColorManagement.TryQueryMainScreenHdrMetadata(out var appleMeta))
        {
            return appleMeta;
        }
        return _swapChainColorConfiguration.DisplayMetadata.Sanitize();
    }

    /// <summary>
    /// Updates the swapchain color management and HDR configuration. When a presentation surface
    /// is already initialized, re-negotiates capabilities, applies platform color-space metadata
    /// (such as Apple <c>CAMetalLayer</c> EDR/Display-P3, Dawn <c>SurfaceColorManagement</c>, or
    /// Browser WebGPU <c>colorSpace</c>/<c>toneMapping</c>), and reconfigures the swapchain.
    /// </summary>
    public bool ConfigureSwapChainColor(SwapChainColorConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        SwapChainColorState publishedState;
        bool configured = true;

        lock (RenderLock)
        {
            _swapChainColorConfiguration = configuration;

            if (Surface != null && Device != null)
            {
                _hasSurfaceConfigurationCapabilities = false;
                uint w = _lastWidth > 0 ? _lastWidth : 1;
                uint h = _lastHeight > 0 ? _lastHeight : 1;
                configured = TryConfigureSwapChainCore(w, h, refreshCapabilities: true, waitForCompletion: true);
                publishedState = _swapChainColorState;
            }
            else if (BackendKind == WgpuBackendKind.BrowserWebGpu && Api is IWebGpuBrowserSurfaceColorApi browserColorApi)
            {
                TextureFormat[] advertised = [SwapChainFormat, TextureFormat.Rgba16float, TextureFormat.Bgra8Unorm, TextureFormat.Rgba8Unorm];
                TextureFormat selected = ChooseSurfaceFormat(advertised, configuration);
                var resolved = ResolveActiveSwapChainColorState(selected);
                browserColorApi.ConfigureBrowserSurfaceColor(
                    resolved.ConfiguredFormat,
                    resolved.WebGpuColorSpaceName,
                    resolved.WebGpuToneMappingModeName);
                SwapChainFormat = resolved.ConfiguredFormat;
                _swapChainColorState = resolved;
                publishedState = resolved;
            }
            else
            {
                // Headless or pre-surface initialization: resolve against current SwapChainFormat
                var resolved = ResolveActiveSwapChainColorState(SwapChainFormat);
                _swapChainColorState = resolved;
                publishedState = resolved;
            }
        }

        SwapChainColorStateChanged?.Invoke(publishedState);
        return configured;
    }

    internal void RegisterNativeMetalLayerHandle(nint metalLayer)
    {
        _nativeMetalLayerHandle = metalLayer;
    }

    private TextureFormat SelectSurfaceFormatForActiveConfiguration(ReadOnlySpan<TextureFormat> formats)
    {
        return ChooseSurfaceFormat(formats, _swapChainColorConfiguration);
    }

    private SwapChainColorState ResolveActiveSwapChainColorState(TextureFormat negotiatedFormat)
    {
        HdrDisplayMetadata? probed = null;
        if (OperatingSystem.IsMacOS() &&
            _swapChainColorConfiguration.Preset != SwapChainColorPreset.LegacySrgb &&
            AppleMetalLayerColorManagement.TryQueryMainScreenHdrMetadata(out var appleMeta))
        {
            probed = appleMeta;
        }
        return SwapChainColorNegotiator.ResolveState(negotiatedFormat, _swapChainColorConfiguration, probed);
    }

    private void PublishConfiguredSwapChainColorState(TextureFormat negotiatedFormat)
    {
        var state = ResolveActiveSwapChainColorState(negotiatedFormat);
        _swapChainColorState = state;
        if (_nativeMetalLayerHandle != 0 &&
            _swapChainColorConfiguration.Preset != SwapChainColorPreset.LegacySrgb)
        {
            AppleMetalLayerColorManagement.TryConfigureMetalLayer(_nativeMetalLayerHandle, in state);
        }
    }

    private bool TryConfigureExternalSurfaceWithColor(
        IWebGpuExternalSurfaceApi externalSurface,
        uint configuredWidth,
        uint configuredHeight,
        out PresentMode? configuredPresentMode)
    {
        if (externalSurface is IWebGpuExternalSurfaceColorApi colorApi &&
            _swapChainColorConfiguration.Preset != SwapChainColorPreset.LegacySrgb)
        {
            var state = colorApi.ConfigureExternalSurfaceColor(
                Surface,
                configuredWidth,
                configuredHeight,
                _vsync,
                _swapChainColorConfiguration,
                out var mode);
            configuredPresentMode = mode;
            SwapChainFormat = state.ConfiguredFormat;
            _swapChainColorState = state;
            return true;
        }

        configuredPresentMode = null;
        return false;
    }
}
