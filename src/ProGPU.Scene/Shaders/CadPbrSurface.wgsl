// Algorithm: Evaluate GPU-instanced glTF 2.0 Metallic-Roughness + Clearcoat PBR shading with bindless texture array sampling (uniform-safe textureSampleGrad), MikkTSpace/cotangent normal mapping, analytic multi-plane CAD section clipping with rim highlights and cross-hatched stencil section caps, CAD/CAM/scientific diagnostic visualization modes (Zebra, Scalar Colormaps + Isolines, Curvature, Draft Angle), and McGuire-Bavoil Weighted Blended OIT dual-MRT accumulation.
// Time complexity: O(L + P) per fragment for L <= 16 active lights and P <= 8 analytic clipping planes, plus up to 5 bindless texture array samples per PBR material.
// Space complexity: O(1) private registers per invocation, O(M) bindless materials and O(I) instanced transforms in read-only storage buffers.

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

struct CadPbrMaterial {
    baseColorFactor: vec4<f32>,
    emissiveFactorStrength: vec4<f32>,
    pbrParams: vec4<f32>,
    extraParams: vec4<f32>,
    textureLayers0: vec4<i32>,
    textureLayers1: vec4<i32>,
    baseColorUvTransform: vec4<f32>,
    mrUvTransform: vec4<f32>,
    normalUvTransform: vec4<f32>,
    occlusionUvTransform: vec4<f32>,
    emissiveUvTransform: vec4<f32>,
    uvRotations: vec4<f32>,
};

struct CadLight {
    metadata: vec4<f32>,
    color: vec4<f32>,
    positionRange: vec4<f32>,
    directionInnerCos: vec4<f32>,
    attenuationOuterCos: vec4<f32>,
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
@group(0) @binding(3) var<storage, read> materials: array<CadPbrMaterial>;
@group(0) @binding(4) var<storage, read> lights: array<CadLight>;

@group(1) @binding(0) var materialSampler: sampler;
@group(1) @binding(1) var materialTextures: texture_2d_array<f32>;

@group(2) @binding(0) var<uniform> batchDraw: CadBatchDrawInfo;

struct VertexInput {
    @location(0) positionScalar: vec4<f32>,
    @location(1) normalSubPart: vec4<f32>,
    @location(2) tangent: vec4<f32>,
    @location(3) uv01: vec4<f32>,
    @location(4) color: vec4<f32>,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) worldPosition: vec3<f32>,
    @location(1) worldNormal: vec3<f32>,
    @location(2) worldTangent: vec4<f32>,
    @location(3) uv01: vec4<f32>,
    @location(4) vertexColor: vec4<f32>,
    @location(5) viewDepthScalar: vec2<f32>,
    @location(6) @interpolate(flat) instanceIndex: u32,
};

struct OitFragmentOutput {
    @location(0) accum: vec4<f32>,
    @location(1) reveal: vec4<f32>,
};

struct SectionCapVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) worldPosition: vec3<f32>,
    @location(1) planeLocalUv: vec2<f32>,
};

struct SurfaceDerivatives {
    dPosDx: vec3<f32>,
    dPosDy: vec3<f32>,
    dNormalDx: vec3<f32>,
    dNormalDy: vec3<f32>,
    dUv0Dx: vec2<f32>,
    dUv0Dy: vec2<f32>,
    dUv1Dx: vec2<f32>,
    dUv1Dy: vec2<f32>,
    fwScalar: f32,
};

struct TransformedUv {
    uv: vec2<f32>,
    ddx: vec2<f32>,
    ddy: vec2<f32>,
};

const PI: f32 = 3.14159265359;
const INSTANCE_FLAG_SELECTED: u32 = 2u;
const INSTANCE_FLAG_HOVERED: u32 = 4u;
const INSTANCE_FLAG_CLIP_EXEMPT: u32 = 16u;
const MATERIAL_FLAG_UNLIT: i32 = 2;
const MATERIAL_FLAG_BASECOLOR_SRGB: i32 = 4;

fn safeNormalize(v: vec3<f32>) -> vec3<f32> {
    let len = length(v);
    return select(vec3<f32>(0.0, 1.0, 0.0), v / len, len > 0.000001);
}

fn srgbToLinear(c: vec3<f32>) -> vec3<f32> {
    let lo = c / 12.92;
    let hi = pow(max((c + vec3<f32>(0.055)) / 1.055, vec3<f32>(0.0)), vec3<f32>(2.4));
    return select(lo, hi, c > vec3<f32>(0.04045));
}

fn linearToSrgb(c: vec3<f32>) -> vec3<f32> {
    let clamped = max(c, vec3<f32>(0.0));
    let lo = clamped * 12.92;
    let hi = 1.055 * pow(clamped, vec3<f32>(1.0 / 2.4)) - vec3<f32>(0.055);
    return clamp(select(lo, hi, clamped > vec3<f32>(0.0031308)), vec3<f32>(0.0), vec3<f32>(1.0));
}

fn acesFilmTonemap(x: vec3<f32>) -> vec3<f32> {
    let a = 2.51;
    let b = 0.03;
    let c = 2.43;
    let d = 0.59;
    let e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), vec3<f32>(0.0), vec3<f32>(1.0));
}

fn transformUvGrad(
    uv01: vec4<f32>,
    derivs: SurfaceDerivatives,
    uvSetBit: i32,
    offsetScale: vec4<f32>,
    rotRad: f32
) -> TransformedUv {
    let baseUv = select(uv01.xy, uv01.zw, uvSetBit != 0);
    let baseDx = select(derivs.dUv0Dx, derivs.dUv1Dx, uvSetBit != 0);
    let baseDy = select(derivs.dUv0Dy, derivs.dUv1Dy, uvSetBit != 0);
    let c = cos(rotRad);
    let s = sin(rotRad);

    let scaled = baseUv * offsetScale.zw;
    let rotated = vec2<f32>(scaled.x * c - scaled.y * s, scaled.x * s + scaled.y * c);

    let sdx = baseDx * offsetScale.zw;
    let sdy = baseDy * offsetScale.zw;

    var out: TransformedUv;
    out.uv = rotated + offsetScale.xy;
    out.ddx = vec2<f32>(sdx.x * c - sdx.y * s, sdx.x * s + sdx.y * c);
    out.ddy = vec2<f32>(sdy.x * c - sdy.y * s, sdy.x * s + sdy.y * c);
    return out;
}

