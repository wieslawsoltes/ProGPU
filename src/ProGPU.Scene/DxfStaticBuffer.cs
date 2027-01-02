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
        return Matrix3x2.Invert(modelToScreen, out inverseCamera);
    }

    public bool HitTestPoint(
        Vector2 point,
        out SpatialHitResult hit,
        float pickTolerance = 0f,
        uint filterMask = 0,
        bool useViewportInverse = false)
    {
        var index = EnsureSpatialIndex();
        if (index == null)
        {
            hit = SpatialHitResult.Miss;
            return false;
        }
        Matrix3x2? inv = ResolveViewportInverse(useViewportInverse);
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
        if (index == null)
        {
            results.Clear();
            return 0;
        }
        Matrix3x2? inv = ResolveViewportInverse(useViewportInverse);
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
        if (index == null)
        {
            for (int i = 0; i < points.Length && i < results.Length; i++)
            {
                results[i] = SpatialHitResult.Miss;
            }
            return;
        }
        Matrix3x2? inv = ResolveViewportInverse(useViewportInverse);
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
        if (index == null)
        {
            results.Clear();
            return 0;
        }
        Matrix3x2? inv = ResolveViewportInverse(useViewportInverse);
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
        if (index == null)
        {
            nearestHit = SpatialHitResult.Miss;
            return false;
        }
        Matrix3x2? inv = ResolveViewportInverse(useViewportInverse);
        return index.QueryRadiusSnap(point, radius, out nearestHit, filterMask, inv);
    }

    private Matrix3x2? ResolveViewportInverse(bool useViewportInverse)
    {
        if (!useViewportInverse) return null;
        return TryGetInverseViewportTransform(out var inv) ? inv : null;
    }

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

    private static GpuSpatialIndex BuildSpatialIndexFromPicture(GpuPicture picture, WgpuContext? context)
    {
        int count = picture.CommandCount;
        var entities = new List<SpatialEntity>(count);
        var spans = new List<SpatialEntitySpan>(count);
        var segments = new List<SpatialSegment>(count);
        uint nextId = 1;

        for (int i = 0; i < count; i++)
        {
            RenderCommand cmd = picture.GetCommand(i);
            uint entityId = cmd.HitTestId != 0 ? (uint)cmd.HitTestId : nextId++;
            uint zOrder = (uint)i;
            float strokeHalf = cmd.Pen != null ? MathF.Max(0.5f, cmd.Pen.Thickness * 0.5f) : 0.5f;

            switch (cmd.Type)
            {
                case RenderCommandType.DrawLine:
                {
                    uint eidx = (uint)entities.Count;
                    uint firstSeg = (uint)segments.Count;
                    segments.Add(SpatialSegment.CreateLine(cmd.Position, cmd.Position2, eidx, strokeHalf));
                    var min = Vector2.Min(cmd.Position, cmd.Position2) - new Vector2(strokeHalf);
                    var max = Vector2.Max(cmd.Position, cmd.Position2) + new Vector2(strokeHalf);
                    entities.Add(new SpatialEntity(min, max, entityId, 0, zOrder, SpatialEntityKind.Line, SpatialEntityFlags.HasSegments));
                    spans.Add(new SpatialEntitySpan(firstSeg, 1, strokeHalf));
                    break;
                }
                case RenderCommandType.DrawCubicBezier:
                {
                    uint eidx = (uint)entities.Count;
                    uint firstSeg = (uint)segments.Count;
                    segments.Add(SpatialSegment.CreateCubicBezier(cmd.Position, cmd.Position2, cmd.Position3, cmd.Position4, eidx, strokeHalf));
                    var min = Vector2.Min(Vector2.Min(cmd.Position, cmd.Position2), Vector2.Min(cmd.Position3, cmd.Position4)) - new Vector2(strokeHalf);
                    var max = Vector2.Max(Vector2.Max(cmd.Position, cmd.Position2), Vector2.Max(cmd.Position3, cmd.Position4)) + new Vector2(strokeHalf);
                    entities.Add(new SpatialEntity(min, max, entityId, 0, zOrder, SpatialEntityKind.CubicBezier, SpatialEntityFlags.HasSegments));
                    spans.Add(new SpatialEntitySpan(firstSeg, 1, strokeHalf));
                    break;
                }
                case RenderCommandType.DrawBezier:
                {
                    uint eidx = (uint)entities.Count;
                    uint firstSeg = (uint)segments.Count;
                    segments.Add(SpatialSegment.CreateQuadraticBezier(cmd.Position, cmd.Position2, cmd.Position3, eidx, strokeHalf));
                    var min = Vector2.Min(cmd.Position, Vector2.Min(cmd.Position2, cmd.Position3)) - new Vector2(strokeHalf);
                    var max = Vector2.Max(cmd.Position, Vector2.Max(cmd.Position2, cmd.Position3)) + new Vector2(strokeHalf);
                    entities.Add(new SpatialEntity(min, max, entityId, 0, zOrder, SpatialEntityKind.CubicBezier, SpatialEntityFlags.HasSegments));
                    spans.Add(new SpatialEntitySpan(firstSeg, 1, strokeHalf));
                    break;
                }
                case RenderCommandType.DrawCircle:
                case RenderCommandType.DrawEllipse:
                {
                    float rx = cmd.RadiusX;
                    float ry = cmd.Type == RenderCommandType.DrawCircle ? cmd.RadiusX : cmd.RadiusY;
                    var center = cmd.Position2;
                    var min = center - new Vector2(rx, ry);
                    var max = center + new Vector2(rx, ry);
                    if (cmd.Brush == null && cmd.Pen != null)
                    {
                        uint eidx = (uint)entities.Count;
                        uint firstSeg = (uint)segments.Count;
                        segments.Add(SpatialSegment.CreateArc(center, new Vector2(rx, ry), 0f, MathF.Tau, 0f, eidx, strokeHalf));
                        entities.Add(new SpatialEntity(min - new Vector2(strokeHalf), max + new Vector2(strokeHalf), entityId, 0, zOrder, SpatialEntityKind.Arc, SpatialEntityFlags.HasSegments));
                        spans.Add(new SpatialEntitySpan(firstSeg, 1, strokeHalf));
                    }
                    else
                    {
                        entities.Add(new SpatialEntity(min, max, entityId, 0, zOrder, SpatialEntityKind.Ellipse));
                        spans.Add(SpatialEntitySpan.Empty);
                    }
                    break;
                }
                case RenderCommandType.DrawRect:
                case RenderCommandType.DrawRoundedRect:
                {
                    var min = new Vector2(cmd.Rect.X, cmd.Rect.Y);
                    var max = new Vector2(cmd.Rect.X + cmd.Rect.Width, cmd.Rect.Y + cmd.Rect.Height);
                    entities.Add(new SpatialEntity(min, max, entityId, 0, zOrder, SpatialEntityKind.Rect));
                    spans.Add(SpatialEntitySpan.Empty);
                    break;
                }
            }
        }

        var index = new GpuSpatialIndex(context);
        index.UploadEntities(
            CollectionsMarshal.AsSpan(entities),
            CollectionsMarshal.AsSpan(spans),
            CollectionsMarshal.AsSpan(segments));
        index.BuildOrRefit(refitOnly: false, enableTiledGrid: true);
        return index;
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
