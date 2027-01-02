//! Pure-Rust GPU executor for separately submitted pixel-layer effects (`progpu_native_layer_effects`).
//!
//! Uses the six lazy-compiled split WGSL shaders (`NativeLayerEffect*.wgsl`) and supports
//! host-supplied custom WGSL fragment programs (`NativeLayerEffectProgram`), matching
//! `progpu_native_layer_effects.cpp` bit-for-bit in uniform block packing and bindings.

use super::pipelines::{EnginePipelineLayoutKind, SharedPipelineCache};
use crate::{Error, native_scene::wire, shaders};
use std::{num::NonZeroU64, sync::Arc};

const BLOCK_VECTORS: usize = 88;
const BLOCK_BYTES: u64 = (BLOCK_VECTORS * 16) as u64;
const LIGHT_START: usize = 6;
const LIGHT_VECTORS: usize = 10;
const OUTPUT_FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Rgba8Unorm;

/// Maximum kernel side for `NativeLayerEffects::convolution` (5x5 = 25 elements).
pub const LAYER_EFFECT_MAX_KERNEL_SIDE: u32 = 5;
/// Maximum number of lights for `NativeLayerEffects::lighting`.
pub const LAYER_EFFECT_MAX_LIGHTS: usize = 8;
/// Maximum extra image inputs for a custom WGSL effect program.
pub const LAYER_EFFECT_MAX_PROGRAM_IMAGES: u32 = 8;
/// Optional filtering linear sampler binding index for custom WGSL effect programs.
pub const LAYER_EFFECT_PROGRAM_LINEAR_SAMPLER_BINDING: u32 = 11;

/// Input/output views and dimensions for a layer effect pass.
pub struct LayerEffectTarget<'a> {
    /// Width of the output target in pixels.
    pub width: u32,
    /// Height of the output target in pixels.
    pub height: u32,
    /// Optional first input texture view (`RGBA8Unorm`, unfilterable load).
    pub first_view: Option<&'a wgpu::TextureView>,
    /// Optional second input texture view (`RGBA8Unorm`, unfilterable load).
    pub second_view: Option<&'a wgpu::TextureView>,
    /// Output render-attachment texture view (`RGBA8Unorm`).
    pub output_view: &'a wgpu::TextureView,
}

/// Parameters for `NativeLayerEffects::color_matrix`.
#[derive(Clone, Copy, Debug)]
pub struct LayerColorMatrixParams {
    /// Whether the input pixels are already premultiplied.
    pub premultiplied_input: bool,
    /// 5x4 color matrix rows (4 linear rows + 1 offset row).
    pub rows: [[f32; 4]; 5],
}

/// Parameters for `NativeLayerEffects::convolution`.
#[derive(Clone, Copy, Debug)]
pub struct LayerConvolutionParams {
    /// Kernel width (`1..=5`).
    pub columns: u32,
    /// Kernel height (`1..=5`).
    pub rows: u32,
    /// Gain multiplier.
    pub gain: f32,
    /// Additive bias.
    pub bias: f32,
    /// Preserve original alpha channel without convolving it.
    pub keep_alpha: bool,
    /// Clamp/repeat edge pixels instead of sampling transparent outside bounds.
    pub repeat_edges: bool,
    /// Row-major kernel weights (up to 25 elements).
    pub elements: [f32; 25],
}

/// Parameters for `NativeLayerEffects::composite`.
#[derive(Clone, Copy, Debug)]
pub struct LayerCompositeParams {
    /// Composite operation (`0` = blend, `1` = arithmetic, `2` = mask invert).
    pub operation: u32,
    /// Blend mode code when `operation == 0`.
    pub blend_mode: u32,
    /// Arithmetic coefficients `[k1, k2, k3, k4]`.
    pub k: [f32; 4],
    /// Dissolve grid bounds `[x, y, width, height]`.
    pub grid: wire::ImageRect,
    /// Dissolve grid columns.
    pub grid_columns: u32,
    /// Dissolve grid rows.
    pub grid_rows: u32,
    /// Affine transform mapping pixel coordinates to drawing coordinates.
    pub pixel_to_drawing: wire::Affine2d,
}

