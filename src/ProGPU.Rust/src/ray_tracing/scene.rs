//! Scene graph, camera, PBR materials, procedural mesh builders, and curated ray tracing presets.

use crate::ray_tracing::RayTracingBackendPreference;
use std::f32::consts::PI;

/// Perspective ray tracing camera with optional thin-lens depth of field.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct RayTracingCamera {
    /// Camera eye position in world space.
    pub origin: [f32; 3],
    /// Look-at target in world space.
    pub target: [f32; 3],
    /// World up vector.
    pub up: [f32; 3],
    /// Vertical field of view in degrees.
    pub fov_y_degrees: f32,
    /// Thin-lens aperture diameter (`0.0` = sharp pinhole camera).
    pub aperture: f32,
    /// Focus plane distance for depth of field.
    pub focus_distance: f32,
}

impl Default for RayTracingCamera {
    fn default() -> Self {
        Self {
            origin: [0.0, 2.2, 6.5],
            target: [0.0, 1.0, 0.0],
            up: [0.0, 1.0, 0.0],
            fov_y_degrees: 45.0,
            aperture: 0.0,
            focus_distance: 6.5,
        }
    }
}

impl RayTracingCamera {
    /// Compute orthonormal `(forward, right, up)` camera basis vectors.
    pub fn basis(&self) -> ([f32; 3], [f32; 3], [f32; 3]) {
        let forward = normalize3(sub3(self.target, self.origin));
        let right = normalize3(cross3(forward, self.up));
        let up = cross3(right, forward);
        (forward, right, up)
    }

    /// Build a camera orbiting around `target` at spherical angles (`yaw_rad`, `pitch_rad`) and `distance`.
    pub fn orbit(
        target: [f32; 3],
        yaw_rad: f32,
        pitch_rad: f32,
        distance: f32,
        fov_y_degrees: f32,
    ) -> Self {
        let clamped_pitch = pitch_rad.clamp(-1.48, 1.48);
        let dist = distance.max(0.5);
        let cos_p = clamped_pitch.cos();
        let origin = [
            target[0] + dist * cos_p * yaw_rad.sin(),
            target[1] + dist * clamped_pitch.sin(),
            target[2] + dist * cos_p * yaw_rad.cos(),
        ];
        Self {
            origin,
            target,
            up: [0.0, 1.0, 0.0],
            fov_y_degrees,
            aperture: 0.0,
            focus_distance: dist,
        }
    }
}

/// Physically-based surface material for ray tracing.
#[derive(Clone, Copy, Debug, PartialEq)]
pub enum RayTracingMaterial {
    /// Lambertian diffuse material.
    Diffuse {
        /// Linear RGB base reflectance.
        albedo: [f32; 3],
    },
    /// Conductive metallic reflection with roughness.
    Metallic {
        /// Linear RGB metallic tint.
        albedo: [f32; 3],
        /// Surface roughness in `0.0..=1.0`.
        roughness: f32,
    },
    /// Refractive dielectric (glass / crystal / water).
    Dielectric {
        /// Linear RGB transmission tint.
        albedo: [f32; 3],
        /// Index of refraction (e.g. `1.5` for glass, `1.33` for water, `2.42` for diamond).
        ior: f32,
        /// Microfacet frosting roughness in `0.0..=0.4`.
        roughness: f32,
    },
    /// Emissive area light source.
    Emissive {
        /// Linear RGB emission color.
        color: [f32; 3],
        /// Radiance multiplier.
        intensity: f32,
    },
    /// Procedural 3D world-space checkerboard material.
    Checkerboard {
        /// Even-cell linear RGB color.
        color_a: [f32; 3],
        /// Odd-cell linear RGB color.
        color_b: [f32; 3],
        /// Spatial frequency (cells per world unit).
        scale: f32,
        /// Surface roughness.
        roughness: f32,
    },
}

/// Point or spherical area light for direct soft-shadow illumination.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct RayTracingPointLight {
    /// World-space light center.
    pub position: [f32; 3],
    /// Spherical area radius for soft shadows (`0.0` = sharp point light).
    pub radius: f32,
    /// Linear RGB light color.
    pub color: [f32; 3],
    /// Radiant intensity.
    pub intensity: f32,
}

/// Procedural sky gradient and directional sun parameters.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct RayTracingSky {
    /// Zenith linear RGB color.
    pub top_color: [f32; 3],
    /// Horizon linear RGB color.
    pub bottom_color: [f32; 3],
    /// Overall sky ambient multiplier.
    pub ambient_intensity: f32,
    /// Direction toward the sun (normalized automatically).
    pub sun_direction: [f32; 3],
    /// Angular jitter radius for soft sun shadows.
    pub sun_angular_radius: f32,
    /// Linear RGB sun color.
    pub sun_color: [f32; 3],
    /// Sun radiance multiplier.
    pub sun_intensity: f32,
}

impl Default for RayTracingSky {
    fn default() -> Self {
        Self {
            top_color: [0.16, 0.34, 0.72],
            bottom_color: [0.76, 0.85, 0.96],
            ambient_intensity: 0.95,
            sun_direction: normalize3([0.55, 0.78, 0.42]),
            sun_angular_radius: 0.04,
            sun_color: [1.0, 0.95, 0.86],
            sun_intensity: 2.8,
        }
    }
}

