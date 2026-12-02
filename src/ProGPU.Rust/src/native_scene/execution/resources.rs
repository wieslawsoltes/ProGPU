//! Whole source admission and immutable native family compilation. No device
//! creation, font callbacks, pixel rendering or cache publication occurs here.
use super::*;
use crate::native_scene::{
    NativeGlyphOutlineRegistry, NativeSceneContentHashes,
    engine_materials::{NativeBrushPage, NativeTextStylePage},
    engine_resources::{
        NativeExternalImageInfo, NativeGlyphPage, NativeGlyphRasterPage, NativeImagePage,
        NativePathPage, NativePathRasterPage, NativeRgbGlyphPage, NativeThreeDPage,
        NativeVectorPage, glyph::NativeGlyphAtlasHistory,
    },
};

/// Values from the actual engine/device and retained atlas generations. Native
/// provider/flag selection remains explicit; no browser or CPU fallback is inferred.
#[derive(Clone, Copy, Debug)]
pub struct NativeSceneCompileOptions {
    /// Actual attachment format admitted for the scene.
    pub format: NativeTargetFormat,
    /// Original engine capability and execution flags.
    pub engine_flags: u32,
    /// Caller-owned scope for resolving retained resources and external images.
    pub resource_scope: u64,
    /// Whether an actual picture child borrows its parent's native vector pipeline.
    pub borrows_shared_vector_pipeline: bool,
    /// Maximum size of one buffer allocation in bytes.
    pub maximum_buffer_bytes: u64,
    /// Maximum storage buffer binding size in bytes.
    pub maximum_storage_bytes: u64,
    /// Positive physical-pixel antialias expansion.
    pub antialias_padding_pixels: f32,
}

