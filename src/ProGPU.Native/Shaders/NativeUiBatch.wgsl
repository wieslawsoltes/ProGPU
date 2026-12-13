// Algorithm: Compact 32-byte unified 2D UI instanced batch shader combining axis-aligned solid
// boxes (rectangles, uniform rounded rectangles, ellipses, Gaussian drop shadows) and upright
// atlas glyphs in a single render pipeline with zero byte overhead vs TextUpright (32B/instance).
// Time complexity: O(1) per vertex and fragment (plus O(k) for k in 0..4 inline clips).
// Space complexity: 32 bytes per instance (2x smaller than 64-byte solid box, 1:1 with upright glyph).
struct TextStyle {
    color: vec4<f32>,
    textRenderingMode: u32,
    pad0: u32,
    pad1: u32,
    pad2: u32,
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

@group(0) @binding(0) var<uniform> uniforms: Uniforms;
@group(0) @binding(1) var<storage, read> textStyles: array<TextStyle>;
@group(0) @binding(2) var<storage, read> analyticClips: array<NativeMaskSampling>;

@group(1) @binding(0) var atlasSampler: sampler;
@group(1) @binding(1) var atlasTexture: texture_2d<f32>;
@group(1) @binding(2) var colorAtlasTexture: texture_2d<f32>;

struct UiBatchInstance {
    @builtin(vertex_index) vertexIndex: u32,
    @location(0) a0: vec4<f32>,
    @location(1) u0: u32,
    @location(2) u1: u32,
    @location(3) clipFlags: u32,
    @location(4) mode: u32,
};

struct UiBatchVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) color: vec4<f32>,
    @location(1) localCoord: vec2<f32>,
    @location(2) @interpolate(flat) halfSize: vec2<f32>,
    @location(3) @interpolate(flat) extra: vec4<f32>,
    @location(4) @interpolate(flat) params: vec2<f32>,
    @location(5) @interpolate(flat) clipFlags: u32,
    @location(6) @interpolate(flat) modeFlags: u32,
};

fn ui_shadow_erf(value: vec2<f32>) -> vec2<f32> {
    let s = sign(value);
    let a = abs(value);
    var r = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
    r = r * r;
    return s - s / (r * r);
}

fn ui_shadow_row_coverage(x: f32, y: f32, sigma: f32, corner: f32, halfSize: vec2<f32>) -> f32 {
    let delta = min(halfSize.y - corner - abs(y), 0.0);
    let curved = halfSize.x - corner + sqrt(max(0.0, corner * corner - delta * delta));
    let integral = 0.5 + 0.5 * ui_shadow_erf(
        (vec2<f32>(x) + vec2<f32>(-curved, curved)) * (0.70710678 / sigma));
    return integral.y - integral.x;
}

fn ui_blurred_rounded_box_coverage(point: vec2<f32>, halfSize: vec2<f32>, corner: f32, sigma: f32) -> f32 {
    let low = point.y - halfSize.y;
    let high = point.y + halfSize.y;
    let start = clamp(-3.0 * sigma, low, high);
    let end = clamp(3.0 * sigma, low, high);
    let step = (end - start) * 0.25;
    var y = start + step * 0.5;
    var value = 0.0;
    let weight = step / (2.50662827 * sigma);
    for (var index = 0; index < 4; index = index + 1) {
        value = value + ui_shadow_row_coverage(point.x, point.y - y, sigma, corner, halfSize) *
            exp(-(y * y) / (2.0 * sigma * sigma)) * weight;
        y = y + step;
    }
    return clamp(value, 0.0, 1.0);
}

fn ui_box_distance_gradient(coordinate: vec2<f32>, halfSize: vec2<f32>, cornerRadius: f32) -> vec3<f32> {
    let q = abs(coordinate) - (halfSize - vec2<f32>(cornerRadius));
    let outside = max(q, vec2<f32>(0.0));
    let outsideLength = length(outside);
    let distance = outsideLength + min(max(q.x, q.y), 0.0) - cornerRadius;
    let coordinateSign = select(vec2<f32>(-1.0), vec2<f32>(1.0), coordinate >= vec2<f32>(0.0));
    var gradient: vec2<f32>;
    if (outsideLength > 0.000001) {
        gradient = (outside / outsideLength) * coordinateSign;
    } else {
        gradient = select(vec2<f32>(0.0, coordinateSign.y), vec2<f32>(coordinateSign.x, 0.0), q.x >= q.y);
    }
    return vec3<f32>(distance, gradient);
}

