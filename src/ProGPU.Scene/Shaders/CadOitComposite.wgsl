// Algorithm: Resolve Weighted Blended Order-Independent Transparency (McGuire & Bavoil 2013) accumulation and revealage targets onto the opaque color framebuffer via a fullscreen triangle pass supporting both single-sample and 4x MSAA targets.
// Time complexity: O(W * H * S) where S is the target sample count (1 or 4), O(1) operations per sample.
// Space complexity: O(1) private storage per fragment; reads two offscreen OIT targets in-place.

@group(0) @binding(0) var oitAccumTex: texture_2d<f32>;
@group(0) @binding(1) var oitRevealTex: texture_2d<f32>;
@group(0) @binding(2) var oitAccumTexMsaa: texture_multisampled_2d<f32>;
@group(0) @binding(3) var oitRevealTexMsaa: texture_multisampled_2d<f32>;

struct FullscreenOutput {
    @builtin(position) position: vec4<f32>,
};

@vertex
fn vs_oit_fullscreen(@builtin(vertex_index) vertexIndex: u32) -> FullscreenOutput {
    var pos = vec2<f32>(-1.0, -1.0);
    if (vertexIndex == 1u) {
        pos = vec2<f32>(3.0, -1.0);
    } else if (vertexIndex == 2u) {
        pos = vec2<f32>(-1.0, 3.0);
    }
    var output: FullscreenOutput;
    output.position = vec4<f32>(pos, 0.0, 1.0);
    return output;
}

fn resolveOitSample(accum: vec4<f32>, revealage: f32) -> vec4<f32> {
    if (revealage >= 0.9999 || accum.a <= 1e-5) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }
    let avgColor = accum.rgb / max(accum.a, 1e-5);
    let outAlpha = clamp(1.0 - revealage, 0.0, 1.0);
    return vec4<f32>(avgColor, outAlpha);
}

@fragment
fn fs_oit_composite(input: FullscreenOutput) -> @location(0) vec4<f32> {
    let coord = vec2<i32>(floor(input.position.xy));
    let accum = textureLoad(oitAccumTex, coord, 0);
    let revealage = textureLoad(oitRevealTex, coord, 0).r;
    if (revealage >= 0.9999) {
        discard;
    }
    return resolveOitSample(accum, revealage);
}

@fragment
fn fs_oit_composite_msaa(input: FullscreenOutput) -> @location(0) vec4<f32> {
    let coord = vec2<i32>(floor(input.position.xy));
    var premulSum = vec3<f32>(0.0);
    var alphaSum = 0.0;
    for (var s = 0; s < 4; s++) {
        let accum = textureLoad(oitAccumTexMsaa, coord, s);
        let revealage = textureLoad(oitRevealTexMsaa, coord, s).r;
        let resolved = resolveOitSample(accum, revealage);
        premulSum += resolved.rgb * resolved.a;
        alphaSum += resolved.a;
    }
    let avgAlpha = alphaSum * 0.25;
    if (avgAlpha <= 0.0005) {
        discard;
    }
    return vec4<f32>(premulSum / max(alphaSum, 1e-5), avgAlpha);
}
