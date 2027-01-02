// Algorithm: Evaluate resolution-independent glyph outlines (lines, TrueType quadratic Beziers, and OpenType CFF cubic Beziers) directly on the GPU using horizontal and vertical spatial bands sorted for early ray exit, exact half-open winding classification, screen-space Jacobian dual-axis analytical antialiasing, and projective quad dilation for arbitrary 3D transforms and DPI scales.
// Time complexity: O(P * (S / B + K)) per covered fragment or compute pixel, where P is covered pixels, S is curve segments in the glyph outline, B is the band count (1..16 per axis, with early break on descending maxX/maxY), and K <= 8 is the fixed bracketed Newton-Raphson step bound for cubic roots; 2x2 RGSS supersampling multiplies evaluation cost by 4.
// Space complexity: O(G + B_tot + C) retained GPU storage for G glyph headers, B_tot band records, and C unique glyph curves (built once per font/glyph, independent of zoom or DPI), plus O(I) per-frame instances and O(1) private shader storage.
// Coordinate and winding conventions:
// - Curves live in font design / glyph-local coordinates with exact half-open <= 0 vs > 0 boundary predicates shared identically across lines, quadratics, and monotone-split cubics so closed contours never double-count or drop out at shared vertices.
// - Screen-space Jacobian derivatives dpdx/dpdy are computed unconditionally in uniform control flow before any band lookup or early exit.
// - Premultiplied RGBA output matches ProGPU compositor blend states.

const SLUG_CURVE_LINE: u32 = 0u;
const SLUG_CURVE_QUAD: u32 = 1u;
const SLUG_CURVE_CUBIC: u32 = 2u;

const SLUG_FILL_NONZERO: u32 = 0u;
const SLUG_FILL_EVENODD: u32 = 1u;

const SLUG_SAMPLE_ANALYTIC: u32 = 0u;
const SLUG_SAMPLE_ALIASED: u32 = 1u;
const SLUG_SAMPLE_SUPERSAMPLED_2X2: u32 = 2u;

const SLUG_FLAG_OPTICAL_STEM_BOOST: u32 = 1u;
const SLUG_CUBIC_ROOT_STEPS: u32 = 8u;

struct SlugUniforms {
    view_projection: mat4x4<f32>,
    viewport_size: vec2<f32>,
    dpi_scale: f32,
    instance_count: u32,
    target_width: u32,
    target_height: u32,
    flags: u32,
    pad0: u32,
};

struct SlugCurve {
    p0: vec2<f32>,
    p1: vec2<f32>,
    p2: vec2<f32>,
    p3: vec2<f32>,
    min_bounds: vec2<f32>,
    max_bounds: vec2<f32>,
    curve_kind: u32,
    pad0: u32,
    pad1: u32,
    pad2: u32,
};

struct SlugBand {
    curve_offset: u32,
    curve_count: u32,
};

struct SlugGlyphHeader {
    bounds_min: vec2<f32>,
    bounds_max: vec2<f32>,
    h_band_offset: u32,
    h_band_count: u32,
    v_band_offset: u32,
    v_band_count: u32,
    curve_offset: u32,
    curve_count: u32,
    fill_rule: u32,
    flags: u32,
};

struct SlugGlyphInstance {
    transform: mat4x4<f32>,
    inv_transform: mat4x4<f32>,
    color: vec4<f32>,
    bounds_min: vec2<f32>,
    bounds_max: vec2<f32>,
    glyph_index: u32,
    sample_mode: u32,
    flags: u32,
    clip_enabled: u32,
    clip_rect: vec4<f32>,
    extra: vec4<f32>,
};

@group(0) @binding(0) var<uniform> slug_uniforms: SlugUniforms;
@group(0) @binding(1) var<storage, read> slug_headers: array<SlugGlyphHeader>;
@group(0) @binding(2) var<storage, read> slug_bands: array<SlugBand>;
@group(0) @binding(3) var<storage, read> slug_band_indices: array<u32>;
@group(0) @binding(4) var<storage, read> slug_curves: array<SlugCurve>;
@group(0) @binding(5) var<storage, read> slug_instances: array<SlugGlyphInstance>;
@group(0) @binding(6) var<storage, read_write> slug_compute_pixels: array<u32>;

