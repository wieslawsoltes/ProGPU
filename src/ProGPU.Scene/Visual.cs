using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;
using ProGPU.Backend;
using ProGPU.Text;
using ProGPU.Vector;

namespace ProGPU.Scene;

/// <summary>
/// Publishes already recorded source geometry whose input visibility is independent
/// of visual opacity. The context is borrowed synchronously; producers must keep
/// commands/resources stable during capture and invalidate the visual on changes.
/// This contract does not authorize replacing geometry with visual bounds.
/// </summary>
public interface ISourceGeometryHitTestCommands
{
    DrawingContext SourceHitTestCommands { get; }

    /// <summary>
    /// Explicit source contract that this visual's opacity brush/picture changes
    /// only raster alpha, not the retained point/region geometry or its mapping.
    /// Actual geometry clips, effect mappings and required cache sources retain
    /// their independent admission. Default providers do not make this promise.
    /// </summary>
    bool SourceOpacityMaskPreservesHitGeometry => false;
}

/// <summary>
/// Marks a visual whose <see cref="Visual.OnRender"/> implementation already owns
/// an immutable-until-invalidated command cache. The compositor must not retain a
/// second copy of that command stream.
/// </summary>
public interface IOwnedRenderCommandCache
{
    /// <summary>
    /// Gets whether the owned cache currently contains local render commands.
    /// Visual state and descendants are compiled regardless of this value.
    /// </summary>
    bool HasRenderCommands => true;

    DrawingContext GetOrUpdateRenderCommandCache();

    /// <summary>
    /// Gets the number of retained commands without requiring their storage to
    /// use <see cref="List{T}"/> or the general-purpose 560-byte
    /// <see cref="RenderCommand"/> array stride. The default preserves the
    /// original drawing-context representation.
    /// </summary>
    int RenderCommandCount =>
        GetOrUpdateRenderCommandCache().Commands.Count;

    /// <summary>
    /// Materializes one retained command for compilation. Implementations may
    /// keep a typed compact representation and expand it into this value on the
    /// stack; command identity is not observable and no heap allocation is
    /// required.
    /// </summary>
    RenderCommand GetRenderCommand(int index) =>
        GetOrUpdateRenderCommandCache().Commands[index];
}

/// <summary>
/// Identifies the exact late-bound presentation values used while expanding an
/// incremental command cache. Dependency bits make unrelated inherited state
/// collapse to one value, so pages vary only when their compiled output can
/// actually change.
/// </summary>
public readonly record struct IncrementalRenderPresentationState(
    RenderCommandPresentationDependencies Dependencies,
    TextureSamplingMode TextureSamplingMode,
    TextRenderingMode TextRenderingMode,
    TextHintingMode TextHintingMode);

/// <summary>
/// Opts an owned immutable-until-invalidated command cache into bounded local
/// scene-page compilation. Implementations must invalidate their visual when
/// the command stream or any referenced mutable resource changes.
/// </summary>
public interface IIncrementalRenderCommandCache : IOwnedRenderCommandCache
{
    /// <summary>
    /// Gets whether the current command stream is stable enough to retain as
    /// a compiled local scene page. Continuously changing producers should
    /// return false so they do not populate and immediately invalidate the
    /// bounded page cache.
    /// </summary>
    bool CanCacheIncrementalPage => true;

    /// <summary>
    /// Gets the exact state used to late-bind presentation-only command fields.
    /// Changing this value requires visual-state invalidation but does not
    /// require incrementing the immutable command-content revision.
    /// </summary>
    IncrementalRenderPresentationState IncrementalPresentationState =>
        default;
}

/// <summary>
/// Receives an allocation-free notification when a retained visual's parent
/// changes size. Relative composition properties use this boundary to update
/// their effective size and offset without polling or rebuilding the scene.
/// </summary>
public interface IParentSizeDependentVisual
{
    void OnParentSizeChanged(Vector2 parentSize);
}

public readonly struct VisualCompositeClip : IEquatable<VisualCompositeClip>
{
    public VisualCompositeClip(Rect bounds, Matrix4x4 transform)
    {
        Bounds = bounds;
        Geometry = null;
        Transform = transform;
    }

    public VisualCompositeClip(
        PathGeometry geometry,
        Matrix4x4 transform)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        Bounds = null;
        Geometry = geometry;
        Transform = transform;
    }

    public Rect? Bounds { get; }
    public PathGeometry? Geometry { get; }
    public Matrix4x4 Transform { get; }

    public bool Equals(VisualCompositeClip other) =>
        Bounds == other.Bounds &&
        ReferenceEquals(Geometry, other.Geometry) &&
        Transform == other.Transform;

    public override bool Equals(object? obj) =>
        obj is VisualCompositeClip other && Equals(other);

    public override int GetHashCode() =>
        HashCode.Combine(Bounds, Geometry, Transform);

    public static bool operator ==(
        VisualCompositeClip left,
        VisualCompositeClip right) =>
        left.Equals(right);

    public static bool operator !=(
        VisualCompositeClip left,
        VisualCompositeClip right) =>
        !left.Equals(right);
}

public class Visual
{
    private Vector2 _offset;
    private Vector2 _size;
    private bool _isVisible = true;
    private float _opacity = 1.0f;
    private Matrix4x4 _transform = Matrix4x4.Identity;
    private bool _isDirty = true;
    private long _changeVersion;
    private long _renderContentVersion;
    private long _subtreeContentVersion;
    private long _treeVersion;
    public virtual bool HasTemplate => false;
    private Vector3 _scale = Vector3.One;
    private float _rotation = 0f;
    private Vector3 _centerPoint = Vector3.Zero;
    private Vector2 _renderTransformOrigin = new Vector2(0.5f, 0.5f);
    private Rect? _clipBounds;
    private int _hitTestId;
    private VisualColdState? _coldState;
    private int _activeAnimationSubtreeCount;
    private bool _hasActiveCustomAnimation;
    private bool _subtreeLocalBoundsValid;
    private bool _hasFiniteSubtreeLocalBounds;
    private bool _unclippedSubtreeExceedsOwnClip;
    private Rect _cachedSubtreeLocalBounds;

    internal bool SubtreeFitsStrictlyInsideOwnClip =>
        _subtreeLocalBoundsValid &&
        _hasFiniteSubtreeLocalBounds &&
        !_unclippedSubtreeExceedsOwnClip;

