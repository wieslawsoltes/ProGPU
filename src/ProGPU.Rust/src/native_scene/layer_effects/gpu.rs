//! Device-bound shader resources and explicit queue-order submission.
use super::{NativeLayerEffect, NativeLayerEffectParameters};
use crate::{
    native_scene::{
        engine_gpu::NativeRenderAttachment,
        engine_resources::NativeImageTexture,
        execution::NativeTargetFormat,
        wire::{LAYER_EFFECT_MAX_PROGRAM_IMAGES, constants::*},
    },
    shaders,
    submission::retain_submitted,
};
use std::{
    num::NonZeroU64,
    sync::Arc,
    thread::{self, ThreadId},
};

mod program;
pub use program::NativeLayerEffectProgram;

const FORMAT: wgpu::TextureFormat = wgpu::TextureFormat::Rgba8Unorm;
const BUILTIN_COUNT: usize = 6;

/// Original entry-point status, including the independent thread and loss gates.
#[derive(Debug, thiserror::Error)]
pub enum NativeLayerEffectError {
    /// The renderer belongs to a different owner thread.
    #[error("layer effects must run on their owner thread")]
    WrongThread,
    /// The render host marked the device lost.
    #[error("the layer-effect device was lost")]
    DeviceLost,
    /// A target, descriptor, or texture input failed admission.
    #[error("invalid layer-effect target or parameters")]
    InvalidInput,
    /// A supplied owner belongs to another device or renderer.
    #[error("the layer-effect resource belongs to another device or renderer")]
    ResourceDomain,
    /// The program requirements exceed the device or original contract limits.
    #[error("layer-effect resource capacity exceeded")]
    Capacity,
    /// WebGPU rejected a layer-effect resource or operation.
    #[error("WebGPU rejected the layer effect: {0}")]
    Gpu(#[from] wgpu::Error),
}

impl NativeLayerEffectError {
    /// Convert this error into the corresponding original native status.
    pub fn status(&self) -> u32 {
        match self {
            Self::WrongThread => STATUS_WRONG_THREAD,
            Self::DeviceLost => STATUS_DEVICE_LOST,
            Self::InvalidInput | Self::ResourceDomain => STATUS_INVALID_ARGUMENT,
            Self::Capacity | Self::Gpu(wgpu::Error::OutOfMemory { .. }) => STATUS_OUT_OF_MEMORY,
            Self::Gpu(_) => STATUS_INTERNAL_ERROR,
        }
    }
}

/// The real output attachment, optional actual input views, and the original
/// top-left pixel area. The draw clears the entire attachment. Built-in shaders
/// select the area through their parameter block. Programs supply their own
/// pass coordinates and coverage using the unchanged host pass block.
#[derive(Clone, Copy, Debug)]
pub struct NativeLayerEffectTarget<'a> {
    /// Width and height of the top-left effect region, in physical pixels.
    pub area: [u32; 2],
    /// Actual single-sample render attachment receiving the effect.
    pub output: &'a NativeRenderAttachment,
    /// First source texture, required by content-dependent operations.
    pub first: Option<&'a NativeImageTexture>,
    /// Second source texture, required by two-input built-in operations.
    pub second: Option<&'a NativeImageTexture>,
}

/// Receipt for one actual graphics pass and the parameter bytes written for it.
#[derive(Clone, Debug)]
pub struct NativeLayerEffectSubmission {
    /// Submission index on the actual device queue.
    pub index: Option<wgpu::SubmissionIndex>,
    /// Total number of uniform bytes written for this pass.
    pub uniform_upload_bytes: u64,
    /// Whether this pass created the built-in pipeline it used.
    pub pipeline_created: bool,
}