/// Triangle mesh geometry with smooth per-vertex normals.
#[derive(Clone, Debug, PartialEq)]
pub struct RayTracingMesh {
    /// Vertex positions in local mesh space.
    pub positions: Vec<[f32; 3]>,
    /// Per-vertex unit normals in local mesh space.
    pub normals: Vec<[f32; 3]>,
    /// Triangle index triples (`indices.len() % 3 == 0`).
    pub indices: Vec<u32>,
}

impl RayTracingMesh {
    /// Number of triangles in this mesh.
    pub fn triangle_count(&self) -> usize {
        self.indices.len() / 3
    }

    /// Build a unit cube centered at the origin with side length `size`.
    pub fn cube(size: f32) -> Self {
        let h = size * 0.5;
        let faces: [([f32; 3], [[f32; 3]; 4]); 6] = [
            (
                [0.0, 0.0, 1.0],
                [[-h, -h, h], [h, -h, h], [h, h, h], [-h, h, h]],
            ),
            (
                [0.0, 0.0, -1.0],
                [[h, -h, -h], [-h, -h, -h], [-h, h, -h], [h, h, -h]],
            ),
            (
                [1.0, 0.0, 0.0],
                [[h, -h, h], [h, -h, -h], [h, h, -h], [h, h, h]],
            ),
            (
                [-1.0, 0.0, 0.0],
                [[-h, -h, -h], [-h, -h, h], [-h, h, h], [-h, h, -h]],
            ),
            (
                [0.0, 1.0, 0.0],
                [[-h, h, h], [h, h, h], [h, h, -h], [-h, h, -h]],
            ),
            (
                [0.0, -1.0, 0.0],
                [[-h, -h, -h], [h, -h, -h], [h, -h, h], [-h, -h, h]],
            ),
        ];
        let mut positions = Vec::with_capacity(24);
        let mut normals = Vec::with_capacity(24);
        let mut indices = Vec::with_capacity(36);
        for (normal, verts) in faces {
            let base = positions.len() as u32;
            for v in verts {
                positions.push(v);
                normals.push(normal);
            }
            indices.extend_from_slice(&[base, base + 1, base + 2, base, base + 2, base + 3]);
        }
        Self {
            positions,
            normals,
            indices,
        }
    }

    /// Build an axis-aligned box with arbitrary `(width, height, depth)` centered at the origin.
    pub fn box_mesh(width: f32, height: f32, depth: f32) -> Self {
        let mut mesh = Self::cube(1.0);
        for p in &mut mesh.positions {
            p[0] *= width;
            p[1] *= height;
            p[2] *= depth;
        }
        mesh
    }

    /// Build a smooth UV sphere of radius `radius`.
    pub fn uv_sphere(radius: f32, stacks: u32, slices: u32) -> Self {
        let stacks = stacks.max(4);
        let slices = slices.max(6);
        let mut positions = Vec::new();
        let mut normals = Vec::new();
        let mut indices = Vec::new();

        for i in 0..=stacks {
            let v = i as f32 / stacks as f32;
            let phi = v * PI;
            let sin_p = phi.sin();
            let cos_p = phi.cos();
            for j in 0..=slices {
                let u = j as f32 / slices as f32;
                let theta = u * 2.0 * PI;
                let nx = sin_p * theta.cos();
                let ny = cos_p;
                let nz = sin_p * theta.sin();
                normals.push([nx, ny, nz]);
                positions.push([nx * radius, ny * radius, nz * radius]);
            }
        }
        let stride = slices + 1;
        for i in 0..stacks {
            for j in 0..slices {
                let a = i * stride + j;
                let b = a + stride;
                if i > 0 {
                    indices.extend_from_slice(&[a, a + 1, b]);
                }
                if i + 1 < stacks {
                    indices.extend_from_slice(&[a + 1, b + 1, b]);
                }
            }
        }
        Self {
            positions,
            normals,
            indices,
        }
    }

    /// Build a flat XZ plane centered at the origin facing `+Y`.
    pub fn plane_xz(width: f32, depth: f32) -> Self {
        let hw = width * 0.5;
        let hd = depth * 0.5;
        Self {
            positions: vec![
                [-hw, 0.0, hd],
                [hw, 0.0, hd],
                [hw, 0.0, -hd],
                [-hw, 0.0, -hd],
            ],
            normals: vec![[0.0, 1.0, 0.0]; 4],
            indices: vec![0, 1, 2, 0, 2, 3],
        }
    }

    /// Build a single quad from four counter-clockwise corners with flat face normal.
    pub fn quad(a: [f32; 3], b: [f32; 3], c: [f32; 3], d: [f32; 3]) -> Self {
        let n = normalize3(cross3(sub3(b, a), sub3(c, a)));
        Self {
            positions: vec![a, b, c, d],
            normals: vec![n; 4],
            indices: vec![0, 1, 2, 0, 2, 3],
        }
    }

    /// Build a faceted crystal octahedron / prism centered at the origin.
    pub fn octahedron(radius: f32, height: f32) -> Self {
        let top = [0.0, height, 0.0];
        let bot = [0.0, -height, 0.0];
        let ring = [
            [radius, 0.0, 0.0],
            [0.0, 0.0, radius],
            [-radius, 0.0, 0.0],
            [0.0, 0.0, -radius],
        ];
        let mut positions = Vec::with_capacity(24);
        let mut normals = Vec::with_capacity(24);
        let mut indices = Vec::with_capacity(24);
        for i in 0..4 {
            let p0 = ring[i];
            let p1 = ring[(i + 1) % 4];
            for (v0, v1, v2) in [(p0, top, p1), (p1, bot, p0)] {
                let n = normalize3(cross3(sub3(v1, v0), sub3(v2, v0)));
                let base = positions.len() as u32;
                positions.extend_from_slice(&[v0, v1, v2]);
                normals.extend_from_slice(&[n, n, n]);
                indices.extend_from_slice(&[base, base + 1, base + 2]);
            }
        }
        Self {
            positions,
            normals,
            indices,
        }
    }

