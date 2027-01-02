//! Persistent GPU-resident spatial index and compute hit-testing implementation.
//!
//! Combines a 30-bit Morton Karras binary LBVH, an adaptive dynamic CSR tiled spatial grid
//! (with unlimited per-cell entries and an overflow bucket for oversized entities), and a
//! 2-level TLAS for O(G) group transform refit without rebuilding entity BLAS trees.

use bytemuck::{Pod, Zeroable};

/// Canonical WGSL compute shader source for the persistent GPU-resident spatial index.
pub const SPATIAL_INDEX_WGSL: &str =
    include_str!("../../../ProGPU.Compute/Shaders/GpuSpatialIndex.wgsl");

/// Invalid node or index sentinel used across WGSL, C ABI, Rust, and C#.
pub const SPATIAL_INVALID_INDEX: u32 = u32::MAX;

/// Mask isolating the low 4-bit [`SpatialEntityKind`] inside [`SpatialEntity::kind_flags`].
pub const SPATIAL_ENTITY_KIND_MASK: u32 = 0x0000_000F;
/// Entity is hidden and excluded from spatial hit queries.
pub const SPATIAL_ENTITY_FLAG_HIDDEN: u32 = 1 << 4;
/// Entity is excluded from hit testing while remaining visible.
pub const SPATIAL_ENTITY_FLAG_NON_PICKABLE: u32 = 1 << 5;
/// Entity references analytic segments or curves via [`SpatialEntitySpan`].
pub const SPATIAL_ENTITY_FLAG_HAS_SEGMENTS: u32 = 1 << 6;
/// Entity lives in a TLAS group's local coordinate space.
pub const SPATIAL_ENTITY_FLAG_GROUP_LOCAL: u32 = 1 << 7;
/// Bit shift for caller-defined 24-bit category/layer filter bits in [`SpatialEntity::kind_flags`].
pub const SPATIAL_ENTITY_CATEGORY_SHIFT: u32 = 8;

/// BVH node flag marking a leaf node.
pub const SPATIAL_BVH_FLAG_LEAF: u32 = 1 << 0;
/// BVH node flag marking an active/valid node.
pub const SPATIAL_BVH_FLAG_VALID: u32 = 1 << 1;

/// TLAS group flag hiding the group from spatial queries.
pub const SPATIAL_GROUP_FLAG_HIDDEN: u32 = 1 << 0;
/// TLAS group flag disabling hit testing for the group.
pub const SPATIAL_GROUP_FLAG_NON_PICKABLE: u32 = 1 << 1;
/// TLAS group flag indicating an active group instance.
pub const SPATIAL_GROUP_FLAG_ACTIVE: u32 = 1 << 2;

/// Entity geometric classification stored in the low 4 bits of [`SpatialEntity::kind_flags`].
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum SpatialEntityKind {
    /// Axis-aligned bounding box entity.
    #[default]
    Aabb = 0,
    /// Filled rectangular UI or CAD entity.
    Rect = 1,
    /// Ellipse or circle inscribed in the entity AABB.
    Ellipse = 2,
    /// Analytic line segment referenced in the segment buffer.
    Line = 3,
    /// Multi-segment polyline referenced in the segment buffer.
    Polyline = 4,
    /// Cubic Bezier curve or wire referenced in the segment buffer.
    CubicBezier = 5,
    /// Elliptical or circular arc referenced in the segment buffer.
    Arc = 6,
    /// Point or port snap target.
    Point = 7,
}

/// Analytic segment or curve primitive kind stored in [`SpatialSegment::segment_kind`].
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum SpatialSegmentKind {
    /// Straight line segment from `p0` to `p1`.
    #[default]
    Line = 0,
    /// Quadratic Bezier curve with control points `p0`, `p1`, `p2`.
    QuadraticBezier = 1,
    /// Cubic Bezier curve with control points `p0`, `p1`, `p2`, `p3`.
    CubicBezier = 2,
    /// Circular/elliptical arc (`p0` = center, `p1` = radii, `p2` = start/sweep rad, `p3.x` = rot).
    Arc = 3,
}

/// Marquee selection mode matching CAD and node-graph interaction conventions.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum SpatialMarqueeMode {
    /// Window selection: entity must lie completely inside the marquee region.
    #[default]
    Window = 0,
    /// Crossing selection: entity intersects, touches, or lies inside the marquee region.
    Crossing = 1,
}

/// Geometric shape of a marquee selection query.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum SpatialMarqueeShape {
    /// Axis-aligned rectangular marquee.
    #[default]
    Rect = 0,
    /// Ellipse inscribed within the marquee rectangle bounds.
    Ellipse = 1,
}

/// Row-vector 2x3 2D affine transform matching `progpu_native_affine_2d` and `Matrix3x2`.
///
/// Transforms `(x, y)` to `(x * m11 + y * m21 + m31, x * m12 + y * m22 + m32)`.
#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Pod, Zeroable)]
pub struct SpatialAffine2D {
    /// Row 1, column 1.
    pub m11: f32,
    /// Row 1, column 2.
    pub m12: f32,
    /// Row 2, column 1.
    pub m21: f32,
    /// Row 2, column 2.
    pub m22: f32,
    /// Translation X.
    pub m31: f32,
    /// Translation Y.
    pub m32: f32,
}

impl Default for SpatialAffine2D {
    fn default() -> Self {
        Self::IDENTITY
    }
}

impl SpatialAffine2D {
    /// Identity 2D affine transform.
    pub const IDENTITY: Self = Self {
        m11: 1.0,
        m12: 0.0,
        m21: 0.0,
        m22: 1.0,
        m31: 0.0,
        m32: 0.0,
    };

    /// Creates a translation affine transform.
    pub const fn translation(tx: f32, ty: f32) -> Self {
        Self {
            m11: 1.0,
            m12: 0.0,
            m21: 0.0,
            m22: 1.0,
            m31: tx,
            m32: ty,
        }
    }

    /// Creates a scale + translation affine transform (`x' = x * sx + tx, y' = y * sy + ty`).
    pub const fn scale_translate(sx: f32, sy: f32, tx: f32, ty: f32) -> Self {
        Self {
            m11: sx,
            m12: 0.0,
            m21: 0.0,
            m22: sy,
            m31: tx,
            m32: ty,
        }
    }

    /// Transforms a 2D point by this row-vector affine matrix.
    #[inline]
    pub fn transform_point(self, pt: [f32; 2]) -> [f32; 2] {
        [
            pt[0] * self.m11 + pt[1] * self.m21 + self.m31,
            pt[0] * self.m12 + pt[1] * self.m22 + self.m32,
        ]
    }

    /// Composes `other(self(pt))` for row-vector affine matrices.
    #[inline]
    pub fn compose(self, other: Self) -> Self {
        Self {
            m11: self.m11 * other.m11 + self.m12 * other.m21,
            m12: self.m11 * other.m12 + self.m12 * other.m22,
            m21: self.m21 * other.m11 + self.m22 * other.m21,
            m22: self.m21 * other.m12 + self.m22 * other.m22,
            m31: self.m31 * other.m11 + self.m32 * other.m21 + other.m31,
            m32: self.m31 * other.m12 + self.m32 * other.m22 + other.m32,
        }
    }

    /// Inverts this affine transform, returning `None` if singular or non-finite.
    pub fn invert(self) -> Option<Self> {
        if !self.is_finite() {
            return None;
        }
        let det =
            f64::from(self.m11) * f64::from(self.m22) - f64::from(self.m12) * f64::from(self.m21);
        if !det.is_finite() || det.abs() < 1e-12 {
            return None;
        }
        let inv = 1.0 / det;
        let out = Self {
            m11: (f64::from(self.m22) * inv) as f32,
            m12: (-f64::from(self.m12) * inv) as f32,
            m21: (-f64::from(self.m21) * inv) as f32,
            m22: (f64::from(self.m11) * inv) as f32,
            m31: ((f64::from(self.m21) * f64::from(self.m32)
                - f64::from(self.m31) * f64::from(self.m22))
                * inv) as f32,
            m32: ((f64::from(self.m31) * f64::from(self.m12)
                - f64::from(self.m11) * f64::from(self.m32))
                * inv) as f32,
        };
        if out.is_finite() { Some(out) } else { None }
    }

    /// Returns true if all matrix entries are finite.
    #[inline]
    pub fn is_finite(self) -> bool {
        self.m11.is_finite()
            && self.m12.is_finite()
            && self.m21.is_finite()
            && self.m22.is_finite()
            && self.m31.is_finite()
            && self.m32.is_finite()
    }

    /// Exact largest singular value (spectral norm) of the 2x2 linear part.
    #[inline]
    pub fn max_scale(self) -> f32 {
        let frob2 =
            self.m11 * self.m11 + self.m12 * self.m12 + self.m21 * self.m21 + self.m22 * self.m22;
        let det = self.m11 * self.m22 - self.m12 * self.m21;
        let disc = (frob2 * frob2 - 4.0 * det * det).max(0.0);
        (0.5 * (frob2 + disc.sqrt())).max(0.0).sqrt().max(1e-6)
    }

    /// Transforms an axis-aligned rectangle into its enclosing AABB under this transform.
    pub fn transform_bounds(self, min: [f32; 2], max: [f32; 2]) -> ([f32; 2], [f32; 2]) {
        let c0 = self.transform_point([min[0], min[1]]);
        let c1 = self.transform_point([max[0], min[1]]);
        let c2 = self.transform_point([max[0], max[1]]);
        let c3 = self.transform_point([min[0], max[1]]);
        (
            [
                c0[0].min(c1[0]).min(c2[0]).min(c3[0]),
                c0[1].min(c1[1]).min(c2[1]).min(c3[1]),
            ],
            [
                c0[0].max(c1[0]).max(c2[0]).max(c3[0]),
                c0[1].max(c1[1]).max(c2[1]).max(c3[1]),
            ],
        )
    }
}

/// Compact 32-byte spatial entity record shared identically with WGSL and the C ABI.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SpatialEntity {
    /// Minimum X coordinate of entity bounds.
    pub min_x: f32,
    /// Minimum Y coordinate of entity bounds.
    pub min_y: f32,
    /// Maximum X coordinate of entity bounds.
    pub max_x: f32,
    /// Maximum Y coordinate of entity bounds.
    pub max_y: f32,
    /// Stable caller/scene/CAD entity identifier.
    pub entity_id: u32,
    /// Owning group, layer, or container identifier.
    pub owner_id: u32,
    /// Painter/stacking order (higher values win ties as topmost).
    pub z_order: u32,
    /// Low 4 bits = [`SpatialEntityKind`], bits 4..7 = flags, bits 8..31 = category filter mask.
    pub kind_flags: u32,
}

impl SpatialEntity {
    /// Constructs a visible, pickable spatial entity with normalized bounds.
    pub fn new(
        min: [f32; 2],
        max: [f32; 2],
        entity_id: u32,
        owner_id: u32,
        z_order: u32,
        kind: SpatialEntityKind,
        flags: u32,
    ) -> Self {
        Self {
            min_x: min[0].min(max[0]),
            min_y: min[1].min(max[1]),
            max_x: min[0].max(max[0]),
            max_y: min[1].max(max[1]),
            entity_id,
            owner_id,
            z_order,
            kind_flags: (kind as u32 & SPATIAL_ENTITY_KIND_MASK)
                | (flags & !SPATIAL_ENTITY_KIND_MASK),
        }
    }
}

/// Optional 16-byte span linking an entity to analytic segments/curves and a TLAS group.
#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Pod, Zeroable)]
pub struct SpatialEntitySpan {
    /// First index in the segment array.
    pub first_segment: u32,
    /// Number of segments owned by this entity.
    pub segment_count: u32,
    /// TLAS group index (`SPATIAL_INVALID_INDEX` if world-space).
    pub group_index: u32,
    /// Stroke/wire half-width for analytic distance & marquee intersection.
    pub stroke_half_width: f32,
}

impl Default for SpatialEntitySpan {
    fn default() -> Self {
        Self {
            first_segment: 0,
            segment_count: 0,
            group_index: SPATIAL_INVALID_INDEX,
            stroke_half_width: 0.0,
        }
    }
}

/// 48-byte analytic segment or curve primitive (line, quadratic/cubic Bezier, arc).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SpatialSegment {
    /// Start point X (or arc center X).
    pub p0_x: f32,
    /// Start point Y (or arc center Y).
    pub p0_y: f32,
    /// End point / control point 1 X (or arc radius X).
    pub p1_x: f32,
    /// End point / control point 1 Y (or arc radius Y).
    pub p1_y: f32,
    /// Control point 2 X (or arc start angle in radians).
    pub p2_x: f32,
    /// Control point 2 Y (or arc sweep angle in radians).
    pub p2_y: f32,
    /// Control point 3 X (or arc rotation in radians).
    pub p3_x: f32,
    /// Control point 3 Y (reserved for arcs).
    pub p3_y: f32,
    /// Primitive kind ([`SpatialSegmentKind`]).
    pub segment_kind: u32,
    /// Owning entity index in the entity table.
    pub entity_index: u32,
    /// Segment stroke half-width.
    pub half_width: f32,
    /// Segment flags.
    pub flags: u32,
}

impl SpatialSegment {
    /// Creates an analytic straight line segment.
    pub fn line(p0: [f32; 2], p1: [f32; 2], entity_index: u32, half_width: f32) -> Self {
        Self {
            p0_x: p0[0],
            p0_y: p0[1],
            p1_x: p1[0],
            p1_y: p1[1],
            segment_kind: SpatialSegmentKind::Line as u32,
            entity_index,
            half_width,
            ..Default::default()
        }
    }

    /// Creates an analytic cubic Bezier wire/curve segment.
    pub fn cubic_bezier(
        p0: [f32; 2],
        p1: [f32; 2],
        p2: [f32; 2],
        p3: [f32; 2],
        entity_index: u32,
        half_width: f32,
    ) -> Self {
        Self {
            p0_x: p0[0],
            p0_y: p0[1],
            p1_x: p1[0],
            p1_y: p1[1],
            p2_x: p2[0],
            p2_y: p2[1],
            p3_x: p3[0],
            p3_y: p3[1],
            segment_kind: SpatialSegmentKind::CubicBezier as u32,
            entity_index,
            half_width,
            flags: 0,
        }
    }

    /// Creates an analytic circular or elliptical arc segment.
    pub fn arc(
        center: [f32; 2],
        radii: [f32; 2],
        start_rad: f32,
        sweep_rad: f32,
        rotation_rad: f32,
        entity_index: u32,
        half_width: f32,
    ) -> Self {
        Self {
            p0_x: center[0],
            p0_y: center[1],
            p1_x: radii[0],
            p1_y: radii[1],
            p2_x: start_rad,
            p2_y: sweep_rad,
            p3_x: rotation_rad,
            p3_y: 0.0,
            segment_kind: SpatialSegmentKind::Arc as u32,
            entity_index,
            half_width,
            flags: 0,
        }
    }
}

/// 32-byte binary LBVH node matching `GpuSpatialIndex.wgsl` and the C ABI.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SpatialBvhNode {
    /// Minimum X of node AABB.
    pub min_x: f32,
    /// Minimum Y of node AABB.
    pub min_y: f32,
    /// Maximum X of node AABB.
    pub max_x: f32,
    /// Maximum Y of node AABB.
    pub max_y: f32,
    /// Internal: left child node index; leaf: first index into sorted entity table.
    pub left_or_first: u32,
    /// Internal: right child node index; leaf: entity count.
    pub right_or_count: u32,
    /// Parent node index (`SPATIAL_INVALID_INDEX` for root).
    pub parent: u32,
    /// Node flags (`SPATIAL_BVH_FLAG_LEAF` / `SPATIAL_BVH_FLAG_VALID`).
    pub flags: u32,
}

/// 64-byte 2-level TLAS group instance matching `GpuSpatialIndex.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SpatialGroupInstance {
    /// Inverse affine transform `m11` (world -> local).
    pub inv_m11: f32,
    /// Inverse affine transform `m12` (world -> local).
    pub inv_m12: f32,
    /// Inverse affine transform `m21` (world -> local).
    pub inv_m21: f32,
    /// Inverse affine transform `m22` (world -> local).
    pub inv_m22: f32,
    /// Inverse affine transform `m31` (world -> local).
    pub inv_m31: f32,
    /// Inverse affine transform `m32` (world -> local).
    pub inv_m32: f32,
    /// Transformed world-space AABB min X.
    pub world_min_x: f32,
    /// Transformed world-space AABB min Y.
    pub world_min_y: f32,
    /// Transformed world-space AABB max X.
    pub world_max_x: f32,
    /// Transformed world-space AABB max Y.
    pub world_max_y: f32,
    /// Root node index of this group's BLAS inside the shared BVH node buffer.
    pub blas_root: u32,
    /// Number of nodes belonging to this group's BLAS.
    pub blas_node_count: u32,
    /// Owner identifier for the group.
    pub owner_id: u32,
    /// Group stacking order.
    pub z_order: u32,
    /// Group flags (`SPATIAL_GROUP_FLAG_*`).
    pub flags: u32,
    /// Stable group identifier.
    pub group_id: u32,
}

/// 32-byte spatial query output record.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SpatialHitResult {
    /// Non-zero when a hit or snap was found.
    pub hit: u32,
    /// Matched entity's stable caller ID.
    pub entity_id: u32,
    /// Matched entity's owner/layer ID.
    pub owner_id: u32,
    /// Index in the uploaded entity table (`SPATIAL_INVALID_INDEX` on miss).
    pub entity_index: u32,
    /// Effective stacking order of the hit.
    pub z_order: u32,
    /// Exact Euclidean distance in world units from query point to closest geometry point.
    pub distance: f32,
    /// Closest/hit point X in world space.
    pub hit_x: f32,
    /// Closest/hit point Y in world space.
    pub hit_y: f32,
}

impl SpatialHitResult {
    /// Canonical miss result.
    pub const MISS: Self = Self {
        hit: 0,
        entity_id: 0,
        owner_id: 0,
        entity_index: SPATIAL_INVALID_INDEX,
        z_order: 0,
        distance: f32::MAX,
        hit_x: 0.0,
        hit_y: 0.0,
    };

    /// Returns true if this result represents a valid hit.
    #[inline]
    pub fn is_hit(self) -> bool {
        self.hit != 0
    }
}

/// Parameters for a point-pick or hover query.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct SpatialPointQuery {
    /// Query X coordinate (screen/viewport space if `inv_camera` is set, else world space).
    pub x: f32,
    /// Query Y coordinate.
    pub y: f32,
    /// Pick tolerance radius (in query space; scaled by `inv_camera` when present).
    pub pick_tolerance: f32,
    /// Optional category filter bitmask (`0` = accept all visible pickable entities).
    pub filter_mask: u32,
    /// Optional camera inverse affine transform so panning/zooming never rebuilds the index.
    pub inv_camera: Option<SpatialAffine2D>,
}

/// Parameters for a marquee selection query.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct SpatialMarqueeQuery {
    /// Marquee lower corner in query space.
    pub min: [f32; 2],
    /// Marquee upper corner in query space.
    pub max: [f32; 2],
    /// Window (`FullyInside`) vs Crossing (`Intersects`) selection semantics.
    pub mode: SpatialMarqueeMode,
    /// Rectangular or elliptical marquee region.
    pub shape: SpatialMarqueeShape,
    /// Optional category filter bitmask (`0` = accept all visible pickable entities).
    pub filter_mask: u32,
    /// Optional camera inverse affine transform.
    pub inv_camera: Option<SpatialAffine2D>,
}

/// Parameters for a nearest-entity radius snap query.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct SpatialRadiusQuery {
    /// Query center X in query space.
    pub x: f32,
    /// Query center Y in query space.
    pub y: f32,
    /// Maximum snap radius in query space.
    pub radius: f32,
    /// Optional category filter bitmask (`0` = accept all visible pickable entities).
    pub filter_mask: u32,
    /// Optional camera inverse affine transform.
    pub inv_camera: Option<SpatialAffine2D>,
}

/// Descriptor for upserting a 2-level TLAS group instance.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct SpatialGroupTlasDesc {
    /// Stable group identifier.
    pub group_id: u32,
    /// Owner identifier.
    pub owner_id: u32,
    /// Group stacking Z-order.
    pub z_order: u32,
    /// Group visibility/pickability flags (`SPATIAL_GROUP_FLAG_*`).
    pub flags: u32,
    /// First entity index owned by this group in the entity array.
    pub first_entity: u32,
    /// Number of contiguous entities owned by this group.
    pub entity_count: u32,
    /// Group local-to-world 2D affine transform.
    pub world_transform: SpatialAffine2D,
}

/// Runtime telemetry and generation counters for a [`SpatialIndex`].
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct SpatialIndexStats {
    /// Total uploaded entities.
    pub entity_count: u32,
    /// Total uploaded analytic segments/curves.
    pub segment_count: u32,
    /// Total LBVH nodes across world BLAS and group BLASes.
    pub bvh_node_count: u32,
    /// Active TLAS group count.
    pub group_count: u32,
    /// Adaptive tiled grid width in cells.
    pub grid_width: u32,
    /// Adaptive tiled grid height in cells.
    pub grid_height: u32,
    /// Total CSR tiled grid entity references.
    pub grid_entry_count: u32,
    /// Count of oversized entities placed in the CSR overflow bucket.
    pub grid_overflow_count: u32,
    /// Incremented whenever the LBVH BLAS is built or refit.
    pub blas_generation: u64,
    /// Incremented whenever any TLAS group transform is updated.
    pub tlas_generation: u64,
    /// True when backed by live GPU compute pipelines that execute queries on GPU.
    pub uses_gpu_backend: bool,
    /// World-space scene minimum corner.
    pub scene_min: [f32; 2],
    /// World-space scene maximum corner.
    pub scene_max: [f32; 2],
}

// Compile-time ABI layout verification matching WGSL & C ABI.
const _: () = assert!(size_of::<SpatialAffine2D>() == 24);
const _: () = assert!(size_of::<SpatialEntity>() == 32);
const _: () = assert!(size_of::<SpatialEntitySpan>() == 16);
const _: () = assert!(size_of::<SpatialSegment>() == 48);
const _: () = assert!(size_of::<SpatialBvhNode>() == 32);
const _: () = assert!(size_of::<SpatialGroupInstance>() == 64);
const _: () = assert!(size_of::<SpatialHitResult>() == 32);

#[cfg_attr(not(feature = "gpu"), allow(dead_code))]
#[derive(Clone, Copy, Debug)]
struct RefitLevelRange {
    start: u32,
    count: u32,
}

