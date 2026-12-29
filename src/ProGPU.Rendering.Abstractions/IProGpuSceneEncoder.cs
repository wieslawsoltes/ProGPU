namespace ProGPU.Rendering.Abstractions;

/// <summary>Immutable native or managed bitmap resource handle.</summary>
public interface IProGpuBitmap : IDisposable
{
    ulong NativeHandle { get; }
    uint Width { get; }
    uint Height { get; }
    bool IsDisposed { get; }
}

/// <summary>Immutable vector path or combined geometry resource handle.</summary>
public interface IProGpuGeometry : IDisposable
{
    ulong NativeHandle { get; }
    bool IsDisposed { get; }
    bool HitTest(float x, float y, float strokeWidth = 0f);
    ProGpuRectF GetBounds();
}

/// <summary>Immutable loaded font typeface resource handle.</summary>
public interface IProGpuFont : IDisposable
{
    ulong NativeHandle { get; }
    bool IsDisposed { get; }
}

/// <summary>Immutable shaped glyph run resource handle.</summary>
public interface IProGpuGlyphRun : IDisposable
{
    ulong NativeHandle { get; }
    bool IsDisposed { get; }
}

/// <summary>
/// High-throughput zero-allocation encoder for retained visual-tree mutations, 2D draw lists,
/// and dirty-rect frame composition.
/// </summary>
public interface IProGpuSceneEncoder : IDisposable
{
    uint CommandCount { get; }
    int WrittenBytes { get; }

    void Reset();
    ReadOnlySpan<byte> GetEncodedBytes();

    // Retained compositor visual-tree mutations
    void CreateVisual(uint visualId, ProGpuVisualKind kind = ProGpuVisualKind.DrawList);
    void DestroyVisual(uint visualId);
    void SetRoot(uint visualId);
    void ClearChildren(uint parentId);
    void AddChild(uint parentId, uint childId, int zIndex = 0);
    void RemoveChild(uint parentId, uint childId);
    void SetBounds(uint visualId, float x, float y, float width, float height);
    void SetTransform(uint visualId, float m11, float m12, float m21, float m22, float m31, float m32);
    void SetOpacity(uint visualId, float opacity);
    void SetVisible(uint visualId, bool visible);
    void SetClipRect(uint visualId, float x, float y, float width, float height, float rx = 0f, float ry = 0f);
    void ClearClipRect(uint visualId);
    void SetSolidColor(uint visualId, uint rgba8);
    void BeginDrawList(uint visualId);
    void EndDrawList();
    void SetTag(uint visualId, ulong userTag);
    void SetHitTestVisible(uint visualId, bool hitTestVisible);
    void SetBlurEffect(uint visualId, float radius);
    void SetDropShadow(uint visualId, float dx, float dy, float blur, uint rgba8);
    void SetClearColor(uint rgba8);
    void SetClipGeometry(uint visualId, IProGpuGeometry? geometry) { }
    void SetClipGeometryHandle(uint visualId, ulong geometryHandle) { }
    void ClearClipGeometry(uint visualId) => SetClipGeometryHandle(visualId, 0UL);

