//! Host WGSL program layouts and their actual ordered uniform writes.
use super::*;

/// An admitted program owns its exact original uniform slots and pipeline.
/// The creating renderer's identity controls use and keeps the queue order.
#[derive(Debug)]
pub struct NativeLayerEffectProgram {
    identity: Arc<()>,
    layout: wgpu::BindGroupLayout,
    pipeline: wgpu::RenderPipeline,
    uniforms: wgpu::Buffer,
    pass: wgpu::Buffer,
    uniform_size: u32,
    image_count: usize,
}

impl NativeLayerEffectProgram {
    /// Number of bytes expected in the program's caller uniform block.
    pub fn uniform_size(&self) -> u32 {
        self.uniform_size
    }

    /// Number of external texture bindings following the content input.
    pub fn image_count(&self) -> usize {
        self.image_count
    }
}

const PROGRAM_BINDINGS: usize = 3 + LAYER_EFFECT_MAX_PROGRAM_IMAGES;

impl NativeLayerEffectRenderer {
    /// Compile the supplied WGSL with the original vertex and fragment entries.
    /// Group zero holds the uniform bytes, the 16-byte pass block, content, and
    /// the specified number of external images, in that order.
    pub async fn create_program(
        &mut self,
        wgsl: &str,
        uniform_size: u32,
        image_count: usize,
    ) -> Result<NativeLayerEffectProgram, NativeLayerEffectError> {
        self.require_live()?;
        if wgsl.is_empty()
            || uniform_size == 0
            || !uniform_size.is_multiple_of(16)
            || image_count > LAYER_EFFECT_MAX_PROGRAM_IMAGES
        {
            return Err(NativeLayerEffectError::InvalidInput);
        }
        let size = u64::from(uniform_size);
        admit_limits(&self.device, size, 2, 1 + image_count as u32)?;
        let program = checked_gpu(&self.device, || {
            let shader = create_shader(&self.device, "ProGPU host layer effect", wgsl);
            let entries: [_; PROGRAM_BINDINGS] = std::array::from_fn(|index| match index {
                0 => uniform_layout(0, size),
                1 => uniform_layout(1, 16),
                _ => texture_layout(index as u32),
            });
            let layout = self
                .device
                .create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
                    label: Some("ProGPU host layer-effect bindings"),
                    entries: &entries[..3 + image_count],
                });
            let pipeline_layout = create_pipeline_layout(&self.device, &layout);
            let pipeline = create_pipeline(
                &self.device,
                &pipeline_layout,
                &shader,
                "vs_main",
                "fs_main",
            );
            NativeLayerEffectProgram {
                identity: self.identity.clone(),
                layout,
                pipeline,
                uniforms: create_uniform_buffer(&self.device, size),
                pass: create_uniform_buffer(&self.device, 16),
                uniform_size,
                image_count,
            }
        })
        .await?;
        self.require_live()?;
        Ok(program)
    }

    /// Submit one host program with its original raw uniform bytes and pass
    /// block. The second target input is not part of this binding contract.
    pub async fn run_program(
        &mut self,
        program: &NativeLayerEffectProgram,
        target: NativeLayerEffectTarget<'_>,
        uniforms: &[u8],
        pass: [f32; 4],
        images: &[NativeImageTexture],
    ) -> Result<NativeLayerEffectSubmission, NativeLayerEffectError> {
        self.require_live()?;
        self.admit_target(target)?;
        if !Arc::ptr_eq(&program.identity, &self.identity) {
            return Err(NativeLayerEffectError::ResourceDomain);
        }
        let first = target.first.ok_or(NativeLayerEffectError::InvalidInput)?;
        if uniforms.len() != program.uniform_size as usize || images.len() != program.image_count {
            return Err(NativeLayerEffectError::InvalidInput);
        }
        self.admit_input(target.output, first)?;
        for image in images {
            self.admit_input(target.output, image)?;
        }
        let commands = checked_gpu(&self.device, || {
            let entries: [_; PROGRAM_BINDINGS] = std::array::from_fn(|index| match index {
                0 => uniform_binding(0, &program.uniforms),
                1 => uniform_binding(1, &program.pass),
                2 => view_binding(2, first.view()),
                _ => view_binding(
                    index as u32,
                    images
                        .get(index - 3)
                        .map_or(&self.empty_view, NativeImageTexture::view),
                ),
            });
            encode_pass(
                &self.device,
                &program.pipeline,
                &program.layout,
                &entries[..3 + images.len()],
                target.output.view(),
            )
        })
        .await?;
        self.require_live()?;

        let mut pass_bytes = [0; 16];
        for (destination, value) in pass_bytes.chunks_exact_mut(4).zip(pass) {
            destination.copy_from_slice(&value.to_le_bytes());
        }
        let index = checked_gpu(&self.device, || {
            self.queue.write_buffer(&program.uniforms, 0, uniforms);
            self.queue.write_buffer(&program.pass, 0, &pass_bytes);
            let submission = self.queue.submit([commands]);
            let images: [_; LAYER_EFFECT_MAX_PROGRAM_IMAGES] =
                std::array::from_fn(|index| images.get(index).cloned());
            retain_submitted(&self.queue, (target.output.clone(), first.clone(), images));
            submission
        })
        .await?;
        Ok(NativeLayerEffectSubmission {
            index,
            uniform_upload_bytes: u64::from(program.uniform_size) + 16,
            pipeline_created: false,
        })
    }
}
