//! Linear SAH-BVH builder, GPU uniform/storage buffer packing, and deterministic CPU BVH path tracer.

use crate::ray_tracing::scene::{
    RayTracingMaterial, RayTracingRenderSettings, RayTracingScene, RayTracingToneMapping, add3,
    cross3, dot3, mul3, normalize3, sub3, transform_normal, transform_point,
};
use bytemuck::{Pod, Zeroable};
use std::f32::consts::PI;

/// GPU-aligned uniform block shared verbatim by `RayTracingComputeBvh.wgsl`,
/// `RayTracingQuery.wgsl`, and `RayTracingPipeline.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GpuRayTracingUniforms {
    /// Camera origin `(x, y, z, 0)`.
    pub camera_origin: [f32; 4],
    /// Camera forward unit vector `(x, y, z, 0)`.
    pub camera_forward: [f32; 4],
    /// Camera right unit vector `(x, y, z, 0)`.
    pub camera_right: [f32; 4],
    /// Camera up unit vector `(x, y, z, 0)`.
    pub camera_up: [f32; 4],
    /// `(tan_half_fov, aspect, aperture, focus_distance)`.
    pub camera_params: [f32; 4],
    /// `(width, height, frame_index, samples_per_frame)`.
    pub render_params: [u32; 4],
    /// `(max_bounces, flags, tone_mapping, triangle_count)`.
    pub trace_params: [u32; 4],
    /// `(bvh_node_count, material_count, light_count, accumulated_frames)`.
    pub counts: [u32; 4],
    /// `(sky_top.r, g, b, exposure)`.
    pub sky_top: [f32; 4],
    /// `(sky_bottom.r, g, b, ambient_intensity)`.
    pub sky_bottom: [f32; 4],
    /// `(sun_dir.x, y, z, angular_radius)`.
    pub sun_dir_radius: [f32; 4],
    /// `(sun_color.r, g, b, intensity)`.
    pub sun_color_int: [f32; 4],
}

/// 32-byte linear SAH-BVH node matching `GpuBvhNode` in WGSL.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GpuBvhNode {
    /// World-space AABB minimum corner.
    pub min_bounds: [f32; 3],
    /// Left child index (when `tri_count == 0`) or first triangle index (when `tri_count > 0`).
    pub left_or_first: u32,
    /// World-space AABB maximum corner.
    pub max_bounds: [f32; 3],
    /// Triangle count (`0` for internal node, `> 0` for leaf node).
    pub tri_count: u32,
}

/// 96-byte GPU triangle matching `GpuTriangle` in WGSL.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GpuTriangle {
    /// `(v0.x, v0.y, v0.z, f32::from_bits(material_index))`.
    pub v0_mat: [f32; 4],
    /// `(v1.x, v1.y, v1.z, 0.0)`.
    pub v1_pad: [f32; 4],
    /// `(v2.x, v2.y, v2.z, 0.0)`.
    pub v2_pad: [f32; 4],
    /// `(n0.x, n0.y, n0.z, 0.0)`.
    pub n0_pad: [f32; 4],
    /// `(n1.x, n1.y, n1.z, 0.0)`.
    pub n1_pad: [f32; 4],
    /// `(n2.x, n2.y, n2.z, 0.0)`.
    pub n2_pad: [f32; 4],
}

/// 64-byte GPU material matching `GpuMaterial` in WGSL.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GpuMaterial {
    /// `(albedo.r, g, b, roughness)`.
    pub albedo_roughness: [f32; 4],
    /// `(emissive.r, g, b, ior)`.
    pub emissive_ior: [f32; 4],
    /// `(extra_color.r, g, b, checker_scale)`.
    pub extra_color_scale: [f32; 4],
    /// `(kind, 0, 0, 0)`.
    pub kind_flags: [u32; 4],
}

/// 32-byte GPU point/area light matching `GpuPointLight` in WGSL.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GpuPointLight {
    /// `(pos.x, y, z, radius)`.
    pub pos_radius: [f32; 4],
    /// `(color.r, g, b, intensity)`.
    pub color_intensity: [f32; 4],
}

/// 16-byte per-instance metadata indexed by hardware `instance_index` in `RayTracingQuery`
/// and `RayTracingPipeline` shaders.
///
/// Decouples hardware BLAS mesh triangles (stored once per unique mesh in object space) from
/// per-instance material assignments and TLAS transforms, allowing dynamic TLAS refits and
/// material edits with zero BLAS rebuilds and zero triangle re-uploads.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct GpuInstanceMeta {
    /// Starting triangle index of this instance's BLAS mesh inside `mesh_triangles`.
    pub mesh_tri_offset: u32,
    /// Material index inside `materials`.
    pub material_index: u32,
    /// Per-instance flags (e.g. non-opaque / double-sided hints).
    pub flags: u32,
    /// Reserved padding for 16-byte alignment.
    pub pad: u32,
}

/// Flattened, GPU-ready scene buffers for Compute BVH, Hardware Ray Query, Hardware RT Pipelines,
/// and CPU reference tracing.
#[derive(Clone, Debug)]
pub struct RayTracingSceneBuffers {
    /// Linear SAH-BVH nodes for Compute BVH and CPU reference tracing.
    pub bvh_nodes: Vec<GpuBvhNode>,
    /// World-space triangles ordered to match BVH leaf ranges (for Compute BVH & CPU).
    pub bvh_triangles: Vec<GpuTriangle>,
    /// World-space triangles ordered by `(instance_offset + primitive_index)` for compatibility.
    pub hw_triangles: Vec<GpuTriangle>,
    /// Object-space triangles stored once per unique [`crate::ray_tracing::RayTracingMesh`]
    /// (shared across all TLAS instances referencing the same BLAS).
    pub mesh_triangles: Vec<GpuTriangle>,
    /// Starting triangle offset in `mesh_triangles` for each unique mesh in `scene.meshes`.
    pub mesh_triangle_offsets: Vec<u32>,
    /// Per-instance metadata table indexed by hardware `instance_index`.
    pub instance_meta: Vec<GpuInstanceMeta>,
    /// Starting triangle offset in `hw_triangles` for each instance.
    pub instance_triangle_offsets: Vec<u32>,
    /// Packed material table.
    pub materials: Vec<GpuMaterial>,
    /// Packed point/area lights.
    pub lights: Vec<GpuPointLight>,
}

