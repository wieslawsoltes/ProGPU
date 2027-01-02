// Algorithm: Expand GPU-culled CAD feature edges (boundary, sharp crease, view-dependent silhouette, B-Rep seam, non-manifold) in physical screen space with analytic multi-plane segment clipping, visible solid lines, occluded dashed hidden lines, and dedicated selection/hover edge-highlight halo passes.
// Time complexity: O(E * V) vertex work for E retained feature edges and V visible culled instances; O(P) analytic segment clipping for P <= 8 planes per edge vertex and O(1) fragment coverage/dash evaluation.
// Space complexity: O(E + N) read-only storage buffers with O(1) private registers per invocation.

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

struct CadFeatureEdge {
    startPos: vec4<f32>,
    endPos: vec4<f32>,
    firstNormal: vec4<f32>,
    secondNormal: vec4<f32>,
    topology: u32,
    subPartId: u32,
    reserved0: u32,
    reserved1: u32,
};

struct CadBatchDrawInfo {
    batchIndex: u32,
    firstVisibleSlot: u32,
    firstIndex: u32,
    baseVertex: i32,
    edgeOffset: u32,
    edgeVertsPerEdge: u32,
    pad0: u32,
    pad1: u32,
};

@group(0) @binding(0) var<uniform> uniforms: CadViewportUniforms;
@group(0) @binding(1) var<storage, read> instances: array<CadInstance>;
@group(0) @binding(2) var<storage, read> visibleInstanceIds: array<u32>;
@group(0) @binding(3) var<storage, read> featureEdges: array<CadFeatureEdge>;

@group(1) @binding(0) var<uniform> batchDraw: CadBatchDrawInfo;

struct EdgeVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) edgeCoord: f32,
    @location(1) alongPixels: f32,
    @location(2) @interpolate(flat) enabled: u32,
    @location(3) @interpolate(flat) instanceIndex: u32,
};

const INSTANCE_FLAG_SELECTED: u32 = 2u;
const INSTANCE_FLAG_HOVERED: u32 = 4u;
const INSTANCE_FLAG_CLIP_EXEMPT: u32 = 16u;

const EDGE_DISPLAY_BOUNDARY: u32 = 1u;
const EDGE_DISPLAY_CREASE: u32 = 2u;
const EDGE_DISPLAY_SILHOUETTE: u32 = 4u;
const EDGE_DISPLAY_SEAM: u32 = 16u;

fn safeNormalize(v: vec3<f32>) -> vec3<f32> {
    let len = length(v);
    return select(vec3<f32>(0.0, 1.0, 0.0), v / len, len > 0.000001);
}

fn edgeCorner(v: u32) -> vec2<f32> {
    switch v {
        case 0u: { return vec2<f32>(0.0, -0.5); }
        case 1u: { return vec2<f32>(0.0, 0.5); }
        case 2u: { return vec2<f32>(1.0, -0.5); }
        case 3u: { return vec2<f32>(1.0, -0.5); }
        case 4u: { return vec2<f32>(0.0, 0.5); }
        default: { return vec2<f32>(1.0, 0.5); }
    }
}

fn mixHashBits(source: u32) -> u32 {
    var value = source;
    value = value ^ (value >> 16u);
    value = value * 0x7feb352du;
    value = value ^ (value >> 15u);
    value = value * 0x846ca68bu;
    return value ^ (value >> 16u);
}

fn edgeNoise(position: vec3<f32>, salt: u32) -> f32 {
    let h = mixHashBits(
        bitcast<u32>(position.x) ^
        mixHashBits(bitcast<u32>(position.y) + salt) ^
        mixHashBits(bitcast<u32>(position.z) + 0x9e3779b9u));
    return f32(h & 0x00ffffffu) / 16777215.0;
}

struct ClippedSegment {
    start: vec3<f32>,
    end: vec3<f32>,
    visible: bool,
};

