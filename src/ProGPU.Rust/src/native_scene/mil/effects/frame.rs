//! Original MIL shader capture admission and independent source output frames.
use super::{super::compile::Affine, *};
use crate::shader_effect::{AffineFrameRecord, CaptureFrame, SampleFrameRecord, SampleLattice};
use bytemuck::Zeroable;

const MAXIMUM_PHYSICAL_EDGE: f32 = 16_777_216.0;
const MAXIMUM_SAMPLER_SIZE: f64 = 16_384.0;

/// The actual original float pushes and final aggregate for this occurrence.
#[derive(Clone, Copy, Debug)]
pub(in crate::native_scene::mil) struct MilShaderTransformHistory {
    pub physical: [f32; 6],
    pub local: [f32; 6],
    pub parent: [f32; 6],
    pub visual_offset: [f32; 2],
    pub affine: bool,
}

#[derive(Clone, Copy, Debug)]
pub(in crate::native_scene::mil) struct MilShaderCaptureConditions {
    pub world: [f64; 6],
    pub dpi: Option<[f64; 2]>,
    pub source: Option<MilShaderTransformHistory>,
    pub has_cache_input: bool,
    pub visual_brush: bool,
    pub isolate_source_composite: bool,
    pub has_vector_mask: bool,
    pub edge_aliased: bool,
    pub clip: Option<wire::ImageRect>,
}

#[derive(Clone, Copy, Debug)]
pub(in crate::native_scene::mil) struct MilShaderSampleConditions {
    pub source: MilShaderTransformHistory,
    pub dpi: [f64; 2],
    pub has_cache_input: bool,
    pub visual_brush: bool,
    pub records_hit_owners: bool,
    pub has_unproven_mask: bool,
    pub has_unproven_clip: bool,
    pub source_clip: Option<[f32; 4]>,
    pub edge_aliased: bool,
}

#[derive(Clone, Copy, Debug)]
pub(in crate::native_scene::mil) struct MilShaderCapturePlan {
    pub frame: MilShaderFrame,
    pub bounds: wire::ImageRect,
    pub final_clip: Option<wire::ImageRect>,
}

impl MilShaderCapturePlan {
    /// Original explicit sampler extent. A source-frame texture is independent
    /// of the world envelope and must stay in the exact admitted integer range.
    pub fn sampler_size(self, dpi: Option<[f64; 2]>) -> Result<[u32; 2]> {
        let dpi = dpi.ok_or(MilStatus::UnsupportedCommand)?;
        let size = match self.frame {
            MilShaderFrame::Capture(frame) => {
                return Ok([frame.capture_width, frame.capture_height]);
            }
            MilShaderFrame::Legacy => [
                f64::from(self.bounds.width) * dpi[0],
                f64::from(self.bounds.height) * dpi[1],
            ],
            _ => return Err(MilStatus::InvalidGraph),
        };
        if size.into_iter().any(|value| {
            !value.is_finite()
                || value <= 0.0
                || value > MAXIMUM_SAMPLER_SIZE
                || value != value.floor()
        }) {
            return Err(MilStatus::UnsupportedCommand);
        }
        Ok(size.map(|value| value as u32))
    }
}

#[derive(Clone, Copy, Debug)]
enum SamplePlacement {
    Diagonal(wire::ShaderSampleFrame),
    Affine(wire::ShaderAffineFrame),
}

#[derive(Clone, Copy, Debug)]
pub(in crate::native_scene::mil) struct MilShaderSamplePlan {
    placement: SamplePlacement,
    pub capture: SampleLattice,
    pub scale: [f32; 2],
    pub bounds: wire::ImageRect,
}

impl MilShaderSamplePlan {
    /// Capture into the source scale-space lattice with DPI one and its exact
    /// signed origin removed. Final-device placement stays in the descriptor.
    pub fn input_transform(self) -> [f64; 6] {
        let [x, y] = self.scale.map(f64::from);
        let [origin_x, origin_y] = self.capture.origin.map(f64::from);
        [x, 0.0, 0.0, y, -origin_x, -origin_y]
    }

    pub fn bind(self, input_picture: u32) -> MilShaderFrame {
        match self.placement {
            SamplePlacement::Diagonal(frame) => MilShaderFrame::Samples {
                input_picture,
                frame,
            },
            SamplePlacement::Affine(frame) => MilShaderFrame::Affine {
                input_picture,
                frame,
            },
        }
    }

