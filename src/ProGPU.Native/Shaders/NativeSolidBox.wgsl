// Algorithm: Compact 64-byte instanced solid rectangle and uniform circular rounded-rectangle fill/stroke shader with inline storage-buffer analytic clipping.
// Time complexity: O(1) per vertex and fragment (plus O(k) for k in 0..4 inline clips).
// Space complexity: 64 bytes per instance, zero index buffer.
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
    @location(3) params: vec3<f32>,
    @location(4) clipFlags: u32,
};

struct BoxVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) color: vec4<f32>,
    @location(1) localCoord: vec2<f32>,
    @location(2) @interpolate(flat) halfSize: vec2<f32>,
    @location(3) @interpolate(flat) params: vec2<f32>,
    @location(4) @interpolate(flat) clipFlags: u32,
};

fn box_distance_gradient(coordinate: vec2<f32>, halfSize: vec2<f32>, cornerRadius: f32) -> vec3<f32> {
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
    var sign = vec2<f32>(-1.0, -1.0);
    if (input.vertexIndex == 1u) {
        sign = vec2<f32>(1.0, -1.0);
    } else if (input.vertexIndex == 2u || input.vertexIndex == 3u) {
        sign = vec2<f32>(1.0, 1.0);
    } else if (input.vertexIndex == 4u) {
        sign = vec2<f32>(-1.0, 1.0);
    }

    let halfSize = input.centerHalf.zw;
    let pad = input.params.z;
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
    out.params = input.params.xy;
    out.clipFlags = input.clipFlags;
    return out;
}

@fragment
fn fs_main(input: BoxVertexOutput) -> @location(0) vec4<f32> {
    let localDx = dpdx(input.localCoord);
    let localDy = dpdy(input.localCoord);
    let cornerRadius = input.params.x;
    let strokeThickness = input.params.y;
    let aliasedEdge = (input.clipFlags & 0x10000000u) != 0u;
    let isEllipse = (input.clipFlags & 0x40000000u) != 0u;
    let clipPacked = input.clipFlags & 0x0FFFFFFFu;

    var shapeAlpha: f32;
    if (!isEllipse && cornerRadius <= 0.0 && strokeThickness <= 0.0) {
        let edgeDistance = abs(input.localCoord) - input.halfSize;
        let edgeWidth = max(
            vec2<f32>(
                select(length(vec2<f32>(localDx.x, localDy.x)), abs(localDx.x), localDy.x == 0.0),
                select(length(vec2<f32>(localDx.y, localDy.y)), abs(localDy.y), localDx.y == 0.0)),
            vec2<f32>(0.0001));
        let aaCov = select(
            clamp(vec2<f32>(0.5) - edgeDistance / edgeWidth, vec2<f32>(0.0), vec2<f32>(1.0)),
            vec2<f32>(1.0),
            edgeDistance <= -0.5 * edgeWidth);
        let aliasedCov = select(vec2<f32>(0.0), vec2<f32>(1.0), edgeDistance <= vec2<f32>(0.0));
        let cov = select(aaCov, aliasedCov, aliasedEdge);
        shapeAlpha = cov.x * cov.y;
    } else {
        let dg = select(
            box_distance_gradient(input.localCoord, input.halfSize, cornerRadius),
            ellipse_distance_gradient(input.localCoord, input.halfSize),
            isEllipse);
        let d = dg.x;
        let grad = dg.yz;
        let strokeDist = abs(d) - strokeThickness * 0.5;
        let shapeDist = select(d, strokeDist, strokeThickness > 0.0);
        let gdx = dot(grad, localDx);
        let gdy = dot(grad, localDy);
        let fw = max(
            select(select(length(vec2<f32>(gdx, gdy)), abs(gdx), gdy == 0.0), abs(gdy), gdx == 0.0),
            0.0001);
        let aaAlpha = select(clamp(0.5 - shapeDist / fw, 0.0, 1.0), 1.0, shapeDist <= -0.5 * fw);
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
