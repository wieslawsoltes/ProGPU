using ProGPU.Windowing.Abstractions;

namespace ProGPU.Rendering.Abstractions;

/// <summary>
/// Window or offscreen retained render target supporting resize, hit-testing, and RGBA/PNG readback.
/// </summary>
public interface IProGpuRenderTarget : IDisposable
{
    ulong NativeHandle { get; }
    uint Width { get; }
    uint Height { get; }
    float ScaleFactor { get; }
    bool IsDisposed { get; }

    void Resize(uint width, uint height, float scale = 1f);
    void SetRawHandle(ProGpuSurfaceHandle? surface) { }
    bool TryReadPixelsRgba(Span<byte> destination, out uint width, out uint height, out uint stride);
    byte[] ReadPixelsRgba(out uint width, out uint height, out uint stride);
    bool TryEncodePng(Span<byte> destination, out int bytesWritten);
    byte[] EncodePng();
    int HitTestPoint(float x, float y, Span<ProGpuHitTestResult> destination);
}

/// <summary>
/// Retained visual-tree compositor and resource factory bound to a concrete rendering backend.
/// </summary>
public interface IProGpuCompositorBackend : IDisposable
{
    ProGpuRenderBackendKind ActiveBackend { get; }
    bool IsDisposed { get; }

    IProGpuRenderTarget CreateWindowTarget(IProGpuWindow window);
    IProGpuRenderTarget CreateOffscreenTarget(uint width, uint height, float scale = 1f);
    IProGpuRenderTarget CreateRawHandleTarget(in ProGpuSurfaceHandle surface)
        => throw new NotSupportedException($"CreateRawHandleTarget is not supported by {GetType().Name}.");
    IProGpuSceneEncoder CreateSceneEncoder(int initialCapacity = 16 * 1024);

    void SubmitScene(IProGpuRenderTarget target, IProGpuSceneEncoder encoder);
    void SubmitRawRing(IProGpuRenderTarget target, ReadOnlySpan<byte> ringBytes);
    ProGpuFrameStats RenderFrame(IProGpuRenderTarget target, double timestampSec);

    ProGpuFrameStats SubmitAndRenderScene(IProGpuRenderTarget target, IProGpuSceneEncoder encoder, double timestampSec)
    {
        SubmitScene(target, encoder);
        return RenderFrame(target, timestampSec);
    }

    void StartScalarAnimation(
        IProGpuRenderTarget target,
        uint visualId,
        ProGpuAnimProperty property,
        float from,
        float to,
        double durationSec,
        ProGpuEasingKind easing = ProGpuEasingKind.Linear);

    void StartSpringAnimation(
        IProGpuRenderTarget target,
        uint visualId,
        ProGpuAnimProperty property,
        float from,
        float to,
        float initialVelocity,
        float stiffness,
        float damping,
        float mass = 1f);

    void StopAnimation(
        IProGpuRenderTarget target,
        uint visualId,
        ProGpuAnimProperty property = ProGpuAnimProperty.All);

    IProGpuBitmap CreateBitmapRgba(uint width, uint height, uint stride, ReadOnlySpan<byte> rgba);
    IProGpuBitmap DecodeBitmap(ReadOnlySpan<byte> encodedBytes);

    IProGpuGeometry CreatePathGeometry(
        ReadOnlySpan<ProGpuPathVerb> verbs,
        ReadOnlySpan<float> coords,
        ProGpuFillRule fillRule = ProGpuFillRule.NonZero);

    IProGpuGeometry CombineGeometry(
        IProGpuGeometry a,
        IProGpuGeometry b,
        ProGpuGeometryCombineMode mode);

    ProGpuTextMetrics MeasureText(
        ReadOnlySpan<char> text,
        float fontSize,
        ReadOnlySpan<char> family = default,
        uint weight = 400u,
        uint slant = 0u,
        float maxWidth = 0f);

    IProGpuGlyphRun CreateGlyphRun(
        ReadOnlySpan<char> text,
        float fontSize,
        ReadOnlySpan<char> family = default,
        uint weight = 400u,
        uint slant = 0u);

    IProGpuFont LoadFontBytes(ReadOnlySpan<byte> fontBytes, uint faceIndex = 0u)
        => throw new NotSupportedException($"LoadFontBytes is not supported by {GetType().Name}.");

    IProGpuGlyphRun CreatePositionedGlyphRun(
        IProGpuFont font,
        float fontSize,
        ReadOnlySpan<ushort> glyphIds,
        ReadOnlySpan<float> advances = default,
        ReadOnlySpan<float> offsetsXy = default,
        float originX = 0f,
        float originY = 0f)
        => throw new NotSupportedException($"CreatePositionedGlyphRun is not supported by {GetType().Name}.");
}

/// <summary>
/// Pluggable rendering backend provider registered with <see cref="ProGpuRenderingRegistry"/>.
/// </summary>
public interface IProGpuRenderBackend
{
    string Name { get; }
    ProGpuRenderBackendKind BackendKind { get; }
    int Priority { get; }
    bool IsAvailable { get; }

    bool SupportsBackend(ProGpuRenderBackendKind backend);
    bool IsBackendAvailable(ProGpuRenderBackendKind backend) => SupportsBackend(backend) && IsAvailable;

    IProGpuCompositorBackend CreateCompositor(
        ProGpuRenderBackendKind backend = ProGpuRenderBackendKind.Auto,
        ProGpuRendererOptions? rendererOptions = null,
        ProGpuCompositorOptions? compositorOptions = null);
}
