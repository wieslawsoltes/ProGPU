//! Retained MIL built-in effect layers, with source opacity before the filter.
use super::*;
use crate::native_scene::mil::filter_effects::FilterEffect;

const INVALID: MilStatus = MilStatus::InvalidGraph;
const UNSUPPORTED: MilStatus = MilStatus::UnsupportedCommand;

type EffectLayer = (wire::Layer, NativeSceneLayerHitTestMode);

/// A prepared stack in outer-to-inner source order. The selected source scope
/// leaves the actual final clip on the filter's composite.
pub(super) struct VisualFilterPlan {
    pub(super) content: Scope,
    layers: [Option<EffectLayer>; 2],
}

impl VisualFilterPlan {
    pub(super) fn push(&self, builder: &mut NativeSceneBuilder) -> Result<()> {
        for (pushed, (layer, hit)) in self.layers.iter().flatten().copied().enumerate() {
            if let Err(error) = builder.push_layer_with_source(layer, hit, None) {
                for _ in 0..pushed {
                    let _ = builder.pop_layer();
                }
                return Err(builder_error(error));
            }
        }
        Ok(())
    }

    pub(super) fn pop(&self, builder: &mut NativeSceneBuilder) -> Result<()> {
        for _ in self.layers.iter().flatten() {
            builder.pop_layer().map_err(builder_error)?;
        }
        Ok(())
    }
}

impl Compiler<'_> {
    pub(super) fn plan_visual_filter(
        &mut self,
        visual: &Visual,
        scope: Scope,
        parent_opacity: f64,
        has_local_cache_input: bool,
        source_mask: Option<u32>,
    ) -> Result<VisualFilterPlan> {
        let has_spatial_mask = visual.mask != 0
            && (self.graph.is_sampled_brush(visual.mask)
                || self
                    .graph
                    .typed_record(visual.mask, is_brush)
                    .is_ok_and(|record| {
                        matches!(
                            record.kind,
                            MilCommand::LinearGradientBrush | MilCommand::RadialGradientBrush
                        )
                    }));
        let isolate_source = !has_local_cache_input && (scope.opacity != 1.0 || has_spatial_mask);
        if isolate_source && parent_opacity != 1.0 {
            return Err(UNSUPPORTED);
        }
        let effect = self.graph.resolve_filter_effect(visual.effect)?;
        let revision = self.graph.shader_effect_revision(visual.effect)?;
        let hit_effect = self.hit_owners && !has_spatial_mask;
        let outer_hit = if hit_effect {
            NativeSceneLayerHitTestMode::SourceIdentityEffect
        } else {
            NativeSceneLayerHitTestMode::Unspecified
        };
        let inner_hit = if hit_effect {
            NativeSceneLayerHitTestMode::SourceOpacity
        } else {
            NativeSceneLayerHitTestMode::Unspecified
        };
        let filter = descriptor(effect, scope.transform, revision)?;
        let final_clip = scope.clip.is_some() || scope.geometry_clip.is_some();
        let bounds = match visual.source_bounds {
            VisualBounds::Extent(bounds) if filter.is_some() || final_clip || isolate_source => {
                Some(scope.transform.bounds(bounds)?)
            }
            _ => None,
        };
        let outer = if let Some((effect, radius)) = filter {
            let resource = self
                .builder
                .add_effect_chain(&[effect], effect.revision)
                .map_err(builder_error)?;
            let mut layer = plain_layer(1.0);
            layer.effect_resource_index = resource;
            layer.content_revision = revision;
            layer.composite_revision = revision;
            if let Some(bounds) = bounds {
                layer.flags |= SCENE_LAYER_BOUNDS;
                layer.bounds = expanded_bounds(bounds, effect, radius)?;
            }
            self.attach_output_clip(&mut layer, scope)?;
            Some((layer, outer_hit))
        } else if final_clip {
            let mut layer = plain_layer(1.0);
            layer.flags = SCENE_LAYER_FORCE_ISOLATION;
            set_bounds(&mut layer, bounds);
            self.attach_output_clip(&mut layer, scope)?;
            Some((layer, outer_hit))
        } else {
            None
        };
        let inner = if isolate_source {
            let mut layer = plain_layer(scope.opacity as f32);
            layer.flags = SCENE_LAYER_FORCE_ISOLATION | SCENE_LAYER_LINEAR_BYTE_OPACITY;
            if has_spatial_mask {
                layer.mask_resource_index = source_mask.ok_or(UNSUPPORTED)?;
            }
            set_bounds(&mut layer, bounds);
            Some((layer, inner_hit))
        } else {
            None
        };
        let mut content = scope;
        if outer.is_some() || inner.is_some() {
            content.clip = None;
            content.geometry_clip = None;
        }
        if isolate_source {
            content.opacity = 1.0;
        }
        Ok(VisualFilterPlan {
            content,
            layers: [outer, inner],
        })
    }
}

