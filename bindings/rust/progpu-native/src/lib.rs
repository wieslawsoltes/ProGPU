//! Safe Rust over the ProGPU native engine.

#![deny(unsafe_op_in_unsafe_fn)]

mod gaming;
mod scene_writer;
mod submit;

pub use gaming::{
    MemoryBudget, dx12_export_sodb, dx12_get_asd_stats, dx12_import_pipeline_library,
    dx12_load_cooked_shader_pack, get_frame_alloc_stats, set_memory_budget, set_zero_alloc_mode,
    trim_for_suspend,
};
pub use scene_writer::{SceneWriteError, SceneWriter};
pub use submit::submit_scene_stream;