    /// The original independent captured-input identity and allocation domain.
    pub fn input_scene_id(self, parent_scene: u64, visual: u32) -> u64 {
        let mut hash = parent_scene;
        for bytes in [
            0x53494e50u32.to_le_bytes(),
            visual.to_le_bytes(),
            self.capture.origin[0].to_le_bytes(),
            self.capture.origin[1].to_le_bytes(),
            self.capture.size[0].to_le_bytes(),
            self.capture.size[1].to_le_bytes(),
            self.scale[0].to_le_bytes(),
            self.scale[1].to_le_bytes(),
        ] {
            for byte in bytes {
                hash = (hash ^ u64::from(byte)).wrapping_mul(1_099_511_628_211);
            }
        }
        hash.max(1)
    }
}

impl MilShaderEffect {
    /// Plan the original positive-axis or exact integral-residual capture.
    pub(in crate::native_scene::mil) fn capture_plan(
        &self,
        bounds: [f64; 4],
        conditions: MilShaderCaptureConditions,
    ) -> Result<MilShaderCapturePlan> {
        let unsupported = MilStatus::UnsupportedCommand;
        let [a, b, c, d, x, y] = conditions.world;
        if b != 0.0 || c != 0.0 || a <= 0.0 || d <= 0.0 {
            return Err(unsupported);
        }
        let world = Affine(conditions.world);
        let layer_bounds = if self.padding.iter().all(|v| *v == 0.0) {
            world.bounds(bounds)
        } else {
            let [l, t, r, b] = padded_edges(bounds, self.padding)?.map(f64::from);
            world.bounds([l, t, r - l, b - t])
        }
        .map_err(|_| unsupported)?;
        if layer_bounds.width <= 0.0 || layer_bounds.height <= 0.0 {
            return Err(unsupported);
        }
        let legacy = MilShaderCapturePlan {
            frame: MilShaderFrame::Legacy,
            bounds: layer_bounds,
            final_clip: conditions.clip,
        };
        let Some([dpi_x, dpi_y]) = conditions.dpi else {
            return Ok(legacy);
        };
        let physical = [
            f64::from(layer_bounds.x) * dpi_x,
            f64::from(layer_bounds.y) * dpi_y,
            f64::from(layer_bounds.width) * dpi_x,
            f64::from(layer_bounds.height) * dpi_y,
        ];
        if physical.into_iter().all(|v| v == v.floor()) {
            return Ok(legacy);
        }
        let source = conditions.source.ok_or(unsupported)?;
        if conditions.has_cache_input
            || conditions.visual_brush
            || conditions.isolate_source_composite
            || conditions.has_vector_mask
            || !conditions.edge_aliased
        {
            return Err(unsupported);
        }
        let [source_a, _, _, source_d, source_x, source_y] = source.physical;
        if [a * dpi_x, d * dpi_y, x * dpi_x, y * dpi_y]
            != [source_a, source_d, source_x, source_y].map(f64::from)
        {
            return Err(unsupported);
        }
        let local = padded_edges(bounds, self.padding)?;
        let frame = CaptureFrame {
            local,
            scale: [source_a, source_d],
            offset: [source_x, source_y],
            dpi: [dpi_x, dpi_y],
            ..CaptureFrame::zeroed()
        }
        .complete()
        .map_err(|_| unsupported)?;
        if local.into_iter().enumerate().any(|(i, v)| {
            original_edge(source, v, i % 2) != v * frame.scale[i % 2] + frame.offset[i % 2]
        }) {
            return Err(unsupported);
        }
        let [l, t, r, b] = frame.output_coverage().map_err(|_| unsupported)?;
        let clip = wire::ImageRect {
            x: (f64::from(l) / dpi_x) as f32,
            y: (f64::from(t) / dpi_y) as f32,
            width: (f64::from(r - l) / dpi_x) as f32,
            height: (f64::from(b - t) / dpi_y) as f32,
        };
        let projected = |clip: wire::ImageRect| {
            [
                f64::from(clip.x) * dpi_x,
                f64::from(clip.y) * dpi_y,
                f64::from(clip.x + clip.width) * dpi_x,
                f64::from(clip.y + clip.height) * dpi_y,
            ]
        };
        if projected(clip) != [l, t, r, b].map(f64::from) {
            return Err(unsupported);
        }
        let clip = conditions.clip.map_or(clip, |prior| intersect(prior, clip));
        if projected(clip)
            .into_iter()
            .any(|v| !v.is_finite() || v != v.floor())
        {
            return Err(unsupported);
        }
        Ok(MilShaderCapturePlan {
            frame: MilShaderFrame::Capture(capture_wire(frame)),
            bounds: layer_bounds,
            final_clip: Some(clip),
        })
    }

