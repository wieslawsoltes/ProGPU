//! Safe Rust over the ProGPU native engine.

#![deny(unsafe_op_in_unsafe_fn)]

mod effect_graph;
mod external_texture;
mod gaming;
mod scene_writer;
mod spatial_index;
mod submit;

pub use effect_graph::NativeEffectGraph;
pub use external_texture::NativeExternalTextureLease;
pub use gaming::{
    MemoryBudget, dx12_export_sodb, dx12_get_asd_stats, dx12_import_pipeline_library,
    dx12_import_shared_video_surface, dx12_load_cooked_shader_pack,
    dx12_should_skip_hudless_frame, get_frame_alloc_stats, mtl_import_iosurface_video,
    set_color_vision_options, set_hdr_options, set_memory_budget, set_upscale_options,
    set_zero_alloc_mode, trim_for_suspend, vk_import_external_video_surface,
};
pub use scene_writer::{SceneWriteError, SceneWriter};
pub use spatial_index::{NativeSpatialIndex, SpatialMarqueeMode, SpatialMarqueeShape};
pub use submit::submit_scene_stream;
