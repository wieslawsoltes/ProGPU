// Algorithm: Hardware-blended instanced fine rasterization of painter-ordered sparse strips emitted by SparseStripCompute.wgsl (or the SIMD CPU hybrid strip builder), supporting interior solid spans with zero alpha-buffer bandwidth, coalesced edge strips with packed 4-row R8 columns, solid/linear/radial gradient paints, and per-path clipping.
// Time complexity: O(1) per vertex (6 vertices per sparse strip via draw_indirect) and O(G_stops) per covered fragment (O(1) for solid fills, bounded by gradient stop count G_stops for gradients).
// Space complexity: O(1) private shader storage; reads only read-only path descriptors, sparse strips, packed alpha columns, and gradient stops with zero intermediate full-screen storage textures.

const SPARSE_PAINT_SOLID: u32 = 0u;
const SPARSE_PAINT_LINEAR_GRADIENT: u32 = 1u;
const SPARSE_PAINT_RADIAL_GRADIENT: u32 = 2u;
const SPARSE_FLAG_SOLID_SPAN: u32 = 0x10000u;

struct SparseCompositeUniforms {
    viewport_width: u32,
    viewport_height: u32,
    max_alpha_cols: u32,
    pad0: u32,
    dpi_scale: f32,
    pad1: f32,
    pad2: f32,
    pad3: f32,
};

struct SparsePathDescriptor {
    transform: mat4x4<f32>,
    color: vec4<f32>,
    clip_rect: vec4<f32>,
    paint_params0: vec4<f32>,
    paint_params1: vec4<f32>,
    fill_rule: u32,
    paint_type: u32,
    stop_offset: u32,
    stop_count: u32,
};

struct SparseStrip {
    path_index: u32,
    tile_x_and_y: u32,
    tile_count_flags: u32,
    alpha_or_offset: u32,
};

struct SparseGradientStop {
    color: vec4<f32>,
    offset: f32,
    pad0: f32,
    pad1: f32,
    pad2: f32,
};

@group(0) @binding(0) var<uniform> composite_uniforms: SparseCompositeUniforms;
@group(0) @binding(1) var<storage, read> composite_paths: array<SparsePathDescriptor>;
@group(0) @binding(2) var<storage, read> composite_strips: array<SparseStrip>;
@group(0) @binding(3) var<storage, read> composite_alphas: array<u32>;
@group(0) @binding(4) var<storage, read> composite_stops: array<SparseGradientStop>;

struct StripVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) path_index: u32,
    @location(1) @interpolate(flat) origin_px: vec2<u32>,
    @location(2) @interpolate(flat) is_solid_span: u32,
    @location(3) @interpolate(flat) alpha_or_offset: u32,
};

@vertex
fn vs_sparse_strip(
    @builtin(vertex_index) vertex_index: u32,
    @builtin(instance_index) instance_index: u32) -> StripVertexOutput {
    let strip = composite_strips[instance_index];
    let tile_x = strip.tile_x_and_y & 0xFFFFu;
    let tile_y = strip.tile_x_and_y >> 16u;
    let tile_cnt = strip.tile_count_flags & 0xFFFFu;

    let x0 = f32(tile_x * 4u);
    let y0 = f32(tile_y * 4u);
    let x1 = x0 + f32(tile_cnt * 4u);
    let y1 = y0 + 4.0;

    var corner = vec2<f32>(x0, y0);
    switch vertex_index {
        case 1u: { corner = vec2<f32>(x1, y0); }
        case 2u, 4u: { corner = vec2<f32>(x1, y1); }
        case 5u: { corner = vec2<f32>(x0, y1); }
        default: {}
    }

    let vp_w = max(f32(composite_uniforms.viewport_width), 1.0);
    let vp_h = max(f32(composite_uniforms.viewport_height), 1.0);
    let ndc = vec2<f32>(
        (corner.x / vp_w) * 2.0 - 1.0,
        1.0 - (corner.y / vp_h) * 2.0);

    var out: StripVertexOutput;
    out.position = vec4<f32>(ndc, 0.0, 1.0);
    out.path_index = strip.path_index;
    out.origin_px = vec2<u32>(tile_x * 4u, tile_y * 4u);
    out.is_solid_span = select(0u, 1u, (strip.tile_count_flags & SPARSE_FLAG_SOLID_SPAN) != 0u);
    out.alpha_or_offset = strip.alpha_or_offset;
    return out;
}