fn distributionGgx(nDotH: f32, alpha: f32) -> f32 {
    let a2 = alpha * alpha;
    let denom = nDotH * nDotH * (a2 - 1.0) + 1.0;
    return a2 / max(PI * denom * denom, 0.000001);
}

fn visibilitySmithGgxCorrelated(nDotV: f32, nDotL: f32, alpha: f32) -> f32 {
    let a2 = alpha * alpha;
    let ggxV = nDotL * sqrt(max(nDotV * nDotV * (1.0 - a2) + a2, 0.000001));
    let ggxL = nDotV * sqrt(max(nDotL * nDotL * (1.0 - a2) + a2, 0.000001));
    return 0.5 / max(ggxV + ggxL, 0.000001);
}

fn fresnelSchlick(cosTheta: f32, f0: vec3<f32>) -> vec3<f32> {
    return f0 + (vec3<f32>(1.0) - f0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

fn fresnelSchlickRoughness(cosTheta: f32, f0: vec3<f32>, roughness: f32) -> vec3<f32> {
    let maxSpec = max(vec3<f32>(1.0 - roughness), f0);
    return f0 + (maxSpec - f0) * pow(clamp(1.0 - cosTheta, 0.0, 1.0), 5.0);
}

fn evaluateColormap(tIn: f32, colormap: u32) -> vec3<f32> {
    let t = clamp(tIn, 0.0, 1.0);
    if (colormap == 1u) {
        let c0 = vec3<f32>(0.0587, 0.0233, 0.5434);
        let c1 = vec3<f32>(2.1765, 0.2384, 0.7540);
        let c2 = vec3<f32>(-2.6895, -7.4559, 3.1108);
        let c3 = vec3<f32>(6.1303, 42.3462, -28.5189);
        let c4 = vec3<f32>(-11.1074, -82.6663, 60.1398);
        let c5 = vec3<f32>(10.0231, 71.4136, -54.0722);
        let c6 = vec3<f32>(-3.6587, -22.9315, 18.1919);
        return clamp(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), vec3<f32>(0.0), vec3<f32>(1.0));
    }
    if (colormap == 2u) {
        let r = clamp(0.1357 + t * (4.6154 + t * (-42.6603 + t * (132.1311 + t * (-152.9424 + t * 59.2864)))), 0.0, 1.0);
        let g = clamp(0.0914 + t * (2.1942 + t * (4.8430 + t * (-14.1850 + t * (4.2773 + t * 2.8296)))), 0.0, 1.0);
        let b = clamp(0.1067 + t * (12.6419 + t * (-60.5820 + t * (110.3628 + t * (-89.9031 + t * 27.3482)))), 0.0, 1.0);
        return vec3<f32>(r, g, b);
    }
    if (colormap == 3u) {
        let cool = vec3<f32>(0.230, 0.299, 0.754);
        let mid = vec3<f32>(0.865, 0.865, 0.865);
        let warm = vec3<f32>(0.706, 0.016, 0.150);
        if (t < 0.5) {
            return mix(cool, mid, t * 2.0);
        }
        return mix(mid, warm, (t - 0.5) * 2.0);
    }
    if (colormap == 4u) {
        return vec3<f32>(t);
    }
    if (colormap == 5u) {
        // Matplotlib Inferno 6th-order polynomial approximation.
        let c0 = vec3<f32>(0.0002, 0.0016, 0.0139);
        let c1 = vec3<f32>(0.1065, 0.0639, 0.3935);
        let c2 = vec3<f32>(1.1605, 0.0252, 2.5732);
        let c3 = vec3<f32>(1.2810, 0.9036, -12.7124);
        let c4 = vec3<f32>(-4.7235, -0.0566, 22.9765);
        let c5 = vec3<f32>(3.8548, 0.2512, -19.8698);
        let c6 = vec3<f32>(-0.7070, -0.2030, 7.2116);
        return clamp(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), vec3<f32>(0.0), vec3<f32>(1.0));
    }
    let c0 = vec3<f32>(0.2777, 0.0054, 0.3341);
    let c1 = vec3<f32>(0.1051, 1.4046, 1.3846);
    let c2 = vec3<f32>(-0.3309, 0.2148, 0.0951);
    let c3 = vec3<f32>(-4.6342, -5.7991, -19.3324);
    let c4 = vec3<f32>(6.2283, 14.1799, 56.6906);
    let c5 = vec3<f32>(4.7764, -13.7451, -65.3530);
    let c6 = vec3<f32>(-5.4355, 4.6459, 26.3124);
    return clamp(c0 + t * (c1 + t * (c2 + t * (c3 + t * (c4 + t * (c5 + t * c6))))), vec3<f32>(0.0), vec3<f32>(1.0));
}

struct ClipEvaluation {
    clipped: bool,
    rimFactor: f32,
    rimColor: vec4<f32>,
    hatchColor: vec4<f32>,
    hatchParams: vec4<f32>,
    hasBackfaceHatch: bool,
    closestPlaneNormal: vec3<f32>,
};

