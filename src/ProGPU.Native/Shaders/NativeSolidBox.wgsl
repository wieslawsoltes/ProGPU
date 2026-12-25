// Algorithm: Compact 64-byte instanced solid rectangle, 4-corner rounded-rectangle, ellipse, and shadow fill/stroke shader with inline storage-buffer analytic clipping.
// Time complexity: O(1) per vertex and fragment (plus O(k) for k in 0..4 inline clips).
// Space complexity: 64 bytes per instance (full f32 color + f16-packed 4-corner radii & stroke/pad), zero index buffer.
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
@group(0) @binding(1) var<storage, read> analyticClips: array<NativeMaskSampling>;

struct BoxInstance {
    @builtin(vertex_index) vertexIndex: u32,
    @location(0) centerHalf: vec4<f32>,
    @location(1) axes: vec4<f32>,
    @location(2) color: vec4<f32>,
    @location(3) radiiPacked: vec2<u32>,
    @location(4) paramsPacked: u32,
    @location(5) clipFlags: u32,
};

struct BoxVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) color: vec4<f32>,
    @location(1) localCoord: vec2<f32>,
    @location(2) @interpolate(flat) halfSize: vec2<f32>,
    @location(3) @interpolate(flat) radii: vec4<f32>,
    @location(4) @interpolate(flat) strokeThickness: f32,
    @location(5) @interpolate(flat) clipFlags: u32,
};

fn shadow_erf(value: vec2<f32>) -> vec2<f32> {
    let s = sign(value);
    let a = abs(value);
    var r = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
    r = r * r;
    return s - s / (r * r);
}

fn shadow_row_coverage(x: f32, y: f32, sigma: f32, corner: f32, halfSize: vec2<f32>) -> f32 {
    let delta = min(halfSize.y - corner - abs(y), 0.0);
    let curved = halfSize.x - corner + sqrt(max(0.0, corner * corner - delta * delta));
    let integral = 0.5 + 0.5 * shadow_erf(
        (vec2<f32>(x) + vec2<f32>(-curved, curved)) * (0.70710678 / sigma));
    return integral.y - integral.x;
}

fn blurred_rounded_box_coverage(point: vec2<f32>, halfSize: vec2<f32>, corner: f32, sigma: f32) -> f32 {
    let low = point.y - halfSize.y;
    let high = point.y + halfSize.y;
    let start = clamp(-3.0 * sigma, low, high);
    let end = clamp(3.0 * sigma, low, high);
    let step = (end - start) * 0.25;
    var y = start + step * 0.5;
    var value = 0.0;
    let weight = step / (2.50662827 * sigma);
    for (var index = 0; index < 4; index = index + 1) {
        value = value + shadow_row_coverage(point.x, point.y - y, sigma, corner, halfSize) *
            exp(-(y * y) / (2.0 * sigma * sigma)) * weight;
        y = y + step;
    }
    return clamp(value, 0.0, 1.0);
}

// PROGPU_ACO_PROFILE: fp16_color_math=true, scalarize_uniforms=true, wave64_vgpr_budget=28
fn box_distance_gradient(coordinate: vec2<f32>, halfSize: vec2<f32>, cornerRadius: f32) -> vec3<f32> {
    let q = abs(coordinate) - (halfSize - vec2<f32>(cornerRadius));
    let outside = max(q, vec2<f32>(0.0));
    let outsideLength = length(outside);
    let distance = outsideLength + min(max(q.x, q.y), 0.0) - cornerRadius;
    let coordinateSign = select(vec2<f32>(-1.0), vec2<f32>(1.0), coordinate >= vec2<f32>(0.0));
    let safeOutsideLength = max(outsideLength, 0.000001);
    let cornerGradient = (outside / safeOutsideLength) * coordinateSign;
    let edgeGradient = select(vec2<f32>(0.0, coordinateSign.y), vec2<f32>(coordinateSign.x, 0.0), q.x >= q.y);
    let gradient = select(edgeGradient, cornerGradient, outsideLength > 0.000001);
    return vec3<f32>(distance, gradient);
}

fn ellipse_distance_gradient(coordinate: vec2<f32>, halfSize: vec2<f32>) -> vec3<f32> {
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
fn vs_main(input: BoxInstance) -> BoxVertexOutput {
    let sx = select(-1.0, 1.0, input.vertexIndex == 1u || input.vertexIndex == 2u || input.vertexIndex == 3u);
    let sy = select(-1.0, 1.0, input.vertexIndex >= 2u && input.vertexIndex <= 4u);
    let sign = vec2<f32>(sx, sy);

    let halfSize = input.centerHalf.zw;
    let params = unpack2x16float(input.paramsPacked);
    let pad = params.y;
    let local = sign * (halfSize + vec2<f32>(pad));
    let axisX = input.axes.xy;
    let axisY = input.axes.zw;
    var worldPos = input.centerHalf.xy + local.x * axisX + local.y * axisY;
    if ((input.clipFlags & 0x20000000u) != 0u) {
        worldPos = (uniforms.mvp * vec4<f32>(worldPos, 0.0, 1.0)).xy;
    }

    var out: BoxVertexOutput;
    out.position = uniforms.projection * vec4<f32>(worldPos, 0.0, 1.0);
    out.color = input.color;
    out.localCoord = local;
    out.halfSize = halfSize;
    out.radii = vec4<f32>(unpack2x16float(input.radiiPacked.x), unpack2x16float(input.radiiPacked.y));
    out.strokeThickness = params.x;
    out.clipFlags = input.clipFlags;
    return out;
}

@fragment
fn fs_main(input: BoxVertexOutput) -> @location(0) vec4<f32> {
    let localDx = dpdx(input.localCoord);
    let localDy = dpdy(input.localCoord);
    let strokeThickness = input.strokeThickness;
    let aliasedEdge = (input.clipFlags & 0x10000000u) != 0u;
    let isEllipse = (input.clipFlags & 0x40000000u) != 0u;
    let isShadow = (input.clipFlags & 0x80000000u) != 0u;
    let clipPacked = input.clipFlags & 0x0FFFFFFFu;
    let maxRadius = max(max(input.radii.x, input.radii.y), max(input.radii.z, input.radii.w));

    var shapeAlpha: f32;
    if (isShadow) {
        shapeAlpha = blurred_rounded_box_coverage(
            input.localCoord,
            input.halfSize,
            input.radii.x,
            max(strokeThickness, 0.0001));
    } else if (!isEllipse && maxRadius <= 0.0 && strokeThickness <= 0.0) {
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
            dg = ellipse_distance_gradient(input.localCoord, input.halfSize);
        } else {
            let rx = select(input.radii.xw, input.radii.yz, input.localCoord.x >= 0.0);
            let cornerRadius = select(rx.x, rx.y, input.localCoord.y >= 0.0);
            dg = box_distance_gradient(input.localCoord, input.halfSize, cornerRadius);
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

@fragment
fn fs_opaque(input: BoxVertexOutput) -> @location(0) vec4<f32> {
    return input.color;
}