fn eval_composite_gradient(path: SparsePathDescriptor, t_raw: f32) -> vec4<f32> {
    if (path.stop_count == 0u) {
        return path.color;
    }
    let spread = u32(round(path.paint_params1.x));
    var t = t_raw;
    if (spread == 1u) {
        let period = fract(t * 0.5) * 2.0;
        t = select(period, 2.0 - period, period > 1.0);
    } else if (spread == 2u) {
        t = fract(t);
    } else {
        t = clamp(t, 0.0, 1.0);
    }

    let first = composite_stops[path.stop_offset];
    if (t <= first.offset || path.stop_count == 1u) {
        return first.color;
    }
    for (var i = 1u; i < path.stop_count; i = i + 1u) {
        let prev = composite_stops[path.stop_offset + i - 1u];
        let cur = composite_stops[path.stop_offset + i];
        if (t <= cur.offset) {
            let span = max(cur.offset - prev.offset, 1.0e-6);
            return mix(prev.color, cur.color, clamp((t - prev.offset) / span, 0.0, 1.0));
        }
    }
    return composite_stops[path.stop_offset + path.stop_count - 1u].color;
}

fn eval_composite_paint(path: SparsePathDescriptor, pixel_pos: vec2<f32>) -> vec4<f32> {
    if (path.paint_type == SPARSE_PAINT_SOLID) {
        return path.color;
    }
    let dpi = max(composite_uniforms.dpi_scale, 1.0e-5);
    let logical_pos = pixel_pos / dpi;
    if (path.paint_type == SPARSE_PAINT_LINEAR_GRADIENT) {
        let a = path.paint_params0.xy;
        let b = path.paint_params0.zw;
        let ab = b - a;
        let denom = max(dot(ab, ab), 1.0e-6);
        let t = dot(logical_pos - a, ab) / denom;
        let c = eval_composite_gradient(path, t);
        return vec4<f32>(c.rgb, c.a * path.paint_params1.w);
    }
    if (path.paint_type == SPARSE_PAINT_RADIAL_GRADIENT) {
        let center = path.paint_params0.xy;
        let radius = max(path.paint_params0.z, 1.0e-5);
        let t = length(logical_pos - center) / radius;
        let c = eval_composite_gradient(path, t);
        return vec4<f32>(c.rgb, c.a * path.paint_params1.w);
    }
    return path.color;
}

@fragment
fn fs_sparse_strip(input: StripVertexOutput) -> @location(0) vec4<f32> {
    let pixel_pos = input.position.xy;
    let path = composite_paths[input.path_index];
    if (pixel_pos.x < path.clip_rect.x || pixel_pos.y < path.clip_rect.y ||
        pixel_pos.x > path.clip_rect.z || pixel_pos.y > path.clip_rect.w) {
        discard;
    }

    let px = u32(pixel_pos.x);
    let py = u32(pixel_pos.y);
    let ly = py & 3u;

    var alpha_word = 0u;
    if (input.is_solid_span != 0u) {
        alpha_word = input.alpha_or_offset;
    } else {
        let local_x = px - input.origin_px.x;
        let col_idx = input.alpha_or_offset + local_x;
        if (col_idx < composite_uniforms.max_alpha_cols) {
            alpha_word = composite_alphas[col_idx];
        }
    }

    let cov_byte = (alpha_word >> (ly * 8u)) & 255u;
    if (cov_byte == 0u) {
        discard;
    }

    let cov = f32(cov_byte) / 255.0;
    let paint = eval_composite_paint(path, pixel_pos);
    let alpha = paint.a * cov;
    return vec4<f32>(paint.rgb * alpha, alpha);
}