/// Pack scene materials into GPU storage layout (always non-empty for WebGPU binding rules).
pub fn pack_gpu_materials(materials: &[RayTracingMaterial]) -> Vec<GpuMaterial> {
    let mut packed: Vec<GpuMaterial> = materials.iter().map(pack_material).collect();
    if packed.is_empty() {
        packed.push(pack_material(&RayTracingMaterial::Diffuse {
            albedo: [0.8, 0.8, 0.8],
        }));
    }
    packed
}

/// Pack scene point/area lights into GPU storage layout (always non-empty for WebGPU binding rules).
pub fn pack_gpu_lights(lights: &[crate::ray_tracing::RayTracingPointLight]) -> Vec<GpuPointLight> {
    let mut packed: Vec<GpuPointLight> = lights
        .iter()
        .map(|l| GpuPointLight {
            pos_radius: [
                l.position[0],
                l.position[1],
                l.position[2],
                l.radius.max(0.0),
            ],
            color_intensity: [l.color[0], l.color[1], l.color[2], l.intensity.max(0.0)],
        })
        .collect();
    if packed.is_empty() {
        packed.push(GpuPointLight::zeroed());
    }
    packed
}

impl RayTracingSceneBuffers {
    /// Pack a [`RayTracingScene`] into linear SAH-BVH and hardware-indexed GPU buffers.
    pub fn from_scene(scene: &RayTracingScene) -> Self {
        let materials = pack_gpu_materials(&scene.materials);
        let lights = pack_gpu_lights(&scene.lights);

        // 1. Pack unique object-space mesh triangles ONCE per BLAS mesh (zero instance duplication).
        let mut mesh_triangles = Vec::new();
        let mut mesh_triangle_offsets = Vec::with_capacity(scene.meshes.len());
        for mesh in &scene.meshes {
            let offset = mesh_triangles.len() as u32;
            mesh_triangle_offsets.push(offset);
            for tri in mesh.indices.chunks_exact(3) {
                let (i0, i1, i2) = (tri[0] as usize, tri[1] as usize, tri[2] as usize);
                if i0 >= mesh.positions.len()
                    || i1 >= mesh.positions.len()
                    || i2 >= mesh.positions.len()
                {
                    continue;
                }
                let v0 = mesh.positions[i0];
                let v1 = mesh.positions[i1];
                let v2 = mesh.positions[i2];
                let fallback_n = normalize3(cross3(sub3(v1, v0), sub3(v2, v0)));
                let n0 = mesh.normals.get(i0).copied().unwrap_or(fallback_n);
                let n1 = mesh.normals.get(i1).copied().unwrap_or(fallback_n);
                let n2 = mesh.normals.get(i2).copied().unwrap_or(fallback_n);
                mesh_triangles.push(GpuTriangle {
                    v0_mat: [v0[0], v0[1], v0[2], 0.0],
                    v1_pad: [v1[0], v1[1], v1[2], 0.0],
                    v2_pad: [v2[0], v2[1], v2[2], 0.0],
                    n0_pad: [n0[0], n0[1], n0[2], 0.0],
                    n1_pad: [n1[0], n1[1], n1[2], 0.0],
                    n2_pad: [n2[0], n2[1], n2[2], 0.0],
                });
            }
        }

        // 2. Pack per-instance metadata + world-space triangles for Compute BVH & CPU reference.
        let mut hw_triangles = Vec::new();
        let mut instance_triangle_offsets = Vec::with_capacity(scene.instances.len());
        let mut instance_meta = Vec::with_capacity(scene.instances.len());
        for inst in &scene.instances {
            let offset = hw_triangles.len() as u32;
            instance_triangle_offsets.push(offset);
            let mat_idx = (inst.material_index.min(materials.len().saturating_sub(1))) as u32;
            let mesh_tri_offset = mesh_triangle_offsets
                .get(inst.mesh_index)
                .copied()
                .unwrap_or(0);
            instance_meta.push(GpuInstanceMeta {
                mesh_tri_offset,
                material_index: mat_idx,
                flags: 0,
                pad: 0,
            });
            let Some(mesh) = scene.meshes.get(inst.mesh_index) else {
                continue;
            };
            for tri in mesh.indices.chunks_exact(3) {
                let (i0, i1, i2) = (tri[0] as usize, tri[1] as usize, tri[2] as usize);
                if i0 >= mesh.positions.len()
                    || i1 >= mesh.positions.len()
                    || i2 >= mesh.positions.len()
                {
                    continue;
                }
                let v0 = transform_point(&inst.transform, mesh.positions[i0]);
                let v1 = transform_point(&inst.transform, mesh.positions[i1]);
                let v2 = transform_point(&inst.transform, mesh.positions[i2]);
                let fallback_n = normalize3(cross3(sub3(v1, v0), sub3(v2, v0)));
                let n0 = mesh
                    .normals
                    .get(i0)
                    .map(|n| transform_normal(&inst.transform, *n))
                    .unwrap_or(fallback_n);
                let n1 = mesh
                    .normals
                    .get(i1)
                    .map(|n| transform_normal(&inst.transform, *n))
                    .unwrap_or(fallback_n);
                let n2 = mesh
                    .normals
                    .get(i2)
                    .map(|n| transform_normal(&inst.transform, *n))
                    .unwrap_or(fallback_n);
                hw_triangles.push(GpuTriangle {
                    v0_mat: [v0[0], v0[1], v0[2], f32::from_bits(mat_idx)],
                    v1_pad: [v1[0], v1[1], v1[2], 0.0],
                    v2_pad: [v2[0], v2[1], v2[2], 0.0],
                    n0_pad: [n0[0], n0[1], n0[2], 0.0],
                    n1_pad: [n1[0], n1[1], n1[2], 0.0],
                    n2_pad: [n2[0], n2[1], n2[2], 0.0],
                });
            }
        }

        let (bvh_nodes, bvh_triangles) = build_bvh(&hw_triangles);
        Self {
            bvh_nodes,
            bvh_triangles,
            hw_triangles,
            mesh_triangles,
            mesh_triangle_offsets,
            instance_meta,
            instance_triangle_offsets,
            materials,
            lights,
        }
    }