#[derive(Clone, Debug)]
struct GroupRecord {
    desc: SpatialGroupTlasDesc,
    instance: SpatialGroupInstance,
    fwd_transform: SpatialAffine2D,
    local_min: [f32; 2],
    local_max: [f32; 2],
    has_local_bounds: bool,
    blas_built: bool,
}

#[derive(Clone, Copy)]
struct MarqueeContext {
    qmin: [f32; 2],
    qmax: [f32; 2],
    rmin: [f32; 2],
    rmax: [f32; 2],
    q0: [f32; 2],
    q1: [f32; 2],
    q2: [f32; 2],
    q3: [f32; 2],
    fwd_cam: SpatialAffine2D,
    fwd_cam_max_scale: f32,
    rotated_cam: bool,
    mode: SpatialMarqueeMode,
    shape: SpatialMarqueeShape,
}

#[derive(Clone, Copy)]
struct PointEvalContext {
    world_pt: [f32; 2],
    world_tol: f32,
    prefer_inside: bool,
    to_world: Option<SpatialAffine2D>,
}

/// Persistent world-space spatial index combining a Karras LBVH, dynamic CSR tiled grid,
/// and 2-level TLAS for sub-millisecond picking, hover batching, marquee, and snap queries.
#[derive(Clone, Debug, Default)]
pub struct SpatialIndex {
    entities: Vec<SpatialEntity>,
    spans: Vec<SpatialEntitySpan>,
    segments: Vec<SpatialSegment>,
    bvh_nodes: Vec<SpatialBvhNode>,
    sorted_entity_indices: Vec<u32>,
    world_blas_root: u32,
    world_entity_indices: Vec<u32>,
    groups: Vec<GroupRecord>,
    refit_level_nodes: Vec<u32>,
    refit_leaf_count: u32,
    refit_internal_levels: Vec<RefitLevelRange>,
    grid_width: u32,
    grid_height: u32,
    max_cells_per_entity: u32,
    max_grid_dimension: u32,
    grid_cell_offsets: Vec<u32>,
    grid_cell_entries: Vec<u32>,
    grid_overflow_count: u32,
    grid_min: [f32; 2],
    grid_max: [f32; 2],
    scene_min: [f32; 2],
    scene_max: [f32; 2],
    blas_generation: u64,
    tlas_generation: u64,
    has_built_blas: bool,
    topology_dirty: bool,
    bounds_dirty: bool,
}

impl SpatialIndex {
    /// Creates an empty persistent spatial index with adaptive grid defaults.
    pub fn new() -> Self {
        Self {
            world_blas_root: SPATIAL_INVALID_INDEX,
            max_cells_per_entity: 64,
            max_grid_dimension: 256,
            topology_dirty: true,
            ..Default::default()
        }
    }

    /// Validates and atomically uploads compact entity AABBs plus optional analytic span/segment tables.
    ///
    /// Returns `Err` without mutating internal state if any bound, span, or segment is non-finite or out of range.
    pub fn try_upload_entities(
        &mut self,
        entities: &[SpatialEntity],
        spans: &[SpatialEntitySpan],
        segments: &[SpatialSegment],
    ) -> Result<(), &'static str> {
        let mut staged_entities = Vec::with_capacity(entities.len());
        for &e in entities {
            if !e.min_x.is_finite()
                || !e.min_y.is_finite()
                || !e.max_x.is_finite()
                || !e.max_y.is_finite()
            {
                return Err("entity bounds must be finite");
            }
            let mut normalized = e;
            if normalized.min_x > normalized.max_x {
                std::mem::swap(&mut normalized.min_x, &mut normalized.max_x);
            }
            if normalized.min_y > normalized.max_y {
                std::mem::swap(&mut normalized.min_y, &mut normalized.max_y);
            }
            staged_entities.push(normalized);
        }

        let seg_len = segments.len() as u32;
        let mut staged_spans = Vec::with_capacity(spans.len());
        for &s in spans {
            if !s.stroke_half_width.is_finite() || s.stroke_half_width < 0.0 {
                return Err("entity span stroke_half_width must be finite and non-negative");
            }
            if s.segment_count > 0
                && (s.first_segment > seg_len || s.segment_count > seg_len - s.first_segment)
            {
                return Err("entity span segment range exceeds segment buffer length");
            }
            staged_spans.push(s);
        }

        for &seg in segments {
            if seg.segment_kind > SpatialSegmentKind::Arc as u32
                || !seg.half_width.is_finite()
                || seg.half_width < 0.0
                || !seg.p0_x.is_finite()
                || !seg.p0_y.is_finite()
                || !seg.p1_x.is_finite()
                || !seg.p1_y.is_finite()
                || !seg.p2_x.is_finite()
                || !seg.p2_y.is_finite()
                || !seg.p3_x.is_finite()
                || !seg.p3_y.is_finite()
            {
                return Err("segment fields must be valid and finite");
            }
        }

        let mut same_topology = self.has_built_blas
            && !self.topology_dirty
            && staged_entities.len() == self.entities.len();
        if same_topology {
            for (old_e, new_e) in self.entities.iter().zip(staged_entities.iter()) {
                if (old_e.kind_flags & SPATIAL_ENTITY_FLAG_GROUP_LOCAL)
                    != (new_e.kind_flags & SPATIAL_ENTITY_FLAG_GROUP_LOCAL)
                {
                    same_topology = false;
                    break;
                }
            }
        }

        if same_topology && !self.groups.is_empty() {
            for (gidx, grp) in self.groups.iter().enumerate() {
                let start = grp.desc.first_entity as usize;
                let end = start
                    .saturating_add(grp.desc.entity_count as usize)
                    .min(staged_entities.len());
                for eidx in start..end {
                    if eidx < staged_spans.len() {
                        staged_spans[eidx].group_index = gidx as u32;
                    }
                }
            }
        }