    public EffectBase? Effect
    {
        get => _coldState?.Effect;
        set
        {
            EffectBase? current = _coldState?.Effect;
            if (!ReferenceEquals(current, value))
            {
                current?.RemoveOwner(this);
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.Effect = null;
                }
                else
                {
                    GetOrCreateColdState().Effect = value;
                }
                value?.AddOwner(this);
                InvalidateVisualState();
            }
        }
    }

    /// <summary>
    /// Gets or sets the local bounds containing the uneffected subtree pixels.
    /// When unset, effects use the visual's layout size. Backends with retained
    /// subtree bounds should set this value so translated descendants are not
    /// clipped and effect textures stay proportional to their actual content.
    /// </summary>
    public Rect? EffectContentBounds
    {
        get => _coldState?.EffectContentBounds;
        set
        {
            Rect? current = _coldState?.EffectContentBounds;
            if (current != value)
            {
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.EffectContentBounds = null;
                }
                else
                {
                    GetOrCreateColdState().EffectContentBounds = value;
                }
                InvalidateVisualState();
            }
        }
    }

    /// <summary>
    /// Gets or sets the logical transparent border reserved around
    /// <see cref="EffectContentBounds"/> while rasterizing an effect. A null
    /// value selects the effect's native default.
    /// </summary>
    public float? EffectRasterPadding
    {
        get => _coldState?.EffectRasterPadding;
        set
        {
            float? current = _coldState?.EffectRasterPadding;
            if (current != value)
            {
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.EffectRasterPadding = null;
                }
                else
                {
                    GetOrCreateColdState().EffectRasterPadding = value;
                }
                InvalidateVisualState();
            }
        }
    }

    /// <summary>
    /// Actual source-to-local translation already applied to recorded content.
    /// Used only by an effect with an explicit source capture descriptor; it
    /// does not move ordinary effects, input geometry or the visual itself.
    /// </summary>
    public Vector2? EffectSourceTranslation
    {
        get => _coldState?.EffectSourceTranslation;
        set
        {
            if (value is { } translation &&
                (!float.IsFinite(translation.X) || !float.IsFinite(translation.Y)))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (_coldState?.EffectSourceTranslation != value)
            {
                if (value is null)
                {
                    if (_coldState is { } state) state.EffectSourceTranslation = null;
                }
                else GetOrCreateColdState().EffectSourceTranslation = value;
                InvalidateVisualState();
            }
        }
    }

    private ContainerVisual? _parent;
    public ContainerVisual? Parent
    {
        get => _parent;
        internal set
        {
            if (_parent != value)
            {
                var oldParent = _parent;
                if (_activeAnimationSubtreeCount != 0)
                    oldParent?.AdjustActiveAnimationSubtreeCount(-_activeAnimationSubtreeCount);
                _parent = value;
                oldParent?.InvalidateSubtreeBounds();
                _parent?.InvalidateSubtreeBounds();
                if (_activeAnimationSubtreeCount != 0)
                    _parent?.AdjustActiveAnimationSubtreeCount(_activeAnimationSubtreeCount);
                OnParentChanged(oldParent, _parent);
            }
        }
    }

    protected virtual void OnParentChanged(ContainerVisual? oldParent, ContainerVisual? newParent)
    {
    }

    public Vector2 Offset
    {
        get => _offset;
        set
        {
            if (_offset != value)
            {
                _offset = value;
                InvalidatePlacementState();
            }
        }
    }

    public bool IsVisible
    {
        get => _isVisible;
        set
        {
            if (_isVisible != value)
            {
                _isVisible = value;
                InvalidatePlacementState();
            }
        }
    }

    public Vector2 Size
    {
        get => _size;
        set
        {
            if (_size != value)
            {
                _size = value;
                Invalidate();
                if (this is ContainerVisual container)
                    container.NotifyChildParentSizeChanged(value);
            }
        }
    }

    public float Opacity
    {
        get => _opacity;
        set
        {
            if (_opacity != value)
            {
                _opacity = value;
                InvalidatePlacementState();
            }
        }
    }

    public Matrix4x4 Transform
    {
        get => _transform;
        set
        {
            if (_transform != value)
            {
                _transform = value;
                InvalidatePlacementState();
            }
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        set
        {
            if (value)
            {
                Invalidate();
            }
            else
            {
                _isDirty = false;
            }
        }
    }

    public long ChangeVersion => _changeVersion;
    public long TreeVersion => _treeVersion;
    public long SubtreeContentVersion => _subtreeContentVersion;

    internal long RenderContentVersion => _renderContentVersion;

    public bool CacheAsLayer
    {
        get => _coldState?.CacheAsLayer ?? false;
        set
        {
            bool current = _coldState?.CacheAsLayer ?? false;
            if (current != value)
            {
                if (value)
                    GetOrCreateColdState().CacheAsLayer = true;
                else if (_coldState is { } state)
                    state.CacheAsLayer = false;
                InvalidateVisualState();
            }
        }
    }

    // Required cached sources must not become direct vector replay when the
    // optional visual-layer optimization is disabled by the host.
    internal virtual bool RequiresLayerCache => false;
    internal virtual bool? LayerCacheClearTypePolicy => null;
    internal virtual void PrepareLayerCache() { }

    /// <summary>
    /// Gets or sets the raster-resolution multiplier for a cached layer.
    /// A non-positive value suppresses layer rendering.
    /// </summary>
    public float LayerCacheRenderScale
    {
        get => _coldState?.LayerCacheRenderScale ?? 1f;
        set
        {
            float normalized = float.IsFinite(value)
                ? MathF.Max(0f, value)
                : 0f;
            float current = _coldState?.LayerCacheRenderScale ?? 1f;
            if (current != normalized)
            {
                if (normalized == 1f)
                {
                    if (_coldState is { } state)
                        state.LayerCacheRenderScale = 1f;
                }
                else
                {
                    GetOrCreateColdState().LayerCacheRenderScale = normalized;
                }
                InvalidateVisualState();
            }
        }
    }

    /// <summary>
    /// Gets or sets whether a cached layer's destination origin is aligned to
    /// the physical pixel grid before composition.
    /// </summary>
    public bool LayerCacheSnapsToDevicePixels
    {
        get => _coldState?.LayerCacheSnapsToDevicePixels ?? false;
        set
        {
            bool current =
                _coldState?.LayerCacheSnapsToDevicePixels ?? false;
            if (current != value)
            {
                if (value)
                {
                    GetOrCreateColdState().LayerCacheSnapsToDevicePixels =
                        true;
                }
                else if (_coldState is { } state)
                {
                    state.LayerCacheSnapsToDevicePixels = false;
                }
                InvalidatePlacementState();
            }
        }
    }

    public Vector3 Scale
    {
        get => _scale;
        set
        {
            if (_scale != value)
            {
                _scale = value;
                InvalidatePlacementState();
            }
        }
    }

    public float Rotation
    {
        get => _rotation;
        set
        {
            if (_rotation != value)
            {
                _rotation = value;
                InvalidatePlacementState();
            }
        }
    }

    public Vector3 CenterPoint
    {
        get => _centerPoint;
        set
        {
            if (_centerPoint != value)
            {
                _centerPoint = value;
                InvalidatePlacementState();
            }
        }
    }

    public Vector2 RenderTransformOrigin
    {
        get => _renderTransformOrigin;
        set
        {
            if (_renderTransformOrigin != value)
            {
                _renderTransformOrigin = value;
                InvalidatePlacementState();
            }
        }
    }

    // Composition layer texture view
    internal bool LayerTextureSuppressesClearType
    {
        get => _coldState?.LayerTextureSuppressesClearType ?? false;
        set => GetOrCreateColdState().LayerTextureSuppressesClearType = value;
    }

    internal long LayerTextureSubtreeContentVersion
    {
        get => _coldState?.LayerTextureSubtreeContentVersion ?? -1L;
        set => GetOrCreateColdState().LayerTextureSubtreeContentVersion = value;
    }

    internal bool LayerTextureHasUntrackedDrawingVisual
    {
        get => _coldState?.LayerTextureHasUntrackedDrawingVisual ?? false;
        set => GetOrCreateColdState().LayerTextureHasUntrackedDrawingVisual = value;
    }

    public GpuTexture? LayerTexture
    {
        get => _coldState?.LayerTexture;
        internal set
        {
            if (value is null)
            {
                if (_coldState is { } state)
                {
                    state.LayerTexture = null;
                    state.LayerTextureSubtreeContentVersion = -1L;
                    state.LayerTextureHasUntrackedDrawingVisual = false;
                }
            }
            else
            {
                GetOrCreateColdState().LayerTexture = value;
            }
        }
    }

    public int HitTestId
    {
        get => _hitTestId;
        set
        {
            if (_hitTestId != value)
            {
                _hitTestId = value;
                InvalidateVisualState();
            }
        }
    }

    public Rect? ClipBounds
    {
        get => _clipBounds;
        set
        {
            if (_clipBounds != value)
            {
                _clipBounds = value;
                InvalidateVisualState();
            }
        }
    }

    public Rect? OuterClipBounds
    {
        get => _coldState?.OuterClipBounds;
        set
        {
            Rect? current = _coldState?.OuterClipBounds;
            if (current != value)
            {
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.OuterClipBounds = null;
                }
                else
                {
                    GetOrCreateColdState().OuterClipBounds = value;
                }
                InvalidateVisualState();
            }
        }
    }

    public ReadOnlySpan<VisualCompositeClip> OuterCompositeClips =>
        _coldState?.OuterCompositeClips;

    public void SetOuterCompositeClips(
        IReadOnlyList<VisualCompositeClip> clips)
    {
        ArgumentNullException.ThrowIfNull(clips);

        VisualCompositeClip[] current =
            _coldState?.OuterCompositeClips ??
            Array.Empty<VisualCompositeClip>();
        bool unchanged = clips.Count == current.Length;
        if (unchanged)
        {
            for (int index = 0; index < clips.Count; index++)
            {
                if (clips[index] != current[index])
                {
                    unchanged = false;
                    break;
                }
            }
        }

        if (unchanged)
            return;

        if (clips.Count == 0)
        {
            if (_coldState is { } state)
            {
                state.OuterCompositeClips =
                    Array.Empty<VisualCompositeClip>();
            }
        }
        else
        {
            var replacement = new VisualCompositeClip[clips.Count];
            for (int index = 0; index < replacement.Length; index++)
                replacement[index] = clips[index];
            GetOrCreateColdState().OuterCompositeClips = replacement;
        }

        InvalidateVisualState();
    }

    public PathGeometry? GeometryClip
    {
        get => _coldState?.GeometryClip;
        set
        {
            PathGeometry? current = _coldState?.GeometryClip;
            if (!ReferenceEquals(current, value))
            {
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.GeometryClip = null;
                }
                else
                {
                    GetOrCreateColdState().GeometryClip = value;
                }
                InvalidateVisualState();
            }
        }
    }

    /// <summary>
    /// Gets or sets one retained visual-local clip with an independent
    /// transform. Rectangle clips use the render-pass scissor fast path when
    /// the composed transform remains axis aligned; path clips use the
    /// existing analytic or bounded R8 WebGPU mask path.
    /// </summary>
    public VisualCompositeClip? LocalCompositeClip
    {
        get => _coldState?.LocalCompositeClip;
        set
        {
            VisualCompositeClip? current =
                _coldState?.LocalCompositeClip;
            if (current == value)
                return;

            if (value is null)
            {
                if (_coldState is { } state)
                    state.LocalCompositeClip = null;
            }
            else
            {
                GetOrCreateColdState().LocalCompositeClip = value;
            }

            InvalidateVisualState();
        }
    }

    public Brush? OpacityMask
    {
        get => _coldState?.OpacityMask;
        set
        {
            Brush? current = _coldState?.OpacityMask;
            if (current != value)
            {
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.OpacityMask = null;
                }
                else
                {
                    GetOrCreateColdState().OpacityMask = value;
                }
                InvalidateVisualState();
            }
        }
    }

    public GpuPicture? OpacityMaskPicture
    {
        get => _coldState?.OpacityMaskPicture;
        set
        {
            GpuPicture? current = _coldState?.OpacityMaskPicture;
            if (!ReferenceEquals(current, value))
            {
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.OpacityMaskPicture = null;
                }
                else
                {
                    GetOrCreateColdState().OpacityMaskPicture = value;
                }
                InvalidateVisualState();
            }
        }
    }

    public Rect? OpacityMaskBounds
    {
        get => _coldState?.OpacityMaskBounds;
        set
        {
            Rect? current = _coldState?.OpacityMaskBounds;
            if (current != value)
            {
                if (value is null)
                {
                    if (_coldState is { } state)
                        state.OpacityMaskBounds = null;
                }
                else
                {
                    GetOrCreateColdState().OpacityMaskBounds = value;
                }
                InvalidateVisualState();
            }
        }
    }

    public void Invalidate()
    {
        InvalidateCore(invalidateRenderContent: true);
    }

    protected void InvalidateVisualState()
    {
        InvalidateCore(invalidateRenderContent: false);
    }

    /// <summary>
    /// Invalidates self placement/opacity/visibility state without bumping this
    /// visual's own <see cref="SubtreeContentVersion"/>, while still bumping
    /// every ancestor's <see cref="SubtreeContentVersion"/> because moving or
    /// fading a child changes its ancestors' rasterized output.
    /// </summary>
    protected void InvalidatePlacementState()
    {
        unchecked
        {
            _changeVersion++;
            if (_changeVersion < 0)
            {
                _changeVersion = 1;
            }
        }

        _isDirty = true;
        Parent?.InvalidateCore(invalidateRenderContent: false);
    }

    private void InvalidateCore(bool invalidateRenderContent)
    {
        unchecked
        {
            _changeVersion++;
            if (_changeVersion < 0)
            {
                _changeVersion = 1;
            }

            _subtreeContentVersion++;
            if (_subtreeContentVersion < 0)
            {
                _subtreeContentVersion = 1;
            }

            if (invalidateRenderContent)
            {
                _renderContentVersion++;
                if (_renderContentVersion < 0)
                {
                    _renderContentVersion = 1;
                }
            }
        }

        _isDirty = true;
        _subtreeLocalBoundsValid = false;
        if (this is ContainerVisual container)
        {
            container._childSpatialHierarchyValid = false;
        }
        Parent?.InvalidateCore(invalidateRenderContent: false);
    }

    internal void InvalidateSubtreeBounds()
    {
        for (Visual? current = this; current != null; current = current._parent)
        {
            bool changed = false;
            if (current._subtreeLocalBoundsValid)
            {
                current._subtreeLocalBoundsValid = false;
                changed = true;
            }
            if (current is ContainerVisual container && container._childSpatialHierarchyValid)
            {
                container._childSpatialHierarchyValid = false;
                changed = true;
            }
            if (!changed)
            {
                break;
            }
        }
    }

    internal bool TryGetConservativeSubtreeLocalBounds(out Rect bounds)
    {
        if (_subtreeLocalBoundsValid)
        {
            bounds = _cachedSubtreeLocalBounds;
            return _hasFiniteSubtreeLocalBounds;
        }

        if (Effect != null ||
            OpacityMask != null ||
            HasTemplate ||
            (this is DrawingVisual dv && dv.Context.Commands.Count != 0))
        {
            _subtreeLocalBoundsValid = true;
            _hasFiniteSubtreeLocalBounds = false;
            _cachedSubtreeLocalBounds = default;
            bounds = default;
            return false;
        }

        Rect? localBounds = LocalRenderBounds;
        if (!localBounds.HasValue)
        {
            bool knownEmptyLocal =
                GetType() == typeof(ContainerVisual) ||
                (this is IOwnedRenderCommandCache owned && !owned.HasRenderCommands) ||
                this is DrawingVisual;
            if (!knownEmptyLocal)
            {
                _subtreeLocalBoundsValid = true;
                _hasFiniteSubtreeLocalBounds = false;
                _cachedSubtreeLocalBounds = default;
                bounds = default;
                return false;
            }
        }

        bool hasRect = false;
        float minX = float.PositiveInfinity;
        float minY = float.PositiveInfinity;
        float maxX = float.NegativeInfinity;
        float maxY = float.NegativeInfinity;

        if (localBounds is { } local)
        {
            if (!IsFiniteBoundsRect(local))
            {
                _subtreeLocalBoundsValid = true;
                _hasFiniteSubtreeLocalBounds = false;
                _cachedSubtreeLocalBounds = default;
                bounds = default;
                return false;
            }

            if (local.Width > 0f && local.Height > 0f)
            {
                minX = local.X;
                minY = local.Y;
                maxX = local.X + local.Width;
                maxY = local.Y + local.Height;
                hasRect = true;
            }
        }

        if (this is ContainerVisual container)
        {
            var children = container.Children;
            int count = children.Count;
            bool buildHierarchy = count >= ContainerVisual.SpatialHierarchyMinChildren;
            int rangeCount = buildHierarchy ? (count + ContainerVisual.SpatialRangeSize - 1) >> ContainerVisual.SpatialRangeShift : 0;
            int blockCount = buildHierarchy ? (rangeCount + ContainerVisual.SpatialBlockSize - 1) >> ContainerVisual.SpatialBlockShift : 0;
            Rect[]? rangeBounds = null;
            Rect[]? blockBounds = null;
            if (buildHierarchy)
            {
                container.EnsureSpatialHierarchyStorage(rangeCount, blockCount, out rangeBounds, out blockBounds);
            }
            else
            {
                container._childSpatialHierarchyValid = false;
            }

            float rMinX = float.PositiveInfinity, rMinY = float.PositiveInfinity;
            float rMaxX = float.NegativeInfinity, rMaxY = float.NegativeInfinity;
            bool rHasRect = false;

            for (int i = 0; i < count; i++)
            {
                Visual child = children[i];
                if (child.IsVisible && child.Opacity > 0.0001f)
                {
                    if (!child.TryGetConservativeSubtreeLocalBounds(out Rect childBounds))
                    {
                        container._childSpatialHierarchyValid = false;
                        _subtreeLocalBoundsValid = true;
                        _hasFiniteSubtreeLocalBounds = false;
                        _cachedSubtreeLocalBounds = default;
                        bounds = default;
                        return false;
                    }

                    if (childBounds.Width > 0f && childBounds.Height > 0f)
                    {
                        float cMinX, cMinY, cMaxX, cMaxY;
                        if (child._scale == Vector3.One &&
                            child._rotation == 0f &&
                            child._transform == Matrix4x4.Identity)
                        {
                            float ox = child._offset.X;
                            float oy = child._offset.Y;
                            if (!float.IsFinite(ox) || !float.IsFinite(oy))
                            {
                                container._childSpatialHierarchyValid = false;
                                _subtreeLocalBoundsValid = true;
                                _hasFiniteSubtreeLocalBounds = false;
                                _cachedSubtreeLocalBounds = default;
                                bounds = default;
                                return false;
                            }
                            cMinX = childBounds.X + ox;
                            cMinY = childBounds.Y + oy;
                            cMaxX = cMinX + childBounds.Width;
                            cMaxY = cMinY + childBounds.Height;
                        }
                        else
                        {
                            Matrix4x4 childTransform = child.GetLocalTransform();
                            if (!IsFiniteAffine2DLocal(childTransform))
                            {
                                container._childSpatialHierarchyValid = false;
                                _subtreeLocalBoundsValid = true;
                                _hasFiniteSubtreeLocalBounds = false;
                                _cachedSubtreeLocalBounds = default;
                                bounds = default;
                                return false;
                            }
                            Vector2 p0 = Vector2.Transform(new Vector2(childBounds.X, childBounds.Y), childTransform);
                            Vector2 p1 = Vector2.Transform(new Vector2(childBounds.X + childBounds.Width, childBounds.Y), childTransform);
                            Vector2 p2 = Vector2.Transform(new Vector2(childBounds.X, childBounds.Y + childBounds.Height), childTransform);
                            Vector2 p3 = Vector2.Transform(new Vector2(childBounds.X + childBounds.Width, childBounds.Y + childBounds.Height), childTransform);
                            cMinX = MathF.Min(MathF.Min(p0.X, p1.X), MathF.Min(p2.X, p3.X));
                            cMaxX = MathF.Max(MathF.Max(p0.X, p1.X), MathF.Max(p2.X, p3.X));
                            cMinY = MathF.Min(MathF.Min(p0.Y, p1.Y), MathF.Min(p2.Y, p3.Y));
                            cMaxY = MathF.Max(MathF.Max(p0.Y, p1.Y), MathF.Max(p2.Y, p3.Y));
                        }

                        if (!hasRect)
                        {
                            minX = cMinX;
                            minY = cMinY;
                            maxX = cMaxX;
                            maxY = cMaxY;
                            hasRect = true;
                        }
                        else
                        {
                            if (cMinX < minX) minX = cMinX;
                            if (cMinY < minY) minY = cMinY;
                            if (cMaxX > maxX) maxX = cMaxX;
                            if (cMaxY > maxY) maxY = cMaxY;
                        }

                        if (buildHierarchy)
                        {
                            if (!rHasRect)
                            {
                                rMinX = cMinX;
                                rMinY = cMinY;
                                rMaxX = cMaxX;
                                rMaxY = cMaxY;
                                rHasRect = true;
                            }
                            else
                            {
                                if (cMinX < rMinX) rMinX = cMinX;
                                if (cMinY < rMinY) rMinY = cMinY;
                                if (cMaxX > rMaxX) rMaxX = cMaxX;
                                if (cMaxY > rMaxY) rMaxY = cMaxY;
                            }
                        }
                    }
                }

                if (buildHierarchy &&
                    (((i + 1) & (ContainerVisual.SpatialRangeSize - 1)) == 0 || i == count - 1))
                {
                    int rangeIdx = i >> ContainerVisual.SpatialRangeShift;
                    rangeBounds![rangeIdx] = rHasRect
                        ? new Rect(rMinX, rMinY, rMaxX - rMinX, rMaxY - rMinY)
                        : default;
                    rMinX = float.PositiveInfinity;
                    rMinY = float.PositiveInfinity;
                    rMaxX = float.NegativeInfinity;
                    rMaxY = float.NegativeInfinity;
                    rHasRect = false;
                }
            }

            if (buildHierarchy)
            {
                for (int b = 0; b < blockCount; b++)
                {
                    int rStart = b << ContainerVisual.SpatialBlockShift;
                    int rEnd = Math.Min(rangeCount, rStart + ContainerVisual.SpatialBlockSize);
                    float bMinX = float.PositiveInfinity, bMinY = float.PositiveInfinity;
                    float bMaxX = float.NegativeInfinity, bMaxY = float.NegativeInfinity;
                    bool bHasRect = false;
                    for (int r = rStart; r < rEnd; r++)
                    {
                        Rect rb = rangeBounds![r];
                        if (rb.Width <= 0f || rb.Height <= 0f)
                        {
                            continue;
                        }
                        if (!bHasRect)
                        {
                            bMinX = rb.X;
                            bMinY = rb.Y;
                            bMaxX = rb.X + rb.Width;
                            bMaxY = rb.Y + rb.Height;
                            bHasRect = true;
                        }
                        else
                        {
                            if (rb.X < bMinX) bMinX = rb.X;
                            if (rb.Y < bMinY) bMinY = rb.Y;
                            float rx2 = rb.X + rb.Width;
                            float ry2 = rb.Y + rb.Height;
                            if (rx2 > bMaxX) bMaxX = rx2;
                            if (ry2 > bMaxY) bMaxY = ry2;
                        }
                    }
                    blockBounds![b] = bHasRect
                        ? new Rect(bMinX, bMinY, bMaxX - bMinX, bMaxY - bMinY)
                        : default;
                }
                container._childSpatialRangeCount = rangeCount;
                container._childSpatialBlockCount = blockCount;
                container._childSpatialHierarchyValid = true;
            }
        }

        bool exceedsOwnClip = false;
        if (hasRect && _clipBounds is { } clip && IsFiniteBoundsRect(clip))
        {
            float clipRight = clip.X + clip.Width;
            float clipBottom = clip.Y + clip.Height;
            if (minX < clip.X || minY < clip.Y || maxX > clipRight || maxY > clipBottom)
            {
                exceedsOwnClip = true;
            }
            minX = MathF.Max(minX, clip.X);
            minY = MathF.Max(minY, clip.Y);
            maxX = MathF.Min(maxX, clipRight);
            maxY = MathF.Min(maxY, clipBottom);
            if (maxX <= minX || maxY <= minY)
            {
                hasRect = false;
            }
        }
        else if (_clipBounds.HasValue)
        {
            exceedsOwnClip = true;
        }

        _unclippedSubtreeExceedsOwnClip = exceedsOwnClip;
        _cachedSubtreeLocalBounds = hasRect
            ? new Rect(minX, minY, maxX - minX, maxY - minY)
            : default;
        _hasFiniteSubtreeLocalBounds = true;
        _subtreeLocalBoundsValid = true;
        bounds = _cachedSubtreeLocalBounds;
        return true;
    }

    private static bool IsFiniteBoundsRect(Rect rect) =>
        float.IsFinite(rect.X) &&
        float.IsFinite(rect.Y) &&
        float.IsFinite(rect.Width) &&
        float.IsFinite(rect.Height) &&
        rect.Width >= 0f &&
        rect.Height >= 0f;

    private static bool IsFiniteAffine2DLocal(Matrix4x4 m)
    {
        const float eps = 0.0001f;
        return float.IsFinite(m.M11) && float.IsFinite(m.M12) &&
               float.IsFinite(m.M21) && float.IsFinite(m.M22) &&
               float.IsFinite(m.M41) && float.IsFinite(m.M42) &&
               MathF.Abs(m.M13) <= eps && MathF.Abs(m.M14) <= eps &&
               MathF.Abs(m.M23) <= eps && MathF.Abs(m.M24) <= eps &&
               MathF.Abs(m.M31) <= eps && MathF.Abs(m.M32) <= eps &&
               MathF.Abs(m.M34) <= eps && MathF.Abs(m.M44 - 1f) <= eps;
    }

    public virtual void OnRender(DrawingContext context)
    {
        // Base visual does not record operations directly
    }

    /// <summary>
    /// Gets conservative local bounds for commands emitted directly by <see cref="OnRender"/>.
    /// A null value disables clip culling. Descendants are always traversed independently.
    /// </summary>
    public virtual Rect? LocalRenderBounds => null;

    public Matrix4x4 GetLocalTransform()
    {
        return GetLocalTransform(Offset);
    }

    public Matrix4x4 GetLocalTransform(Vector2 offset)
    {
        if (_scale == Vector3.One && _rotation == 0f)
        {
            if (_transform == Matrix4x4.Identity)
            {
                return Matrix4x4.CreateTranslation(offset.X, offset.Y, 0f);
            }

            if (_transform.M14 == 0f &&
                _transform.M24 == 0f &&
                _transform.M34 == 0f &&
                _transform.M44 == 1f)
            {
                var affine = _transform;
                affine.M41 += offset.X;
                affine.M42 += offset.Y;
                return affine;
            }

            return _transform * Matrix4x4.CreateTranslation(offset.X, offset.Y, 0f);
        }

        Vector3 anchor = new Vector3(Size.X * RenderTransformOrigin.X, Size.Y * RenderTransformOrigin.Y, 0f);
        if (CenterPoint != Vector3.Zero)
        {
            anchor = CenterPoint;
        }

        var translationToOrigin = Matrix4x4.CreateTranslation(-anchor.X, -anchor.Y, -anchor.Z);
        var scaleMatrix = Matrix4x4.CreateScale(Scale);
        var rotationMatrix = Matrix4x4.CreateRotationZ(Rotation);
        var translationToOffsetAndRestoreCenter = Matrix4x4.CreateTranslation(offset.X + anchor.X, offset.Y + anchor.Y, anchor.Z);

        var modelMatrix = translationToOrigin * scaleMatrix * rotationMatrix * translationToOffsetAndRestoreCenter;
        return Transform * modelMatrix;
    }

    public Matrix4x4 GetGlobalTransformMatrix()
    {
        var local = GetLocalTransform();
        if (Parent == null) return local;
        return local * Parent.GetGlobalTransformMatrix();
    }

    /// <summary>
    /// Gets the transform from this visual's public coordinate frame to its
    /// physical local coordinate frame. Framework integrations override this
    /// for direction-sensitive coordinate systems without reflecting render
    /// content such as text.
    /// </summary>
    protected virtual Matrix4x4 GetCoordinateFrameTransform() => Matrix4x4.Identity;

    /// <summary>
    /// Gets the transform from this visual's public coordinate frame to the
    /// root coordinate frame, including direction-sensitive coordinate rules.
    /// </summary>
    public Matrix4x4 GetGlobalCoordinateTransformMatrix() =>
        GetCoordinateFrameTransform() * GetGlobalTransformMatrix();

    public GeneralTransform TransformToVisual(Visual? visual)
    {
        var globalA = GetGlobalCoordinateTransformMatrix();
        if (visual == null)
        {
            return new GeneralTransform(globalA);
        }
        var globalB = visual.GetGlobalCoordinateTransformMatrix();
        if (Matrix4x4.Invert(globalB, out var invB))
        {
            return new GeneralTransform(globalA * invB);
        }
        return new GeneralTransform(globalA);
    }

    public void StartAnimation(string propertyName, CompositionAnimation animation)
    {
        var animations = GetOrCreateColdState().ActiveAnimations ??=
            new Dictionary<string, CompositionAnimation>(
                StringComparer.OrdinalIgnoreCase);
        var wasEmpty = animations.Count == 0;
        animations[propertyName] = animation;
        if (wasEmpty)
            AdjustActiveAnimationSubtreeCount(1);
        InvalidateVisualState();
    }

    public void StopAnimation(string propertyName)
    {
        if (_coldState?.ActiveAnimations?.Remove(propertyName) == true)
        {
            if (_coldState.ActiveAnimations.Count == 0)
                AdjustActiveAnimationSubtreeCount(-1);
            InvalidateVisualState();
        }
    }

    public void UpdateAnimations(float elapsedSeconds)
    {
        if (_activeAnimationSubtreeCount == 0)
            return;

        if (_hasActiveCustomAnimation)
            OnUpdateAnimations(elapsedSeconds);
        TickAnimations(elapsedSeconds);

        if (this is ContainerVisual container)
        {
            var children = container.Children;
            for (int i = 0; i < children.Count; i++)
            {
                var child = children[i];
                if (child._activeAnimationSubtreeCount != 0)
                    child.UpdateAnimations(elapsedSeconds);
            }
        }
    }

    /// <summary>
    /// Marks a control-owned animation such as kinetic scrolling as active.
    /// The state is propagated to ancestors so inactive branches can be skipped.
    /// </summary>
    protected void SetCustomAnimationActive(bool isActive)
    {
        if (_hasActiveCustomAnimation == isActive)
            return;

        _hasActiveCustomAnimation = isActive;
        AdjustActiveAnimationSubtreeCount(isActive ? 1 : -1);
    }

    internal int ActiveAnimationSubtreeCount => _activeAnimationSubtreeCount;

    private void AdjustActiveAnimationSubtreeCount(int delta)
    {
        _activeAnimationSubtreeCount += delta;
        if (_activeAnimationSubtreeCount < 0)
            throw new InvalidOperationException("Animation subtree activity became unbalanced.");
        Parent?.AdjustActiveAnimationSubtreeCount(delta);
    }

    internal void InvalidateTreeVersion()
    {
        _treeVersion++;
        Parent?.InvalidateTreeVersion();
    }

    protected virtual void OnUpdateAnimations(float elapsedSeconds)
    {
    }

    public void TickAnimations(float elapsedSeconds)
    {
        if (_coldState?.ActiveAnimations is not
            { Count: > 0 } activeAnimations)
            return;

        bool changed = false;
        bool renderContentChanged = false;
        List<string>? completedProperties = null;

        var activeAnimationEnumerator = activeAnimations.GetEnumerator();
        while (activeAnimationEnumerator.MoveNext())
        {
            var kvp = activeAnimationEnumerator.Current;
            var propertyName = kvp.Key;
            var animation = kvp.Value;

            animation.Tick(elapsedSeconds);
            if (animation.IsCompleted)
                (completedProperties ??= new List<string>()).Add(propertyName);

            var value = animation.CurrentValue;
            if (value == null) continue;

            if (IsAnimationProperty(propertyName, "opacity"))
            {
                if (value is float fOpacity)
                {
                    if (_opacity != fOpacity)
                    {
                        _opacity = fOpacity;
                        changed = true;
                    }
                }
            }
            else if (IsAnimationProperty(propertyName, "rotation"))
            {
                if (value is float fRotation)
                {
                    if (_rotation != fRotation)
                    {
                        _rotation = fRotation;
                        changed = true;
                    }
                }
            }
            else if (IsAnimationProperty(propertyName, "offset"))
            {
                if (value is Vector2 vOffset)
                {
                    if (_offset != vOffset)
                    {
                        _offset = vOffset;
                        changed = true;
                    }
                }
            }
            else if (IsAnimationProperty(propertyName, "size"))
            {
                if (value is Vector2 vSize)
                {
                    if (_size != vSize)
                    {
                        _size = vSize;
                        changed = true;
                        renderContentChanged = true;
                    }
                }
            }
            else if (IsAnimationProperty(propertyName, "scale"))
            {
                if (value is Vector3 vScale)
                {
                    if (_scale != vScale)
                    {
                        _scale = vScale;
                        changed = true;
                    }
                }
                else if (value is Vector2 vScale2)
                {
                    var vScale3 = new Vector3(vScale2, 1.0f);
                    if (_scale != vScale3)
                    {
                        _scale = vScale3;
                        changed = true;
                    }
                }
            }
        }

        if (changed)
        {
            if (renderContentChanged)
            {
                InvalidateCore(invalidateRenderContent: true);
            }
            else
            {
                InvalidatePlacementState();
            }
        }

        if (completedProperties != null)
        {
            for (var index = 0; index < completedProperties.Count; index++)
                activeAnimations.Remove(completedProperties[index]);
            if (activeAnimations.Count == 0)
                AdjustActiveAnimationSubtreeCount(-1);
        }
    }

    private VisualColdState GetOrCreateColdState() =>
        _coldState ??= new VisualColdState();

    private sealed class VisualColdState
    {
        public Dictionary<string, CompositionAnimation>? ActiveAnimations;
        public Rect? OuterClipBounds;
        public VisualCompositeClip[] OuterCompositeClips =
            Array.Empty<VisualCompositeClip>();
        public PathGeometry? GeometryClip;
        public VisualCompositeClip? LocalCompositeClip;
        public Brush? OpacityMask;
        public GpuPicture? OpacityMaskPicture;
        public Rect? OpacityMaskBounds;
        public Rect? EffectContentBounds;
        public float? EffectRasterPadding;
        public Vector2? EffectSourceTranslation;
        public EffectBase? Effect;
        public bool CacheAsLayer;
        public float LayerCacheRenderScale = 1f;
        public bool LayerCacheSnapsToDevicePixels;
        public bool LayerTextureSuppressesClearType;
        public long LayerTextureSubtreeContentVersion = -1L;
        public bool LayerTextureHasUntrackedDrawingVisual;
        public GpuTexture? LayerTexture;
    }

    private static bool IsAnimationProperty(string propertyName, string expected)
    {
        return string.Equals(propertyName, expected, StringComparison.OrdinalIgnoreCase);
    }
}

