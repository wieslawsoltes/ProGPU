//! Owned native MIL command channel and retained scene lowering.
//!
//! The pointer-free source protocol keeps command framing, handle lifetimes,
//! renderer admission and scene compilation independent. An apply transaction
//! publishes the complete candidate graph only after every item succeeds.
use super::{NativeScene, NativeSceneBuilder, wire};
use std::{
    collections::{HashMap, HashSet},
    sync::Arc,
};

mod protocol;
pub use protocol::{MilBatchReader, MilCommand, MilCommandView};
mod channel_sidebands;
mod compile;
mod effects;
mod filter_effects;
mod glyphs;
mod gradients;
mod guidelines;
mod images;
mod path_geometry;
mod resources;
mod source_transforms;
mod three_d;
mod tiles;
mod visuals;
pub use channel_sidebands::{MilGlyphResourceInput, MilHintedGlyphBinding};
pub use compile::{
    HIT_TEST_INDEX, MilSceneBuild, MilSceneBuildRequest, MilSceneMetrics, VISUAL_BRUSH,
};
pub use effects::{MilPixelShader, MilShaderEffect, MilShaderSampler};
pub use glyphs::{MilGlyphRun, MilGlyphRunDrawing};
pub use guidelines::MilGuidelineSet;
pub use images::{MilBitmapMetadata, MilExternalImageRequirement};
pub use three_d::MilViewport3dScene;
pub use tiles::MilBitmapCacheRasterPolicy;
pub use visuals::{
    MilPointHitRectangle, MilTargetSnapshot, MilVisualSnapshot, MilVisualVisibility,
    MilWindowTargetState,
};

/// Result of validating or lowering an original MIL resource or command.
pub type Result<T> = std::result::Result<T, MilStatus>;

/// Status values from the original native MIL channel protocol.
#[derive(Clone, Copy, Debug, Eq, PartialEq, thiserror::Error)]
#[repr(u32)]
pub enum MilStatus {
    /// The batch has no remaining packets.
    #[error("end of MIL batch")]
    EndOfBatch = 1,
    /// A caller argument is outside the selected operation's contract.
    #[error("invalid MIL argument")]
    InvalidArgument = 2,
    /// A packet has invalid framing, representation or field values.
    #[error("malformed MIL batch")]
    MalformedBatch = 3,
    /// The numeric opcode is absent from the known MIL inventory.
    #[error("unknown MIL command")]
    UnknownCommand = 4,
    /// A recognized command or source configuration is outside native replay admission.
    #[error("unsupported MIL command or source policy")]
    UnsupportedCommand = 5,
    /// A resource creation reuses a currently owned handle.
    #[error("duplicate MIL resource handle")]
    DuplicateHandle = 6,
    /// A required, typed source handle is missing or unavailable.
    #[error("invalid MIL resource handle")]
    InvalidHandle = 7,
    /// Resource creation specifies an unrecognized type.
    #[error("invalid MIL resource type")]
    InvalidResourceType = 8,
    /// A handle resolves to a different resource type than requested.
    #[error("MIL resource type mismatch")]
    ResourceTypeMismatch = 9,
    /// The source dependency graph contains a forbidden edge or cycle.
    #[error("invalid MIL resource graph")]
    InvalidGraph = 10,
    /// The source inventory or an owned allocation exceeds its bound.
    #[error("MIL resource capacity exceeded")]
    CapacityExceeded = 11,
}

/// Source packet counts observed during an apply transaction.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct MilBatchMetrics {
    /// Number of commands examined before the result.
    pub command_count: u32,
    /// Number of commands accepted by the channel.
    pub supported_command_count: u32,
    /// Number of recognized commands outside channel admission.
    pub unsupported_command_count: u32,
    /// Number of resource creation packets applied to the candidate.
    pub created_resource_count: u32,
    /// Number of resource deletion packets applied to the candidate.
    pub deleted_resource_count: u32,
    /// Number of resource updates applied to the candidate.
    pub updated_resource_count: u32,
    /// Length of the submitted batch in bytes.
    pub total_bytes: u32,
}

/// Failed batch transaction with the original status and packet position.
#[derive(Clone, Copy, Debug, PartialEq, Eq, thiserror::Error)]
#[error("MIL batch at byte {offset}: {status}")]
pub struct MilBatchError {
    /// Original failure status for the packet or graph operation.
    pub status: MilStatus,
    /// Byte offset of the failing packet's length prefix.
    pub offset: u32,
    /// Work counted in the rejected candidate before failure.
    pub metrics: MilBatchMetrics,
}

