//! Engineering-Grade 3D & CAD Viewport Pipeline for ProGPU.
//!
//! Provides byte-synchronized GPU descriptors, frustum/AABB math, MikkTSpace tangents,
//! split-normal-aware CAD feature edge extraction, zero-dependency glTF 2.0 / GLB loading,
//! and (with the `gpu` feature) a full `wgpu` 31 GPU-driven multi-pass renderer featuring
//! indirect/bindless instancing, glTF 2.0 PBR materials, compute frustum/Hi-Z/section
//! culling, analytic clipping planes with stencil-parity solid caps, Weighted Blended OIT,
//! and GPU wireframe/edge-highlight passes.

use bytemuck::{Pod, Zeroable};
use std::collections::HashMap;
use std::mem::size_of;

pub mod gltf;

#[cfg(feature = "gpu")]
pub mod gpu;

#[cfg(feature = "gpu")]
pub use gpu::{CadFrameReport, CadRenderOutput, CadViewport3DEngine};

/// Surface visualization mode for CAD, CAM, and scientific rendering.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum CadVisualizationMode {
    /// Physically based glTF 2.0 Metallic-Roughness + Clearcoat + analytical studio IBL.
    #[default]
    PbrRealistic = 0,
    /// Technical CAD shaded mode with enhanced studio specular response.
    CadShaded = 1,
    /// Warm-to-cool Gooch technical illustration shading.
    GoochTechnical = 2,
    /// Sculpting clay matcap diagnostic mode.
    MatcapClay = 3,
    /// Zebra reflection stripes for NURBS / G1-G2 surface continuity inspection.
    ZebraStripes = 4,
    /// Scientific scalar field colormap with GPU screen-space anti-aliased isolines.
    ScalarColormap = 5,
    /// Screen-space mean surface curvature diagnostic heatmap.
    CurvatureAnalysis = 6,
    /// CAM / injection-molding draft angle & undercut diagnostic analysis.
    DraftAngleAnalysis = 7,
    /// World-space surface normal visualization.
    NormalsDiagnostic = 8,
    /// Unlit flat albedo visualization.
    FlatUnlit = 9,
    /// Technical hidden-line background fill mode paired with feature edges.
    HiddenLine = 10,
}

/// Scientific colormap palette used by [`CadVisualizationMode::ScalarColormap`].
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum CadColormap {
    /// Perceptually uniform Viridis palette.
    #[default]
    Viridis = 0,
    /// High-contrast Plasma palette.
    Plasma = 1,
    /// Google Turbo rainbow-alternative palette.
    Turbo = 2,
    /// Diverging blue-to-red Coolwarm palette.
    Coolwarm = 3,
    /// Linear luminance grayscale palette.
    Grayscale = 4,
    /// Perceptually uniform Inferno palette for thermal/stress visualization.
    Inferno = 5,
}

/// glTF 2.0 material alpha handling mode.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(i32)]
pub enum CadAlphaMode {
    /// Fully opaque surface.
    #[default]
    Opaque = 0,
    /// Binary alpha-tested cutout using `alpha_cutoff`.
    Mask = 1,
    /// Translucent surface rendered via Weighted Blended OIT or alpha blending.
    Blend = 2,
}

/// GPU compute culling flags.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CadCullingMode(pub u32);

impl CadCullingMode {
    /// Disable GPU culling (all visible instances pass).
    pub const NONE: Self = Self(0);
    /// Enable 6-plane view frustum AABB culling.
    pub const FRUSTUM: Self = Self(1 << 0);
    /// Enable Hi-Z depth pyramid occlusion culling.
    pub const HIZ_OCCLUSION: Self = Self(1 << 1);
    /// Enable analytic section-plane half-space bounds culling.
    pub const SECTION_BOUNDS: Self = Self(1 << 2);
    /// Run a single-frame occluder depth prepass + Hi-Z build before main culling.
    pub const SINGLE_FRAME_DEPTH_PREPASS: Self = Self(1 << 3);
    /// Frustum + Hi-Z occlusion + section-plane culling.
    pub const ALL: Self = Self(Self::FRUSTUM.0 | Self::HIZ_OCCLUSION.0 | Self::SECTION_BOUNDS.0);

    /// Reports whether all bits in `flag` are set.
    pub const fn contains(self, flag: Self) -> bool {
        (self.0 & flag.0) == flag.0
    }
}

impl std::ops::BitOr for CadCullingMode {
    type Output = Self;
    fn bitor(self, rhs: Self) -> Self {
        Self(self.0 | rhs.0)
    }
}

/// Transparency rendering mode.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum CadTransparencyMode {
    /// Standard alpha-blended transparency pass.
    SortedAlpha = 0,
    /// Weighted Blended Order-Independent Transparency (McGuire & Bavoil 2013).
    #[default]
    WeightedBlendedOit = 1,
}

/// Per-plane analytic section/clipping flags.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CadSectionPlaneFlags(pub u32);

impl CadSectionPlaneFlags {
    /// Disabled clipping plane.
    pub const NONE: Self = Self(0);
    /// Plane actively clips fragments on its negative half-space.
    pub const ENABLED: Self = Self(1 << 0);
    /// Highlight anti-aliased section rim contours along the cut boundary.
    pub const RIM_HIGHLIGHT: Self = Self(1 << 1);
    /// Shade exposed back-faces with an analytical section cross-hatch pattern.
    pub const BACKFACE_HATCH: Self = Self(1 << 2);
    /// Invert which half-space is discarded.
    pub const INVERT_SIDE: Self = Self(1 << 3);
    /// Fill closed clipped solid interiors via a stencil-parity section cap pass.
    pub const STENCIL_CAP: Self = Self(1 << 4);
    /// Default section plane flags (enabled + rim highlight + backface hatch).
    pub const DEFAULT: Self =
        Self(Self::ENABLED.0 | Self::RIM_HIGHLIGHT.0 | Self::BACKFACE_HATCH.0);

    /// Reports whether all bits in `flag` are set.
    pub const fn contains(self, flag: Self) -> bool {
        (self.0 & flag.0) == flag.0
    }
}

impl std::ops::BitOr for CadSectionPlaneFlags {
    type Output = Self;
    fn bitor(self, rhs: Self) -> Self {
        Self(self.0 | rhs.0)
    }
}

/// Per-instance visibility, highlight, clipping, and culling flags.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CadInstanceFlags(pub u32);

impl CadInstanceFlags {
    /// No flags set (hidden).
    pub const NONE: Self = Self(0);
    /// Instance is eligible for culling and rendering.
    pub const VISIBLE: Self = Self(1 << 0);
    /// Instance is highlighted as selected.
    pub const SELECTED: Self = Self(1 << 1);
    /// Instance is highlighted as hovered.
    pub const HOVERED: Self = Self(1 << 2);
    /// Force wireframe overlay on this instance.
    pub const WIREFRAME_OVERLAY: Self = Self(1 << 3);
    /// Exempt this instance from analytic section-plane clipping.
    pub const CLIP_EXEMPT: Self = Self(1 << 4);
    /// Route this instance to the transparent / WBOIT pass.
    pub const TRANSPARENT_OIT: Self = Self(1 << 5);
    /// Mark this instance as an occluder for the single-frame Hi-Z depth prepass.
    pub const OCCLUDER: Self = Self(1 << 6);

    /// Reports whether all bits in `flag` are set.
    pub const fn contains(self, flag: Self) -> bool {
        (self.0 & flag.0) == flag.0
    }
}

impl std::ops::BitOr for CadInstanceFlags {
    type Output = Self;
    fn bitor(self, rhs: Self) -> Self {
        Self(self.0 | rhs.0)
    }
}

/// CAD feature edge display flags.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct CadEdgeDisplayFlags(pub u32);

impl CadEdgeDisplayFlags {
    /// No feature edges rendered.
    pub const NONE: Self = Self(0);
    /// Open boundary edges (1 incident triangle).
    pub const BOUNDARY: Self = Self(1 << 0);
    /// Sharp crease edges exceeding the configured dihedral crease threshold.
    pub const CREASE: Self = Self(1 << 1);
    /// View-dependent silhouette edges.
    pub const SILHOUETTE: Self = Self(1 << 2);
    /// Hidden/occluded dashed feature edges.
    pub const OCCLUDED: Self = Self(1 << 3);
    /// B-Rep sub-part seam edges.
    pub const SUB_PART_SEAM: Self = Self(1 << 4);
    /// Selection and hover highlight halo edges.
    pub const SELECTION_HIGHLIGHT: Self = Self(1 << 5);
    /// Standard engineering CAD edge set.
    pub const CAD_DEFAULT: Self = Self(
        Self::BOUNDARY.0
            | Self::CREASE.0
            | Self::SILHOUETTE.0
            | Self::SUB_PART_SEAM.0
            | Self::SELECTION_HIGHLIGHT.0,
    );

    /// Reports whether all bits in `flag` are set.
    pub const fn contains(self, flag: Self) -> bool {
        (self.0 & flag.0) == flag.0
    }
}

impl std::ops::BitOr for CadEdgeDisplayFlags {
    type Output = Self;
    fn bitor(self, rhs: Self) -> Self {
        Self(self.0 | rhs.0)
    }
}

