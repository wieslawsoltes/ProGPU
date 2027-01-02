// The C ABI of `native/progpu_native_browser_c.h` and the browser entry of the engine
// (`progpu_native_browser.h`), on wasm32-unknown-emscripten.

use crate::progpu::{progpu_native_engine, progpu_native_status};

pub const PROGPU_NATIVE_BROWSER_ADAPTER_ABI_VERSION: u32 = 1;

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_browser_engine_options {
    pub struct_size: u32,
    pub native_abi_version: u32,
    pub adapter_abi_version: u32,
    pub target_format: u32,
    pub reserved0: u32,
    pub reserved1: u32,
    pub device: usize,
    pub queue: usize,
    pub flags: u64,
}

#[repr(C)]
pub struct progpu_native_browser_canvas {
    _unused: [u8; 0],
}

unsafe extern "C" {
    pub fn progpu_native_browser_engine_create(
        options: *const progpu_native_browser_engine_options,
        engine: *mut *mut progpu_native_engine,
    ) -> progpu_native_status;
    pub fn progpu_native_browser_imported_device() -> usize;
    pub fn progpu_native_browser_device_queue(device: usize) -> usize;
    pub fn progpu_native_browser_canvas_create(
        device: usize,
        selector: *const ::core::ffi::c_char,
        native_format: u32,
        canvas: *mut *mut progpu_native_browser_canvas,
    ) -> ::core::ffi::c_int;
    pub fn progpu_native_browser_canvas_destroy(canvas: *mut progpu_native_browser_canvas);
    pub fn progpu_native_browser_canvas_begin_frame(
        canvas: *mut progpu_native_browser_canvas,
        width: u32,
        height: u32,
        view: *mut usize,
    ) -> ::core::ffi::c_int;
    pub fn progpu_native_browser_canvas_end_frame(canvas: *mut progpu_native_browser_canvas);

    // Direct JS-WebGPU binary bridge API (progpu_native_browser_bridge.h)
    pub fn progpu_native_browser_bridge_instance() -> usize;
    pub fn progpu_native_browser_bridge_device() -> usize;
    pub fn progpu_native_browser_bridge_queue() -> usize;
    pub fn progpu_native_browser_bridge_set_limits(
        max_texture_dimension_2d: u32,
        max_buffer_size: u64,
        max_storage_buffer_binding_size: u64,
        max_bind_groups: u32,
    );
    pub fn progpu_native_browser_bridge_set_target(target_id: u32);
    pub fn progpu_native_browser_bridge_begin_frame(
        target_id: u32,
        width: u32,
        height: u32,
        native_format: u32,
        out_texture: *mut usize,
        out_view: *mut usize,
    ) -> ::core::ffi::c_int;
    pub fn progpu_native_browser_bridge_end_frame(
        target_id: u32,
        texture: usize,
        view: usize,
    );
    pub fn progpu_native_browser_bridge_flush(target_id: u32) -> ::core::ffi::c_int;
    pub fn progpu_native_browser_bridge_set_async_pipelines(enabled: ::core::ffi::c_int);
    pub fn progpu_native_browser_bridge_reset();
    pub fn progpu_native_browser_bridge_generation() -> u64;
    pub fn progpu_native_browser_bridge_is_ready() -> ::core::ffi::c_int;
    pub fn progpu_native_browser_bridge_preferred_format() -> u32;
    pub fn progpu_native_browser_bridge_sync_limits();
    pub fn progpu_native_browser_bridge_set_supports_compute(supported: ::core::ffi::c_int);
    pub fn progpu_native_browser_bridge_supports_compute() -> ::core::ffi::c_int;
    pub fn progpu_native_browser_bridge_copy_external_video_frame(
        target_id: u32,
        dst_texture: usize,
        frame_id: u32,
        width: u32,
        height: u32,
        flip_y: u32,
    ) -> ::core::ffi::c_int;
    pub fn progpu_native_browser_bridge_set_supports_external_texture(
        supported: ::core::ffi::c_int,
    );
    pub fn progpu_native_browser_bridge_supports_external_texture() -> ::core::ffi::c_int;
    pub fn progpu_native_browser_bridge_import_external_video_frame(
        device: usize,
        frame_id: u32,
        external_texture_id: u32,
        color_space_flags: u32,
        fallback_texture_id: u32,
    ) -> ::core::ffi::c_int;
}