        self.entities = staged_entities;
        self.spans = staged_spans;
        self.segments = segments.to_vec();
        self.bounds_dirty = true;
        if !same_topology {
            self.topology_dirty = true;
            self.clear_built_acceleration();
        }
        Ok(())
    }

    /// Uploads compact entity AABBs and optional analytic span/segment tables atomically.
    ///
    /// Returns `true` on success or `false` (leaving prior state intact) if any input is invalid.
    pub fn upload_entities(
        &mut self,
        entities: &[SpatialEntity],
        spans: &[SpatialEntitySpan],
        segments: &[SpatialSegment],
    ) -> bool {
        self.try_upload_entities(entities, spans, segments).is_ok()
    }

    /// Inserts or updates a 2-level TLAS group instance.
    ///
    /// When the group's BLAS is already built and its entity range is unchanged, this performs
    /// an O(1) transform and world-AABB refit without rebuilding the entity BLAS or incrementing
    /// [`SpatialIndexStats::blas_generation`].
    pub fn upsert_group_tlas(&mut self, desc: SpatialGroupTlasDesc) -> Option<usize> {
        let inv = desc.world_transform.invert()?;
        if let Some((idx, existing)) = self
            .groups
            .iter_mut()
            .enumerate()
            .find(|(_, g)| g.desc.group_id == desc.group_id)
        {
            let range_changed = existing.desc.first_entity != desc.first_entity
                || existing.desc.entity_count != desc.entity_count;
            existing.desc = desc;
            existing.fwd_transform = desc.world_transform;
            existing.instance.inv_m11 = inv.m11;
            existing.instance.inv_m12 = inv.m12;
            existing.instance.inv_m21 = inv.m21;
            existing.instance.inv_m22 = inv.m22;
            existing.instance.inv_m31 = inv.m31;
            existing.instance.inv_m32 = inv.m32;
            existing.instance.owner_id = desc.owner_id;
            existing.instance.z_order = desc.z_order;
            existing.instance.flags = desc.flags | SPATIAL_GROUP_FLAG_ACTIVE;
            if range_changed {
                existing.blas_built = false;
                existing.has_local_bounds = false;
                existing.instance.blas_root = SPATIAL_INVALID_INDEX;
                existing.instance.blas_node_count = 0;
                self.topology_dirty = true;
            }
            if existing.has_local_bounds {
                let (wmin, wmax) = desc
                    .world_transform
                    .transform_bounds(existing.local_min, existing.local_max);
                existing.instance.world_min_x = wmin[0];
                existing.instance.world_min_y = wmin[1];
                existing.instance.world_max_x = wmax[0];
                existing.instance.world_max_y = wmax[1];
            }
            self.recompute_scene_bounds();
            self.tlas_generation = self.tlas_generation.saturating_add(1);
            return Some(idx);
        }

        let instance = SpatialGroupInstance {
            inv_m11: inv.m11,
            inv_m12: inv.m12,
            inv_m21: inv.m21,
            inv_m22: inv.m22,
            inv_m31: inv.m31,
            inv_m32: inv.m32,
            world_min_x: 0.0,
            world_min_y: 0.0,
            world_max_x: 0.0,
            world_max_y: 0.0,
            blas_root: SPATIAL_INVALID_INDEX,
            blas_node_count: 0,
            owner_id: desc.owner_id,
            z_order: desc.z_order,
            flags: desc.flags | SPATIAL_GROUP_FLAG_ACTIVE,
            group_id: desc.group_id,
        };
        self.groups.push(GroupRecord {
            desc,
            instance,
            fwd_transform: desc.world_transform,
            local_min: [0.0, 0.0],
            local_max: [0.0, 0.0],
            has_local_bounds: false,
            blas_built: false,
        });
        self.topology_dirty = true;
        self.recompute_scene_bounds();
        self.tlas_generation = self.tlas_generation.saturating_add(1);
        Some(self.groups.len() - 1)
    }

    /// Removes a retained TLAS group by `group_id`. Returns `true` if a group was removed.
    pub fn remove_group_tlas(&mut self, group_id: u32) -> bool {
        let Some(pos) = self.groups.iter().position(|g| g.desc.group_id == group_id) else {
            return false;
        };
        self.groups.remove(pos);
        let removed_idx = pos as u32;
        for span in &mut self.spans {
            if span.group_index == removed_idx {
                span.group_index = SPATIAL_INVALID_INDEX;
            } else if span.group_index != SPATIAL_INVALID_INDEX && span.group_index > removed_idx {
                span.group_index -= 1;
            }
        }
        self.topology_dirty = true;
        self.recompute_scene_bounds();
        self.tlas_generation = self.tlas_generation.saturating_add(1);
        true
    }

    /// Removes all retained TLAS groups so shrinking group lists leave no ghost groups.
    pub fn clear_groups(&mut self) {
        if self.groups.is_empty() {
            return;
        }
        self.groups.clear();
        for span in &mut self.spans {
            span.group_index = SPATIAL_INVALID_INDEX;
        }
        self.topology_dirty = true;
        self.recompute_scene_bounds();
        self.tlas_generation = self.tlas_generation.saturating_add(1);
    }

    /// Builds or incrementally refits the Karras LBVH and optional dynamic CSR tiled grid.
    pub fn build_or_refit(&mut self, refit_only: bool, enable_tiled_grid: bool) {
        if self.entities.is_empty() {
            self.clear_built_acceleration();
            self.has_built_blas = true;
            self.topology_dirty = false;
            self.bounds_dirty = false;
            self.blas_generation = self.blas_generation.saturating_add(1);
            return;
        }

        if refit_only
            && self.has_built_blas
            && !self.topology_dirty
            && !self.bvh_nodes.is_empty()
            && self.groups.iter().all(|g| g.blas_built)
        {
            self.refit_existing_bvh();
            self.refresh_group_world_bounds();
            self.recompute_scene_bounds();
            if enable_tiled_grid {
                self.build_tiled_csr_grid();
            } else {
                self.clear_tiled_grid();
            }
            self.bounds_dirty = false;
            self.blas_generation = self.blas_generation.saturating_add(1);
            return;
        }

        // Full Karras LBVH build for world-space entities and each TLAS group's BLAS.
        self.bvh_nodes.clear();
        self.sorted_entity_indices.clear();
        self.world_entity_indices.clear();

        let mut in_group = vec![false; self.entities.len()];
        for (gidx, grp) in self.groups.iter().enumerate() {
            let start = grp.desc.first_entity as usize;
            let end = start
                .saturating_add(grp.desc.entity_count as usize)
                .min(self.entities.len());
            for (eidx, flag) in in_group.iter_mut().enumerate().take(end).skip(start) {
                *flag = true;
                if eidx < self.spans.len() {
                    self.spans[eidx].group_index = gidx as u32;
                }
            }
        }
        for (eidx, entity) in self.entities.iter().enumerate() {
            if !in_group[eidx] && (entity.kind_flags & SPATIAL_ENTITY_FLAG_GROUP_LOCAL) == 0 {
                self.world_entity_indices.push(eidx as u32);
            }
        }

        let world_indices = self.world_entity_indices.clone();
        let (world_root, _) = self.build_lbvh_for_subset(&world_indices);
        self.world_blas_root = world_root;

        for gidx in 0..self.groups.len() {
            let first = self.groups[gidx].desc.first_entity as usize;
            let count = self.groups[gidx].desc.entity_count as usize;
            let end = first.saturating_add(count).min(self.entities.len());
            let subset: Vec<u32> = (first..end).map(|i| i as u32).collect();
            let (root, node_count) = self.build_lbvh_for_subset(&subset);
            let grp = &mut self.groups[gidx];
            grp.instance.blas_root = root;
            grp.instance.blas_node_count = node_count;
            grp.blas_built = true;
            if root != SPATIAL_INVALID_INDEX {
                let rn = self.bvh_nodes[root as usize];
                grp.local_min = [rn.min_x, rn.min_y];
                grp.local_max = [rn.max_x, rn.max_y];
                grp.has_local_bounds = true;
                let (wmin, wmax) = grp
                    .fwd_transform
                    .transform_bounds(grp.local_min, grp.local_max);
                grp.instance.world_min_x = wmin[0];
                grp.instance.world_min_y = wmin[1];
                grp.instance.world_max_x = wmax[0];
                grp.instance.world_max_y = wmax[1];
            } else {
                grp.has_local_bounds = false;
            }
        }

        self.build_refit_schedule();
        self.recompute_scene_bounds();
        if enable_tiled_grid {
            self.build_tiled_csr_grid();
        } else {
            self.clear_tiled_grid();
        }
        self.has_built_blas = true;
        self.topology_dirty = false;
        self.bounds_dirty = false;
        self.blas_generation = self.blas_generation.saturating_add(1);
    }

    /// Queries the single topmost hit at `query`, returning `None` if nothing is hit or input is invalid.
    pub fn query_point(&self, query: SpatialPointQuery) -> Option<SpatialHitResult> {
        let (world_pt, world_tol) = resolve_point_query(query)?;
        let mut best = SpatialHitResult::MISS;

        if self.grid_width > 0 && self.grid_height > 0 && !self.grid_cell_offsets.is_empty() {
            self.query_point_tiled_grid(world_pt, world_tol, query.filter_mask, &mut best, None);
        } else if self.world_blas_root != SPATIAL_INVALID_INDEX {
            self.traverse_bvh_point(
                self.world_blas_root,
                world_pt,
                world_pt,
                world_tol,
                world_tol,
                query.filter_mask,
                None,
                &mut best,
                None,
            );
        }

        self.query_groups_point(world_pt, world_tol, query.filter_mask, &mut best, None);
        if best.is_hit() { Some(best) } else { None }
    }

    /// Queries all entities hit at `query`, sorted by strict total order
    /// (`z_order DESC`, exact `distance ASC`, `entity_id DESC`, `entity_index DESC`).
    pub fn query_point_all(&self, query: SpatialPointQuery) -> Vec<SpatialHitResult> {
        let Some((world_pt, world_tol)) = resolve_point_query(query) else {
            return Vec::new();
        };
        let mut hits = Vec::new();
        let mut dummy_best = SpatialHitResult::MISS;

        if self.world_blas_root != SPATIAL_INVALID_INDEX {
            self.traverse_bvh_point(
                self.world_blas_root,
                world_pt,
                world_pt,
                world_tol,
                world_tol,
                query.filter_mask,
                None,
                &mut dummy_best,
                Some(&mut hits),
            );
        }
        self.query_groups_point(
            world_pt,
            world_tol,
            query.filter_mask,
            &mut dummy_best,
            Some(&mut hits),
        );

        sort_hits_descending(&mut hits);
        hits
    }

    /// Executes a batch of point/hover queries, returning the topmost hit (or [`SpatialHitResult::MISS`]) per query.
    pub fn query_hover_batch(&self, queries: &[SpatialPointQuery]) -> Vec<SpatialHitResult> {
        queries
            .iter()
            .map(|&q| self.query_point(q).unwrap_or(SpatialHitResult::MISS))
            .collect()
    }

    /// Executes a marquee selection query supporting Window (`FullyInside`) and Crossing (`Intersects`)
    /// modes, rectangular or elliptical shapes, rotated-camera OBB transforms, TLAS groups, and
    /// unlimited output capacity.
    pub fn query_marquee(&self, query: SpatialMarqueeQuery) -> Vec<SpatialHitResult> {
        let Some(ctx) = build_marquee_context(query) else {
            return Vec::new();
        };

        let mut results = Vec::new();
        if self.world_blas_root != SPATIAL_INVALID_INDEX {
            self.traverse_bvh_marquee(
                self.world_blas_root,
                ctx.rmin,
                ctx.rmax,
                &ctx,
                query.filter_mask,
                None,
                &mut results,
            );
        }

        for grp in &self.groups {
            let flags = grp.instance.flags;
            if (flags & SPATIAL_GROUP_FLAG_ACTIVE) == 0
                || (flags & (SPATIAL_GROUP_FLAG_HIDDEN | SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0
                || grp.instance.blas_root == SPATIAL_INVALID_INDEX
            {
                continue;
            }
            if !rect_intersects_rect(
                ctx.rmin,
                ctx.rmax,
                [grp.instance.world_min_x, grp.instance.world_min_y],
                [grp.instance.world_max_x, grp.instance.world_max_y],
            ) {
                continue;
            }
            let inv = group_inv_affine(&grp.instance);
            let (local_min, local_max) = inv.transform_bounds(ctx.rmin, ctx.rmax);
            self.traverse_bvh_marquee(
                grp.instance.blas_root,
                local_min,
                local_max,
                &ctx,
                query.filter_mask,
                Some((grp.fwd_transform, grp.instance.z_order)),
                &mut results,
            );
        }

        sort_hits_descending(&mut results);
        results
    }

    /// Queries the single nearest entity within `query.radius` (for CAD snapping and port/wire snapping).
    pub fn query_radius_snap(&self, query: SpatialRadiusQuery) -> Option<SpatialHitResult> {
        let (world_pt, world_radius) = resolve_radius_query(query)?;

        let mut best = SpatialHitResult {
            distance: world_radius,
            ..SpatialHitResult::MISS
        };

        if self.world_blas_root != SPATIAL_INVALID_INDEX {
            self.traverse_bvh_radius(
                self.world_blas_root,
                world_pt,
                world_pt,
                world_radius,
                query.filter_mask,
                None,
                &mut best,
            );
        }

        for grp in &self.groups {
            let flags = grp.instance.flags;
            if (flags & SPATIAL_GROUP_FLAG_ACTIVE) == 0
                || (flags & (SPATIAL_GROUP_FLAG_HIDDEN | SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0
                || grp.instance.blas_root == SPATIAL_INVALID_INDEX
            {
                continue;
            }
            let gd2 = point_to_aabb_dist_sq(
                world_pt,
                [grp.instance.world_min_x, grp.instance.world_min_y],
                [grp.instance.world_max_x, grp.instance.world_max_y],
            );
            if gd2 > best.distance * best.distance {
                continue;
            }
            let inv = group_inv_affine(&grp.instance);
            let local_pt = inv.transform_point(world_pt);
            let local_radius = best.distance * inv.max_scale();
            self.traverse_bvh_radius(
                grp.instance.blas_root,
                local_pt,
                world_pt,
                local_radius,
                query.filter_mask,
                Some((grp.fwd_transform, grp.instance.z_order)),
                &mut best,
            );
        }

        if best.is_hit() { Some(best) } else { None }
    }

    /// Returns current spatial index statistics and generation counters.
    pub fn stats(&self) -> SpatialIndexStats {
        SpatialIndexStats {
            entity_count: self.entities.len() as u32,
            segment_count: self.segments.len() as u32,
            bvh_node_count: self.bvh_nodes.len() as u32,
            group_count: self.groups.len() as u32,
            grid_width: self.grid_width,
            grid_height: self.grid_height,
            grid_entry_count: self.grid_cell_entries.len() as u32,
            grid_overflow_count: self.grid_overflow_count,
            blas_generation: self.blas_generation,
            tlas_generation: self.tlas_generation,
            uses_gpu_backend: false,
            scene_min: self.scene_min,
            scene_max: self.scene_max,
        }
    }

    /// Read-only slice of uploaded entities.
    pub fn entities(&self) -> &[SpatialEntity] {
        &self.entities
    }

    /// Read-only slice of built LBVH nodes.
    pub fn bvh_nodes(&self) -> &[SpatialBvhNode] {
        &self.bvh_nodes
    }

    /// Read-only slice of sorted entity indices referenced by LBVH leaves.
    pub fn sorted_entity_indices(&self) -> &[u32] {
        &self.sorted_entity_indices
    }

    /// Read-only slice of CSR tiled grid cell offsets.
    pub fn grid_cell_offsets(&self) -> &[u32] {
        &self.grid_cell_offsets
    }

    /// Read-only slice of CSR tiled grid cell entries.
    pub fn grid_cell_entries(&self) -> &[u32] {
        &self.grid_cell_entries
    }

    fn clear_tiled_grid(&mut self) {
        self.grid_width = 0;
        self.grid_height = 0;
        self.grid_cell_offsets.clear();
        self.grid_cell_entries.clear();
        self.grid_overflow_count = 0;
        self.grid_min = [0.0, 0.0];
        self.grid_max = [0.0, 0.0];
    }

    fn clear_built_acceleration(&mut self) {
        self.bvh_nodes.clear();
        self.sorted_entity_indices.clear();
        self.world_entity_indices.clear();
        self.refit_level_nodes.clear();
        self.refit_leaf_count = 0;
        self.refit_internal_levels.clear();
        self.world_blas_root = SPATIAL_INVALID_INDEX;
        self.clear_tiled_grid();
        for g in &mut self.groups {
            g.blas_built = false;
            g.has_local_bounds = false;
            g.instance.blas_root = SPATIAL_INVALID_INDEX;
            g.instance.blas_node_count = 0;
            g.instance.world_min_x = 0.0;
            g.instance.world_min_y = 0.0;
            g.instance.world_max_x = 0.0;
            g.instance.world_max_y = 0.0;
        }
        self.scene_min = [0.0, 0.0];
        self.scene_max = [0.0, 0.0];
        self.has_built_blas = false;
    }

    fn build_lbvh_for_subset(&mut self, subset: &[u32]) -> (u32, u32) {
        let n = subset.len();
        if n == 0 {
            return (SPATIAL_INVALID_INDEX, 0);
        }

        let base_node = self.bvh_nodes.len() as u32;
        let base_sorted = self.sorted_entity_indices.len() as u32;

        if n == 1 {
            let eidx = subset[0];
            let e = self.entities[eidx as usize];
            self.sorted_entity_indices.push(eidx);
            self.bvh_nodes.push(SpatialBvhNode {
                min_x: e.min_x,
                min_y: e.min_y,
                max_x: e.max_x,
                max_y: e.max_y,
                left_or_first: base_sorted,
                right_or_count: 1,
                parent: SPATIAL_INVALID_INDEX,
                flags: SPATIAL_BVH_FLAG_LEAF | SPATIAL_BVH_FLAG_VALID,
            });
            return (base_node, 1);
        }

        let mut cmin = [f32::MAX, f32::MAX];
        let mut cmax = [f32::MIN, f32::MIN];
        for &eidx in subset {
            let e = self.entities[eidx as usize];
            let cx = 0.5 * (e.min_x + e.max_x);
            let cy = 0.5 * (e.min_y + e.max_y);
            cmin[0] = cmin[0].min(cx);
            cmin[1] = cmin[1].min(cy);
            cmax[0] = cmax[0].max(cx);
            cmax[1] = cmax[1].max(cy);
        }
        let ext_x = (cmax[0] - cmin[0]).max(1e-6);
        let ext_y = (cmax[1] - cmin[1]).max(1e-6);

        let mut morton_pairs: Vec<(u32, u32)> = subset
            .iter()
            .map(|&eidx| {
                let e = self.entities[eidx as usize];
                let cx = 0.5 * (e.min_x + e.max_x);
                let cy = 0.5 * (e.min_y + e.max_y);
                let code = morton_encode_2d((cx - cmin[0]) / ext_x, (cy - cmin[1]) / ext_y);
                (code, eidx)
            })
            .collect();
        morton_pairs.sort_unstable();

        let total_nodes = 2 * n - 1;
        let internal_count = n - 1;
        self.bvh_nodes.resize(
            self.bvh_nodes.len() + total_nodes,
            SpatialBvhNode {
                min_x: f32::MAX,
                min_y: f32::MAX,
                max_x: f32::MIN,
                max_y: f32::MIN,
                left_or_first: 0,
                right_or_count: 0,
                parent: SPATIAL_INVALID_INDEX,
                flags: SPATIAL_BVH_FLAG_VALID,
            },
        );

        for (k, &(_, eidx)) in morton_pairs.iter().enumerate() {
            self.sorted_entity_indices.push(eidx);
            let e = self.entities[eidx as usize];
            let leaf = &mut self.bvh_nodes[base_node as usize + internal_count + k];
            leaf.min_x = e.min_x;
            leaf.min_y = e.min_y;
            leaf.max_x = e.max_x;
            leaf.max_y = e.max_y;
            leaf.left_or_first = base_sorted + k as u32;
            leaf.right_or_count = 1;
            leaf.parent = SPATIAL_INVALID_INDEX;
            leaf.flags = SPATIAL_BVH_FLAG_LEAF | SPATIAL_BVH_FLAG_VALID;
        }

        // Karras (2012) binary radix tree topology construction.
        let delta = |i: i32, j: i32| -> i32 {
            if j < 0 || j >= n as i32 {
                return -1;
            }
            let ki = morton_pairs[i as usize].0;
            let kj = morton_pairs[j as usize].0;
            if ki != kj {
                (ki ^ kj).leading_zeros() as i32
            } else {
                32 + ((i as u32) ^ (j as u32)).leading_zeros() as i32
            }
        };

        for i in 0..internal_count as i32 {
            let d = if delta(i, i + 1) - delta(i, i - 1) >= 0 {
                1
            } else {
                -1
            };
            let delta_min = delta(i, i - d);
            let mut l_max = 2i32;
            while delta(i, i + l_max * d) > delta_min {
                l_max <<= 1;
            }
            let mut l = 0i32;
            let mut t = l_max >> 1;
            while t >= 1 {
                if delta(i, i + (l + t) * d) > delta_min {
                    l += t;
                }
                t >>= 1;
            }
            let j = i + l * d;
            let delta_node = delta(i, j);
            let mut s = 0i32;
            let mut step = l;
            loop {
                step = (step + 1) >> 1;
                if s + step < l && delta(i, i + (s + step) * d) > delta_node {
                    s += step;
                }
                if step <= 1 {
                    break;
                }
            }
            let gamma = i + s * d + d.min(0);
            let left_local = if i.min(j) == gamma {
                internal_count + gamma as usize
            } else {
                gamma as usize
            };
            let right_local = if i.max(j) == gamma + 1 {
                internal_count + (gamma + 1) as usize
            } else {
                (gamma + 1) as usize
            };
            let parent_global = base_node + i as u32;
            let left_global = base_node + left_local as u32;
            let right_global = base_node + right_local as u32;
            self.bvh_nodes[parent_global as usize].left_or_first = left_global;
            self.bvh_nodes[parent_global as usize].right_or_count = right_global;
            self.bvh_nodes[parent_global as usize].flags = SPATIAL_BVH_FLAG_VALID;
            self.bvh_nodes[left_global as usize].parent = parent_global;
            self.bvh_nodes[right_global as usize].parent = parent_global;
        }

        // Bottom-up O(N) AABB propagation from leaves to root.
        let mut arrived = vec![0u8; total_nodes];
        for k in 0..n {
            let mut curr = base_node + (internal_count + k) as u32;
            loop {
                let parent = self.bvh_nodes[curr as usize].parent;
                if parent == SPATIAL_INVALID_INDEX {
                    break;
                }
                let local_p = (parent - base_node) as usize;
                arrived[local_p] += 1;
                if arrived[local_p] < 2 {
                    break;
                }
                let left = self.bvh_nodes[parent as usize].left_or_first as usize;
                let right = self.bvh_nodes[parent as usize].right_or_count as usize;
                let ln = self.bvh_nodes[left];
                let rn = self.bvh_nodes[right];
                let pn = &mut self.bvh_nodes[parent as usize];
                pn.min_x = ln.min_x.min(rn.min_x);
                pn.min_y = ln.min_y.min(rn.min_y);
                pn.max_x = ln.max_x.max(rn.max_x);
                pn.max_y = ln.max_y.max(rn.max_y);
                curr = parent;
            }
        }

        (base_node, total_nodes as u32)
    }

    fn build_refit_schedule(&mut self) {
        self.refit_level_nodes.clear();
        self.refit_internal_levels.clear();
        self.refit_leaf_count = 0;
        if self.bvh_nodes.is_empty() {
            return;
        }

        let mut leaves = Vec::new();
        let mut levels: Vec<Vec<u32>> = Vec::new();
        let mut queue: Vec<(u32, usize)> = Vec::new();
        if self.world_blas_root != SPATIAL_INVALID_INDEX
            && (self.world_blas_root as usize) < self.bvh_nodes.len()
        {
            queue.push((self.world_blas_root, 0));
        }
        for grp in &self.groups {
            let r = grp.instance.blas_root;
            if r != SPATIAL_INVALID_INDEX && (r as usize) < self.bvh_nodes.len() {
                queue.push((r, 0));
            }
        }
        let mut head = 0usize;
        while head < queue.len() {
            let (node_idx, depth) = queue[head];
            head += 1;
            let node = self.bvh_nodes[node_idx as usize];
            if (node.flags & SPATIAL_BVH_FLAG_VALID) == 0 {
                continue;
            }
            if (node.flags & SPATIAL_BVH_FLAG_LEAF) != 0 {
                leaves.push(node_idx);
            } else {
                if depth >= levels.len() {
                    levels.resize_with(depth + 1, Vec::new);
                }
                levels[depth].push(node_idx);
                if (node.left_or_first as usize) < self.bvh_nodes.len() {
                    queue.push((node.left_or_first, depth + 1));
                }
                if (node.right_or_count as usize) < self.bvh_nodes.len() {
                    queue.push((node.right_or_count, depth + 1));
                }
            }
        }

        self.refit_level_nodes.reserve(self.bvh_nodes.len());
        self.refit_leaf_count = leaves.len() as u32;
        self.refit_level_nodes.extend_from_slice(&leaves);
        for lvl in &levels {
            let start = self.refit_level_nodes.len() as u32;
            let count = lvl.len() as u32;
            self.refit_level_nodes.extend_from_slice(lvl);
            self.refit_internal_levels
                .push(RefitLevelRange { start, count });
        }
    }

    fn refit_existing_bvh(&mut self) {
        let total = self.bvh_nodes.len();
        if total == 0 {
            return;
        }
        let mut arrived = vec![0u8; total];
        for idx in 0..total {
            if (self.bvh_nodes[idx].flags & SPATIAL_BVH_FLAG_LEAF) == 0 {
                continue;
            }
            let first = self.bvh_nodes[idx].left_or_first as usize;
            let count = self.bvh_nodes[idx].right_or_count as usize;
            let mut bmin = [f32::MAX, f32::MAX];
            let mut bmax = [f32::MIN, f32::MIN];
            for slot in first
                ..first
                    .saturating_add(count)
                    .min(self.sorted_entity_indices.len())
            {
                let eidx = self.sorted_entity_indices[slot] as usize;
                if eidx < self.entities.len() {
                    let e = self.entities[eidx];
                    bmin[0] = bmin[0].min(e.min_x);
                    bmin[1] = bmin[1].min(e.min_y);
                    bmax[0] = bmax[0].max(e.max_x);
                    bmax[1] = bmax[1].max(e.max_y);
                }
            }
            self.bvh_nodes[idx].min_x = bmin[0];
            self.bvh_nodes[idx].min_y = bmin[1];
            self.bvh_nodes[idx].max_x = bmax[0];
            self.bvh_nodes[idx].max_y = bmax[1];

            let mut curr = idx as u32;
            loop {
                let parent = self.bvh_nodes[curr as usize].parent;
                if parent == SPATIAL_INVALID_INDEX {
                    break;
                }
                let p = parent as usize;
                arrived[p] += 1;
                if arrived[p] < 2 {
                    break;
                }
                let ln = self.bvh_nodes[self.bvh_nodes[p].left_or_first as usize];
                let rn = self.bvh_nodes[self.bvh_nodes[p].right_or_count as usize];
                self.bvh_nodes[p].min_x = ln.min_x.min(rn.min_x);
                self.bvh_nodes[p].min_y = ln.min_y.min(rn.min_y);
                self.bvh_nodes[p].max_x = ln.max_x.max(rn.max_x);
                self.bvh_nodes[p].max_y = ln.max_y.max(rn.max_y);
                curr = parent;
            }
        }
    }

    fn refresh_group_world_bounds(&mut self) {
        for grp in &mut self.groups {
            let root = grp.instance.blas_root;
            if root != SPATIAL_INVALID_INDEX && (root as usize) < self.bvh_nodes.len() {
                let rn = self.bvh_nodes[root as usize];
                grp.local_min = [rn.min_x, rn.min_y];
                grp.local_max = [rn.max_x, rn.max_y];
                grp.has_local_bounds = true;
                let (wmin, wmax) = grp
                    .fwd_transform
                    .transform_bounds(grp.local_min, grp.local_max);
                grp.instance.world_min_x = wmin[0];
                grp.instance.world_min_y = wmin[1];
                grp.instance.world_max_x = wmax[0];
                grp.instance.world_max_y = wmax[1];
            }
        }
    }

    fn recompute_scene_bounds(&mut self) {
        let mut smin = [f32::MAX, f32::MAX];
        let mut smax = [f32::MIN, f32::MIN];
        let mut any = false;
        if self.world_blas_root != SPATIAL_INVALID_INDEX
            && (self.world_blas_root as usize) < self.bvh_nodes.len()
        {
            let rn = self.bvh_nodes[self.world_blas_root as usize];
            smin = [rn.min_x, rn.min_y];
            smax = [rn.max_x, rn.max_y];
            any = true;
        }
        for grp in &self.groups {
            if grp.has_local_bounds && (grp.instance.flags & SPATIAL_GROUP_FLAG_ACTIVE) != 0 {
                smin[0] = smin[0].min(grp.instance.world_min_x);
                smin[1] = smin[1].min(grp.instance.world_min_y);
                smax[0] = smax[0].max(grp.instance.world_max_x);
                smax[1] = smax[1].max(grp.instance.world_max_y);
                any = true;
            }
        }
        if any {
            self.scene_min = smin;
            self.scene_max = smax;
        } else {
            self.scene_min = [0.0, 0.0];
            self.scene_max = [0.0, 0.0];
        }
    }

    fn build_tiled_csr_grid(&mut self) {
        let n = self.world_entity_indices.len();
        if n == 0
            || self.world_blas_root == SPATIAL_INVALID_INDEX
            || (self.world_blas_root as usize) >= self.bvh_nodes.len()
        {
            self.clear_tiled_grid();
            return;
        }
        let world_root = self.bvh_nodes[self.world_blas_root as usize];
        self.grid_min = [world_root.min_x, world_root.min_y];
        self.grid_max = [world_root.max_x, world_root.max_y];

        let max_dim = self.max_grid_dimension.clamp(1, 256) as f32;
        let ext_x = (self.grid_max[0] - self.grid_min[0]).max(1e-6);
        let ext_y = (self.grid_max[1] - self.grid_min[1]).max(1e-6);
        let target_cells = ((n as f32) / 4.0).clamp(1.0, max_dim * max_dim);
        let aspect = (ext_x / ext_y).clamp(0.125, 8.0);
        let gw = (target_cells * aspect).sqrt().round().clamp(1.0, max_dim) as u32;
        let gh = (target_cells / aspect).sqrt().round().clamp(1.0, max_dim) as u32;
        self.grid_width = gw;
        self.grid_height = gh;

        let overflow_bucket = (gw * gh) as usize;
        let bucket_count = overflow_bucket + 1;
        let mut counts = vec![0u32; bucket_count];
        let inv_x = gw as f32 / ext_x;
        let inv_y = gh as f32 / ext_y;
        let max_cells = self.max_cells_per_entity.max(1);

        // Pass 1: exact per-cell + overflow counts (no fixed per-cell cap).
        for &eidx in &self.world_entity_indices {
            let e = self.entities[eidx as usize];
            if (e.kind_flags & (SPATIAL_ENTITY_FLAG_HIDDEN | SPATIAL_ENTITY_FLAG_NON_PICKABLE)) != 0
            {
                continue;
            }
            let cx0 = clamp_cell((e.min_x - self.grid_min[0]) * inv_x, gw);
            let cy0 = clamp_cell((e.min_y - self.grid_min[1]) * inv_y, gh);
            let cx1 = clamp_cell((e.max_x - self.grid_min[0]) * inv_x, gw);
            let cy1 = clamp_cell((e.max_y - self.grid_min[1]) * inv_y, gh);
            let span_cells = u64::from(cx1 - cx0 + 1) * u64::from(cy1 - cy0 + 1);
            if span_cells > u64::from(max_cells) {
                counts[overflow_bucket] += 1;
            } else {
                for cy in cy0..=cy1 {
                    let row = (cy * gw) as usize;
                    for cx in cx0..=cx1 {
                        counts[row + cx as usize] += 1;
                    }
                }
            }
        }

        // Exclusive prefix sum -> CSR offsets.
        self.grid_cell_offsets.resize(bucket_count + 1, 0);
        let mut total = 0u32;
        for (offset, &count) in self.grid_cell_offsets[..bucket_count]
            .iter_mut()
            .zip(counts.iter())
        {
            *offset = total;
            total += count;
        }
        self.grid_cell_offsets[bucket_count] = total;
        self.grid_overflow_count = counts[overflow_bucket];

        // Pass 2: scatter into dynamic CSR entries.
        self.grid_cell_entries.resize(total as usize, 0);
        let mut cursors = self.grid_cell_offsets[..bucket_count].to_vec();
        for &eidx in &self.world_entity_indices {
            let e = self.entities[eidx as usize];
            if (e.kind_flags & (SPATIAL_ENTITY_FLAG_HIDDEN | SPATIAL_ENTITY_FLAG_NON_PICKABLE)) != 0
            {
                continue;
            }
            let cx0 = clamp_cell((e.min_x - self.grid_min[0]) * inv_x, gw);
            let cy0 = clamp_cell((e.min_y - self.grid_min[1]) * inv_y, gh);
            let cx1 = clamp_cell((e.max_x - self.grid_min[0]) * inv_x, gw);
            let cy1 = clamp_cell((e.max_y - self.grid_min[1]) * inv_y, gh);
            let span_cells = u64::from(cx1 - cx0 + 1) * u64::from(cy1 - cy0 + 1);
            if span_cells > u64::from(max_cells) {
                let slot = cursors[overflow_bucket] as usize;
                cursors[overflow_bucket] += 1;
                self.grid_cell_entries[slot] = eidx;
            } else {
                for cy in cy0..=cy1 {
                    let row = (cy * gw) as usize;
                    for cx in cx0..=cx1 {
                        let cell = row + cx as usize;
                        let slot = cursors[cell] as usize;
                        cursors[cell] += 1;
                        self.grid_cell_entries[slot] = eidx;
                    }
                }
            }
        }
    }

    fn query_point_tiled_grid(
        &self,
        world_pt: [f32; 2],
        world_tol: f32,
        filter_mask: u32,
        best: &mut SpatialHitResult,
        mut all_hits: Option<&mut Vec<SpatialHitResult>>,
    ) {
        let gw = self.grid_width;
        let gh = self.grid_height;
        if world_pt[0] + world_tol >= self.grid_min[0]
            && world_pt[0] - world_tol <= self.grid_max[0]
            && world_pt[1] + world_tol >= self.grid_min[1]
            && world_pt[1] - world_tol <= self.grid_max[1]
        {
            let ext_x = (self.grid_max[0] - self.grid_min[0]).max(1e-6);
            let ext_y = (self.grid_max[1] - self.grid_min[1]).max(1e-6);
            let inv_x = gw as f32 / ext_x;
            let inv_y = gh as f32 / ext_y;
            let cx0 = clamp_cell((world_pt[0] - world_tol - self.grid_min[0]) * inv_x, gw);
            let cy0 = clamp_cell((world_pt[1] - world_tol - self.grid_min[1]) * inv_y, gh);
            let cx1 = clamp_cell((world_pt[0] + world_tol - self.grid_min[0]) * inv_x, gw);
            let cy1 = clamp_cell((world_pt[1] + world_tol - self.grid_min[1]) * inv_y, gh);

            for cy in cy0..=cy1 {
                let row = (cy * gw) as usize;
                for cx in cx0..=cx1 {
                    let cell = row + cx as usize;
                    let start = self.grid_cell_offsets[cell] as usize;
                    let end = self.grid_cell_offsets[cell + 1] as usize;
                    for &eidx in &self.grid_cell_entries[start..end] {
                        self.test_point_entity(
                            eidx,
                            world_pt,
                            world_pt,
                            world_tol,
                            world_tol,
                            filter_mask,
                            None,
                            best,
                            all_hits.as_deref_mut(),
                        );
                    }
                }
            }
        }

        let overflow_bucket = (gw * gh) as usize;
        let ov_start = self.grid_cell_offsets[overflow_bucket] as usize;
        let ov_end = self.grid_cell_offsets[overflow_bucket + 1] as usize;
        for &eidx in &self.grid_cell_entries[ov_start..ov_end] {
            self.test_point_entity(
                eidx,
                world_pt,
                world_pt,
                world_tol,
                world_tol,
                filter_mask,
                None,
                best,
                all_hits.as_deref_mut(),
            );
        }
    }

    fn query_groups_point(
        &self,
        world_pt: [f32; 2],
        world_tol: f32,
        filter_mask: u32,
        best: &mut SpatialHitResult,
        mut all_hits: Option<&mut Vec<SpatialHitResult>>,
    ) {
        for grp in &self.groups {
            let flags = grp.instance.flags;
            if (flags & SPATIAL_GROUP_FLAG_ACTIVE) == 0
                || (flags & (SPATIAL_GROUP_FLAG_HIDDEN | SPATIAL_GROUP_FLAG_NON_PICKABLE)) != 0
                || grp.instance.blas_root == SPATIAL_INVALID_INDEX
            {
                continue;
            }
            if world_pt[0] < grp.instance.world_min_x - world_tol
                || world_pt[0] > grp.instance.world_max_x + world_tol
                || world_pt[1] < grp.instance.world_min_y - world_tol
                || world_pt[1] > grp.instance.world_max_y + world_tol
            {
                continue;
            }
            let inv = group_inv_affine(&grp.instance);
            let local_pt = inv.transform_point(world_pt);
            let local_tol = world_tol * inv.max_scale();
            self.traverse_bvh_point(
                grp.instance.blas_root,
                local_pt,
                world_pt,
                local_tol,
                world_tol,
                filter_mask,
                Some((grp.fwd_transform, grp.instance.z_order)),
                best,
                all_hits.as_deref_mut(),
            );
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn traverse_bvh_point(
        &self,
        root: u32,
        local_pt: [f32; 2],
        world_pt: [f32; 2],
        local_tol: f32,
        world_tol: f32,
        filter_mask: u32,
        group_ctx: Option<(SpatialAffine2D, u32)>,
        best: &mut SpatialHitResult,
        mut all_hits: Option<&mut Vec<SpatialHitResult>>,
    ) {
        let mut stack = Vec::with_capacity(64);
        stack.push(root);
        while let Some(node_idx) = stack.pop() {
            if (node_idx as usize) >= self.bvh_nodes.len() {
                continue;
            }
            let node = self.bvh_nodes[node_idx as usize];
            if (node.flags & SPATIAL_BVH_FLAG_VALID) == 0 {
                continue;
            }
            if local_pt[0] < node.min_x - local_tol
                || local_pt[0] > node.max_x + local_tol
                || local_pt[1] < node.min_y - local_tol
                || local_pt[1] > node.max_y + local_tol
            {
                continue;
            }
            if (node.flags & SPATIAL_BVH_FLAG_LEAF) != 0 {
                let first = node.left_or_first as usize;
                let end = first
                    .saturating_add(node.right_or_count as usize)
                    .min(self.sorted_entity_indices.len());
                for &eidx in &self.sorted_entity_indices[first..end] {
                    self.test_point_entity(
                        eidx,
                        local_pt,
                        world_pt,
                        local_tol,
                        world_tol,
                        filter_mask,
                        group_ctx,
                        best,
                        all_hits.as_deref_mut(),
                    );
                }
            } else {
                stack.push(node.right_or_count);
                stack.push(node.left_or_first);
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn test_point_entity(
        &self,
        eidx: u32,
        local_pt: [f32; 2],
        world_pt: [f32; 2],
        local_tol: f32,
        world_tol: f32,
        filter_mask: u32,
        group_ctx: Option<(SpatialAffine2D, u32)>,
        best: &mut SpatialHitResult,
        all_hits: Option<&mut Vec<SpatialHitResult>>,
    ) {
        let Some(&entity) = self.entities.get(eidx as usize) else {
            return;
        };
        if !entity_passes_filter(entity, filter_mask) {
            return;
        }
        if local_pt[0] < entity.min_x - local_tol
            || local_pt[0] > entity.max_x + local_tol
            || local_pt[1] < entity.min_y - local_tol
            || local_pt[1] > entity.max_y + local_tol
        {
            return;
        }
        let to_world = group_ctx.map(|(tw, _)| tw);
        let eval_ctx = PointEvalContext {
            world_pt,
            world_tol,
            prefer_inside: true,
            to_world,
        };
        let info = self.eval_entity_closest(local_pt, eidx, entity, local_tol, eval_ctx);
        if !world_tolerance_accepts(world_pt, world_tol, to_world, info) {
            return;
        }
        let (world_hit, dist, eff_z) = match group_ctx {
            Some((tw, group_z)) => {
                let wh = tw.transform_point(info.point);
                let dx = world_pt[0] - wh[0];
                let dy = world_pt[1] - wh[1];
                (wh, (dx * dx + dy * dy).sqrt(), entity.z_order.max(group_z))
            }
            None => (info.point, info.dist_sq.sqrt(), entity.z_order),
        };
        let record = SpatialHitResult {
            hit: 1,
            entity_id: entity.entity_id,
            owner_id: entity.owner_id,
            entity_index: eidx,
            z_order: eff_z,
            distance: dist,
            hit_x: world_hit[0],
            hit_y: world_hit[1],
        };
        if let Some(list) = all_hits {
            list.push(record);
        }
        if is_better_point_hit(record, *best) {
            *best = record;
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn traverse_bvh_marquee(
        &self,
        root: u32,
        local_min: [f32; 2],
        local_max: [f32; 2],
        ctx: &MarqueeContext,
        filter_mask: u32,
        group_ctx: Option<(SpatialAffine2D, u32)>,
        out: &mut Vec<SpatialHitResult>,
    ) {
        let mut stack = Vec::with_capacity(64);
        stack.push(root);
        while let Some(node_idx) = stack.pop() {
            if (node_idx as usize) >= self.bvh_nodes.len() {
                continue;
            }
            let node = self.bvh_nodes[node_idx as usize];
            if (node.flags & SPATIAL_BVH_FLAG_VALID) == 0 {
                continue;
            }
            if !rect_intersects_rect(
                local_min,
                local_max,
                [node.min_x, node.min_y],
                [node.max_x, node.max_y],
            ) {
                continue;
            }
            if (node.flags & SPATIAL_BVH_FLAG_LEAF) != 0 {
                let first = node.left_or_first as usize;
                let end = first
                    .saturating_add(node.right_or_count as usize)
                    .min(self.sorted_entity_indices.len());
                for &eidx in &self.sorted_entity_indices[first..end] {
                    let entity = self.entities[eidx as usize];
                    if !entity_passes_filter(entity, filter_mask) {
                        continue;
                    }
                    let mut corners = [
                        [entity.min_x, entity.min_y],
                        [entity.max_x, entity.min_y],
                        [entity.max_x, entity.max_y],
                        [entity.min_x, entity.max_y],
                    ];
                    let (to_world, eff_z) = match group_ctx {
                        Some((tw, gz)) => {
                            for c in &mut corners {
                                *c = tw.transform_point(*c);
                            }
                            (Some(tw), entity.z_order.max(gz))
                        }
                        None => (None, entity.z_order),
                    };
                    let emin = [
                        corners[0][0]
                            .min(corners[1][0])
                            .min(corners[2][0])
                            .min(corners[3][0]),
                        corners[0][1]
                            .min(corners[1][1])
                            .min(corners[2][1])
                            .min(corners[3][1]),
                    ];
                    let emax = [
                        corners[0][0]
                            .max(corners[1][0])
                            .max(corners[2][0])
                            .max(corners[3][0]),
                        corners[0][1]
                            .max(corners[1][1])
                            .max(corners[2][1])
                            .max(corners[3][1]),
                    ];
                    if !rect_intersects_rect(ctx.rmin, ctx.rmax, emin, emax) {
                        continue;
                    }
                    if self.entity_matches_marquee(eidx, entity, corners, emin, emax, to_world, ctx)
                    {
                        out.push(SpatialHitResult {
                            hit: 1,
                            entity_id: entity.entity_id,
                            owner_id: entity.owner_id,
                            entity_index: eidx,
                            z_order: eff_z,
                            distance: 0.0,
                            hit_x: 0.5 * (emin[0] + emax[0]),
                            hit_y: 0.5 * (emin[1] + emax[1]),
                        });
                    }
                }
            } else {
                stack.push(node.right_or_count);
                stack.push(node.left_or_first);
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn traverse_bvh_radius(
        &self,
        root: u32,
        local_pt: [f32; 2],
        world_pt: [f32; 2],
        local_radius: f32,
        filter_mask: u32,
        group_ctx: Option<(SpatialAffine2D, u32)>,
        best: &mut SpatialHitResult,
    ) {
        let max_r2_local = local_radius * local_radius;
        let to_world = group_ctx.map(|(tw, _)| tw);
        let mut stack = Vec::with_capacity(64);
        stack.push(root);
        while let Some(node_idx) = stack.pop() {
            if (node_idx as usize) >= self.bvh_nodes.len() {
                continue;
            }
            let node = self.bvh_nodes[node_idx as usize];
            if (node.flags & SPATIAL_BVH_FLAG_VALID) == 0 {
                continue;
            }
            let prune_d2 = match to_world {
                Some(_) => max_r2_local,
                None => max_r2_local.min(best.distance * best.distance),
            };
            let node_d2 =
                point_to_aabb_dist_sq(local_pt, [node.min_x, node.min_y], [node.max_x, node.max_y]);
            if node_d2 > prune_d2 {
                continue;
            }
            if (node.flags & SPATIAL_BVH_FLAG_LEAF) != 0 {
                let first = node.left_or_first as usize;
                let end = first
                    .saturating_add(node.right_or_count as usize)
                    .min(self.sorted_entity_indices.len());
                for &eidx in &self.sorted_entity_indices[first..end] {
                    let entity = self.entities[eidx as usize];
                    if !entity_passes_filter(entity, filter_mask) {
                        continue;
                    }
                    let ed2 = point_to_aabb_dist_sq(
                        local_pt,
                        [entity.min_x, entity.min_y],
                        [entity.max_x, entity.max_y],
                    );
                    if ed2 > max_r2_local {
                        continue;
                    }
                    let eval_ctx = PointEvalContext {
                        world_pt,
                        world_tol: 0.0,
                        prefer_inside: false,
                        to_world,
                    };
                    let info = self.eval_entity_closest(local_pt, eidx, entity, 0.0, eval_ctx);
                    let (wh, dist, eff_z) = match group_ctx {
                        Some((tw, group_z)) => {
                            let wp = tw.transform_point(info.point);
                            let dx = world_pt[0] - wp[0];
                            let dy = world_pt[1] - wp[1];
                            (wp, (dx * dx + dy * dy).sqrt(), entity.z_order.max(group_z))
                        }
                        None => (info.point, info.dist_sq.sqrt(), entity.z_order),
                    };
                    if dist <= best.distance
                        && is_better_radius_hit(dist, eff_z, entity.entity_id, eidx, *best)
                    {
                        *best = SpatialHitResult {
                            hit: 1,
                            entity_id: entity.entity_id,
                            owner_id: entity.owner_id,
                            entity_index: eidx,
                            z_order: eff_z,
                            distance: dist,
                            hit_x: wh[0],
                            hit_y: wh[1],
                        };
                    }
                }
            } else {
                let left = node.left_or_first;
                let right = node.right_or_count;
                let ld2 = self.bvh_nodes.get(left as usize).map_or(f32::MAX, |n| {
                    point_to_aabb_dist_sq(local_pt, [n.min_x, n.min_y], [n.max_x, n.max_y])
                });
                let rd2 = self.bvh_nodes.get(right as usize).map_or(f32::MAX, |n| {
                    point_to_aabb_dist_sq(local_pt, [n.min_x, n.min_y], [n.max_x, n.max_y])
                });
                if ld2 <= rd2 {
                    if rd2 <= prune_d2 {
                        stack.push(right);
                    }
                    if ld2 <= prune_d2 {
                        stack.push(left);
                    }
                } else {
                    if ld2 <= prune_d2 {
                        stack.push(left);
                    }
                    if rd2 <= prune_d2 {
                        stack.push(right);
                    }
                }
            }
        }
    }

    fn eval_entity_closest(
        &self,
        pt: [f32; 2],
        entity_idx: u32,
        entity: SpatialEntity,
        pick_tolerance: f32,
        eval_ctx: PointEvalContext,
    ) -> ClosestPoint {
        let kind = entity.kind_flags & SPATIAL_ENTITY_KIND_MASK;
        let bmin = [entity.min_x, entity.min_y];
        let bmax = [entity.max_x, entity.max_y];

        if (entity.kind_flags & SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0
            && let Some(&span) = self.spans.get(entity_idx as usize)
        {
            let first = span.first_segment as usize;
            let end = first
                .saturating_add(span.segment_count as usize)
                .min(self.segments.len());
            if first < end {
                let mut best = ClosestPoint {
                    point: pt,
                    dist_sq: f32::MAX,
                    inside: false,
                    inside_strict: false,
                    stroke_hw: 0.0,
                };
                let mut best_metric_d2 = f32::MAX;
                for &seg in &self.segments[first..end] {
                    let raw = closest_point_on_segment(pt, seg);
                    let stroke_hw = span.stroke_half_width.max(seg.half_width);
                    let total_hw = stroke_hw + pick_tolerance;
                    let strict = raw.dist_sq <= stroke_hw * stroke_hw;
                    let local_in = strict || raw.dist_sq <= total_hw * total_hw;
                    let mut cand = ClosestPoint {
                        point: raw.point,
                        dist_sq: raw.dist_sq,
                        inside: local_in,
                        inside_strict: strict,
                        stroke_hw,
                    };
                    let accepted_in = if eval_ctx.prefer_inside && eval_ctx.to_world.is_some() {
                        world_tolerance_accepts(
                            eval_ctx.world_pt,
                            eval_ctx.world_tol,
                            eval_ctx.to_world,
                            cand,
                        )
                    } else {
                        local_in
                    };
                    cand.inside = accepted_in;
                    let metric_d2 = match eval_ctx.to_world {
                        Some(tw) => {
                            let wh = tw.transform_point(raw.point);
                            let dx = eval_ctx.world_pt[0] - wh[0];
                            let dy = eval_ctx.world_pt[1] - wh[1];
                            dx * dx + dy * dy
                        }
                        None => raw.dist_sq,
                    };
                    let better = if eval_ctx.prefer_inside {
                        if strict != best.inside_strict {
                            strict
                        } else if accepted_in != best.inside {
                            accepted_in
                        } else {
                            metric_d2 < best_metric_d2
                        }
                    } else {
                        metric_d2 < best_metric_d2
                    };
                    if better {
                        best = cand;
                        best_metric_d2 = metric_d2;
                    }
                }
                return best;
            }
        }

        if kind == SpatialEntityKind::Ellipse as u32 {
            let mut info = closest_point_on_ellipse(pt, bmin, bmax);
            info.inside = info.inside_strict || info.dist_sq <= pick_tolerance * pick_tolerance;
            return info;
        }

        if kind == SpatialEntityKind::Point as u32 {
            let center = [0.5 * (bmin[0] + bmax[0]), 0.5 * (bmin[1] + bmax[1])];
            let dx = pt[0] - center[0];
            let dy = pt[1] - center[1];
            let d2 = dx * dx + dy * dy;
            let base_r = 0.5 * (bmax[0] - bmin[0]).max(bmax[1] - bmin[1]);
            let strict = d2 <= base_r * base_r;
            let r = base_r + pick_tolerance;
            return ClosestPoint {
                point: center,
                dist_sq: d2,
                inside: strict || d2 <= r * r,
                inside_strict: strict,
                stroke_hw: base_r,
            };
        }

        let clamped = [pt[0].clamp(bmin[0], bmax[0]), pt[1].clamp(bmin[1], bmax[1])];
        let dx = pt[0] - clamped[0];
        let dy = pt[1] - clamped[1];
        let d2 = dx * dx + dy * dy;
        let strict = d2 == 0.0;
        ClosestPoint {
            point: clamped,
            dist_sq: d2,
            inside: strict || d2 <= pick_tolerance * pick_tolerance,
            inside_strict: strict,
            stroke_hw: 0.0,
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn entity_matches_marquee(
        &self,
        entity_idx: u32,
        entity: SpatialEntity,
        corners: [[f32; 2]; 4],
        emin: [f32; 2],
        emax: [f32; 2],
        to_world: Option<SpatialAffine2D>,
        ctx: &MarqueeContext,
    ) -> bool {
        let hw_scale = to_world.map_or(1.0, SpatialAffine2D::max_scale);
        if (entity.kind_flags & SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0
            && let Some(&span) = self.spans.get(entity_idx as usize)
        {
            let first = span.first_segment as usize;
            let end = first
                .saturating_add(span.segment_count as usize)
                .min(self.segments.len());
            if first < end {
                return match ctx.mode {
                    SpatialMarqueeMode::Window => self.segments[first..end].iter().all(|&seg| {
                        let hw_world = span.stroke_half_width.max(seg.half_width) * hw_scale;
                        segment_matches_marquee(seg, hw_world, to_world, ctx)
                    }),
                    SpatialMarqueeMode::Crossing => self.segments[first..end].iter().any(|&seg| {
                        let hw_world = span.stroke_half_width.max(seg.half_width) * hw_scale;
                        segment_matches_marquee(seg, hw_world, to_world, ctx)
                    }),
                };
            }
        }

        let kind = entity.kind_flags & SPATIAL_ENTITY_KIND_MASK;
        match ctx.mode {
            SpatialMarqueeMode::Window => {
                if kind == SpatialEntityKind::Ellipse as u32
                    && (ctx.rotated_cam || to_world.is_some())
                {
                    let ecx = 0.5 * (entity.min_x + entity.max_x);
                    let ecy = 0.5 * (entity.min_y + entity.max_y);
                    let erx = 0.5 * (entity.max_x - entity.min_x);
                    let ery = 0.5 * (entity.max_y - entity.min_y);
                    for k in 0..16u32 {
                        let ang = k as f32 * core::f32::consts::FRAC_PI_8;
                        let lp = [ecx + ang.cos() * erx, ecy + ang.sin() * ery];
                        let wp = match to_world {
                            Some(tw) => tw.transform_point(lp),
                            None => lp,
                        };
                        if !point_inside_marquee_window(wp, ctx) {
                            return false;
                        }
                    }
                    return true;
                }
                if ctx.rotated_cam || to_world.is_some() {
                    return corners.iter().all(|&c| point_inside_marquee_window(c, ctx));
                }
                match ctx.shape {
                    SpatialMarqueeShape::Rect => rect_contains_rect(ctx.rmin, ctx.rmax, emin, emax),
                    SpatialMarqueeShape::Ellipse => {
                        point_in_ellipse([emin[0], emin[1]], ctx.rmin, ctx.rmax)
                            && point_in_ellipse([emax[0], emin[1]], ctx.rmin, ctx.rmax)
                            && point_in_ellipse([emax[0], emax[1]], ctx.rmin, ctx.rmax)
                            && point_in_ellipse([emin[0], emax[1]], ctx.rmin, ctx.rmax)
                    }
                }
            }
            SpatialMarqueeMode::Crossing => {
                if ctx.rotated_cam {
                    if ctx.shape == SpatialMarqueeShape::Ellipse {
                        let qe = corners.map(|c| ctx.fwd_cam.transform_point(c));
                        return quad_intersects_ellipse(qe, ctx.qmin, ctx.qmax);
                    }
                    if kind == SpatialEntityKind::Ellipse as u32 && to_world.is_none() {
                        return quad_intersects_ellipse(
                            [ctx.q0, ctx.q1, ctx.q2, ctx.q3],
                            emin,
                            emax,
                        );
                    }
                    let qe = corners.map(|c| ctx.fwd_cam.transform_point(c));
                    return quad_intersects_rect(qe, ctx.qmin, ctx.qmax);
                }
                if to_world.is_some() {
                    return match ctx.shape {
                        SpatialMarqueeShape::Ellipse => {
                            quad_intersects_ellipse(corners, ctx.rmin, ctx.rmax)
                        }
                        SpatialMarqueeShape::Rect => {
                            quad_intersects_rect(corners, ctx.rmin, ctx.rmax)
                        }
                    };
                }
                match ctx.shape {
                    SpatialMarqueeShape::Ellipse => {
                        rect_intersects_ellipse(emin, emax, ctx.rmin, ctx.rmax)
                    }
                    SpatialMarqueeShape::Rect => {
                        if kind == SpatialEntityKind::Ellipse as u32 {
                            rect_intersects_ellipse(ctx.rmin, ctx.rmax, emin, emax)
                        } else {
                            true
                        }
                    }
                }
            }
        }
    }
}

#[cfg(feature = "gpu")]
#[repr(C)]
#[derive(Clone, Copy, Default, Pod, Zeroable)]
struct GpuSpatialIndexParams {
    scene_bounds: [f32; 4],
    counts: [u32; 4],
    grid_info: [u32; 4],
    query_counts: [u32; 4],
    inv_camera_row0: [f32; 4],
    inv_camera_row1: [f32; 4],
    grid_bases: [u32; 4],
    refit_range: [u32; 4],
}

#[cfg(feature = "gpu")]
const _: () = assert!(size_of::<GpuSpatialIndexParams>() == 128);

#[cfg(feature = "gpu")]
#[repr(C)]
#[derive(Clone, Copy, Default, Pod, Zeroable)]
struct GpuSpatialPointQuery {
    x: f32,
    y: f32,
    pick_tolerance: f32,
    filter_mask: u32,
}

#[cfg(feature = "gpu")]
#[repr(C)]
#[derive(Clone, Copy, Default, Pod, Zeroable)]
struct GpuSpatialRadiusQuery {
    x: f32,
    y: f32,
    radius: f32,
    filter_mask: u32,
}

#[cfg(feature = "gpu")]
#[repr(C)]
#[derive(Clone, Copy, Default, Pod, Zeroable)]
struct GpuSpatialMarqueeQuery {
    rect_bounds: [f32; 4],
    options: [u32; 4],
    inv_camera_row0: [f32; 4],
    inv_camera_row1: [f32; 4],
}

#[cfg(feature = "gpu")]
#[repr(C)]
#[derive(Clone, Copy, Default, Pod, Zeroable)]
struct GpuSpatialMarqueeHeader {
    total_matches: u32,
    overflow_count: u32,
    capacity: u32,
    reserved: u32,
}

#[cfg(feature = "gpu")]
struct GpuBufferSlot {
    buffer: Option<wgpu::Buffer>,
    capacity: u64,
}

#[cfg(feature = "gpu")]
impl GpuBufferSlot {
    fn new() -> Self {
        Self {
            buffer: None,
            capacity: 0,
        }
    }

    fn ensure(
        &mut self,
        device: &wgpu::Device,
        label: &str,
        usage: wgpu::BufferUsages,
        required_bytes: u64,
    ) -> (&wgpu::Buffer, bool) {
        let aligned = ((required_bytes + 15) & !15).max(64);
        let reallocated = self.buffer.is_none() || self.capacity < aligned;
        if reallocated {
            let next_cap = ((aligned.max(self.capacity.saturating_mul(2)) + 15) & !15).max(64);
            self.capacity = next_cap;
            self.buffer = None;
        }
        let cap = self.capacity;
        let buf = self.buffer.get_or_insert_with(|| {
            device.create_buffer(&wgpu::BufferDescriptor {
                label: Some(label),
                size: cap,
                usage,
                mapped_at_creation: false,
            })
        });
        (buf, reallocated)
    }

    fn buffer(&self) -> &wgpu::Buffer {
        self.buffer.as_ref().expect("buffer initialized")
    }
}

#[cfg(feature = "gpu")]
#[cfg_attr(target_arch = "wasm32", allow(dead_code))]
struct GpuResources {
    scene_dirty: bool,
    bvh_dirty: bool,
    groups_dirty: bool,
    refit_map_dirty: bool,
    packed_grid_offsets_base: u32,
    packed_grid_entries_base: u32,
    packed_grid_offsets_len: u32,
    packed_grid_entries_len: u32,
    buf_params: GpuBufferSlot,
    buf_entities: GpuBufferSlot,
    buf_spans: GpuBufferSlot,
    buf_segments: GpuBufferSlot,
    buf_bvh_nodes: GpuBufferSlot,
    buf_packed_indices: GpuBufferSlot,
    buf_groups: GpuBufferSlot,
    buf_refit_nodes: GpuBufferSlot,
    buf_refit_params_staging: GpuBufferSlot,
    buf_point_queries: GpuBufferSlot,
    buf_point_results: GpuBufferSlot,
    buf_point_readback: GpuBufferSlot,
    buf_marquee_query: GpuBufferSlot,
    buf_marquee_output: GpuBufferSlot,
    buf_marquee_readback: GpuBufferSlot,
    buf_radius_queries: GpuBufferSlot,
    buf_radius_results: GpuBufferSlot,
    buf_radius_readback: GpuBufferSlot,
    bg_group0: Option<wgpu::BindGroup>,
    bg_point: Option<wgpu::BindGroup>,
    bg_marquee: Option<wgpu::BindGroup>,
    bg_radius: Option<wgpu::BindGroup>,
    bg_refit: Option<wgpu::BindGroup>,
}

#[cfg(feature = "gpu")]
impl GpuResources {
    fn new(device: &wgpu::Device) -> Self {
        let mut buf_params = GpuBufferSlot::new();
        buf_params.ensure(
            device,
            "ProGPU SpatialIndex Params",
            wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            size_of::<GpuSpatialIndexParams>() as u64,
        );
        let mut buf_marquee_query = GpuBufferSlot::new();
        buf_marquee_query.ensure(
            device,
            "ProGPU SpatialIndex MarqueeQuery",
            wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            size_of::<GpuSpatialMarqueeQuery>() as u64,
        );
        Self {
            scene_dirty: true,
            bvh_dirty: true,
            groups_dirty: true,
            refit_map_dirty: true,
            packed_grid_offsets_base: 0,
            packed_grid_entries_base: 0,
            packed_grid_offsets_len: 0,
            packed_grid_entries_len: 0,
            buf_params,
            buf_entities: GpuBufferSlot::new(),
            buf_spans: GpuBufferSlot::new(),
            buf_segments: GpuBufferSlot::new(),
            buf_bvh_nodes: GpuBufferSlot::new(),
            buf_packed_indices: GpuBufferSlot::new(),
            buf_groups: GpuBufferSlot::new(),
            buf_refit_nodes: GpuBufferSlot::new(),
            buf_refit_params_staging: GpuBufferSlot::new(),
            buf_point_queries: GpuBufferSlot::new(),
            buf_point_results: GpuBufferSlot::new(),
            buf_point_readback: GpuBufferSlot::new(),
            buf_marquee_query,
            buf_marquee_output: GpuBufferSlot::new(),
            buf_marquee_readback: GpuBufferSlot::new(),
            buf_radius_queries: GpuBufferSlot::new(),
            buf_radius_results: GpuBufferSlot::new(),
            buf_radius_readback: GpuBufferSlot::new(),
            bg_group0: None,
            bg_point: None,
            bg_marquee: None,
            bg_radius: None,
            bg_refit: None,
        }
    }
}

/// GPU-backed persistent spatial index using compiled `wgpu::ComputePipeline`s from
/// [`SPATIAL_INDEX_WGSL`], reusing grow-only storage buffers and executing compute dispatches
/// with staging readback on native targets.
#[cfg(feature = "gpu")]
#[cfg_attr(target_arch = "wasm32", allow(dead_code))]
pub struct GpuSpatialIndex {
    device: wgpu::Device,
    queue: wgpu::Queue,
    cpu: SpatialIndex,
    shader: wgpu::ShaderModule,
    group0_layout: wgpu::BindGroupLayout,
    point_g1_layout: wgpu::BindGroupLayout,
    marquee_g1_layout: wgpu::BindGroupLayout,
    radius_g1_layout: wgpu::BindGroupLayout,
    refit_g1_layout: wgpu::BindGroupLayout,
    pipeline_point_batch: wgpu::ComputePipeline,
    pipeline_point_grid_batch: wgpu::ComputePipeline,
    pipeline_marquee: wgpu::ComputePipeline,
    pipeline_radius: wgpu::ComputePipeline,
    pipeline_refit_leaves: wgpu::ComputePipeline,
    pipeline_refit_internal: wgpu::ComputePipeline,
    gpu_dispatch_active: bool,
    gpu: std::sync::Mutex<GpuResources>,
}

#[cfg(feature = "gpu")]
impl GpuSpatialIndex {
    /// Creates a GPU-backed spatial index, compiles [`SPATIAL_INDEX_WGSL`], and builds all compute pipelines.
    pub fn new(device: wgpu::Device, queue: wgpu::Queue) -> Self {
        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU GpuSpatialIndex.wgsl"),
            source: wgpu::ShaderSource::Wgsl(SPATIAL_INDEX_WGSL.into()),
        });

        let group0_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU SpatialIndex Group0"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 0,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 1,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 2,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 3,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 5,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 6,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });

        let point_g1_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU SpatialIndex Point G1"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 6,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 7,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });

        let marquee_g1_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU SpatialIndex Marquee G1"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 8,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 9,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });

        let radius_g1_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU SpatialIndex Radius G1"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 10,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: true },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 11,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
            ],
        });

        let refit_g1_layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU SpatialIndex Refit G1"),
            entries: &[wgpu::BindGroupLayoutEntry {
                binding: 1,
                visibility: wgpu::ShaderStages::COMPUTE,
                ty: wgpu::BindingType::Buffer {
                    ty: wgpu::BufferBindingType::Storage { read_only: true },
                    has_dynamic_offset: false,
                    min_binding_size: None,
                },
                count: None,
            }],
        });

        let make_pl = |label: &str, g1: &wgpu::BindGroupLayout| {
            device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some(label),
                bind_group_layouts: &[Some(&group0_layout), Some(g1)],
                immediate_size: 0,
            })
        };
        let point_pl = make_pl("ProGPU SpatialIndex Point PL", &point_g1_layout);
        let marquee_pl = make_pl("ProGPU SpatialIndex Marquee PL", &marquee_g1_layout);
        let radius_pl = make_pl("ProGPU SpatialIndex Radius PL", &radius_g1_layout);
        let refit_pl = make_pl("ProGPU SpatialIndex Refit PL", &refit_g1_layout);

        let make_cp = |pl: &wgpu::PipelineLayout, entry: &str| {
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some(entry),
                layout: Some(pl),
                module: &shader,
                entry_point: Some(entry),
                compilation_options: Default::default(),
                cache: None,
            })
        };
        let pipeline_point_batch = make_cp(&point_pl, "cs_query_point_batch");
        let pipeline_point_grid_batch = make_cp(&point_pl, "cs_query_point_grid_batch");
        let pipeline_marquee = make_cp(&marquee_pl, "cs_query_marquee");
        let pipeline_radius = make_cp(&radius_pl, "cs_query_radius_snap");
        let pipeline_refit_leaves = make_cp(&refit_pl, "cs_refit_bvh_leaves");
        let pipeline_refit_internal = make_cp(&refit_pl, "cs_refit_bvh_internal_level");

        let gpu_resources = GpuResources::new(&device);
        let gpu_dispatch_active = !cfg!(target_arch = "wasm32");

        Self {
            device,
            queue,
            cpu: SpatialIndex::new(),
            shader,
            group0_layout,
            point_g1_layout,
            marquee_g1_layout,
            radius_g1_layout,
            refit_g1_layout,
            pipeline_point_batch,
            pipeline_point_grid_batch,
            pipeline_marquee,
            pipeline_radius,
            pipeline_refit_leaves,
            pipeline_refit_internal,
            gpu_dispatch_active,
            gpu: std::sync::Mutex::new(gpu_resources),
        }
    }

    /// Returns the compiled `wgpu::ShaderModule` for `GpuSpatialIndex.wgsl`.
    pub fn shader_module(&self) -> &wgpu::ShaderModule {
        &self.shader
    }

    /// Atomically validates and uploads compact entities, spans, and segments.
    pub fn try_upload_entities(
        &mut self,
        entities: &[SpatialEntity],
        spans: &[SpatialEntitySpan],
        segments: &[SpatialSegment],
    ) -> Result<(), &'static str> {
        let had_topology = self.cpu.has_built_blas && !self.cpu.topology_dirty;
        self.cpu.try_upload_entities(entities, spans, segments)?;
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        g.scene_dirty = true;
        if !had_topology || self.cpu.topology_dirty {
            g.bvh_dirty = true;
            g.groups_dirty = true;
            g.refit_map_dirty = true;
        }
        Ok(())
    }

    /// Uploads compact entities, spans, and segments atomically (marks GPU buffers dirty without reallocating).
    pub fn upload_entities(
        &mut self,
        entities: &[SpatialEntity],
        spans: &[SpatialEntitySpan],
        segments: &[SpatialSegment],
    ) -> bool {
        self.try_upload_entities(entities, spans, segments).is_ok()
    }

    /// Upserts a 2-level TLAS group instance without rebuilding entity BLAS.
    pub fn upsert_group_tlas(&mut self, desc: SpatialGroupTlasDesc) -> Option<usize> {
        let idx = self.cpu.upsert_group_tlas(desc)?;
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        g.groups_dirty = true;
        Some(idx)
    }

    /// Removes a retained TLAS group by `group_id`.
    pub fn remove_group_tlas(&mut self, group_id: u32) -> bool {
        let removed = self.cpu.remove_group_tlas(group_id);
        if removed {
            let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
            g.groups_dirty = true;
            g.scene_dirty = true;
        }
        removed
    }

    /// Removes all retained TLAS groups.
    pub fn clear_groups(&mut self) {
        self.cpu.clear_groups();
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        g.groups_dirty = true;
        g.scene_dirty = true;
    }

    /// Builds or refits the LBVH and optional CSR tiled grid, dispatching level-by-level GPU refit when applicable.
    pub fn build_or_refit(&mut self, refit_only: bool, enable_tiled_grid: bool) {
        let can_refit = refit_only
            && self.cpu.has_built_blas
            && !self.cpu.topology_dirty
            && !self.cpu.bvh_nodes.is_empty()
            && self.cpu.groups.iter().all(|g| g.blas_built);

        if can_refit && self.gpu_dispatch_active {
            let gpu_refitted = self.dispatch_gpu_refit();
            self.cpu.build_or_refit(true, enable_tiled_grid);
            let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
            g.groups_dirty = true;
            if !gpu_refitted || enable_tiled_grid {
                g.bvh_dirty = true;
            }
            return;
        }

        self.cpu.build_or_refit(refit_only, enable_tiled_grid);
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        g.scene_dirty = true;
        g.bvh_dirty = true;
        g.groups_dirty = true;
        g.refit_map_dirty = true;
    }

    /// Queries the single topmost hit at `query`, executing on GPU compute when available.
    pub fn query_point(&self, query: SpatialPointQuery) -> Option<SpatialHitResult> {
        let _ = resolve_point_query(query)?;
        #[cfg(not(target_arch = "wasm32"))]
        if self.gpu_dispatch_active
            && let Some(hits) = self.dispatch_gpu_point_batch(&[query])
        {
            return hits.into_iter().next().filter(|h| h.is_hit());
        }
        self.cpu.query_point(query)
    }

    /// Queries all hits at `query`, ordered by strict total order.
    pub fn query_point_all(&self, query: SpatialPointQuery) -> Vec<SpatialHitResult> {
        self.cpu.query_point_all(query)
    }

    /// Executes a batch of hover queries in a single GPU compute dispatch when available.
    pub fn query_hover_batch(&self, queries: &[SpatialPointQuery]) -> Vec<SpatialHitResult> {
        if queries.is_empty() {
            return Vec::new();
        }
        #[cfg(not(target_arch = "wasm32"))]
        if self.gpu_dispatch_active
            && queries.iter().all(|&q| resolve_point_query(q).is_some())
            && let Some(hits) = self.dispatch_gpu_point_batch(queries)
        {
            return hits;
        }
        self.cpu.query_hover_batch(queries)
    }

    /// Executes a Window or Crossing marquee query on GPU compute with unlimited capacity.
    pub fn query_marquee(&self, query: SpatialMarqueeQuery) -> Vec<SpatialHitResult> {
        if build_marquee_context(query).is_none() {
            return Vec::new();
        }
        #[cfg(not(target_arch = "wasm32"))]
        if self.gpu_dispatch_active
            && let Some(mut hits) = self.dispatch_gpu_marquee(query)
        {
            sort_hits_descending(&mut hits);
            return hits;
        }
        self.cpu.query_marquee(query)
    }

    /// Executes a nearest-entity radius snap query on GPU compute when available.
    pub fn query_radius_snap(&self, query: SpatialRadiusQuery) -> Option<SpatialHitResult> {
        let _ = resolve_radius_query(query)?;
        #[cfg(not(target_arch = "wasm32"))]
        if self.gpu_dispatch_active
            && let Some(hit) = self.dispatch_gpu_radius(query)
        {
            return hit.is_hit().then_some(hit);
        }
        self.cpu.query_radius_snap(query)
    }

    /// Returns index statistics, reporting `uses_gpu_backend = true` only when GPU compute pipelines execute queries.
    pub fn stats(&self) -> SpatialIndexStats {
        let mut s = self.cpu.stats();
        s.uses_gpu_backend = self.gpu_dispatch_active;
        s
    }

    fn build_gpu_params(
        &self,
        g: &GpuResources,
        point_query_count: u32,
        radius_query_count: u32,
        inv_camera: Option<SpatialAffine2D>,
        use_grid_bounds: bool,
        refit_range: [u32; 4],
    ) -> GpuSpatialIndexParams {
        let (bmin, bmax) = if use_grid_bounds && self.cpu.grid_width > 0 && self.cpu.grid_height > 0
        {
            (self.cpu.grid_min, self.cpu.grid_max)
        } else {
            (self.cpu.scene_min, self.cpu.scene_max)
        };
        let (row0, row1) = match inv_camera {
            Some(inv) => (
                [inv.m11, inv.m21, inv.m31, 1.0],
                [inv.m12, inv.m22, inv.m32, 0.0],
            ),
            None => ([1.0, 0.0, 0.0, 0.0], [0.0, 1.0, 0.0, 0.0]),
        };
        GpuSpatialIndexParams {
            scene_bounds: [bmin[0], bmin[1], bmax[0], bmax[1]],
            counts: [
                self.cpu.entities.len() as u32,
                self.cpu.bvh_nodes.len() as u32,
                self.cpu.groups.len() as u32,
                self.cpu.segments.len() as u32,
            ],
            grid_info: [
                self.cpu.grid_width,
                self.cpu.grid_height,
                self.cpu.max_cells_per_entity,
                self.cpu.world_blas_root,
            ],
            query_counts: [
                point_query_count,
                radius_query_count,
                self.cpu.spans.len() as u32,
                0,
            ],
            inv_camera_row0: row0,
            inv_camera_row1: row1,
            grid_bases: [
                g.packed_grid_offsets_base,
                g.packed_grid_entries_base,
                g.packed_grid_offsets_len,
                g.packed_grid_entries_len,
            ],
            refit_range,
        }
    }

    fn sync_gpu_scene_locked(&self, g: &mut GpuResources) {
        let mut g0_realloc = false;
        let storage_dst = wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST;

        if g.scene_dirty || g.bg_group0.is_none() {
            let e_bytes: &[u8] = bytemuck::cast_slice(&self.cpu.entities);
            let (eb, r0) = g.buf_entities.ensure(
                &self.device,
                "ProGPU SpatialIndex Entities",
                storage_dst,
                e_bytes.len() as u64,
            );
            if !e_bytes.is_empty() {
                self.queue.write_buffer(eb, 0, e_bytes);
            }
            let s_bytes: &[u8] = bytemuck::cast_slice(&self.cpu.spans);
            let (sb, r1) = g.buf_spans.ensure(
                &self.device,
                "ProGPU SpatialIndex Spans",
                storage_dst,
                s_bytes.len() as u64,
            );
            if !s_bytes.is_empty() {
                self.queue.write_buffer(sb, 0, s_bytes);
            }
            let seg_bytes: &[u8] = bytemuck::cast_slice(&self.cpu.segments);
            let (segb, r2) = g.buf_segments.ensure(
                &self.device,
                "ProGPU SpatialIndex Segments",
                storage_dst,
                seg_bytes.len() as u64,
            );
            if !seg_bytes.is_empty() {
                self.queue.write_buffer(segb, 0, seg_bytes);
            }
            g0_realloc |= r0 || r1 || r2;
            g.scene_dirty = false;
        }

        if g.bvh_dirty || g.bg_group0.is_none() {
            let bvh_bytes: &[u8] = bytemuck::cast_slice(&self.cpu.bvh_nodes);
            let (bb, r0) = g.buf_bvh_nodes.ensure(
                &self.device,
                "ProGPU SpatialIndex BVH Nodes",
                storage_dst | wgpu::BufferUsages::COPY_SRC,
                bvh_bytes.len() as u64,
            );
            if !bvh_bytes.is_empty() {
                self.queue.write_buffer(bb, 0, bvh_bytes);
            }

            let mut packed = Vec::with_capacity(
                self.cpu.sorted_entity_indices.len()
                    + self.cpu.grid_cell_offsets.len()
                    + self.cpu.grid_cell_entries.len(),
            );
            packed.extend_from_slice(&self.cpu.sorted_entity_indices);
            g.packed_grid_offsets_base = packed.len() as u32;
            g.packed_grid_offsets_len = self.cpu.grid_cell_offsets.len() as u32;
            packed.extend_from_slice(&self.cpu.grid_cell_offsets);
            g.packed_grid_entries_base = packed.len() as u32;
            g.packed_grid_entries_len = self.cpu.grid_cell_entries.len() as u32;
            packed.extend_from_slice(&self.cpu.grid_cell_entries);

            let p_bytes: &[u8] = bytemuck::cast_slice(&packed);
            let (pb, r1) = g.buf_packed_indices.ensure(
                &self.device,
                "ProGPU SpatialIndex Packed Indices",
                storage_dst,
                p_bytes.len() as u64,
            );
            if !p_bytes.is_empty() {
                self.queue.write_buffer(pb, 0, p_bytes);
            }
            g0_realloc |= r0 || r1;
            g.bvh_dirty = false;
        }

        if g.groups_dirty || g.bg_group0.is_none() {
            let insts: Vec<SpatialGroupInstance> =
                self.cpu.groups.iter().map(|gr| gr.instance).collect();
            let g_bytes: &[u8] = bytemuck::cast_slice(&insts);
            let (gb, r0) = g.buf_groups.ensure(
                &self.device,
                "ProGPU SpatialIndex Groups",
                storage_dst,
                g_bytes.len() as u64,
            );
            if !g_bytes.is_empty() {
                self.queue.write_buffer(gb, 0, g_bytes);
            }
            g0_realloc |= r0;
            g.groups_dirty = false;
        }

        if g0_realloc || g.bg_group0.is_none() {
            g.bg_group0 = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU SpatialIndex Group0 BG"),
                layout: &self.group0_layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: g.buf_params.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: g.buf_entities.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: g.buf_spans.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 3,
                        resource: g.buf_segments.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 4,
                        resource: g.buf_bvh_nodes.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 5,
                        resource: g.buf_packed_indices.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 6,
                        resource: g.buf_groups.buffer().as_entire_binding(),
                    },
                ],
            }));
        }
    }

    fn dispatch_gpu_refit(&self) -> bool {
        if self.cpu.bvh_nodes.is_empty() || self.cpu.refit_leaf_count == 0 {
            return false;
        }
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        self.sync_gpu_scene_locked(&mut g);

        let mut rf_realloc = false;
        if g.refit_map_dirty || g.bg_refit.is_none() {
            let bytes: &[u8] = bytemuck::cast_slice(&self.cpu.refit_level_nodes);
            let (rb, r) = g.buf_refit_nodes.ensure(
                &self.device,
                "ProGPU SpatialIndex Refit Nodes",
                wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                bytes.len() as u64,
            );
            if !bytes.is_empty() {
                self.queue.write_buffer(rb, 0, bytes);
            }
            rf_realloc |= r;
            g.refit_map_dirty = false;
        }
        if rf_realloc || g.bg_refit.is_none() {
            g.bg_refit = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU SpatialIndex Refit G1 BG"),
                layout: &self.refit_g1_layout,
                entries: &[wgpu::BindGroupEntry {
                    binding: 1,
                    resource: g.buf_refit_nodes.buffer().as_entire_binding(),
                }],
            }));
        }

        let mut pass_params = Vec::with_capacity(1 + self.cpu.refit_internal_levels.len());
        pass_params.push(self.build_gpu_params(
            &g,
            0,
            0,
            None,
            false,
            [0, self.cpu.refit_leaf_count, 1, 0],
        ));
        for lvl in self.cpu.refit_internal_levels.iter().rev() {
            if lvl.count > 0 {
                pass_params.push(self.build_gpu_params(
                    &g,
                    0,
                    0,
                    None,
                    false,
                    [lvl.start, lvl.count, 1, 0],
                ));
            }
        }
        let stage_bytes: &[u8] = bytemuck::cast_slice(&pass_params);
        let (stage_buf, _) = g.buf_refit_params_staging.ensure(
            &self.device,
            "ProGPU SpatialIndex Refit Params Staging",
            wgpu::BufferUsages::COPY_SRC | wgpu::BufferUsages::COPY_DST,
            stage_bytes.len() as u64,
        );
        self.queue.write_buffer(stage_buf, 0, stage_bytes);

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU SpatialIndex Refit Encoder"),
            });
        let bg0 = g.bg_group0.as_ref().expect("bg0");
        let bg_rf = g.bg_refit.as_ref().expect("bg_refit");
        let stride = size_of::<GpuSpatialIndexParams>() as u64;
        for (i, p) in pass_params.iter().enumerate() {
            encoder.copy_buffer_to_buffer(
                g.buf_refit_params_staging.buffer(),
                i as u64 * stride,
                g.buf_params.buffer(),
                0,
                stride,
            );
            let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU SpatialIndex Refit Pass"),
                timestamp_writes: None,
            });
            pass.set_pipeline(if i == 0 {
                &self.pipeline_refit_leaves
            } else {
                &self.pipeline_refit_internal
            });
            pass.set_bind_group(0, bg0, &[]);
            pass.set_bind_group(1, bg_rf, &[]);
            pass.dispatch_workgroups(p.refit_range[1].div_ceil(64).max(1), 1, 1);
        }
        self.queue.submit(Some(encoder.finish()));
        true
    }

    #[cfg(not(target_arch = "wasm32"))]
    fn readback_sync(
        &self,
        src: &wgpu::Buffer,
        readback: &mut GpuBufferSlot,
        label: &str,
        bytes: usize,
    ) -> Option<Vec<u8>> {
        let copy_bytes = ((bytes as u64) + 3) & !3;
        let (rb, _) = readback.ensure(
            &self.device,
            label,
            wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            copy_bytes,
        );
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU SpatialIndex Readback Encoder"),
            });
        encoder.copy_buffer_to_buffer(src, 0, rb, 0, copy_bytes);
        let sub = self.queue.submit(Some(encoder.finish()));

        let status = std::sync::Arc::new(std::sync::Mutex::new(None));
        let status_cb = status.clone();
        rb.slice(..copy_bytes)
            .map_async(wgpu::MapMode::Read, move |res| {
                *status_cb.lock().unwrap_or_else(|e| e.into_inner()) = Some(res);
            });
        self.device
            .poll(wgpu::PollType::Wait {
                submission_index: sub,
                timeout: Some(std::time::Duration::from_secs(30)),
            })
            .ok()?;
        let res = status.lock().unwrap_or_else(|e| e.into_inner()).take()?;
        res.ok()?;
        let data = match rb.slice(..copy_bytes).get_mapped_range() {
            Ok(view) => view,
            Err(_) => {
                rb.unmap();
                return None;
            }
        };
        let out = data[..bytes].to_vec();
        drop(data);
        rb.unmap();
        Some(out)
    }

    #[cfg(not(target_arch = "wasm32"))]
    fn dispatch_gpu_point_batch(
        &self,
        queries: &[SpatialPointQuery],
    ) -> Option<Vec<SpatialHitResult>> {
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        self.sync_gpu_scene_locked(&mut g);

        let first_cam = queries[0].inv_camera;
        let shared_cam = queries.iter().all(|q| q.inv_camera == first_cam);
        let gpu_queries: Vec<GpuSpatialPointQuery> = queries
            .iter()
            .map(|&q| {
                if shared_cam {
                    GpuSpatialPointQuery {
                        x: q.x,
                        y: q.y,
                        pick_tolerance: q.pick_tolerance,
                        filter_mask: q.filter_mask,
                    }
                } else {
                    let (wp, wt) = resolve_point_query(q).unwrap_or(([q.x, q.y], 0.0));
                    GpuSpatialPointQuery {
                        x: wp[0],
                        y: wp[1],
                        pick_tolerance: wt,
                        filter_mask: q.filter_mask,
                    }
                }
            })
            .collect();

        let q_bytes: &[u8] = bytemuck::cast_slice(&gpu_queries);
        let r_bytes = queries.len() * size_of::<SpatialHitResult>();
        let (qb, r0) = g.buf_point_queries.ensure(
            &self.device,
            "ProGPU SpatialIndex PointQueries",
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            q_bytes.len() as u64,
        );
        self.queue.write_buffer(qb, 0, q_bytes);
        let (_, r1) = g.buf_point_results.ensure(
            &self.device,
            "ProGPU SpatialIndex PointResults",
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
            r_bytes as u64,
        );
        if r0 || r1 || g.bg_point.is_none() {
            g.bg_point = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU SpatialIndex Point G1 BG"),
                layout: &self.point_g1_layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 6,
                        resource: g.buf_point_queries.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 7,
                        resource: g.buf_point_results.buffer().as_entire_binding(),
                    },
                ],
            }));
        }

        let use_grid = self.cpu.grid_width > 0
            && self.cpu.grid_height > 0
            && !self.cpu.grid_cell_offsets.is_empty();
        let params = self.build_gpu_params(
            &g,
            queries.len() as u32,
            0,
            if shared_cam { first_cam } else { None },
            use_grid,
            [0; 4],
        );
        self.queue
            .write_buffer(g.buf_params.buffer(), 0, bytemuck::bytes_of(&params));

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU SpatialIndex Point Encoder"),
            });
        {
            let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU SpatialIndex Point Pass"),
                timestamp_writes: None,
            });
            pass.set_pipeline(if use_grid {
                &self.pipeline_point_grid_batch
            } else {
                &self.pipeline_point_batch
            });
            pass.set_bind_group(0, g.bg_group0.as_ref().expect("bg0"), &[]);
            pass.set_bind_group(1, g.bg_point.as_ref().expect("bg_point"), &[]);
            pass.dispatch_workgroups((queries.len() as u32).div_ceil(64), 1, 1);
        }
        self.queue.submit(Some(encoder.finish()));

        let src = g.buf_point_results.buffer().clone();
        let raw = self.readback_sync(
            &src,
            &mut g.buf_point_readback,
            "ProGPU SpatialIndex Point Readback",
            r_bytes,
        )?;
        let hits: &[SpatialHitResult] = bytemuck::cast_slice(&raw);
        Some(hits.to_vec())
    }

    #[cfg(not(target_arch = "wasm32"))]
    fn dispatch_gpu_marquee(&self, query: SpatialMarqueeQuery) -> Option<Vec<SpatialHitResult>> {
        let entity_count = self.cpu.entities.len() as u32;
        if entity_count == 0 {
            return Some(Vec::new());
        }
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        self.sync_gpu_scene_locked(&mut g);

        let (row0, row1) = match query.inv_camera {
            Some(inv) => (
                [inv.m11, inv.m21, inv.m31, 1.0],
                [inv.m12, inv.m22, inv.m32, 0.0],
            ),
            None => ([1.0, 0.0, 0.0, 0.0], [0.0, 1.0, 0.0, 0.0]),
        };
        let mq = GpuSpatialMarqueeQuery {
            rect_bounds: [
                query.min[0].min(query.max[0]),
                query.min[1].min(query.max[1]),
                query.min[0].max(query.max[0]),
                query.min[1].max(query.max[1]),
            ],
            options: [query.mode as u32, query.shape as u32, query.filter_mask, 0],
            inv_camera_row0: row0,
            inv_camera_row1: row1,
        };
        let params = self.build_gpu_params(&g, 0, 0, None, false, [0; 4]);
        self.queue
            .write_buffer(g.buf_params.buffer(), 0, bytemuck::bytes_of(&params));
        self.queue
            .write_buffer(g.buf_marquee_query.buffer(), 0, bytemuck::bytes_of(&mq));

        let mut cap = entity_count.clamp(1, 4096);
        for attempt in 0..2 {
            let out_bytes = size_of::<GpuSpatialMarqueeHeader>()
                + (cap as usize) * size_of::<SpatialHitResult>();
            let (_, r0) = g.buf_marquee_output.ensure(
                &self.device,
                "ProGPU SpatialIndex MarqueeOutput",
                wgpu::BufferUsages::STORAGE
                    | wgpu::BufferUsages::COPY_DST
                    | wgpu::BufferUsages::COPY_SRC,
                out_bytes as u64,
            );
            if r0 || g.bg_marquee.is_none() {
                g.bg_marquee = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                    label: Some("ProGPU SpatialIndex Marquee G1 BG"),
                    layout: &self.marquee_g1_layout,
                    entries: &[
                        wgpu::BindGroupEntry {
                            binding: 8,
                            resource: g.buf_marquee_query.buffer().as_entire_binding(),
                        },
                        wgpu::BindGroupEntry {
                            binding: 9,
                            resource: g.buf_marquee_output.buffer().as_entire_binding(),
                        },
                    ],
                }));
            }
            let init_hdr = GpuSpatialMarqueeHeader {
                total_matches: 0,
                overflow_count: 0,
                capacity: cap,
                reserved: 0,
            };
            self.queue.write_buffer(
                g.buf_marquee_output.buffer(),
                0,
                bytemuck::bytes_of(&init_hdr),
            );

            let mut encoder = self
                .device
                .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                    label: Some("ProGPU SpatialIndex Marquee Encoder"),
                });
            {
                let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                    label: Some("ProGPU SpatialIndex Marquee Pass"),
                    timestamp_writes: None,
                });
                pass.set_pipeline(&self.pipeline_marquee);
                pass.set_bind_group(0, g.bg_group0.as_ref().expect("bg0"), &[]);
                pass.set_bind_group(1, g.bg_marquee.as_ref().expect("bg_marquee"), &[]);
                pass.dispatch_workgroups(entity_count.div_ceil(64), 1, 1);
            }
            self.queue.submit(Some(encoder.finish()));

            let src = g.buf_marquee_output.buffer().clone();
            let raw = self.readback_sync(
                &src,
                &mut g.buf_marquee_readback,
                "ProGPU SpatialIndex Marquee Readback",
                out_bytes,
            )?;
            let hdr: GpuSpatialMarqueeHeader =
                *bytemuck::from_bytes(&raw[..size_of::<GpuSpatialMarqueeHeader>()]);
            if hdr.overflow_count > 0 && attempt == 0 && hdr.total_matches > cap {
                cap = hdr.total_matches;
                continue;
            }
            let stored = hdr.total_matches.min(cap) as usize;
            let body = &raw[size_of::<GpuSpatialMarqueeHeader>()
                ..size_of::<GpuSpatialMarqueeHeader>() + stored * size_of::<SpatialHitResult>()];
            let hits: &[SpatialHitResult] = bytemuck::cast_slice(body);
            return Some(hits.to_vec());
        }
        None
    }

    #[cfg(not(target_arch = "wasm32"))]
    fn dispatch_gpu_radius(&self, query: SpatialRadiusQuery) -> Option<SpatialHitResult> {
        let mut g = self.gpu.lock().unwrap_or_else(|e| e.into_inner());
        self.sync_gpu_scene_locked(&mut g);

        let rq = GpuSpatialRadiusQuery {
            x: query.x,
            y: query.y,
            radius: query.radius,
            filter_mask: query.filter_mask,
        };
        let (qb, r0) = g.buf_radius_queries.ensure(
            &self.device,
            "ProGPU SpatialIndex RadiusQueries",
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            size_of::<GpuSpatialRadiusQuery>() as u64,
        );
        self.queue.write_buffer(qb, 0, bytemuck::bytes_of(&rq));
        let (_, r1) = g.buf_radius_results.ensure(
            &self.device,
            "ProGPU SpatialIndex RadiusResults",
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
            size_of::<SpatialHitResult>() as u64,
        );
        if r0 || r1 || g.bg_radius.is_none() {
            g.bg_radius = Some(self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("ProGPU SpatialIndex Radius G1 BG"),
                layout: &self.radius_g1_layout,
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 10,
                        resource: g.buf_radius_queries.buffer().as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 11,
                        resource: g.buf_radius_results.buffer().as_entire_binding(),
                    },
                ],
            }));
        }

        let params = self.build_gpu_params(&g, 0, 1, query.inv_camera, false, [0; 4]);
        self.queue
            .write_buffer(g.buf_params.buffer(), 0, bytemuck::bytes_of(&params));

        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU SpatialIndex Radius Encoder"),
            });
        {
            let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
                label: Some("ProGPU SpatialIndex Radius Pass"),
                timestamp_writes: None,
            });
            pass.set_pipeline(&self.pipeline_radius);
            pass.set_bind_group(0, g.bg_group0.as_ref().expect("bg0"), &[]);
            pass.set_bind_group(1, g.bg_radius.as_ref().expect("bg_radius"), &[]);
            pass.dispatch_workgroups(1, 1, 1);
        }
        self.queue.submit(Some(encoder.finish()));

        let src = g.buf_radius_results.buffer().clone();
        let raw = self.readback_sync(
            &src,
            &mut g.buf_radius_readback,
            "ProGPU SpatialIndex Radius Readback",
            size_of::<SpatialHitResult>(),
        )?;
        let hit: SpatialHitResult = *bytemuck::from_bytes(&raw);
        Some(hit)
    }
}

