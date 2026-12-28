// Algorithm: Accessibility color-vision deficiency (Protanopia, Deuteranopia, Tritanopia,
//            Achromatopsia) full-screen post-process shader using Vienot/Brettel LMS matrices
//            with continuous severity in [0, 1], supporting both live Simulation preview and
//            Daltonization error-redistribution correction while preserving alpha.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per fragment (16-byte uniform buffer + 1 sampled UI surface).
// PROGPU_ACO_PROFILE: fp16_color_math=true, scalarize_uniforms=true, wave64_vgpr_budget=24

struct ColorVisionUniforms {
    // x: mode (0 = none, 1 = protanopia, 2 = deuteranopia, 3 = tritanopia, 4 = achromatopsia)
    // y: simulate (0 = Daltonize correction, 1 = CVD simulation preview)
    // z: severity in [0.0, 1.0]
    // w: reserved
    params: vec4<f32>,
};

@group(0) @binding(0) var<uniform> cvd: ColorVisionUniforms;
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

fn simulate_cvd(rgb: vec3<f32>, mode: u32) -> vec3<f32> {
    let protan = vec3<f32>(
        0.152286 * rgb.r + 1.052583 * rgb.g - 0.204868 * rgb.b,
        0.114503 * rgb.r + 0.786281 * rgb.g + 0.099216 * rgb.b,
        -0.003882 * rgb.r - 0.048116 * rgb.g + 1.051998 * rgb.b
    );
    let deutan = vec3<f32>(
        0.367322 * rgb.r + 0.860646 * rgb.g - 0.227968 * rgb.b,
        0.280085 * rgb.r + 0.672501 * rgb.g + 0.047413 * rgb.b,
        -0.011820 * rgb.r + 0.042940 * rgb.g + 0.968881 * rgb.b
    );
    let tritan = vec3<f32>(
        1.255528 * rgb.r - 0.076749 * rgb.g - 0.178779 * rgb.b,
        -0.078411 * rgb.r + 0.930809 * rgb.g + 0.147602 * rgb.b,
        0.004733 * rgb.r + 0.691367 * rgb.g + 0.303900 * rgb.b
    );
    let luma = 0.2126 * rgb.r + 0.7152 * rgb.g + 0.0722 * rgb.b;
    let achrom = vec3<f32>(luma, luma, luma);

    let m1 = select(rgb, protan, mode == 1u);
    let m2 = select(m1, deutan, mode == 2u);
    let m3 = select(m2, tritan, mode == 3u);
    return clamp(select(m3, achrom, mode == 4u), vec3<f32>(0.0), vec3<f32>(1.0));
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let sample = textureSample(uiTexture, uiSampler, in.uv);
    let alpha = clamp(sample.a, 0.0, 1.0);
    let mode = u32(cvd.params.x + 0.5);
    let simulate = u32(cvd.params.y + 0.5);
    let severity = clamp(cvd.params.z, 0.0, 1.0);

    if (mode == 0u || severity <= 0.00001 || alpha <= 0.00001) {
        return vec4<f32>(sample.rgb, alpha);
    }

    let straight = clamp(sample.rgb / alpha, vec3<f32>(0.0), vec3<f32>(1.0));
    let simulated = simulate_cvd(straight, mode);

    // Daltonization: shift lost chroma error onto visible opponent channels.
    let err = straight - simulated;
    let dalton_shift = vec3<f32>(
        0.0,
        0.7 * err.r + err.g,
        0.7 * err.r + err.b
    );
    let corrected = clamp(straight + dalton_shift, vec3<f32>(0.0), vec3<f32>(1.0));
    let adjusted = select(corrected, simulated, simulate == 1u);
    let blended = mix(straight, adjusted, severity);
    return vec4<f32>(blended * alpha, alpha);
}
