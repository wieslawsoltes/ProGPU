// Algorithm: Coarse-to-fine dense bidirectional optical-flow estimation using upsampled prior-level prediction, gradient-weighted patch matching over a bounded search window, and parabolic subpixel refinement.
// Time complexity: O(P * S^2 * R^2) per pyramid level for P level pixels, search radius S, and patch radius R (bounded constants <= 4 and <= 2).
// Space complexity: O(1) shader-private storage plus three sampled 2D textures and one RGBA16F bidirectional flow storage texture.

struct OpticalFlowEstimateParams {
    // x = searchRadius, y = patchRadius, z = useCoarsePrior (0/1), w = reserved
    config: vec4<u32>,
    // x = gradientWeight, y = regularizationWeight, z = maxDisplacement, w = reserved
    weights: vec4<f32>,
};

@group(0) @binding(0) var prevPyramid: texture_2d<f32>;
@group(0) @binding(1) var nextPyramid: texture_2d<f32>;
@group(0) @binding(2) var coarseFlow: texture_2d<f32>;
@group(0) @binding(3) var outputFlow: texture_storage_2d<rgba16float, write>;
@group(0) @binding(4) var<uniform> params: OpticalFlowEstimateParams;

fn load_feature(tex: texture_2d<f32>, coord: vec2<i32>, dims: vec2<i32>) -> vec3<f32> {
    let clamped = clamp(coord, vec2<i32>(0), dims - vec2<i32>(1));
    return textureLoad(tex, clamped, 0).xyz;
}

fn sample_coarse_flow(coord: vec2<i32>, coarseDims: vec2<i32>) -> vec4<f32> {
    let c = clamp(coord / 2, vec2<i32>(0), coarseDims - vec2<i32>(1));
    return textureLoad(coarseFlow, c, 0) * 2.0;
}

fn patch_cost_forward(
    p: vec2<i32>,
    disp: vec2<i32>,
    dims: vec2<i32>,
    patchRadius: i32,
    gradWeight: f32) -> f32 {
    var cost = 0.0;
    for (var dy = -patchRadius; dy <= patchRadius; dy = dy + 1) {
        for (var dx = -patchRadius; dx <= patchRadius; dx = dx + 1) {
            let offset = vec2<i32>(dx, dy);
            let f0 = load_feature(prevPyramid, p + offset, dims);
            let f1 = load_feature(nextPyramid, p + offset + disp, dims);
            let diff = abs(f0 - f1);
            cost = cost + diff.x + gradWeight * (diff.y + diff.z);
        }
    }
    return cost;
}

fn patch_cost_backward(
    p: vec2<i32>,
    disp: vec2<i32>,
    dims: vec2<i32>,
    patchRadius: i32,
    gradWeight: f32) -> f32 {
    var cost = 0.0;
    for (var dy = -patchRadius; dy <= patchRadius; dy = dy + 1) {
        for (var dx = -patchRadius; dx <= patchRadius; dx = dx + 1) {
            let offset = vec2<i32>(dx, dy);
            let f1 = load_feature(nextPyramid, p + offset, dims);
            let f0 = load_feature(prevPyramid, p + offset + disp, dims);
            let diff = abs(f1 - f0);
            cost = cost + diff.x + gradWeight * (diff.y + diff.z);
        }
    }
    return cost;
}

fn subpixel_parabola(cMinus: f32, cCenter: f32, cPlus: f32) -> f32 {
    let denom = cMinus - 2.0 * cCenter + cPlus;
    if (denom <= 1e-5) {
        return 0.0;
    }
    return clamp(0.5 * (cMinus - cPlus) / denom, -0.5, 0.5);
}