#[derive(Clone, Copy)]
struct ClosestPoint {
    point: [f32; 2],
    dist_sq: f32,
    inside: bool,
    inside_strict: bool,
    stroke_hw: f32,
}

#[inline]
fn clamp_cell(coord: f32, dim: u32) -> u32 {
    let floored = coord.floor();
    if floored <= 0.0 {
        0
    } else {
        floored.min((dim - 1) as f32) as u32
    }
}

#[inline]
fn resolve_point_query(query: SpatialPointQuery) -> Option<([f32; 2], f32)> {
    if !query.x.is_finite()
        || !query.y.is_finite()
        || !query.pick_tolerance.is_finite()
        || query.pick_tolerance < 0.0
    {
        return None;
    }
    match query.inv_camera {
        Some(inv) => {
            if !inv.is_finite() {
                return None;
            }
            Some((
                inv.transform_point([query.x, query.y]),
                query.pick_tolerance * inv.max_scale(),
            ))
        }
        None => Some(([query.x, query.y], query.pick_tolerance)),
    }
}

#[inline]
fn resolve_radius_query(query: SpatialRadiusQuery) -> Option<([f32; 2], f32)> {
    if !query.x.is_finite()
        || !query.y.is_finite()
        || !query.radius.is_finite()
        || query.radius < 0.0
    {
        return None;
    }
    match query.inv_camera {
        Some(inv) => {
            if !inv.is_finite() {
                return None;
            }
            Some((
                inv.transform_point([query.x, query.y]),
                query.radius * inv.max_scale(),
            ))
        }
        None => Some(([query.x, query.y], query.radius)),
    }
}

