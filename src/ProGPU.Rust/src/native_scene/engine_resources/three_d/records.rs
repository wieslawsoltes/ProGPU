//! Exact storage records. Independent columns use SIMD; each source matrix
//! accumulator retains its original four ordered multiply/add operations.
use super::*;
use bytemuck::{Pod, Zeroable};
/// Original per-draw camera and physical viewport GPU record.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct NativeThreeDCamera {
    /// Original camera projection matrix.
    pub projection: [f32; 16],
    /// Original camera view matrix.
    pub view: [f32; 16],
    /// Original camera position in homogeneous coordinates.
    pub camera_position: [f32; 4],
    /// Actual target width, height, raster DPI and reserved word.
    pub viewport: [f32; 4],
    /// Original viewport X, Y, width and height in target-local pixels.
    pub viewport_rect: [f32; 4],
}
/// Native GPU line record and its selected camera and transform.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct NativeThreeDLine {
    /// First original line endpoint in homogeneous coordinates.
    pub start: [f32; 4],
    /// Second original line endpoint in homogeneous coordinates.
    pub end: [f32; 4],
    /// Original straight line color.
    pub color: [f32; 4],
    /// Original line width.
    pub thickness: f32,
    /// Source opacity applied to this line.
    pub opacity: f32,
    /// Index of the selected camera in the packed camera page.
    pub camera_index: u32,
    /// Original native line flags.
    pub flags: u32,
    /// Composed model transform for the original line.
    pub transform: [f32; 16],
}
/// Original packed native mesh draw, lighting and material record.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct NativeThreeDMesh {
    /// Original native mesh flags.
    pub flags: u32,
    /// Original primitive topology.
    pub topology: u32,
    /// Selected native mesh rendering mode.
    pub render_mode: u32,
    /// Index of the selected camera in the packed camera page.
    pub camera_index: u32,
    /// First mesh vertex in the packed vertex page.
    pub vertex_offset: u32,
    /// Number of source mesh vertices.
    pub vertex_count: u32,
    /// First mesh index in the packed index page.
    pub index_offset: u32,
    /// Number of selected mesh indices.
    pub index_count: u32,
    /// Composed original model transform.
    pub model_transform: [f32; 16],
    /// Original normal transform.
    pub normal_transform: [f32; 16],
    /// Original straight mesh color.
    pub color: [f32; 4],
    /// Original fallback light direction.
    pub light_direction: [f32; 4],
    /// Original ambient lighting color.
    pub ambient_color: [f32; 4],
    /// Original specular lighting color.
    pub specular_color: [f32; 4],
    /// Original material ambient color.
    pub material_ambient: [f32; 4],
    /// Composed source opacity for this mesh draw.
    pub opacity: f32,
    /// Original native shading mode.
    pub shading_mode: u32,
    /// Original material image resource selection.
    pub material_image_resource_index: u32,
    /// Packed original material factors.
    pub material_factors: u32,
    /// First light selected from the packed light inventory.
    pub light_offset: u32,
    /// Number of consecutive selected lights.
    pub light_count: u32,
    /// Reserved alignment word in the original mesh layout.
    pub reserved0: u32,
    /// Reserved alignment word in the original mesh layout.
    pub reserved1: u32,
}
/// Original packed native edge geometry and adjacency record.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct NativeThreeDEdge {
    /// First original edge endpoint in homogeneous coordinates.
    pub start: [f32; 4],
    /// Second original edge endpoint in homogeneous coordinates.
    pub end: [f32; 4],
    /// Normal of the first incident surface.
    pub first_normal: [f32; 4],
    /// Normal of the second incident surface.
    pub second_normal: [f32; 4],
    /// Index of the owning native mesh record.
    pub mesh_index: u32,
    /// Original edge topology selector.
    pub topology: u32,
    /// Reserved alignment word in the original edge layout.
    pub reserved0: u32,
    /// Reserved alignment word in the original edge layout.
    pub reserved1: u32,
}
const _: () = assert!(
    size_of::<NativeThreeDCamera>() == 176
        && size_of::<NativeThreeDLine>() == 128
        && size_of::<NativeThreeDMesh>() == 272
        && size_of::<NativeThreeDEdge>() == 80
);
pub(super) fn matrix(m: wire::Matrix4x4) -> [f32; 16] {
    [
        m.m11, m.m12, m.m13, m.m14, m.m21, m.m22, m.m23, m.m24, m.m31, m.m32, m.m33, m.m34, m.m41,
        m.m42, m.m43, m.m44,
    ]
}
pub(super) fn affine(m: wire::Affine2d) -> [f32; 16] {
    [
        m.m11, m.m12, 0.0, 0.0, m.m21, m.m22, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, m.m31, m.m32, 0.0, 1.0,
    ]
}
pub(super) fn multiply(a: [f32; 16], b: [f32; 16], path: NativeThreeDLoweringPath) -> [f32; 16] {
    if path == NativeThreeDLoweringPath::ScalarReference {
        let mut result = [0.0; 16];
        for row in 0..4 {
            for column in 0..4 {
                let mut value = 0.0;
                for inner in 0..4 {
                    value += a[row * 4 + inner] * b[inner * 4 + column];
                }
                result[row * 4 + column] = value;
            }
        }
        return result;
    }
    use wide::f32x4;
    let rows: [f32x4; 4] =
        std::array::from_fn(|i| f32x4::new(b[i * 4..i * 4 + 4].try_into().expect("matrix row")));
    let mut result = [0.0; 16];
    for row in 0..4 {
        let mut value = f32x4::ZERO;
        for inner in 0..4 {
            value = value + f32x4::splat(a[row * 4 + inner]) * rows[inner];
        }
        result[row * 4..row * 4 + 4].copy_from_slice(&value.to_array());
    }
    result
}
pub(super) fn point(p: wire::Point3d, w: f32) -> [f32; 4] {
    [p.x, p.y, p.z, w]
}
pub(super) fn color(c: wire::Color) -> [f32; 4] {
    [c.r, c.g, c.b, c.a]
}
pub(super) fn float4(c: wire::Float4) -> [f32; 4] {
    [c.x, c.y, c.z, c.w]
}
