//! Original pointer-free native scene transport, semantic admission and ownership.
//!
//! An envelope proves only framing and scalar descriptor admission. It is not a
//! semantically validated scene and cannot be submitted to Renderer. Original
//! `NativeScene` applies the original ordered resource, command and stack gates.
//! Subsequent engine-specific payload and device admission remain independent;
//! neither transport nor semantic admission submits GPU work.
use std::sync::Arc;
pub mod builder;
pub use builder::{
    NativeBandSceneRecorder, NativeHitTestBuildError, NativeHitTestBuildOptions,
    NativeHitTestIndex, NativeRecordedBand, NativeSceneBuildError, NativeSceneBuildMetrics,
    NativeSceneBuilder, NativeSceneCompositeMask, NativeSceneFullImageCopy,
    NativeSceneHitTestOpacityMode, NativeSceneImageOptions, NativeSceneLayerHitTestMode,
    NativeSceneSaveOptions, NativeShapedTextSceneOptions,
};
pub mod identity;
pub use identity::NativeSceneContentHashes;
pub mod direct;
pub mod direct2d;
pub mod draw;
#[cfg(feature = "gpu")]
pub mod engine;
#[cfg(feature = "gpu")]
pub mod engine_gpu;
pub mod engine_materials;
pub mod engine_resources;
mod envelope;
pub mod execution;
pub mod frame_profiler;
pub use frame_profiler::{
    FrameCaptureError, FrameDeterminismTrailer, FrameGraphCapture, FrameMemoryBudgetPolicy,
    FrameMemoryBudgetRecord, FrameOverdrawBox, FrameOverdrawParams, FrameOverdrawSummaryRaw,
    FramePassKind, FramePassRecord, FrameReplayVerificationReport, OVERDRAW_BOX_FLAG_DISABLED,
    OverdrawHeatmapStats, PGFC_MAX_TIMESTAMP_QUERIES, PGFC_MAX_TIMESTAMPED_PASSES,
    capture_pgs1_stream_deterministic, classify_overdraw_bucket, colorize_overdraw_grid_rgba8,
    compute_fnv1a64, compute_logical_texture_bytes, compute_overdraw_hash, compute_pass_graph_hash,
    compute_timestamp_duration_ns, decode_pgfc, encode_pgfc, evaluate_memory_budget,
    export_chrome_trace_json, extract_pgs1_overdraw_boxes, finalize_capture_trailer,
    rasterize_overdraw_grid, summarize_overdraw_grid, try_allocate_timestamp_pair,
    verify_deterministic_replay,
};
#[cfg(feature = "gpu")]
pub use frame_profiler::{GpuOverdrawHeatmapPipeline, GpuTimestampProfiler};
mod hit;
pub mod layer_effects;
pub mod mil;
mod registered_glyphs;
pub use registered_glyphs::{NativeGlyphOutlineRegistry, NativeGlyphRegistrationError};
pub(crate) mod semantic;
pub use semantic::{
    NativeScene, NativeSceneAdmissionError, NativeSceneMask, NativeScenePayload,
    NativeSceneResource, NativeSceneShader, NativeWireRecords,
};
pub mod wire;
mod writer;
pub use envelope::{CommandView, Commands, NativeSceneEnvelope, ResourceView, Resources};
pub use writer::{
    NativeSceneCommandSource, NativeScenePacket, NativeSceneResourceSource, NativeSceneStreamLayout,
};

/// Magic identifying an original native scene stream header.
pub const STREAM_MAGIC: u32 = 0x31534750;
/// Supported original scene transport version.
pub const STREAM_VERSION: u32 = 1;
/// Marker identifying the original little-endian wire representation.
pub const ENDIAN_MARKER: u32 = 0x01020304;
/// Maximum complete scene stream size in bytes.
pub const MAX_STREAM_BYTES: u32 = 512 * 1024 * 1024;
/// Maximum commands admitted in one scene.
pub const MAX_COMMANDS: u32 = 1024 * 1024;
/// Maximum resource records admitted in one scene.
pub const MAX_RESOURCES: u32 = 1024 * 1024;
/// Maximum native save and layer scope depth.
pub const MAX_STACK_DEPTH: u32 = 64;
/// Maximum simultaneous materialized layer depth.
pub const MAX_MATERIALIZED_LAYERS: u32 = 16;
/// Maximum nested picture-ownership depth.
pub const MAX_PICTURE_DEPTH: u32 = 16;
/// Original wire sentinel for an absent resource or record index.
pub const NO_INDEX: u32 = u32::MAX;
/// Flag requiring the reader to recognize this resource or command record.
pub const RECORD_REQUIRED: u32 = 1;
/// Glyph resource flag selecting original styled outline records.
pub const GLYPH_STYLED: u32 = 1 << 1;
/// Styled glyph draw command flag selecting 12-byte compact glyph records.
pub const GLYPH_COMPACT: u32 = 1 << 8;
/// Glyph resource flag indicating original color bitmap data.
pub const COLOR_GLYPH_BITMAPS: u32 = 1 << 2;
/// Image resource flag selecting an externally supplied view.
pub const EXTERNAL_IMAGE: u32 = 1 << 3;
/// Image resource flag selecting BGRA8 byte order.
pub const IMAGE_BGRA8: u32 = 1 << 4;
/// Image resource flag selecting single-channel R8 storage.
pub const IMAGE_R8: u32 = 1 << 5;
/// Image resource flag selecting an owned nested scene picture.
pub const IMAGE_PICTURE: u32 = 1 << 6;