fn clipSegmentAgainstPlanes(startIn: vec3<f32>, endIn: vec3<f32>, inst: CadInstance) -> ClippedSegment {
    var seg: ClippedSegment;
    seg.start = startIn;
    seg.end = endIn;
    seg.visible = true;

    if ((inst.flags & INSTANCE_FLAG_CLIP_EXEMPT) != 0u) {
        return seg;
    }
    let planeCount = min(uniforms.cullParams.w, 8u);
    if (planeCount == 0u || inst.clipPlaneMask == 0u) {
        return seg;
    }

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
        let d0 = dot(eq.xyz, seg.start) + eq.w;
        let d1 = dot(eq.xyz, seg.end) + eq.w;
        if (d0 < 0.0 && d1 < 0.0) {
            seg.visible = false;
            return seg;
        }
        if (d0 < 0.0 && d1 >= 0.0) {
            let t = d0 / (d0 - d1);
            seg.start = mix(seg.start, seg.end, clamp(t, 0.0, 1.0));
        } else if (d1 < 0.0 && d0 >= 0.0) {
            let t = d0 / (d0 - d1);
            seg.end = mix(seg.start, seg.end, clamp(t, 0.0, 1.0));
        }
    }
    return seg;
}

fn expandEdgeVertex(
    localVertexIndex: u32,
    drawInstanceIndex: u32,
    highlightPass: bool
) -> EdgeVertexOutput {
    let vertsPerEdge = max(batchDraw.edgeVertsPerEdge, 6u);
    let localEdgeIndex = localVertexIndex / vertsPerEdge;
    let vertexWithinEdge = localVertexIndex % vertsPerEdge;
    let strokeIndex = vertexWithinEdge / 6u;
    let corner = edgeCorner(vertexWithinEdge % 6u);

    let instanceIndex = visibleInstanceIds[batchDraw.firstVisibleSlot + drawInstanceIndex];
    let inst = instances[instanceIndex];
    let edge = featureEdges[batchDraw.edgeOffset + localEdgeIndex];

    let isHighlighted = (inst.flags & (INSTANCE_FLAG_SELECTED | INSTANCE_FLAG_HOVERED)) != 0u;
    var enabled = true;
    if (highlightPass && !isHighlighted) {
        enabled = false;
    }

    let rawStartWorld = (inst.modelTransform * vec4<f32>(edge.startPos.xyz, 1.0)).xyz;
    let rawEndWorld = (inst.modelTransform * vec4<f32>(edge.endPos.xyz, 1.0)).xyz;
    let clippedSeg = clipSegmentAgainstPlanes(rawStartWorld, rawEndWorld, inst);
    if (!clippedSeg.visible) {
        enabled = false;
    }

    if (enabled) {
        let firstN = safeNormalize((inst.normalTransform * vec4<f32>(edge.firstNormal.xyz, 0.0)).xyz);
        let secondN = safeNormalize((inst.normalTransform * vec4<f32>(edge.secondNormal.xyz, 0.0)).xyz);
        let midpoint = (clippedSeg.start + clippedSeg.end) * 0.5;
        let isOrtho = (uniforms.renderParams.w & 8u) != 0u;
        let viewDir = select(
            safeNormalize(uniforms.cameraPositionNear.xyz - midpoint),
            safeNormalize(-uniforms.cameraForwardFar.xyz),
            isOrtho
        );
        let f0 = dot(firstN, viewDir);
        let f1 = dot(secondN, viewDir);

        let isBoundary = edge.topology == 1u;
        let isNonManifold = edge.topology == 2u;
        let isSeam = edge.topology == 3u;
        let isCrease = isNonManifold || (!isBoundary && dot(firstN, secondN) <= uniforms.edgeOptions0.y);
        let isSilhouette = isNonManifold || (isBoundary && f0 >= 0.0) || (!isBoundary && f0 * f1 <= 0.0);

        let displayFlags = u32(uniforms.edgeOptions1.x + 0.5);
        if (highlightPass) {
            enabled = isBoundary || isCrease || isSilhouette || isSeam;
        } else {
            enabled =
                (isBoundary && (displayFlags & EDGE_DISPLAY_BOUNDARY) != 0u) ||
                (isCrease && (displayFlags & EDGE_DISPLAY_CREASE) != 0u) ||
                (isSilhouette && (displayFlags & EDGE_DISPLAY_SILHOUETTE) != 0u) ||
                (isSeam && (displayFlags & EDGE_DISPLAY_SEAM) != 0u);
        }
    }

    var output: EdgeVertexOutput;
    if (!enabled) {
        output.position = vec4<f32>(2.0, 2.0, 2.0, 1.0);
        output.edgeCoord = 0.0;
        output.alongPixels = 0.0;
        output.enabled = 0u;
        output.instanceIndex = instanceIndex;
        return output;
    }

    var startClip = uniforms.viewProjection * vec4<f32>(clippedSeg.start, 1.0);
    var endClip = uniforms.viewProjection * vec4<f32>(clippedSeg.end, 1.0);

    // Clip segment in 4D homogeneous clip space against WebGPU near plane (z >= 0, w >= 1e-4)
    // before perspective divide so close-up camera zoom never flips edge expansion.
    if (startClip.z < 0.0 && endClip.z < 0.0) {
        output.position = vec4<f32>(2.0, 2.0, 2.0, 1.0);
        output.edgeCoord = 0.0;
        output.alongPixels = 0.0;
        output.enabled = 0u;
        output.instanceIndex = instanceIndex;
        return output;
    }
    if (startClip.z < 0.0 && endClip.z >= 0.0) {
        let t = clamp(startClip.z / max(startClip.z - endClip.z, 1e-6), 0.0, 1.0);
        startClip = mix(startClip, endClip, t);
    } else if (endClip.z < 0.0 && startClip.z >= 0.0) {
        let t = clamp(startClip.z / max(startClip.z - endClip.z, 1e-6), 0.0, 1.0);
        endClip = mix(startClip, endClip, t);
    }
    if (startClip.w <= 0.0001 && endClip.w <= 0.0001) {
        output.position = vec4<f32>(2.0, 2.0, 2.0, 1.0);
        output.edgeCoord = 0.0;
        output.alongPixels = 0.0;
        output.enabled = 0u;
        output.instanceIndex = instanceIndex;
        return output;
    }
    if (startClip.w < 0.0001 && endClip.w >= 0.0001) {
        let t = clamp((0.0001 - startClip.w) / max(endClip.w - startClip.w, 1e-6), 0.0, 1.0);
        startClip = mix(startClip, endClip, t);
    } else if (endClip.w < 0.0001 && startClip.w >= 0.0001) {
        let t = clamp((0.0001 - startClip.w) / max(endClip.w - startClip.w, 1e-6), 0.0, 1.0);
        endClip = mix(startClip, endClip, t);
    }

    let safeStartW = max(startClip.w, 0.0001);
    let safeEndW = max(endClip.w, 0.0001);
    let viewport = max(uniforms.viewportParams.xy, vec2<f32>(1.0));
    let startScreen = (startClip.xy / safeStartW) * viewport * 0.5;
    let endScreen = (endClip.xy / safeEndW) * viewport * 0.5;

    let delta = endScreen - startScreen;
    let edgeLength = max(length(delta), 0.000001);
    let tangent = delta / edgeLength;
    let expansionNormal = vec2<f32>(-tangent.y, tangent.x);

    let requestedExt = uniforms.edgeOptions1.y;
    let extension = select(0.0, requestedExt, requestedExt > 0.0 && edgeLength >= requestedExt * 2.0);

    let strokeSign = select(-1.0, 1.0, strokeIndex == 2u);
    let jitter = uniforms.edgeOptions1.z;
    let startJitter = select(
        0.0,
        strokeSign * jitter * (0.7 + 0.3 * edgeNoise(edge.startPos.xyz, strokeIndex + 1u)),
        strokeIndex != 0u && !highlightPass
    );
    let endJitter = select(
        0.0,
        strokeSign * jitter * (0.7 + 0.3 * edgeNoise(edge.endPos.xyz, strokeIndex + 17u)),
        strokeIndex != 0u && !highlightPass
    );

    let adjStart = startScreen - tangent * extension + expansionNormal * startJitter;
    let adjEnd = endScreen + tangent * extension + expansionNormal * endJitter;
    let adjDelta = adjEnd - adjStart;
    let adjLength = max(length(adjDelta), 0.000001);
    let adjNormal = vec2<f32>(-adjDelta.y, adjDelta.x) / adjLength;

    var clip = select(startClip, endClip, corner.x > 0.5);
    let srcScreen = select(adjStart, adjEnd, corner.x > 0.5);
    let baseWidth = max(uniforms.edgeOptions0.x, 0.5);
    let width = select(baseWidth, baseWidth * max(uniforms.edgeOptions1.w, 1.5), highlightPass);
    // Subtle depth bias prevents feature edges from Z-fighting coplanar faces.
    let biasedZ = max(clip.z - 0.0004 * clip.w, 0.0);
    clip = vec4<f32>(
        srcScreen * 2.0 * clip.w / viewport +
            adjNormal * corner.y * width * 2.0 * clip.w / viewport,
        biasedZ,
        clip.w
    );

    output.position = clip;
    output.edgeCoord = corner.y * 2.0;
    output.alongPixels = corner.x * adjLength;
    output.enabled = 1u;
    output.instanceIndex = instanceIndex;
    return output;
}

