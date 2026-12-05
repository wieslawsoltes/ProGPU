//! Complete original RenderCommand transport, retaining every original field.
use super::{
    ArchiveBrush, ArchiveError, ArchivePath, ArchivePen, ArchivePicture, ArchiveTexturePatch,
    ArchiveVertexMesh, Result,
    geometry::{
        color_blend, read_path, read_texture_patches, read_vertex_mesh, write_path,
        write_texture_patches, write_vertex_mesh,
    },
    io::{Reader, Writer},
    material::{read_brush, read_pen, write_brush, write_pen},
};
use crate::{
    font::ManagedFont,
    text::paint::{GlyphCoverageTransfer, TextHintingMode, TextRenderingMode},
    vector::{Matrix4, VertexColorBlend},
};
use std::sync::Arc;

/// Complete original RenderCommandType inventory, including source-only records.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(i32)]
pub enum ArchiveCommandKind {
    /// Draw a rectangle with the selected brush and pen.
    #[default]
    DrawRect = 0,
    /// Draw the selected retained path.
    DrawPath = 1,
    /// Draw text using the original font and layout parameters.
    DrawText = 2,
    /// Draw a texture or its original ordered patches.
    DrawTexture = 3,
    /// Push an axis-aligned rectangle clip.
    PushClip = 4,
    /// Pop the current rectangle clip.
    PopClip = 5,
    /// Push a composited opacity scope.
    PushOpacity = 6,
    /// Pop the current opacity scope.
    PopOpacity = 7,
    /// Draw a directed line.
    DrawLine = 8,
    /// Draw an ellipse.
    DrawEllipse = 9,
    /// Draw a circle.
    DrawCircle = 10,
    /// Draw a rounded rectangle.
    DrawRoundedRect = 11,
    /// Draw a quadratic Bézier.
    DrawBezier = 12,
    /// Draw a cubic Bézier.
    DrawCubicBezier = 13,
    /// Draw an ordered polyline.
    DrawPolyline = 14,
    /// Draw an original spline.
    DrawSpline = 15,
    /// Fill a triangle.
    FillTriangle = 16,
    /// Fill a quadrilateral.
    FillQuad = 17,
    /// Draw an original projected 3D line.
    DrawLine3D = 18,
    /// Draw an original hatch boundary and material.
    DrawHatch = 19,
    /// Draw the original ACIS solid edge inventory.
    DrawAcisSolid = 20,
    /// Draw the selected compiled static DXF.
    DrawStaticDxf = 21,
    /// Draw a GPU-backed line series.
    DrawGpuLineSeries = 22,
    /// Draw a GPU-backed scatter series.
    DrawGpuScatterSeries = 23,
    /// Replay an owned nested picture.
    DrawPicture = 24,
    /// Replay an original visual source.
    DrawVisual = 25,
    /// Run the original extension ID and parameter contract.
    DrawExtension = 26,
    /// Push an independent retained geometry clip.
    PushGeometryClip = 27,
    /// Pop the current geometry clip.
    PopGeometryClip = 28,
    /// Push a retained opacity mask.
    PushOpacityMask = 29,
    /// Pop the current opacity mask.
    PopOpacityMask = 30,
    /// Push the selected blend mode.
    PushBlendMode = 31,
    /// Pop the current blend mode.
    PopBlendMode = 32,
    /// Draw the original already-positioned glyph run.
    DrawGlyphRun = 33,
    /// Draw a retained mesh with the selected vertex color blend mode.
    DrawVertexMesh = 34,
    /// Draw a retained point batch.
    DrawPointBatch = 35,
    /// Draw a grid of dots in drawing coordinates.
    DrawDotGrid = 36,
    /// Draw a grid of dots using the device-coordinate route.
    DrawDeviceDotGrid = 37,
    /// Replay explicitly selected retained hinted glyphs.
    DrawHintedGlyphs = 38,
}
impl TryFrom<i32> for ArchiveCommandKind {
    type Error = ArchiveError;
    fn try_from(value: i32) -> Result<Self> {
        match value {
            0 => Ok(Self::DrawRect),
            1 => Ok(Self::DrawPath),
            2 => Ok(Self::DrawText),
            3 => Ok(Self::DrawTexture),
            4 => Ok(Self::PushClip),
            5 => Ok(Self::PopClip),
            6 => Ok(Self::PushOpacity),
            7 => Ok(Self::PopOpacity),
            8 => Ok(Self::DrawLine),
            9 => Ok(Self::DrawEllipse),
            10 => Ok(Self::DrawCircle),
            11 => Ok(Self::DrawRoundedRect),
            12 => Ok(Self::DrawBezier),
            13 => Ok(Self::DrawCubicBezier),
            14 => Ok(Self::DrawPolyline),
            15 => Ok(Self::DrawSpline),
            16 => Ok(Self::FillTriangle),
            17 => Ok(Self::FillQuad),
            18 => Ok(Self::DrawLine3D),
            19 => Ok(Self::DrawHatch),
            20 => Ok(Self::DrawAcisSolid),
            21 => Ok(Self::DrawStaticDxf),
            22 => Ok(Self::DrawGpuLineSeries),
            23 => Ok(Self::DrawGpuScatterSeries),
            24 => Ok(Self::DrawPicture),
            25 => Ok(Self::DrawVisual),
            26 => Ok(Self::DrawExtension),
            27 => Ok(Self::PushGeometryClip),
            28 => Ok(Self::PopGeometryClip),
            29 => Ok(Self::PushOpacityMask),
            30 => Ok(Self::PopOpacityMask),
            31 => Ok(Self::PushBlendMode),
            32 => Ok(Self::PopBlendMode),
            33 => Ok(Self::DrawGlyphRun),
            34 => Ok(Self::DrawVertexMesh),
            35 => Ok(Self::DrawPointBatch),
            36 => Ok(Self::DrawDotGrid),
            37 => Ok(Self::DrawDeviceDotGrid),
            38 => Ok(Self::DrawHintedGlyphs),
            _ => Err(ArchiveError::InvalidData),
        }
    }
}

