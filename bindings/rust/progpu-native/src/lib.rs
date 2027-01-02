//! Safe Rust over the ProGPU native engine.

#![deny(unsafe_op_in_unsafe_fn)]

mod gaming;
mod scene_writer;
mod submit;

pub use gaming::{
    dx12_export_sodb, dx12_get_asd_stats, dx12_import_pipeline_library,
    dx12_import_shared_video_surface, dx12_load_cooked_shader_pack, dx12_should_skip_hudless_frame,
    export_frame_capture, export_frame_capture_chrome_trace, export_frame_capture_overdraw_rgba8,
    get_frame_alloc_stats, get_frame_capture_summary, mtl_import_iosurface_video,
    replay_frame_capture, set_color_vision_options, set_frame_capture_options, set_hdr_options,
    set_memory_budget, set_upscale_options, set_zero_alloc_mode, trim_for_suspend,
    verify_frame_capture_replay, vk_import_external_video_surface, FrameCaptureReplayOutcome,
    MemoryBudget, OverdrawRgba8Image,
};
pub use scene_writer::{SceneWriteError, SceneWriter};
pub use submit::submit_scene_stream;