/// Single point or spot light description.
#[derive(Clone, Copy, Debug, Default)]
pub struct LayerLightParams {
    /// Light kind (`1` = point, `2` = spot).
    pub kind: u32,
    /// Cosine of inner spot cone half-angle.
    pub cos_inner_cone: f32,
    /// Cosine of outer spot cone half-angle.
    pub cos_outer_cone: f32,
    /// Primary RGB light color.
    pub color: [f32; 3],
    /// Outer spot RGB color.
    pub outer_color: [f32; 3],
    /// Light position in light space.
    pub position: [f32; 3],
    /// Normalized spot direction in light space.
    pub direction: [f32; 3],
    /// Constant attenuation term.
    pub attenuation_constant: f32,
    /// Linear attenuation term.
    pub attenuation_linear: f32,
    /// Quadratic attenuation term.
    pub attenuation_quadratic: f32,
    /// Minimum attenuation cutoff distance.
    pub min_cutoff: f32,
    /// Maximum attenuation cutoff distance.
    pub max_cutoff: f32,
    /// Whether `max_cutoff` is active.
    pub has_max_cutoff: bool,
    /// 3x3 matrix transforming drawing coordinates to light space.
    pub to_light: [[f32; 3]; 3],
}

/// Parameters for `NativeLayerEffects::lighting`.
#[derive(Clone, Copy, Debug)]
pub struct LayerLightingParams {
    /// Output mode (`0` = fill light map, `1` = multiply with first input).
    pub output: u32,
    /// Ambient RGB light color.
    pub constant_light: [f32; 3],
    /// Diffuse coefficient.
    pub diffuse: f32,
    /// Specular coefficient.
    pub specular: f32,
    /// Specular shininess exponent.
    pub shine: f32,
    /// Maximum light factor clamp.
    pub max_factor: f32,
    /// Affine transform mapping pixel coordinates to drawing coordinates.
    pub pixel_to_drawing: wire::Affine2d,
    /// Origin X in pixels.
    pub origin_x: i32,
    /// Origin Y in pixels.
    pub origin_y: i32,
    /// Active light count (`0..=8`).
    pub light_count: u32,
    /// Light array.
    pub lights: [LayerLightParams; LAYER_EFFECT_MAX_LIGHTS],
}

/// Parameters for `NativeLayerEffects::factor_multiply`.
#[derive(Clone, Copy, Debug)]
pub struct LayerFactorMultiplyParams {
    /// Overall factor scale.
    pub scale: f32,
    /// Affine transform mapping pixel coordinates to unit coordinates.
    pub pixel_to_unit: wire::Affine2d,
}

/// Parameters for `NativeLayerEffects::material_noise`.
#[derive(Clone, Copy, Debug)]
pub struct LayerMaterialNoiseParams {
    /// Noise opacity in `[0, 1]`.
    pub opacity: f32,
    /// RGB tint color.
    pub color: [f32; 3],
    /// Pattern origin X.
    pub origin_x: f32,
    /// Pattern origin Y.
    pub origin_y: f32,
}

#[derive(Clone, Copy)]
enum PassKind {
    ColorMatrix = 0,
    Convolution = 1,
    Composite = 2,
    Lighting = 3,
    FactorMultiply = 4,
    MaterialNoise = 5,
}

