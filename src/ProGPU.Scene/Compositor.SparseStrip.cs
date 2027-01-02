using System;
using System.Collections.Generic;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Compute;
using ProGPU.Text;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    private readonly List<SparseStripVectorEngine> _sparseStripBatches = new();
    private SlugGlyphEngine? _slugGlyphEngine;

    private bool _useSlugCurveGlyphs;
    private bool _sparseStripFrameEnabled;
    private bool _slugGlyphFrameEnabled;
    private int _sparseStripActiveBatchCount;
    private int _pendingSparseStripBatchIndex = -1;
    private int _sparseStripFramePathCount;
    private uint _pendingSlugInstanceStart;
    private bool _slugGlyphFrameUsed;

    /// <summary>
    /// Enables GPU-evaluated Slug quadratic/cubic curve glyph rendering independently of
    /// <see cref="VectorEngine"/>. Automatically active when <see cref="VectorEngine"/> is
    /// <see cref="VectorRenderingEngine.SparseStrip"/>.
    /// </summary>
    public bool UseSlugCurveGlyphs
    {
        get => _useSlugCurveGlyphs;
        set
        {
            if (_useSlugCurveGlyphs == value)
            {
                return;
            }

            _useSlugCurveGlyphs = value;
            _compiledSceneReusable = false;
        }
    }

    public int LastFrameSparseStripBatchCount => _sparseStripActiveBatchCount;
    public int LastFrameSparseStripPathCount => _sparseStripFramePathCount;
    public int LastFrameSlugGlyphInstanceCount => _slugGlyphEngine?.FrameInstanceCount ?? 0;
    public int SlugGlyphCachedCount => _slugGlyphEngine?.CachedGlyphCount ?? 0;
    public ulong SlugGlyphLastFrameUploadedBytes => _slugGlyphEngine?.LastFrameUploadedCacheBytes ?? 0ul;
    public GpuComputeExecutionPath? SparseStripResolvedExecutionPath =>
        _sparseStripBatches.Count > 0 ? _sparseStripBatches[0].ResolvedExecutionPath : null;
    public GpuComputeExecutionPath? SlugGlyphResolvedExecutionPath =>
        _slugGlyphEngine?.ResolvedExecutionPath;

    private bool HasExplicitOffsetViewport =>
        _explicitRenderTargetViewport.HasValue &&
        (MathF.Abs(_explicitRenderTargetViewport.Value.X) > 0.001f ||
         MathF.Abs(_explicitRenderTargetViewport.Value.Y) > 0.001f);

    private bool HasSparseStripOrSlugFrameWork() =>
        _sparseStripActiveBatchCount > 0 || _slugGlyphFrameUsed;

    private void BeginSparseStripAndSlugFrame()
    {
        bool eligibleScope =
            _offscreenRenderDepth == 0 &&
            ActiveCompilationContext == null &&
            !HasExplicitOffsetViewport;

        _sparseStripFrameEnabled =
            eligibleScope &&
            VectorEngine == VectorRenderingEngine.SparseStrip;
        _slugGlyphFrameEnabled =
            eligibleScope &&
            (VectorEngine == VectorRenderingEngine.SparseStrip || _useSlugCurveGlyphs);

        _sparseStripActiveBatchCount = 0;
        _pendingSparseStripBatchIndex = -1;
        _sparseStripFramePathCount = 0;
        _pendingSlugInstanceStart = 0u;
        _slugGlyphFrameUsed = false;

        if (_slugGlyphEngine != null && _slugGlyphFrameEnabled)
        {
            _slugGlyphEngine.BeginFrame();
        }
    }

    private SparseStripVectorEngine AcquireSparseStripBatchEngine(int batchIndex)
    {
        while (_sparseStripBatches.Count <= batchIndex)
        {
            GpuComputeExecutionPreference pref = ResolveCompositorGpuPreference(
                Options.SparseStripExecutionPreference,
                allowNativeCompute: _context.Api is IWebGpuRenderPassExtendedApi);
            _sparseStripBatches.Add(new SparseStripVectorEngine(_context, pref));
        }

        SparseStripVectorEngine engine = _sparseStripBatches[batchIndex];
        engine.BeginFrame();
        return engine;
    }

    private SlugGlyphEngine EnsureSlugGlyphEngine()
    {
        if (_slugGlyphEngine == null)
        {
            // Direct hardware fragment evaluation (RasterShader) executes inside the main
            // compositor render pass with full 3D perspective interpolation and MSAA.
            GpuComputeExecutionPreference pref =
                Options.SparseStripExecutionPreference == GpuComputeExecutionPreference.Fastest
                    ? GpuComputeExecutionPreference.Fastest
                    : GpuComputeExecutionPreference.RasterShader;
            _slugGlyphEngine = new SlugGlyphEngine(_context, pref);
            _slugGlyphEngine.BeginFrame();
        }

        return _slugGlyphEngine;
    }

    private static GpuComputeExecutionPreference ResolveCompositorGpuPreference(
        GpuComputeExecutionPreference requested,
        bool allowNativeCompute)
    {
        return requested switch
        {
            GpuComputeExecutionPreference.NativeCompute =>
                allowNativeCompute
                    ? GpuComputeExecutionPreference.NativeCompute
                    : GpuComputeExecutionPreference.RasterShader,
            GpuComputeExecutionPreference.RasterShader =>
                GpuComputeExecutionPreference.RasterShader,
            _ => allowNativeCompute
                ? GpuComputeExecutionPreference.Fastest
                : GpuComputeExecutionPreference.RasterShader
        };
    }

    private static bool IsUniformSimilarity2D(in Matrix4x4 m)
    {
        if (MathF.Abs(m.M14) > 1e-6f || MathF.Abs(m.M24) > 1e-6f ||
            MathF.Abs(m.M34) > 1e-6f || MathF.Abs(m.M44 - 1f) > 1e-5f)
        {
            return false;
        }

        float len0Sq = m.M11 * m.M11 + m.M12 * m.M12;
        float len1Sq = m.M21 * m.M21 + m.M22 * m.M22;
        float dot01 = m.M11 * m.M21 + m.M12 * m.M22;
        float maxLenSq = MathF.Max(len0Sq, MathF.Max(len1Sq, 1e-6f));
        return MathF.Abs(len0Sq - len1Sq) <= maxLenSq * 1e-3f &&
               MathF.Abs(dot01) <= maxLenSq * 1e-3f;
    }

    private static bool HasProjectivePerspective(in Matrix4x4 m) =>
        MathF.Abs(m.M14) > 1e-6f ||
        MathF.Abs(m.M24) > 1e-6f ||
        MathF.Abs(m.M34) > 1e-6f ||
        MathF.Abs(m.M44 - 1f) > 1e-5f;

    private bool CanCompileSparseStripBrush(Brush brush, in Matrix4x4 effectiveTransform)
    {
        if (brush is SolidColorBrush solid)
        {
            return float.IsFinite(solid.Opacity) && IsFiniteVector4(solid.Color);
        }

        if (brush is LinearGradientBrush linear)
        {
            return float.IsFinite(linear.Opacity) &&
                   linear.CoordinateTransform == Matrix4x4.Identity &&
                   linear.SpreadMethod != GradientSpreadMethod.Decal &&
                   linear.ColorInterpolationMode == GradientColorInterpolationMode.SRgbLinearInterpolation &&
                   linear.Stops is { Length: > 0 } &&
                   IsUniformSimilarity2D(in effectiveTransform);
        }

        if (brush is RadialGradientBrush radial)
        {
            return float.IsFinite(radial.Opacity) &&
                   radial.CoordinateTransform == Matrix4x4.Identity &&
                   radial.SpreadMethod != GradientSpreadMethod.Decal &&
                   radial.ColorInterpolationMode == GradientColorInterpolationMode.SRgbLinearInterpolation &&
                   radial.Stops is { Length: > 0 } &&
                   MathF.Abs(radial.RadiusX - radial.RadiusY) <= 1e-4f &&
                   Vector2.DistanceSquared(radial.Center, radial.GradientOrigin) <= 1e-6f &&
                   IsUniformSimilarity2D(in effectiveTransform);
        }

        return false;
    }

    private bool TryCompileSparseStripPathFill(
        in RenderCommand cmd,
        in Matrix4x4 activeTransform,
        GlyphCoverageTransfer glyphCoverageTransfer)
    {
        if (!_sparseStripFrameEnabled ||
            cmd.Path == null ||
            cmd.Brush == null ||
            cmd.Path.IsCombined ||
            cmd.IsEdgeAliased ||
            glyphCoverageTransfer != default ||
            _maskStack.Count != 0 ||
            cmd.RasterOperation.IsEnabled)
        {
            return false;
        }

        Matrix4x4 effectiveTransform = _useGpuTransformsActive
            ? activeTransform * _cameraViewMatrix
            : activeTransform;

        if (!CanCompileSparseStripBrush(cmd.Brush, in effectiveTransform))
        {
            return false;
        }

        Vector4? physicalClip = null;
        if (_activeClipRect.HasValue)
        {
            Rect r = _activeClipRect.Value;
            float dpi = _currentDpiScale;
            physicalClip = new Vector4(
                r.X * dpi,
                r.Y * dpi,
                (r.X + r.Width) * dpi,
                (r.Y + r.Height) * dpi);
        }

        if (_currentBatchType != BatchType.SparseStrip)
        {
            SwitchBatch(BatchType.SparseStrip);
        }

        if (_pendingSparseStripBatchIndex < 0)
        {
            _pendingSparseStripBatchIndex = _sparseStripActiveBatchCount++;
            AcquireSparseStripBatchEngine(_pendingSparseStripBatchIndex);
        }

        SparseStripVectorEngine engine = _sparseStripBatches[_pendingSparseStripBatchIndex];
        bool added = engine.AddPath(
            cmd.Path,
            in effectiveTransform,
            cmd.Brush,
            _activeOpacity,
            physicalClip);

        if (added)
        {
            _sparseStripFramePathCount++;
        }

        return true;
    }

    private void CommitPendingSparseStripDrawCall()
    {
        if (_pendingSparseStripBatchIndex < 0)
        {
            return;
        }

        int batchIndex = _pendingSparseStripBatchIndex;
        _pendingSparseStripBatchIndex = -1;

        if (batchIndex < _sparseStripBatches.Count && _sparseStripBatches[batchIndex].HasQueuedPaths)
        {
            _drawCalls.Add(new CompositorDrawCall
            {
                Type = DrawCallType.SparseStripBatch,
                IntParam = batchIndex,
                ClipRect = _activeClipRect,
                BlendMode = _activeBlendMode
            });
        }
        else if (batchIndex == _sparseStripActiveBatchCount - 1)
        {
            // Reclaim empty batch slot (e.g., all figures had zero area/curves).
            _sparseStripActiveBatchCount--;
        }
    }

    private bool TryCompileSlugGlyph(
        TtfFont font,
        ushort glyphIndex,
        in RenderCommand cmd,
        Vector2 position,
        float italicSkew,
        float scaleX,
        float pathCoverageGamma,
        Vector4 effectiveColor,
        in Matrix4x4 activeTransform,
        int passCount,
        float boldOffset)
    {
        if (!_slugGlyphFrameEnabled ||
            _maskStack.Count != 0 ||
            cmd.RasterOperation.IsEnabled ||
            cmd.TextHintingMode == TextHintingMode.IntegerPixel ||
            (cmd.Brush != null && cmd.Brush is not SolidColorBrush) ||
            font.UnitsPerEm <= 0 ||
            !float.IsFinite(cmd.FontSize) ||
            cmd.FontSize <= 0f)
        {
            return false;
        }

        if (IsVectorGlyphOutsideActiveClip(position, cmd.FontSize, activeTransform, scaleX))
        {
            return true;
        }

        SlugGlyphEngine engine = EnsureSlugGlyphEngine();
        if (_currentBatchType != BatchType.SlugGlyph)
        {
            SwitchBatch(BatchType.SlugGlyph);
            _pendingSlugInstanceStart = (uint)engine.FrameInstanceCount;
        }

        Matrix4x4 baseTransform = _useGpuTransformsActive
            ? activeTransform * _cameraViewMatrix
            : activeTransform;
        float physicalFontPx = cmd.FontSize * TransformMetrics.GetStrokeScale(baseTransform) * _currentDpiScale;
        SlugGlyphSampleMode sampleMode = cmd.TextRenderingMode == TextRenderingMode.Aliased
            ? SlugGlyphSampleMode.Aliased
            : (HasProjectivePerspective(in baseTransform) || physicalFontPx < 12f)
                ? SlugGlyphSampleMode.Supersampled2x2
                : SlugGlyphSampleMode.Analytic;
        float stemBoost = Options.SlugOpticalStemBoost;
        bool useStemBoost = stemBoost > 0f && sampleMode != SlugGlyphSampleMode.Aliased;

        Vector4? physicalClip = null;
        if (_activeClipRect.HasValue)
        {
            Rect r = _activeClipRect.Value;
            float dpi = _currentDpiScale;
            physicalClip = new Vector4(
                r.X * dpi,
                r.Y * dpi,
                (r.X + r.Width) * dpi,
                (r.Y + r.Height) * dpi);
        }

        for (int pass = 0; pass < passCount; pass++)
        {
            float xOffset = pass * boldOffset;
            Matrix4x4 worldTransform =
                Matrix4x4.CreateTranslation(position.X + xOffset, position.Y, 0f) *
                baseTransform;

            // AddGlyph returns -1 for whitespace / empty outlines; that is valid and handled
            // without falling back to GlyphAtlas.
            int addedIndex = engine.AddGlyph(
                font,
                glyphIndex,
                cmd.FontSize,
                in worldTransform,
                effectiveColor,
                italicSkew: italicSkew,
                scaleX: scaleX,
                coverageGamma: pathCoverageGamma,
                sampleMode: sampleMode,
                opticalStemBoost: useStemBoost,
                stemBoost: stemBoost,
                clipRect: physicalClip);
            if (addedIndex >= 0)
            {
                _slugGlyphFrameUsed = true;
            }
        }

        return true;
    }

    private void CommitPendingSlugGlyphDrawCall()
    {
        if (_slugGlyphEngine == null)
        {
            return;
        }

        uint currentCount = (uint)_slugGlyphEngine.FrameInstanceCount;
        if (currentCount > _pendingSlugInstanceStart)
        {
            _drawCalls.Add(new CompositorDrawCall
            {
                Type = DrawCallType.SlugGlyph,
                IndexStart = _pendingSlugInstanceStart,
                IndexCount = currentCount - _pendingSlugInstanceStart,
                ClipRect = _activeClipRect,
                BlendMode = _activeBlendMode
            });
            _pendingSlugInstanceStart = currentCount;
        }
    }

    private void EncodeSparseStripAndSlugPrePass(
        CommandEncoder* encoder,
        uint renderWidth,
        uint renderHeight,
        in Matrix4x4 projection)
    {
        if (_sparseStripActiveBatchCount > 0)
        {
            for (int i = 0; i < _sparseStripActiveBatchCount; i++)
            {
                SparseStripVectorEngine batch = _sparseStripBatches[i];
                if (batch.HasQueuedPaths)
                {
                    batch.EncodeComputePasses(
                        encoder,
                        renderWidth,
                        renderHeight,
                        _currentDpiScale,
                        Vector4.Zero);
                }
            }
        }

        if (_slugGlyphFrameUsed && _slugGlyphEngine != null && _slugGlyphEngine.FrameInstanceCount > 0)
        {
            _slugGlyphEngine.PrepareFrame(
                in projection,
                renderWidth,
                renderHeight,
                _currentDpiScale);
        }
    }

    private void ExecuteSparseStripDrawCall(RenderPassEncoder* pass, in CompositorDrawCall dc)
    {
        int batchIndex = dc.IntParam;
        if (batchIndex >= 0 &&
            batchIndex < _sparseStripActiveBatchCount &&
            batchIndex < _sparseStripBatches.Count)
        {
            _sparseStripBatches[batchIndex].DrawStrips(
                pass,
                RenderFormat,
                Options.PrimarySampleCount,
                dc.BlendMode);
        }
    }

    private void ExecuteSlugGlyphDrawCall(RenderPassEncoder* pass, in CompositorDrawCall dc)
    {
        if (_slugGlyphEngine != null && dc.IndexCount > 0u)
        {
            _slugGlyphEngine.DrawGlyphRange(
                pass,
                RenderFormat,
                Options.PrimarySampleCount,
                dc.BlendMode,
                dc.IndexStart,
                dc.IndexCount);
        }
    }

    private void DisposeSparseStripAndSlugResources()
    {
        for (int i = 0; i < _sparseStripBatches.Count; i++)
        {
            _sparseStripBatches[i].Dispose();
        }
        _sparseStripBatches.Clear();
        _sparseStripActiveBatchCount = 0;
        _pendingSparseStripBatchIndex = -1;

        _slugGlyphEngine?.Dispose();
        _slugGlyphEngine = null;
        _slugGlyphFrameUsed = false;
    }
}
