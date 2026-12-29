using System;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ProGPU.Backend;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace ProGPU.Scene;

public unsafe partial class Compositor
{
    /// <summary>
    /// Physical tile edge length (in pixels) used when hashing primitives for
    /// <see cref="DrawChangedAreaOnly"/>.
    /// </summary>
    public const int ChangedAreaTileSize = 32;

    private const ulong ChangedAreaFnvOffset = 14695981039346656037UL;
    private const ulong ChangedAreaFnvPrime = 1099511628211UL;

    private bool _drawChangedAreaOnly;
    private Rect _lastChangedArea;

    // Committed previous-frame state and reusable scratch buffers.
    private bool _changedAreaHasHistory;
    private nint _changedAreaLastTargetView;
    private uint _changedAreaLastLogicalWidth;
    private uint _changedAreaLastLogicalHeight;
    private uint _changedAreaLastRenderWidth;
    private uint _changedAreaLastRenderHeight;
    private uint _changedAreaLastViewportX;
    private uint _changedAreaLastViewportY;
    private uint _changedAreaLastViewportWidth;
    private uint _changedAreaLastViewportHeight;
    private float _changedAreaLastDpiScale;
    private Vector4 _changedAreaLastClearColor;
    private TextureFormat _changedAreaLastRenderFormat;
    private uint _changedAreaLastSampleCount;
    private ulong _changedAreaLastPathAtlasGeneration;
    private ulong _changedAreaLastGlyphAtlasRevision;
    private int _changedAreaTilesX;
    private int _changedAreaTilesY;
    private ulong[]? _changedAreaPrevTiles;
    private ulong[]? _changedAreaCurrTiles;
    private ulong[]? _changedAreaBrushHashes;
    private ulong[]? _changedAreaTextStyleHashes;
    private Rect[]? _changedAreaDrawCallBounds;
    private bool[]? _changedAreaDrawCallHasBounds;

    // Lazily allocated 4-vertex / 6-index solid quad used to clear only the
    // changed rectangle inside a LoadOp.Load primary render pass.
    private GpuBuffer? _changedAreaClearVertexBuffer;
    private GpuBuffer? _changedAreaClearIndexBuffer;
    private uint _changedAreaClearQuadWidth;
    private uint _changedAreaClearQuadHeight;
    private Vector4 _changedAreaClearQuadColor;
    private bool _changedAreaClearQuadUploaded;

    private enum ChangedAreaMode : byte
    {
        FullFrame = 0,
        Partial = 1,
        Unchanged = 2
    }

    private readonly struct ChangedAreaFramePlan
    {
        public readonly ChangedAreaMode Mode;
        public readonly bool TrackHistory;
        public readonly Rect LogicalRect;
        public readonly uint PixelX;
        public readonly uint PixelY;
        public readonly uint PixelW;
        public readonly uint PixelH;
        public readonly nint TargetView;
        public readonly uint LogicalWidth;
        public readonly uint LogicalHeight;
        public readonly uint RenderWidth;
        public readonly uint RenderHeight;
        public readonly uint ViewportX;
        public readonly uint ViewportY;
        public readonly uint ViewportWidth;
        public readonly uint ViewportHeight;
        public readonly float DpiScale;
        public readonly Vector4 ClearColor;
        public readonly TextureFormat RenderFormat;
        public readonly uint SampleCount;
        public readonly ulong PathAtlasGeneration;
        public readonly ulong GlyphAtlasRevision;
        public readonly int TilesX;
        public readonly int TilesY;
        public readonly bool HasValidCurrentTiles;

        public ChangedAreaFramePlan(
            ChangedAreaMode mode,
            bool trackHistory,
            Rect logicalRect,
            uint pixelX,
            uint pixelY,
            uint pixelW,
            uint pixelH,
            nint targetView,
            uint logicalWidth,
            uint logicalHeight,
            uint renderWidth,
            uint renderHeight,
            uint viewportX,
            uint viewportY,
            uint viewportWidth,
            uint viewportHeight,
            float dpiScale,
            Vector4 clearColor,
            TextureFormat renderFormat,
            uint sampleCount,
            ulong pathAtlasGeneration,
            ulong glyphAtlasRevision,
            int tilesX,
            int tilesY,
            bool hasValidCurrentTiles)
        {
            Mode = mode;
            TrackHistory = trackHistory;
            LogicalRect = logicalRect;
            PixelX = pixelX;
            PixelY = pixelY;
            PixelW = pixelW;
            PixelH = pixelH;
            TargetView = targetView;
            LogicalWidth = logicalWidth;
            LogicalHeight = logicalHeight;
            RenderWidth = renderWidth;
            RenderHeight = renderHeight;
            ViewportX = viewportX;
            ViewportY = viewportY;
            ViewportWidth = viewportWidth;
            ViewportHeight = viewportHeight;
            DpiScale = dpiScale;
            ClearColor = clearColor;
            RenderFormat = renderFormat;
            SampleCount = sampleCount;
            PathAtlasGeneration = pathAtlasGeneration;
            GlyphAtlasRevision = glyphAtlasRevision;
            TilesX = tilesX;
            TilesY = tilesY;
            HasValidCurrentTiles = hasValidCurrentTiles;
        }
    }

    /// <summary>
    /// When enabled by a host that retains the previous frame in the render
    /// target texture, hashes primitives per 32-pixel tile and limits the
    /// primary render pass to the rectangle enclosing tiles that changed since
    /// the last submitted frame. Defaults to <see langword="false"/> (zero
    /// per-frame hashing overhead).
    /// </summary>
    public bool DrawChangedAreaOnly
    {
        get => _drawChangedAreaOnly;
        set
        {
            if (_drawChangedAreaOnly == value)
            {
                return;
            }

            _drawChangedAreaOnly = value;
            if (!value)
            {
                InvalidateChangedArea();
            }
        }
    }