const PASS_SPECS: [(&str, &str, &str); 6] = [
    (
        "ProGPU NativeLayerEffectColorMatrix.wgsl",
        shaders::NATIVE_LAYER_EFFECT_COLOR_MATRIX,
        "fs_color_matrix",
    ),
    (
        "ProGPU NativeLayerEffectConvolution.wgsl",
        shaders::NATIVE_LAYER_EFFECT_CONVOLUTION,
        "fs_convolution",
    ),
    (
        "ProGPU NativeLayerEffectComposite.wgsl",
        shaders::NATIVE_LAYER_EFFECT_COMPOSITE,
        "fs_composite",
    ),
    (
        "ProGPU NativeLayerEffectLighting.wgsl",
        shaders::NATIVE_LAYER_EFFECT_LIGHTING,
        "fs_lighting",
    ),
    (
        "ProGPU NativeLayerEffectFactorMultiply.wgsl",
        shaders::NATIVE_LAYER_EFFECT_FACTOR_MULTIPLY,
        "fs_factor_multiply",
    ),
    (
        "ProGPU NativeLayerEffectMaterialNoise.wgsl",
        shaders::NATIVE_LAYER_EFFECT_MATERIAL_NOISE,
        "fs_material_noise",
    ),
];

/// Compiled custom WGSL layer-effect program.
pub struct NativeLayerEffectProgram {
    layout: wgpu::BindGroupLayout,
    pipeline: wgpu::RenderPipeline,
    uniforms: wgpu::Buffer,
    pass: wgpu::Buffer,
    uniform_size: u32,
    image_count: u32,
    uses_linear_sampler: bool,
}

impl NativeLayerEffectProgram {
    /// Returns whether this program binds a filtering linear sampler at `@group(0) @binding(11)`.
    #[must_use]
    pub const fn uses_linear_sampler(&self) -> bool {
        self.uses_linear_sampler
    }
}

/// Device-owned GPU executor for all six built-in split layer effects and custom WGSL programs.
pub struct NativeLayerEffects {
    device: wgpu::Device,
    queue: wgpu::Queue,
    shared_pipelines: Option<Arc<SharedPipelineCache>>,
    layout: wgpu::BindGroupLayout,
    pipeline_layout: wgpu::PipelineLayout,
    pipelines: [Option<wgpu::RenderPipeline>; 6],
    uniforms: wgpu::Buffer,
    _empty_texture: wgpu::Texture,
    empty_view: wgpu::TextureView,
    linear_sampler: wgpu::Sampler,
}

impl NativeLayerEffects {
    /// Creates a lazy-compiled layer effects executor on `(device, queue)`.
    pub fn new(device: &wgpu::Device, queue: &wgpu::Queue) -> Self {
        Self::new_inner(device, queue, None)
    }

    /// Creates a lazy-compiled layer effects executor sharing `shared_pipelines`'s pipeline cache
    /// and optional shader module factory.
    pub fn new_shared(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        shared_pipelines: Arc<SharedPipelineCache>,
    ) -> Self {
        Self::new_inner(device, queue, Some(shared_pipelines))
    }