    /// Build the per-frame [`GpuRayTracingUniforms`] struct for `scene` and `settings`.
    pub fn build_uniforms(
        &self,
        scene: &RayTracingScene,
        settings: &RayTracingRenderSettings,
        accumulated_frames: u32,
    ) -> GpuRayTracingUniforms {
        let width = settings.width.max(1);
        let height = settings.height.max(1);
        let (forward, right, up) = scene.camera.basis();
        let tan_half_fov = (scene.camera.fov_y_degrees.clamp(10.0, 140.0).to_radians() * 0.5).tan();
        let aspect = width as f32 / height as f32;
        let sun_dir = normalize3(scene.sky.sun_direction);

        GpuRayTracingUniforms {
            camera_origin: [
                scene.camera.origin[0],
                scene.camera.origin[1],
                scene.camera.origin[2],
                0.0,
            ],
            camera_forward: [forward[0], forward[1], forward[2], 0.0],
            camera_right: [right[0], right[1], right[2], 0.0],
            camera_up: [up[0], up[1], up[2], 0.0],
            camera_params: [
                tan_half_fov,
                aspect,
                scene.camera.aperture.max(0.0),
                scene.camera.focus_distance.max(0.1),
            ],
            render_params: [
                width,
                height,
                settings.frame_index,
                settings.samples_per_frame.max(1),
            ],
            trace_params: [
                settings.max_bounces.clamp(1, 16),
                settings.flags_bits(),
                settings.tone_mapping as u32,
                self.hw_triangles.len() as u32,
            ],
            counts: [
                self.bvh_nodes.len() as u32,
                self.materials.len() as u32,
                scene.lights.len() as u32,
                accumulated_frames,
            ],
            sky_top: [
                scene.sky.top_color[0],
                scene.sky.top_color[1],
                scene.sky.top_color[2],
                settings.exposure.max(0.05),
            ],
            sky_bottom: [
                scene.sky.bottom_color[0],
                scene.sky.bottom_color[1],
                scene.sky.bottom_color[2],
                scene.sky.ambient_intensity.max(0.0),
            ],
            sun_dir_radius: [
                sun_dir[0],
                sun_dir[1],
                sun_dir[2],
                scene.sky.sun_angular_radius.max(0.0),
            ],
            sun_color_int: [
                scene.sky.sun_color[0],
                scene.sky.sun_color[1],
                scene.sky.sun_color[2],
                scene.sky.sun_intensity.max(0.0),
            ],
        }
    }
}

fn pack_material(mat: &RayTracingMaterial) -> GpuMaterial {
    match *mat {
        RayTracingMaterial::Diffuse { albedo } => GpuMaterial {
            albedo_roughness: [albedo[0], albedo[1], albedo[2], 1.0],
            emissive_ior: [0.0, 0.0, 0.0, 1.0],
            extra_color_scale: [0.0, 0.0, 0.0, 1.0],
            kind_flags: [0, 0, 0, 0],
        },
        RayTracingMaterial::Metallic { albedo, roughness } => GpuMaterial {
            albedo_roughness: [albedo[0], albedo[1], albedo[2], roughness.clamp(0.0, 1.0)],
            emissive_ior: [0.0, 0.0, 0.0, 1.0],
            extra_color_scale: [0.0, 0.0, 0.0, 1.0],
            kind_flags: [1, 0, 0, 0],
        },
        RayTracingMaterial::Dielectric {
            albedo,
            ior,
            roughness,
        } => GpuMaterial {
            albedo_roughness: [albedo[0], albedo[1], albedo[2], roughness.clamp(0.0, 0.4)],
            emissive_ior: [0.0, 0.0, 0.0, ior.max(1.01)],
            extra_color_scale: [0.0, 0.0, 0.0, 1.0],
            kind_flags: [2, 0, 0, 0],
        },
        RayTracingMaterial::Emissive { color, intensity } => GpuMaterial {
            albedo_roughness: [color[0], color[1], color[2], 0.0],
            emissive_ior: [
                color[0] * intensity,
                color[1] * intensity,
                color[2] * intensity,
                1.0,
            ],
            extra_color_scale: [0.0, 0.0, 0.0, 1.0],
            kind_flags: [3, 0, 0, 0],
        },
        RayTracingMaterial::Checkerboard {
            color_a,
            color_b,
            scale,
            roughness,
        } => GpuMaterial {
            albedo_roughness: [
                color_a[0],
                color_a[1],
                color_a[2],
                roughness.clamp(0.0, 1.0),
            ],
            emissive_ior: [0.0, 0.0, 0.0, 1.0],
            extra_color_scale: [color_b[0], color_b[1], color_b[2], scale.max(0.01)],
            kind_flags: [4, 0, 0, 0],
        },
    }
}

#[derive(Clone, Copy)]
struct Aabb {
    min: [f32; 3],
    max: [f32; 3],
}

impl Aabb {
    fn empty() -> Self {
        Self {
            min: [f32::INFINITY; 3],
            max: [f32::NEG_INFINITY; 3],
        }
    }

    fn grow_point(&mut self, p: [f32; 3]) {
        for (axis, &coord) in p.iter().enumerate() {
            self.min[axis] = self.min[axis].min(coord);
            self.max[axis] = self.max[axis].max(coord);
        }
    }