    /// <summary>
    /// Logical-coordinate rectangle redrawn by the most recent primary
    /// <see cref="RenderScene(Visual, uint, uint, TextureView*)"/> frame.
    /// Empty (<c>Width == 0 &amp;&amp; Height == 0</c>) when
    /// <see cref="DrawChangedAreaOnly"/> determined no tiles changed.
    /// </summary>
    public Rect LastChangedArea => _lastChangedArea;

    /// <summary>
    /// Clears retained changed-area tile history so the next frame drawn with
    /// <see cref="DrawChangedAreaOnly"/> performs a complete full-frame redraw.
    /// </summary>
    public void InvalidateChangedArea()
    {
        _changedAreaHasHistory = false;
        _changedAreaLastTargetView = 0;
    }

    internal static (int TilesX, int TilesY) ComputeChangedAreaTileGrid(
        uint pixelWidth,
        uint pixelHeight)
    {
        uint safeW = Math.Max(1u, pixelWidth);
        uint safeH = Math.Max(1u, pixelHeight);
        int tilesX = checked((int)((safeW + (ChangedAreaTileSize - 1u)) / ChangedAreaTileSize));
        int tilesY = checked((int)((safeH + (ChangedAreaTileSize - 1u)) / ChangedAreaTileSize));
        return (tilesX, tilesY);
    }

    internal static bool IsBlendModeChangedAreaCompatible(GpuBlendMode blendMode) =>
        !RequiresDestinationSampling(blendMode);

    internal static bool IsClearColorChangedAreaCompatible(Vector4 clearColor) =>
        clearColor.W <= 0f ||
        clearColor.W >= 1f ||
        (clearColor.X == 0f && clearColor.Y == 0f && clearColor.Z == 0f);

    internal static bool TryComputeTileRange(
        Rect logicalBounds,
        float dpiScale,
        uint viewportX,
        uint viewportY,
        uint viewportWidth,
        uint viewportHeight,
        int tilesX,
        int tilesY,
        out int minTx,
        out int minTy,
        out int maxTx,
        out int maxTy)
    {
        minTx = 0;
        minTy = 0;
        maxTx = -1;
        maxTy = -1;

        if (!IsFiniteRect(logicalBounds) ||
            dpiScale <= 0f ||
            !float.IsFinite(dpiScale) ||
            viewportWidth == 0u ||
            viewportHeight == 0u ||
            tilesX <= 0 ||
            tilesY <= 0)
        {
            return false;
        }

        // Expand by 2 physical pixels on every side to conservatively include
        // antialiased SDF/glyph filter footprints across tile boundaries.
        const float aaPaddingPixels = 2f;
        float px0 = MathF.Floor(logicalBounds.X * dpiScale - aaPaddingPixels);
        float py0 = MathF.Floor(logicalBounds.Y * dpiScale - aaPaddingPixels);
        float px1 = MathF.Ceiling((logicalBounds.X + logicalBounds.Width) * dpiScale + aaPaddingPixels);
        float py1 = MathF.Ceiling((logicalBounds.Y + logicalBounds.Height) * dpiScale + aaPaddingPixels);

        if (px1 <= 0f || py1 <= 0f || px0 >= viewportWidth || py0 >= viewportHeight)
        {
            return false;
        }

        int clampedX0 = Math.Clamp((int)px0, 0, (int)viewportWidth - 1);
        int clampedY0 = Math.Clamp((int)py0, 0, (int)viewportHeight - 1);
        int clampedX1 = Math.Clamp((int)px1 - 1, 0, (int)viewportWidth - 1);
        int clampedY1 = Math.Clamp((int)py1 - 1, 0, (int)viewportHeight - 1);

        if (clampedX1 < clampedX0 || clampedY1 < clampedY0)
        {
            return false;
        }

        _ = viewportX;
        _ = viewportY;
        minTx = Math.Clamp(clampedX0 / ChangedAreaTileSize, 0, tilesX - 1);
        minTy = Math.Clamp(clampedY0 / ChangedAreaTileSize, 0, tilesY - 1);
        maxTx = Math.Clamp(clampedX1 / ChangedAreaTileSize, 0, tilesX - 1);
        maxTy = Math.Clamp(clampedY1 / ChangedAreaTileSize, 0, tilesY - 1);
        return maxTx >= minTx && maxTy >= minTy;
    }

    internal static bool TryComputeChangedAreaUnion(
        ReadOnlySpan<ulong> previous,
        ReadOnlySpan<ulong> current,
        int tilesX,
        int tilesY,
        uint viewportX,
        uint viewportY,
        uint viewportWidth,
        uint viewportHeight,
        float dpiScale,
        out Rect logicalRect,
        out uint pixelX,
        out uint pixelY,
        out uint pixelW,
        out uint pixelH,
        out bool coversEntireViewport)
    {
        logicalRect = default;
        pixelX = 0u;
        pixelY = 0u;
        pixelW = 0u;
        pixelH = 0u;
        coversEntireViewport = false;

        int totalTiles = checked(tilesX * tilesY);
        if (tilesX <= 0 ||
            tilesY <= 0 ||
            previous.Length < totalTiles ||
            current.Length < totalTiles ||
            viewportWidth == 0u ||
            viewportHeight == 0u ||
            dpiScale <= 0f ||
            !float.IsFinite(dpiScale))
        {
            return false;
        }

        int minTx = tilesX;
        int minTy = tilesY;
        int maxTx = -1;
        int maxTy = -1;

        for (int ty = 0; ty < tilesY; ty++)
        {
            int rowOffset = ty * tilesX;
            for (int tx = 0; tx < tilesX; tx++)
            {
                int idx = rowOffset + tx;
                if (previous[idx] != current[idx])
                {
                    if (tx < minTx) minTx = tx;
                    if (ty < minTy) minTy = ty;
                    if (tx > maxTx) maxTx = tx;
                    if (ty > maxTy) maxTy = ty;
                }
            }
        }

        if (maxTx < minTx || maxTy < minTy)
        {
            return false;
        }

        uint localX0 = (uint)(minTx * ChangedAreaTileSize);
        uint localY0 = (uint)(minTy * ChangedAreaTileSize);
        uint localX1 = Math.Min(viewportWidth, (uint)((maxTx + 1) * ChangedAreaTileSize));
        uint localY1 = Math.Min(viewportHeight, (uint)((maxTy + 1) * ChangedAreaTileSize));
        if (localX1 <= localX0 || localY1 <= localY0)
        {
            return false;
        }

        pixelX = viewportX + localX0;
        pixelY = viewportY + localY0;
        pixelW = localX1 - localX0;
        pixelH = localY1 - localY0;
        coversEntireViewport = localX0 == 0u && localY0 == 0u &&
                               pixelW == viewportWidth && pixelH == viewportHeight;

        float invDpi = 1f / dpiScale;
        logicalRect = new Rect(
            localX0 * invDpi,
            localY0 * invDpi,
            pixelW * invDpi,
            pixelH * invDpi);
        return true;
    }