    /// Build a smooth torus in the XZ plane centered at the origin.
    pub fn torus(major_radius: f32, minor_radius: f32, major_segs: u32, minor_segs: u32) -> Self {
        let major_segs = major_segs.max(8);
        let minor_segs = minor_segs.max(6);
        let mut positions = Vec::new();
        let mut normals = Vec::new();
        let mut indices = Vec::new();

        for i in 0..=major_segs {
            let u = (i as f32 / major_segs as f32) * 2.0 * PI;
            let (su, cu) = u.sin_cos();
            for j in 0..=minor_segs {
                let v = (j as f32 / minor_segs as f32) * 2.0 * PI;
                let (sv, cv) = v.sin_cos();
                let r = major_radius + minor_radius * cv;
                positions.push([r * cu, minor_radius * sv, r * su]);
                normals.push([cv * cu, sv, cv * su]);
            }
        }
        let stride = minor_segs + 1;
        for i in 0..major_segs {
            for j in 0..minor_segs {
                let a = i * stride + j;
                let b = a + stride;
                indices.extend_from_slice(&[a, b, a + 1, a + 1, b, b + 1]);
            }
        }
        Self {
            positions,
            normals,
            indices,
        }
    }
}

/// An instanced mesh placement in a [`RayTracingScene`].
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct RayTracingInstance {
    /// Index into [`RayTracingScene::meshes`].
    pub mesh_index: usize,
    /// Index into [`RayTracingScene::materials`].
    pub material_index: usize,
    /// Row-major 3x4 affine transform matrix mapping mesh space to world space.
    pub transform: [f32; 12],
    /// Optional 24-bit instance custom data tag.
    pub custom_data: u32,
    /// 8-bit visibility cull mask (default `0xFF`).
    pub mask: u8,
}

impl RayTracingInstance {
    /// Identity 3x4 row-major affine matrix.
    pub const IDENTITY: [f32; 12] = [1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0];

    /// Construct a translation-only 3x4 row-major affine matrix.
    pub const fn translation(x: f32, y: f32, z: f32) -> [f32; 12] {
        [1.0, 0.0, 0.0, x, 0.0, 1.0, 0.0, y, 0.0, 0.0, 1.0, z]
    }

    /// Construct a Y-axis rotation + translation 3x4 row-major affine matrix.
    pub fn translate_rotate_y(x: f32, y: f32, z: f32, angle_rad: f32) -> [f32; 12] {
        let (s, c) = angle_rad.sin_cos();
        [c, 0.0, s, x, 0.0, 1.0, 0.0, y, -s, 0.0, c, z]
    }

    /// Construct a uniform scale + Y-rotation + translation 3x4 affine matrix.
    pub fn transform_trs(
        x: f32,
        y: f32,
        z: f32,
        yaw_rad: f32,
        pitch_rad: f32,
        scale: f32,
    ) -> [f32; 12] {
        let (sy, cy) = yaw_rad.sin_cos();
        let (sp, cp) = pitch_rad.sin_cos();
        [
            cy * scale,
            sy * sp * scale,
            sy * cp * scale,
            x,
            0.0,
            cp * scale,
            -sp * scale,
            y,
            -sy * scale,
            cy * sp * scale,
            cy * cp * scale,
            z,
        ]
    }

    /// Create an instance with `transform`.
    pub const fn new(mesh_index: usize, material_index: usize, transform: [f32; 12]) -> Self {
        Self {
            mesh_index,
            material_index,
            transform,
            custom_data: 0,
            mask: 0xFF,
        }
    }
}

/// Tone-mapping operator applied after path-traced linear radiance resolution.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Hash)]
#[repr(u32)]
pub enum RayTracingToneMapping {
    /// ACES Filmic cinematic curve.
    #[default]
    AcesFilmic = 0,
    /// Reinhard global tone mapping.
    Reinhard = 1,
    /// Clamped linear (no rolloff).
    Linear = 2,
}

/// Per-frame ray tracing render configuration.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct RayTracingRenderSettings {
    /// Output width in pixels.
    pub width: u32,
    /// Output height in pixels.
    pub height: u32,
    /// Primary samples traced per pixel per frame.
    pub samples_per_frame: u32,
    /// Maximum ray bounce depth.
    pub max_bounces: u32,
    /// Progressive accumulation frame counter (`0` resets accumulation).
    pub frame_index: u32,
    /// Trace shadow rays to directional and point lights.
    pub enable_shadows: bool,
    /// Trace secondary reflection and global illumination bounces.
    pub enable_reflections: bool,
    /// Trace short-range ambient occlusion rays on primary diffuse hits.
    pub enable_ambient_occlusion: bool,
    /// Accumulate across frames when camera/scene is static.
    pub enable_accumulation: bool,
    /// Exposure multiplier before tone mapping.
    pub exposure: f32,
    /// Tone-mapping operator.
    pub tone_mapping: RayTracingToneMapping,
    /// Preferred ray tracing backend tier.
    pub backend_preference: RayTracingBackendPreference,
}

