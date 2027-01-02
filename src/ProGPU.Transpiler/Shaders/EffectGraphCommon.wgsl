// Algorithm: Pure WGSL pointwise color, premultiplied-alpha transfer, W3C/Direct2D blend, NV12/P010 YCbCr-to-RGB, ST.2084 PQ tonemapping, Blinn-Phong scene lighting, hash noise, and analytic rounded-rectangle SDF helpers for ProGPU.Transpiler EffectGraphCompiler.
// Time complexity: O(1) per fragment invocation for every helper function.
// Space complexity: O(1) per fragment invocation (pure register arithmetic, no textures or dynamic memory).

// @section:color_matrix
fn eg_color_matrix(c: vec4<f32>, r0: vec4<f32>, r1: vec4<f32>, r2: vec4<f32>, r3: vec4<f32>, off: vec4<f32>, premul_in: bool) -> vec4<f32> {
    var s = c;
    if (!premul_in && c.a > 0.00001) {
        s = vec4<f32>(c.rgb / c.a, c.a);
    }
    var out = s.r * r0 + s.g * r1 + s.b * r2 + s.a * r3 + off;
    out = clamp(out, vec4<f32>(0.0), vec4<f32>(1.0));
    if (!premul_in) {
        out = vec4<f32>(out.rgb * out.a, out.a);
    }
    return out;
}
// @endsection:color_matrix

// @section:saturation
fn eg_saturation(c: vec4<f32>, sat: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let s = select(vec3<f32>(0.0), c.rgb / max(a, 0.00001), a > 0.00001);
    let l = dot(s, vec3<f32>(0.2126, 0.7152, 0.0722));
    let rgb = clamp(mix(vec3<f32>(l), s, max(sat, 0.0)), vec3<f32>(0.0), vec3<f32>(1.0)) * a;
    return vec4<f32>(rgb, a);
}
// @endsection:saturation

// @section:sepia
fn eg_sepia(c: vec4<f32>, amt: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let s = select(vec3<f32>(0.0), c.rgb / max(a, 0.00001), a > 0.00001);
    let sep = vec3<f32>(
        dot(s, vec3<f32>(0.393, 0.769, 0.189)),
        dot(s, vec3<f32>(0.349, 0.686, 0.168)),
        dot(s, vec3<f32>(0.272, 0.534, 0.131))
    );
    let rgb = clamp(mix(s, sep, clamp(amt, 0.0, 1.0)), vec3<f32>(0.0), vec3<f32>(1.0)) * a;
    return vec4<f32>(rgb, a);
}
// @endsection:sepia

// @section:brightness_contrast
fn eg_brightness_contrast(c: vec4<f32>, brightness: f32, contrast: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let s = select(vec3<f32>(0.0), c.rgb / max(a, 0.00001), a > 0.00001);
    let adj = clamp((s + vec3<f32>(brightness) - vec3<f32>(0.5)) * contrast + vec3<f32>(0.5), vec3<f32>(0.0), vec3<f32>(1.0));
    return vec4<f32>(adj * a, a);
}
// @endsection:brightness_contrast

// @section:invert
fn eg_invert(c: vec4<f32>, amt: f32) -> vec4<f32> {
    let a = clamp(c.a, 0.0, 1.0);
    let inv_rgb = vec3<f32>(a) - c.rgb;
    let rgb = clamp(mix(c.rgb, inv_rgb, clamp(amt, 0.0, 1.0)), vec3<f32>(0.0), vec3<f32>(a));
    return vec4<f32>(rgb, a);
}
// @endsection:invert

// @section:linear_transfer
fn eg_linear_transfer(c: vec4<f32>, slope: vec4<f32>, intercept: vec4<f32>) -> vec4<f32> {
    let a_in = clamp(c.a, 0.0, 1.0);
    let s = vec4<f32>(select(vec3<f32>(0.0), c.rgb / max(a_in, 0.00001), a_in > 0.00001), a_in);
    let out_s = clamp(s * slope + intercept, vec4<f32>(0.0), vec4<f32>(1.0));
    return vec4<f32>(out_s.rgb * out_s.a, out_s.a);
}
// @endsection:linear_transfer

