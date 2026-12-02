//! Original ordered source revision walk shared by cache and shader captures.
use super::super::visuals::VisualBounds;
use super::{
    sampler::{tile_dependencies, transform_animations},
    *,
};

const FNV_OFFSET: u64 = 14_695_981_039_346_656_037;
const FNV_PRIME: u64 = 1_099_511_628_211;

#[derive(Clone, Copy, PartialEq, Eq)]
pub(in crate::native_scene::mil) enum ShaderSamplerOwnership {
    Ordinary,
    DrawingImage,
    Visual,
    BitmapCache,
}

impl ResourceGraph {
    pub(in crate::native_scene::mil) fn shader_effect_revision(&self, handle: u32) -> Result<u64> {
        let mut hash = FNV_OFFSET;
        self.append_cache_resource_revision(
            handle,
            ShaderSamplerOwnership::Ordinary,
            false,
            &mut hash,
        )?;
        Ok(hash.max(1))
    }

    pub(in crate::native_scene::mil) fn append_cache_resource_revision(
        &self,
        handle: u32,
        ownership: ShaderSamplerOwnership,
        raw_cache_sampler: bool,
        hash: &mut u64,
    ) -> Result<()> {
        Walk::new(self, hash).resource(handle, ownership, false, raw_cache_sampler)
    }

    pub(in crate::native_scene::mil) fn append_visual_cache_content_revision(
        &self,
        handle: u32,
        include_outer_state: bool,
        include_root_raster_state: bool,
        hash: &mut u64,
    ) -> Result<()> {
        Walk::new(self, hash).visual(handle, include_outer_state, include_root_raster_state)
    }
}

struct Walk<'a> {
    graph: &'a ResourceGraph,
    hash: &'a mut u64,
    resources: [u32; MAX_VISUAL_DEPTH],
    visuals: [u32; MAX_VISUAL_DEPTH],
    resource_depth: usize,
    visual_depth: usize,
}

impl<'a> Walk<'a> {
    fn new(graph: &'a ResourceGraph, hash: &'a mut u64) -> Self {
        Self {
            graph,
            hash,
            resources: [0; MAX_VISUAL_DEPTH],
            visuals: [0; MAX_VISUAL_DEPTH],
            resource_depth: 0,
            visual_depth: 0,
        }
    }

    fn scalar(&mut self, bytes: impl AsRef<[u8]>) {
        for &byte in bytes.as_ref() {
            *self.hash = (*self.hash ^ u64::from(byte)).wrapping_mul(FNV_PRIME);
        }
    }

    fn resource(
        &mut self,
        handle: u32,
        ownership: ShaderSamplerOwnership,
        cache_target_root: bool,
        raw_cache_sampler: bool,
    ) -> Result<()> {
        self.scalar(handle.to_le_bytes());
        if handle == 0 {
            return Ok(());
        }
        let depth = self.resource_depth;
        if depth == MAX_VISUAL_DEPTH || self.resources[..depth].contains(&handle) {
            return Err(MilStatus::InvalidGraph);
        }
        let graph = self.graph;
        let resource = graph
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        self.admit(resource, ownership)?;
        self.scalar(resource.kind.to_le_bytes());
        self.scalar(resource.generation.to_le_bytes());
        self.resource_depth += 1;
        self.resources[depth] = handle;
        let result = self.resource_contents(
            handle,
            resource,
            ownership,
            cache_target_root,
            raw_cache_sampler,
        );
        self.resource_depth = depth;
        result
    }

    fn admit(&self, resource: &Resource, ownership: ShaderSamplerOwnership) -> Result<()> {
        use ShaderSamplerOwnership::*;
        if ownership == Ordinary {
            return Ok(());
        }
        let kind = resource.kind;
        let raw_cache = ownership == BitmapCache;
        let visual = matches!(ownership, Visual | BitmapCache);
        if matches!(
            kind,
            TYPE_DRAWING_BRUSH
                | TYPE_DOUBLE_BUFFERED_BITMAP
                | TYPE_D3D_IMAGE
                | TYPE_VIDEO_DRAWING
                | TYPE_MEDIA_PLAYER
                | TYPE_VIEWPORT_3D_VISUAL
                | 41
        ) || (!visual && matches!(kind, TYPE_VISUAL_BRUSH | TYPE_VISUAL))
            || (!raw_cache && kind == TYPE_BITMAP_CACHE_BRUSH)
            || (visual && !raw_cache && kind == TYPE_BITMAP_CACHE)
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        if kind == TYPE_BITMAP_SOURCE {
            match &resource.body {
                Body::Image(images::ImageSource::Bitmap {
                    pixels: Some(pixels),
                    ..
                }) if !pixels.is_empty() => {}
                Body::Image(images::ImageSource::Bitmap { .. }) => {
                    return Err(MilStatus::UnsupportedCommand);
                }
                _ => return Err(MilStatus::InvalidHandle),
            }
        }
        Ok(())
    }