/// Topological classification of an extracted CAD feature edge.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum CadFeatureEdgeTopology {
    /// Ordinary edge shared by two triangles in the same sub-part.
    #[default]
    Manifold = 0,
    /// Open edge incident to one triangle.
    Boundary = 1,
    /// Non-manifold edge incident to three or more triangles.
    NonManifold = 2,
    /// Manifold seam separating two distinct CAD B-Rep sub-part IDs.
    SubPartSeam = 3,
}

/// Light type supported by the CAD PBR lighting loop.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum CadLightKind {
    /// Uniform ambient light.
    Ambient = 0,
    /// Infinitely distant directional light.
    #[default]
    Directional = 1,
    /// Local omnidirectional point light.
    Point = 2,
    /// Local spotlight with inner/outer cone falloff.
    Spot = 3,
}

// -----------------------------------------------------------------------------
// Exact byte-synchronized GPU storage and uniform structures (matching WGSL & C#)
// -----------------------------------------------------------------------------

/// 80-byte CAD mega-buffer vertex layout matching `CadVertex` in WGSL and `GpuCadVertex` in C#.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadVertex {
    /// Local XYZ position + scientific scalar value in W.
    pub position_scalar: [f32; 4],
    /// Local unit normal XYZ + B-Rep sub-part ID (as float) in W.
    pub normal_subpart: [f32; 4],
    /// MikkTSpace orthogonalized tangent XYZ + bitangent handedness (+1/-1) in W.
    pub tangent: [f32; 4],
    /// Primary UV0 in XY and secondary UV1 in ZW.
    pub uv01: [f32; 4],
    /// Per-vertex linear RGBA color multiplier.
    pub color: [f32; 4],
}

/// 48-byte analytic clipping/section plane matching `CadClippingPlane` in WGSL.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadClippingPlane {
    /// Plane equation `(nx, ny, nz, d)` where `dot(n, p) + d >= 0` is kept.
    pub plane_equation: [f32; 4],
    /// RGBA cap/rim highlight color.
    pub cap_color: [f32; 4],
    /// `(hatch_scale, hatch_angle_rad, hatch_line_width, flags_as_f32)`.
    pub hatch_params: [f32; 4],
}

/// 1024-byte CAD viewport uniform block matching `CadViewportUniforms` in WGSL and C#.
#[derive(Clone, Copy, Debug, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadViewportUniforms {
    /// Camera projection matrix (row-vector layout matching WGSL column-major memory).
    pub projection: [[f32; 4]; 4],
    /// Camera view matrix.
    pub view: [[f32; 4]; 4],
    /// Combined `view * projection` matrix.
    pub view_projection: [[f32; 4]; 4],
    /// Inverse `view_projection` matrix.
    pub inverse_view_projection: [[f32; 4]; 4],
    /// World camera position XYZ + near plane distance in W.
    pub camera_position_near: [f32; 4],
    /// World camera forward direction XYZ + far plane distance in W.
    pub camera_forward_far: [f32; 4],
    /// `(width, height, 1/width, 1/height)`.
    pub viewport_params: [f32; 4],
    /// `(hiz_width, hiz_height, hiz_mip_count, hiz_depth_bias)`.
    pub hiz_params: [f32; 4],
    /// Total instance count dispatched to GPU compute culling.
    pub cull_instance_count: u32,
    /// Total mesh batch count.
    pub cull_batch_count: u32,
    /// Compute culling bitmask (`1=Frustum, 2=HiZ, 4=SectionBounds, 8=OccludersOnly`).
    pub cull_flags: u32,
    /// Active clipping plane count (`0..=8`).
    pub active_clip_plane_count: u32,
    /// Active [`CadVisualizationMode`] discriminant.
    pub visualization_mode: u32,
    /// Active [`CadColormap`] discriminant.
    pub colormap: u32,
    /// Active light count (`0..=16`).
    pub light_count: u32,
    /// Render flags (`1=ToneMapAces, 2=UseOit, 4=WireframeEnabled, 8=IsOrthographic`).
    pub render_flags: u32,
    /// Studio IBL upper sky RGB + `ibl_intensity` in W.
    pub ambient_and_env: [f32; 4],
    /// Studio IBL lower ground RGB + `exposure` in W.
    pub ground_and_exposure: [f32; 4],
    /// Wireframe RGBA color.
    pub wireframe_color: [f32; 4],
    /// `(line_width, depth_bias, opacity, highlight_width_mul)`.
    pub wireframe_params: [f32; 4],
    /// Visible feature edge RGBA color.
    pub edge_visible_color: [f32; 4],
    /// Occluded feature edge RGBA color.
    pub edge_occluded_color: [f32; 4],
    /// `(edge_width, cos_crease_angle, dash_length, gap_length)`.
    pub edge_options0: [f32; 4],
    /// `(edge_display_flags, extension_length, jitter_amount, highlight_width_mul)`.
    pub edge_options1: [f32; 4],
    /// `(isoline_count, isoline_width, zebra_freq, draft_min_angle_rad)`.
    pub scientific_params: [f32; 4],
    /// Draft pull direction XYZ + `oit_depth_weight_scale` in W.
    pub draft_pull_direction: [f32; 4],
    /// 6 inward-pointing normalized camera frustum planes.
    pub frustum_planes: [[f32; 4]; 6],
    /// 8 analytic world-space clipping/section planes.
    pub clip_planes: [GpuCadClippingPlane; 8],
    /// `(active_cap_plane_idx, cap_half_extent, section_rim_width, section_rim_intensity)`.
    pub section_cap_params: [f32; 4],
    /// `(scene_bounds_center.xyz, 0)`.
    pub section_cap_origin: [f32; 4],
}

impl Default for GpuCadViewportUniforms {
    fn default() -> Self {
        Self::zeroed()
    }
}

/// 192-byte bindless glTF 2.0 PBR material entry matching `CadPbrMaterial` in WGSL and C#.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadPbrMaterial {
    /// Linear base color factor RGBA.
    pub base_color_factor: [f32; 4],
    /// Emissive factor RGB + emissive strength in W.
    pub emissive_factor_strength: [f32; 4],
    /// `(metallic, roughness, normal_scale, occlusion_strength)`.
    pub pbr_params: [f32; 4],
    /// `(alpha_cutoff, ior, clearcoat_factor, clearcoat_roughness)`.
    pub extra_params: [f32; 4],
    /// `(base_color_layer, metallic_roughness_layer, normal_layer, occlusion_layer)` (`-1` = none).
    pub texture_layers0: [i32; 4],
    /// `(emissive_layer, alpha_mode, material_flags, packed_tex_coord_sets)`.
    pub texture_layers1: [i32; 4],
    /// Base color UV `(offset.x, offset.y, scale.x, scale.y)`.
    pub base_color_uv_transform: [f32; 4],
    /// Metallic-roughness UV `(offset.x, offset.y, scale.x, scale.y)`.
    pub mr_uv_transform: [f32; 4],
    /// Normal UV `(offset.x, offset.y, scale.x, scale.y)`.
    pub normal_uv_transform: [f32; 4],
    /// Occlusion UV `(offset.x, offset.y, scale.x, scale.y)`.
    pub occlusion_uv_transform: [f32; 4],
    /// Emissive UV `(offset.x, offset.y, scale.x, scale.y)`.
    pub emissive_uv_transform: [f32; 4],
    /// `(base_rot, mr_rot, normal_rot, emissive_rot)` in radians.
    pub uv_rotations: [f32; 4],
}

/// 80-byte CAD light entry matching `CadLight` in WGSL.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadLight {
    /// `(kind, intensity, physical_falloff, 0)`.
    pub metadata: [f32; 4],
    /// Light linear RGB color.
    pub color: [f32; 4],
    /// Light world position XYZ + max range in W.
    pub position_range: [f32; 4],
    /// Light ray travel direction XYZ + inner cone cosine in W.
    pub direction_inner_cos: [f32; 4],
    /// `(const_atten, linear_atten, quad_atten, outer_cone_cos)`.
    pub attenuation_outer_cos: [f32; 4],
}

/// 64-byte mesh batch metadata entry matching `CadMeshBatch` in WGSL and C#.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadMeshBatch {
    /// First index in the mega index buffer.
    pub first_index: u32,
    /// Index count in the mega index buffer.
    pub index_count: u32,
    /// Signed base vertex offset in the mega vertex buffer.
    pub base_vertex: i32,
    /// First feature edge index in the mega edge buffer.
    pub edge_offset: u32,
    /// Feature edge count in the mega edge buffer.
    pub edge_count: u32,
    /// Starting slot inside `visibleInstanceIds`.
    pub first_visible_slot: u32,
    /// Allocated visible instance slot capacity for this batch.
    pub instance_capacity: u32,
    /// Batch flags (`1=TransparentOit, 2=DoubleSided, 4=HasEdges, 8=CastSectionCap`).
    pub flags: u32,
    /// Local AABB minimum XYZ + bounding radius in W.
    pub local_bounds_min: [f32; 4],
    /// Local AABB maximum XYZ.
    pub local_bounds_max: [f32; 4],
}