fn build_marquee_context(query: SpatialMarqueeQuery) -> Option<MarqueeContext> {
    if !query.min[0].is_finite()
        || !query.min[1].is_finite()
        || !query.max[0].is_finite()
        || !query.max[1].is_finite()
    {
        return None;
    }
    let qmin = [
        query.min[0].min(query.max[0]),
        query.min[1].min(query.max[1]),
    ];
    let qmax = [
        query.min[0].max(query.max[0]),
        query.min[1].max(query.max[1]),
    ];
    let mut ctx = MarqueeContext {
        qmin,
        qmax,
        rmin: qmin,
        rmax: qmax,
        q0: qmin,
        q1: [qmax[0], qmin[1]],
        q2: qmax,
        q3: [qmin[0], qmax[1]],
        fwd_cam: SpatialAffine2D::IDENTITY,
        fwd_cam_max_scale: 1.0,
        rotated_cam: false,
        mode: query.mode,
        shape: query.shape,
    };
    if let Some(inv) = query.inv_camera {
        if !inv.is_finite() {
            return None;
        }
        let fwd = inv.invert()?;
        ctx.fwd_cam = fwd;
        ctx.fwd_cam_max_scale = fwd.max_scale();
        ctx.rotated_cam = inv.m12.abs() > 1e-6 || inv.m21.abs() > 1e-6;
        ctx.q0 = inv.transform_point(ctx.q0);
        ctx.q1 = inv.transform_point(ctx.q1);
        ctx.q2 = inv.transform_point(ctx.q2);
        ctx.q3 = inv.transform_point(ctx.q3);
        ctx.rmin = [
            ctx.q0[0].min(ctx.q1[0]).min(ctx.q2[0]).min(ctx.q3[0]),
            ctx.q0[1].min(ctx.q1[1]).min(ctx.q2[1]).min(ctx.q3[1]),
        ];
        ctx.rmax = [
            ctx.q0[0].max(ctx.q1[0]).max(ctx.q2[0]).max(ctx.q3[0]),
            ctx.q0[1].max(ctx.q1[1]).max(ctx.q2[1]).max(ctx.q3[1]),
        ];
    }
    Some(ctx)
}

