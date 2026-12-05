//! Original mixed static-DXF producer and immutable generation.
use super::{
    ArchiveCommand, ArchiveCommandKind as K, ArchiveMaterialEnvironment, ArchivePicture,
    ArchiveReplayOptions,
};
use crate::{
    Error,
    geometry::Mesh,
    image::ImageSamplingPath,
    scene::{CompiledScene, DrawRange, PathFrame},
    vector::{MaterialTable, Matrix4},
};
use std::{ops::Range, sync::Arc};
mod clip;
mod compact;
mod text;
pub use text::{StaticRetainedGlyphGeometry, StaticRetainedGlyphInstance};
#[cfg(feature = "gpu")]
mod gpu;
#[cfg(feature = "gpu")]
pub(crate) use gpu::LiveVectorFrame;
#[cfg(feature = "gpu")]
pub use gpu::{
    PreparedStaticDxf, StaticDxfEngine, StaticDxfMetrics, StaticDxfTarget, UploadedStaticDxf,
};

/// Original compilation-time policy, independent of later static viewport
/// zoom/placement. Ordinary path coverage uses source DPI; static_zoom belongs
/// to text-derived path gamma and does not multiply ordinary path raster scale.
#[derive(Clone, Debug)]
pub struct StaticDxfCompileOptions {
    /// Actual source DPI scale used during static compilation.
    pub dpi_scale: f32,
    /// Original static zoom argument used for text-derived path coverage.
    pub static_zoom: f32,
    /// Whether the compilation uses the source offscreen policy.
    pub offscreen: bool,
    /// Frozen resource lookup generation for original archive materials.
    pub materials: Option<Arc<ArchiveMaterialEnvironment>>,
    /// Actual Unicode/fallback generation for original DrawText layout.
    pub text: Option<Arc<super::ArchiveTextEnvironment>>,
}
impl Default for StaticDxfCompileOptions {
    fn default() -> Self {
        Self {
            dpi_scale: 1.0,
            static_zoom: 1.0,
            offscreen: false,
            materials: None,
            text: None,
        }
    }
}

/// Exact execution family after static compilation. Spline extension4 executes
/// its compiled vectors in DrawStaticDxfBuffer, unlike the ordinary no-op route.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum StaticDxfBatchKind {
    /// Batch of compiled vector draws.
    Vector,
    /// Batch using the original hatch pipeline.
    Hatch,
    /// Dedicated ACIS edge draw with immutable record and edge bindings.
    Acis,
    /// Dedicated Line3D batch addressing the receiving compositor's vector stream.
    Line3D,
    /// Dedicated ShaderToy batch and its retained source occurrence index.
    #[cfg(feature = "gpu")]
    ShaderToy(usize),
    /// Batch of glyph atlas text instances.
    Text,
}
/// One original static execution family and contiguous inventory range.
#[derive(Clone, Debug)]
pub struct StaticDxfBatch {
    /// Execution family of this source batch.
    pub kind: StaticDxfBatchKind,
    /// An index range for geometry or an instance range for text.
    pub indices: Range<u32>,
}

#[derive(Debug)]
struct Data {
    source: Arc<ArchivePicture>,
    options: StaticDxfCompileOptions,
    compiled: CompiledScene,
    batches: Vec<StaticDxfBatch>,
    retained_glyphs: StaticRetainedGlyphGeometry,
    #[cfg(feature = "gpu")]
    glyph_atlas: Option<Arc<text::FrozenAtlas>>,
}