    fn resource_contents(
        &mut self,
        handle: u32,
        resource: &Resource,
        ownership: ShaderSamplerOwnership,
        cache_target_root: bool,
        raw_cache_sampler: bool,
    ) -> Result<()> {
        use ShaderSamplerOwnership::*;
        let graph = self.graph;
        let kind = resource.kind;
        match kind {
            TYPE_VISUAL if matches!(ownership, Visual | BitmapCache) => {
                let visual = graph.visual(handle)?;
                self.dependency(visual.content, ownership)?;
                if !cache_target_root {
                    self.dependencies(
                        [
                            visual.transform,
                            visual.effect,
                            visual.cache,
                            visual.clip,
                            visual.mask,
                        ],
                        ownership,
                    )?;
                }
                self.dependencies(visual.children.iter().copied(), ownership)
            }
            TYPE_VISUAL | TYPE_VIEWPORT_3D_VISUAL => self.visual(handle, true, false),
            3 | 4 | 7..=9 | 11 | 13 | 14 | 16..=18 | 22..=25 | 27 | 29..=32 | 41 => graph
                .three_d
                .visit_revision_dependencies(handle, |child| self.dependency(child, ownership)),
            TYPE_TRANSFORM_GROUP..=TYPE_MATRIX_TRANSFORM => {
                let record = graph.record(handle, kind)?;
                let view = record.view();
                if view.kind == MilCommand::TransformGroup {
                    self.dependencies(record.dependencies.iter().copied(), ownership)?;
                }
                self.dependencies(transform_animations(view)?, ownership)
            }
            TYPE_IMAGE_BRUSH | TYPE_DRAWING_BRUSH | TYPE_VISUAL_BRUSH => {
                self.dependencies(tile_dependencies(graph.tile_brush(handle)?), ownership)
            }
            TYPE_BITMAP_CACHE_BRUSH => self.cache_brush(handle, ownership, raw_cache_sampler),
            TYPE_SHADER_EFFECT => {
                let effect = graph.shader_effect(handle)?;
                self.dependency(effect.pixel_shader_handle(), ownership)?;
                let input = effect.sampler_handle();
                let raw =
                    ownership == Ordinary && graph.require(input, TYPE_BITMAP_CACHE_BRUSH).is_ok();
                if raw {
                    self.resource(input, BitmapCache, false, true)?;
                } else {
                    self.dependency(input, ownership)?;
                }
                self.dependencies([0; 5], ownership)
            }
            36 => {
                let view = graph.record(handle, kind)?.view();
                self.dependencies([0, 0, view.word(16)?, 0, 0, 0, 0], ownership)
            }
            37 => {
                let view = graph.record(handle, kind)?.view();
                self.dependencies(
                    [
                        0,
                        0,
                        view.word(56)?,
                        view.word(60)?,
                        view.word(64)?,
                        view.word(68)?,
                        view.word(72)?,
                    ],
                    ownership,
                )
            }
            TYPE_DRAWING_IMAGE => {
                let image = graph.drawing_image(handle)?;
                if image.empty_source != 0 && (image.drawing != 0 || image.bounds.is_some()) {
                    return Err(MilStatus::InvalidGraph);
                }
                self.dependency(
                    if image.empty_source != 0 {
                        image.empty_source
                    } else {
                        image.drawing
                    },
                    ownership,
                )
            }
            TYPE_PATH_GEOMETRY => {
                let Body::PathGeometry(source) = &resource.body else {
                    return Err(MilStatus::InvalidHandle);
                };
                self.dependency(source.transform_handle(), ownership)
            }
            TYPE_BITMAP_CACHE => {
                self.dependency(graph.bitmap_cache(handle)?.scale_animation, ownership)
            }
            TYPE_RENDER_DATA => {
                let mut reader = MilBatchReader::new(graph.render_data(handle)?);
                while let Some(view) = reader.next_command()? {
                    if matches!(
                        view.kind,
                        MilCommand::DrawVideo | MilCommand::DrawVideoAnimate
                    ) {
                        view.exact()?;
                        return Err(MilStatus::UnsupportedCommand);
                    }
                    resources::visit_render_dependencies(view, |child| {
                        self.dependency(child, ownership)
                    })?;
                }
                Ok(())
            }
            TYPE_SOLID_BRUSH
            | 77
            | 78
            | TYPE_PEN
            | TYPE_DASH_STYLE
            | 68
            | TYPE_RECTANGLE_GEOMETRY
            | TYPE_ELLIPSE_GEOMETRY
            | TYPE_GEOMETRY_GROUP
            | TYPE_COMBINED_GEOMETRY
            | TYPE_GEOMETRY_DRAWING
            | TYPE_GLYPH_RUN_DRAWING
            | TYPE_IMAGE_DRAWING
            | TYPE_VIDEO_DRAWING
            | TYPE_DRAWING_GROUP => {
                self.record_dependencies(graph.record(handle, kind)?.view(), ownership)
            }
            _ => Ok(()),
        }
    }

