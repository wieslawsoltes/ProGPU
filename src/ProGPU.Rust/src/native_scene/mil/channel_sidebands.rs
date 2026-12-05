//! Atomic original MIL glyph-resource imports and source metadata queries.
use super::*;
use crate::{
    font::FontError,
    text::native_paragraph::{
        NativeParagraphGeometry, NativeParagraphGeometryError, NativeParagraphResource,
        NativeSourceError, NativeSourceResource,
    },
};
use std::collections::HashSet;

const MAX_GLYPH_RESOURCES: usize = 1 << 20;
const MAX_POSITIONED_INDICES: usize = 1 << 24;

type BatchResult<T> = std::result::Result<T, MilBatchError>;

/// One original resource slot. A source view owns additional layout metadata
/// and uses the same raster record and binding index as the legacy resource.
#[derive(Clone, Copy, Debug)]
pub struct MilGlyphResourceInput<'a> {
    /// Original positioned raster source and owned font inventory.
    pub raster: &'a NativeParagraphResource,
    /// Optional paired source geometry for the exact raster generation.
    pub source: Option<&'a NativeSourceResource>,
}

/// Select original positioned occurrences from one imported glyph resource.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct MilHintedGlyphBinding {
    /// Existing MIL GlyphRun selected for the binding.
    pub glyph_run_handle: u32,
    /// Slot in the glyph resource inputs of the containing transaction.
    pub resource_index: u32,
    /// Selected font slot in that exact source resource.
    pub font_index: u32,
    /// First positioned occurrence selected from the resource.
    pub positioned_index_start: u32,
    /// Number of consecutive positioned occurrences selected for this run.
    pub positioned_index_count: u32,
    /// Reserved protocol field. Must be zero.
    pub reserved: u32,
    /// Run placement origin in logical coordinates.
    pub logical_origin: [f32; 2],
    /// Original placement basis for the selected source occurrences.
    pub basis: wire::Affine2d,
}

impl Default for MilHintedGlyphBinding {
    fn default() -> Self {
        Self {
            glyph_run_handle: 0,
            resource_index: 0,
            font_index: 0,
            positioned_index_start: 0,
            positioned_index_count: 0,
            reserved: 0,
            logical_origin: [0.0; 2],
            basis: NativeSceneBuilder::identity_transform(),
        }
    }
}

impl MilChannel {
    /// Test whether the channel currently owns the typed handle.
    pub fn has_resource(&self, handle: u32) -> bool {
        self.graph.resources.contains_key(&handle)
    }

    /// Return the visual's child handle at the original zero-based child index.
    pub fn visual_child(&self, handle: u32, index: u32) -> Option<u32> {
        self.graph
            .visual(handle)
            .ok()?
            .children
            .get(index as usize)
            .copied()
    }

    /// Original source DPI of a copied or registered bitmap generation.
    pub fn bitmap_source_dpi(&self, handle: u32) -> Result<[f64; 2]> {
        Ok(self.bitmap_metadata(handle)?.dpi)
    }

    /// Counters from the last successful hinted transaction.
    pub fn last_hinted_batch_metrics(&self) -> MilBatchMetrics {
        self.last_hinted_batch_metrics
    }

    /// Apply one packet batch with only original raw hinted resource views.
    /// The graph, bindings and counters publish together.
    pub fn apply_with_hinted_glyph_resources(
        &mut self,
        bytes: &[u8],
        resources: &[NativeParagraphResource],
        bindings: &[MilHintedGlyphBinding],
        positioned_indices: &[u32],
    ) -> BatchResult<MilBatchMetrics> {
        self.apply_glyph_resources(
            bytes,
            resources.iter().map(|raster| MilGlyphResourceInput {
                raster,
                source: None,
            }),
            bindings,
            positioned_indices,
        )
    }

