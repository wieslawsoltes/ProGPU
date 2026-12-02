use super::*;
/// Original ordinary page identity, including its independent inventory guards.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativePageCacheIdentity {
    /// Original family source hash after composing the presentation identity.
    pub scene_hash: u64,
    /// Scalar raster DPI selected for this prepared family page.
    pub dpi_scale: f32,
    /// Actual frame width and height in physical pixels.
    pub target_size: [u32; 2],
    /// Original admitted draw count of the selected family.
    pub draw_count: u32,
    /// Independent family inventory counts used by cache admission.
    pub inventory: [u64; 7],
}
impl NativePageCacheIdentity {
    /// Match a nonempty family page against its original retained identity.
    pub fn hit(&self, retained: Option<&Self>) -> bool {
        self.draw_count != 0 && retained.is_some_and(|prior| prior == self)
    }
}
/// Original bundle key appends the actual partial-replay bool and only then its
/// resolved physical damage rectangle. Clear color/preserve are pass metadata.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeBundleCacheIdentity {
    /// Complete original replay hash including the active presentation and damage.
    pub scene_hash: u64,
    /// Scalar raster DPI selected for replay.
    pub dpi_scale: f32,
    /// Actual frame width and height in physical pixels.
    pub target_size: [u32; 2],
    /// Required live GPU path coverage identity, when replay uses paths.
    pub required_path_hash: Option<u64>,
    /// Required live GPU glyph coverage identity, when replay uses glyphs.
    pub required_glyph_hash: Option<u64>,
}
impl NativeBundleCacheIdentity {
    /// Match the retained replay and its required live coverage generations.
    pub fn hit(
        &self,
        retained: Option<&Self>,
        actual_path_gpu_hash: u64,
        actual_glyph_gpu_hash: u64,
    ) -> bool {
        retained.is_some_and(|prior| {
            prior.scene_hash == self.scene_hash
                && prior.dpi_scale == self.dpi_scale
                && prior.target_size == self.target_size
        }) && self
            .required_path_hash
            .is_none_or(|h| h == actual_path_gpu_hash)
            && self
                .required_glyph_hash
                .is_none_or(|h| h == actual_glyph_gpu_hash)
    }
}
/// Related original content identities for a complete admitted scene replay.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeReplayCacheIdentity {
    /// Original complete source stream hash before presentation is applied.
    pub raw_scene_hash: u64,
    /// Complete source stream hash after composing the actual presentation.
    pub presented_scene_hash: u64,
    /// Independent native brush and gradient inventory hash.
    pub brush_hash: u64,
    /// Independent native text style inventory hash.
    pub text_style_hash: u64,
    /// Prepared vector-family content and inventory identity.
    pub vector: NativePageCacheIdentity,
    /// Prepared path-family content and inventory identity.
    pub path: NativePageCacheIdentity,
    /// Prepared glyph-family content and inventory identity.
    pub glyph: NativePageCacheIdentity,
    /// Prepared image-family content and inventory identity.
    pub image: NativePageCacheIdentity,
    /// Independent original native 3D source hash.
    pub three_d_source_hash: u64,
    /// Original retained replay bundle and coverage identity.
    pub bundle: NativeBundleCacheIdentity,
}
impl NativeReplayCacheIdentity {
    /// Derive frame-aware and independent family identities from an admitted plan.
    pub fn from_plan(plan: &NativeSceneResourcePlan) -> Self {
        let frame = plan.frame();
        let size = [frame.width, frame.height];
        let p = plan.layers().presentation();
        let h = plan.content_hashes();
        let counts = plan.draws().metrics();
        let presented = |hash| presentation_content_hash(hash, size, frame.dpi_scale, &p);
        let page = |hash, draw_count, inventory| NativePageCacheIdentity {
            scene_hash: presented(hash),
            dpi_scale: frame.dpi_scale,
            target_size: size,
            draw_count,
            inventory,
        };
        let raw_scene_hash = plan.scene().raw_content_hash();
        let presented_scene_hash = presented(raw_scene_hash);
        let mut bundle_hash = append_content_hash64(
            presented_scene_hash,
            &[u8::from(plan.budget().partial_damage)],
        );
        if plan.budget().partial_damage {
            let d = plan.budget().damage;
            bundle_hash = append_content_u32s(bundle_hash, &[d.x, d.y, d.width, d.height]);
        }
        let vector = page(h.analytic, counts.vector_draw_count, [0; 7]);
        let path = page(
            h.path,
            counts.path_draw_count,
            [counts.path_boolean_node_count, 0, 0, 0, 0, 0, 0],
        );
        let glyph = page(
            h.glyph,
            counts.glyph_draw_count,
            [
                counts.glyph_count,
                counts.glyph_count,
                counts.glyph_count,
                u64::from(counts.glyph_paint_count),
                u64::from(counts.glyph_paint_count),
                counts.glyph_count,
                counts.color_glyph_bitmap_count,
            ],
        );
        let image = page(h.image, counts.image_draw_count, [0; 7]);
        Self {
            raw_scene_hash,
            presented_scene_hash,
            brush_hash: h.brush,
            text_style_hash: h.text_style,
            vector,
            path,
            glyph,
            image,
            three_d_source_hash: h.three_d,
            bundle: NativeBundleCacheIdentity {
                scene_hash: bundle_hash,
                dpi_scale: frame.dpi_scale,
                target_size: size,
                required_path_hash: (counts.path_draw_count != 0).then_some(path.scene_hash),
                required_glyph_hash: (counts.glyph_draw_count != 0).then_some(glyph.scene_hash),
            },
        }
    }
}