const TYPE_MEDIA_PLAYER: u32 = 1;
const TYPE_VISUAL: u32 = 39;
const TYPE_VIEWPORT_3D_VISUAL: u32 = 40;
const TYPE_GLYPH_RUN: u32 = 42;
const TYPE_RENDER_DATA: u32 = 43;
const TYPE_RENDER_TARGET: u32 = 45;
const TYPE_HWND_RENDER_TARGET: u32 = 46;
const TYPE_GENERIC_RENDER_TARGET: u32 = 47;
const TYPE_DOUBLE: u32 = 49;
const TYPE_COLOR: u32 = 50;
const TYPE_POINT: u32 = 51;
const TYPE_RECT: u32 = 52;
const TYPE_SIZE: u32 = 53;
const TYPE_MATRIX: u32 = 54;
const TYPE_POINT_3D: u32 = 55;
const TYPE_VECTOR_3D: u32 = 56;
const TYPE_QUATERNION: u32 = 57;
const TYPE_DRAWING_IMAGE: u32 = 59;
const TYPE_TRANSFORM_GROUP: u32 = 61;
const TYPE_TRANSLATE_TRANSFORM: u32 = 62;
const TYPE_SCALE_TRANSFORM: u32 = 63;
const TYPE_SKEW_TRANSFORM: u32 = 64;
const TYPE_ROTATE_TRANSFORM: u32 = 65;
const TYPE_MATRIX_TRANSFORM: u32 = 66;
const TYPE_RECTANGLE_GEOMETRY: u32 = 69;
const TYPE_ELLIPSE_GEOMETRY: u32 = 70;
const TYPE_GEOMETRY_GROUP: u32 = 71;
const TYPE_COMBINED_GEOMETRY: u32 = 72;
const TYPE_PATH_GEOMETRY: u32 = 73;
const TYPE_SOLID_BRUSH: u32 = 75;
const TYPE_IMAGE_BRUSH: u32 = 80;
const TYPE_DRAWING_BRUSH: u32 = 81;
const TYPE_VISUAL_BRUSH: u32 = 82;
const TYPE_BITMAP_CACHE_BRUSH: u32 = 83;
const TYPE_DASH_STYLE: u32 = 84;
const TYPE_PEN: u32 = 85;
const TYPE_GEOMETRY_DRAWING: u32 = 87;
const TYPE_GLYPH_RUN_DRAWING: u32 = 88;
const TYPE_IMAGE_DRAWING: u32 = 89;
const TYPE_VIDEO_DRAWING: u32 = 90;
const TYPE_DRAWING_GROUP: u32 = 91;
const TYPE_GUIDELINE_SET: u32 = 92;
const TYPE_BITMAP_CACHE: u32 = 94;
const TYPE_BITMAP_SOURCE: u32 = 95;
const TYPE_DOUBLE_BUFFERED_BITMAP: u32 = 96;
const TYPE_D3D_IMAGE: u32 = 97;
const TYPE_LAST: u32 = 98;
const MAX_VISUAL_DEPTH: usize = 256;
const MAX_PATH_RECORDS: usize = 1 << 20;

#[derive(Clone, Default)]
enum Body {
    #[default]
    Empty,
    Visual(Arc<visuals::Visual>),
    Target(visuals::Target),
    Record(resources::Record),
    RenderData(Arc<[u8]>),
    GlyphRun(Arc<MilGlyphRun>),
    Image(images::ImageSource),
    DrawingImage(images::DrawingImage),
    PathGeometry(Arc<path_geometry::MilPathGeometry>),
    GuidelineSet(Arc<MilGuidelineSet>),
    PixelShader(Arc<MilPixelShader>),
    ImplicitInputBrush,
    ShaderEffect(Arc<MilShaderEffect>),
}

#[derive(Clone)]
struct Resource {
    kind: u32,
    generation: u64,
    body: Body,
}

struct ResourceGraph {
    resources: HashMap<u32, Resource>,
    visibilities: HashMap<u32, MilVisualVisibility>,
    point_rectangles: HashMap<u32, MilPointHitRectangle>,
    drawing_group_bounds: HashMap<u32, [f64; 4]>,
    cache_brush_sidebands: HashMap<u32, tiles::CacheBrushSideband>,
    external_image_handles: HashSet<u32>,
    three_d: three_d::Graph,
    stroke_preparation_budget: Arc<super::execution::budget::NativeResidencyBudget>,
}