#[inline]
fn group_inv_affine(g: &SpatialGroupInstance) -> SpatialAffine2D {
    SpatialAffine2D {
        m11: g.inv_m11,
        m12: g.inv_m12,
        m21: g.inv_m21,
        m22: g.inv_m22,
        m31: g.inv_m31,
        m32: g.inv_m32,
    }
}

#[inline]
fn entity_passes_filter(entity: SpatialEntity, filter_mask: u32) -> bool {
    if (entity.kind_flags & (SPATIAL_ENTITY_FLAG_HIDDEN | SPATIAL_ENTITY_FLAG_NON_PICKABLE)) != 0 {
        return false;
    }
    if filter_mask != 0 && (entity.kind_flags & filter_mask) == 0 {
        return false;
    }
    true
}

#[inline]
fn expand_bits_15(v_in: u32) -> u32 {
    let mut v = v_in & 0x0000_7FFF;
    v = (v | (v << 8)) & 0x00FF_00FF;
    v = (v | (v << 4)) & 0x0F0F_0F0F;
    v = (v | (v << 2)) & 0x3333_3333;
    v = (v | (v << 1)) & 0x5555_5555;
    v
}

#[inline]
fn morton_encode_2d(nx: f32, ny: f32) -> u32 {
    let ix = (nx.clamp(0.0, 1.0) * 32767.0).min(32767.0) as u32;
    let iy = (ny.clamp(0.0, 1.0) * 32767.0).min(32767.0) as u32;
    expand_bits_15(ix) | (expand_bits_15(iy) << 1)
}

#[inline]
fn world_tolerance_accepts(
    world_pt: [f32; 2],
    world_tol: f32,
    to_world: Option<SpatialAffine2D>,
    info: ClosestPoint,
) -> bool {
    if !info.inside {
        return false;
    }
    let Some(tw) = to_world else {
        return true;
    };
    if info.inside_strict {
        return true;
    }
    let wh = tw.transform_point(info.point);
    let dx = world_pt[0] - wh[0];
    let dy = world_pt[1] - wh[1];
    let world_dist = (dx * dx + dy * dy).sqrt();
    let local_dist = info.dist_sq.sqrt();
    let boundary_scale = if info.stroke_hw > 0.0 {
        (1.0 - info.stroke_hw / local_dist.max(1e-12)).max(0.0)
    } else {
        1.0
    };
    world_dist * boundary_scale <= world_tol
}

/// Strict total order: `z_order DESC`, `distance ASC`, `entity_id DESC`, `entity_index DESC`.
#[inline]
fn is_better_point_hit(cand: SpatialHitResult, best: SpatialHitResult) -> bool {
    if !best.is_hit() {
        return true;
    }
    if cand.z_order != best.z_order {
        return cand.z_order > best.z_order;
    }
    if cand.distance != best.distance {
        return cand.distance < best.distance;
    }
    if cand.entity_id != best.entity_id {
        return cand.entity_id > best.entity_id;
    }
    cand.entity_index > best.entity_index
}

/// Strict total order for radius snap: `distance ASC`, `z_order DESC`, `entity_id DESC`, `entity_index DESC`.
#[inline]
fn is_better_radius_hit(
    cand_dist: f32,
    cand_z: u32,
    cand_id: u32,
    cand_idx: u32,
    best: SpatialHitResult,
) -> bool {
    if !best.is_hit() {
        return true;
    }
    if cand_dist != best.distance {
        return cand_dist < best.distance;
    }
    if cand_z != best.z_order {
        return cand_z > best.z_order;
    }
    if cand_id != best.entity_id {
        return cand_id > best.entity_id;
    }
    cand_idx > best.entity_index
}

fn sort_hits_descending(hits: &mut [SpatialHitResult]) {
    hits.sort_by(|a, b| {
        b.z_order
            .cmp(&a.z_order)
            .then_with(|| a.distance.total_cmp(&b.distance))
            .then_with(|| b.entity_id.cmp(&a.entity_id))
            .then_with(|| b.entity_index.cmp(&a.entity_index))
    });
}

#[inline]
fn cross2(a: [f32; 2], b: [f32; 2]) -> f32 {
    a[0] * b[1] - a[1] * b[0]
}

#[inline]
fn point_to_aabb_dist_sq(pt: [f32; 2], bmin: [f32; 2], bmax: [f32; 2]) -> f32 {
    let cx = pt[0].clamp(bmin[0], bmax[0]);
    let cy = pt[1].clamp(bmin[1], bmax[1]);
    let dx = pt[0] - cx;
    let dy = pt[1] - cy;
    dx * dx + dy * dy
}

#[inline]
fn point_in_rect(pt: [f32; 2], rmin: [f32; 2], rmax: [f32; 2]) -> bool {
    pt[0] >= rmin[0] && pt[0] <= rmax[0] && pt[1] >= rmin[1] && pt[1] <= rmax[1]
}

#[inline]
fn rect_intersects_rect(
    a_min: [f32; 2],
    a_max: [f32; 2],
    b_min: [f32; 2],
    b_max: [f32; 2],
) -> bool {
    a_max[0] >= b_min[0] && a_min[0] <= b_max[0] && a_max[1] >= b_min[1] && a_min[1] <= b_max[1]
}

#[inline]
fn rect_contains_rect(
    outer_min: [f32; 2],
    outer_max: [f32; 2],
    inner_min: [f32; 2],
    inner_max: [f32; 2],
) -> bool {
    inner_min[0] >= outer_min[0]
        && inner_max[0] <= outer_max[0]
        && inner_min[1] >= outer_min[1]
        && inner_max[1] <= outer_max[1]
}

#[inline]
fn point_in_triangle(p: [f32; 2], a: [f32; 2], b: [f32; 2], c: [f32; 2]) -> bool {
    let d0 = cross2([b[0] - a[0], b[1] - a[1]], [p[0] - a[0], p[1] - a[1]]);
    let d1 = cross2([c[0] - b[0], c[1] - b[1]], [p[0] - b[0], p[1] - b[1]]);
    let d2 = cross2([a[0] - c[0], a[1] - c[1]], [p[0] - c[0], p[1] - c[1]]);
    let has_neg = d0 < 0.0 || d1 < 0.0 || d2 < 0.0;
    let has_pos = d0 > 0.0 || d1 > 0.0 || d2 > 0.0;
    !(has_neg && has_pos)
}

#[inline]
fn point_in_quad(p: [f32; 2], q: [[f32; 2]; 4]) -> bool {
    point_in_triangle(p, q[0], q[1], q[2]) || point_in_triangle(p, q[0], q[2], q[3])
}

#[inline]
fn point_in_ellipse(pt: [f32; 2], emin: [f32; 2], emax: [f32; 2]) -> bool {
    let rx = 0.5 * (emax[0] - emin[0]);
    let ry = 0.5 * (emax[1] - emin[1]);
    if rx <= 1e-8 || ry <= 1e-8 {
        return point_in_rect(pt, emin, emax);
    }
    let cx = 0.5 * (emin[0] + emax[0]);
    let cy = 0.5 * (emin[1] + emax[1]);
    let nx = (pt[0] - cx) / rx;
    let ny = (pt[1] - cy) / ry;
    nx * nx + ny * ny <= 1.0
}

#[inline]
fn rect_intersects_ellipse(rmin: [f32; 2], rmax: [f32; 2], emin: [f32; 2], emax: [f32; 2]) -> bool {
    let rx = 0.5 * (emax[0] - emin[0]);
    let ry = 0.5 * (emax[1] - emin[1]);
    if rx <= 1e-8 || ry <= 1e-8 {
        return rect_intersects_rect(rmin, rmax, emin, emax);
    }
    let cx = 0.5 * (emin[0] + emax[0]);
    let cy = 0.5 * (emin[1] + emax[1]);
    let qx = cx.clamp(rmin[0], rmax[0]);
    let qy = cy.clamp(rmin[1], rmax[1]);
    let nx = (qx - cx) / rx;
    let ny = (qy - cy) / ry;
    nx * nx + ny * ny <= 1.0
}

fn closest_point_on_line(pt: [f32; 2], p0: [f32; 2], p1: [f32; 2]) -> ClosestPoint {
    let abx = p1[0] - p0[0];
    let aby = p1[1] - p0[1];
    let len_sq = abx * abx + aby * aby;
    let t = if len_sq > 1e-12 {
        (((pt[0] - p0[0]) * abx + (pt[1] - p0[1]) * aby) / len_sq).clamp(0.0, 1.0)
    } else {
        0.0
    };
    let px = p0[0] + abx * t;
    let py = p0[1] + aby * t;
    let dx = pt[0] - px;
    let dy = pt[1] - py;
    ClosestPoint {
        point: [px, py],
        dist_sq: dx * dx + dy * dy,
        inside: false,
        inside_strict: false,
        stroke_hw: 0.0,
    }
}

