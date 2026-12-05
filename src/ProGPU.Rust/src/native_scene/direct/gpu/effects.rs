//! Direct effects retain the original independent single and chain pools.
use super::{group::SampledTexture, *};
use std::num::NonZeroU64;

const MAX_NODES: usize = MAX_GROUP_EFFECTS as usize;
const BLUR_BYTES: usize = 16;
const SHADOW_BYTES: usize = 32;

struct BlurResources {
    layout: wgpu::BindGroupLayout,
    pipelines: [wgpu::ComputePipeline; 2],
    buffers: [wgpu::Buffer; 2],
}

struct ShadowResources {
    layout: wgpu::BindGroupLayout,
    pipeline: wgpu::ComputePipeline,
    buffer: wgpu::Buffer,
}

struct NodeBuffers {
    blur: [wgpu::Buffer; 2],
    shadow: wgpu::Buffer,
}

#[derive(Clone, Copy, Default)]
struct NodeBytes {
    blur: [Option<[u8; BLUR_BYTES]>; 2],
    shadow: Option<[u8; SHADOW_BYTES]>,
}

impl NodeBytes {
    fn changed(effect: &wire::GroupEffect, dpi: f32, old: Self) -> Self {
        let blur = [effect.sigma_x, effect.sigma_y].map(|value| {
            let mut bytes = [0; BLUR_BYTES];
            let sigma = value * dpi;
            let (sigma, radius, kernel) = if effect.kind == GROUP_EFFECT_BOX_BLUR {
                (0.0, sigma.floor().clamp(0.0, 128.0) as u32, 1u32)
            } else {
                (sigma, (sigma * 3.0).ceil().clamp(0.0, 128.0) as u32, 0)
            };
            bytes[..4].copy_from_slice(&sigma.to_le_bytes());
            bytes[4..8].copy_from_slice(&radius.to_le_bytes());
            bytes[8..12].copy_from_slice(&kernel.to_le_bytes());
            bytes
        });
        let shadow = if effect.kind == GROUP_EFFECT_DROP_SHADOW {
            let mut bytes = [0; SHADOW_BYTES];
            for (dst, value) in bytes.chunks_exact_mut(4).zip([
                effect.offset_x * dpi,
                effect.offset_y * dpi,
                0.0,
                0.0,
                effect.color_r,
                effect.color_g,
                effect.color_b,
                effect.color_a,
            ]) {
                dst.copy_from_slice(&value.to_le_bytes());
            }
            (old.shadow != Some(bytes)).then_some(bytes)
        } else {
            None
        };
        Self {
            blur: std::array::from_fn(|axis| {
                (old.blur[axis] != Some(blur[axis])).then_some(blur[axis])
            }),
            shadow,
        }
    }

    fn upload_bytes(self) -> u64 {
        self.blur.into_iter().flatten().count() as u64 * BLUR_BYTES as u64
            + u64::from(self.shadow.is_some()) * SHADOW_BYTES as u64
    }

    fn commit(&mut self, changed: Self) {
        for (old, value) in self.blur.iter_mut().zip(changed.blur) {
            if value.is_some() {
                *old = value;
            }
        }
        if changed.shadow.is_some() {
            self.shadow = changed.shadow;
        }
    }
}

#[derive(Clone)]
struct NodeBindings {
    blur: [wgpu::BindGroup; 2],
    shadow: Option<wgpu::BindGroup>,
}

struct Slots {
    textures: Vec<NativeImageTexture>,
    outputs: [Option<SampledTexture>; 3],
    generation: u32,
}

struct Program {
    source: wgpu::TextureView,
    slots: GpuOwner<Slots>,
    kinds: [u32; MAX_NODES],
    nodes: Vec<NodeBindings>,
    final_slot: usize,
}

#[derive(Clone, Copy, PartialEq)]
struct Key {
    content: u32,
    revision: u32,
    kind: u32,
    dpi: f32,
}

struct Receipt {
    key: Key,
    program: GpuOwner<Program>,
    final_slot: usize,
}

