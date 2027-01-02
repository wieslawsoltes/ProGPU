using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using Silk.NET.WebGPU;
using ProGPU.Backend;
using ProGPU.Compute;
using ProGPU.Vector;

namespace ProGPU.Scene;

public unsafe class DxfStaticBuffer : IDisposable
{
    internal static event Action<DxfStaticBuffer>? Disposed;

    private readonly WgpuContext? _context;
    private readonly object _spatialIndexLock = new();
    private GpuSpatialIndex? _spatialIndex;
    private bool _ownsSpatialIndex;

    internal WgpuContext Context => _context!;
    internal GpuPicture? NativeSourcePicture { get; }
    internal float StaticZoom { get; }
    
    public GpuBuffer? VertexBuffer { get; private set; }
    public GpuBuffer? IndexBuffer { get; private set; }
    public uint IndexCount { get; private set; }
    public VectorVertex[] VectorVertices { get; }
    
    public GpuBuffer? TextVertexBuffer { get; private set; }
    public uint TextIndexCount { get; private set; }
    public GlyphInstance[] TextVertices { get; }

    public GpuBuffer? RetainedGlyphRecordBuffer { get; private set; }
    public GpuBuffer? RetainedGlyphSegmentBuffer { get; private set; }
    public GpuBuffer? RetainedGlyphInstanceBuffer { get; private set; }
    public uint RetainedGlyphRecordCount { get; }
    public uint RetainedGlyphSegmentCount { get; }
    public uint RetainedGlyphInstanceCount { get; }
    
    private GpuBuffer? _textVertexBufferBack;
    
    public GpuBuffer? BrushesBuffer { get; private set; }
    public GpuBuffer? GradientStopsBuffer { get; private set; }
    
    private readonly Dictionary<int, object> _extensionStates = new();
    private bool _hasExplicitViewport;
    
    public void SetExtensionState(int extensionId, object state) => _extensionStates[extensionId] = state;
    public object? GetExtensionState(int extensionId) => _extensionStates.TryGetValue(extensionId, out var state) ? state : null;
    
    // Bind groups for drawing the static buffer
    public BindGroup* UniformBindGroup { get; private set; }
    public BindGroup* UniformBindGroupOffscreen { get; private set; }
    
    public BindGroup* TextUniformBindGroup { get; private set; }
    public BindGroup* TextUniformBindGroupOffscreen { get; private set; }
    public BindGroup* RetainedGlyphBindGroup { get; private set; }
    
    // The viewport Uniform buffer for this static buffer's custom MVP matrix
    public GpuBuffer? UniformBuffer { get; private set; }
    
    public Compositor.CompositorDrawCall[] DrawCalls { get; }
    
    public Compositor.StaticTextRecord[] TextRecords { get; set; } = Array.Empty<Compositor.StaticTextRecord>();
    
    private int _disposeState;
    private int _activeRenderCount;
    private Matrix4x4 _explicitModelToScreen = Matrix4x4.Identity;

    public bool IsDisposed => Volatile.Read(ref _disposeState) != 0;

    /// <summary>
    /// Gets the persistent world-space <see cref="GpuSpatialIndex"/> attached to this static buffer,
    /// building it on demand from <see cref="NativeSourcePicture"/> if none was explicitly attached.
    /// </summary>
    public GpuSpatialIndex? SpatialIndex => EnsureSpatialIndex();

    internal readonly struct RenderLease : IDisposable
    {
        private readonly DxfStaticBuffer? _owner;

        internal RenderLease(DxfStaticBuffer owner) => _owner = owner;

        internal bool IsAcquired => _owner != null;

        public void Dispose() => _owner?.ReleaseRenderLease();
    }
    
    public DxfStaticBuffer(
        WgpuContext context,
        VectorVertex[] vertices,
        uint[] indices,
        GlyphInstance[] textVertices,
        GpuPathRecord[] retainedGlyphRecords,
        GpuPathSegment[] retainedGlyphSegments,
        RetainedGlyphInstance[] retainedGlyphInstances,
        GpuBrush[] brushes,
        GpuGradientStop[] gradientStops,
        Compositor.CompositorDrawCall[] drawCalls)
        : this(
            context,
            vertices,
            indices,
            textVertices,
            retainedGlyphRecords,
            retainedGlyphSegments,
            retainedGlyphInstances,
            brushes,
            gradientStops,
            drawCalls,
            nativeSourcePicture: null,
            staticZoom: 1f,
            requireNativeSourcePicture: false)
    {
    }

    internal DxfStaticBuffer(
        WgpuContext context,
        VectorVertex[] vertices,
        uint[] indices,
        GlyphInstance[] textVertices,
        GpuPathRecord[] retainedGlyphRecords,
        GpuPathSegment[] retainedGlyphSegments,
        RetainedGlyphInstance[] retainedGlyphInstances,
        GpuBrush[] brushes,
        GpuGradientStop[] gradientStops,
        Compositor.CompositorDrawCall[] drawCalls,
        GpuPicture nativeSourcePicture,
        float staticZoom)
        : this(
            context,
            vertices,
            indices,
            textVertices,
            retainedGlyphRecords,
            retainedGlyphSegments,
            retainedGlyphInstances,
            brushes,
            gradientStops,
            drawCalls,
            nativeSourcePicture,
            staticZoom,
            requireNativeSourcePicture: true)
    {
    }

