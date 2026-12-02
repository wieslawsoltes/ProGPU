//! The original direct clip arrays own their raster; no scene resource is forged.
use super::*;
use crate::native_scene::direct::NativeDirectClipChain;
struct DirectClipOwner {
    _source: Arc<NativeDirectClipChain>,
    _prepared: GpuOwner<clip::PreparedClip>,
}
impl std::fmt::Debug for DirectClipOwner {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("DirectClipOwner").finish_non_exhaustive()
    }
}

pub(crate) struct NativeDirectClipCapture {
    pub texture: NativeImageTexture,
    pub views: [wgpu::TextureView; 2],
    pub binding_generation: u32,
    pub metrics: NativeMaskMetrics,
    prepared: GpuOwner<clip::PreparedClip>,
}

impl GpuMemoryOwner for NativeDirectClipCapture {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.prepared.visit_gpu_memory(inventory)
    }
}

impl NativeMaskEngine {
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The direct clip transfers its actual source and prepared raster owners into the shared image producer lease"
        )
    )]
    pub(crate) async fn prepare_direct_clip(
        &mut self,
        source: Arc<NativeDirectClipChain>,
        size: [u32; 2],
        dpi: f32,
    ) -> Result<NativeDirectClipCapture, Error> {
        let plan = Arc::new(super::super::clip::direct_plan(
            &source,
            size,
            dpi,
            self.clip_atlas_size,
        )?);
        self.raster.preflight_plan(plan.as_ref())?;
        if size
            .into_iter()
            .any(|n| n > self.device.limits().max_texture_dimension_2d)
        {
            return Err(Error::Capacity);
        }
        // Direct clip work consumes only its canonical transfer samplers and
        // pipelines; it does not initialize scene paint or a sentinel mask.
        if self.samplers.is_none() {
            self.samplers = Some([sampler(&self.device, false), sampler(&self.device, true)]);
        }
        let atlas_size = plan.atlas_size();
        let prior = self.direct_clip.clone();
        let mut candidate =
            clip::prepare_candidate(self, plan, size, clip::Storage::Direct(prior.as_deref()))
                .await?;
        let mut work = candidate.encode_coverage(&self.device)?;
        candidate.prepared.encode(&mut work.encoder);
        candidate.prepared.metrics.submission_count = clip::submission_count(work.preceding.len())?;
        let commands = work.encoder.finish();
        let prepared = GpuOwner::new(candidate.prepared);
        let texture = NativeImageTexture::from_view(
            &self.device,
            prepared.texture.texture(),
            prepared.texture.view(),
            size,
            Some(Arc::new(DirectClipOwner {
                _source: source,
                _prepared: prepared.clone(),
            })),
        )?;
        for command in work.preceding {
            self.queue.submit([command]);
        }
        prepared.write_direct(&self.queue, &candidate.compose);
        self.queue.submit([commands]);
        texture.retain_submitted(&self.queue);
        self.clip_atlas_size = atlas_size;
        self.direct_clip = Some(prepared.clone());
        Ok(NativeDirectClipCapture {
            texture,
            views: prepared.target_views().clone(),
            binding_generation: prepared.binding_generation,
            metrics: prepared.metrics,
            prepared,
        })
    }
}