// @section:noise
fn eg_hash_noise(pos: vec2<f32>) -> f32 {
    let v = dot(floor(pos), vec2<f32>(12.9898, 78.233));
    return fract(sin(v) * 43758.5453);
}
// @endsection:noise

// @section:blend
fn eg_lum(c: vec3<f32>) -> f32 {
    return dot(c, vec3<f32>(0.3, 0.59, 0.11));
}
fn eg_sat_val(c: vec3<f32>) -> f32 {
    return max(max(c.r, c.g), c.b) - min(min(c.r, c.g), c.b);
}
fn eg_clip_color(in_c: vec3<f32>) -> vec3<f32> {
    var c = in_c;
    let l = eg_lum(c);
    let n = min(min(c.r, c.g), c.b);
    let x = max(max(c.r, c.g), c.b);
    if (n < 0.0 && l > n) {
        c = vec3<f32>(l) + (c - vec3<f32>(l)) * l / (l - n);
    }
    if (x > 1.0 && x > l) {
        c = vec3<f32>(l) + (c - vec3<f32>(l)) * (1.0 - l) / (x - l);
    }
    return c;
}
fn eg_set_lum(c: vec3<f32>, l: f32) -> vec3<f32> {
    return eg_clip_color(c + vec3<f32>(l - eg_lum(c)));
}
fn eg_set_sat(in_c: vec3<f32>, s: f32) -> vec3<f32> {
    let cmin = min(min(in_c.r, in_c.g), in_c.b);
    let cmax = max(max(in_c.r, in_c.g), in_c.b);
    let span = cmax - cmin;
    if (span <= 0.00001) {
        return vec3<f32>(0.0);
    }
    return (in_c - vec3<f32>(cmin)) * (s / span);
}
fn eg_soft_light_ch(b: f32, s: f32) -> f32 {
    if (s <= 0.5) {
        return b - (1.0 - 2.0 * s) * b * (1.0 - b);
    }
    let d = select(sqrt(max(b, 0.0)), ((16.0 * b - 12.0) * b + 4.0) * b, b <= 0.25);
    return b + (2.0 * s - 1.0) * (d - b);
}
fn eg_dodge_ch(b: f32, s: f32) -> f32 {
    if (b <= 0.0) { return 0.0; }
    if (s >= 1.0) { return 1.0; }
    return min(1.0, b / max(1.0 - s, 0.00001));
}
fn eg_burn_ch(b: f32, s: f32) -> f32 {
    if (b >= 1.0) { return 1.0; }
    if (s <= 0.0) { return 0.0; }
    return 1.0 - min(1.0, (1.0 - b) / max(s, 0.00001));
}
fn eg_blend_ch(mode: u32, b: f32, s: f32) -> f32 {
    switch mode {
        case 1u { return b * s; }
        case 2u { return b + s - b * s; }
        case 3u { return select(1.0 - 2.0 * (1.0 - b) * (1.0 - s), 2.0 * b * s, b <= 0.5); }
        case 4u { return min(b, s); }
        case 5u { return max(b, s); }
        case 6u { return eg_dodge_ch(b, s); }
        case 7u { return eg_burn_ch(b, s); }
        case 8u { return select(1.0 - 2.0 * (1.0 - b) * (1.0 - s), 2.0 * b * s, s <= 0.5); }
        case 9u { return eg_soft_light_ch(b, s); }
        case 10u { return abs(b - s); }
        case 11u { return b + s - 2.0 * b * s; }
        case 16u { return max(b + s - 1.0, 0.0); }
        case 17u {
            if (s <= 0.5) { return eg_burn_ch(b, 2.0 * s); }
            return eg_dodge_ch(b, 2.0 * s - 1.0);
        }
        case 18u { return clamp(b + 2.0 * s - 1.0, 0.0, 1.0); }
        case 19u {
            if (s <= 0.5) { return min(b, 2.0 * s); }
            return max(b, 2.0 * s - 1.0);
        }
        case 20u { return select(0.0, 1.0, b + s >= 1.0); }
        case 23u { return max(b - s, 0.0); }
        case 24u {
            if (s <= 0.00001) { return select(1.0, 0.0, b <= 0.0); }
            return min(b / s, 1.0);
        }
        case 26u { return min(b + s, 1.0); }
        default { return s; }
    }
}
fn eg_blend(dst: vec4<f32>, src_in: vec4<f32>, mode: u32, opacity: f32, frag_pos: vec2<f32>) -> vec4<f32> {
    let sa = clamp(src_in.a * opacity, 0.0, 1.0);
    let da = clamp(dst.a, 0.0, 1.0);
    let s_rgb = select(vec3<f32>(0.0), clamp(src_in.rgb / max(src_in.a, 0.00001), vec3<f32>(0.0), vec3<f32>(1.0)), src_in.a > 0.00001);
    let d_rgb = select(vec3<f32>(0.0), clamp(dst.rgb / max(da, 0.00001), vec3<f32>(0.0), vec3<f32>(1.0)), da > 0.00001);
    if (mode == 25u) {
        if (sa > 0.0 && eg_hash_noise(frag_pos) < sa) {
            return vec4<f32>(s_rgb, 1.0);
        }
        return dst;
    }
    var mixed = s_rgb;
    if (mode == 12u) {
        mixed = eg_set_lum(eg_set_sat(s_rgb, eg_sat_val(d_rgb)), eg_lum(d_rgb));
    } else if (mode == 13u) {
        mixed = eg_set_lum(eg_set_sat(d_rgb, eg_sat_val(s_rgb)), eg_lum(d_rgb));
    } else if (mode == 14u) {
        mixed = eg_set_lum(s_rgb, eg_lum(d_rgb));
    } else if (mode == 15u) {
        mixed = eg_set_lum(d_rgb, eg_lum(s_rgb));
    } else if (mode == 21u) {
        mixed = select(d_rgb, s_rgb, eg_lum(s_rgb) < eg_lum(d_rgb));
    } else if (mode == 22u) {
        mixed = select(d_rgb, s_rgb, eg_lum(s_rgb) > eg_lum(d_rgb));
    } else if (mode != 0u) {
        mixed = vec3<f32>(eg_blend_ch(mode, d_rgb.r, s_rgb.r), eg_blend_ch(mode, d_rgb.g, s_rgb.g), eg_blend_ch(mode, d_rgb.b, s_rgb.b));
    }
    let out_a = sa + da - sa * da;
    let src_premul = s_rgb * sa;
    let out_rgb = src_premul * (1.0 - da) + dst.rgb * (1.0 - sa) + mixed * sa * da;
    return clamp(vec4<f32>(out_rgb, out_a), vec4<f32>(0.0), vec4<f32>(1.0));
}
// @endsection:blend