    private DxfStaticBuffer(
        WgpuContext context,
        VectorVertex[] vertices,
        uint[] indices,
        GlyphInstance[] textVertices,
        GpuPathRecord[] retainedGlyphRecords,
        GpuPathSegment[] retainedGlyphSegments,
        RetainedGlyphInstance[] retainedGlyphInstances,
        GpuBrush[] brushes,
        GpuGradientStop[] gradientStops,
        Compositor.CompositorDrawCall[] drawCalls,
        GpuPicture? nativeSourcePicture,
        float staticZoom,
        bool requireNativeSourcePicture)
    {
        if (requireNativeSourcePicture)
        {
            ArgumentNullException.ThrowIfNull(nativeSourcePicture);
        }
        _context = context;
        NativeSourcePicture = nativeSourcePicture;
        StaticZoom = float.IsFinite(staticZoom) && staticZoom > 0f
            ? staticZoom
            : 1f;
        VectorVertices = vertices;
        TextVertices = textVertices;
        RetainedGlyphRecordCount = (uint)retainedGlyphRecords.Length;
        RetainedGlyphSegmentCount = (uint)retainedGlyphSegments.Length;
        RetainedGlyphInstanceCount = (uint)retainedGlyphInstances.Length;
        DrawCalls = drawCalls;
        
        // 1. Create and upload Vector Buffers
        if (vertices.Length > 0 && indices.Length > 0)
        {
            VertexBuffer = new GpuBuffer(context, (uint)vertices.Length * (uint)Marshal.SizeOf<VectorVertex>(), BufferUsage.Vertex | BufferUsage.CopyDst, "Static DXF Vector Vertex Buffer");
            VertexBuffer.Write(new ReadOnlySpan<VectorVertex>(vertices));
            
            IndexBuffer = new GpuBuffer(context, (uint)indices.Length * 4, BufferUsage.Index | BufferUsage.CopyDst, "Static DXF Vector Index Buffer");
            IndexBuffer.Write(new ReadOnlySpan<uint>(indices));
            IndexCount = (uint)indices.Length;
        }
        
        // 2. Create and upload Text Buffers
        if (textVertices.Length > 0)
        {
            TextVertexBuffer = new GpuBuffer(context, (uint)textVertices.Length * (uint)Marshal.SizeOf<GlyphInstance>(), BufferUsage.Vertex | BufferUsage.CopyDst, "Static DXF Text Vertex Buffer");
            TextVertexBuffer.Write(new ReadOnlySpan<GlyphInstance>(textVertices));
            TextIndexCount = (uint)textVertices.Length;
        }

        if (retainedGlyphInstances.Length > 0)
        {
            RetainedGlyphRecordBuffer = new GpuBuffer(
                context,
                checked((uint)retainedGlyphRecords.Length * (uint)Marshal.SizeOf<GpuPathRecord>()),
                BufferUsage.Storage | BufferUsage.CopyDst,
                "Static DXF Retained Glyph Records");
            RetainedGlyphRecordBuffer.Write((ReadOnlySpan<GpuPathRecord>)retainedGlyphRecords);

            RetainedGlyphSegmentBuffer = new GpuBuffer(
                context,
                checked((uint)retainedGlyphSegments.Length * (uint)Marshal.SizeOf<GpuPathSegment>()),
                BufferUsage.Storage | BufferUsage.CopyDst,
                "Static DXF Retained Glyph Segments");
            RetainedGlyphSegmentBuffer.Write((ReadOnlySpan<GpuPathSegment>)retainedGlyphSegments);

            RetainedGlyphInstanceBuffer = new GpuBuffer(
                context,
                checked((uint)retainedGlyphInstances.Length * (uint)Marshal.SizeOf<RetainedGlyphInstance>()),
                BufferUsage.Storage | BufferUsage.CopyDst,
                "Static DXF Retained Glyph Instances");
            RetainedGlyphInstanceBuffer.Write((ReadOnlySpan<RetainedGlyphInstance>)retainedGlyphInstances);
        }
        
        // 3. Brushes buffer
        uint brushesSize = (uint)Math.Max(1, brushes.Length) * (uint)Marshal.SizeOf<GpuBrush>();
        BrushesBuffer = new GpuBuffer(context, brushesSize, BufferUsage.Storage | BufferUsage.CopyDst, "Static DXF Brushes Buffer");
        if (brushes.Length > 0)
        {
            BrushesBuffer.Write(new ReadOnlySpan<GpuBrush>(brushes));
        }
        else
        {
            var dummy = new GpuBrush();
            BrushesBuffer.WriteSingle(dummy);
        }

        uint gradientStopsSize = (uint)Math.Max(1, gradientStops.Length) * (uint)Marshal.SizeOf<GpuGradientStop>();
        GradientStopsBuffer = new GpuBuffer(context, gradientStopsSize, BufferUsage.Storage | BufferUsage.CopyDst, "Static DXF Gradient Stops Buffer");
        if (gradientStops.Length > 0)
        {
            GradientStopsBuffer.Write(new ReadOnlySpan<GpuGradientStop>(gradientStops));
        }
        else
        {
            GradientStopsBuffer.WriteSingle(new GpuGradientStop());
        }
        
        // 4. Custom uniforms buffer (needs custom model-to-screen matrix)
        UniformBuffer = new GpuBuffer(context, (uint)Marshal.SizeOf<GpuUniforms>(), BufferUsage.Uniform | BufferUsage.CopyDst, "Static DXF Viewport Uniform Buffer");
    }

    private DxfStaticBuffer(GpuSpatialIndex spatialIndex, bool takeOwnership)
    {
        ArgumentNullException.ThrowIfNull(spatialIndex);
        _context = null;
        StaticZoom = 1f;
        VectorVertices = Array.Empty<VectorVertex>();
        TextVertices = Array.Empty<GlyphInstance>();
        DrawCalls = Array.Empty<Compositor.CompositorDrawCall>();
        _spatialIndex = spatialIndex;
        _ownsSpatialIndex = takeOwnership;
    }

    /// <summary>
    /// Creates a lightweight <see cref="DxfStaticBuffer"/> hosting a persistent world-space
    /// <see cref="GpuSpatialIndex"/> without allocating GPU vertex buffers (for headless CAD spatial queries).
    /// </summary>
    public static DxfStaticBuffer CreateWithSpatialIndex(GpuSpatialIndex spatialIndex, bool takeOwnership = true) =>
        new(spatialIndex, takeOwnership);

    /// <summary>
    /// Attaches a persistent world-space <see cref="GpuSpatialIndex"/> to this static buffer,
    /// replacing and disposing any previously owned index.
    /// </summary>
    public void SetSpatialIndex(GpuSpatialIndex? spatialIndex, bool takeOwnership = true)
    {
        GpuSpatialIndex? previous = null;
        lock (_spatialIndexLock)
        {
            if (IsDisposed)
            {
                if (takeOwnership)
                {
                    spatialIndex?.Dispose();
                }
                throw new ObjectDisposedException(nameof(DxfStaticBuffer));
            }
            if (_ownsSpatialIndex && !ReferenceEquals(_spatialIndex, spatialIndex))
            {
                previous = _spatialIndex;
            }
            _spatialIndex = spatialIndex;
            _ownsSpatialIndex = spatialIndex != null && takeOwnership;
        }
        previous?.Dispose();
    }

    public bool TryGetInverseViewportTransform(out Matrix3x2 inverseCamera)
    {
        if (!_hasExplicitViewport)
        {
            inverseCamera = Matrix3x2.Identity;
            return true;
        }
        var modelToScreen = new Matrix3x2(
            _explicitModelToScreen.M11, _explicitModelToScreen.M12,
            _explicitModelToScreen.M21, _explicitModelToScreen.M22,
            _explicitModelToScreen.M41, _explicitModelToScreen.M42);
        if (!IsFiniteMatrix3x2(modelToScreen))
        {
            inverseCamera = default;
            return false;
        }
        float det = modelToScreen.M11 * modelToScreen.M22 - modelToScreen.M12 * modelToScreen.M21;
        if (!float.IsFinite(det) || MathF.Abs(det) < 1e-12f ||
            !Matrix3x2.Invert(modelToScreen, out inverseCamera) ||
            !IsFiniteMatrix3x2(inverseCamera))
        {
            inverseCamera = default;
            return false;
        }
        return true;
    }

    public bool HitTestPoint(
        Vector2 point,
        out SpatialHitResult hit,
        float pickTolerance = 0f,
        uint filterMask = 0,
        bool useViewportInverse = false)
    {
        var index = EnsureSpatialIndex();
        if (index == null || !TryResolveViewportInverse(useViewportInverse, out var inv))
        {
            hit = SpatialHitResult.Miss;
            return false;
        }
        return index.QueryPoint(point, out hit, pickTolerance, filterMask, inv);
    }

    public int HitTestPointAll(
        Vector2 point,
        List<SpatialHitResult> results,
        float pickTolerance = 0f,
        uint filterMask = 0,
        bool useViewportInverse = false)
    {
        ArgumentNullException.ThrowIfNull(results);
        var index = EnsureSpatialIndex();
        if (index == null || !TryResolveViewportInverse(useViewportInverse, out var inv))
        {
            results.Clear();
            return 0;
        }
        return index.QueryPointAll(point, results, pickTolerance, filterMask, inv);
    }

    public bool QueryHover(
        Vector2 point,
        out SpatialHitResult hit,
        float pickTolerance = 0f,
        uint filterMask = 0,
        bool useViewportInverse = false) =>
        HitTestPoint(point, out hit, pickTolerance, filterMask, useViewportInverse);