fn evaluateAnalyticClipping(
    worldPos: vec3<f32>,
    dPosDx: vec3<f32>,
    dPosDy: vec3<f32>,
    inst: CadInstance
) -> ClipEvaluation {
    var result: ClipEvaluation;
    result.clipped = false;
    result.rimFactor = 0.0;
    result.rimColor = vec4<f32>(1.0, 0.5, 0.1, 1.0);
    result.hatchColor = vec4<f32>(0.85, 0.45, 0.15, 1.0);
    result.hatchParams = vec4<f32>(8.0, 0.785398, 0.18, 0.0);
    result.hasBackfaceHatch = false;
    result.closestPlaneNormal = vec3<f32>(0.0, 1.0, 0.0);

    if ((inst.flags & INSTANCE_FLAG_CLIP_EXEMPT) != 0u) {
        return result;
    }
    let planeCount = min(uniforms.cullParams.w, 8u);
    if (planeCount == 0u || inst.clipPlaneMask == 0u) {
        return result;
    }

    let rimWidthPx = max(uniforms.sectionCapParams.z, 0.5);
    var minDist = 1e20;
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
        let dist = dot(eq.xyz, worldPos) + eq.w;
        if (dist < 0.0) {
            result.clipped = true;
            return result;
        }
        if ((planeFlags & 2u) != 0u) {
            let grad = max(abs(dot(eq.xyz, dPosDx)) + abs(dot(eq.xyz, dPosDy)), 0.00001);
            let pxDist = dist / grad;
            let rim = 1.0 - smoothstep(max(rimWidthPx - 0.5, 0.0), rimWidthPx + 0.5, pxDist);
            if (rim > result.rimFactor) {
                result.rimFactor = rim;
                result.rimColor = plane.capColor;
            }
        }
        if ((planeFlags & 4u) != 0u && dist < minDist) {
            minDist = dist;
            result.hasBackfaceHatch = true;
            result.hatchColor = plane.capColor;
            result.hatchParams = plane.hatchParams;
            result.closestPlaneNormal = eq.xyz;
        }
    }
    return result;
}

fn evaluateHatchPatternGrad(planeUv: vec2<f32>, dUvDx: vec2<f32>, dUvDy: vec2<f32>, hatchParams: vec4<f32>) -> f32 {
    let scale = max(hatchParams.x, 0.1);
    let angle = hatchParams.y;
    let lineWidth = clamp(hatchParams.z, 0.02, 0.9);
    let c = cos(angle);
    let s = sin(angle);
    let coord = (planeUv.x * c - planeUv.y * s) * scale;
    let dCoordDx = (dUvDx.x * c - dUvDx.y * s) * scale;
    let dCoordDy = (dUvDy.x * c - dUvDy.y * s) * scale;
    let fw = max(abs(dCoordDx) + abs(dCoordDy), 0.001);
    let dist = abs(fract(coord) - 0.5) * 2.0;
    return 1.0 - smoothstep(max(lineWidth - fw, 0.0), lineWidth + fw, dist);
}

fn computePlaneBasis(n: vec3<f32>) -> mat2x3<f32> {
    let up = select(vec3<f32>(0.0, 1.0, 0.0), vec3<f32>(1.0, 0.0, 0.0), abs(n.y) > 0.95);
    let u = safeNormalize(cross(up, n));
    let v = cross(n, u);
    return mat2x3<f32>(u, v);
}

fn evaluateAnalyticalEnvironment(R: vec3<f32>, roughness: f32) -> vec3<f32> {
    let skyColor = uniforms.ambientAndEnv.rgb;
    let groundColor = uniforms.groundAndExposure.rgb;
    let horizon = mix(groundColor, skyColor, 0.65) + vec3<f32>(0.12);
    let y = clamp(R.y, -1.0, 1.0);
    let skyMix = smoothstep(-0.2, 0.6, y);
    var env = mix(groundColor, skyColor, skyMix);
    let horizonGlow = exp(-abs(y) * mix(10.0, 2.0, roughness)) * (1.0 - roughness * 0.65);
    env += horizon * horizonGlow * 0.35;
    let softboxDir = normalize(vec3<f32>(0.45, 0.82, -0.35));
    let softboxSpec = pow(max(dot(R, softboxDir), 0.0), mix(48.0, 3.0, roughness));
    env += vec3<f32>(1.0, 0.98, 0.95) * softboxSpec * mix(0.9, 0.15, roughness);
    return env * uniforms.ambientAndEnv.w;
}

fn evaluateDirectBrdf(
    N: vec3<f32>,
    V: vec3<f32>,
    L: vec3<f32>,
    radiance: vec3<f32>,
    albedo: vec3<f32>,
    metallic: f32,
    roughness: f32,
    f0: vec3<f32>,
    clearcoat: f32,
    clearcoatRoughness: f32
) -> vec3<f32> {
    let nDotL = max(dot(N, L), 0.0);
    let nDotV = max(dot(N, V), 0.0001);
    if (nDotL <= 0.0) {
        return vec3<f32>(0.0);
    }
    let H = safeNormalize(V + L);
    let nDotH = max(dot(N, H), 0.0);
    let vDotH = max(dot(V, H), 0.0);

    let alpha = max(roughness * roughness, 0.0016);
    let D = distributionGgx(nDotH, alpha);
    let Vis = visibilitySmithGgxCorrelated(nDotV, nDotL, alpha);
    let F = fresnelSchlick(vDotH, f0);

    let spec = D * Vis * F;
    let kD = (vec3<f32>(1.0) - F) * (1.0 - metallic);
    var color = (kD * albedo / PI + spec) * radiance * nDotL;

    if (clearcoat > 0.001) {
        let coatAlpha = max(clearcoatRoughness * clearcoatRoughness, 0.0016);
        let Dc = distributionGgx(nDotH, coatAlpha);
        let Visc = visibilitySmithGgxCorrelated(nDotV, nDotL, coatAlpha);
        let Fc = fresnelSchlick(vDotH, vec3<f32>(0.04));
        let coatSpec = Dc * Visc * Fc * clearcoat;
        color = color * (vec3<f32>(1.0) - clearcoat * Fc) + coatSpec * radiance * nDotL;
    }
    return color;
}