/// The original separately submitted pixel-effect engine. All entry points use
/// the same device queue, and each call publishes only one finished pass. The
/// shared built-in parameter buffer can be written again immediately after
/// submitting its reader, since each write is ordered after earlier submissions.
pub struct NativeLayerEffectRenderer {
    device: wgpu::Device,
    queue: wgpu::Queue,
    identity: Arc<()>,
    owner: ThreadId,
    lost: bool,
    shader: wgpu::ShaderModule,
    layout: wgpu::BindGroupLayout,
    pipeline_layout: wgpu::PipelineLayout,
    pipelines: [Option<wgpu::RenderPipeline>; BUILTIN_COUNT],
    uniforms: wgpu::Buffer,
    _empty_texture: wgpu::Texture,
    empty_view: wgpu::TextureView,
}

impl NativeLayerEffectRenderer {
    /// `device` and `queue` are the pair supplied by the actual render host.
    pub async fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
    ) -> Result<Self, NativeLayerEffectError> {
        let owner = thread::current().id();
        let uniform_size = NativeLayerEffectParameters::BYTE_SIZE as u64;
        admit_limits(device, uniform_size, 1, 2)?;
        checked_gpu(device, || {
            let shader = create_shader(device, "ProGPU LayerEffects.wgsl", shaders::LAYER_EFFECTS);
            let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                label: Some("ProGPU built-in layer-effect bindings"),
                entries: &[
                    uniform_layout(0, uniform_size),
                    texture_layout(1),
                    texture_layout(2),
                ],
            });
            let pipeline_layout = create_pipeline_layout(device, &layout);
            let uniforms = create_uniform_buffer(device, uniform_size);
            let empty_texture = device.create_texture(&wgpu::TextureDescriptor {
                label: Some("ProGPU layer-effect empty input"),
                size: wgpu::Extent3d {
                    width: 1,
                    height: 1,
                    depth_or_array_layers: 1,
                },
                mip_level_count: 1,
                sample_count: 1,
                dimension: wgpu::TextureDimension::D2,
                format: FORMAT,
                usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
                view_formats: &[],
                texture_binding_view_dimension: None,
            });
            let empty_view = empty_texture.create_view(&Default::default());
            Self {
                device: device.clone(),
                queue: queue.clone(),
                identity: Arc::new(()),
                owner,
                lost: false,
                shader,
                layout,
                pipeline_layout,
                pipelines: Default::default(),
                uniforms,
                _empty_texture: empty_texture,
                empty_view,
            }
        })
        .await
    }

    /// Exclusive Rust access supplies the native quiescence requirement. This
    /// operation changes only the owner thread, including after device loss.
    pub fn adopt_owner_thread(&mut self) {
        self.owner = thread::current().id();
    }

    /// Terminal owner-thread notification. Existing submissions keep their real
    /// leases and the host creates a new renderer for a replacement device.
    pub fn mark_device_lost(&mut self) -> Result<(), NativeLayerEffectError> {
        self.require_owner()?;
        self.lost = true;
        Ok(())
    }

    /// Report whether the owner marked this renderer's device lost.
    pub fn is_device_lost(&self) -> bool {
        self.lost
    }

    /// Submit an original built-in effect after the work that produced its inputs.
    pub async fn run(
        &mut self,
        target: NativeLayerEffectTarget<'_>,
        effect: NativeLayerEffect<'_>,
    ) -> Result<NativeLayerEffectSubmission, NativeLayerEffectError> {
        self.require_live()?;
        self.admit_target(target)?;
        let inputs = [target.first, target.second];
        let bytes = effect
            .parameters(target.area, inputs.map(|input| input.is_some()))
            .map_err(|_| NativeLayerEffectError::InvalidInput)?
            .to_bytes();
        for input in inputs.into_iter().flatten() {
            self.admit_input(target.output, input)?;
        }
        let (index, fragment) = builtin(effect);
        let (pipeline, commands) = checked_gpu(&self.device, || {
            let pipeline = self.pipelines[index].as_ref().map_or_else(
                || {
                    create_pipeline(
                        &self.device,
                        &self.pipeline_layout,
                        &self.shader,
                        "vs_layer_effect",
                        fragment,
                    )
                },
                Clone::clone,
            );
            let views =
                inputs.map(|input| input.map_or(&self.empty_view, NativeImageTexture::view));
            let entries = [
                uniform_binding(0, &self.uniforms),
                view_binding(1, views[0]),
                view_binding(2, views[1]),
            ];
            let commands = encode_pass(
                &self.device,
                &pipeline,
                &self.layout,
                &entries,
                target.output.view(),
            );
            (pipeline, commands)
        })
        .await?;
        self.require_live()?;

        let submission = checked_gpu(&self.device, || {
            self.queue.write_buffer(&self.uniforms, 0, &bytes);
            let submission = self.queue.submit([commands]);
            retain_submitted(
                &self.queue,
                (target.output.clone(), inputs.map(|input| input.cloned())),
            );
            submission
        })
        .await?;

        let pipeline_created = self.pipelines[index].is_none();
        self.pipelines[index] = Some(pipeline);
        Ok(NativeLayerEffectSubmission {
            index: submission,
            uniform_upload_bytes: bytes.len() as u64,
            pipeline_created,
        })
    }

    fn admit_target(
        &self,
        target: NativeLayerEffectTarget<'_>,
    ) -> Result<(), NativeLayerEffectError> {
        if target.area.contains(&0) || target.output.format() != NativeTargetFormat::Rgba8Unorm {
            return Err(NativeLayerEffectError::InvalidInput);
        }
        if target.output.device() != &self.device {
            return Err(NativeLayerEffectError::ResourceDomain);
        }
        Ok(())
    }

    fn admit_input(
        &self,
        output: &NativeRenderAttachment,
        input: &NativeImageTexture,
    ) -> Result<(), NativeLayerEffectError> {
        if input.device() != &self.device || input.view().texture() != input.texture() {
            return Err(NativeLayerEffectError::ResourceDomain);
        }
        // Distinct views can select disjoint subresources of one texture.
        // WebGPU validates overlap at the actual bound subresource level.
        if input.view() == output.view() {
            return Err(NativeLayerEffectError::InvalidInput);
        }
        Ok(())
    }

    fn require_owner(&self) -> Result<(), NativeLayerEffectError> {
        if self.owner != thread::current().id() {
            return Err(NativeLayerEffectError::WrongThread);
        }
        Ok(())
    }

    fn require_live(&self) -> Result<(), NativeLayerEffectError> {
        self.require_owner()?;
        if self.lost {
            return Err(NativeLayerEffectError::DeviceLost);
        }
        Ok(())
    }
}

