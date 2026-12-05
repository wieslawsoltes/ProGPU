//! Ordered WPF ShaderEffect replay with independent source and target frames.
use super::*;
use crate::native_scene::mil::{
    effects::{
        MilShaderCaptureConditions, MilShaderSampleConditions, MilShaderSamplePlan,
        ResolvedMilShader, ShaderSamplerOwnership,
    },
    source_transforms::MilShaderSourceOpacity,
};

pub(super) struct VisualShader {
    pub output: wire::Layer,
    pub input: Option<wire::Layer>,
    pub content: Scope,
    pub detached: bool,
}

struct SourceVisual<'a> {
    handle: u32,
    visual: &'a Visual,
    depth: usize,
}

impl VisualShader {
    pub(super) fn push(&self, builder: &mut NativeSceneBuilder) -> Result<()> {
        builder.push_layer(self.output).map_err(builder_error)?;
        if let Some(input) = self.input {
            builder.push_layer(input).map_err(builder_error)?;
        }
        Ok(())
    }

    pub(super) fn pop(self, builder: &mut NativeSceneBuilder) -> Result<()> {
        if self.input.is_some() {
            builder.pop_layer().map_err(builder_error)?;
        }
        builder.pop_layer().map_err(builder_error)
    }
}

impl Compiler<'_> {
    pub(super) fn plan_visual_shader(
        &mut self,
        visual_handle: u32,
        visual: &Visual,
        scope: Scope,
        parent_opacity: f64,
        depth: usize,
    ) -> Result<VisualShader> {
        let graph = self.graph;
        let shader = graph.resolve_shader_effect(visual.effect)?;
        let VisualBounds::Extent(bounds) = visual.source_bounds else {
            return Err(MilStatus::UnsupportedCommand);
        };
        let revision = graph.shader_effect_revision(visual.effect)?;
        let mask = self.is_spatial_brush(visual.mask);
        let opacity = MilShaderSourceOpacity::resolve(
            parent_opacity,
            scope.opacity,
            visual.cache != 0,
            mask,
        )?;
        let dpi = self.has_request.then_some(self.dpi);
        let requires_samples = scope.source_history.is_some_and(|history| {
            history.requires_final_samples(
                scope.transform.0,
                dpi,
                scope.geometry_clip.is_some(),
                scope.source_clip.edges,
            )
        });
        if !requires_samples {
            match shader.effect.capture_plan(
                bounds,
                MilShaderCaptureConditions {
                    world: scope.transform.0,
                    dpi,
                    source: scope.source_history,
                    has_cache_input: visual.cache != 0,
                    visual_brush: self.visual_brush_depth != 0,
                    isolate_source_composite: opacity.isolated,
                    has_vector_mask: scope.geometry_clip.is_some(),
                    edge_aliased: scope.aliased,
                    clip: scope.clip,
                },
            ) {
                Ok(plan) => {
                    let sampler = if matches!(shader.sampler, MilShaderSampler::Implicit) {
                        None
                    } else {
                        Some(self.capture_shader_sampler(
                            shader.sampler,
                            plan.sampler_size(dpi)?,
                            scope,
                        )?)
                    };
                    let effect =
                        shader.publish(&mut self.builder, revision, sampler, plan.frame)?;
                    let mut output = shader_layer(plan.bounds, effect, revision);
                    let mut clip = scope;
                    clip.clip = plan.final_clip;
                    self.attach_output_clip(&mut output, clip)?;
                    let mut content = scope;
                    content.clear_output_clip();
                    let input_mask = if mask && opacity.isolated {
                        Some(self.spatial_opacity_mask(visual.mask, bounds, content, None, None)?)
                    } else {
                        None
                    };
                    let input =
                        opacity.input_layer(input_mask, Some(scope.transform.bounds(bounds)?));
                    if input.is_some() {
                        content.opacity = 1.0;
                    }
                    return Ok(VisualShader {
                        output,
                        input,
                        content,
                        detached: false,
                    });
                }
                Err(MilStatus::UnsupportedCommand) => {}
                Err(error) => return Err(error),
            }
        }
        let source = scope.source_history.ok_or(MilStatus::UnsupportedCommand)?;
        let dpi = dpi.ok_or(MilStatus::UnsupportedCommand)?;
        if self.graph.resources[&visual_handle].kind != TYPE_VISUAL
            || visual.scroll_enabled
            || depth >= MAX_VISUAL_DEPTH
        {
            return Err(MilStatus::UnsupportedCommand);
        }
        let plan = shader.effect.sample_plan(
            bounds,
            MilShaderSampleConditions {
                source,
                dpi,
                has_cache_input: visual.cache != 0,
                visual_brush: self.visual_brush_depth != 0,
                records_hit_owners: self.hit_owners,
                has_unproven_mask: scope.geometry_clip.is_some() && !scope.source_mask_proven,
                has_unproven_clip: scope.clip.is_some() && !scope.source_clip.proven,
                source_clip: scope.source_clip.edges,
                edge_aliased: scope.aliased,
            },
        )?;
        self.plan_sampled_shader(
            shader,
            plan,
            revision,
            SourceVisual {
                handle: visual_handle,
                visual,
                depth,
            },
            bounds,
            scope,
        )
    }

    fn plan_sampled_shader(
        &mut self,
        shader: ResolvedMilShader<'_>,
        plan: MilShaderSamplePlan,
        revision: u64,
        SourceVisual {
            handle: visual_handle,
            visual,
            depth,
        }: SourceVisual<'_>,
        local_bounds: [f64; 4],
        scope: Scope,
    ) -> Result<VisualShader> {
        let capture_id = plan.input_scene_id(self.builder.scene_id(), visual_handle);
        let bytes = self.capture_scene(capture_id, [1.0; 2], false, |compiler| {
            let mut content = scope.without_output_coverage();
            content.transform = Affine(plan.input_transform());
            content.source_history =
                Some(effects::MilShaderTransformHistory::private_capture(plan));
            content.subpixel_text_disabled = true;
            guidelines::apply_static(
                &mut compiler.builder,
                &mut content,
                [&visual.guidelines[0], &visual.guidelines[1]],
                false,
            )?;
            compiler.save_scope(content, Default::default())?;
            let mask = if compiler.is_spatial_brush(visual.mask) {
                Some(compiler.spatial_opacity_mask(
                    visual.mask,
                    local_bounds,
                    content,
                    None,
                    None,
                )?)
            } else {
                None
            };
            let opacity = MilShaderSourceOpacity {
                alpha: scope.opacity,
                isolated: scope.opacity != 1.0 || mask.is_some(),
            };
            let input = opacity.input_layer(mask, None);
            if let Some(layer) = input {
                compiler.builder.push_layer(layer).map_err(builder_error)?;
            }
            compiler.sampled_capture_depth += 1;
            let result = compiler.paint_visual_payload(visual_handle, visual, content, depth);
            compiler.sampled_capture_depth -= 1;
            result?;
            if input.is_some() {
                compiler.builder.pop_layer().map_err(builder_error)?;
            }
            compiler.builder.restore().map_err(builder_error)
        })?;
        let picture = self.add_capture_image(plan.capture.size, &bytes)?;
        let sampler =
            self.capture_shader_sampler_optional(shader.sampler, plan.capture.size, scope)?;
        let effect = shader.publish(&mut self.builder, revision, sampler, plan.bind(picture))?;
        let mut output = shader_layer(plan.bounds, effect, revision);
        // The physical sample frame already owns the independently rounded
        // rectangular output clip. The actual retained vector mask stays here.
        output.mask_resource_index = scope
            .geometry_clip
            .map_or(SCENE_NO_INDEX, |clip| clip.resource);
        let mut content = scope;
        content.clear_output_clip();
        Ok(VisualShader {
            output,
            input: None,
            content,
            detached: true,
        })
    }

    fn capture_shader_sampler_optional(
        &mut self,
        sampler: MilShaderSampler,
        size: [u32; 2],
        scope: Scope,
    ) -> Result<Option<u32>> {
        if matches!(sampler, MilShaderSampler::Implicit) {
            Ok(None)
        } else {
            self.capture_shader_sampler(sampler, size, scope).map(Some)
        }
    }

    fn capture_shader_sampler(
        &mut self,
        sampler: MilShaderSampler,
        size: [u32; 2],
        mut scope: Scope,
    ) -> Result<u32> {
        let (handle, ownership) = match sampler {
            MilShaderSampler::Implicit => return Err(MilStatus::InvalidGraph),
            MilShaderSampler::BitmapCacheBrush(handle) => {
                return self.capture_cache_sampler(handle);
            }
            MilShaderSampler::ImageBrush(handle) => (handle, ShaderSamplerOwnership::DrawingImage),
            MilShaderSampler::VisualBrush(handle) => (handle, ShaderSamplerOwnership::Visual),
        };
        let mut revision = FNV_OFFSET;
        self.graph
            .append_cache_resource_revision(handle, ownership, false, &mut revision)?;
        let mut identity = self.builder.scene_id();
        hash_slice(&mut identity, &handle.to_le_bytes());
        for side in size {
            hash_slice(&mut identity, &side.to_le_bytes());
        }
        let [w, h] = size.map(f64::from);
        scope.transform = Affine::default();
        scope.source_history = None;
        let stream = self.capture_brush_rectangle(
            handle,
            [0.0, 0.0, w, h],
            scope,
            finish_hash(identity),
            [1.0; 2],
            true,
        )?;
        self.add_capture_image(size, &stream)
    }
}

fn shader_layer(bounds: wire::ImageRect, effect: u32, revision: u64) -> wire::Layer {
    wire::Layer {
        flags: SCENE_LAYER_BOUNDS,
        bounds,
        opacity: 1.0,
        blend_mode: BLEND_SRC_OVER,
        mask_resource_index: SCENE_NO_INDEX,
        effect_resource_index: effect,
        content_revision: revision,
        composite_revision: revision,
        ..Default::default()
    }
}
