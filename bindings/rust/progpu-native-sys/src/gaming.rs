// Raw C ABI bindings for ProGPU Gaming / RHI / DX12 / Vulkan / Metal / Custom SPI
// and Memory Budget / Zero-Alloc / Profiler hooks (Issue #1731, Epic E1-E2).

use super::progpu::{
    progpu_native_engine, progpu_native_scene_frame_metrics, progpu_native_status,
};
use core::ffi::{c_char, c_void};

pub const PROGPU_NATIVE_BACKEND_ABI_D3D12_2026_12: u32 = 4;
pub const PROGPU_NATIVE_BACKEND_ABI_VULKAN_2026_12: u32 = 5;
pub const PROGPU_NATIVE_BACKEND_ABI_METAL_2026_12: u32 = 6;
pub const PROGPU_NATIVE_BACKEND_ABI_CUSTOM_SPI_2026_12: u32 = 7;

pub const PROGPU_NATIVE_CAPABILITY_D3D12_NATIVE: u64 = 1u64 << 55;
pub const PROGPU_NATIVE_CAPABILITY_EXTERNAL_COMMAND_LIST: u64 = 1u64 << 56;
pub const PROGPU_NATIVE_CAPABILITY_XBOX_GDKX_SHIM: u64 = 1u64 << 57;
pub const PROGPU_NATIVE_CAPABILITY_MEMORY_BUDGET_GOVERNANCE: u64 = 1u64 << 58;
pub const PROGPU_NATIVE_CAPABILITY_ZERO_ALLOC_FRAME_MODE: u64 = 1u64 << 59;
pub const PROGPU_NATIVE_CAPABILITY_CUSTOM_RHI_SPI: u64 = 1u64 << 60;

pub const PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION: u32 = 1;
pub const PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION: u32 = 1;
pub const PROGPU_RHI_CUSTOM_SPI_VERSION: u32 = 1;

