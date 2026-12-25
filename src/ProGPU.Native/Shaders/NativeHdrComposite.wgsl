// Algorithm: Full-screen UI HDR compositing shader supporting SDR sRGB, linear scRGB
//            (RGBA16_FLOAT with paper-white nits scaling), and HDR10 ST.2084 PQ BT.2020
//            (RGB10A2_UNORM with exact BT.709-to-BT.2020 primaries matrix), in both
//            post-tonemap overlay and pre-tonemap diegetic emission modes.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per fragment (64-byte uniform buffer + 1 sampled UI surface).
// PROGPU_ACO_PROFILE: fp16_color_math=true, scalarize_uniforms=true, wave64_vgpr_budget=24

struct HdrCompositeUniforms {
    // x: color_space (0 = SDR sRGB, 1 = scRGB FP16, 2 = HDR10 PQ BT.2020)
    // y: composite_mode (0 = post-tonemap overlay, 1 = pre-tonemap diegetic)
    // z: paper_white_nits (clamped [80.0, 1000.0])
    // w: max_luminance_nits (clamped [80.0, 10000.0])
    params0: vec4<f32>,
    // x: sdr_white_scale (paper_white_nits / 80.0 when override == 0)
    // y: min_luminance_nits
    // z: flags
    // w: reserved
    params1: vec4<f32>,
};

@group(0) @binding(0) var<uniform> hdr: HdrCompositeUniforms;
@group(0) @binding(1) var uiSampler: sampler;
@group(0) @binding(2) var uiTexture: texture_2d<f32>;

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

fn srgb_channel_to_linear(c: f32) -> f32 {
    let clamped = max(c, 0.0);
    let low = clamped / 12.92;
    let high = pow((clamped + 0.055) / 1.055, 2.4);
    return select(high, low, clamped <= 0.04045);
}

fn srgb_to_linear(rgb: vec3<f32>) -> vec3<f32> {
    return vec3<f32>(
        srgb_channel_to_linear(rgb.r),
        srgb_channel_to_linear(rgb.g),
        srgb_channel_to_linear(rgb.b)
    );
}

fn bt709_to_bt2020(c: vec3<f32>) -> vec3<f32> {
    let r = 0.6274039 * c.r + 0.3292830 * c.g + 0.0433131 * c.b;
    let g = 0.0690973 * c.r + 0.9195404 * c.g + 0.0113623 * c.b;
    let b = 0.0163914 * c.r + 0.0880133 * c.g + 0.8955953 * c.b;
    return max(vec3<f32>(r, g, b), vec3<f32>(0.0));
}

fn linear_to_st2084_pq(nits_rgb: vec3<f32>) -> vec3<f32> {
    let y = clamp(nits_rgb / 10000.0, vec3<f32>(0.0), vec3<f32>(1.0));
    let m1 = 0.1593017578125;
    let m2 = 78.84375;
    let c1 = 0.8359375;
    let c2 = 18.8515625;
    let c3 = 18.6875;
    let ym1 = pow(y, vec3<f32>(m1));
    let num = vec3<f32>(c1) + c2 * ym1;
    let den = vec3<f32>(1.0) + c3 * ym1;
    return pow(num / den, vec3<f32>(m2));
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let sample = textureSample(uiTexture, uiSampler, in.uv);
    let alpha = clamp(sample.a, 0.0, 1.0);
    let safe_alpha = max(alpha, 0.00001);
    let straight_srgb = select(vec3<f32>(0.0), sample.rgb / safe_alpha, alpha > 0.00001);
    let color_space = u32(hdr.params0.x + 0.5);
    let composite_mode = u32(hdr.params0.y + 0.5);
    let paper_white = clamp(hdr.params0.z, 80.0, 1000.0);
    let max_nits = clamp(hdr.params0.w, 80.0, 10000.0);
    let white_scale = select(paper_white / 80.0, hdr.params1.x, hdr.params1.x > 0.0);

    let linear709 = srgb_to_linear(straight_srgb);

    if (color_space == 1u) {
        // scRGB RGBA16_FLOAT: 1.0 = 80 nits; post-tonemap scales by paper_white / 80.0;
        // pre-tonemap diegetic leaves linear reflectance normalized for the engine tonemapper.
        let scale = select(white_scale, 1.0, composite_mode == 1u);
        let max_scrgb = max_nits / 80.0;
        let scrgb = min(linear709 * scale, vec3<f32>(max_scrgb));
        return vec4<f32>(scrgb * alpha, alpha);
    }

    if (color_space == 2u) {
        // HDR10 ST.2084 PQ BT.2020 (RGB10A2_UNORM)
        let nits_scale = select(paper_white, 80.0, composite_mode == 1u);
        let bt2020_nits = min(bt709_to_bt2020(linear709) * nits_scale, vec3<f32>(max_nits));
        let pq = linear_to_st2084_pq(bt2020_nits);
        return vec4<f32>(pq * alpha, alpha);
    }

    // SDR sRGB pass-through (premultiplied)
    return vec4<f32>(sample.rgb, alpha);
}
