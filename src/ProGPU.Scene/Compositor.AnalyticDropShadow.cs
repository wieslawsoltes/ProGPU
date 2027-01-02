using System;
using System.Numerics;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Vector;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    private const float AnalyticDropShadowShapeType = 28f;
    private const float AnalyticDropShadowMaxPhysicalSigma = 21f;

    private readonly SolidColorBrush _analyticShadowUnitBrush = new(Vector4.One);
    private int _analyticDropShadowHits;

    internal int LastFrameAnalyticDropShadowHits => _analyticDropShadowHits;

    private void BeginAnalyticDropShadowFrame()
    {
        _analyticDropShadowHits = 0;
    }

    private bool TryHandleAnalyticDropShadowEffect(
        Visual fe,
        DropShadowEffect shadowEffect,
        Matrix4x4 parentTransform,
        bool drawOnMain)
    {
        if (!Options.EnableAnalyticDropShadowFastPath ||
            ActiveCompilationContext != null ||
            _useGpuTransformsActive ||
            _activeBlendMode != GpuBlendMode.SrcOver)
        {
            return false;
        }

        if (shadowEffect.OpacityMaskVisual != null ||
            fe.EffectRasterPadding.HasValue ||
            fe.HasTemplate)
        {
            return false;
        }

        float blurX = shadowEffect.BlurRadiusX;
        float blurY = shadowEffect.BlurRadiusY;
        if (!float.IsFinite(blurX) || !float.IsFinite(blurY) ||
            blurX <= 0.01f || blurY <= 0.01f ||
            MathF.Abs(blurX - blurY) > 0.001f)
        {
            return false;
        }

        float dpiScale = _currentDpiScale > 0f ? _currentDpiScale : 1f;
        float snappedPhysicalBlur = MathF.Round(blurX * dpiScale * 2f) / 2f;
        if (!float.IsFinite(snappedPhysicalBlur) ||
            snappedPhysicalBlur <= 0.01f ||
            snappedPhysicalBlur > AnalyticDropShadowMaxPhysicalSigma)
        {
            return false;
        }

        if (!TryExtractAnalyticDropShadowSource(
                fe,
                out Visual sourceVisual,
                out DrawingContext sourceContext,
                out RenderCommand sourceCommand,
                out Rect shadowBox,
                out float cornerRadius,
                out float sourceAlpha,
                out Matrix4x4 localToFeTransform))
        {
            return false;
        }

        if (!drawOnMain)
        {
            // Analytic drop shadow needs no offscreen texture preparation.
            fe.IsDirty = false;
            return true;
        }

        // Release any stale offscreen effect texture set if this visual just
        // became eligible for the analytic rounded-box path.
        if (_effectTextures.Remove(fe, out var staleTextures))
        {
            staleTextures.Dispose();
            _effectCacheKeys.Remove(fe);
        }

        float sigmaPhysical = MathF.Max(snappedPhysicalBlur, 0.5f);
        float sigmaLogical = sigmaPhysical / dpiScale;
        float padding = 1f + sigmaLogical * 3f;

        Matrix4x4 compositeTransform = fe.GetLocalTransform() * parentTransform;
        Matrix4x4 boxTransform = localToFeTransform * compositeTransform;

        var compositeScope = PushVisualCompositeScope(
            fe,
            compositeTransform,
            parentTransform,
            includeOpacity: true);
        try
        {
            if (_activeClipRect is not { } activeClip ||
                (activeClip.Width > 0f && activeClip.Height > 0f))
            {
                EmitAnalyticDropShadowQuad(
                    shadowBox,
                    cornerRadius,
                    sigmaLogical,
                    padding,
                    shadowEffect.Offset,
                    shadowEffect.Color,
                    sourceAlpha,
                    boxTransform);

                if (shadowEffect.DrawSource)
                {
                    _elementsRenderingEffects.Add(fe);
                    try
                    {
                        CompileVisualCommand(
                            sourceVisual,
                            sourceContext,
                            sourceCommand,
                            ReferenceEquals(sourceVisual, fe)
                                ? compositeTransform
                                : sourceVisual.GetLocalTransform() * compositeTransform);
                    }
                    finally
                    {
                        _elementsRenderingEffects.Remove(fe);
                    }
                }

                AddVisualHitTestBounds(fe, compositeTransform);
                AddDescendantVisualHitTestBounds(fe, compositeTransform);
            }
        }
        finally
        {
            PopVisualCompositeScope(fe, compositeScope);
        }

        _analyticDropShadowHits++;
        fe.IsDirty = false;
        return true;
    }

    private bool TryExtractAnalyticDropShadowSource(
        Visual fe,
        out Visual sourceVisual,
        out DrawingContext sourceContext,
        out RenderCommand sourceCommand,
        out Rect shadowBox,
        out float cornerRadius,
        out float sourceAlpha,
        out Matrix4x4 localToFeTransform)
    {
        sourceVisual = fe;
        sourceContext = null!;
        sourceCommand = default;
        shadowBox = default;
        cornerRadius = 0f;
        sourceAlpha = 0f;
        localToFeTransform = Matrix4x4.Identity;

        Visual candidate = fe;
        Matrix4x4 relativeTransform = Matrix4x4.Identity;

        // Support both a direct leaf visual with an Effect and a ContainerVisual
        // wrapping a single child leaf visual with no intermediate clips/effects.
        if (fe is ContainerVisual container)
        {
            var children = container.Children;
            int childCount = children.Count;
            if (childCount > 0)
            {
                // If fe itself has commands AND children, fall back to compute.
                if (HasDirectCommands(fe))
                {
                    return false;
                }

                Visual? singleVisible = null;
                for (int i = 0; i < childCount; i++)
                {
                    Visual child = children[i];
                    if (!child.IsVisible || child.Opacity <= 0.0001f)
                    {
                        continue;
                    }
                    if (singleVisible != null)
                    {
                        return false;
                    }
                    singleVisible = child;
                }

                if (singleVisible == null ||
                    singleVisible.Effect != null ||
                    singleVisible.ClipBounds.HasValue ||
                    singleVisible.OuterClipBounds.HasValue ||
                    singleVisible.GeometryClip != null ||
                    singleVisible.LocalCompositeClip.HasValue ||
                    singleVisible.OuterCompositeClips.Length != 0 ||
                    singleVisible.OpacityMask != null ||
                    singleVisible.OpacityMaskPicture != null ||
                    singleVisible.Opacity < 0.9999f ||
                    singleVisible.HasTemplate ||
                    (singleVisible is ContainerVisual childContainer && childContainer.Children.Count != 0))
                {
                    return false;
                }

                candidate = singleVisible;
                relativeTransform = candidate.GetLocalTransform();
                if (!IsPureTranslation2D(relativeTransform))
                {
                    return false;
                }
            }
        }

        // Read single immutable command without triggering arbitrary OnRender side effects.
        DrawingContext? ctx = null;
        int cmdCount = 0;
        RenderCommand cmd = default;
        if (candidate is IOwnedRenderCommandCache owned)
        {
            if (!owned.HasRenderCommands)
            {
                return false;
            }
            ctx = owned.GetOrUpdateRenderCommandCache();
            cmdCount = owned.RenderCommandCount;
            if (cmdCount != 1)
            {
                return false;
            }
            cmd = owned.GetRenderCommand(0);
        }
        else if (candidate.GetType() == typeof(DrawingVisual) && candidate is DrawingVisual dv)
        {
            ctx = dv.Context;
            cmdCount = ctx.Commands.Count;
            if (cmdCount != 1)
            {
                return false;
            }
            cmd = ctx.Commands[0];
        }
        else
        {
            return false;
        }

        if (cmd.Pen != null ||
            cmd.Brush is not SolidColorBrush solidBrush ||
            cmd.UseGpuTransforms ||
            cmd.UseVectorGlyphRendering ||
            cmd.RasterOperation.IsEnabled ||
            cmd.IsEdgeAliased)
        {
            return false;
        }

        float alpha = Math.Clamp(solidBrush.Color.W * solidBrush.Opacity, 0f, 1f);
        if (!float.IsFinite(alpha) || alpha <= 0f)
        {
            return false;
        }

        Matrix4x4 cmdTransform = cmd.Transform == default
            ? Matrix4x4.Identity
            : cmd.Transform;
        if (!IsPureTranslation2D(cmdTransform))
        {
            return false;
        }

        Rect box;
        float radius;
        if (cmd.Type == RenderCommandType.DrawRect)
        {
            box = cmd.Rect;
            radius = 0f;
        }
        else if (cmd.Type == RenderCommandType.DrawRoundedRect)
        {
            if (MathF.Abs(cmd.RadiusX - cmd.RadiusY) > 0.0001f)
            {
                return false;
            }
            box = cmd.Rect;
            radius = MathF.Min(MathF.Abs(cmd.RadiusX), MathF.Min(box.Width, box.Height) * 0.5f);
        }
        else if (cmd.Type == RenderCommandType.DrawPath &&
                 cmd.Path != null &&
                 TryReadDirectRoundedRectanglePath(
                     cmd.Path,
                     out DirectRoundedRectangleContour outer,
                     out _,
                     out bool hasInner) &&
                 !hasInner &&
                 HasUniformCorners(outer))
        {
            box = new Rect(outer.Left, outer.Top, outer.Width, outer.Height);
            radius = MathF.Min(MathF.Abs(outer.CornerRadii.X), MathF.Min(box.Width, box.Height) * 0.5f);
        }
        else
        {
            return false;
        }

        if (!IsFiniteRect(box) || box.Width <= 0f || box.Height <= 0f || !float.IsFinite(radius))
        {
            return false;
        }

        Matrix4x4 totalLocal = cmdTransform * relativeTransform;
        Rect feLocalBox = new(
            box.X + totalLocal.M41,
            box.Y + totalLocal.M42,
            box.Width,
            box.Height);

        // If EffectContentBounds is explicitly specified and strictly clips the
        // shadow box, fall back to the offscreen compute path so clipping matches.
        if (fe.EffectContentBounds is { } effectBounds)
        {
            if (!IsFiniteRect(effectBounds) ||
                effectBounds.IsEmpty ||
                feLocalBox.X < effectBounds.X - 0.5f ||
                feLocalBox.Y < effectBounds.Y - 0.5f ||
                feLocalBox.X + feLocalBox.Width > effectBounds.X + effectBounds.Width + 0.5f ||
                feLocalBox.Y + feLocalBox.Height > effectBounds.Y + effectBounds.Height + 0.5f)
            {
                return false;
            }
        }
        else
        {
            Rect sizeBounds = new(Vector2.Zero, fe.Size);
            if (sizeBounds.IsEmpty ||
                feLocalBox.X < -0.5f ||
                feLocalBox.Y < -0.5f ||
                feLocalBox.X + feLocalBox.Width > sizeBounds.Width + 0.5f ||
                feLocalBox.Y + feLocalBox.Height > sizeBounds.Height + 0.5f)
            {
                return false;
            }
        }

        sourceVisual = candidate;
        sourceContext = ctx;
        sourceCommand = cmd;
        shadowBox = box;
        cornerRadius = radius;
        sourceAlpha = alpha;
        localToFeTransform = totalLocal;
        return true;
    }

    private static bool HasDirectCommands(Visual visual)
    {
        if (visual is IOwnedRenderCommandCache owned)
        {
            return owned.HasRenderCommands && owned.RenderCommandCount > 0;
        }
        if (visual is DrawingVisual dv)
        {
            return dv.Context.Commands.Count > 0;
        }
        return visual.GetType() != typeof(ContainerVisual);
    }

    private void EmitAnalyticDropShadowQuad(
        Rect box,
        float cornerRadius,
        float sigmaLogical,
        float padding,
        Vector2 shadowOffset,
        Vector4 shadowColor,
        float sourceAlpha,
        in Matrix4x4 transform)
    {
        float x = box.X + shadowOffset.X;
        float y = box.Y + shadowOffset.Y;
        float w = box.Width;
        float h = box.Height;
        float wHalf = w * 0.5f;
        float hHalf = h * 0.5f;

        Vector2 p0 = Vector2.Transform(new Vector2(x - padding, y - padding), transform);
        Vector2 p1 = Vector2.Transform(new Vector2(x + w + padding, y - padding), transform);
        Vector2 p2 = Vector2.Transform(new Vector2(x + w + padding, y + h + padding), transform);
        Vector2 p3 = Vector2.Transform(new Vector2(x - padding, y + h + padding), transform);

        // Cull off-screen shadow quads early.
        if (_hasRenderCullRect)
        {
            float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
            float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
            float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
            float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
            Rect cull = _renderCullRect;
            if (maxX <= cull.X || minX >= cull.X + cull.Width ||
                maxY <= cull.Y || minY >= cull.Y + cull.Height)
            {
                return;
            }
        }

        // Vector.wgsl sType == 28u evaluates blurred_rounded_box_coverage in the
        // general vector pipeline (not the SolidRounded specialization).
        SwitchBatch(BatchType.Vector);
        float brushIndex = RegisterBrush(_analyticShadowUnitBrush);
        Vector4 workingShadowColor = ConvertColorToWorkingSpace(shadowColor);
        Vector4 vertexColor = new(
            workingShadowColor.X,
            workingShadowColor.Y,
            workingShadowColor.Z,
            Math.Clamp(workingShadowColor.W * sourceAlpha, 0f, 1f));
        Vector2 shapeSize = new(w, h);

        uint idxStart = (uint)_vectorVerticesList.Count;
        int originalVertexCount = _vectorVerticesList.Count;
        CollectionsMarshal.SetCount(_vectorVerticesList, originalVertexCount + 4);
        Span<VectorVertex> vertices = CollectionsMarshal.AsSpan(_vectorVerticesList)
            .Slice(originalVertexCount, 4);

        vertices[0] = new VectorVertex(
            p0, vertexColor, new Vector2(-wHalf - padding, -hHalf - padding),
            brushIndex, shapeSize, cornerRadius, sigmaLogical, AnalyticDropShadowShapeType);
        vertices[1] = new VectorVertex(
            p1, vertexColor, new Vector2(wHalf + padding, -hHalf - padding),
            brushIndex, shapeSize, cornerRadius, sigmaLogical, AnalyticDropShadowShapeType);
        vertices[2] = new VectorVertex(
            p2, vertexColor, new Vector2(wHalf + padding, hHalf + padding),
            brushIndex, shapeSize, cornerRadius, sigmaLogical, AnalyticDropShadowShapeType);
        vertices[3] = new VectorVertex(
            p3, vertexColor, new Vector2(-wHalf - padding, hHalf + padding),
            brushIndex, shapeSize, cornerRadius, sigmaLogical, AnalyticDropShadowShapeType);

        int originalIndexCount = _vectorIndicesList.Count;
        CollectionsMarshal.SetCount(_vectorIndicesList, originalIndexCount + 6);
        Span<uint> indices = CollectionsMarshal.AsSpan(_vectorIndicesList)
            .Slice(originalIndexCount, 6);
        indices[0] = idxStart;
        indices[1] = idxStart + 1;
        indices[2] = idxStart + 2;
        indices[3] = idxStart;
        indices[4] = idxStart + 2;
        indices[5] = idxStart + 3;
    }
}
