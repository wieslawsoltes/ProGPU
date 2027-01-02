using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using ProGPU.Backend;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace ProGPU.Compute;

/// <summary>
/// Embedded WGSL compute shader source and canonical entry point names for <see cref="GpuSpatialIndex"/>.
/// </summary>
public static class GpuSpatialIndexShaderSource
{
    public const string ComputeMortonEntryPoint = "cs_compute_morton";
    public const string RefitBvhLeavesEntryPoint = "cs_refit_bvh_leaves";
    public const string RefitBvhInternalLevelEntryPoint = "cs_refit_bvh_internal_level";
    public const string BuildTiledGridCountEntryPoint = "cs_build_tiled_grid_count";
    public const string BuildTiledGridScatterEntryPoint = "cs_build_tiled_grid_scatter";
    public const string QueryPointBatchEntryPoint = "cs_query_point_batch";
    public const string QueryPointGridBatchEntryPoint = "cs_query_point_grid_batch";
    public const string QueryMarqueeEntryPoint = "cs_query_marquee";
    public const string QueryRadiusSnapEntryPoint = "cs_query_radius_snap";

    public static readonly string Source =
        ShaderResource.Load(typeof(GpuSpatialIndex), "GpuSpatialIndex.wgsl");
}

public enum SpatialEntityKind : uint
{
    Aabb = 0,
    Rect = 1,
    Ellipse = 2,
    Line = 3,
    Polyline = 4,
    CubicBezier = 5,
    Arc = 6,
    Point = 7
}

[Flags]
public enum SpatialEntityFlags : uint
{
    None = 0,
    Hidden = 1u << 4,
    NonPickable = 1u << 5,
    HasSegments = 1u << 6,
    GroupLocal = 1u << 7
}

public enum SpatialSegmentKind : uint
{
    Line = 0,
    QuadraticBezier = 1,
    CubicBezier = 2,
    Arc = 3
}

public enum SpatialMarqueeMode : uint
{
    /// <summary>Entity must lie completely inside the marquee region.</summary>
    Window = 0,
    /// <summary>Entity intersects, touches, or lies inside the marquee region.</summary>
    Crossing = 1
}

public enum SpatialMarqueeShape : uint
{
    Rect = 0,
    Ellipse = 1
}

[Flags]
public enum SpatialGroupFlags : uint
{
    None = 0,
    Hidden = 1u << 0,
    NonPickable = 1u << 1,
    Active = 1u << 2
}

/// <summary>
/// Compact 32-byte spatial entity record matching <c>GpuSpatialIndex.wgsl::SpatialEntity</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SpatialEntity
{
    public const uint KindMask = 0x0000000Fu;
    public const int CategoryShift = 8;

    public float MinX;
    public float MinY;
    public float MaxX;
    public float MaxY;
    public uint EntityId;
    public uint OwnerId;
    public uint ZOrder;
    public uint KindFlags;

    public SpatialEntity(
        Vector2 min,
        Vector2 max,
        uint entityId,
        uint ownerId = 0,
        uint zOrder = 0,
        SpatialEntityKind kind = SpatialEntityKind.Aabb,
        SpatialEntityFlags flags = SpatialEntityFlags.None,
        uint categoryMask = 0)
    {
        MinX = MathF.Min(min.X, max.X);
        MinY = MathF.Min(min.Y, max.Y);
        MaxX = MathF.Max(min.X, max.X);
        MaxY = MathF.Max(min.Y, max.Y);
        EntityId = entityId;
        OwnerId = ownerId;
        ZOrder = zOrder;
        KindFlags = ((uint)kind & KindMask) | ((uint)flags & ~KindMask) | (categoryMask & ~0xFFu);
    }

    public readonly SpatialEntityKind Kind => (SpatialEntityKind)(KindFlags & KindMask);
}

/// <summary>
/// Optional 16-byte span linking a <see cref="SpatialEntity"/> to analytic segments and a TLAS group.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SpatialEntitySpan
{
    public const uint InvalidIndex = uint.MaxValue;

    public uint FirstSegment;
    public uint SegmentCount;
    public uint GroupIndex;
    public float StrokeHalfWidth;

    public SpatialEntitySpan(
        uint firstSegment,
        uint segmentCount,
        float strokeHalfWidth = 0f,
        uint groupIndex = InvalidIndex)
    {
        FirstSegment = firstSegment;
        SegmentCount = segmentCount;
        GroupIndex = groupIndex;
        StrokeHalfWidth = strokeHalfWidth;
    }

    public static SpatialEntitySpan Empty => new(0, 0, 0f, InvalidIndex);
}

/// <summary>
/// 48-byte analytic segment/curve record matching <c>GpuSpatialIndex.wgsl::SpatialSegment</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SpatialSegment
{
    public float P0X;
    public float P0Y;
    public float P1X;
    public float P1Y;
    public float P2X;
    public float P2Y;
    public float P3X;
    public float P3Y;
    public uint SegmentKind;
    public uint EntityIndex;
    public float HalfWidth;
    public uint Flags;

    public static SpatialSegment CreateLine(Vector2 p0, Vector2 p1, uint entityIndex, float halfWidth = 0f) =>
        new()
        {
            P0X = p0.X,
            P0Y = p0.Y,
            P1X = p1.X,
            P1Y = p1.Y,
            SegmentKind = (uint)SpatialSegmentKind.Line,
            EntityIndex = entityIndex,
            HalfWidth = halfWidth
        };

    public static SpatialSegment CreateQuadraticBezier(
        Vector2 p0, Vector2 p1, Vector2 p2, uint entityIndex, float halfWidth = 0f) =>
        new()
        {
            P0X = p0.X,
            P0Y = p0.Y,
            P1X = p1.X,
            P1Y = p1.Y,
            P2X = p2.X,
            P2Y = p2.Y,
            SegmentKind = (uint)SpatialSegmentKind.QuadraticBezier,
            EntityIndex = entityIndex,
            HalfWidth = halfWidth
        };

    public static SpatialSegment CreateCubicBezier(
        Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, uint entityIndex, float halfWidth = 0f) =>
        new()
        {
            P0X = p0.X,
            P0Y = p0.Y,
            P1X = p1.X,
            P1Y = p1.Y,
            P2X = p2.X,
            P2Y = p2.Y,
            P3X = p3.X,
            P3Y = p3.Y,
            SegmentKind = (uint)SpatialSegmentKind.CubicBezier,
            EntityIndex = entityIndex,
            HalfWidth = halfWidth
        };

    public static SpatialSegment CreateArc(
        Vector2 center,
        Vector2 radii,
        float startRadians,
        float sweepRadians,
        float rotationRadians,
        uint entityIndex,
        float halfWidth = 0f) =>
        new()
        {
            P0X = center.X,
            P0Y = center.Y,
            P1X = radii.X,
            P1Y = radii.Y,
            P2X = startRadians,
            P2Y = sweepRadians,
            P3X = rotationRadians,
            P3Y = 0f,
            SegmentKind = (uint)SpatialSegmentKind.Arc,
            EntityIndex = entityIndex,
            HalfWidth = halfWidth
        };
}

/// <summary>
/// 32-byte binary LBVH node matching <c>GpuSpatialIndex.wgsl::SpatialBvhNode</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SpatialBvhNode
{
    public const uint FlagLeaf = 1u << 0;
    public const uint FlagValid = 1u << 1;

    public float MinX;
    public float MinY;
    public float MaxX;
    public float MaxY;
    public uint LeftOrFirst;
    public uint RightOrCount;
    public uint Parent;
    public uint Flags;
}

/// <summary>
/// 64-byte 2-level TLAS group instance matching <c>GpuSpatialIndex.wgsl::SpatialGroupInstance</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SpatialGroupInstance
{
    public float InvM11;
    public float InvM12;
    public float InvM21;
    public float InvM22;
    public float InvM31;
    public float InvM32;
    public float WorldMinX;
    public float WorldMinY;
    public float WorldMaxX;
    public float WorldMaxY;
    public uint BlasRoot;
    public uint BlasNodeCount;
    public uint OwnerId;
    public uint ZOrder;
    public uint Flags;
    public uint GroupId;
}

/// <summary>
/// 32-byte spatial query hit result matching <c>GpuSpatialIndex.wgsl::SpatialHitResult</c>.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
public struct SpatialHitResult
{
    public uint Hit;
    public uint EntityId;
    public uint OwnerId;
    public uint EntityIndex;
    public uint ZOrder;
    public float Distance;
    public float HitX;
    public float HitY;

    public readonly bool IsHit => Hit != 0;
    public readonly Vector2 HitPoint => new(HitX, HitY);

    public static SpatialHitResult Miss => new()
    {
        Hit = 0,
        EntityId = 0,
        OwnerId = 0,
        EntityIndex = SpatialEntitySpan.InvalidIndex,
        ZOrder = 0,
        Distance = float.MaxValue,
        HitX = 0f,
        HitY = 0f
    };
}

/// <summary>
/// Runtime statistics and generation counters for <see cref="GpuSpatialIndex"/>.
/// </summary>
public readonly record struct SpatialIndexStats(
    int EntityCount,
    int SegmentCount,
    int BvhNodeCount,
    int GroupCount,
    int GridWidth,
    int GridHeight,
    int GridEntryCount,
    int GridOverflowCount,
    long BlasGeneration,
    long TlasGeneration,
    bool UsesGpuBackend,
    Vector2 SceneMin,
    Vector2 SceneMax);

