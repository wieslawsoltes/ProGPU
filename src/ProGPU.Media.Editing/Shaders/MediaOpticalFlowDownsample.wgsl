// Algorithm: Extract Rec.709 luma and normalized spatial gradients at level 0 and construct 2x downsampled feature pyramid levels for coarse-to-fine optical flow estimation.
// Time complexity: O(1) per output texel (4 source loads per pixel), O(P) per pyramid level.
// Space complexity: O(1) shader-private storage with one input texture and one RGBA16F storage output per level.

@group(0) @binding(0) var inputTex: texture_2d<f32>;
@group(0) @binding(1) var outputTex: texture_storage_2d<rgba16float, write>;

fn load_luma_clamped(coord: vec2<i32>, dims: vec2<i32>) -> f32 {
    let c = clamp(coord, vec2<i32>(0), dims - vec2<i32>(1));
    let rgb = textureLoad(inputTex, c, 0).rgb;
    return dot(rgb, vec3<f32>(0.2126, 0.7152, 0.0722));
}

@compute @workgroup_size(16, 16)
fn cs_luma_level0(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let dims = vec2<i32>(textureDimensions(inputTex));
    let p = vec2<i32>(id.xy);
    let center = load_luma_clamped(p, dims);
    let left = load_luma_clamped(p + vec2<i32>(-1, 0), dims);
    let right = load_luma_clamped(p + vec2<i32>(1, 0), dims);
    let up = load_luma_clamped(p + vec2<i32>(0, -1), dims);
    let down = load_luma_clamped(p + vec2<i32>(0, 1), dims);
    let gradX = (right - left) * 0.5;
    let gradY = (down - up) * 0.5;
    textureStore(outputTex, p, vec4<f32>(center, gradX, gradY, 1.0));
}

@compute @workgroup_size(16, 16)
fn cs_downsample(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let inDims = vec2<i32>(textureDimensions(inputTex));
    let base = vec2<i32>(id.xy) * 2;
    let maxCoord = inDims - vec2<i32>(1);

    let s00 = textureLoad(inputTex, clamp(base, vec2<i32>(0), maxCoord), 0);
    let s10 = textureLoad(inputTex, clamp(base + vec2<i32>(1, 0), vec2<i32>(0), maxCoord), 0);
    let s01 = textureLoad(inputTex, clamp(base + vec2<i32>(0, 1), vec2<i32>(0), maxCoord), 0);
    let s11 = textureLoad(inputTex, clamp(base + vec2<i32>(1, 1), vec2<i32>(0), maxCoord), 0);

    let avgLuma = (s00.x + s10.x + s01.x + s11.x) * 0.25;
    let gradX = ((s10.x + s11.x) - (s00.x + s01.x)) * 0.5;
    let gradY = ((s01.x + s11.x) - (s00.x + s10.x)) * 0.5;
    textureStore(outputTex, vec2<i32>(id.xy), vec4<f32>(avgLuma, gradX, gradY, 1.0));
}
