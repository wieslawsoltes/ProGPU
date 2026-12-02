//! Original retained operation order, separate from GPU bundle realization.
use super::*;
use crate::{
    geometry::VectorVertex,
    native_scene::{
        draw::{NativeAnalyticDraw, NativeGlyphDraw, NativePathDraw},
        engine_resources::{
            effects::NativeEffectPlan,
            layers::{
                NativeLayerTargetId, NativeLayerTargetPlan, NativeLayerTargetRequest,
                native_layer_quad, native_transformed_layer_quad,
            },
            masks::{NativeMaskRequest, NativeMaskTarget},
        },
        identity::presentation_content_hash,
    },
};
mod compile;
mod composite;
mod effect;
pub use composite::{NativeReplayAdvanced, NativeReplayComposite};
pub use effect::{NativeReplayEffect, NativeReplayShader};

/// Every ordinary draw owns an exact range in its retained family page.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeReplayDraw {
    /// Indexed vector or analytic geometry from the prepared vector page.
    Vector {
        /// Index of the first matching source command in this merged range.
        command_index: u32,
        /// Exact vertex and index selection within the vector page.
        draw: NativeAnalyticDraw,
    },
    /// Retained path coverage sampled through an admitted path quad.
    Path {
        /// Index of the first source path command in this merged range.
        command_index: u32,
        /// Exact draw selection within the retained path page.
        draw: NativePathDraw,
    },
    /// Retained glyph coverage or color bitmaps from the glyph page.
    Glyph {
        /// Index of the first source glyph command in this merged range.
        command_index: u32,
        /// Exact draw selection within the retained glyph page.
        draw: NativeGlyphDraw,
    },
    /// Draw index in the prepared image page.
    Image(u32),
    /// Draw index in the prepared native 3D page.
    ThreeD(u32),
}
/// Adjacent ordinary draws sharing the actual target and clip state.
#[derive(Clone, Debug)]
pub struct NativeReplayBundle {
    /// Zero-based first command covered by this clip span.
    pub first_command: u32,
    /// Zero-based last command covered by this clip span.
    pub last_command: u32,
    /// Actual render target consuming the complete span.
    pub target: NativeLayerTargetId,
    /// Scissor in the selected attachment's physical pixel coordinates.
    pub scissor: NativeScissor,
    /// Whether the span requires the target's depth attachment.
    pub uses_depth: bool,
    /// Exact prepared-mask request shared by these draws, when selected.
    pub mask: Option<Arc<NativeMaskRequest>>,
    /// Ordered merged draw ranges retained by this span.
    pub draws: Arc<[NativeReplayDraw]>,
}
/// A source scope remains represented even if its parent is not drawable.
#[derive(Clone)]
pub struct NativeReplayLayerPush {
    /// Index in the source layer occurrence inventory.
    pub occurrence: u32,
    /// Index of the source push command.
    pub command_index: u32,
    /// Original native command identity for the layer push.
    pub operation_id: u64,
    /// Actual isolated target slot for the source layer.
    pub target: NativeLayerTargetId,
    /// Actual parent target from before the layer push.
    pub parent: NativeLayerTargetId,
    /// Original layer extent in the selected physical frame.
    pub source_extent: NativeScissor,
    /// Physical extent of the receiving parent target.
    pub parent_extent: NativeScissor,
    /// Whether the layer's actual storage ignores alpha.
    pub ignore_alpha: bool,
    /// Whether layer initialization captures the actual parent pixels.
    pub backdrop: bool,
    /// Origin of the parent copy in parent-attachment pixels.
    pub backdrop_origin: [u32; 2],
    /// First vertex of the optional backdrop initialization or resolve quad.
    pub first_backdrop_resolve_vertex: Option<u32>,
    /// Whether the source selects retained layer content caching.
    pub cache_content: bool,
    /// Stable source cache identity used by the target planner.
    pub cache_identity: u64,
    /// Immutable revision of the cache's source content.
    pub cache_content_revision: u64,
    /// Replay operation identity for checking cached effect output at push.
    pub effect_cache_operation_id: u64,
    /// Whether exact submitted cache output can bypass the source content scope.
    pub can_skip_content_on_effect_cache: bool,
    /// Whether a final-device shader owns its independent source input capture.
    pub final_sample_shader: bool,
    /// Number of original effect nodes selected for this layer.
    pub effect_count: u32,
    /// Exact replay effect prepared for the selected layer, if present.
    pub effect: Option<NativeReplayEffect>,
    /// Operation index of the matching layer pop.
    pub pop_operation: u32,
}
/// Ordered end of an isolated layer and composition back to its actual parent.
#[derive(Clone)]
pub struct NativeReplayLayerPop {
    /// Index in the source layer occurrence inventory.
    pub occurrence: u32,
    /// Index of the original pop command.
    pub command_index: u32,
    /// Original native command identity for the layer pop.
    pub operation_id: u64,
    /// Actual isolated target supplying the source pixels.
    pub source: NativeLayerTargetId,
    /// Actual parent target receiving layer composition.
    pub target: NativeLayerTargetId,
    /// Whether the receiving target ignores stored alpha.
    pub target_ignores_alpha: bool,
    /// Logical source layer coverage expressed in the physical frame.
    pub source_extent: NativeScissor,
    /// Physical extent of the receiving parent target.
    pub parent_extent: NativeScissor,
    /// Prepared clip, geometry and blending choices for this composite.
    pub composite: NativeReplayComposite,
    /// Whether original source initialized this layer from parent pixels.
    pub backdrop: bool,
    /// Whether original source selected retained layer content caching.
    pub cache_content: bool,
    /// Stable source cache identity selected by the target planner.
    pub cache_identity: u64,
    /// Immutable revision of source content represented by this cached result.
    pub cache_content_revision: u64,
    /// Exact effect consumed by the pop operation, if present.
    pub effect: Option<NativeReplayEffect>,
    /// Operation index of the matching layer push.
    pub push_operation: u32,
}
/// Direct native RGB glyph replay tied to one proved materialized attachment.
#[derive(Clone)]
pub struct NativeReplayRgb {
    /// Zero-based source index of the selected RGB glyph command.
    pub command_index: u32,
    /// RGB draw page selected by the admitted resource plan.
    pub page_index: u32,
    /// Actual materialized attachment receiving the RGB draw.
    pub target: NativeLayerTargetId,
    /// Physical size and slot assignment of the actual attachment.
    pub allocation: NativeLayerTargetRequest,
    /// Exact target-local pixel clip for the RGB coverage draw.
    pub scissor: NativeScissor,
    /// Optional ordered per-draw mask covering the RGB source.
    pub mask: Option<Arc<NativeMaskRequest>>,
}
/// Empty Clear/RGB variants retain original bundle barriers without GPU work.
#[derive(Clone)]
pub enum NativeReplayOperation {
    /// Replay an ordinary clip span in source order.
    Bundle(NativeReplayBundle),
    /// Enter a materialized layer scope.
    PushLayer(NativeReplayLayerPush),
    /// Pop a materialized layer and composite its output.
    PopLayer(NativeReplayLayerPop),
    /// Replace actual attachment storage at the original Clear boundary.
    Clear {
        /// Stream command index of the Clear boundary.
        command_index: u32,
        /// Admitted Clear geometry. `None` retains only the original boundary.
        draw: Option<NativeTargetClearOperation>,
    },
    /// Render RGB glyph coverage at its source-order boundary.
    Rgb {
        /// Stream command index of the RGB glyph boundary.
        command_index: u32,
        /// Admitted RGB glyph draw. `None` retains only the original boundary.
        draw: Option<NativeReplayRgb>,
    },
}
/// Source planning counters for the immutable replay program.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeReplayMetrics {
    /// Original ordinary replay compilation count. RGB direct-pass draws are
    /// reported separately when those actual GPU passes execute.
    pub draw_calls: u64,
    /// Number of ordinary clip spans in the compiled program.
    pub bundle_count: u32,
    /// Number of merged ordinary draw ranges in those clip spans.
    pub bundle_draw_count: u64,
    /// Number of original transitions between draw families.
    pub family_switches: u64,
    /// Number of layer composite and resolve quads in the shared vertex page.
    pub layer_quad_count: u64,
    /// Number of advanced layer composite operations.
    pub advanced_count: u32,
    /// Number of original built-in effect nodes.
    pub builtin_effect_count: u32,
    /// Original dynamic-uniform staging bytes for built-in effect passes.
    pub builtin_effect_uniform_bytes: u64,
    /// Number of source ShaderEffect operations.
    pub shader_effect_count: u32,
    /// Original 528/592/608-byte bookkeeping, not actual shader buffer sizes.
    pub shader_uniform_bytes: u64,
    /// Number of explicit draw and layer mask requests.
    pub mask_request_count: u32,
    /// Number of admitted direct RGB glyph draws.
    pub rgb_draw_count: u32,
    /// Number of admitted storage Clear operations.
    pub target_clear_count: u32,
}
/// Immutable CPU program. Cache eligibility retains matched source scopes;
/// cache hits require the actual submitted GPU output generation at replay.
pub struct NativeReplayPlan {
    source: Arc<NativeSceneResourcePlan>,
    targets: Arc<NativeLayerTargetPlan>,
    operations: Arc<[NativeReplayOperation]>,
    vertices: Arc<[VectorVertex]>,
    root_copy_vertex: Option<u32>,
    metrics: NativeReplayMetrics,
}
impl NativeReplayPlan {
    /// Borrow the immutable source resource plan used to compile replay.
    pub fn source(&self) -> &Arc<NativeSceneResourcePlan> {
        &self.source
    }
    /// Borrow the exact assigned physical target plan.
    pub fn targets(&self) -> &Arc<NativeLayerTargetPlan> {
        &self.targets
    }
    /// Borrow all ordered replay operations, including source barriers.
    pub fn operations(&self) -> &[NativeReplayOperation] {
        &self.operations
    }
    /// Borrow the shared layer composite vertex inventory.
    pub fn vertices(&self) -> &[VectorVertex] {
        &self.vertices
    }
    /// First quad vertex of the final isolated-root copy, if required.
    pub fn root_copy_vertex(&self) -> Option<u32> {
        self.root_copy_vertex
    }
    /// Return original replay planning counters for this generation.
    pub fn metrics(&self) -> NativeReplayMetrics {
        self.metrics
    }
}
fn push<T>(values: &mut Vec<T>, value: T) -> Result<(), Error> {
    values.try_reserve(1).map_err(|_| Error::Capacity)?;
    values.push(value);
    Ok(())
}
fn append_quad(vertices: &mut Vec<VectorVertex>, quad: [VectorVertex; 4]) -> Result<u32, Error> {
    let first = u32::try_from(vertices.len()).map_err(|_| Error::Capacity)?;
    first.checked_add(4).ok_or(Error::Capacity)?;
    vertices.try_reserve(4).map_err(|_| Error::Capacity)?;
    vertices.extend_from_slice(&quad);
    Ok(first)
}
fn allocation(
    plan: &NativeLayerTargetPlan,
    target: NativeLayerTargetId,
) -> Result<NativeLayerTargetRequest, Error> {
    if let Some(request) = plan.requests().iter().find(|r| r.target == target) {
        return Ok(*request);
    }
    if target == NativeLayerTargetId::Root {
        let frame = plan.frame();
        return Ok(NativeLayerTargetRequest {
            target,
            size: [frame.width, frame.height],
            color: false,
            effects: false,
            depth: false,
            cache_identity: 0,
        });
    }
    Err(Error::ResourceDomain)
}
fn mask_request(
    source: &NativeSceneResourcePlan,
    resource: u32,
    frame: &NativeCommandFrame,
    extent: NativeScissor,
    state: Option<wire::State>,
) -> Result<Option<Arc<NativeMaskRequest>>, Error> {
    if resource == SCENE_NO_INDEX {
        return Ok(None);
    }
    Ok(Some(Arc::new(NativeMaskRequest::new(
        source.scene().clone(),
        resource,
        NativeMaskTarget {
            extent,
            presentation: frame.presentation,
            dpi_scale: frame.dpi_scale,
            source_state_dpi: frame.source_state_dpi,
        },
        state,
    )?)))
}