impl Default for RayTracingRenderSettings {
    fn default() -> Self {
        Self {
            width: 800,
            height: 500,
            samples_per_frame: 2,
            max_bounces: 5,
            frame_index: 0,
            enable_shadows: true,
            enable_reflections: true,
            enable_ambient_occlusion: false,
            enable_accumulation: true,
            exposure: 1.15,
            tone_mapping: RayTracingToneMapping::AcesFilmic,
            backend_preference: RayTracingBackendPreference::Auto,
        }
    }
}

impl RayTracingRenderSettings {
    /// Bitfield encoding of boolean render flags for GPU uniform buffers.
    pub const fn flags_bits(&self) -> u32 {
        let mut f = 0u32;
        if self.enable_shadows {
            f |= 1;
        }
        if self.enable_reflections {
            f |= 2;
        }
        if self.enable_ambient_occlusion {
            f |= 4;
        }
        if self.enable_accumulation {
            f |= 8;
        }
        f
    }
}

/// Complete ray tracing scene containing meshes, instances, materials, lights, sky, and camera.
#[derive(Clone, Debug, PartialEq)]
pub struct RayTracingScene {
    /// Human-readable scene title.
    pub name: String,
    /// Short description for gallery UI.
    pub description: String,
    /// Active camera.
    pub camera: RayTracingCamera,
    /// Sky and sun environment.
    pub sky: RayTracingSky,
    /// Unique mesh assets (each becomes a BLAS on hardware ray tracing tiers).
    pub meshes: Vec<RayTracingMesh>,
    /// Material table referenced by instances.
    pub materials: Vec<RayTracingMaterial>,
    /// World-space mesh instances (each becomes a TLAS instance on hardware ray tracing tiers).
    pub instances: Vec<RayTracingInstance>,
    /// Point and spherical area lights.
    pub lights: Vec<RayTracingPointLight>,
}

impl RayTracingScene {
    /// Create an empty scene with default camera and sky.
    pub fn new(name: impl Into<String>, description: impl Into<String>) -> Self {
        Self {
            name: name.into(),
            description: description.into(),
            camera: RayTracingCamera::default(),
            sky: RayTracingSky::default(),
            meshes: Vec::new(),
            materials: Vec::new(),
            instances: Vec::new(),
            lights: Vec::new(),
        }
    }

    /// Add a mesh and return its index.
    pub fn add_mesh(&mut self, mesh: RayTracingMesh) -> usize {
        let idx = self.meshes.len();
        self.meshes.push(mesh);
        idx
    }

    /// Add a material and return its index.
    pub fn add_material(&mut self, material: RayTracingMaterial) -> usize {
        let idx = self.materials.len();
        self.materials.push(material);
        idx
    }

    /// Add a mesh instance and return its index.
    pub fn add_instance(&mut self, instance: RayTracingInstance) -> usize {
        let idx = self.instances.len();
        self.instances.push(instance);
        idx
    }

    /// Add a point/area light.
    pub fn add_light(&mut self, light: RayTracingPointLight) {
        self.lights.push(light);
    }

    /// Total world-space triangle count across all instances.
    pub fn total_triangle_count(&self) -> usize {
        self.instances
            .iter()
            .filter_map(|inst| self.meshes.get(inst.mesh_index))
            .map(RayTracingMesh::triangle_count)
            .sum()
    }
}

/// Curated showcase scenes demonstrating ProGPU ray tracing capabilities.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Hash)]
pub enum RayTracingPresetScene {
    /// Classic Cornell Box with color bleeding, ceiling area light, mirror & glass spheres, and matte blocks.
    CornellBox,
    /// Reflective chrome, gold, and glass spheres over an infinite-style checkerboard studio floor.
    ReflectiveSpheres,
    /// Multi-instance BLAS/TLAS crystal prism and metallic rings showcase.
    HardwarePrismShowcase,
    /// Dielectric glass, diamond, and brushed metal studio gallery with torus and spheres.
    GlassGallery,
    /// High-instance shadow and reflection stress grid for performance telemetry.
    ShadowBenchmark,
}

impl RayTracingPresetScene {
    /// All built-in preset scenes in gallery order.
    pub const ALL: [Self; 5] = [
        Self::CornellBox,
        Self::ReflectiveSpheres,
        Self::HardwarePrismShowcase,
        Self::GlassGallery,
        Self::ShadowBenchmark,
    ];