    private ChangedAreaFramePlan BeginChangedAreaFrame(
        uint logicalWidth,
        uint logicalHeight,
        uint renderWidth,
        uint renderHeight,
        TextureView* targetView,
        bool wavefrontEnabled)
    {
        uint vpX = CurrentCanvasPixelXUInt;
        uint vpY = CurrentCanvasPixelYUInt;
        uint vpW = CurrentCanvasPixelWidthUInt;
        uint vpH = CurrentCanvasPixelHeightUInt;
        Rect fullLogical = new(0f, 0f, logicalWidth, logicalHeight);

        if (!_drawChangedAreaOnly)
        {
            return new ChangedAreaFramePlan(
                ChangedAreaMode.FullFrame,
                trackHistory: false,
                fullLogical,
                vpX, vpY, vpW, vpH,
                (nint)targetView,
                logicalWidth, logicalHeight,
                renderWidth, renderHeight,
                vpX, vpY, vpW, vpH,
                _currentDpiScale,
                ClearColor,
                RenderFormat,
                Options.PrimarySampleCount,
                _pathAtlas.Generation,
                _atlas.TextureRevision,
                0, 0,
                hasValidCurrentTiles: false);
        }

        // Fail closed whenever the host or compositor uses features whose
        // pixel footprint cannot be conservatively bounded per 32px tile.
        bool msaaReady = Options.PrimarySampleCount <= 1 || (_retainedMsaaValid && _msaaTextureView != null);
        bool canTrack =
            !wavefrontEnabled &&
            !PreserveTarget &&
            !DamageRect.HasValue &&
            _activeMultiDamageRectCount <= 1 &&
            !_hasGpuTransformsInFrame &&
            _maskRenderPasses.Count == 0 &&
            vpW > 0u &&
            vpH > 0u &&
            _currentDpiScale > 0f &&
            float.IsFinite(_currentDpiScale) &&
            IsClearColorChangedAreaCompatible(ClearColor);

        if (!canTrack)
        {
            InvalidateChangedArea();
            return new ChangedAreaFramePlan(
                ChangedAreaMode.FullFrame,
                trackHistory: true,
                fullLogical,
                vpX, vpY, vpW, vpH,
                (nint)targetView,
                logicalWidth, logicalHeight,
                renderWidth, renderHeight,
                vpX, vpY, vpW, vpH,
                _currentDpiScale,
                ClearColor,
                RenderFormat,
                Options.PrimarySampleCount,
                _pathAtlas.Generation,
                _atlas.TextureRevision,
                0, 0,
                hasValidCurrentTiles: false);
        }

        (int tilesX, int tilesY) = ComputeChangedAreaTileGrid(vpW, vpH);
        int tileCount = checked(tilesX * tilesY);
        EnsureChangedAreaTileBuffers(tileCount, _drawCalls.Count);

        if (!TryHashFrameIntoTiles(
                logicalWidth,
                logicalHeight,
                vpX,
                vpY,
                vpW,
                vpH,
                tilesX,
                tilesY,
                _changedAreaCurrTiles!.AsSpan(0, tileCount)))
        {
            InvalidateChangedArea();
            return new ChangedAreaFramePlan(
                ChangedAreaMode.FullFrame,
                trackHistory: true,
                fullLogical,
                vpX, vpY, vpW, vpH,
                (nint)targetView,
                logicalWidth, logicalHeight,
                renderWidth, renderHeight,
                vpX, vpY, vpW, vpH,
                _currentDpiScale,
                ClearColor,
                RenderFormat,
                Options.PrimarySampleCount,
                _pathAtlas.Generation,
                _atlas.TextureRevision,
                tilesX, tilesY,
                hasValidCurrentTiles: false);
        }

        bool historyMatches =
            _changedAreaHasHistory &&
            msaaReady &&
            _changedAreaPrevTiles != null &&
            _changedAreaPrevTiles.Length >= tileCount &&
            _changedAreaLastTargetView == (nint)targetView &&
            _changedAreaLastLogicalWidth == logicalWidth &&
            _changedAreaLastLogicalHeight == logicalHeight &&
            _changedAreaLastRenderWidth == renderWidth &&
            _changedAreaLastRenderHeight == renderHeight &&
            _changedAreaLastViewportX == vpX &&
            _changedAreaLastViewportY == vpY &&
            _changedAreaLastViewportWidth == vpW &&
            _changedAreaLastViewportHeight == vpH &&
            _changedAreaLastDpiScale == _currentDpiScale &&
            _changedAreaLastClearColor == ClearColor &&
            _changedAreaLastRenderFormat == RenderFormat &&
            _changedAreaLastSampleCount == Options.PrimarySampleCount &&
            _changedAreaLastPathAtlasGeneration == _pathAtlas.Generation &&
            _changedAreaLastGlyphAtlasRevision == _atlas.TextureRevision &&
            _changedAreaTilesX == tilesX &&
            _changedAreaTilesY == tilesY;

        if (!historyMatches)
        {
            return new ChangedAreaFramePlan(
                ChangedAreaMode.FullFrame,
                trackHistory: true,
                fullLogical,
                vpX, vpY, vpW, vpH,
                (nint)targetView,
                logicalWidth, logicalHeight,
                renderWidth, renderHeight,
                vpX, vpY, vpW, vpH,
                _currentDpiScale,
                ClearColor,
                RenderFormat,
                Options.PrimarySampleCount,
                _pathAtlas.Generation,
                _atlas.TextureRevision,
                tilesX, tilesY,
                hasValidCurrentTiles: true);
        }

        if (!TryComputeChangedAreaUnion(
                _changedAreaPrevTiles!.AsSpan(0, tileCount),
                _changedAreaCurrTiles!.AsSpan(0, tileCount),
                tilesX,
                tilesY,
                vpX,
                vpY,
                vpW,
                vpH,
                _currentDpiScale,
                out Rect changedLogical,
                out uint px,
                out uint py,
                out uint pw,
                out uint ph,
                out bool coversEntireViewport))
        {
            return new ChangedAreaFramePlan(
                ChangedAreaMode.Unchanged,
                trackHistory: true,
                default,
                0u, 0u, 0u, 0u,
                (nint)targetView,
                logicalWidth, logicalHeight,
                renderWidth, renderHeight,
                vpX, vpY, vpW, vpH,
                _currentDpiScale,
                ClearColor,
                RenderFormat,
                Options.PrimarySampleCount,
                _pathAtlas.Generation,
                _atlas.TextureRevision,
                tilesX, tilesY,
                hasValidCurrentTiles: true);
        }

        if (coversEntireViewport)
        {
            return new ChangedAreaFramePlan(
                ChangedAreaMode.FullFrame,
                trackHistory: true,
                fullLogical,
                vpX, vpY, vpW, vpH,
                (nint)targetView,
                logicalWidth, logicalHeight,
                renderWidth, renderHeight,
                vpX, vpY, vpW, vpH,
                _currentDpiScale,
                ClearColor,
                RenderFormat,
                Options.PrimarySampleCount,
                _pathAtlas.Generation,
                _atlas.TextureRevision,
                tilesX, tilesY,
                hasValidCurrentTiles: true);
        }

        return new ChangedAreaFramePlan(
            ChangedAreaMode.Partial,
            trackHistory: true,
            changedLogical,
            px, py, pw, ph,
            (nint)targetView,
            logicalWidth, logicalHeight,
            renderWidth, renderHeight,
            vpX, vpY, vpW, vpH,
            _currentDpiScale,
            ClearColor,
            RenderFormat,
            Options.PrimarySampleCount,
            _pathAtlas.Generation,
            _atlas.TextureRevision,
            tilesX, tilesY,
            hasValidCurrentTiles: true);
    }

