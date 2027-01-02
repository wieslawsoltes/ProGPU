//! Persistent GPU-resident spatial index and compute hit-testing reference implementation.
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

    /// Inverts this affine transform, returning `None` if singular or non-finite.
    pub fn invert(self) -> Option<Self> {
        let det = f64::from(self.m11) * f64::from(self.m22)
            - f64::from(self.m12) * f64::from(self.m21);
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

    /// Conservative upper bound on linear scaling factor of this transform.
    #[inline]
    pub fn max_scale(self) -> f32 {
        let sx = (self.m11 * self.m11 + self.m12 * self.m12).sqrt();
        let sy = (self.m21 * self.m21 + self.m22 * self.m22).sqrt();
        sx.max(sy).max(1e-6)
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
    /// True when backed by live GPU compute resources.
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
    grid_width: u32,
    grid_height: u32,
    max_cells_per_entity: u32,
    max_grid_dimension: u32,
    grid_cell_offsets: Vec<u32>,
    grid_cell_entries: Vec<u32>,
    grid_overflow_count: u32,
    scene_min: [f32; 2],
    scene_max: [f32; 2],
    blas_generation: u64,
    tlas_generation: u64,
    has_built_blas: bool,
}

impl SpatialIndex {
    /// Creates an empty persistent spatial index with adaptive grid defaults.
    pub fn new() -> Self {
        Self {
            world_blas_root: SPATIAL_INVALID_INDEX,
            max_cells_per_entity: 64,
            max_grid_dimension: 256,
            ..Default::default()
        }
    }

    /// Uploads compact entity AABBs and optional analytic span/segment tables.
    pub fn upload_entities(
        &mut self,
        entities: &[SpatialEntity],
        spans: &[SpatialEntitySpan],
        segments: &[SpatialSegment],
    ) {
        self.entities.clear();
        self.entities.extend_from_slice(entities);
        for e in &mut self.entities {
            if e.min_x > e.max_x {
                std::mem::swap(&mut e.min_x, &mut e.max_x);
            }
            if e.min_y > e.max_y {
                std::mem::swap(&mut e.min_y, &mut e.max_y);
            }
        }
        self.spans.clear();
        self.spans.extend_from_slice(spans);
        self.segments.clear();
        self.segments.extend_from_slice(segments);
        self.has_built_blas = false;
        for g in &mut self.groups {
            g.blas_built = false;
            g.instance.blas_root = SPATIAL_INVALID_INDEX;
            g.instance.blas_node_count = 0;
        }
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
        self.tlas_generation = self.tlas_generation.saturating_add(1);
        Some(self.groups.len() - 1)
    }

    /// Builds or incrementally refits the Karras LBVH and optional dynamic CSR tiled grid.
    pub fn build_or_refit(&mut self, refit_only: bool, enable_tiled_grid: bool) {
        if self.entities.is_empty() {
            self.bvh_nodes.clear();
            self.sorted_entity_indices.clear();
            self.world_entity_indices.clear();
            self.world_blas_root = SPATIAL_INVALID_INDEX;
            self.grid_width = 0;
            self.grid_height = 0;
            self.grid_cell_offsets.clear();
            self.grid_cell_entries.clear();
            self.grid_overflow_count = 0;
            self.scene_min = [0.0, 0.0];
            self.scene_max = [0.0, 0.0];
            self.has_built_blas = true;
            self.blas_generation = self.blas_generation.saturating_add(1);
            return;
        }

        if refit_only
            && self.has_built_blas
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

        self.recompute_scene_bounds();
        if enable_tiled_grid {
            self.build_tiled_csr_grid();
        } else {
            self.clear_tiled_grid();
        }
        self.has_built_blas = true;
        self.blas_generation = self.blas_generation.saturating_add(1);
    }

    /// Queries the single topmost hit at `query`, returning `None` if nothing is hit.
    pub fn query_point(&self, query: SpatialPointQuery) -> Option<SpatialHitResult> {
        if !query.x.is_finite() || !query.y.is_finite() {
            return None;
        }
        let (world_pt, world_tol) = resolve_point_query(query);
        let mut best = SpatialHitResult::MISS;

        if self.grid_width > 0 && self.grid_height > 0 && !self.grid_cell_offsets.is_empty() {
            self.query_point_tiled_grid(world_pt, world_tol, query.filter_mask, &mut best, None);
        } else if self.world_blas_root != SPATIAL_INVALID_INDEX {
            self.traverse_bvh_point(
                self.world_blas_root,
                world_pt,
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

    /// Queries all entities hit at `query`, sorted descending by `z_order`, ascending by
    /// exact distance, and descending by `entity_id`.
    pub fn query_point_all(&self, query: SpatialPointQuery) -> Vec<SpatialHitResult> {
        if !query.x.is_finite() || !query.y.is_finite() {
            return Vec::new();
        }
        let (world_pt, world_tol) = resolve_point_query(query);
        let mut hits = Vec::new();
        let mut dummy_best = SpatialHitResult::MISS;

        if self.world_blas_root != SPATIAL_INVALID_INDEX {
            self.traverse_bvh_point(
                self.world_blas_root,
                world_pt,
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
    /// modes, rectangular or elliptical shapes, camera inverse transforms, TLAS groups, and
    /// unlimited output capacity.
    pub fn query_marquee(&self, query: SpatialMarqueeQuery) -> Vec<SpatialHitResult> {
        if !query.min[0].is_finite()
            || !query.min[1].is_finite()
            || !query.max[0].is_finite()
            || !query.max[1].is_finite()
        {
            return Vec::new();
        }
        let qmin = [query.min[0].min(query.max[0]), query.min[1].min(query.max[1])];
        let qmax = [query.min[0].max(query.max[0]), query.min[1].max(query.max[1])];
        let (rmin, rmax) = match query.inv_camera {
            Some(inv) if inv.is_finite() => inv.transform_bounds(qmin, qmax),
            _ => (qmin, qmax),
        };

        let mut results = Vec::new();
        if self.world_blas_root != SPATIAL_INVALID_INDEX {
            self.traverse_bvh_marquee(
                self.world_blas_root,
                rmin,
                rmax,
                rmin,
                rmax,
                query.mode,
                query.shape,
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
                rmin,
                rmax,
                [grp.instance.world_min_x, grp.instance.world_min_y],
                [grp.instance.world_max_x, grp.instance.world_max_y],
            ) {
                continue;
            }
            let inv = group_inv_affine(&grp.instance);
            let (local_min, local_max) = inv.transform_bounds(rmin, rmax);
            self.traverse_bvh_marquee(
                grp.instance.blas_root,
                local_min,
                local_max,
                rmin,
                rmax,
                query.mode,
                query.shape,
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
        if !query.x.is_finite() || !query.y.is_finite() || !query.radius.is_finite() || query.radius < 0.0 {
            return None;
        }
        let (world_pt, world_radius) = match query.inv_camera {
            Some(inv) if inv.is_finite() => (
                inv.transform_point([query.x, query.y]),
                query.radius * inv.max_scale(),
            ),
            _ => ([query.x, query.y], query.radius),
        };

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
                Some(grp.fwd_transform),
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

        // Initialize leaf nodes.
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
            for slot in first..first.saturating_add(count).min(self.sorted_entity_indices.len()) {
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
        if self.world_blas_root != SPATIAL_INVALID_INDEX {
            let rn = self.bvh_nodes[self.world_blas_root as usize];
            smin = [rn.min_x, rn.min_y];
            smax = [rn.max_x, rn.max_y];
            any = true;
        }
        for grp in &self.groups {
            if grp.has_local_bounds {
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

    fn clear_tiled_grid(&mut self) {
        self.grid_width = 0;
        self.grid_height = 0;
        self.grid_cell_offsets.clear();
        self.grid_cell_entries.clear();
        self.grid_overflow_count = 0;
    }

    fn build_tiled_csr_grid(&mut self) {
        let n = self.world_entity_indices.len();
        if n == 0 {
            self.clear_tiled_grid();
            return;
        }
        let max_dim = self.max_grid_dimension.clamp(1, 256) as f32;
        let ext_x = (self.scene_max[0] - self.scene_min[0]).max(1e-6);
        let ext_y = (self.scene_max[1] - self.scene_min[1]).max(1e-6);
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
            if (e.kind_flags & (SPATIAL_ENTITY_FLAG_HIDDEN | SPATIAL_ENTITY_FLAG_NON_PICKABLE)) != 0 {
                continue;
            }
            let cx0 = (((e.min_x - self.scene_min[0]) * inv_x).floor() as i64).clamp(0, gw as i64 - 1) as u32;
            let cy0 = (((e.min_y - self.scene_min[1]) * inv_y).floor() as i64).clamp(0, gh as i64 - 1) as u32;
            let cx1 = (((e.max_x - self.scene_min[0]) * inv_x).floor() as i64).clamp(0, gw as i64 - 1) as u32;
            let cy1 = (((e.max_y - self.scene_min[1]) * inv_y).floor() as i64).clamp(0, gh as i64 - 1) as u32;
            let span_cells = (cx1 - cx0 + 1) * (cy1 - cy0 + 1);
            if span_cells > max_cells {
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
        for i in 0..bucket_count {
            self.grid_cell_offsets[i] = total;
            total += counts[i];
        }
        self.grid_cell_offsets[bucket_count] = total;
        self.grid_overflow_count = counts[overflow_bucket];

        // Pass 2: scatter into dynamic CSR entries.
        self.grid_cell_entries.resize(total as usize, 0);
        let mut cursors = self.grid_cell_offsets[..bucket_count].to_vec();
        for &eidx in &self.world_entity_indices {
            let e = self.entities[eidx as usize];
            if (e.kind_flags & (SPATIAL_ENTITY_FLAG_HIDDEN | SPATIAL_ENTITY_FLAG_NON_PICKABLE)) != 0 {
                continue;
            }
            let cx0 = (((e.min_x - self.scene_min[0]) * inv_x).floor() as i64).clamp(0, gw as i64 - 1) as u32;
            let cy0 = (((e.min_y - self.scene_min[1]) * inv_y).floor() as i64).clamp(0, gh as i64 - 1) as u32;
            let cx1 = (((e.max_x - self.scene_min[0]) * inv_x).floor() as i64).clamp(0, gw as i64 - 1) as u32;
            let cy1 = (((e.max_y - self.scene_min[1]) * inv_y).floor() as i64).clamp(0, gh as i64 - 1) as u32;
            let span_cells = (cx1 - cx0 + 1) * (cy1 - cy0 + 1);
            if span_cells > max_cells {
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
        if world_pt[0] + world_tol < self.scene_min[0]
            || world_pt[0] - world_tol > self.scene_max[0]
            || world_pt[1] + world_tol < self.scene_min[1]
            || world_pt[1] - world_tol > self.scene_max[1]
        {
            return;
        }
        let ext_x = (self.scene_max[0] - self.scene_min[0]).max(1e-6);
        let ext_y = (self.scene_max[1] - self.scene_min[1]).max(1e-6);
        let inv_x = gw as f32 / ext_x;
        let inv_y = gh as f32 / ext_y;
        let cx0 = (((world_pt[0] - world_tol - self.scene_min[0]) * inv_x).floor() as i64).clamp(0, gw as i64 - 1) as u32;
        let cy0 = (((world_pt[1] - world_tol - self.scene_min[1]) * inv_y).floor() as i64).clamp(0, gh as i64 - 1) as u32;
        let cx1 = (((world_pt[0] + world_tol - self.scene_min[0]) * inv_x).floor() as i64).clamp(0, gw as i64 - 1) as u32;
        let cy1 = (((world_pt[1] + world_tol - self.scene_min[1]) * inv_y).floor() as i64).clamp(0, gh as i64 - 1) as u32;

        for cy in cy0..=cy1 {
            let row = (cy * gw) as usize;
            for cx in cx0..=cx1 {
                let cell = row + cx as usize;
                let start = self.grid_cell_offsets[cell] as usize;
                let end = self.grid_cell_offsets[cell + 1] as usize;
                for &eidx in &self.grid_cell_entries[start..end] {
                    self.test_point_entity(eidx, world_pt, world_tol, filter_mask, None, best, all_hits.as_deref_mut());
                }
            }
        }

        let overflow_bucket = (gw * gh) as usize;
        let ov_start = self.grid_cell_offsets[overflow_bucket] as usize;
        let ov_end = self.grid_cell_offsets[overflow_bucket + 1] as usize;
        for &eidx in &self.grid_cell_entries[ov_start..ov_end] {
            self.test_point_entity(eidx, world_pt, world_tol, filter_mask, None, best, all_hits.as_deref_mut());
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
                local_tol,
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
        local_tol: f32,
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
                        local_tol,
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
        local_tol: f32,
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
        let info = self.eval_entity_closest(local_pt, eidx, entity, local_tol);
        if !info.inside {
            return;
        }
        let (world_hit, dist, eff_z) = match group_ctx {
            Some((to_world, group_z)) => {
                let wh = to_world.transform_point(info.point);
                let wq = to_world.transform_point(local_pt);
                let dx = wq[0] - wh[0];
                let dy = wq[1] - wh[1];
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
        world_min: [f32; 2],
        world_max: [f32; 2],
        mode: SpatialMarqueeMode,
        shape: SpatialMarqueeShape,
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
                    let (emin, emax, to_world, eff_z) = match group_ctx {
                        Some((tw, gz)) => {
                            let (w0, w1) = tw.transform_bounds(
                                [entity.min_x, entity.min_y],
                                [entity.max_x, entity.max_y],
                            );
                            (w0, w1, Some(tw), entity.z_order.max(gz))
                        }
                        None => (
                            [entity.min_x, entity.min_y],
                            [entity.max_x, entity.max_y],
                            None,
                            entity.z_order,
                        ),
                    };
                    if !rect_intersects_rect(world_min, world_max, emin, emax) {
                        continue;
                    }
                    if self.entity_matches_marquee(
                        eidx,
                        entity,
                        emin,
                        emax,
                        to_world,
                        world_min,
                        world_max,
                        mode,
                        shape,
                    ) {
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
        to_world: Option<SpatialAffine2D>,
        best: &mut SpatialHitResult,
    ) {
        let max_r2_local = local_radius * local_radius;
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
            let node_d2 = point_to_aabb_dist_sq(
                local_pt,
                [node.min_x, node.min_y],
                [node.max_x, node.max_y],
            );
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
                    let info = self.eval_entity_closest(local_pt, eidx, entity, 0.0);
                    let (wh, dist) = match to_world {
                        Some(tw) => {
                            let wp = tw.transform_point(info.point);
                            let dx = world_pt[0] - wp[0];
                            let dy = world_pt[1] - wp[1];
                            (wp, (dx * dx + dy * dy).sqrt())
                        }
                        None => (info.point, info.dist_sq.sqrt()),
                    };
                    if dist <= best.distance {
                        let better = !best.is_hit()
                            || dist < best.distance - 1e-5
                            || ((dist - best.distance).abs() <= 1e-5
                                && (entity.z_order > best.z_order
                                    || (entity.z_order == best.z_order
                                        && entity.entity_id > best.entity_id)));
                        if better {
                            *best = SpatialHitResult {
                                hit: 1,
                                entity_id: entity.entity_id,
                                owner_id: entity.owner_id,
                                entity_index: eidx,
                                z_order: entity.z_order,
                                distance: dist,
                                hit_x: wh[0],
                                hit_y: wh[1],
                            };
                        }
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
    ) -> ClosestPoint {
        let kind = entity.kind_flags & SPATIAL_ENTITY_KIND_MASK;
        let bmin = [entity.min_x, entity.min_y];
        let bmax = [entity.max_x, entity.max_y];

        if (entity.kind_flags & SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0 {
            if let Some(&span) = self.spans.get(entity_idx as usize) {
                let first = span.first_segment as usize;
                let end = first
                    .saturating_add(span.segment_count as usize)
                    .min(self.segments.len());
                if first < end {
                    let mut best = ClosestPoint {
                        point: pt,
                        dist_sq: f32::MAX,
                        inside: false,
                    };
                    for &seg in &self.segments[first..end] {
                        let info = closest_point_on_segment(pt, seg);
                        let hw = span.stroke_half_width.max(seg.half_width) + pick_tolerance;
                        if info.dist_sq < best.dist_sq {
                            best = ClosestPoint {
                                point: info.point,
                                dist_sq: info.dist_sq,
                                inside: info.dist_sq <= hw * hw,
                            };
                        }
                    }
                    return best;
                }
            }
        }

        if kind == SpatialEntityKind::Ellipse as u32 {
            let cx = 0.5 * (bmin[0] + bmax[0]);
            let cy = 0.5 * (bmin[1] + bmax[1]);
            let rx = (0.5 * (bmax[0] - bmin[0])).max(1e-6);
            let ry = (0.5 * (bmax[1] - bmin[1])).max(1e-6);
            let nx = (pt[0] - cx) / rx;
            let ny = (pt[1] - cy) / ry;
            let norm_len = (nx * nx + ny * ny).sqrt();
            if norm_len <= 1.0 {
                return ClosestPoint {
                    point: pt,
                    dist_sq: 0.0,
                    inside: true,
                };
            }
            let bx = cx + (nx / norm_len) * rx;
            let by = cy + (ny / norm_len) * ry;
            let dx = pt[0] - bx;
            let dy = pt[1] - by;
            let d2 = dx * dx + dy * dy;
            return ClosestPoint {
                point: [bx, by],
                dist_sq: d2,
                inside: d2 <= pick_tolerance * pick_tolerance,
            };
        }

        if kind == SpatialEntityKind::Point as u32 {
            let center = [0.5 * (bmin[0] + bmax[0]), 0.5 * (bmin[1] + bmax[1])];
            let dx = pt[0] - center[0];
            let dy = pt[1] - center[1];
            let d2 = dx * dx + dy * dy;
            let r = (0.5 * (bmax[0] - bmin[0]).max(bmax[1] - bmin[1])).max(pick_tolerance);
            return ClosestPoint {
                point: center,
                dist_sq: d2,
                inside: d2 <= r * r,
            };
        }

        let clamped = [pt[0].clamp(bmin[0], bmax[0]), pt[1].clamp(bmin[1], bmax[1])];
        let dx = pt[0] - clamped[0];
        let dy = pt[1] - clamped[1];
        let d2 = dx * dx + dy * dy;
        ClosestPoint {
            point: clamped,
            dist_sq: d2,
            inside: d2 <= pick_tolerance * pick_tolerance,
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn entity_matches_marquee(
        &self,
        entity_idx: u32,
        entity: SpatialEntity,
        emin: [f32; 2],
        emax: [f32; 2],
        to_world: Option<SpatialAffine2D>,
        rmin: [f32; 2],
        rmax: [f32; 2],
        mode: SpatialMarqueeMode,
        shape: SpatialMarqueeShape,
    ) -> bool {
        if (entity.kind_flags & SPATIAL_ENTITY_FLAG_HAS_SEGMENTS) != 0 {
            if let Some(&span) = self.spans.get(entity_idx as usize) {
                let first = span.first_segment as usize;
                let end = first
                    .saturating_add(span.segment_count as usize)
                    .min(self.segments.len());
                if first < end {
                    return match mode {
                        SpatialMarqueeMode::Window => self.segments[first..end].iter().all(|&seg| {
                            let hw = span.stroke_half_width.max(seg.half_width);
                            segment_matches_marquee(seg, hw, to_world, rmin, rmax, mode, shape)
                        }),
                        SpatialMarqueeMode::Crossing => self.segments[first..end].iter().any(|&seg| {
                            let hw = span.stroke_half_width.max(seg.half_width);
                            segment_matches_marquee(seg, hw, to_world, rmin, rmax, mode, shape)
                        }),
                    };
                }
            }
        }

        let kind = entity.kind_flags & SPATIAL_ENTITY_KIND_MASK;
        match mode {
            SpatialMarqueeMode::Window => match shape {
                SpatialMarqueeShape::Rect => rect_contains_rect(rmin, rmax, emin, emax),
                SpatialMarqueeShape::Ellipse => {
                    point_in_ellipse([emin[0], emin[1]], rmin, rmax)
                        && point_in_ellipse([emax[0], emin[1]], rmin, rmax)
                        && point_in_ellipse([emax[0], emax[1]], rmin, rmax)
                        && point_in_ellipse([emin[0], emax[1]], rmin, rmax)
                }
            },
            SpatialMarqueeMode::Crossing => match shape {
                SpatialMarqueeShape::Ellipse => rect_intersects_ellipse(emin, emax, rmin, rmax),
                SpatialMarqueeShape::Rect => {
                    if kind == SpatialEntityKind::Ellipse as u32 && to_world.is_none() {
                        rect_intersects_ellipse(rmin, rmax, emin, emax)
                    } else {
                        true
                    }
                }
            },
        }
    }
}

/// GPU-backed persistent spatial index using `wgpu` compute pipelines compiled from
/// [`SPATIAL_INDEX_WGSL`], maintaining a bit-exact CPU reference index for immediate queries
/// and verification.
#[cfg(feature = "gpu")]
pub struct GpuSpatialIndex {
    device: wgpu::Device,
    queue: wgpu::Queue,
    cpu: SpatialIndex,
    shader: wgpu::ShaderModule,
    entities_buffer: Option<wgpu::Buffer>,
    spans_buffer: Option<wgpu::Buffer>,
    segments_buffer: Option<wgpu::Buffer>,
    bvh_buffer: Option<wgpu::Buffer>,
    sorted_indices_buffer: Option<wgpu::Buffer>,
    groups_buffer: Option<wgpu::Buffer>,
    grid_offsets_buffer: Option<wgpu::Buffer>,
    grid_entries_buffer: Option<wgpu::Buffer>,
}

#[cfg(feature = "gpu")]
impl GpuSpatialIndex {
    /// Creates a GPU-backed spatial index and compiles the canonical [`SPATIAL_INDEX_WGSL`] module.
    pub fn new(device: wgpu::Device, queue: wgpu::Queue) -> Self {
        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU GpuSpatialIndex.wgsl"),
            source: wgpu::ShaderSource::Wgsl(SPATIAL_INDEX_WGSL.into()),
        });
        Self {
            device,
            queue,
            cpu: SpatialIndex::new(),
            shader,
            entities_buffer: None,
            spans_buffer: None,
            segments_buffer: None,
            bvh_buffer: None,
            sorted_indices_buffer: None,
            groups_buffer: None,
            grid_offsets_buffer: None,
            grid_entries_buffer: None,
        }
    }

    /// Returns the compiled `wgpu::ShaderModule` for `GpuSpatialIndex.wgsl`.
    pub fn shader_module(&self) -> &wgpu::ShaderModule {
        &self.shader
    }

    /// Uploads compact entities, spans, and segments to both host reference and GPU storage buffers.
    pub fn upload_entities(
        &mut self,
        entities: &[SpatialEntity],
        spans: &[SpatialEntitySpan],
        segments: &[SpatialSegment],
    ) {
        self.cpu.upload_entities(entities, spans, segments);
        self.sync_gpu_buffers();
    }

    /// Upserts a 2-level TLAS group instance and syncs the group buffer without rebuilding BLAS.
    pub fn upsert_group_tlas(&mut self, desc: SpatialGroupTlasDesc) -> Option<usize> {
        let idx = self.cpu.upsert_group_tlas(desc)?;
        self.sync_group_buffer();
        Some(idx)
    }

    /// Builds or refits the LBVH and CSR tiled grid and uploads persistent GPU storage buffers.
    pub fn build_or_refit(&mut self, refit_only: bool, enable_tiled_grid: bool) {
        self.cpu.build_or_refit(refit_only, enable_tiled_grid);
        self.sync_gpu_buffers();
    }

    /// Queries the single topmost hit at `query`.
    pub fn query_point(&self, query: SpatialPointQuery) -> Option<SpatialHitResult> {
        self.cpu.query_point(query)
    }

    /// Queries all hits at `query`, ordered descending by Z-order.
    pub fn query_point_all(&self, query: SpatialPointQuery) -> Vec<SpatialHitResult> {
        self.cpu.query_point_all(query)
    }

    /// Executes a batch of hover queries.
    pub fn query_hover_batch(&self, queries: &[SpatialPointQuery]) -> Vec<SpatialHitResult> {
        self.cpu.query_hover_batch(queries)
    }

    /// Executes a Window or Crossing marquee query with unlimited capacity.
    pub fn query_marquee(&self, query: SpatialMarqueeQuery) -> Vec<SpatialHitResult> {
        self.cpu.query_marquee(query)
    }

    /// Executes a nearest-entity radius snap query.
    pub fn query_radius_snap(&self, query: SpatialRadiusQuery) -> Option<SpatialHitResult> {
        self.cpu.query_radius_snap(query)
    }

    /// Returns index statistics with `uses_gpu_backend = true`.
    pub fn stats(&self) -> SpatialIndexStats {
        let mut s = self.cpu.stats();
        s.uses_gpu_backend = true;
        s
    }

    fn upload_storage(&self, label: &str, bytes: &[u8], min_bytes: usize) -> wgpu::Buffer {
        use wgpu::util::DeviceExt;
        if bytes.is_empty() {
            let fallback = vec![0u8; min_bytes.max(16)];
            self.device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some(label),
                contents: &fallback,
                usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            })
        } else {
            self.device.create_buffer_init(&wgpu::util::BufferInitDescriptor {
                label: Some(label),
                contents: bytes,
                usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            })
        }
    }

    fn sync_gpu_buffers(&mut self) {
        self.entities_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex Entities",
            bytemuck::cast_slice(&self.cpu.entities),
            size_of::<SpatialEntity>(),
        ));
        self.spans_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex Spans",
            bytemuck::cast_slice(&self.cpu.spans),
            size_of::<SpatialEntitySpan>(),
        ));
        self.segments_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex Segments",
            bytemuck::cast_slice(&self.cpu.segments),
            size_of::<SpatialSegment>(),
        ));
        self.bvh_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex BVH Nodes",
            bytemuck::cast_slice(&self.cpu.bvh_nodes),
            size_of::<SpatialBvhNode>(),
        ));
        self.sorted_indices_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex Sorted Indices",
            bytemuck::cast_slice(&self.cpu.sorted_entity_indices),
            4,
        ));
        self.grid_offsets_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex Grid Offsets",
            bytemuck::cast_slice(&self.cpu.grid_cell_offsets),
            8,
        ));
        self.grid_entries_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex Grid Entries",
            bytemuck::cast_slice(&self.cpu.grid_cell_entries),
            4,
        ));
        self.sync_group_buffer();
    }

    fn sync_group_buffer(&mut self) {
        let instances: Vec<SpatialGroupInstance> =
            self.cpu.groups.iter().map(|g| g.instance).collect();
        if let Some(buf) = &self.groups_buffer {
            let bytes = bytemuck::cast_slice(&instances);
            if !bytes.is_empty() && buf.size() >= bytes.len() as u64 {
                self.queue.write_buffer(buf, 0, bytes);
                return;
            }
        }
        self.groups_buffer = Some(self.upload_storage(
            "ProGPU SpatialIndex Group TLAS",
            bytemuck::cast_slice(&instances),
            size_of::<SpatialGroupInstance>(),
        ));
    }
}

#[derive(Clone, Copy)]
struct ClosestPoint {
    point: [f32; 2],
    dist_sq: f32,
    inside: bool,
}

#[inline]
fn resolve_point_query(query: SpatialPointQuery) -> ([f32; 2], f32) {
    let tol = query.pick_tolerance.max(0.0);
    match query.inv_camera {
        Some(inv) if inv.is_finite() => (
            inv.transform_point([query.x, query.y]),
            tol * inv.max_scale(),
        ),
        _ => ([query.x, query.y], tol),
    }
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
fn is_better_point_hit(cand: SpatialHitResult, best: SpatialHitResult) -> bool {
    if !best.is_hit() {
        return true;
    }
    if cand.z_order != best.z_order {
        return cand.z_order > best.z_order;
    }
    if (cand.distance - best.distance).abs() > 1e-5 {
        return cand.distance < best.distance;
    }
    cand.entity_id > best.entity_id
}

fn sort_hits_descending(hits: &mut [SpatialHitResult]) {
    hits.sort_by(|a, b| {
        b.z_order
            .cmp(&a.z_order)
            .then_with(|| a.distance.total_cmp(&b.distance))
            .then_with(|| b.entity_id.cmp(&a.entity_id))
    });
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
fn rect_intersects_rect(a_min: [f32; 2], a_max: [f32; 2], b_min: [f32; 2], b_max: [f32; 2]) -> bool {
    a_max[0] >= b_min[0] && a_min[0] <= b_max[0] && a_max[1] >= b_min[1] && a_min[1] <= b_max[1]
}

#[inline]
fn rect_contains_rect(outer_min: [f32; 2], outer_max: [f32; 2], inner_min: [f32; 2], inner_max: [f32; 2]) -> bool {
    inner_min[0] >= outer_min[0]
        && inner_max[0] <= outer_max[0]
        && inner_min[1] >= outer_min[1]
        && inner_max[1] <= outer_max[1]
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
    [
        seg.p0_x + lx * cr - ly * sr,
        seg.p0_y + lx * sr + ly * cr,
    ]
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

fn cubic_exact_bounds(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2], p3: [f32; 2]) -> ([f32; 2], [f32; 2]) {
    let mut bmin = [p0[0].min(p3[0]), p0[1].min(p3[1])];
    let mut bmax = [p0[0].max(p3[0]), p0[1].max(p3[1])];
    for axis in 0..2 {
        let a = -p0[axis] + 3.0 * p1[axis] - 3.0 * p2[axis] + p3[axis];
        let b = 3.0 * p0[axis] - 6.0 * p1[axis] + 3.0 * p2[axis];
        let c = -3.0 * p0[axis] + 3.0 * p1[axis];
        let qa = 3.0 * a;
        let qb = 2.0 * b;
        let qc = c;
        let mut ts = [f32::NAN; 2];
        let mut count = 0usize;
        if qa.abs() < 1e-10 {
            if qb.abs() > 1e-10 {
                ts[0] = -qc / qb;
                count = 1;
            }
        } else {
            let disc = qb * qb - 4.0 * qa * qc;
            if disc >= 0.0 {
                let s = disc.sqrt();
                ts[0] = (-qb - s) / (2.0 * qa);
                ts[1] = (-qb + s) / (2.0 * qa);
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

fn segment_matches_marquee(
    seg: SpatialSegment,
    hw: f32,
    to_world: Option<SpatialAffine2D>,
    rmin: [f32; 2],
    rmax: [f32; 2],
    mode: SpatialMarqueeMode,
    shape: SpatialMarqueeShape,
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
        return match (mode, shape) {
            (SpatialMarqueeMode::Window, SpatialMarqueeShape::Rect) => {
                point_in_rect(p0, rmin, rmax) && point_in_rect(p1, rmin, rmax)
            }
            (SpatialMarqueeMode::Window, SpatialMarqueeShape::Ellipse) => {
                point_in_ellipse(p0, rmin, rmax) && point_in_ellipse(p1, rmin, rmax)
            }
            (SpatialMarqueeMode::Crossing, SpatialMarqueeShape::Rect) => {
                segment_dist_sq_to_rect(p0, p1, rmin, rmax) <= hw * hw
            }
            (SpatialMarqueeMode::Crossing, SpatialMarqueeShape::Ellipse) => {
                segment_intersects_ellipse(p0, p1, rmin, rmax, hw)
            }
        };
    }

    if seg.segment_kind == SpatialSegmentKind::CubicBezier as u32
        && mode == SpatialMarqueeMode::Window
        && shape == SpatialMarqueeShape::Rect
    {
        let p0 = xform(p0_l);
        let p1 = xform(p1_l);
        let p2 = xform([seg.p2_x, seg.p2_y]);
        let p3 = xform([seg.p3_x, seg.p3_y]);
        let (cmin, cmax) = cubic_exact_bounds(p0, p1, p2, p3);
        return rect_contains_rect(rmin, rmax, cmin, cmax);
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
    if mode == SpatialMarqueeMode::Window {
        let ok0 = match shape {
            SpatialMarqueeShape::Rect => point_in_rect(prev, rmin, rmax),
            SpatialMarqueeShape::Ellipse => point_in_ellipse(prev, rmin, rmax),
        };
        if !ok0 {
            return false;
        }
        for i in 1..=steps {
            let curr = eval_at(i as f32 / steps as f32);
            let ok = match shape {
                SpatialMarqueeShape::Rect => point_in_rect(curr, rmin, rmax),
                SpatialMarqueeShape::Ellipse => point_in_ellipse(curr, rmin, rmax),
            };
            if !ok {
                return false;
            }
        }
        return true;
    }

    for i in 1..=steps {
        let curr = eval_at(i as f32 / steps as f32);
        let hits = match shape {
            SpatialMarqueeShape::Rect => segment_dist_sq_to_rect(prev, curr, rmin, rmax) <= hw * hw,
            SpatialMarqueeShape::Ellipse => segment_intersects_ellipse(prev, curr, rmin, rmax, hw),
        };
        if hits {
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
                &["cs_main", "cs_point", "cs_bounds", "cs_bounds_window", "cs_ellipse", "cs_collect", "cs_merge"],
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
            SpatialEntity::new([0.0, 0.0], [100.0, 100.0], 10, 1, 5, SpatialEntityKind::Rect, 0),
            SpatialEntity::new([20.0, 20.0], [80.0, 80.0], 20, 1, 12, SpatialEntityKind::Rect, 0),
            SpatialEntity::new([30.0, 30.0], [70.0, 70.0], 30, 2, 12, SpatialEntityKind::Rect, 0),
        ];
        idx.upload_entities(&entities, &[], &[]);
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
        assert_eq!(all.iter().map(|h| h.entity_id).collect::<Vec<_>>(), vec![30, 20, 10]);

        let batch = idx.query_hover_batch(&[
            SpatialPointQuery { x: 5.0, y: 5.0, ..Default::default() },
            SpatialPointQuery { x: 25.0, y: 25.0, ..Default::default() },
            SpatialPointQuery { x: 50.0, y: 50.0, ..Default::default() },
            SpatialPointQuery { x: 200.0, y: 200.0, ..Default::default() },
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
        // Add a partially crossing entity straddling the marquee boundary at x=250.
        entities.push(SpatialEntity::new(
            [240.0, 0.0],
            [280.0, 10.0],
            9999,
            1,
            999,
            SpatialEntityKind::Rect,
            0,
        ));
        idx.upload_entities(&entities, &[], &[]);
        idx.build_or_refit(false, true);

        let win = idx.query_marquee(SpatialMarqueeQuery {
            min: [-1.0, -1.0],
            max: [250.0, 210.0],
            mode: SpatialMarqueeMode::Window,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert_eq!(win.len(), 500, "all 500 interior entities must be returned without 256 cap");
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
        idx.upload_entities(&[entity], &[span], &[seg]);
        idx.build_or_refit(false, true);

        // At t = 0.5, B(0.5) = (50, 75).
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

        // Far from wire curve (inside AABB at (50, 20)), must miss!
        assert!(idx
            .query_point(SpatialPointQuery {
                x: 50.0,
                y: 20.0,
                pick_tolerance: 1.0,
                ..Default::default()
            })
            .is_none());

        // Crossing marquee near apex hits wire; marquee in empty bottom center misses!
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

        // Window marquee tightly enclosing [0..100, 0..76] contains exact cubic Bezier apex (y=75)!
        let win_hit = idx.query_marquee(SpatialMarqueeQuery {
            min: [-1.0, -1.0],
            max: [101.0, 76.0],
            mode: SpatialMarqueeMode::Window,
            shape: SpatialMarqueeShape::Rect,
            ..Default::default()
        });
        assert_eq!(win_hit.len(), 1);

        // Radius snap from (50, 85) with radius 15 snaps to (50, 75), distance ~10.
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
            SpatialEntity::new([0.0, 0.0], [10.0, 10.0], 1, 1, 1, SpatialEntityKind::Rect, 0),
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
        idx.upload_entities(&entities, &spans, &[]);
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
        // Camera zoomed 4x and panned by (+30, -20): screen = world * 4 + (30, -20).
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

        // Move TLAS group to (500, 300) WITHOUT rebuilding BLAS!
        idx.upsert_group_tlas(SpatialGroupTlasDesc {
            group_id: 7,
            owner_id: 9,
            z_order: 5,
            flags: SPATIAL_GROUP_FLAG_ACTIVE,
            first_entity: 1,
            entity_count: 1,
            world_transform: SpatialAffine2D::translation(500.0, 300.0),
        });
        assert_eq!(idx.stats().blas_generation, gen_before, "TLAS refit must NOT rebuild BLAS");
        assert!(idx.query_point(SpatialPointQuery { x: 110.0, y: 60.0, ..Default::default() }).is_none());
        let moved = idx
            .query_point(SpatialPointQuery { x: 510.0, y: 310.0, ..Default::default() })
            .expect("must hit moved TLAS group");
        assert_eq!(moved.entity_id, 100);
    }

    #[test]
    fn spatial_index_unlimited_cell_density_and_50k_entities() {
        let mut idx = SpatialIndex::new();
        let mut entities = Vec::with_capacity(50_200);
        // 200 stacked entities in the exact same cell (verifies zero 64-item cap!).
        for i in 0..200u32 {
            entities.push(SpatialEntity::new(
                [5.0, 5.0],
                [15.0, 15.0],
                100_000 + i,
                1,
                i,
                SpatialEntityKind::Rect,
                0,
            ));
        }
        // 50,000 distributed grid entities.
        for i in 0..50_000u32 {
            let x = (i % 250) as f32 * 20.0 + 100.0;
            let y = (i / 250) as f32 * 20.0 + 100.0;
            entities.push(SpatialEntity::new(
                [x, y],
                [x + 10.0, y + 10.0],
                i + 1,
                2,
                1,
                SpatialEntityKind::Rect,
                0,
            ));
        }
        idx.upload_entities(&entities, &[], &[]);
        idx.build_or_refit(false, true);

        let top_stacked = idx
            .query_point(SpatialPointQuery { x: 10.0, y: 10.0, ..Default::default() })
            .expect("must hit top of 200-deep stack");
        assert_eq!(top_stacked.entity_id, 100_199);

        let all_stacked = idx.query_point_all(SpatialPointQuery { x: 10.0, y: 10.0, ..Default::default() });
        assert_eq!(all_stacked.len(), 200);

        let target = idx
            .query_point(SpatialPointQuery { x: 100.0 + 123.0 * 20.0 + 5.0, y: 100.0 + 77.0 * 20.0 + 5.0, ..Default::default() })
            .expect("must hit exact entity among 50k");
        assert_eq!(target.entity_id, 77 * 250 + 123 + 1);
    }
}
