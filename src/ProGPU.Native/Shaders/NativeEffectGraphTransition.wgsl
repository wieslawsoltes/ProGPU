// Algorithm: Animated shader transition pass supporting Dissolve, Mask, directional Wipe, and BlurCrossFade modes with zero pipeline recompilation as progress animates in [0, 1].
// Time complexity: O(1) per fragment (2-3 texture fetches for Dissolve/Mask/Wipe; 9-tap directional crossfade for BlurCrossFade).
// Space complexity: O(1) per fragment (32-byte uniform block + from/to/mask input textures).

struct TransitionUniforms {
    // x: kind (0 = Dissolve, 1 = Mask, 2 = Wipe, 3 = BlurCrossFade)
    // y: progress in [0.0, 1.0]
    // z: smoothness / feather in [0.001, 0.5]
    // w: wipe angle in radians
    params0: vec4<f32>,
    // x: blur_strength in pixels (for BlurCrossFade)
    // y: stochastic_dissolve (0 = smooth crossfade, 1 = hash dissolve)
    // zw: viewport dimensions (width, height)
    params1: vec4<f32>,
};

@group(0) @binding(0) var<uniform> u_pass: TransitionUniforms;
@group(0) @binding(1) var u_sampler: sampler;
@group(0) @binding(2) var u_input0: texture_2d<f32>;
@group(0) @binding(3) var u_input1: texture_2d<f32>;
@group(0) @binding(4) var u_input2: texture_2d<f32>;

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

fn clamp_uv(uv: vec2<f32>) -> vec2<f32> {
    return clamp(uv, vec2<f32>(0.0), vec2<f32>(1.0));
}

fn sample_blurred_from(uv: vec2<f32>, radius_uv: vec2<f32>) -> vec4<f32> {
    var acc = textureSampleLevel(u_input0, u_sampler, clamp_uv(uv), 0.0) * 0.25;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(radius_uv.x, 0.0)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv - vec2<f32>(radius_uv.x, 0.0)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(0.0, radius_uv.y)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv - vec2<f32>(0.0, radius_uv.y)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + radius_uv * 0.7071), 0.0) * 0.0625;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv - radius_uv * 0.7071), 0.0) * 0.0625;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(radius_uv.x, -radius_uv.y) * 0.7071), 0.0) * 0.0625;
    acc += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(-radius_uv.x, radius_uv.y) * 0.7071), 0.0) * 0.0625;
    return acc;
}

fn sample_blurred_to(uv: vec2<f32>, radius_uv: vec2<f32>) -> vec4<f32> {
    var acc = textureSampleLevel(u_input1, u_sampler, clamp_uv(uv), 0.0) * 0.25;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv + vec2<f32>(radius_uv.x, 0.0)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv - vec2<f32>(radius_uv.x, 0.0)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv + vec2<f32>(0.0, radius_uv.y)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv - vec2<f32>(0.0, radius_uv.y)), 0.0) * 0.125;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv + radius_uv * 0.7071), 0.0) * 0.0625;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv - radius_uv * 0.7071), 0.0) * 0.0625;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv + vec2<f32>(radius_uv.x, -radius_uv.y) * 0.7071), 0.0) * 0.0625;
    acc += textureSampleLevel(u_input1, u_sampler, clamp_uv(uv + vec2<f32>(-radius_uv.x, radius_uv.y) * 0.7071), 0.0) * 0.0625;
    return acc;
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let kind = u32(clamp(u_pass.params0.x + 0.5, 0.0, 3.0));
    let progress = clamp(u_pass.params0.y, 0.0, 1.0);
    let smooth_w = clamp(u_pass.params0.z, 0.001, 0.5);
    let uv = clamp_uv(in.uv);

    if (kind == 3u) {
        // BlurCrossFade: blur envelope peaks at progress = 0.5.
        let dims = max(select(vec2<f32>(textureDimensions(u_input0)), u_pass.params1.zw, u_pass.params1.z > 0.0 && u_pass.params1.w > 0.0), vec2<f32>(1.0));
        let envelope = sin(progress * 3.14159265);
        let blur_px = max(u_pass.params1.x, 4.0) * envelope;
        let radius_uv = vec2<f32>(blur_px) / dims;
        let from_c = sample_blurred_from(uv, radius_uv);
        let to_c = sample_blurred_to(uv, radius_uv);
        return mix(from_c, to_c, progress);
    }

    let from_c = textureSampleLevel(u_input0, u_sampler, uv, 0.0);
    let to_c = textureSampleLevel(u_input1, u_sampler, uv, 0.0);

    if (kind == 1u) {
        // Mask transition using luma of u_input2 with feathered threshold.
        let mask_sample = textureSampleLevel(u_input2, u_sampler, uv, 0.0);
        let mask_luma = dot(mask_sample.rgb, vec3<f32>(0.299, 0.587, 0.114));
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, mask_luma);
        return mix(from_c, to_c, t);
    }

    if (kind == 2u) {
        // Directional wipe along u_pass.params0.w radians.
        let dir = vec2<f32>(cos(u_pass.params0.w), sin(u_pass.params0.w));
        let proj = dot(uv - vec2<f32>(0.5), dir) + 0.5;
        let edge = progress * (1.0 + 2.0 * smooth_w) - smooth_w;
        let t = 1.0 - smoothstep(edge - smooth_w, edge + smooth_w, proj);
        return mix(from_c, to_c, t);
    }

    // Dissolve (smooth crossfade or per-pixel stochastic dissolve).
    if (u_pass.params1.y > 0.5) {
        let h = fract(sin(dot(floor(in.position.xy), vec2<f32>(12.9898, 78.233))) * 43758.5453);
        let t = select(0.0, 1.0, h < progress);
        return mix(from_c, to_c, t);
    }
    return mix(from_c, to_c, progress);
}