    private void CommitChangedAreaFrame(in ChangedAreaFramePlan plan)
    {
        if (!plan.TrackHistory)
        {
            _lastChangedArea = plan.LogicalRect;
            return;
        }

        if (_context.IsDeviceLost || !plan.HasValidCurrentTiles)
        {
            InvalidateChangedArea();
            _lastChangedArea = plan.LogicalRect;
            return;
        }

        (_changedAreaPrevTiles, _changedAreaCurrTiles) = (_changedAreaCurrTiles, _changedAreaPrevTiles);
        _changedAreaHasHistory = true;
        _changedAreaLastTargetView = plan.TargetView;
        _changedAreaLastLogicalWidth = plan.LogicalWidth;
        _changedAreaLastLogicalHeight = plan.LogicalHeight;
        _changedAreaLastRenderWidth = plan.RenderWidth;
        _changedAreaLastRenderHeight = plan.RenderHeight;
        _changedAreaLastViewportX = plan.ViewportX;
        _changedAreaLastViewportY = plan.ViewportY;
        _changedAreaLastViewportWidth = plan.ViewportWidth;
        _changedAreaLastViewportHeight = plan.ViewportHeight;
        _changedAreaLastDpiScale = plan.DpiScale;
        _changedAreaLastClearColor = plan.ClearColor;
        _changedAreaLastRenderFormat = plan.RenderFormat;
        _changedAreaLastSampleCount = plan.SampleCount;
        _changedAreaLastPathAtlasGeneration = plan.PathAtlasGeneration;
        _changedAreaLastGlyphAtlasRevision = plan.GlyphAtlasRevision;
        _changedAreaTilesX = plan.TilesX;
        _changedAreaTilesY = plan.TilesY;
        _lastChangedArea = plan.LogicalRect;
    }

    private bool ShouldDrawCallForChangedArea(int drawCallIndex, in ChangedAreaFramePlan plan)
    {
        if (plan.Mode != ChangedAreaMode.Partial)
        {
            return true;
        }

        if (_changedAreaDrawCallHasBounds == null ||
            _changedAreaDrawCallBounds == null ||
            (uint)drawCallIndex >= (uint)_changedAreaDrawCallHasBounds.Length ||
            !_changedAreaDrawCallHasBounds[drawCallIndex])
        {
            return false;
        }

        Rect bounds = _changedAreaDrawCallBounds[drawCallIndex];
        float pad = 2f / plan.DpiScale;
        Rect expanded = new(
            bounds.X - pad,
            bounds.Y - pad,
            bounds.Width + pad * 2f,
            bounds.Height + pad * 2f);
        return RectsIntersect(expanded, plan.LogicalRect);
    }

