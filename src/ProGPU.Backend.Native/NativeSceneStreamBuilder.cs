using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace ProGPU.Backend.Native;

/// <summary>
/// Builds one deterministic, pointer-free native semantic scene stream into a
/// caller-owned buffer without managed allocation.
/// </summary>
/// <remarks>
/// Resource and command ids must be nonzero and strictly increasing. The
/// resource table is therefore canonical while command-table order remains
/// the display-list order chosen by the caller. A successful build requires a
/// balanced save/layer stack. The returned bytes must remain immutable while
/// they are passed to <see cref="NativeCompositor.UpdateScene"/>.
/// </remarks>
public ref struct NativeSceneStreamBuilder
{
    private const int HeaderSize = 80;
    private const int CommandSize = 64;
    private const int ResourceSize = 48;

    private Span<byte> _destination;
    private readonly int _commandCapacity;
    private readonly int _resourceCapacity;
    private readonly int _commandOffset;
    private readonly int _resourceOffset;
    private readonly int _arenaOffset;
    private readonly ulong _sceneId;
    private readonly ulong _generation;
    private int _commandCount;
    private int _resourceCount;
    private int _arenaSize;
    private int _stackDepth;
    private ulong _layerStackBits;
    private int _materializedLayerDepth;
    private ulong _materializedLayerStackBits;
    private ulong _lastCommandId;
    private ulong _lastResourceId;
    private bool _built;

    public static int GetRequiredBufferSize(
        int commandCapacity,
        int resourceCapacity,
        int arenaCapacity)
    {
        if (commandCapacity < 0 ||
            (uint)commandCapacity > NativeMethods.SceneMaximumCommands)
        {
            throw new ArgumentOutOfRangeException(nameof(commandCapacity));
        }
        if (resourceCapacity < 0 ||
            (uint)resourceCapacity > NativeMethods.SceneMaximumResources)
        {
            throw new ArgumentOutOfRangeException(nameof(resourceCapacity));
        }
        if (arenaCapacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(arenaCapacity));
        }
        long resourceOffset = Align8(
            HeaderSize + checked((long)commandCapacity * CommandSize));
        long arenaOffset = Align8(
            resourceOffset + checked((long)resourceCapacity * ResourceSize));
        long total = checked(arenaOffset + arenaCapacity);
        if (total > NativeMethods.SceneMaximumStreamBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(arenaCapacity));
        }
        return checked((int)total);
    }

    public NativeSceneStreamBuilder(
        Span<byte> destination,
        ulong sceneId,
        ulong generation,
        int commandCapacity,
        int resourceCapacity)
    {
        if (!BitConverter.IsLittleEndian)
        {
            throw new PlatformNotSupportedException(
                "Native semantic scene streams require a little-endian host.");
        }
        if (sceneId == 0U)
        {
            throw new ArgumentOutOfRangeException(nameof(sceneId));
        }
        if (generation == 0U)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }
        if (commandCapacity < 0 ||
            (uint)commandCapacity > NativeMethods.SceneMaximumCommands)
        {
            throw new ArgumentOutOfRangeException(nameof(commandCapacity));
        }
        if (resourceCapacity < 0 ||
            (uint)resourceCapacity > NativeMethods.SceneMaximumResources)
        {
            throw new ArgumentOutOfRangeException(nameof(resourceCapacity));
        }
        if ((uint)destination.Length > NativeMethods.SceneMaximumStreamBytes)
        {
            throw new ArgumentOutOfRangeException(nameof(destination));
        }

        int minimumSize = GetRequiredBufferSize(
            commandCapacity,
            resourceCapacity,
            arenaCapacity: 0);
        long resourceOffset = Align8(
            HeaderSize + checked((long)commandCapacity * CommandSize));
        long arenaOffset = minimumSize;
        if (arenaOffset > destination.Length)
        {
            throw new ArgumentException(
                "The destination cannot hold the reserved scene tables.",
                nameof(destination));
        }

        _destination = destination;
        _destination.Clear();
        _commandCapacity = commandCapacity;
        _resourceCapacity = resourceCapacity;
        _commandOffset = HeaderSize;
        _resourceOffset = checked((int)resourceOffset);
        _arenaOffset = checked((int)arenaOffset);
        _sceneId = sceneId;
        _generation = generation;
        _commandCount = 0;
        _resourceCount = 0;
        _arenaSize = 0;
        _stackDepth = 0;
        _layerStackBits = 0U;
        _materializedLayerDepth = 0;
        _materializedLayerStackBits = 0U;
        _lastCommandId = 0U;
        _lastResourceId = 0U;
        _built = false;
    }

    public readonly int CommandCount => _commandCount;

    public readonly int ResourceCount => _resourceCount;

    public readonly int BytesWritten => _built
        ? _arenaOffset + _arenaSize
        : 0;

    public bool TryAddResource(
        NativeSceneResourceKind kind,
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<byte> payload,
        out uint resourceIndex,
        scoped ReadOnlySpan<byte> auxiliary = default,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResourceCore(
            kind,
            resourceId,
            generation,
            payload,
            out resourceIndex,
            auxiliary,
            flags,
            allowPictureImage: false);

    private bool TryAddResourceCore(
        NativeSceneResourceKind kind,
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<byte> payload,
        out uint resourceIndex,
        scoped ReadOnlySpan<byte> auxiliary,
        NativeSceneRecordFlags flags,
        bool allowPictureImage)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        NativeSceneRecordFlags allowedImageFlags =
            NativeSceneRecordFlags.ExternalImage |
            NativeSceneRecordFlags.Bgra8Image |
            NativeSceneRecordFlags.R8Image |
            (allowPictureImage ? NativeSceneRecordFlags.PictureImage : NativeSceneRecordFlags.None);
        NativeSceneRecordFlags imageFormatFlags = flags & (
            NativeSceneRecordFlags.ExternalImage |
            NativeSceneRecordFlags.Bgra8Image |
            NativeSceneRecordFlags.R8Image |
            NativeSceneRecordFlags.PictureImage);
        if (_built || _resourceCount == _resourceCapacity ||
            !IsKnownResource(kind) || resourceId == 0U ||
            resourceId <= _lastResourceId || generation == 0U ||
            (payload.IsEmpty &&
                (flags & NativeSceneRecordFlags.ExternalImage) == 0) ||
            (flags & ~(NativeSceneRecordFlags.Required |
                (kind == NativeSceneResourceKind.GlyphRun
                    ? NativeSceneRecordFlags.ColorGlyphBitmaps |
                      NativeSceneRecordFlags.GlyphOutlineKeys
                    : NativeSceneRecordFlags.None) |
                (kind == NativeSceneResourceKind.Image
                    ? allowedImageFlags
                    : NativeSceneRecordFlags.None))) != 0 ||
            BitOperations.PopCount((uint)imageFormatFlags) > 1 ||
            ((flags & NativeSceneRecordFlags.ExternalImage) != 0 &&
                (kind != NativeSceneResourceKind.Image ||
                    !payload.IsEmpty || !auxiliary.IsEmpty)))
        {
            return false;
        }
        int originalArenaSize = _arenaSize;
        if (!TryWriteArena(payload, out uint payloadOffset) ||
            !TryWriteArena(auxiliary, out uint auxiliaryOffset))
        {
            _arenaSize = originalArenaSize;
            return false;
        }

        var resource = new NativeMethods.SceneResource
        {
            StructSize = ResourceSize,
            Kind = kind,
            Flags = flags,
            ResourceId = resourceId,
            Generation = generation,
            PayloadOffset = payloadOffset,
            PayloadSize = (uint)payload.Length,
            AuxiliaryOffset = auxiliaryOffset,
            AuxiliarySize = (uint)auxiliary.Length
        };
        Write(
            _resourceOffset + _resourceCount * ResourceSize,
            resource);
        resourceIndex = (uint)_resourceCount++;
        _lastResourceId = resourceId;
        return true;
    }

    public bool TryAddAnalyticResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeAnalyticPrimitive> primitives,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.AnalyticBatch,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(primitives),
            out resourceIndex,
            flags: flags);

    public bool TryAddGeometryResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeGeometryPrimitive> primitives,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.GeometryBatch,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(primitives),
            out resourceIndex,
            flags: flags);

    public bool TryAddPointBatchResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeScenePointBatch> batches,
        scoped ReadOnlySpan<Vector2> points,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (batches.IsEmpty || points.IsEmpty ||
            (uint)batches.Length > NativeMethods.SceneMaximumDrawBrushIndices)
        {
            return false;
        }
        foreach (ref readonly Vector2 point in points)
        {
            if (!IsFinite(point))
            {
                return false;
            }
        }
        const NativePointBatchFlags allowedFlags =
            NativePointBatchFlags.EdgeAliased |
            NativePointBatchFlags.Round |
            NativePointBatchFlags.Hairline |
            NativePointBatchFlags.FixedDeviceRadius;
        foreach (ref readonly NativeScenePointBatch batch in batches)
        {
            if (batch.StructSize != Unsafe.SizeOf<NativeScenePointBatch>() ||
                (batch.Flags & ~allowedFlags) != 0 ||
                batch.PointCount == 0U ||
                batch.PointOffset > (uint)points.Length ||
                batch.PointCount > (uint)points.Length - batch.PointOffset ||
                !float.IsFinite(batch.Radius) || batch.Radius <= 0f ||
                !batch.HasCanonicalReservedField || !IsFinite(batch.Color) ||
                !IsFinite(batch.Transform) ||
                ((batch.Flags & NativePointBatchFlags.Hairline) != 0 &&
                    (batch.Radius != 0.5f ||
                        (batch.Flags &
                            NativePointBatchFlags.FixedDeviceRadius) != 0)))
            {
                return false;
            }
        }
        return TryAddResource(
            NativeSceneResourceKind.PointBatch,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(batches),
            out resourceIndex,
            MemoryMarshal.AsBytes(points),
            flags);
    }

    public bool TryAddVertexMeshResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneVertexMesh> meshes,
        scoped ReadOnlySpan<NativeSceneMeshVertex> vertices,
        scoped ReadOnlySpan<ushort> indices,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (_built || _resourceCount == _resourceCapacity ||
            resourceId == 0U || resourceId <= _lastResourceId ||
            generation == 0U || flags != NativeSceneRecordFlags.Required ||
            meshes.IsEmpty || vertices.IsEmpty ||
            (uint)meshes.Length > NativeMethods.SceneMaximumDrawBrushIndices)
        {
            return false;
        }
        foreach (ref readonly NativeSceneMeshVertex vertex in vertices)
        {
            if (!IsFinite(vertex.Position) ||
                !IsFinite(vertex.TextureCoordinate) ||
                !IsFinite(vertex.Color))
            {
                return false;
            }
        }
        uint expectedVertexOffset = 0U;
        uint expectedIndexOffset = 0U;
        foreach (ref readonly NativeSceneVertexMesh mesh in meshes)
        {
            if (mesh.StructSize != Unsafe.SizeOf<NativeSceneVertexMesh>() ||
                (mesh.Flags & ~NativeVertexMeshFlags.EdgeAliased) != 0 ||
                (uint)mesh.Topology >
                    (uint)NativeVertexMeshTopology.TriangleFan ||
                (uint)mesh.ColorBlendMode >
                    (uint)NativeVertexColorBlendMode.Luminosity ||
                mesh.VertexCount == 0U ||
                mesh.VertexOffset != expectedVertexOffset ||
                mesh.VertexOffset > (uint)vertices.Length ||
                mesh.VertexCount >
                    (uint)vertices.Length - mesh.VertexOffset ||
                mesh.IndexOffset != expectedIndexOffset ||
                mesh.IndexOffset > (uint)indices.Length ||
                mesh.IndexCount > (uint)indices.Length - mesh.IndexOffset ||
                !IsFinite(mesh.Transform) ||
                !mesh.HasCanonicalReservedFields)
            {
                return false;
            }
            expectedVertexOffset = checked(
                expectedVertexOffset + mesh.VertexCount);
            expectedIndexOffset = checked(
                expectedIndexOffset + mesh.IndexCount);
        }
        if (expectedVertexOffset != (uint)vertices.Length ||
            expectedIndexOffset != (uint)indices.Length)
        {
            return false;
        }

        int originalArenaSize = _arenaSize;
        ReadOnlySpan<byte> payload = MemoryMarshal.AsBytes(meshes);
        ReadOnlySpan<byte> vertexBytes = MemoryMarshal.AsBytes(vertices);
        ReadOnlySpan<byte> indexBytes = MemoryMarshal.AsBytes(indices);
        if (!TryWriteArena(payload, out uint payloadOffset) ||
            !TryWriteArena(vertexBytes, out uint auxiliaryOffset) ||
            (!indexBytes.IsEmpty &&
                (!TryWriteArena(indexBytes, out uint indexOffset) ||
                    indexOffset != auxiliaryOffset + (uint)vertexBytes.Length)))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        var resource = new NativeMethods.SceneResource
        {
            StructSize = ResourceSize,
            Kind = NativeSceneResourceKind.VertexMesh,
            Flags = flags,
            ResourceId = resourceId,
            Generation = generation,
            PayloadOffset = payloadOffset,
            PayloadSize = (uint)payload.Length,
            AuxiliaryOffset = auxiliaryOffset,
            AuxiliarySize = checked((uint)(vertexBytes.Length + indexBytes.Length))
        };
        Write(_resourceOffset + _resourceCount * ResourceSize, resource);
        resourceIndex = (uint)_resourceCount++;
        _lastResourceId = resourceId;
        return true;
    }

    /// <summary>
    /// Adds connected polyline or NURBS stroke records followed by one packed
    /// point array and one packed double array (knots, weights, and dashes).
    /// Every retained range is canonical and contiguous within this resource.
    /// </summary>
    public bool TryAddStrokeResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneStroke> strokes,
        scoped ReadOnlySpan<Vector2> points,
        scoped ReadOnlySpan<double> doubles,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (_built || _resourceCount == _resourceCapacity ||
            resourceId == 0U || resourceId <= _lastResourceId ||
            generation == 0U || flags != NativeSceneRecordFlags.Required ||
            strokes.IsEmpty || points.IsEmpty ||
            (uint)strokes.Length > NativeMethods.SceneMaximumDrawBrushIndices)
        {
            return false;
        }
        foreach (ref readonly Vector2 point in points)
        {
            if (!IsFinite(point))
                return false;
        }
        foreach (double value in doubles)
        {
            if (!double.IsFinite(value))
                return false;
        }

        const NativePolylineFlags allowedFlags =
            NativePolylineFlags.EdgeAliased |
            NativePolylineFlags.Hairline |
            NativePolylineFlags.FixedDeviceStroke |
            NativePolylineFlags.Closed |
            NativePolylineFlags.WpfJoinSemantics |
            NativePolylineFlags.ClipMiterAtLimit;
        ulong expectedPoints = 0U;
        ulong expectedDoubles = 0U;
        foreach (ref readonly NativeSceneStroke stroke in strokes)
        {
            if (stroke.StructSize != Unsafe.SizeOf<NativeSceneStroke>() ||
                (uint)stroke.Kind > (uint)NativeSceneStrokeKind.Spline ||
                (stroke.Flags & ~allowedFlags) != 0 ||
                stroke.PointOffset != expectedPoints ||
                stroke.PointCount < 2U ||
                (uint)stroke.StartCap > (uint)NativeStrokeCap.Triangle ||
                (uint)stroke.EndCap > (uint)NativeStrokeCap.Triangle ||
                (uint)stroke.DashCap > (uint)NativeStrokeCap.Triangle ||
                (uint)stroke.LineJoin > (uint)NativeStrokeJoin.MiterOrBevel ||
                ((stroke.Flags & NativePolylineFlags.ClipMiterAtLimit) != 0 &&
                    stroke.LineJoin != NativeStrokeJoin.Miter) ||
                !IsFinite(stroke.Color) || !IsFinite(stroke.Transform) ||
                !float.IsFinite(stroke.StrokeThickness) ||
                !float.IsFinite(stroke.MiterLimit) ||
                stroke.MiterLimit < 1f || !double.IsFinite(stroke.DashOffset) ||
                ((stroke.Flags & NativePolylineFlags.WpfJoinSemantics) != 0 &&
                    (stroke.Flags & (NativePolylineFlags.Hairline |
                        NativePolylineFlags.FixedDeviceStroke)) != 0) ||
                !stroke.HasCanonicalReservedFields ||
                stroke.PointCount > ulong.MaxValue - expectedPoints)
            {
                return false;
            }
            expectedPoints += stroke.PointCount;
            if (stroke.Kind == NativeSceneStrokeKind.Spline)
            {
                if (stroke.KnotOffset != expectedDoubles ||
                    stroke.KnotCount == 0U || stroke.Degree > (1U << 20) ||
                    stroke.KnotCount > ulong.MaxValue - expectedDoubles)
                {
                    return false;
                }
                expectedDoubles += stroke.KnotCount;
                if (stroke.WeightOffset != expectedDoubles ||
                    (stroke.WeightCount != 0U &&
                        stroke.WeightCount != stroke.PointCount) ||
                    stroke.WeightCount > ulong.MaxValue - expectedDoubles)
                {
                    return false;
                }
                expectedDoubles += stroke.WeightCount;
            }
            else if (stroke.Degree != 0U || stroke.KnotOffset != 0U ||
                stroke.KnotCount != 0U || stroke.WeightOffset != 0U ||
                stroke.WeightCount != 0U)
            {
                return false;
            }
            if (stroke.DashIntervalOffset != expectedDoubles ||
                stroke.DashIntervalCount > ulong.MaxValue - expectedDoubles)
                return false;
            expectedDoubles += stroke.DashIntervalCount;
        }
        if (expectedPoints != (ulong)points.Length ||
            expectedDoubles != (ulong)doubles.Length)
        {
            return false;
        }

        int originalArenaSize = _arenaSize;
        ReadOnlySpan<byte> payload = MemoryMarshal.AsBytes(strokes);
        ReadOnlySpan<byte> pointBytes = MemoryMarshal.AsBytes(points);
        ReadOnlySpan<byte> doubleBytes = MemoryMarshal.AsBytes(doubles);
        if (!TryWriteArena(payload, out uint payloadOffset) ||
            !TryWriteArena(pointBytes, out uint auxiliaryOffset) ||
            (!doubleBytes.IsEmpty &&
                (!TryWriteArena(doubleBytes, out uint doubleOffset) ||
                    doubleOffset != auxiliaryOffset + (uint)pointBytes.Length)))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        var resource = new NativeMethods.SceneResource
        {
            StructSize = ResourceSize,
            Kind = NativeSceneResourceKind.StrokeBatch,
            Flags = flags,
            ResourceId = resourceId,
            Generation = generation,
            PayloadOffset = payloadOffset,
            PayloadSize = (uint)payload.Length,
            AuxiliaryOffset = auxiliaryOffset,
            AuxiliarySize = checked((uint)(pointBytes.Length + doubleBytes.Length))
        };
        Write(_resourceOffset + _resourceCount * ResourceSize, resource);
        resourceIndex = (uint)_resourceCount++;
        _lastResourceId = resourceId;
        return true;
    }

    /// <summary>
    /// Adds one immutable retained broad-phase hit-test page. The four input
    /// spans are copied once into a canonical pointer-free auxiliary page;
    /// stable queries reuse the native WebGPU buffers for its generation.
    /// </summary>
    public bool TryAddHitTestIndexResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeGpuHitTestPrimitive> primitives,
        scoped ReadOnlySpan<NativeGpuHitTestNode> nodes,
        scoped ReadOnlySpan<uint> primitiveIndices,
        scoped ReadOnlySpan<NativePathSegment> pathSegments,
        out uint resourceIndex)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (_built || _resourceCount == _resourceCapacity ||
            resourceId == 0U || resourceId <= _lastResourceId ||
            generation == 0U || nodes.IsEmpty ||
            primitiveIndices.Length != primitives.Length)
        {
            return false;
        }
        foreach (ref readonly NativeGpuHitTestPrimitive primitive in primitives)
        {
            if (!IsValidHitTestPrimitive(primitive, pathSegments.Length))
                return false;
        }
        for (int nodeIndex = 0; nodeIndex < nodes.Length; nodeIndex++)
        {
            ref readonly NativeGpuHitTestNode node = ref nodes[nodeIndex];
            if (!IsFinite(node.BoundsMin) || !IsFinite(node.BoundsMax) ||
                node.BoundsMin.X > node.BoundsMax.X ||
                node.BoundsMin.Y > node.BoundsMax.Y ||
                node.ChildCount > 4U ||
                node.FirstChild > (uint)nodes.Length ||
                node.ChildCount > (uint)nodes.Length - node.FirstChild ||
                (node.ChildCount != 0U &&
                    node.FirstChild <= (uint)nodeIndex) ||
                node.FirstPrimitive > (uint)primitiveIndices.Length ||
                node.PrimitiveCount >
                    (uint)primitiveIndices.Length - node.FirstPrimitive)
            {
                return false;
            }
        }
        foreach (uint primitiveIndex in primitiveIndices)
        {
            if (primitiveIndex >= (uint)primitives.Length)
                return false;
        }
        foreach (ref readonly NativePathSegment segment in pathSegments)
        {
            if (!IsValidPathSegment(segment))
                return false;
        }

        long primitiveBytes = (long)primitives.Length *
            Unsafe.SizeOf<NativeGpuHitTestPrimitive>();
        long nodeOffset = Align16(primitiveBytes);
        long nodeBytes = (long)nodes.Length *
            Unsafe.SizeOf<NativeGpuHitTestNode>();
        long primitiveIndexOffset = Align16(nodeOffset + nodeBytes);
        long primitiveIndexBytes = (long)primitiveIndices.Length * sizeof(uint);
        long pathSegmentOffset = Align16(
            primitiveIndexOffset + primitiveIndexBytes);
        long pathSegmentBytes = (long)pathSegments.Length *
            Unsafe.SizeOf<NativePathSegment>();
        long auxiliarySize = pathSegmentOffset + pathSegmentBytes;
        if (auxiliarySize > NativeMethods.SceneMaximumStreamBytes ||
            auxiliarySize > int.MaxValue)
        {
            return false;
        }

        var page = new NativeSceneHitTestIndex
        {
            StructSize = (uint)Unsafe.SizeOf<NativeSceneHitTestIndex>(),
            PrimitiveCount = (uint)primitives.Length,
            NodeCount = (uint)nodes.Length,
            PrimitiveIndexCount = (uint)primitiveIndices.Length,
            PathSegmentCount = (uint)pathSegments.Length,
            NodeOffset = (uint)nodeOffset,
            PrimitiveIndexOffset = (uint)primitiveIndexOffset,
            PathSegmentOffset = (uint)pathSegmentOffset
        };
        int originalArenaSize = _arenaSize;
        ReadOnlySpan<byte> payload = MemoryMarshal.AsBytes(
            MemoryMarshal.CreateReadOnlySpan(ref page, 1));
        if (!TryWriteArena(payload, out uint payloadOffset))
        {
            return false;
        }
        int auxiliaryRelativeOffset = (int)Align16(_arenaSize);
        int auxiliaryEnd = auxiliaryRelativeOffset + (int)auxiliarySize;
        if (_arenaOffset + auxiliaryEnd > _destination.Length)
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        Span<byte> auxiliary = _destination.Slice(
            _arenaOffset + auxiliaryRelativeOffset,
            (int)auxiliarySize);
        auxiliary.Clear();
        MemoryMarshal.AsBytes(primitives).CopyTo(auxiliary);
        MemoryMarshal.AsBytes(nodes).CopyTo(auxiliary[(int)nodeOffset..]);
        MemoryMarshal.AsBytes(primitiveIndices).CopyTo(
            auxiliary[(int)primitiveIndexOffset..]);
        MemoryMarshal.AsBytes(pathSegments).CopyTo(
            auxiliary[(int)pathSegmentOffset..]);
        _arenaSize = auxiliaryEnd;
        var resource = new NativeMethods.SceneResource
        {
            StructSize = ResourceSize,
            Kind = NativeSceneResourceKind.HitTestIndex,
            Flags = NativeSceneRecordFlags.Required,
            ResourceId = resourceId,
            Generation = generation,
            PayloadOffset = payloadOffset,
            PayloadSize = (uint)payload.Length,
            AuxiliaryOffset = (uint)(
                _arenaOffset + auxiliaryRelativeOffset),
            AuxiliarySize = (uint)auxiliarySize
        };
        Write(_resourceOffset + _resourceCount * ResourceSize, resource);
        resourceIndex = (uint)_resourceCount++;
        _lastResourceId = resourceId;
        return true;
    }

    /// <summary>
    /// Adds path records over one densely covered segment arena. Records may
    /// share or overlap an earlier segment range so repeated transforms retain
    /// one immutable outline; optional boolean programs remain contiguous.
    /// </summary>
    public bool TryAddPathResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeScenePathFill> paths,
        scoped ReadOnlySpan<NativePathSegment> segments,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddPathResource(
            resourceId,
            generation,
            paths,
            segments,
            default,
            out resourceIndex,
            flags);

    public bool TryAddPathResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeScenePathFill> paths,
        scoped ReadOnlySpan<NativePathSegment> segments,
        scoped ReadOnlySpan<NativeScenePathBooleanNode> booleanNodes,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (_built || _resourceCount == _resourceCapacity ||
            resourceId == 0U || resourceId <= _lastResourceId ||
            generation == 0U || flags != NativeSceneRecordFlags.Required ||
            paths.IsEmpty || segments.IsEmpty ||
            (uint)paths.Length > NativeMethods.SceneMaximumDrawBrushIndices)
        {
            return false;
        }
        ulong coveredSegmentCount = 0U;
        ulong expectedBooleanNodeOffset = 0U;
        for (int index = 0; index < paths.Length; index++)
        {
            ref readonly NativeScenePathFill path = ref paths[index];
            if (path.SegmentOffset > coveredSegmentCount ||
                (path.BooleanNodeCount != 0U &&
                    path.BooleanNodeOffset != expectedBooleanNodeOffset) ||
                !IsValidScenePathFill(in path, segments.Length, booleanNodes) ||
                path.SegmentCount > ulong.MaxValue - path.SegmentOffset ||
                path.BooleanNodeCount > ulong.MaxValue - expectedBooleanNodeOffset)
            {
                return false;
            }
            coveredSegmentCount = Math.Max(
                coveredSegmentCount,
                path.SegmentOffset + path.SegmentCount);
            expectedBooleanNodeOffset += path.BooleanNodeCount;
        }
        if (coveredSegmentCount != (ulong)segments.Length ||
            expectedBooleanNodeOffset != (ulong)booleanNodes.Length)
        {
            return false;
        }
        foreach (ref readonly NativePathSegment segment in segments)
        {
            if (!IsValidPathSegment(in segment))
                return false;
        }

        int originalArenaSize = _arenaSize;
        ReadOnlySpan<byte> payload = MemoryMarshal.AsBytes(paths);
        ReadOnlySpan<byte> segmentBytes = MemoryMarshal.AsBytes(segments);
        ReadOnlySpan<byte> booleanNodeBytes = MemoryMarshal.AsBytes(booleanNodes);
        if (!TryWriteArena(payload, out uint payloadOffset) ||
            !TryWriteArena(segmentBytes, out uint auxiliaryOffset) ||
            (!booleanNodeBytes.IsEmpty &&
                (!TryWriteArena(booleanNodeBytes, out uint booleanNodeOffset) ||
                    booleanNodeOffset != auxiliaryOffset + (uint)segmentBytes.Length)))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        var resource = new NativeMethods.SceneResource
        {
            StructSize = ResourceSize,
            Kind = NativeSceneResourceKind.PathBatch,
            Flags = flags,
            ResourceId = resourceId,
            Generation = generation,
            PayloadOffset = payloadOffset,
            PayloadSize = (uint)payload.Length,
            AuxiliaryOffset = auxiliaryOffset,
            AuxiliarySize = checked((uint)(segmentBytes.Length + booleanNodeBytes.Length))
        };
        Write(_resourceOffset + _resourceCount * ResourceSize, resource);
        resourceIndex = (uint)_resourceCount++;
        _lastResourceId = resourceId;
        return true;
    }

    public bool TryAddGlyphResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneGlyphOutline> outlines,
        scoped ReadOnlySpan<NativePathSegment> segments,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.GlyphRun,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(outlines),
            out resourceIndex,
            MemoryMarshal.AsBytes(segments),
            flags);

    /// <summary>
    /// Adds decoded color-glyph bitmaps. The metadata payload is pointer-free
    /// and the auxiliary payload owns straight-alpha RGBA8 rows. Font parsing,
    /// shaping, SVG handling, and compressed bitmap decoding remain managed.
    /// </summary>
    public bool TryAddColorGlyphResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneColorGlyphBitmap> bitmaps,
        scoped ReadOnlySpan<byte> rgbaPixels,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (bitmaps.IsEmpty || rgbaPixels.IsEmpty ||
            (flags & ~NativeSceneRecordFlags.Required) != 0)
        {
            return false;
        }
        foreach (ref readonly NativeSceneColorGlyphBitmap bitmap in bitmaps)
        {
            ulong minimumRowBytes = (ulong)bitmap.Width * 4UL;
            ulong requiredBytes = bitmap.Height == 0U
                ? 0UL
                : (ulong)bitmap.RowBytes * (bitmap.Height - 1UL) +
                    minimumRowBytes;
            if (!bitmap.HasCanonicalReservedFields || bitmap.Width == 0U ||
                bitmap.Height == 0U || bitmap.Width > 16_384U ||
                bitmap.Height > 16_384U ||
                bitmap.RowBytes < minimumRowBytes ||
                bitmap.PixelOffset > (ulong)rgbaPixels.Length ||
                requiredBytes > (ulong)rgbaPixels.Length - bitmap.PixelOffset ||
                !float.IsFinite(bitmap.BearX) ||
                !float.IsFinite(bitmap.BearY) ||
                !float.IsFinite(bitmap.RenderWidth) ||
                !float.IsFinite(bitmap.RenderHeight) ||
                bitmap.RenderWidth < 0f || bitmap.RenderHeight < 0f)
            {
                return false;
            }
        }
        return TryAddResource(
            NativeSceneResourceKind.GlyphRun,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(bitmaps),
            out resourceIndex,
            rgbaPixels,
            flags | NativeSceneRecordFlags.ColorGlyphBitmaps);
    }

    public bool TryAddImageResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<byte> rgbaPixels,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.Image,
            resourceId,
            generation,
            rgbaPixels,
            out resourceIndex,
            flags: flags);

    public bool TryAddExternalImageResource(
        ulong resourceId,
        ulong generation,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.Image,
            resourceId,
            generation,
            ReadOnlySpan<byte>.Empty,
            out resourceIndex,
            flags: flags | NativeSceneRecordFlags.ExternalImage);

    public bool TryAddBgra8ImageResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<byte> bgraPixels,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.Image,
            resourceId,
            generation,
            bgraPixels,
            out resourceIndex,
            flags: flags | NativeSceneRecordFlags.Bgra8Image);

    public bool TryAddR8ImageResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<byte> r8Pixels,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.Image,
            resourceId,
            generation,
            r8Pixels,
            out resourceIndex,
            flags: flags | NativeSceneRecordFlags.R8Image);

    public bool TryAddPictureImageResource(
        ulong resourceId,
        ulong generation,
        uint width,
        uint height,
        scoped ReadOnlySpan<byte> nestedSceneStream,
        out uint resourceIndex,
        float dpiScale = 1f,
        uint pictureFlags = 0U,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (width == 0U || height == 0U ||
            !float.IsFinite(dpiScale) || dpiScale <= 0f ||
            nestedSceneStream.IsEmpty)
        {
            return false;
        }
        var descriptor = new NativeMethods.ScenePictureImage
        {
            StructSize = (uint)Unsafe.SizeOf<NativeMethods.ScenePictureImage>(),
            Flags = pictureFlags,
            Width = width,
            Height = height,
            DpiScale = dpiScale
        };
        return TryAddResourceCore(
            NativeSceneResourceKind.Image,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref descriptor, 1)),
            out resourceIndex,
            nestedSceneStream,
            flags | NativeSceneRecordFlags.PictureImage,
            allowPictureImage: true);
    }

    public bool TryAddGlyphOutlineKeysResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneGlyphKey> glyphKeys,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (glyphKeys.IsEmpty)
        {
            return false;
        }
        for (int i = 0; i < glyphKeys.Length; i++)
        {
            if (!float.IsFinite(glyphKeys[i].RasterScale) || glyphKeys[i].RasterScale <= 0f ||
                !float.IsFinite(glyphKeys[i].SubpixelX))
            {
                return false;
            }
        }
        return TryAddResource(
            NativeSceneResourceKind.GlyphRun,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(glyphKeys),
            out resourceIndex,
            flags: flags | NativeSceneRecordFlags.GlyphOutlineKeys);
    }

    public bool TryAddPerspectiveCompositeResource(
        ulong resourceId,
        ulong generation,
        in NativeScenePerspectiveComposite perspective,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (!perspective.IsValid)
        {
            return false;
        }
        return TryAddResource(
            NativeSceneResourceKind.PerspectiveComposite,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in perspective), 1)),
            out resourceIndex,
            flags: flags);
    }

    public bool TryAddLine3DResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneLine3D> lines,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddResource(
            NativeSceneResourceKind.Line3DBatch,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(lines),
            out resourceIndex,
            flags: flags);

    public bool TryAddMesh3DResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneMesh3D> meshes,
        scoped ReadOnlySpan<NativeSceneMesh3DVertex> vertices,
        scoped ReadOnlySpan<uint> indices,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required) =>
        TryAddMesh3DResource(
            resourceId,
            generation,
            meshes,
            vertices,
            indices,
            ReadOnlySpan<NativeSceneLight3D>.Empty,
            out resourceIndex,
            flags);

    public bool TryAddMesh3DResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneMesh3D> meshes,
        scoped ReadOnlySpan<NativeSceneMesh3DVertex> vertices,
        scoped ReadOnlySpan<uint> indices,
        scoped ReadOnlySpan<NativeSceneLight3D> lights,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (meshes.IsEmpty || vertices.IsEmpty)
        {
            return false;
        }
        const uint materialImageFlag = 1U;
        const uint tilingMask = 3U << 1;
        const uint edgeDisplayMask = 15U << 8;
        const uint faceMask = (uint)(NativeMesh3DFlags.FrontFace |
            NativeMesh3DFlags.BackFace);
        foreach (ref readonly NativeSceneMesh3D mesh in meshes)
        {
            bool hasMaterialImage = (mesh.Flags & materialImageFlag) != 0U;
            bool isEdgeList =
                mesh.Topology == (uint)NativeMesh3DTopology.EdgeList;
            uint knownFlags = isEdgeList
                ? edgeDisplayMask
                : materialImageFlag | tilingMask | faceMask |
                    (uint)NativeMesh3DFlags.SpecularMaterial;
            if ((mesh.Flags & ~knownFlags) != 0U ||
                (mesh.Flags & faceMask) == faceMask ||
                (isEdgeList &&
                    ((mesh.Flags & edgeDisplayMask) == 0U ||
                     mesh.IndexCount != 0U ||
                     mesh.VertexCount == 0U ||
                     (mesh.VertexCount & 1U) != 0U)) ||
                (!hasMaterialImage &&
                    (mesh.Flags & tilingMask) != 0U) ||
                (hasMaterialImage &&
                    (!HasOptionalResourceKind(
                        mesh.MaterialImageResourceIndex,
                        NativeSceneResourceKind.Image) ||
                     !ResourceHasFlags(
                        mesh.MaterialImageResourceIndex,
                        NativeSceneRecordFlags.ExternalImage))))
            {
                return false;
            }
            if (isEdgeList)
            {
                ulong end = (ulong)mesh.VertexOffset +
                    mesh.VertexCount;
                if (end > (ulong)vertices.Length)
                {
                    return false;
                }
                for (uint vertex = mesh.VertexOffset;
                     vertex < end;
                     vertex += 2U)
                {
                    ref readonly NativeSceneMesh3DVertex first =
                        ref vertices[(int)vertex];
                    ref readonly NativeSceneMesh3DVertex second =
                        ref vertices[(int)vertex + 1];
                    float topology = first.TextureCoordinate.X;
                    if (topology < 0.0f || topology > 2.0f ||
                        MathF.Floor(topology) != topology ||
                        first.TextureCoordinate.Y != 0.0f ||
                        second.TextureCoordinate != Vector2.Zero ||
                        first.Reserved0 != 0U ||
                        first.Reserved1 != 0U ||
                        second.Reserved0 != 0U ||
                        second.Reserved1 != 0U)
                    {
                        return false;
                    }
                }
            }
        }
        int vertexBytes = checked(
            vertices.Length * Unsafe.SizeOf<NativeSceneMesh3DVertex>());
        int indexBytes = checked(indices.Length * sizeof(uint));
        int lightBytes = checked(
            lights.Length * Unsafe.SizeOf<NativeSceneLight3D>());
        byte[] auxiliary = GC.AllocateUninitializedArray<byte>(
            checked(vertexBytes + indexBytes + lightBytes));
        MemoryMarshal.AsBytes(vertices).CopyTo(auxiliary);
        MemoryMarshal.AsBytes(indices).CopyTo(auxiliary.AsSpan(vertexBytes));
        MemoryMarshal.AsBytes(lights).CopyTo(
            auxiliary.AsSpan(vertexBytes + indexBytes));
        return TryAddResource(
            NativeSceneResourceKind.Mesh3DBatch,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(meshes),
            out resourceIndex,
            auxiliary,
            flags);
    }

    public bool TryAddTileCompositeResource(ulong resourceId, ulong generation,
        in NativeSceneTileComposite tile, out uint resourceIndex)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        return tile.IsValid && TryAddResource(NativeSceneResourceKind.TileComposite,
            resourceId, generation, MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(
                ref Unsafe.AsRef(in tile), 1)), out resourceIndex);
    }

    public bool TryAddStateResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneState state,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        const NativeSceneStateFlags knownFlags =
            NativeSceneStateFlags.ClipRect | NativeSceneStateFlags.Mask |
            NativeSceneStateFlags.GuidelineSet | NativeSceneStateFlags.ClipPixelCenters;
        bool hasClip = (state.Flags & NativeSceneStateFlags.ClipRect) != 0;
        bool hasMask = (state.Flags & NativeSceneStateFlags.Mask) != 0;
        bool hasGuidelines =
            (state.Flags & NativeSceneStateFlags.GuidelineSet) != 0;
        bool canonicalClip = hasClip ||
            (state.ClipRect.X == 0f && state.ClipRect.Y == 0f &&
                state.ClipRect.Width == 0f && state.ClipRect.Height == 0f);
        bool canonicalMask = hasMask
            ? state.MaskResourceIndex != NativeMethods.SceneNoIndex &&
                HasOptionalResourceKind(
                    state.MaskResourceIndex,
                    NativeSceneResourceKind.LayerMask)
            : state.MaskResourceIndex == 0U;
        bool canonicalGuidelines = hasGuidelines
            ? state.GuidelineResourceIndex != NativeMethods.SceneNoIndex &&
                HasOptionalResourceKind(
                    state.GuidelineResourceIndex,
                    NativeSceneResourceKind.GuidelineSet)
            : state.GuidelineResourceIndex == 0U;
        if (state.StructSize != Unsafe.SizeOf<NativeSceneState>() ||
            (state.Flags & ~knownFlags) != 0 ||
            ((state.Flags & NativeSceneStateFlags.ClipPixelCenters) != 0 && !hasClip) ||
            !state.HasCanonicalReservedFields || !IsFinite(state.Transform) ||
            !float.IsFinite(state.Opacity) ||
            state.Opacity is < 0f or > 1f ||
            !IsFiniteBounds(state.ClipRect) ||
            !canonicalClip || !canonicalMask || !canonicalGuidelines)
        {
            return false;
        }
        return TryAddResource(
            NativeSceneResourceKind.State,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in state),
                    1)),
            out resourceIndex,
            flags: flags);
    }

    public bool TryAddGuidelineSetResource(
        ulong resourceId,
        ulong generation,
        ReadOnlySpan<double> guidelinesX,
        ReadOnlySpan<double> guidelinesY,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        return TryAddGuidelineSetResourceCore(
            resourceId,
            generation,
            guidelinesX,
            guidelinesY,
            NativeSceneGuidelineSetFlags.None,
            out resourceIndex,
            flags);
    }

    public bool TryAddCompositeGuidelineSetResource(
        ulong resourceId,
        ulong generation,
        ReadOnlySpan<double> guidelinesX,
        ReadOnlySpan<double> guidelinesY,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        return TryAddGuidelineSetResourceCore(
            resourceId,
            generation,
            guidelinesX,
            guidelinesY,
            NativeSceneGuidelineSetFlags.CompositeOnly,
            out resourceIndex,
            flags);
    }

    public bool TryAddPerPointGuidelineSetResource(
        ulong resourceId,
        ulong generation,
        ReadOnlySpan<double> guidelinesX,
        ReadOnlySpan<double> guidelinesY,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        return TryAddGuidelineSetResourceCore(
            resourceId,
            generation,
            guidelinesX,
            guidelinesY,
            NativeSceneGuidelineSetFlags.PerPoint,
            out resourceIndex,
            flags);
    }

    private bool TryAddGuidelineSetResourceCore(
        ulong resourceId,
        ulong generation,
        ReadOnlySpan<double> guidelinesX,
        ReadOnlySpan<double> guidelinesY,
        NativeSceneGuidelineSetFlags guidelineFlags,
        out uint resourceIndex,
        NativeSceneRecordFlags flags)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        bool multiple = guidelinesX.Length > 1 || guidelinesY.Length > 1;
        const NativeSceneGuidelineSetFlags multiFlags =
            NativeSceneGuidelineSetFlags.CompositeOnly |
            NativeSceneGuidelineSetFlags.PerPoint;
        if ((guidelineFlags & ~multiFlags) != 0 ||
            (guidelineFlags != NativeSceneGuidelineSetFlags.None &&
                ((uint)guidelineFlags & ((uint)guidelineFlags - 1U)) != 0) ||
            multiple != (guidelineFlags != NativeSceneGuidelineSetFlags.None) ||
            (uint)guidelinesX.Length >
                NativeMethods.SceneMaximumGuidelinesPerAxis ||
            (uint)guidelinesY.Length >
                NativeMethods.SceneMaximumGuidelinesPerAxis ||
            !AreStaticGuidelinesOrdered(guidelinesX) ||
            !AreStaticGuidelinesOrdered(guidelinesY))
        {
            return false;
        }
        if (_built || _resourceCount == _resourceCapacity ||
            resourceId == 0U || resourceId <= _lastResourceId ||
            generation == 0U ||
            (flags & ~NativeSceneRecordFlags.Required) != 0)
        {
            return false;
        }
        int payloadSize = checked(
            Unsafe.SizeOf<NativeSceneGuidelineSetHeader>() +
            (guidelinesX.Length + guidelinesY.Length) * sizeof(double));
        int relativeOffset = checked((int)Align8(_arenaSize));
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + end > _destination.Length)
        {
            return false;
        }
        int payloadOffset = _arenaOffset + relativeOffset;
        var header = new NativeSceneGuidelineSetHeader(
            (uint)guidelinesX.Length,
            (uint)guidelinesY.Length,
            guidelineFlags);
        Write(payloadOffset, header);
        int offset = payloadOffset +
            Unsafe.SizeOf<NativeSceneGuidelineSetHeader>();
        MemoryMarshal.AsBytes(guidelinesX).CopyTo(
            _destination[offset..]);
        offset += guidelinesX.Length * sizeof(double);
        MemoryMarshal.AsBytes(guidelinesY).CopyTo(
            _destination[offset..]);
        var resource = new NativeMethods.SceneResource
        {
            StructSize = ResourceSize,
            Kind = NativeSceneResourceKind.GuidelineSet,
            Flags = flags,
            ResourceId = resourceId,
            Generation = generation,
            PayloadOffset = checked((uint)payloadOffset),
            PayloadSize = checked((uint)payloadSize),
            AuxiliaryOffset = 0U,
            AuxiliarySize = 0U
        };
        Write(
            _resourceOffset + _resourceCount * ResourceSize,
            resource);
        _arenaSize = end;
        resourceIndex = checked((uint)_resourceCount++);
        _lastResourceId = resourceId;
        return true;
    }

    public bool TryAddLayerMaskResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerMask mask,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (!IsValidLayerMask(mask))
        {
            return false;
        }

        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in mask),
                    1)),
            out resourceIndex,
            flags: flags);
    }

    public bool TryAddLayerCoverageMaskResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerCoverageMask mask,
        scoped ReadOnlySpan<byte> coverage,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (!IsValidLayerCoverageMask(mask, coverage.Length))
        {
            return false;
        }

        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in mask),
                    1)),
            out resourceIndex,
            coverage,
            flags);
    }

    public bool TryAddLayerMaskChainResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerMaskChain chain,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (!IsValidLayerMaskChain(chain))
        {
            return false;
        }
        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in chain),
                    1)),
            out resourceIndex,
            flags: flags);
    }

    public bool TryAddLayerVectorMaskResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerVectorMask mask,
        scoped ReadOnlySpan<byte> auxiliary,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        int pathBytes;
        int segmentBytes;
        int booleanNodeBytes;
        try
        {
            pathBytes = checked(
                (int)mask.PathCount * Unsafe.SizeOf<NativeSceneClipPath>());
            segmentBytes = checked(
                (int)mask.SegmentCount * Unsafe.SizeOf<NativePathSegment>());
            booleanNodeBytes = checked(
                (int)mask.BooleanNodeCount *
                Unsafe.SizeOf<NativeScenePathBooleanNode>());
        }
        catch (OverflowException)
        {
            return false;
        }
        if (mask.StructSize != Unsafe.SizeOf<NativeSceneLayerVectorMask>() ||
            mask.Kind != NativeSceneLayerMaskKind.VectorClipChain ||
            mask.Flags != 0U || !mask.HasCanonicalReservedFields ||
            mask.PathCount is 0U or > 64U || mask.SegmentCount == 0U ||
            mask.BooleanNodeCount > 64U * 63U ||
            !float.IsFinite(mask.Opacity) ||
            mask.Opacity is < 0f or > 1f ||
            (long)pathBytes + segmentBytes + booleanNodeBytes != auxiliary.Length)
        {
            return false;
        }

        ReadOnlySpan<NativeSceneClipPath> paths = MemoryMarshal.Cast<
            byte,
            NativeSceneClipPath>(auxiliary[..pathBytes]);
        ReadOnlySpan<NativePathSegment> segments = MemoryMarshal.Cast<
            byte,
            NativePathSegment>(auxiliary.Slice(pathBytes, segmentBytes));
        ReadOnlySpan<NativeScenePathBooleanNode> booleanNodes =
            MemoryMarshal.Cast<byte, NativeScenePathBooleanNode>(
                auxiliary[(pathBytes + segmentBytes)..]);
        ulong expectedBooleanNodeOffset = 0U;
        for (int index = 0; index < paths.Length; index++)
        {
            if (!IsValidSceneClipPath(
                    in paths[index],
                    segments.Length,
                    booleanNodes) ||
                (paths[index].BooleanNodeCount != 0U &&
                    paths[index].BooleanNodeOffset !=
                        expectedBooleanNodeOffset))
            {
                return false;
            }
            expectedBooleanNodeOffset += paths[index].BooleanNodeCount;
        }
        if (expectedBooleanNodeOffset != mask.BooleanNodeCount)
        {
            return false;
        }
        for (int index = 0; index < segments.Length; index++)
        {
            if (!IsValidPathSegment(in segments[index]))
            {
                return false;
            }
        }

        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in mask),
                    1)),
            out resourceIndex,
            auxiliary,
            flags);
    }

    /// <summary>
    /// Adds one retained GPU-generated brush opacity mask. The brush offset is
    /// local to this resource and its exact stop records live in auxiliary.
    /// </summary>
    public bool TryAddLayerBrushMaskResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerBrushMask mask,
        scoped ReadOnlySpan<NativeSceneGradientStop> gradientStops,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        ReadOnlySpan<NativeSceneBrush> brush =
            MemoryMarshal.CreateReadOnlySpan(
                ref Unsafe.AsRef(in mask.Brush),
                1);
        uint storedStopCount = mask.Brush.Kind switch
        {
            NativeSceneBrushKind.LinearGradient or
            NativeSceneBrushKind.RadialGradient or
            NativeSceneBrushKind.TwoPointConicalGradient or
            NativeSceneBrushKind.SweepGradient or
            NativeSceneBrushKind.PathGradient => mask.Brush.StopCount,
            NativeSceneBrushKind.PerlinNoise
                when mask.Brush.StopCount != 0U &&
                    mask.Brush.Interpolation ==
                        NativeSceneGradientInterpolation.ScRgb =>
                NativeSceneBrush.PerlinTableRecordCount,
            NativeSceneBrushKind.HatchPatternSet => mask.Brush.StopCount,
            _ => 0U
        };
        if (mask.StructSize != Unsafe.SizeOf<NativeSceneLayerBrushMask>() ||
            mask.Kind != NativeSceneLayerMaskKind.Brush ||
            mask.Flags != 0U || !mask.HasCanonicalReservedFields ||
            mask.GradientStopCount != (uint)gradientStops.Length ||
            mask.GradientStopCount != storedStopCount ||
            mask.GradientStopCount > NativeMethods.SceneMaximumGradientStops ||
            !IsFinitePositive(mask.Bounds) || !IsFinite(mask.Transform) ||
            !Matrix3x2.Invert(mask.Transform, out Matrix3x2 inverse) ||
            !IsFinite(inverse) ||
            MathF.Abs(mask.Transform.GetDeterminant()) <= 0.000001f ||
            !float.IsFinite(mask.Opacity) ||
            mask.Opacity is < 0f or > 1f ||
            (mask.Brush.Kind != NativeSceneBrushKind.TilePattern &&
                mask.Brush.StopOffset != 0U) ||
            !IsValidBrushTable(brush, gradientStops))
        {
            return false;
        }

        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in mask),
                    1)),
            out resourceIndex,
            MemoryMarshal.AsBytes(gradientStops),
            flags);
    }

    /// <summary>
    /// Adds one retained GPU-generated stroked-geometry opacity mask.
    /// Auxiliary stores the primitive prefix followed by exact brush stops.
    /// </summary>
    public bool TryAddLayerGeometryMaskResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerGeometryMask mask,
        scoped ReadOnlySpan<byte> auxiliary,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        int primitiveBytes;
        int stopBytes;
        try
        {
            primitiveBytes = checked(
                (int)mask.PrimitiveCount *
                    Unsafe.SizeOf<NativeGeometryPrimitive>());
            stopBytes = checked(
                (int)mask.GradientStopCount *
                    Unsafe.SizeOf<NativeSceneGradientStop>());
        }
        catch (OverflowException)
        {
            return false;
        }
        if (mask.StructSize != Unsafe.SizeOf<NativeSceneLayerGeometryMask>() ||
            mask.Kind != NativeSceneLayerMaskKind.Geometry ||
            mask.Flags != 0U || !mask.HasCanonicalReservedFields ||
            mask.PrimitiveOffset != 0U || mask.PrimitiveCount == 0U ||
            mask.GradientStopCount > NativeMethods.SceneMaximumGradientStops ||
            primitiveBytes + stopBytes != auxiliary.Length ||
            !IsFinitePositive(mask.Bounds) || !IsFinite(mask.Transform) ||
            !Matrix3x2.Invert(mask.Transform, out Matrix3x2 inverse) ||
            !IsFinite(inverse) ||
            MathF.Abs(mask.Transform.GetDeterminant()) <= 0.000001f ||
            !float.IsFinite(mask.Opacity) || mask.Opacity is < 0f or > 1f)
        {
            return false;
        }
        ReadOnlySpan<NativeSceneBrush> brush =
            MemoryMarshal.CreateReadOnlySpan(
                ref Unsafe.AsRef(in mask.Brush),
                1);
        ReadOnlySpan<NativeSceneGradientStop> stops = MemoryMarshal.Cast<
            byte,
            NativeSceneGradientStop>(auxiliary[primitiveBytes..]);
        uint storedStopCount = mask.Brush.Kind switch
        {
            NativeSceneBrushKind.LinearGradient or
            NativeSceneBrushKind.RadialGradient or
            NativeSceneBrushKind.TwoPointConicalGradient or
            NativeSceneBrushKind.SweepGradient or
            NativeSceneBrushKind.PathGradient => mask.Brush.StopCount,
            NativeSceneBrushKind.PerlinNoise
                when mask.Brush.StopCount != 0U &&
                    mask.Brush.Interpolation ==
                        NativeSceneGradientInterpolation.ScRgb =>
                NativeSceneBrush.PerlinTableRecordCount,
            NativeSceneBrushKind.HatchPatternSet => mask.Brush.StopCount,
            _ => 0U
        };
        if ((mask.Brush.Kind != NativeSceneBrushKind.TilePattern &&
                mask.Brush.StopOffset != 0U) ||
            mask.GradientStopCount != storedStopCount ||
            !IsValidBrushTable(brush, stops))
        {
            return false;
        }
        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in mask),
                    1)),
            out resourceIndex,
            auxiliary,
            flags);
    }

    /// <summary>
    /// Adds one retained picture opacity mask backed by a complete nested
    /// pointer-free semantic scene stream.
    /// </summary>
    public bool TryAddLayerPictureMaskResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerPictureMask mask,
        scoped ReadOnlySpan<byte> nestedScene,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (mask.StructSize != Unsafe.SizeOf<NativeSceneLayerPictureMask>() ||
            mask.Kind != NativeSceneLayerMaskKind.Picture ||
            mask.Flags != 0U || !mask.HasCanonicalReservedFields ||
            mask.StreamOffset != 0U || mask.StreamSize != nestedScene.Length ||
            !IsFinitePositive(mask.Bounds) || !IsFinite(mask.Transform) ||
            !float.IsFinite(mask.Opacity) || mask.Opacity is < 0f or > 1f ||
            !IsValidNestedSceneStream(nestedScene))
        {
            return false;
        }
        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in mask),
                    1)),
            out resourceIndex,
            nestedScene,
            flags);
    }

    /// <summary>
    /// Adds one bounded GPU-composed intersection of brush, stroked-geometry,
    /// picture, and vector masks.
    /// The auxiliary layout is fixed by <see cref="NativeSceneLayerCompositeMask"/>.
    /// </summary>
    public bool TryAddLayerCompositeMaskResource(
        ulong resourceId,
        ulong generation,
        in NativeSceneLayerCompositeMask mask,
        scoped ReadOnlySpan<byte> auxiliary,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        int brushBytes;
        int geometryMaskBytes;
        int geometryPrimitiveBytes;
        int pictureMaskBytes;
        int pictureStreamBytes;
        int pathBytes;
        int segmentBytes;
        int booleanNodeBytes;
        int stopBytes;
        try
        {
            brushBytes = checked(
                (int)mask.BrushMaskCount *
                    Unsafe.SizeOf<NativeSceneLayerBrushMask>());
            geometryMaskBytes = checked(
                (int)mask.GeometryMaskCount *
                    Unsafe.SizeOf<NativeSceneLayerGeometryMask>());
            geometryPrimitiveBytes = checked(
                (int)mask.GeometryPrimitiveCount *
                    Unsafe.SizeOf<NativeGeometryPrimitive>());
            pictureMaskBytes = checked(
                (int)mask.PictureMaskCount *
                    Unsafe.SizeOf<NativeSceneLayerPictureMask>());
            pictureStreamBytes = checked((int)mask.PictureStreamBytes);
            pathBytes = checked(
                (int)mask.PathCount * Unsafe.SizeOf<NativeSceneClipPath>());
            segmentBytes = checked(
                (int)mask.SegmentCount * Unsafe.SizeOf<NativePathSegment>());
            booleanNodeBytes = checked(
                (int)mask.BooleanNodeCount *
                    Unsafe.SizeOf<NativeScenePathBooleanNode>());
            stopBytes = checked(
                (int)mask.GradientStopCount *
                    Unsafe.SizeOf<NativeSceneGradientStop>());
        }
        catch (OverflowException)
        {
            return false;
        }
        uint vectorComponent = mask.PathCount == 0U ? 0U : 1U;
        if (mask.StructSize != Unsafe.SizeOf<NativeSceneLayerCompositeMask>() ||
            mask.Kind != NativeSceneLayerMaskKind.Composite ||
            mask.Flags != 0U || !mask.HasCanonicalReservedFields ||
            mask.ComponentCount != mask.BrushMaskCount +
                mask.GeometryMaskCount + mask.PictureMaskCount +
                vectorComponent ||
            mask.ComponentCount is < 2U or >
                NativeSceneLayerCompositeMask.MaximumComponentCount ||
            mask.BrushMaskCount == 0U && mask.GeometryMaskCount == 0U &&
                mask.PictureMaskCount == 0U ||
            mask.GeometryMaskCount >
                NativeSceneLayerCompositeMask.MaximumComponentCount ||
            (mask.GeometryMaskCount == 0U) !=
                (mask.GeometryPrimitiveCount == 0U) ||
            (mask.PictureMaskCount == 0U) !=
                (mask.PictureStreamBytes == 0U) ||
            mask.GradientStopCount > NativeMethods.SceneMaximumGradientStops ||
            !float.IsFinite(mask.Opacity) ||
            mask.Opacity is < 0f or > 1f ||
            (mask.PathCount == 0U &&
                (mask.SegmentCount != 0U || mask.BooleanNodeCount != 0U)) ||
            (mask.PathCount != 0U &&
                (mask.PathCount > 64U || mask.SegmentCount == 0U ||
                    mask.BooleanNodeCount > 64U * 63U)) ||
            (long)brushBytes + geometryMaskBytes + geometryPrimitiveBytes +
                pictureMaskBytes + pictureStreamBytes + pathBytes +
                segmentBytes + booleanNodeBytes + stopBytes != auxiliary.Length)
        {
            return false;
        }

        ReadOnlySpan<NativeSceneLayerBrushMask> brushes = MemoryMarshal.Cast<
            byte,
            NativeSceneLayerBrushMask>(auxiliary[..brushBytes]);
        ReadOnlySpan<NativeSceneLayerGeometryMask> geometryMasks =
            MemoryMarshal.Cast<byte, NativeSceneLayerGeometryMask>(
                auxiliary.Slice(brushBytes, geometryMaskBytes));
        ReadOnlySpan<NativeGeometryPrimitive> geometryPrimitives =
            MemoryMarshal.Cast<byte, NativeGeometryPrimitive>(
                auxiliary.Slice(
                    brushBytes + geometryMaskBytes,
                    geometryPrimitiveBytes));
        int pictureMaskOffset = brushBytes + geometryMaskBytes +
            geometryPrimitiveBytes;
        ReadOnlySpan<NativeSceneLayerPictureMask> pictureMasks =
            MemoryMarshal.Cast<byte, NativeSceneLayerPictureMask>(
                auxiliary.Slice(pictureMaskOffset, pictureMaskBytes));
        ReadOnlySpan<byte> pictureStreams = auxiliary.Slice(
            pictureMaskOffset + pictureMaskBytes,
            pictureStreamBytes);
        int pathOffset = brushBytes + geometryMaskBytes +
            geometryPrimitiveBytes + pictureMaskBytes + pictureStreamBytes;
        ReadOnlySpan<NativeSceneClipPath> paths = MemoryMarshal.Cast<
            byte,
            NativeSceneClipPath>(auxiliary.Slice(pathOffset, pathBytes));
        ReadOnlySpan<NativePathSegment> segments = MemoryMarshal.Cast<
            byte,
            NativePathSegment>(auxiliary.Slice(
                pathOffset + pathBytes,
                segmentBytes));
        ReadOnlySpan<NativeScenePathBooleanNode> booleanNodes =
            MemoryMarshal.Cast<byte, NativeScenePathBooleanNode>(
                auxiliary.Slice(
                    pathOffset + pathBytes + segmentBytes,
                    booleanNodeBytes));
        ReadOnlySpan<NativeSceneGradientStop> stops = MemoryMarshal.Cast<
            byte,
            NativeSceneGradientStop>(auxiliary[
                (pathOffset + pathBytes + segmentBytes + booleanNodeBytes)..]);
        bool validateStops = true;
        foreach (ref readonly NativeSceneLayerBrushMask brushMask in brushes)
        {
            uint storedStopCount = brushMask.Brush.Kind switch
            {
                NativeSceneBrushKind.LinearGradient or
                NativeSceneBrushKind.RadialGradient or
                NativeSceneBrushKind.TwoPointConicalGradient or
                NativeSceneBrushKind.SweepGradient or
                NativeSceneBrushKind.PathGradient => brushMask.Brush.StopCount,
                NativeSceneBrushKind.PerlinNoise
                    when brushMask.Brush.StopCount != 0U &&
                        brushMask.Brush.Interpolation ==
                            NativeSceneGradientInterpolation.ScRgb =>
                    NativeSceneBrush.PerlinTableRecordCount,
                NativeSceneBrushKind.HatchPatternSet =>
                    brushMask.Brush.StopCount,
                _ => 0U
            };
            ReadOnlySpan<NativeSceneBrush> oneBrush =
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in brushMask.Brush),
                    1);
            if (brushMask.StructSize !=
                    Unsafe.SizeOf<NativeSceneLayerBrushMask>() ||
                brushMask.Kind != NativeSceneLayerMaskKind.Brush ||
                brushMask.Flags != 0U ||
                !brushMask.HasCanonicalReservedFields ||
                brushMask.GradientStopCount != storedStopCount ||
                !IsFinitePositive(brushMask.Bounds) ||
                !IsFinite(brushMask.Transform) ||
                !Matrix3x2.Invert(brushMask.Transform, out Matrix3x2 inverse) ||
                !IsFinite(inverse) ||
                MathF.Abs(brushMask.Transform.GetDeterminant()) <= 0.000001f ||
                !float.IsFinite(brushMask.Opacity) ||
                brushMask.Opacity is < 0f or > 1f ||
                !IsValidBrushTable(oneBrush, stops, validateStops))
            {
                return false;
            }
            validateStops = false;
        }
        uint expectedPrimitiveOffset = 0U;
        foreach (ref readonly NativeSceneLayerGeometryMask geometryMask in
            geometryMasks)
        {
            uint storedStopCount = geometryMask.Brush.Kind switch
            {
                NativeSceneBrushKind.LinearGradient or
                NativeSceneBrushKind.RadialGradient or
                NativeSceneBrushKind.TwoPointConicalGradient or
                NativeSceneBrushKind.SweepGradient or
                NativeSceneBrushKind.PathGradient =>
                    geometryMask.Brush.StopCount,
                NativeSceneBrushKind.PerlinNoise
                    when geometryMask.Brush.StopCount != 0U &&
                        geometryMask.Brush.Interpolation ==
                            NativeSceneGradientInterpolation.ScRgb =>
                    NativeSceneBrush.PerlinTableRecordCount,
                NativeSceneBrushKind.HatchPatternSet =>
                    geometryMask.Brush.StopCount,
                _ => 0U
            };
            ReadOnlySpan<NativeSceneBrush> oneBrush =
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in geometryMask.Brush),
                    1);
            if (geometryMask.StructSize !=
                    Unsafe.SizeOf<NativeSceneLayerGeometryMask>() ||
                geometryMask.Kind != NativeSceneLayerMaskKind.Geometry ||
                geometryMask.Flags != 0U ||
                !geometryMask.HasCanonicalReservedFields ||
                geometryMask.PrimitiveOffset != expectedPrimitiveOffset ||
                geometryMask.PrimitiveCount == 0U ||
                expectedPrimitiveOffset > (uint)geometryPrimitives.Length ||
                geometryMask.PrimitiveCount >
                    (uint)geometryPrimitives.Length - expectedPrimitiveOffset ||
                geometryMask.GradientStopCount != storedStopCount ||
                !IsFinitePositive(geometryMask.Bounds) ||
                !IsFinite(geometryMask.Transform) ||
                !Matrix3x2.Invert(
                    geometryMask.Transform,
                    out Matrix3x2 geometryInverse) ||
                !IsFinite(geometryInverse) ||
                MathF.Abs(geometryMask.Transform.GetDeterminant()) <=
                    0.000001f ||
                !float.IsFinite(geometryMask.Opacity) ||
                geometryMask.Opacity is < 0f or > 1f ||
                !IsValidBrushTable(oneBrush, stops, validateStops))
            {
                return false;
            }
            validateStops = false;
            expectedPrimitiveOffset = checked(
                expectedPrimitiveOffset + geometryMask.PrimitiveCount);
        }
        if (expectedPrimitiveOffset != mask.GeometryPrimitiveCount)
        {
            return false;
        }

        uint expectedStreamOffset = 0U;
        foreach (ref readonly NativeSceneLayerPictureMask pictureMask in
            pictureMasks)
        {
            if (pictureMask.StructSize !=
                    Unsafe.SizeOf<NativeSceneLayerPictureMask>() ||
                pictureMask.Kind != NativeSceneLayerMaskKind.Picture ||
                pictureMask.Flags != 0U ||
                !pictureMask.HasCanonicalReservedFields ||
                pictureMask.StreamOffset != expectedStreamOffset ||
                pictureMask.StreamSize == 0U ||
                pictureMask.StreamOffset > (uint)pictureStreams.Length ||
                pictureMask.StreamSize >
                    (uint)pictureStreams.Length - pictureMask.StreamOffset ||
                !IsFinitePositive(pictureMask.Bounds) ||
                !IsFinite(pictureMask.Transform) ||
                !float.IsFinite(pictureMask.Opacity) ||
                pictureMask.Opacity is < 0f or > 1f ||
                !IsValidNestedSceneStream(pictureStreams.Slice(
                    checked((int)pictureMask.StreamOffset),
                    checked((int)pictureMask.StreamSize))))
            {
                return false;
            }
            expectedStreamOffset = checked(
                expectedStreamOffset + pictureMask.StreamSize);
        }
        if (expectedStreamOffset != mask.PictureStreamBytes)
        {
            return false;
        }

        ulong expectedBooleanNodeOffset = 0U;
        for (int index = 0; index < paths.Length; index++)
        {
            if (!IsValidSceneClipPath(
                    in paths[index],
                    segments.Length,
                    booleanNodes) ||
                (paths[index].BooleanNodeCount != 0U &&
                    paths[index].BooleanNodeOffset !=
                        expectedBooleanNodeOffset))
            {
                return false;
            }
            expectedBooleanNodeOffset += paths[index].BooleanNodeCount;
        }
        if (expectedBooleanNodeOffset != mask.BooleanNodeCount)
        {
            return false;
        }
        foreach (ref readonly NativePathSegment segment in segments)
        {
            if (!IsValidPathSegment(in segment))
            {
                return false;
            }
        }

        return TryAddResource(
            NativeSceneResourceKind.LayerMask,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in mask),
                    1)),
            out resourceIndex,
            auxiliary,
            flags);
    }

    private static bool IsValidNestedSceneStream(ReadOnlySpan<byte> stream)
    {
        if (stream.Length < Unsafe.SizeOf<NativeMethods.SceneHeader>() ||
            (uint)stream.Length > NativeMethods.SceneMaximumStreamBytes)
        {
            return false;
        }
        NativeMethods.SceneHeader header =
            MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        return header.StructSize >= Unsafe.SizeOf<NativeMethods.SceneHeader>() &&
            header.Magic == NativeMethods.SceneStreamMagic &&
            header.StreamVersion == NativeMethods.SceneStreamVersion &&
            header.EndianMarker == NativeMethods.SceneStreamEndianMarker &&
            header.Flags == 0U && header.TotalSize == stream.Length &&
            header.SceneId != 0U && header.Generation != 0U &&
            header.Reserved0 == 0U && header.Reserved1 == 0U;
    }

    public bool TryAddEffectChainResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneEffect> effects,
        uint revision,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (effects.IsEmpty ||
            effects.Length > NativeGroupEffectChain.MaximumEffectCount ||
            revision == 0U)
        {
            return false;
        }
        foreach (ref readonly NativeSceneEffect effect in effects)
        {
            if (!IsValidEffect(effect))
            {
                return false;
            }
        }

        var chain = new NativeSceneEffectChain(
            (uint)effects.Length,
            revision);
        return TryAddResource(
            NativeSceneResourceKind.EffectChain,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(ref chain, 1)),
            out resourceIndex,
            MemoryMarshal.AsBytes(effects),
            flags);
    }

    /// <summary>
    /// Adds one retained material table shared by analytic and path commands.
    /// </summary>
    public bool TryAddBrushTableResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneBrush> brushes,
        scoped ReadOnlySpan<NativeSceneGradientStop> gradientStops,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (brushes.IsEmpty ||
            (uint)brushes.Length > NativeMethods.SceneMaximumBrushes ||
            (uint)gradientStops.Length >
                NativeMethods.SceneMaximumGradientStops ||
            !IsValidBrushTable(brushes, gradientStops))
        {
            return false;
        }

        return TryAddResource(
            NativeSceneResourceKind.BrushTable,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(brushes),
            out resourceIndex,
            MemoryMarshal.AsBytes(gradientStops),
            flags);
    }

    /// <summary>
    /// Adds retained solid text presentation styles consumed by positioned
    /// glyph commands. Shaping and glyph outlines remain caller-owned.
    /// </summary>
    public bool TryAddTextStyleResource(
        ulong resourceId,
        ulong generation,
        scoped ReadOnlySpan<NativeSceneTextStyle> styles,
        out uint resourceIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        resourceIndex = NativeMethods.SceneNoIndex;
        if (styles.IsEmpty ||
            (uint)styles.Length > NativeMethods.SceneMaximumTextStyles)
        {
            return false;
        }
        foreach (ref readonly NativeSceneTextStyle style in styles)
        {
            if (!style.HasCanonicalReservedFields ||
                !IsFinite(style.Color) ||
                style.TextRenderingMode >
                    NativeSceneTextRenderingMode.ClearType)
            {
                return false;
            }
        }
        return TryAddResource(
            NativeSceneResourceKind.TextStyleTable,
            resourceId,
            generation,
            MemoryMarshal.AsBytes(styles),
            out resourceIndex,
            flags: flags);
    }

    public bool TrySave(
        ulong commandId,
        uint stateIndex = NativeMethods.SceneNoIndex) =>
        TryPushControl(
            NativeSceneCommandKind.Save,
            commandId,
            isLayer: false,
            stateIndex: stateIndex);

    public bool TryRestore(ulong commandId) =>
        TryPopControl(NativeSceneCommandKind.Restore, commandId, isLayer: false);

    public bool TryPushLayer(
        ulong commandId,
        uint stateIndex = NativeMethods.SceneNoIndex) =>
        TryPushControl(
            NativeSceneCommandKind.PushLayer,
            commandId,
            isLayer: true,
            stateIndex: stateIndex,
            materializedLayer: false);

    public bool TryPushLayer(
        ulong commandId,
        in NativeSceneLayer layer,
        uint stateIndex = NativeMethods.SceneNoIndex)
    {
        bool effectValid = layer.EffectResourceIndex == NativeMethods.SceneNoIndex ||
            HasOptionalResourceKind(layer.EffectResourceIndex, NativeSceneResourceKind.EffectChain) ||
            HasOptionalResourceKind(layer.EffectResourceIndex, NativeSceneResourceKind.WpfShaderEffect);
        bool perspective = (layer.Flags & NativeSceneLayerFlags.Perspective) != 0;
        bool cacheTile = (layer.Flags & NativeSceneLayerFlags.CacheTile) != 0;
        if (!IsValidLayer(layer) ||
            !HasOptionalResourceKind(
                layer.MaskResourceIndex,
                NativeSceneResourceKind.LayerMask) ||
            !effectValid ||
            !HasValidCompositeState(in layer) ||
            (cacheTile &&
                (layer.TileCompositeResourceIndex == NativeMethods.SceneNoIndex ||
                    !HasOptionalResourceKind(layer.TileCompositeResourceIndex, NativeSceneResourceKind.TileComposite))) ||
            (perspective &&
                (layer.TileCompositeResourceIndex == NativeMethods.SceneNoIndex ||
                    !HasOptionalResourceKind(layer.TileCompositeResourceIndex, NativeSceneResourceKind.PerspectiveComposite))))
        {
            return false;
        }

        return TryPushControl(
            NativeSceneCommandKind.PushLayer,
            commandId,
            isLayer: true,
            stateIndex: stateIndex,
            materializedLayer: RequiresMaterialization(layer),
            payload: MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in layer),
                    1)));
    }

    public bool TryPopLayer(ulong commandId) =>
        TryPopControl(NativeSceneCommandKind.PopLayer, commandId, isLayer: true);

    /// <summary>
    /// Replaces the active target with the original straight color. Source
    /// transforms, opacity and guidelines are ignored; binary clips remain.
    /// Per-draw masks require an enclosing layer and reject at native preflight.
    /// </summary>
    public bool TryClearTarget(ulong commandId, Vector4 color,
        uint stateIndex = NativeMethods.SceneNoIndex)
    {
        if (_built || _commandCount == _commandCapacity ||
            commandId == 0U || commandId <= _lastCommandId ||
            !IsFinite(color) || color.W < 0f || color.W > 1f ||
            !HasUsableCommandState(stateIndex, allowPerPoint: true))
            return false;
        // All publication checks precede the arena write; rejected arguments
        // cannot consume a command ID, stack entry or caller-owned bytes.
        int originalArenaSize = _arenaSize;
        if (!TryWriteArena(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref color, 1)),
                out uint offset))
            return false;
        if (!TryWriteControl(NativeSceneCommandKind.ClearTarget, commandId,
                stateIndex, offset, checked((uint)Unsafe.SizeOf<Vector4>())))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        return true;
    }

    public bool TryDrawAnalytic(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        ReadOnlySpan<byte> payload = default,
        uint stateIndex = uint.MaxValue) =>
        TryDraw(
            NativeSceneCommandKind.DrawAnalytic,
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);

    /// <summary>
    /// Draws an analytic batch with one brush-table index per primitive.
    /// </summary>
    public bool TryDrawAnalytic(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex = uint.MaxValue) =>
        TryDrawWithBrushes(
            NativeSceneCommandKind.DrawAnalytic,
            commandId,
            resourceIndex,
            bounds,
            brushResourceIndex,
            brushIndices,
            stateIndex);

    public bool TryDrawGeometry(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        ReadOnlySpan<byte> payload = default,
        uint stateIndex = uint.MaxValue) =>
        TryDraw(
            NativeSceneCommandKind.DrawGeometry,
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);

    /// <summary>
    /// Draws a retained geometry batch with one brush-table index per record.
    /// </summary>
    public bool TryDrawGeometry(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex = uint.MaxValue) =>
        TryDrawWithBrushes(
            NativeSceneCommandKind.DrawGeometry,
            commandId,
            resourceIndex,
            bounds,
            brushResourceIndex,
            brushIndices,
            stateIndex);

    /// <summary>
    /// Draws retained point batches with one brush-table index per batch.
    /// </summary>
    public bool TryDrawPointBatch(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex = uint.MaxValue) =>
        TryDrawWithBrushes(
            NativeSceneCommandKind.DrawPointBatch,
            commandId,
            resourceIndex,
            bounds,
            brushResourceIndex,
            brushIndices,
            stateIndex);

    /// <summary>
    /// Draws retained vertex meshes with one brush-table index per mesh.
    /// </summary>
    public bool TryDrawVertexMesh(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex = uint.MaxValue) =>
        TryDrawWithBrushes(
            NativeSceneCommandKind.DrawVertexMesh,
            commandId,
            resourceIndex,
            bounds,
            brushResourceIndex,
            brushIndices,
            stateIndex);

    /// <summary>
    /// Draws retained connected strokes with one brush-table index per record.
    /// </summary>
    public bool TryDrawStrokeBatch(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex = uint.MaxValue) =>
        TryDrawWithBrushes(
            NativeSceneCommandKind.DrawStrokeBatch,
            commandId,
            resourceIndex,
            bounds,
            brushResourceIndex,
            brushIndices,
            stateIndex);

    public bool TryDrawLine3D(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneCamera3D camera,
        uint stateIndex = uint.MaxValue) =>
        TryDraw(
            NativeSceneCommandKind.DrawLine3DBatch,
            commandId,
            resourceIndex,
            bounds,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(
                ref Unsafe.AsRef(in camera), 1)),
            stateIndex);

    public bool TryDrawMesh3D(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneCamera3D camera,
        uint stateIndex = uint.MaxValue) =>
        TryDraw(
            NativeSceneCommandKind.DrawMesh3DBatch,
            commandId,
            resourceIndex,
            bounds,
            MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(
                ref Unsafe.AsRef(in camera), 1)),
            stateIndex);

    /// <summary>
    /// Draws one retained mesh batch with exactly one canonical solid, linear,
    /// or radial material brush per mesh record.
    /// </summary>
    public bool TryDrawMesh3D(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneCamera3D camera,
        uint materialBrushResourceIndex,
        scoped ReadOnlySpan<uint> materialBrushIndices,
        uint stateIndex = uint.MaxValue) =>
        TryDrawMesh3DWithMaterials(
            commandId,
            resourceIndex,
            bounds,
            camera,
            materialBrushResourceIndex,
            materialBrushIndices,
            stateIndex);

    public bool TryDrawPath(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        ReadOnlySpan<byte> payload = default,
        uint stateIndex = uint.MaxValue) =>
        TryDraw(
            NativeSceneCommandKind.DrawPath,
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);

    /// <summary>
    /// Draws a path batch with one brush-table index per path record.
    /// </summary>
    public bool TryDrawPath(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex = uint.MaxValue) =>
        TryDrawWithBrushes(
            NativeSceneCommandKind.DrawPath,
            commandId,
            resourceIndex,
            bounds,
            brushResourceIndex,
            brushIndices,
            stateIndex);

    public bool TryDrawGlyphRun(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        ReadOnlySpan<byte> payload = default,
        uint stateIndex = uint.MaxValue) =>
        TryDraw(
            NativeSceneCommandKind.DrawGlyphRun,
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);

    /// <summary>
    /// Draws one positioned glyph run through a retained solid text style.
    /// The builder writes one compact style reference followed by the shaped
    /// glyph records without allocating or copying through an intermediate
    /// object graph.
    /// </summary>
    public bool TryDrawGlyphRun(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        scoped ReadOnlySpan<NativePositionedGlyph> glyphs,
        uint styleResourceIndex,
        uint styleIndex,
        uint stateIndex = uint.MaxValue)
    {
        if (_built || _commandCount == _commandCapacity || glyphs.IsEmpty ||
            styleResourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(
                styleResourceIndex,
                NativeSceneResourceKind.TextStyleTable) ||
            styleIndex >= GetResourceRecordCount<NativeSceneTextStyle>(
                styleResourceIndex))
        {
            return false;
        }

        int originalArenaSize = _arenaSize;
        int relativeOffset = checked((int)Align8(_arenaSize));
        int glyphBytes = checked(
            glyphs.Length * Unsafe.SizeOf<NativePositionedGlyph>());
        int payloadSize = checked(
            Unsafe.SizeOf<NativeSceneGlyphDraw>() + glyphBytes);
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + end > _destination.Length)
        {
            return false;
        }
        uint payloadOffset = (uint)(_arenaOffset + relativeOffset);
        var header = new NativeSceneGlyphDraw(
            styleResourceIndex,
            styleIndex,
            checked((uint)glyphs.Length));
        Write((int)payloadOffset, header);
        MemoryMarshal.AsBytes(glyphs).CopyTo(
            _destination.Slice(
                (int)payloadOffset + Unsafe.SizeOf<NativeSceneGlyphDraw>(),
                glyphBytes));
        _arenaSize = end;

        if (!TryWriteDrawCommand(
                NativeSceneCommandKind.DrawGlyphRun,
                commandId,
                resourceIndex,
                bounds,
                payloadOffset,
                checked((uint)payloadSize),
                stateIndex,
                NativeSceneRecordFlags.Required |
                    NativeSceneRecordFlags.StyledGlyphs))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Draws one upright styled glyph run using 12-byte <see cref="NativeCompactGlyph"/>
    /// records (<see cref="NativeSceneRecordFlags.CompactGlyphs"/>), matching C++ PR #516
    /// and Rust <c>draw_compact_glyph_run</c> (5.3x smaller wire payload than 64-byte
    /// <see cref="NativePositionedGlyph"/>).
    /// </summary>
    public bool TryDrawCompactGlyphRun(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        scoped ReadOnlySpan<NativeCompactGlyph> glyphs,
        uint styleResourceIndex,
        uint styleIndex,
        float atlasToLogicalScale,
        uint stateIndex = uint.MaxValue)
    {
        if (_built || _commandCount == _commandCapacity || glyphs.IsEmpty ||
            !float.IsFinite(atlasToLogicalScale) || atlasToLogicalScale <= 0f ||
            styleResourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(
                styleResourceIndex,
                NativeSceneResourceKind.TextStyleTable) ||
            styleIndex >= GetResourceRecordCount<NativeSceneTextStyle>(
                styleResourceIndex))
        {
            return false;
        }

        for (int i = 0; i < glyphs.Length; i++)
        {
            if (!float.IsFinite(glyphs[i].X) || !float.IsFinite(glyphs[i].Y))
            {
                return false;
            }
        }

        int originalArenaSize = _arenaSize;
        int relativeOffset = checked((int)Align8(_arenaSize));
        int glyphBytes = checked(
            glyphs.Length * Unsafe.SizeOf<NativeCompactGlyph>());
        int payloadSize = checked(
            Unsafe.SizeOf<NativeSceneGlyphDraw>() + glyphBytes);
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + end > _destination.Length)
        {
            return false;
        }
        uint payloadOffset = (uint)(_arenaOffset + relativeOffset);
        var header = new NativeSceneGlyphDraw(
            styleResourceIndex,
            styleIndex,
            checked((uint)glyphs.Length),
            BitConverter.SingleToUInt32Bits(atlasToLogicalScale));
        Write((int)payloadOffset, header);
        MemoryMarshal.AsBytes(glyphs).CopyTo(
            _destination.Slice(
                (int)payloadOffset + Unsafe.SizeOf<NativeSceneGlyphDraw>(),
                glyphBytes));
        _arenaSize = end;

        if (!TryWriteDrawCommand(
                NativeSceneCommandKind.DrawGlyphRun,
                commandId,
                resourceIndex,
                bounds,
                payloadOffset,
                checked((uint)payloadSize),
                stateIndex,
                NativeSceneRecordFlags.Required |
                    NativeSceneRecordFlags.StyledGlyphs |
                    NativeSceneRecordFlags.CompactGlyphs))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        return true;
    }

    public bool TryDrawGlyphRun(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        ReadOnlySpan<NativePositionedGlyph> glyphs,
        uint stateIndex = uint.MaxValue) =>
        TryDrawGlyphRun(
            commandId,
            resourceIndex,
            bounds,
            MemoryMarshal.AsBytes(glyphs),
            stateIndex);

    public bool TryDrawImage(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        scoped ReadOnlySpan<byte> payload = default,
        uint stateIndex = uint.MaxValue) =>
        TryDraw(
            NativeSceneCommandKind.DrawImage,
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);

    /// <summary>Copies an explicit physical RGB run without inferring target opacity or source rendering mode.</summary>
    public bool TryDrawRgbGlyphRun(ulong commandId, uint resourceIndex,
        NativeImageRect bounds, in NativeSceneRgbGlyphDraw descriptor,
        scoped ReadOnlySpan<NativeSceneRgbGlyphTile> glyphs, uint stateIndex = uint.MaxValue)
    {
        NativeSceneRgbGlyphDraw original = descriptor;
        ReadOnlySpan<byte> glyphBytes = MemoryMarshal.AsBytes(glyphs);
        if (_built || _commandCount == _commandCapacity || !original.IsCanonical ||
            (uint)glyphs.Length != original.GlyphCount || commandId == 0U || commandId <= _lastCommandId ||
            resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(resourceIndex, NativeSceneResourceKind.GlyphRun) ||
            ResourceHasFlags(resourceIndex, NativeSceneRecordFlags.ColorGlyphBitmaps) ||
            !HasUsableCommandState(stateIndex, allowPerPoint: false) || !IsFiniteBounds(bounds) ||
            glyphBytes.Overlaps(_destination)) return false;
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(_destination.Slice(
            _resourceOffset + checked((int)resourceIndex) * ResourceSize, ResourceSize));
        uint outlineSize = (uint)Unsafe.SizeOf<NativeSceneGlyphOutline>();
        uint segmentSize = (uint)Unsafe.SizeOf<NativePathSegment>();
        uint outlineCount = resource.PayloadSize / outlineSize;
        if (resource.PayloadSize % outlineSize != 0U || outlineCount is 0U or > 65536U ||
            resource.AuxiliarySize == 0U || resource.AuxiliarySize % segmentSize != 0U ||
            resource.AuxiliarySize / segmentSize > 1048576U) return false;
        ulong pixels = 0U;
        foreach (ref readonly var glyph in glyphs)
        {
            if (!glyph.IsCanonical(outlineCount)) return false;
            pixels += (ulong)glyph.Width * glyph.Height;
            if (pixels > 4096U * 4096U) return false;
        }
        int relativeOffset = checked((int)Align8(_arenaSize));
        int prefixSize = Unsafe.SizeOf<NativeSceneRgbGlyphDraw>();
        int payloadSize = checked(prefixSize + glyphBytes.Length);
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + (long)end > _destination.Length) return false;
        uint payloadOffset = (uint)(_arenaOffset + relativeOffset);
        // Every possible admission/capacity error is resolved before writing.
        Write((int)payloadOffset, original);
        glyphBytes.CopyTo(_destination.Slice((int)payloadOffset + prefixSize, glyphBytes.Length));
        _arenaSize = end;
        return TryWriteDrawCommand(NativeSceneCommandKind.DrawRgbGlyphRun, commandId,
            resourceIndex, bounds, payloadOffset, (uint)payloadSize, stateIndex, NativeSceneRecordFlags.Required);
    }

    /// <summary>Paints each original occurrence directly, without a union mask.</summary>
    public bool TryDrawPaintedGlyphRun(ulong commandId, uint resourceIndex,
        NativeImageRect bounds, scoped ReadOnlySpan<NativePositionedGlyph> glyphs,
        uint paintResourceIndex, uint paintIndex, in NativeSceneGlyphPaint paint,
        NativeSceneTextRenderingMode renderingMode = NativeSceneTextRenderingMode.Grayscale,
        uint stateIndex = uint.MaxValue)
    {
        NativeSceneGlyphPaint originalPaint = paint; // Snapshot before any destination write.
        ReadOnlySpan<byte> glyphBytes = MemoryMarshal.AsBytes(glyphs);
        if (_built || _commandCount == _commandCapacity || glyphs.IsEmpty ||
            commandId == 0U || commandId <= _lastCommandId ||
            resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(resourceIndex, NativeSceneResourceKind.GlyphRun) ||
            ResourceHasFlags(resourceIndex, NativeSceneRecordFlags.ColorGlyphBitmaps) ||
            !HasUsableCommandState(stateIndex, allowPerPoint: false) || !IsFiniteBounds(bounds) ||
            glyphs.Length > 1 << 24 || !originalPaint.IsCanonical ||
            (originalPaint.CoverageTransfer != default && renderingMode != NativeSceneTextRenderingMode.Grayscale) ||
            renderingMode is not (NativeSceneTextRenderingMode.Grayscale or NativeSceneTextRenderingMode.Aliased) ||
            glyphBytes.Overlaps(_destination) || paintResourceIndex >= (uint)_resourceCount ||
            (originalPaint.Kind == NativeSceneGlyphPaint.Material
                ? !ResourceHasKind(paintResourceIndex, NativeSceneResourceKind.BrushTable) ||
                    paintIndex >= GetResourceRecordCount<NativeSceneBrush>(paintResourceIndex) ||
                    originalPaint.BrushIndex != paintIndex
                : paintIndex != 0U || !ResourceHasKind(paintResourceIndex, NativeSceneResourceKind.Image) ||
                    !ResourceHasFlags(paintResourceIndex, NativeSceneRecordFlags.ExternalImage)))
            return false;
        int originalArenaSize = _arenaSize;
        int relativeOffset = checked((int)Align8(_arenaSize));
        int prefixSize = Unsafe.SizeOf<NativeScenePaintedGlyphDraw>() + Unsafe.SizeOf<NativeSceneGlyphPaint>();
        int payloadSize = checked(prefixSize + glyphBytes.Length);
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + (long)end > _destination.Length) return false;
        uint payloadOffset = (uint)(_arenaOffset + relativeOffset);
        Write((int)payloadOffset, new NativeScenePaintedGlyphDraw((uint)glyphs.Length,
            paintResourceIndex, paintIndex, (uint)renderingMode));
        Write((int)payloadOffset + Unsafe.SizeOf<NativeScenePaintedGlyphDraw>(), originalPaint);
        glyphBytes.CopyTo(_destination.Slice((int)payloadOffset + prefixSize, glyphBytes.Length));
        _arenaSize = end;
        if (!TryWriteDrawCommand(NativeSceneCommandKind.DrawPaintedGlyphRun, commandId,
                resourceIndex, bounds, payloadOffset, (uint)payloadSize, stateIndex,
                NativeSceneRecordFlags.Required))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        return true;
    }

    public bool TryDrawImage(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneImageDraw image,
        uint stateIndex = uint.MaxValue)
    {
        NativeSceneImageFlags suffixFlags = image.Flags &
            (NativeSceneImageFlags.ColorMatrix | NativeSceneImageFlags.Effect);
        if (!image.HasCanonicalSampling ||
            image.Sampling == NativeImageSampling.Cubic ||
            suffixFlags != NativeSceneImageFlags.None)
        {
            return false;
        }
        return TryDrawImage(
            commandId,
            resourceIndex,
            bounds,
            MemoryMarshal.AsBytes(
                MemoryMarshal.CreateReadOnlySpan(
                    ref Unsafe.AsRef(in image),
                    1)),
            stateIndex);
    }

    public bool TryDrawImage(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneImageDraw image,
        in NativeSceneImageSamplingOptions samplingOptions,
        uint stateIndex = uint.MaxValue)
    {
        NativeSceneImageFlags suffixFlags = image.Flags &
            (NativeSceneImageFlags.ColorMatrix | NativeSceneImageFlags.Effect);
        if (!image.HasCanonicalSampling ||
            image.Sampling != NativeImageSampling.Cubic ||
            suffixFlags != NativeSceneImageFlags.None ||
            !samplingOptions.HasCanonicalFields)
        {
            return false;
        }
        Span<byte> payload = stackalloc byte[
            Unsafe.SizeOf<NativeSceneImageDraw>() +
            Unsafe.SizeOf<NativeSceneImageSamplingOptions>()];
        MemoryMarshal.Write(payload, in image);
        MemoryMarshal.Write(
            payload[Unsafe.SizeOf<NativeSceneImageDraw>()..],
            in samplingOptions);
        return TryDrawImage(
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);
    }

    public bool TryDrawImage(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneImageDraw image,
        in NativeSceneImageColorMatrix colorMatrix,
        uint stateIndex = uint.MaxValue)
    {
        NativeSceneImageFlags suffixFlags = image.Flags &
            (NativeSceneImageFlags.ColorMatrix | NativeSceneImageFlags.Effect);
        if (!image.HasCanonicalSampling ||
            image.Sampling == NativeImageSampling.Cubic ||
            suffixFlags != NativeSceneImageFlags.ColorMatrix ||
            !colorMatrix.HasCanonicalFields)
        {
            return false;
        }
        Span<byte> payload = stackalloc byte[
            Unsafe.SizeOf<NativeSceneImageDraw>() +
            Unsafe.SizeOf<NativeSceneImageColorMatrix>()];
        MemoryMarshal.Write(payload, in image);
        MemoryMarshal.Write(
            payload[Unsafe.SizeOf<NativeSceneImageDraw>()..],
            in colorMatrix);
        return TryDrawImage(
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);
    }

    public bool TryDrawImage(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneImageDraw image,
        in NativeSceneImageSamplingOptions samplingOptions,
        in NativeSceneImageColorMatrix colorMatrix,
        uint stateIndex = uint.MaxValue)
    {
        NativeSceneImageFlags suffixFlags = image.Flags &
            (NativeSceneImageFlags.ColorMatrix | NativeSceneImageFlags.Effect);
        if (!image.HasCanonicalSampling ||
            image.Sampling != NativeImageSampling.Cubic ||
            suffixFlags != NativeSceneImageFlags.ColorMatrix ||
            !samplingOptions.HasCanonicalFields ||
            !colorMatrix.HasCanonicalFields)
        {
            return false;
        }
        Span<byte> payload = stackalloc byte[
            Unsafe.SizeOf<NativeSceneImageDraw>() +
            Unsafe.SizeOf<NativeSceneImageSamplingOptions>() +
            Unsafe.SizeOf<NativeSceneImageColorMatrix>()];
        int offset = 0;
        MemoryMarshal.Write(payload, in image);
        offset += Unsafe.SizeOf<NativeSceneImageDraw>();
        MemoryMarshal.Write(payload[offset..], in samplingOptions);
        offset += Unsafe.SizeOf<NativeSceneImageSamplingOptions>();
        MemoryMarshal.Write(payload[offset..], in colorMatrix);
        return TryDrawImage(
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);
    }

    public bool TryDrawImage(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneImageDraw image,
        in NativeSceneImageEffect effect,
        uint stateIndex = uint.MaxValue)
    {
        NativeSceneImageFlags suffixFlags = image.Flags &
            (NativeSceneImageFlags.ColorMatrix | NativeSceneImageFlags.Effect);
        if (!image.HasCanonicalSampling ||
            image.Sampling == NativeImageSampling.Cubic ||
            suffixFlags != NativeSceneImageFlags.Effect ||
            !effect.HasCanonicalFields)
        {
            return false;
        }
        Span<byte> payload = stackalloc byte[
            Unsafe.SizeOf<NativeSceneImageDraw>() +
            Unsafe.SizeOf<NativeSceneImageEffect>()];
        MemoryMarshal.Write(payload, in image);
        MemoryMarshal.Write(
            payload[Unsafe.SizeOf<NativeSceneImageDraw>()..],
            in effect);
        return TryDrawImage(
            commandId,
            resourceIndex,
            bounds,
            payload,
            stateIndex);
    }

    public bool TryDrawImagePatches(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneImageDraw image,
        scoped ReadOnlySpan<NativeSceneImagePatch> patches,
        NativeSceneImageSamplingOptions? samplingOptions = null,
        NativeSceneImageColorMatrix? colorMatrix = null,
        NativeSceneImageEffect? effect = null,
        uint stateIndex = uint.MaxValue)
    {
        bool wantsSampling = image.Sampling == NativeImageSampling.Cubic;
        bool wantsMatrix =
            (image.Flags & NativeSceneImageFlags.ColorMatrix) != 0;
        bool wantsEffect =
            (image.Flags & NativeSceneImageFlags.Effect) != 0;
        if (!image.HasCanonicalSampling ||
            (image.Flags & NativeSceneImageFlags.PatchBatch) == 0 ||
            patches.IsEmpty || patches.Length > 65_536 ||
            wantsSampling != samplingOptions.HasValue ||
            wantsMatrix != colorMatrix.HasValue ||
            wantsEffect != effect.HasValue || wantsMatrix && wantsEffect ||
            samplingOptions is { } validSampling &&
                !validSampling.HasCanonicalFields ||
            colorMatrix is { } validMatrix && !validMatrix.HasCanonicalFields ||
            effect is { } validEffect && !validEffect.HasCanonicalFields)
        {
            return false;
        }
        foreach (ref readonly NativeSceneImagePatch patch in patches)
        {
            if (!patch.HasCanonicalFields ||
                patch.Kind > NativeSceneImagePatchKind.AtlasColor ||
                patch.ColorBlendMode >
                    NativeImagePatchColorBlendMode.Luminosity)
            {
                return false;
            }
        }

        int originalArenaSize = _arenaSize;
        int relativeOffset = checked((int)Align8(_arenaSize));
        int payloadSize = checked(
            Unsafe.SizeOf<NativeSceneImageDraw>() +
            (wantsSampling
                ? Unsafe.SizeOf<NativeSceneImageSamplingOptions>()
                : 0) +
            (wantsMatrix ? Unsafe.SizeOf<NativeSceneImageColorMatrix>() : 0) +
            (wantsEffect ? Unsafe.SizeOf<NativeSceneImageEffect>() : 0) +
            Unsafe.SizeOf<NativeSceneImagePatchBatch>() +
            patches.Length * Unsafe.SizeOf<NativeSceneImagePatch>());
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + end > _destination.Length)
        {
            return false;
        }

        int absoluteOffset = _arenaOffset + relativeOffset;
        int cursor = absoluteOffset;
        Write(cursor, in image);
        cursor += Unsafe.SizeOf<NativeSceneImageDraw>();
        if (samplingOptions is { } samplingValue)
        {
            Write(cursor, in samplingValue);
            cursor += Unsafe.SizeOf<NativeSceneImageSamplingOptions>();
        }
        if (colorMatrix is { } matrixValue)
        {
            Write(cursor, in matrixValue);
            cursor += Unsafe.SizeOf<NativeSceneImageColorMatrix>();
        }
        if (effect is { } effectValue)
        {
            Write(cursor, in effectValue);
            cursor += Unsafe.SizeOf<NativeSceneImageEffect>();
        }
        var batch = new NativeSceneImagePatchBatch(
            checked((uint)patches.Length));
        Write(cursor, in batch);
        cursor += Unsafe.SizeOf<NativeSceneImagePatchBatch>();
        MemoryMarshal.AsBytes(patches).CopyTo(
            _destination.Slice(
                cursor,
                patches.Length * Unsafe.SizeOf<NativeSceneImagePatch>()));
        _arenaSize = end;
        if (!TryWriteDrawCommand(
                NativeSceneCommandKind.DrawImage,
                commandId,
                resourceIndex,
                bounds,
                checked((uint)absoluteOffset),
                checked((uint)payloadSize),
                stateIndex))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        return true;
    }

    public bool TryBuild(out ReadOnlySpan<byte> stream)
    {
        stream = default;
        if (_built || _stackDepth != 0)
        {
            return false;
        }
        int totalSize = _arenaOffset + _arenaSize;
        var header = new NativeMethods.SceneHeader
        {
            StructSize = HeaderSize,
            Magic = NativeMethods.SceneStreamMagic,
            StreamVersion = NativeMethods.SceneStreamVersion,
            EndianMarker = NativeMethods.SceneStreamEndianMarker,
            TotalSize = (uint)totalSize,
            SceneId = _sceneId,
            Generation = _generation,
            CommandOffset = (uint)_commandOffset,
            CommandCount = (uint)_commandCount,
            CommandStride = CommandSize,
            ResourceOffset = (uint)_resourceOffset,
            ResourceCount = (uint)_resourceCount,
            ResourceStride = ResourceSize,
            ArenaOffset = (uint)_arenaOffset,
            ArenaSize = (uint)_arenaSize
        };
        Write(0, header);
        _built = true;
        stream = _destination[..totalSize];
        return true;
    }

    private bool TryDraw(
        NativeSceneCommandKind kind,
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        scoped ReadOnlySpan<byte> payload,
        uint stateIndex)
    {
        if (_built || _commandCount == _commandCapacity ||
            commandId == 0U || commandId <= _lastCommandId ||
            resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(
                resourceIndex,
                ExpectedResourceKind(kind)) ||
            !HasUsableCommandState(
                stateIndex,
                allowPerPoint: kind == NativeSceneCommandKind.DrawPath) ||
            !IsFiniteBounds(bounds))
        {
            return false;
        }
        int originalArenaSize = _arenaSize;
        if (!TryWriteArena(payload, out uint payloadOffset))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        var command = new NativeMethods.SceneCommand
        {
            StructSize = CommandSize,
            Kind = kind,
            Flags = NativeSceneRecordFlags.Required,
            CommandId = commandId,
            StateIndex = stateIndex,
            ResourceIndex = resourceIndex,
            PayloadOffset = payloadOffset,
            PayloadSize = (uint)payload.Length,
            Bounds = bounds
        };
        Write(_commandOffset + _commandCount++ * CommandSize, command);
        _lastCommandId = commandId;
        return true;
    }

    private bool TryDrawWithBrushes(
        NativeSceneCommandKind kind,
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex)
    {
        if (_built || _commandCount == _commandCapacity ||
            brushIndices.IsEmpty ||
            (uint)brushIndices.Length >
                NativeMethods.SceneMaximumDrawBrushIndices ||
            brushResourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(
                brushResourceIndex,
                NativeSceneResourceKind.BrushTable) ||
            resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(resourceIndex, ExpectedResourceKind(kind)) ||
            brushIndices.Length != GetDrawRecordCount(kind, resourceIndex))
        {
            return false;
        }

        uint brushCount = GetResourceRecordCount<NativeSceneBrush>(
            brushResourceIndex);
        foreach (uint brushIndex in brushIndices)
        {
            if (brushIndex >= brushCount)
            {
                return false;
            }
        }

        int originalArenaSize = _arenaSize;
        int relativeOffset = checked((int)Align8(_arenaSize));
        int payloadSize = checked(
            Unsafe.SizeOf<NativeSceneDrawBrushes>() +
            brushIndices.Length * sizeof(uint));
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + end > _destination.Length)
        {
            return false;
        }
        uint payloadOffset = (uint)(_arenaOffset + relativeOffset);
        var header = new NativeSceneDrawBrushes(
            brushResourceIndex,
            checked((uint)brushIndices.Length));
        Write((int)payloadOffset, header);
        MemoryMarshal.AsBytes(brushIndices).CopyTo(
            _destination.Slice(
                (int)payloadOffset + Unsafe.SizeOf<NativeSceneDrawBrushes>(),
                brushIndices.Length * sizeof(uint)));
        _arenaSize = end;

        if (!TryWriteDrawCommand(
                kind,
                commandId,
                resourceIndex,
                bounds,
                payloadOffset,
                checked((uint)payloadSize),
                stateIndex))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        return true;
    }

    private bool TryDrawMesh3DWithMaterials(
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        in NativeSceneCamera3D camera,
        uint brushResourceIndex,
        scoped ReadOnlySpan<uint> brushIndices,
        uint stateIndex)
    {
        if (_built || _commandCount == _commandCapacity ||
            brushIndices.IsEmpty ||
            (uint)brushIndices.Length >
                NativeMethods.SceneMaximumDrawBrushIndices ||
            brushResourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(
                brushResourceIndex,
                NativeSceneResourceKind.BrushTable) ||
            resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(
                resourceIndex,
                NativeSceneResourceKind.Mesh3DBatch) ||
            brushIndices.Length != checked((int)
                GetResourceRecordCount<NativeSceneMesh3D>(resourceIndex)))
        {
            return false;
        }

        var brushResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            _destination.Slice(
                _resourceOffset + checked((int)brushResourceIndex) *
                    ResourceSize,
                ResourceSize));
        ReadOnlySpan<NativeSceneBrush> brushes = MemoryMarshal.Cast<
            byte,
            NativeSceneBrush>(_destination.Slice(
                checked((int)brushResource.PayloadOffset),
                checked((int)brushResource.PayloadSize)));
        foreach (uint brushIndex in brushIndices)
        {
            if (brushIndex >= (uint)brushes.Length ||
                brushes[(int)brushIndex].Kind is not (
                    NativeSceneBrushKind.Solid or
                    NativeSceneBrushKind.LinearGradient or
                    NativeSceneBrushKind.RadialGradient))
            {
                return false;
            }
        }

        int originalArenaSize = _arenaSize;
        int relativeOffset = checked((int)Align8(_arenaSize));
        int cameraSize = Unsafe.SizeOf<NativeSceneCamera3D>();
        int headerSize = Unsafe.SizeOf<NativeSceneMesh3DMaterials>();
        int payloadSize = checked(
            cameraSize + headerSize + brushIndices.Length * sizeof(uint));
        int end = checked(relativeOffset + payloadSize);
        if (_arenaOffset + end > _destination.Length)
        {
            return false;
        }
        uint payloadOffset = (uint)(_arenaOffset + relativeOffset);
        Write((int)payloadOffset, camera);
        var header = new NativeSceneMesh3DMaterials(
            brushResourceIndex,
            checked((uint)brushIndices.Length));
        Write(checked((int)payloadOffset + cameraSize), header);
        MemoryMarshal.AsBytes(brushIndices).CopyTo(
            _destination.Slice(
                checked((int)payloadOffset + cameraSize + headerSize),
                brushIndices.Length * sizeof(uint)));
        _arenaSize = end;

        if (!TryWriteDrawCommand(
                NativeSceneCommandKind.DrawMesh3DBatch,
                commandId,
                resourceIndex,
                bounds,
                payloadOffset,
                checked((uint)payloadSize),
                stateIndex))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        return true;
    }

    private bool TryWriteDrawCommand(
        NativeSceneCommandKind kind,
        ulong commandId,
        uint resourceIndex,
        NativeImageRect bounds,
        uint payloadOffset,
        uint payloadSize,
        uint stateIndex,
        NativeSceneRecordFlags flags = NativeSceneRecordFlags.Required)
    {
        if (_built || _commandCount == _commandCapacity ||
            commandId == 0U || commandId <= _lastCommandId ||
            resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(resourceIndex, ExpectedResourceKind(kind)) ||
            !HasUsableCommandState(
                stateIndex,
                allowPerPoint: kind == NativeSceneCommandKind.DrawPath) ||
            !IsFiniteBounds(bounds))
        {
            return false;
        }
        var command = new NativeMethods.SceneCommand
        {
            StructSize = CommandSize,
            Kind = kind,
            Flags = flags,
            CommandId = commandId,
            StateIndex = stateIndex,
            ResourceIndex = resourceIndex,
            PayloadOffset = payloadOffset,
            PayloadSize = payloadSize,
            Bounds = bounds
        };
        Write(_commandOffset + _commandCount++ * CommandSize, command);
        _lastCommandId = commandId;
        return true;
    }

    private bool TryPushControl(
        NativeSceneCommandKind kind,
        ulong commandId,
        bool isLayer,
        uint stateIndex,
        bool materializedLayer = false,
        ReadOnlySpan<byte> payload = default)
    {
        int originalArenaSize = _arenaSize;
        if ((uint)_stackDepth == NativeMethods.SceneMaximumStackDepth ||
            (materializedLayer &&
                (uint)_materializedLayerDepth ==
                    NativeMethods.SceneMaximumMaterializedLayers) ||
            !HasUsableCommandState(stateIndex, allowPerPoint: true))
        {
            return false;
        }
        if (!TryWriteArena(payload, out uint payloadOffset) ||
            !TryWriteControl(
                kind,
                commandId,
                stateIndex,
                payloadOffset,
                (uint)payload.Length))
        {
            _arenaSize = originalArenaSize;
            return false;
        }
        if (isLayer)
        {
            _layerStackBits |= 1UL << _stackDepth;
            if (materializedLayer)
            {
                _materializedLayerStackBits |= 1UL << _stackDepth;
                ++_materializedLayerDepth;
            }
        }
        ++_stackDepth;
        return true;
    }

    private bool TryPopControl(
        NativeSceneCommandKind kind,
        ulong commandId,
        bool isLayer)
    {
        if (_stackDepth == 0)
        {
            return false;
        }
        bool topIsLayer =
            (_layerStackBits & (1UL << (_stackDepth - 1))) != 0U;
        if (topIsLayer != isLayer ||
            !TryWriteControl(
                kind,
                commandId,
                NativeMethods.SceneNoIndex))
        {
            return false;
        }
        bool topIsMaterializedLayer =
            (_materializedLayerStackBits &
                (1UL << (_stackDepth - 1))) != 0U;
        --_stackDepth;
        _materializedLayerDepth -= topIsMaterializedLayer ? 1 : 0;
        _layerStackBits &= ~(1UL << _stackDepth);
        _materializedLayerStackBits &= ~(1UL << _stackDepth);
        return true;
    }

    private bool TryWriteControl(
        NativeSceneCommandKind kind,
        ulong commandId,
        uint stateIndex,
        uint payloadOffset = 0U,
        uint payloadSize = 0U)
    {
        if (_built || _commandCount == _commandCapacity ||
            commandId == 0U || commandId <= _lastCommandId)
        {
            return false;
        }
        var command = new NativeMethods.SceneCommand
        {
            StructSize = CommandSize,
            Kind = kind,
            Flags = NativeSceneRecordFlags.Required,
            CommandId = commandId,
            StateIndex = stateIndex,
            ResourceIndex = NativeMethods.SceneNoIndex,
            PayloadOffset = payloadOffset,
            PayloadSize = payloadSize
        };
        Write(_commandOffset + _commandCount++ * CommandSize, command);
        _lastCommandId = commandId;
        return true;
    }

    private bool TryWriteArena(
        scoped ReadOnlySpan<byte> source,
        out uint absoluteOffset)
    {
        absoluteOffset = 0U;
        if (source.IsEmpty)
        {
            return true;
        }
        int relativeOffset = checked((int)Align8(_arenaSize));
        int end = checked(relativeOffset + source.Length);
        if (_arenaOffset + end > _destination.Length)
        {
            return false;
        }
        source.CopyTo(
            _destination.Slice(_arenaOffset + relativeOffset, source.Length));
        _arenaSize = end;
        absoluteOffset = (uint)(_arenaOffset + relativeOffset);
        return true;
    }

    private void Write<T>(int offset, in T value)
        where T : unmanaged
    {
        Span<byte> destination = _destination.Slice(
            offset,
            Unsafe.SizeOf<T>());
        MemoryMarshal.Write(destination, in value);
    }

    private readonly bool ResourceHasKind(
        uint resourceIndex,
        NativeSceneResourceKind kind)
    {
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            _destination.Slice(
                _resourceOffset + checked((int)resourceIndex) * ResourceSize,
                ResourceSize));
        return resource.Kind == kind;
    }

    private readonly bool HasUsableCommandState(
        uint stateIndex,
        bool allowPerPoint = false)
    {
        if (stateIndex == NativeMethods.SceneNoIndex)
            return true;
        if (!TryReadState(stateIndex, out NativeSceneState state))
            return false;
        if ((state.Flags & NativeSceneStateFlags.GuidelineSet) == 0)
            return true;
        return TryReadGuidelineFlags(
                state.GuidelineResourceIndex,
                out NativeSceneGuidelineSetFlags guidelineFlags) &&
            (guidelineFlags &
                NativeSceneGuidelineSetFlags.CompositeOnly) == 0 &&
            (allowPerPoint || (guidelineFlags &
                NativeSceneGuidelineSetFlags.PerPoint) == 0);
    }

    private readonly bool TryReadState(
        uint resourceIndex,
        out NativeSceneState state)
    {
        state = default;
        if (resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(resourceIndex, NativeSceneResourceKind.State))
        {
            return false;
        }
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            _destination.Slice(
                _resourceOffset + checked((int)resourceIndex) * ResourceSize,
                ResourceSize));
        if (resource.PayloadSize !=
            checked((uint)Unsafe.SizeOf<NativeSceneState>()))
        {
            return false;
        }
        state = MemoryMarshal.Read<NativeSceneState>(
            _destination.Slice(
                checked((int)resource.PayloadOffset),
                Unsafe.SizeOf<NativeSceneState>()));
        return true;
    }

    private readonly bool TryReadGuidelineFlags(
        uint resourceIndex,
        out NativeSceneGuidelineSetFlags flags)
    {
        flags = NativeSceneGuidelineSetFlags.None;
        if (resourceIndex >= (uint)_resourceCount ||
            !ResourceHasKind(
                resourceIndex,
                NativeSceneResourceKind.GuidelineSet))
        {
            return false;
        }
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            _destination.Slice(
                _resourceOffset + checked((int)resourceIndex) * ResourceSize,
                ResourceSize));
        if (resource.PayloadSize <
            checked((uint)Unsafe.SizeOf<NativeSceneGuidelineSetHeader>()))
        {
            return false;
        }
        var header = MemoryMarshal.Read<NativeSceneGuidelineSetHeader>(
            _destination.Slice(
                checked((int)resource.PayloadOffset),
                Unsafe.SizeOf<NativeSceneGuidelineSetHeader>()));
        const NativeSceneGuidelineSetFlags knownFlags =
            NativeSceneGuidelineSetFlags.CompositeOnly |
            NativeSceneGuidelineSetFlags.PerPoint;
        bool multiple = header.GuidelineXCount > 1U ||
            header.GuidelineYCount > 1U;
        ulong coordinateCount =
            (ulong)header.GuidelineXCount + header.GuidelineYCount;
        ulong expectedSize =
            (uint)Unsafe.SizeOf<NativeSceneGuidelineSetHeader>() +
            coordinateCount * sizeof(double);
        if (header.StructSize !=
                Unsafe.SizeOf<NativeSceneGuidelineSetHeader>() ||
            (header.Flags & ~knownFlags) != 0 ||
            multiple != (header.Flags != NativeSceneGuidelineSetFlags.None) ||
            (header.Flags != NativeSceneGuidelineSetFlags.None &&
                ((uint)header.Flags & ((uint)header.Flags - 1U)) != 0) ||
            header.GuidelineXCount >
                NativeMethods.SceneMaximumGuidelinesPerAxis ||
            header.GuidelineYCount >
                NativeMethods.SceneMaximumGuidelinesPerAxis ||
            expectedSize != resource.PayloadSize)
        {
            return false;
        }
        ReadOnlySpan<double> coordinates = MemoryMarshal.Cast<byte, double>(
            _destination.Slice(
                checked((int)resource.PayloadOffset) +
                    Unsafe.SizeOf<NativeSceneGuidelineSetHeader>(),
                checked((int)(coordinateCount * sizeof(double)))));
        int xCount = checked((int)header.GuidelineXCount);
        if (!AreStaticGuidelinesOrdered(coordinates[..xCount]) ||
            !AreStaticGuidelinesOrdered(coordinates[xCount..]))
        {
            return false;
        }
        flags = header.Flags;
        return true;
    }

    private readonly uint GetResourceRecordCount<T>(uint resourceIndex)
        where T : unmanaged
    {
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            _destination.Slice(
                _resourceOffset + checked((int)resourceIndex) * ResourceSize,
                ResourceSize));
        return resource.PayloadSize / checked((uint)Unsafe.SizeOf<T>());
    }

    private readonly bool ResourceHasFlags(
        uint resourceIndex,
        NativeSceneRecordFlags flags)
    {
        if (resourceIndex >= (uint)_resourceCount)
            return false;
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            _destination.Slice(
                _resourceOffset + checked((int)resourceIndex) * ResourceSize,
                ResourceSize));
        return (resource.Flags & flags) == flags;
    }

    private readonly int GetDrawRecordCount(
        NativeSceneCommandKind kind,
        uint resourceIndex) => kind switch
        {
            NativeSceneCommandKind.DrawAnalytic => checked((int)
                GetResourceRecordCount<NativeAnalyticPrimitive>(
                    resourceIndex)),
            NativeSceneCommandKind.DrawGeometry => checked((int)
                GetResourceRecordCount<NativeGeometryPrimitive>(
                    resourceIndex)),
            NativeSceneCommandKind.DrawPointBatch => checked((int)
                GetResourceRecordCount<NativeScenePointBatch>(
                    resourceIndex)),
            NativeSceneCommandKind.DrawVertexMesh => checked((int)
                GetResourceRecordCount<NativeSceneVertexMesh>(
                    resourceIndex)),
            NativeSceneCommandKind.DrawStrokeBatch => checked((int)
                GetResourceRecordCount<NativeSceneStroke>(
                    resourceIndex)),
            NativeSceneCommandKind.DrawPath => checked((int)
                GetResourceRecordCount<NativeScenePathFill>(
                    resourceIndex)),
            _ => 0
        };

    private readonly bool HasOptionalResourceKind(
        uint resourceIndex,
        NativeSceneResourceKind kind) =>
        resourceIndex == NativeMethods.SceneNoIndex ||
        (resourceIndex < (uint)_resourceCount &&
            ResourceHasKind(resourceIndex, kind));

    private static NativeSceneResourceKind ExpectedResourceKind(
        NativeSceneCommandKind kind) => kind switch
        {
            NativeSceneCommandKind.DrawAnalytic =>
                NativeSceneResourceKind.AnalyticBatch,
            NativeSceneCommandKind.DrawPath =>
                NativeSceneResourceKind.PathBatch,
            NativeSceneCommandKind.DrawGlyphRun =>
                NativeSceneResourceKind.GlyphRun,
            NativeSceneCommandKind.DrawPaintedGlyphRun =>
                NativeSceneResourceKind.GlyphRun,
            NativeSceneCommandKind.DrawRgbGlyphRun =>
                NativeSceneResourceKind.GlyphRun,
            NativeSceneCommandKind.DrawImage =>
                NativeSceneResourceKind.Image,
            NativeSceneCommandKind.DrawGeometry =>
                NativeSceneResourceKind.GeometryBatch,
            NativeSceneCommandKind.DrawPointBatch =>
                NativeSceneResourceKind.PointBatch,
            NativeSceneCommandKind.DrawVertexMesh =>
                NativeSceneResourceKind.VertexMesh,
            NativeSceneCommandKind.DrawStrokeBatch =>
                NativeSceneResourceKind.StrokeBatch,
            NativeSceneCommandKind.DrawLine3DBatch =>
                NativeSceneResourceKind.Line3DBatch,
            NativeSceneCommandKind.DrawMesh3DBatch =>
                NativeSceneResourceKind.Mesh3DBatch,
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

    private static bool IsKnownResource(NativeSceneResourceKind kind) =>
        kind is >= NativeSceneResourceKind.AnalyticBatch and
            <= NativeSceneResourceKind.PerspectiveComposite;

    private static bool IsValidBrushTable(
        ReadOnlySpan<NativeSceneBrush> brushes,
        ReadOnlySpan<NativeSceneGradientStop> gradientStops,
        bool validateGradientStops = true)
    {
        if (validateGradientStops)
        {
            foreach (ref readonly NativeSceneGradientStop stop in gradientStops)
            {
                if (!stop.HasCanonicalReservedFields ||
                    !IsFinite(stop.Color) || !float.IsFinite(stop.Offset))
                {
                    return false;
                }
            }
        }

        foreach (ref readonly NativeSceneBrush brush in brushes)
        {
            uint spread = (uint)brush.Spread;
            uint baseSpread = spread & NativeSceneBrush.GradientSpreadMask;
            bool padOutsideColors =
                (spread & NativeSceneBrush.PadOutsideColorsFlag) != 0U;
            bool conicalOutsideColor =
                (spread & NativeSceneBrush.ConicalOutsideColorFlag) != 0U;
            bool conical = brush.Kind ==
                NativeSceneBrushKind.TwoPointConicalGradient;
            bool perlin = brush.Kind == NativeSceneBrushKind.PerlinNoise;
            bool hatchSet = brush.Kind == NativeSceneBrushKind.HatchPatternSet;
            bool supported = brush.Kind is
                NativeSceneBrushKind.Solid or
                NativeSceneBrushKind.LinearGradient or
                NativeSceneBrushKind.RadialGradient or
                NativeSceneBrushKind.HatchPattern or
                NativeSceneBrushKind.CrossHatch or
                NativeSceneBrushKind.TwoPointConicalGradient or
                NativeSceneBrushKind.SweepGradient or
                NativeSceneBrushKind.PerlinNoise or
                NativeSceneBrushKind.TilePattern or
                NativeSceneBrushKind.PathGradient or
                NativeSceneBrushKind.HatchPatternSet;
            bool gradient = brush.Kind is
                NativeSceneBrushKind.LinearGradient or
                NativeSceneBrushKind.RadialGradient or
                NativeSceneBrushKind.TwoPointConicalGradient or
                NativeSceneBrushKind.SweepGradient or
                NativeSceneBrushKind.PathGradient;
            if (!supported || !brush.HasCanonicalReservedFields ||
                !float.IsFinite(brush.Opacity) ||
                brush.Opacity is < 0f or > 1f ||
                !IsFinite(brush.StartPoint) ||
                !IsFinite(brush.EndPoint) ||
                !IsFinite(brush.Center) ||
                !float.IsFinite(brush.Radius) ||
                !float.IsFinite(brush.RadiusY) ||
                !IsFinite(brush.Color0) || !IsFinite(brush.Color1) ||
                !IsFinite(brush.Color2) || !IsFinite(brush.Color3) ||
                !IsFinite(brush.Color4) || !IsFinite(brush.Color5) ||
                !IsFinite(brush.Color6) || !IsFinite(brush.Color7) ||
                !IsFinite(brush.Offsets0) || !IsFinite(brush.Offsets1) ||
                !IsFinite(brush.CoordinateTransform0) ||
                !IsFinite(brush.CoordinateTransform1) ||
                brush.CoordinateTransform0.W != 0f ||
                brush.CoordinateTransform1.W != 0f ||
                (uint)brush.Interpolation >
                    (uint)NativeSceneGradientInterpolation.ScRgb ||
                (!hatchSet && baseSpread >
                    (uint)NativeSceneGradientSpread.PadUnitInterval) ||
                (!hatchSet && baseSpread == (uint)NativeSceneGradientSpread.PadUnitInterval &&
                    brush.Kind is not (NativeSceneBrushKind.LinearGradient or NativeSceneBrushKind.RadialGradient)) ||
                (conicalOutsideColor && !conical) ||
                (padOutsideColors && (!gradient || baseSpread !=
                    (uint)NativeSceneGradientSpread.Pad)))
            {
                return false;
            }
            if (perlin)
            {
                uint tableRecordCount = brush.StopCount == 0U ||
                    brush.Interpolation ==
                        NativeSceneGradientInterpolation.SRgb
                    ? 0U
                    : NativeSceneBrush.PerlinTableRecordCount;
                if (brush.StopCount > NativeSceneBrush.MaximumPerlinOctaves ||
                    padOutsideColors || conicalOutsideColor ||
                    baseSpread > 1U ||
                    (tableRecordCount == 0U && brush.StopOffset != 0U) ||
                    brush.StopOffset > (uint)gradientStops.Length ||
                    tableRecordCount >
                        (uint)gradientStops.Length - brush.StopOffset)
                {
                    return false;
                }
                continue;
            }
            if (hatchSet)
            {
                if (!IsValidHatchPatternSet(brush, gradientStops))
                    return false;
                continue;
            }
            if (!gradient)
            {
                bool hatch = brush.Kind is
                    NativeSceneBrushKind.HatchPattern or
                    NativeSceneBrushKind.CrossHatch;
                bool tilePattern = brush.Kind == NativeSceneBrushKind.TilePattern;
                if ((!tilePattern && (brush.StopCount != 0U || brush.StopOffset != 0U)) ||
                    spread != 0U || brush.Interpolation !=
                        NativeSceneGradientInterpolation.SRgb ||
                    (hatch && (brush.Center.X <= 0f ||
                        brush.Center.Y < 0f)))
                {
                    return false;
                }
                continue;
            }
            if (brush.StopCount == 0U ||
                brush.StopOffset > (uint)gradientStops.Length ||
                brush.StopCount >
                    (uint)gradientStops.Length - brush.StopOffset)
            {
                return false;
            }
            if (brush.Kind == NativeSceneBrushKind.PathGradient)
            {
                uint boundaryCount = (uint)brush.Radius;
                uint curveCount = (uint)brush.RadiusY;
                if (brush.Radius != boundaryCount ||
                    boundaryCount is < 2U or > NativeSceneBrush.MaximumPathGradientBoundaryPoints ||
                    brush.RadiusY != curveCount || curveCount == 0U ||
                    brush.StopCount != boundaryCount * 2U + curveCount ||
                    (brush.Color1.X != 0f && brush.Color1.X != 1f))
                {
                    return false;
                }
            }
            float previous = float.NegativeInfinity;
            for (uint index = 0U; index < brush.StopCount; index++)
            {
                float offset = gradientStops[
                    checked((int)(brush.StopOffset + index))].Offset;
                if (offset < previous)
                {
                    return false;
                }
                previous = offset;
            }
        }
        return true;
    }

    private static bool IsValidHatchPatternSet(
        in NativeSceneBrush brush,
        ReadOnlySpan<NativeSceneGradientStop> records)
    {
        uint familyCount = (uint)brush.Spread;
        if (familyCount == 0U || brush.Radius < 0f || brush.RadiusY != 0f ||
            brush.Interpolation != NativeSceneGradientInterpolation.SRgb ||
            familyCount > uint.MaxValue / 4U ||
            brush.StopCount != familyCount * 4U ||
            brush.StopOffset > (uint)records.Length ||
            brush.StopCount > (uint)records.Length - brush.StopOffset)
            return false;

        for (uint family = 0U; family < familyCount; family++)
        {
            int start = checked((int)(brush.StopOffset + family * 4U));
            NativeSceneGradientStop record0 = records[start];
            NativeSceneGradientStop record1 = records[start + 1];
            NativeSceneGradientStop record2 = records[start + 2];
            NativeSceneGradientStop record3 = records[start + 3];
            float directionLength =
                (record0.Color.Z * record0.Color.Z) +
                (record0.Color.W * record0.Color.W);
            float dashCountValue = record1.Color.Z;
            if (record0.Offset <= 0f || brush.Radius > record0.Offset ||
                MathF.Abs(directionLength - 1f) > 0.001f ||
                dashCountValue < 0f || dashCountValue > 6f ||
                MathF.Floor(dashCountValue) != dashCountValue ||
                record1.Color.W != 0f || record1.Offset != 0f ||
                record3.Color.Y != 0f || record3.Color.Z != 0f ||
                record3.Color.W != 0f || record3.Offset != 0f)
                return false;
            int dashCount = (int)dashCountValue;
            float period = 0f;
            bool draws = false;
            for (int dash = 0; dash < dashCount; dash++)
            {
                float value = dash switch
                {
                    0 => record2.Color.X,
                    1 => record2.Color.Y,
                    2 => record2.Color.Z,
                    3 => record2.Color.W,
                    4 => record2.Offset,
                    _ => record3.Color.X,
                };
                period += MathF.Abs(value);
                draws |= value >= 0f;
            }
            for (int dash = dashCount; dash < 6; dash++)
            {
                float unused = dash switch
                {
                    0 => record2.Color.X,
                    1 => record2.Color.Y,
                    2 => record2.Color.Z,
                    3 => record2.Color.W,
                    4 => record2.Offset,
                    _ => record3.Color.X,
                };
                if (unused != 0f)
                    return false;
            }
            float tolerance = MathF.Max(1f, period) * 0.00001f;
            if ((dashCount == 0 && record1.Color.Y != 0f) ||
                (dashCount != 0 && (!draws || period <= 0f ||
                    MathF.Abs(period - record1.Color.Y) > tolerance)))
                return false;
        }
        return true;
    }

    private static bool IsFiniteBounds(NativeImageRect bounds) =>
        float.IsFinite(bounds.X) && float.IsFinite(bounds.Y) &&
        float.IsFinite(bounds.Width) && float.IsFinite(bounds.Height) &&
        bounds.Width >= 0f && bounds.Height >= 0f;

    private static bool IsValidLayer(in NativeSceneLayer layer)
    {
        const NativeSceneLayerFlags knownFlags =
            NativeSceneLayerFlags.Bounds |
            NativeSceneLayerFlags.Backdrop |
            NativeSceneLayerFlags.ForceIsolation |
            NativeSceneLayerFlags.CacheContent |
            NativeSceneLayerFlags.CacheLocalSpace |
            NativeSceneLayerFlags.CacheNearest |
            NativeSceneLayerFlags.CacheFant |
            NativeSceneLayerFlags.CompositeState | NativeSceneLayerFlags.CacheTile |
            NativeSceneLayerFlags.CacheShared | NativeSceneLayerFlags.AliasedCompositeBounds |
            NativeSceneLayerFlags.InitializeFromBackground | NativeSceneLayerFlags.IgnoreAlpha |
            NativeSceneLayerFlags.LinearByteOpacity | NativeSceneLayerFlags.Perspective;
        bool perspective = (layer.Flags & NativeSceneLayerFlags.Perspective) != 0;
        bool sourceLayerPolicy =
            (layer.Flags & (NativeSceneLayerFlags.InitializeFromBackground | NativeSceneLayerFlags.IgnoreAlpha |
                NativeSceneLayerFlags.LinearByteOpacity)) != 0;
        bool aliasedComposite =
            (layer.Flags & NativeSceneLayerFlags.AliasedCompositeBounds) != 0;
        bool localCache =
            (layer.Flags & NativeSceneLayerFlags.CacheLocalSpace) != 0;
        bool explicitCompositeState =
            (layer.Flags & NativeSceneLayerFlags.CompositeState) != 0;
        bool hasBounds =
            (layer.Flags & NativeSceneLayerFlags.Bounds) != 0;
        bool canonicalBounds = hasBounds ||
            (layer.Bounds.X == 0f && layer.Bounds.Y == 0f &&
                layer.Bounds.Width == 0f && layer.Bounds.Height == 0f);
        return layer.StructSize == Unsafe.SizeOf<NativeSceneLayer>() &&
            (layer.Flags & ~knownFlags) == 0 &&
            IsFiniteBounds(layer.Bounds) && canonicalBounds &&
            float.IsFinite(layer.Opacity) &&
            layer.Opacity is >= 0f and <= 1f &&
            (uint)layer.BlendMode <= (uint)GpuBlendMode.Modulate &&
            (!aliasedComposite ||
                (layer.Flags == (NativeSceneLayerFlags.Bounds | NativeSceneLayerFlags.AliasedCompositeBounds) &&
                    layer.BlendMode == GpuBlendMode.Src && layer.Opacity == 1f &&
                    layer.MaskResourceIndex == NativeMethods.SceneNoIndex &&
                    layer.EffectResourceIndex == NativeMethods.SceneNoIndex &&
                    layer.ContentRevision == 0 && layer.CompositeRevision == 0)) &&
            (!sourceLayerPolicy ||
                ((layer.Flags & ~(NativeSceneLayerFlags.Bounds |
                        NativeSceneLayerFlags.ForceIsolation |
                        NativeSceneLayerFlags.InitializeFromBackground | NativeSceneLayerFlags.IgnoreAlpha |
                        NativeSceneLayerFlags.LinearByteOpacity)) == 0 &&
                    layer.BlendMode == GpuBlendMode.SrcOver &&
                    layer.EffectResourceIndex == NativeMethods.SceneNoIndex &&
                    layer.ContentRevision == 0 && layer.CompositeRevision == 0)) &&
            (!explicitCompositeState ||
                (!localCache && RequiresMaterialization(layer))) &&
            ((layer.Flags & NativeSceneLayerFlags.CacheShared) == 0 || localCache) &&
            ((layer.Flags & NativeSceneLayerFlags.CacheContent) == 0 ||
                ((layer.Flags & NativeSceneLayerFlags.Backdrop) == 0 &&
                    layer.ContentRevision != 0 &&
                    layer.CompositeRevision != 0)) &&
            (!localCache ||
                ((layer.Flags & (NativeSceneLayerFlags.CacheContent |
                        NativeSceneLayerFlags.Bounds)) ==
                    (NativeSceneLayerFlags.CacheContent |
                        NativeSceneLayerFlags.Bounds) &&
                    layer.Bounds.X == 0f && layer.Bounds.Y == 0f &&
                    layer.Bounds.Width > 0f && layer.Bounds.Height > 0f &&
                    layer.BlendMode == GpuBlendMode.SrcOver &&
                    layer.EffectResourceIndex == NativeMethods.SceneNoIndex)) &&
            ((layer.Flags & (NativeSceneLayerFlags.CacheNearest |
                    NativeSceneLayerFlags.CacheFant)) == 0 || localCache) &&
            (layer.Flags & (NativeSceneLayerFlags.CacheNearest |
                    NativeSceneLayerFlags.CacheFant)) !=
                (NativeSceneLayerFlags.CacheNearest |
                    NativeSceneLayerFlags.CacheFant) &&
            ((layer.Flags & NativeSceneLayerFlags.CacheTile) == 0 ||
                (localCache &&
                    !perspective &&
                    layer.TileCompositeResourceIndex != NativeMethods.SceneNoIndex)) &&
            (!perspective ||
                (hasBounds && !localCache &&
                    (layer.Flags & NativeSceneLayerFlags.Backdrop) == 0 &&
                    layer.Bounds.X == 0f && layer.Bounds.Y == 0f &&
                    layer.Bounds.Width > 0f && layer.Bounds.Height > 0f &&
                    layer.TileCompositeResourceIndex != NativeMethods.SceneNoIndex)) &&
            layer.HasCanonicalReservedFields;
    }

    private readonly bool HasValidCompositeState(
        in NativeSceneLayer layer)
    {
        bool localCache =
            (layer.Flags & NativeSceneLayerFlags.CacheLocalSpace) != 0;
        bool explicitCompositeState =
            (layer.Flags & NativeSceneLayerFlags.CompositeState) != 0;
        if (!localCache && !explicitCompositeState)
            return true;
        bool tileCache = (layer.Flags & NativeSceneLayerFlags.CacheTile) != 0;
        uint resourceIndex = layer.CompositeStateResourceIndex;
        if (!TryReadState(resourceIndex, out NativeSceneState state))
            return false;
        NativeSceneStateFlags supportedFlags = localCache && !tileCache
            ? NativeSceneStateFlags.ClipRect |
                NativeSceneStateFlags.GuidelineSet
            : NativeSceneStateFlags.ClipRect;
        bool guidelinesAreValid =
            (state.Flags & NativeSceneStateFlags.GuidelineSet) == 0 ||
            TryReadGuidelineFlags(
                state.GuidelineResourceIndex,
                out _);
        bool hasClip =
            (state.Flags & NativeSceneStateFlags.ClipRect) != 0;
        bool canonicalClip = hasClip ||
            (state.ClipRect.X == 0f && state.ClipRect.Y == 0f &&
                state.ClipRect.Width == 0f &&
                state.ClipRect.Height == 0f);
        return state.StructSize == Unsafe.SizeOf<NativeSceneState>() &&
            state.HasCanonicalReservedFields &&
            (state.Flags & ~supportedFlags) == 0 &&
            IsFinite(state.Transform) &&
            ((localCache && !tileCache) || state.Transform == Matrix3x2.Identity) &&
            state.Opacity == 1f &&
            IsFiniteBounds(state.ClipRect) && canonicalClip &&
            state.MaskResourceIndex == 0U && guidelinesAreValid;
    }

    private static bool IsValidLayerMask(in NativeSceneLayerMask mask)
    {
        const uint axisClipFlag = (uint)NativeSceneLayerMaskFlags.AxisClipArea;
        bool exactClip = (mask.Flags & axisClipFlag) == 0U ||
            (mask.Transform == Matrix3x2.Identity && mask.Opacity == 1f &&
             mask.CornerRadiiX == Vector4.Zero && mask.CornerRadiiY == Vector4.Zero);
        bool finiteRadii =
            IsFiniteNonnegative(mask.CornerRadiiX) &&
            IsFiniteNonnegative(mask.CornerRadiiY);
        float determinant = mask.Transform.GetDeterminant();
        bool inverseIsRepresentable = Matrix3x2.Invert(
            mask.Transform,
            out Matrix3x2 inverse) && IsFinite(inverse);
        return mask.StructSize == Unsafe.SizeOf<NativeSceneLayerMask>() &&
            mask.Kind == NativeSceneLayerMaskKind.RoundedRectangle &&
            (mask.Flags & ~axisClipFlag) == 0U && exactClip && mask.HasCanonicalReservedFields &&
            IsFinitePositive(mask.Bounds) &&
            IsFinite(mask.Transform) && float.IsFinite(determinant) &&
            MathF.Abs(determinant) > 0.000001f && inverseIsRepresentable &&
            finiteRadii &&
            float.IsFinite(mask.Opacity) &&
            mask.Opacity is >= 0f and <= 1f;
    }

    private static bool IsValidLayerCoverageMask(
        in NativeSceneLayerCoverageMask mask,
        int coverageLength)
    {
        float determinant = mask.Transform.GetDeterminant();
        bool inverseIsRepresentable = Matrix3x2.Invert(
            mask.Transform,
            out Matrix3x2 inverse) && IsFinite(inverse);
        ulong requiredBytes = mask.Height == 0U
            ? 0U
            : (ulong)mask.RowBytes * (mask.Height - 1U) + mask.Width;
        return mask.StructSize ==
                Unsafe.SizeOf<NativeSceneLayerCoverageMask>() &&
            mask.Kind == NativeSceneLayerMaskKind.CoverageBitmap &&
            mask.Flags == 0U && mask.HasCanonicalReservedFields &&
            mask.Width is > 0U and <= 16384U &&
            mask.Height is > 0U and <= 16384U &&
            mask.RowBytes >= mask.Width &&
            mask.Sampling is NativeImageSampling.Nearest or
                NativeImageSampling.Linear &&
            requiredBytes == (ulong)coverageLength &&
            IsFinitePositive(mask.Bounds) && IsFinite(mask.Transform) &&
            float.IsFinite(determinant) &&
            MathF.Abs(determinant) > 0.000001f && inverseIsRepresentable &&
            float.IsFinite(mask.Opacity) &&
            mask.Opacity is >= 0f and <= 1f;
    }

    private static bool IsValidLayerMaskChain(
        in NativeSceneLayerMaskChain chain)
    {
        if (chain.StructSize != Unsafe.SizeOf<NativeSceneLayerMaskChain>() ||
            chain.Kind != NativeSceneLayerMaskKind.AnalyticChain ||
            chain.Flags != 0U || chain.MaskCount is < 2U or > 4U ||
            !chain.HasCanonicalTrailingMasks)
        {
            return false;
        }
        for (int index = 0; index < chain.MaskCount; index++)
        {
            NativeSceneLayerMask mask = chain.GetMask(index);
            if (!IsValidLayerMask(in mask))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsValidSceneClipPath(
        in NativeSceneClipPath path,
        int segmentCount,
        ReadOnlySpan<NativeScenePathBooleanNode> booleanNodes)
    {
        ulong available = checked((ulong)segmentCount);
        return path.SegmentCount > 0U &&
            path.SegmentOffset <= available &&
            path.SegmentCount <= available - path.SegmentOffset &&
            IsFinite(path.Minimum) && IsFinite(path.Maximum) &&
            path.Maximum.X > path.Minimum.X &&
            path.Maximum.Y > path.Minimum.Y &&
            IsFinite(path.Transform) &&
            MathF.Abs(path.Transform.GetDeterminant()) > 0.000001f &&
            path.FillRule <= NativeFillRule.EvenOdd &&
            path.SampleGrid is 1U or 4U or 8U &&
            path.Operation <= NativeClipOperation.Difference &&
            path.HasCanonicalReservedField &&
            IsValidSceneBooleanProgram(in path, booleanNodes, available);
    }

    private static bool IsValidScenePathFill(
        in NativeScenePathFill path,
        int segmentCount,
        ReadOnlySpan<NativeScenePathBooleanNode> booleanNodes)
    {
        ulong available = checked((ulong)segmentCount);
        return path.SegmentCount > 0U &&
            path.SegmentOffset <= available &&
            path.SegmentCount <= available - path.SegmentOffset &&
            IsFinite(path.Minimum) && IsFinite(path.Maximum) &&
            path.Maximum.X > path.Minimum.X &&
            path.Maximum.Y > path.Minimum.Y &&
            IsFinite(path.Color) && IsFinite(path.Transform) &&
            MathF.Abs(path.Transform.GetDeterminant()) > 0.000001f &&
            path.FillRule <= NativeFillRule.EvenOdd &&
            (path.SampleGrid & 0xFFU) is 1U or 4U or 8U &&
            (path.SampleGrid >> 8) <= 13U &&
            ((path.SampleGrid >> 8) == 0U || (path.SampleGrid & 0xFFU) != 1U) &&
            IsValidSceneBooleanProgram(in path, booleanNodes, available);
    }

    private static bool IsValidSceneBooleanProgram(
        in NativeScenePathFill path,
        ReadOnlySpan<NativeScenePathBooleanNode> nodes,
        ulong segmentCount) =>
        IsValidSceneBooleanProgram(
            path.SegmentOffset,
            path.SegmentCount,
            path.BooleanNodeOffset,
            path.BooleanNodeCount,
            path.FillRule,
            nodes,
            segmentCount);

    private static bool IsValidSceneBooleanProgram(
        in NativeSceneClipPath path,
        ReadOnlySpan<NativeScenePathBooleanNode> nodes,
        ulong segmentCount) =>
        IsValidSceneBooleanProgram(
            path.SegmentOffset,
            path.SegmentCount,
            path.BooleanNodeOffset,
            path.BooleanNodeCount,
            path.FillRule,
            nodes,
            segmentCount);

    private static bool IsValidSceneBooleanProgram(
        ulong segmentOffset,
        ulong segmentLength,
        ulong booleanNodeOffset,
        ulong booleanNodeLength,
        NativeFillRule fillRule,
        ReadOnlySpan<NativeScenePathBooleanNode> nodes,
        ulong segmentCount)
    {
        if (booleanNodeLength == 0U)
        {
            return booleanNodeOffset == 0U;
        }
        ulong availableNodes = checked((ulong)nodes.Length);
        if (booleanNodeLength > 63U ||
            booleanNodeOffset > availableNodes ||
            booleanNodeLength > availableNodes - booleanNodeOffset)
        {
            return false;
        }
        int stackDepth = 0;
        bool hasSignedWinding = false;
        ulong pathSegmentEnd = segmentOffset + segmentLength;
        int start = checked((int)booleanNodeOffset);
        int end = checked(start + (int)booleanNodeLength);
        for (int index = start; index < end; index++)
        {
            ref readonly NativeScenePathBooleanNode node = ref nodes[index];
            if (!node.HasCanonicalReservedFields ||
                node.Kind > NativePathBooleanNodeKind.WindingNegate)
            {
                return false;
            }
            if (node.Kind is NativePathBooleanNodeKind.Leaf or
                NativePathBooleanNodeKind.WindingLeaf)
            {
                if (stackDepth == 16 || node.SegmentCount == 0U ||
                    node.SegmentOffset < segmentOffset ||
                    node.SegmentOffset > pathSegmentEnd ||
                    node.SegmentCount > pathSegmentEnd - node.SegmentOffset ||
                    !IsFinite(node.Minimum) || !IsFinite(node.Maximum) ||
                    node.Maximum.X <= node.Minimum.X ||
                    node.Maximum.Y <= node.Minimum.Y ||
                    node.FillRule > NativeFillRule.EvenOdd ||
                    (node.Kind == NativePathBooleanNodeKind.WindingLeaf &&
                        node.FillRule != NativeFillRule.NonZero))
                {
                    return false;
                }
                hasSignedWinding |=
                    node.Kind == NativePathBooleanNodeKind.WindingLeaf;
                stackDepth++;
            }
            else if (node.Kind == NativePathBooleanNodeKind.Empty)
            {
                if (stackDepth == 16 || node.SegmentOffset != 0U ||
                    node.SegmentCount != 0U || node.Minimum != Vector2.Zero ||
                    node.Maximum != Vector2.Zero ||
                    node.FillRule != NativeFillRule.NonZero)
                {
                    return false;
                }
                stackDepth++;
            }
            else if (node.Kind == NativePathBooleanNodeKind.WindingNegate)
            {
                if (stackDepth < 1 || node.SegmentOffset != 0U ||
                    node.SegmentCount != 0U || node.Minimum != Vector2.Zero ||
                    node.Maximum != Vector2.Zero ||
                    node.FillRule != NativeFillRule.NonZero)
                {
                    return false;
                }
                hasSignedWinding = true;
            }
            else
            {
                if (stackDepth < 2 || node.SegmentOffset != 0U ||
                    node.SegmentCount != 0U || node.Minimum != Vector2.Zero ||
                    node.Maximum != Vector2.Zero ||
                    node.FillRule != NativeFillRule.NonZero)
                {
                    return false;
                }
                hasSignedWinding |=
                    node.Kind == NativePathBooleanNodeKind.WindingAdd;
                stackDepth--;
            }
        }
        return stackDepth == 1 &&
            (!hasSignedWinding || fillRule == NativeFillRule.NonZero);
    }

    private static bool IsValidPathSegment(in NativePathSegment segment)
    {
        bool arc = segment.Kind == NativePathSegmentKind.Arc;
        bool rationalQuadratic = segment.Kind == NativePathSegmentKind.RationalQuadratic;
        bool rationalCubic = segment.Kind == NativePathSegmentKind.RationalCubic;
        float rationalWeight1 = BitConverter.Int32BitsToSingle(
            unchecked((int)segment.Pad0));
        float rationalWeight2 = BitConverter.Int32BitsToSingle(
            unchecked((int)segment.Pad1));
        double rationalScale = Math.Max(
            1.0,
            Math.Max(
                Math.Max(Math.Abs(segment.P0.X), Math.Abs(segment.P0.Y)),
                Math.Max(
                    Math.Max(Math.Abs(segment.P1.X), Math.Abs(segment.P1.Y)),
                    Math.Max(
                        Math.Max(Math.Abs(segment.P2.X), Math.Abs(segment.P2.Y)),
                        Math.Max(Math.Abs(segment.P3.X), Math.Abs(segment.P3.Y))))));
        return segment.Kind <= NativePathSegmentKind.RationalCubic &&
            IsFinite(segment.P0) && IsFinite(segment.P1) &&
            IsFinite(segment.P2) && IsFinite(segment.P3) &&
            (arc
                ? segment.P3.X > 0f && segment.P3.Y > 0f &&
                    float.IsFinite(BitConverter.Int32BitsToSingle(
                        unchecked((int)segment.Pad0))) &&
                    float.IsFinite(BitConverter.Int32BitsToSingle(
                        unchecked((int)segment.Pad1))) &&
                    float.IsFinite(BitConverter.Int32BitsToSingle(
                        unchecked((int)segment.Pad2)))
                : rationalQuadratic
                    ? segment.P3 == Vector2.Zero &&
                        float.IsFinite(rationalWeight1) &&
                        rationalWeight1 > 0f && rationalWeight1 <=
                            float.MaxValue / (4.0 * rationalScale) &&
                        segment.Pad1 == 0U &&
                        segment.Pad2 == 0U
                    : rationalCubic
                        ? float.IsFinite(rationalWeight1) &&
                            float.IsFinite(rationalWeight2) &&
                            rationalWeight1 > 0f && rationalWeight2 > 0f &&
                            rationalWeight1 <=
                                float.MaxValue / (8.0 * rationalScale) &&
                            rationalWeight2 <=
                                float.MaxValue / (8.0 * rationalScale) &&
                            segment.Pad2 == 0U
                        : segment.Pad0 == 0U && segment.Pad1 == 0U &&
                            segment.Pad2 == 0U);
    }

    private static bool IsValidHitTestPrimitive(
        in NativeGpuHitTestPrimitive primitive,
        int pathSegmentCount)
    {
        if (!IsFinite(primitive.BoundsMin) ||
            !IsFinite(primitive.BoundsMax) ||
            primitive.BoundsMin.X > primitive.BoundsMax.X ||
            primitive.BoundsMin.Y > primitive.BoundsMax.Y ||
            !IsFinite(primitive.Data0) || !IsFinite(primitive.Data1) ||
            !IsFinite(primitive.Data2) ||
            !IsFinite(primitive.InverseTransform0) ||
            !IsFinite(primitive.InverseTransform1) ||
            !float.IsFinite(primitive.ZIndex) ||
            primitive.Kind > (uint)NativeGpuHitTestPrimitiveKind.PathStroke ||
            (primitive.Flags & ~(uint)(
                NativeGpuHitTestPrimitiveFlags.Visible |
                NativeGpuHitTestPrimitiveFlags.HitTestVisible |
                NativeGpuHitTestPrimitiveFlags.PointOnly |
                NativeGpuHitTestPrimitiveFlags.RegionOnly)) != 0U ||
            (primitive.Flags & (uint)(NativeGpuHitTestPrimitiveFlags.PointOnly |
                NativeGpuHitTestPrimitiveFlags.RegionOnly)) ==
                (uint)(NativeGpuHitTestPrimitiveFlags.PointOnly | NativeGpuHitTestPrimitiveFlags.RegionOnly) ||
            primitive.ClipFillRule > (uint)NativeFillRule.EvenOdd ||
            primitive.ClipFlags > 1U ||
            (primitive.ClipFlags == 0U &&
                primitive.ClipSegmentCount != 0U) ||
            (primitive.ClipFlags == 1U &&
                primitive.ClipSegmentCount == 0U) ||
            primitive.ClipStartSegment > (uint)pathSegmentCount ||
            primitive.ClipSegmentCount >
                (uint)pathSegmentCount - primitive.ClipStartSegment)
        {
            return false;
        }
        bool path = primitive.Kind is
            (uint)NativeGpuHitTestPrimitiveKind.PathFill or
            (uint)NativeGpuHitTestPrimitiveKind.PathStroke;
        if (!path)
            return true;
        float start = primitive.Data1.X;
        float count = primitive.Data1.Y;
        if (start < 0f || count <= 0f ||
            start > uint.MaxValue || count > uint.MaxValue ||
            MathF.Truncate(start) != start || MathF.Truncate(count) != count)
        {
            return false;
        }
        ulong end = (ulong)start + (ulong)count;
        if (end > (uint)pathSegmentCount)
            return false;
        return primitive.Kind ==
                (uint)NativeGpuHitTestPrimitiveKind.PathFill
            ? primitive.Data1.Z is 0f or 1f
            : primitive.Data1.Z >= 0f && primitive.Data1.W >= 0f &&
                primitive.Data2.X is >= 0f and <= 3f &&
                primitive.Data2.Y is >= 0f and <= 3f;
    }

    private static bool IsValidEffect(in NativeSceneEffect effect)
    {
        if (effect.StructSize != Unsafe.SizeOf<NativeSceneEffect>() ||
            effect.Kind is not (NativeGroupEffectKind.GaussianBlur or
                NativeGroupEffectKind.DropShadow or
                NativeGroupEffectKind.BoxBlur) ||
            effect.Flags != 0U || effect.Revision == 0U ||
            !effect.HasCanonicalReservedFields ||
            !float.IsFinite(effect.SigmaX) ||
            !float.IsFinite(effect.SigmaY) || effect.SigmaX < 0f ||
            effect.SigmaY < 0f || !float.IsFinite(effect.OffsetX) ||
            !float.IsFinite(effect.OffsetY) ||
            !float.IsFinite(effect.ColorR) ||
            !float.IsFinite(effect.ColorG) ||
            !float.IsFinite(effect.ColorB) ||
            !float.IsFinite(effect.ColorA))
        {
            return false;
        }
        if (effect.Kind is NativeGroupEffectKind.GaussianBlur or
            NativeGroupEffectKind.BoxBlur)
        {
            return effect.SigmaX > 0.01f && effect.SigmaY > 0.01f &&
                effect.OffsetX == 0f && effect.OffsetY == 0f &&
                effect.ColorR == 0f && effect.ColorG == 0f &&
                effect.ColorB == 0f && effect.ColorA == 0f;
        }
        return effect.ColorR is >= 0f and <= 1f &&
            effect.ColorG is >= 0f and <= 1f &&
            effect.ColorB is >= 0f and <= 1f &&
            effect.ColorA is >= 0f and <= 1f;
    }

    private static bool IsFinite(Matrix3x2 value) =>
        float.IsFinite(value.M11) && float.IsFinite(value.M12) &&
        float.IsFinite(value.M21) && float.IsFinite(value.M22) &&
        float.IsFinite(value.M31) && float.IsFinite(value.M32);

    private static bool AreStaticGuidelinesOrdered(ReadOnlySpan<double> values)
    {
        double previous = double.NegativeInfinity;
        foreach (double value in values)
        {
            if (double.IsNaN(value) || value < previous)
                return false;
            previous = value;
        }
        return true;
    }

    private static bool IsFinite(Vector2 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y);

    private static bool IsFinite(Vector4 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);

    private static bool IsFinite(NativeFloat4 value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) && float.IsFinite(value.W);

    private static bool IsFinitePositive(NativeImageRect value) =>
        float.IsFinite(value.X) && float.IsFinite(value.Y) &&
        float.IsFinite(value.Width) && float.IsFinite(value.Height) &&
        value.Width > 0f && value.Height > 0f;

    private static bool IsFiniteNonnegative(Vector4 value) =>
        float.IsFinite(value.X) && value.X >= 0f &&
        float.IsFinite(value.Y) && value.Y >= 0f &&
        float.IsFinite(value.Z) && value.Z >= 0f &&
        float.IsFinite(value.W) && value.W >= 0f;

    private static bool RequiresMaterialization(in NativeSceneLayer layer) =>
        (layer.Flags & (NativeSceneLayerFlags.Backdrop |
            NativeSceneLayerFlags.ForceIsolation |
            NativeSceneLayerFlags.CacheContent |
            NativeSceneLayerFlags.InitializeFromBackground | NativeSceneLayerFlags.IgnoreAlpha |
            NativeSceneLayerFlags.Perspective)) != 0 ||
        layer.Opacity != 1f ||
        layer.BlendMode != GpuBlendMode.SrcOver ||
        layer.MaskResourceIndex != NativeMethods.SceneNoIndex ||
        layer.EffectResourceIndex != NativeMethods.SceneNoIndex;

    private static long Align8(long value) => (value + 7L) & ~7L;

    private static long Align16(long value) => (value + 15L) & ~15L;
}

/// <summary>
/// One recorded pre-culled horizontal band stream ready for
/// <see cref="NativeCompositor.RenderSceneBandsBorrowed"/>.
/// </summary>
public readonly record struct NativeRecordedBand(
    int BandIndex,
    uint Y0,
    uint Y1,
    ReadOnlyMemory<byte> Stream,
    ulong SceneId = 0,
    ulong Generation = 0);

/// <summary>
/// Delegate invoked once per active horizontal band to populate a pre-culled
/// <see cref="NativeSceneStreamBuilder"/> and return the built byte count.
/// </summary>
public delegate int NativeBandRecordCallback(
    int bandIndex,
    uint y0,
    uint y1,
    ref NativeSceneStreamBuilder builder);

/// <summary>
/// Reusable managed per-band native scene recorder that recycles pinned per-band
/// stream byte buffers across frames so each horizontal strip only serializes
/// commands intersecting <c>[y0, y1)</c>. Supports both sequential and parallel
/// multi-threaded band recording with FerroUI-style adaptive row-cost balancing.
/// </summary>
public sealed class NativeBandSceneRecorder
{
    private const int AdaptiveBandRowAlign = 16;
    private const int AdaptiveBandMinHeight = 64;
    private const int AdaptiveBandSpinCount = 32;

    private readonly ulong _baseSceneId;
    private readonly List<byte[]> _buffers = new();
    private readonly List<NativeRecordedBand> _recorded = new();
    private uint[]? _adaptiveSplits;
    private double[]? _adaptiveEmaCosts;
    private uint _adaptiveHeight;
    private int _adaptiveBandCount;

    public NativeBandSceneRecorder(ulong baseSceneId = 1UL)
    {
        _baseSceneId = baseSceneId == 0UL ? 1UL : baseSceneId;
    }

    /// <summary>
    /// Computes monotonic horizontal band split edges covering <c>[0, height]</c> with interior
    /// splits aligned to <paramref name="align"/> and every band at least <paramref name="minBandHeight"/> rows tall.
    /// </summary>
    public static uint[] ComputeBandSplits(
        uint height,
        int requestedBands,
        uint align = 16U,
        uint minBandHeight = 64U)
    {
        if (height == 0U)
        {
            return [0U, 0U];
        }
        uint safeMin = minBandHeight == 0U ? 1U : minBandHeight;
        uint maxBands = height >= safeMin ? height / safeMin : 1U;
        uint bands = requestedBands <= 1 ? 1U : (uint)requestedBands;
        if (bands > maxBands)
        {
            bands = maxBands;
        }
        if (bands <= 1U)
        {
            return [0U, height];
        }
        uint safeAlign = align == 0U ? 1U : align;
        var splits = new uint[bands + 1U];
        splits[0] = 0U;
        for (uint i = 1U; i < bands; i++)
        {
            uint raw = (uint)(((ulong)height * i) / bands);
            uint aligned = (raw / safeAlign) * safeAlign;
            uint minY = splits[i - 1U] + safeMin;
            uint remaining = (bands - i) * safeMin;
            uint maxY = height > remaining ? height - remaining : minY;
            splits[i] = aligned < minY ? minY : (aligned > maxY ? maxY : aligned);
        }
        splits[bands] = height;
        return splits;
    }

    /// <summary>
    /// Records every active horizontal band intersecting <c>[dirtyTop, dirtyBottom)</c> into
    /// recycled per-band buffers using caller-provided capacities.
    /// </summary>
    public ReadOnlySpan<NativeRecordedBand> RecordInBands(
        uint height,
        int bandCount,
        ulong generation,
        int commandCapacityPerBand,
        int resourceCapacityPerBand,
        int arenaCapacityPerBand,
        NativeBandRecordCallback recordBand,
        int? dirtyTop = null,
        int? dirtyBottom = null,
        uint align = 16U,
        uint minBandHeight = 64U)
    {
        ArgumentNullException.ThrowIfNull(recordBand);
        if (height == 0U)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }
        if (generation == 0UL)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }
        _recorded.Clear();
        var splits = ComputeBandSplits(height, bandCount, align, minBandHeight);
        int totalBands = splits.Length - 1;
        int requiredBytes = NativeSceneStreamBuilder.GetRequiredBufferSize(
            commandCapacityPerBand,
            resourceCapacityPerBand,
            arenaCapacityPerBand);

        while (_buffers.Count < totalBands)
        {
            _buffers.Add(GC.AllocateArray<byte>(requiredBytes, pinned: true));
        }

        for (int i = 0; i < totalBands; i++)
        {
            uint y0 = splits[i];
            uint y1 = splits[i + 1];
            if (y1 <= y0)
            {
                continue;
            }
            if (dirtyTop.HasValue && dirtyBottom.HasValue &&
                ((long)y1 <= dirtyTop.Value || (long)y0 >= dirtyBottom.Value))
            {
                continue;
            }
            if (_buffers[i].Length < requiredBytes)
            {
                _buffers[i] = GC.AllocateArray<byte>(requiredBytes, pinned: true);
            }
            ulong sceneId = _baseSceneId + (ulong)i;
            var builder = new NativeSceneStreamBuilder(
                _buffers[i],
                sceneId,
                generation,
                commandCapacityPerBand,
                resourceCapacityPerBand);
            int written = recordBand(i, y0, y1, ref builder);
            if (written > 0)
            {
                _recorded.Add(new NativeRecordedBand(
                    i,
                    y0,
                    y1,
                    new ReadOnlyMemory<byte>(_buffers[i], 0, written),
                    sceneId,
                    generation));
            }
        }
        return CollectionsMarshal.AsSpan(_recorded);
    }

    /// <summary>
    /// Records every active horizontal band intersecting <c>[dirtyTop, dirtyBottom)</c>
    /// in parallel across worker threads into pinned per-band buffers, updating
    /// FerroUI-style adaptive row-cost split positions (<c>BandBalance</c>) across
    /// frames so uneven scenes converge toward balanced per-core times.
    /// The <paramref name="recordBand"/> callback must be safe for concurrent invocation
    /// across disjoint band indices.
    /// </summary>
    public ReadOnlySpan<NativeRecordedBand> RecordInBandsParallel(
        uint height,
        int bandCount,
        ulong generation,
        int commandCapacityPerBand,
        int resourceCapacityPerBand,
        int arenaCapacityPerBand,
        NativeBandRecordCallback recordBand,
        int? dirtyTop = null,
        int? dirtyBottom = null,
        uint align = AdaptiveBandRowAlign,
        uint minBandHeight = AdaptiveBandMinHeight)
    {
        ArgumentNullException.ThrowIfNull(recordBand);
        if (height == 0U)
        {
            throw new ArgumentOutOfRangeException(nameof(height));
        }
        if (generation == 0UL)
        {
            throw new ArgumentOutOfRangeException(nameof(generation));
        }

        uint[] splits = GetOrInitAdaptiveSplits(height, bandCount, align, minBandHeight);
        int totalBands = splits.Length - 1;
        if (totalBands <= 1)
        {
            return RecordInBands(
                height,
                1,
                generation,
                commandCapacityPerBand,
                resourceCapacityPerBand,
                arenaCapacityPerBand,
                recordBand,
                dirtyTop,
                dirtyBottom,
                align,
                minBandHeight);
        }

        _recorded.Clear();
        int requiredBytes = NativeSceneStreamBuilder.GetRequiredBufferSize(
            commandCapacityPerBand,
            resourceCapacityPerBand,
            arenaCapacityPerBand);

        while (_buffers.Count < totalBands)
        {
            _buffers.Add(GC.AllocateArray<byte>(requiredBytes, pinned: true));
        }
        for (int i = 0; i < totalBands; i++)
        {
            if (_buffers[i].Length < requiredBytes)
            {
                _buffers[i] = GC.AllocateArray<byte>(requiredBytes, pinned: true);
            }
        }

        var writtenCounts = new int[totalBands];
        var elapsedTicks = new long[totalBands];
        var activeMask = new bool[totalBands];
        int activeCount = 0;
        for (int i = 0; i < totalBands; i++)
        {
            uint y0 = splits[i];
            uint y1 = splits[i + 1];
            if (y1 <= y0)
            {
                continue;
            }
            if (dirtyTop.HasValue && dirtyBottom.HasValue &&
                ((long)y1 <= dirtyTop.Value || (long)y0 >= dirtyBottom.Value))
            {
                continue;
            }
            activeMask[i] = true;
            activeCount++;
        }

        if (activeCount <= 1)
        {
            for (int i = 0; i < totalBands; i++)
            {
                if (!activeMask[i]) continue;
                uint y0 = splits[i];
                uint y1 = splits[i + 1];
                ulong sceneId = _baseSceneId + (ulong)i;
                var builder = new NativeSceneStreamBuilder(
                    _buffers[i],
                    sceneId,
                    generation,
                    commandCapacityPerBand,
                    resourceCapacityPerBand);
                int written = recordBand(i, y0, y1, ref builder);
                if (written > 0)
                {
                    _recorded.Add(new NativeRecordedBand(
                        i, y0, y1, new ReadOnlyMemory<byte>(_buffers[i], 0, written), sceneId, generation));
                }
            }
            return CollectionsMarshal.AsSpan(_recorded);
        }

        Exception? capturedException = null;
        int remaining = activeCount - 1;
        int firstActive = -1;
        for (int i = 0; i < totalBands; i++)
        {
            if (!activeMask[i]) continue;
            if (firstActive < 0)
            {
                firstActive = i;
                continue;
            }
            int bandIndex = i;
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                try
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    ulong sceneId = _baseSceneId + (ulong)bandIndex;
                    var builder = new NativeSceneStreamBuilder(
                        _buffers[bandIndex],
                        sceneId,
                        generation,
                        commandCapacityPerBand,
                        resourceCapacityPerBand);
                    writtenCounts[bandIndex] = recordBand(bandIndex, splits[bandIndex], splits[bandIndex + 1], ref builder);
                    elapsedTicks[bandIndex] = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref capturedException, ex, null);
                }
                finally
                {
                    Interlocked.Decrement(ref remaining);
                }
            }, null);
        }

        if (firstActive >= 0)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            ulong sceneId = _baseSceneId + (ulong)firstActive;
            var builder = new NativeSceneStreamBuilder(
                _buffers[firstActive],
                sceneId,
                generation,
                commandCapacityPerBand,
                resourceCapacityPerBand);
            writtenCounts[firstActive] = recordBand(firstActive, splits[firstActive], splits[firstActive + 1], ref builder);
            elapsedTicks[firstActive] = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        }

        int spins = 0;
        while (Volatile.Read(ref remaining) > 0)
        {
            if (spins < AdaptiveBandSpinCount)
            {
                Thread.SpinWait(20);
                spins++;
            }
            else
            {
                Thread.Yield();
            }
        }

        if (capturedException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(capturedException).Throw();
        }

        for (int i = 0; i < totalBands; i++)
        {
            if (writtenCounts[i] > 0)
            {
                _recorded.Add(new NativeRecordedBand(
                    i,
                    splits[i],
                    splits[i + 1],
                    new ReadOnlyMemory<byte>(_buffers[i], 0, writtenCounts[i]),
                    _baseSceneId + (ulong)i,
                    generation));
            }
        }

        if (!dirtyTop.HasValue && !dirtyBottom.HasValue)
        {
            UpdateAdaptiveSplits(elapsedTicks, align == 0U ? 1U : align, minBandHeight == 0U ? 1U : minBandHeight);
        }

        return CollectionsMarshal.AsSpan(_recorded);
    }

    private uint[] GetOrInitAdaptiveSplits(uint height, int requestedBands, uint align, uint minBandHeight)
    {
        if (_adaptiveSplits == null || _adaptiveHeight != height || _adaptiveBandCount != requestedBands)
        {
            _adaptiveSplits = ComputeBandSplits(height, requestedBands, align, minBandHeight);
            _adaptiveEmaCosts = new double[Math.Max(1, _adaptiveSplits.Length - 1)];
            _adaptiveHeight = height;
            _adaptiveBandCount = requestedBands;
        }
        return _adaptiveSplits;
    }

    private void UpdateAdaptiveSplits(long[] elapsedTicks, uint align, uint minBandHeight)
    {
        uint[]? splits = _adaptiveSplits;
        double[]? ema = _adaptiveEmaCosts;
        if (splits == null || ema == null || ema.Length < 2)
        {
            return;
        }

        int count = ema.Length;
        double total = 0.0;
        for (int i = 0; i < count; i++)
        {
            double sample = Math.Max(1.0, elapsedTicks[i]);
            ema[i] = ema[i] <= 0.0 ? sample : (ema[i] * 0.75 + sample * 0.25);
            total += ema[i];
        }

        double target = total / count;
        for (int i = 1; i < count; i++)
        {
            double diff = ema[i] - ema[i - 1];
            if (Math.Abs(diff) < target * 0.12)
            {
                continue;
            }
            long step = diff > 0 ? align : -(long)align;
            long candidate = (long)splits[i] + step;
            uint minY = splits[i - 1] + minBandHeight;
            uint maxY = splits[i + 1] > minBandHeight ? splits[i + 1] - minBandHeight : minY;
            if (candidate >= minY && candidate <= maxY)
            {
                splits[i] = (uint)candidate;
            }
        }
    }

    public ReadOnlySpan<NativeRecordedBand> Bands => CollectionsMarshal.AsSpan(_recorded);
}