public class ContainerVisual : Visual
{
    internal const int SpatialRangeSize = 64;
    internal const int SpatialRangeShift = 6;
    internal const int SpatialBlockSize = 64;
    internal const int SpatialBlockShift = 6;
    internal const int SpatialHierarchyMinChildren = 128;

    private List<Visual>? _children;
    private readonly object _childrenLock = new();
    private int _topmostChildCount;
    internal bool _childSpatialHierarchyValid;
    internal Rect[]? _childSpatialRangeBounds;
    internal Rect[]? _childSpatialBlockBounds;
    internal int _childSpatialRangeCount;
    internal int _childSpatialBlockCount;

    internal void EnsureSpatialHierarchyStorage(
        int rangeCount,
        int blockCount,
        out Rect[] rangeBounds,
        out Rect[] blockBounds)
    {
        if (_childSpatialRangeBounds == null || _childSpatialRangeBounds.Length < rangeCount)
        {
            _childSpatialRangeBounds = new Rect[rangeCount];
        }
        if (_childSpatialBlockBounds == null || _childSpatialBlockBounds.Length < blockCount)
        {
            _childSpatialBlockBounds = new Rect[blockCount];
        }
        rangeBounds = _childSpatialRangeBounds;
        blockBounds = _childSpatialBlockBounds;
    }

