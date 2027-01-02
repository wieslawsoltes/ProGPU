// Raw FFI bindings for `progpu_native_spatial_index.h` (Pillar 2: GPU-Resident Spatial Index & Compute Hit-Testing).

use crate::progpu::{progpu_native_affine_2d, progpu_native_engine, progpu_native_status};

#[inline]
const fn identity_affine_2d() -> progpu_native_affine_2d {
    progpu_native_affine_2d {
        m11: 1.0,
        m12: 0.0,
        m21: 0.0,
        m22: 1.0,
        m31: 0.0,
        m32: 0.0,
    }
}

#[repr(C)]
pub struct progpu_native_spatial_index {
    _unused: [u8; 0],
}

pub const PROGPU_NATIVE_SPATIAL_INVALID_INDEX: u32 = 0xffff_ffff;

pub const PROGPU_NATIVE_SPATIAL_ENTITY_KIND_MASK: u32 = 0x0000_000f;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HIDDEN: u32 = 1 << 4;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_NON_PICKABLE: u32 = 1 << 5;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HAS_SEGMENTS: u32 = 1 << 6;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_GROUP_LOCAL: u32 = 1 << 7;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_CATEGORY_SHIFT: u32 = 8;

pub const PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF: u32 = 1 << 0;
pub const PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID: u32 = 1 << 1;

pub const PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NONE: u32 = 0;
pub const PROGPU_NATIVE_SPATIAL_GROUP_FLAG_HIDDEN: u32 = 1 << 0;
pub const PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NON_PICKABLE: u32 = 1 << 1;
pub const PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE: u32 = 1 << 2;

pub const PROGPU_NATIVE_SPATIAL_BUILD_FULL: u32 = 0;
pub const PROGPU_NATIVE_SPATIAL_BUILD_REFIT_ONLY: u32 = 1 << 0;
pub const PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID: u32 = 1 << 1;
pub const PROGPU_NATIVE_SPATIAL_BUILD_DISABLE_TILED_GRID: u32 = 1 << 2;

pub const PROGPU_NATIVE_SPATIAL_ENTITY_AABB: u32 = 0;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_RECT: u32 = 1;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE: u32 = 2;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_LINE: u32 = 3;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_POLYLINE: u32 = 4;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_CUBIC_BEZIER: u32 = 5;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_ARC: u32 = 6;
pub const PROGPU_NATIVE_SPATIAL_ENTITY_POINT: u32 = 7;

pub const PROGPU_NATIVE_SPATIAL_SEGMENT_LINE: u32 = 0;
pub const PROGPU_NATIVE_SPATIAL_SEGMENT_QUADRATIC_BEZIER: u32 = 1;
pub const PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER: u32 = 2;
pub const PROGPU_NATIVE_SPATIAL_SEGMENT_ARC: u32 = 3;

pub const PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW: u32 = 0;
pub const PROGPU_NATIVE_SPATIAL_MARQUEE_CROSSING: u32 = 1;

pub const PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT: u32 = 0;
pub const PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE: u32 = 1;

pub const PROGPU_NATIVE_SPATIAL_BACKEND_CPU: u32 = 0;
pub const PROGPU_NATIVE_SPATIAL_BACKEND_GPU_COMPUTE: u32 = 1;

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_spatial_entity {
    pub min_x: f32,
    pub min_y: f32,
    pub max_x: f32,
    pub max_y: f32,
    pub entity_id: u32,
    pub owner_id: u32,
    pub z_order: u32,
    pub kind_flags: u32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_spatial_entity_span {
    pub first_segment: u32,
    pub segment_count: u32,
    pub group_index: u32,
    pub stroke_half_width: f32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_spatial_segment {
    pub p0_x: f32,
    pub p0_y: f32,
    pub p1_x: f32,
    pub p1_y: f32,
    pub p2_x: f32,
    pub p2_y: f32,
    pub p3_x: f32,
    pub p3_y: f32,
    pub segment_kind: u32,
    pub entity_index: u32,
    pub half_width: f32,
    pub flags: u32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_spatial_bvh_node {
    pub min_x: f32,
    pub min_y: f32,
    pub max_x: f32,
    pub max_y: f32,
    pub left_or_first: u32,
    pub right_or_count: u32,
    pub parent: u32,
    pub flags: u32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_spatial_group_instance {
    pub inv_m11: f32,
    pub inv_m12: f32,
    pub inv_m21: f32,
    pub inv_m22: f32,
    pub inv_m31: f32,
    pub inv_m32: f32,
    pub world_min_x: f32,
    pub world_min_y: f32,
    pub world_max_x: f32,
    pub world_max_y: f32,
    pub blas_root: u32,
    pub blas_node_count: u32,
    pub owner_id: u32,
    pub z_order: u32,
    pub flags: u32,
    pub group_id: u32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_spatial_hit_result {
    pub hit: u32,
    pub entity_id: u32,
    pub owner_id: u32,
    pub entity_index: u32,
    pub z_order: u32,
    pub distance: f32,
    pub hit_x: f32,
    pub hit_y: f32,
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_spatial_index_create_desc {
    pub struct_size: u32,
    pub flags: u32,
    pub engine: *mut progpu_native_engine,
    pub max_grid_dimension: u32,
    pub max_cells_per_entity: u32,
}

impl Default for progpu_native_spatial_index_create_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            flags: 0,
            engine: core::ptr::null_mut(),
            max_grid_dimension: 0,
            max_cells_per_entity: 0,
        }
    }
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_spatial_group_tlas_desc {
    pub struct_size: u32,
    pub group_id: u32,
    pub owner_id: u32,
    pub z_order: u32,
    pub flags: u32,
    pub first_entity: u32,
    pub entity_count: u32,
    pub has_explicit_inv_transform: u32,
    pub world_transform: progpu_native_affine_2d,
    pub inv_transform: progpu_native_affine_2d,
}

impl Default for progpu_native_spatial_group_tlas_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            group_id: 0,
            owner_id: 0,
            z_order: 0,
            flags: 0,
            first_entity: 0,
            entity_count: 0,
            has_explicit_inv_transform: 0,
            world_transform: identity_affine_2d(),
            inv_transform: identity_affine_2d(),
        }
    }
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_spatial_point_query_desc {
    pub struct_size: u32,
    pub x: f32,
    pub y: f32,
    pub pick_tolerance: f32,
    pub filter_mask: u32,
    pub use_inv_camera: u32,
    pub inv_camera: progpu_native_affine_2d,
}

impl Default for progpu_native_spatial_point_query_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            x: 0.0,
            y: 0.0,
            pick_tolerance: 0.0,
            filter_mask: 0,
            use_inv_camera: 0,
            inv_camera: identity_affine_2d(),
        }
    }
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_spatial_marquee_query_desc {
    pub struct_size: u32,
    pub min_x: f32,
    pub min_y: f32,
    pub max_x: f32,
    pub max_y: f32,
    pub mode: u32,
    pub shape: u32,
    pub filter_mask: u32,
    pub use_inv_camera: u32,
    pub inv_camera: progpu_native_affine_2d,
}

