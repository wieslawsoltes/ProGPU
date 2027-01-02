// Algorithm: Build a conservative maximum-depth Hierarchical-Z (Hi-Z) mipmap pyramid on the GPU from either a single-sample or 4x MSAA depth attachment using parallel compute dispatches.
// Time complexity: O(W * H) total work across all pyramid levels (geometric series sum <= 4/3 * W * H texels).
// Space complexity: O(W * H) single-channel R32Float pyramid storage and O(1) private registers per thread.

struct HiZLevelParams {
    srcSize: vec2<u32>,
    dstSize: vec2<u32>,
    sampleCount: u32,
    pad0: u32,
    pad1: u32,
    pad2: u32,
};

@group(0) @binding(0) var<uniform> levelParams: HiZLevelParams;
@group(0) @binding(1) var dstHiZMip: texture_storage_2d<r32float, write>;
@group(1) @binding(0) var srcDepth2D: texture_depth_2d;
@group(1) @binding(1) var srcDepthMsaa: texture_depth_multisampled_2d;
@group(1) @binding(2) var srcHiZMip: texture_2d<f32>;

fn clampCoord(coord: vec2<i32>, size: vec2<u32>) -> vec2<i32> {
    let maxCoord = max(vec2<i32>(size) - vec2<i32>(1), vec2<i32>(0));
    return clamp(coord, vec2<i32>(0), maxCoord);
}

@compute @workgroup_size(8, 8, 1)
fn cs_hiz_copy_depth(@builtin(global_invocation_id) gid: vec3<u32>) {
    if (gid.x >= levelParams.dstSize.x || gid.y >= levelParams.dstSize.y) {
        return;
    }
    let dst = vec2<i32>(gid.xy);
    let srcSize = levelParams.srcSize;
    let dstSize = levelParams.dstSize;
    // Map destination texel conservatively over source depth texels.
    let x0 = i32((gid.x * srcSize.x) / max(dstSize.x, 1u));
    let y0 = i32((gid.y * srcSize.y) / max(dstSize.y, 1u));
    let x1 = max(x0, i32((((gid.x + 1u) * srcSize.x) + dstSize.x - 1u) / max(dstSize.x, 1u)) - 1);
    let y1 = max(y0, i32((((gid.y + 1u) * srcSize.y) + dstSize.y - 1u) / max(dstSize.y, 1u)) - 1);

    var maxDepth = 0.0;
    let c00 = clampCoord(vec2<i32>(x0, y0), srcSize);
    let c10 = clampCoord(vec2<i32>(x1, y0), srcSize);
    let c01 = clampCoord(vec2<i32>(x0, y1), srcSize);
    let c11 = clampCoord(vec2<i32>(x1, y1), srcSize);
    maxDepth = max(maxDepth, textureLoad(srcDepth2D, c00, 0));
    maxDepth = max(maxDepth, textureLoad(srcDepth2D, c10, 0));
    maxDepth = max(maxDepth, textureLoad(srcDepth2D, c01, 0));
    maxDepth = max(maxDepth, textureLoad(srcDepth2D, c11, 0));

    textureStore(dstHiZMip, dst, vec4<f32>(maxDepth, 0.0, 0.0, 1.0));
}

@compute @workgroup_size(8, 8, 1)
fn cs_hiz_copy_depth_msaa(@builtin(global_invocation_id) gid: vec3<u32>) {
    if (gid.x >= levelParams.dstSize.x || gid.y >= levelParams.dstSize.y) {
        return;
    }
    let dst = vec2<i32>(gid.xy);
    let srcSize = levelParams.srcSize;
    let dstSize = levelParams.dstSize;
    let x0 = i32((gid.x * srcSize.x) / max(dstSize.x, 1u));
    let y0 = i32((gid.y * srcSize.y) / max(dstSize.y, 1u));
    let x1 = max(x0, i32((((gid.x + 1u) * srcSize.x) + dstSize.x - 1u) / max(dstSize.x, 1u)) - 1);
    let y1 = max(y0, i32((((gid.y + 1u) * srcSize.y) + dstSize.y - 1u) / max(dstSize.y, 1u)) - 1);

    let samples = max(levelParams.sampleCount, 1u);
    var maxDepth = 0.0;
    let c00 = clampCoord(vec2<i32>(x0, y0), srcSize);
    let c10 = clampCoord(vec2<i32>(x1, y0), srcSize);
    let c01 = clampCoord(vec2<i32>(x0, y1), srcSize);
    let c11 = clampCoord(vec2<i32>(x1, y1), srcSize);
    for (var s = 0u; s < 4u; s++) {
        if (s < samples) {
            let si = i32(s);
            maxDepth = max(maxDepth, textureLoad(srcDepthMsaa, c00, si));
            maxDepth = max(maxDepth, textureLoad(srcDepthMsaa, c10, si));
            maxDepth = max(maxDepth, textureLoad(srcDepthMsaa, c01, si));
            maxDepth = max(maxDepth, textureLoad(srcDepthMsaa, c11, si));
        }
    }

    textureStore(dstHiZMip, dst, vec4<f32>(maxDepth, 0.0, 0.0, 1.0));
}

@compute @workgroup_size(8, 8, 1)
fn cs_hiz_downsample(@builtin(global_invocation_id) gid: vec3<u32>) {
    if (gid.x >= levelParams.dstSize.x || gid.y >= levelParams.dstSize.y) {
        return;
    }
    let srcSize = levelParams.srcSize;
    let base = vec2<i32>(gid.xy * 2u);

    let d00 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(0, 0), srcSize), 0).r;
    let d10 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(1, 0), srcSize), 0).r;
    let d01 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(0, 1), srcSize), 0).r;
    let d11 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(1, 1), srcSize), 0).r;
    var maxDepth = max(max(d00, d10), max(d01, d11));

    // Conservative extra taps for odd source dimensions so no texel is dropped.
    let extraX = (srcSize.x & 1u) != 0u && gid.x + 1u == levelParams.dstSize.x;
    let extraY = (srcSize.y & 1u) != 0u && gid.y + 1u == levelParams.dstSize.y;
    if (extraX) {
        let d20 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(2, 0), srcSize), 0).r;
        let d21 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(2, 1), srcSize), 0).r;
        maxDepth = max(maxDepth, max(d20, d21));
    }
    if (extraY) {
        let d02 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(0, 2), srcSize), 0).r;
        let d12 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(1, 2), srcSize), 0).r;
        maxDepth = max(maxDepth, max(d02, d12));
    }
    if (extraX && extraY) {
        let d22 = textureLoad(srcHiZMip, clampCoord(base + vec2<i32>(2, 2), srcSize), 0).r;
        maxDepth = max(maxDepth, d22);
    }

    textureStore(dstHiZMip, vec2<i32>(gid.xy), vec4<f32>(maxDepth, 0.0, 0.0, 1.0));
}