#[derive(Default)]
pub(super) struct EffectCache {
    blur: Option<GpuOwner<BlurResources>>,
    shadow: Option<GpuOwner<ShadowResources>>,
    chain_uniforms: Option<GpuOwner<[NodeBuffers; MAX_NODES]>>,
    single_slots: Option<GpuOwner<Slots>>,
    chain_slots: Option<GpuOwner<Slots>>,
    single: Option<GpuOwner<Program>>,
    chain: Option<GpuOwner<Program>>,
    single_bytes: NodeBytes,
    chain_bytes: [NodeBytes; MAX_NODES],
    // The source exposes one last-effect receipt. Retained single and chain
    // storage are independent and cannot make each other's result current.
    completed: Option<Receipt>,
}

pub(super) struct PreparedEffect {
    blur: GpuOwner<BlurResources>,
    shadow: Option<GpuOwner<ShadowResources>>,
    chain_uniforms: Option<GpuOwner<[NodeBuffers; MAX_NODES]>>,
    program: GpuOwner<Program>,
    key: Key,
    final_slot: usize,
    groups: [u32; 2],
    chain: bool,
    hit: bool,
    needs_shadow: [bool; MAX_NODES],
    writes: [NodeBytes; MAX_NODES],
}

impl EffectCache {
    #[allow(clippy::too_many_arguments)]
    pub async fn prepare(
        &self,
        pipelines: &NativePipelineCache,
        sampler: &wgpu::Sampler,
        source: &NativeImageTexture,
        state: &NativeResolvedDirectState<NativeImageTexture>,
        dpi: f32,
        content_hit: bool,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<Option<PreparedEffect>, Error> {
        let count = state.effects.len();
        if count == 0 {
            return Ok(None);
        }
        if count > MAX_NODES {
            return Err(Error::InvalidInput);
        }
        let d = pipelines.device();
        let size = source.size();
        let groups = size.map(|v| v.div_ceil(16));
        let limits = d.limits();
        if limits.max_compute_invocations_per_workgroup < 256
            || limits.max_compute_workgroup_size_x < 16
            || limits.max_compute_workgroup_size_y < 16
            || limits.max_storage_textures_per_shader_stage < 1
            || limits.max_dynamic_uniform_buffers_per_pipeline_layout < 1
            || groups
                .into_iter()
                .any(|n| n > limits.max_compute_workgroups_per_dimension)
        {
            return Err(Error::Capacity);
        }
        let kinds: [u32; MAX_NODES] =
            std::array::from_fn(|i| state.effects.get(i).map_or(0, |e| e.kind));
        let needs_shadow = kinds.map(|kind| kind == GROUP_EFFECT_DROP_SHADOW);
        let chain = count > 1;
        let old = if chain {
            self.chain.as_ref()
        } else {
            self.single.as_ref()
        };
        let old_slots = if chain {
            self.chain_slots.as_ref()
        } else {
            self.single_slots.as_ref()
        };
        let scope = d.push_error_scope(wgpu::ErrorFilter::Validation);

        // Creating either route initializes the shared Gaussian kernels and
        // their two original single-pass parameter buffers.
        let blur = self
            .blur
            .clone()
            .unwrap_or_else(|| GpuOwner::new(create_blur(d)));
        let shadow = if needs_shadow.contains(&true) {
            Some(
                self.shadow
                    .clone()
                    .unwrap_or_else(|| GpuOwner::new(create_shadow(d))),
            )
        } else {
            self.shadow.clone()
        };
        let chain_uniforms = if chain {
            Some(self.chain_uniforms.clone().unwrap_or_else(|| {
                GpuOwner::new(std::array::from_fn(|_| NodeBuffers {
                    blur: blur_buffers(d),
                    shadow: storage::uniform_buffer(
                        d,
                        "Native group chain shadow node",
                        SHADOW_BYTES as u64,
                    ),
                }))
            }))
        } else {
            self.chain_uniforms.clone()
        };
        let slot_count = if chain { 3 } else { 2 };
        let same_source = old.is_some_and(|p| &p.source == source.view());
        let same_program = same_source
            && old.is_some_and(|p| {
                if chain {
                    p.kinds == kinds
                } else {
                    !needs_shadow[0] || p.nodes[0].shadow.is_some()
                }
            });
        let program = if same_program {
            old.ok_or(Error::ResourceDomain)?.clone()
        } else {
            let slots = select_slots(
                pipelines,
                sampler,
                size,
                slot_count,
                needs_shadow[0],
                old_slots,
                metrics,
            )?;
            let blur_layout = &blur.layout;
            let mut nodes = Vec::new();
            nodes
                .try_reserve_exact(count)
                .map_err(|_| Error::Capacity)?;
            let mut current = None;
            let mut final_slot = 0;
            for (index, &compose_shadow) in needs_shadow[..count].iter().enumerate() {
                let horizontal = usize::from(current == Some(0));
                let vertical = if compose_shadow && chain {
                    (0..3)
                        .find(|&slot| slot != horizontal && Some(slot) != current)
                        .ok_or(Error::ResourceDomain)?
                } else {
                    current.unwrap_or(1)
                };
                final_slot = if compose_shadow { horizontal } else { vertical };
                let input = current.map_or(source, |slot| &slots.textures[slot]);
                let horizontal_target = &slots.textures[horizontal];
                let vertical_target = &slots.textures[vertical];
                let (buffers, shadow_buffer) = if chain {
                    let node = &chain_uniforms.as_ref().ok_or(Error::ResourceDomain)?[index];
                    (&node.blur, Some(&node.shadow))
                } else {
                    (&blur.buffers, shadow.as_ref().map(|p| &p.buffer))
                };
                let blur_bindings = if !chain && same_source {
                    // Switching one Gaussian/box pass to shadow only adds
                    // the composition binding for the existing two slots.
                    old.ok_or(Error::ResourceDomain)?.nodes[0].blur.clone()
                } else {
                    [
                        blur_binding(d, blur_layout, input, horizontal_target, &buffers[0]),
                        blur_binding(
                            d,
                            blur_layout,
                            horizontal_target,
                            vertical_target,
                            &buffers[1],
                        ),
                    ]
                };
                let shadow_binding = if compose_shadow {
                    Some(shadow_binding(
                        d,
                        &shadow.as_ref().ok_or(Error::ResourceDomain)?.layout,
                        input,
                        vertical_target,
                        &slots.textures[final_slot],
                        shadow_buffer.ok_or(Error::ResourceDomain)?,
                    ))
                } else {
                    None
                };
                nodes.push(NodeBindings {
                    blur: blur_bindings,
                    shadow: shadow_binding,
                });
                current = Some(final_slot);
            }
            GpuOwner::new(Program {
                source: source.view().clone(),
                slots,
                kinds,
                nodes,
                final_slot,
            })
        };

        let final_slot = if chain {
            program.final_slot
        } else {
            usize::from(!needs_shadow[0])
        };
        let key = Key {
            content: state.group_revision,
            revision: state.effect_chain_revision,
            kind: kinds[count - 1],
            dpi,
        };
        let hit = content_hit
            && key.content != 0
            && self.completed.as_ref().is_some_and(|last| {
                last.key == key
                    && last.final_slot == final_slot
                    && GpuOwner::ptr_eq(&last.program, &program)
            });
        let mut writes = [NodeBytes::default(); MAX_NODES];
        if !hit {
            for (index, effect) in state.effects.iter().enumerate() {
                let previous = if chain {
                    self.chain_bytes[index]
                } else {
                    self.single_bytes
                };
                writes[index] = NodeBytes::changed(effect, dpi, previous);
            }
        }
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        metrics.layer.effect_kind = key.kind;
        metrics.layer.effect_revision = key.revision;
        metrics.layer.effect_chain_revision = key.revision;
        metrics.layer.effect_count = count as u32;
        metrics.layer.effect_texture_generation = program.slots.generation;
        metrics.layer.effect_allocation_count = program.slots.generation;
        metrics.layer.effect_texture_bytes = texture_bytes(size) * slot_count as u64;
        metrics.effect_uniform_upload_bytes =
            writes.iter().copied().map(NodeBytes::upload_bytes).sum();
        metrics.layer.effect_uniform_upload_bytes = metrics.effect_uniform_upload_bytes;
        metrics.effect_cache_hit = hit;
        metrics.layer.effect_cache_hit = u32::from(hit);
        Ok(Some(PreparedEffect {
            blur,
            shadow,
            chain_uniforms,
            program,
            key,
            final_slot,
            groups,
            chain,
            hit,
            needs_shadow,
            writes,
        }))
    }

    pub fn commit(&mut self, source: &wgpu::TextureView, prepared: Option<&PreparedEffect>) {
        // A dormant pool keeps storage but releases bindings to a replaced
        // group capture. Earlier commands retain those exact bindings.
        if self.single.as_ref().is_some_and(|p| &p.source != source) {
            self.single = None;
        }
        if self.chain.as_ref().is_some_and(|p| &p.source != source) {
            self.chain = None;
        }
        let Some(effect) = prepared else {
            self.completed = None;
            return;
        };
        self.blur = Some(effect.blur.clone());
        self.shadow = effect.shadow.clone();
        self.chain_uniforms = effect.chain_uniforms.clone();
        if effect.chain {
            self.chain_slots = Some(effect.program.slots.clone());
            self.chain = Some(effect.program.clone());
            for (bytes, changed) in self.chain_bytes.iter_mut().zip(effect.writes) {
                bytes.commit(changed);
            }
        } else {
            self.single_slots = Some(effect.program.slots.clone());
            self.single = Some(effect.program.clone());
            self.single_bytes.commit(effect.writes[0]);
        }
        self.completed = (effect.key.content != 0).then(|| Receipt {
            key: effect.key,
            program: effect.program.clone(),
            final_slot: effect.final_slot,
        });
    }
}

impl PreparedEffect {
    pub fn output(&self) -> Result<&SampledTexture, Error> {
        self.program.slots.outputs[self.final_slot]
            .as_ref()
            .ok_or(Error::ResourceDomain)
    }