/// 224-byte per-instance GPU descriptor matching `CadInstance` in WGSL and C#.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadInstance {
    /// Model-to-world transform matrix.
    pub model_transform: [[f32; 4]; 4],
    /// Inverse-transpose normal matrix.
    pub normal_transform: [[f32; 4]; 4],
    /// World-space bounding sphere center XYZ + radius in W.
    pub world_bounds_center_radius: [f32; 4],
    /// World-space AABB half-extents XYZ + `1.0` in W.
    pub world_bounds_extent: [f32; 4],
    /// Instance RGBA tint multiplier.
    pub tint_color: [f32; 4],
    /// Selection/hover highlight RGBA color.
    pub highlight_color: [f32; 4],
    /// Compiled mesh batch index.
    pub mesh_batch_index: u32,
    /// Bindless PBR material index.
    pub material_index: u32,
    /// [`CadInstanceFlags`] bitmask.
    pub flags: u32,
    /// Object ID for picking / sub-part distinction.
    pub object_id: u32,
    /// 8-bit clipping plane bitmask (bit `i` enables clipping by plane `i`).
    pub clip_plane_mask: u32,
    /// Lower bound of vertex scalar field normalization.
    pub scalar_min: f32,
    /// Upper bound of vertex scalar field normalization.
    pub scalar_max: f32,
    /// Selection/hover highlight intensity multiplier.
    pub highlight_intensity: f32,
}

/// 80-byte CAD feature edge entry matching `CadFeatureEdge` in WGSL.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadFeatureEdge {
    /// Edge start endpoint in local mesh space.
    pub start_pos: [f32; 4],
    /// Edge end endpoint in local mesh space.
    pub end_pos: [f32; 4],
    /// First incident face unit normal in local space.
    pub first_normal: [f32; 4],
    /// Second incident face unit normal in local space (zero for boundary edges).
    pub second_normal: [f32; 4],
    /// [`CadFeatureEdgeTopology`] discriminant.
    pub topology: u32,
    /// Primary B-Rep sub-part ID.
    pub sub_part_id: u32,
    /// Padding.
    pub _pad0: u32,
    /// Padding.
    pub _pad1: u32,
}

/// 20-byte WebGPU `DrawIndexedIndirect` command layout.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadDrawIndexedIndirect {
    /// Number of indices to draw per instance.
    pub index_count: u32,
    /// Number of visible instances atomically incremented by compute culling.
    pub instance_count: u32,
    /// Starting index in the mega index buffer.
    pub first_index: u32,
    /// Signed base vertex offset in the mega vertex buffer.
    pub base_vertex: i32,
    /// Always `0` for WebGPU Core portability (batch slot offset passed via dynamic uniform).
    pub first_instance: u32,
}

/// 16-byte WebGPU `DrawIndirect` command layout.
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadDrawIndirect {
    /// Number of vertices to emit per instance.
    pub vertex_count: u32,
    /// Number of visible instances.
    pub instance_count: u32,
    /// Always `0`.
    pub first_vertex: u32,
    /// Always `0`.
    pub first_instance: u32,
}

/// 256-byte dynamic uniform slot supplying per-batch offsets without `INDIRECT_FIRST_INSTANCE`.
#[derive(Clone, Copy, Debug, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadBatchDrawInfoAligned {
    /// Batch index.
    pub batch_index: u32,
    /// Starting slot inside `visibleInstanceIds`.
    pub first_visible_slot: u32,
    /// Starting index in the mega index buffer.
    pub first_index: u32,
    /// Signed base vertex offset.
    pub base_vertex: i32,
    /// Starting edge index in the mega feature-edge buffer.
    pub edge_offset: u32,
    /// Vertices emitted per CAD feature edge (`6` normal, `18` jittered).
    pub edge_verts_per_edge: u32,
    /// Reserved.
    pub pad0: u32,
    /// Reserved.
    pub pad1: u32,
    /// Alignment padding to WebGPU `minUniformBufferOffsetAlignment = 256`.
    pub _padding: [[u32; 4]; 14],
}

impl Default for GpuCadBatchDrawInfoAligned {
    fn default() -> Self {
        Self::zeroed()
    }
}

/// 32-byte GPU compute culling telemetry counters matching `CadCullStats` in WGSL.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadCullStats {
    /// Total instances inspected by the compute shader.
    pub total_instances: u32,
    /// Instances culled by the 6-plane camera frustum test.
    pub frustum_culled: u32,
    /// Instances culled by the Hi-Z depth pyramid occlusion test.
    pub occlusion_culled: u32,
    /// Instances culled completely outside an active section plane.
    pub section_culled: u32,
    /// Instances skipped because `CadInstanceFlags::VISIBLE` was not set.
    pub hidden_culled: u32,
    /// Surviving opaque instances appended to indirect draw commands.
    pub visible_opaque: u32,
    /// Surviving transparent / WBOIT instances appended to indirect draw commands.
    pub visible_transparent: u32,
    /// Surviving feature-edge instances appended to edge indirect draw commands.
    pub visible_edge_instances: u32,
}

/// 32-byte Hi-Z compute dispatch parameters (padded to 256 bytes for dynamic uniform indexing).
#[derive(Clone, Copy, Debug, PartialEq, Pod, Zeroable)]
#[repr(C)]
pub struct GpuCadHiZLevelParamsAligned {
    /// Source width in texels.
    pub src_width: u32,
    /// Source height in texels.
    pub src_height: u32,
    /// Destination mip width in texels.
    pub dst_width: u32,
    /// Destination mip height in texels.
    pub dst_height: u32,
    /// MSAA sample count when copying depth (1 or 4).
    pub sample_count: u32,
    /// Reserved.
    pub _pad0: u32,
    /// Reserved.
    pub _pad1: u32,
    /// Reserved.
    pub _pad2: u32,
    /// Alignment padding to 256 bytes.
    pub _align_pad: [[u32; 4]; 14],
}

impl Default for GpuCadHiZLevelParamsAligned {
    fn default() -> Self {
        Self::zeroed()
    }
}

// Compile-time GPU struct size verification against WGSL and C# Cad3DTypes.cs
const _: () = assert!(size_of::<GpuCadVertex>() == 80);
const _: () = assert!(size_of::<GpuCadClippingPlane>() == 48);
const _: () = assert!(size_of::<GpuCadViewportUniforms>() == 1024);
const _: () = assert!(size_of::<GpuCadPbrMaterial>() == 192);
const _: () = assert!(size_of::<GpuCadLight>() == 80);
const _: () = assert!(size_of::<GpuCadMeshBatch>() == 64);
const _: () = assert!(size_of::<GpuCadInstance>() == 224);
const _: () = assert!(size_of::<GpuCadFeatureEdge>() == 80);
const _: () = assert!(size_of::<GpuCadDrawIndexedIndirect>() == 20);
const _: () = assert!(size_of::<GpuCadDrawIndirect>() == 16);
const _: () = assert!(size_of::<GpuCadBatchDrawInfoAligned>() == 256);
const _: () = assert!(size_of::<GpuCadCullStats>() == 32);
const _: () = assert!(size_of::<GpuCadHiZLevelParamsAligned>() == 256);

// -----------------------------------------------------------------------------
// High-level Rust scene descriptors
// -----------------------------------------------------------------------------

/// Analytic world-space clipping / section plane descriptor.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CadClippingPlane {
    /// Unit normal pointing into the kept half-space.
    pub normal: [f32; 3],
    /// Signed plane offset `d` such that `dot(normal, p) + d >= 0` is kept.
    pub distance: f32,
    /// Section cap and rim highlight RGBA color.
    pub cap_color: [f32; 4],
    /// Procedural hatch frequency scale.
    pub hatch_scale: f32,
    /// Procedural hatch rotation angle in degrees.
    pub hatch_angle_degrees: f32,
    /// Procedural hatch stripe width in `[0.02, 0.9]`.
    pub hatch_line_width: f32,
    /// Active section plane behavior flags.
    pub flags: CadSectionPlaneFlags,
}

impl CadClippingPlane {
    /// Constructs a section plane passing through `point` keeping the `kept_normal` half-space.
    pub fn from_point_and_normal(
        point: [f32; 3],
        kept_normal: [f32; 3],
        cap_color: [f32; 4],
        flags: CadSectionPlaneFlags,
    ) -> Self {
        let n = normalize3(kept_normal, [0.0, 1.0, 0.0]);
        let d = -(n[0] * point[0] + n[1] * point[1] + n[2] * point[2]);
        Self {
            normal: n,
            distance: d,
            cap_color,
            hatch_scale: 8.0,
            hatch_angle_degrees: 45.0,
            hatch_line_width: 0.18,
            flags,
        }
    }

    /// Converts this descriptor into the 48-byte GPU layout.
    pub fn to_gpu(&self) -> GpuCadClippingPlane {
        let n = normalize3(self.normal, [0.0, 1.0, 0.0]);
        GpuCadClippingPlane {
            plane_equation: [n[0], n[1], n[2], self.distance],
            cap_color: self.cap_color,
            hatch_params: [
                self.hatch_scale.clamp(0.1, 512.0),
                self.hatch_angle_degrees.to_radians(),
                self.hatch_line_width.clamp(0.02, 0.9),
                self.flags.0 as f32,
            ],
        }
    }
}