    private void PrepareChangedAreaClearQuad(uint logicalWidth, uint logicalHeight, Vector4 clearColor)
    {
        if (_changedAreaClearIndexBuffer == null)
        {
            ReadOnlySpan<uint> indices = stackalloc uint[] { 0u, 1u, 2u, 0u, 2u, 3u };
            _changedAreaClearIndexBuffer = new GpuBuffer(
                _context,
                (uint)(indices.Length * sizeof(uint)),
                BufferUsage.Index | BufferUsage.CopyDst,
                "ChangedAreaClearIndexBuffer");
            _changedAreaClearIndexBuffer.Write(indices);
        }

        if (_changedAreaClearVertexBuffer == null)
        {
            _changedAreaClearVertexBuffer = new GpuBuffer(
                _context,
                (uint)(4 * Unsafe.SizeOf<VectorVertex>()),
                BufferUsage.Vertex | BufferUsage.CopyDst,
                "ChangedAreaClearVertexBuffer");
            _changedAreaClearQuadUploaded = false;
        }

        if (_changedAreaClearQuadUploaded &&
            _changedAreaClearQuadWidth == logicalWidth &&
            _changedAreaClearQuadHeight == logicalHeight &&
            _changedAreaClearQuadColor == clearColor)
        {
            return;
        }

        float x0 = -4f;
        float y0 = -4f;
        float x1 = logicalWidth + 4f;
        float y1 = logicalHeight + 4f;
        var shapeSize = new Vector2(logicalWidth + 64f, logicalHeight + 64f);
        Span<VectorVertex> vertices = stackalloc VectorVertex[4];
        vertices[0] = new VectorVertex(new Vector2(x0, y0), clearColor, Vector2.Zero, -1f, shapeSize, 0f, 0f, 0f);
        vertices[1] = new VectorVertex(new Vector2(x1, y0), clearColor, Vector2.Zero, -1f, shapeSize, 0f, 0f, 0f);
        vertices[2] = new VectorVertex(new Vector2(x1, y1), clearColor, Vector2.Zero, -1f, shapeSize, 0f, 0f, 0f);
        vertices[3] = new VectorVertex(new Vector2(x0, y1), clearColor, Vector2.Zero, -1f, shapeSize, 0f, 0f, 0f);

        _changedAreaClearVertexBuffer.Write<VectorVertex>(vertices);
        _changedAreaClearQuadWidth = logicalWidth;
        _changedAreaClearQuadHeight = logicalHeight;
        _changedAreaClearQuadColor = clearColor;
        _changedAreaClearQuadUploaded = true;
    }

    private void EncodeChangedAreaClearQuad(RenderPassEncoder* pass, in ChangedAreaFramePlan plan)
    {
        if (_changedAreaClearVertexBuffer == null || _changedAreaClearIndexBuffer == null)
        {
            return;
        }

        _context.Api.RenderPassEncoderSetScissorRect(
            pass,
            plan.PixelX,
            plan.PixelY,
            plan.PixelW,
            plan.PixelH);

        var clearPipeline = GetSolidRectPipeline(
            GpuBlendMode.Src,
            isOffscreen: false,
            hasMask: false);
        _context.Api.RenderPassEncoderSetPipeline(pass, clearPipeline);
        fixed (BindGroup** pGrp = &_vectorUniformBindGroup)
        {
            _context.Api.RenderPassEncoderSetBindGroup(pass, 0, *pGrp, 0, null);
        }
        fixed (BindGroup** pPathAtlas = &_pathAtlasBindGroup)
        {
            _context.Api.RenderPassEncoderSetBindGroup(pass, 1, *pPathAtlas, 0, null);
        }
        _context.Api.RenderPassEncoderSetBindGroup(pass, 2, _dummyMaskBindGroup, 0, null);
        _context.Api.RenderPassEncoderSetVertexBuffer(
            pass,
            0,
            _changedAreaClearVertexBuffer.BufferPtr,
            0,
            _changedAreaClearVertexBuffer.Size);
        _context.Api.RenderPassEncoderSetIndexBuffer(
            pass,
            _changedAreaClearIndexBuffer.BufferPtr,
            IndexFormat.Uint32,
            0,
            _changedAreaClearIndexBuffer.Size);
        _context.Api.RenderPassEncoderDrawIndexed(pass, 6, 1, 0, 0, 0);
    }

    private void DisposeChangedAreaResources()
    {
        _changedAreaClearVertexBuffer?.Dispose();
        _changedAreaClearVertexBuffer = null;
        _changedAreaClearIndexBuffer?.Dispose();
        _changedAreaClearIndexBuffer = null;
        _changedAreaClearQuadUploaded = false;
        InvalidateChangedArea();
    }

    private void EnsureChangedAreaTileBuffers(int tileCount, int drawCallCount)
    {
        if (_changedAreaPrevTiles == null || _changedAreaPrevTiles.Length < tileCount)
        {
            _changedAreaPrevTiles = new ulong[tileCount];
            _changedAreaHasHistory = false;
        }

        if (_changedAreaCurrTiles == null || _changedAreaCurrTiles.Length < tileCount)
        {
            _changedAreaCurrTiles = new ulong[tileCount];
        }

        if (_changedAreaDrawCallBounds == null || _changedAreaDrawCallBounds.Length < drawCallCount)
        {
            int cap = Math.Max(16, drawCallCount);
            _changedAreaDrawCallBounds = new Rect[cap];
            _changedAreaDrawCallHasBounds = new bool[cap];
        }

        if (_activeBrushes.Count > 0 &&
            (_changedAreaBrushHashes == null || _changedAreaBrushHashes.Length < _activeBrushes.Count))
        {
            _changedAreaBrushHashes = new ulong[_activeBrushes.Count];
        }

        if (_activeTextStyles.Count > 0 &&
            (_changedAreaTextStyleHashes == null || _changedAreaTextStyleHashes.Length < _activeTextStyles.Count))
        {
            _changedAreaTextStyleHashes = new ulong[_activeTextStyles.Count];
        }
    }

