// Algorithm: Separable clamp-to-edge Gaussian (via normalized exponential recurrence) or Box blur compute passes over RGBA8 video frames.
// Time complexity: O(P * R) per axis for P pixels and bounded kernel radius R <= 96.
// Space complexity: O(1) shader-private storage plus one input texture, one RGBA8 storage output texture, and one 16-byte uniform block.

struct SeparableBlurParams {
    sigma: f32,
    radius: u32,
    // 0 = Gaussian, 1 = Box
    kernelType: u32,
    // 0 = Horizontal, 1 = Vertical
    axis: u32,
};

@group(0) @binding(0) var inputTex: texture_2d<f32>;
@group(0) @binding(1) var outputTex: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(2) var<uniform> params: SeparableBlurParams;

@compute @workgroup_size(16, 16)
fn cs_main(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let dims = vec2<i32>(outSize);
    let p = vec2<i32>(id.xy);
    let radius = i32(min(params.radius, 96u));
    if (radius <= 0) {
        textureStore(outputTex, p, textureLoad(inputTex, p, 0));
        return;
    }

    let stepDir = select(vec2<i32>(1, 0), vec2<i32>(0, 1), params.axis != 0u);
    let maxCoord = dims - vec2<i32>(1);

    if (params.kernelType == 1u) {
        var acc = vec4<f32>(0.0);
        let count = f32(2 * radius + 1);
        for (var offset = -radius; offset <= radius; offset = offset + 1) {
            let sampleCoord = clamp(p + stepDir * offset, vec2<i32>(0), maxCoord);
            acc = acc + textureLoad(inputTex, sampleCoord, 0);
        }
        textureStore(outputTex, p, clamp(acc / count, vec4<f32>(0.0), vec4<f32>(1.0)));
        return;
    }

    let sigma = max(params.sigma, 0.05);
    let inverseVariance = 0.5 / (sigma * sigma);
    var weight = exp(-inverseVariance);
    let ratioStep = exp(-2.0 * inverseVariance);
    var weightRatio = weight * ratioStep;

    var acc = textureLoad(inputTex, p, 0);
    var weightSum = 1.0;

    for (var offset = 1; offset <= radius; offset = offset + 1) {
        let negCoord = clamp(p - stepDir * offset, vec2<i32>(0), maxCoord);
        let posCoord = clamp(p + stepDir * offset, vec2<i32>(0), maxCoord);
        let pairSum = textureLoad(inputTex, negCoord, 0) + textureLoad(inputTex, posCoord, 0);
        acc = acc + pairSum * weight;
        weightSum = weightSum + 2.0 * weight;
        weight = weight * weightRatio;
        weightRatio = weightRatio * ratioStep;
    }

    textureStore(outputTex, p, clamp(acc / weightSum, vec4<f32>(0.0), vec4<f32>(1.0)));
}
