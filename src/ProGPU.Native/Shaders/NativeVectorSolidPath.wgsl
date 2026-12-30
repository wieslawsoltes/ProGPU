// Algorithm: Lean split solid-color path-atlas coverage shader (unmasked, single-mask, and analytic mask-chain variants) extracted from Vector.wgsl.
// Time complexity: O(1) per vertex and fragment (1 path-atlas texel load/sample and at most 4 analytic mask evaluations).
// Space complexity: O(1) per invocation.
// Keeps the exact Uniforms, Brush, MaskSamplingUniforms, MaskChainUniforms, and VectorVertex ABI
// without compiling gradient, hatch, noise, arc, ellipse, spline, shadow, stroke, or mesh math.
struct Brush {
    brushType: u32,
    opacity: f32,
    gradientStart: vec2<f32>,
    gradientEnd: vec2<f32>,
    gradientCenter: vec2<f32>,
    gradientRadius: f32,
    stopCount: u32,
    gradientRadiusY: f32,
    spreadMethod: u32,
    colorInterpolationMode: u32,
    stopOffset: u32,
    stopColors0: vec4<f32>,
    stopColors1: vec4<f32>,
    stopColors2: vec4<f32>,
    stopColors3: vec4<f32>,
    stopColors4: vec4<f32>,
    stopColors5: vec4<f32>,
    stopColors6: vec4<f32>,
    stopColors7: vec4<f32>,
    stopOffsets0: vec4<f32>,
    stopOffsets1: vec4<f32>,
    coordinateTransform0: vec4<f32>,
    coordinateTransform1: vec4<f32>,
};

struct Uniforms {
    projection: mat4x4<f32>,
    mvp: mat4x4<f32>,
    view: mat4x4<f32>,
    canvasSize: vec2<f32>,
    dpiScale: f32,
    pad0: f32,
    renderOrigin: vec2<f32>,
    pad1: vec2<f32>,
};

struct MaskSamplingUniforms {
    coordinate0: vec4<f32>,
    coordinate1: vec4<f32>,
    bounds: vec4<f32>,
    cornerRadiiX: vec4<f32>,
    cornerRadiiY: vec4<f32>,
    options: vec4<f32>,
};

struct MaskChainUniforms {
    masks: array<MaskSamplingUniforms, 3>,
};

@group(0) @binding(0) var<uniform> uniforms: Uniforms;
@group(0) @binding(1) var<storage, read> brushes: array<Brush>;
@group(1) @binding(0) var pathAtlasSampler: sampler;
@group(1) @binding(1) var pathAtlasTexture: texture_2d<f32>;
@group(2) @binding(0) var maskSampler: sampler;
@group(2) @binding(1) var maskTexture: texture_2d<f32>;
@group(2) @binding(2) var<uniform> maskSampling: MaskSamplingUniforms;
@group(2) @binding(3) var<uniform> maskChain: MaskChainUniforms;

struct VertexInput {
    @location(0) position: vec2<f32>,
    @location(1) color: vec4<f32>,
    @location(2) texCoord: vec2<f32>,
    @location(3) brushIndex: f32,
    @location(4) shapeSize: vec2<f32>,
    @location(5) cornerRadius: f32,
    @location(6) strokeThickness: f32,
    @location(7) shapeType: f32,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) texCoord: vec2<f32>,
    @location(2) brushIndex: f32,
    @location(3) cornerRadius: f32,
    @location(4) shapeType: f32,
    @location(5) @interpolate(flat) pathPixelMapping: vec3<i32>,
};

@vertex
fn vs_solid_path(input: VertexInput) -> VertexOutput {
    var encodedShapeType = input.shapeType;
    let aliasedEdge = encodedShapeType >= 1000.0;
    if (aliasedEdge) {
        encodedShapeType = encodedShapeType - 1000.0;
    }

    var position = input.position;
    var baseType = encodedShapeType;
    var useGpuTransforms = false;
    var isStatic = false;
    if (encodedShapeType >= 195.0) {
        position = (uniforms.mvp * vec4<f32>(position, 0.0, 1.0)).xy;
        baseType = encodedShapeType - 200.0;
        isStatic = true;
    } else if (encodedShapeType >= 95.0) {
        position = (uniforms.view * vec4<f32>(position, 0.0, 1.0)).xy;
        baseType = encodedShapeType - 100.0;
        useGpuTransforms = true;
    }

    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(position, 0.0, 1.0);
    output.color = input.color;
    output.texCoord = input.texCoord;
    output.brushIndex = input.brushIndex;
    output.cornerRadius = input.cornerRadius;
    output.shapeType = select(baseType, baseType + 1000.0, aliasedEdge);
    if ((input.strokeThickness == -1.0 || input.strokeThickness == -2.0) && !useGpuTransforms && !isStatic) {
        let pixelScale = select(1.0, uniforms.dpiScale, input.strokeThickness == -2.0);
        output.pathPixelMapping = vec3<i32>(vec2<i32>(input.texCoord - input.position * pixelScale), 1);
    } else {
        output.pathPixelMapping = vec3<i32>(0, 0, 0);
    }
    return output;
}