impl Default for ResourceGraph {
    fn default() -> Self {
        Self {
            resources: HashMap::new(),
            visibilities: HashMap::new(),
            point_rectangles: HashMap::new(),
            drawing_group_bounds: HashMap::new(),
            cache_brush_sidebands: HashMap::new(),
            external_image_handles: HashSet::new(),
            three_d: Default::default(),
            stroke_preparation_budget: Arc::new(
                super::execution::budget::NativeResidencyBudget::new(8 * 1024 * 1024),
            ),
        }
    }
}

/// Exclusive, reusable original MIL channel. Published scenes own their packed
/// bytes and remain usable after graph updates and resource retirement.
#[derive(Default)]
pub struct MilChannel {
    graph: ResourceGraph,
    build_cache: Option<compile::BuildCache>,
    guideline_runtime: guidelines::GuidelineRuntime,
    last_hinted_batch_metrics: MilBatchMetrics,
}

impl MilChannel {
    /// Create an empty channel with no resource handles or compiled scene.
    pub fn new() -> Self {
        Self::default()
    }
    /// Count all allocated typed resource handles, including uninitialized resources.
    pub fn resource_count(&self) -> usize {
        self.graph.resources.len()
    }
    /// Return the original resource type code for an allocated handle.
    pub fn resource_type(&self, handle: u32) -> Option<u32> {
        self.graph.resources.get(&handle).map(|r| r.kind)
    }
    /// Return an allocated resource's current source generation.
    pub fn resource_generation(&self, handle: u32) -> Option<u64> {
        self.graph.resources.get(&handle).map(|r| r.generation)
    }
    /// Borrow the complete retained RenderData drawing instruction bytes.
    pub fn render_data(&self, handle: u32) -> Result<&[u8]> {
        self.graph.render_data(handle)
    }

    /// Apply original ordered native packets as one transaction. Failure returns
    /// the work observed up to the failing item and retains the prior graph.
    pub fn apply(&mut self, bytes: &[u8]) -> std::result::Result<MilBatchMetrics, MilBatchError> {
        let metrics = MilBatchMetrics {
            total_bytes: bytes.len().min(u32::MAX as usize) as u32,
            ..Default::default()
        };
        let mut next = self.graph.candidate().map_err(|status| MilBatchError {
            status,
            offset: 0,
            metrics,
        })?;
        let (metrics, _) = next.apply_batch_packets(bytes)?;
        self.graph = next;
        self.guideline_runtime.retain_graph(&self.graph);
        self.build_cache = None;
        Ok(metrics)
    }
}

impl ResourceGraph {
    fn candidate(&self) -> Result<Self> {
        let mut external_image_handles = HashSet::new();
        external_image_handles
            .try_reserve(self.external_image_handles.len())
            .map_err(|_| MilStatus::InvalidArgument)?;
        external_image_handles.extend(self.external_image_handles.iter().copied());
        Ok(Self {
            resources: clone_table(&self.resources)?,
            visibilities: clone_table(&self.visibilities)?,
            point_rectangles: clone_table(&self.point_rectangles)?,
            drawing_group_bounds: clone_table(&self.drawing_group_bounds)?,
            cache_brush_sidebands: clone_table(&self.cache_brush_sidebands)?,
            external_image_handles,
            three_d: self.three_d.candidate()?,
            stroke_preparation_budget: self.stroke_preparation_budget.clone(),
        })
    }

    fn require(&self, handle: u32, kind: u32) -> Result<&Resource> {
        self.resources
            .get(&handle)
            .filter(|r| r.kind == kind)
            .ok_or(MilStatus::InvalidHandle)
    }

    fn require_optional(&self, handle: u32, predicate: impl FnOnce(u32) -> bool) -> Result<()> {
        if handle == 0
            || self
                .resources
                .get(&handle)
                .is_some_and(|entry| predicate(entry.kind))
        {
            Ok(())
        } else {
            Err(MilStatus::InvalidHandle)
        }
    }