struct SlugVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) local_pos: vec2<f32>,
    @location(1) color: vec4<f32>,
    @location(2) @interpolate(flat) glyph_index: u32,
    @location(3) @interpolate(flat) sample_mode: u32,
    @location(4) @interpolate(flat) instance_flags: u32,
    @location(5) @interpolate(flat) clip_enabled: u32,
    @location(6) @interpolate(flat) clip_rect: vec4<f32>,
    @location(7) @interpolate(flat) extra: vec4<f32>,
};

fn slug_cubic_value(k: vec4<f32>, t: f32) -> f32 {
    let s = 1.0 - t;
    return ((k.x * s + 3.0 * k.y * t) * s + 3.0 * k.z * t * t) * s + k.w * t * t * t;
}

fn slug_cubic_turns(k: vec4<f32>) -> vec2<f32> {
    let d0 = k.y - k.x;
    let d1 = k.z - k.y;
    let d2 = k.w - k.z;
    let disc = d1 * d1 - d0 * d2;
    if (disc <= 0.0) {
        return vec2<f32>(0.0);
    }
    let q = -(d1 + select(-1.0, 1.0, d1 >= 0.0) * sqrt(disc));
    var turns = vec2<f32>(0.0);
    if (q * d2 > 0.0) {
        turns.x = q / (q + d2);
    }
    if (q * d0 > 0.0) {
        turns.y = d0 / (d0 + q);
    }
    return vec2<f32>(min(turns.x, turns.y), max(turns.x, turns.y));
}

fn slug_cubic_root_between(k: vec4<f32>, start: f32, end: f32, rising: bool) -> f32 {
    var low = start;
    var high = end;
    var t = 0.5 * (start + end);
    let steps = select(0u, SLUG_CUBIC_ROOT_STEPS, start < end);
    for (var step = 0u; step < steps; step = step + 1u) {
        let val = slug_cubic_value(k, t);
        let before = (val <= 0.0) == rising;
        low = select(low, t, before);
        high = select(t, high, before);
        let s = 1.0 - t;
        let slope = 3.0 * ((k.y - k.x) * s * s + 2.0 * (k.z - k.y) * s * t + (k.w - k.z) * t * t);
        let next = t - val / select(slope, 1.0, slope == 0.0);
        t = select(0.5 * (low + high), next, slope != 0.0 && next >= low && next <= high);
    }
    return t;
}

