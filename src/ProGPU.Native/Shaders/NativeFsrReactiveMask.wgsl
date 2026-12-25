// Algorithm: Generates an R8_UNORM temporal reactive mask from the composited UI overlay
//            alpha channel for AMD FSR 4.1.2 / FSR 4.1.2 Lite and Frame Generation so
//            moving HUD elements never ghost or smear behind upscaled 3D gameplay.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per fragment (16-byte uniform buffer + 1 sampled UI surface).
// PROGPU_ACO_PROFILE: fp16_color_math=true, scalarize_uniforms=true, wave64_vgpr_budget=16

struct FsrReactiveUniforms {
    // x: reactive_mask_strength in [0.0, 1.0]
    // y: alpha_threshold in [0.0, 1.0]
    // z: mode (0 = off, 1 = FSR 4.1.2, 2 = FSR 4.1.2 Lite, 3 = Frame-Gen HUD-less)
    // w: reserved
    params: vec4<f32>,
};

@group(0) @binding(0) var<uniform> fsr: FsrReactiveUniforms;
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

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let sample = textureSample(uiTexture, uiSampler, in.uv);
    let alpha = clamp(sample.a, 0.0, 1.0);
    let strength = clamp(fsr.params.x, 0.0, 1.0);
    let threshold = clamp(fsr.params.y, 0.0, 1.0);
    let reactive = select(0.0, clamp(alpha * strength, 0.0, 1.0), alpha >= threshold);
    return vec4<f32>(reactive, reactive, reactive, 1.0);
}