    /// Plan the original output sampled at its independent final device frame.
    /// The caller supplies the source's actual transform and clip witnesses.
    pub(in crate::native_scene::mil) fn sample_plan(
        &self,
        bounds: [f64; 4],
        conditions: MilShaderSampleConditions,
    ) -> Result<MilShaderSamplePlan> {
        let unsupported = MilStatus::UnsupportedCommand;
        if conditions.has_cache_input
            || conditions.visual_brush
            || conditions.records_hit_owners
            || conditions.has_unproven_mask
            || conditions.has_unproven_clip
        {
            return Err(unsupported);
        }
        let source = conditions.source;
        let [a, b, c, d, x, y] = source.physical;
        if !source.affine && (b != 0.0 || c != 0.0 || a <= 0.0 || d <= 0.0) {
            return Err(unsupported);
        }
        let local = padded_edges(bounds, self.padding)?;
        let mut clip = if source.affine {
            let mut bounds = affine_bounds(source.local, local);
            for (i, edge) in bounds.iter_mut().enumerate() {
                *edge += source.visual_offset[i % 2];
            }
            affine_bounds(source.parent, bounds)
        } else {
            std::array::from_fn(|i| original_edge(source, local[i], i % 2))
        };
        if !conditions.edge_aliased {
            clip = [
                (clip[0] - 1.0).floor(),
                (clip[1] - 1.0).floor(),
                (clip[2] + 1.0).ceil(),
                (clip[3] + 1.0).ceil(),
            ];
        }
        if let Some(prior) = conditions.source_clip {
            clip[0] = maximum(clip[0], prior[0]);
            clip[1] = maximum(clip[1], prior[1]);
            clip[2] = maximum(clip[0], minimum(clip[2], prior[2]));
            clip[3] = maximum(clip[1], minimum(clip[3], prior[3]));
        }
        if clip
            .into_iter()
            .any(|v| !v.is_finite() || v.abs() > MAXIMUM_PHYSICAL_EDGE)
        {
            return Err(unsupported);
        }
        let record = SampleFrameRecord {
            local,
            scale: [a, d],
            offset: [x, y],
            dpi: conditions.dpi,
            clip: clip.map(|edge| aliased_edge(edge) as f32),
            clip_antialias: u32::from(!conditions.edge_aliased),
            ..SampleFrameRecord::zeroed()
        };
        let (placement, sample) = if source.affine {
            let complete = AffineFrameRecord {
                placement: record,
                source_cross: [b, c],
                quad_cross: [0.0; 2],
            }
            .complete()
            .map_err(|_| unsupported)?;
            let sample = complete.resolve().map_err(|_| unsupported)?;
            let frame = wire::ShaderAffineFrame {
                placement: sample_wire(complete.placement),
                source_m12: complete.source_cross[0],
                source_m21: complete.source_cross[1],
                quad_m12: complete.quad_cross[0],
                quad_m21: complete.quad_cross[1],
            };
            (SamplePlacement::Affine(frame), sample)
        } else {
            let complete = record.complete().map_err(|_| unsupported)?;
            let sample = complete.resolve().map_err(|_| unsupported)?;
            (SamplePlacement::Diagonal(sample_wire(complete)), sample)
        };
        let [dpi_x, dpi_y] = conditions.dpi;
        let bounds = wire::ImageRect {
            x: (f64::from(sample.output.origin[0]) / dpi_x) as f32,
            y: (f64::from(sample.output.origin[1]) / dpi_y) as f32,
            width: (f64::from(sample.output.size[0]) / dpi_x) as f32,
            height: (f64::from(sample.output.size[1]) / dpi_y) as f32,
        };
        Ok(MilShaderSamplePlan {
            placement,
            capture: sample.capture,
            scale: [
                sample.source_scale.diagonal[0],
                sample.source_scale.diagonal[1],
            ],
            bounds,
        })
    }
}

