using System;
using System.Collections.Generic;
using System.Numerics;
using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    private const int MaxCachedLinearizedTextures = 128;

    private readonly record struct LinearizedTextureKey(
        ulong SourceTextureId,
        uint SourceGeneration,
        ProGpuColorSpace WorkingSpace,
        ulong ColorManagementVersion);

    private sealed class CachedLinearizedTexture
    {
        public required GpuTexture Texture { get; init; }
        public long LastUsedTick { get; set; }
    }

    private CompositorColorManagementOptions _colorManagement = CompositorColorManagementOptions.LegacySrgb;
    private ulong _colorManagementVersion;
    private ulong _compiledSceneColorManagementVersion;
    private TextureFormat _presentationFormat;
    private GpuTexture? _linearWorkingTargetTexture;
    private GpuTexture? _offscreenLinearWorkingTexture;
    private readonly Dictionary<LinearizedTextureKey, CachedLinearizedTexture> _linearizedTextureCache = new();
    private long _linearizedTextureClock;
    private bool _colorManagementSubscribedToTextureDisposal;

    /// <summary>
    /// Active compositor color management options.
    /// </summary>
    public CompositorColorManagementOptions ColorManagement =>
        _colorManagement ?? CompositorColorManagementOptions.LegacySrgb;

    /// <summary>
    /// True when the compositor blends all primitives, text, brushes, textures, layers,
    /// and effects in a linear-light working space before resolving to the display format.
    /// </summary>
    public bool IsLinearBlendingEnabled => _colorManagement?.EnableLinearBlending == true;

    /// <summary>
    /// Active working color space used for blending and composition.
    /// </summary>
    public ProGpuColorSpace WorkingColorSpace => _colorManagement?.EnableLinearBlending == true
        ? _colorManagement.WorkingColorSpace
        : ProGpuColorSpace.Srgb;

    /// <summary>
    /// Effective output color space targeted by presentation resolves.
    /// </summary>
    public ProGpuColorSpace EffectiveOutputColorSpace =>
        _colorManagement?.OutputColorSpace ??
        (_context?.SwapChainColorState.OutputColorSpace ?? ProGpuColorSpace.Srgb);

    /// <summary>
    /// Effective tone mapping configuration applied during display resolve.
    /// </summary>
    public ToneMappingOptions EffectiveToneMapping =>
        _colorManagement?.ToneMapping ??
        (_colorManagement?.EnableLinearBlending == true && _context is not null
            ? _context.SwapChainColorState.EffectiveToneMapping
            : ToneMappingOptions.None);

    /// <summary>
    /// Effective HDR/SDR display luminance metadata.
    /// </summary>
    public HdrDisplayMetadata EffectiveDisplayMetadata =>
        _colorManagement?.DisplayMetadata ??
        (_context is not null ? _context.SwapChainColorState.DisplayMetadata : HdrDisplayMetadata.Sdr);

    /// <summary>
    /// Target presentation swapchain/surface texture format.
    /// When linear blending is active this may differ from <see cref="RenderFormat"/>
    /// (for example <c>Rgba16float</c> working format resolved to <c>Bgra8Unorm</c> or <c>Rgb10A2Unorm</c>).
    /// </summary>
    public TextureFormat PresentationFormat => _presentationFormat;

    /// <summary>
    /// Monotonically increasing version bumped whenever color management settings change.
    /// </summary>
    public ulong ColorManagementVersion => _colorManagementVersion;

    private void InitializeColorManagement(TextureFormat? explicitRenderFormat, CompositorOptions options)
    {
        _colorManagement = options.ColorManagement ?? CompositorColorManagementOptions.LegacySrgb;
        _colorManagement.Validate();
        _presentationFormat = explicitRenderFormat ?? _context.SwapChainFormat;
        RenderFormat = _colorManagement.EnableLinearBlending
            ? (_colorManagement.WorkingFormat ?? TextureFormat.Rgba16float)
            : _presentationFormat;

        if (!_colorManagementSubscribedToTextureDisposal)
        {
            GpuTexture.OnDisposedWithDevice += OnTrackedTextureDisposedForColorManagement;
            _colorManagementSubscribedToTextureDisposal = true;
        }
    }

    /// <summary>
    /// Reconfigures end-to-end linear color management, working/output color spaces,
    /// tone mapping, HDR headroom, and optional ICC output profile at runtime.
    /// Invalidates cached pipelines, layer caches, effect caches, and compiled scenes cleanly.
    /// </summary>
    public void ConfigureColorManagement(CompositorColorManagementOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(Compositor));
        }

        lock (_context.RenderLock)
        {
            _colorManagement = options;
            _colorManagementVersion++;

            TextureFormat newRenderFormat = options.EnableLinearBlending
                ? (options.WorkingFormat ?? TextureFormat.Rgba16float)
                : _presentationFormat;

            bool formatChanged = newRenderFormat != RenderFormat;
            RenderFormat = newRenderFormat;

            ClearLinearizedTextureCache();
            ReleaseAllEffectTexturesForColorManagement();
            ReleaseAllLayerTexturesForColorManagement();
            DisposeAutoLayerCache();

            if (formatChanged)
            {
                ReleaseMsaaResources();
                _retainedMsaaValid = false;
                _rasterPresentationTexture?.Dispose();
                _rasterPresentationTexture = null;
                _linearWorkingTargetTexture?.Dispose();
                _linearWorkingTargetTexture = null;
                _offscreenLinearWorkingTexture?.Dispose();
                _offscreenLinearWorkingTexture = null;
                _advancedBlendScratchTexture?.Dispose();
                _advancedBlendScratchTexture = null;
                _advancedBlendSourceTexture?.Dispose();
                _advancedBlendSourceTexture = null;
                _advancedBlendPipeline = null;
                _vectorPipeline = null;
                _solidRectPipeline = null;
                _solidRoundedPipeline = null;
                _textPipeline = null;
                _texturePipeline = null;
                _vectorPipelineOffscreen = null;
                _solidRectPipelineOffscreen = null;
                _solidRoundedPipelineOffscreen = null;
                _textPipelineOffscreen = null;
                _texturePipelineOffscreen = null;
                _chartLinePipeline = null;
                _chartScatterPipeline = null;
                _chartLinePipelineOffscreen = null;
                _chartScatterPipelineOffscreen = null;
                _selectedPipelines.Clear();
                _pipelineCache.ClearRenderPipelines();
            }

            ReleaseCompiledRenderBundle();
            InvalidateChangedArea();
            InvalidateCompiledScene("Color management configuration changed");
        }
    }

    /// <summary>
    /// Synchronizes compositor color management and presentation format with the
    /// underlying <see cref="WgpuContext.SwapChainColorState"/>.
    /// </summary>
    public void SyncColorManagementWithSwapChain()
    {
        if (_isDisposed)
        {
            throw new ObjectDisposedException(nameof(Compositor));
        }

        lock (_context.RenderLock)
        {
            _presentationFormat = _context.SwapChainFormat;
            var derived = CompositorColorManagementOptions.FromSwapChainState(_context.SwapChainColorState);
            ConfigureColorManagement(derived);
        }
    }

    /// <summary>
    /// Converts a straight RGBA color from <paramref name="sourceSpace"/> (or <see cref="CompositorColorManagementOptions.InputColorSpace"/>)
    /// into the compositor's active <see cref="WorkingColorSpace"/> while preserving alpha and extended HDR range.
    /// Returns <paramref name="color"/> unchanged when legacy sRGB mode is active.
    /// </summary>
    public Vector4 ConvertColorToWorkingSpace(Vector4 color, ProGpuColorSpace? sourceSpace = null)
    {
        if (_colorManagement is not { EnableLinearBlending: true } cm)
        {
            return color;
        }

        var src = sourceSpace ?? cm.InputColorSpace;
        var dst = cm.WorkingColorSpace;
        if (src.Equals(dst))
        {
            return color;
        }

        Vector3 rgb = src.ConvertRgbTo(new Vector3(color.X, color.Y, color.Z), dst);
        return new Vector4(rgb.X, rgb.Y, rgb.Z, color.W);
    }

    /// <summary>
    /// Ensures a sampled 2D texture is converted into the compositor's linear working
    /// color space when linear blending and automatic texture conversion are enabled.
    /// Uses a bounded per-compositor GPU cache keyed by texture identity and generation.
    /// </summary>
    internal GpuTexture ResolveTextureForWorkingSpace(GpuTexture texture)
    {
        if (_colorManagement is not { EnableLinearBlending: true, EnableLinearTextureConversion: true } cm)
        {
            return texture;
        }

        if (texture.IsDisposed ||
            texture.Width == 0 ||
            texture.Height == 0 ||
            texture.Dimension != GpuTextureDimension.Dimension2D ||
            texture.DepthOrArrayLayers != 1 ||
            texture.SampleCount != 1 ||
            (texture.Usage & TextureUsage.TextureBinding) == 0 ||
            !ReferenceEquals(texture.Context, _context))
        {
            return texture;
        }

        var workingSpace = cm.WorkingColorSpace;
        var srcSpace = texture.ColorSpace;
        if (srcSpace.Equals(workingSpace))
        {
            return texture;
        }

        // Hardware sRGB views decode sRGB -> Linear sRGB automatically during textureSample().
        if (texture.Format is TextureFormat.Rgba8UnormSrgb or TextureFormat.Bgra8UnormSrgb &&
            workingSpace.Equals(ProGpuColorSpace.LinearSrgb) &&
            srcSpace.Gamut == ColorGamut.Srgb &&
            srcSpace.IccProfile is null)
        {
            return texture;
        }

        var key = new LinearizedTextureKey(
            texture.Id,
            texture.Generation,
            workingSpace,
            _colorManagementVersion);

        if (_linearizedTextureCache.TryGetValue(key, out var cached) &&
            !cached.Texture.IsDisposed &&
            cached.Texture.Width == texture.Width &&
            cached.Texture.Height == texture.Height)
        {
            cached.LastUsedTick = ++_linearizedTextureClock;
            return cached.Texture;
        }

        if (cached is not null)
        {
            cached.Texture.Dispose();
            _linearizedTextureCache.Remove(key);
        }

        if (_linearizedTextureCache.Count >= MaxCachedLinearizedTextures)
        {
            EvictOldestLinearizedTexture();
        }

        var converted = new GpuTexture(
            _context,
            texture.Width,
            texture.Height,
            TextureFormat.Rgba16float,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Linearized Working Texture",
            alphaMode: GpuTextureAlphaMode.Premultiplied,
            colorSpace: workingSpace);

        try
        {
            var resolveRequest = ColorManagementResolveRequest.Create(
                srcSpace,
                workingSpace,
                TextureFormat.Rgba16float,
                toneMapping: ToneMappingOptions.None,
                displayMetadata: texture.HdrMetadata ?? EffectiveDisplayMetadata,
                sourceIsPremultiplied: texture.AlphaMode == GpuTextureAlphaMode.Premultiplied,
                outputPremultiplied: true);

            GpuColorManagementProcessor.Resolve(texture, converted, in resolveRequest);
        }
        catch
        {
            converted.Dispose();
            throw;
        }

        _linearizedTextureCache[key] = new CachedLinearizedTexture
        {
            Texture = converted,
            LastUsedTick = ++_linearizedTextureClock
        };
        return converted;
    }

    internal bool RequiresColorManagedPresentationResolve(TextureFormat targetFormat)
    {
        if (RenderFormat != targetFormat)
        {
            return true;
        }

        if (_colorManagement.OutputIccProfile is not null)
        {
            return true;
        }

        var tm = EffectiveToneMapping;
        if (tm.IsActive)
        {
            return true;
        }

        if (!_colorManagement.EnableLinearBlending)
        {
            return false;
        }

        var dstSpace = EffectiveOutputColorSpace;
        if (!WorkingColorSpace.Equals(dstSpace))
        {
            return true;
        }

        if (MathF.Abs(EffectiveDisplayMetadata.LinearOutputScale - 1f) > 0.001f)
        {
            return true;
        }

        return false;
    }

    private void RenderSceneColorManaged(
        Visual root,
        uint logicalWidth,
        uint logicalHeight,
        TextureView* targetView,
        TextureFormat presentationFormat)
    {
        GetRootRenderTargetSize(logicalWidth, logicalHeight, out uint defaultRenderWidth, out uint defaultRenderHeight);
        uint targetWidth = _explicitRenderTargetWidth ?? Math.Max(1u, defaultRenderWidth);
        uint targetHeight = _explicitRenderTargetHeight ?? Math.Max(1u, defaultRenderHeight);
        RenderTargetViewport viewport = NormalizeRenderTargetViewport(
            _explicitRenderTargetViewport ?? RenderTargetViewport.Full(targetWidth, targetHeight),
            targetWidth,
            targetHeight);
        uint presentationWidth = Math.Max(1u, RoundNonNegativeToUInt(viewport.Width));
        uint presentationHeight = Math.Max(1u, RoundNonNegativeToUInt(viewport.Height));

        if (_linearWorkingTargetTexture is null ||
            _linearWorkingTargetTexture.IsDisposed ||
            _linearWorkingTargetTexture.Width != presentationWidth ||
            _linearWorkingTargetTexture.Height != presentationHeight ||
            _linearWorkingTargetTexture.Format != RenderFormat)
        {
            _linearWorkingTargetTexture?.Dispose();
            _linearWorkingTargetTexture = new GpuTexture(
                _context,
                presentationWidth,
                presentationHeight,
                RenderFormat,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                "Linear Color-Managed Working Target",
                alphaMode: GpuTextureAlphaMode.Premultiplied,
                colorSpace: WorkingColorSpace);
        }

        float dpiScale = _explicitDpiScale ??
            (_currentDpiScale > 0f
                ? _currentDpiScale
                : MathF.Max(1f, (float)presentationWidth / Math.Max(1u, logicalWidth)));

        RenderOffscreen(
            root,
            logicalWidth,
            logicalHeight,
            _linearWorkingTargetTexture,
            padding: 0f,
            dpiScale: dpiScale,
            clearColor: ClearColor,
            loadExistingContents: false,
            includeRootTransform: true,
            includeRootVisualState: true);

        ResolveWorkingTextureToTargetView(
            _linearWorkingTargetTexture,
            targetView,
            presentationFormat,
            new GpuTextureBlitViewport(viewport.X, viewport.Y, viewport.Width, viewport.Height));
    }

    private void ResolveWorkingTextureToTargetView(
        GpuTexture workingSource,
        TextureView* targetView,
        TextureFormat presentationFormat,
        GpuTextureBlitViewport? viewport)
    {
        var dstSpace = ResolveCompatibleOutputSpace(presentationFormat, EffectiveOutputColorSpace);
        IccColorTransform? outputIcc = _colorManagement.OutputIccProfile is { } iccProfile &&
            ProGpuColorSpace.FromIccProfile(iccProfile) is { } iccSpace
            ? IccColorTransform.Create(WorkingColorSpace, iccSpace)
            : null;

        var request = ColorManagementResolveRequest.Create(
            WorkingColorSpace,
            dstSpace,
            presentationFormat,
            toneMapping: EffectiveToneMapping,
            displayMetadata: EffectiveDisplayMetadata,
            sourceIsPremultiplied: workingSource.AlphaMode == GpuTextureAlphaMode.Premultiplied,
            outputPremultiplied: true,
            iccTransform: outputIcc);

        Vector4 clearRgb = ClearColor;
        var clear = new Color
        {
            R = clearRgb.X,
            G = clearRgb.Y,
            B = clearRgb.Z,
            A = clearRgb.W
        };

        GpuColorManagementProcessor.Resolve(
            workingSource,
            targetView,
            presentationFormat,
            in request,
            destinationViewport: viewport,
            clearColor: clear);
    }

    private void RenderOffscreenColorManagedResolve(
        Visual node,
        uint width,
        uint height,
        GpuTexture targetTexture,
        Vector2 rootTranslation,
        float dpiScale,
        Vector4? clearColor,
        bool loadExistingContents,
        bool includeRootTransform,
        bool includeRootVisualState,
        Vector2? logicalExtent,
        bool includeRootOpacityOnly)
    {
        uint workingWidth = Math.Max(1u, targetTexture.Width);
        uint workingHeight = Math.Max(1u, targetTexture.Height);

        if (_offscreenLinearWorkingTexture is null ||
            _offscreenLinearWorkingTexture.IsDisposed ||
            _offscreenLinearWorkingTexture.Width != workingWidth ||
            _offscreenLinearWorkingTexture.Height != workingHeight ||
            _offscreenLinearWorkingTexture.Format != RenderFormat)
        {
            _offscreenLinearWorkingTexture?.Dispose();
            _offscreenLinearWorkingTexture = new GpuTexture(
                _context,
                workingWidth,
                workingHeight,
                RenderFormat,
                TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                "Offscreen Linear Working Target",
                alphaMode: GpuTextureAlphaMode.Premultiplied,
                colorSpace: WorkingColorSpace);
        }

        if (loadExistingContents && (targetTexture.Usage & TextureUsage.TextureBinding) != 0)
        {
            var loadRequest = ColorManagementResolveRequest.Create(
                targetTexture.ColorSpace,
                WorkingColorSpace,
                RenderFormat,
                toneMapping: ToneMappingOptions.None,
                displayMetadata: targetTexture.HdrMetadata ?? EffectiveDisplayMetadata,
                sourceIsPremultiplied: targetTexture.AlphaMode == GpuTextureAlphaMode.Premultiplied,
                outputPremultiplied: true);
            GpuColorManagementProcessor.Resolve(targetTexture, _offscreenLinearWorkingTexture, in loadRequest);
        }

        RenderOffscreen(
            node,
            width,
            height,
            _offscreenLinearWorkingTexture,
            rootTranslation,
            dpiScale,
            clearColor,
            loadExistingContents,
            includeRootTransform,
            includeRootVisualState,
            logicalExtent,
            includeRootOpacityOnly);

        var requestedTargetSpace = !targetTexture.ColorSpace.Equals(ProGpuColorSpace.Srgb)
            ? targetTexture.ColorSpace
            : EffectiveOutputColorSpace;
        var dstSpace = ResolveCompatibleOutputSpace(targetTexture.Format, requestedTargetSpace);
        IccColorTransform? outputIcc = _colorManagement.OutputIccProfile is { } iccProfile &&
            ProGpuColorSpace.FromIccProfile(iccProfile) is { } iccSpace
            ? IccColorTransform.Create(WorkingColorSpace, iccSpace)
            : null;

        var resolveRequest = ColorManagementResolveRequest.Create(
            WorkingColorSpace,
            dstSpace,
            targetTexture.Format,
            toneMapping: EffectiveToneMapping,
            displayMetadata: targetTexture.HdrMetadata ?? EffectiveDisplayMetadata,
            sourceIsPremultiplied: true,
            outputPremultiplied: true,
            iccTransform: outputIcc);

        GpuColorManagementProcessor.Resolve(_offscreenLinearWorkingTexture, targetTexture, in resolveRequest);
    }

    private static ProGpuColorSpace ResolveCompatibleOutputSpace(
        TextureFormat targetFormat,
        ProGpuColorSpace requested)
    {
        bool isFloatFormat = targetFormat is TextureFormat.Rgba16float or TextureFormat.Rgba32float;
        if (!isFloatFormat && requested.IsLinear &&
            targetFormat is TextureFormat.Rgba8Unorm or TextureFormat.Bgra8Unorm)
        {
            // Avoid encoding raw linear floats into an 8-bit UNORM texture unless an explicit non-linear OETF is used.
            return requested.WithTransfer(ColorTransferParameters.Srgb);
        }

        return requested;
    }

    private void ReleaseAllEffectTexturesForColorManagement()
    {
        foreach (var entry in _effectTextures.Values)
        {
            entry.Dispose();
        }
        _effectTextures.Clear();
        _effectCacheKeys.Clear();
    }

    private void ReleaseAllLayerTexturesForColorManagement()
    {
        foreach (var entry in _allocatedLayerTextures)
        {
            if (ReferenceEquals(entry.Key.LayerTexture, entry.Value))
            {
                entry.Key.LayerTexture = null;
            }
            entry.Value.Dispose();
        }
        _allocatedLayerTextures.Clear();
        _activeLayerTextureOwners.Clear();
    }

    private void EvictOldestLinearizedTexture()
    {
        LinearizedTextureKey? oldestKey = null;
        long oldestTick = long.MaxValue;
        foreach (var kv in _linearizedTextureCache)
        {
            if (kv.Value.LastUsedTick < oldestTick)
            {
                oldestTick = kv.Value.LastUsedTick;
                oldestKey = kv.Key;
            }
        }

        if (oldestKey is { } key && _linearizedTextureCache.Remove(key, out var evicted))
        {
            evicted.Texture.Dispose();
        }
    }

    private void ClearLinearizedTextureCache()
    {
        foreach (var entry in _linearizedTextureCache.Values)
        {
            entry.Texture.Dispose();
        }
        _linearizedTextureCache.Clear();
    }

    private void OnTrackedTextureDisposedForColorManagement(WgpuDeviceIdentity deviceIdentity, ulong textureId)
    {
        if (deviceIdentity != _deviceIdentity || _isDisposed || _linearizedTextureCache.Count == 0)
        {
            return;
        }

        lock (_context.RenderLock)
        {
            if (_isDisposed || _linearizedTextureCache.Count == 0)
            {
                return;
            }

            List<LinearizedTextureKey>? toRemove = null;
            foreach (var kv in _linearizedTextureCache)
            {
                if (kv.Key.SourceTextureId == textureId)
                {
                    toRemove ??= new List<LinearizedTextureKey>();
                    toRemove.Add(kv.Key);
                }
            }

            if (toRemove is not null)
            {
                for (int i = 0; i < toRemove.Count; i++)
                {
                    if (_linearizedTextureCache.Remove(toRemove[i], out var removed))
                    {
                        removed.Texture.Dispose();
                    }
                }
            }
        }
    }

    private void DisposeColorManagementResources()
    {
        if (_colorManagementSubscribedToTextureDisposal)
        {
            GpuTexture.OnDisposedWithDevice -= OnTrackedTextureDisposedForColorManagement;
            _colorManagementSubscribedToTextureDisposal = false;
        }

        _linearWorkingTargetTexture?.Dispose();
        _linearWorkingTargetTexture = null;
        _offscreenLinearWorkingTexture?.Dispose();
        _offscreenLinearWorkingTexture = null;
        ClearLinearizedTextureCache();
    }
}