fn ui_ellipse_distance_gradient(coordinate: vec2<f32>, halfSize: vec2<f32>) -> vec3<f32> {
    let rx = halfSize.x;
    let ry = halfSize.y;
    if (rx <= 0.0001 || ry <= 0.0001) {
        return vec3<f32>(-1.0, 1.0, 0.0);
    }
    if (abs(rx - ry) <= 0.0001) {
        let len = length(coordinate);
        let grad = select(vec2<f32>(1.0, 0.0), coordinate / len, len > 0.000001);
        return vec3<f32>(len - rx, grad);
    }
    let invRx2 = 1.0 / (rx * rx);
    let invRy2 = 1.0 / (ry * ry);
    let value = coordinate.x * coordinate.x * invRx2 + coordinate.y * coordinate.y * invRy2;
    let gradRaw = vec2<f32>(2.0 * coordinate.x * invRx2, 2.0 * coordinate.y * invRy2);
    let gradLen = max(length(gradRaw), 0.0001);
    return vec3<f32>((value - 1.0) / gradLen, gradRaw / gradLen);
}

@vertex
fn vs_main(input: UiBatchInstance) -> UiBatchVertexOutput {
    var out: UiBatchVertexOutput;
    if (input.mode != 0u) {
        // Upright glyph: a0=(posX, posY, atlasMinX, atlasMinY), u0=atlasWH, u1=stylePacked
        var local_uv = vec2<f32>(0.0, 0.0);
        if (input.vertexIndex == 1u) {
            local_uv = vec2<f32>(1.0, 0.0);
        } else if (input.vertexIndex == 2u || input.vertexIndex == 4u) {
            local_uv = vec2<f32>(1.0, 1.0);
        } else if (input.vertexIndex == 5u) {
            local_uv = vec2<f32>(0.0, 1.0);
        }
        let posXY = input.a0.xy;
        let atlasMin = input.a0.zw;
        let atlasSizePx = vec2<f32>(f32(input.u0 & 0xFFFFu), f32(input.u0 >> 16u));
        let atlasMax = atlasMin + atlasSizePx;
        let logicalSize = atlasSizePx / max(uniforms.dpiScale, 0.25);
        let finalPosLogical = posXY + local_uv * logicalSize;

        let styleIndex = input.u1 & 0xFFFFFu;
        let coverageTransfer = f32((input.u1 >> 20u) & 0xFFu);
        let style = textStyles[styleIndex];
        let aliasedText = style.textRenderingMode == 1u;

        let physicalOrigin = posXY * uniforms.dpiScale;
        let canonical = select(0u, 1u, uniforms.pad0 == -1.0 && all(atlasSizePx > vec2<f32>(0.0)));

        out.position = uniforms.projection * vec4<f32>(finalPosLogical, 0.0, 1.0);
        out.color = style.color;
        out.localCoord = mix(atlasMin, atlasMax, local_uv);
        out.halfSize = physicalOrigin;
        out.extra = vec4<f32>(atlasMin + vec2<f32>(0.5), atlasMax - vec2<f32>(0.5));
        out.params = vec2<f32>(
            select(1.15, -coverageTransfer, coverageTransfer > 0.0),
            select(1.43, -1.43, aliasedText));
        out.clipFlags = input.clipFlags;
        out.modeFlags = 1u | (canonical << 1u);
        return out;
    }

    // Axis-aligned solid box / uniform rrect / ellipse / shadow:
    // a0=(cx, cy, hw, hh), u0=color_rgba8, u1=pack2x16(cornerRadius, strokeOrSigma)
    var sign = vec2<f32>(-1.0, -1.0);
    if (input.vertexIndex == 1u) {
        sign = vec2<f32>(1.0, -1.0);
    } else if (input.vertexIndex == 2u || input.vertexIndex == 3u) {
        sign = vec2<f32>(1.0, 1.0);
    } else if (input.vertexIndex == 4u) {
        sign = vec2<f32>(-1.0, 1.0);
    }

    let halfSize = input.a0.zw;
    let crStroke = unpack2x16float(input.u1);
    let cornerRadius = crStroke.x;
    let strokeThickness = crStroke.y;
    let isShadow = (input.clipFlags & 0x80000000u) != 0u;
    let aaPad = 1.5 / max(uniforms.dpiScale, 0.25);
    let pad = select(strokeThickness * 0.5, strokeThickness * 3.0, isShadow) + aaPad;
    let local = sign * (halfSize + vec2<f32>(pad));
    var worldPos = input.a0.xy + local;
    if ((input.clipFlags & 0x20000000u) != 0u) {
        worldPos = (uniforms.mvp * vec4<f32>(worldPos, 0.0, 1.0)).xy;
    }

    out.position = uniforms.projection * vec4<f32>(worldPos, 0.0, 1.0);
    out.color = unpack4x8unorm(input.u0);
    out.localCoord = local;
    out.halfSize = halfSize;
    out.extra = vec4<f32>(cornerRadius, strokeThickness, 0.0, 0.0);
    out.params = vec2<f32>(cornerRadius, strokeThickness);
    out.clipFlags = input.clipFlags;
    out.modeFlags = 0u;
    return out;
}

