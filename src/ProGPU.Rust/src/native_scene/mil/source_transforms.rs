//! Original per-push MIL source shader transform and clip witnesses.
use super::{effects::MilShaderTransformHistory, *};
use crate::native_scene::NO_INDEX;

const IDENTITY: [f32; 6] = [1.0, 0.0, 0.0, 1.0, 0.0, 0.0];

impl MilShaderTransformHistory {
    /// This physical root derives from the actual selected target. A synthetic
    /// compiler or VisualBrush does not establish a source root witness.
    pub(super) fn root(dpi: [f64; 2]) -> Option<Self> {
        let scale = dpi.map(|v| v as f32);
        if scale.into_iter().any(|v| !v.is_finite() || v <= 0.0) {
            return None;
        }
        let physical = [scale[0], 0.0, 0.0, scale[1], 0.0, 0.0];
        Some(Self {
            physical,
            local: IDENTITY,
            parent: physical,
            visual_offset: [0.0; 2],
            affine: false,
        })
    }

    /// The actual private child texture has its own DPI-one source frame.
    pub(super) fn private_capture(plan: effects::MilShaderSamplePlan) -> Self {
        let physical = plan.input_transform().map(|value| value as f32);
        Self {
            physical,
            local: IDENTITY,
            parent: physical,
            visual_offset: [0.0; 2],
            affine: false,
        }
    }

    /// Prove the existing logical world frame against every original physical
    /// coefficient. Independently mapped geometry clips consume this proof.
    pub(super) fn matches_world(self, world: [f64; 6], [dpi_x, dpi_y]: [f64; 2]) -> bool {
        let [a, b, c, d, x, y] = world;
        let [pa, pb, pc, pd, px, py] = self.physical.map(f64::from);
        a * dpi_x == pa
            && d * dpi_y == pd
            && x * dpi_x == px
            && y * dpi_y == py
            && if self.affine {
                b * dpi_y == pb && c * dpi_x == pc
            } else {
                b == 0.0 && c == 0.0
            }
    }

    /// Select the explicit output lattice only for the original source gates.
    /// Old successful v1-v4 frames keep their normal capture path.
    pub(super) fn requires_final_samples(
        self,
        world: [f64; 6],
        dpi: Option<[f64; 2]>,
        has_mask: bool,
        clip: Option<[f32; 4]>,
    ) -> bool {
        let [a, _, _, d, x, y] = self.physical;
        self.affine
            || has_mask
            || !exact_capture_scale(a)
            || !exact_capture_scale(d)
            || fractional(x)
            || fractional(y)
            || clip.is_some_and(|edges| edges.into_iter().any(fractional))
            || dpi.is_some_and(|[dpi_x, dpi_y]| {
                world[0] * dpi_x != f64::from(a)
                    || world[3] * dpi_y != f64::from(d)
                    || world[4] * dpi_x != f64::from(x)
                    || world[5] * dpi_y != f64::from(y)
            })
    }
}

/// Independently proven original physical rectangle clip. A failed proof
/// keeps earlier source metadata, but cannot select the source layer.
#[derive(Clone, Copy, Debug)]
pub(super) struct MilShaderClipHistory {
    pub proven: bool,
    pub edges: Option<[f32; 4]>,
}

impl Default for MilShaderClipHistory {
    fn default() -> Self {
        Self {
            proven: true,
            edges: None,
        }
    }
}

impl MilShaderClipHistory {
    pub(super) fn invalidate(&mut self) {
        self.proven = false;
    }
}

impl ResourceGraph {
    /// Witness one original Visual push, using the actual selected typed
    /// transform and the caller's original post-snapping visual offset.
    pub(super) fn source_shader_history(
        &self,
        parent: Option<MilShaderTransformHistory>,
        local: u32,
        offset: [f64; 2],
        enabled: bool,
    ) -> Option<MilShaderTransformHistory> {
        let parent = parent.filter(|_| enabled)?;
        let axis = if parent.affine {
            None
        } else {
            self.source_primitive(local, false, 0)
        };
        let (local, affine) = if let Some(axis) = axis {
            (axis, false)
        } else {
            (self.source_primitive(local, true, 0)?, true)
        };
        let [x, y] = offset.map(|v| v as f32);
        let offset = [1.0, 0.0, 0.0, 1.0, x, y];
        let visual_to_parent = compose(offset, parent.physical, affine);
        let physical = compose(local, visual_to_parent, affine);
        Some(MilShaderTransformHistory {
            physical,
            local,
            parent: parent.physical,
            visual_offset: [x, y],
            affine,
        })
    }

