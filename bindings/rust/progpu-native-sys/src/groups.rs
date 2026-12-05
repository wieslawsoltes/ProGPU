// The retained groups of the C ABI (`progpu_native.h`, "Retained groups";
// docs/native/retained-groups.md), written by hand as bindgen writes them until the bindings are
// regenerated: a delta of group records, its metrics, and a group's place and content.
use crate::progpu::*;

pub const PROGPU_NATIVE_SCENE_FLAG_GROUP_DELTA: u32 = 1;
pub const PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD: u32 = 64;
pub const PROGPU_NATIVE_SCENE_COMMAND_GROUP_REMOVE: u32 = 65;
pub const PROGPU_NATIVE_SCENE_COMMAND_GROUP_CONTENT: u32 = 66;
pub const PROGPU_NATIVE_SCENE_COMMAND_GROUP_PROPERTIES: u32 = 67;
pub const PROGPU_NATIVE_SCENE_COMMAND_GROUP_MOVE: u32 = 68;
pub const PROGPU_NATIVE_GROUP_PROPERTY_TRANSFORM: u32 = 1;
pub const PROGPU_NATIVE_GROUP_PROPERTY_CLIP: u32 = 2;
pub const PROGPU_NATIVE_GROUP_PROPERTY_OPACITY: u32 = 4;
pub const PROGPU_NATIVE_GROUP_CLIP_NONE: u32 = 0;
pub const PROGPU_NATIVE_GROUP_CLIP_RECTANGLE: u32 = 1;
pub const PROGPU_NATIVE_GROUP_CLIP_ROUNDED_RECTANGLE: u32 = 2;
pub const PROGPU_NATIVE_GROUP_APPEND: u32 = 0xFFFF_FFFF;

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_scene_group_properties {
    pub mask: u32,
    pub clip_kind: u32,
    pub transform: progpu_native_affine_2d,
    pub clip_rect: progpu_native_image_rect,
    pub clip_radius_x: f32,
    pub clip_radius_y: f32,
    pub opacity: f32,
    pub reserved: u32,
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_scene_group_record {
    pub struct_size: u32,
    pub index: u32,
    pub group_id: u64,
    pub parent_id: u64,
    pub fragment_offset: u32,
    pub fragment_size: u32,
    pub properties: progpu_native_scene_group_properties,
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_group_delta_metrics {
    pub struct_size: u32,
    pub validation_error: u32,
    pub error_record: u32,
    pub record_count: u32,
    pub group_count: u64,
    pub content_bytes: u64,
    pub contents_replaced: u64,
    pub contents_unchanged: u64,
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_group_info {
    pub struct_size: u32,
    pub index: u32,
    pub parent_id: u64,
    pub child_count: u64,
    pub content_size: u64,
    pub content_hash: u64,
    pub properties: progpu_native_scene_group_properties,
}

const _: () = {
    assert!(core::mem::size_of::<progpu_native_scene_group_properties>() == 64);
    assert!(core::mem::size_of::<progpu_native_scene_group_record>() == 96);
    assert!(core::mem::offset_of!(progpu_native_scene_group_record, properties) == 32);
    assert!(core::mem::size_of::<progpu_native_group_delta_metrics>() == 48);
    assert!(core::mem::size_of::<progpu_native_group_info>() == 104);
};

extern "C" {
    pub fn progpu_native_engine_apply_group_delta(
        engine: *mut progpu_native_engine,
        delta: *const ::core::ffi::c_void,
        delta_size: usize,
        metrics: *mut progpu_native_group_delta_metrics,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_get_group(
        engine: *mut progpu_native_engine,
        scene_id: u64,
        group_id: u64,
        info: *mut progpu_native_group_info,
    ) -> progpu_native_status;
}