/// GPU barycentric wireframe overlay configuration.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CadWireframeStyle {
    /// Whether the GPU wireframe pass is active.
    pub enabled: bool,
    /// Wireframe RGBA color.
    pub color: [f32; 4],
    /// Wireframe stroke width in pixels.
    pub line_width: f32,
    /// Clip-space depth bias preventing z-fighting with shaded triangles.
    pub depth_bias: f32,
    /// Wireframe opacity multiplier.
    pub opacity: f32,
    /// Line width multiplier on selected/hovered instances.
    pub highlight_width_multiplier: f32,
}

impl Default for CadWireframeStyle {
    fn default() -> Self {
        Self {
            enabled: false,
            color: [0.86, 0.90, 0.96, 0.85],
            line_width: 1.25,
            depth_bias: 0.00045,
            opacity: 0.85,
            highlight_width_multiplier: 1.75,
        }
    }
}

/// GPU CAD feature edge and highlight halo configuration.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CadEdgeHighlightStyle {
    /// Edge display flags.
    pub display: CadEdgeDisplayFlags,
    /// Visible feature edge RGBA color.
    pub visible_color: [f32; 4],
    /// Occluded dashed feature edge RGBA color.
    pub occluded_color: [f32; 4],
    /// Edge width in pixels.
    pub width: f32,
    /// Dihedral crease threshold in degrees.
    pub crease_angle_degrees: f32,
    /// Occluded dash length in pixels.
    pub occluded_dash_length: f32,
    /// Occluded gap length in pixels.
    pub occluded_gap_length: f32,
    /// Endpoint extension in pixels.
    pub extension_length: f32,
    /// Stylistic jitter in pixels.
    pub jitter_amount: f32,
    /// Selection highlight width multiplier.
    pub highlight_width_multiplier: f32,
    /// Render selection highlight halos through occluding geometry.
    pub highlight_xray: bool,
}

impl Default for CadEdgeHighlightStyle {
    fn default() -> Self {
        Self {
            display: CadEdgeDisplayFlags::NONE,
            visible_color: [0.07, 0.08, 0.10, 0.95],
            occluded_color: [0.45, 0.52, 0.62, 0.55],
            width: 1.5,
            crease_angle_degrees: 30.0,
            occluded_dash_length: 6.0,
            occluded_gap_length: 4.0,
            extension_length: 0.0,
            jitter_amount: 0.0,
            highlight_width_multiplier: 2.25,
            highlight_xray: true,
        }
    }
}

/// Scientific visualization, CAM draft, PBR IBL, and OIT parameters.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CadScientificOptions {
    /// Colormap palette.
    pub colormap: CadColormap,
    /// Isoline contour count across `[0, 1]`.
    pub isoline_count: f32,
    /// Isoline stroke width in pixels.
    pub isoline_width: f32,
    /// Zebra reflection stripe frequency.
    pub zebra_stripe_frequency: f32,
    /// CAM mold/tool pull direction.
    pub draft_pull_direction: [f32; 3],
    /// Minimum acceptable draft angle in degrees.
    pub draft_minimum_angle_degrees: f32,
    /// WBOIT depth weighting steepness.
    pub oit_depth_weight_scale: f32,
    /// Enable ACES filmic tone mapping.
    pub tonemap_aces: bool,
    /// Linear exposure scale.
    pub exposure: f32,
    /// Analytical studio IBL intensity.
    pub ibl_intensity: f32,
    /// Studio IBL sky color.
    pub sky_color: [f32; 3],
    /// Studio IBL ground color.
    pub ground_color: [f32; 3],
    /// Analytic section rim contour width in pixels.
    pub section_rim_width: f32,
    /// Analytic section rim highlight intensity.
    pub section_rim_intensity: f32,
    /// Conservative depth bias for Hi-Z occlusion tests.
    pub hiz_depth_bias: f32,
}

impl Default for CadScientificOptions {
    fn default() -> Self {
        Self {
            colormap: CadColormap::Viridis,
            isoline_count: 12.0,
            isoline_width: 1.25,
            zebra_stripe_frequency: 14.0,
            draft_pull_direction: [0.0, 1.0, 0.0],
            draft_minimum_angle_degrees: 2.0,
            oit_depth_weight_scale: 5.0,
            tonemap_aces: true,
            exposure: 1.0,
            ibl_intensity: 0.55,
            sky_color: [0.76, 0.84, 0.96],
            ground_color: [0.24, 0.25, 0.28],
            section_rim_width: 1.75,
            section_rim_intensity: 0.9,
            hiz_depth_bias: 0.0005,
        }
    }
}

/// UV transform matching `KHR_texture_transform`.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CadTextureUvTransform {
    /// UV translation offset.
    pub offset: [f32; 2],
    /// UV scale factor.
    pub scale: [f32; 2],
    /// UV rotation in radians.
    pub rotation: f32,
    /// UV channel index (0 or 1).
    pub tex_coord: u32,
}

impl Default for CadTextureUvTransform {
    fn default() -> Self {
        Self {
            offset: [0.0, 0.0],
            scale: [1.0, 1.0],
            rotation: 0.0,
            tex_coord: 0,
        }
    }
}

/// CPU RGBA8 texture image uploaded into the bindless `texture_2d_array<f32>` pool.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct CadTextureImage {
    /// Straight RGBA8 pixel bytes (`width * height * 4`).
    pub rgba: Vec<u8>,
    /// Image width in pixels.
    pub width: u32,
    /// Image height in pixels.
    pub height: u32,
    /// Whether the image is encoded in sRGB color space.
    pub is_srgb: bool,
}

/// glTF 2.0 Metallic-Roughness + Clearcoat + IOR PBR material descriptor.
#[derive(Clone, Debug, PartialEq)]
pub struct CadPbrMaterial {
    /// Linear base color factor RGBA.
    pub base_color_factor: [f32; 4],
    /// Metallic factor in `[0, 1]`.
    pub metallic_factor: f32,
    /// Perceptual roughness factor in `[0.04, 1]`.
    pub roughness_factor: f32,
    /// Normal map perturbation scale.
    pub normal_scale: f32,
    /// Ambient occlusion strength in `[0, 1]`.
    pub occlusion_strength: f32,
    /// Emissive color RGB.
    pub emissive_factor: [f32; 3],
    /// HDR emissive multiplier (`KHR_materials_emissive_strength`).
    pub emissive_strength: f32,
    /// Alpha mode.
    pub alpha_mode: CadAlphaMode,
    /// Alpha cutoff threshold when `alpha_mode == CadAlphaMode::Mask`.
    pub alpha_cutoff: f32,
    /// Disable back-face culling for thin shells.
    pub double_sided: bool,
    /// Dielectric index of refraction (`KHR_materials_ior`).
    pub ior: f32,
    /// Clearcoat layer strength (`KHR_materials_clearcoat`).
    pub clearcoat_factor: f32,
    /// Clearcoat perceptual roughness.
    pub clearcoat_roughness: f32,
    /// Dielectric optical transmission factor in `[0, 1]` (`KHR_materials_transmission`).
    pub transmission_factor: f32,
    /// Unlit flag (`KHR_materials_unlit`).
    pub unlit: bool,
    /// Optional index into [`CadViewportScene::textures`] for base color map.
    pub base_color_texture: Option<usize>,
    /// Base color UV transform.
    pub base_color_uv: CadTextureUvTransform,
    /// Optional index into [`CadViewportScene::textures`] for metallic-roughness map.
    pub metallic_roughness_texture: Option<usize>,
    /// Metallic-roughness UV transform.
    pub metallic_roughness_uv: CadTextureUvTransform,
    /// Optional index into [`CadViewportScene::textures`] for tangent-space normal map.
    pub normal_texture: Option<usize>,
    /// Normal map UV transform.
    pub normal_uv: CadTextureUvTransform,
    /// Optional index into [`CadViewportScene::textures`] for ambient occlusion map.
    pub occlusion_texture: Option<usize>,
    /// Occlusion UV transform.
    pub occlusion_uv: CadTextureUvTransform,
    /// Optional index into [`CadViewportScene::textures`] for emissive map.
    pub emissive_texture: Option<usize>,
    /// Emissive UV transform.
    pub emissive_uv: CadTextureUvTransform,
}

impl Default for CadPbrMaterial {
    fn default() -> Self {
        Self {
            base_color_factor: [1.0, 1.0, 1.0, 1.0],
            metallic_factor: 0.0,
            roughness_factor: 0.5,
            normal_scale: 1.0,
            occlusion_strength: 1.0,
            emissive_factor: [0.0, 0.0, 0.0],
            emissive_strength: 1.0,
            alpha_mode: CadAlphaMode::Opaque,
            alpha_cutoff: 0.5,
            double_sided: false,
            ior: 1.5,
            clearcoat_factor: 0.0,
            clearcoat_roughness: 0.1,
            transmission_factor: 0.0,
            unlit: false,
            base_color_texture: None,
            base_color_uv: CadTextureUvTransform::default(),
            metallic_roughness_texture: None,
            metallic_roughness_uv: CadTextureUvTransform::default(),
            normal_texture: None,
            normal_uv: CadTextureUvTransform::default(),
            occlusion_texture: None,
            occlusion_uv: CadTextureUvTransform::default(),
            emissive_texture: None,
            emissive_uv: CadTextureUvTransform::default(),
        }
    }
}

impl CadPbrMaterial {
    /// Returns `true` when this material requires transparent / WBOIT rendering.
    pub fn is_transparent(&self) -> bool {
        self.alpha_mode == CadAlphaMode::Blend
            || self.base_color_factor[3] < 0.999
            || self.transmission_factor > 0.001
    }
}