@vertex
fn vs_cad_edge(
    @builtin(vertex_index) localVertexIndex: u32,
    @builtin(instance_index) drawInstanceIndex: u32
) -> EdgeVertexOutput {
    return expandEdgeVertex(localVertexIndex, drawInstanceIndex, false);
}

@vertex
fn vs_cad_edge_highlight(
    @builtin(vertex_index) localVertexIndex: u32,
    @builtin(instance_index) drawInstanceIndex: u32
) -> EdgeVertexOutput {
    return expandEdgeVertex(localVertexIndex, drawInstanceIndex, true);
}

fn edgeCoverage(coord: f32) -> f32 {
    return 1.0 - smoothstep(0.75, 1.0, abs(coord));
}

@fragment
fn fs_cad_edge_visible(input: EdgeVertexOutput) -> @location(0) vec4<f32> {
    if (input.enabled == 0u) {
        discard;
    }
    let inst = instances[input.instanceIndex];
    let isHighlighted = (inst.flags & (INSTANCE_FLAG_SELECTED | INSTANCE_FLAG_HOVERED)) != 0u;
    let color = select(uniforms.edgeVisibleColor, inst.highlightColor, isHighlighted);
    let cov = edgeCoverage(input.edgeCoord);
    return vec4<f32>(color.rgb, color.a * cov);
}