/// Original record values, separate from the managed picture command enum.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum NativeSceneResourceKind {
    /// Ordered original analytic primitive batch.
    AnalyticBatch = 1,
    /// Path fill descriptors and their source geometry inventory.
    PathBatch = 2,
    /// Original glyph outlines, placement or color bitmap inventory.
    GlyphRun = 3,
    /// Inline, external or retained picture image resource.
    Image = 4,
    /// Immutable draw-state record.
    State = 5,
    /// Layer or draw coverage mask and its typed source inventory.
    LayerMask = 6,
    /// Ordered original group-effect chain.
    EffectChain = 7,
    /// Native brushes and gradient stop inventory.
    BrushTable = 8,
    /// Original native glyph text styles.
    TextStyleTable = 9,
    /// Original geometry primitive batch.
    GeometryBatch = 10,
    /// Original packed point batch.
    PointBatch = 11,
    /// Original textured or colored vertex mesh batch.
    VertexMesh = 12,
    /// Original path-like stroke batch.
    StrokeBatch = 13,
    /// Original native 3D line batch.
    Line3DBatch = 14,
    /// Original native 3D mesh, material and geometry batch.
    Mesh3DBatch = 15,
    /// Retained source input primitives and their broad-phase index.
    HitTestIndex = 16,
    /// Original uniform or point guideline coordinates.
    GuidelineSet = 17,
    /// Original tile composite placement and sampling state.
    TileComposite = 18,
    /// Original WPF ShaderEffect bytecode and source metadata.
    WpfShaderEffect = 19,
    /// Pointer-free 3x3 projective homography composite for `SCENE_LAYER_PERSPECTIVE`.
    PerspectiveComposite = 20,
}
impl TryFrom<u32> for NativeSceneResourceKind {
    type Error = ();
    fn try_from(value: u32) -> Result<Self, ()> {
        Ok(match value {
            1 => Self::AnalyticBatch,
            2 => Self::PathBatch,
            3 => Self::GlyphRun,
            4 => Self::Image,
            5 => Self::State,
            6 => Self::LayerMask,
            7 => Self::EffectChain,
            8 => Self::BrushTable,
            9 => Self::TextStyleTable,
            10 => Self::GeometryBatch,
            11 => Self::PointBatch,
            12 => Self::VertexMesh,
            13 => Self::StrokeBatch,
            14 => Self::Line3DBatch,
            15 => Self::Mesh3DBatch,
            16 => Self::HitTestIndex,
            17 => Self::GuidelineSet,
            18 => Self::TileComposite,
            19 => Self::WpfShaderEffect,
            _ => return Err(()),
        })
    }
}
/// Original native scene command codes, including ordered storage operations.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum NativeSceneCommandKind {
    /// Push source draw state on the save stack.
    Save = 1,
    /// Restore the most recent saved state.
    Restore = 2,
    /// Enter an original source layer.
    PushLayer = 3,
    /// End the source layer and composite it if materialized.
    PopLayer = 4,
    /// Replace actual target storage under the original pixel-center clip.
    ClearTarget = 5,
    /// Render an original analytic primitive batch.
    DrawAnalytic = 16,
    /// Render original retained path coverage.
    DrawPath = 17,
    /// Render an original glyph run.
    DrawGlyphRun = 18,
    /// Render an admitted image or picture.
    DrawImage = 19,
    /// Render an original geometry primitive batch.
    DrawGeometry = 20,
    /// Render a packed original point batch.
    DrawPointBatch = 21,
    /// Render an original vertex mesh batch.
    DrawVertexMesh = 22,
    /// Render the ordered original stroke records.
    DrawStrokeBatch = 23,
    /// Render an original native 3D line batch.
    DrawLine3DBatch = 24,
    /// Render an original native 3D mesh batch.
    DrawMesh3DBatch = 25,
    /// Render a glyph run with explicit source paint.
    DrawPaintedGlyphRun = 26,
    /// Render admitted original RGB glyph coverage on a materialized target.
    DrawRgbGlyphRun = 27,
    /// Render explicit source coverage geometry.
    DrawSourceCoverage = 28,
    /// Render original source path coverage with its own source placement.
    DrawSourcePath = 29,
}
impl TryFrom<u32> for NativeSceneCommandKind {
    type Error = ();
    fn try_from(value: u32) -> Result<Self, ()> {
        Ok(match value {
            1 => Self::Save,
            2 => Self::Restore,
            3 => Self::PushLayer,
            4 => Self::PopLayer,
            5 => Self::ClearTarget,
            16 => Self::DrawAnalytic,
            17 => Self::DrawPath,
            18 => Self::DrawGlyphRun,
            19 => Self::DrawImage,
            20 => Self::DrawGeometry,
            21 => Self::DrawPointBatch,
            22 => Self::DrawVertexMesh,
            23 => Self::DrawStrokeBatch,
            24 => Self::DrawLine3DBatch,
            25 => Self::DrawMesh3DBatch,
            26 => Self::DrawPaintedGlyphRun,
            27 => Self::DrawRgbGlyphRun,
            28 => Self::DrawSourceCoverage,
            29 => Self::DrawSourcePath,
            _ => return Err(()),
        })
    }
}
impl NativeSceneCommandKind {
    /// Test whether the command belongs to an original raster draw family.
    pub fn is_draw(self) -> bool {
        self as u32 >= 16
    }
    /// Return the required resource family for commands that select one.
    pub fn expected_resource(self) -> Option<NativeSceneResourceKind> {
        use NativeSceneResourceKind as R;
        Some(match self {
            Self::DrawAnalytic => R::AnalyticBatch,
            Self::DrawPath | Self::DrawSourcePath => R::PathBatch,
            Self::DrawGlyphRun | Self::DrawPaintedGlyphRun | Self::DrawRgbGlyphRun => R::GlyphRun,
            Self::DrawImage => R::Image,
            Self::DrawGeometry => R::GeometryBatch,
            Self::DrawPointBatch => R::PointBatch,
            Self::DrawVertexMesh | Self::DrawSourceCoverage => R::VertexMesh,
            Self::DrawStrokeBatch => R::StrokeBatch,
            Self::DrawLine3DBatch => R::Line3DBatch,
            Self::DrawMesh3DBatch => R::Mesh3DBatch,
            _ => return None,
        })
    }
}
/// Original wire diagnostics. Transport errors do not claim full scene validity.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum NativeSceneValidationError {
    /// Transport validation reported no failure.
    #[default]
    None = 0,
    /// Scene header or original protocol marker was invalid.
    Header = 1,
    /// Record offsets, extents or array ranges were outside the stream.
    Range = 2,
    /// A required record, stride or record kind was invalid.
    Record = 3,
    /// Scene or resource identity was invalid.
    Id = 4,
    /// Source state or layer scopes did not balance.
    Stack = 5,
    /// A source field or typed payload was outside its contract.
    Value = 6,
    /// An immutable source generation changed or regressed.
    Generation = 7,
    /// A required original record could not be admitted.
    Unsupported = 8,
}
/// Native scene wire transport failure and its original byte location.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
#[error("native scene transport {kind:?} at byte {offset}")]
pub struct NativeSceneTransportError {
    /// Original validation failure category.
    pub kind: NativeSceneValidationError,
    /// Byte offset of the relevant invalid field or record.
    pub offset: u32,
    /// Original allocation-failure status is distinct from malformed input.
    pub out_of_memory: bool,
}
type TransportResult<T> = Result<T, NativeSceneTransportError>;
fn error(kind: NativeSceneValidationError, offset: u32) -> NativeSceneTransportError {
    NativeSceneTransportError {
        kind,
        offset,
        out_of_memory: false,
    }
}
fn reserve<T>(count: usize, offset: u32) -> TransportResult<Vec<T>> {
    let mut result = Vec::new();
    result
        .try_reserve_exact(count)
        .map_err(|_| NativeSceneTransportError {
            kind: NativeSceneValidationError::Record,
            offset,
            out_of_memory: true,
        })?;
    Ok(result)
}
