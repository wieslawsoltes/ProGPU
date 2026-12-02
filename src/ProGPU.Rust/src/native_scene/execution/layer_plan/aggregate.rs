//! Original final aggregate layer, material, effect and partial-replay decisions.
use super::*;

/// Produced by the complete ordered typed-draw preflight. These are original
/// conservative admission costs, separate from actual GPU allocation metrics.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeSceneBudgetInput {
    /// Admitted staging contribution from the complete typed draw plan.
    pub compilation: budget::NativeCompilationBudget,
    /// Retained brush, gradient and text style payload bytes.
    pub material_bytes: u64,
    /// Aggregate generated per-draw mask byte bound.
    pub generated_mask_bytes: u64,
    /// Whether the draw plan uses per-draw state masks.
    pub has_state_masks: bool,
    /// Number of original native 3D draw commands.
    pub three_d_draw_count: u32,
    /// Whether the draw plan selects original binary glyph coverage.
    pub has_binary_glyphs: bool,
    /// Complete flattened source coverage, including ordinary vector glyphs.
    pub glyph_coverage_bytes: u64,
}
/// Combined original source compilation, storage and damage admission.
#[derive(Clone, Copy, Debug)]
pub struct NativeSceneExecutionBudget {
    /// Aggregate draw staging inventory.
    pub compilation: budget::NativeCompilationBudget,
    /// Original immutable material payload bytes.
    pub material_bytes: u64,
    /// Total admitted compiled payload and material bytes.
    pub compiled_bytes: u64,
    /// Aligned uniform staging bytes reserved for built-in effect coverage.
    pub effect_uniform_bytes: u64,
    /// Aggregate built-in effect, shader parameter and sampler capture byte budget.
    pub all_effect_bytes: u64,
    /// Combined bounded retained layer, effect, destination and mask texture bytes.
    pub retained_layer_bytes: u64,
    /// Root destination sampling texture capacity in bytes.
    pub destination_frame_bytes: u64,
    /// Advanced blend source and optional coverage texture bytes.
    pub advanced_source_bytes: u64,
    /// Total destination-aware texture storage budget.
    pub destination_texture_bytes: u64,
    /// Texture count admitted for destination-aware replay storage.
    pub destination_texture_count: u64,
    /// Whether actual parent/destination pixels are sampled during replay.
    pub destination_sampling: bool,
    /// Whether this scene admits the original partial replay route.
    pub partial_replay_supported: bool,
    /// Whether requested damage qualified and restricts this replay.
    pub partial_damage: bool,
    /// Whether the receiving target's existing contents are preserved.
    pub preserve_target: bool,
    /// Projected physical damage scissor, or the full admitted viewport.
    pub damage: NativeScissor,
}
impl NativeLayerExecutionPlan {
    /// Preserve the original whole-scene budget and damage fallback after every
    /// typed payload has been admitted. No GPU resources or caches are mutated.
    pub fn finish_budget(
        &self,
        input: NativeSceneBudgetInput,
    ) -> Result<NativeSceneExecutionBudget, Error> {
        // Public budget records may be supplied independently of the ordered
        // producer. Reject malformed counters before the source bounded sums.
        let b = input.compilation;
        if b.draw_passes > budget::MAX_DRAW_PASSES
            || b.vertex_bytes > budget::MAX_VERTEX_BYTES
            || b.index_bytes > budget::MAX_INDEX_BYTES
            || b.texture_bytes > budget::MAX_TEXTURE_BYTES
            || b.coverage_bytes > budget::MAX_COVERAGE_BYTES
            || b.total_bytes() > MAX_TOTAL_COMPILED_BYTES
        {
            return Err(Error::Capacity);
        }
        if self.mapped_presentation && input.three_d_draw_count != 0 {
            return Err(Error::UnsupportedExecution);
        }
        let m = self.metrics;
        let mut compilation = input.compilation;
        let effect_uniform_bytes = u64::from(m.effect_pass_count - m.shader_effect_count)
            * u64::from(budget::EFFECT_UNIFORM_ALIGNMENT);
        let all_effect_bytes = effect_uniform_bytes
            + u64::from(m.shader_effect_count) * 528
            + u64::from(m.shader_sample_count) * 64
            + m.shader_sampler_bytes;
        let destination_sampling = m.advanced_layer_count != 0 || m.backdrop_layer_count != 0;
        let partial_replay_supported = !m.has_materialized_layers
            && !input.has_state_masks
            && !destination_sampling
            && input.three_d_draw_count == 0;
        let flags = self.frame.effective_flags();
        let damage_requested = flags & SCENE_FRAME_DAMAGE_RECT != 0;
        let partial_damage = damage_requested && partial_replay_supported;
        let preserve_target =
            flags & SCENE_FRAME_PRESERVE_TARGET != 0 && (!damage_requested || partial_damage);
        let p = self.presentation;
        let damage = if partial_damage {
            resolve_damage_scissor(self.frame.damage, p)
        } else {
            NativeScissor {
                x: p.viewport_x,
                y: p.viewport_y,
                width: p.viewport_width,
                height: p.viewport_height,
                drawable: true,
            }
        };
        let destination_texture_count = if m.advanced_layer_count != 0 {
            2
        } else if destination_sampling {
            1
        } else {
            0
        };
        let destination_frame_bytes = texture_bytes(
            self.frame.width,
            self.frame.height,
            destination_texture_count,
        )?;
        let advanced_source_bytes = if m.advanced_layer_count == 0 {
            0
        } else {
            texture_bytes(
                m.advanced_source_width.max(1),
                m.advanced_source_height.max(1),
                if m.needs_layer_coverage { 2 } else { 1 },
            )?
        };
        let limit = u64::from(SCENE_MAX_LAYER_BYTES);
        if destination_frame_bytes > limit
            || advanced_source_bytes > limit - destination_frame_bytes
        {
            return Err(Error::Capacity);
        }
        let destination_texture_bytes = destination_frame_bytes + advanced_source_bytes;
        let layers = self.layer_budget.pooled_bytes();
        let effects = self.layer_budget.pooled_effect_bytes();
        let caches = self.cache_budget.pooled_bytes();
        let cache_effects = self.cache_budget.pooled_effect_bytes();
        if layers > limit
            || caches > limit - layers
            || effects > limit - layers - caches
            || cache_effects > limit - layers - caches - effects
        {
            return Err(Error::Capacity);
        }
        let retained_base = layers + caches + effects + cache_effects + destination_texture_bytes;
        let mut mask_bytes = m.layer_coverage_texture_bytes;
        add_mask_cost(&mut mask_bytes, input.generated_mask_bytes)?;
        // Match the source unsigned subtraction at this original admission
        // point; the independent combined compiled limit below still applies.
        if mask_bytes > limit.wrapping_sub(retained_base) {
            return Err(Error::Capacity);
        }
        let retained_layer_bytes = retained_base + mask_bytes;
        if input.has_binary_glyphs && !compilation.add(0, 0, 0, input.glyph_coverage_bytes) {
            return Err(Error::Capacity);
        }
        let payload = compilation.total_bytes();
        if input.material_bytes > MAX_TOTAL_COMPILED_BYTES
            || payload > MAX_TOTAL_COMPILED_BYTES - input.material_bytes
        {
            return Err(Error::Capacity);
        }
        let compiled_bytes = payload + input.material_bytes;
        if all_effect_bytes > MAX_TOTAL_COMPILED_BYTES - compiled_bytes
            || self.layer_budget.peak_bytes.max(retained_layer_bytes)
                > MAX_TOTAL_COMPILED_BYTES - compiled_bytes - all_effect_bytes
        {
            return Err(Error::Capacity);
        }
        Ok(NativeSceneExecutionBudget {
            compilation,
            material_bytes: input.material_bytes,
            compiled_bytes,
            effect_uniform_bytes,
            all_effect_bytes,
            retained_layer_bytes,
            destination_frame_bytes,
            advanced_source_bytes,
            destination_texture_bytes,
            destination_texture_count,
            destination_sampling,
            partial_replay_supported,
            partial_damage,
            preserve_target,
            damage,
        })
    }
}
fn texture_bytes(width: u32, height: u32, count: u64) -> Result<u64, Error> {
    u64::from(width)
        .checked_mul(u64::from(height))
        .and_then(|v| v.checked_mul(4))
        .and_then(|v| v.checked_mul(count))
        .ok_or(Error::Capacity)
}
