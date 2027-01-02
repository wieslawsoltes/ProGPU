// Algorithm: Single fused post-blur WinUI Acrylic & Mica material fragment pass combining saturation, W3C non-separable Luminosity and Color blends, procedural noise, fallback crossfade, and analytic rounded-rect SDF coverage.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per fragment (144-byte uniform block + blurred backdrop input).

struct AcrylicMicaUniforms {
    // xy: viewport dimensions (width, height), zw: inverse viewport (1/width, 1/height)
    viewport: vec4<f32>,
    // Straight RGBA tint color
    tint_color: vec4<f32>,
    // Straight RGBA luminosity color
    luminosity_color: vec4<f32>,
    // Straight RGBA fallback/inactive color
    fallback_color: vec4<f32>,
    // Straight RGB noise color + unused w
    noise_color: vec4<f32>,
    // x: tint_opacity, y: luminosity_opacity, z: material_opacity, w: noise_opacity
    opacities: vec4<f32>,
    // x: saturation, y: use_fallback (0 or 1), z: material_kind (0 = Acrylic, 1 = Mica, 2 = MicaAlt), w: source_premultiplied (0 or 1)
    options: vec4<f32>,
    // Per-corner radii in pixels: (top_left, top_right, bottom_right, bottom_left)
    corner_radii: vec4<f32>,
    // xy: noise origin offset in pixels, zw: reserved
    noise_origin: vec4<f32>,
};

@group(0) @binding(0) var<uniform> u_pass: AcrylicMicaUniforms;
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

fn premultiply(c: vec4<f32>) -> vec4<f32> {
    return vec4<f32>(c.rgb * c.a, c.a);
}

fn source_over(dst: vec4<f32>, src: vec4<f32>) -> vec4<f32> {
    return src + dst * (1.0 - src.a);
}

fn blend_lum(c: vec3<f32>) -> f32 {
    return dot(c, vec3<f32>(0.3, 0.59, 0.11));
}

fn clip_color(in_c: vec3<f32>) -> vec3<f32> {
    var c = in_c;
    let l = blend_lum(c);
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

fn set_lum(c: vec3<f32>, l: f32) -> vec3<f32> {
    return clip_color(c + vec3<f32>(l - blend_lum(c)));
}

fn blend_nonseparable_over(dst: vec4<f32>, src_straight: vec4<f32>, is_color_mode: bool) -> vec4<f32> {
    let src = premultiply(src_straight);
    let sa = src.a;
    let da = dst.a;
    let dst_straight = select(vec3<f32>(0.0), dst.rgb / max(da, 0.00001), da > 0.00001);
    var blended = set_lum(dst_straight, blend_lum(src_straight.rgb));
    if (is_color_mode) {
        blended = set_lum(src_straight.rgb, blend_lum(dst_straight));
    }
    return vec4<f32>(
        src.rgb * (1.0 - da) + dst.rgb * (1.0 - sa) + blended * sa * da,
        sa + da - sa * da
    );
}

fn hash_noise(pos: vec2<f32>) -> f32 {
    let p = floor(pos);
    let v = dot(p, vec2<f32>(12.9898, 78.233));
    return fract(sin(v) * 43758.5453);
}

fn sd_rounded_box(p: vec2<f32>, half_size: vec2<f32>, r4: vec4<f32>) -> f32 {
    // r4 = (top_left, top_right, bottom_right, bottom_left) in Y-down coordinates.
    let rx = select(vec2<f32>(r4.x, r4.w), vec2<f32>(r4.y, r4.z), p.x > 0.0);
    let r = select(rx.x, rx.y, p.y > 0.0);
    let clamped_r = clamp(r, 0.0, min(half_size.x, half_size.y));
    let q = abs(p) - half_size + vec2<f32>(clamped_r);
    return min(max(q.x, q.y), 0.0) + length(max(q, vec2<f32>(0.0))) - clamped_r;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let sampled = textureSampleLevel(u_input0, u_sampler, clamp(in.uv, vec2<f32>(0.0), vec2<f32>(1.0)), 0.0);
    let src_premul = u_pass.options.w > 0.5;
    var backdrop_straight = sampled;
    if (src_premul && sampled.a > 0.00001) {
        backdrop_straight = vec4<f32>(sampled.rgb / sampled.a, sampled.a);
    }

    // Saturation adjustment on straight backdrop RGB.
    let luma = dot(backdrop_straight.rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
    let sat = max(u_pass.options.x, 0.0);
    backdrop_straight = vec4<f32>(
        clamp(mix(vec3<f32>(luma), backdrop_straight.rgb, sat), vec3<f32>(0.0), vec3<f32>(1.0)),
        clamp(backdrop_straight.a, 0.0, 1.0)
    );

    var result = premultiply(backdrop_straight);

    // WinUI Acrylic / Mica dual-stage Luminosity + Color blend.
    let lum_layer = vec4<f32>(
        u_pass.luminosity_color.rgb,
        clamp(u_pass.luminosity_color.a * u_pass.opacities.y, 0.0, 1.0)
    );
    let tint_layer = vec4<f32>(
        u_pass.tint_color.rgb,
        clamp(u_pass.tint_color.a * u_pass.opacities.x, 0.0, 1.0)
    );
    result = blend_nonseparable_over(result, lum_layer, false);
    result = blend_nonseparable_over(result, tint_layer, true);

    // Procedural per-pixel material noise (Acrylic/Mica subtle grain).
    let noise_opacity = clamp(u_pass.opacities.w, 0.0, 1.0);
    if (noise_opacity > 0.0001) {
        let n = hash_noise(in.position.xy + u_pass.noise_origin.xy);
        let noise_src = vec4<f32>(u_pass.noise_color.rgb * n * noise_opacity, noise_opacity);
        result = source_over(result, noise_src);
    }

    // Fallback / inactive window crossfade.
    let fallback_t = clamp(u_pass.options.y, 0.0, 1.0);
    if (fallback_t > 0.0) {
        let fallback_premul = premultiply(u_pass.fallback_color);
        result = mix(result, fallback_premul, fallback_t);
    }

    // Analytic pixel-space rounded-rectangle SDF coverage (uniformity-safe, zero derivatives).
    let dims = max(select(vec2<f32>(textureDimensions(u_input0)), u_pass.viewport.xy, u_pass.viewport.x > 0.0 && u_pass.viewport.y > 0.0), vec2<f32>(1.0));
    let half_size = dims * 0.5;
    let local_p = in.uv * dims - half_size;
    let sdf = sd_rounded_box(local_p, half_size, u_pass.corner_radii);
    let sdf_cov = clamp(0.5 - sdf, 0.0, 1.0);

    let total_cov = sdf_cov * clamp(u_pass.opacities.z, 0.0, 1.0);
    return clamp(result * total_cov, vec4<f32>(0.0), vec4<f32>(1.0));
}