// @section:yuv
fn eg_ycbcr_to_rgb(y_raw: f32, cb_raw: f32, cr_raw: f32, matrix_id: u32, full_range: u32, is_p010: u32) -> vec3<f32> {
    let p010 = is_p010 != 0u;
    let y_lim_8 = (y_raw - (16.0 / 255.0)) * (255.0 / 219.0);
    let cb_lim_8 = (cb_raw - (128.0 / 255.0)) * (255.0 / 224.0);
    let cr_lim_8 = (cr_raw - (128.0 / 255.0)) * (255.0 / 224.0);
    let y_lim_10 = (y_raw - (4096.0 / 65535.0)) * (65535.0 / 56064.0);
    let cb_lim_10 = (cb_raw - (32768.0 / 65535.0)) * (65535.0 / 57344.0);
    let cr_lim_10 = (cr_raw - (32768.0 / 65535.0)) * (65535.0 / 57344.0);
    let y_lim = select(y_lim_8, y_lim_10, p010);
    let cb_lim = select(cb_lim_8, cb_lim_10, p010);
    let cr_lim = select(cr_lim_8, cr_lim_10, p010);
    let y_full = select(y_raw, y_raw * (65535.0 / 65472.0), p010);
    let cb_full = select(cb_raw - (128.0 / 255.0), (cb_raw - (32768.0 / 65535.0)) * (65535.0 / 65472.0), p010);
    let cr_full = select(cr_raw - (128.0 / 255.0), (cr_raw - (32768.0 / 65535.0)) * (65535.0 / 65472.0), p010);
    let y = select(y_lim, y_full, full_range == 1u);
    let cb = select(cb_lim, cb_full, full_range == 1u);
    let cr = select(cr_lim, cr_full, full_range == 1u);
    let rgb601 = vec3<f32>(y + 1.402 * cr, y - 0.344136 * cb - 0.714136 * cr, y + 1.772 * cb);
    let rgb709 = vec3<f32>(y + 1.5748 * cr, y - 0.187324 * cb - 0.468124 * cr, y + 1.8556 * cb);
    let rgb2020 = vec3<f32>(y + 1.4746 * cr, y - 0.164553 * cb - 0.571353 * cr, y + 1.8814 * cb);
    let m1 = select(rgb601, rgb709, matrix_id == 1u);
    return clamp(select(m1, rgb2020, matrix_id == 2u), vec3<f32>(0.0), vec3<f32>(1.0));
}
// @endsection:yuv