    fn grow_aabb(&mut self, other: &Aabb) {
        for axis in 0..3 {
            self.min[axis] = self.min[axis].min(other.min[axis]);
            self.max[axis] = self.max[axis].max(other.max[axis]);
        }
    }

    fn surface_area(&self) -> f32 {
        let dx = (self.max[0] - self.min[0]).max(0.0);
        let dy = (self.max[1] - self.min[1]).max(0.0);
        let dz = (self.max[2] - self.min[2]).max(0.0);
        2.0 * (dx * dy + dy * dz + dz * dx)
    }
}

fn tri_bounds_and_centroid(tri: &GpuTriangle) -> (Aabb, [f32; 3]) {
    let v0 = [tri.v0_mat[0], tri.v0_mat[1], tri.v0_mat[2]];
    let v1 = [tri.v1_pad[0], tri.v1_pad[1], tri.v1_pad[2]];
    let v2 = [tri.v2_pad[0], tri.v2_pad[1], tri.v2_pad[2]];
    let mut b = Aabb::empty();
    b.grow_point(v0);
    b.grow_point(v1);
    b.grow_point(v2);
    // Pad flat triangles slightly so slab tests remain numerically watertight.
    for axis in 0..3 {
        if (b.max[axis] - b.min[axis]) < 1.0e-5 {
            b.min[axis] -= 1.0e-5;
            b.max[axis] += 1.0e-5;
        }
    }
    let centroid = [
        (v0[0] + v1[0] + v2[0]) / 3.0,
        (v0[1] + v1[1] + v2[1]) / 3.0,
        (v0[2] + v1[2] + v2[2]) / 3.0,
    ];
    (b, centroid)
}

/// Build a linear binned SAH-BVH and reordered triangle array for `triangles`.
pub fn build_bvh(triangles: &[GpuTriangle]) -> (Vec<GpuBvhNode>, Vec<GpuTriangle>) {
    if triangles.is_empty() {
        return (
            vec![GpuBvhNode {
                min_bounds: [0.0; 3],
                left_or_first: 0,
                max_bounds: [0.0; 3],
                tri_count: 0,
            }],
            Vec::new(),
        );
    }

    let n = triangles.len();
    let mut prim_indices: Vec<usize> = (0..n).collect();
    let mut prim_bounds = Vec::with_capacity(n);
    let mut prim_centroids = Vec::with_capacity(n);
    for tri in triangles {
        let (b, c) = tri_bounds_and_centroid(tri);
        prim_bounds.push(b);
        prim_centroids.push(c);
    }

    let mut nodes = Vec::with_capacity(n * 2);
    nodes.push(GpuBvhNode {
        min_bounds: [0.0; 3],
        left_or_first: 0,
        max_bounds: [0.0; 3],
        tri_count: n as u32,
    });
    update_node_bounds(&mut nodes, 0, &prim_indices, &prim_bounds);
    subdivide_bvh(
        &mut nodes,
        0,
        &mut prim_indices,
        &prim_bounds,
        &prim_centroids,
        0,
    );

    let ordered = prim_indices.into_iter().map(|i| triangles[i]).collect();
    (nodes, ordered)
}

fn update_node_bounds(
    nodes: &mut [GpuBvhNode],
    node_idx: usize,
    prim_indices: &[usize],
    prim_bounds: &[Aabb],
) {
    let first = nodes[node_idx].left_or_first as usize;
    let count = nodes[node_idx].tri_count as usize;
    let mut bounds = Aabb::empty();
    for &pidx in &prim_indices[first..first + count] {
        bounds.grow_aabb(&prim_bounds[pidx]);
    }
    nodes[node_idx].min_bounds = bounds.min;
    nodes[node_idx].max_bounds = bounds.max;
}

fn subdivide_bvh(
    nodes: &mut Vec<GpuBvhNode>,
    node_idx: usize,
    prim_indices: &mut [usize],
    prim_bounds: &[Aabb],
    prim_centroids: &[[f32; 3]],
    depth: u32,
) {
    const MAX_LEAF_TRIS: usize = 4;
    const MAX_DEPTH: u32 = 28;
    const BINS: usize = 8;

    let first = nodes[node_idx].left_or_first as usize;
    let count = nodes[node_idx].tri_count as usize;
    if count <= MAX_LEAF_TRIS || depth >= MAX_DEPTH {
        return;
    }

    let parent_bounds = Aabb {
        min: nodes[node_idx].min_bounds,
        max: nodes[node_idx].max_bounds,
    };
    let parent_cost = count as f32 * parent_bounds.surface_area();

    let mut best_axis = 0usize;
    let mut best_pos = 0.0f32;
    let mut best_cost = f32::INFINITY;

    for axis in 0..3 {
        let mut cmin = f32::INFINITY;
        let mut cmax = f32::NEG_INFINITY;
        for &pidx in &prim_indices[first..first + count] {
            let c = prim_centroids[pidx][axis];
            cmin = cmin.min(c);
            cmax = cmax.max(c);
        }
        if (cmax - cmin) < 1.0e-5 {
            continue;
        }

        let mut bin_bounds = [Aabb::empty(); BINS];
        let mut bin_counts = [0u32; BINS];
        let scale = BINS as f32 / (cmax - cmin);
        for &pidx in &prim_indices[first..first + count] {
            let bin = (((prim_centroids[pidx][axis] - cmin) * scale) as usize).min(BINS - 1);
            bin_counts[bin] += 1;
            bin_bounds[bin].grow_aabb(&prim_bounds[pidx]);
        }

        let mut left_area = [0.0f32; BINS - 1];
        let mut left_count = [0u32; BINS - 1];
        let mut right_area = [0.0f32; BINS - 1];
        let mut right_count = [0u32; BINS - 1];

        let mut lb = Aabb::empty();
        let mut lc = 0u32;
        for i in 0..(BINS - 1) {
            lc += bin_counts[i];
            left_count[i] = lc;
            lb.grow_aabb(&bin_bounds[i]);
            left_area[i] = lb.surface_area();
        }
        let mut rb = Aabb::empty();
        let mut rc = 0u32;
        for i in (0..(BINS - 1)).rev() {
            rc += bin_counts[i + 1];
            right_count[i] = rc;
            rb.grow_aabb(&bin_bounds[i + 1]);
            right_area[i] = rb.surface_area();
        }

        let step = (cmax - cmin) / BINS as f32;
        for i in 0..(BINS - 1) {
            if left_count[i] == 0 || right_count[i] == 0 {
                continue;
            }
            let cost = left_count[i] as f32 * left_area[i] + right_count[i] as f32 * right_area[i];
            if cost < best_cost {
                best_cost = cost;
                best_axis = axis;
                best_pos = cmin + step * (i + 1) as f32;
            }
        }
    }

    if best_cost >= parent_cost {
        return;
    }

    let mut i = first;
    let mut j = first + count - 1;
    while i <= j {
        if prim_centroids[prim_indices[i]][best_axis] < best_pos {
            i += 1;
        } else {
            prim_indices.swap(i, j);
            if j == 0 {
                break;
            }
            j -= 1;
        }
    }
    let left_count = i - first;
    if left_count == 0 || left_count == count {
        return;
    }

    let left_child_idx = nodes.len();
    let right_child_idx = left_child_idx + 1;
    nodes.push(GpuBvhNode {
        min_bounds: [0.0; 3],
        left_or_first: first as u32,
        max_bounds: [0.0; 3],
        tri_count: left_count as u32,
    });
    nodes.push(GpuBvhNode {
        min_bounds: [0.0; 3],
        left_or_first: i as u32,
        max_bounds: [0.0; 3],
        tri_count: (count - left_count) as u32,
    });
    nodes[node_idx].left_or_first = left_child_idx as u32;
    nodes[node_idx].tri_count = 0;

    update_node_bounds(nodes, left_child_idx, prim_indices, prim_bounds);
    update_node_bounds(nodes, right_child_idx, prim_indices, prim_bounds);
    subdivide_bvh(
        nodes,
        left_child_idx,
        prim_indices,
        prim_bounds,
        prim_centroids,
        depth + 1,
    );
    subdivide_bvh(
        nodes,
        right_child_idx,
        prim_indices,
        prim_bounds,
        prim_centroids,
        depth + 1,
    );
}