    /// Apply the original true rectangle source clip as an independent
    /// physical witness after the logical clip operation was admitted.
    pub(super) fn source_shader_rect_clip(
        &self,
        history: Option<MilShaderTransformHistory>,
        local: u32,
        [x, y, w, h]: [f64; 4],
        prior: Option<[f32; 4]>,
    ) -> Result<Option<[f32; 4]>> {
        let Some(history) = history else {
            return Ok(None);
        };
        let Some(local) = self.source_primitive(local, history.affine, 0) else {
            return Ok(None);
        };
        let transform = compose(local, history.physical, history.affine);
        let [a, b, c, d, tx, ty] = transform;
        let input = [x, y, x + w, y + h].map(|v| v as f32);
        let physical = if history.affine {
            if !((b == 0.0 && c == 0.0) || (a == 0.0 && d == 0.0)) {
                return Err(MilStatus::UnsupportedCommand);
            }
            affine_bounds(transform, input)
        } else {
            [
                input[0] * a + tx,
                input[1] * d + ty,
                input[2] * a + tx,
                input[3] * d + ty,
            ]
        };
        if !physical.into_iter().all(f32::is_finite) {
            return Ok(None);
        }
        Ok(Some(prior.map_or(physical, |old| intersect(old, physical))))
    }

    pub(super) fn extend_source_shader_clip(
        &self,
        clip: &mut MilShaderClipHistory,
        history: Option<MilShaderTransformHistory>,
        local: u32,
        bounds: [f64; 4],
    ) -> Result<()> {
        if clip.proven {
            if let Some(edges) = self.source_shader_rect_clip(history, local, bounds, clip.edges)? {
                clip.edges = Some(edges);
            } else {
                clip.invalidate();
            }
        }
        Ok(())
    }

    fn source_primitive(&self, handle: u32, affine: bool, depth: usize) -> Option<[f32; 6]> {
        use MilCommand::*;
        if handle == 0 {
            return Some(IDENTITY);
        }
        if depth >= MAX_VISUAL_DEPTH {
            return None;
        }
        let record = self.typed_record(handle, is_transform).ok()?;
        let view = record.view();
        let matrix = match view.kind {
            TransformGroup => {
                let mut matrix = IDENTITY;
                for &child in record.dependencies.iter() {
                    let child = self.source_primitive(child, affine, depth + 1)?;
                    matrix = compose(matrix, child, affine);
                }
                matrix
            }
            MatrixTransform | TranslateTransform => {
                self.transform(handle).ok()?.0.map(|v| v as f32)
            }
            ScaleTransform if affine => {
                let mut values = [0.0; 4];
                for (i, value) in values.iter_mut().enumerate() {
                    *value = self
                        .animated_double(view.double(8 + i * 8).ok()?, view.word(40 + i * 4).ok()?)
                        .ok()?;
                }
                if !finite_f32(&values) {
                    return None;
                }
                let [x, y, cx, cy] = values.map(|v| v as f32);
                let before = [1.0, 0.0, 0.0, 1.0, -cx, -cy];
                let core = [x, 0.0, 0.0, y, 0.0, 0.0];
                let after = [1.0, 0.0, 0.0, 1.0, cx, cy];
                compose(compose(before, core, true), after, true)
            }
            ScaleTransform => self.transform(handle).ok()?.0.map(|v| v as f32),
            // These constructors require their own original sin/cos/tan proof.
            // A matrix supplied by a named resource's ordinary evaluator
            // cannot establish this source path even if a group cancels it.
            RotateTransform | SkewTransform => return None,
            _ => return None,
        };
        let admitted = matrix.into_iter().all(f32::is_finite)
            && (affine
                || (matrix[1] == 0.0 && matrix[2] == 0.0 && matrix[0] > 0.0 && matrix[3] > 0.0));
        admitted.then_some(matrix)
    }
}