    // 2D draw-list operations
    void DrawClear(uint rgba8);
    void DrawRect(
        float x,
        float y,
        float width,
        float height,
        float rx = 0f,
        float ry = 0f,
        uint fillRgba8 = 0u,
        uint strokeRgba8 = 0u,
        float strokeWidth = 0f);
    void DrawEllipse(
        float cx,
        float cy,
        float rx,
        float ry,
        uint fillRgba8 = 0u,
        uint strokeRgba8 = 0u,
        float strokeWidth = 0f);
    void DrawLine(
        float x1,
        float y1,
        float x2,
        float y2,
        uint strokeRgba8,
        float strokeWidth,
        ProGpuLineCap cap = ProGpuLineCap.Flat);
    void DrawGeometry(IProGpuGeometry geometry, uint fillRgba8 = 0u, uint strokeRgba8 = 0u, float strokeWidth = 0f);
    void DrawGeometryHandle(ulong geometryHandle, uint fillRgba8 = 0u, uint strokeRgba8 = 0u, float strokeWidth = 0f);
    void DrawBitmap(
        IProGpuBitmap bitmap,
        float srcX,
        float srcY,
        float srcWidth,
        float srcHeight,
        float dstX,
        float dstY,
        float dstWidth,
        float dstHeight,
        float opacity = 1f);
    void DrawBitmapHandle(
        ulong bitmapHandle,
        float srcX,
        float srcY,
        float srcWidth,
        float srcHeight,
        float dstX,
        float dstY,
        float dstWidth,
        float dstHeight,
        float opacity = 1f);
    void DrawText(
        float x,
        float y,
        ReadOnlySpan<char> text,
        float fontSize,
        uint rgba8,
        float maxWidth = 0f,
        ReadOnlySpan<char> family = default,
        uint weight = 400u,
        uint slant = 0u);
    void DrawTextUtf8(
        float x,
        float y,
        ReadOnlySpan<byte> textUtf8,
        float fontSize,
        uint rgba8,
        float maxWidth = 0f,
        ReadOnlySpan<byte> familyUtf8 = default,
        uint weight = 400u,
        uint slant = 0u);
    void DrawGlyphRun(IProGpuGlyphRun glyphRun, float x, float y, uint rgba8);
    void DrawGlyphRunHandle(ulong glyphRunHandle, float x, float y, uint rgba8);
    void DrawLinearGradientRect(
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
        ReadOnlySpan<ProGpuGradientStop> stops);
    void DrawUiQuads(ReadOnlySpan<ProGpuUiQuad> quads);

    void DrawRadialGradientRect(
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
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad) { }

    void DrawLinearGradientGeometryHandle(
        ulong geometryHandle,
        float x0,
        float y0,
        float x1,
        float y1,
        ReadOnlySpan<ProGpuGradientStop> stops,
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad) { }

    void DrawRadialGradientGeometryHandle(
        ulong geometryHandle,
        float centerX,
        float centerY,
        float originX,
        float originY,
        float radiusX,
        float radiusY,
        ReadOnlySpan<ProGpuGradientStop> stops,
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad) { }

    void DrawStrokeGeometryExtHandle(
        ulong geometryHandle,
        uint strokeRgba8,
        float strokeWidth,
        ProGpuLineCap cap = ProGpuLineCap.Flat,
        ProGpuLineJoin join = ProGpuLineJoin.Miter,
        float miterLimit = 10f,
        float dashOffset = 0f,
        ReadOnlySpan<float> dashes = default) { }

    void DrawRoundedRectExt(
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
        => DrawRect(x, y, width, height, topLeftRadius, topLeftRadius, fillRgba8, strokeRgba8, strokeWidth);

    void DrawPositionedGlyphs(
        ulong fontHandle,
        float fontSize,
        float baselineX,
        float baselineY,
        uint rgba8,
        ReadOnlySpan<ushort> glyphIds,
        ReadOnlySpan<float> advances = default,
        ReadOnlySpan<float> offsetsXy = default) { }

    void DrawPolyline(
        ReadOnlySpan<float> pointsXy,
        uint strokeRgba8,
        float strokeWidth,
        ProGpuLineCap cap = ProGpuLineCap.Flat,
        ProGpuLineJoin join = ProGpuLineJoin.Miter,
        bool closed = false) { }

    void PushClipRect(float x, float y, float width, float height, float rx = 0f, float ry = 0f);
    void PushClipGeometry(IProGpuGeometry geometry);
    void PushClipGeometryHandle(ulong geometryHandle);
    void PushTransform(float m11, float m12, float m21, float m22, float m31, float m32);
    void PushOpacity(float opacity);
    void PushBlendMode(ProGpuBlendMode blendMode);
    void PushOpacityMaskGradient(
        float boundsX,
        float boundsY,
        float boundsWidth,
        float boundsHeight,
        float x0,
        float y0,
        float x1,
        float y1,
        ReadOnlySpan<ProGpuGradientStop> stops,
        ProGpuGradientSpread spread = ProGpuGradientSpread.Pad) { }
    void PushOpacityMaskBitmapHandle(
        ulong bitmapHandle,
        float boundsX,
        float boundsY,
        float boundsWidth,
        float boundsHeight,
        float opacity = 1f) { }
    void Pop(uint count = 1u);

    void CommitAndRender(double timestampSec);
}