/// Pure-Rust progressive CPU SAH-BVH path tracer matching the canonical WGSL shaders.
///
/// Works on all targets including `--no-default-features` and WebAssembly without GPU dependencies.
#[derive(Clone, Debug, Default)]
pub struct CpuRayTracer {
    accum: Vec<[f32; 4]>,
    width: u32,
    height: u32,
}

impl CpuRayTracer {
    /// Create a fresh progressive CPU ray tracer.
    pub fn new() -> Self {
        Self::default()
    }

    /// Reset progressive accumulation history.
    pub fn reset_accumulation(&mut self) {
        self.accum.clear();
        self.width = 0;
        self.height = 0;
    }

    /// Render one frame into an RGBA8 pixel buffer (`width * height * 4` bytes).
    pub fn render_rgba8(
        &mut self,
        scene: &RayTracingScene,
        buffers: &RayTracingSceneBuffers,
        settings: &RayTracingRenderSettings,
    ) -> Vec<u8> {
        let width = settings.width.max(1);
        let height = settings.height.max(1);
        let pixel_count = (width as usize) * (height as usize);
        if self.width != width
            || self.height != height
            || !settings.enable_accumulation
            || settings.frame_index == 0
            || self.accum.len() != pixel_count
        {
            self.width = width;
            self.height = height;
            self.accum.clear();
            self.accum.resize(pixel_count, [0.0; 4]);
        }

        let (forward, right, up) = scene.camera.basis();
        let tan_half_fov = (scene.camera.fov_y_degrees.clamp(10.0, 140.0).to_radians() * 0.5).tan();
        let aspect = width as f32 / height as f32;
        let spp = settings.samples_per_frame.max(1);
        let max_bounces = settings.max_bounces.clamp(1, 16);
        let mut rgba = vec![0u8; pixel_count * 4];

        for y in 0..height {
            for x in 0..width {
                let pixel_idx = (y as usize) * (width as usize) + (x as usize);
                let mut rng = (pixel_idx as u32)
                    .wrapping_mul(1973)
                    .wrapping_add(settings.frame_index.wrapping_mul(9277))
                    .wrapping_add(26699);

                let mut sum = [0.0f32; 3];
                for _ in 0..spp {
                    let jx = pcg_f32(&mut rng);
                    let jy = pcg_f32(&mut rng);
                    let u = ((x as f32 + jx) / width as f32) * 2.0 - 1.0;
                    let v = 1.0 - ((y as f32 + jy) / height as f32) * 2.0;

                    let pinhole = normalize3(add3(
                        forward,
                        add3(
                            mul3(right, u * aspect * tan_half_fov),
                            mul3(up, v * tan_half_fov),
                        ),
                    ));
                    let mut origin = scene.camera.origin;
                    let mut dir = pinhole;
                    if scene.camera.aperture > 0.0001 {
                        let d = rand_unit_sphere(&mut rng);
                        let offset = add3(
                            mul3(right, d[0] * scene.camera.aperture * 0.5),
                            mul3(up, d[1] * scene.camera.aperture * 0.5),
                        );
                        let focus_pt = add3(origin, mul3(pinhole, scene.camera.focus_distance));
                        origin = add3(origin, offset);
                        dir = normalize3(sub3(focus_pt, origin));
                    }

                    let rad = cpu_trace_path(
                        origin,
                        dir,
                        scene,
                        buffers,
                        settings,
                        max_bounces,
                        &mut rng,
                    );
                    sum[0] += rad[0];
                    sum[1] += rad[1];
                    sum[2] += rad[2];
                }

                let inv_spp = 1.0 / spp as f32;
                let frame = [sum[0] * inv_spp, sum[1] * inv_spp, sum[2] * inv_spp];
                let resolved = if settings.enable_accumulation && settings.frame_index > 0 {
                    let acc = &mut self.accum[pixel_idx];
                    acc[0] += frame[0];
                    acc[1] += frame[1];
                    acc[2] += frame[2];
                    acc[3] += 1.0;
                    [acc[0] / acc[3], acc[1] / acc[3], acc[2] / acc[3]]
                } else {
                    self.accum[pixel_idx] = [frame[0], frame[1], frame[2], 1.0];
                    frame
                };

                let mapped =
                    cpu_tone_map(resolved, settings.exposure.max(0.05), settings.tone_mapping);
                let out = &mut rgba[pixel_idx * 4..pixel_idx * 4 + 4];
                out[0] = (mapped[0].clamp(0.0, 1.0).powf(1.0 / 2.2) * 255.0 + 0.5) as u8;
                out[1] = (mapped[1].clamp(0.0, 1.0).powf(1.0 / 2.2) * 255.0 + 0.5) as u8;
                out[2] = (mapped[2].clamp(0.0, 1.0).powf(1.0 / 2.2) * 255.0 + 0.5) as u8;
                out[3] = 255;
            }
        }
        rgba
    }
}

