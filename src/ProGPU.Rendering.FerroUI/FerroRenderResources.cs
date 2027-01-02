using System.Buffers;
using FerroUI.Host.Interop;
using ProGPU.Rendering.Abstractions;

namespace ProGPU.Rendering.FerroUI;

public sealed class FerroBitmapAdapter : IProGpuBitmap
{
    private readonly FerroBitmap _bitmap;
    private readonly uint _width;
    private readonly uint _height;

    internal FerroBitmapAdapter(FerroBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        _bitmap = bitmap;
        bitmap.GetSize(out _width, out _height);
    }

    internal FerroBitmapAdapter(FerroBitmap bitmap, uint width, uint height)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        _bitmap = bitmap;
        _width = width;
        _height = height;
    }

    public FerroBitmap NativeBitmap => _bitmap;
    public ulong NativeHandle => _bitmap.Handle;
    public uint Width => _width;
    public uint Height => _height;
    public bool IsDisposed => _bitmap.IsDisposed;

    public void Dispose() => _bitmap.Dispose();
}

public sealed class FerroGeometryAdapter : IProGpuGeometry
{
    private readonly FerroGeometry _geometry;

    internal FerroGeometryAdapter(FerroGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        _geometry = geometry;
    }

    public FerroGeometry NativeGeometry => _geometry;
    public ulong NativeHandle => _geometry.Handle;
    public bool IsDisposed => _geometry.IsDisposed;

    public bool HitTest(float x, float y, float strokeWidth = 0f)
        => _geometry.HitTest(x, y, strokeWidth);

    public ProGpuRectF GetBounds()
    {
        FerroHostRectF bounds = _geometry.GetBounds();
        return FerroRenderMapper.ToRectF(in bounds);
    }

    public void Dispose() => _geometry.Dispose();
}

public sealed class FerroFontAdapter : IProGpuFont
{
    private readonly FerroFont _font;

    internal FerroFontAdapter(FerroFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        _font = font;
    }

    public FerroFont NativeFont => _font;
    public ulong NativeHandle => _font.Handle;
    public bool IsDisposed => _font.IsDisposed;

    public void Dispose() => _font.Dispose();
}

public sealed class FerroGlyphRunAdapter : IProGpuGlyphRun
{
    private readonly FerroGlyphRun _glyphRun;

    internal FerroGlyphRunAdapter(FerroGlyphRun glyphRun)
    {
        ArgumentNullException.ThrowIfNull(glyphRun);
        _glyphRun = glyphRun;
    }

    public FerroGlyphRun NativeGlyphRun => _glyphRun;
    public ulong NativeHandle => _glyphRun.Handle;
    public bool IsDisposed => _glyphRun.IsDisposed;

    public void Dispose() => _glyphRun.Dispose();
}

/// <summary>
/// <see cref="IProGpuRenderTarget"/> adapter wrapping a native <see cref="FerroRenderTarget"/>
/// with zero-allocation pixel readback, PNG encoding, and native front-to-back hit-testing.
/// </summary>
public sealed class FerroRenderTargetAdapter : IProGpuRenderTarget
{
    private readonly FerroRenderTarget _target;
    private readonly ProGPU.Windowing.FerroUI.FerroWindowAdapter? _window;
    private uint _width;
    private uint _height;
    private float _scaleFactor;

    internal FerroRenderTargetAdapter(
        FerroRenderTarget target,
        uint width,
        uint height,
        float scaleFactor,
        ProGPU.Windowing.FerroUI.FerroWindowAdapter? window = null)
    {
        ArgumentNullException.ThrowIfNull(target);
        _target = target;
        _window = window;
        _width = width;
        _height = height;
        _scaleFactor = float.IsFinite(scaleFactor) && scaleFactor > 0f ? scaleFactor : 1f;
    }

    public FerroRenderTarget NativeTarget => _target;
    public ulong NativeHandle => _target.Handle;
    public uint Width => _window is { IsDisposed: false } ? Math.Max(1u, _window.GetMetrics().PhysicalWidth) : _width;
    public uint Height => _window is { IsDisposed: false } ? Math.Max(1u, _window.GetMetrics().PhysicalHeight) : _height;
    public float ScaleFactor => _window is { IsDisposed: false } ? _window.GetMetrics().EffectiveScaleFactor : _scaleFactor;
    public bool IsDisposed => _target.IsDisposed;

    public void Resize(uint width, uint height, float scale = 1f)
    {
        uint safeW = Math.Max(1u, width);
        uint safeH = Math.Max(1u, height);
        float safeScale = float.IsFinite(scale) && scale > 0f ? scale : 1f;
        _target.Resize(safeW, safeH, safeScale);
        _width = safeW;
        _height = safeH;
        _scaleFactor = safeScale;
    }

    public void SetRawHandle(ProGPU.Windowing.Abstractions.ProGpuSurfaceHandle? surface)
    {
        if (!surface.HasValue || surface.Value.Kind == ProGPU.Windowing.Abstractions.ProGpuSurfaceKind.None)
        {
            _target.SetRawHandle(null, _width, _height, _scaleFactor);
            return;
        }
        ProGPU.Windowing.Abstractions.ProGpuSurfaceHandle s = surface.Value;
        uint safeW = Math.Max(1u, s.Width);
        uint safeH = Math.Max(1u, s.Height);
        float safeScale = s.EffectiveScaleFactor;
        FerroHostRawHandles raw = ProGPU.Windowing.FerroUI.FerroSurfaceHandleMapper.ToHostRawHandles(in s);
        _target.SetRawHandle(raw, safeW, safeH, safeScale);
        _width = safeW;
        _height = safeH;
        _scaleFactor = safeScale;
    }

    public bool TryReadPixelsRgba(Span<byte> destination, out uint width, out uint height, out uint stride)
        => _target.TryReadPixelsRgba(destination, out width, out height, out stride);

    public byte[] ReadPixelsRgba(out uint width, out uint height, out uint stride)
        => _target.ReadPixelsRgba(out width, out height, out stride);

    public bool TryEncodePng(Span<byte> destination, out int bytesWritten)
        => _target.TryEncodePng(destination, out bytesWritten);

    public byte[] EncodePng() => _target.EncodePng();

    public int HitTestPoint(float x, float y, Span<ProGpuHitTestResult> destination)
    {
        if (destination.IsEmpty)
        {
            return _target.HitTestPoint(x, y, Span<FerroHostHitResult>.Empty);
        }

        FerroHostHitResult[]? rented = null;
        Span<FerroHostHitResult> nativeBuf = destination.Length <= 32
            ? stackalloc FerroHostHitResult[32]
            : (rented = ArrayPool<FerroHostHitResult>.Shared.Rent(destination.Length));
        try
        {
            Span<FerroHostHitResult> slice = nativeBuf[..destination.Length];
            int total = _target.HitTestPoint(x, y, slice);
            int copyCount = Math.Min(total, destination.Length);
            for (int i = 0; i < copyCount; i++)
            {
                destination[i] = FerroRenderMapper.ToHitTestResult(in slice[i]);
            }
            return total;
        }
        finally
        {
            if (rented is not null)
            {
                ArrayPool<FerroHostHitResult>.Shared.Return(rented);
            }
        }
    }

    public void Dispose() => _target.Dispose();
}
