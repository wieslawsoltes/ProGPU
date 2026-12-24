//! Analytic quad expansion re-exported from [`progpu_core::geometry`].
//! Each primitive takes O(1) work and four vertices/six indices. Recording is
//! amortized O(N); no tessellation or GPU initialization occurs here.

pub use progpu_core::geometry::*;