/// A single atomic candidate retains all original family pages and their common
/// source generation. Family slices index pages; `draws().ordered_frames()` is
/// the authoritative interleaving, including clipped and no-ink occurrences.
pub struct NativeSceneResourcePlan {
    options: NativeSceneCompileOptions,
    hashes: NativeSceneContentHashes,
    layers: Arc<NativeLayerExecutionPlan>,
    draws: Arc<NativeDrawExecutionPlan>,
    budget: NativeSceneExecutionBudget,
    materials: Arc<NativeBrushPage>,
    styles: Arc<NativeTextStylePage>,
    vector: Option<Arc<NativeVectorPage>>,
    paths: Option<Arc<NativePathPage>>,
    glyphs: Option<Arc<NativeGlyphPage>>,
    images: Option<Arc<NativeImagePage>>,
    three_d: Option<Arc<NativeThreeDPage>>,
    rgb: Arc<[Option<Arc<NativeRgbGlyphPage>>]>,
}
impl NativeSceneResourcePlan {
    /// Compile all admitted native resource families against one original frame.
    pub fn compile(
        scene: Arc<NativeScene>,
        frame: NativeSceneFrame,
        external: &[NativeExternalImageInfo],
        options: NativeSceneCompileOptions,
    ) -> Result<Self, Error> {
        Self::compile_with_retained_materials(scene, frame, external, options, None, None, None)
    }
    /// Resolves registered glyphs against the supplied CPU inventory. The
    /// resulting plan retains this exact registry domain and its selected bytes.
    pub fn compile_with_outline_registry(
        scene: Arc<NativeScene>,
        frame: NativeSceneFrame,
        external: &[NativeExternalImageInfo],
        options: NativeSceneCompileOptions,
        registry: &NativeGlyphOutlineRegistry,
    ) -> Result<Self, Error> {
        Self::compile_with_retained_materials(
            scene,
            frame,
            external,
            options,
            None,
            None,
            Some(registry),
        )
    }
    /// Device-independent material caches are the only compiled pages copied by
    /// native device recreation. Every target/geometry/external-resource proof
    /// below is rebuilt from the actual new options and immutable scene owner.
    pub(crate) fn compile_with_retained_materials(
        scene: Arc<NativeScene>,
        frame: NativeSceneFrame,
        external: &[NativeExternalImageInfo],
        options: NativeSceneCompileOptions,
        retained_brushes: Option<&Arc<NativeBrushPage>>,
        retained_styles: Option<&Arc<NativeTextStylePage>>,
        registry: Option<&NativeGlyphOutlineRegistry>,
    ) -> Result<Self, Error> {
        validate_engine_flags(u64::from(options.engine_flags))?;
        if options.maximum_buffer_bytes == 0
            || options.maximum_storage_bytes == 0
            || options.maximum_storage_bytes > options.maximum_buffer_bytes
            || !options.antialias_padding_pixels.is_finite()
            || options.antialias_padding_pixels <= 0.0
        {
            return Err(Error::InvalidInput);
        }
        let layers = Arc::new(NativeLayerExecutionPlan::compile(
            scene.clone(),
            frame,
            options.format,
            options.borrows_shared_vector_pipeline,
        )?);
        let hashes = scene.content_hashes(options.resource_scope);
        // Original material family identities are independent. Both retain the
        // same source owner; they must never be equated to one scene-wide hash.
        let materials =
            match retained_brushes.and_then(|page| page.rebind(scene.clone(), hashes.brush)) {
                Some(page) => Arc::new(page),
                None => Arc::new(NativeBrushPage::compile(scene.clone(), hashes.brush)?),
            };
        let styles =
            match retained_styles.and_then(|page| page.rebind(scene.clone(), hashes.text_style)) {
                Some(page) => Arc::new(page),
                None => Arc::new(NativeTextStylePage::compile(
                    scene.clone(),
                    hashes.text_style,
                )?),
            };
        let draws = Arc::new(NativeDrawExecutionPlan::compile_with_outline_registry(
            scene.clone(),
            frame,
            external,
            &materials,
            &styles,
            options.engine_flags,
            options.maximum_buffer_bytes,
            options.antialias_padding_pixels,
            registry,
        )?);
        if draws.metrics().rgb_draw_count != 0 && !options.format.is_linear_byte_color() {
            return Err(Error::UnsupportedExecution);
        }
        let budget = layers.finish_budget(draws.budget_input())?;
        draws.validate_page_limits()?;
        // Original whole-stream gates precede the first potentially large
        // geometry output. Failure drops the complete private candidate.
        let vector = if draws.vector_frames().is_empty() {
            None
        } else {
            Some(Arc::new(NativeVectorPage::compile(
                scene.clone(),
                draws.vector_frames(),
                &materials,
                options.antialias_padding_pixels,
            )?))
        };
        let paths = if draws.path_frames().is_empty() {
            None
        } else {
            Some(Arc::new(NativePathPage::compile(
                scene.clone(),
                draws.path_frames(),
                &materials,
            )?))
        };
        let glyphs = if draws.glyph_frames().is_empty() {
            None
        } else {
            Some(Arc::new(NativeGlyphPage::compile_resolved(
                scene.clone(),
                draws.glyph_frames(),
                &materials,
                &styles,
                external,
                options.engine_flags,
                draws.glyph_keys().cloned(),
            )?))
        };
        let image_bytes = draws
            .costs()
            .iter()
            .filter(|c| c.family == NativeDrawFamily::Image)
            .try_fold(0u64, |bytes, cost| {
                bytes.checked_add(cost.vertex_bytes).ok_or(Error::Capacity)
            })?;
        let images = if draws.image_frames().is_empty() {
            None
        } else {
            Some(Arc::new(NativeImagePage::compile_frames(
                scene.clone(),
                draws.image_frames(),
                external,
                options.engine_flags & ENGINE_IMAGE_EXPLICIT_SHADER_SAMPLING != 0,
                image_bytes,
            )?))
        };
        let three_d = if draws.three_d_frames().is_empty() {
            None
        } else {
            Some(Arc::new(NativeThreeDPage::compile_frames(
                scene,
                frame,
                draws.three_d_frames(),
                external,
                options.maximum_storage_bytes,
            )?))
        };
        let mut rgb = Vec::new();
        rgb.try_reserve_exact(draws.rgb_frames().len())
            .map_err(|_| Error::Capacity)?;
        for current in draws.rgb_frames() {
            let scissor = resolve_target_scissor(
                &current.source_state(),
                current.target(),
                [frame.width, frame.height],
                current.presentation(),
            );
            // RGB admission requires a materialized opaque target, so root-only
            // partial damage never changes its original command-local scissor.
            // The original ordered replay closes the preceding bundle, then
            // skips packet allocation for an empty clip. Keep its source slot.
            rgb.push(if scissor.drawable {
                Some(Arc::new(NativeRgbGlyphPage::compile(
                    current.clone(),
                    scissor,
                    options.maximum_buffer_bytes,
                    options.engine_flags,
                )?))
            } else {
                None
            });
        }
        Ok(Self {
            options,
            hashes,
            layers,
            draws,
            budget,
            materials,
            styles,
            vector,
            paths,
            glyphs,
            images,
            three_d,
            rgb: rgb.into(),
        })
    }
    /// Borrow the immutable scene generation owned by this plan.
    pub fn scene(&self) -> &Arc<NativeScene> {
        self.layers.scene()
    }
    /// Return the exact admitted frame.
    pub fn frame(&self) -> NativeSceneFrame {
        self.layers.frame()
    }
    /// Return the capabilities, format and limits used for compilation.
    pub fn options(&self) -> NativeSceneCompileOptions {
        self.options
    }
    /// Return the independent original content identities for retained reuse.
    pub fn content_hashes(&self) -> NativeSceneContentHashes {
        self.hashes
    }
    /// Borrow the complete original layer and cache preflight.
    pub fn layers(&self) -> &Arc<NativeLayerExecutionPlan> {
        &self.layers
    }
    /// Borrow all resolved ordered draw frames and costs.
    pub fn draws(&self) -> &Arc<NativeDrawExecutionPlan> {
        &self.draws
    }
    /// Return the bounded original aggregate compilation and retained storage budget.
    pub fn budget(&self) -> NativeSceneExecutionBudget {
        self.budget
    }
    /// Borrow the compiled retained brush and gradient inventory.
    pub fn materials(&self) -> &Arc<NativeBrushPage> {
        &self.materials
    }
    /// Borrow the compiled retained text style inventory.
    pub fn text_styles(&self) -> &Arc<NativeTextStylePage> {
        &self.styles
    }
    /// Borrow the vector page selected by the admitted draws, if any.
    pub fn vector(&self) -> Option<&Arc<NativeVectorPage>> {
        self.vector.as_ref()
    }
    /// Borrow the CPU path page selected by the admitted draws, if any.
    pub fn paths(&self) -> Option<&Arc<NativePathPage>> {
        self.paths.as_ref()
    }
    /// Borrow the CPU glyph page selected by the admitted draws, if any.
    pub fn glyphs(&self) -> Option<&Arc<NativeGlyphPage>> {
        self.glyphs.as_ref()
    }
    #[cfg(feature = "gpu")]
    pub(crate) fn admit_glyph_registry(
        &self,
        registry: &NativeGlyphOutlineRegistry,
    ) -> Result<(), Error> {
        self.draws
            .glyph_keys()
            .map_or(Ok(()), |keys| keys.admit(registry))
    }
    /// Borrow the compiled image page, if any.
    pub fn images(&self) -> Option<&Arc<NativeImagePage>> {
        self.images.as_ref()
    }
    /// Borrow the compiled line and mesh 3D page, if any.
    pub fn three_d(&self) -> Option<&Arc<NativeThreeDPage>> {
        self.three_d.as_ref()
    }
    /// Borrow admissions for each RGB draw in the plan's source order.
    pub fn rgb(&self) -> &[Option<Arc<NativeRgbGlyphPage>>] {
        &self.rgb
    }