// Accumulates exact 1D pixel-footprint coverage and edge proximity weight along a
// +X ray (y == 0) in curve-shifted coordinates. Returns vec2(delta_cov, edge_weight).
fn slug_eval_curve_ray_x(
    q0: vec2<f32>,
    q1: vec2<f32>,
    q2: vec2<f32>,
    q3: vec2<f32>,
    kind: u32,
    inv_pixel_x: f32,
    dir_sign: f32,
    aliased: bool) -> vec2<f32> {
    var cov = 0.0;
    var wgt = 0.0;

    if (kind == SLUG_CURVE_LINE) {
        let s0 = q0.y > 0.0;
        let s1 = q1.y > 0.0;
        if (s0 != s1) {
            let denom = q1.y - q0.y;
            if (denom != 0.0) {
                let t = clamp(-q0.y / denom, 0.0, 1.0);
                let x_cross = mix(q0.x, q1.x, t);
                let dir = select(-dir_sign, dir_sign, s1);
                if (aliased) {
                    cov = cov + select(0.0, dir, x_cross > 0.0);
                } else {
                    let c = clamp(x_cross * inv_pixel_x + 0.5, 0.0, 1.0);
                    let w = max(0.0, 1.0 - abs(x_cross * inv_pixel_x) * 2.0);
                    cov = cov + dir * c;
                    wgt = max(wgt, w);
                }
            }
        }
        return vec2<f32>(cov, wgt);
    }

    if (kind == SLUG_CURVE_QUAD) {
        // Exact equivalence-class sign-bit test using strict > 0 vs <= 0 half-open partition:
        // code bit 0 = (q0.y > 0), bit 1 = (q1.y > 0), bit 2 = (q2.y > 0).
        let code = select(0u, 1u, q0.y > 0.0)
                 | select(0u, 2u, q1.y > 0.0)
                 | select(0u, 4u, q2.y > 0.0);
        if (code == 0u || code == 7u) {
            return vec2<f32>(0.0, 0.0);
        }

        // y(t) = a*t^2 - 2*b*t + c where a = q0.y - 2*q1.y + q2.y, b = q0.y - q1.y, c = q0.y.
        // t_down = (b - sqrt(d)) / a always crosses downward (from > 0 to <= 0, dir = -dir_sign).
        // t_up   = (b + sqrt(d)) / a always crosses upward   (from <= 0 to > 0, dir = +dir_sign).
        let a = q0.y - 2.0 * q1.y + q2.y;
        let b = q0.y - q1.y;
        let c = q0.y;
        let disc = b * b - a * c;

        // Codes 2 (0,1,0) and 5 (1,0,1) have both endpoints on the same side; if disc < 0
        // the parabola does not reach y = 0 at all.
        let both_same_side = (code == 2u) || (code == 5u);
        if (both_same_side && disc < 0.0) {
            return vec2<f32>(0.0, 0.0);
        }

        let sqrt_d = sqrt(max(disc, 0.0));
        var t_down = 0.0;
        var t_up = 0.0;
        if (abs(a) < 1.0e-6) {
            let linear_t = select(0.0, clamp(c / (2.0 * b), 0.0, 1.0), abs(b) > 1.0e-7);
            t_down = linear_t;
            t_up = linear_t;
        } else {
            t_down = clamp((b - sqrt_d) / a, 0.0, 1.0);
            t_up = clamp((b + sqrt_d) / a, 0.0, 1.0);
        }

        let ax = q0.x - 2.0 * q1.x + q2.x;
        let bx = q0.x - q1.x;
        let cx = q0.x;

        // Downward crossing eligible for codes 1 (1,0,0), 2 (0,1,0), 3 (1,1,0), 5 (1,0,1)
        let eval_down = (code == 1u) || (code == 2u) || (code == 3u) || (code == 5u);
        if (eval_down) {
            let x_d = (ax * t_down - 2.0 * bx) * t_down + cx;
            if (aliased) {
                cov = cov + select(0.0, -dir_sign, x_d > 0.0);
            } else {
                let contrib = clamp(x_d * inv_pixel_x + 0.5, 0.0, 1.0);
                let w = max(0.0, 1.0 - abs(x_d * inv_pixel_x) * 2.0);
                cov = cov - dir_sign * contrib;
                wgt = max(wgt, w);
            }
        }

        // Upward crossing eligible for codes 2 (0,1,0), 4 (0,0,1), 5 (1,0,1), 6 (0,1,1)
        let eval_up = (code == 2u) || (code == 4u) || (code == 5u) || (code == 6u);
        if (eval_up) {
            let x_u = (ax * t_up - 2.0 * bx) * t_up + cx;
            if (aliased) {
                cov = cov + select(0.0, dir_sign, x_u > 0.0);
            } else {
                let contrib = clamp(x_u * inv_pixel_x + 0.5, 0.0, 1.0);
                let w = max(0.0, 1.0 - abs(x_u * inv_pixel_x) * 2.0);
                cov = cov + dir_sign * contrib;
                wgt = max(wgt, w);
            }
        }

        return vec2<f32>(cov, wgt);
    }

    if (kind == SLUG_CURVE_CUBIC) {
        let ky = vec4<f32>(q0.y, q1.y, q2.y, q3.y);
        if (all(ky <= vec4<f32>(0.0)) || all(ky > vec4<f32>(0.0))) {
            return vec2<f32>(0.0, 0.0);
        }
        let kx = vec4<f32>(q0.x, q1.x, q2.x, q3.x);
        let turns = slug_cubic_turns(ky);
        var start_t = 0.0;
        var start_below = q0.y <= 0.0;
        let part_count = select(0u, 3u, kind == SLUG_CURVE_CUBIC);
        for (var part = 0u; part < part_count; part = part + 1u) {
            let is_last = part == 2u;
            let end_t = select(select(turns.x, turns.y, part == 1u), 1.0, is_last);
            if (end_t <= start_t) {
                continue;
            }
            let end_below = select(slug_cubic_value(ky, end_t) <= 0.0, q3.y <= 0.0, is_last);
            if (start_below != end_below) {
                var t = slug_cubic_root_between(ky, start_t, end_t, start_below);
                if (start_t == 0.0 && q0.y == 0.0) {
                    t = 0.0;
                } else if (is_last && q3.y == 0.0) {
                    t = 1.0;
                }
                let x_c = slug_cubic_value(kx, t);
                let dir = select(-dir_sign, dir_sign, start_below);
                if (aliased) {
                    cov = cov + select(0.0, dir, x_c > 0.0);
                } else {
                    let contrib = clamp(x_c * inv_pixel_x + 0.5, 0.0, 1.0);
                    let w = max(0.0, 1.0 - abs(x_c * inv_pixel_x) * 2.0);
                    cov = cov + dir * contrib;
                    wgt = max(wgt, w);
                }
            }
            start_t = end_t;
            start_below = end_below;
        }
    }

    return vec2<f32>(cov, wgt);
}