    private bool TryHashFrameIntoTiles(
        uint logicalWidth,
        uint logicalHeight,
        uint viewportX,
        uint viewportY,
        uint viewportWidth,
        uint viewportHeight,
        int tilesX,
        int tilesY,
        Span<ulong> tiles)
    {
        ulong baseSeed = HashInit(ClearColor);
        tiles.Fill(baseSeed);

        PrecomputeChangedAreaResourceHashes();

        var drawCalls = CollectionsMarshal.AsSpan(_drawCalls);
        var vectorVerts = CollectionsMarshal.AsSpan(_vectorVerticesList);
        var vectorIndices = CollectionsMarshal.AsSpan(_vectorIndicesList);
        var textGlyphs = CollectionsMarshal.AsSpan(_textVerticesList);
        var texVerts = CollectionsMarshal.AsSpan(_textureVerticesList);
        var texIndices = CollectionsMarshal.AsSpan(_textureIndicesList);
        Rect viewportLogical = new(0f, 0f, logicalWidth, logicalHeight);
        float dpiScale = _currentDpiScale;

        for (int dcIndex = 0; dcIndex < drawCalls.Length; dcIndex++)
        {
            ref readonly CompositorDrawCall dc = ref drawCalls[dcIndex];
            _changedAreaDrawCallHasBounds![dcIndex] = false;

            if (HasMask(dc) ||
                !IsBlendModeChangedAreaCompatible(dc.BlendMode) ||
                dc.RasterOperation.IsEnabled ||
                dc.HasImageEffect ||
                IsHostBackdropDrawCall(in dc))
            {
                return false;
            }

            Rect effectiveClip = viewportLogical;
            if (dc.ClipRect.HasValue)
            {
                if (!IsFiniteRect(dc.ClipRect.Value))
                {
                    return false;
                }
                effectiveClip = IntersectRect(viewportLogical, dc.ClipRect.Value);
                if (effectiveClip.Width <= 0f || effectiveClip.Height <= 0f)
                {
                    continue;
                }
            }

            ulong dcHeaderHash = HashDrawCallHeader(in dc);
            float dcMinX = float.PositiveInfinity;
            float dcMinY = float.PositiveInfinity;
            float dcMaxX = float.NegativeInfinity;
            float dcMaxY = float.NegativeInfinity;
            bool dcHasAny = false;

            switch (dc.Type)
            {
                case DrawCallType.Vector:
                {
                    int start = checked((int)dc.IndexStart);
                    int count = checked((int)dc.IndexCount);
                    if (count == 0)
                    {
                        break;
                    }
                    if (start < 0 || start + count > vectorIndices.Length || (count % 3) != 0)
                    {
                        return false;
                    }

                    for (int i = 0; i < count; i += 3)
                    {
                        uint idx0 = vectorIndices[start + i];
                        uint idx1 = vectorIndices[start + i + 1];
                        uint idx2 = vectorIndices[start + i + 2];
                        if (idx0 >= (uint)vectorVerts.Length ||
                            idx1 >= (uint)vectorVerts.Length ||
                            idx2 >= (uint)vectorVerts.Length)
                        {
                            return false;
                        }

                        VectorVertex v0 = vectorVerts[(int)idx0];
                        VectorVertex v1 = vectorVerts[(int)idx1];
                        VectorVertex v2 = vectorVerts[(int)idx2];
                        if (UsesGpuVertexTransform(v0.ShapeType) ||
                            UsesGpuVertexTransform(v1.ShapeType) ||
                            UsesGpuVertexTransform(v2.ShapeType))
                        {
                            return false;
                        }

                        float minX = MathF.Min(v0.Position.X, MathF.Min(v1.Position.X, v2.Position.X));
                        float minY = MathF.Min(v0.Position.Y, MathF.Min(v1.Position.Y, v2.Position.Y));
                        float maxX = MathF.Max(v0.Position.X, MathF.Max(v1.Position.X, v2.Position.X));
                        float maxY = MathF.Max(v0.Position.Y, MathF.Max(v1.Position.Y, v2.Position.Y));
                        Rect triBounds = IntersectRect(
                            effectiveClip,
                            new Rect(minX, minY, MathF.Max(0f, maxX - minX), MathF.Max(0f, maxY - minY)));
                        if (triBounds.Width <= 0f || triBounds.Height <= 0f)
                        {
                            continue;
                        }

                        ulong h = dcHeaderHash;
                        h = HashStruct(h, v0);
                        h = HashStruct(h, v1);
                        h = HashStruct(h, v2);
                        h = MixBrushHash(h, v0.BrushIndex);
                        if (v1.BrushIndex != v0.BrushIndex) h = MixBrushHash(h, v1.BrushIndex);
                        if (v2.BrushIndex != v0.BrushIndex && v2.BrushIndex != v1.BrushIndex) h = MixBrushHash(h, v2.BrushIndex);

                        MixPrimitiveIntoTiles(
                            tiles,
                            triBounds,
                            h,
                            dpiScale,
                            viewportX,
                            viewportY,
                            viewportWidth,
                            viewportHeight,
                            tilesX,
                            tilesY);

                        ExpandBounds(triBounds, ref dcMinX, ref dcMinY, ref dcMaxX, ref dcMaxY, ref dcHasAny);
                    }
                    break;
                }

                case DrawCallType.Text:
                {
                    int start = checked((int)dc.IndexStart);
                    int count = checked((int)dc.IndexCount);
                    if (count == 0)
                    {
                        break;
                    }
                    if (start < 0 || start + count > textGlyphs.Length)
                    {
                        return false;
                    }

                    for (int i = 0; i < count; i++)
                    {
                        GlyphInstance g = textGlyphs[start + i];
                        if (!TryComputeGlyphLogicalBounds(in g, dpiScale, out Rect glyphBounds))
                        {
                            return false;
                        }

                        Rect clippedBounds = IntersectRect(effectiveClip, glyphBounds);
                        if (clippedBounds.Width <= 0f || clippedBounds.Height <= 0f)
                        {
                            continue;
                        }

                        ulong h = dcHeaderHash;
                        h = HashStruct(h, g);
                        h = MixTextStyleHash(h, g.BrushIndex);

                        MixPrimitiveIntoTiles(
                            tiles,
                            clippedBounds,
                            h,
                            dpiScale,
                            viewportX,
                            viewportY,
                            viewportWidth,
                            viewportHeight,
                            tilesX,
                            tilesY);

                        ExpandBounds(clippedBounds, ref dcMinX, ref dcMinY, ref dcMaxX, ref dcMaxY, ref dcHasAny);
                    }
                    break;
                }

                case DrawCallType.Texture:
                {
                    if (dc.Texture == null)
                    {
                        break;
                    }

                    int start = checked((int)dc.IndexStart);
                    int count = checked((int)dc.IndexCount);
                    if (count == 0)
                    {
                        break;
                    }
                    if (start < 0 || start + count > texIndices.Length || (count % 3) != 0)
                    {
                        return false;
                    }

                    ulong texHash = HashMix(dcHeaderHash, dc.Texture.Id);
                    texHash = HashMix(texHash, dc.Texture.Generation);
                    texHash = HashMix(texHash, (ulong)dc.TextureSamplingMode);
                    texHash = HashMix(texHash, dc.TextureMaxAnisotropy);
                    texHash = HashMix(texHash, (ulong)dc.TextureAddressModeU);
                    texHash = HashMix(texHash, (ulong)dc.TextureAddressModeV);
                    texHash = HashMix(texHash, (ulong)dc.TextureAlphaMode);

                    for (int i = 0; i < count; i += 3)
                    {
                        uint idx0 = texIndices[start + i];
                        uint idx1 = texIndices[start + i + 1];
                        uint idx2 = texIndices[start + i + 2];
                        if (idx0 >= (uint)texVerts.Length ||
                            idx1 >= (uint)texVerts.Length ||
                            idx2 >= (uint)texVerts.Length)
                        {
                            return false;
                        }

                        VectorVertex v0 = texVerts[(int)idx0];
                        VectorVertex v1 = texVerts[(int)idx1];
                        VectorVertex v2 = texVerts[(int)idx2];
                        if (UsesGpuVertexTransform(v0.ShapeType) ||
                            UsesGpuVertexTransform(v1.ShapeType) ||
                            UsesGpuVertexTransform(v2.ShapeType))
                        {
                            return false;
                        }

                        float minX = MathF.Min(v0.Position.X, MathF.Min(v1.Position.X, v2.Position.X));
                        float minY = MathF.Min(v0.Position.Y, MathF.Min(v1.Position.Y, v2.Position.Y));
                        float maxX = MathF.Max(v0.Position.X, MathF.Max(v1.Position.X, v2.Position.X));
                        float maxY = MathF.Max(v0.Position.Y, MathF.Max(v1.Position.Y, v2.Position.Y));
                        Rect triBounds = IntersectRect(
                            effectiveClip,
                            new Rect(minX, minY, MathF.Max(0f, maxX - minX), MathF.Max(0f, maxY - minY)));
                        if (triBounds.Width <= 0f || triBounds.Height <= 0f)
                        {
                            continue;
                        }

                        ulong h = texHash;
                        h = HashStruct(h, v0);
                        h = HashStruct(h, v1);
                        h = HashStruct(h, v2);

                        MixPrimitiveIntoTiles(
                            tiles,
                            triBounds,
                            h,
                            dpiScale,
                            viewportX,
                            viewportY,
                            viewportWidth,
                            viewportHeight,
                            tilesX,
                            tilesY);

                        ExpandBounds(triBounds, ref dcMinX, ref dcMinY, ref dcMaxX, ref dcMaxY, ref dcHasAny);
                    }
                    break;
                }

                default:
                    // StaticDxf, ChartLine, ChartScatter, Extension, HintedGlyphPaint:
                    // fail closed so the whole frame is redrawn conservatively.
                    return false;
            }

            if (dcHasAny)
            {
                _changedAreaDrawCallBounds![dcIndex] = new Rect(
                    dcMinX,
                    dcMinY,
                    MathF.Max(0f, dcMaxX - dcMinX),
                    MathF.Max(0f, dcMaxY - dcMinY));
                _changedAreaDrawCallHasBounds![dcIndex] = true;
            }
        }

        return true;
    }