/// Exact original ten texture sampling modes; mip policy remains independent.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(i32)]
pub enum ArchiveTextureSampling {
    /// Use linear texel filtering.
    #[default]
    Linear = 0,
    /// Select the nearest source texel.
    Nearest = 1,
    /// Use the selected cubic filter coefficients.
    Cubic = 2,
    /// Use linear texel and mip interpolation.
    LinearMipmap = 3,
    /// Use linear texel filtering at both scales and the nearest mip level.
    MagLinearMinLinearMipNearest = 4,
    /// Use linear magnification, nearest minification, and linear mip filtering.
    MagLinearMinNearestMipLinear = 5,
    /// Use linear magnification and nearest filtering for minification and mip levels.
    MagLinearMinNearestMipNearest = 6,
    /// Use nearest magnification and linear filtering for minification and mip levels.
    MagNearestMinLinearMipLinear = 7,
    /// Use nearest magnification, linear minification, and the nearest mip level.
    MagNearestMinLinearMipNearest = 8,
    /// Use nearest filtering at each scale and linear mip interpolation.
    MagNearestMinNearestMipLinear = 9,
}
impl TryFrom<i32> for ArchiveTextureSampling {
    type Error = ArchiveError;
    fn try_from(value: i32) -> Result<Self> {
        match value {
            0 => Ok(Self::Linear),
            1 => Ok(Self::Nearest),
            2 => Ok(Self::Cubic),
            3 => Ok(Self::LinearMipmap),
            4 => Ok(Self::MagLinearMinLinearMipNearest),
            5 => Ok(Self::MagLinearMinNearestMipLinear),
            6 => Ok(Self::MagLinearMinNearestMipNearest),
            7 => Ok(Self::MagNearestMinLinearMipLinear),
            8 => Ok(Self::MagNearestMinLinearMipNearest),
            9 => Ok(Self::MagNearestMinNearestMipLinear),
            _ => Err(ArchiveError::InvalidData),
        }
    }
}

