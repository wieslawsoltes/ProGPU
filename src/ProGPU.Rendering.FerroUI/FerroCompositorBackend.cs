using System.Runtime.InteropServices;
using FerroUI.Host.Interop;
using ProGPU.Rendering.Abstractions;
using ProGPU.Windowing.Abstractions;
using ProGPU.Windowing.FerroUI;

namespace ProGPU.Rendering.FerroUI;

/// <summary>
/// Standalone Silk.NET-free <see cref="IProGpuCompositorBackend"/> backed by <see cref="FerroRenderer"/>
/// and <see cref="FerroCompositor"/> over the <c>'FHS1'</c> zero-allocation command ring.
/// </summary>
public sealed class FerroCompositorBackend : IProGpuCompositorBackend
{
    private readonly FerroRenderer _renderer;
    private readonly FerroCompositor _compositor;
    private readonly ProGpuRenderBackendKind _activeBackend;
    private bool _disposed;

    internal FerroCompositorBackend(FerroRenderer renderer, FerroCompositor compositor)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(compositor);
        _renderer = renderer;
        _compositor = compositor;
        _activeBackend = FerroRenderMapper.FromHostRenderBackend(renderer.Backend);
    }

    public FerroRenderer NativeRenderer => _renderer;
    public FerroCompositor NativeCompositor => _compositor;
    public ProGpuRenderBackendKind ActiveBackend => _activeBackend;
    public bool IsDisposed => _disposed || _compositor.IsDisposed || _renderer.IsDisposed;

    public IProGpuRenderTarget CreateWindowTarget(IProGpuWindow window)
    {
        ArgumentNullException.ThrowIfNull(window);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (window is not FerroWindowAdapter ferroWindow)
        {
            throw new ArgumentException(
                $"Window must be a {nameof(FerroWindowAdapter)} created by {nameof(FerroWindowingPlatform)}.",
                nameof(window));
        }

        ProGpuWindowMetrics metrics = ferroWindow.GetMetrics();
        FerroRenderTarget target = _compositor.CreateWindowTarget(ferroWindow.NativeWindow);
        return new FerroRenderTargetAdapter(
            target,
            Math.Max(1u, metrics.PhysicalWidth),
            Math.Max(1u, metrics.PhysicalHeight),
            metrics.EffectiveScaleFactor,
            ferroWindow);
    }

    public IProGpuRenderTarget CreateOffscreenTarget(uint width, uint height, float scale = 1f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint safeW = Math.Max(1u, width);
        uint safeH = Math.Max(1u, height);
        float safeScale = float.IsFinite(scale) && scale > 0f ? scale : 1f;
        FerroRenderTarget target = _compositor.CreateOffscreenTarget(safeW, safeH, safeScale);
        return new FerroRenderTargetAdapter(target, safeW, safeH, safeScale);
    }

    public IProGpuRenderTarget CreateRawHandleTarget(in ProGpuSurfaceHandle surface)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        uint safeW = Math.Max(1u, surface.Width);
        uint safeH = Math.Max(1u, surface.Height);
        float safeScale = surface.EffectiveScaleFactor;
        FerroHostRawHandles raw = FerroSurfaceHandleMapper.ToHostRawHandles(in surface);
        if (raw.WindowKind == FerroHostRawWindowKind.None)
        {
            return CreateOffscreenTarget(safeW, safeH, safeScale);
        }
        FerroRenderTarget target = _compositor.CreateRawHandleTarget(in raw, safeW, safeH, safeScale);
        return new FerroRenderTargetAdapter(target, safeW, safeH, safeScale);
    }

    public IProGpuSceneEncoder CreateSceneEncoder(int initialCapacity = 16 * 1024)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FerroSceneEncoder(initialCapacity);
    }

    public void SubmitScene(IProGpuRenderTarget target, IProGpuSceneEncoder encoder)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(encoder);
        ObjectDisposedException.ThrowIf(_disposed, this);

        FerroRenderTargetAdapter ferroTarget = UnwrapTarget(target);
        if (encoder is FerroSceneEncoder ferroEncoder)
        {
            ferroEncoder.NativeWriter.Flush(_compositor, ferroTarget.NativeTarget);
            return;
        }

        ReadOnlySpan<byte> encoded = encoder.GetEncodedBytes();
        if (!encoded.IsEmpty)
        {
            _compositor.SubmitRing(ferroTarget.NativeTarget, encoded);
            encoder.Reset();
        }
    }

    public void SubmitRawRing(IProGpuRenderTarget target, ReadOnlySpan<byte> ringBytes)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ringBytes.IsEmpty)
        {
            return;
        }

        _compositor.SubmitRing(UnwrapTarget(target).NativeTarget, ringBytes);
    }

    public ProGpuFrameStats RenderFrame(IProGpuRenderTarget target, double timestampSec)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        FerroHostFrameStats stats = _compositor.RenderFrame(UnwrapTarget(target).NativeTarget, timestampSec);
        return FerroRenderMapper.ToFrameStats(in stats);
    }

    public ProGpuFrameStats SubmitAndRenderScene(IProGpuRenderTarget target, IProGpuSceneEncoder encoder, double timestampSec)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(encoder);
        ObjectDisposedException.ThrowIf(_disposed, this);

        FerroRenderTargetAdapter ferroTarget = UnwrapTarget(target);
        if (encoder is FerroSceneEncoder ferroEncoder)
        {
            FerroHostFrameStats fused = ferroEncoder.NativeWriter.FlushAndRender(
                _compositor,
                ferroTarget.NativeTarget,
                timestampSec);
            return FerroRenderMapper.ToFrameStats(in fused);
        }

        ReadOnlySpan<byte> encoded = encoder.GetEncodedBytes();
        FerroHostFrameStats stats = _compositor.SubmitAndRenderRing(ferroTarget.NativeTarget, encoded, timestampSec);
        if (!encoded.IsEmpty)
        {
            encoder.Reset();
        }
        return FerroRenderMapper.ToFrameStats(in stats);
    }

    public void StartScalarAnimation(
        IProGpuRenderTarget target,
        uint visualId,
        ProGpuAnimProperty property,
        float from,
        float to,
        double durationSec,
        ProGpuEasingKind easing = ProGpuEasingKind.Linear)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _compositor.StartScalarAnimation(
            UnwrapTarget(target).NativeTarget,
            visualId,
            FerroRenderMapper.ToHostAnimProperty(property),
            from,
            to,
            durationSec,
            FerroRenderMapper.ToHostEasingKind(easing));
    }

    public void StartSpringAnimation(
        IProGpuRenderTarget target,
        uint visualId,
        ProGpuAnimProperty property,
        float from,
        float to,
        float initialVelocity,
        float stiffness,
        float damping,
        float mass = 1f)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _compositor.StartSpringAnimation(
            UnwrapTarget(target).NativeTarget,
            visualId,
            FerroRenderMapper.ToHostAnimProperty(property),
            from,
            to,
            initialVelocity,
            stiffness,
            damping,
            mass);
    }

    public void StopAnimation(
        IProGpuRenderTarget target,
        uint visualId,
        ProGpuAnimProperty property = ProGpuAnimProperty.All)
    {
        ArgumentNullException.ThrowIfNull(target);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _compositor.StopAnimation(
            UnwrapTarget(target).NativeTarget,
            visualId,
            FerroRenderMapper.ToHostAnimProperty(property));
    }

    public IProGpuBitmap CreateBitmapRgba(uint width, uint height, uint stride, ReadOnlySpan<byte> rgba)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FerroBitmapAdapter(_renderer.CreateBitmapRgba(width, height, stride, rgba), width, height);
    }

    /// <summary>Returns <see langword="true"/> when the native runtime supports in-place RGBA bitmap updates (v1.4 slot 75).</summary>
    public bool SupportsBitmapUpdate => _renderer.SupportsBitmapUpdate;

    /// <summary>Returns <see langword="true"/> when the native runtime supports compiled reusable display lists (v1.4 slot 76).</summary>
    public bool SupportsDisplayLists => _compositor.SupportsDisplayLists;

    /// <summary>Updates an existing RGBA bitmap in-place (full or sub-rect) without reallocating handles.</summary>
    public bool TryUpdateBitmapRgba(IProGpuBitmap bitmap, uint x, uint y, uint width, uint height, uint stride, ReadOnlySpan<byte> rgba)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (bitmap is not FerroBitmapAdapter ferroBmp)
        {
            return false;
        }
        return _renderer.TryUpdateBitmapRgba(ferroBmp.NativeBitmap, x, y, width, height, stride, rgba);
    }

    /// <summary>Compiles an <c>'FHS1'</c> 2D draw-command ring into an immutable GPU-fragment-cached <see cref="FerroDisplayList"/>.</summary>
    public FerroDisplayList CreateDisplayListFromRing(ReadOnlySpan<byte> ringBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _compositor.CreateDisplayListFromRing(ringBytes);
    }

    public IProGpuBitmap DecodeBitmap(ReadOnlySpan<byte> encodedBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FerroBitmapAdapter(_renderer.DecodeBitmap(encodedBytes));
    }

    public IProGpuGeometry CreatePathGeometry(
        ReadOnlySpan<ProGpuPathVerb> verbs,
        ReadOnlySpan<float> coords,
        ProGpuFillRule fillRule = ProGpuFillRule.NonZero)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ReadOnlySpan<FerroHostPathVerb> hostVerbs = MemoryMarshal.Cast<ProGpuPathVerb, FerroHostPathVerb>(verbs);
        return new FerroGeometryAdapter(_renderer.CreatePathGeometry(hostVerbs, coords, FerroRenderMapper.ToHostFillRule(fillRule)));
    }

    public IProGpuGeometry CombineGeometry(
        IProGpuGeometry a,
        IProGpuGeometry b,
        ProGpuGeometryCombineMode mode)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (a is not FerroGeometryAdapter ga || b is not FerroGeometryAdapter gb)
        {
            throw new ArgumentException("Geometries must be created by the same FerroCompositorBackend.", nameof(a));
        }

        return new FerroGeometryAdapter(_renderer.CombineGeometry(
            ga.NativeGeometry,
            gb.NativeGeometry,
            FerroRenderMapper.ToHostCombineMode(mode)));
    }

    public ProGpuTextMetrics MeasureText(
        ReadOnlySpan<char> text,
        float fontSize,
        ReadOnlySpan<char> family = default,
        uint weight = 400u,
        uint slant = 0u,
        float maxWidth = 0f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        FerroHostTextMetrics metrics = _renderer.MeasureText(text, fontSize, family, weight, slant, maxWidth);
        return FerroRenderMapper.ToTextMetrics(in metrics);
    }

    public IProGpuGlyphRun CreateGlyphRun(
        ReadOnlySpan<char> text,
        float fontSize,
        ReadOnlySpan<char> family = default,
        uint weight = 400u,
        uint slant = 0u)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FerroGlyphRunAdapter(_renderer.CreateGlyphRun(text, fontSize, family, weight, slant));
    }

    public IProGpuFont LoadFontBytes(ReadOnlySpan<byte> fontBytes, uint faceIndex = 0u)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return new FerroFontAdapter(_renderer.LoadFontBytes(fontBytes, faceIndex));
    }

    public IProGpuGlyphRun CreatePositionedGlyphRun(
        IProGpuFont font,
        float fontSize,
        ReadOnlySpan<ushort> glyphIds,
        ReadOnlySpan<float> advances = default,
        ReadOnlySpan<float> offsetsXy = default,
        float originX = 0f,
        float originY = 0f)
    {
        ArgumentNullException.ThrowIfNull(font);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (font is not FerroFontAdapter ferroFont)
        {
            throw new ArgumentException($"Font must be a {nameof(FerroFontAdapter)} created by {nameof(FerroCompositorBackend)}.", nameof(font));
        }

        return new FerroGlyphRunAdapter(_renderer.CreatePositionedGlyphRun(
            ferroFont.NativeFont,
            fontSize,
            glyphIds,
            advances,
            offsetsXy,
            originX,
            originY));
    }

    private static FerroRenderTargetAdapter UnwrapTarget(IProGpuRenderTarget target)
    {
        if (target is FerroRenderTargetAdapter adapter)
        {
            return adapter;
        }

        throw new ArgumentException(
            $"Render target must be a {nameof(FerroRenderTargetAdapter)} created by {nameof(FerroCompositorBackend)}.",
            nameof(target));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _compositor.Dispose();
        _renderer.Dispose();
    }
}