    internal bool TryGetChildSpatialHierarchy(
        out Rect[] rangeBounds,
        out int rangeCount,
        out Rect[] blockBounds,
        out int blockCount)
    {
        if (!_childSpatialHierarchyValid &&
            _children is { Count: >= SpatialHierarchyMinChildren })
        {
            TryGetConservativeSubtreeLocalBounds(out _);
        }

        if (_childSpatialHierarchyValid &&
            _childSpatialRangeBounds != null &&
            _childSpatialBlockBounds != null &&
            _childSpatialRangeCount > 0 &&
            _childSpatialBlockCount > 0)
        {
            rangeBounds = _childSpatialRangeBounds;
            rangeCount = _childSpatialRangeCount;
            blockBounds = _childSpatialBlockBounds;
            blockCount = _childSpatialBlockCount;
            return true;
        }

        rangeBounds = Array.Empty<Rect>();
        rangeCount = 0;
        blockBounds = Array.Empty<Rect>();
        blockCount = 0;
        return false;
    }

    public IReadOnlyList<Visual> Children =>
        _children is null
            ? Array.Empty<Visual>()
            : _children;

    internal void NotifyChildParentSizeChanged(Vector2 parentSize)
    {
        if (_children is null)
            return;

        for (int index = 0; index < _children.Count; index++)
        {
            if (_children[index] is IParentSizeDependentVisual dependent)
                dependent.OnParentSizeChanged(parentSize);
        }
    }

