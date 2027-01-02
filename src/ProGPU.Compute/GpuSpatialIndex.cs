using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using ProGPU.Backend;
using Silk.NET.WebGPU;

namespace ProGPU.Compute;

/// <summary>
/// Embedded WGSL compute shader source and canonical entry point names for <see cref="GpuSpatialIndex"/>.
/// </summary>
public static class GpuSpatialIndexShaderSource
{
    public const string ComputeMortonEntryPoint = "cs_compute_morton";
    public const string RefitBvhLeavesEntryPoint = "cs_refit_bvh_leaves";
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

    private Vector2 _sceneMin;
    private Vector2 _sceneMax;
    private long _blasGeneration;
    private long _tlasGeneration;
    private bool _hasBuiltBlas;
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
        _lock.EnterWriteLock();
        try
        {
            ThrowIfDisposed();
            _entities = entities.Length == 0 ? Array.Empty<SpatialEntity>() : entities.ToArray();
            for (int i = 0; i < _entities.Length; i++)
            {
                ref var e = ref _entities[i];
                if (!float.IsFinite(e.MinX) || !float.IsFinite(e.MinY) ||
                    !float.IsFinite(e.MaxX) || !float.IsFinite(e.MaxY))
                {
                    throw new ArgumentException($"Entity {i} contains non-finite bounds.", nameof(entities));
                }
                if (e.MinX > e.MaxX) (e.MinX, e.MaxX) = (e.MaxX, e.MinX);
                if (e.MinY > e.MaxY) (e.MinY, e.MaxY) = (e.MaxY, e.MinY);
            }

            _spans = spans.Length == 0 ? Array.Empty<SpatialEntitySpan>() : spans.ToArray();
            _segments = segments.Length == 0 ? Array.Empty<SpatialSegment>() : segments.ToArray();
            _hasBuiltBlas = false;
            for (int i = 0; i < _groups.Count; i++)
            {
                _groups[i].BlasBuilt = false;
                _groups[i].Instance.BlasRoot = InvalidIndex;
                _groups[i].Instance.BlasNodeCount = 0;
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
        if (!IsFiniteAffine(worldTransform) || !Matrix3x2.Invert(worldTransform, out var invTransform) || !IsFiniteAffine(invTransform))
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
            }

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

            if (refitOnly && _hasBuiltBlas && _bvhNodes.Length > 0 && allGroupsBuilt)
            {
                RefitExistingBvh();
                RefreshGroupWorldBounds();
                RecomputeSceneBounds();
                if (enableTiledGrid) BuildTiledCsrGrid();
                else ClearTiledGrid();
                _blasGeneration++;
                SyncAllGpuBuffers();
                return;
            }

            var nodesList = new List<SpatialBvhNode>(Math.Max(1, _entities.Length * 2));
            var sortedList = new List<uint>(_entities.Length);

            var inGroup = new bool[_entities.Length];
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
                }
            }

            _bvhNodes = nodesList.ToArray();
            _sortedEntityIndices = sortedList.ToArray();
            RecomputeSceneBounds();
            if (enableTiledGrid) BuildTiledCsrGrid();
            else ClearTiledGrid();
            _hasBuiltBlas = true;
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
        if (!float.IsFinite(queryPoint.X) || !float.IsFinite(queryPoint.Y) || !float.IsFinite(pickTolerance))
        {
            return false;
        }

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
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
        if (!float.IsFinite(queryPoint.X) || !float.IsFinite(queryPoint.Y) || !float.IsFinite(pickTolerance))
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
                TraverseBvhPoint(_worldBlasRoot, worldPt, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref dummy, results);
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

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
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
        if (!float.IsFinite(min.X) || !float.IsFinite(min.Y) || !float.IsFinite(max.X) || !float.IsFinite(max.Y))
        {
            return 0;
        }

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            var qmin = Vector2.Min(min, max);
            var qmax = Vector2.Max(min, max);
            Vector2 rmin, rmax;
            if (inverseCamera is { } inv && IsFiniteAffine(inv))
            {
                TransformBounds(inv, qmin, qmax, out rmin, out rmax);
            }
            else
            {
                rmin = qmin;
                rmax = qmax;
            }

            var allMatches = new List<SpatialHitResult>();
            if (_worldBlasRoot != InvalidIndex)
            {
                TraverseBvhMarquee(_worldBlasRoot, rmin, rmax, rmin, rmax, mode, shape, filterMask, false, Matrix3x2.Identity, 0, allMatches);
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
                TraverseBvhMarquee(grp.Instance.BlasRoot, localMin, localMax, rmin, rmax, mode, shape, filterMask, true, grp.WorldTransform, grp.Instance.ZOrder, allMatches);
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
        if (!float.IsFinite(queryPoint.X) || !float.IsFinite(queryPoint.Y) || !float.IsFinite(radius) || radius < 0f)
        {
            return false;
        }

        _lock.EnterReadLock();
        try
        {
            ThrowIfDisposed();
            ResolveQueryPoint(queryPoint, radius, inverseCamera, out var worldPt, out var worldRadius);
            var best = SpatialHitResult.Miss;
            best.Distance = worldRadius;

            if (_worldBlasRoot != InvalidIndex)
            {
                TraverseBvhRadius(_worldBlasRoot, worldPt, worldPt, worldRadius, filterMask, false, Matrix3x2.Identity, ref best);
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
                TraverseBvhRadius(grp.Instance.BlasRoot, localPt, worldPt, localRadius, filterMask, true, grp.WorldTransform, ref best);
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
                _context != null && !_context.IsDisposed,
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
        _lock.EnterWriteLock();
        try
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseGpuBuffers();
        }
        finally
        {
            _lock.ExitWriteLock();
        }
        _lock.Dispose();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(GpuSpatialIndex));
        }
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
    }

    private void SyncAllGpuBuffers()
    {
        if (_context == null || _context.IsDisposed) return;
        UploadOrReplaceBuffer(ref _entitiesBuffer, _entities, "ProGPU SpatialIndex Entities");
        UploadOrReplaceBuffer(ref _spansBuffer, _spans, "ProGPU SpatialIndex Spans");
        UploadOrReplaceBuffer(ref _segmentsBuffer, _segments, "ProGPU SpatialIndex Segments");
        UploadOrReplaceBuffer(ref _bvhNodesBuffer, _bvhNodes, "ProGPU SpatialIndex BVH Nodes");
        UploadOrReplaceBuffer(ref _sortedIndicesBuffer, _sortedEntityIndices, "ProGPU SpatialIndex Sorted Indices");
        UploadOrReplaceBuffer(ref _gridOffsetsBuffer, _gridCellOffsets, "ProGPU SpatialIndex Grid Offsets");
        UploadOrReplaceBuffer(ref _gridEntriesBuffer, _gridCellEntries, "ProGPU SpatialIndex Grid Entries");
        SyncGroupGpuBuffer();
    }

    private void SyncGroupGpuBuffer()
    {
        if (_context == null || _context.IsDisposed) return;
        var instances = new SpatialGroupInstance[_groups.Count];
        for (int i = 0; i < _groups.Count; i++)
        {
            instances[i] = _groups[i].Instance;
        }
        UploadOrReplaceBuffer(ref _groupsBuffer, instances, "ProGPU SpatialIndex Group TLAS");
    }

    private void UploadOrReplaceBuffer<T>(ref GpuBuffer? buffer, T[] data, string label) where T : unmanaged
    {
        if (_context == null || _context.IsDisposed) return;
        uint stride = (uint)Unsafe.SizeOf<T>();
        uint requiredBytes = Math.Max(16u, (uint)Math.Max(1, data.Length) * stride);
        if (buffer == null || buffer.Size < requiredBytes)
        {
            buffer?.Dispose();
            buffer = new GpuBuffer(_context, requiredBytes, BufferUsage.Storage | BufferUsage.CopyDst, label);
        }
        if (data.Length > 0)
        {
            buffer.Write(data.AsSpan());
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
    }

    private void BuildTiledCsrGrid()
    {
        int n = _worldEntityIndices.Length;
        if (n == 0)
        {
            ClearTiledGrid();
            return;
        }

        float maxDim = _maxGridDimension;
        float extX = MathF.Max(_sceneMax.X - _sceneMin.X, 1e-6f);
        float extY = MathF.Max(_sceneMax.Y - _sceneMin.Y, 1e-6f);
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
            int cx0 = ClampCell((e.MinX - _sceneMin.X) * invX, gw);
            int cy0 = ClampCell((e.MinY - _sceneMin.Y) * invY, gh);
            int cx1 = ClampCell((e.MaxX - _sceneMin.X) * invX, gw);
            int cy1 = ClampCell((e.MaxY - _sceneMin.Y) * invY, gh);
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
            int cx0 = ClampCell((e.MinX - _sceneMin.X) * invX, gw);
            int cy0 = ClampCell((e.MinY - _sceneMin.Y) * invY, gh);
            int cx1 = ClampCell((e.MaxX - _sceneMin.X) * invX, gw);
            int cy1 = ClampCell((e.MaxY - _sceneMin.Y) * invY, gh);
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
            TraverseBvhPoint(_worldBlasRoot, worldPt, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref best, null);
        }

        QueryGroupsPoint(worldPt, worldTol, filterMask, ref best, null);
        return best;
    }

    private void QueryPointTiledGrid(Vector2 worldPt, float worldTol, uint filterMask, ref SpatialHitResult best)
    {
        if (worldPt.X + worldTol < _sceneMin.X || worldPt.X - worldTol > _sceneMax.X ||
            worldPt.Y + worldTol < _sceneMin.Y || worldPt.Y - worldTol > _sceneMax.Y)
        {
            return;
        }
        float extX = MathF.Max(_sceneMax.X - _sceneMin.X, 1e-6f);
        float extY = MathF.Max(_sceneMax.Y - _sceneMin.Y, 1e-6f);
        float invX = _gridWidth / extX;
        float invY = _gridHeight / extY;
        int cx0 = ClampCell((worldPt.X - worldTol - _sceneMin.X) * invX, _gridWidth);
        int cy0 = ClampCell((worldPt.Y - worldTol - _sceneMin.Y) * invY, _gridHeight);
        int cx1 = ClampCell((worldPt.X + worldTol - _sceneMin.X) * invX, _gridWidth);
        int cy1 = ClampCell((worldPt.Y + worldTol - _sceneMin.Y) * invY, _gridHeight);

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
                    TestPointEntity(_gridCellEntries[c], worldPt, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref best, null);
                }
            }
        }
        int overflowBucket = _gridWidth * _gridHeight;
        uint ovStart = _gridCellOffsets[overflowBucket];
        uint ovEnd = _gridCellOffsets[overflowBucket + 1];
        for (uint c = ovStart; c < ovEnd; c++)
        {
            TestPointEntity(_gridCellEntries[c], worldPt, worldTol, filterMask, false, Matrix3x2.Identity, 0, ref best, null);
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
            TraverseBvhPoint(grp.Instance.BlasRoot, localPt, localTol, filterMask, true, grp.WorldTransform, grp.Instance.ZOrder, ref best, allHits);
        }
    }

    private void TraverseBvhPoint(
        uint root,
        Vector2 localPt,
        float localTol,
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
                    TestPointEntity(_sortedEntityIndices[slot], localPt, localTol, filterMask, hasGroup, toWorld, groupZ, ref best, allHits);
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

    private void TestPointEntity(
        uint eidx,
        Vector2 localPt,
        float localTol,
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
        var info = EvalEntityClosest(localPt, eidx, in entity, localTol);
        if (!info.Inside) return;

        Vector2 worldHit = info.Point;
        float dist = MathF.Sqrt(info.DistSq);
        uint effZ = entity.ZOrder;
        if (hasGroup)
        {
            worldHit = Vector2.Transform(info.Point, toWorld);
            var worldQ = Vector2.Transform(localPt, toWorld);
            dist = Vector2.Distance(worldQ, worldHit);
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

    private void TraverseBvhMarquee(
        uint root,
        Vector2 localMin,
        Vector2 localMax,
        Vector2 worldMin,
        Vector2 worldMax,
        SpatialMarqueeMode mode,
        SpatialMarqueeShape shape,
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

                    var emin = new Vector2(entity.MinX, entity.MinY);
                    var emax = new Vector2(entity.MaxX, entity.MaxY);
                    uint effZ = entity.ZOrder;
                    if (hasGroup)
                    {
                        TransformBounds(toWorld, emin, emax, out emin, out emax);
                        effZ = Math.Max(entity.ZOrder, groupZ);
                    }
                    if (!RectIntersectsRect(worldMin, worldMax, emin, emax)) continue;

                    if (EntityMatchesMarquee(eidx, in entity, emin, emax, hasGroup, toWorld, worldMin, worldMax, mode, shape))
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
                    var info = EvalEntityClosest(localPt, eidx, in entity, 0f);
                    Vector2 wh = info.Point;
                    float dist = MathF.Sqrt(info.DistSq);
                    if (hasGroup)
                    {
                        wh = Vector2.Transform(info.Point, toWorld);
                        dist = Vector2.Distance(worldPt, wh);
                    }
                    if (dist <= best.Distance)
                    {
                        bool better = !best.IsHit ||
                                      dist < best.Distance - 1e-5f ||
                                      (MathF.Abs(dist - best.Distance) <= 1e-5f &&
                                       (entity.ZOrder > best.ZOrder ||
                                        (entity.ZOrder == best.ZOrder && entity.EntityId > best.EntityId)));
                        if (better)
                        {
                            best = new SpatialHitResult
                            {
                                Hit = 1,
                                EntityId = entity.EntityId,
                                OwnerId = entity.OwnerId,
                                EntityIndex = eidx,
                                ZOrder = entity.ZOrder,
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

    private readonly record struct ClosestPointInfo(Vector2 Point, float DistSq, bool Inside);

    private ClosestPointInfo EvalEntityClosest(Vector2 pt, uint entityIdx, in SpatialEntity entity, float pickTolerance)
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
                var best = new ClosestPointInfo(pt, float.MaxValue, false);
                for (int s = first; s < end; s++)
                {
                    ref readonly var seg = ref _segments[s];
                    var info = ClosestPointOnSegment(pt, in seg);
                    float hw = MathF.Max(span.StrokeHalfWidth, seg.HalfWidth) + pickTolerance;
                    if (info.DistSq < best.DistSq)
                    {
                        best = new ClosestPointInfo(info.Point, info.DistSq, info.DistSq <= hw * hw);
                    }
                }
                return best;
            }
        }

        var kind = entity.Kind;
        if (kind == SpatialEntityKind.Ellipse)
        {
            var center = (bmin + bmax) * 0.5f;
            var radii = Vector2.Max((bmax - bmin) * 0.5f, new Vector2(1e-6f));
            var norm = (pt - center) / radii;
            float normLen = norm.Length();
            if (normLen <= 1f)
            {
                return new ClosestPointInfo(pt, 0f, true);
            }
            var boundary = center + (norm / normLen) * radii;
            float d2 = Vector2.DistanceSquared(pt, boundary);
            return new ClosestPointInfo(boundary, d2, d2 <= pickTolerance * pickTolerance);
        }

        if (kind == SpatialEntityKind.Point)
        {
            var center = (bmin + bmax) * 0.5f;
            float d2 = Vector2.DistanceSquared(pt, center);
            float r = MathF.Max(0.5f * MathF.Max(bmax.X - bmin.X, bmax.Y - bmin.Y), pickTolerance);
            return new ClosestPointInfo(center, d2, d2 <= r * r);
        }

        var clamped = Vector2.Clamp(pt, bmin, bmax);
        float distSq = Vector2.DistanceSquared(pt, clamped);
        return new ClosestPointInfo(clamped, distSq, distSq <= pickTolerance * pickTolerance);
    }

    private bool EntityMatchesMarquee(
        uint entityIdx,
        in SpatialEntity entity,
        Vector2 emin,
        Vector2 emax,
        bool hasToWorld,
        Matrix3x2 toWorld,
        Vector2 rmin,
        Vector2 rmax,
        SpatialMarqueeMode mode,
        SpatialMarqueeShape shape)
    {
        if ((entity.KindFlags & (uint)SpatialEntityFlags.HasSegments) != 0 && entityIdx < (uint)_spans.Length)
        {
            ref readonly var span = ref _spans[entityIdx];
            int first = (int)span.FirstSegment;
            int end = Math.Min(first + (int)span.SegmentCount, _segments.Length);
            if (first < end)
            {
                if (mode == SpatialMarqueeMode.Window)
                {
                    for (int s = first; s < end; s++)
                    {
                        ref readonly var seg = ref _segments[s];
                        float hw = MathF.Max(span.StrokeHalfWidth, seg.HalfWidth);
                        if (!SegmentMatchesMarquee(in seg, hw, hasToWorld, toWorld, rmin, rmax, mode, shape))
                        {
                            return false;
                        }
                    }
                    return true;
                }
                for (int s = first; s < end; s++)
                {
                    ref readonly var seg = ref _segments[s];
                    float hw = MathF.Max(span.StrokeHalfWidth, seg.HalfWidth);
                    if (SegmentMatchesMarquee(in seg, hw, hasToWorld, toWorld, rmin, rmax, mode, shape))
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        if (mode == SpatialMarqueeMode.Window)
        {
            if (shape == SpatialMarqueeShape.Ellipse)
            {
                return PointInEllipse(emin, rmin, rmax) &&
                       PointInEllipse(new Vector2(emax.X, emin.Y), rmin, rmax) &&
                       PointInEllipse(emax, rmin, rmax) &&
                       PointInEllipse(new Vector2(emin.X, emax.Y), rmin, rmax);
            }
            return RectContainsRect(rmin, rmax, emin, emax);
        }

        if (shape == SpatialMarqueeShape.Ellipse)
        {
            return RectIntersectsEllipse(emin, emax, rmin, rmax);
        }
        if (entity.Kind == SpatialEntityKind.Ellipse && !hasToWorld)
        {
            return RectIntersectsEllipse(rmin, rmax, emin, emax);
        }
        return true;
    }

    private static bool SegmentMatchesMarquee(
        in SpatialSegment seg,
        float hw,
        bool hasToWorld,
        Matrix3x2 toWorld,
        Vector2 rmin,
        Vector2 rmax,
        SpatialMarqueeMode mode,
        SpatialMarqueeShape shape)
    {
        Vector2 Xform(Vector2 p) => hasToWorld ? Vector2.Transform(p, toWorld) : p;
        var p0L = new Vector2(seg.P0X, seg.P0Y);
        var p1L = new Vector2(seg.P1X, seg.P1Y);

        if (seg.SegmentKind == (uint)SpatialSegmentKind.Line)
        {
            var p0 = Xform(p0L);
            var p1 = Xform(p1L);
            if (mode == SpatialMarqueeMode.Window)
            {
                return shape == SpatialMarqueeShape.Ellipse
                    ? (PointInEllipse(p0, rmin, rmax) && PointInEllipse(p1, rmin, rmax))
                    : (PointInRect(p0, rmin, rmax) && PointInRect(p1, rmin, rmax));
            }
            return shape == SpatialMarqueeShape.Ellipse
                ? SegmentIntersectsEllipse(p0, p1, rmin, rmax, hw)
                : (SegmentDistSqToRect(p0, p1, rmin, rmax) <= hw * hw);
        }

        if (seg.SegmentKind == (uint)SpatialSegmentKind.CubicBezier &&
            mode == SpatialMarqueeMode.Window &&
            shape == SpatialMarqueeShape.Rect)
        {
            var p0 = Xform(p0L);
            var p1 = Xform(p1L);
            var p2 = Xform(new Vector2(seg.P2X, seg.P2Y));
            var p3 = Xform(new Vector2(seg.P3X, seg.P3Y));
            CubicExactBounds(p0, p1, p2, p3, out var cmin, out var cmax);
            return RectContainsRect(rmin, rmax, cmin, cmax);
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
        if (mode == SpatialMarqueeMode.Window)
        {
            bool ok0 = shape == SpatialMarqueeShape.Ellipse ? PointInEllipse(prev, rmin, rmax) : PointInRect(prev, rmin, rmax);
            if (!ok0) return false;
            for (int i = 1; i <= BezierSubdivisions; i++)
            {
                var curr = Xform(EvalSegmentLocal(in seg, p0L, p1L, p2L, p3L, i / (float)BezierSubdivisions));
                bool ok = shape == SpatialMarqueeShape.Ellipse ? PointInEllipse(curr, rmin, rmax) : PointInRect(curr, rmin, rmax);
                if (!ok) return false;
            }
            return true;
        }

        for (int i = 1; i <= BezierSubdivisions; i++)
        {
            var curr = Xform(EvalSegmentLocal(in seg, p0L, p1L, p2L, p3L, i / (float)BezierSubdivisions));
            bool hits = shape == SpatialMarqueeShape.Ellipse
                ? SegmentIntersectsEllipse(prev, curr, rmin, rmax, hw)
                : (SegmentDistSqToRect(prev, curr, rmin, rmax) <= hw * hw);
            if (hits) return true;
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
            var best = new ClosestPointInfo(p0, Vector2.DistanceSquared(pt, p0), false);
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
        var arcBest = new ClosestPointInfo(arcPrev, Vector2.DistanceSquared(pt, arcPrev), false);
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
        return new ClosestPointInfo(proj, Vector2.DistanceSquared(pt, proj), false);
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
        return new ClosestPointInfo(bestPt, bestD2, false);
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
        float b = 3f * c0 - 6f * c1 + 3f * c2;
        float c = -3f * c0 + 3f * c1;
        float qa = 3f * a;
        float qb = 2f * b;
        float qc = c;

        if (MathF.Abs(qa) < 1e-10f)
        {
            if (MathF.Abs(qb) > 1e-10f)
            {
                float t = -qc / qb;
                if (t > 0f && t < 1f)
                {
                    var pt = EvalCubic(p0, p1, p2, p3, t);
                    bmin = Vector2.Min(bmin, pt);
                    bmax = Vector2.Max(bmax, pt);
                }
            }
            return;
        }

        float disc = qb * qb - 4f * qa * qc;
        if (disc < 0f) return;
        float s = MathF.Sqrt(disc);
        float t0 = (-qb - s) / (2f * qa);
        float t1 = (-qb + s) / (2f * qa);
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

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static bool IsBetterPointHit(in SpatialHitResult cand, in SpatialHitResult best)
    {
        if (!best.IsHit) return true;
        if (cand.ZOrder != best.ZOrder) return cand.ZOrder > best.ZOrder;
        if (MathF.Abs(cand.Distance - best.Distance) > 1e-5f) return cand.Distance < best.Distance;
        return cand.EntityId > best.EntityId;
    }

    private static int CompareHitsDescending(SpatialHitResult a, SpatialHitResult b)
    {
        int z = b.ZOrder.CompareTo(a.ZOrder);
        if (z != 0) return z;
        int d = a.Distance.CompareTo(b.Distance);
        if (d != 0) return d;
        return b.EntityId.CompareTo(a.EntityId);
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
    private static float AffineMaxScale(Matrix3x2 m)
    {
        float sx = MathF.Sqrt(m.M11 * m.M11 + m.M12 * m.M12);
        float sy = MathF.Sqrt(m.M21 * m.M21 + m.M22 * m.M22);
        return MathF.Max(MathF.Max(sx, sy), 1e-6f);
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