    /// Short title for UI navigation.
    pub const fn title(self) -> &'static str {
        match self {
            Self::CornellBox => "Cornell Box GI",
            Self::ReflectiveSpheres => "Reflective Spheres",
            Self::HardwarePrismShowcase => "Prism & BLAS Showcase",
            Self::GlassGallery => "Glass & Torus Gallery",
            Self::ShadowBenchmark => "Instanced Shadow Grid",
        }
    }

    /// One-line summary of what this scene tests and demonstrates.
    pub const fn subtitle(self) -> &'static str {
        match self {
            Self::CornellBox => "Global illumination, soft area light, mirror & glass spheres",
            Self::ReflectiveSpheres => "Chrome, gold, dielectric glass, checkerboard & sun shadows",
            Self::HardwarePrismShowcase => {
                "Multi-instance BLAS/TLAS transforms, emissive accents & metals"
            }
            Self::GlassGallery => "Refractive torus, crystal spheres, studio rim lighting",
            Self::ShadowBenchmark => {
                "25 instanced primitives for BVH / BLAS throughput benchmarking"
            }
        }
    }

    /// Default orbit camera `(target, yaw_rad, pitch_rad, distance, fov_y_deg)` for interactive reset.
    pub const fn default_orbit(self) -> ([f32; 3], f32, f32, f32, f32) {
        match self {
            Self::CornellBox => ([0.0, 2.0, 0.0], 0.0, 0.02, 6.2, 42.0),
            Self::ReflectiveSpheres => ([0.0, 0.9, 0.0], 0.25, 0.24, 6.4, 44.0),
            Self::HardwarePrismShowcase => ([0.0, 1.35, 0.0], 0.55, 0.28, 6.2, 44.0),
            Self::GlassGallery => ([0.0, 1.05, 0.0], -0.45, 0.30, 5.8, 42.0),
            Self::ShadowBenchmark => ([0.0, 0.6, 0.0], 0.65, 0.48, 8.8, 45.0),
        }
    }

    /// Construct the full [`RayTracingScene`] for this preset.
    pub fn build(self) -> RayTracingScene {
        let (target, yaw, pitch, dist, fov) = self.default_orbit();
        let mut scene = match self {
            Self::CornellBox => build_cornell_box(),
            Self::ReflectiveSpheres => build_reflective_spheres(),
            Self::HardwarePrismShowcase => build_prism_showcase(),
            Self::GlassGallery => build_glass_gallery(),
            Self::ShadowBenchmark => build_shadow_benchmark(),
        };
        scene.camera = RayTracingCamera::orbit(target, yaw, pitch, dist, fov);
        scene
    }
}

fn build_cornell_box() -> RayTracingScene {
    let mut s = RayTracingScene::new(
        "Cornell Box GI",
        "Classic diffuse red/green walls, ceiling area emitter, mirror and dielectric spheres, and rotated matte boxes.",
    );
    s.sky = RayTracingSky {
        top_color: [0.22, 0.24, 0.28],
        bottom_color: [0.28, 0.27, 0.26],
        ambient_intensity: 0.75,
        sun_direction: normalize3([0.0, 1.0, 0.3]),
        sun_angular_radius: 0.05,
        sun_color: [1.0, 0.95, 0.88],
        sun_intensity: 0.0,
    };

    let white = s.add_material(RayTracingMaterial::Diffuse {
        albedo: [0.80, 0.80, 0.78],
    });
    let red = s.add_material(RayTracingMaterial::Diffuse {
        albedo: [0.78, 0.14, 0.12],
    });
    let green = s.add_material(RayTracingMaterial::Diffuse {
        albedo: [0.14, 0.68, 0.22],
    });
    let light_mat = s.add_material(RayTracingMaterial::Emissive {
        color: [1.0, 0.94, 0.84],
        intensity: 14.0,
    });
    let mirror = s.add_material(RayTracingMaterial::Metallic {
        albedo: [0.95, 0.95, 0.97],
        roughness: 0.04,
    });
    let glass = s.add_material(RayTracingMaterial::Dielectric {
        albedo: [0.97, 0.99, 1.0],
        ior: 1.5,
        roughness: 0.0,
    });
    let warm_stone = s.add_material(RayTracingMaterial::Diffuse {
        albedo: [0.86, 0.74, 0.54],
    });

    // Room bounds: x in [-2.2, 2.2], y in [0.0, 4.0], z in [-2.2, 2.2]
    let floor = s.add_mesh(RayTracingMesh::quad(
        [-2.2, 0.0, 2.2],
        [2.2, 0.0, 2.2],
        [2.2, 0.0, -2.2],
        [-2.2, 0.0, -2.2],
    ));
    let ceiling = s.add_mesh(RayTracingMesh::quad(
        [-2.2, 4.0, -2.2],
        [2.2, 4.0, -2.2],
        [2.2, 4.0, 2.2],
        [-2.2, 4.0, 2.2],
    ));
    let back = s.add_mesh(RayTracingMesh::quad(
        [-2.2, 0.0, -2.2],
        [2.2, 0.0, -2.2],
        [2.2, 4.0, -2.2],
        [-2.2, 4.0, -2.2],
    ));
    let left = s.add_mesh(RayTracingMesh::quad(
        [-2.2, 0.0, 2.2],
        [-2.2, 0.0, -2.2],
        [-2.2, 4.0, -2.2],
        [-2.2, 4.0, 2.2],
    ));
    let right = s.add_mesh(RayTracingMesh::quad(
        [2.2, 0.0, -2.2],
        [2.2, 0.0, 2.2],
        [2.2, 4.0, 2.2],
        [2.2, 4.0, -2.2],
    ));
    let area_light = s.add_mesh(RayTracingMesh::quad(
        [-0.75, 3.97, -0.75],
        [0.75, 3.97, -0.75],
        [0.75, 3.97, 0.75],
        [-0.75, 3.97, 0.75],
    ));

    let tall_box = s.add_mesh(RayTracingMesh::box_mesh(1.15, 2.25, 1.15));
    let short_box = s.add_mesh(RayTracingMesh::box_mesh(1.1, 1.05, 1.1));
    let sphere = s.add_mesh(RayTracingMesh::uv_sphere(0.68, 20, 32));

    s.add_instance(RayTracingInstance::new(
        floor,
        white,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        ceiling,
        white,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        back,
        white,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        left,
        red,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        right,
        green,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        area_light,
        light_mat,
        RayTracingInstance::IDENTITY,
    ));

    s.add_instance(RayTracingInstance::new(
        tall_box,
        white,
        RayTracingInstance::translate_rotate_y(-0.78, 1.125, -0.72, 0.32),
    ));
    s.add_instance(RayTracingInstance::new(
        short_box,
        warm_stone,
        RayTracingInstance::translate_rotate_y(0.86, 0.525, -0.58, -0.28),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere,
        mirror,
        RayTracingInstance::translation(-0.78, 2.93, -0.72),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere,
        glass,
        RayTracingInstance::translation(0.86, 1.73, -0.58),
    ));

    s.add_light(RayTracingPointLight {
        position: [0.0, 3.72, 0.0],
        radius: 0.55,
        color: [1.0, 0.94, 0.85],
        intensity: 10.5,
    });
    s
}