    fn record_dependencies(
        &mut self,
        view: MilCommandView<'_>,
        ownership: ShaderSamplerOwnership,
    ) -> Result<()> {
        use MilCommand::*;
        let offsets: &[usize] = match view.kind {
            SolidColorBrush => &[36, 40, 32, 44],
            LinearGradientBrush => &[48, 52, 56, 76, 80],
            RadialGradientBrush => &[64, 68, 72, 92, 104, 96, 100],
            Pen => &[24, 48, 28],
            DashStyle => &[16],
            LineGeometry => &[40, 44, 48],
            RectangleGeometry => &[56, 60, 64, 68],
            EllipseGeometry => &[40, 44, 48, 52],
            GeometryGroup => &[8],
            CombinedGeometry => &[8, 16, 20],
            GeometryDrawing => &[8, 12, 16],
            GlyphRunDrawing => &[8, 12],
            ImageDrawing | VideoDrawing => &[40, 44],
            DrawingGroup => &[20, 24, 28, 32, 36],
            _ => return Err(MilStatus::InvalidGraph),
        };
        for &offset in offsets {
            self.dependency(view.word(offset)?, ownership)?;
        }
        match view.kind {
            LinearGradientBrush => self.dependencies([0, 0], ownership)?,
            LineGeometry => self.dependency(0, ownership)?,
            GeometryGroup | DrawingGroup => {
                let start = view.kind.fixed_header_size();
                for offset in (start..view.packet.len()).step_by(4) {
                    self.dependency(view.word(offset)?, ownership)?;
                }
            }
            _ => {}
        }
        Ok(())
    }

    fn cache_brush(
        &mut self,
        handle: u32,
        ownership: ShaderSamplerOwnership,
        raw: bool,
    ) -> Result<()> {
        use ShaderSamplerOwnership::*;
        let graph = self.graph;
        let brush = graph.bitmap_cache_brush(handle)?;
        let source = brush.shader_source();
        if brush.sideband.empty_source != 0 {
            graph.require(source, TYPE_VISUAL)?;
            let visual = graph.visual(source)?;
            if brush.target != 0 || !matches!(visual.source_bounds, VisualBounds::Empty) {
                return Err(MilStatus::UnsupportedCommand);
            }
        }
        if ownership == BitmapCache {
            self.resource(source, ownership, true, false)?;
            let mut selected = brush.cache;
            if selected == 0 && source != 0 {
                selected = graph.visual(source)?.cache;
            }
            self.dependency(selected, ownership)?;
            if raw {
                self.scalar([u8::from(brush.sideband.raster_policy.is_some())]);
                if let Some(policy) = brush.sideband.raster_policy {
                    for dpi in policy.primary_dpi_scale {
                        self.scalar(dpi.to_le_bytes());
                    }
                    for pixels in policy.maximum_texture_size {
                        self.scalar(pixels.to_le_bytes());
                    }
                    self.scalar(policy.source_revision.to_le_bytes());
                } else {
                    self.scalar([0; 24]);
                }
            }
        } else {
            self.dependencies([source, brush.cache], ownership)?;
        }
        if !raw {
            self.dependencies(
                [
                    brush.opacity_animation,
                    brush.transform,
                    brush.relative_transform,
                ],
                ownership,
            )?;
        }
        Ok(())
    }