fn pcg_f32(state: &mut u32) -> f32 {
    let old = *state;
    *state = old.wrapping_mul(747_796_405).wrapping_add(2_891_336_453);
    let word = ((*state >> ((*state >> 28).wrapping_add(4))) ^ *state).wrapping_mul(277_803_737);
    let result = (word >> 22) ^ word;
    (result as f32) * (1.0 / 4_294_967_296.0)
}

fn rand_unit_sphere(rng: &mut u32) -> [f32; 3] {
    let z = pcg_f32(rng) * 2.0 - 1.0;
    let a = pcg_f32(rng) * 2.0 * PI;
    let r = (1.0 - z * z).max(0.0).sqrt();
    [r * a.cos(), r * a.sin(), z]
}

fn cosine_hemisphere(normal: [f32; 3], rng: &mut u32) -> [f32; 3] {
    normalize3(add3(normal, rand_unit_sphere(rng)))
}

fn cpu_intersect_aabb(
    origin: [f32; 3],
    inv_dir: [f32; 3],
    bmin: [f32; 3],
    bmax: [f32; 3],
    t_max: f32,
) -> f32 {
    let mut t_near = 0.0005f32;
    let mut t_far = t_max;
    for axis in 0..3 {
        let t0 = (bmin[axis] - origin[axis]) * inv_dir[axis];
        let t1 = (bmax[axis] - origin[axis]) * inv_dir[axis];
        let (lo, hi) = if t0 < t1 { (t0, t1) } else { (t1, t0) };
        t_near = t_near.max(lo);
        t_far = t_far.min(hi);
    }
    if t_near <= t_far { t_near } else { 1.0e20 }
}

fn cpu_trace_bvh(
    origin: [f32; 3],
    dir: [f32; 3],
    buffers: &RayTracingSceneBuffers,
    t_limit: f32,
    any_hit: bool,
) -> Option<(f32, usize, f32, f32)> {
    if buffers.bvh_nodes.is_empty() || buffers.bvh_triangles.is_empty() {
        return None;
    }
    // ProGPU-Lean: rt_bvh_negative_tiny_dir_preserves_positive_hit_slab (sign-preserving inv_dir matching WGSL).
    let inv_dir = [
        if dir[0].abs() < 1.0e-8 {
            if dir[0] < 0.0 { -1.0e8 } else { 1.0e8 }
        } else {
            1.0 / dir[0]
        },
        if dir[1].abs() < 1.0e-8 {
            if dir[1] < 0.0 { -1.0e8 } else { 1.0e8 }
        } else {
            1.0 / dir[1]
        },
        if dir[2].abs() < 1.0e-8 {
            if dir[2] < 0.0 { -1.0e8 } else { 1.0e8 }
        } else {
            1.0 / dir[2]
        },
    ];
    let mut best_t = t_limit;
    let mut best: Option<(f32, usize, f32, f32)> = None;
    let root = &buffers.bvh_nodes[0];
    if cpu_intersect_aabb(origin, inv_dir, root.min_bounds, root.max_bounds, best_t) >= best_t {
        return None;
    }
    let mut stack = [0usize; 32];
    let mut sp = 1usize;
    while sp > 0 {
        sp -= 1;
        let node = &buffers.bvh_nodes[stack[sp]];
        if node.tri_count > 0 {
            let first = node.left_or_first as usize;
            let count = node.tri_count as usize;
            for tri_idx in first..first + count {
                let tri = &buffers.bvh_triangles[tri_idx];
                let v0 = [tri.v0_mat[0], tri.v0_mat[1], tri.v0_mat[2]];
                let e1 = [
                    tri.v1_pad[0] - v0[0],
                    tri.v1_pad[1] - v0[1],
                    tri.v1_pad[2] - v0[2],
                ];
                let e2 = [
                    tri.v2_pad[0] - v0[0],
                    tri.v2_pad[1] - v0[1],
                    tri.v2_pad[2] - v0[2],
                ];
                let pvec = cross3(dir, e2);
                let det = dot3(e1, pvec);
                if det.abs() < 1.0e-7 {
                    continue;
                }
                let inv_det = 1.0 / det;
                let tvec = sub3(origin, v0);
                let u = dot3(tvec, pvec) * inv_det;
                if !(0.0..=1.0).contains(&u) {
                    continue;
                }
                let qvec = cross3(tvec, e1);
                let v = dot3(dir, qvec) * inv_det;
                if v < 0.0 || u + v > 1.0 {
                    continue;
                }
                let t = dot3(e2, qvec) * inv_det;
                if t > 0.0005 && t < best_t {
                    best_t = t;
                    best = Some((t, tri_idx, u, v));
                    if any_hit {
                        return best;
                    }
                }
            }
        } else {
            let left_idx = node.left_or_first as usize;
            let right_idx = left_idx + 1;
            let dl = cpu_intersect_aabb(
                origin,
                inv_dir,
                buffers.bvh_nodes[left_idx].min_bounds,
                buffers.bvh_nodes[left_idx].max_bounds,
                best_t,
            );
            let dr = cpu_intersect_aabb(
                origin,
                inv_dir,
                buffers.bvh_nodes[right_idx].min_bounds,
                buffers.bvh_nodes[right_idx].max_bounds,
                best_t,
            );
            if dl < best_t && dr < best_t {
                if sp + 2 <= 32 {
                    if dl < dr {
                        stack[sp] = right_idx;
                        stack[sp + 1] = left_idx;
                    } else {
                        stack[sp] = left_idx;
                        stack[sp + 1] = right_idx;
                    }
                    sp += 2;
                }
            } else if dl < best_t && sp < 32 {
                stack[sp] = left_idx;
                sp += 1;
            } else if dr < best_t && sp < 32 {
                stack[sp] = right_idx;
                sp += 1;
            }
        }
    }
    best
}

