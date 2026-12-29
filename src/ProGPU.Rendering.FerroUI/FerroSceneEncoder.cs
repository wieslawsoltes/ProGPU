using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using FerroUI.Host.Interop;
using ProGPU.Rendering.Abstractions;

namespace ProGPU.Rendering.FerroUI;

/// <summary>
/// Zero-allocation <see cref="IProGpuSceneEncoder"/> writing directly into a pooled <c>'FHS1'</c>
/// <see cref="FerroSceneWriter"/> command ring buffer.
/// </summary>
public sealed class FerroSceneEncoder : IProGpuSceneEncoder
{
    private readonly FerroSceneWriter _writer;
    private readonly bool _ownsWriter;
    private bool _disposed;

    public FerroSceneEncoder(int initialCapacity = 16 * 1024)
    {
        _writer = new FerroSceneWriter(initialCapacity);
        _ownsWriter = true;
    }

    public FerroSceneEncoder(FerroSceneWriter writer, bool ownsWriter = false)
    {
        ArgumentNullException.ThrowIfNull(writer);
        _writer = writer;
        _ownsWriter = ownsWriter;
    }

    /// <summary>Underlying pooled <see cref="FerroSceneWriter"/> for direct native ring flushing.</summary>
    public FerroSceneWriter NativeWriter => _writer;

    public uint CommandCount => _writer.CommandCount;