/// Iterative safeguarded Newton-bisection (Eberly) closest point on an axis-aligned ellipse.
fn closest_point_on_ellipse(pt: [f32; 2], bmin: [f32; 2], bmax: [f32; 2]) -> ClosestPoint {
    let center = [0.5 * (bmin[0] + bmax[0]), 0.5 * (bmin[1] + bmax[1])];
    let rx = (0.5 * (bmax[0] - bmin[0])).max(0.0);
    let ry = (0.5 * (bmax[1] - bmin[1])).max(0.0);
    if rx <= 1e-6 || ry <= 1e-6 {
        let clamped = [pt[0].clamp(bmin[0], bmax[0]), pt[1].clamp(bmin[1], bmax[1])];
        let dx = pt[0] - clamped[0];
        let dy = pt[1] - clamped[1];
        let d2 = dx * dx + dy * dy;
        return ClosestPoint {
            point: clamped,
            dist_sq: d2,
            inside: d2 == 0.0,
            inside_strict: d2 == 0.0,
            stroke_hw: 0.0,
        };
    }
    let delx = pt[0] - center[0];
    let dely = pt[1] - center[1];
    let nx = delx / rx;
    let ny = dely / ry;
    if nx * nx + ny * ny <= 1.0 {
        return ClosestPoint {
            point: pt,
            dist_sq: 0.0,
            inside: true,
            inside_strict: true,
            stroke_hw: 0.0,
        };
    }

    let sx = if delx >= 0.0 { 1.0 } else { -1.0 };
    let sy = if dely >= 0.0 { 1.0 } else { -1.0 };
    let swapped = ry > rx;
    let (e0, e1, y0, y1) = if swapped {
        (ry, rx, dely.abs(), delx.abs())
    } else {
        (rx, ry, delx.abs(), dely.abs())
    };

    let ratio = e1 / e0;
    let (x0, x1) = if ratio < 1e-5 {
        (y0.min(e0), 0.0)
    } else if y1 > 0.0 {
        if y0 > 0.0 {
            let z0 = y0 / e0;
            let z1 = y1 / e1;
            let r = ratio * ratio;
            let mut lo = 0.0f32.max((z0 - 1.0).max(r * (z1 - 1.0)));
            let mut hi = lo.max((z0 * z0 + z1 * z1).sqrt() - 1.0);
            let mut s = 0.5 * (lo + hi);
            for _ in 0..12 {
                let a = z0 / (s + 1.0);
                let b = (r * z1) / (s + r);
                let g = a * a + b * b - 1.0;
                if g.abs() <= 1e-6 {
                    break;
                }
                if g > 0.0 {
                    lo = s;
                } else {
                    hi = s;
                }
                let dg = -2.0 * ((a * a) / (s + 1.0) + (b * b) / (s + r));
                let s_newton = s - g / dg.min(-1e-12);
                if s_newton > lo && s_newton < hi {
                    s = s_newton;
                } else {
                    s = 0.5 * (lo + hi);
                }
            }
            ((e0 * z0) / (s + 1.0), (e1 * r * z1) / (s + r))
        } else {
            (0.0, e1)
        }
    } else {
        (e0, 0.0)
    };

    let boundary = if swapped {
        [center[0] + x1 * sx, center[1] + x0 * sy]
    } else {
        [center[0] + x0 * sx, center[1] + x1 * sy]
    };
    let dx = pt[0] - boundary[0];
    let dy = pt[1] - boundary[1];
    ClosestPoint {
        point: boundary,
        dist_sq: dx * dx + dy * dy,
        inside: false,
        inside_strict: false,
        stroke_hw: 0.0,
    }
}

#[inline]
fn eval_quadratic(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2], t: f32) -> [f32; 2] {
    let u = 1.0 - t;
    [
        u * u * p0[0] + 2.0 * u * t * p1[0] + t * t * p2[0],
        u * u * p0[1] + 2.0 * u * t * p1[1] + t * t * p2[1],
    ]
}

#[inline]
fn eval_cubic(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2], p3: [f32; 2], t: f32) -> [f32; 2] {
    let u = 1.0 - t;
    let uu = u * u;
    let tt = t * t;
    [
        uu * u * p0[0] + 3.0 * uu * t * p1[0] + 3.0 * u * tt * p2[0] + tt * t * p3[0],
        uu * u * p0[1] + 3.0 * uu * t * p1[1] + 3.0 * u * tt * p2[1] + tt * t * p3[1],
    ]
}

#[inline]
fn eval_cubic_deriv(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2], p3: [f32; 2], t: f32) -> [f32; 2] {
    let u = 1.0 - t;
    [
        3.0 * u * u * (p1[0] - p0[0])
            + 6.0 * u * t * (p2[0] - p1[0])
            + 3.0 * t * t * (p3[0] - p2[0]),
        3.0 * u * u * (p1[1] - p0[1])
            + 6.0 * u * t * (p2[1] - p1[1])
            + 3.0 * t * t * (p3[1] - p2[1]),
    ]
}

#[inline]
fn eval_arc(seg: SpatialSegment, t: f32) -> [f32; 2] {
    let angle = seg.p2_x + seg.p2_y * t;
    let lx = angle.cos() * seg.p1_x;
    let ly = angle.sin() * seg.p1_y;
    let cr = seg.p3_x.cos();
    let sr = seg.p3_x.sin();
    [seg.p0_x + lx * cr - ly * sr, seg.p0_y + lx * sr + ly * cr]
}

fn closest_point_on_cubic(
    pt: [f32; 2],
    p0: [f32; 2],
    p1: [f32; 2],
    p2: [f32; 2],
    p3: [f32; 2],
) -> ClosestPoint {
    const STEPS: usize = 24;
    let inv_steps = 1.0 / STEPS as f32;
    let mut best_pt = p0;
    let mut best_d2 = (pt[0] - p0[0]).powi(2) + (pt[1] - p0[1]).powi(2);
    let mut best_t = 0.0f32;
    let mut prev = p0;

    for i in 1..=STEPS {
        let t1 = i as f32 * inv_steps;
        let curr = eval_cubic(p0, p1, p2, p3, t1);
        let seg = closest_point_on_line(pt, prev, curr);
        if seg.dist_sq < best_d2 {
            best_d2 = seg.dist_sq;
            best_pt = seg.point;
            let cx = curr[0] - prev[0];
            let cy = curr[1] - prev[1];
            let cl2 = cx * cx + cy * cy;
            let frac = if cl2 > 1e-12 {
                (((seg.point[0] - prev[0]) * cx + (seg.point[1] - prev[1]) * cy) / cl2)
                    .clamp(0.0, 1.0)
            } else {
                0.0
            };
            best_t = (i - 1) as f32 * inv_steps + frac * inv_steps;
        }
        prev = curr;
    }

    let mut t = best_t;
    for _ in 0..4 {
        let c = eval_cubic(p0, p1, p2, p3, t);
        let dc = eval_cubic_deriv(p0, p1, p2, p3, t);
        let denom = dc[0] * dc[0] + dc[1] * dc[1];
        if denom <= 1e-12 {
            break;
        }
        let dot = (c[0] - pt[0]) * dc[0] + (c[1] - pt[1]) * dc[1];
        let next_t = (t - dot / denom).clamp(0.0, 1.0);
        let next_c = eval_cubic(p0, p1, p2, p3, next_t);
        let next_d2 = (next_c[0] - pt[0]).powi(2) + (next_c[1] - pt[1]).powi(2);
        if next_d2 < best_d2 {
            best_d2 = next_d2;
            best_pt = next_c;
            t = next_t;
        } else {
            break;
        }
    }

    ClosestPoint {
        point: best_pt,
        dist_sq: best_d2,
        inside: false,
        inside_strict: false,
        stroke_hw: 0.0,
    }
}

fn closest_point_on_segment(pt: [f32; 2], seg: SpatialSegment) -> ClosestPoint {
    let p0 = [seg.p0_x, seg.p0_y];
    let p1 = [seg.p1_x, seg.p1_y];
    if seg.segment_kind == SpatialSegmentKind::Line as u32 {
        return closest_point_on_line(pt, p0, p1);
    }
    if seg.segment_kind == SpatialSegmentKind::QuadraticBezier as u32 {
        let p2 = [seg.p2_x, seg.p2_y];
        let mut prev = p0;
        let mut best = ClosestPoint {
            point: p0,
            dist_sq: (pt[0] - p0[0]).powi(2) + (pt[1] - p0[1]).powi(2),
            inside: false,
            inside_strict: false,
            stroke_hw: 0.0,
        };
        for i in 1..=16 {
            let curr = eval_quadratic(p0, p1, p2, i as f32 / 16.0);
            let info = closest_point_on_line(pt, prev, curr);
            if info.dist_sq < best.dist_sq {
                best = info;
            }
            prev = curr;
        }
        return best;
    }
    if seg.segment_kind == SpatialSegmentKind::CubicBezier as u32 {
        return closest_point_on_cubic(pt, p0, p1, [seg.p2_x, seg.p2_y], [seg.p3_x, seg.p3_y]);
    }
    let mut prev = eval_arc(seg, 0.0);
    let mut best = ClosestPoint {
        point: prev,
        dist_sq: (pt[0] - prev[0]).powi(2) + (pt[1] - prev[1]).powi(2),
        inside: false,
        inside_strict: false,
        stroke_hw: 0.0,
    };
    for i in 1..=24 {
        let curr = eval_arc(seg, i as f32 / 24.0);
        let info = closest_point_on_line(pt, prev, curr);
        if info.dist_sq < best.dist_sq {
            best = info;
        }
        prev = curr;
    }
    best
}

fn segment_intersects_rect(p0: [f32; 2], p1: [f32; 2], rmin: [f32; 2], rmax: [f32; 2]) -> bool {
    let mut t0 = 0.0f32;
    let mut t1 = 1.0f32;
    let dx = p1[0] - p0[0];
    let dy = p1[1] - p0[1];
    if dx.abs() < 1e-12 {
        if p0[0] < rmin[0] || p0[0] > rmax[0] {
            return false;
        }
    } else {
        let inv = 1.0 / dx;
        let a = (rmin[0] - p0[0]) * inv;
        let b = (rmax[0] - p0[0]) * inv;
        t0 = t0.max(a.min(b));
        t1 = t1.min(a.max(b));
    }
    if dy.abs() < 1e-12 {
        if p0[1] < rmin[1] || p0[1] > rmax[1] {
            return false;
        }
    } else {
        let inv = 1.0 / dy;
        let a = (rmin[1] - p0[1]) * inv;
        let b = (rmax[1] - p0[1]) * inv;
        t0 = t0.max(a.min(b));
        t1 = t1.min(a.max(b));
    }
    t0 <= t1
}

fn segment_dist_sq_to_rect(p0: [f32; 2], p1: [f32; 2], rmin: [f32; 2], rmax: [f32; 2]) -> f32 {
    if segment_intersects_rect(p0, p1, rmin, rmax) {
        return 0.0;
    }
    point_to_aabb_dist_sq(p0, rmin, rmax)
        .min(point_to_aabb_dist_sq(p1, rmin, rmax))
        .min(closest_point_on_line([rmin[0], rmin[1]], p0, p1).dist_sq)
        .min(closest_point_on_line([rmax[0], rmin[1]], p0, p1).dist_sq)
        .min(closest_point_on_line([rmax[0], rmax[1]], p0, p1).dist_sq)
        .min(closest_point_on_line([rmin[0], rmax[1]], p0, p1).dist_sq)
}

fn segment_dist_sq_to_quad(p0: [f32; 2], p1: [f32; 2], ctx: &MarqueeContext) -> f32 {
    if segment_intersects_rect(
        ctx.fwd_cam.transform_point(p0),
        ctx.fwd_cam.transform_point(p1),
        ctx.qmin,
        ctx.qmax,
    ) {
        return 0.0;
    }
    let q = [ctx.q0, ctx.q1, ctx.q2, ctx.q3];
    let mut best = f32::MAX;
    for i in 0..4 {
        let a = q[i];
        let b = q[(i + 1) % 4];
        best = best
            .min(closest_point_on_line(p0, a, b).dist_sq)
            .min(closest_point_on_line(p1, a, b).dist_sq)
            .min(closest_point_on_line(a, p0, p1).dist_sq);
    }
    best
}

fn quad_intersects_rect(q: [[f32; 2]; 4], rmin: [f32; 2], rmax: [f32; 2]) -> bool {
    if q.iter().any(|&pt| point_in_rect(pt, rmin, rmax)) {
        return true;
    }
    let rc = [
        [rmin[0], rmin[1]],
        [rmax[0], rmin[1]],
        [rmax[0], rmax[1]],
        [rmin[0], rmax[1]],
    ];
    if rc.iter().any(|&pt| point_in_quad(pt, q)) {
        return true;
    }
    segment_intersects_rect(q[0], q[1], rmin, rmax)
        || segment_intersects_rect(q[1], q[2], rmin, rmax)
        || segment_intersects_rect(q[2], q[3], rmin, rmax)
        || segment_intersects_rect(q[3], q[0], rmin, rmax)
}

fn quad_intersects_ellipse(q: [[f32; 2]; 4], emin: [f32; 2], emax: [f32; 2]) -> bool {
    let rx = 0.5 * (emax[0] - emin[0]);
    let ry = 0.5 * (emax[1] - emin[1]);
    if rx <= 1e-8 || ry <= 1e-8 {
        return quad_intersects_rect(q, emin, emax);
    }
    let cx = 0.5 * (emin[0] + emax[0]);
    let cy = 0.5 * (emin[1] + emax[1]);
    let u = q.map(|pt| [(pt[0] - cx) / rx, (pt[1] - cy) / ry]);
    let origin = [0.0, 0.0];
    if point_in_quad(origin, u) {
        return true;
    }
    closest_point_on_line(origin, u[0], u[1]).dist_sq <= 1.0
        || closest_point_on_line(origin, u[1], u[2]).dist_sq <= 1.0
        || closest_point_on_line(origin, u[2], u[3]).dist_sq <= 1.0
        || closest_point_on_line(origin, u[3], u[0]).dist_sq <= 1.0
}

fn segment_intersects_ellipse(
    p0: [f32; 2],
    p1: [f32; 2],
    emin: [f32; 2],
    emax: [f32; 2],
    pad: f32,
) -> bool {
    let rx = 0.5 * (emax[0] - emin[0]) + pad;
    let ry = 0.5 * (emax[1] - emin[1]) + pad;
    if rx <= 1e-8 || ry <= 1e-8 {
        return false;
    }
    let cx = 0.5 * (emin[0] + emax[0]);
    let cy = 0.5 * (emin[1] + emax[1]);
    let np0 = [(p0[0] - cx) / rx, (p0[1] - cy) / ry];
    let np1 = [(p1[0] - cx) / rx, (p1[1] - cy) / ry];
    closest_point_on_line([0.0, 0.0], np0, np1).dist_sq <= 1.0
}

fn cubic_exact_bounds(
    p0: [f32; 2],
    p1: [f32; 2],
    p2: [f32; 2],
    p3: [f32; 2],
) -> ([f32; 2], [f32; 2]) {
    let mut bmin = [p0[0].min(p3[0]), p0[1].min(p3[1])];
    let mut bmax = [p0[0].max(p3[0]), p0[1].max(p3[1])];
    for axis in 0..2 {
        let a = -p0[axis] + 3.0 * p1[axis] - 3.0 * p2[axis] + p3[axis];
        let b = 2.0 * (p0[axis] - 2.0 * p1[axis] + p2[axis]);
        let c = p1[axis] - p0[axis];
        let mut ts = [f32::NAN; 2];
        let mut count = 0usize;
        if a.abs() < 1e-9 {
            if b.abs() > 1e-9 {
                ts[0] = -c / b;
                count = 1;
            }
        } else {
            let disc = b * b - 4.0 * a * c;
            if disc >= 0.0 {
                let s = disc.sqrt();
                let inv = 0.5 / a;
                ts[0] = (-b - s) * inv;
                ts[1] = (-b + s) * inv;
                count = 2;
            }
        }
        for &t in &ts[..count] {
            if t > 0.0 && t < 1.0 {
                let pt = eval_cubic(p0, p1, p2, p3, t);
                bmin[0] = bmin[0].min(pt[0]);
                bmin[1] = bmin[1].min(pt[1]);
                bmax[0] = bmax[0].max(pt[0]);
                bmax[1] = bmax[1].max(pt[1]);
            }
        }
    }
    (bmin, bmax)
}

fn quadratic_exact_bounds(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2]) -> ([f32; 2], [f32; 2]) {
    let mut bmin = [p0[0].min(p2[0]), p0[1].min(p2[1])];
    let mut bmax = [p0[0].max(p2[0]), p0[1].max(p2[1])];
    for axis in 0..2 {
        let d = p0[axis] - 2.0 * p1[axis] + p2[axis];
        if d.abs() > 1e-9 {
            let t = (p0[axis] - p1[axis]) / d;
            if t > 0.0 && t < 1.0 {
                let pt = eval_quadratic(p0, p1, p2, t);
                bmin[0] = bmin[0].min(pt[0]);
                bmin[1] = bmin[1].min(pt[1]);
                bmax[0] = bmax[0].max(pt[0]);
                bmax[1] = bmax[1].max(pt[1]);
            }
        }
    }
    (bmin, bmax)
}

#[inline]
fn point_inside_marquee_window(pt_world: [f32; 2], ctx: &MarqueeContext) -> bool {
    let pt = if ctx.rotated_cam {
        ctx.fwd_cam.transform_point(pt_world)
    } else {
        pt_world
    };
    let (bmin, bmax) = if ctx.rotated_cam {
        (ctx.qmin, ctx.qmax)
    } else {
        (ctx.rmin, ctx.rmax)
    };
    match ctx.shape {
        SpatialMarqueeShape::Rect => point_in_rect(pt, bmin, bmax),
        SpatialMarqueeShape::Ellipse => point_in_ellipse(pt, bmin, bmax),
    }
}

#[inline]
fn segment_matches_marquee_chord(
    p0_w: [f32; 2],
    p1_w: [f32; 2],
    hw_world: f32,
    ctx: &MarqueeContext,
) -> bool {
    if ctx.rotated_cam {
        return match ctx.shape {
            SpatialMarqueeShape::Ellipse => segment_intersects_ellipse(
                ctx.fwd_cam.transform_point(p0_w),
                ctx.fwd_cam.transform_point(p1_w),
                ctx.qmin,
                ctx.qmax,
                hw_world * ctx.fwd_cam_max_scale,
            ),
            SpatialMarqueeShape::Rect => {
                segment_dist_sq_to_quad(p0_w, p1_w, ctx) <= hw_world * hw_world
            }
        };
    }
    match ctx.shape {
        SpatialMarqueeShape::Ellipse => {
            segment_intersects_ellipse(p0_w, p1_w, ctx.rmin, ctx.rmax, hw_world)
        }
        SpatialMarqueeShape::Rect => {
            segment_dist_sq_to_rect(p0_w, p1_w, ctx.rmin, ctx.rmax) <= hw_world * hw_world
        }
    }
}

