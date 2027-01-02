// Algorithm: Edge-preserving bilateral filter over a bidirectional RGBA16F optical-flow field guided by source and target frame luma to suppress noise without bleeding across motion boundaries.
// Time complexity: O(P * K^2) for P pixels and bounded kernel radius K <= 3.
// Space complexity: O(1) shader-private storage plus three sampled 2D textures and one RGBA16F storage output texture.

struct OpticalFlowSmoothParams {
    // x = kernelRadius (1..3), y = reserved, z = reserved, w = reserved
    config: vec4<u32>,
    // x = spatialSigma, y = rangeSigma, z = flowSigma, w = reserved
    sigmas: vec4<f32>,
};

@group(0) @binding(0) var inputFlow: texture_2d<f32>;
@group(0) @binding(1) var prevGuide: texture_2d<f32>;
@group(0) @binding(2) var nextGuide: texture_2d<f32>;
@group(0) @binding(3) var outputFlow: texture_storage_2d<rgba16float, write>;
@group(0) @binding(4) var<uniform> params: OpticalFlowSmoothParams;

fn load_guide_luma(tex: texture_2d<f32>, coord: vec2<i32>, dims: vec2<i32>) -> f32 {
    let c = clamp(coord, vec2<i32>(0), dims - vec2<i32>(1));
    let rgb = textureLoad(tex, c, 0).rgb;
    return dot(rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
}

@compute @workgroup_size(16, 16)
fn cs_main(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputFlow);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let dims = vec2<i32>(outSize);
    let p = vec2<i32>(id.xy);
    let radius = i32(clamp(params.config.x, 1u, 3u));
    let spatialDenom = max(2.0 * params.sigmas.x * params.sigmas.x, 1e-4);
    let rangeDenom = max(2.0 * params.sigmas.y * params.sigmas.y, 1e-4);
    let flowDenom = max(2.0 * params.sigmas.z * params.sigmas.z, 1e-4);

    let centerFlow = textureLoad(inputFlow, p, 0);
    let centerPrevLuma = load_guide_luma(prevGuide, p, dims);
    let centerNextLuma = load_guide_luma(nextGuide, p, dims);

    var sumFwd = vec2<f32>(0.0);
    var sumBwd = vec2<f32>(0.0);
    var weightFwd = 0.0;
    var weightBwd = 0.0;

    for (var dy = -radius; dy <= radius; dy = dy + 1) {
        for (var dx = -radius; dx <= radius; dx = dx + 1) {
            let q = clamp(p + vec2<i32>(dx, dy), vec2<i32>(0), dims - vec2<i32>(1));
            let sampleFlow = textureLoad(inputFlow, q, 0);
            let spatialDist2 = f32(dx * dx + dy * dy);
            let wSpatial = exp(-spatialDist2 / spatialDenom);

            let dPrev = load_guide_luma(prevGuide, q, dims) - centerPrevLuma;
            let dFlowFwd = sampleFlow.xy - centerFlow.xy;
            let wF = wSpatial * exp(-(dPrev * dPrev) / rangeDenom - dot(dFlowFwd, dFlowFwd) / flowDenom);
            sumFwd = sumFwd + sampleFlow.xy * wF;
            weightFwd = weightFwd + wF;

            let dNext = load_guide_luma(nextGuide, q, dims) - centerNextLuma;
            let dFlowBwd = sampleFlow.zw - centerFlow.zw;
            let wB = wSpatial * exp(-(dNext * dNext) / rangeDenom - dot(dFlowBwd, dFlowBwd) / flowDenom);
            sumBwd = sumBwd + sampleFlow.zw * wB;
            weightBwd = weightBwd + wB;
        }
    }

    let finalFwd = select(centerFlow.xy, sumFwd / weightFwd, weightFwd > 1e-5);
    let finalBwd = select(centerFlow.zw, sumBwd / weightBwd, weightBwd > 1e-5);
    textureStore(outputFlow, p, vec4<f32>(finalFwd, finalBwd));
}