fn perturbNormal(
    worldNormal: vec3<f32>,
    worldTangent: vec4<f32>,
    uvGrad: TransformedUv,
    derivs: SurfaceDerivatives,
    normalLayer: i32,
    normalScale: f32
) -> vec3<f32> {
    let N = safeNormalize(worldNormal);
    if (normalLayer < 0) {
        return N;
    }
    let mapSample = textureSampleGrad(
        materialTextures,
        materialSampler,
        uvGrad.uv,
        normalLayer,
        uvGrad.ddx,
        uvGrad.ddy
    ).xyz * 2.0 - vec3<f32>(1.0);
    let tangentNormal = safeNormalize(vec3<f32>(mapSample.xy * normalScale, mapSample.z));

    let tangentLen = length(worldTangent.xyz);
    var T: vec3<f32>;
    var B: vec3<f32>;
    if (tangentLen > 0.001) {
        T = safeNormalize(worldTangent.xyz - N * dot(N, worldTangent.xyz));
        let handedness = select(-1.0, 1.0, worldTangent.w >= 0.0);
        B = cross(N, T) * handedness;
    } else {
        let dp2perp = cross(derivs.dPosDy, N);
        let dp1perp = cross(N, derivs.dPosDx);
        let rawT = dp2perp * uvGrad.ddx.x + dp1perp * uvGrad.ddy.x;
        let rawB = dp2perp * uvGrad.ddx.y + dp1perp * uvGrad.ddy.y;
        let invMax = inverseSqrt(max(dot(rawT, rawT), dot(rawB, rawB)) + 1e-8);
        T = rawT * invMax;
        B = rawB * invMax;
    }
    return safeNormalize(T * tangentNormal.x + B * tangentNormal.y + N * tangentNormal.z);
}

