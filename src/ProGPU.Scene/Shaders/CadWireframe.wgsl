// Algorithm: Pull indexed mega-buffer triangle vertices directly from storage buffers via GPU indirect draws, synthesize screen-space anti-aliased barycentric wireframe coverage using fwidth derivatives, apply analytic multi-plane CAD clipping, and tint per-instance selection/hover highlights.
// Time complexity: O(I) vertex pulling for I triangle indices across visible instances; O(P) per fragment for P <= 8 active clipping planes plus O(1) barycentric distance evaluation.
// Space complexity: O(V + I + N) read-only storage buffers with zero CPU vertex de-indexing and O(1) private registers per invocation.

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

struct CadVertex {
    positionScalar: vec4<f32>,
    normalSubPart: vec4<f32>,
    tangent: vec4<f32>,
    uv01: vec4<f32>,
    color: vec4<f32>,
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
@group(0) @binding(3) var<storage, read> vertices: array<CadVertex>;
@group(0) @binding(4) var<storage, read> indices: array<u32>;

@group(1) @binding(0) var<uniform> batchDraw: CadBatchDrawInfo;

struct WireframeOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) worldPosition: vec3<f32>,
    @location(1) barycentric: vec3<f32>,
    @location(2) @interpolate(flat) instanceIndex: u32,
};

const INSTANCE_FLAG_SELECTED: u32 = 2u;
const INSTANCE_FLAG_HOVERED: u32 = 4u;
const INSTANCE_FLAG_WIREFRAME: u32 = 8u;
const INSTANCE_FLAG_CLIP_EXEMPT: u32 = 16u;

@vertex
fn vs_cad_wireframe(
    @builtin(vertex_index) localVertexIndex: u32,
    @builtin(instance_index) drawInstanceIndex: u32
) -> WireframeOutput {
    let instanceIndex = visibleInstanceIds[batchDraw.firstVisibleSlot + drawInstanceIndex];
    let inst = instances[instanceIndex];

    let indexOffset = batchDraw.firstIndex + localVertexIndex;
    let sourceVertexIndex = u32(i32(indices[indexOffset]) + batchDraw.baseVertex);
    let vert = vertices[sourceVertexIndex];

    let worldPos4 = inst.modelTransform * vec4<f32>(vert.positionScalar.xyz, 1.0);
    var clipPos = uniforms.viewProjection * worldPos4;

    // Apply small negative clip-space depth bias so wireframe overlays never Z-fight shaded faces.
    let depthBias = uniforms.wireframeParams.y;
    clipPos.z = max(clipPos.z - depthBias * clipPos.w, 0.0);

    let corner = localVertexIndex % 3u;
    var bary = vec3<f32>(0.0, 0.0, 1.0);
    if (corner == 0u) {
        bary = vec3<f32>(1.0, 0.0, 0.0);
    } else if (corner == 1u) {
        bary = vec3<f32>(0.0, 1.0, 0.0);
    }

    var output: WireframeOutput;
    output.position = clipPos;
    output.worldPosition = worldPos4.xyz;
    output.barycentric = bary;
    output.instanceIndex = instanceIndex;
    return output;
}

fn isFragmentClipped(worldPos: vec3<f32>, inst: CadInstance) -> bool {
    if ((inst.flags & INSTANCE_FLAG_CLIP_EXEMPT) != 0u) {
        return false;
    }
    let planeCount = min(uniforms.cullParams.w, 8u);
    if (planeCount == 0u || inst.clipPlaneMask == 0u) {
        return false;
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
        if (dot(eq.xyz, worldPos) + eq.w < 0.0) {
            return true;
        }
    }
    return false;
}

@fragment
fn fs_cad_wireframe(input: WireframeOutput) -> @location(0) vec4<f32> {
    // Capture barycentric screen-space derivative in uniform control flow before conditional discards.
    let fw = max(fwidth(input.barycentric), vec3<f32>(0.00001));
    let inst = instances[input.instanceIndex];
    let globalWireframe = (uniforms.renderParams.w & 4u) != 0u;
    let instanceWireframe = (inst.flags & INSTANCE_FLAG_WIREFRAME) != 0u;
    if (!globalWireframe && !instanceWireframe) {
        discard;
    }
    if (isFragmentClipped(input.worldPosition, inst)) {
        discard;
    }

    let distPx = input.barycentric / fw;
    let minDistPx = min(distPx.x, min(distPx.y, distPx.z));

    let isHighlighted = (inst.flags & (INSTANCE_FLAG_SELECTED | INSTANCE_FLAG_HOVERED)) != 0u;
    let baseWidth = max(uniforms.wireframeParams.x, 0.5);
    let lineWidth = select(baseWidth, baseWidth * max(uniforms.wireframeParams.w, 1.0), isHighlighted);
    let edgeCoverage = 1.0 - smoothstep(max(lineWidth - 0.5, 0.0), lineWidth + 0.5, minDistPx);
    if (edgeCoverage < 0.01) {
        discard;
    }

    let wireCol = select(uniforms.wireframeColor, inst.highlightColor, isHighlighted);
    let alpha = edgeCoverage * wireCol.a * clamp(uniforms.wireframeParams.z, 0.0, 1.0);
    if (alpha < 0.01) {
        discard;
    }
    return vec4<f32>(wireCol.rgb, alpha);
}
