// Algorithm: Compact 32-byte GPU-expanded instanced stroke segment shader with analytic SDF anti-aliasing, round/flat/square caps, and inline storage-buffer analytic clipping.
// Time complexity: O(1) per vertex and fragment (zero CPU join/cap triangulation).
// Space complexity: 32 bytes per segment instance, zero index buffer.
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

struct StrokeInstance {
    @builtin(vertex_index) vertexIndex: u32,
    @location(0) endpoints: vec4<f32>,
    @location(1) colorRgba8: u32,
    @location(2) halfWidth: f32,
    @location(3) capsFlags: u32,
    @location(4) clipPacked: u32,
};

struct StrokeVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) color: vec4<f32>,
    @location(1) localPos: vec2<f32>,
    @location(2) @interpolate(flat) segParams: vec2<f32>,
    @location(3) @interpolate(flat) capsFlags: u32,
    @location(4) @interpolate(flat) clipPacked: u32,
};

@vertex
fn vs_main(input: StrokeInstance) -> StrokeVertexOutput {
    let p0 = input.endpoints.xy;
    let p1 = input.endpoints.zw;
    let delta = p1 - p0;
    let segLen = length(delta);
    let dir = select(vec2<f32>(1.0, 0.0), delta / max(segLen, 0.000001), segLen > 0.000001);
    let perp = vec2<f32>(-dir.y, dir.x);

    let halfWidth = max(input.halfWidth, 0.0);
    // Coverage reaches 0.0 at dist >= 0.5 / dpiScale; 0.75 px pad covers 100% of AA fringe with 2x less overdraw.
    let aaPad = 0.75 / max(uniforms.dpiScale, 1.0);
    let extentY = halfWidth + aaPad;
    let startCap = input.capsFlags & 3u;
    let endCap = (input.capsFlags >> 2u) & 3u;
    let startExt = select(aaPad, extentY, startCap != 0u);
    let endExt = select(aaPad, extentY, endCap != 0u);

    var u = -startExt;
    var v = -extentY;
    if (input.vertexIndex == 1u) {
        u = segLen + endExt;
        v = -extentY;
    } else if (input.vertexIndex == 2u || input.vertexIndex == 3u) {
        u = segLen + endExt;
        v = extentY;
    } else if (input.vertexIndex == 4u) {
        u = -startExt;
        v = extentY;
    }

    var worldPos = p0 + dir * u + perp * v;
    if ((input.capsFlags & 32u) != 0u) {
        worldPos = (uniforms.mvp * vec4<f32>(worldPos, 0.0, 1.0)).xy;
    }

    var out: StrokeVertexOutput;
    out.position = uniforms.projection * vec4<f32>(worldPos, 0.0, 1.0);
    out.color = unpack4x8unorm(input.colorRgba8);
    out.localPos = vec2<f32>(u, v);
    out.segParams = vec2<f32>(segLen, halfWidth);
    out.capsFlags = input.capsFlags;
    out.clipPacked = input.clipPacked;
    return out;
}

@fragment
fn fs_main(input: StrokeVertexOutput) -> @location(0) vec4<f32> {
    let segLen = input.segParams.x;
    let halfWidth = input.segParams.y;
    let startCap = input.capsFlags & 3u;
    let endCap = (input.capsFlags >> 2u) & 3u;
    let aliasedEdge = (input.capsFlags & 16u) != 0u;

    // ProGPU-Lean: analytic_grad_preserves_fw — evaluate localPos derivatives in uniform
    // control flow before folding across abs(localPos.y), preventing 2x2 quad cancellation.
    let localDx = dpdx(input.localPos);
    let localDy = dpdy(input.localPos);

    let u = input.localPos.x;
    let v = abs(input.localPos.y);
    let signV = select(1.0, -1.0, input.localPos.y < 0.0);
    var dist: f32;
    var grad: vec2<f32>;
    if (u < 0.0) {
        if (startCap == 2u) {
            let p = vec2<f32>(u, input.localPos.y);
            let r = length(p);
            dist = r - halfWidth;
            grad = select(vec2<f32>(-1.0, 0.0), p / max(r, 0.0001), r > 0.0001);
        } else if (startCap == 1u) {
            let du = -u - halfWidth;
            let dv = v - halfWidth;
            dist = max(du, dv);
            grad = select(vec2<f32>(0.0, signV), vec2<f32>(-1.0, 0.0), du >= dv);
        } else {
            let du = -u;
            let dv = v - halfWidth;
            dist = max(du, dv);
            grad = select(vec2<f32>(0.0, signV), vec2<f32>(-1.0, 0.0), du >= dv);
        }
    } else if (u > segLen) {
        let du = u - segLen;
        if (endCap == 2u) {
            let p = vec2<f32>(du, input.localPos.y);
            let r = length(p);
            dist = r - halfWidth;
            grad = select(vec2<f32>(1.0, 0.0), p / max(r, 0.0001), r > 0.0001);
        } else if (endCap == 1u) {
            let dx = du - halfWidth;
            let dv = v - halfWidth;
            dist = max(dx, dv);
            grad = select(vec2<f32>(0.0, signV), vec2<f32>(1.0, 0.0), dx >= dv);
        } else {
            let dv = v - halfWidth;
            dist = max(du, dv);
            grad = select(vec2<f32>(0.0, signV), vec2<f32>(1.0, 0.0), du >= dv);
        }
    } else {
        dist = v - halfWidth;
        grad = vec2<f32>(0.0, signV);
    }

    let gdx = dot(grad, localDx);
    let gdy = dot(grad, localDy);
    let fw = max(
        select(select(length(vec2<f32>(gdx, gdy)), abs(gdx), gdy == 0.0), abs(gdy), gdx == 0.0),
        0.0001);
    let aaAlpha = clamp(0.5 - dist / fw, 0.0, 1.0);
    let aliasedAlpha = select(0.0, 1.0, dist <= 0.0);
    let shapeAlpha = select(aaAlpha, aliasedAlpha, aliasedEdge);
    let maskAlpha = sample_inline_analytic_clip_alpha(input.position.xy, uniforms.renderOrigin, input.clipPacked);
    let finalAlpha = input.color.a * shapeAlpha * maskAlpha;
    if (finalAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(input.color.rgb, finalAlpha);
}