/// Original inner opacity/mask input for a shader. The unpainted source and its
/// output remain independently owned even when the source alpha is zero.
#[derive(Clone, Copy, Debug)]
pub(super) struct MilShaderSourceOpacity {
    pub alpha: f64,
    pub isolated: bool,
}

impl MilShaderSourceOpacity {
    pub(super) fn resolve(
        parent_alpha: f64,
        current_alpha: f64,
        has_cache_input: bool,
        has_spatial_mask: bool,
    ) -> Result<Self> {
        if !(0.0..=1.0).contains(&current_alpha) {
            return Err(MilStatus::InvalidGraph);
        }
        let isolated = !has_cache_input && (current_alpha != 1.0 || has_spatial_mask);
        if isolated && parent_alpha != 1.0 {
            return Err(MilStatus::UnsupportedCommand);
        }
        Ok(Self {
            alpha: current_alpha,
            isolated,
        })
    }

    pub(super) fn input_layer(
        self,
        mask: Option<u32>,
        bounds: Option<wire::ImageRect>,
    ) -> Option<wire::Layer> {
        use crate::native_scene::wire::{WireRecord, constants::*};
        if !self.isolated && mask.is_none() {
            return None;
        }
        Some(wire::Layer {
            struct_size: wire::Layer::WIRE_SIZE as u32,
            flags: SCENE_LAYER_FORCE_ISOLATION
                | SCENE_LAYER_LINEAR_BYTE_OPACITY
                | if bounds.is_some() {
                    SCENE_LAYER_BOUNDS
                } else {
                    0
                },
            bounds: bounds.unwrap_or_default(),
            opacity: self.alpha as f32,
            blend_mode: BLEND_SRC_OVER,
            mask_resource_index: mask.unwrap_or(NO_INDEX),
            effect_resource_index: NO_INDEX,
            ..Default::default()
        })
    }
}

fn compose(local: [f32; 6], parent: [f32; 6], affine: bool) -> [f32; 6] {
    let [a, b, c, d, x, y] = local;
    let [u, v, w, z, tx, ty] = parent;
    if affine {
        [
            a * u + b * w,
            a * v + b * z,
            c * u + d * w,
            c * v + d * z,
            (x * u + y * w) + (1.0 * tx),
            (x * v + y * z) + (1.0 * ty),
        ]
    } else {
        [a * u, 0.0, 0.0, d * z, x * u + tx, y * z + ty]
    }
}

fn exact_capture_scale(value: f32) -> bool {
    (1.0 / 256.0..=256.0).contains(&value) && value.to_bits() & 0x7f_ffff == 0
}

fn fractional(value: f32) -> bool {
    value != value.floor()
}

fn affine_bounds([a, b, c, d, tx, ty]: [f32; 6], [x, y, r, s]: [f32; 4]) -> [f32; 4] {
    let points =
        [[x, y], [r, y], [x, s], [r, s]].map(|[x, y]| [x * a + y * c + tx, x * b + y * d + ty]);
    let [x, y] = points[0];
    let mut bounds = [x, y, x, y];
    for [x, y] in points {
        if !x.is_finite() || !y.is_finite() {
            return [f32::NAN; 4];
        }
        bounds = [
            minimum(bounds[0], x),
            minimum(bounds[1], y),
            maximum(bounds[2], x),
            maximum(bounds[3], y),
        ];
    }
    bounds
}

fn intersect(left: [f32; 4], right: [f32; 4]) -> [f32; 4] {
    let x = maximum(left[0], right[0]);
    let y = maximum(left[1], right[1]);
    [
        x,
        y,
        maximum(x, minimum(left[2], right[2])),
        maximum(y, minimum(left[3], right[3])),
    ]
}

fn minimum(a: f32, b: f32) -> f32 {
    if b < a { b } else { a }
}

fn maximum(a: f32, b: f32) -> f32 {
    if a < b { b } else { a }
}
