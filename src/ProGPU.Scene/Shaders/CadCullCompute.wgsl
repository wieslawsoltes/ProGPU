// Algorithm: Perform GPU-driven indirect draw reset, analytic section-plane whole-bounds culling, 6-plane world-space frustum culling, conservative Hi-Z depth pyramid occlusion culling, and atomic DrawIndexedIndirect/DrawIndirect instance compaction.
// Time complexity: O(N + B) parallel compute work for N instances and B mesh draw batches, O(1) bounded work per invocation (<= 8 section planes, 6 frustum planes, 8 projected AABB corners, 4 Hi-Z texel loads).
// Space complexity: O(N + B) read/write storage buffers for instances, compacted visible IDs, indirect draw commands, and 32-byte atomic culling statistics; O(1) private registers per thread.

struct CadClippingPlane {
    planeEquation: vec4<f32>,
    capColor: vec4<f32>,
    hatchParams: vec4<f32>,
};

struct CadViewportUniforms {
    projection: mat4x4<f32>,
    view: mat4x4<f32>,
    viewProjection: mat4x4<f32>,
    inverseViewProjection: mat4x4<f32>,
    cameraPositionNear: vec4<f32>,
    cameraForwardFar: vec4<f32>,
    viewportParams: vec4<f32>,
    hizParams: vec4<f32>,
    cullParams: vec4<u32>,
    renderParams: vec4<u32>,
    ambientAndEnv: vec4<f32>,
    groundAndExposure: vec4<f32>,
    wireframeColor: vec4<f32>,
    wireframeParams: vec4<f32>,
    edgeVisibleColor: vec4<f32>,
    edgeOccludedColor: vec4<f32>,
    edgeOptions0: vec4<f32>,
    edgeOptions1: vec4<f32>,
    scientificParams: vec4<f32>,
    draftPullDirection: vec4<f32>,
    frustumPlanes: array<vec4<f32>, 6>,
    clipPlanes: array<CadClippingPlane, 8>,
    sectionCapParams: vec4<f32>,
    sectionCapOrigin: vec4<f32>,
};

struct CadMeshBatch {
    firstIndex: u32,
    indexCount: u32,
    baseVertex: i32,
    edgeOffset: u32,
    edgeCount: u32,
    firstVisibleSlot: u32,
    instanceCapacity: u32,
    flags: u32,
    localBoundsMin: vec4<f32>,
    localBoundsMax: vec4<f32>,
};

struct CadInstance {
    modelTransform: mat4x4<f32>,
    normalTransform: mat4x4<f32>,
    worldBoundsCenterRadius: vec4<f32>,
    worldBoundsExtent: vec4<f32>,
    tintColor: vec4<f32>,
    highlightColor: vec4<f32>,
    meshBatchIndex: u32,
    materialIndex: u32,
    flags: u32,
    objectId: u32,
    clipPlaneMask: u32,
    scalarMin: f32,
    scalarMax: f32,
    highlightIntensity: f32,
};

struct CadDrawIndexedIndirect {
    indexCount: u32,
    instanceCount: atomic<u32>,
    firstIndex: u32,
    baseVertex: i32,
    firstInstance: u32,
};

struct CadDrawIndirect {
    vertexCount: u32,
    instanceCount: atomic<u32>,
    firstVertex: u32,
    firstInstance: u32,
};

struct CadCullStats {
    totalInstances: atomic<u32>,
    frustumCulled: atomic<u32>,
    occlusionCulled: atomic<u32>,
    sectionCulled: atomic<u32>,
    hiddenCulled: atomic<u32>,
    visibleOpaque: atomic<u32>,
    visibleTransparent: atomic<u32>,
    visibleEdgeInstances: atomic<u32>,
};

@group(0) @binding(0) var<uniform> uniforms: CadViewportUniforms;
@group(0) @binding(1) var<storage, read> instances: array<CadInstance>;
@group(0) @binding(2) var<storage, read> meshBatches: array<CadMeshBatch>;
@group(0) @binding(3) var<storage, read_write> indexedIndirectDraws: array<CadDrawIndexedIndirect>;
@group(0) @binding(4) var<storage, read_write> wireframeIndirectDraws: array<CadDrawIndirect>;
@group(0) @binding(5) var<storage, read_write> edgeIndirectDraws: array<CadDrawIndirect>;
@group(0) @binding(6) var<storage, read_write> visibleInstanceIds: array<u32>;
@group(0) @binding(7) var<storage, read_write> cullStats: CadCullStats;
@group(0) @binding(8) var hizTexture: texture_2d<f32>;

const INSTANCE_FLAG_VISIBLE: u32 = 1u;
const INSTANCE_FLAG_CLIP_EXEMPT: u32 = 16u;
const INSTANCE_FLAG_TRANSPARENT_OIT: u32 = 32u;
const INSTANCE_FLAG_OCCLUDER: u32 = 64u;
const CULL_FLAG_FRUSTUM: u32 = 1u;
const CULL_FLAG_OCCLUSION: u32 = 2u;
const CULL_FLAG_SECTION: u32 = 4u;
const CULL_FLAG_OCCLUDERS_ONLY: u32 = 8u;

