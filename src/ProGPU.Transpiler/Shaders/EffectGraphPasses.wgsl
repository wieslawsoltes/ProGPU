// Algorithm: Fullscreen-triangle vertex stage and built-in spatial fragment pass templates (separable Gaussian blur, Dual-Kawase pyramid blur, separable box blur, drop-shadow composite, 5x5 convolution, UV displacement map, macOS 26 Liquid Glass SDF/Snell refraction, and animated shader transitions) for ProGPU.Transpiler EffectGraphCompiler.
// Time complexity: O(1) per fragment for Dual-Kawase, Liquid Glass, DisplacementMap, DropShadow compose, and transitions; O(R) for separable blur passes (R <= 16); O(25) for 5x5 convolution.
// Space complexity: O(1) per fragment (uniform parameter array and up to 9 texture bindings).

// @section:HEADER_UNIFORM_STRUCT
struct PassUniforms {
    viewport: vec4<f32>,
    p: array<vec4<f32>, 10>,
};
// @endsection:HEADER_UNIFORM_STRUCT

// @section:HEADER_BINDINGS_BASE
@group(0) @binding(0) var<uniform> u_pass: PassUniforms;
@group(0) @binding(1) var u_sampler: sampler;
// @endsection:HEADER_BINDINGS_BASE

// @section:HEADER_TEXTURE_BINDINGS
@group(0) @binding(2) var u_tex0: texture_2d<f32>;
@group(0) @binding(3) var u_tex1: texture_2d<f32>;
@group(0) @binding(4) var u_tex2: texture_2d<f32>;
@group(0) @binding(5) var u_tex3: texture_2d<f32>;
@group(0) @binding(6) var u_tex4: texture_2d<f32>;
@group(0) @binding(7) var u_tex5: texture_2d<f32>;
@group(0) @binding(8) var u_tex6: texture_2d<f32>;
@group(0) @binding(9) var u_tex7: texture_2d<f32>;
@group(0) @binding(10) var u_tex8: texture_2d<f32>;
// @endsection:HEADER_TEXTURE_BINDINGS

