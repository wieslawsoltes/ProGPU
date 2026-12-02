//! Original explicit cold CPU arena uploads into a privately owned atlas.
use super::*;
impl NativeGlyphPageEngine {
    pub(super) fn preflight_cpu<P: NativeGlyphRasterPlan>(
        &self,
        page: &P,
    ) -> Result<NativeRasterResourceMetrics, Error> {
        if page.has_binary_glyphs() {
            return Err(Error::UnsupportedExecution);
        }
        let limits = self.device.limits();
        let instances = page.instances().len() as u64 * 96;
        let paints = page.paints().len() as u64 * 96;
        if page.atlas_size() > limits.max_texture_dimension_2d
            || page.color_atlas_size() > limits.max_texture_dimension_2d
            || instances > limits.max_buffer_size
            || paints
                > limits
                    .max_buffer_size
                    .min(limits.max_storage_buffer_binding_size)
            || usize::try_from(page.coverage_staging_bytes()).is_err()
        {
            return Err(Error::Capacity);
        }
        let mut color_bytes = 0u64;
        for bitmap in page.color_bitmaps() {
            color_bytes = color_bytes
                .checked_add(
                    u64::from(bitmap.row_bytes) * u64::from(bitmap.height - 1)
                        + u64::from(bitmap.width) * 4,
                )
                .ok_or(Error::Capacity)?;
        }
        Ok(NativeRasterResourceMetrics {
            instance_upload_bytes: instances,
            // Original CPU route reports the complete arena as outline upload.
            outline_upload_bytes: page.coverage_staging_bytes(),
            uniform_upload_bytes: paints,
            texture_upload_bytes: color_bytes,
            texture_bytes: u64::from(page.atlas_size()).pow(2)
                + u64::from(page.color_atlas_size().max(1)).pow(2) * 4,
            coverage_staging_bytes: page.coverage_staging_bytes(),
            raster_count: page.work_indices().len() as u64,
            compute_passes: 0,
            raster_passes: 0,
            ..Default::default()
        })
    }
    pub(super) async fn prepare_cpu<P: NativeGlyphRasterPlan + 'static>(
        &mut self,
        page: Arc<P>,
        mut metrics: NativeRasterResourceMetrics,
        atlas: AtlasAccess<'_, P>,
    ) -> Result<Arc<PreparedNativeGlyph<P>>, Error> {
        // Complete all original crossings, row/record padding and owned source
        // ranges before any atlas mutation. No binary or RGB scalar substitution.
        let defer = atlas.copy_extent.is_some() || atlas.defer_cpu_coverage;
        if defer && page.coverage_staging_bytes() > self.device.limits().max_buffer_size {
            return Err(Error::Capacity);
        }
        let coverage = NativeGlyphCoverage::compile(page.clone())?;
        let mut paint_bytes = allocate(page.paints().len() * 96)?;
        paint_bytes.resize(page.paints().len() * 96, 0);
        for (paint, bytes) in page.paints().iter().zip(paint_bytes.chunks_exact_mut(96)) {
            paint.write_into(bytes).map_err(|_| Error::InvalidInput)?;
        }
        let mut colors = allocate(page.color_bitmaps().len())?;
        for bitmap in page.color_bitmaps() {
            let count = u64::from(bitmap.row_bytes) * u64::from(bitmap.height - 1)
                + u64::from(bitmap.width) * 4;
            let start = usize::try_from(bitmap.pixel_offset).map_err(|_| Error::Capacity)?;
            let count = usize::try_from(count).map_err(|_| Error::Capacity)?;
            let end = start.checked_add(count).ok_or(Error::Capacity)?;
            if end > page.color_pixels().len() {
                return Err(Error::InvalidInput);
            }
            colors.push(start..end);
        }
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let (gray, gray_view, color, color_view, sampler) =
            atlas_resources(&self.device, page.as_ref(), &atlas, &mut metrics);
        let instances = atlas.instances.cloned().unwrap_or_else(|| {
            common::buffer(
                &self.device,
                "ProGPU native CPU glyph instances",
                bytemuck::cast_slice(page.instances()),
                wgpu::BufferUsages::VERTEX,
                4,
            )
        });
        let paints = common::buffer(
            &self.device,
            "ProGPU native CPU glyph paints",
            &paint_bytes,
            wgpu::BufferUsages::STORAGE,
            96,
        );
        // A pending queue write would run before the growth-copy command.
        // Preserve the CPU arena, and place these transfers after migration.
        let cpu_growth_staging = (defer && !coverage.uploads().is_empty()).then(|| {
            common::buffer(
                &self.device,
                "CPU glyph tiles for deferred atlas copies",
                coverage.bytes(),
                wgpu::BufferUsages::COPY_SRC,
                4,
            )
        });
        for upload in coverage
            .uploads()
            .iter()
            .filter(|_| cpu_growth_staging.is_none())
        {
            let start = upload.offset as usize;
            let end = start + upload.source_bytes as usize;
            self.queue.write_texture(
                wgpu::TexelCopyTextureInfo {
                    texture: &gray,
                    mip_level: 0,
                    origin: wgpu::Origin3d {
                        x: upload.atlas_origin[0],
                        y: upload.atlas_origin[1],
                        z: 0,
                    },
                    aspect: wgpu::TextureAspect::All,
                },
                &coverage.bytes()[start..end],
                wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(upload.bytes_per_row),
                    rows_per_image: Some(upload.size[1]),
                },
                wgpu::Extent3d {
                    width: upload.size[0],
                    height: upload.size[1],
                    depth_or_array_layers: 1,
                },
            );
        }
        for ((bitmap, raster), range) in page
            .color_bitmaps()
            .iter()
            .zip(page.color_rasters())
            .zip(colors)
        {
            self.queue.write_texture(
                wgpu::TexelCopyTextureInfo {
                    texture: &color,
                    mip_level: 0,
                    origin: wgpu::Origin3d {
                        x: raster.atlas_x,
                        y: raster.atlas_y,
                        z: 0,
                    },
                    aspect: wgpu::TextureAspect::All,
                },
                &page.color_pixels()[range],
                wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(bitmap.row_bytes),
                    rows_per_image: Some(bitmap.height),
                },
                wgpu::Extent3d {
                    width: bitmap.width,
                    height: bitmap.height,
                    depth_or_array_layers: 1,
                },
            );
        }
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        Ok(Arc::new(PreparedNativeGlyph {
            device: self.device.clone(),
            page,
            gray,
            gray_view,
            color,
            color_view,
            sampler,
            instances,
            paints,
            coverage: None,
            cpu_growth_staging,
            _buffers: Vec::new(),
            compute: None,
            binary: None,
            fragment: None,
            cpu_implementation: Some(coverage.implementation()),
            cpu_metrics: Some(coverage.metrics()),
            metrics,
            coverage_ready: false,
        }))
    }
}