fn segment_matches_marquee(
    seg: SpatialSegment,
    hw_world: f32,
    to_world: Option<SpatialAffine2D>,
    ctx: &MarqueeContext,
) -> bool {
    let xform = |p: [f32; 2]| match to_world {
        Some(tw) => tw.transform_point(p),
        None => p,
    };
    let p0_l = [seg.p0_x, seg.p0_y];
    let p1_l = [seg.p1_x, seg.p1_y];

    if seg.segment_kind == SpatialSegmentKind::Line as u32 {
        let p0 = xform(p0_l);
        let p1 = xform(p1_l);
        return match ctx.mode {
            SpatialMarqueeMode::Window => {
                point_inside_marquee_window(p0, ctx) && point_inside_marquee_window(p1, ctx)
            }
            SpatialMarqueeMode::Crossing => segment_matches_marquee_chord(p0, p1, hw_world, ctx),
        };
    }

    if ctx.mode == SpatialMarqueeMode::Window
        && ctx.shape == SpatialMarqueeShape::Rect
        && (seg.segment_kind == SpatialSegmentKind::CubicBezier as u32
            || seg.segment_kind == SpatialSegmentKind::QuadraticBezier as u32)
    {
        let mut xf = to_world.unwrap_or(SpatialAffine2D::IDENTITY);
        if ctx.rotated_cam {
            xf = xf.compose(ctx.fwd_cam);
        }
        let (bmin, bmax) = if ctx.rotated_cam {
            (ctx.qmin, ctx.qmax)
        } else {
            (ctx.rmin, ctx.rmax)
        };
        let (cmin, cmax) = if seg.segment_kind == SpatialSegmentKind::CubicBezier as u32 {
            cubic_exact_bounds(
                xf.transform_point(p0_l),
                xf.transform_point(p1_l),
                xf.transform_point([seg.p2_x, seg.p2_y]),
                xf.transform_point([seg.p3_x, seg.p3_y]),
            )
        } else {
            quadratic_exact_bounds(
                xf.transform_point(p0_l),
                xf.transform_point(p1_l),
                xf.transform_point([seg.p2_x, seg.p2_y]),
            )
        };
        return rect_contains_rect(bmin, bmax, cmin, cmax);
    }

    let steps: usize = 24;
    let p2_l = [seg.p2_x, seg.p2_y];
    let p3_l = [seg.p3_x, seg.p3_y];
    let eval_at = |t: f32| {
        if seg.segment_kind == SpatialSegmentKind::QuadraticBezier as u32 {
            xform(eval_quadratic(p0_l, p1_l, p2_l, t))
        } else if seg.segment_kind == SpatialSegmentKind::CubicBezier as u32 {
            xform(eval_cubic(p0_l, p1_l, p2_l, p3_l, t))
        } else {
            xform(eval_arc(seg, t))
        }
    };

    let mut prev = eval_at(0.0);
    if ctx.mode == SpatialMarqueeMode::Window {
        if !point_inside_marquee_window(prev, ctx) {
            return false;
        }
        for i in 1..=steps {
            let curr = eval_at(i as f32 / steps as f32);
            if !point_inside_marquee_window(curr, ctx) {
                return false;
            }
        }
        return true;
    }

    for i in 1..=steps {
        let curr = eval_at(i as f32 / steps as f32);
        if segment_matches_marquee_chord(prev, curr, hw_world, ctx) {
            return true;
        }
        prev = curr;
    }
    false
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn wgsl_spatial_index_and_hit_testing_shaders_validate_with_naga() {
        let shaders: &[(&str, &str, &[&str])] = &[
            (
                "GpuSpatialIndex.wgsl",
                SPATIAL_INDEX_WGSL,
                &[
                    "cs_compute_morton",
                    "cs_refit_bvh_leaves",
                    "cs_refit_bvh_internal_level",
                    "cs_build_tiled_grid_count",
                    "cs_build_tiled_grid_scatter",
                    "cs_query_point_batch",
                    "cs_query_point_grid_batch",
                    "cs_query_marquee",
                    "cs_query_radius_snap",
                ],
            ),
            (
                "HitTestReadback.wgsl",
                include_str!("../../../ProGPU.Native/Shaders/HitTestReadback.wgsl"),
                &["cs_main"],
            ),
            (
                "GpuHitTesting.wgsl",
                include_str!("../../../ProGPU.Vector/Shaders/GpuHitTesting.wgsl"),
                &[
                    "cs_main",
                    "cs_point",
                    "cs_bounds",
                    "cs_bounds_window",
                    "cs_ellipse",
                    "cs_collect",
                    "cs_merge",
                ],
            ),
        ];

        for &(name, src, expected_entries) in shaders {
            let module = naga::front::wgsl::parse_str(src)
                .unwrap_or_else(|err| panic!("{name} parse failed:\n{}", err.emit_to_string(src)));
            naga::valid::Validator::new(
                naga::valid::ValidationFlags::all(),
                naga::valid::Capabilities::all(),
            )
            .validate(&module)
            .unwrap_or_else(|err| panic!("{name} validation failed:\n{}", err.emit_to_string(src)));

            for &ep in expected_entries {
                assert!(
                    module.entry_points.iter().any(|e| e.name == ep),
                    "{name} missing entry point {ep}"
                );
            }
        }
    }

    #[test]
    fn spatial_index_point_z_order_and_hover_batch() {
        let mut idx = SpatialIndex::new();
        let entities = vec![
            SpatialEntity::new(
                [0.0, 0.0],
                [100.0, 100.0],
                10,
                1,
                5,
                SpatialEntityKind::Rect,
                0,
            ),
            SpatialEntity::new(
                [20.0, 20.0],
                [80.0, 80.0],
                20,
                1,
                12,
                SpatialEntityKind::Rect,
                0,
            ),
            SpatialEntity::new(
                [30.0, 30.0],
                [70.0, 70.0],
                30,
                2,
                12,
                SpatialEntityKind::Rect,
                0,
            ),
        ];
        assert!(idx.upload_entities(&entities, &[], &[]));
        idx.build_or_refit(false, true);

        let top = idx
            .query_point(SpatialPointQuery {
                x: 50.0,
                y: 50.0,
                ..Default::default()
            })
            .expect("expected hit");
        assert_eq!(top.entity_id, 30);

        let all = idx.query_point_all(SpatialPointQuery {
            x: 50.0,
            y: 50.0,
            ..Default::default()
        });
        assert_eq!(
            all.iter().map(|h| h.entity_id).collect::<Vec<_>>(),
            vec![30, 20, 10]
        );

        let batch = idx.query_hover_batch(&[
            SpatialPointQuery {
                x: 5.0,
                y: 5.0,
                ..Default::default()
            },
            SpatialPointQuery {
                x: 25.0,
                y: 25.0,
                ..Default::default()
            },
            SpatialPointQuery {
                x: 50.0,
                y: 50.0,
                ..Default::default()
            },
            SpatialPointQuery {
                x: 200.0,
                y: 200.0,
                ..Default::default()
            },
        ]);
        assert_eq!(batch[0].entity_id, 10);
        assert_eq!(batch[1].entity_id, 20);
        assert_eq!(batch[2].entity_id, 30);
        assert!(!batch[3].is_hit());
    }

    #[test]
    fn spatial_index_marquee_window_vs_crossing_unlimited_capacity() {
        let mut idx = SpatialIndex::new();
        let mut entities = Vec::with_capacity(600);
        for i in 0..500u32 {
            let x = (i % 25) as f32 * 10.0;
            let y = (i / 25) as f32 * 10.0;
            entities.push(SpatialEntity::new(
                [x, y],
                [x + 6.0, y + 6.0],
                i + 1,
                1,
                i,
                SpatialEntityKind::Rect,
                0,
            ));
        }
        entities.push(SpatialEntity::new(
            [240.0, 0.0],
            [280.0, 10.0],
            9999,
            1,
            999,
            SpatialEntityKind::Rect,
            0,
        ));
        assert!(idx.upload_entities(&entities, &[], &[]));
        idx.build_or_refit(false, true);

        let win = idx.query_marquee(SpatialMarqueeQuery {
            min: [-1.0, -1.0],
            max: [250.0, 210.0],
            mode: SpatialMarqueeMode::Window,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert_eq!(
            win.len(),
            500,
            "all 500 interior entities must be returned without 256 cap"
        );
        assert!(!win.iter().any(|h| h.entity_id == 9999));

        let cross = idx.query_marquee(SpatialMarqueeQuery {
            min: [-1.0, -1.0],
            max: [250.0, 210.0],
            mode: SpatialMarqueeMode::Crossing,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert_eq!(cross.len(), 501);
        assert!(cross.iter().any(|h| h.entity_id == 9999));
    }

    #[test]
    fn spatial_index_cubic_bezier_wire_pick_marquee_and_snap() {
        let mut idx = SpatialIndex::new();
        let seg = SpatialSegment::cubic_bezier(
            [0.0, 0.0],
            [40.0, 100.0],
            [60.0, 100.0],
            [100.0, 0.0],
            0,
            2.0,
        );
        let entity = SpatialEntity::new(
            [0.0, 0.0],
            [100.0, 100.0],
            42,
            7,
            10,
            SpatialEntityKind::CubicBezier,
            SPATIAL_ENTITY_FLAG_HAS_SEGMENTS,
        );
        let span = SpatialEntitySpan {
            first_segment: 0,
            segment_count: 1,
            group_index: SPATIAL_INVALID_INDEX,
            stroke_half_width: 2.0,
        };
        assert!(idx.upload_entities(&[entity], &[span], &[seg]));
        idx.build_or_refit(false, true);

        let hit = idx
            .query_point(SpatialPointQuery {
                x: 50.0,
                y: 75.0,
                pick_tolerance: 1.0,
                ..Default::default()
            })
            .expect("must hit wire apex");
        assert_eq!(hit.entity_id, 42);
        assert!(hit.distance < 0.05);

        assert!(
            idx.query_point(SpatialPointQuery {
                x: 50.0,
                y: 20.0,
                pick_tolerance: 1.0,
                ..Default::default()
            })
            .is_none()
        );

        let cross_hit = idx.query_marquee(SpatialMarqueeQuery {
            min: [45.0, 70.0],
            max: [55.0, 80.0],
            mode: SpatialMarqueeMode::Crossing,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert_eq!(cross_hit.len(), 1);
        let cross_miss = idx.query_marquee(SpatialMarqueeQuery {
            min: [40.0, 10.0],
            max: [60.0, 30.0],
            mode: SpatialMarqueeMode::Crossing,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert!(cross_miss.is_empty());

        let win_hit = idx.query_marquee(SpatialMarqueeQuery {
            min: [-1.0, -1.0],
            max: [101.0, 76.0],
            mode: SpatialMarqueeMode::Window,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert_eq!(win_hit.len(), 1);

        let snap = idx
            .query_radius_snap(SpatialRadiusQuery {
                x: 50.0,
                y: 85.0,
                radius: 15.0,
                ..Default::default()
            })
            .expect("must snap to Bezier apex");
        assert_eq!(snap.entity_id, 42);
        assert!((snap.distance - 10.0).abs() < 0.1);
    }

    #[test]
    fn spatial_index_camera_invariance_and_tlas_group_refit_without_blas_rebuild() {
        let mut idx = SpatialIndex::new();
        let entities = vec![
            SpatialEntity::new(
                [0.0, 0.0],
                [10.0, 10.0],
                1,
                1,
                1,
                SpatialEntityKind::Rect,
                0,
            ),
            SpatialEntity::new(
                [0.0, 0.0],
                [20.0, 20.0],
                100,
                9,
                5,
                SpatialEntityKind::Rect,
                SPATIAL_ENTITY_FLAG_GROUP_LOCAL,
            ),
        ];
        let spans = vec![
            SpatialEntitySpan::default(),
            SpatialEntitySpan {
                first_segment: 0,
                segment_count: 0,
                group_index: 0,
                stroke_half_width: 0.0,
            },
        ];
        assert!(idx.upload_entities(&entities, &spans, &[]));
        idx.upsert_group_tlas(SpatialGroupTlasDesc {
            group_id: 7,
            owner_id: 9,
            z_order: 5,
            flags: SPATIAL_GROUP_FLAG_ACTIVE,
            first_entity: 1,
            entity_count: 1,
            world_transform: SpatialAffine2D::translation(100.0, 50.0),
        });
        idx.build_or_refit(false, true);

        let gen_before = idx.stats().blas_generation;
        let camera = SpatialAffine2D::scale_translate(4.0, 4.0, 30.0, -20.0);
        let inv_camera = camera.invert().unwrap();
        let screen_pt = camera.transform_point([110.0, 60.0]);
        let hit = idx
            .query_point(SpatialPointQuery {
                x: screen_pt[0],
                y: screen_pt[1],
                inv_camera: Some(inv_camera),
                ..Default::default()
            })
            .expect("must hit group entity via camera inverse");
        assert_eq!(hit.entity_id, 100);
        assert_eq!(idx.stats().blas_generation, gen_before);

        idx.upsert_group_tlas(SpatialGroupTlasDesc {
            group_id: 7,
            owner_id: 9,
            z_order: 5,
            flags: SPATIAL_GROUP_FLAG_ACTIVE,
            first_entity: 1,
            entity_count: 1,
            world_transform: SpatialAffine2D::translation(500.0, 300.0),
        });
        assert_eq!(idx.stats().blas_generation, gen_before);
        assert!(
            idx.query_point(SpatialPointQuery {
                x: 110.0,
                y: 60.0,
                ..Default::default()
            })
            .is_none()
        );
        let moved = idx
            .query_point(SpatialPointQuery {
                x: 510.0,
                y: 310.0,
                ..Default::default()
            })
            .expect("must hit moved group entity");
        assert_eq!(moved.entity_id, 100);
    }

    #[test]
    fn spatial_index_unlimited_cell_density_and_50k_entities() {
        let mut idx = SpatialIndex::new();
        let mut entities = Vec::with_capacity(50_200);
        for i in 0..200u32 {
            entities.push(SpatialEntity::new(
                [10.0, 10.0],
                [20.0, 20.0],
                100_000 + i,
                1,
                i,
                SpatialEntityKind::Rect,
                0,
            ));
        }
        for i in 0..50_000u32 {
            let x = 100.0 + (i % 250) as f32 * 10.0;
            let y = 100.0 + (i / 250) as f32 * 10.0;
            entities.push(SpatialEntity::new(
                [x, y],
                [x + 6.0, y + 6.0],
                i + 1,
                2,
                10,
                SpatialEntityKind::Rect,
                0,
            ));
        }
        assert!(idx.upload_entities(&entities, &[], &[]));
        idx.build_or_refit(false, true);

        let all = idx.query_point_all(SpatialPointQuery {
            x: 15.0,
            y: 15.0,
            ..Default::default()
        });
        assert_eq!(all.len(), 200);
        assert_eq!(all[0].entity_id, 100_199);
        assert_eq!(all[199].entity_id, 100_000);

        let picked = idx
            .query_point(SpatialPointQuery {
                x: 100.0 + 123.0 * 10.0 + 3.0,
                y: 100.0 + 77.0 * 10.0 + 3.0,
                ..Default::default()
            })
            .expect("must pick 50k entity");
        assert_eq!(picked.entity_id, 77 * 250 + 123 + 1);
    }

    #[test]
    fn spatial_index_p1_p2_fixes_anisotropic_multiseg_refit_atomic_ellipse_obb() {
        let mut idx = SpatialIndex::new();
        // Anisotropic TLAS scale (100, 1) + world entity.
        let entities = vec![
            SpatialEntity::new(
                [500.0, 500.0],
                [510.0, 510.0],
                1,
                1,
                5,
                SpatialEntityKind::Rect,
                0,
            ),
            SpatialEntity::new(
                [0.0, 0.0],
                [1.0, 1.0],
                2,
                2,
                1,
                SpatialEntityKind::Rect,
                SPATIAL_ENTITY_FLAG_GROUP_LOCAL,
            ),
        ];
        let spans = vec![
            SpatialEntitySpan::default(),
            SpatialEntitySpan {
                group_index: 0,
                ..Default::default()
            },
        ];
        assert!(idx.upload_entities(&entities, &spans, &[]));
        idx.upsert_group_tlas(SpatialGroupTlasDesc {
            group_id: 11,
            owner_id: 2,
            z_order: 77,
            flags: SPATIAL_GROUP_FLAG_ACTIVE,
            first_entity: 1,
            entity_count: 1,
            world_transform: SpatialAffine2D::scale_translate(100.0, 1.0, 0.0, 0.0),
        });
        idx.build_or_refit(false, true);

        // P1.9: World (150, 0.5) has local dist 0.5 <= local_tol 1.0, but world dist 50 > 1.0 -> MISS.
        assert!(
            idx.query_point(SpatialPointQuery {
                x: 150.0,
                y: 0.5,
                pick_tolerance: 1.0,
                ..Default::default()
            })
            .is_none()
        );
        let near = idx
            .query_point(SpatialPointQuery {
                x: 100.5,
                y: 0.5,
                pick_tolerance: 1.0,
                ..Default::default()
            })
            .expect("must hit within world_tol");
        assert_eq!(near.entity_id, 2);

        // P2.1: Radius snap must use max(entity.z_order=1, group.z_order=77) == 77.
        let snap = idx
            .query_radius_snap(SpatialRadiusQuery {
                x: 50.0,
                y: 3.0,
                radius: 5.0,
                ..Default::default()
            })
            .expect("radius snap hit");
        assert_eq!(snap.z_order, 77);

        // P2.1: Upserting group transform updates scene_bounds without breaking world tiled grid.
        idx.upsert_group_tlas(SpatialGroupTlasDesc {
            group_id: 11,
            owner_id: 2,
            z_order: 77,
            flags: SPATIAL_GROUP_FLAG_ACTIVE,
            first_entity: 1,
            entity_count: 1,
            world_transform: SpatialAffine2D::scale_translate(100.0, 1.0, 1000.0, 0.0),
        });
        assert!(idx.stats().scene_max[0] >= 1099.9);
        assert_eq!(
            idx.query_point(SpatialPointQuery {
                x: 505.0,
                y: 505.0,
                ..Default::default()
            })
            .expect("world grid entity must still hit")
            .entity_id,
            1
        );

        // P2.1: remove_group_tlas eliminates ghost hits.
        assert!(idx.remove_group_tlas(11));
        assert!(
            idx.query_point(SpatialPointQuery {
                x: 1050.0,
                y: 0.5,
                pick_tolerance: 1.0,
                ..Default::default()
            })
            .is_none()
        );

        // P1.10: Multi-segment inside beats outside + P1.12 atomic NaN rejection + P1.11 refit_only.
        let multi_e = SpatialEntity::new(
            [0.0, -5.0],
            [10.0, 10.0],
            88,
            1,
            1,
            SpatialEntityKind::Polyline,
            SPATIAL_ENTITY_FLAG_HAS_SEGMENTS,
        );
        let multi_span = SpatialEntitySpan {
            first_segment: 0,
            segment_count: 2,
            group_index: SPATIAL_INVALID_INDEX,
            stroke_half_width: 0.0,
        };
        let segs = [
            SpatialSegment::line([0.0, 0.0], [10.0, 0.0], 0, 0.0),
            SpatialSegment::line([0.0, 4.0], [10.0, 4.0], 0, 5.0),
        ];
        assert!(idx.upload_entities(&[multi_e], &[multi_span], &segs));
        idx.build_or_refit(false, false);
        assert_eq!(idx.stats().grid_width, 0);
        assert_eq!(
            idx.query_point(SpatialPointQuery {
                x: 5.0,
                y: 1.5,
                pick_tolerance: 0.2,
                ..Default::default()
            })
            .expect("thick segment hit must not be overwritten by closer thin miss")
            .entity_id,
            88
        );

        // Atomic NaN rejection preserves prior scene.
        let mut bad = multi_e;
        bad.min_x = f32::NAN;
        assert!(!idx.upload_entities(&[bad], &[multi_span], &segs));
        assert_eq!(
            idx.query_point(SpatialPointQuery {
                x: 5.0,
                y: 1.5,
                pick_tolerance: 0.2,
                ..Default::default()
            })
            .expect("prior scene preserved")
            .entity_id,
            88
        );

        // REFIT_ONLY after upload_entities moves entity.
        let moved = SpatialEntity::new(
            [100.0, 100.0],
            [110.0, 110.0],
            88,
            1,
            1,
            SpatialEntityKind::Rect,
            0,
        );
        assert!(idx.upload_entities(&[moved], &[], &[]));
        idx.build_or_refit(true, false);
        assert_eq!(
            idx.query_point(SpatialPointQuery {
                x: 105.0,
                y: 105.0,
                ..Default::default()
            })
            .expect("REFIT_ONLY after upload must update bounds")
            .entity_id,
            88
        );

        // P2.2: Newton/Eberly ellipse closest point on 100:2 aspect ratio ellipse.
        let ell = SpatialEntity::new(
            [-100.0, -2.0],
            [100.0, 2.0],
            500,
            1,
            1,
            SpatialEntityKind::Ellipse,
            0,
        );
        assert!(idx.upload_entities(&[ell], &[], &[]));
        idx.build_or_refit(false, false);
        let ell_snap = idx
            .query_radius_snap(SpatialRadiusQuery {
                x: 80.0,
                y: 10.0,
                radius: 20.0,
                ..Default::default()
            })
            .expect("ellipse snap");
        assert!(ell_snap.distance < 8.85 && (ell_snap.hit_x - 80.0).abs() < 0.25);

        // P0.6 / P2.2: Rotated-camera OBB marquee rejects AABB corner entity outside rotated OBB.
        let obb_entities = [
            SpatialEntity::new(
                [-6.6, 0.9],
                [-6.4, 1.1],
                10,
                1,
                1,
                SpatialEntityKind::Rect,
                0,
            ),
            SpatialEntity::new(
                [-0.5, 6.5],
                [0.5, 7.5],
                20,
                1,
                1,
                SpatialEntityKind::Rect,
                0,
            ),
        ];
        assert!(idx.upload_entities(&obb_entities, &[], &[]));
        idx.build_or_refit(false, false);
        let c45 = std::f32::consts::FRAC_1_SQRT_2;
        let obb_hits = idx.query_marquee(SpatialMarqueeQuery {
            min: [0.0, 0.0],
            max: [10.0, 10.0],
            mode: SpatialMarqueeMode::Crossing,
            shape: SpatialMarqueeShape::Rect,
            filter_mask: 0,
            inv_camera: Some(SpatialAffine2D {
                m11: c45,
                m12: c45,
                m21: -c45,
                m22: c45,
                m31: 0.0,
                m32: 0.0,
            }),
        });
        assert_eq!(obb_hits.len(), 1);
        assert_eq!(obb_hits[0].entity_id, 20);
    }

    #[cfg(all(feature = "gpu", not(target_arch = "wasm32")))]
    #[test]
    #[ignore = "requires an actual GPU device"]
    fn gpu_spatial_index_compute_dispatch_parity_when_adapter_available() {
        let instance = wgpu::Instance::default();
        let adapter = pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
            power_preference: wgpu::PowerPreference::LowPower,
            compatible_surface: None,
            force_fallback_adapter: false,
            ..Default::default()
        }))
        .or_else(|_| {
            pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
                power_preference: wgpu::PowerPreference::LowPower,
                compatible_surface: None,
                force_fallback_adapter: true,
                ..Default::default()
            }))
        });
        let Ok(adapter) = adapter else {
            return;
        };
        let Ok((device, queue)) =
            pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor::default()))
        else {
            return;
        };

        let mut gpu = GpuSpatialIndex::new(device, queue);
        assert!(gpu.stats().uses_gpu_backend);

        let entities = vec![
            SpatialEntity::new(
                [0.0, 0.0],
                [20.0, 20.0],
                1,
                1,
                5,
                SpatialEntityKind::Rect,
                0,
            ),
            SpatialEntity::new(
                [0.0, 0.0],
                [1.0, 1.0],
                2,
                2,
                10,
                SpatialEntityKind::Rect,
                SPATIAL_ENTITY_FLAG_GROUP_LOCAL,
            ),
        ];
        let spans = vec![
            SpatialEntitySpan::default(),
            SpatialEntitySpan {
                group_index: 0,
                ..Default::default()
            },
        ];
        assert!(gpu.upload_entities(&entities, &spans, &[]));
        gpu.upsert_group_tlas(SpatialGroupTlasDesc {
            group_id: 1,
            owner_id: 2,
            z_order: 20,
            flags: SPATIAL_GROUP_FLAG_ACTIVE,
            first_entity: 1,
            entity_count: 1,
            world_transform: SpatialAffine2D::scale_translate(100.0, 1.0, 50.0, 50.0),
        });
        gpu.build_or_refit(false, true);

        // Grid batch query must hit BOTH world entity AND grouped TLAS entity (P0.5)!
        let batch = gpu.query_hover_batch(&[
            SpatialPointQuery {
                x: 10.0,
                y: 10.0,
                ..Default::default()
            },
            SpatialPointQuery {
                x: 100.0,
                y: 50.5,
                ..Default::default()
            },
            // Anisotropic false positive (world dist 50 > tol 1.0) must MISS on GPU too (P1.9)!
            SpatialPointQuery {
                x: 200.0,
                y: 50.5,
                pick_tolerance: 1.0,
                ..Default::default()
            },
        ]);
        assert_eq!(batch.len(), 3);
        assert_eq!(batch[0].entity_id, 1);
        assert_eq!(batch[1].entity_id, 2);
        assert_eq!(batch[1].z_order, 20);
        assert!(!batch[2].is_hit());

        // Marquee on GPU must return both entities.
        let mq = gpu.query_marquee(SpatialMarqueeQuery {
            min: [-5.0, -5.0],
            max: [200.0, 100.0],
            mode: SpatialMarqueeMode::Window,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert_eq!(mq.len(), 2);

        // Radius snap on GPU must report group z_order=20 (P2.1).
        let snap = gpu
            .query_radius_snap(SpatialRadiusQuery {
                x: 100.0,
                y: 53.0,
                radius: 5.0,
                ..Default::default()
            })
            .expect("gpu radius snap");
        assert_eq!(snap.entity_id, 2);
        assert_eq!(snap.z_order, 20);

        // Level-by-level GPU REFIT_ONLY after moving world entity to [300..320].
        let moved_entities = vec![
            SpatialEntity::new(
                [300.0, 300.0],
                [320.0, 320.0],
                1,
                1,
                5,
                SpatialEntityKind::Rect,
                0,
            ),
            entities[1],
        ];
        assert!(gpu.upload_entities(&moved_entities, &spans, &[]));
        gpu.build_or_refit(true, false);
        let refit_hit = gpu
            .query_point(SpatialPointQuery {
                x: 310.0,
                y: 310.0,
                ..Default::default()
            })
            .expect("gpu refit hit");
        assert_eq!(refit_hit.entity_id, 1);
    }
}