    pub fn hit(&self) -> bool {
        self.hit
    }

    pub fn encode(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<(), Error> {
        if self.hit {
            return Ok(());
        }
        for (index, node) in self.program.nodes.iter().enumerate() {
            for (pipeline, binding) in self.blur.pipelines.iter().zip(&node.blur) {
                dispatch(encoder, pipeline, binding, self.groups);
                metrics.effect_passes += 1;
            }
            if self.needs_shadow[index] {
                let pipeline = &self.shadow.as_ref().ok_or(Error::ResourceDomain)?.pipeline;
                let binding = node.shadow.as_ref().ok_or(Error::ResourceDomain)?;
                dispatch(encoder, pipeline, binding, self.groups);
                metrics.effect_passes += 1;
            }
        }
        metrics.layer.effect_pass_count = metrics.effect_passes;
        Ok(())
    }

    pub fn write(&self, queue: &wgpu::Queue) {
        for (index, changed) in self.writes[..self.program.nodes.len()].iter().enumerate() {
            let (blur, shadow) = if self.chain {
                let node = &self
                    .chain_uniforms
                    .as_ref()
                    .expect("prepared chain uniforms")[index];
                (&node.blur, Some(&node.shadow))
            } else {
                (&self.blur.buffers, self.shadow.as_ref().map(|p| &p.buffer))
            };
            for (buffer, bytes) in blur.iter().zip(&changed.blur) {
                if let Some(bytes) = bytes {
                    queue.write_buffer(buffer, 0, bytes);
                }
            }
            if let (Some(buffer), Some(bytes)) = (shadow, &changed.shadow) {
                queue.write_buffer(buffer, 0, bytes);
            }
        }
    }
}

impl GpuMemoryOwner for BlurResources {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.buffers.as_slice().visit_gpu_memory(inventory)
    }
}

impl GpuMemoryOwner for ShadowResources {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        inventory.buffer(&self.buffer)
    }
}