    public void QueryHover(
        ReadOnlySpan<Vector2> points,
        Span<SpatialHitResult> results,
        float pickTolerance = 0f,
        uint filterMask = 0,
        bool useViewportInverse = false)
    {
        var index = EnsureSpatialIndex();
        if (index == null || !TryResolveViewportInverse(useViewportInverse, out var inv))
        {
            for (int i = 0; i < points.Length && i < results.Length; i++)
            {
                results[i] = SpatialHitResult.Miss;
            }
            return;
        }
        index.QueryHoverBatch(points, results, pickTolerance, filterMask, inv);
    }

    public int QueryMarquee(
        Rect rect,
        SpatialMarqueeMode mode,
        List<SpatialHitResult> results,
        SpatialMarqueeShape shape = SpatialMarqueeShape.Rect,
        uint filterMask = 0,
        bool useViewportInverse = false,
        int maxResults = int.MaxValue) =>
        QueryMarquee(
            new Vector2(rect.X, rect.Y),
            new Vector2(rect.X + rect.Width, rect.Y + rect.Height),
            mode,
            results,
            shape,
            filterMask,
            useViewportInverse,
            maxResults);

    public int QueryMarquee(
        Vector2 min,
        Vector2 max,
        SpatialMarqueeMode mode,
        List<SpatialHitResult> results,
        SpatialMarqueeShape shape = SpatialMarqueeShape.Rect,
        uint filterMask = 0,
        bool useViewportInverse = false,
        int maxResults = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(results);
        var index = EnsureSpatialIndex();
        if (index == null || !TryResolveViewportInverse(useViewportInverse, out var inv))
        {
            results.Clear();
            return 0;
        }
        return index.QueryMarquee(min, max, mode, results, shape, filterMask, inv, maxResults);
    }

    public bool QuerySnap(
        Vector2 point,
        float radius,
        out SpatialHitResult nearestHit,
        uint filterMask = 0,
        bool useViewportInverse = false)
    {
        var index = EnsureSpatialIndex();
        if (index == null || !TryResolveViewportInverse(useViewportInverse, out var inv))
        {
            nearestHit = SpatialHitResult.Miss;
            return false;
        }
        return index.QueryRadiusSnap(point, radius, out nearestHit, filterMask, inv);
    }

    private bool TryResolveViewportInverse(bool useViewportInverse, out Matrix3x2? inverseCamera)
    {
        if (!useViewportInverse)
        {
            inverseCamera = null;
            return true;
        }
        if (TryGetInverseViewportTransform(out var inv))
        {
            inverseCamera = inv;
            return true;
        }
        inverseCamera = null;
        return false;
    }

    private static bool IsFiniteMatrix3x2(Matrix3x2 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32);

    private GpuSpatialIndex? EnsureSpatialIndex()
    {
        if (IsDisposed) return null;
        var current = Volatile.Read(ref _spatialIndex);
        if (current != null || NativeSourcePicture == null)
        {
            return current;
        }

        lock (_spatialIndexLock)
        {
            if (IsDisposed) return null;
            if (_spatialIndex != null) return _spatialIndex;
            _spatialIndex = BuildSpatialIndexFromPicture(NativeSourcePicture, _context);
            _ownsSpatialIndex = true;
            return _spatialIndex;
        }
    }

    private readonly struct PictureClipBounds
    {
        public readonly Vector2 Min;
        public readonly Vector2 Max;
        public readonly bool IsEmpty;

        public PictureClipBounds(Vector2 min, Vector2 max, bool isEmpty = false)
        {
            Min = min;
            Max = max;
            IsEmpty = isEmpty || max.X < min.X || max.Y < min.Y;
        }

        public static PictureClipBounds Empty => new(Vector2.One, Vector2.Zero, isEmpty: true);
    }

    private sealed class PictureSpatialBuilderState
    {
        public readonly List<SpatialEntity> Entities;
        public readonly List<SpatialEntitySpan> Spans;
        public readonly List<SpatialSegment> Segments;
        public readonly Stack<PictureClipBounds> ClipStack = new();
        public readonly Stack<float> OpacityStack = new();
        public readonly HashSet<GpuPicture> ActivePictures = new(ReferenceEqualityComparer.Instance);
        public float ActiveOpacity = 1f;
        public uint NextId = 1;
        public uint NextZOrder;

        public PictureSpatialBuilderState(int capacity)
        {
            Entities = new List<SpatialEntity>(capacity);
            Spans = new List<SpatialEntitySpan>(capacity);
            Segments = new List<SpatialSegment>(capacity);
        }