    public void AddChild(Visual child)
    {
        ArgumentNullException.ThrowIfNull(child);
        ThrowIfWouldCreateCycle(child);
        if (child.Parent != null)
        {
            child.Parent.RemoveChild(child);
        }

        lock (_childrenLock)
        {
            child.Parent = this;
            var children = _children ??= new List<Visual>();
            children.Insert(
                children.Count - _topmostChildCount,
                child);
        }
        if (child is IParentSizeDependentVisual dependent)
            dependent.OnParentSizeChanged(Size);
        InvalidateTreeVersion();
        Invalidate();
        if (this is ILayoutNode layoutNode)
        {
            layoutNode.InvalidateMeasure();
        }
    }

    public void InsertChild(int index, Visual child)
    {
        ArgumentNullException.ThrowIfNull(child);
        ThrowIfWouldCreateCycle(child);
        if (child.Parent != null)
        {
            child.Parent.RemoveChild(child);
        }

        lock (_childrenLock)
        {
            child.Parent = this;
            var children = _children ??= new List<Visual>();
            int ordinaryCount = children.Count - _topmostChildCount;
            children.Insert(Math.Clamp(index, 0, ordinaryCount), child);
        }

        if (child is IParentSizeDependentVisual dependent)
            dependent.OnParentSizeChanged(Size);

        InvalidateTreeVersion();
        Invalidate();
        if (this is ILayoutNode layoutNode)
        {
            layoutNode.InvalidateMeasure();
        }
    }