fn build_reflective_spheres() -> RayTracingScene {
    let mut s = RayTracingScene::new(
        "Reflective Spheres",
        "Chrome mirror, brushed gold, clear dielectric glass, and ruby matte spheres over a procedural checkerboard floor.",
    );

    let checker = s.add_material(RayTracingMaterial::Checkerboard {
        color_a: [0.88, 0.89, 0.92],
        color_b: [0.14, 0.17, 0.23],
        scale: 1.0,
        roughness: 0.2,
    });
    let chrome = s.add_material(RayTracingMaterial::Metallic {
        albedo: [0.96, 0.97, 0.99],
        roughness: 0.03,
    });
    let gold = s.add_material(RayTracingMaterial::Metallic {
        albedo: [0.98, 0.76, 0.28],
        roughness: 0.12,
    });
    let copper = s.add_material(RayTracingMaterial::Metallic {
        albedo: [0.92, 0.45, 0.30],
        roughness: 0.22,
    });
    let glass = s.add_material(RayTracingMaterial::Dielectric {
        albedo: [0.95, 0.99, 1.0],
        ior: 1.52,
        roughness: 0.0,
    });
    let cobalt = s.add_material(RayTracingMaterial::Diffuse {
        albedo: [0.16, 0.38, 0.86],
    });
    let glow = s.add_material(RayTracingMaterial::Emissive {
        color: [0.35, 0.82, 1.0],
        intensity: 8.0,
    });

    let floor = s.add_mesh(RayTracingMesh::plane_xz(28.0, 28.0));
    let sphere_lg = s.add_mesh(RayTracingMesh::uv_sphere(1.0, 22, 36));
    let sphere_md = s.add_mesh(RayTracingMesh::uv_sphere(0.72, 20, 32));
    let sphere_sm = s.add_mesh(RayTracingMesh::uv_sphere(0.36, 16, 24));

    s.add_instance(RayTracingInstance::new(
        floor,
        checker,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        sphere_lg,
        chrome,
        RayTracingInstance::translation(0.0, 1.0, -0.3),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere_md,
        gold,
        RayTracingInstance::translation(-1.85, 0.72, 0.35),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere_md,
        glass,
        RayTracingInstance::translation(1.75, 0.72, 0.55),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere_sm,
        copper,
        RayTracingInstance::translation(-0.65, 0.36, 1.45),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere_sm,
        cobalt,
        RayTracingInstance::translation(0.85, 0.36, 1.55),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere_sm,
        glow,
        RayTracingInstance::translation(0.0, 2.35, -1.6),
    ));

    s.add_light(RayTracingPointLight {
        position: [-3.5, 4.2, 3.0],
        radius: 0.45,
        color: [1.0, 0.92, 0.82],
        intensity: 14.0,
    });
    s
}

