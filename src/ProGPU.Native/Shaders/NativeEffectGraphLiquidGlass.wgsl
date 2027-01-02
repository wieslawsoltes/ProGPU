// Algorithm: macOS 26 Liquid Glass material pass with rounded-rect/capsule/merged-SDF smooth-min union normal field, Snell lens refraction UV offset via filterable sampler, RGB chromatic dispersion, Schlick Fresnel & top-edge specular rim highlight, vibrancy/tint, and reduce-transparency/high-contrast fallback.
// Time complexity: O(1) per fragment (3 refracted RGB backdrop fetches + analytic SDF gradient).
// Space complexity: O(1) per fragment (176-byte uniform block + blurred backdrop input).

struct LiquidGlassUniforms {
    // xy: viewport dimensions (width, height), zw: inverse viewport (1/width, 1/height)
    viewport: vec4<f32>,
    // Straight RGBA adaptive tint color
    tint_color: vec4<f32>,
    // Straight RGBA reduce-transparency / high-contrast opaque fallback color
    fallback_color: vec4<f32>,
    // Per-corner radii in pixels: (top_left, top_right, bottom_right, bottom_left)
    corner_radii: vec4<f32>,
    // x: refraction_strength, y: chromatic_dispersion, z: fresnel_intensity, w: specular_intensity
    optics: vec4<f32>,
    // x: specular_angle_rad, y: vibrancy, z: merge_smoothness_px, w: shape_kind (0=RoundedRect, 1=Capsule, 2=MergedSdf)
    surface: vec4<f32>,
    // x: reduce_transparency (0..1), y: increase_contrast (0..1), z: dark_mode (0..1), w: secondary_rect_count (0..3)
    accessibility: vec4<f32>,
    // Up to 3 secondary glass shapes for grouped-glass smin union: (cx_norm, cy_norm, half_w_norm, half_h_norm)
    secondary0: vec4<f32>,
    secondary1: vec4<f32>,
    secondary2: vec4<f32>,
    // x: secondary corner radius in px, y: opacity, z: rim_thickness_px, w: ior (default 1.45)
    extra: vec4<f32>,
};

@group(0) @binding(0) var<uniform> u_pass: LiquidGlassUniforms;
@group(0) @binding(1) var u_sampler: sampler;
@group(0) @binding(2) var u_input0: texture_2d<f32>;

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

fn smin_poly(a: f32, b: f32, k: f32) -> f32 {
    let kk = max(k, 0.001);
    let h = max(kk - abs(a - b), 0.0) / kk;
    return min(a, b) - h * h * kk * 0.25;
}