// @section:HEADER_VERTEX
struct VsOut {
    @builtin(position) position: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {
    let x = select(-1.0, 3.0, vid == 1u);
    let y = select(-1.0, 3.0, vid == 2u);
    var out: VsOut;
    out.position = vec4<f32>(x, y, 0.0, 1.0);
    out.uv = vec2<f32>(0.5 * x + 0.5, 0.5 - 0.5 * y);
    return out;
}
// @endsection:HEADER_VERTEX

// @section:PASS_FUSED_TEMPLATE
@fragment
fn fs_fused_template(in: VsOut) -> @location(0) vec4<f32> {
    let uv: vec2<f32> = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims: vec2<f32> = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
    let frag_pos: vec2<f32> = in.position.xy;
    // @slot:FUSED_BODY
    return vec4<f32>(0.0);
}
// @endsection:PASS_FUSED_TEMPLATE

// @section:PASS_GAUSSIAN
@fragment
fn fs_gaussian(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let sigma = max(u_pass.p[0].x, 0.0);
    if (sigma <= 0.01) {
        return textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    }
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let step_uv = u_pass.p[0].yz / dims;
    let radius = min(i32(ceil(sigma * 3.0)), 16);
    let inv_2sigma2 = 0.5 / max(sigma * sigma, 0.0001);
    var acc = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    var wsum = 1.0;
    for (var i: i32 = 1; i <= 16; i = i + 1) {
        if (i > radius) {
            break;
        }
        let fi = f32(i);
        let w = exp(-(fi * fi) * inv_2sigma2);
        let off = step_uv * fi;
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * w;
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv - off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * w;
        wsum += 2.0 * w;
    }
    return acc / wsum;
}
// @endsection:PASS_GAUSSIAN

// @section:PASS_DUAL_KAWASE
@fragment
fn fs_dual_kawase(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let offset = max(u_pass.p[0].x, 0.5);
    let hp = (vec2<f32>(1.0) / dims) * offset;
    if (u_pass.p[0].y < 0.5) {
        var s = textureSampleLevel(u_tex0, u_sampler, uv, 0.0) * 4.0;
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv - hp, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + hp, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        return s * 0.125;
    }
    var s = textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x * 2.0, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, hp.y * 2.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x * 2.0, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, -hp.y * 2.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    s += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-hp.x, -hp.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 2.0;
    return s / 12.0;
}
// @endsection:PASS_DUAL_KAWASE

// @section:PASS_BOX_BLUR
@fragment
fn fs_box_blur(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let radius = min(i32(ceil(max(u_pass.p[0].x, 0.0))), 16);
    if (radius <= 0) {
        return textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    }
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let step_uv = u_pass.p[0].yz / dims;
    var acc = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    var count = 1.0;
    for (var i: i32 = 1; i <= 16; i = i + 1) {
        if (i > radius) {
            break;
        }
        let off = step_uv * f32(i);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv + off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        acc += textureSampleLevel(u_tex0, u_sampler, clamp(uv - off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
        count += 2.0;
    }
    return acc / count;
}
// @endsection:PASS_BOX_BLUR

// @section:PASS_DROP_SHADOW_COMPOSE
@fragment
fn fs_drop_shadow_compose(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let shadow_uv = uv - u_pass.p[2].xy / dims;
    let in_bounds = all(shadow_uv >= vec2<f32>(0.0)) && all(shadow_uv <= vec2<f32>(1.0));
    let blurred = textureSampleLevel(u_tex1, u_sampler, clamp(shadow_uv, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let shadow_a = select(0.0, blurred.a * u_pass.p[1].a, in_bounds);
    let shadow = vec4<f32>(u_pass.p[1].rgb * shadow_a, shadow_a);
    if (u_pass.p[2].z > 0.5) {
        return shadow;
    }
    let src = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    return src + shadow * (1.0 - src.a);
}
// @endsection:PASS_DROP_SHADOW_COMPOSE

// @section:PASS_CONVOLVE_5X5
fn eg_kernel_val(idx: i32) -> f32 {
    let v = u_pass.p[idx / 4];
    let c = idx % 4;
    if (c == 0) { return v.x; }
    if (c == 1) { return v.y; }
    if (c == 2) { return v.z; }
    return v.w;
}
@fragment
fn fs_convolve_5x5(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let texel = vec2<f32>(1.0) / dims;
    var acc = vec4<f32>(0.0);
    for (var row: i32 = -2; row <= 2; row = row + 1) {
        for (var col: i32 = -2; col <= 2; col = col + 1) {
            let k = eg_kernel_val((row + 2) * 5 + (col + 2));
            let s_uv = clamp(uv + vec2<f32>(f32(col), f32(row)) * texel, vec2<f32>(0.0), vec2<f32>(1.0));
            acc += textureSampleLevel(u_tex0, u_sampler, s_uv, 0.0) * k;
        }
    }
    let gain = u_pass.p[7].x;
    let bias = u_pass.p[7].y;
    let keep_alpha = u_pass.p[7].z > 0.5;
    let center = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let out_c = clamp(acc * gain + vec4<f32>(bias), vec4<f32>(0.0), vec4<f32>(1.0));
    return select(out_c, vec4<f32>(out_c.rgb, center.a), keep_alpha);
}
// @endsection:PASS_CONVOLVE_5X5

// @section:PASS_DISPLACEMENT_MAP
@fragment
fn fs_displacement_map(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let dims = max(vec2<f32>(textureDimensions(u_tex0)), vec2<f32>(1.0));
    let disp = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    let delta = (disp.rg - vec2<f32>(0.5)) * u_pass.p[0].xy / dims;
    return textureSampleLevel(u_tex0, u_sampler, clamp(uv + delta, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
}
// @endsection:PASS_DISPLACEMENT_MAP

// @section:PASS_LIQUID_GLASS
fn eg_smin_poly(a: f32, b: f32, k: f32) -> f32 {
    let kk = max(k, 0.001);
    let h = max(kk - abs(a - b), 0.0) / kk;
    return min(a, b) - h * h * kk * 0.25;
}
fn eg_sd_rounded_box(p: vec2<f32>, half_size: vec2<f32>, r4: vec4<f32>) -> f32 {
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = select(rx.x, rx.y, p.y > 0.0);
    let cr = clamp(r, 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(cr);
    return min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - cr;
}
fn eg_eval_glass_sdf(p_px: vec2<f32>, dims: vec2<f32>) -> f32 {
    let half_size = dims * 0.5;
    let centered = p_px - half_size;
    let shape_kind = u_pass.p[4].w;
    var radii = u_pass.p[2];
    if (shape_kind > 0.5 && shape_kind < 1.5) {
        radii = vec4<f32>(min(half_size.x, half_size.y));
    }
    var d = eg_sd_rounded_box(centered, half_size, radii);
    if (shape_kind >= 1.5) {
        let count = i32(clamp(u_pass.p[5].w + 0.5, 0.0, 3.0));
        let k = max(u_pass.p[4].z, 1.0);
        let sec_r = vec4<f32>(max(u_pass.p[9].x, 4.0));
        if (count >= 1) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[6].xy * dims, max(u_pass.p[6].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
        if (count >= 2) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[7].xy * dims, max(u_pass.p[7].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
        if (count >= 3) {
            d = eg_smin_poly(d, eg_sd_rounded_box(p_px - u_pass.p[8].xy * dims, max(u_pass.p[8].zw * dims, vec2<f32>(1.0)), sec_r), k);
        }
    }
    return d;
}
@fragment
fn fs_liquid_glass(in: VsOut) -> @location(0) vec4<f32> {
    let dims = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
    let inv_dims = vec2<f32>(1.0) / dims;
    let p_px = in.uv * dims;
    let d = eg_eval_glass_sdf(p_px, dims);
    let coverage = clamp(0.5 - d, 0.0, 1.0);
    let opacity = clamp(select(1.0, u_pass.p[9].y, u_pass.p[9].y >= 0.0), 0.0, 1.0);
    let reduce_t = clamp(u_pass.p[5].x, 0.0, 1.0);
    let contrast_t = clamp(u_pass.p[5].y, 0.0, 1.0);
    let dark_mode = clamp(u_pass.p[5].z, 0.0, 1.0);

    let gx = eg_eval_glass_sdf(p_px + vec2<f32>(1.0, 0.0), dims) - eg_eval_glass_sdf(p_px - vec2<f32>(1.0, 0.0), dims);
    let gy = eg_eval_glass_sdf(p_px + vec2<f32>(0.0, 1.0), dims) - eg_eval_glass_sdf(p_px - vec2<f32>(0.0, 1.0), dims);
    let grad = vec2<f32>(gx, gy);
    let normal2d = grad / max(length(grad), 0.0001);

    let rim_width = max(select(18.0, u_pass.p[9].z, u_pass.p[9].z > 0.5), 2.0);
    let dist_inside = max(-d, 0.0);
    let rim_u = clamp(1.0 - dist_inside / rim_width, 0.0, 1.0);
    let bevel = rim_u * rim_u * (3.0 - 2.0 * rim_u);
    let normal3d = normalize(vec3<f32>(normal2d * bevel, sqrt(max(1.0 - bevel * bevel, 0.05))));

    let ior = clamp(select(1.45, u_pass.p[9].w, u_pass.p[9].w > 1.0), 1.01, 2.5);
    let refracted = refract(vec3<f32>(0.0, 0.0, -1.0), normal3d, 1.0 / ior);
    let base_off = refracted.xy * rim_width * u_pass.p[3].x * (0.25 + 0.75 * bevel) * inv_dims;
    let disp = clamp(u_pass.p[3].y, 0.0, 1.0) * bevel;

    let sr = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off * (1.0 + disp * 0.35), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let sg = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let sb = textureSampleLevel(u_tex0, u_sampler, clamp(in.uv + base_off * (1.0 - disp * 0.35), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    var rgb = vec3<f32>(sr.r, sg.g, sb.b);

    let luma = dot(rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
    rgb = clamp(mix(vec3<f32>(luma), rgb, max(u_pass.p[4].y, 0.0)), vec3<f32>(0.0), vec3<f32>(1.0));
    let adaptive_tint = mix(u_pass.p[0].rgb, u_pass.p[0].rgb * 0.65 + vec3<f32>(0.04), dark_mode * 0.5);
    let tint_a = clamp(u_pass.p[0].a, 0.0, 1.0);
    rgb = mix(rgb, adaptive_tint, tint_a);

    let fresnel = (0.04 + 0.96 * pow(1.0 - clamp(normal3d.z, 0.0, 1.0), 4.0)) * clamp(u_pass.p[3].z, 0.0, 2.0);
    let light_dir = normalize(vec3<f32>(cos(u_pass.p[4].x), sin(u_pass.p[4].x), 0.72));
    let half_vec = normalize(light_dir + vec3<f32>(0.0, 0.0, 1.0));
    let spec_pow = pow(max(dot(normal3d, half_vec), 0.0), 28.0);
    let top_rim = exp(-dist_inside * 0.45) * clamp(-normal2d.y * 0.7 + 0.45, 0.0, 1.0);
    let specular = (spec_pow * 0.65 + top_rim * 0.55) * clamp(u_pass.p[3].w, 0.0, 2.0);

    let rim_col = mix(vec3<f32>(1.0), vec3<f32>(0.88, 0.93, 1.0), dark_mode);
    rgb = clamp(rgb + rim_col * (fresnel * 0.55 + specular), vec3<f32>(0.0), vec3<f32>(1.0));

    let border_band = clamp(1.0 - abs(d + 0.75), 0.0, 1.0) * contrast_t;
    let contrast_border = mix(vec3<f32>(0.12), vec3<f32>(0.96), dark_mode);
    rgb = mix(rgb, contrast_border, border_band * 0.85);

    var final_c = vec4<f32>(rgb, max(sg.a, clamp(tint_a + fresnel + specular, 0.85, 1.0)));
    if (reduce_t > 0.0) {
        final_c = mix(final_c, vec4<f32>(u_pass.p[1].rgb, 1.0), reduce_t);
        if (contrast_t > 0.0) {
            final_c = vec4<f32>(mix(final_c.rgb, contrast_border, border_band * 0.9), final_c.a);
        }
    }
    let out_a = clamp(final_c.a * coverage * opacity, 0.0, 1.0);
    return vec4<f32>(clamp(final_c.rgb, vec3<f32>(0.0), vec3<f32>(1.0)) * out_a, out_a);
}
// @endsection:PASS_LIQUID_GLASS

// @section:PASS_TRANSITION_CUSTOM_WRAPPER
@fragment
fn fs_transition_custom(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let from_c = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    // @slot:TRANSITION_CUSTOM_RETURN
    return mix(from_c, to_c, clamp(u_pass.p[0].y, 0.0, 1.0));
}
// @endsection:PASS_TRANSITION_CUSTOM_WRAPPER

// @section:PASS_CUSTOM_WGSL_WRAPPER
@fragment
fn fs_custom_wgsl(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    // @slot:CUSTOM_WGSL_RETURN
    return textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
}
// @endsection:PASS_CUSTOM_WGSL_WRAPPER

// @section:PASS_TRANSITION_HELPERS
fn eg_tr_blur_from(uv: vec2<f32>, r: vec2<f32>) -> vec4<f32> {
    var a = textureSampleLevel(u_tex0, u_sampler, uv, 0.0) * 0.25;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv - r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(r.x, -r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex0, u_sampler, clamp(uv + vec2<f32>(-r.x, r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    return a;
}
fn eg_tr_blur_to(uv: vec2<f32>, r: vec2<f32>) -> vec4<f32> {
    var a = textureSampleLevel(u_tex1, u_sampler, uv, 0.0) * 0.25;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - vec2<f32>(r.x, 0.0), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - vec2<f32>(0.0, r.y), vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.125;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv - r * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(r.x, -r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    a += textureSampleLevel(u_tex1, u_sampler, clamp(uv + vec2<f32>(-r.x, r.y) * 0.7071, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0) * 0.0625;
    return a;
}
// @endsection:PASS_TRANSITION_HELPERS

// @section:PASS_TRANSITION_WITH_MASK
@fragment
fn fs_transition_with_mask(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let kind = u32(clamp(u_pass.p[0].x + 0.5, 0.0, 3.0));
    let progress = clamp(u_pass.p[0].y, 0.0, 1.0);
    let smooth_w = clamp(u_pass.p[0].z, 0.001, 0.5);
    if (kind == 3u) {
        let dims = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
        let r = vec2<f32>(max(u_pass.p[1].x, 4.0) * sin(progress * 3.14159265)) / dims;
        return mix(eg_tr_blur_from(uv, r), eg_tr_blur_to(uv, r), progress);
    }
    let from_c = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    if (kind == 1u) {
        let mask_c = textureSampleLevel(u_tex2, u_sampler, uv, 0.0);
        let mask_luma = dot(mask_c.rgb, vec3<f32>(0.299, 0.587, 0.114));
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, mask_luma);
        return mix(from_c, to_c, t);
    }
    if (kind == 2u) {
        let dir = vec2<f32>(cos(u_pass.p[0].w), sin(u_pass.p[0].w));
        let proj = dot(uv - vec2<f32>(0.5), dir) + 0.5;
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, proj);
        return mix(from_c, to_c, t);
    }
    if (u_pass.p[1].y > 0.5) {
        let h = fract(sin(dot(floor(in.position.xy), vec2<f32>(12.9898, 78.233))) * 43758.5453);
        return mix(from_c, to_c, select(0.0, 1.0, h < progress));
    }
    return mix(from_c, to_c, progress);
}
// @endsection:PASS_TRANSITION_WITH_MASK

// @section:PASS_TRANSITION_NO_MASK
@fragment
fn fs_transition_no_mask(in: VsOut) -> @location(0) vec4<f32> {
    let uv = clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0));
    let kind = u32(clamp(u_pass.p[0].x + 0.5, 0.0, 3.0));
    let progress = clamp(u_pass.p[0].y, 0.0, 1.0);
    let smooth_w = clamp(u_pass.p[0].z, 0.001, 0.5);
    if (kind == 3u) {
        let dims = max(select(vec2<f32>(textureDimensions(u_tex0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
        let r = vec2<f32>(max(u_pass.p[1].x, 4.0) * sin(progress * 3.14159265)) / dims;
        return mix(eg_tr_blur_from(uv, r), eg_tr_blur_to(uv, r), progress);
    }
    let from_c = textureSampleLevel(u_tex0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_tex1, u_sampler, uv, 0.0);
    if (kind == 1u) {
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, to_c.a);
        return mix(from_c, to_c, t);
    }
    if (kind == 2u) {
        let dir = vec2<f32>(cos(u_pass.p[0].w), sin(u_pass.p[0].w));
        let proj = dot(uv - vec2<f32>(0.5), dir) + 0.5;
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, proj);
        return mix(from_c, to_c, t);
    }
    if (u_pass.p[1].y > 0.5) {
        let h = fract(sin(dot(floor(in.position.xy), vec2<f32>(12.9898, 78.233))) * 43758.5453);
        return mix(from_c, to_c, select(0.0, 1.0, h < progress));
    }
    return mix(from_c, to_c, progress);
}
// @endsection:PASS_TRANSITION_NO_MASK