/// <summary>
/// Pinned unmanaged-visible shared-memory ring buffer (FerroUI C-ABI zero-copy
/// command ring pattern) allowing managed producers to serialize native scene
/// streams directly into pinned memory and submit via a single raw pointer FFI
/// call with zero per-frame <c>GCHandle</c> pinning or heap copies.
/// </summary>
public sealed unsafe class NativeSharedCommandRing
{
    public const int DefaultCapacityBytes = 512 * 1024;
    private readonly byte[] _pinnedBuffer;
    private readonly byte* _pinnedPointer;

    public NativeSharedCommandRing(int capacityBytes = DefaultCapacityBytes)
    {
        if (capacityBytes < 256)
        {
            throw new ArgumentOutOfRangeException(nameof(capacityBytes));
        }
        int aligned = (capacityBytes + 7) & ~7;
        _pinnedBuffer = GC.AllocateArray<byte>(aligned, pinned: true);
        _pinnedPointer = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(_pinnedBuffer));
    }

    public int CapacityBytes => _pinnedBuffer.Length;
    public byte* PinnedPointer => _pinnedPointer;
    public Span<byte> Buffer => _pinnedBuffer.AsSpan();
    public ReadOnlyMemory<byte> Slice(int length) => new(_pinnedBuffer, 0, length);

    public NativeSceneStreamBuilder CreateBuilder(
        ulong sceneId,
        ulong generation,
        int commandCapacity,
        int resourceCapacity)
    {
        return new NativeSceneStreamBuilder(
            _pinnedBuffer,
            sceneId,
            generation,
            commandCapacity,
            resourceCapacity);
    }
}