/// Original local endpoints narrow before independent asymmetric inflation.
fn padded_edges([x, y, w, h]: [f64; 4], [top, bottom, left, right]: [f64; 4]) -> Result<[f32; 4]> {
    let edges = [
        x as f32 - left as f32,
        y as f32 - top as f32,
        (x + w) as f32 + right as f32,
        (y + h) as f32 + bottom as f32,
    ];
    if !edges.into_iter().all(f32::is_finite) || edges[2] <= edges[0] || edges[3] <= edges[1] {
        return Err(MilStatus::UnsupportedCommand);
    }
    Ok(edges)
}

fn original_edge(source: MilShaderTransformHistory, edge: f32, axis: usize) -> f32 {
    let scale = axis * 3;
    let translation = axis + 4;
    let local = edge * source.local[scale] + source.local[translation];
    let offset = local + source.visual_offset[axis];
    offset * source.parent[scale] + source.parent[translation]
}

fn affine_bounds([a, b, c, d, tx, ty]: [f32; 6], [l, t, r, bottom]: [f32; 4]) -> [f32; 4] {
    let points = [[l, t], [r, t], [l, bottom], [r, bottom]]
        .map(|[x, y]| [x * a + y * c + tx, x * b + y * d + ty]);
    let [x, y] = points[0];
    let mut bounds = [x, y, x, y];
    for [x, y] in points {
        bounds[0] = minimum(bounds[0], x);
        bounds[1] = minimum(bounds[1], y);
        bounds[2] = maximum(bounds[2], x);
        bounds[3] = maximum(bounds[3], y);
    }
    bounds
}

fn minimum(a: f32, b: f32) -> f32 {
    if b < a { b } else { a }
}

fn maximum(a: f32, b: f32) -> f32 {
    if a < b { b } else { a }
}

fn intersect(old: wire::ImageRect, new: wire::ImageRect) -> wire::ImageRect {
    let x = maximum(old.x, new.x);
    let y = maximum(old.y, new.y);
    let right = minimum(old.x + old.width, new.x + new.width);
    let bottom = minimum(old.y + old.height, new.y + new.height);
    wire::ImageRect {
        x,
        y,
        width: maximum(0.0, right - x),
        height: maximum(0.0, bottom - y),
    }
}

fn aliased_edge(edge: f32) -> i32 {
    let fixed = (f64::from(edge * 16.0) + 0.5).floor();
    ((fixed + 7.0) / 16.0).floor() as i32
}

fn capture_wire(frame: CaptureFrame) -> wire::ShaderCaptureFrame {
    wire::ShaderCaptureFrame {
        local_left: frame.local[0],
        local_top: frame.local[1],
        local_right: frame.local[2],
        local_bottom: frame.local[3],
        source_scale_x: frame.scale[0],
        source_scale_y: frame.scale[1],
        source_offset_x: frame.offset[0],
        source_offset_y: frame.offset[1],
        source_dpi_x: frame.dpi[0],
        source_dpi_y: frame.dpi[1],
        capture_x: frame.capture_origin[0],
        capture_y: frame.capture_origin[1],
        capture_width: frame.capture_size[0],
        capture_height: frame.capture_size[1],
        final_x: frame.final_origin[0],
        final_y: frame.final_origin[1],
    }
}

fn sample_wire(frame: SampleFrameRecord) -> wire::ShaderSampleFrame {
    wire::ShaderSampleFrame {
        local_left: frame.local[0],
        local_top: frame.local[1],
        local_right: frame.local[2],
        local_bottom: frame.local[3],
        source_scale_x: frame.scale[0],
        source_scale_y: frame.scale[1],
        source_offset_x: frame.offset[0],
        source_offset_y: frame.offset[1],
        source_dpi_x: frame.dpi[0],
        source_dpi_y: frame.dpi[1],
        capture_x: frame.capture_origin[0],
        capture_y: frame.capture_origin[1],
        capture_width: frame.capture_size[0],
        capture_height: frame.capture_size[1],
        output_x: frame.output_origin[0],
        output_y: frame.output_origin[1],
        output_width: frame.output_size[0],
        output_height: frame.output_size[1],
        quad_x: frame.quad[0],
        quad_y: frame.quad[1],
        quad_z: frame.quad[2],
        quad_w: frame.quad[3],
        quad_offset_x: frame.quad_offset[0],
        quad_offset_y: frame.quad_offset[1],
        clip_left: frame.clip[0],
        clip_top: frame.clip[1],
        clip_right: frame.clip[2],
        clip_bottom: frame.clip[3],
        clip_antialias: frame.clip_antialias,
        reserved: frame.reserved,
    }
}