/// <summary>
/// Persistent world-space GPU-resident spatial index combining a 30-bit Morton Karras binary LBVH,
/// an adaptive dynamic CSR tiled grid (unlimited per-cell capacity + overflow bucket), and a
/// 2-level TLAS for O(G) group transform refits without rebuilding entity BLAS trees.
/// </summary>
public sealed class GpuSpatialIndex : IDisposable
{
    private const uint InvalidIndex = uint.MaxValue;
    private const int BezierSubdivisions = 24;
    private const int QuadraticSubdivisions = 16;
    private const int ArcSubdivisions = 24;

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSpatialIndexParams
    {
        public float SceneMinX;
        public float SceneMinY;
        public float SceneMaxX;
        public float SceneMaxY;
        public uint EntityCount;
        public uint BvhNodeCount;
        public uint GroupCount;
        public uint SegmentCount;
        public uint GridWidth;
        public uint GridHeight;
        public uint MaxCellsPerEntity;
        public uint RootBvhNode;
        public uint PointQueryCount;
        public uint RadiusQueryCount;
        public uint EntitySpanCount;
        public uint Flags;
        public float InvCamRow0X;
        public float InvCamRow0Y;
        public float InvCamRow0Z;
        public float InvCamRow0W;
        public float InvCamRow1X;
        public float InvCamRow1Y;
        public float InvCamRow1Z;
        public float InvCamRow1W;
        public uint GridOffsetsBase;
        public uint GridEntriesBase;
        public uint GridOffsetsLen;
        public uint GridEntriesLen;
        public uint RefitStart;
        public uint RefitCount;
        public uint RefitUseMap;
        public uint RefitPad;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSpatialPointQuery
    {
        public float X;
        public float Y;
        public float PickTolerance;
        public uint FilterMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSpatialRadiusQuery
    {
        public float X;
        public float Y;
        public float Radius;
        public uint FilterMask;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuSpatialMarqueeQuery
    {
        public float MinX;
        public float MinY;
        public float MaxX;
        public float MaxY;
        public uint Mode;
        public uint Shape;
        public uint FilterMask;
        public uint Reserved;
        public float InvCamRow0X;
        public float InvCamRow0Y;
        public float InvCamRow0Z;
        public float InvCamRow0W;
        public float InvCamRow1X;
        public float InvCamRow1Y;
        public float InvCamRow1Z;
        public float InvCamRow1W;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GpuMarqueeOutputHeader
    {
        public uint TotalMatches;
        public uint OverflowCount;
        public uint Capacity;
        public uint Reserved;
    }

    private readonly ReaderWriterLockSlim _lock = new(LockRecursionPolicy.NoRecursion);
    private readonly WgpuContext? _context;
    private readonly int _maxGridDimension;
    private readonly int _maxCellsPerEntity;

    private SpatialEntity[] _entities = Array.Empty<SpatialEntity>();
    private SpatialEntitySpan[] _spans = Array.Empty<SpatialEntitySpan>();
    private SpatialSegment[] _segments = Array.Empty<SpatialSegment>();
    private SpatialBvhNode[] _bvhNodes = Array.Empty<SpatialBvhNode>();
    private uint[] _sortedEntityIndices = Array.Empty<uint>();
    private uint[] _worldEntityIndices = Array.Empty<uint>();
    private readonly List<GroupRecord> _groups = new();

    private uint _worldBlasRoot = InvalidIndex;
    private int _gridWidth;
    private int _gridHeight;
    private uint[] _gridCellOffsets = Array.Empty<uint>();
    private uint[] _gridCellEntries = Array.Empty<uint>();
    private int _gridOverflowCount;
    private Vector2 _gridMin;
    private Vector2 _gridMax;

    private Vector2 _sceneMin;
    private Vector2 _sceneMax;
    private long _blasGeneration;
    private long _tlasGeneration;
    private bool _hasBuiltBlas;
    private bool _topologyDirty = true;
    private bool _boundsDirty;
    private bool _disposed;

    // Optional GPU-resident persistent storage buffers (populated when WgpuContext is supplied).
    private GpuBuffer? _entitiesBuffer;
    private GpuBuffer? _spansBuffer;
    private GpuBuffer? _segmentsBuffer;
    private GpuBuffer? _bvhNodesBuffer;
    private GpuBuffer? _sortedIndicesBuffer;
    private GpuBuffer? _groupsBuffer;
    private GpuBuffer? _gridOffsetsBuffer;
    private GpuBuffer? _gridEntriesBuffer;

    // Private compute pipeline & dispatch scratch resources (grow-only, reused across queries).
    private GpuBuffer? _packedIndicesBuffer;
    private GpuBuffer? _paramsBuffer;
    private GpuBuffer? _refitLevelNodesBuffer;
    private GpuBuffer? _pointQueriesBuffer;
    private GpuBuffer? _pointResultsBuffer;
    private GpuBuffer? _marqueeQueryBuffer;
    private GpuBuffer? _marqueeOutputBuffer;
    private GpuBuffer? _radiusQueriesBuffer;
    private GpuBuffer? _radiusResultsBuffer;

    private nint _shaderModule;
    private nint _group0Layout;
    private nint _pointG1Layout;
    private nint _marqueeG1Layout;
    private nint _radiusG1Layout;
    private nint _refitG1Layout;
    private nint _pointPipelineLayout;
    private nint _marqueePipelineLayout;
    private nint _radiusPipelineLayout;
    private nint _refitPipelineLayout;
    private nint _pointPipeline;
    private nint _pointGridPipeline;
    private nint _marqueePipeline;
    private nint _radiusPipeline;
    private nint _refitLeavesPipeline;
    private nint _refitLevelPipeline;
    private bool _gpuPipelinesReady;

    private sealed class GroupRecord
    {
        public uint GroupId;
        public uint OwnerId;
        public uint ZOrder;
        public SpatialGroupFlags Flags;
        public uint FirstEntity;
        public uint EntityCount;
        public Matrix3x2 WorldTransform;
        public Matrix3x2 InvTransform;
        public SpatialGroupInstance Instance;
        public Vector2 LocalMin;
        public Vector2 LocalMax;
        public bool HasLocalBounds;
        public bool BlasBuilt;
    }

    public GpuSpatialIndex(int maxGridDimension = 256, int maxCellsPerEntity = 64)
        : this(context: null, maxGridDimension, maxCellsPerEntity)
    {
    }

    public GpuSpatialIndex(WgpuContext? context, int maxGridDimension = 256, int maxCellsPerEntity = 64)
    {
        _context = context;
        _maxGridDimension = Math.Clamp(maxGridDimension, 1, 256);
        _maxCellsPerEntity = Math.Max(1, maxCellsPerEntity);
        if (_context != null && !_context.IsDisposed)
        {
            TryInitGpuPipelines();
        }
    }

    public GpuBuffer? EntitiesBuffer => _entitiesBuffer;
    public GpuBuffer? SpansBuffer => _spansBuffer;
    public GpuBuffer? SegmentsBuffer => _segmentsBuffer;
    public GpuBuffer? BvhNodesBuffer => _bvhNodesBuffer;
    public GpuBuffer? SortedIndicesBuffer => _sortedIndicesBuffer;
    public GpuBuffer? GroupInstancesBuffer => _groupsBuffer;
    public GpuBuffer? GridOffsetsBuffer => _gridOffsetsBuffer;
    public GpuBuffer? GridEntriesBuffer => _gridEntriesBuffer;

    public void UploadEntities(
        ReadOnlySpan<SpatialEntity> entities,
        ReadOnlySpan<SpatialEntitySpan> spans = default,
        ReadOnlySpan<SpatialSegment> segments = default)
    {
        // Stage and validate all inputs BEFORE acquiring write lock or mutating any internal state (atomic on error).
        if (spans.Length > entities.Length)
        {
            throw new ArgumentException("Spans length cannot exceed entities length.", nameof(spans));
        }

        var stagedEntities = entities.Length == 0 ? Array.Empty<SpatialEntity>() : entities.ToArray();
        for (int i = 0; i < stagedEntities.Length; i++)
        {
            ref var e = ref stagedEntities[i];
            if (!float.IsFinite(e.MinX) || !float.IsFinite(e.MinY) ||
                !float.IsFinite(e.MaxX) || !float.IsFinite(e.MaxY))
            {
                throw new ArgumentException($"Entity {i} contains non-finite bounds.", nameof(entities));
            }
            if (e.MinX > e.MaxX) (e.MinX, e.MaxX) = (e.MaxX, e.MinX);
            if (e.MinY > e.MaxY) (e.MinY, e.MaxY) = (e.MaxY, e.MinY);
        }

        var stagedSegments = segments.Length == 0 ? Array.Empty<SpatialSegment>() : segments.ToArray();
        for (int i = 0; i < stagedSegments.Length; i++)
        {
            ref readonly var s = ref stagedSegments[i];
            if (s.SegmentKind > (uint)SpatialSegmentKind.Arc)
            {
                throw new ArgumentException($"Segment {i} has unknown segment kind {s.SegmentKind}.", nameof(segments));
            }
            if (!float.IsFinite(s.HalfWidth) || s.HalfWidth < 0f)
            {
                throw new ArgumentException($"Segment {i} has invalid half-width.", nameof(segments));
            }
            if (!float.IsFinite(s.P0X) || !float.IsFinite(s.P0Y) ||
                !float.IsFinite(s.P1X) || !float.IsFinite(s.P1Y))
            {
                throw new ArgumentException($"Segment {i} contains non-finite endpoints.", nameof(segments));
            }
            if (s.SegmentKind >= (uint)SpatialSegmentKind.QuadraticBezier &&
                (!float.IsFinite(s.P2X) || !float.IsFinite(s.P2Y)))
            {
                throw new ArgumentException($"Segment {i} contains non-finite curve data.", nameof(segments));
            }
            if (s.SegmentKind >= (uint)SpatialSegmentKind.CubicBezier &&
                (!float.IsFinite(s.P3X) || !float.IsFinite(s.P3Y)))
            {
                throw new ArgumentException($"Segment {i} contains non-finite cubic/arc data.", nameof(segments));
            }
            if (s.SegmentKind == (uint)SpatialSegmentKind.Arc && (s.P1X < 0f || s.P1Y < 0f))
            {
                throw new ArgumentException($"Arc segment {i} has negative radii.", nameof(segments));
            }
        }

        var stagedSpans = spans.Length == 0 ? Array.Empty<SpatialEntitySpan>() : spans.ToArray();
        for (int i = 0; i < stagedSpans.Length; i++)
        {
            ref readonly var sp = ref stagedSpans[i];
            if (!float.IsFinite(sp.StrokeHalfWidth) || sp.StrokeHalfWidth < 0f)
            {
                throw new ArgumentException($"Span {i} has invalid stroke half-width.", nameof(spans));
            }
            if (sp.SegmentCount > 0)
            {
                ulong end = (ulong)sp.FirstSegment + sp.SegmentCount;
                if (end > (ulong)stagedSegments.Length)
                {
                    throw new ArgumentException($"Span {i} segment range [{sp.FirstSegment}..{end}) exceeds segment count {stagedSegments.Length}.", nameof(spans));
                }
            }
        }

        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();

            bool sameTopology = _hasBuiltBlas &&
                                !_topologyDirty &&
                                _bvhNodes.Length > 0 &&
                                stagedEntities.Length == _entities.Length &&
                                stagedEntities.Length > 0;
            if (sameTopology)
            {
                for (int g = 0; g < _groups.Count; g++)
                {
                    if (!_groups[g].BlasBuilt)
                    {
                        sameTopology = false;
                        break;
                    }
                }
            }
            if (sameTopology)
            {
                const uint groupLocalBit = (uint)SpatialEntityFlags.GroupLocal;
                for (int i = 0; i < stagedEntities.Length; i++)
                {
                    if ((stagedEntities[i].KindFlags & groupLocalBit) != (_entities[i].KindFlags & groupLocalBit))
                    {
                        sameTopology = false;
                        break;
                    }
                }
            }

            // Preserve assigned group indices in staged spans if topology matches.
            if (sameTopology && stagedSpans.Length > 0)
            {
                for (int g = 0; g < _groups.Count; g++)
                {
                    var grp = _groups[g];
                    int start = (int)Math.Min(grp.FirstEntity, (uint)stagedEntities.Length);
                    int end = (int)Math.Min((ulong)grp.FirstEntity + grp.EntityCount, (ulong)stagedEntities.Length);
                    for (int eidx = start; eidx < end && eidx < stagedSpans.Length; eidx++)
                    {
                        stagedSpans[eidx].GroupIndex = (uint)g;
                    }
                }
            }

            _entities = stagedEntities;
            _spans = stagedSpans;
            _segments = stagedSegments;
            _boundsDirty = true;

            if (!sameTopology)
            {
                // Clear stale BVH/grid immediately so queries before BuildOrRefit never read stale nodes/cells.
                _bvhNodes = Array.Empty<SpatialBvhNode>();
                _sortedEntityIndices = Array.Empty<uint>();
                _worldEntityIndices = Array.Empty<uint>();
                _worldBlasRoot = InvalidIndex;
                ClearTiledGrid();
                _sceneMin = Vector2.Zero;
                _sceneMax = Vector2.Zero;
                _hasBuiltBlas = false;
                _topologyDirty = true;
                for (int i = 0; i < _groups.Count; i++)
                {
                    _groups[i].BlasBuilt = false;
                    _groups[i].HasLocalBounds = false;
                    _groups[i].Instance.BlasRoot = InvalidIndex;
                    _groups[i].Instance.BlasNodeCount = 0;
                    _groups[i].Instance.WorldMinX = 0f;
                    _groups[i].Instance.WorldMinY = 0f;
                    _groups[i].Instance.WorldMaxX = 0f;
                    _groups[i].Instance.WorldMaxY = 0f;
                }
            }
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public void RefitGroupTlas(
        uint groupId,
        uint ownerId,
        uint zOrder,
        SpatialGroupFlags flags,
        uint firstEntity,
        uint entityCount,
        Matrix4x4 worldTransform)
    {
        var affine = new Matrix3x2(
            worldTransform.M11, worldTransform.M12,
            worldTransform.M21, worldTransform.M22,
            worldTransform.M41, worldTransform.M42);
        RefitGroupTlas(groupId, ownerId, zOrder, flags, firstEntity, entityCount, affine);
    }

    /// <summary>
    /// Upserts or updates a 2-level TLAS group instance in O(1)/O(G) time without rebuilding
    /// the entity BLAS when the group's entity range is unchanged.
    /// </summary>
    public void RefitGroupTlas(
        uint groupId,
        uint ownerId,
        uint zOrder,
        SpatialGroupFlags flags,
        uint firstEntity,
        uint entityCount,
        Matrix3x2 worldTransform)
    {
        if (!IsFiniteAffine(worldTransform) ||
            MathF.Abs(AffineDeterminant(worldTransform)) < 1e-12f ||
            !Matrix3x2.Invert(worldTransform, out var invTransform) ||
            !IsFiniteAffine(invTransform))
        {
            throw new ArgumentException("Group TLAS transform must be finite and invertible.", nameof(worldTransform));
        }

        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            GroupRecord? existing = null;
            for (int i = 0; i < _groups.Count; i++)
            {
                if (_groups[i].GroupId == groupId)
                {
                    existing = _groups[i];
                    break;
                }
            }

            if (existing != null)
            {
                bool rangeChanged = existing.FirstEntity != firstEntity || existing.EntityCount != entityCount;
                existing.OwnerId = ownerId;
                existing.ZOrder = zOrder;
                existing.Flags = flags | SpatialGroupFlags.Active;
                existing.FirstEntity = firstEntity;
                existing.EntityCount = entityCount;
                existing.WorldTransform = worldTransform;
                existing.InvTransform = invTransform;
                ApplyGroupInstanceTransform(existing);
                if (rangeChanged)
                {
                    existing.BlasBuilt = false;
                    existing.HasLocalBounds = false;
                    existing.Instance.BlasRoot = InvalidIndex;
                    existing.Instance.BlasNodeCount = 0;
                    _topologyDirty = true;
                }
                else if (existing.HasLocalBounds)
                {
                    TransformBounds(worldTransform, existing.LocalMin, existing.LocalMax, out var wmin, out var wmax);
                    existing.Instance.WorldMinX = wmin.X;
                    existing.Instance.WorldMinY = wmin.Y;
                    existing.Instance.WorldMaxX = wmax.X;
                    existing.Instance.WorldMaxY = wmax.Y;
                }
            }
            else
            {
                var record = new GroupRecord
                {
                    GroupId = groupId,
                    OwnerId = ownerId,
                    ZOrder = zOrder,
                    Flags = flags | SpatialGroupFlags.Active,
                    FirstEntity = firstEntity,
                    EntityCount = entityCount,
                    WorldTransform = worldTransform,
                    InvTransform = invTransform,
                    Instance = new SpatialGroupInstance
                    {
                        BlasRoot = InvalidIndex,
                        BlasNodeCount = 0,
                        GroupId = groupId
                    }
                };
                ApplyGroupInstanceTransform(record);
                _groups.Add(record);
                _topologyDirty = true;
            }

            RecomputeSceneBounds();
            _tlasGeneration++;
            SyncGroupGpuBuffer();
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Removes a TLAS group instance by ID so shrinking group lists do not leave ghost groups behind.
    /// </summary>
    public bool RemoveGroupTlas(uint groupId)
    {
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            for (int i = 0; i < _groups.Count; i++)
            {
                if (_groups[i].GroupId == groupId)
                {
                    _groups.RemoveAt(i);
                    _topologyDirty = true;
                    RecomputeSceneBounds();
                    _tlasGeneration++;
                    SyncGroupGpuBuffer();
                    return true;
                }
            }
            return false;
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    /// <summary>
    /// Clears all TLAS group instances from the spatial index.
    /// </summary>
    public void ClearGroups()
    {
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            if (_groups.Count == 0) return;
            _groups.Clear();
            _topologyDirty = true;
            RecomputeSceneBounds();
            _tlasGeneration++;
            SyncGroupGpuBuffer();
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public void BuildOrRefit(bool refitOnly = false, bool enableTiledGrid = true)
    {
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            if (_entities.Length == 0)
            {
                _bvhNodes = Array.Empty<SpatialBvhNode>();
                _sortedEntityIndices = Array.Empty<uint>();
                _worldEntityIndices = Array.Empty<uint>();
                _worldBlasRoot = InvalidIndex;
                ClearTiledGrid();
                _sceneMin = Vector2.Zero;
                _sceneMax = Vector2.Zero;
                _hasBuiltBlas = true;
                _topologyDirty = false;
                _boundsDirty = false;
                _blasGeneration++;
                SyncAllGpuBuffers();
                return;
            }

            bool allGroupsBuilt = true;
            for (int i = 0; i < _groups.Count; i++)
            {
                if (!_groups[i].BlasBuilt)
                {
                    allGroupsBuilt = false;
                    break;
                }
            }

            if (refitOnly && _hasBuiltBlas && !_topologyDirty && _bvhNodes.Length > 0 && allGroupsBuilt)
            {
                bool refitOnGpu = _gpuPipelinesReady &&
                                  _context != null &&
                                  !_context.IsDisposed &&
                                  TryDispatchGpuRefitBvhLocked();
                if (!refitOnGpu)
                {
                    RefitExistingBvh();
                }
                RefreshGroupWorldBounds();
                RecomputeSceneBounds();
                if (enableTiledGrid) BuildTiledCsrGrid();
                else ClearTiledGrid();
                _boundsDirty = false;
                _blasGeneration++;
                SyncAllGpuBuffers();
                return;
            }

            var nodesList = new List<SpatialBvhNode>(Math.Max(1, _entities.Length * 2));
            var sortedList = new List<uint>(_entities.Length);

            var inGroup = new bool[_entities.Length];
            for (int eidx = 0; eidx < _spans.Length; eidx++)
            {
                _spans[eidx].GroupIndex = InvalidIndex;
            }
            for (int g = 0; g < _groups.Count; g++)
            {
                var grp = _groups[g];
                int start = (int)Math.Min(grp.FirstEntity, (uint)_entities.Length);
                int end = (int)Math.Min((ulong)grp.FirstEntity + grp.EntityCount, (ulong)_entities.Length);
                for (int eidx = start; eidx < end; eidx++)
                {
                    inGroup[eidx] = true;
                    if (eidx < _spans.Length)
                    {
                        _spans[eidx].GroupIndex = (uint)g;
                    }
                }
            }

            var worldList = new List<uint>(_entities.Length);
            for (int eidx = 0; eidx < _entities.Length; eidx++)
            {
                if (!inGroup[eidx] && (_entities[eidx].KindFlags & (uint)SpatialEntityFlags.GroupLocal) == 0)
                {
                    worldList.Add((uint)eidx);
                }
            }
            _worldEntityIndices = worldList.ToArray();

            (_worldBlasRoot, _) = BuildLbvhForSubset(_worldEntityIndices, nodesList, sortedList);

            for (int g = 0; g < _groups.Count; g++)
            {
                var grp = _groups[g];
                int start = (int)Math.Min(grp.FirstEntity, (uint)_entities.Length);
                int end = (int)Math.Min((ulong)grp.FirstEntity + grp.EntityCount, (ulong)_entities.Length);
                int count = Math.Max(0, end - start);
                var subset = new uint[count];
                for (int i = 0; i < count; i++)
                {
                    subset[i] = (uint)(start + i);
                }
                var (root, nodeCount) = BuildLbvhForSubset(subset, nodesList, sortedList);
                grp.Instance.BlasRoot = root;
                grp.Instance.BlasNodeCount = nodeCount;
                grp.BlasBuilt = true;
                if (root != InvalidIndex && root < (uint)nodesList.Count)
                {
                    var rn = nodesList[(int)root];
                    grp.LocalMin = new Vector2(rn.MinX, rn.MinY);
                    grp.LocalMax = new Vector2(rn.MaxX, rn.MaxY);
                    grp.HasLocalBounds = true;
                    TransformBounds(grp.WorldTransform, grp.LocalMin, grp.LocalMax, out var wmin, out var wmax);
                    grp.Instance.WorldMinX = wmin.X;
                    grp.Instance.WorldMinY = wmin.Y;
                    grp.Instance.WorldMaxX = wmax.X;
                    grp.Instance.WorldMaxY = wmax.Y;
                }
                else
                {
                    grp.HasLocalBounds = false;
                    grp.Instance.WorldMinX = 0f;
                    grp.Instance.WorldMinY = 0f;
                    grp.Instance.WorldMaxX = 0f;
                    grp.Instance.WorldMaxY = 0f;
                }
            }

            _bvhNodes = nodesList.ToArray();
            _sortedEntityIndices = sortedList.ToArray();
            RecomputeSceneBounds();
            if (enableTiledGrid) BuildTiledCsrGrid();
            else ClearTiledGrid();
            _hasBuiltBlas = true;
            _topologyDirty = false;
            _boundsDirty = false;
            _blasGeneration++;
            SyncAllGpuBuffers();
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    public bool QueryPoint(
        Vector2 queryPoint,
        out SpatialHitResult hit,
        float pickTolerance = 0f,
        uint filterMask = 0,
        Matrix3x2? inverseCamera = null)
    {
        hit = SpatialHitResult.Miss;
        if (!float.IsFinite(queryPoint.X) || !float.IsFinite(queryPoint.Y) ||
            !float.IsFinite(pickTolerance) || pickTolerance < 0f ||
            !IsValidOptionalInverseCamera(inverseCamera))
        {
            return false;
        }

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            if (_entities.Length == 0 || (_worldBlasRoot == InvalidIndex && _groups.Count == 0))
            {
                return false;
            }
            if (CanUseGpuComputeLocked())
            {
                Span<Vector2> pts = stackalloc Vector2[1];
                Span<SpatialHitResult> res = stackalloc SpatialHitResult[1];
                pts[0] = queryPoint;
                if (TryDispatchGpuPointBatchLocked(pts, pickTolerance, filterMask, inverseCamera, res))
                {
                    hit = res[0];
                    return hit.IsHit;
                }
            }
            hit = QueryPointTopLocked(queryPoint, pickTolerance, filterMask, inverseCamera);
            return hit.IsHit;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public int QueryPointAll(
        Vector2 queryPoint,
        List<SpatialHitResult> results,
        float pickTolerance = 0f,
        uint filterMask = 0,
        Matrix3x2? inverseCamera = null)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        if (!float.IsFinite(queryPoint.X) || !float.IsFinite(queryPoint.Y) ||
            !float.IsFinite(pickTolerance) || pickTolerance < 0f ||
            !IsValidOptionalInverseCamera(inverseCamera))
        {
            return 0;
        }

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            ResolveQueryPoint(queryPoint, pickTolerance, inverseCamera, out var worldPt, out var worldTol);
            var dummy = SpatialHitResult.Miss;
            if (_worldBlasRoot != InvalidIndex)
            {
                TraverseBvhPoint(_worldBlasRoot, worldPt, worldPt, worldTol, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref dummy, results);
            }
            QueryGroupsPoint(worldPt, worldTol, filterMask, ref dummy, results);
            results.Sort(CompareHitsDescending);
            return results.Count;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public void QueryHoverBatch(
        ReadOnlySpan<Vector2> queryPoints,
        Span<SpatialHitResult> results,
        float pickTolerance = 0f,
        uint filterMask = 0,
        Matrix3x2? inverseCamera = null)
    {
        if (results.Length < queryPoints.Length)
        {
            throw new ArgumentException("Results span must be at least as long as queryPoints.", nameof(results));
        }

        bool validParams = float.IsFinite(pickTolerance) &&
                           pickTolerance >= 0f &&
                           IsValidOptionalInverseCamera(inverseCamera);

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            if (queryPoints.Length == 0) return;

            if (!validParams || _entities.Length == 0 || (_worldBlasRoot == InvalidIndex && _groups.Count == 0))
            {
                for (int i = 0; i < queryPoints.Length; i++)
                {
                    results[i] = SpatialHitResult.Miss;
                }
                return;
            }

            if (CanUseGpuComputeLocked() &&
                TryDispatchGpuPointBatchLocked(queryPoints, pickTolerance, filterMask, inverseCamera, results[..queryPoints.Length]))
            {
                return;
            }

            for (int i = 0; i < queryPoints.Length; i++)
            {
                var pt = queryPoints[i];
                results[i] = (float.IsFinite(pt.X) && float.IsFinite(pt.Y))
                    ? QueryPointTopLocked(pt, pickTolerance, filterMask, inverseCamera)
                    : SpatialHitResult.Miss;
            }
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public int QueryMarquee(
        Vector2 min,
        Vector2 max,
        SpatialMarqueeMode mode,
        List<SpatialHitResult> results,
        SpatialMarqueeShape shape = SpatialMarqueeShape.Rect,
        uint filterMask = 0,
        Matrix3x2? inverseCamera = null,
        int maxResults = int.MaxValue)
    {
        ArgumentNullException.ThrowIfNull(results);
        results.Clear();
        if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) ||
            !float.IsFinite(max.X) || !float.IsFinite(max.Y) ||
            !IsValidOptionalInverseCamera(inverseCamera))
        {
            return 0;
        }

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            if (_entities.Length == 0) return 0;

            var qmin = Vector2.Min(min, max);
            var qmax = Vector2.Max(min, max);
            bool useInvCam = inverseCamera.HasValue;
            Matrix3x2 invCam = inverseCamera ?? Matrix3x2.Identity;
            Matrix3x2 fwdCam = Matrix3x2.Identity;
            if (useInvCam)
            {
                if (MathF.Abs(AffineDeterminant(invCam)) < 1e-12f || !Matrix3x2.Invert(invCam, out fwdCam) || !IsFiniteAffine(fwdCam))
                {
                    return 0;
                }
            }

            if (CanUseGpuComputeLocked() &&
                TryDispatchGpuMarqueeLocked(qmin, qmax, mode, shape, filterMask, inverseCamera, results, maxResults, out int gpuTotal))
            {
                return gpuTotal;
            }

            bool rotatedCam = useInvCam && (MathF.Abs(invCam.M12) > 1e-6f || MathF.Abs(invCam.M21) > 1e-6f);
            Vector2 q0, q1, q2, q3;
            Vector2 rmin, rmax;
            if (useInvCam)
            {
                q0 = Vector2.Transform(qmin, invCam);
                q1 = Vector2.Transform(new Vector2(qmax.X, qmin.Y), invCam);
                q2 = Vector2.Transform(qmax, invCam);
                q3 = Vector2.Transform(new Vector2(qmin.X, qmax.Y), invCam);
                rmin = Vector2.Min(Vector2.Min(q0, q1), Vector2.Min(q2, q3));
                rmax = Vector2.Max(Vector2.Max(q0, q1), Vector2.Max(q2, q3));
            }
            else
            {
                q0 = qmin;
                q1 = new Vector2(qmax.X, qmin.Y);
                q2 = qmax;
                q3 = new Vector2(qmin.X, qmax.Y);
                rmin = qmin;
                rmax = qmax;
            }

            var marqueeCtx = new MarqueeQueryContext(
                qmin, qmax, rmin, rmax, q0, q1, q2, q3,
                useInvCam, rotatedCam, fwdCam, mode, shape);

            var allMatches = new List<SpatialHitResult>();
            if (_worldBlasRoot != InvalidIndex)
            {
                TraverseBvhMarquee(_worldBlasRoot, rmin, rmax, in marqueeCtx, filterMask, false, Matrix3x2.Identity, 0, allMatches);
            }

            for (int g = 0; g < _groups.Count; g++)
            {
                var grp = _groups[g];
                var flags = (SpatialGroupFlags)grp.Instance.Flags;
                if (!flags.HasFlag(SpatialGroupFlags.Active) ||
                    flags.HasFlag(SpatialGroupFlags.Hidden) ||
                    flags.HasFlag(SpatialGroupFlags.NonPickable) ||
                    grp.Instance.BlasRoot == InvalidIndex)
                {
                    continue;
                }
                if (!RectIntersectsRect(
                        rmin,
                        rmax,
                        new Vector2(grp.Instance.WorldMinX, grp.Instance.WorldMinY),
                        new Vector2(grp.Instance.WorldMaxX, grp.Instance.WorldMaxY)))
                {
                    continue;
                }
                TransformBounds(grp.InvTransform, rmin, rmax, out var localMin, out var localMax);
                TraverseBvhMarquee(grp.Instance.BlasRoot, localMin, localMax, in marqueeCtx, filterMask, true, grp.WorldTransform, grp.Instance.ZOrder, allMatches);
            }

            allMatches.Sort(CompareHitsDescending);
            int total = allMatches.Count;
            int writeCount = Math.Min(total, Math.Max(0, maxResults));
            if (results.Capacity < writeCount)
            {
                results.Capacity = writeCount;
            }
            for (int i = 0; i < writeCount; i++)
            {
                results.Add(allMatches[i]);
            }
            return total;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public bool QueryRadiusSnap(
        Vector2 queryPoint,
        float radius,
        out SpatialHitResult nearestHit,
        uint filterMask = 0,
        Matrix3x2? inverseCamera = null)
    {
        nearestHit = SpatialHitResult.Miss;
        if (!float.IsFinite(queryPoint.X) || !float.IsFinite(queryPoint.Y) ||
            !float.IsFinite(radius) || radius < 0f ||
            !IsValidOptionalInverseCamera(inverseCamera))
        {
            return false;
        }

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            if (_entities.Length == 0 || (_worldBlasRoot == InvalidIndex && _groups.Count == 0))
            {
                return false;
            }
            if (CanUseGpuComputeLocked() &&
                TryDispatchGpuRadiusSnapLocked(queryPoint, radius, filterMask, inverseCamera, out nearestHit))
            {
                return nearestHit.IsHit;
            }

            ResolveQueryPoint(queryPoint, radius, inverseCamera, out var worldPt, out var worldRadius);
            var best = SpatialHitResult.Miss;
            best.Distance = worldRadius;

            if (_worldBlasRoot != InvalidIndex)
            {
                TraverseBvhRadius(_worldBlasRoot, worldPt, worldPt, worldRadius, filterMask, false, Matrix3x2.Identity, 0, ref best);
            }

            for (int g = 0; g < _groups.Count; g++)
            {
                var grp = _groups[g];
                var flags = (SpatialGroupFlags)grp.Instance.Flags;
                if (!flags.HasFlag(SpatialGroupFlags.Active) ||
                    flags.HasFlag(SpatialGroupFlags.Hidden) ||
                    flags.HasFlag(SpatialGroupFlags.NonPickable) ||
                    grp.Instance.BlasRoot == InvalidIndex)
                {
                    continue;
                }
                float gd2 = PointToAabbDistSq(
                    worldPt,
                    new Vector2(grp.Instance.WorldMinX, grp.Instance.WorldMinY),
                    new Vector2(grp.Instance.WorldMaxX, grp.Instance.WorldMaxY));
                if (gd2 > best.Distance * best.Distance)
                {
                    continue;
                }
                var localPt = Vector2.Transform(worldPt, grp.InvTransform);
                float localRadius = best.Distance * AffineMaxScale(grp.InvTransform);
                TraverseBvhRadius(grp.Instance.BlasRoot, localPt, worldPt, localRadius, filterMask, true, grp.WorldTransform, grp.Instance.ZOrder, ref best);
            }

            if (!best.IsHit)
            {
                nearestHit = SpatialHitResult.Miss;
                return false;
            }
            nearestHit = best;
            return true;
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public SpatialIndexStats GetStats()
    {
        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            return new SpatialIndexStats(
                _entities.Length,
                _segments.Length,
                _bvhNodes.Length,
                _groups.Count,
                _gridWidth,
                _gridHeight,
                _gridCellEntries.Length,
                _gridOverflowCount,
                _blasGeneration,
                _tlasGeneration,
                _gpuPipelinesReady && _context != null && !_context.IsDisposed,
                _sceneMin,
                _sceneMax);
        }
        finally
        {
            _lock.ExitReadLock();
        }
    }

    public void Dispose()
    {
        // Do NOT dispose _lock here: concurrent callers blocked in EnterReadLock/EnterWriteLock
        // would observe ObjectDisposedException from ReaderWriterLockSlim itself rather than
        // our clean ThrowIfDisposed() check.
        _lock.EnterWriteLock();
        try
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseGpuBuffers();
            ReleaseGpuPipelines();
        }
        finally
        {
            _lock.ExitWriteLock();
        }
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(GpuSpatialIndex));
        }
    }

    private bool CanUseGpuComputeLocked() =>
        _gpuPipelinesReady &&
        _context != null &&
        !_context.IsDisposed &&
        !_boundsDirty &&
        !_topologyDirty;

    private unsafe void TryInitGpuPipelines()
    {
        if (_context == null || _context.IsDisposed) return;
        lock (_context.RenderLock)
        {
            if (_context.IsDisposed || _context.Device == null) return;
            try
            {
                var api = _context.Api;
                var device = _context.Device;

                // 1. Compile WGSL compute shader module.
                nint sourcePtr = SilkMarshal.StringToPtr(GpuSpatialIndexShaderSource.Source);
                nint labelPtr = SilkMarshal.StringToPtr("ProGPU.SpatialIndex");
                ShaderModule* shader = null;
                try
                {
                    var wgslDesc = new ShaderModuleWGSLDescriptor
                    {
                        Chain = new ChainedStruct { SType = SType.ShaderModuleWgslDescriptor },
                        Code = (byte*)sourcePtr
                    };
                    var smDesc = new ShaderModuleDescriptor
                    {
                        NextInChain = (ChainedStruct*)&wgslDesc,
                        Label = (byte*)labelPtr
                    };
                    shader = api.DeviceCreateShaderModule(device, &smDesc);
                }
                finally
                {
                    SilkMarshal.Free(sourcePtr);
                    SilkMarshal.Free(labelPtr);
                }
                if (shader == null)
                {
                    ReleaseGpuPipelinesLocked();
                    return;
                }
                _shaderModule = (nint)shader;

                // 2. Group 0 layout: 1 uniform + 6 storage (binding 4 is read_write Storage).
                var g0Entries = stackalloc BindGroupLayoutEntry[7];
                g0Entries[0] = new BindGroupLayoutEntry
                {
                    Binding = 0,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout
                    {
                        Type = BufferBindingType.Uniform,
                        HasDynamicOffset = false,
                        MinBindingSize = (ulong)Unsafe.SizeOf<GpuSpatialIndexParams>()
                    }
                };
                for (uint i = 1; i <= 6; i++)
                {
                    g0Entries[i] = new BindGroupLayoutEntry
                    {
                        Binding = i,
                        Visibility = ShaderStage.Compute,
                        Buffer = new BufferBindingLayout
                        {
                            Type = i == 4 ? BufferBindingType.Storage : BufferBindingType.ReadOnlyStorage,
                            HasDynamicOffset = false,
                            MinBindingSize = 0
                        }
                    };
                }
                var g0Desc = new BindGroupLayoutDescriptor { EntryCount = 7, Entries = g0Entries };
                var g0Layout = api.DeviceCreateBindGroupLayout(device, &g0Desc);
                _group0Layout = (nint)g0Layout;

                // Point G1: bindings 6 (read), 7 (read_write). Total storage = 6 + 2 = 8.
                var ptEntries = stackalloc BindGroupLayoutEntry[2];
                ptEntries[0] = new BindGroupLayoutEntry
                {
                    Binding = 6,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
                };
                ptEntries[1] = new BindGroupLayoutEntry
                {
                    Binding = 7,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage }
                };
                var ptDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = ptEntries };
                var ptG1 = api.DeviceCreateBindGroupLayout(device, &ptDesc);
                _pointG1Layout = (nint)ptG1;

                // Marquee G1: bindings 8 (uniform 64B), 9 (read_write). Total storage = 6 + 1 = 7.
                var mqEntries = stackalloc BindGroupLayoutEntry[2];
                mqEntries[0] = new BindGroupLayoutEntry
                {
                    Binding = 8,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout
                    {
                        Type = BufferBindingType.Uniform,
                        MinBindingSize = (ulong)Unsafe.SizeOf<GpuSpatialMarqueeQuery>()
                    }
                };
                mqEntries[1] = new BindGroupLayoutEntry
                {
                    Binding = 9,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage }
                };
                var mqDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = mqEntries };
                var mqG1 = api.DeviceCreateBindGroupLayout(device, &mqDesc);
                _marqueeG1Layout = (nint)mqG1;

                // Radius G1: bindings 10 (read), 11 (read_write). Total storage = 6 + 2 = 8.
                var rdEntries = stackalloc BindGroupLayoutEntry[2];
                rdEntries[0] = new BindGroupLayoutEntry
                {
                    Binding = 10,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
                };
                rdEntries[1] = new BindGroupLayoutEntry
                {
                    Binding = 11,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout { Type = BufferBindingType.Storage }
                };
                var rdDesc = new BindGroupLayoutDescriptor { EntryCount = 2, Entries = rdEntries };
                var rdG1 = api.DeviceCreateBindGroupLayout(device, &rdDesc);
                _radiusG1Layout = (nint)rdG1;

                // Refit G1: binding 1 (read). Total storage = 6 + 1 = 7.
                var rfEntry = new BindGroupLayoutEntry
                {
                    Binding = 1,
                    Visibility = ShaderStage.Compute,
                    Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }
                };
                var rfDesc = new BindGroupLayoutDescriptor { EntryCount = 1, Entries = &rfEntry };
                var rfG1 = api.DeviceCreateBindGroupLayout(device, &rfDesc);
                _refitG1Layout = (nint)rfG1;

                if (g0Layout == null || ptG1 == null || mqG1 == null || rdG1 == null || rfG1 == null)
                {
                    ReleaseGpuPipelinesLocked();
                    return;
                }

                // 3. Pipeline layouts.
                var ptPl = CreateTwoGroupPipelineLayout(api, device, g0Layout, ptG1);
                var mqPl = CreateTwoGroupPipelineLayout(api, device, g0Layout, mqG1);
                var rdPl = CreateTwoGroupPipelineLayout(api, device, g0Layout, rdG1);
                var rfPl = CreateTwoGroupPipelineLayout(api, device, g0Layout, rfG1);
                _pointPipelineLayout = (nint)ptPl;
                _marqueePipelineLayout = (nint)mqPl;
                _radiusPipelineLayout = (nint)rdPl;
                _refitPipelineLayout = (nint)rfPl;
                if (ptPl == null || mqPl == null || rdPl == null || rfPl == null)
                {
                    ReleaseGpuPipelinesLocked();
                    return;
                }

                // 4. Compute pipelines.
                var ptPipe = CreateComputePipeline(api, device, shader, ptPl, GpuSpatialIndexShaderSource.QueryPointBatchEntryPoint);
                var ptGridPipe = CreateComputePipeline(api, device, shader, ptPl, GpuSpatialIndexShaderSource.QueryPointGridBatchEntryPoint);
                var mqPipe = CreateComputePipeline(api, device, shader, mqPl, GpuSpatialIndexShaderSource.QueryMarqueeEntryPoint);
                var rdPipe = CreateComputePipeline(api, device, shader, rdPl, GpuSpatialIndexShaderSource.QueryRadiusSnapEntryPoint);
                var rfLeavesPipe = CreateComputePipeline(api, device, shader, rfPl, GpuSpatialIndexShaderSource.RefitBvhLeavesEntryPoint);
                var rfLevelPipe = CreateComputePipeline(api, device, shader, rfPl, GpuSpatialIndexShaderSource.RefitBvhInternalLevelEntryPoint);

                _pointPipeline = (nint)ptPipe;
                _pointGridPipeline = (nint)ptGridPipe;
                _marqueePipeline = (nint)mqPipe;
                _radiusPipeline = (nint)rdPipe;
                _refitLeavesPipeline = (nint)rfLeavesPipe;
                _refitLevelPipeline = (nint)rfLevelPipe;

                if (ptPipe == null || ptGridPipe == null || mqPipe == null ||
                    rdPipe == null || rfLeavesPipe == null || rfLevelPipe == null)
                {
                    ReleaseGpuPipelinesLocked();
                    return;
                }

                _gpuPipelinesReady = true;
            }
            catch
            {
                ReleaseGpuPipelinesLocked();
            }
        }
    }

    private static unsafe PipelineLayout* CreateTwoGroupPipelineLayout(
        IWebGpuApi api,
        Device* device,
        BindGroupLayout* g0,
        BindGroupLayout* g1)
    {
        var layouts = stackalloc BindGroupLayout*[2];
        layouts[0] = g0;
        layouts[1] = g1;
        var desc = new PipelineLayoutDescriptor
        {
            BindGroupLayoutCount = 2,
            BindGroupLayouts = layouts
        };
        return api.DeviceCreatePipelineLayout(device, &desc);
    }

    private static unsafe ComputePipeline* CreateComputePipeline(
        IWebGpuApi api,
        Device* device,
        ShaderModule* shader,
        PipelineLayout* layout,
        string entryPoint)
    {
        nint entryPtr = SilkMarshal.StringToPtr(entryPoint);
        nint labelPtr = SilkMarshal.StringToPtr($"ProGPU.SpatialIndex.{entryPoint}");
        try
        {
            var desc = new ComputePipelineDescriptor
            {
                Label = (byte*)labelPtr,
                Layout = layout,
                Compute = new ProgrammableStageDescriptor
                {
                    Module = shader,
                    EntryPoint = (byte*)entryPtr
                }
            };
            return api.DeviceCreateComputePipeline(device, &desc);
        }
        finally
        {
            SilkMarshal.Free(entryPtr);
            SilkMarshal.Free(labelPtr);
        }
    }

    private void ReleaseGpuPipelines()
    {
        if (_context == null)
        {
            _gpuPipelinesReady = false;
            return;
        }
        lock (_context.RenderLock)
        {
            ReleaseGpuPipelinesLocked();
        }
    }

    private unsafe void ReleaseGpuPipelinesLocked()
    {
        _gpuPipelinesReady = false;
        if (_context == null || _context.IsDisposed)
        {
            _pointPipeline = _pointGridPipeline = _marqueePipeline = _radiusPipeline = 0;
            _refitLeavesPipeline = _refitLevelPipeline = 0;
            _pointPipelineLayout = _marqueePipelineLayout = _radiusPipelineLayout = _refitPipelineLayout = 0;
            _group0Layout = _pointG1Layout = _marqueeG1Layout = _radiusG1Layout = _refitG1Layout = 0;
            _shaderModule = 0;
            return;
        }

        var api = _context.Api;
        if (_pointPipeline != 0) { api.ComputePipelineRelease((ComputePipeline*)_pointPipeline); _pointPipeline = 0; }
        if (_pointGridPipeline != 0) { api.ComputePipelineRelease((ComputePipeline*)_pointGridPipeline); _pointGridPipeline = 0; }
        if (_marqueePipeline != 0) { api.ComputePipelineRelease((ComputePipeline*)_marqueePipeline); _marqueePipeline = 0; }
        if (_radiusPipeline != 0) { api.ComputePipelineRelease((ComputePipeline*)_radiusPipeline); _radiusPipeline = 0; }
        if (_refitLeavesPipeline != 0) { api.ComputePipelineRelease((ComputePipeline*)_refitLeavesPipeline); _refitLeavesPipeline = 0; }
        if (_refitLevelPipeline != 0) { api.ComputePipelineRelease((ComputePipeline*)_refitLevelPipeline); _refitLevelPipeline = 0; }
        if (_pointPipelineLayout != 0) { api.PipelineLayoutRelease((PipelineLayout*)_pointPipelineLayout); _pointPipelineLayout = 0; }
        if (_marqueePipelineLayout != 0) { api.PipelineLayoutRelease((PipelineLayout*)_marqueePipelineLayout); _marqueePipelineLayout = 0; }
        if (_radiusPipelineLayout != 0) { api.PipelineLayoutRelease((PipelineLayout*)_radiusPipelineLayout); _radiusPipelineLayout = 0; }
        if (_refitPipelineLayout != 0) { api.PipelineLayoutRelease((PipelineLayout*)_refitPipelineLayout); _refitPipelineLayout = 0; }
        if (_group0Layout != 0) { api.BindGroupLayoutRelease((BindGroupLayout*)_group0Layout); _group0Layout = 0; }
        if (_pointG1Layout != 0) { api.BindGroupLayoutRelease((BindGroupLayout*)_pointG1Layout); _pointG1Layout = 0; }
        if (_marqueeG1Layout != 0) { api.BindGroupLayoutRelease((BindGroupLayout*)_marqueeG1Layout); _marqueeG1Layout = 0; }
        if (_radiusG1Layout != 0) { api.BindGroupLayoutRelease((BindGroupLayout*)_radiusG1Layout); _radiusG1Layout = 0; }
        if (_refitG1Layout != 0) { api.BindGroupLayoutRelease((BindGroupLayout*)_refitG1Layout); _refitG1Layout = 0; }
        if (_shaderModule != 0) { api.ShaderModuleRelease((ShaderModule*)_shaderModule); _shaderModule = 0; }
    }

    private void ReleaseGpuBuffers()
    {
        _entitiesBuffer?.Dispose(); _entitiesBuffer = null;
        _spansBuffer?.Dispose(); _spansBuffer = null;
        _segmentsBuffer?.Dispose(); _segmentsBuffer = null;
        _bvhNodesBuffer?.Dispose(); _bvhNodesBuffer = null;
        _sortedIndicesBuffer?.Dispose(); _sortedIndicesBuffer = null;
        _groupsBuffer?.Dispose(); _groupsBuffer = null;
        _gridOffsetsBuffer?.Dispose(); _gridOffsetsBuffer = null;
        _gridEntriesBuffer?.Dispose(); _gridEntriesBuffer = null;
        _packedIndicesBuffer?.Dispose(); _packedIndicesBuffer = null;
        _paramsBuffer?.Dispose(); _paramsBuffer = null;
        _refitLevelNodesBuffer?.Dispose(); _refitLevelNodesBuffer = null;
        _pointQueriesBuffer?.Dispose(); _pointQueriesBuffer = null;
        _pointResultsBuffer?.Dispose(); _pointResultsBuffer = null;
        _marqueeQueryBuffer?.Dispose(); _marqueeQueryBuffer = null;
        _marqueeOutputBuffer?.Dispose(); _marqueeOutputBuffer = null;
        _radiusQueriesBuffer?.Dispose(); _radiusQueriesBuffer = null;
        _radiusResultsBuffer?.Dispose(); _radiusResultsBuffer = null;
    }

    private void SyncAllGpuBuffers()
    {
        if (_context == null || _context.IsDisposed) return;
        lock (_context.RenderLock)
        {
            if (_context.IsDisposed) return;
            UploadOrReplaceBuffer(ref _entitiesBuffer, _entities, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Entities");
            UploadOrReplaceBuffer(ref _spansBuffer, _spans, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Spans");
            UploadOrReplaceBuffer(ref _segmentsBuffer, _segments, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Segments");
            UploadOrReplaceBuffer(ref _bvhNodesBuffer, _bvhNodes, BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, "ProGPU SpatialIndex BVH Nodes");
            UploadOrReplaceBuffer(ref _sortedIndicesBuffer, _sortedEntityIndices, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Sorted Indices");
            UploadOrReplaceBuffer(ref _gridOffsetsBuffer, _gridCellOffsets, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Grid Offsets");
            UploadOrReplaceBuffer(ref _gridEntriesBuffer, _gridCellEntries, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Grid Entries");
            SyncPackedIndicesGpuBufferLocked();
            SyncGroupGpuBufferLocked();
        }
    }

    private void SyncPackedIndicesGpuBufferLocked()
    {
        if (_context == null || _context.IsDisposed) return;
        int totalLen = _sortedEntityIndices.Length + _gridCellOffsets.Length + _gridCellEntries.Length;
        uint requiredBytes = Math.Max(16u, (uint)Math.Max(1, totalLen) * sizeof(uint));
        EnsureBuffer(ref _packedIndicesBuffer, requiredBytes, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Packed Indices");
        uint offsetBytes = 0;
        if (_sortedEntityIndices.Length > 0)
        {
            _packedIndicesBuffer!.Write(_sortedEntityIndices.AsSpan(), offsetBytes);
            offsetBytes += (uint)_sortedEntityIndices.Length * sizeof(uint);
        }
        if (_gridCellOffsets.Length > 0)
        {
            _packedIndicesBuffer!.Write(_gridCellOffsets.AsSpan(), offsetBytes);
            offsetBytes += (uint)_gridCellOffsets.Length * sizeof(uint);
        }
        if (_gridCellEntries.Length > 0)
        {
            _packedIndicesBuffer!.Write(_gridCellEntries.AsSpan(), offsetBytes);
        }
    }

    private void SyncGroupGpuBuffer()
    {
        if (_context == null || _context.IsDisposed) return;
        lock (_context.RenderLock)
        {
            SyncGroupGpuBufferLocked();
        }
    }

    private void SyncGroupGpuBufferLocked()
    {
        if (_context == null || _context.IsDisposed) return;
        var instances = new SpatialGroupInstance[_groups.Count];
        for (int i = 0; i < _groups.Count; i++)
        {
            instances[i] = _groups[i].Instance;
        }
        UploadOrReplaceBuffer(ref _groupsBuffer, instances, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Group TLAS");
    }

    private void EnsureBuffer(ref GpuBuffer? buffer, uint requiredBytes, BufferUsage usage, string label)
    {
        uint aligned = Math.Max(16u, (requiredBytes + 15u) & ~15u);
        if (buffer == null || buffer.Size < aligned)
        {
            buffer?.Dispose();
            buffer = new GpuBuffer(_context!, aligned, usage, label);
        }
    }

    private void UploadOrReplaceBuffer<T>(ref GpuBuffer? buffer, T[] data, BufferUsage usage, string label) where T : unmanaged
    {
        if (_context == null || _context.IsDisposed) return;
        uint stride = (uint)Unsafe.SizeOf<T>();
        uint requiredBytes = Math.Max(16u, (uint)Math.Max(1, data.Length) * stride);
        EnsureBuffer(ref buffer, requiredBytes, usage, label);
        if (data.Length > 0)
        {
            buffer!.Write(data.AsSpan());
        }
    }

    private GpuSpatialIndexParams BuildGpuParams(
        Vector2 sceneBoundsMin,
        Vector2 sceneBoundsMax,
        uint pointQueryCount,
        uint radiusQueryCount,
        Matrix3x2? inverseCamera,
        uint refitStart = 0,
        uint refitCount = 0,
        uint refitUseMap = 0)
    {
        var inv = inverseCamera ?? Matrix3x2.Identity;
        uint sortedLen = (uint)_sortedEntityIndices.Length;
        uint offsetsLen = (uint)_gridCellOffsets.Length;
        uint entriesLen = (uint)_gridCellEntries.Length;
        return new GpuSpatialIndexParams
        {
            SceneMinX = sceneBoundsMin.X,
            SceneMinY = sceneBoundsMin.Y,
            SceneMaxX = sceneBoundsMax.X,
            SceneMaxY = sceneBoundsMax.Y,
            EntityCount = (uint)_entities.Length,
            BvhNodeCount = (uint)_bvhNodes.Length,
            GroupCount = (uint)_groups.Count,
            SegmentCount = (uint)_segments.Length,
            GridWidth = (uint)_gridWidth,
            GridHeight = (uint)_gridHeight,
            MaxCellsPerEntity = (uint)_maxCellsPerEntity,
            RootBvhNode = _worldBlasRoot,
            PointQueryCount = pointQueryCount,
            RadiusQueryCount = radiusQueryCount,
            EntitySpanCount = (uint)_spans.Length,
            Flags = 0,
            InvCamRow0X = inv.M11,
            InvCamRow0Y = inv.M21,
            InvCamRow0Z = inv.M31,
            InvCamRow0W = inverseCamera.HasValue ? 1f : 0f,
            InvCamRow1X = inv.M12,
            InvCamRow1Y = inv.M22,
            InvCamRow1Z = inv.M32,
            InvCamRow1W = 0f,
            GridOffsetsBase = sortedLen,
            GridEntriesBase = sortedLen + offsetsLen,
            GridOffsetsLen = offsetsLen,
            GridEntriesLen = entriesLen,
            RefitStart = refitStart,
            RefitCount = refitCount,
            RefitUseMap = refitUseMap,
            RefitPad = 0
        };
    }

    private unsafe BindGroup* CreateGroup0BindGroupLocked()
    {
        if (_paramsBuffer == null || _entitiesBuffer == null || _spansBuffer == null ||
            _segmentsBuffer == null || _bvhNodesBuffer == null || _packedIndicesBuffer == null ||
            _groupsBuffer == null || _group0Layout == 0)
        {
            return null;
        }
        var entries = stackalloc BindGroupEntry[7];
        entries[0] = new BindGroupEntry { Binding = 0, Buffer = _paramsBuffer.BufferPtr, Offset = 0, Size = (ulong)Unsafe.SizeOf<GpuSpatialIndexParams>() };
        entries[1] = new BindGroupEntry { Binding = 1, Buffer = _entitiesBuffer.BufferPtr, Offset = 0, Size = _entitiesBuffer.Size };
        entries[2] = new BindGroupEntry { Binding = 2, Buffer = _spansBuffer.BufferPtr, Offset = 0, Size = _spansBuffer.Size };
        entries[3] = new BindGroupEntry { Binding = 3, Buffer = _segmentsBuffer.BufferPtr, Offset = 0, Size = _segmentsBuffer.Size };
        entries[4] = new BindGroupEntry { Binding = 4, Buffer = _bvhNodesBuffer.BufferPtr, Offset = 0, Size = _bvhNodesBuffer.Size };
        entries[5] = new BindGroupEntry { Binding = 5, Buffer = _packedIndicesBuffer.BufferPtr, Offset = 0, Size = _packedIndicesBuffer.Size };
        entries[6] = new BindGroupEntry { Binding = 6, Buffer = _groupsBuffer.BufferPtr, Offset = 0, Size = _groupsBuffer.Size };
        var desc = new BindGroupDescriptor
        {
            Layout = (BindGroupLayout*)_group0Layout,
            EntryCount = 7,
            Entries = entries
        };
        return _context!.Api.DeviceCreateBindGroup(_context.Device, &desc);
    }

    private unsafe bool SubmitSingleComputePassLocked(
        ComputePipeline* pipeline,
        BindGroup* group0,
        BindGroup* group1,
        uint workgroupsX,
        string label)
    {
        var api = _context!.Api;
        var device = _context.Device;
        CommandEncoder* encoder = null;
        CommandBuffer* cmdBuf = null;
        try
        {
            nint encLabel = SilkMarshal.StringToPtr(label);
            var encDesc = new CommandEncoderDescriptor { Label = (byte*)encLabel };
            encoder = api.DeviceCreateCommandEncoder(device, &encDesc);
            SilkMarshal.Free(encLabel);
            if (encoder == null) return false;

            var passDesc = new ComputePassDescriptor();
            var pass = api.CommandEncoderBeginComputePass(encoder, &passDesc);
            api.ComputePassEncoderSetPipeline(pass, pipeline);
            api.ComputePassEncoderSetBindGroup(pass, 0, group0, 0, null);
            api.ComputePassEncoderSetBindGroup(pass, 1, group1, 0, null);
            api.ComputePassEncoderDispatchWorkgroups(pass, workgroupsX, 1, 1);
            api.ComputePassEncoderEnd(pass);
            api.ComputePassEncoderRelease(pass);

            nint cbLabel = SilkMarshal.StringToPtr($"{label}.Submit");
            var cbDesc = new CommandBufferDescriptor { Label = (byte*)cbLabel };
            cmdBuf = api.CommandEncoderFinish(encoder, &cbDesc);
            SilkMarshal.Free(cbLabel);
            if (cmdBuf == null) return false;

            _context.Submit(1, &cmdBuf);
            return true;
        }
        finally
        {
            if (cmdBuf != null) api.CommandBufferRelease(cmdBuf);
            if (encoder != null) api.CommandEncoderRelease(encoder);
        }
    }

    private unsafe bool TryDispatchGpuPointBatchLocked(
        ReadOnlySpan<Vector2> queryPoints,
        float pickTolerance,
        uint filterMask,
        Matrix3x2? inverseCamera,
        Span<SpatialHitResult> outHits)
    {
        if (_context == null || _context.IsDisposed || !_gpuPipelinesReady || queryPoints.Length == 0)
        {
            return false;
        }

        lock (_context.RenderLock)
        {
            if (_context.IsDisposed || !_gpuPipelinesReady) return false;
            if (_entitiesBuffer == null || _bvhNodesBuffer == null || _packedIndicesBuffer == null || _groupsBuffer == null)
            {
                return false;
            }

            BindGroup* g0 = null;
            BindGroup* g1 = null;
            try
            {
                int n = queryPoints.Length;
                var gpuQueries = new GpuSpatialPointQuery[n];
                for (int i = 0; i < n; i++)
                {
                    var p = queryPoints[i];
                    bool finite = float.IsFinite(p.X) && float.IsFinite(p.Y);
                    gpuQueries[i] = new GpuSpatialPointQuery
                    {
                        X = finite ? p.X : 0f,
                        Y = finite ? p.Y : 0f,
                        PickTolerance = pickTolerance,
                        FilterMask = filterMask
                    };
                }

                bool useGrid = _gridWidth > 0 && _gridHeight > 0 && _gridCellOffsets.Length > 0;
                var sceneMin = useGrid ? _gridMin : _sceneMin;
                var sceneMax = useGrid ? _gridMax : _sceneMax;

                EnsureBuffer(ref _paramsBuffer, (uint)Unsafe.SizeOf<GpuSpatialIndexParams>(), BufferUsage.Uniform | BufferUsage.CopyDst, "ProGPU SpatialIndex Params");
                _paramsBuffer!.WriteSingle(BuildGpuParams(sceneMin, sceneMax, (uint)n, 0, inverseCamera));

                uint qBytes = (uint)n * (uint)Unsafe.SizeOf<GpuSpatialPointQuery>();
                uint rBytes = (uint)n * (uint)Unsafe.SizeOf<SpatialHitResult>();
                EnsureBuffer(ref _pointQueriesBuffer, qBytes, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Point Queries");
                EnsureBuffer(ref _pointResultsBuffer, rBytes, BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, "ProGPU SpatialIndex Point Results");
                _pointQueriesBuffer!.Write(gpuQueries.AsSpan());

                g0 = CreateGroup0BindGroupLocked();
                if (g0 == null) return false;

                var g1Entries = stackalloc BindGroupEntry[2];
                g1Entries[0] = new BindGroupEntry { Binding = 6, Buffer = _pointQueriesBuffer.BufferPtr, Offset = 0, Size = _pointQueriesBuffer.Size };
                g1Entries[1] = new BindGroupEntry { Binding = 7, Buffer = _pointResultsBuffer!.BufferPtr, Offset = 0, Size = _pointResultsBuffer.Size };
                var g1Desc = new BindGroupDescriptor
                {
                    Layout = (BindGroupLayout*)_pointG1Layout,
                    EntryCount = 2,
                    Entries = g1Entries
                };
                g1 = _context.Api.DeviceCreateBindGroup(_context.Device, &g1Desc);
                if (g1 == null) return false;

                var pipeline = (ComputePipeline*)(useGrid ? _pointGridPipeline : _pointPipeline);
                uint groups = ((uint)n + 63u) / 64u;
                if (!SubmitSingleComputePassLocked(pipeline, g0, g1, groups, "ProGPU.SpatialIndex.Point"))
                {
                    return false;
                }

                _pointResultsBuffer.ReadBytes(MemoryMarshal.AsBytes(outHits[..n]));
                for (int i = 0; i < n; i++)
                {
                    var p = queryPoints[i];
                    if (!float.IsFinite(p.X) || !float.IsFinite(p.Y))
                    {
                        outHits[i] = SpatialHitResult.Miss;
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (g1 != null) _context.Api.BindGroupRelease(g1);
                if (g0 != null) _context.Api.BindGroupRelease(g0);
            }
        }
    }

    private unsafe bool TryDispatchGpuMarqueeLocked(
        Vector2 qmin,
        Vector2 qmax,
        SpatialMarqueeMode mode,
        SpatialMarqueeShape shape,
        uint filterMask,
        Matrix3x2? inverseCamera,
        List<SpatialHitResult> results,
        int maxResults,
        out int totalCount)
    {
        totalCount = 0;
        if (_context == null || _context.IsDisposed || !_gpuPipelinesReady || _entities.Length == 0)
        {
            return false;
        }

        lock (_context.RenderLock)
        {
            if (_context.IsDisposed || !_gpuPipelinesReady) return false;
            if (_entitiesBuffer == null || _bvhNodesBuffer == null || _packedIndicesBuffer == null || _groupsBuffer == null)
            {
                return false;
            }

            BindGroup* g0 = null;
            BindGroup* g1 = null;
            try
            {
                int cap = Math.Max(1, _entities.Length);
                uint headerBytes = (uint)Unsafe.SizeOf<GpuMarqueeOutputHeader>();
                uint hitBytes = (uint)Unsafe.SizeOf<SpatialHitResult>();
                uint outBytes = headerBytes + (uint)cap * hitBytes;

                EnsureBuffer(ref _paramsBuffer, (uint)Unsafe.SizeOf<GpuSpatialIndexParams>(), BufferUsage.Uniform | BufferUsage.CopyDst, "ProGPU SpatialIndex Params");
                EnsureBuffer(ref _marqueeQueryBuffer, (uint)Unsafe.SizeOf<GpuSpatialMarqueeQuery>(), BufferUsage.Uniform | BufferUsage.CopyDst, "ProGPU SpatialIndex Marquee Query");
                EnsureBuffer(ref _marqueeOutputBuffer, outBytes, BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, "ProGPU SpatialIndex Marquee Output");

                var inv = inverseCamera ?? Matrix3x2.Identity;
                _paramsBuffer!.WriteSingle(BuildGpuParams(_sceneMin, _sceneMax, 0, 0, inverseCamera));
                _marqueeQueryBuffer!.WriteSingle(new GpuSpatialMarqueeQuery
                {
                    MinX = qmin.X,
                    MinY = qmin.Y,
                    MaxX = qmax.X,
                    MaxY = qmax.Y,
                    Mode = (uint)mode,
                    Shape = (uint)shape,
                    FilterMask = filterMask,
                    Reserved = 0,
                    InvCamRow0X = inv.M11,
                    InvCamRow0Y = inv.M21,
                    InvCamRow0Z = inv.M31,
                    InvCamRow0W = inverseCamera.HasValue ? 1f : 0f,
                    InvCamRow1X = inv.M12,
                    InvCamRow1Y = inv.M22,
                    InvCamRow1Z = inv.M32,
                    InvCamRow1W = 0f
                });
                _marqueeOutputBuffer!.WriteSingle(new GpuMarqueeOutputHeader
                {
                    TotalMatches = 0,
                    OverflowCount = 0,
                    Capacity = (uint)cap,
                    Reserved = 0
                });

                g0 = CreateGroup0BindGroupLocked();
                if (g0 == null) return false;

                var g1Entries = stackalloc BindGroupEntry[2];
                g1Entries[0] = new BindGroupEntry { Binding = 8, Buffer = _marqueeQueryBuffer.BufferPtr, Offset = 0, Size = (ulong)Unsafe.SizeOf<GpuSpatialMarqueeQuery>() };
                g1Entries[1] = new BindGroupEntry { Binding = 9, Buffer = _marqueeOutputBuffer.BufferPtr, Offset = 0, Size = _marqueeOutputBuffer.Size };
                var g1Desc = new BindGroupDescriptor
                {
                    Layout = (BindGroupLayout*)_marqueeG1Layout,
                    EntryCount = 2,
                    Entries = g1Entries
                };
                g1 = _context.Api.DeviceCreateBindGroup(_context.Device, &g1Desc);
                if (g1 == null) return false;

                uint groups = ((uint)_entities.Length + 63u) / 64u;
                if (!SubmitSingleComputePassLocked((ComputePipeline*)_marqueePipeline, g0, g1, groups, "ProGPU.SpatialIndex.Marquee"))
                {
                    return false;
                }

                Span<byte> hdrBytes = stackalloc byte[(int)headerBytes];
                _marqueeOutputBuffer.ReadBytes(hdrBytes, 0);
                var header = MemoryMarshal.Read<GpuMarqueeOutputHeader>(hdrBytes);
                totalCount = (int)header.TotalMatches;
                int written = (int)Math.Min(header.TotalMatches, (uint)cap);
                if (written > 0 && maxResults > 0)
                {
                    var allHits = new SpatialHitResult[written];
                    _marqueeOutputBuffer.ReadBytes(MemoryMarshal.AsBytes(allHits.AsSpan()), headerBytes);
                    Array.Sort(allHits, CompareHitsDescending);
                    int writeCount = Math.Min(written, maxResults);
                    if (results.Capacity < writeCount)
                    {
                        results.Capacity = writeCount;
                    }
                    for (int i = 0; i < writeCount; i++)
                    {
                        results.Add(allHits[i]);
                    }
                }
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (g1 != null) _context.Api.BindGroupRelease(g1);
                if (g0 != null) _context.Api.BindGroupRelease(g0);
            }
        }
    }

    private unsafe bool TryDispatchGpuRadiusSnapLocked(
        Vector2 queryPoint,
        float radius,
        uint filterMask,
        Matrix3x2? inverseCamera,
        out SpatialHitResult nearestHit)
    {
        nearestHit = SpatialHitResult.Miss;
        if (_context == null || _context.IsDisposed || !_gpuPipelinesReady) return false;

        lock (_context.RenderLock)
        {
            if (_context.IsDisposed || !_gpuPipelinesReady) return false;
            if (_entitiesBuffer == null || _bvhNodesBuffer == null || _packedIndicesBuffer == null || _groupsBuffer == null)
            {
                return false;
            }

            BindGroup* g0 = null;
            BindGroup* g1 = null;
            try
            {
                EnsureBuffer(ref _paramsBuffer, (uint)Unsafe.SizeOf<GpuSpatialIndexParams>(), BufferUsage.Uniform | BufferUsage.CopyDst, "ProGPU SpatialIndex Params");
                EnsureBuffer(ref _radiusQueriesBuffer, (uint)Unsafe.SizeOf<GpuSpatialRadiusQuery>(), BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Radius Queries");
                EnsureBuffer(ref _radiusResultsBuffer, (uint)Unsafe.SizeOf<SpatialHitResult>(), BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, "ProGPU SpatialIndex Radius Results");

                _paramsBuffer!.WriteSingle(BuildGpuParams(_sceneMin, _sceneMax, 0, 1, inverseCamera));
                _radiusQueriesBuffer!.WriteSingle(new GpuSpatialRadiusQuery
                {
                    X = queryPoint.X,
                    Y = queryPoint.Y,
                    Radius = radius,
                    FilterMask = filterMask
                });

                g0 = CreateGroup0BindGroupLocked();
                if (g0 == null) return false;

                var g1Entries = stackalloc BindGroupEntry[2];
                g1Entries[0] = new BindGroupEntry { Binding = 10, Buffer = _radiusQueriesBuffer.BufferPtr, Offset = 0, Size = _radiusQueriesBuffer.Size };
                g1Entries[1] = new BindGroupEntry { Binding = 11, Buffer = _radiusResultsBuffer!.BufferPtr, Offset = 0, Size = _radiusResultsBuffer.Size };
                var g1Desc = new BindGroupDescriptor
                {
                    Layout = (BindGroupLayout*)_radiusG1Layout,
                    EntryCount = 2,
                    Entries = g1Entries
                };
                g1 = _context.Api.DeviceCreateBindGroup(_context.Device, &g1Desc);
                if (g1 == null) return false;

                if (!SubmitSingleComputePassLocked((ComputePipeline*)_radiusPipeline, g0, g1, 1, "ProGPU.SpatialIndex.Radius"))
                {
                    return false;
                }

                Span<SpatialHitResult> res = stackalloc SpatialHitResult[1];
                _radiusResultsBuffer.ReadBytes(MemoryMarshal.AsBytes(res));
                nearestHit = res[0].IsHit ? res[0] : SpatialHitResult.Miss;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (g1 != null) _context.Api.BindGroupRelease(g1);
                if (g0 != null) _context.Api.BindGroupRelease(g0);
            }
        }
    }

    private unsafe bool TryDispatchGpuRefitBvhLocked()
    {
        if (_context == null || _context.IsDisposed || !_gpuPipelinesReady || _bvhNodes.Length == 0)
        {
            return false;
        }

        int totalNodes = _bvhNodes.Length;
        var depths = new int[totalNodes];
        var leafNodes = new List<uint>(totalNodes / 2 + 1);
        int maxInternalDepth = -1;

        for (int i = 0; i < totalNodes; i++)
        {
            int d = 0;
            uint curr = _bvhNodes[i].Parent;
            while (curr != InvalidIndex && curr < (uint)totalNodes && d < totalNodes)
            {
                d++;
                curr = _bvhNodes[curr].Parent;
            }
            depths[i] = d;
            if ((_bvhNodes[i].Flags & SpatialBvhNode.FlagLeaf) != 0)
            {
                leafNodes.Add((uint)i);
            }
            else if (d > maxInternalDepth)
            {
                maxInternalDepth = d;
            }
        }

        if (leafNodes.Count == 0) return false;

        var levelBuckets = maxInternalDepth >= 0 ? new List<uint>[maxInternalDepth + 1] : Array.Empty<List<uint>>();
        for (int d = 0; d < levelBuckets.Length; d++)
        {
            levelBuckets[d] = new List<uint>();
        }
        for (int i = 0; i < totalNodes; i++)
        {
            if ((_bvhNodes[i].Flags & SpatialBvhNode.FlagLeaf) == 0 && depths[i] < levelBuckets.Length)
            {
                levelBuckets[depths[i]].Add((uint)i);
            }
        }

        var levelNodes = new List<uint>(totalNodes);
        uint leafStart = 0;
        uint leafCount = (uint)leafNodes.Count;
        levelNodes.AddRange(leafNodes);

        var levelRanges = new List<(uint Start, uint Count)>(levelBuckets.Length);
        for (int d = levelBuckets.Length - 1; d >= 0; d--)
        {
            if (levelBuckets[d].Count > 0)
            {
                levelRanges.Add(((uint)levelNodes.Count, (uint)levelBuckets[d].Count));
                levelNodes.AddRange(levelBuckets[d]);
            }
        }

        lock (_context.RenderLock)
        {
            if (_context.IsDisposed || !_gpuPipelinesReady) return false;
            BindGroup* g0 = null;
            BindGroup* g1 = null;
            try
            {
                UploadOrReplaceBuffer(ref _entitiesBuffer, _entities, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Entities");
                UploadOrReplaceBuffer(ref _spansBuffer, _spans, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Spans");
                UploadOrReplaceBuffer(ref _segmentsBuffer, _segments, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Segments");
                UploadOrReplaceBuffer(ref _bvhNodesBuffer, _bvhNodes, BufferUsage.Storage | BufferUsage.CopyDst | BufferUsage.CopySrc, "ProGPU SpatialIndex BVH Nodes");
                SyncPackedIndicesGpuBufferLocked();
                SyncGroupGpuBufferLocked();

                EnsureBuffer(ref _paramsBuffer, (uint)Unsafe.SizeOf<GpuSpatialIndexParams>(), BufferUsage.Uniform | BufferUsage.CopyDst, "ProGPU SpatialIndex Params");
                var levelArr = levelNodes.ToArray();
                UploadOrReplaceBuffer(ref _refitLevelNodesBuffer, levelArr, BufferUsage.Storage | BufferUsage.CopyDst, "ProGPU SpatialIndex Refit Nodes");

                g0 = CreateGroup0BindGroupLocked();
                if (g0 == null) return false;

                var g1Entry = new BindGroupEntry { Binding = 1, Buffer = _refitLevelNodesBuffer!.BufferPtr, Offset = 0, Size = _refitLevelNodesBuffer.Size };
                var g1Desc = new BindGroupDescriptor
                {
                    Layout = (BindGroupLayout*)_refitG1Layout,
                    EntryCount = 1,
                    Entries = &g1Entry
                };
                g1 = _context.Api.DeviceCreateBindGroup(_context.Device, &g1Desc);
                if (g1 == null) return false;

                // 1. Refit all leaf AABBs across world + group BLAS trees.
                _paramsBuffer!.WriteSingle(BuildGpuParams(_sceneMin, _sceneMax, 0, 0, null, leafStart, leafCount, refitUseMap: 1));
                if (!SubmitSingleComputePassLocked((ComputePipeline*)_refitLeavesPipeline, g0, g1, (leafCount + 63u) / 64u, "ProGPU.SpatialIndex.RefitLeaves"))
                {
                    return false;
                }

                // 2. Refit internal nodes level-by-level bottom-up (zero cross-workgroup races).
                for (int i = 0; i < levelRanges.Count; i++)
                {
                    var (start, count) = levelRanges[i];
                    _paramsBuffer.WriteSingle(BuildGpuParams(_sceneMin, _sceneMax, 0, 0, null, start, count, refitUseMap: 1));
                    if (!SubmitSingleComputePassLocked((ComputePipeline*)_refitLevelPipeline, g0, g1, (count + 63u) / 64u, "ProGPU.SpatialIndex.RefitLevel"))
                    {
                        return false;
                    }
                }

                // 3. Read back refitted BVH nodes to keep CPU/GPU state synchronized.
                _bvhNodesBuffer!.ReadBytes(MemoryMarshal.AsBytes(_bvhNodes.AsSpan()));
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (g1 != null) _context.Api.BindGroupRelease(g1);
                if (g0 != null) _context.Api.BindGroupRelease(g0);
            }
        }
    }

    private static void ApplyGroupInstanceTransform(GroupRecord rec)
    {
        rec.Instance.InvM11 = rec.InvTransform.M11;
        rec.Instance.InvM12 = rec.InvTransform.M12;
        rec.Instance.InvM21 = rec.InvTransform.M21;
        rec.Instance.InvM22 = rec.InvTransform.M22;
        rec.Instance.InvM31 = rec.InvTransform.M31;
        rec.Instance.InvM32 = rec.InvTransform.M32;
        rec.Instance.OwnerId = rec.OwnerId;
        rec.Instance.ZOrder = rec.ZOrder;
        rec.Instance.Flags = (uint)rec.Flags;
        rec.Instance.GroupId = rec.GroupId;
    }

    private (uint Root, uint NodeCount) BuildLbvhForSubset(
        uint[] subset,
        List<SpatialBvhNode> nodesList,
        List<uint> sortedList)
    {
        int n = subset.Length;
        if (n == 0) return (InvalidIndex, 0);

        uint baseNode = (uint)nodesList.Count;
        uint baseSorted = (uint)sortedList.Count;

        if (n == 1)
        {
            uint eidx = subset[0];
            ref readonly var e = ref _entities[eidx];
            sortedList.Add(eidx);
            nodesList.Add(new SpatialBvhNode
            {
                MinX = e.MinX,
                MinY = e.MinY,
                MaxX = e.MaxX,
                MaxY = e.MaxY,
                LeftOrFirst = baseSorted,
                RightOrCount = 1,
                Parent = InvalidIndex,
                Flags = SpatialBvhNode.FlagLeaf | SpatialBvhNode.FlagValid
            });
            return (baseNode, 1);
        }

        float cminX = float.MaxValue, cminY = float.MaxValue;
        float cmaxX = float.MinValue, cmaxY = float.MinValue;
        for (int i = 0; i < n; i++)
        {
            ref readonly var e = ref _entities[subset[i]];
            float cx = 0.5f * (e.MinX + e.MaxX);
            float cy = 0.5f * (e.MinY + e.MaxY);
            if (cx < cminX) cminX = cx;
            if (cy < cminY) cminY = cy;
            if (cx > cmaxX) cmaxX = cx;
            if (cy > cmaxY) cmaxY = cy;
        }
        float extX = MathF.Max(cmaxX - cminX, 1e-6f);
        float extY = MathF.Max(cmaxY - cminY, 1e-6f);

        var pairs = new ulong[n];
        for (int i = 0; i < n; i++)
        {
            uint eidx = subset[i];
            ref readonly var e = ref _entities[eidx];
            float cx = 0.5f * (e.MinX + e.MaxX);
            float cy = 0.5f * (e.MinY + e.MaxY);
            uint code = MortonEncode2D((cx - cminX) / extX, (cy - cminY) / extY);
            pairs[i] = ((ulong)code << 32) | eidx;
        }
        Array.Sort(pairs);

        int internalCount = n - 1;
        int totalNodes = 2 * n - 1;
        var localNodes = new SpatialBvhNode[totalNodes];
        for (int i = 0; i < internalCount; i++)
        {
            localNodes[i] = new SpatialBvhNode
            {
                MinX = float.MaxValue,
                MinY = float.MaxValue,
                MaxX = float.MinValue,
                MaxY = float.MinValue,
                Parent = InvalidIndex,
                Flags = SpatialBvhNode.FlagValid
            };
        }

        for (int k = 0; k < n; k++)
        {
            uint eidx = (uint)pairs[k];
            sortedList.Add(eidx);
            ref readonly var e = ref _entities[eidx];
            localNodes[internalCount + k] = new SpatialBvhNode
            {
                MinX = e.MinX,
                MinY = e.MinY,
                MaxX = e.MaxX,
                MaxY = e.MaxY,
                LeftOrFirst = baseSorted + (uint)k,
                RightOrCount = 1,
                Parent = InvalidIndex,
                Flags = SpatialBvhNode.FlagLeaf | SpatialBvhNode.FlagValid
            };
        }

        int Delta(int i, int j)
        {
            if (j < 0 || j >= n) return -1;
            uint ki = (uint)(pairs[i] >> 32);
            uint kj = (uint)(pairs[j] >> 32);
            if (ki != kj) return BitOperations.LeadingZeroCount(ki ^ kj);
            return 32 + BitOperations.LeadingZeroCount((uint)i ^ (uint)j);
        }

        for (int i = 0; i < internalCount; i++)
        {
            int d = (Delta(i, i + 1) - Delta(i, i - 1) >= 0) ? 1 : -1;
            int deltaMin = Delta(i, i - d);
            int lMax = 2;
            while (Delta(i, i + lMax * d) > deltaMin) lMax <<= 1;
            int l = 0;
            for (int t = lMax >> 1; t >= 1; t >>= 1)
            {
                if (Delta(i, i + (l + t) * d) > deltaMin) l += t;
            }
            int j = i + l * d;
            int deltaNode = Delta(i, j);
            int s = 0;
            int step = l;
            do
            {
                step = (step + 1) >> 1;
                if (s + step < l && Delta(i, i + (s + step) * d) > deltaNode) s += step;
            } while (step > 1);
            int gamma = i + s * d + Math.Min(d, 0);
            int leftLocal = (Math.Min(i, j) == gamma) ? (internalCount + gamma) : gamma;
            int rightLocal = (Math.Max(i, j) == gamma + 1) ? (internalCount + gamma + 1) : (gamma + 1);
            uint parentGlobal = baseNode + (uint)i;
            localNodes[i].LeftOrFirst = baseNode + (uint)leftLocal;
            localNodes[i].RightOrCount = baseNode + (uint)rightLocal;
            localNodes[leftLocal].Parent = parentGlobal;
            localNodes[rightLocal].Parent = parentGlobal;
        }

        var arrived = new byte[totalNodes];
        for (int k = 0; k < n; k++)
        {
            int currLocal = internalCount + k;
            while (true)
            {
                uint parentGlobal = localNodes[currLocal].Parent;
                if (parentGlobal == InvalidIndex) break;
                int pLocal = (int)(parentGlobal - baseNode);
                arrived[pLocal]++;
                if (arrived[pLocal] < 2) break;
                int lLocal = (int)(localNodes[pLocal].LeftOrFirst - baseNode);
                int rLocal = (int)(localNodes[pLocal].RightOrCount - baseNode);
                ref readonly var ln = ref localNodes[lLocal];
                ref readonly var rn = ref localNodes[rLocal];
                localNodes[pLocal].MinX = MathF.Min(ln.MinX, rn.MinX);
                localNodes[pLocal].MinY = MathF.Min(ln.MinY, rn.MinY);
                localNodes[pLocal].MaxX = MathF.Max(ln.MaxX, rn.MaxX);
                localNodes[pLocal].MaxY = MathF.Max(ln.MaxY, rn.MaxY);
                currLocal = pLocal;
            }
        }

        nodesList.AddRange(localNodes);
        return (baseNode, (uint)totalNodes);
    }

    private void RefitExistingBvh()
    {
        int total = _bvhNodes.Length;
        if (total == 0) return;
        var arrived = new byte[total];
        for (int i = 0; i < total; i++)
        {
            if ((_bvhNodes[i].Flags & SpatialBvhNode.FlagLeaf) == 0) continue;
            int first = (int)_bvhNodes[i].LeftOrFirst;
            int end = Math.Min(first + (int)_bvhNodes[i].RightOrCount, _sortedEntityIndices.Length);
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int slot = first; slot < end; slot++)
            {
                uint eidx = _sortedEntityIndices[slot];
                if (eidx < (uint)_entities.Length)
                {
                    ref readonly var e = ref _entities[eidx];
                    if (e.MinX < minX) minX = e.MinX;
                    if (e.MinY < minY) minY = e.MinY;
                    if (e.MaxX > maxX) maxX = e.MaxX;
                    if (e.MaxY > maxY) maxY = e.MaxY;
                }
            }
            _bvhNodes[i].MinX = minX;
            _bvhNodes[i].MinY = minY;
            _bvhNodes[i].MaxX = maxX;
            _bvhNodes[i].MaxY = maxY;

            int curr = i;
            while (true)
            {
                uint parent = _bvhNodes[curr].Parent;
                if (parent == InvalidIndex) break;
                int p = (int)parent;
                arrived[p]++;
                if (arrived[p] < 2) break;
                ref readonly var ln = ref _bvhNodes[_bvhNodes[p].LeftOrFirst];
                ref readonly var rn = ref _bvhNodes[_bvhNodes[p].RightOrCount];
                _bvhNodes[p].MinX = MathF.Min(ln.MinX, rn.MinX);
                _bvhNodes[p].MinY = MathF.Min(ln.MinY, rn.MinY);
                _bvhNodes[p].MaxX = MathF.Max(ln.MaxX, rn.MaxX);
                _bvhNodes[p].MaxY = MathF.Max(ln.MaxY, rn.MaxY);
                curr = p;
            }
        }
    }

    private void RefreshGroupWorldBounds()
    {
        for (int g = 0; g < _groups.Count; g++)
        {
            var grp = _groups[g];
            uint root = grp.Instance.BlasRoot;
            if (root != InvalidIndex && root < (uint)_bvhNodes.Length)
            {
                ref readonly var rn = ref _bvhNodes[root];
                grp.LocalMin = new Vector2(rn.MinX, rn.MinY);
                grp.LocalMax = new Vector2(rn.MaxX, rn.MaxY);
                grp.HasLocalBounds = true;
                TransformBounds(grp.WorldTransform, grp.LocalMin, grp.LocalMax, out var wmin, out var wmax);
                grp.Instance.WorldMinX = wmin.X;
                grp.Instance.WorldMinY = wmin.Y;
                grp.Instance.WorldMaxX = wmax.X;
                grp.Instance.WorldMaxY = wmax.Y;
            }
        }
    }

    private void RecomputeSceneBounds()
    {
        var smin = new Vector2(float.MaxValue, float.MaxValue);
        var smax = new Vector2(float.MinValue, float.MinValue);
        bool any = false;
        if (_worldBlasRoot != InvalidIndex && _worldBlasRoot < (uint)_bvhNodes.Length)
        {
            ref readonly var rn = ref _bvhNodes[_worldBlasRoot];
            smin = new Vector2(rn.MinX, rn.MinY);
            smax = new Vector2(rn.MaxX, rn.MaxY);
            any = true;
        }
        for (int g = 0; g < _groups.Count; g++)
        {
            var grp = _groups[g];
            if (grp.HasLocalBounds)
            {
                smin = Vector2.Min(smin, new Vector2(grp.Instance.WorldMinX, grp.Instance.WorldMinY));
                smax = Vector2.Max(smax, new Vector2(grp.Instance.WorldMaxX, grp.Instance.WorldMaxY));
                any = true;
            }
        }
        _sceneMin = any ? smin : Vector2.Zero;
        _sceneMax = any ? smax : Vector2.Zero;
    }

    private void ClearTiledGrid()
    {
        _gridWidth = 0;
        _gridHeight = 0;
        _gridCellOffsets = Array.Empty<uint>();
        _gridCellEntries = Array.Empty<uint>();
        _gridOverflowCount = 0;
        _gridMin = Vector2.Zero;
        _gridMax = Vector2.Zero;
    }

    private void BuildTiledCsrGrid()
    {
        int n = _worldEntityIndices.Length;
        if (n == 0)
        {
            ClearTiledGrid();
            return;
        }

        // Grid owns its own world-BLAS bounds independently of TLAS group transforms.
        Vector2 gmin, gmax;
        if (_worldBlasRoot != InvalidIndex && _worldBlasRoot < (uint)_bvhNodes.Length)
        {
            ref readonly var rn = ref _bvhNodes[_worldBlasRoot];
            gmin = new Vector2(rn.MinX, rn.MinY);
            gmax = new Vector2(rn.MaxX, rn.MaxY);
        }
        else
        {
            gmin = _sceneMin;
            gmax = _sceneMax;
        }
        _gridMin = gmin;
        _gridMax = gmax;

        float maxDim = _maxGridDimension;
        float extX = MathF.Max(gmax.X - gmin.X, 1e-6f);
        float extY = MathF.Max(gmax.Y - gmin.Y, 1e-6f);
        float targetCells = Math.Clamp(n / 4f, 1f, maxDim * maxDim);
        float aspect = Math.Clamp(extX / extY, 0.125f, 8f);
        int gw = (int)Math.Clamp(MathF.Round(MathF.Sqrt(targetCells * aspect)), 1f, maxDim);
        int gh = (int)Math.Clamp(MathF.Round(MathF.Sqrt(targetCells / aspect)), 1f, maxDim);
        _gridWidth = gw;
        _gridHeight = gh;

        int overflowBucket = gw * gh;
        int bucketCount = overflowBucket + 1;
        var counts = new uint[bucketCount];
        float invX = gw / extX;
        float invY = gh / extY;
        const uint excluded = (uint)(SpatialEntityFlags.Hidden | SpatialEntityFlags.NonPickable);

        for (int i = 0; i < n; i++)
        {
            uint eidx = _worldEntityIndices[i];
            ref readonly var e = ref _entities[eidx];
            if ((e.KindFlags & excluded) != 0) continue;
            int cx0 = ClampCell((e.MinX - gmin.X) * invX, gw);
            int cy0 = ClampCell((e.MinY - gmin.Y) * invY, gh);
            int cx1 = ClampCell((e.MaxX - gmin.X) * invX, gw);
            int cy1 = ClampCell((e.MaxY - gmin.Y) * invY, gh);
            long spanCells = (long)(cx1 - cx0 + 1) * (cy1 - cy0 + 1);
            if (spanCells > _maxCellsPerEntity)
            {
                counts[overflowBucket]++;
            }
            else
            {
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    int row = cy * gw;
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        counts[row + cx]++;
                    }
                }
            }
        }

        _gridCellOffsets = new uint[bucketCount + 1];
        uint total = 0;
        for (int i = 0; i < bucketCount; i++)
        {
            _gridCellOffsets[i] = total;
            total += counts[i];
        }
        _gridCellOffsets[bucketCount] = total;
        _gridOverflowCount = (int)counts[overflowBucket];

        _gridCellEntries = new uint[total];
        var cursors = new uint[bucketCount];
        Array.Copy(_gridCellOffsets, cursors, bucketCount);

        for (int i = 0; i < n; i++)
        {
            uint eidx = _worldEntityIndices[i];
            ref readonly var e = ref _entities[eidx];
            if ((e.KindFlags & excluded) != 0) continue;
            int cx0 = ClampCell((e.MinX - gmin.X) * invX, gw);
            int cy0 = ClampCell((e.MinY - gmin.Y) * invY, gh);
            int cx1 = ClampCell((e.MaxX - gmin.X) * invX, gw);
            int cy1 = ClampCell((e.MaxY - gmin.Y) * invY, gh);
            long spanCells = (long)(cx1 - cx0 + 1) * (cy1 - cy0 + 1);
            if (spanCells > _maxCellsPerEntity)
            {
                _gridCellEntries[cursors[overflowBucket]++] = eidx;
            }
            else
            {
                for (int cy = cy0; cy <= cy1; cy++)
                {
                    int row = cy * gw;
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        _gridCellEntries[cursors[row + cx]++] = eidx;
                    }
                }
            }
        }
    }

    private SpatialHitResult QueryPointTopLocked(
        Vector2 queryPoint,
        float pickTolerance,
        uint filterMask,
        Matrix3x2? inverseCamera)
    {
        ResolveQueryPoint(queryPoint, pickTolerance, inverseCamera, out var worldPt, out var worldTol);
        var best = SpatialHitResult.Miss;

        if (_gridWidth > 0 && _gridHeight > 0 && _gridCellOffsets.Length > 0)
        {
            QueryPointTiledGrid(worldPt, worldTol, filterMask, ref best);
        }
        else if (_worldBlasRoot != InvalidIndex)
        {
            TraverseBvhPoint(_worldBlasRoot, worldPt, worldPt, worldTol, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref best, null);
        }

        QueryGroupsPoint(worldPt, worldTol, filterMask, ref best, null);
        return best;
    }

    private void QueryPointTiledGrid(Vector2 worldPt, float worldTol, uint filterMask, ref SpatialHitResult best)
    {
        if (worldPt.X + worldTol >= _gridMin.X && worldPt.X - worldTol <= _gridMax.X &&
            worldPt.Y + worldTol >= _gridMin.Y && worldPt.Y - worldTol <= _gridMax.Y)
        {
            float extX = MathF.Max(_gridMax.X - _gridMin.X, 1e-6f);
            float extY = MathF.Max(_gridMax.Y - _gridMin.Y, 1e-6f);
            float invX = _gridWidth / extX;
            float invY = _gridHeight / extY;
            int cx0 = ClampCell((worldPt.X - worldTol - _gridMin.X) * invX, _gridWidth);
            int cy0 = ClampCell((worldPt.Y - worldTol - _gridMin.Y) * invY, _gridHeight);
            int cx1 = ClampCell((worldPt.X + worldTol - _gridMin.X) * invX, _gridWidth);
            int cy1 = ClampCell((worldPt.Y + worldTol - _gridMin.Y) * invY, _gridHeight);

            for (int cy = cy0; cy <= cy1; cy++)
            {
                int row = cy * _gridWidth;
                for (int cx = cx0; cx <= cx1; cx++)
                {
                    int cell = row + cx;
                    uint start = _gridCellOffsets[cell];
                    uint end = _gridCellOffsets[cell + 1];
                    for (uint c = start; c < end; c++)
                    {
                        TestPointEntity(_gridCellEntries[c], worldPt, worldPt, worldTol, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref best, null);
                    }
                }
            }
        }
        int overflowBucket = _gridWidth * _gridHeight;
        uint ovStart = _gridCellOffsets[overflowBucket];
        uint ovEnd = _gridCellOffsets[overflowBucket + 1];
        for (uint c = ovStart; c < ovEnd; c++)
        {
            TestPointEntity(_gridCellEntries[c], worldPt, worldPt, worldTol, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref best, null);
        }
    }

    private void QueryGroupsPoint(
        Vector2 worldPt,
        float worldTol,
        uint filterMask,
        ref SpatialHitResult best,
        List<SpatialHitResult>? allHits)
    {
        for (int g = 0; g < _groups.Count; g++)
        {
            var grp = _groups[g];
            var flags = (SpatialGroupFlags)grp.Instance.Flags;
            if (!flags.HasFlag(SpatialGroupFlags.Active) ||
                flags.HasFlag(SpatialGroupFlags.Hidden) ||
                flags.HasFlag(SpatialGroupFlags.NonPickable) ||
                grp.Instance.BlasRoot == InvalidIndex)
            {
                continue;
            }
            if (worldPt.X < grp.Instance.WorldMinX - worldTol || worldPt.X > grp.Instance.WorldMaxX + worldTol ||
                worldPt.Y < grp.Instance.WorldMinY - worldTol || worldPt.Y > grp.Instance.WorldMaxY + worldTol)
            {
                continue;
            }
            var localPt = Vector2.Transform(worldPt, grp.InvTransform);
            float localTol = worldTol * AffineMaxScale(grp.InvTransform);
            TraverseBvhPoint(grp.Instance.BlasRoot, localPt, worldPt, localTol, worldTol, filterMask, true, grp.WorldTransform, grp.Instance.ZOrder, ref best, allHits);
        }
    }

    private void TraverseBvhPoint(
        uint root,
        Vector2 localPt,
        Vector2 worldPt,
        float localTol,
        float worldTol,
        uint filterMask,
        bool hasGroup,
        Matrix3x2 toWorld,
        uint groupZ,
        ref SpatialHitResult best,
        List<SpatialHitResult>? allHits)
    {
        if (root == InvalidIndex || root >= (uint)_bvhNodes.Length) return;
        Span<uint> fastStack = stackalloc uint[128];
        int sp = 0;
        Stack<uint>? overflow = null;
        fastStack[sp++] = root;

        while (sp > 0 || (overflow != null && overflow.Count > 0))
        {
            uint nodeIdx = (overflow != null && overflow.Count > 0) ? overflow.Pop() : fastStack[--sp];
            if (nodeIdx >= (uint)_bvhNodes.Length) continue;
            ref readonly var node = ref _bvhNodes[nodeIdx];
            if ((node.Flags & SpatialBvhNode.FlagValid) == 0) continue;
            if (localPt.X < node.MinX - localTol || localPt.X > node.MaxX + localTol ||
                localPt.Y < node.MinY - localTol || localPt.Y > node.MaxY + localTol)
            {
                continue;
            }
            if ((node.Flags & SpatialBvhNode.FlagLeaf) != 0)
            {
                int first = (int)node.LeftOrFirst;
                int end = Math.Min(first + (int)node.RightOrCount, _sortedEntityIndices.Length);
                for (int slot = first; slot < end; slot++)
                {
                    TestPointEntity(_sortedEntityIndices[slot], localPt, worldPt, localTol, worldTol, filterMask, hasGroup, toWorld, groupZ, ref best, allHits);
                }
            }
            else
            {
                if (sp < fastStack.Length) fastStack[sp++] = node.RightOrCount;
                else (overflow ??= new Stack<uint>()).Push(node.RightOrCount);
                if (sp < fastStack.Length) fastStack[sp++] = node.LeftOrFirst;
                else (overflow ??= new Stack<uint>()).Push(node.LeftOrFirst);
            }
        }
    }

    private static bool WorldToleranceAccepts(
        Vector2 worldPt,
        float worldTol,
        bool hasGroup,
        Matrix3x2 toWorld,
        in ClosestPointInfo info)
    {
        if (!info.Inside) return false;
        if (!hasGroup || info.InsideStrict) return true;
        var worldHit = Vector2.Transform(info.Point, toWorld);
        float worldDist = Vector2.Distance(worldPt, worldHit);
        float localDist = MathF.Sqrt(info.DistSq);
        float boundaryScale = info.StrokeHalfWidth > 0f
            ? MathF.Max(0f, 1f - info.StrokeHalfWidth / MathF.Max(localDist, 1e-12f))
            : 1f;
        return (worldDist * boundaryScale) <= worldTol;
    }

    private void TestPointEntity(
        uint eidx,
        Vector2 localPt,
        Vector2 worldPt,
        float localTol,
        float worldTol,
        uint filterMask,
        bool hasGroup,
        Matrix3x2 toWorld,
        uint groupZ,
        ref SpatialHitResult best,
        List<SpatialHitResult>? allHits)
    {
        if (eidx >= (uint)_entities.Length) return;
        ref readonly var entity = ref _entities[eidx];
        if (!EntityPassesFilter(in entity, filterMask)) return;
        if (localPt.X < entity.MinX - localTol || localPt.X > entity.MaxX + localTol ||
            localPt.Y < entity.MinY - localTol || localPt.Y > entity.MaxY + localTol)
        {
            return;
        }
        var info = EvalEntityClosest(localPt, eidx, in entity, localTol, preferInside: true, worldPt, worldTol, hasGroup, toWorld);
        if (!WorldToleranceAccepts(worldPt, worldTol, hasGroup, toWorld, in info)) return;

        Vector2 worldHit = info.Point;
        float dist = MathF.Sqrt(info.DistSq);
        uint effZ = entity.ZOrder;
        if (hasGroup)
        {
            worldHit = Vector2.Transform(info.Point, toWorld);
            dist = Vector2.Distance(worldPt, worldHit);
            effZ = Math.Max(entity.ZOrder, groupZ);
        }

        var record = new SpatialHitResult
        {
            Hit = 1,
            EntityId = entity.EntityId,
            OwnerId = entity.OwnerId,
            EntityIndex = eidx,
            ZOrder = effZ,
            Distance = dist,
            HitX = worldHit.X,
            HitY = worldHit.Y
        };
        allHits?.Add(record);
        if (IsBetterPointHit(in record, in best))
        {
            best = record;
        }
    }

    private readonly struct MarqueeQueryContext
    {
        public readonly Vector2 QueryMin;
        public readonly Vector2 QueryMax;
        public readonly Vector2 WorldAabbMin;
        public readonly Vector2 WorldAabbMax;
        public readonly Vector2 Q0;
        public readonly Vector2 Q1;
        public readonly Vector2 Q2;
        public readonly Vector2 Q3;
        public readonly bool UseInvCam;
        public readonly bool RotatedCam;
        public readonly Matrix3x2 FwdCam;
        public readonly SpatialMarqueeMode Mode;
        public readonly SpatialMarqueeShape Shape;

        public MarqueeQueryContext(
            Vector2 queryMin,
            Vector2 queryMax,
            Vector2 worldAabbMin,
            Vector2 worldAabbMax,
            Vector2 q0,
            Vector2 q1,
            Vector2 q2,
            Vector2 q3,
            bool useInvCam,
            bool rotatedCam,
            Matrix3x2 fwdCam,
            SpatialMarqueeMode mode,
            SpatialMarqueeShape shape)
        {
            QueryMin = queryMin;
            QueryMax = queryMax;
            WorldAabbMin = worldAabbMin;
            WorldAabbMax = worldAabbMax;
            Q0 = q0;
            Q1 = q1;
            Q2 = q2;
            Q3 = q3;
            UseInvCam = useInvCam;
            RotatedCam = rotatedCam;
            FwdCam = fwdCam;
            Mode = mode;
            Shape = shape;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool PointInsideRegion(Vector2 worldPt)
        {
            if (RotatedCam)
            {
                var camPt = Vector2.Transform(worldPt, FwdCam);
                return Shape == SpatialMarqueeShape.Ellipse
                    ? PointInEllipse(camPt, QueryMin, QueryMax)
                    : PointInRect(camPt, QueryMin, QueryMax);
            }
            return Shape == SpatialMarqueeShape.Ellipse
                ? PointInEllipse(worldPt, WorldAabbMin, WorldAabbMax)
                : PointInRect(worldPt, WorldAabbMin, WorldAabbMax);
        }

        public bool SegmentCrossesRegion(Vector2 p0, Vector2 p1, float worldHw)
        {
            if (RotatedCam)
            {
                if (Shape == SpatialMarqueeShape.Ellipse)
                {
                    float camPad = worldHw * AffineMaxScale(FwdCam);
                    return SegmentIntersectsEllipse(
                        Vector2.Transform(p0, FwdCam),
                        Vector2.Transform(p1, FwdCam),
                        QueryMin,
                        QueryMax,
                        camPad);
                }
                return SegmentDistSqToQuad(p0, p1, Q0, Q1, Q2, Q3, FwdCam, QueryMin, QueryMax) <= worldHw * worldHw;
            }
            return Shape == SpatialMarqueeShape.Ellipse
                ? SegmentIntersectsEllipse(p0, p1, WorldAabbMin, WorldAabbMax, worldHw)
                : (SegmentDistSqToRect(p0, p1, WorldAabbMin, WorldAabbMax) <= worldHw * worldHw);
        }
    }

    private void TraverseBvhMarquee(
        uint root,
        Vector2 localMin,
        Vector2 localMax,
        in MarqueeQueryContext mq,
        uint filterMask,
        bool hasGroup,
        Matrix3x2 toWorld,
        uint groupZ,
        List<SpatialHitResult> matches)
    {
        if (root == InvalidIndex || root >= (uint)_bvhNodes.Length) return;
        var stack = new Stack<uint>(64);
        stack.Push(root);
        while (stack.Count > 0)
        {
            uint nodeIdx = stack.Pop();
            if (nodeIdx >= (uint)_bvhNodes.Length) continue;
            ref readonly var node = ref _bvhNodes[nodeIdx];
            if ((node.Flags & SpatialBvhNode.FlagValid) == 0) continue;
            if (!RectIntersectsRect(localMin, localMax, new Vector2(node.MinX, node.MinY), new Vector2(node.MaxX, node.MaxY)))
            {
                continue;
            }
            if ((node.Flags & SpatialBvhNode.FlagLeaf) != 0)
            {
                int first = (int)node.LeftOrFirst;
                int end = Math.Min(first + (int)node.RightOrCount, _sortedEntityIndices.Length);
                for (int slot = first; slot < end; slot++)
                {
                    uint eidx = _sortedEntityIndices[slot];
                    if (eidx >= (uint)_entities.Length) continue;
                    ref readonly var entity = ref _entities[eidx];
                    if (!EntityPassesFilter(in entity, filterMask)) continue;

                    var localEmin = new Vector2(entity.MinX, entity.MinY);
                    var localEmax = new Vector2(entity.MaxX, entity.MaxY);
                    Vector2 emin, emax;
                    uint effZ = entity.ZOrder;
                    if (hasGroup)
                    {
                        TransformBounds(toWorld, localEmin, localEmax, out emin, out emax);
                        effZ = Math.Max(entity.ZOrder, groupZ);
                    }
                    else
                    {
                        emin = localEmin;
                        emax = localEmax;
                    }
                    if (!RectIntersectsRect(mq.WorldAabbMin, mq.WorldAabbMax, emin, emax)) continue;

                    if (EntityMatchesMarquee(eidx, in entity, localEmin, localEmax, emin, emax, hasGroup, toWorld, in mq))
                    {
                        var center = (emin + emax) * 0.5f;
                        matches.Add(new SpatialHitResult
                        {
                            Hit = 1,
                            EntityId = entity.EntityId,
                            OwnerId = entity.OwnerId,
                            EntityIndex = eidx,
                            ZOrder = effZ,
                            Distance = 0f,
                            HitX = center.X,
                            HitY = center.Y
                        });
                    }
                }
            }
            else
            {
                stack.Push(node.RightOrCount);
                stack.Push(node.LeftOrFirst);
            }
        }
    }

    private void TraverseBvhRadius(
        uint root,
        Vector2 localPt,
        Vector2 worldPt,
        float localRadius,
        uint filterMask,
        bool hasGroup,
        Matrix3x2 toWorld,
        uint groupZ,
        ref SpatialHitResult best)
    {
        if (root == InvalidIndex || root >= (uint)_bvhNodes.Length) return;
        float maxR2Local = localRadius * localRadius;
        var stack = new Stack<uint>(64);
        stack.Push(root);
        while (stack.Count > 0)
        {
            uint nodeIdx = stack.Pop();
            if (nodeIdx >= (uint)_bvhNodes.Length) continue;
            ref readonly var node = ref _bvhNodes[nodeIdx];
            if ((node.Flags & SpatialBvhNode.FlagValid) == 0) continue;
            float pruneD2 = hasGroup ? maxR2Local : MathF.Min(maxR2Local, best.Distance * best.Distance);
            if (PointToAabbDistSq(localPt, new Vector2(node.MinX, node.MinY), new Vector2(node.MaxX, node.MaxY)) > pruneD2)
            {
                continue;
            }
            if ((node.Flags & SpatialBvhNode.FlagLeaf) != 0)
            {
                int first = (int)node.LeftOrFirst;
                int end = Math.Min(first + (int)node.RightOrCount, _sortedEntityIndices.Length);
                for (int slot = first; slot < end; slot++)
                {
                    uint eidx = _sortedEntityIndices[slot];
                    if (eidx >= (uint)_entities.Length) continue;
                    ref readonly var entity = ref _entities[eidx];
                    if (!EntityPassesFilter(in entity, filterMask)) continue;
                    if (PointToAabbDistSq(localPt, new Vector2(entity.MinX, entity.MinY), new Vector2(entity.MaxX, entity.MaxY)) > maxR2Local)
                    {
                        continue;
                    }
                    var info = EvalEntityClosest(localPt, eidx, in entity, 0f, preferInside: false, worldPt, 0f, hasGroup, toWorld);
                    Vector2 wh = info.Point;
                    float dist = MathF.Sqrt(info.DistSq);
                    uint effZ = entity.ZOrder;
                    if (hasGroup)
                    {
                        wh = Vector2.Transform(info.Point, toWorld);
                        dist = Vector2.Distance(worldPt, wh);
                        effZ = Math.Max(entity.ZOrder, groupZ);
                    }
                    if (dist <= best.Distance)
                    {
                        if (IsBetterRadiusHit(dist, effZ, entity.EntityId, eidx, in best))
                        {
                            best = new SpatialHitResult
                            {
                                Hit = 1,
                                EntityId = entity.EntityId,
                                OwnerId = entity.OwnerId,
                                EntityIndex = eidx,
                                ZOrder = effZ,
                                Distance = dist,
                                HitX = wh.X,
                                HitY = wh.Y
                            };
                        }
                    }
                }
            }
            else
            {
                uint left = node.LeftOrFirst;
                uint right = node.RightOrCount;
                float ld2 = left < (uint)_bvhNodes.Length
                    ? PointToAabbDistSq(localPt, new Vector2(_bvhNodes[left].MinX, _bvhNodes[left].MinY), new Vector2(_bvhNodes[left].MaxX, _bvhNodes[left].MaxY))
                    : float.MaxValue;
                float rd2 = right < (uint)_bvhNodes.Length
                    ? PointToAabbDistSq(localPt, new Vector2(_bvhNodes[right].MinX, _bvhNodes[right].MinY), new Vector2(_bvhNodes[right].MaxX, _bvhNodes[right].MaxY))
                    : float.MaxValue;
                if (ld2 <= rd2)
                {
                    if (rd2 <= pruneD2) stack.Push(right);
                    if (ld2 <= pruneD2) stack.Push(left);
                }
                else
                {
                    if (ld2 <= pruneD2) stack.Push(left);
                    if (rd2 <= pruneD2) stack.Push(right);
                }
            }
        }
    }

    private readonly record struct ClosestPointInfo(Vector2 Point, float DistSq, bool Inside, bool InsideStrict, float StrokeHalfWidth);

    private ClosestPointInfo EvalEntityClosest(
        Vector2 pt,
        uint entityIdx,
        in SpatialEntity entity,
        float pickTolerance,
        bool preferInside,
        Vector2 worldPt,
        float worldTol,
        bool hasGroup,
        Matrix3x2 toWorld)
    {
        var bmin = new Vector2(entity.MinX, entity.MinY);
        var bmax = new Vector2(entity.MaxX, entity.MaxY);

        if ((entity.KindFlags & (uint)SpatialEntityFlags.HasSegments) != 0 && entityIdx < (uint)_spans.Length)
        {
            ref readonly var span = ref _spans[entityIdx];
            int first = (int)span.FirstSegment;
            int end = Math.Min(first + (int)span.SegmentCount, _segments.Length);
            if (first < end)
            {
                var best = new ClosestPointInfo(pt, float.MaxValue, false, false, 0f);
                float bestMetricD2 = float.MaxValue;
                for (int s = first; s < end; s++)
                {
                    ref readonly var seg = ref _segments[s];
                    var raw = ClosestPointOnSegment(pt, in seg);
                    float strokeHw = MathF.Max(span.StrokeHalfWidth, seg.HalfWidth);
                    float totalHw = strokeHw + pickTolerance;
                    bool strict = raw.DistSq <= strokeHw * strokeHw;
                    bool localIn = strict || (raw.DistSq <= totalHw * totalHw);
                    var info = new ClosestPointInfo(raw.Point, raw.DistSq, localIn, strict, strokeHw);
                    bool acceptedIn = (preferInside && hasGroup)
                        ? WorldToleranceAccepts(worldPt, worldTol, true, toWorld, in info)
                        : localIn;
                    info = new ClosestPointInfo(raw.Point, raw.DistSq, acceptedIn, strict, strokeHw);
                    float metricD2 = hasGroup
                        ? Vector2.DistanceSquared(worldPt, Vector2.Transform(raw.Point, toWorld))
                        : raw.DistSq;

                    bool isBetter;
                    if (preferInside)
                    {
                        if (strict != best.InsideStrict)
                        {
                            isBetter = strict;
                        }
                        else if (acceptedIn != best.Inside)
                        {
                            isBetter = acceptedIn;
                        }
                        else
                        {
                            isBetter = metricD2 < bestMetricD2;
                        }
                    }
                    else
                    {
                        isBetter = metricD2 < bestMetricD2;
                    }

                    if (isBetter)
                    {
                        best = info;
                        bestMetricD2 = metricD2;
                    }
                }
                return best;
            }
        }

        var kind = entity.Kind;
        if (kind == SpatialEntityKind.Ellipse)
        {
            var info = ClosestPointOnEllipse(pt, bmin, bmax);
            bool inside = info.InsideStrict || (info.DistSq <= pickTolerance * pickTolerance);
            return new ClosestPointInfo(info.Point, info.DistSq, inside, info.InsideStrict, 0f);
        }

        if (kind == SpatialEntityKind.Point)
        {
            var center = (bmin + bmax) * 0.5f;
            float d2 = Vector2.DistanceSquared(pt, center);
            float baseR = 0.5f * MathF.Max(bmax.X - bmin.X, bmax.Y - bmin.Y);
            bool strict = d2 <= baseR * baseR;
            float r = baseR + pickTolerance;
            return new ClosestPointInfo(center, d2, strict || (d2 <= r * r), strict, baseR);
        }

        var clamped = Vector2.Clamp(pt, bmin, bmax);
        float distSq = Vector2.DistanceSquared(pt, clamped);
        bool rectStrict = distSq == 0f;
        return new ClosestPointInfo(clamped, distSq, rectStrict || (distSq <= pickTolerance * pickTolerance), rectStrict, 0f);
    }

    private bool EntityMatchesMarquee(
        uint entityIdx,
        in SpatialEntity entity,
        Vector2 localEmin,
        Vector2 localEmax,
        Vector2 emin,
        Vector2 emax,
        bool hasToWorld,
        Matrix3x2 toWorld,
        in MarqueeQueryContext mq)
    {
        if ((entity.KindFlags & (uint)SpatialEntityFlags.HasSegments) != 0 && entityIdx < (uint)_spans.Length)
        {
            ref readonly var span = ref _spans[entityIdx];
            int first = (int)span.FirstSegment;
            int end = Math.Min(first + (int)span.SegmentCount, _segments.Length);
            if (first < end)
            {
                float worldScale = hasToWorld ? AffineMaxScale(toWorld) : 1f;
                if (mq.Mode == SpatialMarqueeMode.Window)
                {
                    for (int s = first; s < end; s++)
                    {
                        ref readonly var seg = ref _segments[s];
                        float hw = MathF.Max(span.StrokeHalfWidth, seg.HalfWidth) * worldScale;
                        if (!SegmentMatchesMarquee(in seg, hw, hasToWorld, toWorld, in mq))
                        {
                            return false;
                        }
                    }
                    return true;
                }
                for (int s = first; s < end; s++)
                {
                    ref readonly var seg = ref _segments[s];
                    float hw = MathF.Max(span.StrokeHalfWidth, seg.HalfWidth) * worldScale;
                    if (SegmentMatchesMarquee(in seg, hw, hasToWorld, toWorld, in mq))
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        Vector2 c0, c1, c2, c3;
        if (hasToWorld)
        {
            c0 = Vector2.Transform(localEmin, toWorld);
            c1 = Vector2.Transform(new Vector2(localEmax.X, localEmin.Y), toWorld);
            c2 = Vector2.Transform(localEmax, toWorld);
            c3 = Vector2.Transform(new Vector2(localEmin.X, localEmax.Y), toWorld);
        }
        else
        {
            c0 = emin;
            c1 = new Vector2(emax.X, emin.Y);
            c2 = emax;
            c3 = new Vector2(emin.X, emax.Y);
        }

        if (mq.Mode == SpatialMarqueeMode.Window)
        {
            if (mq.RotatedCam || mq.Shape == SpatialMarqueeShape.Ellipse || hasToWorld)
            {
                return mq.PointInsideRegion(c0) &&
                       mq.PointInsideRegion(c1) &&
                       mq.PointInsideRegion(c2) &&
                       mq.PointInsideRegion(c3);
            }
            return RectContainsRect(mq.WorldAabbMin, mq.WorldAabbMax, emin, emax);
        }

        if (mq.RotatedCam)
        {
            var cc0 = Vector2.Transform(c0, mq.FwdCam);
            var cc1 = Vector2.Transform(c1, mq.FwdCam);
            var cc2 = Vector2.Transform(c2, mq.FwdCam);
            var cc3 = Vector2.Transform(c3, mq.FwdCam);
            if (mq.Shape == SpatialMarqueeShape.Ellipse)
            {
                return QuadIntersectsEllipse(cc0, cc1, cc2, cc3, mq.QueryMin, mq.QueryMax);
            }
            return QuadIntersectsRect(cc0, cc1, cc2, cc3, mq.QueryMin, mq.QueryMax);
        }

        if (mq.Shape == SpatialMarqueeShape.Ellipse)
        {
            return hasToWorld
                ? QuadIntersectsEllipse(c0, c1, c2, c3, mq.WorldAabbMin, mq.WorldAabbMax)
                : RectIntersectsEllipse(emin, emax, mq.WorldAabbMin, mq.WorldAabbMax);
        }
        if (hasToWorld)
        {
            return QuadIntersectsRect(c0, c1, c2, c3, mq.WorldAabbMin, mq.WorldAabbMax);
        }
        if (entity.Kind == SpatialEntityKind.Ellipse)
        {
            return RectIntersectsEllipse(mq.WorldAabbMin, mq.WorldAabbMax, emin, emax);
        }
        return true;
    }

    private static bool SegmentMatchesMarquee(
        in SpatialSegment seg,
        float worldHw,
        bool hasToWorld,
        Matrix3x2 toWorld,
        in MarqueeQueryContext mq)
    {
        Vector2 Xform(Vector2 p) => hasToWorld ? Vector2.Transform(p, toWorld) : p;
        var p0L = new Vector2(seg.P0X, seg.P0Y);
        var p1L = new Vector2(seg.P1X, seg.P1Y);

        if (seg.SegmentKind == (uint)SpatialSegmentKind.Line)
        {
            var p0 = Xform(p0L);
            var p1 = Xform(p1L);
            if (mq.Mode == SpatialMarqueeMode.Window)
            {
                return mq.PointInsideRegion(p0) && mq.PointInsideRegion(p1);
            }
            return mq.SegmentCrossesRegion(p0, p1, worldHw);
        }

        if (seg.SegmentKind == (uint)SpatialSegmentKind.QuadraticBezier &&
            mq.Mode == SpatialMarqueeMode.Window &&
            mq.Shape == SpatialMarqueeShape.Rect)
        {
            var p0 = Xform(p0L);
            var p1 = Xform(p1L);
            var p2 = Xform(new Vector2(seg.P2X, seg.P2Y));
            if (mq.RotatedCam)
            {
                QuadraticExactBounds(
                    Vector2.Transform(p0, mq.FwdCam),
                    Vector2.Transform(p1, mq.FwdCam),
                    Vector2.Transform(p2, mq.FwdCam),
                    out var cmin, out var cmax);
                return RectContainsRect(mq.QueryMin, mq.QueryMax, cmin, cmax);
            }
            QuadraticExactBounds(p0, p1, p2, out var qmin, out var qmax);
            return RectContainsRect(mq.WorldAabbMin, mq.WorldAabbMax, qmin, qmax);
        }

        if (seg.SegmentKind == (uint)SpatialSegmentKind.CubicBezier &&
            mq.Mode == SpatialMarqueeMode.Window &&
            mq.Shape == SpatialMarqueeShape.Rect)
        {
            var p0 = Xform(p0L);
            var p1 = Xform(p1L);
            var p2 = Xform(new Vector2(seg.P2X, seg.P2Y));
            var p3 = Xform(new Vector2(seg.P3X, seg.P3Y));
            if (mq.RotatedCam)
            {
                CubicExactBounds(
                    Vector2.Transform(p0, mq.FwdCam),
                    Vector2.Transform(p1, mq.FwdCam),
                    Vector2.Transform(p2, mq.FwdCam),
                    Vector2.Transform(p3, mq.FwdCam),
                    out var cmin, out var cmax);
                return RectContainsRect(mq.QueryMin, mq.QueryMax, cmin, cmax);
            }
            CubicExactBounds(p0, p1, p2, p3, out var bmin, out var bmax);
            return RectContainsRect(mq.WorldAabbMin, mq.WorldAabbMax, bmin, bmax);
        }

        var p2L = new Vector2(seg.P2X, seg.P2Y);
        var p3L = new Vector2(seg.P3X, seg.P3Y);
        static Vector2 EvalSegmentLocal(in SpatialSegment s, Vector2 a, Vector2 b, Vector2 c, Vector2 d, float t)
        {
            if (s.SegmentKind == (uint)SpatialSegmentKind.QuadraticBezier)
                return EvalQuadratic(a, b, c, t);
            if (s.SegmentKind == (uint)SpatialSegmentKind.CubicBezier)
                return EvalCubic(a, b, c, d, t);
            return EvalArc(in s, t);
        }

        var prev = Xform(EvalSegmentLocal(in seg, p0L, p1L, p2L, p3L, 0f));
        if (mq.Mode == SpatialMarqueeMode.Window)
        {
            if (!mq.PointInsideRegion(prev)) return false;
            for (int i = 1; i <= BezierSubdivisions; i++)
            {
                var curr = Xform(EvalSegmentLocal(in seg, p0L, p1L, p2L, p3L, i / (float)BezierSubdivisions));
                if (!mq.PointInsideRegion(curr)) return false;
            }
            return true;
        }

        for (int i = 1; i <= BezierSubdivisions; i++)
        {
            var curr = Xform(EvalSegmentLocal(in seg, p0L, p1L, p2L, p3L, i / (float)BezierSubdivisions));
            if (mq.SegmentCrossesRegion(prev, curr, worldHw)) return true;
            prev = curr;
        }
        return false;
    }

    private static ClosestPointInfo ClosestPointOnSegment(Vector2 pt, in SpatialSegment seg)
    {
        var p0 = new Vector2(seg.P0X, seg.P0Y);
        var p1 = new Vector2(seg.P1X, seg.P1Y);
        if (seg.SegmentKind == (uint)SpatialSegmentKind.Line)
        {
            return ClosestPointOnLine(pt, p0, p1);
        }
        if (seg.SegmentKind == (uint)SpatialSegmentKind.QuadraticBezier)
        {
            var p2 = new Vector2(seg.P2X, seg.P2Y);
            var prev = p0;
            var best = new ClosestPointInfo(p0, Vector2.DistanceSquared(pt, p0), false, false, 0f);
            for (int i = 1; i <= QuadraticSubdivisions; i++)
            {
                var curr = EvalQuadratic(p0, p1, p2, i / (float)QuadraticSubdivisions);
                var info = ClosestPointOnLine(pt, prev, curr);
                if (info.DistSq < best.DistSq) best = info;
                prev = curr;
            }
            return best;
        }
        if (seg.SegmentKind == (uint)SpatialSegmentKind.CubicBezier)
        {
            return ClosestPointOnCubic(pt, p0, p1, new Vector2(seg.P2X, seg.P2Y), new Vector2(seg.P3X, seg.P3Y));
        }

        var arcPrev = EvalArc(in seg, 0f);
        var arcBest = new ClosestPointInfo(arcPrev, Vector2.DistanceSquared(pt, arcPrev), false, false, 0f);
        for (int i = 1; i <= ArcSubdivisions; i++)
        {
            var curr = EvalArc(in seg, i / (float)ArcSubdivisions);
            var info = ClosestPointOnLine(pt, arcPrev, curr);
            if (info.DistSq < arcBest.DistSq) arcBest = info;
            arcPrev = curr;
        }
        return arcBest;
    }

    private static ClosestPointInfo ClosestPointOnLine(Vector2 pt, Vector2 p0, Vector2 p1)
    {
        var ab = p1 - p0;
        float lenSq = ab.LengthSquared();
        float t = lenSq > 1e-12f ? Math.Clamp(Vector2.Dot(pt - p0, ab) / lenSq, 0f, 1f) : 0f;
        var proj = p0 + ab * t;
        return new ClosestPointInfo(proj, Vector2.DistanceSquared(pt, proj), false, false, 0f);
    }

    // Iterative safeguarded Newton-bisection (Eberly) closest point on an axis-aligned ellipse.
    private static ClosestPointInfo ClosestPointOnEllipse(Vector2 pt, Vector2 bmin, Vector2 bmax)
    {
        var center = (bmin + bmax) * 0.5f;
        var radii = Vector2.Max((bmax - bmin) * 0.5f, Vector2.Zero);
        if (radii.X <= 1e-6f || radii.Y <= 1e-6f)
        {
            var clamped = Vector2.Clamp(pt, bmin, bmax);
            float d2 = Vector2.DistanceSquared(pt, clamped);
            return new ClosestPointInfo(clamped, d2, d2 == 0f, d2 == 0f, 0f);
        }
        var delta = pt - center;
        var norm = delta / radii;
        if (norm.LengthSquared() <= 1f)
        {
            return new ClosestPointInfo(pt, 0f, true, true, 0f);
        }

        float sx = delta.X >= 0f ? 1f : -1f;
        float sy = delta.Y >= 0f ? 1f : -1f;
        bool swapped = radii.Y > radii.X;
        float e0 = swapped ? radii.Y : radii.X;
        float e1 = swapped ? radii.X : radii.Y;
        float y0 = swapped ? MathF.Abs(delta.Y) : MathF.Abs(delta.X);
        float y1 = swapped ? MathF.Abs(delta.X) : MathF.Abs(delta.Y);

        float x0 = e0;
        float x1 = 0f;
        float ratio = e1 / e0;
        if (ratio < 1e-5f)
        {
            x0 = MathF.Min(y0, e0);
            x1 = 0f;
        }
        else if (y1 > 0f)
        {
            if (y0 > 0f)
            {
                float z0 = y0 / e0;
                float z1 = y1 / e1;
                float r = ratio * ratio;
                float lo = MathF.Max(0f, MathF.Max(z0 - 1f, r * (z1 - 1f)));
                float hi = MathF.Max(lo, MathF.Sqrt(z0 * z0 + z1 * z1) - 1f);
                float s = 0.5f * (lo + hi);
                for (int iter = 0; iter < 12; iter++)
                {
                    float a = z0 / (s + 1f);
                    float b = (r * z1) / (s + r);
                    float g = a * a + b * b - 1f;
                    if (MathF.Abs(g) <= 1e-6f) break;
                    if (g > 0f) lo = s;
                    else hi = s;
                    float dg = -2f * ((a * a) / (s + 1f) + (b * b) / (s + r));
                    float sNewton = s - g / MathF.Min(dg, -1e-12f);
                    s = (sNewton > lo && sNewton < hi) ? sNewton : 0.5f * (lo + hi);
                }
                x0 = (e0 * z0) / (s + 1f);
                x1 = (e1 * r * z1) / (s + r);
            }
            else
            {
                x0 = 0f;
                x1 = e1;
            }
        }

        var localClosest = new Vector2((swapped ? x1 : x0) * sx, (swapped ? x0 : x1) * sy);
        var boundary = center + localClosest;
        return new ClosestPointInfo(boundary, Vector2.DistanceSquared(pt, boundary), false, false, 0f);
    }

    private static ClosestPointInfo ClosestPointOnCubic(Vector2 pt, Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3)
    {
        const float invSteps = 1f / BezierSubdivisions;
        var bestPt = p0;
        float bestD2 = Vector2.DistanceSquared(pt, p0);
        float bestT = 0f;
        var prev = p0;

        for (int i = 1; i <= BezierSubdivisions; i++)
        {
            float t1 = i * invSteps;
            var curr = EvalCubic(p0, p1, p2, p3, t1);
            var info = ClosestPointOnLine(pt, prev, curr);
            if (info.DistSq < bestD2)
            {
                bestD2 = info.DistSq;
                bestPt = info.Point;
                var chord = curr - prev;
                float cl2 = chord.LengthSquared();
                float frac = cl2 > 1e-12f ? Math.Clamp(Vector2.Dot(info.Point - prev, chord) / cl2, 0f, 1f) : 0f;
                bestT = (i - 1) * invSteps + frac * invSteps;
            }
            prev = curr;
        }

        float t = bestT;
        for (int iter = 0; iter < 4; iter++)
        {
            var c = EvalCubic(p0, p1, p2, p3, t);
            var dc = EvalCubicDeriv(p0, p1, p2, p3, t);
            float denom = dc.LengthSquared();
            if (denom <= 1e-12f) break;
            float nextT = Math.Clamp(t - Vector2.Dot(c - pt, dc) / denom, 0f, 1f);
            var nextC = EvalCubic(p0, p1, p2, p3, nextT);
            float nextD2 = Vector2.DistanceSquared(nextC, pt);
            if (nextD2 < bestD2)
            {
                bestD2 = nextD2;
                bestPt = nextC;
                t = nextT;
            }
            else
            {
                break;
            }
        }
        return new ClosestPointInfo(bestPt, bestD2, false, false, 0f);
    }

    private static Vector2 EvalQuadratic(Vector2 p0, Vector2 p1, Vector2 p2, float t)
    {
        float u = 1f - t;
        return (u * u) * p0 + (2f * u * t) * p1 + (t * t) * p2;
    }

    private static Vector2 EvalCubic(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float u = 1f - t;
        float uu = u * u;
        float tt = t * t;
        return (uu * u) * p0 + (3f * uu * t) * p1 + (3f * u * tt) * p2 + (tt * t) * p3;
    }

    private static Vector2 EvalCubicDeriv(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, float t)
    {
        float u = 1f - t;
        return 3f * (u * u) * (p1 - p0) + 6f * u * t * (p2 - p1) + 3f * (t * t) * (p3 - p2);
    }

    private static Vector2 EvalArc(in SpatialSegment seg, float t)
    {
        float angle = seg.P2X + seg.P2Y * t;
        float lx = MathF.Cos(angle) * seg.P1X;
        float ly = MathF.Sin(angle) * seg.P1Y;
        float cr = MathF.Cos(seg.P3X);
        float sr = MathF.Sin(seg.P3X);
        return new Vector2(seg.P0X + lx * cr - ly * sr, seg.P0Y + lx * sr + ly * cr);
    }

    private static void QuadraticExactBounds(Vector2 p0, Vector2 p1, Vector2 p2, out Vector2 bmin, out Vector2 bmax)
    {
        bmin = Vector2.Min(p0, p2);
        bmax = Vector2.Max(p0, p2);
        float dx = p0.X - 2f * p1.X + p2.X;
        if (MathF.Abs(dx) > 1e-9f)
        {
            float tx = (p0.X - p1.X) / dx;
            if (tx > 0f && tx < 1f)
            {
                var pt = EvalQuadratic(p0, p1, p2, tx);
                bmin = Vector2.Min(bmin, pt);
                bmax = Vector2.Max(bmax, pt);
            }
        }
        float dy = p0.Y - 2f * p1.Y + p2.Y;
        if (MathF.Abs(dy) > 1e-9f)
        {
            float ty = (p0.Y - p1.Y) / dy;
            if (ty > 0f && ty < 1f)
            {
                var pt = EvalQuadratic(p0, p1, p2, ty);
                bmin = Vector2.Min(bmin, pt);
                bmax = Vector2.Max(bmax, pt);
            }
        }
    }

    private static void CubicExactBounds(Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3, out Vector2 bmin, out Vector2 bmax)
    {
        bmin = Vector2.Min(p0, p3);
        bmax = Vector2.Max(p0, p3);
        CheckCubicAxis(p0.X, p1.X, p2.X, p3.X, p0, p1, p2, p3, ref bmin, ref bmax);
        CheckCubicAxis(p0.Y, p1.Y, p2.Y, p3.Y, p0, p1, p2, p3, ref bmin, ref bmax);
    }

    private static void CheckCubicAxis(
        float c0, float c1, float c2, float c3,
        Vector2 p0, Vector2 p1, Vector2 p2, Vector2 p3,
        ref Vector2 bmin, ref Vector2 bmax)
    {
        float a = -c0 + 3f * c1 - 3f * c2 + c3;
        float b = 2f * (c0 - 2f * c1 + c2);
        float c = c1 - c0;

        if (MathF.Abs(a) < 1e-9f)
        {
            if (MathF.Abs(b) > 1e-9f)
            {
                float t = -c / b;
                if (t > 0f && t < 1f)
                {
                    var pt = EvalCubic(p0, p1, p2, p3, t);
                    bmin = Vector2.Min(bmin, pt);
                    bmax = Vector2.Max(bmax, pt);
                }
            }
            return;
        }

        float disc = b * b - 4f * a * c;
        if (disc < 0f) return;
        float s = MathF.Sqrt(disc);
        float inv = 0.5f / a;
        float t0 = (-b - s) * inv;
        float t1 = (-b + s) * inv;
        if (t0 > 0f && t0 < 1f)
        {
            var pt = EvalCubic(p0, p1, p2, p3, t0);
            bmin = Vector2.Min(bmin, pt);
            bmax = Vector2.Max(bmax, pt);
        }
        if (t1 > 0f && t1 < 1f)
        {
            var pt = EvalCubic(p0, p1, p2, p3, t1);
            bmin = Vector2.Min(bmin, pt);
            bmax = Vector2.Max(bmax, pt);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Cross2(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;

    private static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d0 = Cross2(b - a, p - a);
        float d1 = Cross2(c - b, p - b);
        float d2 = Cross2(a - c, p - c);
        bool hasNeg = d0 < 0f || d1 < 0f || d2 < 0f;
        bool hasPos = d0 > 0f || d1 > 0f || d2 > 0f;
        return !(hasNeg && hasPos);
    }

    private static bool PointInQuad(Vector2 p, Vector2 q0, Vector2 q1, Vector2 q2, Vector2 q3) =>
        PointInTriangle(p, q0, q1, q2) || PointInTriangle(p, q0, q2, q3);

    private static bool QuadIntersectsRect(Vector2 q0, Vector2 q1, Vector2 q2, Vector2 q3, Vector2 rmin, Vector2 rmax)
    {
        if (PointInRect(q0, rmin, rmax) || PointInRect(q1, rmin, rmax) ||
            PointInRect(q2, rmin, rmax) || PointInRect(q3, rmin, rmax))
        {
            return true;
        }
        if (PointInQuad(rmin, q0, q1, q2, q3) ||
            PointInQuad(new Vector2(rmax.X, rmin.Y), q0, q1, q2, q3) ||
            PointInQuad(rmax, q0, q1, q2, q3) ||
            PointInQuad(new Vector2(rmin.X, rmax.Y), q0, q1, q2, q3))
        {
            return true;
        }
        return SegmentIntersectsRect(q0, q1, rmin, rmax) ||
               SegmentIntersectsRect(q1, q2, rmin, rmax) ||
               SegmentIntersectsRect(q2, q3, rmin, rmax) ||
               SegmentIntersectsRect(q3, q0, rmin, rmax);
    }

    private static bool QuadIntersectsEllipse(Vector2 q0, Vector2 q1, Vector2 q2, Vector2 q3, Vector2 emin, Vector2 emax)
    {
        var radii = (emax - emin) * 0.5f;
        if (radii.X <= 1e-8f || radii.Y <= 1e-8f)
        {
            return QuadIntersectsRect(q0, q1, q2, q3, emin, emax);
        }
        var center = (emin + emax) * 0.5f;
        var u0 = (q0 - center) / radii;
        var u1 = (q1 - center) / radii;
        var u2 = (q2 - center) / radii;
        var u3 = (q3 - center) / radii;
        if (PointInQuad(Vector2.Zero, u0, u1, u2, u3))
        {
            return true;
        }
        return ClosestPointOnLine(Vector2.Zero, u0, u1).DistSq <= 1f ||
               ClosestPointOnLine(Vector2.Zero, u1, u2).DistSq <= 1f ||
               ClosestPointOnLine(Vector2.Zero, u2, u3).DistSq <= 1f ||
               ClosestPointOnLine(Vector2.Zero, u3, u0).DistSq <= 1f;
    }

    private static float SegmentDistSqToQuad(
        Vector2 p0, Vector2 p1,
        Vector2 q0, Vector2 q1, Vector2 q2, Vector2 q3,
        Matrix3x2 fwdCam, Vector2 qmin, Vector2 qmax)
    {
        if (SegmentIntersectsRect(Vector2.Transform(p0, fwdCam), Vector2.Transform(p1, fwdCam), qmin, qmax))
        {
            return 0f;
        }
        float best = ClosestPointOnLine(p0, q0, q1).DistSq;
        best = MathF.Min(best, ClosestPointOnLine(p0, q1, q2).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(p0, q2, q3).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(p0, q3, q0).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(p1, q0, q1).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(p1, q1, q2).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(p1, q2, q3).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(p1, q3, q0).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(q0, p0, p1).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(q1, p0, p1).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(q2, p0, p1).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(q3, p0, p1).DistSq);
        return best;
    }

    private static bool SegmentIntersectsRect(Vector2 p0, Vector2 p1, Vector2 rmin, Vector2 rmax)
    {
        float t0 = 0f, t1 = 1f;
        var d = p1 - p0;
        if (MathF.Abs(d.X) < 1e-12f)
        {
            if (p0.X < rmin.X || p0.X > rmax.X) return false;
        }
        else
        {
            float inv = 1f / d.X;
            float a = (rmin.X - p0.X) * inv;
            float b = (rmax.X - p0.X) * inv;
            t0 = MathF.Max(t0, MathF.Min(a, b));
            t1 = MathF.Min(t1, MathF.Max(a, b));
        }
        if (MathF.Abs(d.Y) < 1e-12f)
        {
            if (p0.Y < rmin.Y || p0.Y > rmax.Y) return false;
        }
        else
        {
            float inv = 1f / d.Y;
            float a = (rmin.Y - p0.Y) * inv;
            float b = (rmax.Y - p0.Y) * inv;
            t0 = MathF.Max(t0, MathF.Min(a, b));
            t1 = MathF.Min(t1, MathF.Max(a, b));
        }
        return t0 <= t1;
    }

    private static float SegmentDistSqToRect(Vector2 p0, Vector2 p1, Vector2 rmin, Vector2 rmax)
    {
        if (SegmentIntersectsRect(p0, p1, rmin, rmax)) return 0f;
        float best = PointToAabbDistSq(p0, rmin, rmax);
        best = MathF.Min(best, PointToAabbDistSq(p1, rmin, rmax));
        best = MathF.Min(best, ClosestPointOnLine(rmin, p0, p1).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(new Vector2(rmax.X, rmin.Y), p0, p1).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(rmax, p0, p1).DistSq);
        best = MathF.Min(best, ClosestPointOnLine(new Vector2(rmin.X, rmax.Y), p0, p1).DistSq);
        return best;
    }

    private static bool SegmentIntersectsEllipse(Vector2 p0, Vector2 p1, Vector2 emin, Vector2 emax, float pad)
    {
        var radii = (emax - emin) * 0.5f + new Vector2(pad);
        if (radii.X <= 1e-8f || radii.Y <= 1e-8f) return false;
        var center = (emin + emax) * 0.5f;
        return ClosestPointOnLine(Vector2.Zero, (p0 - center) / radii, (p1 - center) / radii).DistSq <= 1f;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool EntityPassesFilter(in SpatialEntity entity, uint filterMask)
    {
        const uint excluded = (uint)(SpatialEntityFlags.Hidden | SpatialEntityFlags.NonPickable);
        if ((entity.KindFlags & excluded) != 0) return false;
        if (filterMask != 0 && (entity.KindFlags & filterMask) == 0) return false;
        return true;
    }

    // Strict total-order comparator matching CompareHitsDescending and WGSL/C++/Rust (no non-transitive epsilon).
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsBetterPointHit(in SpatialHitResult cand, in SpatialHitResult best)
    {
        if (!best.IsHit) return true;
        if (cand.ZOrder != best.ZOrder) return cand.ZOrder > best.ZOrder;
        if (cand.Distance != best.Distance) return cand.Distance < best.Distance;
        if (cand.EntityId != best.EntityId) return cand.EntityId > best.EntityId;
        return cand.EntityIndex > best.EntityIndex;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsBetterRadiusHit(float dist, uint zOrder, uint entityId, uint entityIdx, in SpatialHitResult best)
    {
        if (!best.IsHit) return true;
        if (dist != best.Distance) return dist < best.Distance;
        if (zOrder != best.ZOrder) return zOrder > best.ZOrder;
        if (entityId != best.EntityId) return entityId > best.EntityId;
        return entityIdx > best.EntityIndex;
    }

    private static int CompareHitsDescending(SpatialHitResult a, SpatialHitResult b)
    {
        int z = b.ZOrder.CompareTo(a.ZOrder);
        if (z != 0) return z;
        int d = a.Distance.CompareTo(b.Distance);
        if (d != 0) return d;
        int id = b.EntityId.CompareTo(a.EntityId);
        if (id != 0) return id;
        return b.EntityIndex.CompareTo(a.EntityIndex);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint ExpandBits15(uint v)
    {
        v &= 0x00007FFFu;
        v = (v | (v << 8)) & 0x00FF00FFu;
        v = (v | (v << 4)) & 0x0F0F0F0Fu;
        v = (v | (v << 2)) & 0x33333333u;
        v = (v | (v << 1)) & 0x55555555u;
        return v;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint MortonEncode2D(float nx, float ny)
    {
        uint ix = (uint)MathF.Min(Math.Clamp(nx, 0f, 1f) * 32767f, 32767f);
        uint iy = (uint)MathF.Min(Math.Clamp(ny, 0f, 1f) * 32767f, 32767f);
        return ExpandBits15(ix) | (ExpandBits15(iy) << 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int ClampCell(float coord, int dim)
    {
        float f = MathF.Floor(coord);
        if (f <= 0f) return 0;
        return (int)MathF.Min(f, dim - 1);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsValidOptionalInverseCamera(Matrix3x2? inverseCamera) =>
        inverseCamera is not { } inv || IsFiniteAffine(inv);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ResolveQueryPoint(
        Vector2 queryPoint,
        float radiusOrTol,
        Matrix3x2? inverseCamera,
        out Vector2 worldPt,
        out float worldRadius)
    {
        float r = MathF.Max(0f, radiusOrTol);
        if (inverseCamera is { } inv && IsFiniteAffine(inv))
        {
            worldPt = Vector2.Transform(queryPoint, inv);
            worldRadius = r * AffineMaxScale(inv);
        }
        else
        {
            worldPt = queryPoint;
            worldRadius = r;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsFiniteAffine(Matrix3x2 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float AffineDeterminant(Matrix3x2 m) =>
        m.M11 * m.M22 - m.M12 * m.M21;

    // Exact largest singular value (spectral norm) of the 2x2 linear part of `m`.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float AffineMaxScale(Matrix3x2 m)
    {
        float frob2 = m.M11 * m.M11 + m.M12 * m.M12 + m.M21 * m.M21 + m.M22 * m.M22;
        float det = AffineDeterminant(m);
        float disc = MathF.Max(0f, frob2 * frob2 - 4f * det * det);
        return MathF.Max(MathF.Sqrt(MathF.Max(0f, 0.5f * (frob2 + MathF.Sqrt(disc)))), 1e-6f);
    }

    private static void TransformBounds(Matrix3x2 m, Vector2 min, Vector2 max, out Vector2 outMin, out Vector2 outMax)
    {
        var c0 = Vector2.Transform(min, m);
        var c1 = Vector2.Transform(new Vector2(max.X, min.Y), m);
        var c2 = Vector2.Transform(max, m);
        var c3 = Vector2.Transform(new Vector2(min.X, max.Y), m);
        outMin = Vector2.Min(Vector2.Min(c0, c1), Vector2.Min(c2, c3));
        outMax = Vector2.Max(Vector2.Max(c0, c1), Vector2.Max(c2, c3));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float PointToAabbDistSq(Vector2 pt, Vector2 bmin, Vector2 bmax)
    {
        var clamped = Vector2.Clamp(pt, bmin, bmax);
        return Vector2.DistanceSquared(pt, clamped);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool PointInRect(Vector2 pt, Vector2 rmin, Vector2 rmax) =>
        pt.X >= rmin.X && pt.X <= rmax.X && pt.Y >= rmin.Y && pt.Y <= rmax.Y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool RectIntersectsRect(Vector2 aMin, Vector2 aMax, Vector2 bMin, Vector2 bMax) =>
        aMax.X >= bMin.X && aMin.X <= bMax.X && aMax.Y >= bMin.Y && aMin.Y <= bMax.Y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool RectContainsRect(Vector2 outerMin, Vector2 outerMax, Vector2 innerMin, Vector2 innerMax) =>
        innerMin.X >= outerMin.X && innerMax.X <= outerMax.X &&
        innerMin.Y >= outerMin.Y && innerMax.Y <= outerMax.Y;

    private static bool PointInEllipse(Vector2 pt, Vector2 emin, Vector2 emax)
    {
        var radii = (emax - emin) * 0.5f;
        if (radii.X <= 1e-8f || radii.Y <= 1e-8f) return PointInRect(pt, emin, emax);
        var center = (emin + emax) * 0.5f;
        var norm = (pt - center) / radii;
        return norm.LengthSquared() <= 1f;
    }

    private static bool RectIntersectsEllipse(Vector2 rmin, Vector2 rmax, Vector2 emin, Vector2 emax)
    {
        var radii = (emax - emin) * 0.5f;
        if (radii.X <= 1e-8f || radii.Y <= 1e-8f) return RectIntersectsRect(rmin, rmax, emin, emax);
        var center = (emin + emax) * 0.5f;
        var closest = Vector2.Clamp(center, rmin, rmax);
        var norm = (closest - center) / radii;
        return norm.LengthSquared() <= 1f;
    }
}