    /// <summary>
    /// Adds a retained overlay after every ordinary child. Later ordinary
    /// insertions remain below the overlay without requiring per-frame
    /// reordering or remove/add churn.
    /// </summary>
    public void AddTopmostChild(Visual child)
    {
        ArgumentNullException.ThrowIfNull(child);
        ThrowIfWouldCreateCycle(child);
        if (child.Parent != null)
            child.Parent.RemoveChild(child);

        lock (_childrenLock)
        {
            child.Parent = this;
            (_children ??= new List<Visual>()).Add(child);
            _topmostChildCount++;
        }

        if (child is IParentSizeDependentVisual dependent)
            dependent.OnParentSizeChanged(Size);
        InvalidateTreeVersion();
        Invalidate();
        if (this is ILayoutNode layoutNode)
            layoutNode.InvalidateMeasure();
    }

    private void ThrowIfWouldCreateCycle(Visual child)
    {
        for (Visual? ancestor = this;
             ancestor != null;
             ancestor = ancestor.Parent)
        {
            if (ReferenceEquals(ancestor, child))
            {
                throw new InvalidOperationException(
                    "A visual cannot be added beneath itself or one of its descendants.");
            }
        }
    }

    public void RemoveChild(Visual child)
    {
        bool removed;
        lock (_childrenLock)
        {
            int index = _children?.IndexOf(child) ?? -1;
            removed = index >= 0;
            if (removed)
            {
                int topmostStart = _children!.Count - _topmostChildCount;
                if (index >= topmostStart)
                    _topmostChildCount--;
                _children.RemoveAt(index);
                child.Parent = null;
            }
        }
        if (removed)
        {
            InvalidateTreeVersion();
            Invalidate();
            if (this is ILayoutNode layoutNode)
            {
                layoutNode.InvalidateMeasure();
            }
        }
    }

