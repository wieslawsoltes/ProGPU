//! The original direct clip arrays own their raster; no scene resource is forged.
use super::*;
use crate::native_scene::direct::NativeDirectClipChain;
struct DirectClipOwner {
    _source: Arc<NativeDirectClipChain>,
    _prepared: Arc<clip::PreparedClip>,
}
impl std::fmt::Debug for DirectClipOwner {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("DirectClipOwner").finish_non_exhaustive()
    }
}

impl NativeMaskEngine {
    pub(crate) fn preflight_direct_clip(
        &self,
        source: &NativeDirectClipChain,
        size: [u32; 2],
        dpi: f32,
    ) -> Result<(), Error> {
        let plan = super::super::clip::direct_plan(source, size, dpi, self.clip_atlas_size)?;
        if size
            .into_iter()
            .any(|n| n > self.device.limits().max_texture_dimension_2d)
        {
            return Err(Error::Capacity);
        }
        self.raster.preflight_plan(&plan)?;
        Ok(())
    }
    pub(crate) async fn prepare_direct_clip(
        &mut self,
        source: Arc<NativeDirectClipChain>,
        size: [u32; 2],
        dpi: f32,
    ) -> Result<(NativeImageTexture, NativeMaskMetrics), Error> {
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
        let prepared = Arc::new(clip::prepare(self, plan, size).await?);
        let mut encoder = self
            .device
            .create_command_encoder(&wgpu::CommandEncoderDescriptor {
                label: Some("Native direct completed vector clip"),
            });
        prepared.encode(&mut encoder);
        self.queue.submit([encoder.finish()]);
        prepared.retain_submitted(&self.queue);
        self.clip_atlas_size = atlas_size;
        let mut metrics = prepared.metrics;
        metrics.submission_count = metrics
            .submission_count
            .checked_add(1)
            .ok_or(Error::Capacity)?;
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
        Ok((texture, metrics))
    }
}