impl GpuMemoryOwner for NodeBuffers {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.blur.as_slice().visit_gpu_memory(inventory)?;
        inventory.buffer(&self.shadow)
    }
}

impl GpuMemoryOwner for Slots {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        for texture in &self.textures {
            inventory.texture(texture.texture())?;
        }
        Ok(())
    }
}

impl GpuMemoryOwner for EffectCache {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.blur.visit_gpu_memory(inventory)?;
        self.shadow.visit_gpu_memory(inventory)?;
        if let Some(buffers) = &self.chain_uniforms {
            buffers.as_slice().visit_gpu_memory(inventory)?;
        }
        self.single_slots.visit_gpu_memory(inventory)?;
        self.chain_slots.visit_gpu_memory(inventory)
    }
}

impl GpuMemoryOwner for PreparedEffect {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.blur.visit_gpu_memory(inventory)?;
        self.shadow.visit_gpu_memory(inventory)?;
        if let Some(buffers) = &self.chain_uniforms {
            buffers.as_slice().visit_gpu_memory(inventory)?;
        }
        self.program.slots.visit_gpu_memory(inventory)
    }
}

fn select_slots(
    pipelines: &NativePipelineCache,
    sampler: &wgpu::Sampler,
    size: [u32; 2],
    count: usize,
    single_shadow: bool,
    previous: Option<&GpuOwner<Slots>>,
    metrics: &mut NativeDirectRenderMetrics,
) -> Result<GpuOwner<Slots>, Error> {
    let old = previous.filter(|p| p.textures[0].size() == size);
    if let Some(old) = old
        && (!single_shadow || old.outputs[0].is_some())
    {
        return Ok(old.clone());
    }
    let (textures, mut outputs, generation) = if let Some(old) = old {
        (old.textures.clone(), old.outputs.clone(), old.generation)
    } else {
        let mut textures = Vec::new();
        textures
            .try_reserve_exact(count)
            .map_err(|_| Error::Capacity)?;
        for _ in 0..count {
            textures.push(texture(
                pipelines.device(),
                size,
                wgpu::TextureFormat::Rgba8Unorm,
                wgpu::TextureUsages::STORAGE_BINDING,
            )?);
        }
        metrics.texture_allocations += count as u64;
        metrics.texture_bytes += texture_bytes(size) * count as u64;
        (
            textures,
            Default::default(),
            previous.map_or(1, |p| p.generation.wrapping_add(1)),
        )
    };
    for (index, image) in textures.iter().enumerate() {
        if (count == 3 || index == 1 || single_shadow) && outputs[index].is_none() {
            outputs[index] = Some(SampledTexture::new(pipelines, sampler, image.clone()));
        }
    }
    Ok(GpuOwner::new(Slots {
        textures,
        outputs,
        generation,
    }))
}