fn builtin(effect: NativeLayerEffect<'_>) -> (usize, &'static str) {
    match effect {
        NativeLayerEffect::ColorMatrix(_) => (0, "fs_color_matrix"),
        NativeLayerEffect::Convolution(_) => (1, "fs_convolution"),
        NativeLayerEffect::Composite(_) => (2, "fs_composite"),
        NativeLayerEffect::Lighting(_) => (3, "fs_lighting"),
        NativeLayerEffect::FactorMultiply(_) => (4, "fs_factor_multiply"),
        NativeLayerEffect::MaterialNoise(_) => (5, "fs_material_noise"),
    }
}

fn admit_limits(
    device: &wgpu::Device,
    uniform_bytes: u64,
    uniforms: u32,
    textures: u32,
) -> Result<(), NativeLayerEffectError> {
    let limits = device.limits();
    if uniform_bytes > limits.max_uniform_buffer_binding_size
        || uniform_bytes > limits.max_buffer_size
        || uniforms > limits.max_uniform_buffers_per_shader_stage
        || textures > limits.max_sampled_textures_per_shader_stage
        || uniforms + textures > limits.max_bindings_per_bind_group
    {
        return Err(NativeLayerEffectError::Capacity);
    }
    Ok(())
}

fn uniform_layout(binding: u32, size: u64) -> wgpu::BindGroupLayoutEntry {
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

fn texture_layout(binding: u32) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::FRAGMENT,
        ty: wgpu::BindingType::Texture {
            sample_type: wgpu::TextureSampleType::Float { filterable: false },
            view_dimension: wgpu::TextureViewDimension::D2,
            multisampled: false,
        },
        count: None,
    }
}

fn uniform_binding(binding: u32, buffer: &wgpu::Buffer) -> wgpu::BindGroupEntry<'_> {
    wgpu::BindGroupEntry {
        binding,
        resource: buffer.as_entire_binding(),
    }
}