fn slug_apply_fill_rule(raw_cov: f32, fill_rule: u32) -> f32 {
    if (fill_rule == SLUG_FILL_EVENODD) {
        let a = abs(raw_cov);
        let m = a - 2.0 * floor(a * 0.5);
        return clamp(1.0 - abs(1.0 - m), 0.0, 1.0);
    }
    return clamp(abs(raw_cov), 0.0, 1.0);
}

fn slug_evaluate_single_point(
    local_pos: vec2<f32>,
    inv_footprint: vec2<f32>,
    hdr: SlugGlyphHeader,
    aliased: bool) -> f32 {
    let extent = max(hdr.bounds_max - hdr.bounds_min, vec2<f32>(1.0e-5));
    let footprint = vec2<f32>(1.0 / max(inv_footprint.x, 1.0e-6), 1.0 / max(inv_footprint.y, 1.0e-6));

    // 1. Horizontal band evaluation (+X ray)
    var x_cov = 0.0;
    var x_wgt = 0.0;
    if (hdr.h_band_count > 0u) {
        let norm_y = clamp((local_pos.y - hdr.bounds_min.y) / extent.y, 0.0, 0.999999);
        let h_idx = min(hdr.h_band_count - 1u, u32(norm_y * f32(hdr.h_band_count)));
        let h_band = slug_bands[hdr.h_band_offset + h_idx];
        let x_cutoff = local_pos.x - select(0.5 * footprint.x, 0.0, aliased);
        for (var i = 0u; i < h_band.curve_count; i = i + 1u) {
            let curve_idx = slug_band_indices[h_band.curve_offset + i];
            let curve = slug_curves[curve_idx];
            if (curve.max_bounds.x < x_cutoff) {
                break;
            }
            let res = slug_eval_curve_ray_x(
                curve.p0 - local_pos,
                curve.p1 - local_pos,
                curve.p2 - local_pos,
                curve.p3 - local_pos,
                curve.curve_kind,
                inv_footprint.x,
                1.0,
                aliased);
            x_cov = x_cov + res.x;
            x_wgt = max(x_wgt, res.y);
        }
    }

    if (aliased) {
        return select(0.0, 1.0, slug_apply_fill_rule(x_cov, hdr.fill_rule) >= 0.5);
    }

    // 2. Vertical band evaluation (+Y ray via axis swap with negated orientation sign)
    var y_cov = 0.0;
    var y_wgt = 0.0;
    if (hdr.v_band_count > 0u) {
        let norm_x = clamp((local_pos.x - hdr.bounds_min.x) / extent.x, 0.0, 0.999999);
        let v_idx = min(hdr.v_band_count - 1u, u32(norm_x * f32(hdr.v_band_count)));
        let v_band = slug_bands[hdr.v_band_offset + v_idx];
        let y_cutoff = local_pos.y - 0.5 * footprint.y;
        for (var i = 0u; i < v_band.curve_count; i = i + 1u) {
            let curve_idx = slug_band_indices[v_band.curve_offset + i];
            let curve = slug_curves[curve_idx];
            if (curve.max_bounds.y < y_cutoff) {
                break;
            }
            let q0 = (curve.p0 - local_pos).yx;
            let q1 = (curve.p1 - local_pos).yx;
            let q2 = (curve.p2 - local_pos).yx;
            let q3 = (curve.p3 - local_pos).yx;
            let res = slug_eval_curve_ray_x(
                q0, q1, q2, q3,
                curve.curve_kind,
                inv_footprint.y,
                -1.0,
                false);
            y_cov = y_cov + res.x;
            y_wgt = max(y_wgt, res.y);
        }
    }

    let cx = slug_apply_fill_rule(x_cov, hdr.fill_rule);
    let cy = slug_apply_fill_rule(y_cov, hdr.fill_rule);
    let denom = max(x_wgt + y_wgt, 1.0 / 65536.0);
    let weighted = (cx * x_wgt + cy * y_wgt) / denom;
    return clamp(max(weighted, min(cx, cy)), 0.0, 1.0);
}