fn build_prism_showcase() -> RayTracingScene {
    let mut s = RayTracingScene::new(
        "Prism & BLAS Showcase",
        "Demonstrates shared BLAS geometry instanced through transformed TLAS entries with refractive prisms and emissive halos.",
    );
    s.sky = RayTracingSky {
        top_color: [0.06, 0.11, 0.24],
        bottom_color: [0.22, 0.28, 0.42],
        ambient_intensity: 0.8,
        sun_direction: normalize3([-0.5, 0.85, 0.5]),
        sun_angular_radius: 0.05,
        sun_color: [1.0, 0.92, 0.85],
        sun_intensity: 2.2,
    };

    let slate = s.add_material(RayTracingMaterial::Checkerboard {
        color_a: [0.16, 0.19, 0.25],
        color_b: [0.10, 0.12, 0.17],
        scale: 0.8,
        roughness: 0.15,
    });
    let crystal = s.add_material(RayTracingMaterial::Dielectric {
        albedo: [0.84, 0.96, 1.0],
        ior: 1.75,
        roughness: 0.02,
    });
    let titanium = s.add_material(RayTracingMaterial::Metallic {
        albedo: [0.85, 0.88, 0.94],
        roughness: 0.10,
    });
    let magenta_glow = s.add_material(RayTracingMaterial::Emissive {
        color: [1.0, 0.26, 0.62],
        intensity: 9.0,
    });
    let cyan_glow = s.add_material(RayTracingMaterial::Emissive {
        color: [0.18, 0.92, 1.0],
        intensity: 9.0,
    });
    let brass = s.add_material(RayTracingMaterial::Metallic {
        albedo: [0.95, 0.72, 0.34],
        roughness: 0.14,
    });

    let floor = s.add_mesh(RayTracingMesh::plane_xz(24.0, 24.0));
    let prism = s.add_mesh(RayTracingMesh::octahedron(0.95, 1.45));
    let pedestal = s.add_mesh(RayTracingMesh::box_mesh(2.4, 0.28, 2.4));
    let orb = s.add_mesh(RayTracingMesh::uv_sphere(0.32, 16, 24));
    let pillar = s.add_mesh(RayTracingMesh::box_mesh(0.45, 2.2, 0.45));

    s.add_instance(RayTracingInstance::new(
        floor,
        slate,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        pedestal,
        titanium,
        RayTracingInstance::translation(0.0, 0.14, 0.0),
    ));
    // Central glass crystal + orbiting metallic prisms sharing the same BLAS
    s.add_instance(RayTracingInstance::new(
        prism,
        crystal,
        RayTracingInstance::translate_rotate_y(0.0, 1.85, 0.0, 0.4),
    ));
    for i in 0..4 {
        let angle = (i as f32) * (PI * 0.5) + 0.4;
        let x = angle.cos() * 2.15;
        let z = angle.sin() * 2.15;
        let mat = if i % 2 == 0 { brass } else { titanium };
        s.add_instance(RayTracingInstance::new(
            prism,
            mat,
            RayTracingInstance::transform_trs(x, 0.95, z, angle, 0.25, 0.48),
        ));
    }
    s.add_instance(RayTracingInstance::new(
        pillar,
        titanium,
        RayTracingInstance::translate_rotate_y(-2.8, 1.1, -2.0, 0.2),
    ));
    s.add_instance(RayTracingInstance::new(
        pillar,
        titanium,
        RayTracingInstance::translate_rotate_y(2.8, 1.1, -2.0, -0.2),
    ));
    s.add_instance(RayTracingInstance::new(
        orb,
        magenta_glow,
        RayTracingInstance::translation(-2.8, 2.55, -2.0),
    ));
    s.add_instance(RayTracingInstance::new(
        orb,
        cyan_glow,
        RayTracingInstance::translation(2.8, 2.55, -2.0),
    ));

    s.add_light(RayTracingPointLight {
        position: [-2.6, 3.0, -1.8],
        radius: 0.35,
        color: [1.0, 0.4, 0.72],
        intensity: 10.0,
    });
    s.add_light(RayTracingPointLight {
        position: [2.6, 3.0, -1.8],
        radius: 0.35,
        color: [0.3, 0.95, 1.0],
        intensity: 10.0,
    });
    s
}

fn build_glass_gallery() -> RayTracingScene {
    let mut s = RayTracingScene::new(
        "Glass & Torus Gallery",
        "Refractive torus sculpture, nested diamond/glass lenses, and warm studio key/rim lights.",
    );
    s.sky = RayTracingSky {
        top_color: [0.12, 0.16, 0.24],
        bottom_color: [0.38, 0.34, 0.32],
        ambient_intensity: 0.85,
        sun_direction: normalize3([0.65, 0.75, 0.35]),
        sun_angular_radius: 0.06,
        sun_color: [1.0, 0.93, 0.82],
        sun_intensity: 2.0,
    };

    let marble = s.add_material(RayTracingMaterial::Checkerboard {
        color_a: [0.85, 0.83, 0.80],
        color_b: [0.68, 0.65, 0.62],
        scale: 0.75,
        roughness: 0.15,
    });
    let amber_glass = s.add_material(RayTracingMaterial::Dielectric {
        albedo: [1.0, 0.88, 0.68],
        ior: 1.54,
        roughness: 0.01,
    });
    let diamond = s.add_material(RayTracingMaterial::Dielectric {
        albedo: [0.94, 0.98, 1.0],
        ior: 2.1,
        roughness: 0.0,
    });
    let rose_gold = s.add_material(RayTracingMaterial::Metallic {
        albedo: [0.96, 0.66, 0.58],
        roughness: 0.08,
    });
    let emerald = s.add_material(RayTracingMaterial::Dielectric {
        albedo: [0.55, 0.98, 0.74],
        ior: 1.58,
        roughness: 0.02,
    });

    let floor = s.add_mesh(RayTracingMesh::plane_xz(24.0, 24.0));
    let torus = s.add_mesh(RayTracingMesh::torus(1.15, 0.34, 28, 16));
    let sphere = s.add_mesh(RayTracingMesh::uv_sphere(0.62, 20, 32));
    let cube = s.add_mesh(RayTracingMesh::cube(0.85));

    s.add_instance(RayTracingInstance::new(
        floor,
        marble,
        RayTracingInstance::IDENTITY,
    ));
    s.add_instance(RayTracingInstance::new(
        torus,
        amber_glass,
        RayTracingInstance::transform_trs(0.0, 1.25, 0.0, 0.35, 0.55, 1.0),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere,
        diamond,
        RayTracingInstance::translation(0.0, 0.62, 0.0),
    ));
    s.add_instance(RayTracingInstance::new(
        sphere,
        rose_gold,
        RayTracingInstance::translation(-1.9, 0.62, 0.5),
    ));
    s.add_instance(RayTracingInstance::new(
        cube,
        emerald,
        RayTracingInstance::translate_rotate_y(1.85, 0.425, 0.45, 0.65),
    ));

    s.add_light(RayTracingPointLight {
        position: [3.2, 4.0, 2.5],
        radius: 0.6,
        color: [1.0, 0.90, 0.78],
        intensity: 15.0,
    });
    s.add_light(RayTracingPointLight {
        position: [-3.5, 3.0, -2.5],
        radius: 0.5,
        color: [0.65, 0.85, 1.0],
        intensity: 11.0,
    });
    s
}

