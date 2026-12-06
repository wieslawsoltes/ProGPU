//! Native family preparation after whole-scene admission. All pages form one
//! immutable candidate; source providers run only during image preparation.
use super::*;
mod reuse;
use crate::native_scene::{
    engine_resources::{
        NativeExternalImages, NativeGlyphPageEngine, NativeGlyphPaintBindings,
        NativeImagePageEngine, NativeImageResourceMetrics, NativeImageTexture,
        NativePathCoverageCommands, NativePathPageEngine, NativePictureImageResolver,
        NativeRasterResourceMetrics, NativeThreeDMetrics, NativeThreeDPageEngine,
        PreparedNativeImagePage, PreparedNativeThreeDPage,
        glyph::{NativeGlyphAtlasHistory, NativeGlyphAtlasMetrics, PreparedNativeGlyphPage},
    },
    execution::{NativeSceneRasterPages, NativeSceneResourcePlan, NativeTargetFormat},
};

/// Actual preparation work for the native scene's immutable family pages.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeScenePageMetrics {
    /// Brush, gradient and text style resource work.
    pub materials: NativeMaterialGpuMetrics,
    /// Vector vertex and index page work.
    pub vector: NativeVectorGpuMetrics,
    /// Path coverage resource work.
    pub paths: NativeRasterResourceMetrics,
    /// Glyph coverage and color bitmap resource work.
    pub glyphs: NativeRasterResourceMetrics,
    /// Persistent grayscale glyph atlas reuse and growth work.
    pub glyph_atlas: NativeGlyphAtlasMetrics,
    /// Number of actual glyph texture allocations during preparation.
    pub glyph_texture_allocations: u64,
    /// Image sampling, retained source and live image effect work.
    pub images: NativeImageResourceMetrics,
    /// Native 3D geometry, camera and material upload work.
    pub three_d: NativeThreeDMetrics,
}
/// Demand-created pipelines are reusable. Prepared generations retain actual
/// page resources independently of this engine and later source replacements.
pub struct NativeScenePageEngine {
    owner: Arc<()>,
    device: wgpu::Device,
    queue: wgpu::Queue,
    format: NativeTargetFormat,
    paths: NativePathPageEngine,
    glyphs: NativeGlyphPageEngine,
    glyph_history: NativeGlyphAtlasHistory,
    glyph_atlas: Option<Arc<PreparedNativeGlyphPage>>,
    images: NativeImagePageEngine,
    three_d: NativeThreeDPageEngine,
    sentinel: Option<(NativeImageTexture, wgpu::Sampler)>,
    families: reuse::FamilyCache,
}
/// Actual GPU pages and external image leases for one admitted scene.
pub struct PreparedNativeScenePages {
    owner: Arc<()>,
    source: Arc<NativeSceneRasterPages>,
    external: NativeExternalImages,
    material: Arc<PreparedNativeMaterials>,
    vector: Option<Arc<NativeVectorRenderPage>>,
    paths: Option<Arc<NativePathRenderPage>>,
    glyphs: Option<Arc<NativeGlyphRenderPage>>,
    images: Option<Arc<PreparedNativeImagePage>>,
    three_d: Option<Arc<PreparedNativeThreeDPage>>,
    metrics: NativeScenePageMetrics,
    frame_layout: wgpu::BindGroupLayout,
}
impl NativeScenePageEngine {
    /// Start native scene page ownership for this device, queue and target format.
    pub fn new(device: &wgpu::Device, queue: &wgpu::Queue, format: NativeTargetFormat) -> Self {
        Self {
            owner: Arc::new(()),
            device: device.clone(),
            queue: queue.clone(),
            format,
            paths: NativePathPageEngine::new(device),
            glyphs: NativeGlyphPageEngine::new(device, queue),
            glyph_history: Default::default(),
            glyph_atlas: None,
            images: NativeImagePageEngine::new_with_target_format(
                device,
                queue,
                format.texture_format(),
            ),
            three_d: NativeThreeDPageEngine::new(device, queue, format.texture_format()),
            sentinel: None,
            families: Default::default(),
        }
    }
    /// Borrow the actual device owning prepared draw pages.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }
    pub(super) fn raster_pages(
        &self,
        plan: &Arc<NativeSceneResourcePlan>,
        path_atlas: u32,
    ) -> Result<NativeSceneRasterPages, Error> {
        plan.retained_raster_pages(path_atlas, &self.glyph_history)
    }
    /// Complete family/device admission before allocations/uploads for this
    /// candidate. Layer, mask, shader and RGB actual-target gates remain in the
    /// ordered executor, not inferred from these ordinary family buffers.
    pub fn preflight(
        &self,
        source: &NativeSceneRasterPages,
        external: &NativeExternalImages,
        pictures: &impl NativePictureImageResolver,
    ) -> Result<NativeScenePageMetrics, Error> {
        let plan = source.source();
        if external.device() != &self.device
            || external.metadata() != plan.draws().external_images()
            || plan.options().format != self.format
        {
            return Err(Error::ResourceDomain);
        }
        let mut m = NativeScenePageMetrics {
            materials: PreparedNativeMaterials::preflight(
                &self.device,
                plan.materials(),
                plan.text_styles(),
            )?,
            ..Default::default()
        };
        if let Some(p) = plan.vector() {
            m.vector = NativeVectorRenderPage::preflight(&self.device, p)?;
        }
        if let Some(p) = source.paths() {
            m.paths = self.paths.preflight(p)?;
        }
        if let Some(p) = source.glyphs() {
            m.glyphs = self.glyphs.preflight(p)?;
            m.glyph_atlas = p.atlas_metrics();
            if let Some(update) = p.atlas_update()
                && self.glyph_history.is_submitted(update)?
            {
                m.glyphs = Default::default();
                m.glyph_atlas = Default::default();
            }
            NativeGlyphPaintBindings::preflight_metadata(&self.device, p, external)?;
        }
        if let Some(p) = plan.images() {
            m.images = self.images.preflight(p, external, pictures)?;
        }
        if let Some(p) = plan.three_d() {
            m.three_d = self.three_d.preflight(p, external)?;
        }
        Ok(m)
    }
    /// Prepare the selected family pages and retain their exact source dependencies.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "Public prepared page accessors expose exact Arc identities shared by drawing, rebind and completion"
        )
    )]
    pub async fn prepare(
        &mut self,
        pipelines: &NativePipelineCache,
        source: Arc<NativeSceneRasterPages>,
        external: &NativeExternalImages,
        pictures: &mut impl NativePictureImageResolver,
    ) -> Result<Arc<PreparedNativeScenePages>, Error> {
        if pipelines.device() != &self.device
            || pipelines.target_format() != self.format.texture_format()
        {
            return Err(Error::ResourceDomain);
        }
        self.preflight(&source, external, pictures)?;
        let plan = source.source();
        let identity = cache::NativeReplayCacheIdentity::from_plan(plan);
        let material = Arc::new(
            PreparedNativeMaterials::prepare_retained(
                &self.device,
                &self.queue,
                plan.materials().clone(),
                plan.text_styles().clone(),
                self.families.brushes(plan.materials().scene_hash()),
                self.families.styles(plan.text_styles().scene_hash()),
            )
            .await?,
        );
        let vector = if let Some(p) = plan.vector() {
            if let Some(retained) = self.families.vector(&identity, plan, pipelines) {
                Some(retained)
            } else {
                Some(Arc::new(
                    NativeVectorRenderPage::prepare(pipelines, p.clone()).await?,
                ))
            }
        } else {
            None
        };
        let paths = if let Some(p) = source.paths() {
            if let Some(retained) = self.families.paths(&identity, plan, p, pipelines) {
                Some(retained)
            } else {
                let raster = self.paths.prepare(p.clone()).await?;
                Some(Arc::new(
                    NativePathRenderPage::prepare(pipelines, raster).await?,
                ))
            }
        } else {
            None
        };
        let glyphs = if let Some(p) = source.glyphs() {
            if let Some(update) = p.atlas_update() {
                if self.glyph_history.is_submitted(update)? {
                    return Err(Error::ResourceDomain);
                }
                self.glyph_history.reserve(update)?;
            }
            if let Some(retained) = self.families.glyphs(
                &identity,
                plan,
                p,
                external,
                pipelines,
                self.glyph_atlas.as_deref(),
            ) {
                Some(retained)
            } else {
                let raster = if p.atlas_update().is_some() {
                    self.glyphs
                        .prepare_retained(p.clone(), self.glyph_atlas.as_deref())
                        .await?
                } else {
                    self.glyphs.prepare(p.clone()).await?
                };
                let paints = if p.source().paints().is_empty() {
                    None
                } else {
                    self.ensure_sentinel().await?;
                    let (texture, sampler) = self.sentinel.as_ref().ok_or(Error::ResourceDomain)?;
                    Some(
                        NativeGlyphPaintBindings::prepare(
                            &self.device,
                            raster.clone(),
                            external,
                            &pipelines.layouts().image.texture,
                            texture,
                            sampler,
                        )
                        .await?,
                    )
                };
                Some(Arc::new(
                    NativeGlyphRenderPage::prepare(pipelines, raster, paints).await?,
                ))
            }
        } else {
            None
        };
        let images = if let Some(p) = plan.images() {
            if let Some(retained) = self.families.images(&identity, plan, external, pipelines)? {
                Some(retained)
            } else {
                Some(Arc::new(
                    self.images.prepare(p.clone(), external, pictures).await?,
                ))
            }
        } else {
            None
        };
        let three_d = if let Some(p) = plan.three_d() {
            Some(Arc::new(
                self.three_d
                    .prepare(p.clone(), external, plan.options().resource_scope)
                    .await?,
            ))
        } else {
            None
        };
        let metrics = NativeScenePageMetrics {
            materials: material.metrics(),
            vector: vector.as_ref().map_or(Default::default(), |p| p.metrics()),
            paths: paths
                .as_ref()
                .map_or(Default::default(), |p| p.page().metrics()),
            glyphs: glyphs
                .as_ref()
                .map_or(Default::default(), |p| p.page().metrics()),
            glyph_atlas: source
                .glyphs()
                .map_or_else(Default::default, |page| page.atlas_metrics()),
            glyph_texture_allocations: glyphs
                .as_ref()
                .map_or(0, |p| p.page().texture_allocations()),
            images: images.as_ref().map_or(Default::default(), |p| p.metrics()),
            three_d: three_d.as_ref().map_or(Default::default(), |p| p.metrics()),
        };
        Ok(Arc::new(PreparedNativeScenePages {
            owner: self.owner.clone(),
            source,
            external: external.clone(),
            material,
            vector,
            paths,
            glyphs,
            images,
            three_d,
            metrics,
            frame_layout: pipelines.layouts().frame.clone(),
        }))
    }
    /// Publish independent family owners only after the actual submitted replay
    /// completed its coverage writes. Abandoned preparation cannot certify ink.
    pub fn commit_submitted(
        &mut self,
        pages: &Arc<PreparedNativeScenePages>,
        queue: &wgpu::Queue,
    ) -> Result<(), Error> {
        self.admit(pages)?;
        if queue != &self.queue {
            return Err(Error::ResourceDomain);
        }
        if let Some(glyph) = &pages.glyphs
            && let Some(update) = glyph.page().page().atlas_update()
        {
            let new_atlas = !self.glyph_history.is_submitted(update)?;
            self.glyph_history.submit(update)?;
            if new_atlas && update.copy_extent().is_some() {
                // This is the actual previous source of the submitted
                // texture copy. Only its in-flight owner keeps it alive.
                if let Some(previous) = &self.glyph_atlas {
                    previous.retain_submitted(queue);
                }
            }
            self.glyph_atlas = Some(glyph.page().clone());
        }
        self.families.submitted(pages);
        pages.retain_submitted(queue);
        Ok(())
    }
    async fn ensure_sentinel(&mut self) -> Result<(), Error> {
        if self.sentinel.is_some() {
            return Ok(());
        }
        let scope = self.device.push_error_scope(wgpu::ErrorFilter::Validation);
        let texture = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("Native glyph paint zero RGBA sentinel"),
            size: wgpu::Extent3d {
                width: 1,
                height: 1,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::TEXTURE_BINDING,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&Default::default());
        let sampler = self.device.create_sampler(&wgpu::SamplerDescriptor {
            label: Some("Native glyph paint sentinel sampler"),
            lod_min_clamp: 0.0,
            lod_max_clamp: 0.0,
            ..Default::default()
        });
        if let Some(error) = scope.pop().await {
            return Err(error.into());
        }
        let image = NativeImageTexture::from_view(&self.device, &texture, &view, [1, 1], None)?;
        self.sentinel = Some((image, sampler));
        Ok(())
    }
    /// Original path split submissions precede the final consumer encoder.
    /// Submit every returned preceding buffer separately, in order. Coverage
    /// becomes cache-resident only after the owning executor actually submits;
    /// dropping this candidate never marks an unsubmitted atlas resident.
    pub fn encode_initial_coverage(
        &self,
        pages: &PreparedNativeScenePages,
        encoder: wgpu::CommandEncoder,
    ) -> Result<NativePathCoverageCommands, Error> {
        self.admit(pages)?;
        let mut commands = if let Some(p) = &pages.paths {
            p.page().encode_coverage(encoder)?
        } else {
            NativePathCoverageCommands {
                preceding: Vec::new(),
                encoder,
            }
        };
        if let Some(p) = &pages.glyphs {
            let glyph = p.page();
            let submitted = glyph
                .page()
                .atlas_update()
                .map_or(Ok(false), |update| self.glyph_history.is_submitted(update))?;
            if !submitted {
                if let Some(size) = glyph
                    .page()
                    .atlas_update()
                    .and_then(|update| update.copy_extent())
                {
                    commands
                        .preceding
                        .try_reserve(1)
                        .map_err(|_| Error::Capacity)?;
                    let previous = self.glyph_atlas.as_deref().ok_or(Error::ResourceDomain)?;
                    commands
                        .preceding
                        .push(glyph.encode_growth(previous, size)?);
                }
                glyph.encode_coverage(&mut commands.encoder);
            }
        }
        Ok(commands)
    }
    /// Live image planes and Gaussian effects retain their original per-replay
    /// work. An immutable page is not proof that external texture pixels froze.
    pub fn encode_live_image_sources(
        &self,
        pages: &PreparedNativeScenePages,
        encoder: &mut wgpu::CommandEncoder,
    ) -> Result<(), Error> {
        self.admit(pages)?;
        if let Some(p) = &pages.images {
            self.images.encode_sources(encoder, p)?;
        }
        Ok(())
    }
    fn admit(&self, pages: &PreparedNativeScenePages) -> Result<(), Error> {
        if Arc::ptr_eq(&self.owner, &pages.owner) {
            Ok(())
        } else {
            Err(Error::ResourceDomain)
        }
    }
}
impl PreparedNativeScenePages {
    /// Borrow the exact admitted CPU source and coverage inventories.
    pub fn source(&self) -> &Arc<NativeSceneRasterPages> {
        &self.source
    }
    /// Borrow the selected external view bindings retained by these pages.
    pub fn external_images(&self) -> &NativeExternalImages {
        &self.external
    }
    /// Borrow the material buffers used by the prepared draw families.
    pub fn material(&self) -> &Arc<PreparedNativeMaterials> {
        &self.material
    }
    /// Borrow the packed GPU vector page, when required by this scene.
    pub fn vector(&self) -> Option<&Arc<NativeVectorRenderPage>> {
        self.vector.as_ref()
    }
    /// Borrow the GPU path coverage page and its render bindings, when required.
    pub fn paths(&self) -> Option<&Arc<NativePathRenderPage>> {
        self.paths.as_ref()
    }
    /// Borrow the GPU glyph coverage and bitmap render bindings, when required.
    pub fn glyphs(&self) -> Option<&Arc<NativeGlyphRenderPage>> {
        self.glyphs.as_ref()
    }
    /// Borrow the admitted image GPU page, when required.
    pub fn images(&self) -> Option<&Arc<PreparedNativeImagePage>> {
        self.images.as_ref()
    }
    /// Borrow the admitted native line and mesh 3D GPU page, when required.
    pub fn three_d(&self) -> Option<&Arc<PreparedNativeThreeDPage>> {
        self.three_d.as_ref()
    }
    /// Return the actual preparation work of the family pages.
    pub fn metrics(&self) -> NativeScenePageMetrics {
        self.metrics
    }
    /// Retain all original GPU and source owners through queue completion.
    pub fn retain_submitted(self: &Arc<Self>, queue: &wgpu::Queue) {
        let owner = self.clone();
        crate::submission::retain_submitted(queue, owner);
    }
}

impl GpuMemoryOwner for NativeScenePageEngine {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.glyph_atlas.visit_gpu_memory(inventory)?;
        self.images.visit_gpu_memory(inventory)?;
        self.three_d.visit_gpu_memory(inventory)?;
        if let Some((sentinel, _)) = &self.sentinel {
            inventory.texture(sentinel.texture())?;
        }
        self.families.visit_gpu_memory(inventory)
    }
}
impl GpuMemoryOwner for PreparedNativeScenePages {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.external.visit_gpu_memory(inventory)?;
        self.material.visit_gpu_memory(inventory)?;
        self.vector.visit_gpu_memory(inventory)?;
        self.paths.visit_gpu_memory(inventory)?;
        self.glyphs.visit_gpu_memory(inventory)?;
        self.images.visit_gpu_memory(inventory)?;
        self.three_d.visit_gpu_memory(inventory)
    }
}