/// A complete static source generation with original geometry, path raster
/// requests, materials, ordered vector, text, Hatch and ACIS ranges and final retained
/// analytic glyph pass. Actual source owners survive independent target replay.
#[derive(Clone, Debug)]
pub struct StaticDxfBuffer(Arc<Data>);
impl StaticDxfBuffer {
    /// Original DrawingContext/provider path. All accepted command fields and
    /// inactive side buffers remain owned independently from execution lowering.
    /// Retained outline/color/vector text is synchronous. Commands requiring an
    /// actual glyph atlas use `compile_with_glyph_atlas` under the GPU feature.
    pub fn compile(
        source: Arc<ArchivePicture>,
        options: StaticDxfCompileOptions,
    ) -> Result<Self, Error> {
        Self::compile_source(source, options, true, None)
    }
    #[expect(
        clippy::arc_with_non_send_sync,
        reason = "preserve the immutable generation's shared identity across static picture and GPU owners"
    )]
    fn compile_source(
        source: Arc<ArchivePicture>,
        options: StaticDxfCompileOptions,
        provider: bool,
        prepared_text: Option<text::Compilation>,
    ) -> Result<Self, Error> {
        admit_source(&source, &options)?;
        let mut text = match prepared_text {
            Some(value) => value,
            None => text::compile(&source, &options)?,
        };
        let mut scene = crate::scene::Scene::default();
        let mut clips = clip::Clips::default();
        let mut contexts = Vec::new();
        contexts
            .try_reserve_exact(source.commands.len())
            .map_err(|_| Error::Capacity)?;
        let mut group = 0u64;
        let replay = ArchiveReplayOptions {
            materials: options.materials.clone(),
            text_context: crate::text::paint::TextPaintContext {
                dpi_scale: options.dpi_scale,
                static_zoom: options.static_zoom,
                ..Default::default()
            },
            ..Default::default()
        };
        for (command_index, source_command) in source.commands.iter().enumerate() {
            let mut command = source_command.clone();
            let transform = if command.transform == Matrix4([[0.0; 4]; 4]) {
                Matrix4::IDENTITY
            } else {
                command.transform
            };
            match command.kind {
                K::PushClip => {
                    clips.push(command.rect, transform)?;
                    continue;
                }
                K::PopClip => {
                    clips.pop();
                    continue;
                }
                K::PushOpacity
                | K::PopOpacity
                | K::PushGeometryClip
                | K::PopGeometryClip
                | K::PushOpacityMask
                | K::PopOpacityMask
                | K::PushBlendMode
                | K::PopBlendMode => continue,
                _ => {}
            }
            if command.kind == K::DrawVertexMesh && command.brush.is_none() {
                continue;
            }
            let three_d = matches!(command.kind, K::DrawAcisSolid | K::DrawLine3D)
                || command.kind == K::DrawExtension && matches!(command.extension_id, 1 | 2);
            let extension = three_d
                || matches!(
                    command.kind,
                    K::DrawHatch | K::DrawSpline | K::DrawExtension
                );
            let gpu_active = command.use_gpu_transforms;
            // Original static compilation sets the active flag, but never
            // loads the command camera or performs ordinary brush rebasing.
            command.use_gpu_transforms = false;
            match command.kind {
                K::DrawHatch => {
                    command.kind = K::DrawExtension;
                    command.extension_id = 3;
                }
                K::DrawExtension if command.extension_id == 4 => command.kind = K::DrawSpline,
                _ => {}
            }
            if !provider {
                command.point_buffer_count = 0;
                command.double_buffer_count = 0;
                command.weight_buffer_count = 0;
            }
            let chunk = if matches!(command.kind, K::DrawText | K::DrawGlyphRun) {
                text.chunks.remove(&command_index).unwrap_or_default()
            } else if three_d {
                // DrawAcisSolid passes the raw model. Extension1 applies the
                // original default-to-identity rule before retaining its model.
                let model = if command.kind == K::DrawAcisSolid {
                    command.transform
                } else {
                    transform
                };
                if let Some(environment) = &options.materials {
                    command = environment
                        .command(&command)
                        .map_err(super::drawing_error)?
                        .into_owned();
                }
                let mut chunk = crate::scene::Scene::default();
                chunk.draw_archive_three_d(super::ArchiveThreeDDraw::from_static(
                    Arc::new(command),
                    provider.then_some(source.as_ref()),
                    model,
                )?)?;
                chunk
            } else {
                let execution = source.with_commands(Arc::from([command]));
                execution
                    .to_scene_with(replay.clone())
                    .map_err(super::drawing_error)?
            };
            let (chunk, marked) = chunk.resolve_static_dxf_chunk(
                options.dpi_scale,
                options.offscreen,
                clips.active(),
                gpu_active,
            )?;
            if extension {
                group = group.checked_add(1).ok_or(Error::Capacity)?;
            }
            // Private compiler barriers provide exact occurrence/range identity;
            // final batches merge ordinary vectors within the source flush group.
            scene.push_blend(crate::scene::LayerBlend::SrcOver)?;
            scene.append(&chunk)?;
            scene.pop_blend()?;
            contexts.push(compact::Context { marked, group });
            if extension {
                group = group.checked_add(1).ok_or(Error::Capacity)?;
            }
        }
        let mut compiled = scene.compile_for_target(
            options.dpi_scale,
            &mut MaterialTable::default(),
            ImageSamplingPath::NativeSampler,
            options.offscreen,
            PathFrame::Managed,
        )?;
        let batches = compact::finish(&mut compiled, &contexts)?;
        Ok(Self(Arc::new(Data {
            source,
            options,
            compiled,
            batches,
            retained_glyphs: text.retained,
            #[cfg(feature = "gpu")]
            glyph_atlas: text.atlas,
        })))
    }
    /// No-provider source overload. The original helper consumes inline point,
    /// knot, weight and ACIS edge arrays with no side-buffer provider.
    #[cfg_attr(
        all(target_arch = "wasm32", feature = "gpu"),
        expect(
            clippy::arc_with_non_send_sync,
            reason = "retain the original archive picture owner behind the public Arc API"
        )
    )]
    pub fn compile_commands(
        commands: Arc<[ArchiveCommand]>,
        options: StaticDxfCompileOptions,
    ) -> Result<Self, Error> {
        Self::compile_source(
            Arc::new(ArchivePicture {
                commands,
                ..Default::default()
            }),
            options,
            false,
            None,
        )
    }
    /// Borrow the actual frozen picture provider.
    pub fn source(&self) -> &Arc<ArchivePicture> {
        &self.0.source
    }
    /// Borrow the original compile-time selections.
    pub fn options(&self) -> &StaticDxfCompileOptions {
        &self.0.options
    }
    /// Original DxfStaticBuffer normalizes its retained bookkeeping zoom only
    /// after compilation; source gamma receives the original compile argument.
    pub fn static_zoom(&self) -> f32 {
        let zoom = self.0.options.static_zoom;
        if zoom.is_finite() && zoom > 0.0 {
            zoom
        } else {
            1.0
        }
    }
    /// Borrow the compiled static mesh.
    pub fn mesh(&self) -> &Mesh {
        &self.0.compiled.mesh
    }
    /// Borrow the frozen material page shared by the compiled batches.
    pub fn materials(&self) -> &crate::vector::MaterialPage {
        self.0.compiled.materials()
    }
    /// Borrow the compiled ranges in original batch order.
    pub fn batches(&self) -> &[StaticDxfBatch] {
        &self.0.batches
    }
    #[cfg(feature = "gpu")]
    pub(crate) fn live_vector_index_end(&self) -> usize {
        self.batches()
            .iter()
            .filter(|batch| match batch.kind {
                StaticDxfBatchKind::Line3D => true,
                StaticDxfBatchKind::ShaderToy(index) => {
                    !self.shader_toys()[index].draw.program.key().is_empty()
                }
                _ => false,
            })
            .map(|batch| batch.indices.end as usize)
            .max()
            .unwrap_or(0)
    }
    #[cfg(feature = "gpu")]
    pub(crate) fn shader_toys(&self) -> &[crate::scene::shader_toy::CompiledShaderToy] {
        &self.0.compiled.shader_toys
    }
    #[cfg(feature = "gpu")]
    pub(crate) fn selected_shader_toys(&self) -> usize {
        self.shader_toys()
            .iter()
            .filter(|toy| !toy.draw.program.key().is_empty())
            .count()
    }
    /// Return the number of retained path raster requests.
    pub fn path_raster_count(&self) -> usize {
        self.0.compiled.path_raster_count()
    }
    /// Return the selected compiled path coverage atlas extent.
    pub fn atlas_size(&self) -> u32 {
        self.0.compiled.atlas_size()
    }
    /// Report whether the final static generation has any drawing work.
    pub fn is_empty(&self) -> bool {
        self.mesh().indices().is_empty()
            && self.0.retained_glyphs.is_empty()
            && self.text_instance_count() == 0
    }
    /// Test whether both handles share the same immutable compiled generation.
    pub fn same_generation(&self, other: &Self) -> bool {
        Arc::ptr_eq(&self.0, &other.0)
    }
    pub(crate) fn identity(&self) -> usize {
        Arc::as_ptr(&self.0) as usize
    }
    /// Borrow the retained analytic glyph outlines and placements.
    pub fn retained_glyphs(&self) -> &StaticRetainedGlyphGeometry {
        &self.0.retained_glyphs
    }
    /// Return the number of retained atlas-backed text instances.
    pub fn text_instance_count(&self) -> usize {
        #[cfg(feature = "gpu")]
        {
            self.0.compiled.glyphs.len()
        }
        #[cfg(not(feature = "gpu"))]
        {
            0
        }
    }
    /// Exact frozen legacy atlas instances after the source's final flag pass.
    #[cfg(feature = "gpu")]
    pub fn text_instances(&self) -> &[crate::text::paint::GlyphInstance] {
        &self.0.compiled.glyphs
    }
    /// Return statistics for the actual frozen glyph atlas, when captured.
    #[cfg(feature = "gpu")]
    pub fn glyph_atlas_statistics(&self) -> Option<crate::text::glyph::GlyphAtlasStatistics> {
        self.0.glyph_atlas.as_ref().map(|v| v.statistics)
    }
    /// Actual glyph producer work already completed during explicit compilation.
    #[cfg(feature = "gpu")]
    pub fn glyph_producer_metrics(&self) -> Option<crate::text::glyph::GlyphGpuMetrics> {
        self.0.glyph_atlas.as_ref().map(|v| v.producer_metrics)
    }
    /// Exact live frame-uniform allocation for this source at one target.
    pub fn target_uniform_bytes(&self, masked: bool) -> u64 {
        #[cfg(feature = "gpu")]
        let parameters = 64 * self.selected_shader_toys() as u64;
        #[cfg(not(feature = "gpu"))]
        let parameters = 0;
        224 + parameters
            + if masked
                && self
                    .batches()
                    .iter()
                    .any(|b| b.kind == StaticDxfBatchKind::Vector && !b.indices.is_empty())
            {
                96
            } else {
                0
            }
            + if self.text_instance_count() != 0 || !self.retained_glyphs().is_empty() {
                96
            } else {
                0
            }
    }
    /// Complete static source compilation with an exclusively transferred actual
    /// glyph atlas. The buffer freezes its slots/textures for its whole lifetime;
    /// cancellation/error drops the private atlas instead of exposing half a batch.
    #[cfg(feature = "gpu")]
    pub async fn compile_with_glyph_atlas(
        source: Arc<ArchivePicture>,
        options: StaticDxfCompileOptions,
        atlas: crate::text::glyph::GlyphAtlas,
    ) -> Result<Self, Error> {
        admit_source(&source, &options)?;
        let text = text::compile_with_atlas(&source, &options, atlas).await?;
        Self::compile_source(source, options, true, Some(text))
    }
    /// The original inline-array overload with the same exclusive atlas contract.
    #[cfg(feature = "gpu")]
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "retain the same original archive picture owner through atlas preparation"
        )
    )]
    pub async fn compile_commands_with_glyph_atlas(
        commands: Arc<[ArchiveCommand]>,
        options: StaticDxfCompileOptions,
        atlas: crate::text::glyph::GlyphAtlas,
    ) -> Result<Self, Error> {
        let source = Arc::new(ArchivePicture {
            commands,
            ..Default::default()
        });
        admit_source(&source, &options)?;
        let text = text::compile_with_atlas(&source, &options, atlas).await?;
        Self::compile_source(source, options, false, Some(text))
    }
}