    fn update(&mut self, handle: u32, body: Body) -> Result<()> {
        let resource = self
            .resources
            .get_mut(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        resource.body = body;
        resource.generation = resource.generation.saturating_add(1);
        Ok(())
    }

    fn invalidate_resource(&mut self, handle: u32) -> Result<()> {
        let resource = self
            .resources
            .get_mut(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        resource.generation = resource.generation.saturating_add(1);
        Ok(())
    }

    fn path_geometry(&self, handle: u32) -> Result<&Arc<path_geometry::MilPathGeometry>> {
        match &self.require(handle, TYPE_PATH_GEOMETRY)?.body {
            Body::PathGeometry(geometry) => Ok(geometry),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    fn render_data(&self, handle: u32) -> Result<&[u8]> {
        match &self.require(handle, TYPE_RENDER_DATA)?.body {
            Body::RenderData(data) => Ok(data),
            Body::Empty => Ok(&[]),
            _ => Err(MilStatus::InvalidGraph),
        }
    }

    fn apply(&mut self, view: MilCommandView<'_>, metrics: &mut MilBatchMetrics) -> Result<()> {
        use MilCommand::*;
        match view.kind {
            TransportSyncFlush => {
                view.exact()?;
                return Ok(());
            }
            TransportDestroyResourcesOnChannel => {
                view.exact()?;
                let count =
                    u32::try_from(self.resources.len()).map_err(|_| MilStatus::CapacityExceeded)?;
                metrics.deleted_resource_count = metrics
                    .deleted_resource_count
                    .checked_add(count)
                    .ok_or(MilStatus::CapacityExceeded)?;
                *self = Self {
                    stroke_preparation_budget: self.stroke_preparation_budget.clone(),
                    ..Self::default()
                };
                return Ok(());
            }
            ChannelCreateResource => {
                let view = view.exact()?;
                let handle = view.word(4)?;
                let kind = view.word(8)?;
                if handle == 0 {
                    return Err(MilStatus::MalformedBatch);
                }
                if !(1..TYPE_LAST).contains(&kind) {
                    return Err(MilStatus::InvalidResourceType);
                }
                if self.resources.contains_key(&handle) {
                    return Err(MilStatus::DuplicateHandle);
                }
                self.resources
                    .try_reserve(1)
                    .map_err(|_| MilStatus::InvalidArgument)?;
                self.resources.insert(
                    handle,
                    Resource {
                        kind,
                        generation: 1,
                        body: Body::Empty,
                    },
                );
                metrics.created_resource_count += 1;
                return Ok(());
            }
            ChannelDeleteResource => {
                let view = view.exact()?;
                let handle = view.word(4)?;
                let kind = view.word(8)?;
                let record = self
                    .resources
                    .get(&handle)
                    .ok_or(MilStatus::InvalidHandle)?;
                if record.kind != kind {
                    return Err(MilStatus::ResourceTypeMismatch);
                }
                self.admit_delete(handle)?;
                self.resources.remove(&handle);
                self.visibilities.remove(&handle);
                self.point_rectangles.remove(&handle);
                self.drawing_group_bounds.remove(&handle);
                self.cache_brush_sidebands.remove(&handle);
                self.external_image_handles.remove(&handle);
                self.three_d.remove(handle);
                metrics.deleted_resource_count += 1;
                return Ok(());
            }
            RenderData => {
                let header = view.kind.fixed_header_size();
                let handle = view.word(4)?;
                let bytes = view.word(8)? as usize;
                let data = view.packet.get(header..).ok_or(MilStatus::MalformedBatch)?;
                if bytes > data.len() || data.len() - bytes > 3 {
                    return Err(MilStatus::MalformedBatch);
                }
                self.require(handle, TYPE_RENDER_DATA)?;
                self.update(handle, Body::RenderData(owned(&data[..bytes])?))?;
            }
            GlyphRunCreate => return self.apply_glyph_run_create(view, metrics),
            GuidelineSet => self.apply_guideline_set(view)?,
            PathGeometry => {
                let source = path_geometry::MilPathPacket::read(view)?;
                self.require(source.handle, TYPE_PATH_GEOMETRY)?;
                self.require_optional(source.transform_handle, is_transform)?;
                self.update(
                    source.handle,
                    Body::PathGeometry(source.decode_with_budget(&self.stroke_preparation_budget)?),
                )?;
            }
            VisualCreate
            | VisualSetOffset
            | VisualSetTransform
            | VisualSetEffect
            | VisualSetCacheMode
            | VisualSetClip
            | VisualSetAlpha
            | VisualSetRenderOptions
            | VisualSetContent
            | VisualSetAlphaMask
            | VisualSetGuidelineCollection
            | VisualSetScrollableAreaClip
            | VisualRemoveAllChildren
            | VisualRemoveChild
            | VisualInsertChildAt => self.apply_visual(view)?,
            HwndTargetCreate
            | HwndTargetSuppressLayered
            | HwndTargetDpiChanged
            | TargetUpdateWindowSettings
            | GenericTargetCreate
            | TargetSetRoot
            | TargetSetClearColor
            | TargetInvalidate
            | TargetSetFlags => {
                if !self.apply_target(view)? {
                    return Ok(());
                }
            }
            _ => {
                if !self.apply_three_d(view)?
                    && !self.apply_gradient(view)?
                    && !self.apply_image_packet(view)?
                    && !self.apply_tile_packet(view)?
                    && !self.apply_shader_packet(view)?
                    && !self.apply_filter_effect(view)?
                    && !self.apply_record(view)?
                {
                    metrics.unsupported_command_count += 1;
                    return Err(MilStatus::UnsupportedCommand);
                }
            }
        }
        metrics.updated_resource_count += 1;
        Ok(())
    }

    fn admit_delete(&self, handle: u32) -> Result<()> {
        self.three_d.admit_delete(handle)?;
        if self
            .cache_brush_sidebands
            .values()
            .any(|sideband| sideband.empty_source == handle)
        {
            return Err(MilStatus::InvalidGraph);
        }
        // Detached RenderData is still an owner. Use original framed packet
        // dependencies before consulting the other typed owner fields.
        for (&owner, resource) in &self.resources {
            if owner == handle {
                continue;
            }
            if let Body::RenderData(data) = &resource.body {
                let mut reader = MilBatchReader::new(data);
                while let Some(item) = reader.next_command()? {
                    resources::visit_render_dependencies(item, |dependency| {
                        if dependency == handle {
                            Err(MilStatus::InvalidGraph)
                        } else {
                            Ok(())
                        }
                    })?;
                }
            }
        }
        for (&owner, resource) in &self.resources {
            if owner == handle {
                continue;
            }
            let retained = match &resource.body {
                Body::Visual(visual) => visual.references(handle),
                Body::Target(target) => target.root == handle,
                Body::Record(record) => record.dependencies.contains(&handle),
                Body::DrawingImage(source) => {
                    source.drawing == handle || source.empty_source == handle
                }
                Body::PathGeometry(source) => source.transform_handle() == handle,
                Body::ShaderEffect(source) => source.references(handle),
                Body::Empty
                | Body::RenderData(_)
                | Body::GlyphRun(_)
                | Body::Image(_)
                | Body::GuidelineSet(_)
                | Body::ImplicitInputBrush
                | Body::PixelShader(_) => false,
            };
            if retained {
                return Err(MilStatus::InvalidGraph);
            }
        }
        Ok(())
    }
}

fn clone_table<T: Clone>(source: &HashMap<u32, T>) -> Result<HashMap<u32, T>> {
    let mut copy = HashMap::new();
    copy.try_reserve(source.len())
        .map_err(|_| MilStatus::InvalidArgument)?;
    copy.extend(
        source
            .iter()
            .map(|(&handle, value)| (handle, value.clone())),
    );
    Ok(copy)
}

fn is_visual(kind: u32) -> bool {
    matches!(kind, TYPE_VISUAL | TYPE_VIEWPORT_3D_VISUAL)
}
fn is_target(kind: u32) -> bool {
    matches!(
        kind,
        TYPE_RENDER_TARGET | TYPE_HWND_RENDER_TARGET | TYPE_GENERIC_RENDER_TARGET
    )
}
fn is_transform(kind: u32) -> bool {
    (TYPE_TRANSFORM_GROUP..=TYPE_MATRIX_TRANSFORM).contains(&kind)
}
fn is_geometry(kind: u32) -> bool {
    (68..=TYPE_PATH_GEOMETRY).contains(&kind)
}
fn is_brush(kind: u32) -> bool {
    matches!(
        kind,
        TYPE_SOLID_BRUSH | 77 | 78 | TYPE_IMAGE_BRUSH..=TYPE_BITMAP_CACHE_BRUSH
    )
}
fn owned(data: &[u8]) -> Result<Arc<[u8]>> {
    let mut owned = Vec::new();
    owned
        .try_reserve_exact(data.len())
        .map_err(|_| MilStatus::CapacityExceeded)?;
    owned.extend_from_slice(data);
    Ok(owned.into())
}
fn finite(values: &[f64]) -> bool {
    values.iter().all(|value| value.is_finite())
}
fn finite_f32(values: &[f64]) -> bool {
    let maximum = f64::from(f32::MAX);
    values
        .iter()
        .all(|value| (-maximum..=maximum).contains(value))
}
fn color(values: [f32; 4]) -> wire::Color {
    let [r, g, b, a] = values;
    wire::Color { r, g, b, a }
}
