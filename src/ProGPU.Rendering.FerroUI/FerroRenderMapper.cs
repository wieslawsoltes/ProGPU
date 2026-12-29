using System.Runtime.CompilerServices;
using FerroUI.Host.Interop;
using ProGPU.Rendering.Abstractions;

namespace ProGPU.Rendering.FerroUI;

/// <summary>
/// Pure, allocation-free bidirectional mappers between <see cref="ProGPU.Rendering.Abstractions"/>
/// and the FerroUI Host C ABI rendering/compositor types.
/// </summary>
public static class FerroRenderMapper
{
    public static bool TryToHostRenderBackend(ProGpuRenderBackendKind kind, out FerroHostRenderBackend hostBackend)
    {
        switch (kind)
        {
            case ProGpuRenderBackendKind.Auto:
                hostBackend = FerroHostRenderBackend.Auto;
                return true;
            case ProGpuRenderBackendKind.FerroUISkia:
                hostBackend = FerroHostRenderBackend.Skia;
                return true;
            case ProGpuRenderBackendKind.FerroUISkiaGraphite:
                hostBackend = FerroHostRenderBackend.SkiaGraphite;
                return true;
            case ProGpuRenderBackendKind.FerroUIVelloCpu:
                hostBackend = FerroHostRenderBackend.VelloCpu;
                return true;
            case ProGpuRenderBackendKind.FerroUIVelloHybrid:
                hostBackend = FerroHostRenderBackend.VelloHybrid;
                return true;
            case ProGpuRenderBackendKind.FerroUIVelloGpu:
                hostBackend = FerroHostRenderBackend.VelloGpu;
                return true;
            case ProGpuRenderBackendKind.FerroUIDirect2D:
                hostBackend = FerroHostRenderBackend.Direct2D;
                return true;
            case ProGpuRenderBackendKind.FerroUIQuartz:
                hostBackend = FerroHostRenderBackend.Quartz;
                return true;
            case ProGpuRenderBackendKind.FerroUIProGpu:
                hostBackend = FerroHostRenderBackend.ProGpu;
                return true;
            case ProGpuRenderBackendKind.FerroUIProGpuRust:
                hostBackend = FerroHostRenderBackend.ProGpuRust;
                return true;
            case ProGpuRenderBackendKind.Headless:
                hostBackend = FerroHostRenderBackend.SoftwareHeadless;
                return true;
            default:
                hostBackend = FerroHostRenderBackend.Auto;
                return false;
        }
    }

    public static ProGpuRenderBackendKind FromHostRenderBackend(FerroHostRenderBackend backend) => backend switch
    {
        FerroHostRenderBackend.Skia => ProGpuRenderBackendKind.FerroUISkia,
        FerroHostRenderBackend.SkiaGraphite => ProGpuRenderBackendKind.FerroUISkiaGraphite,
        FerroHostRenderBackend.VelloCpu => ProGpuRenderBackendKind.FerroUIVelloCpu,
        FerroHostRenderBackend.VelloHybrid => ProGpuRenderBackendKind.FerroUIVelloHybrid,
        FerroHostRenderBackend.VelloGpu => ProGpuRenderBackendKind.FerroUIVelloGpu,
        FerroHostRenderBackend.Direct2D => ProGpuRenderBackendKind.FerroUIDirect2D,
        FerroHostRenderBackend.Quartz => ProGpuRenderBackendKind.FerroUIQuartz,
        FerroHostRenderBackend.ProGpu => ProGpuRenderBackendKind.FerroUIProGpu,
        FerroHostRenderBackend.ProGpuRust => ProGpuRenderBackendKind.FerroUIProGpuRust,
        FerroHostRenderBackend.SoftwareHeadless => ProGpuRenderBackendKind.Headless,
        _ => ProGpuRenderBackendKind.Auto,
    };