fn slug_finalize_coverage(raw_cov: f32, coverage_gamma: f32, flags: u32, stem_boost: f32) -> f32 {
    var cov = clamp(raw_cov, 0.0, 1.0);
    if ((flags & SLUG_FLAG_OPTICAL_STEM_BOOST) != 0u && stem_boost > 0.0) {
        let boosted = sqrt(cov);
        cov = mix(cov, boosted, clamp(stem_boost, 0.0, 1.0));
    }
    if (coverage_gamma < 0.0) {
        cov = source_grayscale_coverage(cov, -coverage_gamma);
    } else if (coverage_gamma > 0.0 && coverage_gamma != 1.0) {
        cov = pow(cov, coverage_gamma);
    }
    return clamp(cov, 0.0, 1.0);
}

// Compute projective screen-space pixel derivative lengths for local quad dilation.
fn slug_projective_dilation(mvp: mat4x4<f32>, local_pos: vec2<f32>, pad_px: f32, extent: vec2<f32>) -> vec2<f32> {
    let p = mvp * vec4<f32>(local_pos, 0.0, 1.0);
    let w = select(p.w, 1.0e-5, abs(p.w) < 1.0e-5);
    let inv_w2 = 1.0 / (w * w);
    let half_vp = 0.5 * slug_uniforms.viewport_size;

    let col0 = mvp[0];
    let col1 = mvp[1];

    let dsx_du = half_vp.x * (col0.x * w - p.x * col0.w) * inv_w2;
    let dsy_du = half_vp.y * (col0.y * w - p.y * col0.w) * inv_w2;
    let dsx_dv = half_vp.x * (col1.x * w - p.x * col1.w) * inv_w2;
    let dsy_dv = half_vp.y * (col1.y * w - p.y * col1.w) * inv_w2;

    let px_per_u = max(length(vec2<f32>(dsx_du, dsy_du)), 1.0e-5);
    let px_per_v = max(length(vec2<f32>(dsx_dv, dsy_dv)), 1.0e-5);

    let max_pad = max(extent * 0.5, vec2<f32>(1.0));
    return clamp(vec2<f32>(pad_px / px_per_u, pad_px / px_per_v), vec2<f32>(0.0), max_pad);
}

@vertex
fn vs_slug_glyph(
    @builtin(vertex_index) vertex_index: u32,
    @builtin(instance_index) instance_index: u32) -> SlugVertexOutput {
    let inst = slug_instances[instance_index];
    var corner = vec2<f32>(0.0, 0.0);
    var sign_dir = vec2<f32>(-1.0, -1.0);
    switch vertex_index {
        case 1u: { corner = vec2<f32>(1.0, 0.0); sign_dir = vec2<f32>(1.0, -1.0); }
        case 2u, 4u: { corner = vec2<f32>(1.0, 1.0); sign_dir = vec2<f32>(1.0, 1.0); }
        case 5u: { corner = vec2<f32>(0.0, 1.0); sign_dir = vec2<f32>(-1.0, 1.0); }
        default: {}
    }

    let base_local = mix(inst.bounds_min, inst.bounds_max, corner);
    let mvp = slug_uniforms.view_projection * inst.transform;
    let extent = max(inst.bounds_max - inst.bounds_min, vec2<f32>(1.0e-4));
    let dilation_px = select(1.0, inst.extra.y, inst.extra.y > 0.0);
    let local_pad = slug_projective_dilation(mvp, base_local, dilation_px, extent);
    let dilated_local = base_local + sign_dir * local_pad;

    var out: SlugVertexOutput;
    out.position = mvp * vec4<f32>(dilated_local, 0.0, 1.0);
    out.local_pos = dilated_local;
    out.color = inst.color;
    out.glyph_index = inst.glyph_index;
    out.sample_mode = inst.sample_mode;
    out.instance_flags = inst.flags;
    out.clip_enabled = inst.clip_enabled;
    out.clip_rect = inst.clip_rect;
    out.extra = inst.extra;
    return out;
}