fn build_shadow_benchmark() -> RayTracingScene {
    let mut s = RayTracingScene::new(
        "Instanced Shadow Grid",
        "5x5 grid of alternating metallic, dielectric, and diffuse instances stressing BVH & BLAS/TLAS traversal.",
    );

    let floor_mat = s.add_material(RayTracingMaterial::Checkerboard {
        color_a: [0.80, 0.82, 0.86],
        color_b: [0.22, 0.25, 0.30],
        scale: 1.0,
        roughness: 0.2,
    });
    let palette = [
        s.add_material(RayTracingMaterial::Metallic {
            albedo: [0.95, 0.78, 0.30],
            roughness: 0.08,
        }),
        s.add_material(RayTracingMaterial::Dielectric {
            albedo: [0.92, 0.98, 1.0],
            ior: 1.5,
            roughness: 0.0,
        }),
        s.add_material(RayTracingMaterial::Diffuse {
            albedo: [0.84, 0.24, 0.22],
        }),
        s.add_material(RayTracingMaterial::Metallic {
            albedo: [0.92, 0.94, 0.98],
            roughness: 0.04,
        }),
        s.add_material(RayTracingMaterial::Diffuse {
            albedo: [0.18, 0.56, 0.88],
        }),
    ];

    let floor = s.add_mesh(RayTracingMesh::plane_xz(30.0, 30.0));
    let sphere = s.add_mesh(RayTracingMesh::uv_sphere(0.42, 14, 22));
    let cube = s.add_mesh(RayTracingMesh::cube(0.72));

    s.add_instance(RayTracingInstance::new(
        floor,
        floor_mat,
        RayTracingInstance::IDENTITY,
    ));
    for gx in 0..5 {
        for gz in 0..5 {
            let x = (gx as f32 - 2.0) * 1.35;
            let z = (gz as f32 - 2.0) * 1.35;
            let idx = gx * 5 + gz;
            let mat = palette[idx % palette.len()];
            if idx % 2 == 0 {
                s.add_instance(RayTracingInstance::new(
                    sphere,
                    mat,
                    RayTracingInstance::translation(x, 0.42, z),
                ));
            } else {
                s.add_instance(RayTracingInstance::new(
                    cube,
                    mat,
                    RayTracingInstance::translate_rotate_y(x, 0.36, z, (idx as f32) * 0.35),
                ));
            }
        }
    }

    s.add_light(RayTracingPointLight {
        position: [4.5, 5.5, 4.0],
        radius: 0.5,
        color: [1.0, 0.95, 0.88],
        intensity: 18.0,
    });
    s
}

pub(crate) fn sub3(a: [f32; 3], b: [f32; 3]) -> [f32; 3] {
    [a[0] - b[0], a[1] - b[1], a[2] - b[2]]
}

pub(crate) fn add3(a: [f32; 3], b: [f32; 3]) -> [f32; 3] {
    [a[0] + b[0], a[1] + b[1], a[2] + b[2]]
}

pub(crate) fn mul3(a: [f32; 3], s: f32) -> [f32; 3] {
    [a[0] * s, a[1] * s, a[2] * s]
}

pub(crate) fn dot3(a: [f32; 3], b: [f32; 3]) -> f32 {
    a[0] * b[0] + a[1] * b[1] + a[2] * b[2]
}

pub(crate) fn cross3(a: [f32; 3], b: [f32; 3]) -> [f32; 3] {
    [
        a[1] * b[2] - a[2] * b[1],
        a[2] * b[0] - a[0] * b[2],
        a[0] * b[1] - a[1] * b[0],
    ]
}

pub(crate) fn normalize3(v: [f32; 3]) -> [f32; 3] {
    let len_sq = dot3(v, v);
    if len_sq > 1.0e-12 {
        mul3(v, len_sq.sqrt().recip())
    } else {
        [0.0, 1.0, 0.0]
    }
}

pub(crate) fn transform_point(m: &[f32; 12], p: [f32; 3]) -> [f32; 3] {
    [
        m[0] * p[0] + m[1] * p[1] + m[2] * p[2] + m[3],
        m[4] * p[0] + m[5] * p[1] + m[6] * p[2] + m[7],
        m[8] * p[0] + m[9] * p[1] + m[10] * p[2] + m[11],
    ]
}

pub(crate) fn transform_normal(m: &[f32; 12], n: [f32; 3]) -> [f32; 3] {
    // Inverse-transpose of the upper 3x3 for general affine transforms.
    let a = m[0];
    let b = m[1];
    let c = m[2];
    let d = m[4];
    let e = m[5];
    let f = m[6];
    let g = m[8];
    let h = m[9];
    let i = m[10];
    let c00 = e * i - f * h;
    let c01 = f * g - d * i;
    let c02 = d * h - e * g;
    let c10 = c * h - b * i;
    let c11 = a * i - c * g;
    let c12 = b * g - a * h;
    let c20 = b * f - c * e;
    let c21 = c * d - a * f;
    let c22 = a * e - b * d;
    normalize3([
        c00 * n[0] + c01 * n[1] + c02 * n[2],
        c10 * n[0] + c11 * n[1] + c12 * n[2],
        c20 * n[0] + c21 * n[1] + c22 * n[2],
    ])
}