    fn new_inner(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        shared_pipelines: Option<Arc<SharedPipelineCache>>,
    ) -> Self {
        let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("ProGPU native layer effects layout"),
            entries: &[
                uniform_entry(0, BLOCK_BYTES),
                texture_entry(1, false),
                texture_entry(2, false),
            ],
        });
        let pipeline_layout = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("ProGPU native layer effects pipeline layout"),
            bind_group_layouts: &[Some(&layout)],
            immediate_size: 0,
        });
        let uniforms = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU layer effect parameters"),
            size: BLOCK_BYTES,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let empty_texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("ProGPU layer effect empty input"),
            size: wgpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: OUTPUT_FORMAT,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let empty_view = empty_texture.create_view(&Default::default());
        let linear_sampler = device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("ProGPU layer effect program linear sampler"),
            address_mode_u: wgpu::AddressMode::ClampToEdge,
            address_mode_v: wgpu::AddressMode::ClampToEdge,
            address_mode_w: wgpu::AddressMode::ClampToEdge,
            mag_filter: wgpu::FilterMode::Linear,
            min_filter: wgpu::FilterMode::Linear,
            mipmap_filter: wgpu::MipmapFilterMode::Linear,
            ..Default::default()
        });
        Self {
            device: device.clone(),
            queue: queue.clone(),
            shared_pipelines,
            layout,
            pipeline_layout,
            pipelines: Default::default(),
            uniforms,
            _empty_texture: empty_texture,
            empty_view,
            linear_sampler,
        }
    }

    /// Runs a 5x4 color matrix pass.
    pub fn color_matrix(
        &mut self,
        target: &LayerEffectTarget<'_>,
        params: &LayerColorMatrixParams,
    ) -> Result<(), Error> {
        if target.width == 0 || target.height == 0 || target.first_view.is_none() {
            return Err(Error::InvalidInput);
        }
        let mut block = [[0.0f32; 4]; BLOCK_VECTORS];
        block[0] = [
            target.width as f32,
            target.height as f32,
            if params.premultiplied_input { 1.0 } else { 0.0 },
            0.0,
        ];
        for (i, row) in params.rows.iter().enumerate() {
            if !all_finite(row) {
                return Err(Error::InvalidInput);
            }
            block[1 + i] = *row;
        }
        self.run_builtin(PassKind::ColorMatrix, target, &block)
    }

    /// Runs a 1..5 by 1..5 convolution pass.
    pub fn convolution(
        &mut self,
        target: &LayerEffectTarget<'_>,
        params: &LayerConvolutionParams,
    ) -> Result<(), Error> {
        if target.width == 0
            || target.height == 0
            || target.first_view.is_none()
            || params.columns == 0
            || params.rows == 0
            || params.columns > LAYER_EFFECT_MAX_KERNEL_SIDE
            || params.rows > LAYER_EFFECT_MAX_KERNEL_SIDE
            || !params.gain.is_finite()
            || !params.bias.is_finite()
            || !all_finite(&params.elements)
        {
            return Err(Error::InvalidInput);
        }
        let mut block = [[0.0f32; 4]; BLOCK_VECTORS];
        block[0] = [
            target.width as f32,
            target.height as f32,
            params.columns as f32,
            params.rows as f32,
        ];
        block[1] = [
            params.gain,
            params.bias,
            if params.keep_alpha { 1.0 } else { 0.0 },
            if params.repeat_edges { 1.0 } else { 0.0 },
        ];
        for (i, &w) in params.elements.iter().enumerate() {
            block[2 + i / 4][i % 4] = w;
        }
        self.run_builtin(PassKind::Convolution, target, &block)
    }

    /// Runs a two-input blend, arithmetic, or mask-invert composite pass.
    pub fn composite(
        &mut self,
        target: &LayerEffectTarget<'_>,
        params: &LayerCompositeParams,
    ) -> Result<(), Error> {
        if target.width == 0
            || target.height == 0
            || target.first_view.is_none()
            || target.second_view.is_none()
            || params.operation > 2
            || !all_finite(&params.k)
            || !affine_finite(params.pixel_to_drawing)
            || !rect_finite(params.grid)
            || (params.operation == 0
                && params.blend_mode == 1
                && (params.grid_columns == 0
                    || params.grid_rows == 0
                    || params.grid.width <= 0.0
                    || params.grid.height <= 0.0))
        {
            return Err(Error::InvalidInput);
        }
        let mut block = [[0.0f32; 4]; BLOCK_VECTORS];
        block[0] = [
            target.width as f32,
            target.height as f32,
            params.operation as f32,
            params.blend_mode as f32,
        ];
        block[1] = params.k;
        block[2] = [
            params.grid.x,
            params.grid.y,
            params.grid.width,
            params.grid.height,
        ];
        block[3] = [
            params.grid_columns as f32,
            params.grid_rows as f32,
            0.0,
            0.0,
        ];
        put_rows(&mut block, 4, params.pixel_to_drawing);
        self.run_builtin(PassKind::Composite, target, &block)
    }

    /// Runs a point/spot lighting pass (up to 8 lights).
    pub fn lighting(
        &mut self,
        target: &LayerEffectTarget<'_>,
        params: &LayerLightingParams,
    ) -> Result<(), Error> {
        let multiply = params.output == 1;
        if target.width == 0
            || target.height == 0
            || params.output > 1
            || (multiply && target.first_view.is_none())
            || (params.light_count as usize) > LAYER_EFFECT_MAX_LIGHTS
            || !all_finite(&params.constant_light)
            || !params.diffuse.is_finite()
            || !params.specular.is_finite()
            || !params.shine.is_finite()
            || !params.max_factor.is_finite()
            || !affine_finite(params.pixel_to_drawing)
        {
            return Err(Error::InvalidInput);
        }
        let mut block = [[0.0f32; 4]; BLOCK_VECTORS];
        block[0] = [
            target.width as f32,
            target.height as f32,
            if multiply { 1.0 } else { 0.0 },
            params.light_count as f32,
        ];
        block[1] = [
            params.constant_light[0],
            params.constant_light[1],
            params.constant_light[2],
            params.max_factor,
        ];
        block[2] = [0.0, params.diffuse, params.specular, params.shine];
        put_rows(&mut block, 3, params.pixel_to_drawing);
        block[5] = [params.origin_x as f32, params.origin_y as f32, 0.0, 0.0];
        for i in 0..params.light_count as usize {
            let l = &params.lights[i];
            if (l.kind != 1 && l.kind != 2)
                || !l.cos_inner_cone.is_finite()
                || !l.cos_outer_cone.is_finite()
                || !all_finite(&l.color)
                || !all_finite(&l.outer_color)
                || !all_finite(&l.position)
                || !all_finite(&l.direction)
                || !l.attenuation_constant.is_finite()
                || !l.attenuation_linear.is_finite()
                || !l.attenuation_quadratic.is_finite()
                || !l.min_cutoff.is_finite()
                || !l.max_cutoff.is_finite()
                || !all_finite(&l.to_light[0])
                || !all_finite(&l.to_light[1])
                || !all_finite(&l.to_light[2])
            {
                return Err(Error::InvalidInput);
            }
            let at = LIGHT_START + i * LIGHT_VECTORS;
            block[at] = [l.kind as f32, l.cos_inner_cone, l.cos_outer_cone, 0.0];
            block[at + 1] = [l.color[0], l.color[1], l.color[2], 0.0];
            block[at + 2] = [l.outer_color[0], l.outer_color[1], l.outer_color[2], 0.0];
            block[at + 3] = [l.position[0], l.position[1], l.position[2], 0.0];
            block[at + 4] = [l.direction[0], l.direction[1], l.direction[2], 0.0];
            block[at + 5] = [
                l.attenuation_constant,
                l.attenuation_linear,
                l.attenuation_quadratic,
                l.min_cutoff,
            ];
            block[at + 6] = [
                l.max_cutoff,
                if l.has_max_cutoff { 1.0 } else { 0.0 },
                0.0,
                0.0,
            ];
            for r in 0..3 {
                block[at + 7 + r] = [l.to_light[r][0], l.to_light[r][1], l.to_light[r][2], 0.0];
            }
        }
        self.run_builtin(PassKind::Lighting, target, &block)
    }

    /// Runs a factor-multiply pass.
    pub fn factor_multiply(
        &mut self,
        target: &LayerEffectTarget<'_>,
        params: &LayerFactorMultiplyParams,
    ) -> Result<(), Error> {
        if target.width == 0
            || target.height == 0
            || target.first_view.is_none()
            || target.second_view.is_none()
            || !params.scale.is_finite()
            || !affine_finite(params.pixel_to_unit)
        {
            return Err(Error::InvalidInput);
        }
        let mut block = [[0.0f32; 4]; BLOCK_VECTORS];
        block[0] = [target.width as f32, target.height as f32, params.scale, 0.0];
        put_rows(&mut block, 1, params.pixel_to_unit);
        self.run_builtin(PassKind::FactorMultiply, target, &block)
    }

    /// Runs a procedural material-noise tile pass.
    pub fn material_noise(
        &mut self,
        target: &LayerEffectTarget<'_>,
        params: &LayerMaterialNoiseParams,
    ) -> Result<(), Error> {
        if target.width == 0
            || target.height == 0
            || !params.opacity.is_finite()
            || !(0.0..=1.0).contains(&params.opacity)
            || !all_finite(&params.color)
            || !params.origin_x.is_finite()
            || !params.origin_y.is_finite()
        {
            return Err(Error::InvalidInput);
        }
        let mut block = [[0.0f32; 4]; BLOCK_VECTORS];
        block[0] = [
            target.width as f32,
            target.height as f32,
            params.opacity,
            0.0,
        ];
        block[1] = [params.color[0], params.color[1], params.color[2], 1.0];
        block[2] = [params.origin_x, params.origin_y, 0.0, 0.0];
        self.run_builtin(PassKind::MaterialNoise, target, &block)
    }

    /// Compiles a custom WGSL layer-effect program (`vs_main` / `fs_main`).
    pub fn create_program(
        &self,
        wgsl: &str,
        uniform_size: u32,
        image_count: u32,
    ) -> Result<NativeLayerEffectProgram, Error> {
        self.create_program_with_sampler(wgsl, uniform_size, image_count, false)
    }

    /// Compiles a custom WGSL layer-effect program (`vs_main` / `fs_main`), optionally exposing
    /// filterable texture bindings and a linear clamp sampler at `@group(0) @binding(11)`.
    pub fn create_program_with_sampler(
        &self,
        wgsl: &str,
        uniform_size: u32,
        image_count: u32,
        uses_linear_sampler: bool,
    ) -> Result<NativeLayerEffectProgram, Error> {
        if wgsl.is_empty()
            || uniform_size == 0
            || !uniform_size.is_multiple_of(16)
            || image_count > LAYER_EFFECT_MAX_PROGRAM_IMAGES
        {
            return Err(Error::InvalidInput);
        }
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let shader = self
            .device
            .create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some("ProGPU layer effect program"),
                source: wgpu::ShaderSource::Wgsl(wgsl.into()),
            });
        let mut entries =
            Vec::with_capacity(3 + image_count as usize + usize::from(uses_linear_sampler));
        entries.push(uniform_entry(0, u64::from(uniform_size)));
        entries.push(uniform_entry(1, 16));
        for tex in 0..=image_count {
            entries.push(texture_entry(2 + tex, uses_linear_sampler));
        }
        if uses_linear_sampler {
            entries.push(linear_sampler_entry(
                LAYER_EFFECT_PROGRAM_LINEAR_SAMPLER_BINDING,
            ));
        }
        let layout = self
            .device
            .create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU layer effect program layout"),
                entries: &entries,
            });
        let pipeline_layout = self
            .device
            .create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
                label: Some("ProGPU layer effect program pipeline layout"),
                bind_group_layouts: &[Some(&layout)],
                immediate_size: 0,
            });
        let pipeline_cache = self
            .shared_pipelines
            .as_ref()
            .and_then(|p| p.pipeline_cache());
        let pipeline = create_effect_pipeline(
            &self.device,
            &pipeline_layout,
            &shader,
            &shader,
            "vs_main",
            "fs_main",
            pipeline_cache.as_deref(),
        );
        let validation_err = {
            use std::future::Future;
            let mut fut = std::pin::pin!(scope.pop());
            let mut cx = std::task::Context::from_waker(std::task::Waker::noop());
            loop {
                match fut.as_mut().poll(&mut cx) {
                    std::task::Poll::Ready(err) => break err,
                    std::task::Poll::Pending => {
                        let _ = self.device.poll(wgpu::PollType::Poll);
                    }
                }
            }
        };
        if validation_err.is_some() {
            return Err(Error::InvalidInput);
        }
        let uniforms = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU layer effect program uniforms"),
            size: u64::from(uniform_size),
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        let pass = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU layer effect program pass"),
            size: 16,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        Ok(NativeLayerEffectProgram {
            layout,
            pipeline,
            uniforms,
            pass,
            uniform_size,
            image_count,
            uses_linear_sampler,
        })
    }

    /// Runs a compiled custom WGSL program.
    pub fn run_program(
        &self,
        program: &NativeLayerEffectProgram,
        target: &LayerEffectTarget<'_>,
        uniforms: &[u8],
        pass_block: [f32; 4],
        image_views: &[&wgpu::TextureView],
    ) -> Result<(), Error> {
        let Some(first) = target.first_view else {
            return Err(Error::InvalidInput);
        };
        if target.width == 0
            || target.height == 0
            || uniforms.len() != program.uniform_size as usize
            || image_views.len() != program.image_count as usize
        {
            return Err(Error::InvalidInput);
        }
        self.queue.write_buffer(&program.uniforms, 0, uniforms);
        self.queue
            .write_buffer(&program.pass, 0, bytemuck::bytes_of(&pass_block));
        let mut entries =
            Vec::with_capacity(3 + image_views.len() + usize::from(program.uses_linear_sampler));
        entries.push(wgpu::BindGroupEntry {
            binding: 0,
            resource: program.uniforms.as_entire_binding(),
        });
        entries.push(wgpu::BindGroupEntry {
            binding: 1,
            resource: program.pass.as_entire_binding(),
        });
        entries.push(wgpu::BindGroupEntry {
            binding: 2,
            resource: wgpu::BindingResource::TextureView(first),
        });
        for (i, &view) in image_views.iter().enumerate() {
            entries.push(wgpu::BindGroupEntry {
                binding: 3 + i as u32,
                resource: wgpu::BindingResource::TextureView(view),
            });
        }
        if program.uses_linear_sampler {
            entries.push(wgpu::BindGroupEntry {
                binding: LAYER_EFFECT_PROGRAM_LINEAR_SAMPLER_BINDING,
                resource: wgpu::BindingResource::Sampler(&self.linear_sampler),
            });
        }
        self.submit_pass(
            &program.pipeline,
            &program.layout,
            &entries,
            target.output_view,
            target.width,
            target.height,
        );
        Ok(())
    }

    fn run_builtin(
        &mut self,
        kind: PassKind,
        target: &LayerEffectTarget<'_>,
        block: &[[f32; 4]; BLOCK_VECTORS],
    ) -> Result<(), Error> {
        let index = kind as usize;
        if self.pipelines[index].is_none() {
            let (label, source, entry) = PASS_SPECS[index];
            let (vs_module, fs_module) = match &self.shared_pipelines {
                Some(shared) => shared.create_render_stage_modules(
                    label,
                    source,
                    EnginePipelineLayoutKind::LayerEffect,
                    "vs_layer_effect",
                    entry,
                ),
                None => {
                    let module = Arc::new(self.device.create_shader_module(
                        wgpu::ShaderModuleDescriptor {
                            label: Some(label),
                            source: wgpu::ShaderSource::Wgsl(source.into()),
                        },
                    ));
                    (module.clone(), module)
                }
            };
            let pipeline_cache = self
                .shared_pipelines
                .as_ref()
                .and_then(|p| p.pipeline_cache());
            self.pipelines[index] = Some(create_effect_pipeline(
                &self.device,
                &self.pipeline_layout,
                &vs_module,
                &fs_module,
                "vs_layer_effect",
                entry,
                pipeline_cache.as_deref(),
            ));
        }
        self.queue
            .write_buffer(&self.uniforms, 0, bytemuck::cast_slice(block));
        let first = target.first_view.unwrap_or(&self.empty_view);
        let second = target.second_view.unwrap_or(&self.empty_view);
        let entries = [
            wgpu::BindGroupEntry {
                binding: 0,
                resource: self.uniforms.as_entire_binding(),
            },
            wgpu::BindGroupEntry {
                binding: 1,
                resource: wgpu::BindingResource::TextureView(first),
            },
            wgpu::BindGroupEntry {
                binding: 2,
                resource: wgpu::BindingResource::TextureView(second),
            },
        ];
        let pipeline = self.pipelines[index].as_ref().expect("created pipeline");
        self.submit_pass(
            pipeline,
            &self.layout,
            &entries,
            target.output_view,
            target.width,
            target.height,
        );
        Ok(())
    }

    fn submit_pass(
        &self,
        pipeline: &wgpu::RenderPipeline,
        layout: &wgpu::BindGroupLayout,
        entries: &[wgpu::BindGroupEntry<'_>],
        output: &wgpu::TextureView,
        width: u32,
        height: u32,
    ) {
        let bind_group = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU layer effect"),
            layout,
            entries,
        });
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("ProGPU layer effect encoder"),
            });
        {
            let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("ProGPU layer effect pass"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: output,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color::TRANSPARENT),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                ..Default::default()
            });
            pass.set_viewport(0.0, 0.0, width as f32, height as f32, 0.0, 1.0);
            pass.set_scissor_rect(0, 0, width, height);
            pass.set_pipeline(pipeline);
            pass.set_bind_group(0, &bind_group, &[]);
            pass.draw(0..3, 0..1);
        }
        self.queue.submit([encoder.finish()]);
    }
}