fn evaluateSurfaceColor(input: VertexOutput, isFront: bool) -> vec4<f32> {
    // Capture all screen-space derivatives in guaranteed uniform control flow before any branch or discard.
    var derivs: SurfaceDerivatives;
    derivs.dPosDx = dpdx(input.worldPosition);
    derivs.dPosDy = dpdy(input.worldPosition);
    derivs.dNormalDx = dpdx(input.worldNormal);
    derivs.dNormalDy = dpdy(input.worldNormal);
    derivs.dUv0Dx = dpdx(input.uv01.xy);
    derivs.dUv0Dy = dpdy(input.uv01.xy);
    derivs.dUv1Dx = dpdx(input.uv01.zw);
    derivs.dUv1Dy = dpdy(input.uv01.zw);
    derivs.fwScalar = fwidth(input.viewDepthScalar.y);

    let inst = instances[input.instanceIndex];
    let clipEval = evaluateAnalyticClipping(input.worldPosition, derivs.dPosDx, derivs.dPosDy, inst);
    if (clipEval.clipped) {
        discard;
    }

    let mat = materials[inst.materialIndex];
    let uvSetMask = mat.textureLayers1.w;

    var baseColor = mat.baseColorFactor * input.vertexColor * inst.tintColor;
    let baseLayer = mat.textureLayers0.x;
    if (baseLayer >= 0) {
        let uvBase = transformUvGrad(input.uv01, derivs, (uvSetMask >> 0u) & 1, mat.baseColorUvTransform, mat.uvRotations.x);
        var texColor = textureSampleGrad(materialTextures, materialSampler, uvBase.uv, baseLayer, uvBase.ddx, uvBase.ddy);
        if ((mat.textureLayers1.z & MATERIAL_FLAG_BASECOLOR_SRGB) != 0) {
            texColor = vec4<f32>(srgbToLinear(texColor.rgb), texColor.a);
        }
        baseColor *= texColor;
    }

    let alphaMode = mat.textureLayers1.y;
    if (alphaMode == 1 && baseColor.a < mat.extraParams.x) {
        discard;
    }

    var metallic = clamp(mat.pbrParams.x, 0.0, 1.0);
    var roughness = clamp(mat.pbrParams.y, 0.04, 1.0);
    let mrLayer = mat.textureLayers0.y;
    if (mrLayer >= 0) {
        let uvMr = transformUvGrad(input.uv01, derivs, (uvSetMask >> 2u) & 1, mat.mrUvTransform, mat.uvRotations.y);
        let mrSample = textureSampleGrad(materialTextures, materialSampler, uvMr.uv, mrLayer, uvMr.ddx, uvMr.ddy);
        roughness = clamp(roughness * mrSample.g, 0.04, 1.0);
        metallic = clamp(metallic * mrSample.b, 0.0, 1.0);
    }

    var ao = 1.0;
    let occLayer = mat.textureLayers0.w;
    if (occLayer >= 0) {
        let occRotPacked = mat.textureLayers1.z >> 16u;
        let occRotRad = f32(occRotPacked) * (PI / 32767.0);
        let uvOcc = transformUvGrad(input.uv01, derivs, (uvSetMask >> 6u) & 1, mat.occlusionUvTransform, occRotRad);
        let occSample = textureSampleGrad(materialTextures, materialSampler, uvOcc.uv, occLayer, uvOcc.ddx, uvOcc.ddy).r;
        ao = mix(1.0, occSample, clamp(mat.pbrParams.w, 0.0, 1.0));
    }

    var emissive = mat.emissiveFactorStrength.rgb * max(mat.emissiveFactorStrength.w, 0.0);
    let emLayer = mat.textureLayers1.x;
    if (emLayer >= 0) {
        let uvEm = transformUvGrad(input.uv01, derivs, (uvSetMask >> 8u) & 1, mat.emissiveUvTransform, mat.uvRotations.w);
        let emSample = textureSampleGrad(materialTextures, materialSampler, uvEm.uv, emLayer, uvEm.ddx, uvEm.ddy).rgb;
        emissive *= srgbToLinear(emSample);
    }

    var geomNormal = safeNormalize(input.worldNormal);
    if (!isFront) {
        geomNormal = -geomNormal;
    }

    if (!isFront && clipEval.hasBackfaceHatch) {
        let basis = computePlaneBasis(clipEval.closestPlaneNormal);
        let localUv = vec2<f32>(dot(input.worldPosition, basis[0]), dot(input.worldPosition, basis[1]));
        let dUvDx = vec2<f32>(dot(derivs.dPosDx, basis[0]), dot(derivs.dPosDx, basis[1]));
        let dUvDy = vec2<f32>(dot(derivs.dPosDy, basis[0]), dot(derivs.dPosDy, basis[1]));
        let hatch = evaluateHatchPatternGrad(localUv, dUvDx, dUvDy, clipEval.hatchParams);
        let baseInterior = clipEval.hatchColor.rgb * 0.45;
        let lineInterior = clipEval.hatchColor.rgb;
        let finalInterior = mix(baseInterior, lineInterior, hatch);
        return vec4<f32>(finalInterior, 1.0);
    }

    let uvNorm = transformUvGrad(input.uv01, derivs, (uvSetMask >> 4u) & 1, mat.normalUvTransform, mat.uvRotations.z);
    let N = perturbNormal(geomNormal, input.worldTangent, uvNorm, derivs, mat.textureLayers0.z, mat.pbrParams.z);
    let isOrtho = (uniforms.renderParams.w & 8u) != 0u;
    let V = select(
        safeNormalize(uniforms.cameraPositionNear.xyz - input.worldPosition),
        safeNormalize(-uniforms.cameraForwardFar.xyz),
        isOrtho
    );

    let vizMode = uniforms.renderParams.x;
    let alpha = select(1.0, clamp(baseColor.a, 0.0, 1.0), alphaMode == 2 || (uniforms.renderParams.w & 2u) != 0u);
    let rimMix = clipEval.rimFactor * clamp(uniforms.sectionCapParams.w, 0.0, 1.0);

    if (vizMode == 8u) {
        var normRgb = N * 0.5 + vec3<f32>(0.5);
        if (rimMix > 0.001) {
            normRgb = mix(normRgb, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(normRgb, alpha);
    }
    if (vizMode == 9u || (mat.textureLayers1.z & MATERIAL_FLAG_UNLIT) != 0) {
        var flatRgb = baseColor.rgb;
        if (rimMix > 0.001) {
            flatRgb = mix(flatRgb, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(flatRgb, alpha);
    }
    if (vizMode == 10u) {
        return vec4<f32>(0.06, 0.065, 0.075, 1.0);
    }
    if (vizMode == 1u) {
        // Engineering CAD Shaded mode: crisp camera-locked headlight + hemisphere fill + subtle cavity contrast.
        let nDotV = max(dot(N, V), 0.0);
        let keyDir = safeNormalize(V * 0.72 + vec3<f32>(0.35, 0.55, 0.25));
        let fillDir = safeNormalize(-V * 0.35 + vec3<f32>(-0.55, 0.30, -0.20));
        let keyDiff = max(dot(N, keyDir), 0.0);
        let fillDiff = max(dot(N, fillDir), 0.0);
        let hemi = 0.22 + 0.14 * (N.y * 0.5 + 0.5);
        let H = safeNormalize(keyDir + V);
        let specExp = mix(72.0, 10.0, roughness);
        let spec = pow(max(dot(N, H), 0.0), specExp) * mix(0.42, 0.08, roughness);
        let cavity = 1.0 - clamp((length(derivs.dNormalDx) + length(derivs.dNormalDy)) * 0.22, 0.0, 0.22);
        var cadRgb = baseColor.rgb * (hemi + 0.68 * keyDiff + 0.24 * fillDiff) * ao * cavity + vec3<f32>(spec) + emissive;
        if ((inst.flags & (INSTANCE_FLAG_SELECTED | INSTANCE_FLAG_HOVERED)) != 0u) {
            let rim = pow(1.0 - nDotV, 2.2) * clamp(max(inst.highlightIntensity, 0.65), 0.25, 2.0);
            cadRgb = mix(cadRgb, inst.highlightColor.rgb * 1.25, clamp(rim * inst.highlightColor.a, 0.0, 0.9));
        }
        cadRgb = linearToSrgb(clamp(cadRgb * max(uniforms.groundAndExposure.w, 0.01), vec3<f32>(0.0), vec3<f32>(1.0)));
        if (rimMix > 0.001) {
            cadRgb = mix(cadRgb, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(cadRgb, alpha);
    }
    if (vizMode == 4u) {
        let R = reflect(-V, N);
        let freq = max(uniforms.scientificParams.z, 2.0);
        let stripeCoord = asin(clamp(R.y, -1.0, 1.0)) * freq / PI;
        // Analytical derivative of reflection stripe from precomputed normal derivative.
        let nGrad = (length(derivs.dNormalDx) + length(derivs.dNormalDy)) * freq * 0.5;
        let fw = clamp(nGrad, 0.015, 0.35);
        let stripe = smoothstep(0.5 - fw, 0.5 + fw, fract(stripeCoord));
        var zebra = mix(vec3<f32>(0.06, 0.07, 0.09), vec3<f32>(0.96, 0.97, 0.99), stripe);
        if (rimMix > 0.001) {
            zebra = mix(zebra, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(zebra, alpha);
    }
    if (vizMode == 5u) {
        let sMin = inst.scalarMin;
        let sMax = select(inst.scalarMax, sMin + 1.0, abs(inst.scalarMax - sMin) < 1e-6);
        let invSpan = 1.0 / (sMax - sMin);
        let t = clamp((input.viewDepthScalar.y - sMin) * invSpan, 0.0, 1.0);
        var mapped = evaluateColormap(t, uniforms.renderParams.y);
        let headLight = 0.65 + 0.35 * max(dot(N, V), 0.0);
        mapped *= headLight;
        let isoCount = uniforms.scientificParams.x;
        if (isoCount > 0.5) {
            let scaled = t * isoCount;
            let fw = max(derivs.fwScalar * abs(invSpan) * isoCount, 0.0005);
            let dist = abs(fract(scaled + 0.5) - 0.5) / fw;
            let lineWidth = max(uniforms.scientificParams.y, 0.75);
            let isoMask = 1.0 - smoothstep(max(lineWidth - 0.5, 0.0), lineWidth + 0.5, dist);
            mapped = mix(mapped, vec3<f32>(0.04, 0.04, 0.05), isoMask * 0.85);
        }
        if (rimMix > 0.001) {
            mapped = mix(mapped, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(mapped, alpha);
    }
    if (vizMode == 6u) {
        let curvature = clamp((length(derivs.dNormalDx) + length(derivs.dNormalDy)) * 4.5, 0.0, 1.0);
        var curvColor = evaluateColormap(curvature, uniforms.renderParams.y);
        if (rimMix > 0.001) {
            curvColor = mix(curvColor, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(curvColor, alpha);
    }
    if (vizMode == 7u) {
        let pullDir = safeNormalize(uniforms.draftPullDirection.xyz);
        let cosAngle = dot(N, pullDir);
        let minDraftSin = sin(max(uniforms.scientificParams.w, 0.01745));
        var draftColor: vec3<f32>;
        if (cosAngle > minDraftSin) {
            draftColor = vec3<f32>(0.15, 0.78, 0.35);
        } else if (cosAngle < -minDraftSin) {
            draftColor = vec3<f32>(0.88, 0.20, 0.18);
        } else {
            draftColor = vec3<f32>(0.95, 0.76, 0.12);
        }
        let shade = 0.55 + 0.45 * max(dot(N, V), 0.0);
        var shadedDraft = draftColor * shade;
        if (rimMix > 0.001) {
            shadedDraft = mix(shadedDraft, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(shadedDraft, alpha);
    }
    if (vizMode == 2u) {
        let keyDir = safeNormalize(vec3<f32>(0.5, 0.85, -0.45));
        let t = dot(N, keyDir) * 0.5 + 0.5;
        let cool = vec3<f32>(0.08, 0.16, 0.52) + 0.28 * baseColor.rgb;
        let warm = vec3<f32>(0.42, 0.34, 0.12) + 0.35 * baseColor.rgb;
        var gooch = mix(cool, warm, t);
        let H = safeNormalize(keyDir + V);
        gooch += vec3<f32>(0.9) * pow(max(dot(N, H), 0.0), 48.0) * 0.35;
        if (rimMix > 0.001) {
            gooch = mix(gooch, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(gooch, alpha);
    }
    if (vizMode == 3u) {
        let viewN = safeNormalize((uniforms.view * vec4<f32>(N, 0.0)).xyz);
        let dome = clamp(viewN.z, 0.0, 1.0);
        let topLight = clamp(viewN.y * 0.5 + 0.5, 0.0, 1.0);
        let clayBase = vec3<f32>(0.68, 0.64, 0.60) * baseColor.rgb;
        var clay = clayBase * (0.28 + 0.52 * dome + 0.25 * topLight) + vec3<f32>(0.18) * pow(dome, 16.0);
        if (rimMix > 0.001) {
            clay = mix(clay, clipEval.rimColor.rgb, rimMix);
        }
        return vec4<f32>(clay, alpha);
    }

    let ior = max(mat.extraParams.y, 1.0);
    let dielectricF0 = pow((ior - 1.0) / (ior + 1.0), 2.0);
    let f0 = mix(vec3<f32>(dielectricF0), baseColor.rgb, metallic);
    let clearcoat = clamp(mat.extraParams.z, 0.0, 1.0);
    let clearcoatRoughness = clamp(mat.extraParams.w, 0.04, 1.0);

    var directLo = vec3<f32>(0.0);
    var explicitAmbient = vec3<f32>(0.0);
    let lightCount = min(uniforms.renderParams.z, 16u);

    if (lightCount > 0u) {
        for (var li = 0u; li < 16u; li++) {
            if (li >= lightCount) {
                break;
            }
            let light = lights[li];
            let kind = u32(light.metadata.x + 0.5);
            let intensity = max(light.metadata.y, 0.0);
            if (kind == 0u) {
                explicitAmbient += light.color.rgb * intensity;
                continue;
            }
            var L = safeNormalize(-light.directionInnerCos.xyz);
            var attenuation = intensity;
            if (kind >= 2u) {
                let toLight = light.positionRange.xyz - input.worldPosition;
                let dist = length(toLight);
                if (dist <= 0.00001 || dist > light.positionRange.w) {
                    continue;
                }
                L = toLight / dist;
                if (light.metadata.z > 0.5) {
                    let rangeRatio = dist / max(light.positionRange.w, 0.001);
                    let window = pow(clamp(1.0 - pow(rangeRatio, 4.0), 0.0, 1.0), 2.0);
                    attenuation *= window / max(dist * dist, 0.0001);
                } else {
                    let att = light.attenuationOuterCos.xyz;
                    attenuation /= max(att.x + att.y * dist + att.z * dist * dist, 1.0);
                }
                if (kind == 3u) {
                    let spotCos = max(dot(safeNormalize(-light.directionInnerCos.xyz), L), 0.0);
                    let outerCos = light.attenuationOuterCos.w;
                    let innerCos = light.directionInnerCos.w;
                    attenuation *= clamp((spotCos - outerCos) / max(innerCos - outerCos, 0.0001), 0.0, 1.0);
                }
            }
            directLo += evaluateDirectBrdf(
                N, V, L, light.color.rgb * attenuation,
                baseColor.rgb, metallic, roughness, f0, clearcoat, clearcoatRoughness
            );
        }
    } else {
        let keyL = safeNormalize(vec3<f32>(0.55, 0.85, -0.55));
        let fillL = safeNormalize(vec3<f32>(-0.70, 0.45, -0.35));
        let rimL = safeNormalize(vec3<f32>(-0.35, 0.50, 0.85));
        directLo += evaluateDirectBrdf(N, V, keyL, vec3<f32>(2.4, 2.36, 2.30), baseColor.rgb, metallic, roughness, f0, clearcoat, clearcoatRoughness);
        directLo += evaluateDirectBrdf(N, V, fillL, vec3<f32>(0.85, 0.95, 1.15), baseColor.rgb, metallic, roughness, f0, clearcoat, clearcoatRoughness);
        directLo += evaluateDirectBrdf(N, V, rimL, vec3<f32>(1.10, 1.02, 0.92), baseColor.rgb, metallic, roughness, f0, clearcoat, clearcoatRoughness);
    }

    let nDotV = max(dot(N, V), 0.0001);
    let R = reflect(-V, N);
    let F_ibl = fresnelSchlickRoughness(nDotV, f0, roughness);
    let kD_ibl = (vec3<f32>(1.0) - F_ibl) * (1.0 - metallic);
    let skyMix = N.y * 0.5 + 0.5;
    let irradiance = mix(uniforms.groundAndExposure.rgb, uniforms.ambientAndEnv.rgb, skyMix) * uniforms.ambientAndEnv.w + explicitAmbient;
    let diffuseIbl = kD_ibl * baseColor.rgb * irradiance;
    let prefilteredEnv = evaluateAnalyticalEnvironment(R, roughness);
    let envBrdf = F_ibl * (1.0 - roughness * 0.35) + vec3<f32>(0.02 * (1.0 - roughness));
    let specularIbl = prefilteredEnv * envBrdf;
    var color = (diffuseIbl + specularIbl) * ao + directLo + emissive;

    if (clearcoat > 0.001) {
        let coatEnv = evaluateAnalyticalEnvironment(R, clearcoatRoughness);
        let Fc_ibl = fresnelSchlickRoughness(nDotV, vec3<f32>(0.04), clearcoatRoughness);
        color = color * (vec3<f32>(1.0) - clearcoat * Fc_ibl) + coatEnv * Fc_ibl * clearcoat * ao;
    }

    if ((inst.flags & (INSTANCE_FLAG_SELECTED | INSTANCE_FLAG_HOVERED)) != 0u) {
        let fresnelRim = pow(1.0 - nDotV, 2.5);
        let boost = max(inst.highlightIntensity, 0.65);
        let rimStrength = clamp(fresnelRim * boost * inst.highlightColor.a, 0.0, 0.95);
        color = mix(color, inst.highlightColor.rgb * 1.4, rimStrength);
    }

    let exposure = max(uniforms.groundAndExposure.w, 0.01);
    color *= exposure;
    if ((uniforms.renderParams.w & 1u) != 0u) {
        color = linearToSrgb(acesFilmTonemap(color));
    } else {
        color = clamp(color, vec3<f32>(0.0), vec3<f32>(1.0));
    }

    if (clipEval.rimFactor > 0.001) {
        let rimIntensity = clamp(uniforms.sectionCapParams.w, 0.0, 1.0);
        color = mix(color, clipEval.rimColor.rgb, clipEval.rimFactor * rimIntensity);
    }

    return vec4<f32>(color, alpha);
}

@vertex
fn vs_cad_main(
    input: VertexInput,
    @builtin(instance_index) drawInstanceIndex: u32
) -> VertexOutput {
    let instanceIndex = visibleInstanceIds[batchDraw.firstVisibleSlot + drawInstanceIndex];
    let inst = instances[instanceIndex];

    let worldPos4 = inst.modelTransform * vec4<f32>(input.positionScalar.xyz, 1.0);
    let viewPos4 = uniforms.view * worldPos4;
    let worldNormal = safeNormalize((inst.normalTransform * vec4<f32>(input.normalSubPart.xyz, 0.0)).xyz);
    let worldTangentDir = (inst.modelTransform * vec4<f32>(input.tangent.xyz, 0.0)).xyz;
    // Flip bitangent handedness when modelTransform contains an odd reflection (mirrored CAD parts).
    let m0 = inst.modelTransform[0].xyz;
    let m1 = inst.modelTransform[1].xyz;
    let m2 = inst.modelTransform[2].xyz;
    let detSign = select(1.0, -1.0, dot(m0, cross(m1, m2)) < 0.0);

    var output: VertexOutput;
    output.position = uniforms.projection * viewPos4;
    output.worldPosition = worldPos4.xyz;
    output.worldNormal = worldNormal;
    output.worldTangent = vec4<f32>(worldTangentDir, input.tangent.w * detSign);
    output.uv01 = input.uv01;
    output.vertexColor = input.color;
    output.viewDepthScalar = vec2<f32>(abs(viewPos4.z), input.positionScalar.w);
    output.instanceIndex = instanceIndex;
    return output;
}

@fragment
fn fs_cad_opaque(input: VertexOutput, @builtin(front_facing) isFront: bool) -> @location(0) vec4<f32> {
    let shaded = evaluateSurfaceColor(input, isFront);
    return vec4<f32>(shaded.rgb, shaded.a);
}

@fragment
fn fs_cad_oit_accum(input: VertexOutput, @builtin(front_facing) isFront: bool) -> OitFragmentOutput {
    let shaded = evaluateSurfaceColor(input, isFront);
    let alpha = clamp(shaded.a, 0.0, 1.0);
    if (alpha < 0.002) {
        discard;
    }

    let zScale = max(uniforms.draftPullDirection.w, 0.1);
    let z = input.viewDepthScalar.x / zScale;
    let z2 = z * z;
    let z6 = z2 * z2 * z2;
    let weight = clamp(alpha * max(0.01, min(3000.0, 10.0 / (1e-5 + z2 * 0.04 + z6 * 1e-6))), 0.01, 3000.0);

    var output: OitFragmentOutput;
    output.accum = vec4<f32>(shaded.rgb * alpha * weight, alpha * weight);
    output.reveal = vec4<f32>(alpha, alpha, alpha, alpha);
    return output;
}

fn isAlphaMaskedOut(input: VertexOutput, mat: CadPbrMaterial) -> bool {
    if (mat.textureLayers1.y != 1) {
        return false;
    }
    var alpha = mat.baseColorFactor.a * input.vertexColor.a * instances[input.instanceIndex].tintColor.a;
    let baseLayer = mat.textureLayers0.x;
    if (baseLayer >= 0) {
        let uvSetBit = (mat.textureLayers1.w >> 0u) & 1;
        let baseUv = select(input.uv01.xy, input.uv01.zw, uvSetBit != 0);
        let c = cos(mat.uvRotations.x);
        let s = sin(mat.uvRotations.x);
        let scaled = baseUv * mat.baseColorUvTransform.zw;
        let uv = vec2<f32>(scaled.x * c - scaled.y * s, scaled.x * s + scaled.y * c) + mat.baseColorUvTransform.xy;
        alpha *= textureSampleLevel(materialTextures, materialSampler, uv, baseLayer, 0.0).a;
    }
    return alpha < mat.extraParams.x;
}

@fragment
fn fs_cad_depth_only(input: VertexOutput) {
    let inst = instances[input.instanceIndex];
    let clipEval = evaluateAnalyticClipping(input.worldPosition, vec3<f32>(0.0), vec3<f32>(0.0), inst);
    if (clipEval.clipped) {
        discard;
    }
    let mat = materials[inst.materialIndex];
    if (isAlphaMaskedOut(input, mat)) {
        discard;
    }
}

@fragment
fn fs_cad_section_stencil(input: VertexOutput) {
    let inst = instances[input.instanceIndex];
    let activePlaneIdx = min(u32(uniforms.sectionCapParams.x + 0.5), 7u);
    if ((inst.flags & INSTANCE_FLAG_CLIP_EXEMPT) != 0u || (inst.clipPlaneMask & (1u << activePlaneIdx)) == 0u) {
        discard;
    }
    let clipEval = evaluateAnalyticClipping(input.worldPosition, vec3<f32>(0.0), vec3<f32>(0.0), inst);
    if (clipEval.clipped) {
        discard;
    }
    let mat = materials[inst.materialIndex];
    if (isAlphaMaskedOut(input, mat)) {
        discard;
    }
}

@vertex
fn vs_cad_section_cap(@builtin(vertex_index) vertexIndex: u32) -> SectionCapVertexOutput {
    let planeIdx = min(u32(uniforms.sectionCapParams.x + 0.5), 7u);
    let plane = uniforms.clipPlanes[planeIdx];
    let planeFlags = u32(plane.hatchParams.w + 0.5);
    var eq = plane.planeEquation;
    if ((planeFlags & 8u) != 0u) {
        eq = -eq;
    }
    let n = safeNormalize(eq.xyz);
    let basis = computePlaneBasis(n);
    let extent = max(uniforms.sectionCapParams.y, 1.0);

    let rawOrigin = uniforms.sectionCapOrigin.xyz;
    let signedDist = dot(n, rawOrigin) + eq.w;
    let originOnPlane = rawOrigin - n * signedDist;

    var corner = vec2<f32>(0.0, 0.0);
    switch vertexIndex {
        case 0u: { corner = vec2<f32>(-1.0, -1.0); }
        case 1u: { corner = vec2<f32>(1.0, -1.0); }
        case 2u: { corner = vec2<f32>(1.0, 1.0); }
        case 3u: { corner = vec2<f32>(-1.0, -1.0); }
        case 4u: { corner = vec2<f32>(1.0, 1.0); }
        default: { corner = vec2<f32>(-1.0, 1.0); }
    }

    let worldPos = originOnPlane + (basis[0] * corner.x + basis[1] * corner.y) * extent;
    var output: SectionCapVertexOutput;
    output.position = uniforms.viewProjection * vec4<f32>(worldPos, 1.0);
    output.worldPosition = worldPos;
    output.planeLocalUv = vec2<f32>(dot(worldPos, basis[0]), dot(worldPos, basis[1]));
    return output;
}

@fragment
fn fs_cad_section_cap(input: SectionCapVertexOutput) -> @location(0) vec4<f32> {
    // Capture derivatives in uniform control flow prior to multi-plane clipping discards.
    let dUvDx = dpdx(input.planeLocalUv);
    let dUvDy = dpdy(input.planeLocalUv);

    let activePlaneIdx = min(u32(uniforms.sectionCapParams.x + 0.5), 7u);
    let planeCount = min(uniforms.cullParams.w, 8u);

    for (var i = 0u; i < 8u; i++) {
        if (i >= planeCount || i == activePlaneIdx) {
            continue;
        }
        let other = uniforms.clipPlanes[i];
        let otherFlags = u32(other.hatchParams.w + 0.5);
        if ((otherFlags & 1u) == 0u) {
            continue;
        }
        var eq = other.planeEquation;
        if ((otherFlags & 8u) != 0u) {
            eq = -eq;
        }
        if (dot(eq.xyz, input.worldPosition) + eq.w < -0.0001) {
            discard;
        }
    }

    let plane = uniforms.clipPlanes[activePlaneIdx];
    let hatch = evaluateHatchPatternGrad(input.planeLocalUv, dUvDx, dUvDy, plane.hatchParams);
    let baseCap = plane.capColor.rgb * 0.52;
    let hatchLine = min(plane.capColor.rgb * 1.25, vec3<f32>(1.0));
    let finalRgb = mix(baseCap, hatchLine, hatch);
    return vec4<f32>(finalRgb, plane.capColor.a);
}
