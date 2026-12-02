use super::*;
use crate::mask::MaskUniforms;
use bytemuck::Zeroable;
pub(super) struct ClipCache {
    revision: u32,
    size: [u32; 2],
    dpi: f32,
    texture: NativeImageTexture,
    metrics: NativeMaskMetrics,
}
impl NativeDirectRenderer {
    pub(super) async fn group_mask(
        &mut self,
        source: &NativeDirectMask<NativeImageTexture>,
        frame: NativeDirectFrame,
        metrics: &mut NativeDirectRenderMetrics,
    ) -> Result<Arc<NativeMaskBinding>, Error> {
        let mut u = MaskUniforms::zeroed();
        let nearest =
            source.kind == GROUP_MASK_TEXTURE && source.sampling == IMAGE_SAMPLING_NEAREST;
        let texture = match source.kind {
            GROUP_MASK_TEXTURE => {
                let image = source.texture.as_ref().ok_or(Error::InvalidInput)?;
                let format = match source.texture_format {
                    MASK_TEXTURE_R8_UNORM => wgpu::TextureFormat::R8Unorm,
                    MASK_TEXTURE_RGBA8_UNORM => wgpu::TextureFormat::Rgba8Unorm,
                    MASK_TEXTURE_BGRA8_UNORM => wgpu::TextureFormat::Bgra8Unorm,
                    _ => return Err(Error::InvalidInput),
                };
                if image.device() != &self.device
                    || image.size() != [source.width, source.height]
                    || image.texture().format() != format
                {
                    return Err(Error::ResourceDomain);
                }
                u.coordinate0[0] = source.destination_rect.x * frame.dpi_scale;
                u.coordinate0[1] = source.destination_rect.y * frame.dpi_scale;
                u.coordinate1[0] = 1.0 / (source.destination_rect.width * frame.dpi_scale);
                u.coordinate1[1] = 1.0 / (source.destination_rect.height * frame.dpi_scale);
                u.options = [1.0, 1.0, 0.0, 0.0];
                image.clone()
            }
            GROUP_MASK_VECTOR_CLIP_CHAIN => {
                let image = if let Some(c) = self.clip.as_ref().filter(|c| {
                    c.revision == source.revision
                        && c.size == frame.size
                        && c.dpi == frame.dpi_scale
                }) {
                    metrics.mask.texture_bytes += c.metrics.texture_bytes;
                    metrics.mask.clip_cache_hits += 1;
                    c.texture.clone()
                } else {
                    let chain = source
                        .clip_chain
                        .as_ref()
                        .ok_or(Error::InvalidInput)?
                        .clone();
                    self.masks
                        .preflight_direct_clip(&chain, frame.size, frame.dpi_scale)?;
                    let (texture, work) = self
                        .masks
                        .prepare_direct_clip(chain, frame.size, frame.dpi_scale)
                        .await?;
                    metrics.mask.add(work)?;
                    self.submissions = self.submissions.wrapping_add(work.submission_count);
                    self.clip = Some(ClipCache {
                        revision: source.revision,
                        size: frame.size,
                        dpi: frame.dpi_scale,
                        texture: texture.clone(),
                        metrics: work,
                    });
                    texture
                };
                u.coordinate1[0] = 1.0 / frame.size[0] as f32;
                u.coordinate1[1] = 1.0 / frame.size[1] as f32;
                u.options = [1.0, 1.0, 0.0, 0.0];
                image
            }
            GROUP_MASK_ROUNDED_RECTANGLE => {
                let t = source.transform;
                let dpi = f64::from(frame.dpi_scale);
                let (a, b, c, d, x, y) = (
                    f64::from(t.m11) * dpi,
                    f64::from(t.m12) * dpi,
                    f64::from(t.m21) * dpi,
                    f64::from(t.m22) * dpi,
                    f64::from(t.m31) * dpi,
                    f64::from(t.m32) * dpi,
                );
                let det = a * d - b * c;
                if !det.is_finite() || det.abs() <= 0.000001 {
                    return Err(Error::InvalidInput);
                }
                let inv = 1.0 / det;
                let v = [
                    d * inv,
                    -b * inv,
                    -c * inv,
                    a * inv,
                    (c * y - d * x) * inv,
                    (b * x - a * y) * inv,
                ];
                if v.into_iter()
                    .any(|v| !v.is_finite() || v < -(f32::MAX as f64) || v > f32::MAX as f64)
                {
                    return Err(Error::InvalidInput);
                }
                u.coordinate0 = [v[0] as f32, v[2] as f32, v[4] as f32, 0.0];
                u.coordinate1 = [v[1] as f32, v[3] as f32, v[5] as f32, 0.0];
                let r = source.bounds;
                u.bounds = [r.x, r.y, r.x + r.width, r.y + r.height];
                u.radii_x = source.corner_radii_x;
                u.radii_y = source.corner_radii_y;
                u.options = [2.0, source.opacity, 0.0, 0.0];
                if self.mask_dummy.is_none() {
                    self.mask_dummy = Some(white(&self.device, &self.queue)?);
                    metrics.texture_bytes += 1;
                    metrics.texture_allocations += 1;
                }
                self.mask_dummy
                    .as_ref()
                    .ok_or(Error::ResourceDomain)?
                    .clone()
            }
            _ => return Err(Error::InvalidInput),
        };
        let filter = if nearest {
            wgpu::FilterMode::Nearest
        } else {
            wgpu::FilterMode::Linear
        };
        let sampler = self.device.create_sampler(&wgpu::SamplerDescriptor {
            mag_filter: filter,
            min_filter: filter,
            ..Default::default()
        });
        let binding = Arc::new(
            NativeMaskBinding::prepare(
                self.pipelines.as_ref().ok_or(Error::ResourceDomain)?,
                texture,
                &sampler,
                u,
                None,
            )
            .await?,
        );
        metrics.group_uniform_upload_bytes += 96;
        Ok(binding)
    }
}