fn create_effect_pipeline(
    device: &wgpu::Device,
    layout: &wgpu::PipelineLayout,
    vs_module: &wgpu::ShaderModule,
    fs_module: &wgpu::ShaderModule,
    vertex_entry: &str,
    fragment_entry: &str,
    cache: Option<&wgpu::PipelineCache>,
) -> wgpu::RenderPipeline {
    device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some("ProGPU layer effect"),
        layout: Some(layout),
        vertex: wgpu::VertexState {
            module: vs_module,
            entry_point: Some(vertex_entry),
            compilation_options: Default::default(),
            buffers: &[],
        },
        primitive: wgpu::PrimitiveState {
            topology: wgpu::PrimitiveTopology::TriangleList,
            front_face: wgpu::FrontFace::Ccw,
            cull_mode: None,
            ..Default::default()
        },
        depth_stencil: None,
        multisample: wgpu::MultisampleState::default(),
        fragment: Some(wgpu::FragmentState {
            module: fs_module,
            entry_point: Some(fragment_entry),
            compilation_options: Default::default(),
            targets: &[Some(wgpu::ColorTargetState {
                format: OUTPUT_FORMAT,
                blend: None,
                write_mask: wgpu::ColorWrites::ALL,
            })],
        }),
        multiview_mask: None,
        cache,
    })
}

