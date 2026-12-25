//! Safe Rust over the ProGPU native engine.

#![deny(unsafe_op_in_unsafe_fn)]

mod gaming;
mod scene_writer;
mod submit;

pub use gaming::{
    MemoryBudget, get_frame_alloc_stats, set_memory_budget, set_zero_alloc_mode, trim_for_suspend,
};
pub use scene_writer::{SceneWriteError, SceneWriter};
pub use submit::submit_scene_stream;