    public static bool HasCapabilityForBackend(FerroHostCapabilities capabilities, ProGpuRenderBackendKind backend) => backend switch
    {
        ProGpuRenderBackendKind.Auto => capabilities != FerroHostCapabilities.None,
        ProGpuRenderBackendKind.FerroUISkia => (capabilities & FerroHostCapabilities.RenSkia) != 0,
        ProGpuRenderBackendKind.FerroUISkiaGraphite => (capabilities & FerroHostCapabilities.RenSkiaGraphite) != 0,
        ProGpuRenderBackendKind.FerroUIVelloCpu => (capabilities & FerroHostCapabilities.RenVelloCpu) != 0,
        ProGpuRenderBackendKind.FerroUIVelloHybrid => (capabilities & FerroHostCapabilities.RenVelloHybrid) != 0,
        ProGpuRenderBackendKind.FerroUIVelloGpu => (capabilities & FerroHostCapabilities.RenVelloGpu) != 0,
        ProGpuRenderBackendKind.FerroUIDirect2D => (capabilities & FerroHostCapabilities.RenDirect2D) != 0,
        ProGpuRenderBackendKind.FerroUIQuartz => (capabilities & FerroHostCapabilities.RenQuartz) != 0,
        ProGpuRenderBackendKind.FerroUIProGpu => (capabilities & FerroHostCapabilities.RenProGpu) != 0,
        ProGpuRenderBackendKind.FerroUIProGpuRust => (capabilities & FerroHostCapabilities.RenProGpuRust) != 0,
        ProGpuRenderBackendKind.Headless => capabilities != FerroHostCapabilities.None,
        _ => false,
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostVisualKind ToHostVisualKind(ProGpuVisualKind kind) => (FerroHostVisualKind)(uint)kind;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostLineCap ToHostLineCap(ProGpuLineCap cap) => (FerroHostLineCap)(uint)cap;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostLineJoin ToHostLineJoin(ProGpuLineJoin join) => (FerroHostLineJoin)(uint)join;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostGradientSpread ToHostGradientSpread(ProGpuGradientSpread spread) => (FerroHostGradientSpread)(uint)spread;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostBlendMode ToHostBlendMode(ProGpuBlendMode blendMode) => (FerroHostBlendMode)(uint)blendMode;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostFillRule ToHostFillRule(ProGpuFillRule fillRule) => (FerroHostFillRule)(uint)fillRule;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostGeometryCombineMode ToHostCombineMode(ProGpuGeometryCombineMode mode) => (FerroHostGeometryCombineMode)(uint)mode;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostCompositorFlags ToHostCompositorFlags(ProGpuCompositorFlags flags) => (FerroHostCompositorFlags)(uint)flags;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostAnimProperty ToHostAnimProperty(ProGpuAnimProperty prop) => (FerroHostAnimProperty)(uint)prop;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static FerroHostEasingKind ToHostEasingKind(ProGpuEasingKind easing) => (FerroHostEasingKind)(uint)easing;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ProGpuFrameStats ToFrameStats(in FerroHostFrameStats stats) => new(
        stats.DirtyRectCount,
        stats.VisualsRendered,
        stats.VisualsCulled,
        stats.DrawOpsExecuted,
        stats.FrameTimeUs,
        stats.ActiveAnimations,
        stats.FullRedraw != 0u);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ProGpuHitTestResult ToHitTestResult(in FerroHostHitResult hit) => new(
        hit.VisualId,
        hit.UserTag,
        hit.LocalX,
        hit.LocalY);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ProGpuRectF ToRectF(in FerroHostRectF rect) => new(
        rect.X,
        rect.Y,
        rect.Width,
        rect.Height);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ProGpuTextMetrics ToTextMetrics(in FerroHostTextMetrics metrics) => new(
        metrics.Width,
        metrics.Height,
        metrics.Ascent,
        metrics.Descent,
        metrics.LineHeight,
        metrics.LineCount);
}