    public void ClearChildren()
    {
        lock (_childrenLock)
        {
            if (_children != null)
            {
                for (var i = 0; i < _children.Count; i++)
                {
                    _children[i].Parent = null;
                }
                _children.Clear();
            }
            _topmostChildCount = 0;
        }
        InvalidateTreeVersion();
        Invalidate();
        if (this is ILayoutNode layoutNode)
        {
            layoutNode.InvalidateMeasure();
        }
    }

    public void BringChildToFront(Visual child)
    {
        ArgumentNullException.ThrowIfNull(child);
        bool reordered = false;
        lock (_childrenLock)
        {
            if (ReferenceEquals(child.Parent, this) &&
                _children is { Count: > 0 } children)
            {
                int index = children.IndexOf(child);
                int topmostStart = children.Count - _topmostChildCount;
                bool isTopmost = index >= topmostStart;
                int targetIndex = isTopmost
                    ? children.Count - 1
                    : topmostStart - 1;
                if (index != targetIndex)
                {
                    children.RemoveAt(index);
                    if (isTopmost)
                        children.Add(child);
                    else
                        children.Insert(children.Count - _topmostChildCount, child);
                    reordered = true;
                }
            }
        }

        if (reordered)
        {
            InvalidateTreeVersion();
            Invalidate();
        }
    }
}

public class DrawingVisual : Visual
{
    public DrawingContext Context { get; } = new();

    public override void OnRender(DrawingContext context)
    {
        context.Append(Context);
    }
}

public abstract class EffectBase
{
    /// <summary>
    /// Whether this effect preserves source geometry coordinates for input.
    /// This does not make its expanded raster bounds hittable or bypass clips.
    /// Custom effects must explicitly implement their input contract.
    /// </summary>
    public virtual bool PreservesSourceHitGeometry => false;

    private readonly object _ownersLock = new();
    private readonly List<WeakReference<Visual>> _owners = new();
    private long _changeVersion;

    public long ChangeVersion => _changeVersion;

    internal void AddOwner(Visual owner)
    {
        lock (_ownersLock)
        {
            for (var i = _owners.Count - 1; i >= 0; i--)
            {
                if (!_owners[i].TryGetTarget(out var existing))
                {
                    _owners.RemoveAt(i);
                    continue;
                }

                if (ReferenceEquals(existing, owner))
                {
                    return;
                }
            }

            _owners.Add(new WeakReference<Visual>(owner));
        }
    }

    internal void RemoveOwner(Visual owner)
    {
        lock (_ownersLock)
        {
            for (var i = _owners.Count - 1; i >= 0; i--)
            {
                if (!_owners[i].TryGetTarget(out var existing) || ReferenceEquals(existing, owner))
                {
                    _owners.RemoveAt(i);
                }
            }
        }
    }

    protected void Invalidate()
    {
        unchecked
        {
            _changeVersion++;
            if (_changeVersion < 0)
            {
                _changeVersion = 1;
            }
        }

        NotifyOwners();
    }

    internal virtual int GetRenderCacheKey()
    {
        return HashCode.Combine(GetType(), ChangeVersion);
    }

    private void NotifyOwners()
    {
        Visual[]? owners = null;
        var ownerCount = 0;

        try
        {
            lock (_ownersLock)
            {
                for (var i = _owners.Count - 1; i >= 0; i--)
                {
                    if (!_owners[i].TryGetTarget(out var owner))
                    {
                        _owners.RemoveAt(i);
                        continue;
                    }

                    if (owners == null)
                    {
                        owners = ArrayPool<Visual>.Shared.Rent(Math.Max(4, _owners.Count));
                    }
                    else if (ownerCount == owners.Length)
                    {
                        Visual[] expandedOwners = ArrayPool<Visual>.Shared.Rent(owners.Length * 2);
                        Array.Copy(owners, expandedOwners, ownerCount);
                        ArrayPool<Visual>.Shared.Return(owners, clearArray: true);
                        owners = expandedOwners;
                    }

                    owners[ownerCount++] = owner;
                }
            }

            for (var i = 0; i < ownerCount; i++)
            {
                owners![i].Invalidate();
            }
        }
        finally
        {
            if (owners != null)
            {
                ArrayPool<Visual>.Shared.Return(owners, clearArray: true);
            }
        }
    }
}

/// <summary>
/// Applies an affine 4x5 color transform to a visual after its subtree has
/// been rendered into an isolated premultiplied surface.
/// </summary>
public sealed class ColorMatrixEffect : EffectBase
{
    private ImageEffectColorMatrix _colorMatrix;

    public ColorMatrixEffect(ImageEffectColorMatrix colorMatrix)
    {
        _colorMatrix = colorMatrix;
    }

    public ImageEffectColorMatrix ColorMatrix
    {
        get => _colorMatrix;
        set
        {
            if (_colorMatrix.Red != value.Red ||
                _colorMatrix.Green != value.Green ||
                _colorMatrix.Blue != value.Blue ||
                _colorMatrix.Alpha != value.Alpha ||
                _colorMatrix.Offset != value.Offset)
            {
                _colorMatrix = value;
                Invalidate();
            }
        }
    }

