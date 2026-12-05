//! Original direct-frame state, independent of retained-scene commands.
//!
//! These owned descriptors preserve the source's append-only prefix policies.
//! Resolution performs no GPU work. A renderer must separately admit actual
//! same-device texture owners, complete clip geometry and its target resources.
use super::wire::{self, WireRecord, constants::*};
use crate::Error;
use std::sync::Arc;
mod effect;
mod frame;
mod glyph;
#[cfg(feature = "gpu")]
pub mod gpu;
pub mod image;
mod mask;
mod path;
mod state;
mod vector;
pub use effect::{NativeDirectEffectChain, resolve_direct_effect};
pub use frame::NativeDirectFrame;
#[cfg(feature = "gpu")]
pub use glyph::PreparedNativeDirectGlyph;
pub use glyph::{
    NativeDirectGlyphCache, NativeDirectGlyphCpuCoverage, NativeDirectGlyphInput,
    NativeDirectGlyphPacket, NativeDirectGlyphPrefix, NativeDirectGlyphRaster,
};
#[cfg(feature = "gpu")]
pub use gpu::{
    NativeDirectGlyphRenderMetrics, NativeDirectImageRenderMetrics, NativeDirectPathRenderMetrics,
    NativeDirectRenderMetrics, NativeDirectRenderer,
};
pub use mask::{NativeDirectClipChain, NativeDirectMask, NativeDirectMaskPrefix};
pub use path::{
    NativeDirectPathCache, NativeDirectPathInput, NativeDirectPathPacket, NativeDirectPathPrefix,
    NativeDirectPathRaster,
};
pub use state::{NativeDirectDrawState, NativeDirectStatePrefix, NativeResolvedDirectState};
pub use vector::{
    NativeDirectDashStyle, NativeDirectGeometry, NativeDirectPolyline, NativeDirectRect,
    NativeDirectSpline, NativeDirectVectorCompiler, NativeDirectVectorExecution,
    NativeDirectVectorFamily, NativeDirectVectorPacket, NativeDirectVectorSource,
};

fn finite_rect(rect: wire::ImageRect) -> bool {
    [rect.x, rect.y, rect.width, rect.height]
        .into_iter()
        .all(f32::is_finite)
}
fn positive_rect(rect: wire::ImageRect) -> bool {
    finite_rect(rect) && rect.width > 0.0 && rect.height > 0.0
}

/// Actual selected views supply equality; dimensions and format remain source
/// metadata until the independent GPU consumer admits its retained owner.
#[cfg(feature = "gpu")]
pub type NativeGpuDirectDrawState =
    NativeDirectDrawState<super::engine_resources::NativeImageTexture>;
#[cfg(feature = "gpu")]
impl NativeGpuDirectDrawState {
    /// Resolve direct draw state for the actual attachment and optional viewport.
    pub fn resolve_for_attachment(
        &self,
        target: &super::engine_gpu::NativeRenderAttachment,
        dpi_scale: f32,
    ) -> Result<NativeResolvedDirectState<super::engine_resources::NativeImageTexture>, Error> {
        self.resolve(target.size(), dpi_scale, |view| {
            view.view() == target.view()
        })
    }
}