fn admit_source(source: &ArchivePicture, options: &StaticDxfCompileOptions) -> Result<(), Error> {
    if !options.dpi_scale.is_finite() || options.dpi_scale <= 0.0 {
        return Err(Error::InvalidInput);
    }
    u32::try_from(source.commands.len()).map_err(|_| Error::Capacity)?;
    // Whole-family admission precedes private geometry/atlas work.
    for c in source.commands.iter() {
        match c.kind {
            K::DrawRect
            | K::DrawRoundedRect
            | K::DrawEllipse
            | K::DrawCircle
            | K::FillTriangle
            | K::FillQuad
            | K::DrawPointBatch
            | K::DrawDotGrid
            | K::DrawDeviceDotGrid
            | K::DrawVertexMesh
            | K::DrawHatch
            | K::DrawAcisSolid
            | K::DrawLine3D
            | K::DrawLine
            | K::DrawBezier
            | K::DrawCubicBezier
            | K::DrawPolyline
            | K::DrawPath
            | K::DrawSpline
            | K::PushClip
            | K::PopClip
            | K::PushOpacity
            | K::PopOpacity
            | K::PushGeometryClip
            | K::PopGeometryClip
            | K::PushOpacityMask
            | K::PopOpacityMask
            | K::PushBlendMode
            | K::PopBlendMode => {}
            K::DrawText | K::DrawGlyphRun => {}
            K::DrawExtension if matches!(c.extension_id, 1..=4 | 11) => {}
            _ => return Err(Error::UnsupportedExecution),
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::{
        picture_archive::{ArchiveBrush, ArchivePen},
        vector::{Brush, BrushKind, Pen, PenOptions},
    };

    #[test]
    #[cfg_attr(
        all(target_arch = "wasm32", feature = "gpu"),
        expect(
            clippy::arc_with_non_send_sync,
            reason = "the fixture exercises the public retained picture provider"
        )
    )]
    fn static_acis_preserves_model_and_original_edge_provider() {
        let mut brush = Brush::new(BrushKind::Solid([1.0, 0.0, 0.0, 1.0]));
        brush.opacity = 0.75;
        let brush = Arc::new(ArchiveBrush::from(brush));
        let pen = Arc::new(ArchivePen {
            brush: brush.clone(),
            options: PenOptions {
                thickness: 8.0,
                ..Default::default()
            },
            dashes: None,
        });
        let provider_edge = [[2.0, 3.0, 4.0], [24.0, 7.0, 6.0]];
        let inline_edge = [[0.0, 0.0, 0.0], [24.0, 0.0, 0.0]];
        let mut model = Matrix4::IDENTITY;
        model.0[3] = [18.0, 14.0, 0.0, 1.0];
        let acis = ArchiveCommand {
            kind: K::DrawAcisSolid,
            transform: model,
            pen: Some(pen),
            edges3d: Some(Arc::from([inline_edge])),
            line3d_buffer_offset: 1,
            line3d_buffer_count: 1,
            ..Default::default()
        };
        let rectangle = ArchiveCommand {
            kind: K::DrawRect,
            rect: [4.0, 5.0, 8.0, 9.0],
            brush: Some(brush),
            ..Default::default()
        };
        let picture = Arc::new(ArchivePicture {
            commands: Arc::from([rectangle.clone(), acis.clone(), rectangle]),
            lines_3d: Arc::from([[[0.0; 3]; 2], provider_edge]),
            ..Default::default()
        });
        let buffer = StaticDxfBuffer::compile(picture.clone(), Default::default()).unwrap();
        assert!(Arc::ptr_eq(buffer.source(), &picture));
        assert_eq!(
            buffer
                .batches()
                .iter()
                .map(|batch| (batch.kind, batch.indices.clone()))
                .collect::<Vec<_>>(),
            [
                (StaticDxfBatchKind::Vector, 0..6),
                (StaticDxfBatchKind::Acis, 6..12),
                (StaticDxfBatchKind::Vector, 12..18),
            ]
        );
        let record = &buffer.0.compiled.three_d.records[0];
        assert_eq!(record.transform, model.0);
        assert_eq!((record.start_edge, record.edge_count), (0, 1));
        assert_eq!((record.pen_thickness, record.opacity), (8.0, 0.75));
        assert_eq!(buffer.0.compiled.three_d.edges[0].p0, [2.0, 3.0, 4.0, 0.0]);
        assert_eq!(buffer.0.compiled.three_d.edges[0].p1, [24.0, 7.0, 6.0, 0.0]);
        for (corner, vertex) in buffer.mesh().vertices()[4..8].iter().enumerate() {
            assert_eq!(vertex.position, [0.0, corner as f32]);
            assert_eq!(vertex.shape_size, [0.0; 2]);
            assert_eq!(vertex.shape_type, 210.0);
        }

        let zeros = Matrix4([[0.0; 4]; 4]);
        let cases = [
            (K::DrawAcisSolid, 0, zeros, zeros),
            (K::DrawExtension, 1, zeros, Matrix4::IDENTITY),
            (K::DrawExtension, 1, model, model),
        ];
        for (kind, extension_id, transform, expected_model) in cases {
            let command = ArchiveCommand {
                kind,
                extension_id,
                transform,
                line3d_buffer_offset: -1,
                line3d_buffer_count: -1,
                ..acis.clone()
            };
            let buffer =
                StaticDxfBuffer::compile_commands(Arc::from([command]), Default::default())
                    .unwrap();
            assert_eq!(buffer.batches()[0].kind, StaticDxfBatchKind::Acis);
            assert_eq!(
                buffer.0.compiled.three_d.records[0].transform,
                expected_model.0
            );
            assert_eq!(buffer.0.compiled.three_d.edges[0].p0, [0.0; 4]);
            assert_eq!(buffer.0.compiled.three_d.edges[0].p1, [24.0, 0.0, 0.0, 0.0]);
        }
    }

    #[test]
    #[cfg_attr(
        all(target_arch = "wasm32", feature = "gpu"),
        expect(
            clippy::arc_with_non_send_sync,
            reason = "the fixture exercises the public retained picture provider"
        )
    )]
    fn static_line_3d_keeps_original_endpoints_and_typed_pen() {
        let mut typed_pen = Pen::new(Arc::new(Brush::new(BrushKind::Solid([0.0, 1.0, 0.0, 1.0]))));
        typed_pen.options.thickness = 2.0;
        let typed_pen = Arc::new(typed_pen);
        let mut transform = Matrix4::IDENTITY;
        transform.0[3] = [20.0, 30.0, 0.0, 1.0];
        let command = ArchiveCommand {
            kind: K::DrawExtension,
            extension_id: 2,
            transform,
            line3d_pen: Some(typed_pen.clone()),
            pen: Some(Arc::new(ArchivePen {
                brush: Arc::new(ArchiveBrush::from(Brush::new(BrushKind::Solid([1.0; 4])))),
                options: PenOptions {
                    thickness: 8.0,
                    ..Default::default()
                },
                dashes: None,
            })),
            float_buffer_offset: 1,
            float_buffer_count: 7,
            position3d1: [1.0, 2.0, 3.0],
            position3d2: [4.0, 5.0, 6.0],
            ..Default::default()
        };
        let picture = Arc::new(ArchivePicture {
            commands: Arc::from([command.clone()]),
            floats: Arc::from([99.0, 0.0, 0.0, 0.25, 10.0, 0.0, 0.5]),
            ..Default::default()
        });
        let provider = StaticDxfBuffer::compile(picture.clone(), Default::default()).unwrap();
        assert!(Arc::ptr_eq(
            provider.source().commands[0].line3d_pen.as_ref().unwrap(),
            &typed_pen
        ));
        let raw = ArchiveCommand {
            kind: K::DrawLine3D,
            ..command
        };
        let inline =
            StaticDxfBuffer::compile_commands(Arc::from([raw]), Default::default()).unwrap();
        for (buffer, positions, z) in [
            (provider, [[20.0, 30.0], [30.0, 30.0]], [0.25, 0.5]),
            (inline, [[21.0, 32.0], [24.0, 35.0]], [3.0, 6.0]),
        ] {
            assert_eq!(buffer.batches()[0].kind, StaticDxfBatchKind::Line3D);
            assert_eq!(buffer.batches()[0].indices, 0..6);
            assert_eq!(buffer.mesh().indices(), [0, 1, 2, 1, 3, 2]);
            for (index, vertex) in buffer.mesh().vertices().iter().enumerate() {
                assert_eq!(vertex.position, positions[index / 2]);
                assert_eq!(vertex.texture_coordinate, [z[index / 2], 0.0]);
                assert_eq!(vertex.color, [0.0, 1.0, 0.0, 1.0]);
                assert_eq!(vertex.stroke_thickness, 2.0);
                assert_eq!(vertex.shape_type, 208.0);
            }
        }
        assert!(matches!(
            super::super::PictureArchive::new(picture.as_ref().clone(), [0.0; 4]).serialize(),
            Err(super::super::ArchiveError::Unsupported)
        ));
    }
}