    /// Apply one packet batch with original raw and paired source resources in
    /// their exact shared index inventory. Bindings retain the imported owners.
    pub fn apply_with_source_glyph_resources(
        &mut self,
        bytes: &[u8],
        resources: &[MilGlyphResourceInput<'_>],
        bindings: &[MilHintedGlyphBinding],
        positioned_indices: &[u32],
    ) -> BatchResult<MilBatchMetrics> {
        self.apply_glyph_resources(
            bytes,
            resources.iter().copied(),
            bindings,
            positioned_indices,
        )
    }

    fn apply_glyph_resources<'a>(
        &mut self,
        bytes: &[u8],
        resources: impl ExactSizeIterator<Item = MilGlyphResourceInput<'a>>,
        bindings: &[MilHintedGlyphBinding],
        positioned_indices: &[u32],
    ) -> BatchResult<MilBatchMetrics> {
        let metrics = batch_metrics(bytes);
        let initial_error = |status| MilBatchError {
            status,
            offset: 0,
            metrics,
        };
        if bytes.len() > u32::MAX as usize
            || resources.len() > MAX_GLYPH_RESOURCES
            || bindings.len() > MAX_GLYPH_RESOURCES
            || positioned_indices.len() > MAX_POSITIONED_INDICES
        {
            return Err(initial_error(MilStatus::InvalidArgument));
        }
        admit_bindings(bindings, resources.len(), positioned_indices).map_err(initial_error)?;
        let imported = import_resources(resources).map_err(initial_error)?;
        let graph = self.graph.candidate().map_err(|status| {
            let status = if status == MilStatus::InvalidArgument {
                MilStatus::CapacityExceeded
            } else {
                status
            };
            initial_error(status)
        })?;
        let mut candidate = Self {
            graph,
            ..Self::default()
        };
        let (metrics, reset) = candidate.graph.apply_batch_packets(bytes)?;
        let binding_error = |status| MilBatchError {
            status,
            offset: metrics.total_bytes,
            metrics,
        };
        for binding in bindings {
            let source = &imported[binding.resource_index as usize];
            let records = source.records();
            let font = records
                .font_sources
                .get(binding.font_index as usize)
                .ok_or_else(|| binding_error(MilStatus::InvalidArgument))?;
            let start = font.byte_offset as usize;
            let end = start
                .checked_add(font.byte_count as usize)
                .ok_or_else(|| binding_error(MilStatus::InvalidArgument))?;
            let font_bytes = records
                .font_bytes
                .get(start..end)
                .ok_or_else(|| binding_error(MilStatus::InvalidArgument))?;
            if !reset
                && let Ok(previous) = self.graph.glyph_run(binding.glyph_run_handle)
                && previous.font().is_some()
                && !matches_font(previous, font.face_index, font_bytes)
            {
                return Err(binding_error(MilStatus::InvalidArgument));
            }
            let selected = candidate
                .graph
                .glyph_run(binding.glyph_run_handle)
                .map_err(binding_error)?;
            if selected.font().is_some() {
                if !matches_font(selected, font.face_index, font_bytes) {
                    return Err(binding_error(MilStatus::InvalidArgument));
                }
            } else {
                candidate
                    .set_glyph_run_font_sfnt(
                        binding.glyph_run_handle,
                        font.face_index,
                        0,
                        font_bytes,
                    )
                    .map_err(binding_error)?;
            }
            let occurrences = binding
                .occurrences(positioned_indices)
                .ok_or_else(|| binding_error(MilStatus::InvalidArgument))?;
            candidate
                .set_glyph_run_hinted_source(
                    binding.glyph_run_handle,
                    source.clone(),
                    occurrences,
                    binding.font_index,
                    source.dpi_scale(),
                    binding.logical_origin,
                    binding.basis,
                )
                .map_err(binding_error)?;
        }
        self.graph = candidate.graph;
        self.guideline_runtime.retain_graph(&self.graph);
        self.build_cache = None;
        self.last_hinted_batch_metrics = metrics;
        Ok(metrics)
    }
}