fn blur_buffers(device: &wgpu::Device) -> [wgpu::Buffer; 2] {
    [
        storage::uniform_buffer(
            device,
            "Native direct horizontal Gaussian parameters",
            BLUR_BYTES as u64,
        ),
        storage::uniform_buffer(
            device,
            "Native direct vertical Gaussian parameters",
            BLUR_BYTES as u64,
        ),
    ]
}

fn create_blur(device: &wgpu::Device) -> BlurResources {
    let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("Native direct common Gaussian layout"),
        entries: &[
            texture_layout(0, false),
            texture_layout(1, true),
            uniform_layout(2, BLUR_BYTES),
        ],
    });
    let pipeline_layout = create_pipeline_layout(device, &layout);
    let pipelines = [
        crate::shaders::BLUR_HORIZONTAL,
        crate::shaders::BLUR_VERTICAL,
    ]
    .map(|source| kernel(device, &pipeline_layout, source));
    BlurResources {
        layout,
        pipelines,
        buffers: blur_buffers(device),
    }
}

fn create_shadow(device: &wgpu::Device) -> ShadowResources {
    let layout = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
        label: Some("Native direct drop-shadow layout"),
        entries: &[
            texture_layout(0, false),
            texture_layout(1, false),
            texture_layout(2, true),
            uniform_layout(3, SHADOW_BYTES),
        ],
    });
    let pipeline = kernel(
        device,
        &create_pipeline_layout(device, &layout),
        crate::shaders::DROP_SHADOW,
    );
    let buffer = storage::uniform_buffer(
        device,
        "Native direct shadow parameters",
        SHADOW_BYTES as u64,
    );
    ShadowResources {
        layout,
        pipeline,
        buffer,
    }
}