/// Indexed CAD mesh ready for mega-buffer packing.
#[derive(Clone, Debug, Default)]
pub struct CadMeshData {
    /// Packed 80-byte CAD vertices.
    pub vertices: Vec<GpuCadVertex>,
    /// Triangle indices.
    pub indices: Vec<u32>,
    /// Extracted topological CAD feature edges.
    pub feature_edges: Vec<GpuCadFeatureEdge>,
    /// Local AABB minimum.
    pub local_bounds_min: [f32; 3],
    /// Local AABB maximum.
    pub local_bounds_max: [f32; 3],
    /// Local bounding sphere radius.
    pub local_bounding_radius: f32,
    /// Disable backface culling for this mesh batch.
    pub double_sided: bool,
    /// Whether this mesh participates in stencil-parity solid section capping.
    pub cast_section_cap: bool,
}

/// High-level instance referencing a mesh batch and PBR material.
#[derive(Clone, Debug)]
pub struct CadInstanceData {
    /// Index into [`CadViewportScene::meshes`].
    pub mesh_index: usize,
    /// Index into [`CadViewportScene::materials`].
    pub material_index: usize,
    /// Row-vector model-to-world transform matrix.
    pub model: [[f32; 4]; 4],
    /// Per-instance RGBA tint multiplier.
    pub tint_color: [f32; 4],
    /// Selection/hover highlight RGB color.
    pub highlight_color: [f32; 3],
    /// Selection/hover highlight intensity.
    pub highlight_intensity: f32,
    /// Per-instance flags.
    pub flags: CadInstanceFlags,
    /// Object ID.
    pub object_id: u32,
    /// 8-bit clipping plane bitmask.
    pub clip_plane_mask: u32,
    /// Lower bound of vertex scalar field normalization.
    pub scalar_min: f32,
    /// Upper bound of vertex scalar field normalization.
    pub scalar_max: f32,
}

impl CadInstanceData {
    /// Creates a visible default instance for `(mesh_index, material_index, model)`.
    pub fn new(mesh_index: usize, material_index: usize, model: [[f32; 4]; 4]) -> Self {
        Self {
            mesh_index,
            material_index,
            model,
            tint_color: [1.0, 1.0, 1.0, 1.0],
            highlight_color: [0.18, 0.72, 1.0],
            highlight_intensity: 1.0,
            flags: CadInstanceFlags::VISIBLE,
            object_id: 0,
            clip_plane_mask: 0xFF,
            scalar_min: 0.0,
            scalar_max: 1.0,
        }
    }
}

/// High-level light entry.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct CadLightData {
    /// Light kind.
    pub kind: CadLightKind,
    /// Linear RGBA color.
    pub color: [f32; 4],
    /// Intensity multiplier.
    pub intensity: f32,
    /// Use physical inverse-square attenuation.
    pub physical_falloff: bool,
    /// World position (point/spot lights).
    pub position: [f32; 3],
    /// World ray travel direction (directional/spot lights).
    pub direction: [f32; 3],
    /// Effective attenuation range.
    pub range: f32,
    /// Constant attenuation term.
    pub constant_attenuation: f32,
    /// Linear attenuation term.
    pub linear_attenuation: f32,
    /// Quadratic attenuation term.
    pub quadratic_attenuation: f32,
    /// Spot inner cone cosine.
    pub inner_cone_cosine: f32,
    /// Spot outer cone cosine.
    pub outer_cone_cosine: f32,
}

impl CadLightData {
    /// Converts this light into its 80-byte GPU structure.
    pub fn to_gpu(&self) -> GpuCadLight {
        let dir = normalize3(self.direction, [0.0, 0.0, -1.0]);
        GpuCadLight {
            metadata: [
                self.kind as u32 as f32,
                self.intensity,
                if self.physical_falloff { 1.0 } else { 0.0 },
                0.0,
            ],
            color: self.color,
            position_range: [
                self.position[0],
                self.position[1],
                self.position[2],
                if self.range > 0.0 {
                    self.range
                } else {
                    f32::MAX
                },
            ],
            direction_inner_cos: [dir[0], dir[1], dir[2], self.inner_cone_cosine],
            attenuation_outer_cos: [
                self.constant_attenuation,
                self.linear_attenuation,
                self.quadratic_attenuation,
                self.outer_cone_cosine,
            ],
        }
    }
}

/// Complete Engineering CAD 3D scene submission payload.
#[derive(Clone, Debug)]
pub struct CadViewportScene {
    /// Target width in pixels.
    pub width: u32,
    /// Target height in pixels.
    pub height: u32,
    /// MSAA sample count (`1` for single-sample or `4` for 4× MSAA with resolve).
    pub sample_count: u32,
    /// Projection matrix (WebGPU `[0, 1]` depth, row-vector layout).
    pub projection: [[f32; 4]; 4],
    /// View matrix (row-vector layout).
    pub view: [[f32; 4]; 4],
    /// Whether the active camera is orthographic.
    pub is_orthographic: bool,
    /// Camera near plane distance.
    pub near_plane: f32,
    /// Camera far plane distance.
    pub far_plane: f32,
    /// Background clear RGBA color.
    pub clear_color: [f32; 4],
    /// Surface visualization mode.
    pub visualization_mode: CadVisualizationMode,
    /// GPU compute culling flags.
    pub culling_mode: CadCullingMode,
    /// Transparency handling mode.
    pub transparency_mode: CadTransparencyMode,
    /// GPU barycentric wireframe style.
    pub wireframe_style: CadWireframeStyle,
    /// GPU CAD feature edge style.
    pub edge_highlight_style: CadEdgeHighlightStyle,
    /// Scientific / PBR / IBL options.
    pub scientific_options: CadScientificOptions,
    /// Unique meshes packed into the mega vertex/index/edge buffers.
    pub meshes: Vec<CadMeshData>,
    /// Bindless PBR materials.
    pub materials: Vec<CadPbrMaterial>,
    /// Bindless RGBA8 texture images referenced by materials.
    pub textures: Vec<CadTextureImage>,
    /// Per-instance occurrences dispatched to GPU compute culling.
    pub instances: Vec<CadInstanceData>,
    /// Scene lights (up to 16).
    pub lights: Vec<CadLightData>,
    /// Analytic clipping/section planes (up to 8).
    pub clipping_planes: Vec<CadClippingPlane>,
}