fn cpu_eval_sky(dir: [f32; 3], scene: &RayTracingScene) -> [f32; 3] {
    let t = (0.5 * (dir[1] + 1.0)).clamp(0.0, 1.0).powf(0.75);
    let mut sky = [
        (scene.sky.bottom_color[0] * (1.0 - t) + scene.sky.top_color[0] * t)
            * scene.sky.ambient_intensity,
        (scene.sky.bottom_color[1] * (1.0 - t) + scene.sky.top_color[1] * t)
            * scene.sky.ambient_intensity,
        (scene.sky.bottom_color[2] * (1.0 - t) + scene.sky.top_color[2] * t)
            * scene.sky.ambient_intensity,
    ];
    let sun_dir = normalize3(scene.sky.sun_direction);
    let sun_cos = dot3(dir, sun_dir);
    let glow = sun_cos.max(0.0).powf(128.0) * scene.sky.sun_intensity * 0.35;
    let disk = if sun_cos > 0.9992 {
        scene.sky.sun_intensity * 2.5
    } else {
        0.0
    };
    for (channel, sun_c) in sky.iter_mut().zip(scene.sky.sun_color) {
        *channel += sun_c * (glow + disk);
    }
    sky
}

fn cpu_reflect(v: [f32; 3], n: [f32; 3]) -> [f32; 3] {
    sub3(v, mul3(n, 2.0 * dot3(v, n)))
}

fn cpu_refract(uv: [f32; 3], n: [f32; 3], etai_over_etat: f32) -> [f32; 3] {
    let cos_theta = dot3(mul3(uv, -1.0), n).min(1.0);
    let r_out_perp = mul3(add3(uv, mul3(n, cos_theta)), etai_over_etat);
    let r_out_parallel = mul3(n, -(1.0 - dot3(r_out_perp, r_out_perp)).abs().sqrt());
    add3(r_out_perp, r_out_parallel)
}

fn cpu_schlick(cosine: f32, ref_idx: f32) -> f32 {
    let mut r0 = (1.0 - ref_idx) / (1.0 + ref_idx);
    r0 *= r0;
    r0 + (1.0 - r0) * (1.0 - cosine).clamp(0.0, 1.0).powi(5)
}

fn cpu_direct_lighting(
    hit_pos: [f32; 3],
    normal: [f32; 3],
    albedo: [f32; 3],
    scene: &RayTracingScene,
    buffers: &RayTracingSceneBuffers,
    settings: &RayTracingRenderSettings,
    rng: &mut u32,
) -> [f32; 3] {
    let mut direct = [0.0f32; 3];
    let shadow_origin = add3(hit_pos, mul3(normal, 0.0015));

    if scene.sky.sun_intensity > 0.001 {
        let jitter = mul3(rand_unit_sphere(rng), scene.sky.sun_angular_radius);
        let sun_dir = normalize3(add3(normalize3(scene.sky.sun_direction), jitter));
        let ndotl = dot3(normal, sun_dir).max(0.0);
        if ndotl > 0.0 {
            let occluded = settings.enable_shadows
                && cpu_trace_bvh(shadow_origin, sun_dir, buffers, 1.0e20, true).is_some();
            if !occluded {
                for c in 0..3 {
                    direct[c] +=
                        (albedo[c] / PI) * scene.sky.sun_color[c] * scene.sky.sun_intensity * ndotl;
                }
            }
        }
    }

    for light in &scene.lights {
        let target = add3(light.position, mul3(rand_unit_sphere(rng), light.radius));
        let to_light = sub3(target, hit_pos);
        let dist_sq = dot3(to_light, to_light).max(0.01);
        let dist = dist_sq.sqrt();
        let ldir = mul3(to_light, 1.0 / dist);
        let ndotl = dot3(normal, ldir).max(0.0);
        if ndotl > 0.0 {
            let occluded = settings.enable_shadows
                && cpu_trace_bvh(shadow_origin, ldir, buffers, (dist - 0.01).max(0.001), true)
                    .is_some();
            if !occluded {
                let atten = light.intensity / (1.0 + 0.35 * dist_sq);
                for c in 0..3 {
                    direct[c] += (albedo[c] / PI) * light.color[c] * atten * ndotl;
                }
            }
        }
    }
    direct
}