pub const PROGPU_NATIVE_PROFILER_NONE: u32 = 0;
pub const PROGPU_NATIVE_PROFILER_PIX: u32 = 1;
pub const PROGPU_NATIVE_PROFILER_RENDERDOC: u32 = 2;
pub const PROGPU_NATIVE_PROFILER_TRACY: u32 = 3;
pub const PROGPU_NATIVE_PROFILER_CUSTOM: u32 = 4;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_memory_budget_options {
    pub struct_size: u32,
    pub flags: u32,
    pub max_gpu_bytes: u64,
    pub max_staging_bytes: u64,
    pub suspend_target_bytes: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_frame_alloc_stats {
    pub struct_size: u32,
    pub zero_alloc_enabled: u32,
    pub steady_state_frames: u64,
    pub heap_allocs_last_frame: u64,
    pub heap_allocs_total: u64,
    pub ring_buffer_capacity_bytes: u64,
    pub ring_buffer_peak_bytes: u64,
    pub ring_slot_count: u32,
    pub active_ring_slot: u32,
}

#[repr(C)]
#[derive(Clone, Copy)]
pub struct progpu_native_profiler_hooks {
    pub struct_size: u32,
    pub backend: u32,
    pub flags: u32,
    pub reserved: u32,
    pub user_data: *mut c_void,
    pub begin_event: Option<unsafe extern "C" fn(*mut c_void, u32, *const c_char)>,
    pub end_event: Option<unsafe extern "C" fn(*mut c_void)>,
    pub set_marker: Option<unsafe extern "C" fn(*mut c_void, u32, *const c_char)>,
}

#[repr(C)]
pub struct progpu_native_dx12_engine {
    _unused: [u8; 0],
}

#[repr(C)]
pub struct progpu_native_vk_engine {
    _unused: [u8; 0],
}

#[repr(C)]
pub struct progpu_native_mtl_engine {
    _unused: [u8; 0],
}

#[repr(C)]
pub struct progpu_native_custom_rhi_engine {
    _unused: [u8; 0],
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_dx12_swapchain_options {
    pub struct_size: u32,
    pub width: u32,
    pub height: u32,
    pub buffer_count: u32,
    pub target_format: u32,
    pub allow_tearing: u32,
    pub refresh_rate_hz: u32,
    pub enable_presentx: u32,
    pub frame_pipeline_token: u64,
    pub hwnd_or_swapchain: usize,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_dx12_engine_options {
    pub struct_size: u32,
    pub native_abi_version: u32,
    pub adapter_abi_version: u32,
    pub target_format: u32,
    pub feature_flags: u32,
    pub frames_in_flight: u32,
    pub d3d12_device: usize,
    pub d3d12_command_queue: usize,
    pub descriptor_heap: usize,
    pub descriptor_heap_offset: u32,
    pub descriptor_heap_count: u32,
    pub upload_ring_bytes_per_frame: u64,
    pub flags: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_dx12_command_list_params {
    pub struct_size: u32,
    pub flags: u32,
    pub command_list: usize,
    pub rtv_cpu_descriptor: u64,
    pub dsv_cpu_descriptor: u64,
    pub target_resource: usize,
    pub initial_resource_state: u32,
    pub final_resource_state: u32,
    pub viewport_width: u32,
    pub viewport_height: u32,
    pub dpi_scale: f32,
    pub preserve_target: u32,
    pub frame_index: u64,
    pub clear_color: [f32; 4],
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_dx12_rhi_diagnostics {
    pub struct_size: u32,
    pub is_external_device: u32,
    pub is_xbox_gdkx: u32,
    pub enhanced_barriers_active: u32,
    pub frames_in_flight: u32,
    pub active_ring_slot: u32,
    pub execute_command_lists_count: u64,
    pub recorded_barrier_count: u64,
    pub recorded_draw_packets: u64,
    pub upload_ring_capacity_bytes: u64,
    pub upload_ring_used_bytes: u64,
    pub descriptor_watermark: u64,
    pub bound_external_resources: u64,
    pub presentx_tokens_submitted: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_rhi_interop_stats {
    pub struct_size: u32,
    pub backend_abi: u32,
    pub frames_in_flight: u32,
    pub active_ring_slot: u32,
    pub recorded_frames: u64,
    pub recorded_barriers: u64,
    pub recorded_draw_packets: u64,
    pub extra_queue_submissions: u64,
    pub bound_external_images: u64,
    pub upload_ring_capacity_bytes: u64,
    pub upload_ring_peak_bytes: u64,
}

pub const PROGPU_NATIVE_COOKED_PACK_MAGIC: u32 = 0x4B50_4353;
pub const PROGPU_NATIVE_ASD_SODB_MAGIC: u32 = 0x4244_4F53;
pub const PROGPU_NATIVE_DX12_PIPELINE_LIB_MAGIC: u32 = 0x424C_5044;
pub const PROGPU_NATIVE_ASD_SCHEMA_VERSION: u32 = 1;
pub const PROGPU_NATIVE_CLOSED_PSO_FAMILY_COUNT: u32 = 32;

pub const PROGPU_NATIVE_COOKED_FORMAT_DXIL_SM66: u32 = 1;
pub const PROGPU_NATIVE_COOKED_FORMAT_SPIRV: u32 = 2;
pub const PROGPU_NATIVE_COOKED_FORMAT_METALLIB: u32 = 3;
pub const PROGPU_NATIVE_COOKED_FORMAT_HLSL_SM66: u32 = 4;

pub const PROGPU_NATIVE_ACO_FP16_MATH: u32 = 1 << 0;
pub const PROGPU_NATIVE_ACO_SCALARIZED_UNIFORMS: u32 = 1 << 1;
pub const PROGPU_NATIVE_ACO_STATIC_ROOT_SIGNATURE: u32 = 1 << 2;
pub const PROGPU_NATIVE_ACO_BRANCHLESS_SDF: u32 = 1 << 3;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_sodb_entry {
    pub struct_size: u32,
    pub family: u16,
    pub blend_flags: u16,
    pub variant: u32,
    pub color_format: u32,
    pub recipe: u32,
    pub aco_flags: u32,
    pub aco_vgpr_estimate: u32,
    pub root_constant_dwords: u32,
    pub root_signature_hash: u64,
    pub vs_dxil_hash: u64,
    pub ps_dxil_hash: u64,
    pub cs_dxil_hash: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_sodb_summary {
    pub struct_size: u32,
    pub schema_version: u32,
    pub entry_count: u32,
    pub closed_set_complete: u32,
    pub total_bytes: u64,
    pub build_identity: u64,
    pub sodb_hash: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_asd_stats {
    pub struct_size: u32,
    pub cooked_pack_loaded: u32,
    pub pipeline_library_loaded: u32,
    pub zero_runtime_wgsl_translation: u32,
    pub cooked_shader_count: u64,
    pub cached_pso_count: u64,
    pub cold_pso_stalls: u64,
}

pub const PROGPU_NATIVE_CAPABILITY_HDR_COMPOSITING: u64 = 1u64 << 61;
pub const PROGPU_NATIVE_CAPABILITY_FSR_UPSCALING_OVERLAY: u64 = 1u64 << 62;

pub const PROGPU_NATIVE_TEXTURE_FORMAT_RGBA16_FLOAT: u32 = 5;
pub const PROGPU_NATIVE_TEXTURE_FORMAT_RGB10A2_UNORM: u32 = 6;

pub const PROGPU_NATIVE_HDR_COLOR_SPACE_SDR_SRGB: u32 = 0;
pub const PROGPU_NATIVE_HDR_COLOR_SPACE_SCRGB_LINEAR: u32 = 1;
pub const PROGPU_NATIVE_HDR_COLOR_SPACE_HDR10_PQ_BT2020: u32 = 2;

pub const PROGPU_NATIVE_HDR_COMPOSITE_POST_TONEMAP: u32 = 0;
pub const PROGPU_NATIVE_HDR_COMPOSITE_PRE_TONEMAP_DIEGETIC: u32 = 1;

pub const PROGPU_NATIVE_FSR_MODE_OFF: u32 = 0;
pub const PROGPU_NATIVE_FSR_MODE_4_1_2_POST_UPSCALE: u32 = 1;
pub const PROGPU_NATIVE_FSR_MODE_4_1_2_LITE_HANDHELD: u32 = 2;
pub const PROGPU_NATIVE_FSR_MODE_FRAME_GEN_HUDLESS: u32 = 3;

pub const PROGPU_NATIVE_COLOR_VISION_NONE: u32 = 0;
pub const PROGPU_NATIVE_COLOR_VISION_PROTANOPIA: u32 = 1;
pub const PROGPU_NATIVE_COLOR_VISION_DEUTERANOPIA: u32 = 2;
pub const PROGPU_NATIVE_COLOR_VISION_TRITANOPIA: u32 = 3;
pub const PROGPU_NATIVE_COLOR_VISION_ACHROMATOPSIA: u32 = 4;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_hdr_options {
    pub struct_size: u32,
    pub color_space: u32,
    pub composite_mode: u32,
    pub paper_white_nits: f32,
    pub max_luminance_nits: f32,
    pub min_luminance_nits: f32,
    pub sdr_white_scale_override: f32,
    pub flags: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_upscale_options {
    pub struct_size: u32,
    pub mode: u32,
    pub emit_reactive_mask: u32,
    pub skip_clean_frames: u32,
    pub preserve_upscaled_target: u32,
    pub reactive_mask_strength: f32,
    pub hud_layer_generation: u64,
    pub reserved: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_color_vision_options {
    pub struct_size: u32,
    pub mode: u32,
    pub simulate: u32,
    pub severity: f32,
    pub flags: u32,
}

extern "C" {
    pub fn progpu_native_engine_set_memory_budget(
        engine: *mut progpu_native_engine,
        options: *const progpu_native_memory_budget_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_get_memory_budget(
        engine: *const progpu_native_engine,
        options: *mut progpu_native_memory_budget_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_trim_for_suspend(
        engine: *mut progpu_native_engine,
        freed_bytes: *mut u64,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_set_zero_alloc_mode(
        engine: *mut progpu_native_engine,
        enabled: u8,
        ring_capacity_bytes: u64,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_get_frame_alloc_stats(
        engine: *const progpu_native_engine,
        stats: *mut progpu_native_frame_alloc_stats,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_set_profiler_hooks(
        engine: *mut progpu_native_engine,
        hooks: *const progpu_native_profiler_hooks,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_set_hdr_options(
        engine: *mut progpu_native_engine,
        options: *const progpu_native_hdr_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_get_hdr_options(
        engine: *const progpu_native_engine,
        options: *mut progpu_native_hdr_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_set_upscale_options(
        engine: *mut progpu_native_engine,
        options: *const progpu_native_upscale_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_get_upscale_options(
        engine: *const progpu_native_engine,
        options: *mut progpu_native_upscale_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_set_color_vision_options(
        engine: *mut progpu_native_engine,
        options: *const progpu_native_color_vision_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_get_color_vision_options(
        engine: *const progpu_native_engine,
        options: *mut progpu_native_color_vision_options,
    ) -> progpu_native_status;

    pub fn progpu_native_dx12_get_adapter_abi_version() -> u32;
    pub fn progpu_native_dx12_is_xbox_gdkx_build() -> u8;
    pub fn progpu_native_dx12_engine_create(
        options: *const progpu_native_dx12_engine_options,
        swapchain: *const progpu_native_dx12_swapchain_options,
        engine: *mut *mut progpu_native_dx12_engine,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_engine_create_external(
        options: *const progpu_native_dx12_engine_options,
        engine: *mut *mut progpu_native_dx12_engine,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_engine_destroy(engine: *mut progpu_native_dx12_engine);
    pub fn progpu_native_dx12_render_into_command_list(
        engine: *mut progpu_native_dx12_engine,
        params: *const progpu_native_dx12_command_list_params,
        scene_stream: *const c_void,
        scene_stream_size: usize,
        metrics: *mut progpu_native_scene_frame_metrics,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_trim_for_suspend(
        engine: *mut progpu_native_dx12_engine,
        freed_bytes: *mut u64,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_get_rhi_diagnostics(
        engine: *const progpu_native_dx12_engine,
        diagnostics: *mut progpu_native_dx12_rhi_diagnostics,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_load_cooked_shader_pack(
        engine: *mut progpu_native_dx12_engine,
        pack_bytes: *const c_void,
        pack_size: usize,
        loaded_shader_count: *mut u32,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_enumerate_closed_pso_set(
        engine: *const progpu_native_dx12_engine,
        target_format: u32,
        entries: *mut progpu_native_sodb_entry,
        entry_capacity: usize,
        total_count: *mut usize,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_export_sodb(
        engine: *const progpu_native_dx12_engine,
        target_format: u32,
        buffer: *mut c_void,
        capacity: usize,
        written: *mut usize,
        summary: *mut progpu_native_sodb_summary,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_export_pipeline_library(
        engine: *const progpu_native_dx12_engine,
        buffer: *mut c_void,
        capacity: usize,
        written: *mut usize,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_import_pipeline_library(
        engine: *mut progpu_native_dx12_engine,
        bytes: *const c_void,
        byte_size: usize,
        imported_pso_count: *mut u32,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_get_asd_stats(
        engine: *const progpu_native_dx12_engine,
        stats: *mut progpu_native_asd_stats,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_set_hdr_options(
        engine: *mut progpu_native_dx12_engine,
        options: *const progpu_native_hdr_options,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_set_upscale_options(
        engine: *mut progpu_native_dx12_engine,
        options: *const progpu_native_upscale_options,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_set_color_vision_options(
        engine: *mut progpu_native_dx12_engine,
        options: *const progpu_native_color_vision_options,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_should_skip_hudless_frame(
        engine: *const progpu_native_dx12_engine,
        hud_layer_generation: u64,
    ) -> u8;
    pub fn progpu_native_dx12_import_shared_video_surface(
        engine: *mut progpu_native_dx12_engine,
        video: *const progpu_native_video_surface_desc,
    ) -> progpu_native_status;
    pub fn progpu_native_dx12_unbind_video_surface(
        engine: *mut progpu_native_dx12_engine,
        resource_id: u64,
    ) -> progpu_native_status;
    pub fn progpu_native_vk_import_external_video_surface(
        engine: *mut progpu_native_vk_engine,
        video: *const progpu_native_video_surface_desc,
    ) -> progpu_native_status;
    pub fn progpu_native_mtl_import_iosurface_video(
        engine: *mut progpu_native_mtl_engine,
        video: *const progpu_native_video_surface_desc,
    ) -> progpu_native_status;

    pub fn progpu_native_rhi_interop_get_abi_version() -> u32;
}

pub const PROGPU_NATIVE_CAPABILITY_NV12_P010_VIDEO_IMPORT: u64 = 1u64 << 63;
pub const PROGPU_NATIVE_SCENE_IMAGE_NV12: u32 = 1 << 9;
pub const PROGPU_NATIVE_SCENE_IMAGE_P010: u32 = 1 << 10;

pub const PROGPU_NATIVE_VIDEO_FORMAT_NV12: u32 = 1;
pub const PROGPU_NATIVE_VIDEO_FORMAT_P010: u32 = 2;

pub const PROGPU_NATIVE_VIDEO_MATRIX_BT601: u32 = 0;
pub const PROGPU_NATIVE_VIDEO_MATRIX_BT709: u32 = 1;
pub const PROGPU_NATIVE_VIDEO_MATRIX_BT2020: u32 = 2;

pub const PROGPU_NATIVE_VIDEO_TRANSFER_SDR_BT709: u32 = 0;
pub const PROGPU_NATIVE_VIDEO_TRANSFER_ST2084_PQ: u32 = 1;
pub const PROGPU_NATIVE_VIDEO_TRANSFER_HLG: u32 = 2;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_video_surface_desc {
    pub struct_size: u32,
    pub pixel_format: u32,
    pub color_matrix: u32,
    pub transfer_function: u32,
    pub full_range: u32,
    pub width: u32,
    pub height: u32,
    pub flags: u32,
    pub max_cll_nits: f32,
    pub max_fall_nits: f32,
    pub resource_id: u64,
    pub generation: u64,
    pub shared_handle_or_fd: u64,
    pub y_plane_handle: u64,
    pub uv_plane_handle: u64,
}

pub const PROGPU_NATIVE_SHADER_STAGE_VERTEX: u32 = 0;
pub const PROGPU_NATIVE_SHADER_STAGE_FRAGMENT: u32 = 1;
pub const PROGPU_NATIVE_SHADER_STAGE_COMPUTE: u32 = 2;

pub const PROGPU_NATIVE_BINDING_INVALID: u32 = 0;
pub const PROGPU_NATIVE_BINDING_UNIFORM_BUFFER: u32 = 1;
pub const PROGPU_NATIVE_BINDING_UNIFORM_BUFFER_DYNAMIC: u32 = 2;
pub const PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_ONLY: u32 = 3;
pub const PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_ONLY_DYNAMIC: u32 = 4;
pub const PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_WRITE: u32 = 5;
pub const PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_WRITE_DYNAMIC: u32 = 6;
pub const PROGPU_NATIVE_BINDING_SAMPLED_TEXTURE: u32 = 7;
pub const PROGPU_NATIVE_BINDING_STORAGE_TEXTURE_READ_ONLY: u32 = 8;
pub const PROGPU_NATIVE_BINDING_STORAGE_TEXTURE_READ_WRITE: u32 = 9;
pub const PROGPU_NATIVE_BINDING_SAMPLER: u32 = 10;
pub const PROGPU_NATIVE_BINDING_ACCELERATION_STRUCTURE: u32 = 11;
pub const PROGPU_NATIVE_BINDING_EXTERNAL_TEXTURE: u32 = 12;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default)]
pub struct progpu_native_bind_group_entry_desc {
    pub group_index: u32,
    pub binding: u32,
    pub kind: u32,
    pub count: u32,
}

#[repr(C)]
#[derive(Clone, Copy, Debug)]
pub struct progpu_native_stage_shader_request {
    pub struct_size: u32,
    pub stage: u32,
    pub zero_initialize_workgroup_memory: u32,
    pub bind_group_count: u32,
    pub device: *mut c_void,
    pub wgsl_source: *const core::ffi::c_char,
    pub wgsl_source_size: usize,
    pub shader_label: *const core::ffi::c_char,
    pub shader_label_size: usize,
    pub entry_point: *const core::ffi::c_char,
    pub entry_point_size: usize,
    pub fragment_entry_point: *const core::ffi::c_char,
    pub fragment_entry_point_size: usize,
    pub bindings: *const progpu_native_bind_group_entry_desc,
    pub binding_count: usize,
}

pub type progpu_native_stage_shader_factory_fn = Option<
    unsafe extern "C" fn(
        user_data: *mut c_void,
        request: *const progpu_native_stage_shader_request,
    ) -> *mut c_void,
>;

extern "C" {
    pub fn progpu_native_device_set_stage_shader_factory(
        device: *mut c_void,
        factory: progpu_native_stage_shader_factory_fn,
        user_data: *mut c_void,
    ) -> progpu_native_status;
}

// Deterministic Frame Capture, WebGPU Timestamp Profiler & PGFC v1 Replay Gate API (ABI v5).
pub const PROGPU_NATIVE_FRAME_CAPTURE_MAGIC: u32 = 0x4346_4750;
pub const PROGPU_NATIVE_FRAME_CAPTURE_VERSION: u32 = 1;
pub const PROGPU_NATIVE_FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS: u32 = 1 << 0;
pub const PROGPU_NATIVE_FRAME_CAPTURE_FLAG_HAS_OVERDRAW: u32 = 1 << 1;
pub const PROGPU_NATIVE_FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM: u32 = 1 << 2;
pub const PROGPU_NATIVE_FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH: u32 = 1 << 3;
pub const PROGPU_NATIVE_FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION: u32 = 1 << 4;
pub const PROGPU_NATIVE_FRAME_CAPTURE_OPT_ENABLE: u32 = 1 << 0;
pub const PROGPU_NATIVE_FRAME_CAPTURE_OPT_TIMESTAMPS: u32 = 1 << 1;
pub const PROGPU_NATIVE_FRAME_CAPTURE_OPT_OVERDRAW: u32 = 1 << 2;
pub const PROGPU_NATIVE_FRAME_CAPTURE_OPT_REQUIRE_FORMAL: u32 = 1 << 3;

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct progpu_native_frame_capture_options {
    pub struct_size: u32,
    pub flags: u32,
    pub max_profiled_passes: u32,
    pub max_overdraw_depth: u32,
    pub max_mean_overdraw_milli: u32,
    pub reserved0: u32,
    pub max_gpu_bytes: u64,
    pub max_staging_bytes: u64,
    pub suspend_target_bytes: u64,
    pub max_frame_gpu_duration_ns: u64,
    pub text_proof_digest: u64,
    pub geometry_proof_digest: u64,
}

#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct progpu_native_frame_capture_summary {
    pub struct_size: u32,
    pub flags: u32,
    pub frame_index: u64,
    pub viewport_width: u32,
    pub viewport_height: u32,
    pub pass_count: u32,
    pub budget_flags: u32,
    pub utilization_bps: u32,
    pub max_overdraw: u32,
    pub mean_overdraw_milli: u32,
    pub gate_flags: u32,
    pub total_gpu_duration_ns: u64,
    pub total_cpu_encode_ns: u64,
    pub owned_gpu_bytes: u64,
    pub archive_byte_size: u64,
    pub command_stream_hash: u64,
    pub pass_graph_hash: u64,
    pub overdraw_hash: u64,
    pub framebuffer_hash: u64,
    pub text_proof_digest: u64,
    pub geometry_proof_digest: u64,
    pub archive_checksum: u64,
}

const _: [(); 72] = [(); core::mem::size_of::<progpu_native_frame_capture_options>()];
const _: [(); 136] = [(); core::mem::size_of::<progpu_native_frame_capture_summary>()];

extern "C" {
    pub fn progpu_native_engine_set_frame_capture_options(
        engine: *mut progpu_native_engine,
        options: *const progpu_native_frame_capture_options,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_get_frame_capture_summary(
        engine: *const progpu_native_engine,
        summary: *mut progpu_native_frame_capture_summary,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_export_frame_capture(
        engine: *const progpu_native_engine,
        destination: *mut u8,
        destination_capacity: usize,
        written_bytes: *mut usize,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_verify_frame_capture_replay(
        engine: *const progpu_native_engine,
        baseline_pgfc: *const u8,
        baseline_pgfc_size: usize,
        require_formal_attestation: u32,
        out_gate_flags: *mut u32,
        out_budget_violations: *mut u32,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_replay_frame_capture(
        engine: *mut progpu_native_engine,
        frame: *const super::progpu::progpu_native_scene_frame,
        baseline_pgfc: *const u8,
        baseline_pgfc_size: usize,
        require_formal_attestation: u32,
        out_gate_flags: *mut u32,
        out_budget_violations: *mut u32,
        out_replay_summary: *mut progpu_native_frame_capture_summary,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_export_frame_capture_chrome_trace(
        engine: *const progpu_native_engine,
        destination: *mut u8,
        destination_capacity: usize,
        written_bytes: *mut usize,
    ) -> progpu_native_status;
    pub fn progpu_native_engine_export_frame_capture_overdraw_rgba8(
        engine: *const progpu_native_engine,
        destination: *mut u8,
        destination_capacity: usize,
        out_width: *mut u32,
        out_height: *mut u32,
        written_bytes: *mut usize,
    ) -> progpu_native_status;
}