@compute @workgroup_size(64, 1, 1)
fn cs_reset_indirect(@builtin(global_invocation_id) gid: vec3<u32>) {
    let idx = gid.x;
    if (idx == 0u) {
        atomicStore(&cullStats.totalInstances, uniforms.cullParams.x);
        atomicStore(&cullStats.frustumCulled, 0u);
        atomicStore(&cullStats.occlusionCulled, 0u);
        atomicStore(&cullStats.sectionCulled, 0u);
        atomicStore(&cullStats.hiddenCulled, 0u);
        atomicStore(&cullStats.visibleOpaque, 0u);
        atomicStore(&cullStats.visibleTransparent, 0u);
        atomicStore(&cullStats.visibleEdgeInstances, 0u);
    }

    let batchCount = uniforms.cullParams.y;
    if (idx >= batchCount) {
        return;
    }

    let batch = meshBatches[idx];
    indexedIndirectDraws[idx].indexCount = batch.indexCount;
    atomicStore(&indexedIndirectDraws[idx].instanceCount, 0u);
    indexedIndirectDraws[idx].firstIndex = batch.firstIndex;
    indexedIndirectDraws[idx].baseVertex = batch.baseVertex;
    indexedIndirectDraws[idx].firstInstance = 0u;

    wireframeIndirectDraws[idx].vertexCount = batch.indexCount;
    atomicStore(&wireframeIndirectDraws[idx].instanceCount, 0u);
    wireframeIndirectDraws[idx].firstVertex = 0u;
    wireframeIndirectDraws[idx].firstInstance = 0u;

    let vertsPerEdge = select(6u, 18u, uniforms.edgeOptions1.z > 0.0);
    edgeIndirectDraws[idx].vertexCount = batch.edgeCount * vertsPerEdge;
    atomicStore(&edgeIndirectDraws[idx].instanceCount, 0u);
    edgeIndirectDraws[idx].firstVertex = 0u;
    edgeIndirectDraws[idx].firstInstance = 0u;
}

fn isOutsideAabbPlane(center: vec3<f32>, extent: vec3<f32>, plane: vec4<f32>) -> bool {
    // Exact p-vertex signed distance test: max_x dot(n, x) + d < 0 means completely outside.
    let projectedRadius = dot(extent, abs(plane.xyz));
    let signedDistance = dot(plane.xyz, center) + plane.w;
    return (signedDistance + projectedRadius) < 0.0;
}

fn isSectionCulled(inst: CadInstance) -> bool {
    if ((inst.flags & INSTANCE_FLAG_CLIP_EXEMPT) != 0u) {
        return false;
    }
    let planeCount = min(uniforms.cullParams.w, 8u);
    if (planeCount == 0u || inst.clipPlaneMask == 0u) {
        return false;
    }
    let center = inst.worldBoundsCenterRadius.xyz;
    let extent = inst.worldBoundsExtent.xyz;
    for (var i = 0u; i < 8u; i++) {
        if (i >= planeCount) {
            break;
        }
        if ((inst.clipPlaneMask & (1u << i)) == 0u) {
            continue;
        }
        let plane = uniforms.clipPlanes[i];
        let planeFlags = u32(plane.hatchParams.w + 0.5);
        if ((planeFlags & 1u) == 0u) {
            continue;
        }
        var eq = plane.planeEquation;
        if ((planeFlags & 8u) != 0u) {
            eq = -eq;
        }
        if (isOutsideAabbPlane(center, extent, eq)) {
            return true;
        }
    }
    return false;
}

fn isFrustumCulled(center: vec3<f32>, extent: vec3<f32>) -> bool {
    for (var i = 0u; i < 6u; i++) {
        if (isOutsideAabbPlane(center, extent, uniforms.frustumPlanes[i])) {
            return true;
        }
    }
    return false;
}