@fragment
fn fs_main(input: UiBatchVertexOutput) -> @location(0) vec4<f32> {
    let localDx = dpdx(input.localCoord);
    let localDy = dpdy(input.localCoord);
    let clipPacked = input.clipFlags & 0x0FFFFFFFu;

    if ((input.modeFlags & 1u) != 0u) {
        let maskAlpha = sample_inline_analytic_clip_alpha(input.position.xy, uniforms.renderOrigin, clipPacked);
        if (maskAlpha <= 0.0) {
            discard;
        }
        let canonical = (input.modeFlags >> 1u) & 1u;
        let atlasMin = input.extra.xy - vec2<f32>(0.5);
        let texCoord = select(
            input.localCoord,
            atlasMin + (input.position.xy - input.halfSize),
            canonical == 1u);
        let coverageDims = textureDimensions(atlasTexture);
        let atlasSize = vec2<f32>(f32(coverageDims.x), f32(coverageDims.y));
        let atlasCoord = clamp(texCoord, input.extra.xy, input.extra.zw) / atlasSize;
        let gradDx = select(localDx / atlasSize, vec2<f32>(1.0 / atlasSize.x, 0.0), canonical == 1u);
        let gradDy = select(localDy / atlasSize, vec2<f32>(0.0, 1.0 / atlasSize.y), canonical == 1u);
        let alpha = textureSampleGrad(atlasTexture, atlasSampler, atlasCoord, gradDx, gradDy).r;
        let aliasedText = input.params.y < 0.0;
        let gamma = abs(input.params.y);
        let grayscaleAlpha = text_coverage_to_alpha(alpha, input.params.x, gamma, aliasedText);
        return vec4<f32>(input.color.rgb, input.color.a * grayscaleAlpha * maskAlpha);
    }

    let cornerRadius = input.params.x;
    let strokeThickness = input.params.y;
    let aliasedEdge = (input.clipFlags & 0x10000000u) != 0u;
    let isEllipse = (input.clipFlags & 0x40000000u) != 0u;
    let isShadow = (input.clipFlags & 0x80000000u) != 0u;

    var shapeAlpha: f32;
    if (isShadow) {
        shapeAlpha = ui_blurred_rounded_box_coverage(
            input.localCoord,
            input.halfSize,
            cornerRadius,
            max(strokeThickness, 0.0001));
    } else if (!isEllipse && cornerRadius <= 0.0 && strokeThickness <= 0.0) {
        let edgeDistance = abs(input.localCoord) - input.halfSize;
        let edgeWidth = max(
            vec2<f32>(
                select(length(vec2<f32>(localDx.x, localDy.x)), abs(localDx.x), localDy.x == 0.0),
                select(length(vec2<f32>(localDx.y, localDy.y)), abs(localDy.y), localDx.y == 0.0)),
            vec2<f32>(0.0001));
        let aaCov = vec2<f32>(1.0) - smoothstep(-0.5 * edgeWidth, 0.5 * edgeWidth, edgeDistance);
        let aliasedCov = select(vec2<f32>(0.0), vec2<f32>(1.0), edgeDistance <= vec2<f32>(0.0));
        let cov = select(aaCov, aliasedCov, aliasedEdge);
        shapeAlpha = cov.x * cov.y;
    } else {
        var dg: vec3<f32>;
        if (isEllipse) {
            dg = ui_ellipse_distance_gradient(input.localCoord, input.halfSize);
        } else {
            dg = ui_box_distance_gradient(input.localCoord, input.halfSize, cornerRadius);
        }
        let d = dg.x;
        let grad = dg.yz;
        let strokeDist = abs(d) - strokeThickness * 0.5;
        let shapeDist = select(d, strokeDist, strokeThickness > 0.0);
        let gdx = dot(grad, localDx);
        let gdy = dot(grad, localDy);
        let fw = max(
            select(select(length(vec2<f32>(gdx, gdy)), abs(gdx), gdy == 0.0), abs(gdy), gdx == 0.0),
            0.0001);
        let aaAlpha = 1.0 - smoothstep(-0.5 * fw, 0.5 * fw, shapeDist);
        let aliasedAlpha = select(0.0, 1.0, shapeDist <= 0.0);
        shapeAlpha = select(aaAlpha, aliasedAlpha, aliasedEdge);
    }

    let maskAlpha = sample_inline_analytic_clip_alpha(input.position.xy, uniforms.renderOrigin, clipPacked);
    let finalAlpha = input.color.a * shapeAlpha * maskAlpha;
    if (finalAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(input.color.rgb, finalAlpha);
}
