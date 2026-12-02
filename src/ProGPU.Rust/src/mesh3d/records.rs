//! Exact original shader records; all padding is explicit and initialized.
use super::*;
use bytemuck::{Pod, Zeroable};
/// Vertex layout of the canonical solid and wireframe mesh shaders.
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
#[repr(C)]
pub struct GpuVertex3D {
    /// Position in local mesh coordinates.
    pub position: [f32; 3],
    /// Normal in local mesh coordinates.
    pub normal: [f32; 3],
    /// Source texture coordinates.
    pub texture_coordinate: [f32; 2],
}
/// Packed per-mesh material and transform record consumed by the canonical shaders.
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
#[repr(C)]
pub struct GpuMesh3DRecord {
    /// Original model transform rows.
    pub model_transform: [[f32; 4]; 4],
    /// Inverse-transposed model transform rows for normal mapping.
    pub normal_transform: [[f32; 4]; 4],
    /// Original straight material RGBA.
    pub color: [f32; 4],
    /// Viewport light direction in XYZ and its intensity in W.
    pub light_direction: [f32; 4],
    /// Viewport ambient color in RGB and its intensity in A.
    pub ambient_color: [f32; 4],
    /// Specular tint in RGB and shininess in A.
    pub specular_color: [f32; 4],
    /// Material ambient factor in RGB and self-illumination in A.
    pub material_ambient: [f32; 4],
    /// Product of the original mesh and receiving viewport opacity.
    pub opacity: f32,
    /// Source render-mode selector encoded as a float.
    pub render_mode: f32,
    /// Effective shading-mode selector encoded as a float.
    pub shading_mode: f32,
    /// Packed texel sampling and texture address modes.
    pub texture_sampling_mode: f32,
    /// Brightness, contrast, saturation, and grayscale, in that order.
    pub texture_effects0: [f32; 4],
    /// Sepia, inversion, blur sigma, and texture presence, in that order.
    pub texture_effects1: [f32; 4],
    /// Texture width, height, premultiplied-alpha flag, and luminance-to-alpha flag.
    pub texture_info: [f32; 4],
    /// Straight RGBA color matrix coefficients for red.
    pub color_matrix_red: [f32; 4],
    /// Straight RGBA color matrix coefficients for green.
    pub color_matrix_green: [f32; 4],
    /// Straight RGBA color matrix coefficients for blue.
    pub color_matrix_blue: [f32; 4],
    /// Straight RGBA color matrix coefficients for alpha.
    pub color_matrix_alpha: [f32; 4],
    /// Per-channel constant added after applying the color matrix.
    pub color_matrix_offset: [f32; 4],
    /// Color-matrix flag, YUV flag, clockwise quarter turns, and horizontal mirror flag.
    pub texture_flags: [f32; 4],
    /// Original luma and chroma range vector for planar conversion.
    pub yuv_range: [f32; 4],
    /// Planar conversion coefficients for the red channel.
    pub yuv_red: [f32; 4],
    /// Planar conversion coefficients for the green channel.
    pub yuv_green: [f32; 4],
    /// Planar conversion coefficients for the blue channel.
    pub yuv_blue: [f32; 4],
    /// Normalized source x, y, width, and height.
    pub texture_source_rect: [f32; 4],
    /// Starting index in the viewport's packed light array.
    pub light_offset: u32,
    /// Number of selected sources in the light array range.
    pub light_count: u32,
    /// Zero words reserved by the canonical storage layout.
    pub light_padding: [u32; 2],
    /// Linear start and end points or the original radial focal point.
    pub material_gradient_points: [f32; 4],
    /// Radial center XY followed by the two radii.
    pub material_gradient_ellipse: [f32; 4],
    /// First brush mapping row with translation and zero padding.
    pub material_brush_transform0: [f32; 4],
    /// Second brush mapping row with translation and zero padding.
    pub material_brush_transform1: [f32; 4],
    /// Brush kind, opacity, spread selection, and interpolation selection.
    pub material_brush_metadata: [f32; 4],
    /// Gradient stop offset, stop count, material target, and zero padding.
    pub material_stop_metadata: [f32; 4],
}
/// Packed original viewport light in shader storage layout.
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
#[repr(C)]
pub struct GpuLight3DRecord {
    /// Light kind followed by zero padding.
    pub metadata: [f32; 4],
    /// Original straight RGBA light color.
    pub color: [f32; 4],
    /// Light position XYZ and range in W.
    pub position_range: [f32; 4],
    /// Light direction XYZ and inner cone cosine in W.
    pub direction_inner_cos: [f32; 4],
    /// Constant, linear, and quadratic attenuation, followed by outer cone cosine.
    pub attenuation_outer_cos: [f32; 4],
}
/// Canonical 3D viewport uniform layout shared by face and feature-edge shaders.
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
#[repr(C)]
pub struct GpuMesh3DUniforms {
    /// Original projection matrix rows.
    pub projection: [[f32; 4]; 4],
    /// Original view matrix rows.
    pub view: [[f32; 4]; 4],
    /// World-space camera position derived from the source view matrix.
    pub camera_position: [f32; 3],
    /// Zero padding after the three-component camera position.
    pub padding: f32,
    /// Straight RGBA color for visible feature edges.
    pub visible_edge_color: [f32; 4],
    /// Straight RGBA color for occluded feature edges.
    pub occluded_edge_color: [f32; 4],
    /// Edge width, crease angle cosine, occluded dash length, and occluded gap length.
    pub edge_options0: [f32; 4],
    /// Display bits, physical viewport width and height, and edge extension length.
    pub edge_options1: [f32; 4],
    /// Edge jitter followed by zero padding.
    pub edge_options2: [f32; 4],
}
/// Packed feature edge and its original mesh record index.
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
#[repr(C)]
pub struct GpuMesh3DEdge {
    /// First endpoint in XYZ, with homogeneous W equal to one.
    pub start: [f32; 4],
    /// Second endpoint in XYZ, with homogeneous W equal to one.
    pub end: [f32; 4],
    /// First incident face normal in XYZ with zero W.
    pub first_face_normal: [f32; 4],
    /// Second incident face normal in XYZ with zero W.
    pub second_face_normal: [f32; 4],
    /// Index of the material and transform record for this edge's mesh.
    pub record_index: u32,
    /// Original edge topology selector.
    pub topology: u32,
    /// Zero words reserved by the edge storage layout.
    pub reserved: [u32; 2],
}
/// Gradient stop stored in the canonical mesh material stop buffer.
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
#[repr(C)]
pub struct MeshGradientStop {
    /// Original stop RGBA color.
    pub color: [f32; 4],
    /// Original gradient parameter at this stop.
    pub offset: f32,
    /// Zero padding to the next storage-aligned stop.
    pub padding: [f32; 3],
}
/// Complete immutable CPU candidate for one actual viewport material generation.
#[derive(Clone, Debug, Default)]
pub struct Mesh3DRecords {
    /// Packed original mesh material records in mesh order.
    pub records: Vec<GpuMesh3DRecord>,
    /// Record indices used by mesh draw instances.
    pub record_indices: Vec<u32>,
    /// Selected light records and any required empty-binding sentinel.
    pub lights: Vec<GpuLight3DRecord>,
    /// Shared gradient stop storage referenced by the material records.
    pub gradient_stops: Vec<MeshGradientStop>,
    /// Packed source feature edges in mesh and edge order.
    pub edges: Vec<GpuMesh3DEdge>,
}
impl Mesh3DViewport {
    /// Validate the complete material-state inventory and compile the canonical shader records.
    pub fn compile_records(
        &self,
        opacity: f32,
        materials: &[MeshMaterialState],
    ) -> Result<Mesh3DRecords, Error> {
        self.validate()?;
        if materials.len() != self.meshes.len() {
            return Err(Error::InvalidInput);
        }
        let mut result = Mesh3DRecords::default();
        result
            .records
            .try_reserve_exact(self.meshes.len())
            .map_err(|_| Error::Capacity)?;
        result
            .record_indices
            .try_reserve_exact(self.meshes.len())
            .map_err(|_| Error::Capacity)?;
        result
            .lights
            .try_reserve_exact(self.lights.len().max(1))
            .map_err(|_| Error::Capacity)?;
        for light in self.lights.iter() {
            result.lights.push(light.record()?);
        }
        if result.lights.is_empty() {
            result.lights.push(GpuLight3DRecord::default());
        }
        for (index, (mesh, state)) in self.meshes.iter().zip(materials).enumerate() {
            if state.size.contains(&0)
                || state.has_yuv && (!state.has_texture || mesh.yuv_conversion.is_none())
                || state.prepared_blur && (!state.has_texture || state.has_yuv)
            {
                return Err(Error::InvalidInput);
            }
            let mut record = material::record(self, mesh, *state, opacity);
            material::apply_brush(
                mesh.material_brush.as_deref(),
                mesh.material_brush_target,
                &mut record,
                &mut result.gradient_stops,
            )?;
            result.records.push(record);
            result.record_indices.push(index as u32);
            result
                .edges
                .try_reserve(mesh.edges.len())
                .map_err(|_| Error::Capacity)?;
            for edge in mesh.edges.iter() {
                result.edges.push(GpuMesh3DEdge {
                    start: extend(edge.start, 1.0),
                    end: extend(edge.end, 1.0),
                    first_face_normal: extend(edge.first_face_normal, 0.0),
                    second_face_normal: extend(edge.second_face_normal, 0.0),
                    record_index: index as u32,
                    topology: edge.topology as u32,
                    reserved: [0; 2],
                });
            }
        }
        if result.gradient_stops.is_empty() {
            result.gradient_stops.push(MeshGradientStop::default());
        }
        Ok(result)
    }
    /// Original independent perspective/view uniforms. Failed camera inversion
    /// retains source NaNs; normal matrices separately use identity on failure.
    pub fn uniforms(
        &self,
        projection: Matrix4,
        view: Matrix4,
        size: [u32; 2],
    ) -> Result<GpuMesh3DUniforms, Error> {
        self.edge_style.validate()?;
        let inverse = crate::image_filter::FilterTransform::new(view)
            .inverse_raw()
            .unwrap_or(Matrix4([[f32::NAN; 4]; 4]));
        let s = self.edge_style;
        Ok(GpuMesh3DUniforms {
            projection: projection.0,
            view: view.0,
            camera_position: [inverse.0[3][0], inverse.0[3][1], inverse.0[3][2]],
            padding: 0.0,
            visible_edge_color: s.visible_color,
            occluded_edge_color: s.occluded_color,
            edge_options0: [
                s.width,
                (s.crease_angle_degrees * std::f32::consts::PI / 180.0).cos(),
                s.occluded_dash_length,
                s.occluded_gap_length,
            ],
            edge_options1: [
                s.display.0 as f32,
                size[0] as f32,
                size[1] as f32,
                s.extension_length,
            ],
            edge_options2: [s.jitter_amount, 0.0, 0.0, 0.0],
        })
    }
}
pub(super) fn extend(v: [f32; 3], w: f32) -> [f32; 4] {
    [v[0], v[1], v[2], w]
}
