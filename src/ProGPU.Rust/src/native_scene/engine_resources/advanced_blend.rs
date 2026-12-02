//! Original destination-reading layer resolve. Axis-clip ancestry is supplied by
//! the ordered scope producer, never inferred from a painted bounding envelope.
use super::*;
use crate::native_scene::execution::NativeScissor;
#[cfg(feature = "gpu")]
mod gpu;
#[cfg(feature = "gpu")]
mod root_copy;
#[cfg(feature = "gpu")]
pub use gpu::{
    NativeAdvancedBlendEngine, NativeAdvancedBlendMetrics, NativeAdvancedBlendRequest,
    NativeAdvancedScratchRequest, PreparedNativeAdvancedBlends,
};
#[cfg(feature = "gpu")]
pub use root_copy::PreparedNativeRootCopy;
/// Original destination-aware layer operation selected during replay.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeAdvancedBlendMode {
    /// Ordinary advanced group blending into captured destination pixels.
    Normal,
    /// Replace actual background under explicit fractional axis-clip coverage.
    ReplaceAxisBackground {
        /// Apply the original linear byte opacity arithmetic when selected.
        linear_byte: bool,
    },
    /// Composite nested source axis-clip coverage into the receiving target.
    AxisClipComposite,
}
impl NativeAdvancedBlendMode {
    /// Test whether this operator requires an independent coverage attachment.
    pub fn coverage(self) -> bool {
        self != Self::Normal
    }
    fn operation(self) -> u32 {
        match self {
            Self::Normal => 0,
            Self::ReplaceAxisBackground { linear_byte: false } => 2,
            Self::ReplaceAxisBackground { linear_byte: true } => 3,
            Self::AxisClipComposite => 4,
        }
    }
}
/// Exact pixel bounds obtained from consecutive original source axis clips.
/// The ordered producer stops this chain at the first ordinary group.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeAxisClipBounds {
    /// Left, top, right and bottom physical edges of the original parent clip.
    pub parent: [f32; 4],
    /// Left, top, right and bottom physical edges of the original child clip.
    pub child: [f32; 4],
}
/// Original 96-byte advanced blend uniform record.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, bytemuck::Pod, bytemuck::Zeroable)]
pub struct NativeAdvancedBlendUniforms {
    /// Actual source texture origin in destination-local pixels.
    pub source_origin: [f32; 2],
    /// Physical source extent sampled by the resolve.
    pub source_extent: [f32; 2],
    /// Original native group blend selection.
    pub blend_mode: u32,
    /// Original destination-aware shader operation selector.
    pub operation_kind: u32,
    /// Original raster-operation truth table value.
    pub raster_operation_code: u32,
    /// Original raster-operation pattern family.
    pub pattern_kind: u32,
    /// Original foreground pattern color.
    pub pattern_color: [f32; 4],
    /// Original background pattern color.
    pub pattern_background_color: [f32; 4],
    /// Original pattern origin in the selected target frame.
    pub pattern_origin: [f32; 2],
    /// Low word of the original pattern mask bits.
    pub pattern_mask_low: u32,
    /// High word of the original pattern mask bits.
    pub pattern_mask_high: u32,
    /// Original pattern interpretation flags.
    pub pattern_flags: u32,
    /// Reserved alignment word in the original shader layout.
    pub padding: u32,
    /// Actual pattern texture extent in texels.
    pub pattern_texture_extent: [f32; 2],
}
const _: () = {
    assert!(size_of::<NativeAdvancedBlendUniforms>() == 96);
    assert!(std::mem::offset_of!(NativeAdvancedBlendUniforms, operation_kind) == 20);
    assert!(std::mem::offset_of!(NativeAdvancedBlendUniforms, pattern_texture_extent) == 88);
};
/// Exact source, destination and shader sampling state for one advanced blend.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeAdvancedBlendSampling {
    source: NativeScissor,
    target: NativeScissor,
    mode: NativeAdvancedBlendMode,
    uniforms: NativeAdvancedBlendUniforms,
}
impl NativeAdvancedBlendSampling {
    /// Admit the original operator, source placement and receiving target frame.
    pub fn new(
        source: NativeScissor,
        target: NativeScissor,
        blend_mode: u32,
        mode: NativeAdvancedBlendMode,
        axis_bounds: Option<NativeAxisClipBounds>,
    ) -> Result<Self, Error> {
        if blend_mode > BLEND_MODULATE
            || (!mode.coverage()
                && (axis_bounds.is_some()
                    || !((BLEND_MULTIPLY..=BLEND_EXCLUSION).contains(&blend_mode)
                        || (BLEND_OVERLAY..=BLEND_LUMINOSITY).contains(&blend_mode))))
        {
            return Err(Error::InvalidInput);
        }
        let mut uniforms = NativeAdvancedBlendUniforms {
            source_origin: [
                source.x as f32 - target.x as f32,
                source.y as f32 - target.y as f32,
            ],
            source_extent: [source.width as f32, source.height as f32],
            blend_mode,
            operation_kind: mode.operation(),
            ..Default::default()
        };
        if let Some(bounds) = axis_bounds {
            if !bounds
                .parent
                .iter()
                .chain(bounds.child.iter())
                .all(|v| v.is_finite())
            {
                return Err(Error::InvalidInput);
            }
            uniforms.pattern_kind = 1;
            uniforms.pattern_color = bounds.parent;
            uniforms.pattern_background_color = [
                source_max(bounds.child[0], bounds.parent[0]),
                source_max(bounds.child[1], bounds.parent[1]),
                source_min(bounds.child[2], bounds.parent[2]),
                source_min(bounds.child[3], bounds.parent[3]),
            ];
        }
        Ok(Self {
            source,
            target,
            mode,
            uniforms,
        })
    }
    /// Return the actual source physical extent.
    pub fn source(&self) -> NativeScissor {
        self.source
    }
    /// Return the actual receiving physical extent.
    pub fn target(&self) -> NativeScissor {
        self.target
    }
    /// Return the selected original destination-aware operation.
    pub fn mode(&self) -> NativeAdvancedBlendMode {
        self.mode
    }
    /// Borrow the exact original blend shader uniform record.
    pub fn uniforms(&self) -> &NativeAdvancedBlendUniforms {
        &self.uniforms
    }
    /// Empty semantic extents retain zero sampling while the physical resolve
    /// uses the original one-pixel minimum required for a WebGPU scissor.
    pub fn source_size(&self) -> [u32; 2] {
        [self.source.width.max(1), self.source.height.max(1)]
    }
}

// C++ std::min/max retain the first operand on equality, including signed zero.
fn source_min(a: f32, b: f32) -> f32 {
    if b < a { b } else { a }
}
fn source_max(a: f32, b: f32) -> f32 {
    if a < b { b } else { a }
}
