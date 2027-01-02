// Algorithm: Dual-Kawase blur pyramid pass supporting both 5-tap downsample and 8-tap tent upsample via filterable bilinear sampling.
// Time complexity: O(1) per fragment (5 texture fetches for downsample, 8 texture fetches for upsample).
// Space complexity: O(1) per fragment (32-byte uniform block + 1 sampled input texture).

struct DualKawaseUniforms {
    // xy: inverse source dimensions (1.0 / src_width, 1.0 / src_height)
    // z: pass mode (0.0 = downsample, 1.0 = upsample)
    // w: filter radius / offset scale
    params0: vec4<f32>,
    // xy: target dimensions (dst_width, dst_height)
    // zw: reserved
    params1: vec4<f32>,
};

@group(0) @binding(0) var<uniform> u_pass: DualKawaseUniforms;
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

fn clamp_uv(uv: vec2<f32>) -> vec2<f32> {
    return clamp(uv, vec2<f32>(0.0), vec2<f32>(1.0));
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let dims = max(vec2<f32>(textureDimensions(u_input0)), vec2<f32>(1.0));
    let auto_texel = vec2<f32>(1.0) / dims;
    let texel = select(auto_texel, u_pass.params0.xy, u_pass.params0.x > 0.0 && u_pass.params0.y > 0.0);
    let offset = max(u_pass.params0.w, 0.5);
    let halfpixel = texel * offset;
    let uv = in.uv;

    if (u_pass.params0.z < 0.5) {
        // 5-tap Dual-Kawase downsample (center weight 4, 4 diagonal half-pixel taps weight 1).
        var sum = textureSampleLevel(u_input0, u_sampler, clamp_uv(uv), 0.0) * 4.0;
        sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv - halfpixel), 0.0);
        sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + halfpixel), 0.0);
        sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(halfpixel.x, -halfpixel.y)), 0.0);
        sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(-halfpixel.x, halfpixel.y)), 0.0);
        return sum * 0.125;
    }

    // 8-tap Dual-Kawase tent upsample (4 cardinal weight 1, 4 diagonal weight 2).
    var sum = textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(-halfpixel.x * 2.0, 0.0)), 0.0);
    sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(-halfpixel.x, halfpixel.y)), 0.0) * 2.0;
    sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(0.0, halfpixel.y * 2.0)), 0.0);
    sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(halfpixel.x, halfpixel.y)), 0.0) * 2.0;
    sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(halfpixel.x * 2.0, 0.0)), 0.0);
    sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(halfpixel.x, -halfpixel.y)), 0.0) * 2.0;
    sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(0.0, -halfpixel.y * 2.0)), 0.0);
    sum += textureSampleLevel(u_input0, u_sampler, clamp_uv(uv + vec2<f32>(-halfpixel.x, -halfpixel.y)), 0.0) * 2.0;
    return sum / 12.0;
}