@fragment
fn fs_slug_glyph(input: SlugVertexOutput) -> @location(0) vec4<f32> {
    // Evaluate screen-space derivatives strictly in uniform control flow.
    let em_dx = dpdx(input.local_pos);
    let em_dy = dpdy(input.local_pos);
    let footprint_x = max(1.0e-6, length(vec2<f32>(em_dx.x, em_dy.x)));
    let footprint_y = max(1.0e-6, length(vec2<f32>(em_dx.y, em_dy.y)));
    let inv_footprint = vec2<f32>(1.0 / footprint_x, 1.0 / footprint_y);

    if (input.clip_enabled != 0u) {
        let p = input.position.xy;
        if (p.x < input.clip_rect.x || p.y < input.clip_rect.y ||
            p.x > input.clip_rect.z || p.y > input.clip_rect.w) {
            discard;
        }
    }

    let hdr = slug_headers[input.glyph_index];
    let has_bands = hdr.h_band_count > 0u || hdr.v_band_count > 0u;
    let is_aliased = (input.sample_mode == SLUG_SAMPLE_ALIASED);
    let is_rgss = (input.sample_mode == SLUG_SAMPLE_SUPERSAMPLED_2X2);
    let sample_count = select(0u, select(1u, 4u, is_rgss), has_bands);
    let eval_inv_fp = select(inv_footprint, inv_footprint * 2.0, is_rgss);
    var acc_cov = 0.0;
    for (var s = 0u; s < sample_count; s = s + 1u) {
        var offset = vec2<f32>(0.0, 0.0);
        if (is_rgss) {
            // 2x2 rotated grid supersampling (RGSS) for extreme grazing 3D angles & tiny text.
            var ox = -0.375;
            var oy = -0.125;
            if (s == 1u) {
                ox = 0.125;
                oy = -0.375;
            } else if (s == 2u) {
                ox = 0.375;
                oy = 0.125;
            } else if (s == 3u) {
                ox = -0.125;
                oy = 0.375;
            }
            offset = em_dx * ox + em_dy * oy;
        }
        acc_cov = acc_cov + slug_evaluate_single_point(input.local_pos + offset, eval_inv_fp, hdr, is_aliased);
    }
    let raw_cov = select(acc_cov, 0.25 * acc_cov, is_rgss);

    let coverage = slug_finalize_coverage(raw_cov, input.extra.x, input.instance_flags, input.extra.z);
    if (coverage <= 0.0) {
        discard;
    }

    let alpha = input.color.a * coverage;
    return vec4<f32>(input.color.rgb * alpha, alpha);
}

fn slug_pack_rgba8(c: vec4<f32>) -> u32 {
    let r = u32(round(clamp(c.r, 0.0, 1.0) * 255.0));
    let g = u32(round(clamp(c.g, 0.0, 1.0) * 255.0));
    let b = u32(round(clamp(c.b, 0.0, 1.0) * 255.0));
    let a = u32(round(clamp(c.a, 0.0, 1.0) * 255.0));
    return r | (g << 8u) | (b << 16u) | (a << 24u);
}

fn slug_unpack_rgba8(word: u32) -> vec4<f32> {
    return vec4<f32>(
        f32(word & 255u) / 255.0,
        f32((word >> 8u) & 255u) / 255.0,
        f32((word >> 16u) & 255u) / 255.0,
        f32((word >> 24u) & 255u) / 255.0);
}

fn slug_unproject_pixel(inv_mvp: mat4x4<f32>, screen_px: vec2<f32>) -> vec2<f32> {
    let ndc = vec2<f32>(
        (screen_px.x / slug_uniforms.viewport_size.x) * 2.0 - 1.0,
        1.0 - (screen_px.y / slug_uniforms.viewport_size.y) * 2.0);
    // Intersect screen ray with local z = 0 plane via homography inverse (columns 0, 1, 3).
    let p = inv_mvp * vec4<f32>(ndc, 0.0, 1.0);
    let w = select(p.w, 1.0e-5, abs(p.w) < 1.0e-5);
    return p.xy / w;
}