fn estimate_direction(
    p: vec2<i32>,
    prior: vec2<f32>,
    dims: vec2<i32>,
    searchRadius: i32,
    patchRadius: i32,
    gradWeight: f32,
    regWeight: f32,
    maxDisp: f32,
    isForward: bool) -> vec2<f32> {
    let baseDisp = vec2<i32>(round(prior));
    var bestDisp = baseDisp;
    var bestCost = 1e20;

    for (var sy = -searchRadius; sy <= searchRadius; sy = sy + 1) {
        for (var sx = -searchRadius; sx <= searchRadius; sx = sx + 1) {
            let candidate = baseDisp + vec2<i32>(sx, sy);
            let candidateF = vec2<f32>(candidate);
            if (abs(candidateF.x) > maxDisp || abs(candidateF.y) > maxDisp) {
                continue;
            }

            var dataCost: f32;
            if (isForward) {
                dataCost = patch_cost_forward(p, candidate, dims, patchRadius, gradWeight);
            } else {
                dataCost = patch_cost_backward(p, candidate, dims, patchRadius, gradWeight);
            }

            let delta = candidateF - prior;
            let totalCost = dataCost + regWeight * dot(delta, delta);
            if (totalCost < bestCost) {
                bestCost = totalCost;
                bestDisp = candidate;
            }
        }
    }

    // Parabolic subpixel refinement around best integer displacement
    var cCenter: f32;
    var cLeft: f32;
    var cRight: f32;
    var cUp: f32;
    var cDown: f32;
    if (isForward) {
        cCenter = patch_cost_forward(p, bestDisp, dims, patchRadius, gradWeight);
        cLeft = patch_cost_forward(p, bestDisp + vec2<i32>(-1, 0), dims, patchRadius, gradWeight);
        cRight = patch_cost_forward(p, bestDisp + vec2<i32>(1, 0), dims, patchRadius, gradWeight);
        cUp = patch_cost_forward(p, bestDisp + vec2<i32>(0, -1), dims, patchRadius, gradWeight);
        cDown = patch_cost_forward(p, bestDisp + vec2<i32>(0, 1), dims, patchRadius, gradWeight);
    } else {
        cCenter = patch_cost_backward(p, bestDisp, dims, patchRadius, gradWeight);
        cLeft = patch_cost_backward(p, bestDisp + vec2<i32>(-1, 0), dims, patchRadius, gradWeight);
        cRight = patch_cost_backward(p, bestDisp + vec2<i32>(1, 0), dims, patchRadius, gradWeight);
        cUp = patch_cost_backward(p, bestDisp + vec2<i32>(0, -1), dims, patchRadius, gradWeight);
        cDown = patch_cost_backward(p, bestDisp + vec2<i32>(0, 1), dims, patchRadius, gradWeight);
    }

    let subX = subpixel_parabola(cLeft, cCenter, cRight);
    let subY = subpixel_parabola(cUp, cCenter, cDown);
    return clamp(vec2<f32>(bestDisp) + vec2<f32>(subX, subY), vec2<f32>(-maxDisp), vec2<f32>(maxDisp));
}

@compute @workgroup_size(8, 8)
fn cs_main(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputFlow);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let dims = vec2<i32>(outSize);
    let p = vec2<i32>(id.xy);
    let searchRadius = i32(clamp(params.config.x, 1u, 4u));
    let patchRadius = i32(clamp(params.config.y, 1u, 2u));
    let gradWeight = params.weights.x;
    let regWeight = params.weights.y;
    let maxDisp = max(params.weights.z, 1.0);

    var prior = vec4<f32>(0.0);
    if (params.config.z != 0u) {
        let coarseDims = vec2<i32>(textureDimensions(coarseFlow));
        prior = sample_coarse_flow(p, coarseDims);
    }

    let fwd = estimate_direction(
        p,
        prior.xy,
        dims,
        searchRadius,
        patchRadius,
        gradWeight,
        regWeight,
        maxDisp,
        true);
    let bwd = estimate_direction(
        p,
        prior.zw,
        dims,
        searchRadius,
        patchRadius,
        gradWeight,
        regWeight,
        maxDisp,
        false);

    textureStore(outputFlow, p, vec4<f32>(fwd, bwd));
}