fn cpu_trace_path(
    primary_origin: [f32; 3],
    primary_dir: [f32; 3],
    scene: &RayTracingScene,
    buffers: &RayTracingSceneBuffers,
    settings: &RayTracingRenderSettings,
    max_bounces: u32,
    rng: &mut u32,
) -> [f32; 3] {
    let mut origin = primary_origin;
    let mut dir = primary_dir;
    let mut throughput = [1.0f32; 3];
    let mut radiance = [0.0f32; 3];

    for bounce in 0..max_bounces {
        let Some((t, tri_idx, u, v)) = cpu_trace_bvh(origin, dir, buffers, 1.0e20, false) else {
            let sky = cpu_eval_sky(dir, scene);
            for c in 0..3 {
                radiance[c] += throughput[c] * sky[c];
            }
            break;
        };

        let tri = &buffers.bvh_triangles[tri_idx];
        let mat_idx = (tri.v0_mat[3].to_bits() as usize).min(buffers.materials.len() - 1);
        let mat = &buffers.materials[mat_idx];
        let hit_pos = add3(origin, mul3(dir, t));
        let w = 1.0 - u - v;
        let interp_n = normalize3([
            tri.n0_pad[0] * w + tri.n1_pad[0] * u + tri.n2_pad[0] * v,
            tri.n0_pad[1] * w + tri.n1_pad[1] * u + tri.n2_pad[1] * v,
            tri.n0_pad[2] * w + tri.n1_pad[2] * u + tri.n2_pad[2] * v,
        ]);
        let front_face = dot3(dir, interp_n) < 0.0;
        let normal = if front_face {
            interp_n
        } else {
            mul3(interp_n, -1.0)
        };

        let kind = mat.kind_flags[0];
        if kind == 3 {
            for c in 0..3 {
                radiance[c] += throughput[c] * mat.emissive_ior[c];
            }
            break;
        }

        let albedo = if kind == 4 {
            let scale = mat.extra_color_scale[3].max(0.01);
            let parity = ((hit_pos[0] * scale).floor() as i32
                + (hit_pos[1] * scale + 0.001).floor() as i32
                + (hit_pos[2] * scale).floor() as i32)
                & 1;
            if parity == 0 {
                [
                    mat.albedo_roughness[0],
                    mat.albedo_roughness[1],
                    mat.albedo_roughness[2],
                ]
            } else {
                [
                    mat.extra_color_scale[0],
                    mat.extra_color_scale[1],
                    mat.extra_color_scale[2],
                ]
            }
        } else {
            [
                mat.albedo_roughness[0],
                mat.albedo_roughness[1],
                mat.albedo_roughness[2],
            ]
        };

        if kind == 0 || kind == 4 {
            let mut direct =
                cpu_direct_lighting(hit_pos, normal, albedo, scene, buffers, settings, rng);
            if settings.enable_ambient_occlusion && bounce == 0 {
                let ao_dir = cosine_hemisphere(normal, rng);
                let occluded = cpu_trace_bvh(
                    add3(hit_pos, mul3(normal, 0.002)),
                    ao_dir,
                    buffers,
                    1.25,
                    true,
                )
                .is_some();
                if occluded {
                    direct = mul3(direct, 0.35);
                }
            }
            for c in 0..3 {
                radiance[c] += throughput[c] * direct[c];
            }
            if !settings.enable_reflections && bounce == 0 {
                for c in 0..3 {
                    radiance[c] += throughput[c]
                        * albedo[c]
                        * scene.sky.bottom_color[c]
                        * scene.sky.ambient_intensity
                        * 0.25;
                }
                break;
            }
            for c in 0..3 {
                throughput[c] *= albedo[c];
            }
            origin = add3(hit_pos, mul3(normal, 0.0015));
            dir = cosine_hemisphere(normal, rng);
        } else if kind == 1 {
            if !settings.enable_reflections {
                let direct =
                    cpu_direct_lighting(hit_pos, normal, albedo, scene, buffers, settings, rng);
                for c in 0..3 {
                    radiance[c] += throughput[c] * direct[c];
                }
                break;
            }
            let reflected = cpu_reflect(dir, normal);
            let fuzz = mat.albedo_roughness[3].clamp(0.0, 1.0);
            let scattered = normalize3(add3(reflected, mul3(rand_unit_sphere(rng), fuzz * fuzz)));
            if dot3(scattered, normal) <= 0.0 {
                break;
            }
            for c in 0..3 {
                throughput[c] *= albedo[c];
            }
            origin = add3(hit_pos, mul3(normal, 0.0015));
            dir = scattered;
        } else if kind == 2 {
            let ior = mat.emissive_ior[3].max(1.01);
            let eta = if front_face { 1.0 / ior } else { ior };
            let cos_theta = dot3(mul3(dir, -1.0), normal).min(1.0);
            let sin_theta = (1.0 - cos_theta * cos_theta).max(0.0).sqrt();
            let cannot_refract = eta * sin_theta > 1.0;
            let refl_prob = cpu_schlick(cos_theta, eta);
            let fuzz = mat.albedo_roughness[3].clamp(0.0, 0.4);
            if cannot_refract || refl_prob > pcg_f32(rng) {
                dir = normalize3(add3(
                    cpu_reflect(dir, normal),
                    mul3(rand_unit_sphere(rng), fuzz),
                ));
                origin = add3(hit_pos, mul3(normal, 0.0015));
            } else {
                dir = normalize3(add3(
                    cpu_refract(dir, normal, eta),
                    mul3(rand_unit_sphere(rng), fuzz),
                ));
                origin = sub3(hit_pos, mul3(normal, 0.0015));
            }
            for c in 0..3 {
                throughput[c] *= albedo[c];
            }
        }

        if bounce >= 4 {
            let p = throughput[0]
                .max(throughput[1])
                .max(throughput[2])
                .clamp(0.05, 0.95);
            if pcg_f32(rng) > p {
                break;
            }
            throughput = mul3(throughput, 1.0 / p);
        }
    }

    radiance
}

fn cpu_tone_map(color: [f32; 3], exposure: f32, mode: RayTracingToneMapping) -> [f32; 3] {
    let mut out = [0.0f32; 3];
    for c in 0..3 {
        let x = (color[c] * exposure).max(0.0);
        out[c] = match mode {
            RayTracingToneMapping::AcesFilmic => {
                ((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14)).clamp(0.0, 1.0)
            }
            RayTracingToneMapping::Reinhard => x / (1.0 + x),
            RayTracingToneMapping::Linear => x.clamp(0.0, 1.0),
        };
    }
    out
}