// Compute entry point for GPU-compute direct glyph rasterization into an RGBA8 buffer
// (matching fs_slug_glyph coverage semantics via analytic finite-difference Jacobian).
@compute @workgroup_size(8, 8)
fn cs_slug_glyph(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let px = global_id.x;
    let py = global_id.y;
    if (px >= slug_uniforms.target_width || py >= slug_uniforms.target_height) {
        return;
    }

    let pixel_idx = py * slug_uniforms.target_width + px;
    var dst = slug_unpack_rgba8(slug_compute_pixels[pixel_idx]);
    let center_px = vec2<f32>(f32(px) + 0.5, f32(py) + 0.5);

    for (var i = 0u; i < slug_uniforms.instance_count; i = i + 1u) {
        let inst = slug_instances[i];
        if (inst.clip_enabled != 0u) {
            if (center_px.x < inst.clip_rect.x || center_px.y < inst.clip_rect.y ||
                center_px.x > inst.clip_rect.z || center_px.y > inst.clip_rect.w) {
                continue;
            }
        }

        let local_pos = slug_unproject_pixel(inst.inv_transform, center_px);
        let local_dx = slug_unproject_pixel(inst.inv_transform, center_px + vec2<f32>(1.0, 0.0)) - local_pos;
        let local_dy = slug_unproject_pixel(inst.inv_transform, center_px + vec2<f32>(0.0, 1.0)) - local_pos;
        let footprint_x = max(1.0e-6, length(vec2<f32>(local_dx.x, local_dy.x)));
        let footprint_y = max(1.0e-6, length(vec2<f32>(local_dx.y, local_dy.y)));

        let pad_x = footprint_x;
        let pad_y = footprint_y;
        if (local_pos.x < inst.bounds_min.x - pad_x || local_pos.x > inst.bounds_max.x + pad_x ||
            local_pos.y < inst.bounds_min.y - pad_y || local_pos.y > inst.bounds_max.y + pad_y) {
            continue;
        }

        let inv_footprint = vec2<f32>(1.0 / footprint_x, 1.0 / footprint_y);
        let hdr = slug_headers[inst.glyph_index];
        let has_bands = hdr.h_band_count > 0u || hdr.v_band_count > 0u;
        let is_aliased = (inst.sample_mode == SLUG_SAMPLE_ALIASED);
        let is_rgss = (inst.sample_mode == SLUG_SAMPLE_SUPERSAMPLED_2X2);
        let sample_count = select(0u, select(1u, 4u, is_rgss), has_bands);
        let eval_inv_fp = select(inv_footprint, inv_footprint * 2.0, is_rgss);
        var acc_cov = 0.0;
        for (var s = 0u; s < sample_count; s = s + 1u) {
            var offset = vec2<f32>(0.0, 0.0);
            if (is_rgss) {
                var ox = -0.375;
                var oy = -0.125;
                if (s == 1u) {
                    ox = 0.125;
                    oy = -0.375;
                } else if (s == 2u) {
                    ox = 0.375;
                    oy = 0.125;
                } else if (s == 3u) {
                    ox = -0.125;
                    oy = 0.375;
                }
                offset = local_dx * ox + local_dy * oy;
            }
            acc_cov = acc_cov + slug_evaluate_single_point(local_pos + offset, eval_inv_fp, hdr, is_aliased);
        }
        let raw_cov = select(acc_cov, 0.25 * acc_cov, is_rgss);

        let coverage = slug_finalize_coverage(raw_cov, inst.extra.x, inst.flags, inst.extra.z);
        if (coverage > 0.0) {
            let src_a = inst.color.a * coverage;
            let src_rgb = inst.color.rgb * src_a;
            let inv_a = 1.0 - src_a;
            dst = vec4<f32>(src_rgb + dst.rgb * inv_a, src_a + dst.a * inv_a);
        }
    }

    slug_compute_pixels[pixel_idx] = slug_pack_rgba8(dst);
}
