//! Original native path page compilation and source physical coverage frames.
use super::*;
use crate::native_scene::{
    draw::NativePathDraw,
    engine_materials::NativeBrushPage,
    execution::{self, NativeCommandFrame, NativeScissor, NativeStateCursor},
    semantic::{source_draw, values},
};
mod compile;
pub(crate) use compile::counts as resource_counts;
#[cfg(feature = "gpu")]
pub(crate) mod gpu;
pub(crate) mod raster;
#[cfg(feature = "gpu")]
pub use gpu::{
    NativePathCoverageCommands, NativePathPageEngine, NativeRasterResourceMetrics,
    PreparedNativePathPage,
};
pub use raster::{
    NativePathCombineUniforms, NativePathRaster, NativePathRasterPage, NativePathUniforms,
};
/// Original source path placement preserved through coverage preparation.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeSourcePathFrame {
    /// Whether source path geometry is already in physical coordinates.
    pub physical: bool,
    /// Original horizontal placement offset.
    pub offset_x: f32,
    /// Original vertical placement offset.
    pub offset_y: f32,
    /// Horizontal DPI scale selected for source placement.
    pub dpi_x: f32,
    /// Vertical DPI scale selected for source placement.
    pub dpi_y: f32,
}
/// Native path source inventory and preparation byte counts.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativePathPageMetrics {
    /// Number of original ordered path draw commands.
    pub draw_count: u64,
    /// Number of original path fill records selected by these draws.
    pub path_count: u64,
    /// Number of selected source path segment records.
    pub segment_count: u64,
    /// Number of selected source Boolean path nodes.
    pub boolean_node_count: u64,
    /// Original packed path quad vertex bytes.
    pub vertex_bytes: u64,
    /// Original packed path quad index bytes.
    pub index_bytes: u64,
    /// Original path coverage staging byte budget.
    pub coverage_bytes: u64,
}
/// Path coverage draw range tied to a source stream command.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct NativePathDrawRange {
    /// Zero-based index of the original path draw command.
    pub command_index: u32,
    /// First index and count in the original path coverage geometry.
    pub draw: NativePathDraw,
}
/// Immutable CPU path geometry, source placement and material choices.
#[derive(Clone, Debug)]
pub struct NativePathPage {
    scene: Arc<NativeScene>,
    frames: Arc<[NativeCommandFrame]>,
    materials: NativeBrushPage,
    paths: Arc<[wire::PathFill]>,
    segments: Arc<[wire::PathSegment]>,
    nodes: Arc<[wire::PathBooleanNode]>,
    source_frames: Arc<[NativeSourcePathFrame]>,
    brush_indices: Arc<[u32]>,
    draws: Arc<[NativePathDrawRange]>,
    metrics: NativePathPageMetrics,
}
impl NativePathPage {
    /// Borrow the native scene generation behind the original path source.
    pub fn scene(&self) -> &Arc<NativeScene> {
        &self.scene
    }
    /// Borrow original path draw frames in source order.
    pub fn frames(&self) -> &[NativeCommandFrame] {
        &self.frames
    }
    /// Borrow the actual admitted brush and gradient inventory.
    pub fn materials(&self) -> &NativeBrushPage {
        &self.materials
    }
    /// Borrow original source path fill descriptors.
    pub fn paths(&self) -> &[wire::PathFill] {
        &self.paths
    }
    /// Borrow original packed path segments.
    pub fn segments(&self) -> &[wire::PathSegment] {
        &self.segments
    }
    /// Borrow original path Boolean program nodes.
    pub fn boolean_nodes(&self) -> &[wire::PathBooleanNode] {
        &self.nodes
    }
    /// Borrow the placement frame selected by each source path.
    pub fn source_frames(&self) -> &[NativeSourcePathFrame] {
        &self.source_frames
    }
    /// Borrow packed material brush indices selected by source paths.
    pub fn brush_indices(&self) -> &[u32] {
        &self.brush_indices
    }
    /// Borrow original path draw ranges.
    pub fn draws(&self) -> &[NativePathDrawRange] {
        &self.draws
    }
    /// Return original path source and preparation counters.
    pub fn metrics(&self) -> NativePathPageMetrics {
        self.metrics
    }
}
/// Actual physical lattice admission shared by source paths and source meshes.
pub(crate) fn source_coverage_placement(
    captured: &wire::SourceCoverageFrame,
    state: &wire::State,
    target: NativeScissor,
    presentation: wire::Presentation,
) -> Result<[f32; 2], Error> {
    let t = state.transform;
    if !source_draw::valid_source_coverage_frame(captured)
        || captured.dpi_scale_x != presentation.dpi_scale_x
        || captured.dpi_scale_y != presentation.dpi_scale_y
        || captured.pixel_width != presentation.viewport_width
        || captured.pixel_height != presentation.viewport_height
        || t.m11 != 1.0
        || t.m12 != 0.0
        || t.m21 != 0.0
        || t.m22 != 1.0
    {
        return Err(Error::UnsupportedExecution);
    }
    let x = f64::from(t.m31 * captured.dpi_scale_x) + f64::from(presentation.viewport_x)
        - f64::from(target.x);
    let y = f64::from(t.m32 * captured.dpi_scale_y) + f64::from(presentation.viewport_y)
        - f64::from(target.y);
    if [x, y]
        .into_iter()
        .any(|v| !v.is_finite() || v != v.floor() || !(-16384.0..=16384.0).contains(&v))
    {
        return Err(Error::UnsupportedExecution);
    }
    Ok([x as f32, y as f32])
}
fn push<T>(v: &mut Vec<T>, value: T) -> Result<(), Error> {
    v.try_reserve(1).map_err(|_| Error::Capacity)?;
    v.push(value);
    Ok(())
}
fn read<T: WireRecord>(bytes: &[u8], index: usize) -> Result<T, Error> {
    index
        .checked_mul(T::WIRE_SIZE)
        .and_then(|i| bytes.get(i..))
        .and_then(T::read)
        .ok_or(Error::InvalidInput)
}
fn count_u32(n: usize) -> Result<u32, Error> {
    u32::try_from(n).map_err(|_| Error::Capacity)
}
fn identity() -> wire::Affine2d {
    wire::Affine2d {
        m11: 1.0,
        m22: 1.0,
        ..Default::default()
    }
}
pub(crate) fn material(path: &mut wire::PathFill, brush: &wire::Brush) {
    if brush.kind == SCENE_BRUSH_SOLID {
        path.color = brush.colors[0];
    }
}