fn uniform_entry(binding: u32, size: u64) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::FRAGMENT,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Uniform,
            has_dynamic_offset: false,
            min_binding_size: NonZeroU64::new(size),
        },
        count: None,
    }
}

fn texture_entry(binding: u32, filterable: bool) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::FRAGMENT,
        ty: wgpu::BindingType::Texture {
            sample_type: wgpu::TextureSampleType::Float { filterable },
            view_dimension: wgpu::TextureViewDimension::D2,
            multisampled: false,
        },
        count: None,
    }
}

fn linear_sampler_entry(binding: u32) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::FRAGMENT,
        ty: wgpu::BindingType::Sampler(wgpu::SamplerBindingType::Filtering),
        count: None,
    }
}

#[inline]
fn all_finite(values: &[f32]) -> bool {
    values.iter().all(|v| v.is_finite())
}

#[inline]
fn affine_finite(a: wire::Affine2d) -> bool {
    a.m11.is_finite()
        && a.m12.is_finite()
        && a.m21.is_finite()
        && a.m22.is_finite()
        && a.m31.is_finite()
        && a.m32.is_finite()
}

#[inline]
fn rect_finite(r: wire::ImageRect) -> bool {
    r.x.is_finite() && r.y.is_finite() && r.width.is_finite() && r.height.is_finite()
}

#[inline]
fn put_rows(block: &mut [[f32; 4]; BLOCK_VECTORS], first: usize, a: wire::Affine2d) {
    block[first] = [a.m11, a.m21, a.m31, 0.0];
    block[first + 1] = [a.m12, a.m22, a.m32, 0.0];
}