fn sd_rounded_box(p: vec2<f32>, half_size: vec2<f32>, r4: vec4<f32>) -> f32 {
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = select(rx.x, rx.y, p.y > 0.0);
    let clamped_r = clamp(r, 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(clamped_r);
    return min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - clamped_r;
}

fn evaluate_glass_sdf(p_px: vec2<f32>, dims: vec2<f32>) -> f32 {
    let half_size = dims * 0.5;
    let centered = p_px - half_size;
    let shape_kind = u_pass.surface.w;

    var radii = u_pass.corner_radii;
    if (shape_kind > 0.5 && shape_kind < 1.5) {
        let cap_r = min(half_size.x, half_size.y);
        radii = vec4<f32>(cap_r);
    }

    var d = sd_rounded_box(centered, half_size, radii);

    if (shape_kind >= 1.5) {
        let count = i32(clamp(u_pass.accessibility.w + 0.5, 0.0, 3.0));
        let k = max(u_pass.surface.z, 1.0);
        let sec_r = vec4<f32>(max(u_pass.extra.x, 4.0));
        if (count >= 1) {
            let c0 = u_pass.secondary0.xy * dims;
            let h0 = max(u_pass.secondary0.zw * dims, vec2<f32>(1.0));
            d = smin_poly(d, sd_rounded_box(p_px - c0, h0, sec_r), k);
        }
        if (count >= 2) {
            let c1 = u_pass.secondary1.xy * dims;
            let h1 = max(u_pass.secondary1.zw * dims, vec2<f32>(1.0));
            d = smin_poly(d, sd_rounded_box(p_px - c1, h1, sec_r), k);
        }
        if (count >= 3) {
            let c2 = u_pass.secondary2.xy * dims;
            let h2 = max(u_pass.secondary2.zw * dims, vec2<f32>(1.0));
            d = smin_poly(d, sd_rounded_box(p_px - c2, h2, sec_r), k);
        }
    }
    return d;
}

fn clamp_uv(uv: vec2<f32>) -> vec2<f32> {
    return clamp(uv, vec2<f32>(0.0), vec2<f32>(1.0));
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let dims = max(select(vec2<f32>(textureDimensions(u_input0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
    let inv_dims = vec2<f32>(1.0) / dims;
    let p_px = in.uv * dims;

    let d = evaluate_glass_sdf(p_px, dims);
    let coverage = clamp(0.5 - d, 0.0, 1.0);
    let opacity = clamp(select(1.0, u_pass.extra.y, u_pass.extra.y >= 0.0), 0.0, 1.0);

    // Accessibility: ReduceTransparency or high-contrast opaque fallback.
    let reduce_t = clamp(u_pass.accessibility.x, 0.0, 1.0);
    let contrast_t = clamp(u_pass.accessibility.y, 0.0, 1.0);
    let dark_mode = clamp(u_pass.accessibility.z, 0.0, 1.0);

    // Central-difference SDF gradient in pixel space for smooth 2D outward normal.
    let eps = 1.0;
    let gx = evaluate_glass_sdf(p_px + vec2<f32>(eps, 0.0), dims) - evaluate_glass_sdf(p_px - vec2<f32>(eps, 0.0), dims);
    let gy = evaluate_glass_sdf(p_px + vec2<f32>(0.0, eps), dims) - evaluate_glass_sdf(p_px - vec2<f32>(0.0, eps), dims);
    let grad = vec2<f32>(gx, gy);
    let grad_len = max(length(grad), 0.0001);
    let normal2d = grad / grad_len;

    // Convex glass bezel depth profile: steeply curved near the rim, flat across interior.
    let rim_width = max(select(18.0, u_pass.extra.z, u_pass.extra.z > 0.5), 2.0);
    let dist_inside = max(-d, 0.0);
    let rim_u = clamp(1.0 - dist_inside / rim_width, 0.0, 1.0);
    let bevel_slope = rim_u * rim_u * (3.0 - 2.0 * rim_u);
    let normal3d = normalize(vec3<f32>(normal2d * bevel_slope, sqrt(max(1.0 - bevel_slope * bevel_slope, 0.05))));

    // Snell's law refraction displacement through the glass dome (air n1=1.0 -> glass n2=ior).
    let ior = clamp(select(1.45, u_pass.extra.w, u_pass.extra.w > 1.0), 1.01, 2.5);
    let view_dir = vec3<f32>(0.0, 0.0, -1.0);
    let refracted = refract(view_dir, normal3d, 1.0 / ior);
    let refraction_strength = u_pass.optics.x;
    let base_offset_px = refracted.xy * rim_width * refraction_strength * (0.25 + 0.75 * bevel_slope);
    let base_offset_uv = base_offset_px * inv_dims;

    // Chromatic dispersion: separate RGB refraction offsets across the curved rim.
    let dispersion = clamp(u_pass.optics.y, 0.0, 1.0) * bevel_slope;
    let uv_r = clamp_uv(in.uv + base_offset_uv * (1.0 + dispersion * 0.35));
    let uv_g = clamp_uv(in.uv + base_offset_uv);
    let uv_b = clamp_uv(in.uv + base_offset_uv * (1.0 - dispersion * 0.35));

    let sample_r = textureSampleLevel(u_input0, u_sampler, uv_r, 0.0);
    let sample_g = textureSampleLevel(u_input0, u_sampler, uv_g, 0.0);
    let sample_b = textureSampleLevel(u_input0, u_sampler, uv_b, 0.0);
    var glass_rgb = vec3<f32>(sample_r.r, sample_g.g, sample_b.b);
    let glass_alpha = sample_g.a;

    // Vibrancy boost (luminance-preserving saturation lift for Apple Liquid Glass clarity).
    let luma = dot(glass_rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
    let vibrancy = max(u_pass.surface.y, 0.0);
    glass_rgb = clamp(mix(vec3<f32>(luma), glass_rgb, vibrancy), vec3<f32>(0.0), vec3<f32>(1.0));

    // Adaptive light/dark glass tint.
    let adaptive_tint = mix(u_pass.tint_color.rgb, u_pass.tint_color.rgb * 0.65 + vec3<f32>(0.04), dark_mode * 0.5);
    let tint_alpha = clamp(u_pass.tint_color.a, 0.0, 1.0);
    glass_rgb = mix(glass_rgb, adaptive_tint, tint_alpha);

    // Schlick Fresnel grazing reflection + directional top-edge specular rim highlight.
    let ndotv = clamp(normal3d.z, 0.0, 1.0);
    let f0 = 0.04;
    let fresnel = (f0 + (1.0 - f0) * pow(1.0 - ndotv, 4.0)) * clamp(u_pass.optics.z, 0.0, 2.0);
    let light_angle = u_pass.surface.x;
    let light_dir = normalize(vec3<f32>(cos(light_angle), sin(light_angle), 0.72));
    let half_vec = normalize(light_dir + vec3<f32>(0.0, 0.0, 1.0));
    let spec_power = pow(max(dot(normal3d, half_vec), 0.0), 28.0);
    let top_rim_band = exp(-dist_inside * 0.45) * clamp(-normal2d.y * 0.7 + 0.45, 0.0, 1.0);
    let specular = (spec_power * 0.65 + top_rim_band * 0.55) * clamp(u_pass.optics.w, 0.0, 2.0);

    let rim_color = mix(vec3<f32>(1.0, 1.0, 1.0), vec3<f32>(0.88, 0.93, 1.0), dark_mode);
    glass_rgb = clamp(glass_rgb + rim_color * (fresnel * 0.55 + specular), vec3<f32>(0.0), vec3<f32>(1.0));

    // High-contrast crisp border outline when IncreaseContrast is enabled.
    let border_band = clamp(1.0 - abs(d + 0.75), 0.0, 1.0) * contrast_t;
    let contrast_border = mix(vec3<f32>(0.12), vec3<f32>(0.96), dark_mode);
    glass_rgb = mix(glass_rgb, contrast_border, border_band * 0.85);

    var final_straight = vec4<f32>(glass_rgb, max(glass_alpha, clamp(tint_alpha + fresnel + specular, 0.85, 1.0)));

    // ReduceTransparency opaque fallback blend.
    if (reduce_t > 0.0) {
        let fb = vec4<f32>(u_pass.fallback_color.rgb, 1.0);
        final_straight = mix(final_straight, fb, reduce_t);
        if (contrast_t > 0.0) {
            final_straight = vec4<f32>(mix(final_straight.rgb, contrast_border, border_band * 0.9), final_straight.a);
        }
    }

    let out_alpha = clamp(final_straight.a * coverage * opacity, 0.0, 1.0);
    return vec4<f32>(clamp(final_straight.rgb, vec3<f32>(0.0), vec3<f32>(1.0)) * out_alpha, out_alpha);
}
