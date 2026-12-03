//! Safe Rust over the ProGPU native engine.

#![deny(unsafe_op_in_unsafe_fn)]

mod scene_writer;
mod submit;

pub use scene_writer::{SceneWriteError, SceneWriter};
pub use submit::submit_scene_stream;
