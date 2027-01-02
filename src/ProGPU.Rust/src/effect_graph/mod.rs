//! Unified WGSL Effect Graph & Material System for ProGPU.
//!
//! Provides an immutable DAG IR, pass-fusing WGSL compiler, pooled intermediate
//! texture lifetime planner, structural pipeline cache key generator, and canonical
//! material builders for WinUI Acrylic, WinUI Mica/MicaAlt, macOS 26 Liquid Glass,
//! animated shader transitions, and planar/RGB video filter graphs.

pub mod compiler;
pub mod ir;
pub mod materials;

#[cfg(test)]
mod tests;

pub use compiler::{
    CompiledEffectGraph, CompiledEffectPass, CompiledInputSourceKind, CompiledPassInput, compile,
    validate,
};
pub use ir::{
    EffectBlendMode, EffectGlassShapeKind, EffectGraphBuilder, EffectGraphDefinition, EffectNode,
    EffectNodeKind, EffectPixelFormat, EffectSamplerMode, EffectSourceKind, EffectTransferFunction,
    EffectTransitionKind, EffectUniformBinding, EffectValidationError, EffectYuvColorSpace,
    MAX_CONVOLVE_ELEMENTS, MAX_DEPTH, MAX_DUAL_KAWASE_ITERATIONS, MAX_EXTRA_INPUTS, MAX_NODES,
    MAX_PASS_INPUTS,
};
pub use materials::{
    LiquidGlassOptions, TransitionOptions, VideoFilterGraphOptions, WinUiAcrylicOptions,
    WinUiMicaOptions, create_macos26_liquid_glass, create_transition, create_video_filter_graph,
    create_winui_acrylic, create_winui_mica, create_winui_mica_alt,
};
