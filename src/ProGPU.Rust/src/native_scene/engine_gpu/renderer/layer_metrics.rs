//! Original last-frame semantic layer receipt under the actual replay owner.
use super::*;

#[derive(Clone, Copy)]
pub(super) struct LayerMetricHistory {
    texture_allocations: u32,
    effect_allocations: u32,
    last: wire::LayerMetrics,
}

impl Default for LayerMetricHistory {
    fn default() -> Self {
        Self {
            texture_allocations: 0,
            effect_allocations: 0,
            last: empty_receipt(),
        }
    }
}

impl LayerMetricHistory {
    pub(super) fn last(&self) -> wire::LayerMetrics {
        self.last
    }

    pub(super) fn submitted(
        mut self,
        resources: &NativePreparedReplayResources,
        prepared: &NativeSceneRenderMetrics,
        executed: NativeReplayExecutionMetrics,
        replay_cache_hit: bool,
        mask_bind_group_generation: u32,
    ) -> Self {
        let layer_allocations = prepared.layers.color_allocations
            + prepared.layers.depth_allocations
            + prepared.advanced.layers.color_allocations
            + prepared.advanced.layers.depth_allocations
            + prepared.advanced.coverage_texture_allocations;
        // The original counts each three-texture effect set as one allocation.
        let effect_set_allocations = prepared.layers.effect_allocations / 3;
        let effect_allocations = effect_set_allocations
            + prepared.effects.buffer_allocations
            + prepared.effects.bind_groups;
        self.texture_allocations = self
            .texture_allocations
            .wrapping_add(layer_allocations as u32);
        self.effect_allocations = self
            .effect_allocations
            .wrapping_add(effect_allocations as u32);
        self.last = empty_receipt();

        let source = resources.source.source();
        let layer = source.layers().metrics();
        let state_mask_kind = source.draws().state_mask_kind();
        if !layer.has_materialized_layers && state_mask_kind.is_none() {
            return self;
        }

        let layer_budget = source.layers().layer_budget();
        let cache_budget = source.layers().cache_budget();
        let (texture_generation, effect_texture_generation) =
            active_generations(resources.frames.targets());
        let effect_kind = if layer.shader_effect_count != 0 {
            GROUP_EFFECT_WPF_SHADER
        } else if layer.has_drop_shadows {
            GROUP_EFFECT_DROP_SHADOW
        } else if layer.has_layer_effects {
            GROUP_EFFECT_GAUSSIAN_BLUR
        } else {
            GROUP_EFFECT_NONE
        };
        let (shader_uniforms, shader_source_uniforms) = if replay_cache_hit {
            (0, 0)
        } else {
            shader_uniform_uploads(resources)
        };
        let effect_uniforms = prepared.effects.uniform_upload_bytes + shader_uniforms;
        let mask_uniforms = prepared.masks.uniform_upload_bytes;

        self.last = wire::LayerMetrics {
            texture_width: layer_budget
                .maximum_width()
                .max(cache_budget.maximum_width()),
            texture_height: layer_budget
                .maximum_height()
                .max(cache_budget.maximum_height()),
            texture_generation,
            allocation_count: self.texture_allocations,
            content_pass_count: executed.layer_content_passes as u32,
            composite_pass_count: layer.materialized_layer_count,
            cache_hit: u32::from(replay_cache_hit),
            texture_bytes: layer_budget.pooled_bytes()
                + cache_budget.pooled_bytes()
                + source.budget().destination_texture_bytes,
            vertex_upload_bytes: prepared.composite.vertex_upload_bytes,
            uniform_upload_bytes: prepared.layers.uniform_upload_bytes
                + prepared.advanced.layers.uniform_upload_bytes
                + prepared.advanced.uniform_upload_bytes
                + mask_uniforms
                + effect_uniforms
                + shader_source_uniforms,
            mask_kind: state_mask_kind.unwrap_or(layer.layer_mask_kind),
            mask_bind_group_generation,
            mask_uniform_upload_bytes: mask_uniforms,
            effect_kind,
            effect_revision: layer.effect_chain_revision,
            effect_pass_count: executed.effect_passes as u32,
            effect_cache_hit: u32::from(
                executed.effect_operations != 0
                    && executed.effect_cache_hits == executed.effect_operations,
            ),
            effect_uniform_upload_bytes: effect_uniforms,
            effect_texture_bytes: layer_budget.pooled_effect_bytes()
                + cache_budget.pooled_effect_bytes(),
            effect_count: layer.effect_node_count,
            effect_chain_revision: layer.effect_chain_revision,
            effect_texture_generation: if layer.has_layer_effects {
                effect_texture_generation
            } else {
                0
            },
            effect_allocation_count: if layer.has_layer_effects {
                self.effect_allocations
            } else {
                0
            },
            blend_mode: BLEND_SRC_OVER,
            ..empty_receipt()
        };
        self
    }
}

fn empty_receipt() -> wire::LayerMetrics {
    wire::LayerMetrics {
        struct_size: wire::LayerMetrics::WIRE_SIZE as u32,
        ..Default::default()
    }
}

fn active_generations(targets: &PreparedNativeLayerTargets) -> (u32, u32) {
    let mut color = 0;
    let mut effects = 0;
    for request in targets.plan().requests() {
        if request.target == NativeLayerTargetId::Root {
            continue;
        }
        if let Some(target) = targets.target(request.target) {
            if let Some(source) = target.color() {
                color = color.max(source.generation());
            }
            if let Some(source) = target.effects() {
                effects = effects.max(source.generation());
            }
        }
    }
    (color, effects)
}

fn shader_uniform_uploads(resources: &NativePreparedReplayResources) -> (u64, u64) {
    let mut parameters = 0;
    let mut captures = 0;
    for shader in resources.shaders.iter().flatten() {
        let metrics = shader.metrics();
        if metrics.shader.uniform_bytes != 0 {
            parameters += u64::from(shader.plan().replay().uniform_bytes);
        }
        captures += metrics.pictures.uniform_upload_bytes;
    }
    (parameters, captures)
}
