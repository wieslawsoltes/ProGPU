use super::*;
use crate::{geometry::Affine, native_scene::engine_resources::vector::analytic_vertices};
fn color(c: wire::Color) -> [f32; 4] {
    [c.r, c.g, c.b, c.a]
}
fn alpha(vertices: &mut [VectorVertex], opacity: f32, execution: NativeDirectVectorExecution) {
    if opacity == 1.0 {
        return;
    }
    if execution == NativeDirectVectorExecution::CpuSimd {
        let mut chunks = vertices.chunks_exact_mut(4);
        for lane in &mut chunks {
            let values = (wide::f32x4::from(std::array::from_fn(|i| lane[i].color[3]))
                * wide::f32x4::splat(opacity))
            .to_array();
            for (vertex, value) in lane.iter_mut().zip(values) {
                vertex.color[3] = value;
            }
        }
        for vertex in chunks.into_remainder() {
            vertex.color[3] *= opacity;
        }
    } else {
        for vertex in vertices {
            vertex.color[3] *= opacity;
        }
    }
}
fn vertex(position: [f32; 2], uv: [f32; 2], size: [f32; 2], rgba: [f32; 4]) -> VectorVertex {
    VectorVertex {
        position,
        color: rgba,
        texture_coordinate: uv,
        brush_index: 0.0,
        shape_size: size,
        corner_radius: 0.0,
        stroke_thickness: 0.0,
        shape_type: 0.0,
    }
}
pub(super) fn solid(
    rectangles: &[NativeDirectRect],
    dpi: f32,
    opacity: f32,
    execution: NativeDirectVectorExecution,
) -> Result<Vec<VectorVertex>, Error> {
    let mut vertices = allocated(rectangles.len().checked_mul(6).ok_or(Error::Capacity)?)?;
    let padding = 1.5 / dpi;
    for rect in rectangles {
        if ![rect.x, rect.y, rect.width, rect.height]
            .into_iter()
            .chain(color(rect.color))
            .all(f32::is_finite)
            || rect.width < 0.0
            || rect.height < 0.0
            || !padding.is_finite()
            || padding <= 0.0
        {
            return Err(Error::InvalidInput);
        }
        let half_width = rect.width * 0.5;
        let half_height = rect.height * 0.5;
        let left = rect.x - padding;
        let top = rect.y - padding;
        let right = rect.x + rect.width + padding;
        let bottom = rect.y + rect.height + padding;
        let local_left = -half_width - padding;
        let local_top = -half_height - padding;
        let local_right = half_width + padding;
        let local_bottom = half_height + padding;
        let make = |p, uv| vertex(p, uv, [rect.width, rect.height], color(rect.color));
        let a = make([left, top], [local_left, local_top]);
        let b = make([right, top], [local_right, local_top]);
        let c = make([right, bottom], [local_right, local_bottom]);
        let d = make([left, bottom], [local_left, local_bottom]);
        vertices.extend_from_slice(&[a, b, c, a, c, d]);
    }
    alpha(&mut vertices, opacity, execution);
    Ok(vertices)
}
pub(super) fn analytic(
    primitives: &[wire::AnalyticPrimitive],
    opacity: f32,
    execution: NativeDirectVectorExecution,
) -> Result<(Vec<VectorVertex>, Vec<u32>), Error> {
    let mut vertices = allocated(primitives.len().checked_mul(4).ok_or(Error::Capacity)?)?;
    let mut indices = allocated(primitives.len().checked_mul(6).ok_or(Error::Capacity)?)?;
    for p in primitives {
        let t = p.transform;
        let transform = Affine([t.m11, t.m12, t.m21, t.m22, t.m31, t.m32]);
        let padding = 1.5 / transform.scales()?[1];
        let base = vertices.len() as u32;
        vertices.extend_from_slice(&analytic_vertices(p, padding, 0.0)?);
        indices.extend_from_slice(&[base, base + 1, base + 2, base, base + 2, base + 3]);
    }
    alpha(&mut vertices, opacity, execution);
    Ok((vertices, indices))
}