    private void PrecomputeChangedAreaResourceHashes()
    {
        var brushes = CollectionsMarshal.AsSpan(_activeBrushes);
        var stops = CollectionsMarshal.AsSpan(_activeGradientStops);
        for (int i = 0; i < brushes.Length; i++)
        {
            GpuBrush b = brushes[i];
            ulong h = HashStruct(ChangedAreaFnvOffset, b);
            if (b.StopCount > 0u &&
                b.StopOffset <= (uint)stops.Length &&
                b.StopCount <= (uint)stops.Length - b.StopOffset)
            {
                int offset = (int)b.StopOffset;
                int count = (int)b.StopCount;
                for (int s = 0; s < count; s++)
                {
                    h = HashStruct(h, stops[offset + s]);
                }
            }
            _changedAreaBrushHashes![i] = h;
        }

        var styles = CollectionsMarshal.AsSpan(_activeTextStyles);
        for (int i = 0; i < styles.Length; i++)
        {
            _changedAreaTextStyleHashes![i] = HashStruct(ChangedAreaFnvOffset, styles[i]);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong MixBrushHash(ulong h, float brushIndex)
    {
        if (brushIndex < 0f || !float.IsFinite(brushIndex))
        {
            return h;
        }

        int idx = (int)brushIndex;
        if (_changedAreaBrushHashes != null && (uint)idx < (uint)_activeBrushes.Count)
        {
            return HashMix(h, _changedAreaBrushHashes[idx]);
        }

        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private ulong MixTextStyleHash(ulong h, float styleIndex)
    {
        if (styleIndex < 0f || !float.IsFinite(styleIndex))
        {
            return h;
        }

        int idx = (int)styleIndex;
        if (_changedAreaTextStyleHashes != null && (uint)idx < (uint)_activeTextStyles.Count)
        {
            return HashMix(h, _changedAreaTextStyleHashes[idx]);
        }

        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool UsesGpuVertexTransform(float shapeType)
    {
        if (!float.IsFinite(shapeType))
        {
            return true;
        }

        float encoded = shapeType >= 1000f ? shapeType - 1000f : shapeType;
        return encoded >= 95f;
    }

    private static bool TryComputeGlyphLogicalBounds(
        in GlyphInstance g,
        float dpiScale,
        out Rect bounds)
    {
        bounds = default;

        float rawTextFlags = g.ScaleBoldItalicUseMvp.W;
        if (!float.IsFinite(rawTextFlags))
        {
            return false;
        }

        float coverageTransfer = MathF.Floor(MathF.Max(rawTextFlags, 0f) / 16f);
        float encodedTextFlags = rawTextFlags - coverageTransfer * 16f;
        bool colorGlyph = encodedTextFlags > 5.5f;
        float textFlags = colorGlyph ? encodedTextFlags - 8f : encodedTextFlags;
        bool legacyAliased = textFlags < -0.5f;
        bool legacyClearType = textFlags > 1.5f;
        float useMvp = legacyAliased
            ? -textFlags - 1f
            : (legacyClearType ? textFlags - 2f : textFlags);
        if (useMvp > 0.5f)
        {
            return false;
        }

        float scaleRatio = g.ScaleBoldItalicUseMvp.X;
        float boldOffset = g.ScaleBoldItalicUseMvp.Y;
        float italicSkew = g.ScaleBoldItalicUseMvp.Z;
        float invDpi = 1f / dpiScale;

        float bearX = g.BearSize.X * invDpi;
        float bearY = g.BearSize.Y * invDpi;
        float sizeW = g.BearSize.Z * invDpi;
        float sizeH = g.BearSize.W * invDpi;

        float lx0 = bearX * scaleRatio + boldOffset;
        float ly0 = bearY * scaleRatio;
        float lx1 = lx0 + sizeW * scaleRatio;
        float ly1 = ly0 + sizeH * scaleRatio;

        float lsx0 = lx0 - ly0 * italicSkew;
        float lsx1 = lx1 - ly0 * italicSkew;
        float lsx2 = lx1 - ly1 * italicSkew;
        float lsx3 = lx0 - ly1 * italicSkew;

        Vector2 p0 = g.SnappedLogicalPos + lsx0 * g.BasisX + ly0 * g.BasisY;
        Vector2 p1 = g.SnappedLogicalPos + lsx1 * g.BasisX + ly0 * g.BasisY;
        Vector2 p2 = g.SnappedLogicalPos + lsx2 * g.BasisX + ly1 * g.BasisY;
        Vector2 p3 = g.SnappedLogicalPos + lsx3 * g.BasisX + ly1 * g.BasisY;

        float minX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
        float minY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
        float maxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
        float maxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
        if (!float.IsFinite(minX) || !float.IsFinite(minY) ||
            !float.IsFinite(maxX) || !float.IsFinite(maxY))
        {
            return false;
        }

        bounds = new Rect(minX, minY, MathF.Max(0f, maxX - minX), MathF.Max(0f, maxY - minY));
        return true;
    }

    private static void MixPrimitiveIntoTiles(
        Span<ulong> tiles,
        Rect logicalBounds,
        ulong primitiveHash,
        float dpiScale,
        uint viewportX,
        uint viewportY,
        uint viewportWidth,
        uint viewportHeight,
        int tilesX,
        int tilesY)
    {
        if (!TryComputeTileRange(
                logicalBounds,
                dpiScale,
                viewportX,
                viewportY,
                viewportWidth,
                viewportHeight,
                tilesX,
                tilesY,
                out int minTx,
                out int minTy,
                out int maxTx,
                out int maxTy))
        {
            return;
        }

        for (int ty = minTy; ty <= maxTy; ty++)
        {
            int rowOffset = ty * tilesX;
            for (int tx = minTx; tx <= maxTx; tx++)
            {
                int idx = rowOffset + tx;
                tiles[idx] = HashMix(tiles[idx], primitiveHash);
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ExpandBounds(
        Rect rect,
        ref float minX,
        ref float minY,
        ref float maxX,
        ref float maxY,
        ref bool hasAny)
    {
        if (!hasAny)
        {
            minX = rect.X;
            minY = rect.Y;
            maxX = rect.X + rect.Width;
            maxY = rect.Y + rect.Height;
            hasAny = true;
            return;
        }

        if (rect.X < minX) minX = rect.X;
        if (rect.Y < minY) minY = rect.Y;
        float rx = rect.X + rect.Width;
        float ry = rect.Y + rect.Height;
        if (rx > maxX) maxX = rx;
        if (ry > maxY) maxY = ry;
    }

    private static ulong HashInit(Vector4 clearColor)
    {
        ulong h = ChangedAreaFnvOffset;
        h = HashStruct(h, clearColor);
        return h;
    }

    private static ulong HashDrawCallHeader(in CompositorDrawCall dc)
    {
        ulong h = ChangedAreaFnvOffset;
        h = HashMix(h, (ulong)dc.Type);
        h = HashMix(h, dc.IsSolidRect ? 1UL : 0UL);
        h = HashMix(h, dc.IsSolidRounded ? 2UL : 0UL);
        h = HashMix(h, (ulong)dc.BlendMode);
        if (dc.ClipRect.HasValue)
        {
            h = HashMix(h, 1UL);
            h = HashStruct(h, dc.ClipRect.Value);
        }
        return h;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong HashMix(ulong hash, ulong value)
    {
        hash ^= value;
        hash *= ChangedAreaFnvPrime;
        hash ^= hash >> 32;
        return hash;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong HashStruct<T>(ulong hash, T value) where T : unmanaged
    {
        ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref value, 1));
        int offset = 0;
        while (offset + 8 <= bytes.Length)
        {
            ulong chunk = Unsafe.ReadUnaligned<ulong>(ref MemoryMarshal.GetReference(bytes.Slice(offset)));
            hash = HashMix(hash, chunk);
            offset += 8;
        }
        while (offset < bytes.Length)
        {
            hash ^= bytes[offset++];
            hash *= ChangedAreaFnvPrime;
        }
        return hash;
    }
}
