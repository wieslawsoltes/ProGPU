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

    void PushClipRect(float x, float y, float width, float height, float rx = 0f, float ry = 0f);
    void PushClipGeometry(IProGpuGeometry geometry);
    void PushClipGeometryHandle(ulong geometryHandle);
    void PushTransform(float m11, float m12, float m21, float m22, float m31, float m32);
    void PushOpacity(float opacity);
    void PushBlendMode(ProGpuBlendMode blendMode);
    void Pop(uint count = 1u);

    void CommitAndRender(double timestampSec);
}