    public int WrittenBytes => _writer.WrittenBytes;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _writer.Reset();
    }

    public ReadOnlySpan<byte> GetEncodedBytes()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _writer.GetWrittenSpan();
    }

    // ========================================================================
    // Retained Compositor Scene Ops
    // ========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CreateVisual(uint visualId, ProGpuVisualKind kind = ProGpuVisualKind.DrawList)
        => _writer.CreateVisual(visualId, FerroRenderMapper.ToHostVisualKind(kind));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DestroyVisual(uint visualId) => _writer.DestroyVisual(visualId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetRoot(uint visualId) => _writer.SetRoot(visualId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearChildren(uint parentId) => _writer.ClearChildren(parentId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AddChild(uint parentId, uint childId, int zIndex = 0)
        => _writer.AddChild(parentId, childId, zIndex);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void RemoveChild(uint parentId, uint childId) => _writer.RemoveChild(parentId, childId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetBounds(uint visualId, float x, float y, float width, float height)
        => _writer.SetBounds(visualId, x, y, width, height);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetTransform(uint visualId, float m11, float m12, float m21, float m22, float m31, float m32)
        => _writer.SetTransform(visualId, m11, m12, m21, m22, m31, m32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetOpacity(uint visualId, float opacity) => _writer.SetOpacity(visualId, opacity);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetVisible(uint visualId, bool visible) => _writer.SetVisible(visualId, visible);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetClipRect(uint visualId, float x, float y, float width, float height, float rx = 0f, float ry = 0f)
        => _writer.SetClipRect(visualId, x, y, width, height, rx, ry);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearClipRect(uint visualId) => _writer.ClearClipRect(visualId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetSolidColor(uint visualId, uint rgba8) => _writer.SetSolidColor(visualId, rgba8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void BeginDrawList(uint visualId) => _writer.BeginDrawList(visualId);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EndDrawList() => _writer.EndDrawList();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetTag(uint visualId, ulong userTag) => _writer.SetTag(visualId, userTag);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetHitTestVisible(uint visualId, bool hitTestVisible)
        => _writer.SetHitTestVisible(visualId, hitTestVisible);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetBlurEffect(uint visualId, float radius) => _writer.SetBlurEffect(visualId, radius);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetDropShadow(uint visualId, float dx, float dy, float blur, uint rgba8)
        => _writer.SetDropShadow(visualId, dx, dy, blur, rgba8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetClearColor(uint rgba8) => _writer.SetClearColor(rgba8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetClipGeometry(uint visualId, IProGpuGeometry? geometry)
        => _writer.SetClipGeometry(visualId, geometry?.NativeHandle ?? 0UL);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void SetClipGeometryHandle(uint visualId, ulong geometryHandle)
        => _writer.SetClipGeometry(visualId, geometryHandle);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void ClearClipGeometry(uint visualId) => _writer.ClearClipGeometry(visualId);

    // ========================================================================
    // 2D Draw-List Ops
    // ========================================================================

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawClear(uint rgba8) => _writer.DrawClear(rgba8);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawRect(
        float x,
        float y,
        float width,
        float height,
        float rx = 0f,
        float ry = 0f,
        uint fillRgba8 = 0u,
        uint strokeRgba8 = 0u,
        float strokeWidth = 0f)
        => _writer.DrawRect(x, y, width, height, rx, ry, fillRgba8, strokeRgba8, strokeWidth);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawEllipse(
        float cx,
        float cy,
        float rx,
        float ry,
        uint fillRgba8 = 0u,
        uint strokeRgba8 = 0u,
        float strokeWidth = 0f)
        => _writer.DrawEllipse(cx, cy, rx, ry, fillRgba8, strokeRgba8, strokeWidth);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawLine(
        float x1,
        float y1,
        float x2,
        float y2,
        uint strokeRgba8,
        float strokeWidth,
        ProGpuLineCap cap = ProGpuLineCap.Flat)
        => _writer.DrawLine(x1, y1, x2, y2, strokeRgba8, strokeWidth, FerroRenderMapper.ToHostLineCap(cap));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawGeometry(IProGpuGeometry geometry, uint fillRgba8 = 0u, uint strokeRgba8 = 0u, float strokeWidth = 0f)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        _writer.DrawGeometry(geometry.NativeHandle, fillRgba8, strokeRgba8, strokeWidth);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawGeometryHandle(ulong geometryHandle, uint fillRgba8 = 0u, uint strokeRgba8 = 0u, float strokeWidth = 0f)
        => _writer.DrawGeometry(geometryHandle, fillRgba8, strokeRgba8, strokeWidth);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawBitmap(
        IProGpuBitmap bitmap,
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
        ArgumentNullException.ThrowIfNull(bitmap);
        _writer.DrawBitmap(bitmap.NativeHandle, srcX, srcY, srcWidth, srcHeight, dstX, dstY, dstWidth, dstHeight, opacity);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawBitmapHandle(
        ulong bitmapHandle,
        float srcX,
        float srcY,
        float srcWidth,
        float srcHeight,
        float dstX,
        float dstY,
        float dstWidth,
        float dstHeight,
        float opacity = 1f)
        => _writer.DrawBitmap(bitmapHandle, srcX, srcY, srcWidth, srcHeight, dstX, dstY, dstWidth, dstHeight, opacity);

    public void DrawText(
        float x,
        float y,
        ReadOnlySpan<char> text,
        float fontSize,
        uint rgba8,
        float maxWidth = 0f,
        ReadOnlySpan<char> family = default,
        uint weight = 400u,
        uint slant = 0u)
        => _writer.DrawText(x, y, text, fontSize, rgba8, maxWidth, family, weight, slant);

    public void DrawTextUtf8(
        float x,
        float y,
        ReadOnlySpan<byte> textUtf8,
        float fontSize,
        uint rgba8,
        float maxWidth = 0f,
        ReadOnlySpan<byte> familyUtf8 = default,
        uint weight = 400u,
        uint slant = 0u)
        => _writer.DrawTextUtf8(x, y, textUtf8, fontSize, rgba8, maxWidth, familyUtf8, weight, slant);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawGlyphRun(IProGpuGlyphRun glyphRun, float x, float y, uint rgba8)
    {
        ArgumentNullException.ThrowIfNull(glyphRun);
        _writer.DrawGlyphRun(glyphRun.NativeHandle, x, y, rgba8);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void DrawGlyphRunHandle(ulong glyphRunHandle, float x, float y, uint rgba8)
        => _writer.DrawGlyphRun(glyphRunHandle, x, y, rgba8);

    public void DrawLinearGradientRect(
        float x,
        float y,
        float width,
        float height,
        float rx,
        float ry,
        float x0,
        float y0,
        float x1,
        float y1,
        ReadOnlySpan<ProGpuGradientStop> stops)
    {
        ReadOnlySpan<FerroHostGradientStop> hostStops = MemoryMarshal.Cast<ProGpuGradientStop, FerroHostGradientStop>(stops);
        _writer.DrawLinearGradientRect(x, y, width, height, rx, ry, x0, y0, x1, y1, hostStops);
    }

    /// <summary>
    /// Zero-copy fast path casting bit-identical 120-byte <see cref="ProGpuUiQuad"/> batches
    /// directly to <see cref="FerroHostUiQuad"/> into the <c>'FHS1'</c> ring buffer.
    /// </summary>
    public void DrawUiQuads(ReadOnlySpan<ProGpuUiQuad> quads)
    {
        if (quads.IsEmpty)
        {
            return;
        }

        ReadOnlySpan<FerroHostUiQuad> hostQuads = MemoryMarshal.Cast<ProGpuUiQuad, FerroHostUiQuad>(quads);
        _writer.DrawUiQuads(hostQuads);
    }

    public void DrawRadialGradientRect(
        float x,
        float y,
        float width,
        float height,
        float rx,
        float ry,
        float centerX,
        float centerY,
        float originX,
        float originY,
        float radiusX,
        float radiusY,
        ReadOnlySpan<ProGpuGradientStop> stops,
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad)
    {
        ReadOnlySpan<FerroHostGradientStop> hostStops = MemoryMarshal.Cast<ProGpuGradientStop, FerroHostGradientStop>(stops);
        _writer.DrawRadialGradientRect(
            x, y, width, height, rx, ry, centerX, centerY, originX, originY, radiusX, radiusY,
            hostStops, FerroRenderMapper.ToHostGradientSpread(spread));
    }

    public void DrawLinearGradientGeometryHandle(
        ulong geometryHandle,
        float x0,
        float y0,
        float x1,
        float y1,
        ReadOnlySpan<ProGpuGradientStop> stops,
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad)
    {
        ReadOnlySpan<FerroHostGradientStop> hostStops = MemoryMarshal.Cast<ProGpuGradientStop, FerroHostGradientStop>(stops);
        _writer.DrawLinearGradientGeometry(
            geometryHandle, x0, y0, x1, y1, hostStops, FerroRenderMapper.ToHostGradientSpread(spread));
    }

    public void DrawRadialGradientGeometryHandle(
        ulong geometryHandle,
        float centerX,
        float centerY,
        float originX,
        float originY,
        float radiusX,
        float radiusY,
        ReadOnlySpan<ProGpuGradientStop> stops,
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad)
    {
        ReadOnlySpan<FerroHostGradientStop> hostStops = MemoryMarshal.Cast<ProGpuGradientStop, FerroHostGradientStop>(stops);
        _writer.DrawRadialGradientGeometry(
            geometryHandle, centerX, centerY, originX, originY, radiusX, radiusY,
            hostStops, FerroRenderMapper.ToHostGradientSpread(spread));
    }

    public void DrawStrokeGeometryExtHandle(
        ulong geometryHandle,
        uint strokeRgba8,
        float strokeWidth,
        ProGpuLineCap cap = ProGpuLineCap.Flat,
        ProGpuLineJoin join = ProGpuLineJoin.Miter,
        float miterLimit = 10f,
        float dashOffset = 0f,
        ReadOnlySpan<float> dashes = default)
        => _writer.DrawStrokeGeometryExt(
            geometryHandle,
            strokeRgba8,
            strokeWidth,
            FerroRenderMapper.ToHostLineCap(cap),
            FerroRenderMapper.ToHostLineJoin(join),
            miterLimit,
            dashOffset,
            dashes);

    public void DrawRoundedRectExt(
        float x,
        float y,
        float width,
        float height,
        float topLeftRadius,
        float topRightRadius,
        float bottomRightRadius,
        float bottomLeftRadius,
        uint fillRgba8 = 0u,
        uint strokeRgba8 = 0u,
        float strokeWidth = 0f,
        ProGpuLineCap cap = ProGpuLineCap.Flat,
        ProGpuLineJoin join = ProGpuLineJoin.Miter,
        float miterLimit = 10f,
        float dashOffset = 0f,
        ReadOnlySpan<float> dashes = default)
        => _writer.DrawRoundedRectExt(
            x, y, width, height,
            topLeftRadius, topRightRadius, bottomRightRadius, bottomLeftRadius,
            fillRgba8, strokeRgba8, strokeWidth,
            FerroRenderMapper.ToHostLineCap(cap),
            FerroRenderMapper.ToHostLineJoin(join),
            miterLimit, dashOffset, dashes);

    public void DrawPositionedGlyphs(
        ulong fontHandle,
        float fontSize,
        float baselineX,
        float baselineY,
        uint rgba8,
        ReadOnlySpan<ushort> glyphIds,
        ReadOnlySpan<float> advances = default,
        ReadOnlySpan<float> offsetsXy = default)
        => _writer.DrawPositionedGlyphs(fontHandle, fontSize, baselineX, baselineY, rgba8, glyphIds, advances, offsetsXy);

    public void DrawPolyline(
        ReadOnlySpan<float> pointsXy,
        uint strokeRgba8,
        float strokeWidth,
        ProGpuLineCap cap = ProGpuLineCap.Flat,
        ProGpuLineJoin join = ProGpuLineJoin.Miter,
        bool closed = false)
        => _writer.DrawPolyline(
            pointsXy,
            strokeRgba8,
            strokeWidth,
            FerroRenderMapper.ToHostLineCap(cap),
            FerroRenderMapper.ToHostLineJoin(join),
            closed);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushClipRect(float x, float y, float width, float height, float rx = 0f, float ry = 0f)
        => _writer.PushClipRect(x, y, width, height, rx, ry);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushClipGeometry(IProGpuGeometry geometry)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        _writer.PushClipGeometry(geometry.NativeHandle);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushClipGeometryHandle(ulong geometryHandle) => _writer.PushClipGeometry(geometryHandle);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushTransform(float m11, float m12, float m21, float m22, float m31, float m32)
        => _writer.PushTransform(m11, m12, m21, m22, m31, m32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushOpacity(float opacity) => _writer.PushOpacity(opacity);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushBlendMode(ProGpuBlendMode blendMode)
        => _writer.PushBlendMode(FerroRenderMapper.ToHostBlendMode(blendMode));

    public void PushOpacityMaskGradient(
        float boundsX,
        float boundsY,
        float boundsWidth,
        float boundsHeight,
        float x0,
        float y0,
        float x1,
        float y1,
        ReadOnlySpan<ProGpuGradientStop> stops,
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad)
    {
        ReadOnlySpan<FerroHostGradientStop> hostStops = MemoryMarshal.Cast<ProGpuGradientStop, FerroHostGradientStop>(stops);
        _writer.PushOpacityMaskGradient(
            boundsX, boundsY, boundsWidth, boundsHeight, x0, y0, x1, y1,
            hostStops, FerroRenderMapper.ToHostGradientSpread(spread));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void PushOpacityMaskBitmapHandle(
        ulong bitmapHandle,
        float boundsX,
        float boundsY,
        float boundsWidth,
        float boundsHeight,
        float opacity = 1f)
        => _writer.PushOpacityMaskBitmap(bitmapHandle, boundsX, boundsY, boundsWidth, boundsHeight, opacity);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Pop(uint count = 1u) => _writer.Pop(count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void CommitAndRender(double timestampSec) => _writer.CommitAndRender(timestampSec);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsWriter)
        {
            _writer.Dispose();
        }
    }
}