// @section:pq
fn eg_pq_to_nits(pq: vec3<f32>) -> vec3<f32> {
    let v = clamp(pq, vec3<f32>(0.0), vec3<f32>(1.0));
    let vp = pow(v, vec3<f32>(1.0 / 78.84375));
    let num = max(vp - vec3<f32>(0.8359375), vec3<f32>(0.0));
    let den = max(vec3<f32>(18.8515625) - 18.6875 * vp, vec3<f32>(0.000001));
    return pow(num / den, vec3<f32>(1.0 / 0.1593017578125)) * 10000.0;
}
fn eg_linear_to_srgb(c: vec3<f32>) -> vec3<f32> {
    let cl = clamp(c, vec3<f32>(0.0), vec3<f32>(1.0));
    let low = cl * 12.92;
    let high = 1.055 * pow(cl, vec3<f32>(1.0 / 2.4)) - vec3<f32>(0.055);
    return select(high, low, cl <= vec3<f32>(0.0031308));
}
fn eg_pq_tonemap(c: vec4<f32>, paper_white: f32, max_nits: f32, output_scrgb: bool) -> vec4<f32> {
    let nits = min(eg_pq_to_nits(c.rgb), vec3<f32>(max(max_nits, 80.0)));
    if (output_scrgb) {
        return vec4<f32>(nits / 80.0, c.a);
    }
    let norm = nits / max(paper_white, 80.0);
    let mapped = norm / (vec3<f32>(1.0) + norm);
    return vec4<f32>(eg_linear_to_srgb(mapped), c.a);
}
// @endsection:pq

// @section:lighting
fn eg_scene_lighting(c: vec4<f32>, light_color: vec3<f32>, light_dir: vec3<f32>, coeffs: vec4<f32>) -> vec4<f32> {
    let n = vec3<f32>(0.0, 0.0, 1.0);
    let l = normalize(select(vec3<f32>(0.0, 0.0, 1.0), light_dir, length(light_dir) > 0.0001));
    let h = normalize(l + vec3<f32>(0.0, 0.0, 1.0));
    let diff = max(dot(n, l), 0.0) * coeffs.y;
    let spec = pow(max(dot(n, h), 0.0), max(coeffs.w, 1.0)) * coeffs.z;
    let factor = vec3<f32>(coeffs.x) + light_color * (diff + spec);
    return vec4<f32>(clamp(c.rgb * factor, vec3<f32>(0.0), vec3<f32>(1.0)), c.a);
}
// @endsection:lighting

// @section:rounded_rect
fn eg_rounded_rect_coverage(uv: vec2<f32>, dims: vec2<f32>, r4: vec4<f32>) -> f32 {
    let half_size = dims * 0.5;
    let p = uv * dims - half_size;
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = clamp(select(rx.x, rx.y, p.y > 0.0), 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(r);
    let d = min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - r;
    return clamp(0.5 - d, 0.0, 1.0);
}
// @endsection:rounded_rect

// @section:shadertoy
struct ShaderToyInputs {
    iResolution: vec3<f32>,
    iTime: f32,
    iTimeDelta: f32,
    iFrame: i32,
    iFrameRate: f32,
    iMouse: vec4<f32>,
    iDate: vec4<f32>,
};
var<private> inputs: ShaderToyInputs;
// @endsection:shadertoy

// @section:wpf_effect_main_header
fn wpf_effect_main(uv_in: vec2<f32>, inputColor: vec4<f32>) -> vec4<f32> {
    let _eg_input_unused = inputColor;
    return inputColor;
}
// @endsection:wpf_effect_main_header