    /// Prepare the original coverage records only after complete scene admission.
    /// Actual shader encoding, submission order and residency are independent.
    pub fn raster_pages(
        self: &Arc<Self>,
        path_atlas_size: u32,
        glyph_atlas_size: u32,
        staged_signed_winding: bool,
    ) -> Result<NativeSceneRasterPages, Error> {
        self.raster_pages_with_atlas(
            path_atlas_size,
            glyph_atlas_size,
            staged_signed_winding,
            None,
        )
    }
    #[cfg(feature = "gpu")]
    pub(crate) fn retained_raster_pages(
        self: &Arc<Self>,
        path_atlas_size: u32,
        glyph_atlas: &NativeGlyphAtlasHistory,
    ) -> Result<NativeSceneRasterPages, Error> {
        self.raster_pages_with_atlas(
            path_atlas_size,
            glyph_atlas.size(),
            false,
            Some(glyph_atlas),
        )
    }
    fn raster_pages_with_atlas(
        self: &Arc<Self>,
        path_atlas_size: u32,
        glyph_atlas_size: u32,
        staged_signed_winding: bool,
        history: Option<&NativeGlyphAtlasHistory>,
    ) -> Result<NativeSceneRasterPages, Error> {
        let paths = self
            .paths
            .as_ref()
            .map(|page| {
                NativePathRasterPage::compile(page.clone(), path_atlas_size, staged_signed_winding)
                    .map(Arc::new)
            })
            .transpose()?;
        // Source alpha has already been captured independently in the flattened
        // glyph/style/paint pages. The native family frame applies no extra alpha.
        let glyphs = self
            .glyphs
            .as_ref()
            .map(|page| {
                match history {
                    Some(history) => NativeGlyphRasterPage::compile_retained(
                        page.clone(),
                        history,
                        self.frame().dpi_scale,
                    ),
                    None => NativeGlyphRasterPage::compile(page.clone(), glyph_atlas_size, 1.0),
                }
                .map(Arc::new)
            })
            .transpose()?;
        Ok(NativeSceneRasterPages {
            source: self.clone(),
            paths,
            glyphs,
        })
    }
}
/// CPU raster and coverage preparation tied to one admitted resource plan.
pub struct NativeSceneRasterPages {
    source: Arc<NativeSceneResourcePlan>,
    paths: Option<Arc<NativePathRasterPage>>,
    glyphs: Option<Arc<NativeGlyphRasterPage>>,
}
impl NativeSceneRasterPages {
    /// Borrow the exact plan owning the raster source pages.
    pub fn source(&self) -> &Arc<NativeSceneResourcePlan> {
        &self.source
    }
    /// Borrow the prepared retained path coverage page, if any.
    pub fn paths(&self) -> Option<&Arc<NativePathRasterPage>> {
        self.paths.as_ref()
    }
    /// Borrow the prepared retained glyph coverage page, if any.
    pub fn glyphs(&self) -> Option<&Arc<NativeGlyphRasterPage>> {
        self.glyphs.as_ref()
    }
}