        public bool TryClipBounds(ref Vector2 min, ref Vector2 max)
        {
            if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) ||
                !float.IsFinite(max.X) || !float.IsFinite(max.Y))
            {
                return false;
            }
            if (min.X > max.X) (min.X, max.X) = (max.X, min.X);
            if (min.Y > max.Y) (min.Y, max.Y) = (max.Y, min.Y);
            if (ClipStack.Count == 0) return true;
            var clip = ClipStack.Peek();
            if (clip.IsEmpty) return false;
            min = Vector2.Max(min, clip.Min);
            max = Vector2.Min(max, clip.Max);
            return max.X >= min.X && max.Y >= min.Y;
        }

        public void AddBoundsEntity(Vector2 min, Vector2 max, uint entityId, SpatialEntityKind kind)
        {
            if (!TryClipBounds(ref min, ref max)) return;
            Entities.Add(new SpatialEntity(min, max, entityId, 0, NextZOrder++, kind));
            Spans.Add(SpatialEntitySpan.Empty);
        }

        public void AddSegmentEntity(
            Vector2 rawMin,
            Vector2 rawMax,
            float strokeHalf,
            uint entityId,
            SpatialEntityKind kind,
            uint firstSeg,
            uint segCount)
        {
            if (segCount == 0) return;
            var pad = new Vector2(strokeHalf);
            var min = rawMin - pad;
            var max = rawMax + pad;
            if (!TryClipBounds(ref min, ref max))
            {
                Segments.RemoveRange((int)firstSeg, (int)segCount);
                return;
            }
            Entities.Add(new SpatialEntity(min, max, entityId, 0, NextZOrder++, kind, SpatialEntityFlags.HasSegments));
            Spans.Add(new SpatialEntitySpan(firstSeg, segCount, strokeHalf));
        }
    }

    private static GpuSpatialIndex BuildSpatialIndexFromPicture(GpuPicture picture, WgpuContext? context)
    {
        var state = new PictureSpatialBuilderState(picture.CommandCount);
        CollectPictureSpatialEntities(picture, Matrix4x4.Identity, state, depth: 0);

        var index = new GpuSpatialIndex(context);
        index.UploadEntities(
            CollectionsMarshal.AsSpan(state.Entities),
            CollectionsMarshal.AsSpan(state.Spans),
            CollectionsMarshal.AsSpan(state.Segments));
        index.BuildOrRefit(refitOnly: false, enableTiledGrid: true);
        return index;
    }

    private static void CollectPictureSpatialEntities(
        GpuPicture picture,
        Matrix4x4 parentTransform,
        PictureSpatialBuilderState state,
        int depth)
    {
        const int maxNestedDepth = 64;
        if (depth >= maxNestedDepth || !state.ActivePictures.Add(picture))
        {
            return;
        }

        int baseClipDepth = state.ClipStack.Count;
        int baseOpacityDepth = state.OpacityStack.Count;
        float savedOpacity = state.ActiveOpacity;

        try
        {
            int count = picture.CommandCount;
            for (int i = 0; i < count; i++)
            {
                RenderCommand cmd = picture.GetCommand(i);

                switch (cmd.Type)
                {
                    case RenderCommandType.PopClip:
                    case RenderCommandType.PopGeometryClip:
                        if (state.ClipStack.Count > baseClipDepth) state.ClipStack.Pop();
                        continue;
                    case RenderCommandType.PushOpacity:
                        state.OpacityStack.Push(state.ActiveOpacity);
                        state.ActiveOpacity *= float.IsFinite(cmd.FontSize) ? cmd.FontSize : 1f;
                        continue;
                    case RenderCommandType.PopOpacity:
                        state.ActiveOpacity = state.OpacityStack.Count > baseOpacityDepth
                            ? state.OpacityStack.Pop()
                            : savedOpacity;
                        continue;
                }

                Matrix4x4 cmdTransform = ComposePictureCommandTransform(in cmd, parentTransform);
                bool finiteTransform = IsFinitePictureTransform(cmdTransform);

                if (cmd.Type == RenderCommandType.PushClip)
                {
                    if (!finiteTransform)
                    {
                        state.ClipStack.Push(PictureClipBounds.Empty);
                    }
                    else
                    {
                        var rmin = new Vector2(cmd.Rect.X, cmd.Rect.Y);
                        var rmax = new Vector2(cmd.Rect.X + cmd.Rect.Width, cmd.Rect.Y + cmd.Rect.Height);
                        TransformRectBounds(rmin, rmax, cmdTransform, out var cmin, out var cmax);
                        PushClipBounds(state, cmin, cmax);
                    }
                    continue;
                }

                if (cmd.Type == RenderCommandType.PushGeometryClip)
                {
                    if (!finiteTransform || cmd.Path == null || !cmd.Path.TryGetBounds(out var pmin, out var pmax))
                    {
                        state.ClipStack.Push(state.ClipStack.Count > 0
                            ? state.ClipStack.Peek()
                            : new PictureClipBounds(
                                new Vector2(float.NegativeInfinity, float.NegativeInfinity),
                                new Vector2(float.PositiveInfinity, float.PositiveInfinity)));
                    }
                    else
                    {
                        TransformRectBounds(pmin, pmax, cmdTransform, out var cmin, out var cmax);
                        PushClipBounds(state, cmin, cmax);
                    }
                    continue;
                }

                if (!finiteTransform || state.ActiveOpacity <= 0.0001f)
                {
                    continue;
                }

                if (cmd.Type == RenderCommandType.DrawPicture)
                {
                    if (cmd.Picture != null)
                    {
                        CollectPictureSpatialEntities(cmd.Picture, cmdTransform, state, depth + 1);
                    }
                    continue;
                }

                uint entityId = cmd.HitTestId != 0 ? (uint)cmd.HitTestId : state.NextId++;
                float scale = PictureTransformMaxScale(cmdTransform);
                float strokeHalf = (cmd.Pen != null ? MathF.Max(0.5f, cmd.Pen.Thickness * 0.5f) : 0.5f) *
                                   (cmd.Pen != null && (cmd.Pen.IsFixed || cmd.Pen.IsHairline) ? 1f : scale);

                switch (cmd.Type)
                {
                    case RenderCommandType.DrawLine:
                    {
                        var p0 = Vector2.Transform(cmd.Position, cmdTransform);
                        var p1 = Vector2.Transform(cmd.Position2, cmdTransform);
                        uint eidx = (uint)state.Entities.Count;
                        uint firstSeg = (uint)state.Segments.Count;
                        state.Segments.Add(SpatialSegment.CreateLine(p0, p1, eidx, strokeHalf));
                        state.AddSegmentEntity(Vector2.Min(p0, p1), Vector2.Max(p0, p1), strokeHalf, entityId, SpatialEntityKind.Line, firstSeg, 1);
                        break;
                    }
                    case RenderCommandType.DrawLine3D:
                    {
                        var v0 = Vector3.Transform(cmd.Position3D1, cmdTransform);
                        var v1 = Vector3.Transform(cmd.Position3D2, cmdTransform);
                        var p0 = new Vector2(v0.X, v0.Y);
                        var p1 = new Vector2(v1.X, v1.Y);
                        uint eidx = (uint)state.Entities.Count;
                        uint firstSeg = (uint)state.Segments.Count;
                        state.Segments.Add(SpatialSegment.CreateLine(p0, p1, eidx, strokeHalf));
                        state.AddSegmentEntity(Vector2.Min(p0, p1), Vector2.Max(p0, p1), strokeHalf, entityId, SpatialEntityKind.Line, firstSeg, 1);
                        break;
                    }
                    case RenderCommandType.DrawCubicBezier:
                    {
                        var p0 = Vector2.Transform(cmd.Position, cmdTransform);
                        var p1 = Vector2.Transform(cmd.Position2, cmdTransform);
                        var p2 = Vector2.Transform(cmd.Position3, cmdTransform);
                        var p3 = Vector2.Transform(cmd.Position4, cmdTransform);
                        uint eidx = (uint)state.Entities.Count;
                        uint firstSeg = (uint)state.Segments.Count;
                        state.Segments.Add(SpatialSegment.CreateCubicBezier(p0, p1, p2, p3, eidx, strokeHalf));
                        var min = Vector2.Min(Vector2.Min(p0, p1), Vector2.Min(p2, p3));
                        var max = Vector2.Max(Vector2.Max(p0, p1), Vector2.Max(p2, p3));
                        state.AddSegmentEntity(min, max, strokeHalf, entityId, SpatialEntityKind.CubicBezier, firstSeg, 1);
                        break;
                    }
                    case RenderCommandType.DrawBezier:
                    {
                        var p0 = Vector2.Transform(cmd.Position, cmdTransform);
                        var p1 = Vector2.Transform(cmd.Position2, cmdTransform);
                        var p2 = Vector2.Transform(cmd.Position3, cmdTransform);
                        uint eidx = (uint)state.Entities.Count;
                        uint firstSeg = (uint)state.Segments.Count;
                        state.Segments.Add(SpatialSegment.CreateQuadraticBezier(p0, p1, p2, eidx, strokeHalf));
                        var min = Vector2.Min(p0, Vector2.Min(p1, p2));
                        var max = Vector2.Max(p0, Vector2.Max(p1, p2));
                        state.AddSegmentEntity(min, max, strokeHalf, entityId, SpatialEntityKind.CubicBezier, firstSeg, 1);
                        break;
                    }
                    case RenderCommandType.DrawPolyline:
                    {
                        ReadOnlySpan<Vector2> pts = cmd.PointBufferCount > 0
                            ? picture.GetPoints(cmd.PointBufferOffset, cmd.PointBufferCount)
                            : (cmd.PolylinePoints ?? Array.Empty<Vector2>());
                        if (pts.Length >= 2)
                        {
                            uint eidx = (uint)state.Entities.Count;
                            uint firstSeg = (uint)state.Segments.Count;
                            var bmin = new Vector2(float.MaxValue, float.MaxValue);
                            var bmax = new Vector2(float.MinValue, float.MinValue);
                            int segCount = cmd.IsClosed ? pts.Length : pts.Length - 1;
                            for (int p = 0; p < segCount; p++)
                            {
                                var a = Vector2.Transform(pts[p], cmdTransform);
                                var b = Vector2.Transform(pts[(p + 1) % pts.Length], cmdTransform);
                                state.Segments.Add(SpatialSegment.CreateLine(a, b, eidx, strokeHalf));
                                bmin = Vector2.Min(bmin, Vector2.Min(a, b));
                                bmax = Vector2.Max(bmax, Vector2.Max(a, b));
                            }
                            state.AddSegmentEntity(bmin, bmax, strokeHalf, entityId, SpatialEntityKind.Polyline, firstSeg, (uint)segCount);
                        }
                        break;
                    }
                    case RenderCommandType.DrawSpline:
                    {
                        ReadOnlySpan<Vector2> ctrlPts = cmd.PointBufferCount > 0
                            ? picture.GetPoints(cmd.PointBufferOffset, cmd.PointBufferCount)
                            : (cmd.PolylinePoints ?? Array.Empty<Vector2>());
                        ReadOnlySpan<double> knots = cmd.DoubleBufferCount > 0
                            ? picture.GetDoubles(cmd.DoubleBufferOffset, cmd.DoubleBufferCount)
                            : (cmd.SplineKnots ?? Array.Empty<double>());
                        ReadOnlySpan<double> weights = cmd.WeightBufferCount > 0
                            ? picture.GetDoubles(cmd.WeightBufferOffset, cmd.WeightBufferCount)
                            : (cmd.SplineWeights ?? Array.Empty<double>());
                        var splinePath = cmd.GeometryCache?.StrokePath ??
                                         SplineGeometry.CreatePath(ctrlPts, knots, weights, cmd.SplineDegree, cmd.IsClosed);
                        AddPicturePathEntity(splinePath, cmdTransform, hasFill: false, hasStroke: true, strokeHalf, entityId, state);
                        break;
                    }
                    case RenderCommandType.DrawCircle:
                    case RenderCommandType.DrawEllipse:
                    {
                        float rx = cmd.RadiusX;
                        float ry = cmd.Type == RenderCommandType.DrawCircle ? cmd.RadiusX : cmd.RadiusY;
                        var centerLocal = cmd.Position2;
                        bool axisAligned = MathF.Abs(cmdTransform.M12) < 1e-5f && MathF.Abs(cmdTransform.M21) < 1e-5f;
                        if (cmd.Brush == null && cmd.Pen != null)
                        {
                            uint eidx = (uint)state.Entities.Count;
                            uint firstSeg = (uint)state.Segments.Count;
                            if (axisAligned)
                            {
                                var center = Vector2.Transform(centerLocal, cmdTransform);
                                float wrx = MathF.Abs(rx * cmdTransform.M11);
                                float wry = MathF.Abs(ry * cmdTransform.M22);
                                state.Segments.Add(SpatialSegment.CreateArc(center, new Vector2(wrx, wry), 0f, MathF.Tau, 0f, eidx, strokeHalf));
                                state.AddSegmentEntity(center - new Vector2(wrx, wry), center + new Vector2(wrx, wry), strokeHalf, entityId, SpatialEntityKind.Arc, firstSeg, 1);
                            }
                            else
                            {
                                const int steps = 24;
                                var prev = Vector2.Transform(centerLocal + new Vector2(rx, 0f), cmdTransform);
                                var bmin = prev;
                                var bmax = prev;
                                for (int s = 1; s <= steps; s++)
                                {
                                    float a = MathF.Tau * (s / (float)steps);
                                    var curr = Vector2.Transform(centerLocal + new Vector2(MathF.Cos(a) * rx, MathF.Sin(a) * ry), cmdTransform);
                                    state.Segments.Add(SpatialSegment.CreateLine(prev, curr, eidx, strokeHalf));
                                    bmin = Vector2.Min(bmin, curr);
                                    bmax = Vector2.Max(bmax, curr);
                                    prev = curr;
                                }
                                state.AddSegmentEntity(bmin, bmax, strokeHalf, entityId, SpatialEntityKind.Arc, firstSeg, steps);
                            }
                        }
                        else
                        {
                            TransformRectBounds(centerLocal - new Vector2(rx, ry), centerLocal + new Vector2(rx, ry), cmdTransform, out var min, out var max);
                            state.AddBoundsEntity(min, max, entityId, axisAligned ? SpatialEntityKind.Ellipse : SpatialEntityKind.Rect);
                        }
                        break;
                    }
                    case RenderCommandType.DrawRect:
                    case RenderCommandType.DrawRoundedRect:
                    {
                        var rmin = new Vector2(cmd.Rect.X, cmd.Rect.Y);
                        var rmax = new Vector2(cmd.Rect.X + cmd.Rect.Width, cmd.Rect.Y + cmd.Rect.Height);
                        TransformRectBounds(rmin, rmax, cmdTransform, out var min, out var max);
                        state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                        break;
                    }
                    case RenderCommandType.FillTriangle:
                    {
                        var p0 = Vector2.Transform(cmd.Position, cmdTransform);
                        var p1 = Vector2.Transform(cmd.Position2, cmdTransform);
                        var p2 = Vector2.Transform(cmd.Position3, cmdTransform);
                        var min = Vector2.Min(p0, Vector2.Min(p1, p2));
                        var max = Vector2.Max(p0, Vector2.Max(p1, p2));
                        state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                        break;
                    }
                    case RenderCommandType.FillQuad:
                    {
                        var p0 = Vector2.Transform(cmd.Position, cmdTransform);
                        var p1 = Vector2.Transform(cmd.Position2, cmdTransform);
                        var p2 = Vector2.Transform(cmd.Position3, cmdTransform);
                        var p3 = Vector2.Transform(cmd.Position4, cmdTransform);
                        var min = Vector2.Min(Vector2.Min(p0, p1), Vector2.Min(p2, p3));
                        var max = Vector2.Max(Vector2.Max(p0, p1), Vector2.Max(p2, p3));
                        state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                        break;
                    }
                    case RenderCommandType.DrawPath:
                    {
                        var path = cmd.GeometryCache?.FillPath ?? cmd.GeometryCache?.StrokePath ?? cmd.Path;
                        if (path != null && (cmd.Brush != null || cmd.Pen != null))
                        {
                            AddPicturePathEntity(path, cmdTransform, cmd.Brush != null, cmd.Pen != null, strokeHalf, entityId, state);
                        }
                        break;
                    }
                    case RenderCommandType.DrawText:
                    {
                        if (!string.IsNullOrEmpty(cmd.Text) && cmd.FontSize > 0f)
                        {
                            float w = MathF.Max(cmd.FontSize, cmd.Text.Length * cmd.FontSize * 0.6f);
                            float h = cmd.FontSize;
                            var textTransform = cmdTransform;
                            if (MathF.Abs(cmd.Rotation) > 1e-5f)
                            {
                                textTransform = Matrix4x4.CreateTranslation(-cmd.Position.X, -cmd.Position.Y, 0f) *
                                                Matrix4x4.CreateRotationZ(cmd.Rotation) *
                                                Matrix4x4.CreateTranslation(cmd.Position.X, cmd.Position.Y, 0f) *
                                                cmdTransform;
                            }
                            TransformRectBounds(cmd.Position, cmd.Position + new Vector2(w, h), textTransform, out var min, out var max);
                            state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                        }
                        break;
                    }
                    case RenderCommandType.DrawGlyphRun:
                    {
                        if (!cmd.Rect.IsEmpty && cmd.Rect.Width > 0f && cmd.Rect.Height > 0f)
                        {
                            var rmin = new Vector2(cmd.Rect.X, cmd.Rect.Y);
                            var rmax = new Vector2(cmd.Rect.X + cmd.Rect.Width, cmd.Rect.Y + cmd.Rect.Height);
                            TransformRectBounds(rmin, rmax, cmdTransform, out var min, out var max);
                            state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                        }
                        else if (cmd.GlyphPositions is { Length: > 0 } glyphPositions)
                        {
                            int start = cmd.GlyphRangeCount > 0 ? cmd.GlyphRangeStart : 0;
                            int gcount = cmd.GlyphRangeCount > 0 ? cmd.GlyphRangeCount : glyphPositions.Length;
                            if (start >= 0 && gcount > 0 && start <= glyphPositions.Length - gcount)
                            {
                                var gmin = glyphPositions[start];
                                var gmax = glyphPositions[start];
                                for (int g = start + 1; g < start + gcount; g++)
                                {
                                    gmin = Vector2.Min(gmin, glyphPositions[g]);
                                    gmax = Vector2.Max(gmax, glyphPositions[g]);
                                }
                                float pad = MathF.Max(1f, cmd.FontSize);
                                TransformRectBounds(gmin, gmax + new Vector2(pad), cmdTransform, out var min, out var max);
                                state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                            }
                        }
                        break;
                    }
                    case RenderCommandType.DrawTexture:
                    {
                        if (cmd.TexturePatches is { Length: > 0 } patches)
                        {
                            for (int p = 0; p < patches.Length; p++)
                            {
                                ref readonly var patch = ref patches[p];
                                if (patch.Destination.IsEmpty || patch.Destination.Width <= 0f || patch.Destination.Height <= 0f)
                                    continue;
                                var placement = patch.HasDestinationTransform
                                    ? new Matrix4x4(patch.DestinationTransform) * cmdTransform
                                    : cmdTransform;
                                var pmin = new Vector2(patch.Destination.X, patch.Destination.Y);
                                var pmax = new Vector2(patch.Destination.X + patch.Destination.Width, patch.Destination.Y + patch.Destination.Height);
                                TransformRectBounds(pmin, pmax, placement, out var min, out var max);
                                state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                            }
                        }
                        else if (cmd.HasTextureDestinationQuad)
                        {
                            var q0 = Vector2.Transform(cmd.TextureDestination0, cmdTransform);
                            var q1 = Vector2.Transform(cmd.TextureDestination1, cmdTransform);
                            var q2 = Vector2.Transform(cmd.TextureDestination2, cmdTransform);
                            var q3 = Vector2.Transform(cmd.TextureDestination3, cmdTransform);
                            var min = Vector2.Min(Vector2.Min(q0, q1), Vector2.Min(q2, q3));
                            var max = Vector2.Max(Vector2.Max(q0, q1), Vector2.Max(q2, q3));
                            state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                        }
                        else if (!cmd.Rect.IsEmpty && cmd.Rect.Width > 0f && cmd.Rect.Height > 0f)
                        {
                            var rmin = new Vector2(cmd.Rect.X, cmd.Rect.Y);
                            var rmax = new Vector2(cmd.Rect.X + cmd.Rect.Width, cmd.Rect.Y + cmd.Rect.Height);
                            TransformRectBounds(rmin, rmax, cmdTransform, out var min, out var max);
                            state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
                        }
                        break;
                    }
                    case RenderCommandType.DrawExtension when cmd.ExtensionId == CompositorBuiltInExtensions.Spline:
                    {
                        ReadOnlySpan<Vector2> ctrlPts = cmd.PointBufferCount > 0
                            ? picture.GetPoints(cmd.PointBufferOffset, cmd.PointBufferCount)
                            : (cmd.PolylinePoints ?? Array.Empty<Vector2>());
                        ReadOnlySpan<double> knots = cmd.DoubleBufferCount > 0
                            ? picture.GetDoubles(cmd.DoubleBufferOffset, cmd.DoubleBufferCount)
                            : (cmd.SplineKnots ?? Array.Empty<double>());
                        ReadOnlySpan<double> weights = cmd.WeightBufferCount > 0
                            ? picture.GetDoubles(cmd.WeightBufferOffset, cmd.WeightBufferCount)
                            : (cmd.SplineWeights ?? Array.Empty<double>());
                        var splinePath = cmd.GeometryCache?.StrokePath ??
                                         SplineGeometry.CreatePath(ctrlPts, knots, weights, cmd.SplineDegree, cmd.IsClosed);
                        AddPicturePathEntity(splinePath, cmdTransform, hasFill: false, hasStroke: true, strokeHalf, entityId, state);
                        break;
                    }
                }
            }
        }
        finally
        {
            while (state.ClipStack.Count > baseClipDepth) state.ClipStack.Pop();
            while (state.OpacityStack.Count > baseOpacityDepth) state.OpacityStack.Pop();
            state.ActiveOpacity = savedOpacity;
            state.ActivePictures.Remove(picture);
        }
    }

    private static void AddPicturePathEntity(
        PathGeometry path,
        Matrix4x4 transform,
        bool hasFill,
        bool hasStroke,
        float strokeHalf,
        uint entityId,
        PictureSpatialBuilderState state)
    {
        if (hasFill)
        {
            if (path.TryGetBounds(out var pmin, out var pmax))
            {
                TransformRectBounds(pmin, pmax, transform, out var min, out var max);
                if (hasStroke)
                {
                    var pad = new Vector2(strokeHalf);
                    min -= pad;
                    max += pad;
                }
                state.AddBoundsEntity(min, max, entityId, SpatialEntityKind.Rect);
            }
            return;
        }

        if (!hasStroke || path.Figures.Count == 0) return;
        uint eidx = (uint)state.Entities.Count;
        uint firstSeg = (uint)state.Segments.Count;
        var bmin = new Vector2(float.MaxValue, float.MaxValue);
        var bmax = new Vector2(float.MinValue, float.MinValue);

        void Expand(Vector2 p)
        {
            bmin = Vector2.Min(bmin, p);
            bmax = Vector2.Max(bmax, p);
        }

        for (int f = 0; f < path.Figures.Count; f++)
        {
            var fig = path.Figures[f];
            var startW = Vector2.Transform(fig.StartPoint, transform);
            var currLocal = fig.StartPoint;
            var currW = startW;
            Expand(currW);

            for (int s = 0; s < fig.Segments.Count; s++)
            {
                switch (fig.Segments[s])
                {
                    case LineSegment line:
                    {
                        var nextW = Vector2.Transform(line.Point, transform);
                        state.Segments.Add(SpatialSegment.CreateLine(currW, nextW, eidx, strokeHalf));
                        Expand(nextW);
                        currLocal = line.Point;
                        currW = nextW;
                        break;
                    }
                    case QuadraticBezierSegment quad:
                    {
                        var c1W = Vector2.Transform(quad.ControlPoint, transform);
                        var nextW = Vector2.Transform(quad.Point, transform);
                        state.Segments.Add(SpatialSegment.CreateQuadraticBezier(currW, c1W, nextW, eidx, strokeHalf));
                        Expand(c1W);
                        Expand(nextW);
                        currLocal = quad.Point;
                        currW = nextW;
                        break;
                    }
                    case RationalQuadraticBezierSegment rquad:
                    {
                        var c1W = Vector2.Transform(rquad.ControlPoint, transform);
                        var nextW = Vector2.Transform(rquad.Point, transform);
                        state.Segments.Add(SpatialSegment.CreateQuadraticBezier(currW, c1W, nextW, eidx, strokeHalf));
                        Expand(c1W);
                        Expand(nextW);
                        currLocal = rquad.Point;
                        currW = nextW;
                        break;
                    }
                    case CubicBezierSegment cubic:
                    {
                        var c1W = Vector2.Transform(cubic.ControlPoint1, transform);
                        var c2W = Vector2.Transform(cubic.ControlPoint2, transform);
                        var nextW = Vector2.Transform(cubic.Point, transform);
                        state.Segments.Add(SpatialSegment.CreateCubicBezier(currW, c1W, c2W, nextW, eidx, strokeHalf));
                        Expand(c1W);
                        Expand(c2W);
                        Expand(nextW);
                        currLocal = cubic.Point;
                        currW = nextW;
                        break;
                    }
                    case RationalCubicBezierSegment rcubic:
                    {
                        var c1W = Vector2.Transform(rcubic.ControlPoint1, transform);
                        var c2W = Vector2.Transform(rcubic.ControlPoint2, transform);
                        var nextW = Vector2.Transform(rcubic.Point, transform);
                        state.Segments.Add(SpatialSegment.CreateCubicBezier(currW, c1W, c2W, nextW, eidx, strokeHalf));
                        Expand(c1W);
                        Expand(c2W);
                        Expand(nextW);
                        currLocal = rcubic.Point;
                        currW = nextW;
                        break;
                    }
                    case ArcSegment arc:
                    {
                        if (ArcSegmentGeometry.TryGetArcCenter(
                                currLocal,
                                arc.Point,
                                arc.Size,
                                arc.RotationAngle,
                                arc.IsLargeArc,
                                arc.SweepDirection,
                                out var center,
                                out float startAngle,
                                out float deltaAngle,
                                out float radiusX,
                                out float radiusY))
                        {
                            const int arcSteps = 16;
                            float phi = arc.RotationAngle * MathF.PI / 180f;
                            float cosPhi = MathF.Cos(phi);
                            float sinPhi = MathF.Sin(phi);
                            var prevW = currW;
                            for (int step = 1; step <= arcSteps; step++)
                            {
                                float ang = startAngle + deltaAngle * (step / (float)arcSteps);
                                float lx = MathF.Cos(ang) * radiusX;
                                float ly = MathF.Sin(ang) * radiusY;
                                var localPt = step == arcSteps
                                    ? arc.Point
                                    : center + new Vector2(lx * cosPhi - ly * sinPhi, lx * sinPhi + ly * cosPhi);
                                var ptW = Vector2.Transform(localPt, transform);
                                state.Segments.Add(SpatialSegment.CreateLine(prevW, ptW, eidx, strokeHalf));
                                Expand(ptW);
                                prevW = ptW;
                            }
                            currLocal = arc.Point;
                            currW = prevW;
                        }
                        else
                        {
                            var nextW = Vector2.Transform(arc.Point, transform);
                            state.Segments.Add(SpatialSegment.CreateLine(currW, nextW, eidx, strokeHalf));
                            Expand(nextW);
                            currLocal = arc.Point;
                            currW = nextW;
                        }
                        break;
                    }
                }
            }

            if (fig.IsClosed && Vector2.DistanceSquared(currW, startW) > 1e-8f)
            {
                state.Segments.Add(SpatialSegment.CreateLine(currW, startW, eidx, strokeHalf));
            }
        }

        uint segCount = (uint)state.Segments.Count - firstSeg;
        if (segCount > 0)
        {
            state.AddSegmentEntity(bmin, bmax, strokeHalf, entityId, SpatialEntityKind.Polyline, firstSeg, segCount);
        }
    }

    private static Matrix4x4 ComposePictureCommandTransform(in RenderCommand cmd, Matrix4x4 parentTransform)
    {
        Matrix4x4 result = parentTransform;
        if (cmd.UseGpuTransforms && cmd.CameraView != default)
        {
            result = cmd.CameraView * result;
        }
        if (cmd.Transform != default)
        {
            result = cmd.Transform * result;
        }
        return result;
    }

    private static bool IsFinitePictureTransform(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42);

    private static float PictureTransformMaxScale(Matrix4x4 m)
    {
        float frob2 = m.M11 * m.M11 + m.M12 * m.M12 + m.M21 * m.M21 + m.M22 * m.M22;
        float det = m.M11 * m.M22 - m.M12 * m.M21;
        float disc = MathF.Max(0f, frob2 * frob2 - 4f * det * det);
        return MathF.Max(MathF.Sqrt(MathF.Max(0f, 0.5f * (frob2 + MathF.Sqrt(disc)))), 1e-6f);
    }

    private static void TransformRectBounds(Vector2 min, Vector2 max, Matrix4x4 transform, out Vector2 outMin, out Vector2 outMax)
    {
        var p0 = Vector2.Transform(min, transform);
        var p1 = Vector2.Transform(new Vector2(max.X, min.Y), transform);
        var p2 = Vector2.Transform(max, transform);
        var p3 = Vector2.Transform(new Vector2(min.X, max.Y), transform);
        outMin = Vector2.Min(Vector2.Min(p0, p1), Vector2.Min(p2, p3));
        outMax = Vector2.Max(Vector2.Max(p0, p1), Vector2.Max(p2, p3));
    }

    private static void PushClipBounds(PictureSpatialBuilderState state, Vector2 min, Vector2 max)
    {
        if (state.ClipStack.Count > 0)
        {
            var prev = state.ClipStack.Peek();
            if (prev.IsEmpty)
            {
                state.ClipStack.Push(PictureClipBounds.Empty);
                return;
            }
            min = Vector2.Max(min, prev.Min);
            max = Vector2.Min(max, prev.Max);
        }
        state.ClipStack.Push(new PictureClipBounds(min, max));
    }
    
    public void UpdateTextBuffer(GlyphInstance[] textVertices)
    {
        UpdateTextBuffer((ReadOnlySpan<GlyphInstance>)textVertices);
    }

    public void UpdateTextBuffer(ReadOnlySpan<GlyphInstance> textVertices)
    {
        if (_context == null) return;
        int textVertexCount = textVertices.Length;
        if (textVertexCount > 0)
        {
            uint requiredBytes = checked((uint)textVertexCount * (uint)Marshal.SizeOf<GlyphInstance>());
            if (_textVertexBufferBack == null || _textVertexBufferBack.Size < requiredBytes)
            {
                _textVertexBufferBack?.Dispose();
                _textVertexBufferBack = new GpuBuffer(_context, requiredBytes, BufferUsage.Vertex | BufferUsage.CopyDst, "Static DXF Text Vertex Back Buffer");
            }
            _textVertexBufferBack.Write(textVertices);
            
            // Swap front and back buffer references
            var tempVertexBuffer = TextVertexBuffer;
            TextVertexBuffer = _textVertexBufferBack;
            _textVertexBufferBack = tempVertexBuffer;

            TextIndexCount = (uint)textVertexCount;
        }
        else
        {
            TextIndexCount = 0;
        }
        
        for (int i = 0; i < DrawCalls.Length; i++)
        {
            if (DrawCalls[i].Type == Compositor.DrawCallType.Text)
            {
                var dc = DrawCalls[i];
                dc.IndexCount = TextIndexCount;
                DrawCalls[i] = dc;
            }
        }
    }
    
    public void InitializeBindGroups(
        BindGroupLayout* layout,
        BindGroupLayout* layoutOffscreen,
        BindGroupLayout* textLayout,
        BindGroupLayout* textLayoutOffscreen,
        BindGroupLayout* retainedGlyphLayout)
    {
        if (_context == null || UniformBuffer == null) return;
        
        // Vector bindings
        var uBufferEntryVector = new BindGroupEntry
        {
            Binding = 0,
            Buffer = UniformBuffer.BufferPtr,
            Offset = 0,
            Size = UniformBuffer.Size
        };

        var brushesEntry = new BindGroupEntry
        {
            Binding = 1,
            Buffer = BrushesBuffer!.BufferPtr,
            Offset = 0,
            Size = BrushesBuffer.Size
        };

        var gradientStopsEntry = new BindGroupEntry
        {
            Binding = 2,
            Buffer = GradientStopsBuffer!.BufferPtr,
            Offset = 0,
            Size = GradientStopsBuffer.Size
        };

        var vectorEntries = stackalloc BindGroupEntry[3];
        vectorEntries[0] = uBufferEntryVector;
        vectorEntries[1] = brushesEntry;
        vectorEntries[2] = gradientStopsEntry;

        var uDescVector = new BindGroupDescriptor
        {
            Layout = layout,
            EntryCount = 3,
            Entries = vectorEntries
        };
        UniformBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &uDescVector);

        var uDescVectorOffscreen = new BindGroupDescriptor
        {
            Layout = layoutOffscreen,
            EntryCount = 3,
            Entries = vectorEntries
        };
        UniformBindGroupOffscreen = _context.Api.DeviceCreateBindGroup(_context.Device, &uDescVectorOffscreen);

        var uDescText = new BindGroupDescriptor
        {
            Layout = textLayout,
            EntryCount = 3,
            Entries = vectorEntries
        };
        TextUniformBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &uDescText);

        var uDescTextOffscreen = new BindGroupDescriptor
        {
            Layout = textLayoutOffscreen,
            EntryCount = 3,
            Entries = vectorEntries
        };
        TextUniformBindGroupOffscreen = _context.Api.DeviceCreateBindGroup(_context.Device, &uDescTextOffscreen);

        if (RetainedGlyphRecordBuffer != null &&
            RetainedGlyphSegmentBuffer != null &&
            RetainedGlyphInstanceBuffer != null)
        {
            var retainedEntries = stackalloc BindGroupEntry[4];
            retainedEntries[0] = uBufferEntryVector;
            retainedEntries[1] = new BindGroupEntry
            {
                Binding = 1,
                Buffer = RetainedGlyphRecordBuffer.BufferPtr,
                Offset = 0,
                Size = RetainedGlyphRecordBuffer.Size
            };
            retainedEntries[2] = new BindGroupEntry
            {
                Binding = 2,
                Buffer = RetainedGlyphSegmentBuffer.BufferPtr,
                Offset = 0,
                Size = RetainedGlyphSegmentBuffer.Size
            };
            retainedEntries[3] = new BindGroupEntry
            {
                Binding = 3,
                Buffer = RetainedGlyphInstanceBuffer.BufferPtr,
                Offset = 0,
                Size = RetainedGlyphInstanceBuffer.Size
            };
            var retainedDescriptor = new BindGroupDescriptor
            {
                Layout = retainedGlyphLayout,
                EntryCount = 4,
                Entries = retainedEntries
            };
            RetainedGlyphBindGroup = _context.Api.DeviceCreateBindGroup(_context.Device, &retainedDescriptor);
        }
    }
    
    public void UpdateViewport(Matrix4x4 projection, float zoom, Vector2 pan, Vector2 center, Vector2 screenCenter)
    {
        // Static DXF vertices are recorded in control-local screen coordinates at
        // zoom 1. Retain only the camera transform here. The compositor composes
        // visual placement and the target projection immediately before drawing.
        _explicitModelToScreen = new Matrix4x4(
            zoom, 0, 0, 0,
            0, zoom, 0, 0,
            0, 0, 1, 0,
            -screenCenter.X * zoom + screenCenter.X + pan.X, -screenCenter.Y * zoom + screenCenter.Y + pan.Y, 0, 1
        );
        _hasExplicitViewport = true;
    }

    internal void PrepareViewport(
        Matrix4x4 projection,
        Matrix4x4 placementTransform,
        Vector2 canvasSize,
        float dpiScale)
    {
        var modelToScreen = _hasExplicitViewport
            ? _explicitModelToScreen * placementTransform
            : placementTransform;
        WriteViewportUniforms(projection, modelToScreen, canvasSize, dpiScale);
    }

    internal RenderLease AcquireRenderLease()
    {
        if (Volatile.Read(ref _disposeState) != 0)
        {
            return default;
        }

        Interlocked.Increment(ref _activeRenderCount);
        if (Volatile.Read(ref _disposeState) == 0)
        {
            return new RenderLease(this);
        }

        ReleaseRenderLease();
        return default;
    }

    private void ReleaseRenderLease()
    {
        if (Interlocked.Decrement(ref _activeRenderCount) == 0 &&
            Volatile.Read(ref _disposeState) == 1)
        {
            ReleaseResources();
        }
    }

    private void WriteViewportUniforms(Matrix4x4 projection, Matrix4x4 modelToScreen, Vector2 canvasSize, float dpiScale)
    {
        if (UniformBuffer == null) return;

        if (!TransformMetrics.TryGetStrokeScales(
                modelToScreen,
                out var maximumStrokeScale,
                out var minimumStrokeScale))
        {
            maximumStrokeScale = 0f;
            minimumStrokeScale = 0f;
        }

        var uniformsData = new GpuUniforms
        {
            Projection = projection,
            Mvp = modelToScreen,
            View = Matrix4x4.Identity,
            CanvasSize = canvasSize,
            DpiScale = dpiScale,
            // GpuUniforms is a fixed 224-byte ABI shared by vector, text, and
            // texture pipelines. Pad1 is otherwise unused and lets static
            // vector draws cache the affine basis' maximum/minimum singular
            // values once per viewport update. Conformal strokes use the
            // scalar fast path; other invertible transforms retain exact local
            // outlines without recomputing these metrics for every vertex.
            Pad1 = new Vector2(maximumStrokeScale, minimumStrokeScale)
        };

        UniformBuffer.WriteSingle(uniformsData);
    }

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref _disposeState, 1, 0) != 0) return;

        try
        {
            Disposed?.Invoke(this);
        }
        finally
        {
            if (Volatile.Read(ref _activeRenderCount) == 0)
            {
                ReleaseResources();
            }

            GC.SuppressFinalize(this);
        }
    }

    private void ReleaseResources()
    {
        if (Interlocked.CompareExchange(ref _disposeState, 2, 1) != 1) return;

        GpuSpatialIndex? spatialToDispose = null;
        lock (_spatialIndexLock)
        {
            if (_ownsSpatialIndex)
            {
                spatialToDispose = _spatialIndex;
            }
            _spatialIndex = null;
            _ownsSpatialIndex = false;
        }
        spatialToDispose?.Dispose();

        NativeSourcePicture?.Dispose();
        if (_context == null)
        {
            var extensionStateEnumerator = _extensionStates.Values.GetEnumerator();
            while (extensionStateEnumerator.MoveNext())
            {
                if (extensionStateEnumerator.Current is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            _extensionStates.Clear();
            return;
        }

        lock (_context.RenderLock)
        {
            VertexBuffer?.Dispose();
            IndexBuffer?.Dispose();
            TextVertexBuffer?.Dispose();
            _textVertexBufferBack?.Dispose();
            RetainedGlyphRecordBuffer?.Dispose();
            RetainedGlyphSegmentBuffer?.Dispose();
            RetainedGlyphInstanceBuffer?.Dispose();
            BrushesBuffer?.Dispose();
            GradientStopsBuffer?.Dispose();
            UniformBuffer?.Dispose();
            
            var extensionStateEnumerator = _extensionStates.Values.GetEnumerator();
            while (extensionStateEnumerator.MoveNext())
            {
                var state = extensionStateEnumerator.Current;
                if (state is IDisposable disposable)
                {
                    disposable.Dispose();
                }
            }
            _extensionStates.Clear();
            
            if (!_context.IsDisposed)
            {
                if (UniformBindGroup != null) _context.Api.BindGroupRelease(UniformBindGroup);
                if (UniformBindGroupOffscreen != null) _context.Api.BindGroupRelease(UniformBindGroupOffscreen);
                if (TextUniformBindGroup != null) _context.Api.BindGroupRelease(TextUniformBindGroup);
                if (TextUniformBindGroupOffscreen != null) _context.Api.BindGroupRelease(TextUniformBindGroupOffscreen);
                if (RetainedGlyphBindGroup != null) _context.Api.BindGroupRelease(RetainedGlyphBindGroup);
            }
        }
    }
}