impl ResourceGraph {
    pub(super) fn apply_batch_packets(
        &mut self,
        bytes: &[u8],
    ) -> BatchResult<(MilBatchMetrics, bool)> {
        let mut metrics = batch_metrics(bytes);
        let mut reset = false;
        let mut reader = MilBatchReader::new(bytes);
        loop {
            let item = reader.next_command().map_err(|status| MilBatchError {
                status,
                offset: reader.offset(),
                metrics,
            })?;
            let Some(item) = item else {
                break;
            };
            metrics.command_count += 1;
            self.apply(item, &mut metrics)
                .map_err(|status| MilBatchError {
                    status,
                    offset: item.offset,
                    metrics,
                })?;
            reset |= item.kind == MilCommand::TransportDestroyResourcesOnChannel;
            metrics.supported_command_count += 1;
        }
        Ok((metrics, reset))
    }
}

impl MilHintedGlyphBinding {
    fn occurrences<'a>(&self, indices: &'a [u32]) -> Option<&'a [u32]> {
        let start = self.positioned_index_start as usize;
        let end = start.checked_add(self.positioned_index_count as usize)?;
        indices.get(start..end)
    }
}

fn batch_metrics(bytes: &[u8]) -> MilBatchMetrics {
    MilBatchMetrics {
        total_bytes: bytes.len().min(u32::MAX as usize) as u32,
        ..Default::default()
    }
}

fn admit_bindings(
    bindings: &[MilHintedGlyphBinding],
    resource_count: usize,
    indices: &[u32],
) -> Result<()> {
    let mut handles = HashSet::new();
    handles
        .try_reserve(bindings.len())
        .map_err(|_| MilStatus::CapacityExceeded)?;
    for binding in bindings {
        if binding.reserved != 0
            || binding.glyph_run_handle == 0
            || binding.resource_index as usize >= resource_count
            || binding.positioned_index_count == 0
            || binding.positioned_index_count > u32::from(u16::MAX)
            || binding.occurrences(indices).is_none()
            || !handles.insert(binding.glyph_run_handle)
        {
            return Err(MilStatus::InvalidArgument);
        }
    }
    Ok(())
}

fn import_resources<'a>(
    resources: impl ExactSizeIterator<Item = MilGlyphResourceInput<'a>>,
) -> Result<Vec<Arc<NativeParagraphGeometry>>> {
    let mut imported = Vec::new();
    imported
        .try_reserve_exact(resources.len())
        .map_err(|_| MilStatus::CapacityExceeded)?;
    for input in resources {
        let resource = match input.source {
            Some(source) => NativeParagraphGeometry::import_source(input.raster, source)
                .map_err(source_error)?,
            None => NativeParagraphGeometry::import(input.raster).map_err(geometry_error)?,
        };
        imported.push(Arc::new(resource));
    }
    Ok(imported)
}

fn matches_font(run: &glyphs::MilGlyphRun, face_index: u32, font_bytes: &[u8]) -> bool {
    run.style_simulations() == Some(0)
        && run
            .font()
            .is_some_and(|font| font.face_index() == face_index && font.data() == font_bytes)
}

fn source_error(error: NativeSourceError) -> MilStatus {
    match error {
        NativeSourceError::Unsupported => MilStatus::UnsupportedCommand,
        NativeSourceError::Font(FontError::Capacity) => MilStatus::CapacityExceeded,
        NativeSourceError::Geometry(error) => geometry_error(error),
        _ => MilStatus::InvalidArgument,
    }
}

fn geometry_error(error: NativeParagraphGeometryError) -> MilStatus {
    match error {
        NativeParagraphGeometryError::UnsupportedMapping => MilStatus::UnsupportedCommand,
        NativeParagraphGeometryError::ResourceExhausted => MilStatus::CapacityExceeded,
        _ => MilStatus::InvalidArgument,
    }
}