    fn dependency(&mut self, handle: u32, ownership: ShaderSamplerOwnership) -> Result<()> {
        self.resource(handle, ownership, false, false)
    }

    fn dependencies(
        &mut self,
        handles: impl IntoIterator<Item = u32>,
        ownership: ShaderSamplerOwnership,
    ) -> Result<()> {
        for handle in handles {
            self.dependency(handle, ownership)?;
        }
        Ok(())
    }

    fn visual(&mut self, handle: u32, outer: bool, root_raster: bool) -> Result<()> {
        let depth = self.visual_depth;
        if depth + self.resource_depth >= MAX_VISUAL_DEPTH
            || self.visuals[..depth].contains(&handle)
        {
            return Err(MilStatus::InvalidGraph);
        }
        self.visual_depth += 1;
        self.visuals[depth] = handle;
        let result = self.visual_contents(handle, outer, root_raster);
        self.visual_depth = depth;
        result
    }

    fn visual_contents(&mut self, handle: u32, outer: bool, root_raster: bool) -> Result<()> {
        use ShaderSamplerOwnership::Ordinary;
        let graph = self.graph;
        let visual = graph.visual(handle)?;
        let resource = graph
            .resources
            .get(&handle)
            .ok_or(MilStatus::InvalidHandle)?;
        self.scalar(handle.to_le_bytes());
        if outer {
            let visibility = graph.visibilities.get(&handle).copied().unwrap_or_default();
            self.scalar((visibility as u32).to_le_bytes());
            if visibility != MilVisualVisibility::Visible {
                return Ok(());
            }
        }
        if resource.kind == TYPE_VIEWPORT_3D_VISUAL {
            let viewport = graph.three_d.revision_viewport(handle);
            if viewport.is_none_or(|viewport| viewport.child.is_none()) {
                self.scalar(graph.three_d.sideband_generation(handle).to_le_bytes());
            }
            if let Some(viewport) = viewport {
                let (bounds, camera, child) = (viewport.viewport, viewport.camera, viewport.child);
                for edge in bounds.unwrap_or_default() {
                    self.scalar(edge.to_le_bytes());
                }
                self.scalar([
                    u8::from(bounds.is_some()),
                    u8::from(camera.is_some()),
                    u8::from(child.is_some()),
                ]);
                self.dependencies([camera.unwrap_or(0), child.unwrap_or(0)], Ordinary)
                    .map_err(|_| MilStatus::InvalidHandle)?;
            }
        }
        self.dependency(visual.content, Ordinary)
            .map_err(|_| MilStatus::InvalidHandle)?;
        if outer || root_raster {
            let options = visual.options;
            for value in [
                options.flags,
                options.edge_mode,
                options.bitmap_scaling,
                options.clear_type,
                options.text_rendering,
                options.text_hinting,
            ] {
                self.scalar(value.to_le_bytes());
            }
            for axis in &visual.guidelines {
                self.scalar((axis.len() as u64).to_le_bytes());
                for &coordinate in axis.iter() {
                    self.scalar(coordinate.to_le_bytes());
                }
            }
        }
        if outer {
            for value in [visual.offset[0], visual.offset[1], visual.opacity] {
                self.scalar(value.to_le_bytes());
            }
            self.scalar([u8::from(visual.scroll_enabled)]);
            for edge in visual.scroll_clip {
                self.scalar(edge.to_le_bytes());
            }
            let (flags, bounds) = match visual.source_bounds {
                VisualBounds::Unspecified => ([0, 0], [0.0; 4]),
                VisualBounds::Empty => ([0, 1], [0.0; 4]),
                VisualBounds::Extent(bounds) => ([1, 0], bounds),
            };
            self.scalar(flags);
            for edge in bounds {
                self.scalar(edge.to_le_bytes());
            }
            self.dependencies(
                [
                    visual.transform,
                    visual.effect,
                    visual.cache,
                    visual.clip,
                    visual.mask,
                ],
                Ordinary,
            )
            .map_err(|_| MilStatus::InvalidHandle)?;
        }
        self.scalar((visual.children.len() as u64).to_le_bytes());
        for &child in &visual.children {
            self.visual(child, true, false)?;
        }
        Ok(())
    }
}