fn isHiZOcclusionCulled(center: vec3<f32>, extent: vec3<f32>) -> bool {
    let hizWidth = uniforms.hizParams.x;
    let hizHeight = uniforms.hizParams.y;
    let mipCount = uniforms.hizParams.z;
    if (hizWidth < 1.0 || hizHeight < 1.0 || mipCount < 1.0) {
        return false;
    }

    var minUv = vec2<f32>(1.0, 1.0);
    var maxUv = vec2<f32>(0.0, 0.0);
    var minDepth = 1.0;

    // Project all 8 corners of the world-space AABB into NDC [0,1]x[0,1]x[0,1].
    for (var c = 0u; c < 8u; c++) {
        let sx = select(-1.0, 1.0, (c & 1u) != 0u);
        let sy = select(-1.0, 1.0, (c & 2u) != 0u);
        let sz = select(-1.0, 1.0, (c & 4u) != 0u);
        let cornerWorld = center + vec3<f32>(sx * extent.x, sy * extent.y, sz * extent.z);
        let clip = uniforms.viewProjection * vec4<f32>(cornerWorld, 1.0);
        if (clip.w <= 0.0001) {
            // Straddles or behind near plane: conservatively keep visible.
            return false;
        }
        let invW = 1.0 / clip.w;
        let ndcX = clip.x * invW;
        let ndcY = clip.y * invW;
        let ndcZ = clip.z * invW;
        let uv = vec2<f32>(ndcX * 0.5 + 0.5, 0.5 - ndcY * 0.5);
        minUv = min(minUv, uv);
        maxUv = max(maxUv, uv);
        minDepth = min(minDepth, ndcZ);
    }

    if (minDepth <= 0.0) {
        return false;
    }

    minUv = clamp(minUv, vec2<f32>(0.0), vec2<f32>(1.0));
    maxUv = clamp(maxUv, vec2<f32>(0.0), vec2<f32>(1.0));

    let rectPx = (maxUv - minUv) * vec2<f32>(hizWidth, hizHeight);
    let maxExtentPx = max(rectPx.x, rectPx.y);
    let rawMip = select(0.0, ceil(log2(max(maxExtentPx, 1.0))), maxExtentPx > 1.0);
    let mipLevel = clamp(i32(rawMip), 0, max(i32(mipCount) - 1, 0));

    let mipDims = vec2<i32>(textureDimensions(hizTexture, mipLevel));
    let maxCoord = max(mipDims - vec2<i32>(1), vec2<i32>(0));
    let pMin = clamp(vec2<i32>(floor(minUv * vec2<f32>(mipDims))), vec2<i32>(0), maxCoord);
    let pMax = clamp(vec2<i32>(floor(maxUv * vec2<f32>(mipDims))), vec2<i32>(0), maxCoord);

    let d00 = textureLoad(hizTexture, vec2<i32>(pMin.x, pMin.y), mipLevel).r;
    let d10 = textureLoad(hizTexture, vec2<i32>(pMax.x, pMin.y), mipLevel).r;
    let d01 = textureLoad(hizTexture, vec2<i32>(pMin.x, pMax.y), mipLevel).r;
    let d11 = textureLoad(hizTexture, vec2<i32>(pMax.x, pMax.y), mipLevel).r;
    let farthestOccluderDepth = max(max(d00, d10), max(d01, d11));

    let depthBias = uniforms.hizParams.w;
    return minDepth > (farthestOccluderDepth + depthBias);
}

@compute @workgroup_size(64, 1, 1)
fn cs_cull_instances(@builtin(global_invocation_id) gid: vec3<u32>) {
    let instanceIndex = gid.x;
    let instanceCount = uniforms.cullParams.x;
    if (instanceIndex >= instanceCount) {
        return;
    }

    let inst = instances[instanceIndex];
    if ((inst.flags & INSTANCE_FLAG_VISIBLE) == 0u) {
        atomicAdd(&cullStats.hiddenCulled, 1u);
        return;
    }

    let cullFlags = uniforms.cullParams.z;
    if ((cullFlags & CULL_FLAG_OCCLUDERS_ONLY) != 0u && (inst.flags & INSTANCE_FLAG_OCCLUDER) == 0u) {
        return;
    }
    if ((cullFlags & CULL_FLAG_SECTION) != 0u && isSectionCulled(inst)) {
        atomicAdd(&cullStats.sectionCulled, 1u);
        return;
    }

    let center = inst.worldBoundsCenterRadius.xyz;
    let extent = inst.worldBoundsExtent.xyz;
    if ((cullFlags & CULL_FLAG_FRUSTUM) != 0u && isFrustumCulled(center, extent)) {
        atomicAdd(&cullStats.frustumCulled, 1u);
        return;
    }

    if ((cullFlags & CULL_FLAG_OCCLUSION) != 0u && isHiZOcclusionCulled(center, extent)) {
        atomicAdd(&cullStats.occlusionCulled, 1u);
        return;
    }

    let batchIdx = inst.meshBatchIndex;
    if (batchIdx >= uniforms.cullParams.y) {
        return;
    }
    let batch = meshBatches[batchIdx];
    let localSlot = atomicAdd(&indexedIndirectDraws[batchIdx].instanceCount, 1u);
    if (localSlot < batch.instanceCapacity) {
        visibleInstanceIds[batch.firstVisibleSlot + localSlot] = instanceIndex;
        atomicAdd(&wireframeIndirectDraws[batchIdx].instanceCount, 1u);
        if (batch.edgeCount > 0u) {
            atomicAdd(&edgeIndirectDraws[batchIdx].instanceCount, 1u);
            atomicAdd(&cullStats.visibleEdgeInstances, 1u);
        }
        if ((inst.flags & INSTANCE_FLAG_TRANSPARENT_OIT) != 0u) {
            atomicAdd(&cullStats.visibleTransparent, 1u);
        } else {
            atomicAdd(&cullStats.visibleOpaque, 1u);
        }
    } else {
        atomicMin(&indexedIndirectDraws[batchIdx].instanceCount, batch.instanceCapacity);
    }
}