@fragment
fn fs_cad_edge_occluded(input: EdgeVertexOutput) -> @location(0) vec4<f32> {
    if (input.enabled == 0u) {
        discard;
    }
    let dash = max(uniforms.edgeOptions0.z, 1.0);
    let gap = max(uniforms.edgeOptions0.w, 0.0);
    let period = dash + gap;
    let phase = input.alongPixels - floor(input.alongPixels / period) * period;
    if (gap > 0.0 && phase >= dash) {
        discard;
    }
    let cov = edgeCoverage(input.edgeCoord);
    return vec4<f32>(uniforms.edgeOccludedColor.rgb, uniforms.edgeOccludedColor.a * cov);
}

@fragment
fn fs_cad_edge_highlight(input: EdgeVertexOutput) -> @location(0) vec4<f32> {
    if (input.enabled == 0u) {
        discard;
    }
    let inst = instances[input.instanceIndex];
    // Soft CAD selection glow halo modulated by per-instance highlightIntensity.
    let cov = 1.0 - smoothstep(0.35, 1.0, abs(input.edgeCoord));
    let intensity = clamp(max(inst.highlightIntensity, 0.5), 0.25, 2.0);
    return vec4<f32>(inst.highlightColor.rgb, clamp(inst.highlightColor.a * cov * intensity, 0.0, 1.0));
}