impl Default for progpu_native_spatial_marquee_query_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            min_x: 0.0,
            min_y: 0.0,
            max_x: 0.0,
            max_y: 0.0,
            mode: 0,
            shape: 0,
            filter_mask: 0,
            use_inv_camera: 0,
            inv_camera: identity_affine_2d(),
        }
    }
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_spatial_radius_query_desc {
    pub struct_size: u32,
    pub x: f32,
    pub y: f32,
    pub radius: f32,
    pub filter_mask: u32,
    pub use_inv_camera: u32,
    pub inv_camera: progpu_native_affine_2d,
}

impl Default for progpu_native_spatial_radius_query_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            x: 0.0,
            y: 0.0,
            radius: 0.0,
            filter_mask: 0,
            use_inv_camera: 0,
            inv_camera: identity_affine_2d(),
        }
    }
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_spatial_index_stats {
    pub struct_size: u32,
    pub entity_count: u32,
    pub segment_count: u32,
    pub bvh_node_count: u32,
    pub group_count: u32,
    pub grid_width: u32,
    pub grid_height: u32,
    pub grid_entry_count: u32,
    pub grid_overflow_count: u32,
    pub backend_kind: u32,
    pub blas_generation: u64,
    pub tlas_generation: u64,
    pub scene_min_x: f32,
    pub scene_min_y: f32,
    pub scene_max_x: f32,
    pub scene_max_y: f32,
}

unsafe extern "C" {
    pub fn progpu_native_spatial_index_create(
        desc: *const progpu_native_spatial_index_create_desc,
        out_index: *mut *mut progpu_native_spatial_index,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_destroy(index: *mut progpu_native_spatial_index);
    pub fn progpu_native_spatial_index_upload_entities(
        index: *mut progpu_native_spatial_index,
        entities: *const progpu_native_spatial_entity,
        entity_count: u32,
        spans: *const progpu_native_spatial_entity_span,
        span_count: u32,
        segments: *const progpu_native_spatial_segment,
        segment_count: u32,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_upsert_group_tlas(
        index: *mut progpu_native_spatial_index,
        group_desc: *const progpu_native_spatial_group_tlas_desc,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_remove_group_tlas(
        index: *mut progpu_native_spatial_index,
        group_id: u32,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_clear_groups(
        index: *mut progpu_native_spatial_index,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_build_or_refit(
        index: *mut progpu_native_spatial_index,
        build_flags: u32,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_query_point(
        index: *const progpu_native_spatial_index,
        query: *const progpu_native_spatial_point_query_desc,
        out_results: *mut progpu_native_spatial_hit_result,
        result_capacity: u32,
        out_written_count: *mut u32,
        out_total_matches: *mut u32,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_query_hover_batch(
        index: *const progpu_native_spatial_index,
        queries: *const progpu_native_spatial_point_query_desc,
        query_count: u32,
        out_top_hits: *mut progpu_native_spatial_hit_result,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_query_marquee(
        index: *const progpu_native_spatial_index,
        query: *const progpu_native_spatial_marquee_query_desc,
        out_results: *mut progpu_native_spatial_hit_result,
        result_capacity: u32,
        out_written_count: *mut u32,
        out_total_matches: *mut u32,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_query_radius(
        index: *const progpu_native_spatial_index,
        query: *const progpu_native_spatial_radius_query_desc,
        out_nearest_hit: *mut progpu_native_spatial_hit_result,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_get_stats(
        index: *const progpu_native_spatial_index,
        out_stats: *mut progpu_native_spatial_index_stats,
    ) -> progpu_native_status;
    pub fn progpu_native_spatial_index_get_wgsl_entry_point_count() -> u32;
    pub fn progpu_native_spatial_index_get_wgsl_entry_point(
        index: u32,
    ) -> *const ::core::ffi::c_char;
}