fn plain_layer(opacity: f32) -> wire::Layer {
    wire::Layer {
        struct_size: wire::Layer::WIRE_SIZE as u32,
        opacity,
        blend_mode: BLEND_SRC_OVER,
        mask_resource_index: SCENE_NO_INDEX,
        effect_resource_index: SCENE_NO_INDEX,
        ..Default::default()
    }
}

fn set_bounds(layer: &mut wire::Layer, bounds: Option<wire::ImageRect>) {
    if let Some(bounds) = bounds {
        layer.flags |= SCENE_LAYER_BOUNDS;
        layer.bounds = bounds;
    }
}

fn descriptor(
    effect: FilterEffect,
    transform: Affine,
    revision: u64,
) -> Result<Option<(wire::GroupEffect, f64)>> {
    let [a, b, c, d, _, _] = transform.0;
    let [sx, sy] = [a.hypot(b), c.hypot(d)];
    if !finite_f32(&[sx, sy]) || sx <= 0.0 || sy <= 0.0 {
        return Err(INVALID);
    }
    let dot = a * c + b * d;
    if !dot.is_finite() || dot.abs() > 1.0e-9 * sx * sy {
        return Err(UNSUPPORTED);
    }
    let scale = sx.min(sy);
    let radius = match effect {
        FilterEffect::Blur { radius, .. } | FilterEffect::DropShadow { radius, .. } => radius,
    };
    if radius > f64::from(u32::MAX) {
        return Err(UNSUPPORTED);
    }
    let radius = (radius.floor() * scale).floor().min(100.0);
    let sigma = (radius / 3.0) as f32;
    let mut descriptor = wire::GroupEffect {
        struct_size: wire::GroupEffect::WIRE_SIZE as u32,
        revision: ((revision ^ (revision >> 32)) as u32).max(1),
        sigma_x: sigma,
        sigma_y: sigma,
        ..Default::default()
    };
    match effect {
        FilterEffect::Blur { box_kernel, .. } => {
            if sigma <= 0.01 {
                return Ok(None);
            }
            descriptor.kind = if box_kernel {
                descriptor.sigma_x = radius as f32;
                descriptor.sigma_y = descriptor.sigma_x;
                GROUP_EFFECT_BOX_BLUR
            } else {
                GROUP_EFFECT_GAUSSIAN_BLUR
            };
        }
        FilterEffect::DropShadow {
            depth,
            direction,
            opacity,
            color: [r, g, blue, alpha],
            ..
        } => {
            let radians = direction * std::f64::consts::PI / 180.0;
            let distance = depth * scale;
            let offset_x = distance * radians.cos();
            let offset_y = -distance * radians.sin();
            descriptor.kind = GROUP_EFFECT_DROP_SHADOW;
            descriptor.offset_x = (offset_x * (a / sx) + offset_y * (c / sy)) as f32;
            descriptor.offset_y = (offset_x * (b / sx) + offset_y * (d / sy)) as f32;
            descriptor.color_r = r;
            descriptor.color_g = g;
            descriptor.color_b = blue;
            descriptor.color_a = alpha * opacity as f32;
            if !descriptor.offset_x.is_finite()
                || !descriptor.offset_y.is_finite()
                || ![r, g, blue, descriptor.color_a]
                    .iter()
                    .all(|value| (0.0..=1.0).contains(value))
            {
                return Err(UNSUPPORTED);
            }
        }
    }
    Ok(Some((descriptor, radius)))
}

fn expanded_bounds(
    source: wire::ImageRect,
    effect: wire::GroupEffect,
    radius: f64,
) -> Result<wire::ImageRect> {
    let [left, top, width, height] =
        [source.x, source.y, source.width, source.height].map(f64::from);
    let [right, bottom] = [left + width, top + height];
    let [x, y, far_x, far_y] = if effect.kind == GROUP_EFFECT_DROP_SHADOW {
        let [dx, dy] = [effect.offset_x, effect.offset_y].map(f64::from);
        let nearer = |edge, shadow| if shadow < edge { shadow } else { edge };
        let farther = |edge, shadow| if shadow > edge { shadow } else { edge };
        [
            nearer(left, left + dx - radius),
            nearer(top, top + dy - radius),
            farther(right, right + dx + radius),
            farther(bottom, bottom + dy + radius),
        ]
    } else {
        [left - radius, top - radius, right + radius, bottom + radius]
    };
    let width = far_x - x;
    let height = far_y - y;
    if !finite_f32(&[x, y, width, height]) || width <= 0.0 || height <= 0.0 {
        return Err(INVALID);
    }
    Ok(wire::ImageRect {
        x: x as f32,
        y: y as f32,
        width: width as f32,
        height: height as f32,
    })
}