fn view_binding(binding: u32, view: &wgpu::TextureView) -> wgpu::BindGroupEntry<'_> {
    wgpu::BindGroupEntry {
        binding,
        resource: wgpu::BindingResource::TextureView(view),
    }
}

fn create_uniform_buffer(device: &wgpu::Device, size: u64) -> wgpu::Buffer {
    device.create_buffer(&wgpu::BufferDescriptor {
        label: Some("ProGPU layer-effect parameters"),
        size,
        usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
        mapped_at_creation: false,
    })
}

fn create_shader(device: &wgpu::Device, label: &str, wgsl: &str) -> wgpu::ShaderModule {
    device.create_shader_module(wgpu::ShaderModuleDescriptor {
        label: Some(label),
        source: wgpu::ShaderSource::Wgsl(wgsl.into()),
    })
}

fn create_pipeline_layout(
    device: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
) -> wgpu::PipelineLayout {
    device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
        label: Some("ProGPU layer-effect pipeline layout"),
        bind_group_layouts: &[Some(layout)],
        immediate_size: 0,
    })
}

fn create_pipeline(
    device: &wgpu::Device,
    layout: &wgpu::PipelineLayout,
    shader: &wgpu::ShaderModule,
    vertex: &'static str,
    fragment: &'static str,
) -> wgpu::RenderPipeline {
    device.create_render_pipeline(&wgpu::RenderPipelineDescriptor {
        label: Some("ProGPU layer-effect pipeline"),
        layout: Some(layout),
        vertex: wgpu::VertexState {
            module: shader,
            entry_point: Some(vertex),
            compilation_options: Default::default(),
            buffers: &[],
        },
        primitive: wgpu::PrimitiveState::default(),
        depth_stencil: None,
        multisample: wgpu::MultisampleState::default(),
        fragment: Some(wgpu::FragmentState {
            module: shader,
            entry_point: Some(fragment),
            compilation_options: Default::default(),
            targets: &[Some(wgpu::ColorTargetState {
                format: FORMAT,
                blend: None,
                write_mask: wgpu::ColorWrites::ALL,
            })],
        }),
        multiview_mask: None,
        cache: None,
    })
}

fn encode_pass(
    device: &wgpu::Device,
    pipeline: &wgpu::RenderPipeline,
    layout: &wgpu::BindGroupLayout,
    entries: &[wgpu::BindGroupEntry<'_>],
    output: &wgpu::TextureView,
) -> wgpu::CommandBuffer {
    let bindings = device.create_bind_group(&wgpu::BindGroupDescriptor {
        label: Some("ProGPU layer-effect pass bindings"),
        layout,
        entries,
    });
    let mut encoder = device.create_command_encoder(&wgpu::CommandEncoderDescriptor {
        label: Some("ProGPU layer-effect encoder"),
    });
    {
        let mut pass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
            label: Some("ProGPU layer-effect pass"),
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
        pass.set_pipeline(pipeline);
        pass.set_bind_group(0, &bindings, &[]);
        pass.draw(0..3, 0..1);
    }
    encoder.finish()
}

/// Pop every scope before awaiting so browser interleaving cannot capture
/// unrelated work between polls. GPU preparation failures stay unpublished.
async fn checked_gpu<T>(
    device: &wgpu::Device,
    operation: impl FnOnce() -> T,
) -> Result<T, NativeLayerEffectError> {
    let memory = device.push_error_scope(wgpu::ErrorFilter::OutOfMemory);
    let internal = device.push_error_scope(wgpu::ErrorFilter::Internal);
    let validation = device.push_error_scope(wgpu::ErrorFilter::Validation);
    let result = operation();
    let validation = validation.pop();
    let internal = internal.pop();
    let memory = memory.pop();
    let validation = validation.await;
    let internal = internal.await;
    let memory = memory.await;
    match validation.or(internal).or(memory) {
        Some(error) => Err(NativeLayerEffectError::Gpu(error)),
        None => Ok(result),
    }
}