    internal override int GetRenderCacheKey()
    {
        var hash = new HashCode();
        hash.Add(GetType());
        hash.Add(ChangeVersion);
        hash.Add(ColorMatrix.Red);
        hash.Add(ColorMatrix.Green);
        hash.Add(ColorMatrix.Blue);
        hash.Add(ColorMatrix.Alpha);
        hash.Add(ColorMatrix.Offset);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Composites an isolated visual subtree onto its destination with one blend
/// operation after the subtree has been rendered to a premultiplied surface.
/// </summary>
public sealed class BlendModeEffect : EffectBase
{
    private GpuBlendMode _blendMode;

    public BlendModeEffect(GpuBlendMode blendMode)
    {
        _blendMode = blendMode;
    }

    public GpuBlendMode BlendMode
    {
        get => _blendMode;
        set
        {
            if (_blendMode != value)
            {
                _blendMode = value;
                Invalidate();
            }
        }
    }

    internal override int GetRenderCacheKey()
    {
        return HashCode.Combine(GetType(), ChangeVersion, BlendMode);
    }
}

public sealed class WpfShaderEffect : EffectBase
{
    private float _padding;
    private ShaderEffectSourceCapture? _sourceCapture;
    private string? _failedShaderKey;
    private string? _failedShaderSourceKey;

    public WpfShaderEffect(WpfShaderEffectParams parameters)
    {
        Parameters = parameters ?? throw new ArgumentNullException(nameof(parameters));
    }

    public WpfShaderEffectParams Parameters { get; }

    /// <summary>
    /// Captures this source visual's opacity and opacity mask before evaluating
    /// the shader. Geometry clips still apply to the completed effect. Source
    /// adapters opt in explicitly; ordinary effects keep output-opacity ordering.
    /// </summary>
    public bool CaptureSourceVisualOpacity { get; init; }

    /// <summary>
    /// Explicit original source bounds and four-edge padding. Null retains the
    /// legacy scalar Padding and Visual.EffectContentBounds capture contract.
    /// </summary>
    public ShaderEffectSourceCapture? SourceCapture
    {
        get => _sourceCapture;
        set
        {
            if (_sourceCapture != value)
            {
                _sourceCapture = value;
                Invalidate();
            }
        }
    }

    public float Padding
    {
        get => _padding;
        set
        {
            if (_padding != value)
            {
                _padding = value;
                Invalidate();
            }
        }
    }

    public bool IsFailed => Parameters.IsFailed;

    public string? LastError => Parameters.LastError;

    internal void UpdateDrawParameters(WpfShaderEffectParams target, GpuTexture sourceTexture, Rect rect)
    {
        var currentShaderKey = Parameters.GetStableShaderKey();
        var currentShaderSourceKey = Parameters.GetStableShaderSourceKey();
        if (Parameters.IsFailed &&
            (!string.Equals(_failedShaderKey, currentShaderKey, StringComparison.Ordinal) ||
             !string.Equals(_failedShaderSourceKey, currentShaderSourceKey, StringComparison.Ordinal)))
        {
            Parameters.IsFailed = false;
            Parameters.LastError = null;
            _failedShaderKey = null;
            _failedShaderSourceKey = null;
        }

        if (target.IsFailed)
        {
            var targetShaderKey = target.GetStableShaderKey();
            var targetShaderSourceKey = target.GetStableShaderSourceKey();
            if (string.Equals(targetShaderKey, currentShaderKey, StringComparison.Ordinal) &&
                string.Equals(targetShaderSourceKey, currentShaderSourceKey, StringComparison.Ordinal))
            {
                Parameters.IsFailed = true;
                Parameters.LastError = target.LastError;
                _failedShaderKey = currentShaderKey;
                _failedShaderSourceKey = currentShaderSourceKey;
            }
            else
            {
                target.IsFailed = false;
                target.LastError = null;
            }
        }

        target.Texture = sourceTexture;
        target.Rect = rect;
        // Reused parameters must not retain a prior source-lattice UV subset
        // when this visual returns to the legacy full-texture route.
        target.TextureUvBounds = new Vector4(0, 0, 1, 1);
        target.OutputEdges = null;
        target.ShaderSource = Parameters.ShaderSource;
        target.ShaderKey = Parameters.ShaderKey;
        target.Constants = Parameters.Constants;
        target.Samplers = Parameters.Samplers;
        target.SamplingMode = Parameters.SamplingMode;
        target.SourceTextureRegisterIndex = Parameters.SourceTextureRegisterIndex;
        target.IsFailed = Parameters.IsFailed;
        target.LastError = Parameters.LastError;
        target.SourceTextureOverridesSampler = true;
    }

    internal override int GetRenderCacheKey()
    {
        var hash = new HashCode();
        hash.Add(GetType());
        hash.Add(ChangeVersion);
        hash.Add(Padding);
        hash.Add(SourceCapture);
        hash.Add(CaptureSourceVisualOpacity);
        Parameters.AddRenderCacheKey(ref hash);
        return hash.ToHashCode();
    }
}

/// <summary>
/// Selects the separable GPU kernel used by <see cref="BlurEffect"/>.
/// </summary>
public enum BlurKernelType
{
    Gaussian = 0,
    Box = 1
}

public class BlurEffect : EffectBase
{
    public override bool PreservesSourceHitGeometry => true;
    private float _blurRadius;
    private BlurKernelType _kernelType;

    public float BlurRadius
    {
        get => _blurRadius;
        set
        {
            if (_blurRadius != value)
            {
                _blurRadius = value;
                Invalidate();
            }
        }
    }

    /// <summary>
    /// Gets or sets the GPU blur kernel. Gaussian remains the default.
    /// </summary>
    public BlurKernelType KernelType
    {
        get => _kernelType;
        set
        {
            if (value is not BlurKernelType.Gaussian and
                not BlurKernelType.Box)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }
            if (_kernelType != value)
            {
                _kernelType = value;
                Invalidate();
            }
        }
    }

    public BlurEffect(float blurRadius = 5f)
    {
        BlurRadius = blurRadius;
    }
}

public class DropShadowEffect : EffectBase
{
    public override bool PreservesSourceHitGeometry => true;
    private float _blurRadiusX;
    private float _blurRadiusY;
    private Vector2 _offset;
    private Vector4 _color;
    private bool _drawSource = true;
    private Visual? _opacityMaskVisual;

    public float BlurRadius
    {
        get => MathF.Max(_blurRadiusX, _blurRadiusY);
        set
        {
            if (_blurRadiusX != value || _blurRadiusY != value)
            {
                _blurRadiusX = value;
                _blurRadiusY = value;
                Invalidate();
            }
        }
    }

    /// <summary>
    /// Gets or sets the horizontal Gaussian standard deviation. Setting
    /// <see cref="BlurRadius"/> assigns both axes for scalar compatibility.
    /// </summary>
    public float BlurRadiusX
    {
        get => _blurRadiusX;
        set
        {
            if (_blurRadiusX != value)
            {
                _blurRadiusX = value;
                Invalidate();
            }
        }
    }

    /// <summary>
    /// Gets or sets the vertical Gaussian standard deviation. Setting
    /// <see cref="BlurRadius"/> assigns both axes for scalar compatibility.
    /// </summary>
    public float BlurRadiusY
    {
        get => _blurRadiusY;
        set
        {
            if (_blurRadiusY != value)
            {
                _blurRadiusY = value;
                Invalidate();
            }
        }
    }

    public Vector2 Offset
    {
        get => _offset;
        set
        {
            if (_offset != value)
            {
                _offset = value;
                Invalidate();
            }
        }
    }

    public Vector4 Color
    {
        get => _color;
        set
        {
            if (_color != value)
            {
                _color = value;
                Invalidate();
            }
        }
    }

    /// <summary>
    /// Gets or sets whether the uneffected source is composited above the
    /// generated shadow. The default preserves conventional drop-shadow
    /// behavior; shadow-only filter contracts can disable it.
    /// </summary>
    public bool DrawSource
    {
        get => _drawSource;
        set
        {
            if (_drawSource != value)
            {
                _drawSource = value;
                Invalidate();
            }
        }
    }

    /// <summary>
    /// Gets or sets an optional retained visual whose alpha replaces the
    /// shadow source alpha. The original effect owner remains the color
    /// source composited above the generated shadow.
    /// </summary>
    public Visual? OpacityMaskVisual
    {
        get => _opacityMaskVisual;
        set
        {
            if (!ReferenceEquals(_opacityMaskVisual, value))
            {
                _opacityMaskVisual = value;
                Invalidate();
            }
        }
    }

    public DropShadowEffect(float blurRadius = 5f, Vector2 offset = default, Vector4 color = default)
    {
        BlurRadius = blurRadius;
        Offset = offset;
        Color = color == default ? new Vector4(0f, 0f, 0f, 0.5f) : color;
    }

    public DropShadowEffect(
        float blurRadiusX,
        float blurRadiusY,
        Vector2 offset = default,
        Vector4 color = default)
    {
        _blurRadiusX = blurRadiusX;
        _blurRadiusY = blurRadiusY;
        Offset = offset;
        Color = color == default ? new Vector4(0f, 0f, 0f, 0.5f) : color;
    }

    internal override int GetRenderCacheKey()
    {
        var hash = new HashCode();
        hash.Add(GetType());
        hash.Add(ChangeVersion);
        hash.Add(_opacityMaskVisual);
        hash.Add(_opacityMaskVisual?.ChangeVersion ?? 0L);
        hash.Add(_opacityMaskVisual?.TreeVersion ?? 0L);
        return hash.ToHashCode();
    }
}


public interface ILayoutNode
{
    void InvalidateMeasure();
}
