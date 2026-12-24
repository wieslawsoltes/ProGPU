//! Foundational analytic geometry, 56-byte GPU vertex ABI, and core error types for ProGPU.
//!
//! This crate has no GPU, text, font, or image-codec dependencies.

pub mod geometry;

/// Foundational domain and capacity errors shared across ProGPU crates.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
pub enum CoreError {
    /// A coordinate, extent, transform, or style is outside the supported domain.
    #[error("invalid geometry or render frame")]
    InvalidInput,
    /// The request exceeds a buffer, index, or device capacity.
    #[error("capacity exceeded")]
    Capacity,
    /// A retained resource belongs to a different renderer generation.
    #[error("resource belongs to another renderer")]
    ResourceDomain,
    /// The explicitly selected execution route is unavailable.
    #[error("requested execution path is not supported")]
    UnsupportedExecution,
}