fn create_pipeline_layout(
    d: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
) -> wgpu::PipelineLayout {
    d.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
        label: Some("Native direct effect slots"),
        bind_group_layouts: &[Some(layout)],
        immediate_size: 0,
    })
}

fn texture_layout(binding: u32, storage: bool) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::COMPUTE,
        ty: if storage {
            wgpu::BindingType::StorageTexture {
                access: wgpu::StorageTextureAccess::WriteOnly,
                format: wgpu::TextureFormat::Rgba8Unorm,
                view_dimension: wgpu::TextureViewDimension::D2,
            }
        } else {
            wgpu::BindingType::Texture {
                sample_type: wgpu::TextureSampleType::Float { filterable: true },
                view_dimension: wgpu::TextureViewDimension::D2,
                multisampled: false,
            }
        },
        count: None,
    }
}

fn uniform_layout(binding: u32, size: usize) -> wgpu::BindGroupLayoutEntry {
    wgpu::BindGroupLayoutEntry {
        binding,
        visibility: wgpu::ShaderStages::COMPUTE,
        ty: wgpu::BindingType::Buffer {
            ty: wgpu::BufferBindingType::Uniform,
            has_dynamic_offset: true,
            min_binding_size: NonZeroU64::new(size as u64),
        },
        count: None,
    }
}

fn kernel(
    d: &wgpu::Device,
    layout: &wgpu::PipelineLayout,
    source: &'static str,
) -> wgpu::ComputePipeline {
    let shader = d.create_shader_module(wgpu::ShaderModuleDescriptor {
        label: Some("Native original effect WGSL"),
        source: wgpu::ShaderSource::Wgsl(source.into()),
    });
    d.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
        label: Some("Native direct effect"),
        layout: Some(layout),
        module: &shader,
        entry_point: Some("main"),
        compilation_options: Default::default(),
        cache: None,
    })
}

fn view_entry(binding: u32, source: &NativeImageTexture) -> wgpu::BindGroupEntry<'_> {
    wgpu::BindGroupEntry {
        binding,
        resource: wgpu::BindingResource::TextureView(source.view()),
    }
}

fn blur_binding(
    device: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    input: &NativeImageTexture,
    output: &NativeImageTexture,
    uniforms: &wgpu::Buffer,
) -> wgpu::BindGroup {
    bind(
        device,
        layout,
        &[
            view_entry(0, input),
            view_entry(1, output),
            entry(2, uniforms),
        ],
    )
}

fn shadow_binding(
    device: &wgpu::Device,
    layout: &wgpu::BindGroupLayout,
    input: &NativeImageTexture,
    blurred: &NativeImageTexture,
    output: &NativeImageTexture,
    uniforms: &wgpu::Buffer,
) -> wgpu::BindGroup {
    bind(
        device,
        layout,
        &[
            view_entry(0, input),
            view_entry(1, blurred),
            view_entry(2, output),
            entry(3, uniforms),
        ],
    )
}

fn dispatch(
    encoder: &mut wgpu::CommandEncoder,
    pipeline: &wgpu::ComputePipeline,
    binding: &wgpu::BindGroup,
    groups: [u32; 2],
) {
    let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
        label: Some("Native direct original effect pass"),
        timestamp_writes: None,
    });
    pass.set_pipeline(pipeline);
    pass.set_bind_group(0, binding, &[0]);
    pass.dispatch_workgroups(groups[0], groups[1], 1);
}