fn rounded_mask_alpha_local(
    local: vec2<f32>,
    dlocalDx: vec2<f32>,
    dlocalDy: vec2<f32>,
    bounds: vec4<f32>,
    radiiX: vec4<f32>,
    radiiY: vec4<f32>) -> f32 {
    let edgeX = max(bounds.x - local.x, local.x - bounds.z);
    let edgeY = max(bounds.y - local.y, local.y - bounds.w);
    let edge = max(edgeX, edgeY);
    let edgeFw = select(
        abs(dlocalDx.y) + abs(dlocalDy.y),
        abs(dlocalDx.x) + abs(dlocalDy.x),
        edgeX >= edgeY);

    var center = vec2<f32>(0.0);
    var radius = vec2<f32>(0.0);
    var usesCorner = false;
    if (local.x < bounds.x + radiiX.x &&
        local.y < bounds.y + radiiY.x) {
        radius = vec2<f32>(radiiX.x, radiiY.x);
        center = vec2<f32>(bounds.x + radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.y &&
               local.y < bounds.y + radiiY.y) {
        radius = vec2<f32>(radiiX.y, radiiY.y);
        center = vec2<f32>(bounds.z - radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.z &&
               local.y > bounds.w - radiiY.z) {
        radius = vec2<f32>(radiiX.z, radiiY.z);
        center = vec2<f32>(bounds.z - radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x < bounds.x + radiiX.w &&
               local.y > bounds.w - radiiY.w) {
        radius = vec2<f32>(radiiX.w, radiiY.w);
        center = vec2<f32>(bounds.x + radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    }

    let safeRadius = max(radius, vec2<f32>(0.000001));
    let delta = local - center;
    let ellipsePoint = delta / safeRadius;
    let ellipse = dot(ellipsePoint, ellipsePoint) - 1.0;
    let ellipseGrad = 2.0 * delta / (safeRadius * safeRadius);
    let ellipseFw = abs(dot(ellipseGrad, dlocalDx)) + abs(dot(ellipseGrad, dlocalDy));
    let implicit = select(edge, ellipse, usesCorner);
    let antialiasWidth = max(select(edgeFw, ellipseFw, usesCorner), 0.0001);
    return clamp(0.5 - implicit / antialiasWidth, 0.0, 1.0);
}

fn analytic_rounded_mask_alpha_for(position: vec2<f32>, sampling: MaskSamplingUniforms) -> f32 {
    let local = vec2<f32>(
        dot(vec3<f32>(position, 1.0), sampling.coordinate0.xyz),
        dot(vec3<f32>(position, 1.0), sampling.coordinate1.xyz));
    if (sampling.options.x == 5.0) {
        let pixel = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.y);
        let overlap = max(min(local + 0.5 * pixel, sampling.bounds.zw) -
            max(local - 0.5 * pixel, sampling.bounds.xy), vec2<f32>(0.0));
        let coverage = clamp(overlap / pixel, vec2<f32>(0.0), vec2<f32>(1.0));
        return coverage.x * coverage.y;
    }
    let dlocalDx = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.x);
    let dlocalDy = vec2<f32>(sampling.coordinate0.y, sampling.coordinate1.y);
    let outerAlpha = rounded_mask_alpha_local(
        local, dlocalDx, dlocalDy, sampling.bounds, sampling.cornerRadiiX, sampling.cornerRadiiY);
    if (sampling.options.x < 2.5) {
        return outerAlpha;
    }
    if (sampling.options.x > 3.5) {
        let innerAlpha = rounded_mask_alpha_local(
            local,
            dlocalDx,
            dlocalDy,
            vec4<f32>(sampling.coordinate0.w, sampling.coordinate1.w, sampling.options.z, sampling.options.w),
            vec4<f32>(0.0),
            vec4<f32>(0.0));
        return outerAlpha * (1.0 - innerAlpha);
    }
    let inset = sampling.options.z;
    let innerBounds = sampling.bounds + vec4<f32>(inset, inset, -inset, -inset);
    let innerAlpha = rounded_mask_alpha_local(
        local,
        dlocalDx,
        dlocalDy,
        innerBounds,
        max(sampling.cornerRadiiX - vec4<f32>(inset), vec4<f32>(0.0)),
        max(sampling.cornerRadiiY - vec4<f32>(inset), vec4<f32>(0.0)));
    return outerAlpha * (1.0 - innerAlpha);
}

fn sample_mask_alpha(position: vec2<f32>) -> f32 {
    if (maskSampling.options.x < 0.5) {
        return 1.0;
    }
    let targetPosition = position + uniforms.renderOrigin;
    if (maskSampling.options.x > 1.5) {
        return analytic_rounded_mask_alpha_for(targetPosition, maskSampling) *
            maskSampling.options.y;
    }
    var uv = (targetPosition - maskSampling.coordinate0.xy) * maskSampling.coordinate1.xy;
    if (maskSampling.options.z > 0.5) {
        uv = vec2<f32>(
            dot(vec3<f32>(targetPosition, 1.0), maskSampling.coordinate0.xyz),
            dot(vec3<f32>(targetPosition, 1.0), maskSampling.coordinate1.xyz));
    }
    let sample = textureSample(maskTexture, maskSampler, clamp(uv, vec2<f32>(0.0), vec2<f32>(1.0)));
    let sampled = select(sample.r, sample.a, maskSampling.options.w > 1.5);
    let inside = all(uv >= vec2<f32>(0.0)) && all(uv <= vec2<f32>(1.0));
    let textureOpacity = select(1.0, maskSampling.options.y, maskSampling.options.w > 0.5);
    return select(0.0, sampled * textureOpacity, inside);
}

fn sample_mask_chain_alpha(position: vec2<f32>) -> f32 {
    let targetPosition = position + uniforms.renderOrigin;
    var alpha = 1.0;
    for (var index = 0u; index < 3u; index++) {
        let sampling = maskChain.masks[index];
        if (sampling.options.x > 1.5) {
            alpha *= analytic_rounded_mask_alpha_for(targetPosition, sampling) * sampling.options.y;
        }
    }
    return alpha;
}

fn solid_path_fs(input: VertexOutput, maskAlpha: f32) -> vec4<f32> {
    let atlasCoordDx = dpdx(input.texCoord);
    let atlasCoordDy = dpdy(input.texCoord);
    let aliasedEdge = input.shapeType >= 1000.0;
    let pathAtlasDims = textureDimensions(pathAtlasTexture);
    let pathAtlasSize = vec2<f32>(f32(pathAtlasDims.x), f32(pathAtlasDims.y));
    let pathAtlasCoord = input.texCoord / pathAtlasSize;
    let pathAtlasCoordDx = atlasCoordDx / pathAtlasSize;
    let pathAtlasCoordDy = atlasCoordDy / pathAtlasSize;
    var coverage: f32;
    if (input.pathPixelMapping.z != 0) {
        coverage = textureLoad(
            pathAtlasTexture,
            vec2<i32>(input.position.xy + uniforms.renderOrigin) + input.pathPixelMapping.xy,
            0).r;
    } else {
        coverage = textureSampleGrad(
            pathAtlasTexture,
            pathAtlasSampler,
            pathAtlasCoord,
            pathAtlasCoordDx,
            pathAtlasCoordDy).r;
    }
    let coverageGamma = select(1.0, input.cornerRadius, input.cornerRadius > 0.0);
    let selectedCoverage = select(pow(max(coverage, 0.0), coverageGamma), coverage, coverageGamma == 1.0);
    let shapeAlpha = select(selectedCoverage, select(0.0, 1.0, coverage >= 0.5), aliasedEdge);
    if (shapeAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    let opacity = brushes[u32(round(input.brushIndex))].opacity;
    return vec4<f32>(input.color.rgb, input.color.a * opacity * shapeAlpha * maskAlpha);
}

@fragment
fn fs_solid_path_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return solid_path_fs(input, 1.0);
}

@fragment
fn fs_solid_path_masked(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = solid_path_fs(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    return color;
}

@fragment
fn fs_solid_path_masked_premultiplied(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = solid_path_fs(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_solid_path_chain(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy) *
        sample_mask_chain_alpha(input.position.xy);
    let color = solid_path_fs(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    return color;
}