/// Original raw retained command. Rectangles are x/y/width/height; the archive's
/// separate cull bounds are left/top/right/bottom. Public fields allow complete
/// source transport without silently dropping inactive metadata. Default values
/// match the zero-initialized original struct, including both zero matrices.
#[derive(Clone, Debug)]
pub struct ArchiveCommand {
    /// Original command tag selecting the relevant source fields.
    pub kind: ArchiveCommandKind,
    /// Original application hit-test identifier.
    pub hit_test_id: i32,
    /// Original rectangle as x, y, width, and height.
    pub rect: [f32; 4],
    /// Optional original fill or material brush.
    pub brush: Option<Arc<ArchiveBrush>>,
    /// Optional original pen and dash inventory.
    pub pen: Option<Arc<ArchivePen>>,
    /// Optional original retained path.
    pub path: Option<Arc<ArchivePath>>,
    /// Original text string when the command owns text.
    pub text: Option<String>,
    /// Selected original font generation.
    pub font: Option<ManagedFont>,
    /// Original font size or command-specific scalar occupying this slot.
    pub font_size: f32,
    /// First source point or text placement.
    pub position: [f32; 2],
    /// Original bold style selection.
    pub is_bold: bool,
    /// Original italic style selection.
    pub is_italic: bool,
    /// Original two-component font transform values.
    pub font_transform: [f32; 2],
    /// Whether the command selects its original font transform.
    pub has_font_transform: bool,
    /// Original rotation carried by the command.
    pub rotation: f32,
    /// Original text coverage mode.
    pub text_rendering_mode: TextRenderingMode,
    /// Original text outline hinting mode.
    pub text_hinting_mode: TextHintingMode,
    /// Whether the source selects its vector glyph rendering path.
    pub use_vector_glyph_rendering: bool,
    /// Original texture source rectangle.
    pub src_rect: [f32; 4],
    /// Optional ordered texture patch inventory.
    pub texture_patches: Option<Arc<[ArchiveTexturePatch]>>,
    /// Original texture sampling selector.
    pub texture_sampling_mode: ArchiveTextureSampling,
    /// Original maximum anisotropy selector.
    pub texture_max_anisotropy: u8,
    /// Original two cubic filter coefficients.
    pub texture_cubic_coefficients: [f32; 2],
    /// Whether explicit cubic filter coefficients were supplied.
    pub has_texture_cubic_coefficients: bool,
    /// Whether the original command requests aliased edge coverage.
    pub is_edge_aliased: bool,
    /// Whether pen thickness belongs to the command's local coordinate frame.
    pub is_pen_thickness_local: bool,
    /// Original path sample grid size.
    pub path_sample_grid: u32,
    /// Original path coverage gamma.
    pub path_coverage_gamma: f32,
    /// Second source point or curve control.
    pub position2: [f32; 2],
    /// Third source point or curve control.
    pub position3: [f32; 2],
    /// Fourth source point.
    pub position4: [f32; 2],
    /// Original horizontal radius.
    pub radius_x: f32,
    /// Original vertical radius.
    pub radius_y: f32,
    /// Original rounded rectangle corner radius.
    pub corner_radius: f32,
    /// Original inline polyline or spline points.
    pub polyline_points: Option<Arc<[[f32; 2]]>>,
    /// Whether the original source contour is closed.
    pub is_closed: bool,
    /// Original inline spline knot sequence.
    pub spline_knots: Option<Arc<[f64]>>,
    /// Original inline spline weight sequence.
    pub spline_weights: Option<Arc<[f64]>>,
    /// Original spline degree.
    pub spline_degree: i32,
    /// First local 3D endpoint.
    pub position3d1: [f32; 3],
    /// Second local 3D endpoint.
    pub position3d2: [f32; 3],
    /// Original inline 3D edge inventory.
    pub edges3d: Option<Arc<[[[f32; 3]; 2]]>>,
    /// Original command transform.
    pub transform: Matrix4,
    /// Original inline packed GPU point storage.
    pub gpu_points: Option<Arc<[f32]>>,
    /// Original count associated with the packed GPU points.
    pub gpu_points_count: i32,
    /// Whether the source selects GPU coordinate transforms.
    pub use_gpu_transforms: bool,
    /// Original camera view matrix.
    pub camera_view: Matrix4,
    /// Original two-axis source scale parameters.
    pub scale: [f32; 2],
    /// Original two-axis source translation parameters.
    pub translate: [f32; 2],
    /// Starting index in the picture's shared point buffer.
    pub point_buffer_offset: i32,
    /// Number of entries in the picture's shared point range.
    pub point_buffer_count: i32,
    /// Starting index in the picture's shared double buffer.
    pub double_buffer_offset: i32,
    /// Number of entries in the picture's shared double range.
    pub double_buffer_count: i32,
    /// Starting index in the picture's shared 3D line buffer.
    pub line3d_buffer_offset: i32,
    /// Number of entries in the picture's shared 3D line range.
    pub line3d_buffer_count: i32,
    /// Starting index of weights in the picture's shared double buffer.
    pub weight_buffer_offset: i32,
    /// Number of entries in the picture's shared weight range.
    pub weight_buffer_count: i32,
    /// Starting index in the picture's shared float buffer.
    pub float_buffer_offset: i32,
    /// Number of entries in the picture's shared float range.
    pub float_buffer_count: i32,
    /// Original nested picture when present.
    pub picture: Option<Arc<ArchivePicture>>,
    /// Original already-positioned glyph indices in drawing order.
    pub glyph_indices: Option<Arc<[u16]>>,
    /// Original glyph positions corresponding to the indexed occurrences.
    pub glyph_positions: Option<Arc<[[f32; 2]]>>,
    /// Optional original retained vertex mesh.
    pub vertex_mesh: Option<Arc<ArchiveVertexMesh>>,
    /// Original vertex color blending selection.
    pub vertex_color_blend_mode: VertexColorBlend,
    /// Original extension ID selecting the typed extension contract.
    pub extension_id: i32,
    /// Actual typed Line3D DataParam pen, selected before the portable pen field.
    /// Archive serialization rejects this source-only owner.
    pub line3d_pen: Option<Arc<crate::vector::Pen>>,
    /// Actual original source-only DataParam owner. The source archive wire rejects it.
    #[cfg(feature = "gpu")]
    pub backdrop_material: Option<Arc<crate::backdrop::BackdropMaterialParameters>>,
    /// Original source-only ShaderToy parameters for extension 11.
    #[cfg(feature = "gpu")]
    pub shader_toy: Option<Arc<crate::shader_toy::ShaderToyDraw>>,
    /// Original integer parameter interpreted by the selected command or extension.
    pub int_param: i32,
    /// Original floating parameter interpreted by the selected command or extension.
    pub float_param: f32,
    /// Whether the original source prefers glyph atlas rendering.
    pub prefer_glyph_atlas: bool,
    /// Whether the source selects logical glyph atlas resolution.
    pub use_logical_glyph_atlas_resolution: bool,
    /// Original coverage transfer for glyph rendering.
    pub glyph_coverage_transfer: GlyphCoverageTransfer,
}
impl Default for ArchiveCommand {
    fn default() -> Self {
        Self {
            kind: Default::default(),
            hit_test_id: Default::default(),
            rect: Default::default(),
            brush: Default::default(),
            pen: Default::default(),
            path: Default::default(),
            text: Default::default(),
            font: Default::default(),
            font_size: Default::default(),
            position: Default::default(),
            is_bold: Default::default(),
            is_italic: Default::default(),
            font_transform: Default::default(),
            has_font_transform: Default::default(),
            rotation: Default::default(),
            text_rendering_mode: Default::default(),
            text_hinting_mode: Default::default(),
            use_vector_glyph_rendering: Default::default(),
            src_rect: Default::default(),
            texture_patches: Default::default(),
            texture_sampling_mode: Default::default(),
            texture_max_anisotropy: Default::default(),
            texture_cubic_coefficients: Default::default(),
            has_texture_cubic_coefficients: Default::default(),
            is_edge_aliased: Default::default(),
            is_pen_thickness_local: Default::default(),
            path_sample_grid: Default::default(),
            path_coverage_gamma: Default::default(),
            position2: Default::default(),
            position3: Default::default(),
            position4: Default::default(),
            radius_x: Default::default(),
            radius_y: Default::default(),
            corner_radius: Default::default(),
            polyline_points: Default::default(),
            is_closed: Default::default(),
            spline_knots: Default::default(),
            spline_weights: Default::default(),
            spline_degree: Default::default(),
            position3d1: Default::default(),
            position3d2: Default::default(),
            edges3d: Default::default(),
            transform: Matrix4([[0.0; 4]; 4]),
            gpu_points: Default::default(),
            gpu_points_count: Default::default(),
            use_gpu_transforms: Default::default(),
            camera_view: Matrix4([[0.0; 4]; 4]),
            scale: Default::default(),
            translate: Default::default(),
            point_buffer_offset: Default::default(),
            point_buffer_count: Default::default(),
            double_buffer_offset: Default::default(),
            double_buffer_count: Default::default(),
            line3d_buffer_offset: Default::default(),
            line3d_buffer_count: Default::default(),
            weight_buffer_offset: Default::default(),
            weight_buffer_count: Default::default(),
            float_buffer_offset: Default::default(),
            float_buffer_count: Default::default(),
            picture: Default::default(),
            glyph_indices: Default::default(),
            glyph_positions: Default::default(),
            vertex_mesh: Default::default(),
            vertex_color_blend_mode: VertexColorBlend::Clear,
            extension_id: Default::default(),
            line3d_pen: None,
            #[cfg(feature = "gpu")]
            backdrop_material: None,
            #[cfg(feature = "gpu")]
            shader_toy: None,
            int_param: Default::default(),
            float_param: Default::default(),
            prefer_glyph_atlas: Default::default(),
            use_logical_glyph_atlas_resolution: Default::default(),
            glyph_coverage_transfer: Default::default(),
        }
    }
}
impl ArchiveCommand {
    fn validate_version(&self, version: i32) -> Result<()> {
        if version < 9 && self.text_hinting_mode == TextHintingMode::IntegerPixel {
            return Err(ArchiveError::Unsupported);
        }
        let transfer = self.glyph_coverage_transfer.encoding();
        if transfer != 0
            && (self.kind != ArchiveCommandKind::DrawGlyphRun
                || self.text_rendering_mode != TextRenderingMode::Grayscale)
        {
            return Err(ArchiveError::InvalidData);
        }
        if version < 10 && transfer != 0 {
            return Err(ArchiveError::Unsupported);
        }
        Ok(())
    }
    #[cfg_attr(
        all(target_arch = "wasm32", feature = "gpu"),
        expect(
            clippy::arc_with_non_send_sync,
            reason = "preserve the public Arc picture generation field in the archive command"
        )
    )]
    pub(super) fn read(reader: &mut Reader<'_>, level: u32) -> Result<Self> {
        let command = Self {
            kind: ArchiveCommandKind::try_from(reader.read::<i32>()?)?,
            hit_test_id: reader.read()?,
            rect: reader.read()?,
            brush: read_brush(reader)?.map(Arc::new),
            pen: read_pen(reader)?.map(Arc::new),
            path: read_path(reader, level)?.map(Arc::new),
            text: reader.string()?,
            font: read_font(reader)?,
            font_size: reader.read()?,
            position: reader.read()?,
            is_bold: reader.read()?,
            is_italic: reader.read()?,
            font_transform: reader.read()?,
            has_font_transform: reader.read()?,
            rotation: reader.read()?,
            text_rendering_mode: match reader.enumeration(2)? {
                0 => TextRenderingMode::Grayscale,
                1 => TextRenderingMode::Aliased,
                _ => TextRenderingMode::ClearType,
            },
            text_hinting_mode: match reader.enumeration(3)? {
                0 => TextHintingMode::Auto,
                1 => TextHintingMode::Fixed,
                2 => TextHintingMode::Animated,
                _ => TextHintingMode::IntegerPixel,
            },
            use_vector_glyph_rendering: reader.read()?,
            src_rect: reader.read()?,
            texture_patches: read_texture_patches(reader)?.map(Arc::from),
            texture_sampling_mode: ArchiveTextureSampling::try_from(reader.read::<i32>()?)?,
            texture_max_anisotropy: reader.read()?,
            texture_cubic_coefficients: reader.read()?,
            has_texture_cubic_coefficients: reader.read()?,
            is_edge_aliased: reader.read()?,
            is_pen_thickness_local: reader.read()?,
            path_sample_grid: reader.read()?,
            path_coverage_gamma: reader.read()?,
            position2: reader.read()?,
            position3: reader.read()?,
            position4: reader.read()?,
            radius_x: reader.read()?,
            radius_y: reader.read()?,
            corner_radius: reader.read()?,
            polyline_points: reader.nullable_array()?.map(Arc::from),
            is_closed: reader.read()?,
            spline_knots: reader.nullable_array()?.map(Arc::from),
            spline_weights: reader.nullable_array()?.map(Arc::from),
            spline_degree: reader.read()?,
            position3d1: reader.read()?,
            position3d2: reader.read()?,
            edges3d: reader.nullable_array()?.map(Arc::from),
            transform: reader.read()?,
            gpu_points: reader.nullable_array()?.map(Arc::from),
            gpu_points_count: reader.read()?,
            use_gpu_transforms: reader.read()?,
            camera_view: reader.read()?,
            scale: reader.read()?,
            translate: reader.read()?,
            point_buffer_offset: reader.read()?,
            point_buffer_count: reader.read()?,
            double_buffer_offset: reader.read()?,
            double_buffer_count: reader.read()?,
            line3d_buffer_offset: reader.read()?,
            line3d_buffer_count: reader.read()?,
            weight_buffer_offset: reader.read()?,
            weight_buffer_count: reader.read()?,
            float_buffer_offset: reader.read()?,
            float_buffer_count: reader.read()?,
            picture: if reader.read::<bool>()? {
                Some(Arc::new(ArchivePicture::read(reader, level + 1)?))
            } else {
                None
            },
            glyph_indices: reader.nullable_array()?.map(Arc::from),
            glyph_positions: reader.nullable_array()?.map(Arc::from),
            vertex_mesh: read_vertex_mesh(reader)?.map(Arc::new),
            vertex_color_blend_mode: color_blend(reader)?,
            extension_id: reader.read()?,
            line3d_pen: None,
            #[cfg(feature = "gpu")]
            backdrop_material: None,
            #[cfg(feature = "gpu")]
            shader_toy: None,
            int_param: reader.read()?,
            float_param: reader.read()?,
            prefer_glyph_atlas: if reader.version >= 9 {
                reader.read()?
            } else {
                false
            },
            use_logical_glyph_atlas_resolution: if reader.version >= 9 {
                reader.read()?
            } else {
                false
            },
            glyph_coverage_transfer: if reader.version >= 10 {
                read_transfer(reader)?
            } else {
                GlyphCoverageTransfer::default()
            },
        };
        command.validate_version(reader.version)?;
        Ok(command)
    }
    pub(super) fn write(&self, writer: &mut Writer, level: u32) -> Result<()> {
        self.validate_version(writer.version)?;
        if self.line3d_pen.is_some() {
            return Err(ArchiveError::Unsupported);
        }
        #[cfg(feature = "gpu")]
        if self.backdrop_material.is_some() || self.shader_toy.is_some() {
            return Err(ArchiveError::Unsupported);
        }
        writer.write(self.kind as i32)?;
        writer.write(self.hit_test_id)?;
        writer.write(self.rect)?;
        write_brush(writer, self.brush.as_deref())?;
        write_pen(writer, self.pen.as_deref())?;
        write_path(writer, self.path.as_deref(), level)?;
        writer.string(self.text.as_deref())?;
        write_font(writer, self.font.as_ref())?;
        writer.write(self.font_size)?;
        writer.write(self.position)?;
        writer.write(self.is_bold)?;
        writer.write(self.is_italic)?;
        writer.write(self.font_transform)?;
        writer.write(self.has_font_transform)?;
        writer.write(self.rotation)?;
        writer.write(self.text_rendering_mode as i32)?;
        writer.write(self.text_hinting_mode as i32)?;
        writer.write(self.use_vector_glyph_rendering)?;
        writer.write(self.src_rect)?;
        write_texture_patches(writer, self.texture_patches.as_deref())?;
        writer.write(self.texture_sampling_mode as i32)?;
        writer.write(self.texture_max_anisotropy)?;
        writer.write(self.texture_cubic_coefficients)?;
        writer.write(self.has_texture_cubic_coefficients)?;
        writer.write(self.is_edge_aliased)?;
        writer.write(self.is_pen_thickness_local)?;
        writer.write(self.path_sample_grid)?;
        writer.write(self.path_coverage_gamma)?;
        writer.write(self.position2)?;
        writer.write(self.position3)?;
        writer.write(self.position4)?;
        writer.write(self.radius_x)?;
        writer.write(self.radius_y)?;
        writer.write(self.corner_radius)?;
        writer.nullable_array(self.polyline_points.as_deref())?;
        writer.write(self.is_closed)?;
        writer.nullable_array(self.spline_knots.as_deref())?;
        writer.nullable_array(self.spline_weights.as_deref())?;
        writer.write(self.spline_degree)?;
        writer.write(self.position3d1)?;
        writer.write(self.position3d2)?;
        writer.nullable_array(self.edges3d.as_deref())?;
        writer.write(self.transform)?;
        writer.nullable_array(self.gpu_points.as_deref())?;
        writer.write(self.gpu_points_count)?;
        writer.write(self.use_gpu_transforms)?;
        writer.write(self.camera_view)?;
        writer.write(self.scale)?;
        writer.write(self.translate)?;
        writer.write(self.point_buffer_offset)?;
        writer.write(self.point_buffer_count)?;
        writer.write(self.double_buffer_offset)?;
        writer.write(self.double_buffer_count)?;
        writer.write(self.line3d_buffer_offset)?;
        writer.write(self.line3d_buffer_count)?;
        writer.write(self.weight_buffer_offset)?;
        writer.write(self.weight_buffer_count)?;
        writer.write(self.float_buffer_offset)?;
        writer.write(self.float_buffer_count)?;
        writer.write(self.picture.is_some())?;
        if let Some(picture) = &self.picture {
            picture.write(writer, level + 1)?;
        }
        writer.nullable_array(self.glyph_indices.as_deref())?;
        writer.nullable_array(self.glyph_positions.as_deref())?;
        write_vertex_mesh(writer, self.vertex_mesh.as_deref())?;
        writer.write(self.vertex_color_blend_mode as i32)?;
        writer.write(self.extension_id)?;
        writer.write(self.int_param)?;
        writer.write(self.float_param)?;
        if writer.version >= 9 {
            writer.write(self.prefer_glyph_atlas)?;
        }
        if writer.version >= 9 {
            writer.write(self.use_logical_glyph_atlas_resolution)?;
        }
        if writer.version >= 10 {
            writer.write(self.glyph_coverage_transfer.encoding())?;
        }
        Ok(())
    }
}
fn read_transfer(reader: &mut Reader<'_>) -> Result<GlyphCoverageTransfer> {
    let value = reader.read::<u32>()?;
    match value {
        0 => Ok(GlyphCoverageTransfer::default()),
        1..=13 => Ok(GlyphCoverageTransfer::grayscale_contrast(
            (value - 1) as u8,
        )?),
        _ => Err(ArchiveError::InvalidData),
    }
}
fn read_font(reader: &mut Reader<'_>) -> Result<Option<ManagedFont>> {
    if !reader.read::<bool>()? {
        return Ok(None);
    }
    let bytes = reader.array::<u8>()?;
    // Original ReadFont creates a new TtfFont from bytes with default face zero;
    // selected TTC indices, variation settings and palettes are not wire fields.
    Ok(Some(ManagedFont::new(Arc::<[u8]>::from(bytes), 0)?))
}
fn write_font(writer: &mut Writer, font: Option<&ManagedFont>) -> Result<()> {
    writer.write(font.is_some())?;
    if let Some(font) = font {
        writer.array(font.source().data())?;
    }
    Ok(())
}