impl Default for CadViewportScene {
    fn default() -> Self {
        Self {
            width: 256,
            height: 256,
            sample_count: 1,
            projection: mat4_perspective_rh(45.0_f32.to_radians(), 1.0, 0.1, 1000.0),
            view: mat4_look_at([0.0, 0.0, 5.0], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
            is_orthographic: false,
            near_plane: 0.1,
            far_plane: 1000.0,
            clear_color: [0.055, 0.062, 0.075, 1.0],
            visualization_mode: CadVisualizationMode::PbrRealistic,
            culling_mode: CadCullingMode::ALL,
            transparency_mode: CadTransparencyMode::WeightedBlendedOit,
            wireframe_style: CadWireframeStyle::default(),
            edge_highlight_style: CadEdgeHighlightStyle::default(),
            scientific_options: CadScientificOptions::default(),
            meshes: Vec::new(),
            materials: Vec::new(),
            textures: Vec::new(),
            instances: Vec::new(),
            lights: Vec::new(),
            clipping_planes: Vec::new(),
        }
    }
}

// -----------------------------------------------------------------------------
// Row-vector 4x4 matrix math (synchronized with System.Numerics.Matrix4x4 & WGSL)
// -----------------------------------------------------------------------------

/// Returns the 4×4 identity matrix.
pub const fn mat4_identity() -> [[f32; 4]; 4] {
    [
        [1.0, 0.0, 0.0, 0.0],
        [0.0, 1.0, 0.0, 0.0],
        [0.0, 0.0, 1.0, 0.0],
        [0.0, 0.0, 0.0, 1.0],
    ]
}

/// Returns a row-vector translation matrix.
pub const fn mat4_translation(x: f32, y: f32, z: f32) -> [[f32; 4]; 4] {
    [
        [1.0, 0.0, 0.0, 0.0],
        [0.0, 1.0, 0.0, 0.0],
        [0.0, 0.0, 1.0, 0.0],
        [x, y, z, 1.0],
    ]
}

/// Returns a row-vector scale matrix.
pub const fn mat4_scale(x: f32, y: f32, z: f32) -> [[f32; 4]; 4] {
    [
        [x, 0.0, 0.0, 0.0],
        [0.0, y, 0.0, 0.0],
        [0.0, 0.0, z, 0.0],
        [0.0, 0.0, 0.0, 1.0],
    ]
}

/// Multiplies two row-vector 4×4 matrices (`a * b`).
pub fn mat4_mul(a: [[f32; 4]; 4], b: [[f32; 4]; 4]) -> [[f32; 4]; 4] {
    let mut out = [[0.0_f32; 4]; 4];
    for r in 0..4 {
        for c in 0..4 {
            out[r][c] =
                a[r][0] * b[0][c] + a[r][1] * b[1][c] + a[r][2] * b[2][c] + a[r][3] * b[3][c];
        }
    }
    out
}

/// Transposes a 4×4 matrix.
pub fn mat4_transpose(m: [[f32; 4]; 4]) -> [[f32; 4]; 4] {
    [
        [m[0][0], m[1][0], m[2][0], m[3][0]],
        [m[0][1], m[1][1], m[2][1], m[3][1]],
        [m[0][2], m[1][2], m[2][2], m[3][2]],
        [m[0][3], m[1][3], m[2][3], m[3][3]],
    ]
}

/// Inverts a 4×4 matrix, returning `None` if singular.
pub fn mat4_invert(m: [[f32; 4]; 4]) -> Option<[[f32; 4]; 4]> {
    let a = [
        m[0][0], m[0][1], m[0][2], m[0][3], m[1][0], m[1][1], m[1][2], m[1][3], m[2][0], m[2][1],
        m[2][2], m[2][3], m[3][0], m[3][1], m[3][2], m[3][3],
    ];
    let mut inv = [0.0_f32; 16];

    inv[0] = a[5] * a[10] * a[15] - a[5] * a[11] * a[14] - a[9] * a[6] * a[15]
        + a[9] * a[7] * a[14]
        + a[13] * a[6] * a[11]
        - a[13] * a[7] * a[10];
    inv[4] = -a[4] * a[10] * a[15] + a[4] * a[11] * a[14] + a[8] * a[6] * a[15]
        - a[8] * a[7] * a[14]
        - a[12] * a[6] * a[11]
        + a[12] * a[7] * a[10];
    inv[8] = a[4] * a[9] * a[15] - a[4] * a[11] * a[13] - a[8] * a[5] * a[15]
        + a[8] * a[7] * a[13]
        + a[12] * a[5] * a[11]
        - a[12] * a[7] * a[9];
    inv[12] = -a[4] * a[9] * a[14] + a[4] * a[10] * a[13] + a[8] * a[5] * a[14]
        - a[8] * a[6] * a[13]
        - a[12] * a[5] * a[10]
        + a[12] * a[6] * a[9];
    inv[1] = -a[1] * a[10] * a[15] + a[1] * a[11] * a[14] + a[9] * a[2] * a[15]
        - a[9] * a[3] * a[14]
        - a[13] * a[2] * a[11]
        + a[13] * a[3] * a[10];
    inv[5] = a[0] * a[10] * a[15] - a[0] * a[11] * a[14] - a[8] * a[2] * a[15]
        + a[8] * a[3] * a[14]
        + a[12] * a[2] * a[11]
        - a[12] * a[3] * a[10];
    inv[9] = -a[0] * a[9] * a[15] + a[0] * a[11] * a[13] + a[8] * a[1] * a[15]
        - a[8] * a[3] * a[13]
        - a[12] * a[1] * a[11]
        + a[12] * a[3] * a[9];
    inv[13] = a[0] * a[9] * a[14] - a[0] * a[10] * a[13] - a[8] * a[1] * a[14]
        + a[8] * a[2] * a[13]
        + a[12] * a[1] * a[10]
        - a[12] * a[2] * a[9];
    inv[2] = a[1] * a[6] * a[15] - a[1] * a[7] * a[14] - a[5] * a[2] * a[15]
        + a[5] * a[3] * a[14]
        + a[13] * a[2] * a[7]
        - a[13] * a[3] * a[6];
    inv[6] = -a[0] * a[6] * a[15] + a[0] * a[7] * a[14] + a[4] * a[2] * a[15]
        - a[4] * a[3] * a[14]
        - a[12] * a[2] * a[7]
        + a[12] * a[3] * a[6];
    inv[10] = a[0] * a[5] * a[15] - a[0] * a[7] * a[13] - a[4] * a[1] * a[15]
        + a[4] * a[3] * a[13]
        + a[12] * a[1] * a[7]
        - a[12] * a[3] * a[5];
    inv[14] = -a[0] * a[5] * a[14] + a[0] * a[6] * a[13] + a[4] * a[1] * a[14]
        - a[4] * a[2] * a[13]
        - a[12] * a[1] * a[6]
        + a[12] * a[2] * a[5];
    inv[3] = -a[1] * a[6] * a[11] + a[1] * a[7] * a[10] + a[5] * a[2] * a[11]
        - a[5] * a[3] * a[10]
        - a[9] * a[2] * a[7]
        + a[9] * a[3] * a[6];
    inv[7] = a[0] * a[6] * a[11] - a[0] * a[7] * a[10] - a[4] * a[2] * a[11]
        + a[4] * a[3] * a[10]
        + a[8] * a[2] * a[7]
        - a[8] * a[3] * a[6];
    inv[11] = -a[0] * a[5] * a[11] + a[0] * a[7] * a[9] + a[4] * a[1] * a[11]
        - a[4] * a[3] * a[9]
        - a[8] * a[1] * a[7]
        + a[8] * a[3] * a[5];
    inv[15] = a[0] * a[5] * a[10] - a[0] * a[6] * a[9] - a[4] * a[1] * a[10]
        + a[4] * a[2] * a[9]
        + a[8] * a[1] * a[6]
        - a[8] * a[2] * a[5];

    let det = a[0] * inv[0] + a[1] * inv[4] + a[2] * inv[8] + a[3] * inv[12];
    if det.abs() < 1e-12 {
        return None;
    }
    let inv_det = 1.0 / det;
    Some([
        [
            inv[0] * inv_det,
            inv[1] * inv_det,
            inv[2] * inv_det,
            inv[3] * inv_det,
        ],
        [
            inv[4] * inv_det,
            inv[5] * inv_det,
            inv[6] * inv_det,
            inv[7] * inv_det,
        ],
        [
            inv[8] * inv_det,
            inv[9] * inv_det,
            inv[10] * inv_det,
            inv[11] * inv_det,
        ],
        [
            inv[12] * inv_det,
            inv[13] * inv_det,
            inv[14] * inv_det,
            inv[15] * inv_det,
        ],
    ])
}

/// Builds a right-handed row-vector look-at view matrix matching `System.Numerics.Matrix4x4.CreateLookAt`.
pub fn mat4_look_at(eye: [f32; 3], target: [f32; 3], up: [f32; 3]) -> [[f32; 4]; 4] {
    let z = normalize3(
        [eye[0] - target[0], eye[1] - target[1], eye[2] - target[2]],
        [0.0, 0.0, 1.0],
    );
    let x = normalize3(cross3(up, z), [1.0, 0.0, 0.0]);
    let y = cross3(z, x);
    [
        [x[0], y[0], z[0], 0.0],
        [x[1], y[1], z[1], 0.0],
        [x[2], y[2], z[2], 0.0],
        [-dot3(x, eye), -dot3(y, eye), -dot3(z, eye), 1.0],
    ]
}

/// Builds a right-handed row-vector WebGPU `[0, 1]` perspective projection matrix matching
/// `System.Numerics.Matrix4x4.CreatePerspectiveFieldOfView`.
pub fn mat4_perspective_rh(fov_y_radians: f32, aspect: f32, near: f32, far: f32) -> [[f32; 4]; 4] {
    let y_scale = 1.0 / (fov_y_radians * 0.5).tan();
    let x_scale = y_scale / aspect.max(1e-5);
    let range = far / (near - far);
    [
        [x_scale, 0.0, 0.0, 0.0],
        [0.0, y_scale, 0.0, 0.0],
        [0.0, 0.0, range, -1.0],
        [0.0, 0.0, near * range, 0.0],
    ]
}

/// Builds a row-vector rotation matrix from a unit quaternion `[x, y, z, w]`.
pub fn mat4_from_quaternion(q: [f32; 4]) -> [[f32; 4]; 4] {
    let len = (q[0] * q[0] + q[1] * q[1] + q[2] * q[2] + q[3] * q[3]).sqrt();
    let [x, y, z, w] = if len > 1e-8 {
        [q[0] / len, q[1] / len, q[2] / len, q[3] / len]
    } else {
        [0.0, 0.0, 0.0, 1.0]
    };
    let xx = x * x;
    let yy = y * y;
    let zz = z * z;
    let xy = x * y;
    let xz = x * z;
    let yz = y * z;
    let wx = w * x;
    let wy = w * y;
    let wz = w * z;
    [
        [1.0 - 2.0 * (yy + zz), 2.0 * (xy + wz), 2.0 * (xz - wy), 0.0],
        [2.0 * (xy - wz), 1.0 - 2.0 * (xx + zz), 2.0 * (yz + wx), 0.0],
        [2.0 * (xz + wy), 2.0 * (yz - wx), 1.0 - 2.0 * (xx + yy), 0.0],
        [0.0, 0.0, 0.0, 1.0],
    ]
}

// -----------------------------------------------------------------------------
// Geometry Processing: Frustum Planes, Arvo AABB, Normals, Tangents, Feature Edges
// -----------------------------------------------------------------------------

/// Extracts 6 normalized inward-pointing camera frustum planes from a WebGPU `[0, 1]`
/// row-vector `view_projection` matrix (`Left, Right, Bottom, Top, Near, Far`).
pub fn extract_frustum_planes(vp: [[f32; 4]; 4]) -> [[f32; 4]; 6] {
    let col = |c: usize| [vp[0][c], vp[1][c], vp[2][c], vp[3][c]];
    let c0 = col(0);
    let c1 = col(1);
    let c2 = col(2);
    let c3 = col(3);

    let add = |a: [f32; 4], b: [f32; 4]| [a[0] + b[0], a[1] + b[1], a[2] + b[2], a[3] + b[3]];
    let sub = |a: [f32; 4], b: [f32; 4]| [a[0] - b[0], a[1] - b[1], a[2] - b[2], a[3] - b[3]];
    let norm = |p: [f32; 4]| {
        let l = (p[0] * p[0] + p[1] * p[1] + p[2] * p[2]).sqrt();
        if l > 1e-8 {
            [p[0] / l, p[1] / l, p[2] / l, p[3] / l]
        } else {
            p
        }
    };

    [
        norm(add(c3, c0)), // Left:   x + w >= 0
        norm(sub(c3, c0)), // Right:  w - x >= 0
        norm(add(c3, c1)), // Bottom: y + w >= 0
        norm(sub(c3, c1)), // Top:    w - y >= 0
        norm(c2),          // Near:   z >= 0 (WebGPU NDC [0, 1])
        norm(sub(c3, c2)), // Far:    w - z >= 0
    ]
}

/// Transforms a local axis-aligned bounding box into world space via Arvo's exact method.
pub fn transform_aabb(
    local_min: [f32; 3],
    local_max: [f32; 3],
    model: [[f32; 4]; 4],
) -> ([f32; 3], [f32; 3]) {
    let mut w_min = [model[3][0], model[3][1], model[3][2]];
    let mut w_max = w_min;

    for col in 0..3 {
        for row in 0..3 {
            let e = model[row][col] * local_min[row];
            let f = model[row][col] * local_max[row];
            if e < f {
                w_min[col] += e;
                w_max[col] += f;
            } else {
                w_min[col] += f;
                w_max[col] += e;
            }
        }
    }
    (w_min, w_max)
}

/// Computes smooth area-weighted vertex normals for an indexed triangle mesh.
pub fn compute_smooth_normals(positions: &[[f32; 3]], indices: &[u32]) -> Vec<[f32; 3]> {
    let mut accum = vec![[0.0_f32; 3]; positions.len()];
    for tri in indices.as_chunks::<3>().0 {
        let (i0, i1, i2) = (tri[0] as usize, tri[1] as usize, tri[2] as usize);
        if i0 >= positions.len() || i1 >= positions.len() || i2 >= positions.len() {
            continue;
        }
        let e1 = sub3(positions[i1], positions[i0]);
        let e2 = sub3(positions[i2], positions[i0]);
        let n = cross3(e1, e2);
        for idx in [i0, i1, i2] {
            accum[idx][0] += n[0];
            accum[idx][1] += n[1];
            accum[idx][2] += n[2];
        }
    }
    accum
        .into_iter()
        .map(|n| normalize3(n, [0.0, 1.0, 0.0]))
        .collect()
}

/// Computes MikkTSpace-compatible orthogonalized vertex tangents with handedness in W.
pub fn compute_tangents(
    positions: &[[f32; 3]],
    normals: &[[f32; 3]],
    uvs: &[[f32; 2]],
    indices: &[u32],
) -> Vec<[f32; 4]> {
    let n_verts = positions.len();
    if n_verts == 0 {
        return Vec::new();
    }
    if uvs.len() != n_verts {
        return (0..n_verts)
            .map(|i| {
                let n = normals.get(i).copied().unwrap_or([0.0, 1.0, 0.0]);
                let axis = if n[1].abs() < 0.99 {
                    [0.0, 1.0, 0.0]
                } else {
                    [1.0, 0.0, 0.0]
                };
                let t = normalize3(cross3(axis, n), [1.0, 0.0, 0.0]);
                [t[0], t[1], t[2], 1.0]
            })
            .collect();
    }

    let mut tan1 = vec![[0.0_f32; 3]; n_verts];
    let mut tan2 = vec![[0.0_f32; 3]; n_verts];

    for tri in indices.as_chunks::<3>().0 {
        let (i0, i1, i2) = (tri[0] as usize, tri[1] as usize, tri[2] as usize);
        if i0 >= n_verts || i1 >= n_verts || i2 >= n_verts {
            continue;
        }
        let e1 = sub3(positions[i1], positions[i0]);
        let e2 = sub3(positions[i2], positions[i0]);
        let du1 = uvs[i1][0] - uvs[i0][0];
        let dv1 = uvs[i1][1] - uvs[i0][1];
        let du2 = uvs[i2][0] - uvs[i0][0];
        let dv2 = uvs[i2][1] - uvs[i0][1];
        let denom = du1 * dv2 - du2 * dv1;
        if denom.abs() < 1e-8 {
            continue;
        }
        let r = 1.0 / denom;
        let sdir = [
            (e1[0] * dv2 - e2[0] * dv1) * r,
            (e1[1] * dv2 - e2[1] * dv1) * r,
            (e1[2] * dv2 - e2[2] * dv1) * r,
        ];
        let tdir = [
            (e2[0] * du1 - e1[0] * du2) * r,
            (e2[1] * du1 - e1[1] * du2) * r,
            (e2[2] * du1 - e1[2] * du2) * r,
        ];
        for idx in [i0, i1, i2] {
            for k in 0..3 {
                tan1[idx][k] += sdir[k];
                tan2[idx][k] += tdir[k];
            }
        }
    }

    (0..n_verts)
        .map(|i| {
            let n = normalize3(
                normals.get(i).copied().unwrap_or([0.0, 1.0, 0.0]),
                [0.0, 1.0, 0.0],
            );
            let t = tan1[i];
            let ndott = dot3(n, t);
            let mut ortho = [
                t[0] - n[0] * ndott,
                t[1] - n[1] * ndott,
                t[2] - n[2] * ndott,
            ];
            if dot3(ortho, ortho) <= 1e-8 {
                let axis = if n[1].abs() < 0.99 {
                    [0.0, 1.0, 0.0]
                } else {
                    [1.0, 0.0, 0.0]
                };
                ortho = cross3(axis, n);
            }
            ortho = normalize3(ortho, [1.0, 0.0, 0.0]);
            let handedness = if dot3(cross3(n, ortho), tan2[i]) < 0.0 {
                -1.0
            } else {
                1.0
            };
            [ortho[0], ortho[1], ortho[2], handedness]
        })
        .collect()
}

/// Extracts split-normal-aware CAD feature edges with topological adjacency classification
/// (`Boundary`, `Manifold`, `SubPartSeam`, `NonManifold`).
pub fn extract_feature_edges(
    positions: &[[f32; 3]],
    indices: &[u32],
    sub_part_ids: &[u32],
) -> Vec<GpuCadFeatureEdge> {
    if positions.is_empty() || indices.len() < 3 {
        return Vec::new();
    }

    #[derive(Clone, Copy, PartialEq, Eq, PartialOrd, Ord, Hash)]
    struct QPoint(i64, i64, i64);

    struct EdgeAcc {
        start: [f32; 3],
        end: [f32; 3],
        n0: [f32; 3],
        n1: [f32; 3],
        sp0: u32,
        sp1: u32,
        count: u32,
    }

    let qpts: Vec<QPoint> = positions
        .iter()
        .map(|p| {
            QPoint(
                (p[0] * 10_000.0).round() as i64,
                (p[1] * 10_000.0).round() as i64,
                (p[2] * 10_000.0).round() as i64,
            )
        })
        .collect();

    let mut edges: HashMap<(QPoint, QPoint), EdgeAcc> = HashMap::with_capacity(indices.len());

    let mut add = |a: usize, b: usize, face_n: [f32; 3], sp: u32| {
        let ka = qpts[a];
        let kb = qpts[b];
        if ka == kb {
            return;
        }
        let key = if ka <= kb { (ka, kb) } else { (kb, ka) };
        edges
            .entry(key)
            .and_modify(|e| {
                if e.count == 1 {
                    e.n1 = face_n;
                    e.sp1 = sp;
                }
                e.count += 1;
            })
            .or_insert(EdgeAcc {
                start: positions[a],
                end: positions[b],
                n0: face_n,
                n1: [0.0; 3],
                sp0: sp,
                sp1: sp,
                count: 1,
            });
    };

    for tri in indices.as_chunks::<3>().0 {
        let (i0, i1, i2) = (tri[0] as usize, tri[1] as usize, tri[2] as usize);
        if i0 >= positions.len() || i1 >= positions.len() || i2 >= positions.len() {
            continue;
        }
        let cross = cross3(
            sub3(positions[i1], positions[i0]),
            sub3(positions[i2], positions[i0]),
        );
        let len = dot3(cross, cross).sqrt();
        if len <= 1e-8 {
            continue;
        }
        let face_n = [cross[0] / len, cross[1] / len, cross[2] / len];
        let sp = sub_part_ids.get(i0).copied().unwrap_or(0);
        add(i0, i1, face_n, sp);
        add(i1, i2, face_n, sp);
        add(i2, i0, face_n, sp);
    }

    edges
        .into_values()
        .map(|acc| {
            let topology = if acc.count == 1 {
                CadFeatureEdgeTopology::Boundary
            } else if acc.count == 2 {
                if acc.sp0 != acc.sp1 {
                    CadFeatureEdgeTopology::SubPartSeam
                } else {
                    CadFeatureEdgeTopology::Manifold
                }
            } else {
                CadFeatureEdgeTopology::NonManifold
            };
            GpuCadFeatureEdge {
                start_pos: [acc.start[0], acc.start[1], acc.start[2], 1.0],
                end_pos: [acc.end[0], acc.end[1], acc.end[2], 1.0],
                first_normal: [acc.n0[0], acc.n0[1], acc.n0[2], 0.0],
                second_normal: if acc.count >= 2 {
                    [acc.n1[0], acc.n1[1], acc.n1[2], 0.0]
                } else {
                    [0.0; 4]
                },
                topology: topology as u32,
                sub_part_id: acc.sp0,
                _pad0: 0,
                _pad1: 0,
            }
        })
        .collect()
}

/// Builds a complete [`CadMeshData`] with normals, tangents, bounds, and feature edges.
#[allow(clippy::too_many_arguments)]
pub fn build_mesh_data(
    positions: &[[f32; 3]],
    indices: &[u32],
    normals: Option<&[[f32; 3]]>,
    tangents: Option<&[[f32; 4]]>,
    uv0: Option<&[[f32; 2]]>,
    uv1: Option<&[[f32; 2]]>,
    colors: Option<&[[f32; 4]]>,
    scalars: Option<&[f32]>,
    sub_part_ids: Option<&[u32]>,
    double_sided: bool,
    cast_section_cap: bool,
) -> CadMeshData {
    let resolved_normals: Vec<[f32; 3]> = match normals {
        Some(n) if n.len() == positions.len() => n.to_vec(),
        _ => compute_smooth_normals(positions, indices),
    };
    let resolved_tangents: Vec<[f32; 4]> = match tangents {
        Some(t) if t.len() == positions.len() => t.to_vec(),
        _ => compute_tangents(positions, &resolved_normals, uv0.unwrap_or(&[]), indices),
    };

    let mut min_b = [f32::INFINITY; 3];
    let mut max_b = [f32::NEG_INFINITY; 3];
    let mut vertices = Vec::with_capacity(positions.len());

    for (i, &p) in positions.iter().enumerate() {
        for k in 0..3 {
            min_b[k] = min_b[k].min(p[k]);
            max_b[k] = max_b[k].max(p[k]);
        }
        let n = resolved_normals[i];
        let t = resolved_tangents[i];
        let t0 = uv0.and_then(|s| s.get(i).copied()).unwrap_or([0.0, 0.0]);
        let t1 = uv1.and_then(|s| s.get(i).copied()).unwrap_or(t0);
        let col = colors
            .and_then(|s| s.get(i).copied())
            .unwrap_or([1.0, 1.0, 1.0, 1.0]);
        let scalar = scalars.and_then(|s| s.get(i).copied()).unwrap_or(p[1]);
        let sp = sub_part_ids.and_then(|s| s.get(i).copied()).unwrap_or(0);
        vertices.push(GpuCadVertex {
            position_scalar: [p[0], p[1], p[2], scalar],
            normal_subpart: [n[0], n[1], n[2], sp as f32],
            tangent: t,
            uv01: [t0[0], t0[1], t1[0], t1[1]],
            color: col,
        });
    }

    if positions.is_empty() {
        min_b = [0.0; 3];
        max_b = [0.0; 3];
    }
    let ext = [
        (max_b[0] - min_b[0]) * 0.5,
        (max_b[1] - min_b[1]) * 0.5,
        (max_b[2] - min_b[2]) * 0.5,
    ];
    let radius = (ext[0] * ext[0] + ext[1] * ext[1] + ext[2] * ext[2]).sqrt();
    let feature_edges = extract_feature_edges(positions, indices, sub_part_ids.unwrap_or(&[]));

    CadMeshData {
        vertices,
        indices: indices.to_vec(),
        feature_edges,
        local_bounds_min: min_b,
        local_bounds_max: max_b,
        local_bounding_radius: radius,
        double_sided,
        cast_section_cap,
    }
}

/// Creates a watertight unit-centered CAD box with split face normals, UVs, and 12 sharp crease edges.
pub fn create_box_mesh(width: f32, height: f32, depth: f32) -> CadMeshData {
    let hx = width * 0.5;
    let hy = height * 0.5;
    let hz = depth * 0.5;

    let positions: [[f32; 3]; 24] = [
        // +Z Front
        [-hx, -hy, hz],
        [hx, -hy, hz],
        [hx, hy, hz],
        [-hx, hy, hz],
        // -Z Back
        [hx, -hy, -hz],
        [-hx, -hy, -hz],
        [-hx, hy, -hz],
        [hx, hy, -hz],
        // +Y Top
        [-hx, hy, hz],
        [hx, hy, hz],
        [hx, hy, -hz],
        [-hx, hy, -hz],
        // -Y Bottom
        [-hx, -hy, -hz],
        [hx, -hy, -hz],
        [hx, -hy, hz],
        [-hx, -hy, hz],
        // +X Right
        [hx, -hy, hz],
        [hx, -hy, -hz],
        [hx, hy, -hz],
        [hx, hy, hz],
        // -X Left
        [-hx, -hy, -hz],
        [-hx, -hy, hz],
        [-hx, hy, hz],
        [-hx, hy, -hz],
    ];
    let normals: [[f32; 3]; 24] = [
        [0.0, 0.0, 1.0],
        [0.0, 0.0, 1.0],
        [0.0, 0.0, 1.0],
        [0.0, 0.0, 1.0],
        [0.0, 0.0, -1.0],
        [0.0, 0.0, -1.0],
        [0.0, 0.0, -1.0],
        [0.0, 0.0, -1.0],
        [0.0, 1.0, 0.0],
        [0.0, 1.0, 0.0],
        [0.0, 1.0, 0.0],
        [0.0, 1.0, 0.0],
        [0.0, -1.0, 0.0],
        [0.0, -1.0, 0.0],
        [0.0, -1.0, 0.0],
        [0.0, -1.0, 0.0],
        [1.0, 0.0, 0.0],
        [1.0, 0.0, 0.0],
        [1.0, 0.0, 0.0],
        [1.0, 0.0, 0.0],
        [-1.0, 0.0, 0.0],
        [-1.0, 0.0, 0.0],
        [-1.0, 0.0, 0.0],
        [-1.0, 0.0, 0.0],
    ];
    let mut uvs = [[0.0_f32; 2]; 24];
    for face in 0..6 {
        uvs[face * 4] = [0.0, 1.0];
        uvs[face * 4 + 1] = [1.0, 1.0];
        uvs[face * 4 + 2] = [1.0, 0.0];
        uvs[face * 4 + 3] = [0.0, 0.0];
    }
    let mut indices = Vec::with_capacity(36);
    for face in 0..6u32 {
        let b = face * 4;
        indices.extend_from_slice(&[b, b + 1, b + 2, b, b + 2, b + 3]);
    }
    let scalars: Vec<f32> = positions
        .iter()
        .map(|p| (p[1] + hy) / height.max(1e-5))
        .collect();
    build_mesh_data(
        &positions,
        &indices,
        Some(&normals),
        None,
        Some(&uvs),
        None,
        None,
        Some(&scalars),
        None,
        false,
        true,
    )
}

/// Creates a UV sphere mesh with smooth normals, tangents, and normalized height scalars.
pub fn create_sphere_mesh(radius: f32, slices: u32, stacks: u32) -> CadMeshData {
    let slices = slices.max(6);
    let stacks = stacks.max(4);
    let mut positions = Vec::new();
    let mut normals = Vec::new();
    let mut uvs = Vec::new();
    let mut scalars = Vec::new();
    let mut indices = Vec::new();

    for st in 0..=stacks {
        let v = st as f32 / stacks as f32;
        let phi = std::f32::consts::PI * v;
        let sin_phi = phi.sin();
        let cos_phi = phi.cos();
        for sl in 0..=slices {
            let u = sl as f32 / slices as f32;
            let theta = std::f32::consts::TAU * u;
            let n = [theta.cos() * sin_phi, cos_phi, theta.sin() * sin_phi];
            positions.push([n[0] * radius, n[1] * radius, n[2] * radius]);
            normals.push(n);
            uvs.push([u, v]);
            scalars.push(1.0 - v);
        }
    }
    let stride = slices + 1;
    for st in 0..stacks {
        for sl in 0..slices {
            let r0 = st * stride + sl;
            let r1 = r0 + 1;
            let r2 = (st + 1) * stride + sl;
            let r3 = r2 + 1;
            indices.extend_from_slice(&[r0, r1, r2, r1, r3, r2]);
        }
    }
    build_mesh_data(
        &positions,
        &indices,
        Some(&normals),
        None,
        Some(&uvs),
        None,
        None,
        Some(&scalars),
        None,
        false,
        true,
    )
}

fn dot3(a: [f32; 3], b: [f32; 3]) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

fn sub3(a: [f32; 3], b: [f32; 3]) -> [f32; 3] {
    [a[0] - b[0], a[1] - b[1], a[2] - b[2]]
}

fn cross3(a: [f32; 3], b: [f32; 3]) -> [f32; 3] {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}

fn normalize3(v: [f32; 3], fallback: [f32; 3]) -> [f32; 3] {
    let len = dot3(v, v).sqrt();
    if len > 1e-8 {
        [v[0] / len, v[1] / len, v[2] / len]
    } else {
        fallback
    }
}
