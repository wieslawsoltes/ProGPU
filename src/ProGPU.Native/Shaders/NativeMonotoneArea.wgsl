// Algorithm: 48-byte GPU-instanced analytical monotone-X area trapezoid shader with exact sloped-edge interval AA, linear gradient evaluation, and inline storage-buffer analytic clipping.
// Prefixed with NativeAnalyticClipCommon.wgsl.
// Time complexity: O(1) per vertex and fragment (eliminates compute path rasterization and atlas staging for monotone linear area fills).
// Space complexity: 48 bytes per trapezoid segment instance, zero index buffer.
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

struct MonotoneAreaInstance {
    @builtin(vertex_index) vertexIndex: u32,
    @location(0) topSegment: vec4<f32>,
    @location(1) gradPlane: vec4<f32>,
    @location(2) color0Rgba8: u32,
    @location(3) color1Rgba8: u32,
    @location(4) flags: u32,
    @location(5) clipPacked: u32,
};

struct MonotoneAreaVertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) worldPos: vec2<f32>,
    @location(1) @interpolate(flat) topSegment: vec4<f32>,
    @location(2) @interpolate(flat) gradPlane: vec4<f32>,
    @location(3) @interpolate(flat) color0: vec4<f32>,
    @location(4) @interpolate(flat) color1: vec4<f32>,
    @location(5) @interpolate(flat) flags: u32,
    @location(6) @interpolate(flat) clipPacked: u32,
};

@vertex
fn vs_main(input: MonotoneAreaInstance) -> MonotoneAreaVertexOutput {
    let x0 = input.topSegment.x;
    let y0 = input.topSegment.y;
    let x1 = input.topSegment.z;
    let y1 = input.topSegment.w;
    let baseY = input.gradPlane.w;

    let aaPad = 0.75 / max(uniforms.dpiScale, 1.0);
    // Pad only exterior vertical ends so interior shared seams x_i obey the
    // GPU top-left fill rule with zero overlap and zero cracks.
    let leftPad = select(0.0, aaPad, (input.flags & 1u) != 0u);
    let rightPad = select(0.0, aaPad, (input.flags & 2u) != 0u);
    let minX = x0 - leftPad;
    let maxX = x1 + rightPad;
    let minY = min(min(y0, y1), baseY) - aaPad;
    let maxY = max(max(y0, y1), baseY) + aaPad;

    var pos = vec2<f32>(minX, minY);
    if (input.vertexIndex == 1u) {
        pos = vec2<f32>(maxX, minY);
    } else if (input.vertexIndex == 2u || input.vertexIndex == 3u) {
        pos = vec2<f32>(maxX, maxY);
    } else if (input.vertexIndex == 4u) {
        pos = vec2<f32>(minX, maxY);
    }

    var screenPos = pos;
    if ((input.flags & 32u) != 0u) {
        screenPos = (uniforms.mvp * vec4<f32>(pos, 0.0, 1.0)).xy;
    }

    var out: MonotoneAreaVertexOutput;
    out.position = uniforms.projection * vec4<f32>(screenPos, 0.0, 1.0);
    out.worldPos = pos;
    out.topSegment = input.topSegment;
    out.gradPlane = input.gradPlane;
    out.color0 = unpack4x8unorm(input.color0Rgba8);
    out.color1 = unpack4x8unorm(input.color1Rgba8);
    out.flags = input.flags;
    out.clipPacked = input.clipPacked;
    return out;
}

@fragment
fn fs_main(input: MonotoneAreaVertexOutput) -> @location(0) vec4<f32> {
    let x0 = input.topSegment.x;
    let y0 = input.topSegment.y;
    let x1 = input.topSegment.z;
    let y1 = input.topSegment.w;
    let baseY = input.gradPlane.w;
    let dx = max(x1 - x0, 0.000001);
    let dy = y1 - y0;
    let invLen = inverseSqrt(dx * dx + dy * dy);
    let invPixel = max(uniforms.dpiScale, 1.0);
    let topBelowBase = (input.flags & 4u) != 0u;
    let aliased = (input.flags & 8u) != 0u;

    // Signed inward distance to the sloped boundary and the horizontal baseline.
    let rawSlope = ((input.worldPos.y - y0) * dx - (input.worldPos.x - x0) * dy) * invLen;
    let dSlope = select(rawSlope, -rawSlope, topBelowBase);
    let dBase = select(baseY - input.worldPos.y, input.worldPos.y - baseY, topBelowBase);

    let covSlope = select(
        clamp(0.5 + dSlope * invPixel, 0.0, 1.0),
        select(0.0, 1.0, dSlope >= 0.0),
        aliased);
    let covBase = select(
        clamp(0.5 + dBase * invPixel, 0.0, 1.0),
        select(0.0, 1.0, dBase >= 0.0),
        aliased);
    // Exact 1D vertical interval coverage: zero ghosting when the area tapers to zero height.
    let covY = clamp(covSlope + covBase - 1.0, 0.0, 1.0);

    var covX = 1.0;
    if ((input.flags & 1u) != 0u) {
        let dLeft = input.worldPos.x - x0;
        let cLeft = select(
            clamp(0.5 + dLeft * invPixel, 0.0, 1.0),
            select(0.0, 1.0, dLeft >= 0.0),
            aliased);
        covX = min(covX, cLeft);
    }
    if ((input.flags & 2u) != 0u) {
        let dRight = x1 - input.worldPos.x;
        let cRight = select(
            clamp(0.5 + dRight * invPixel, 0.0, 1.0),
            select(0.0, 1.0, dRight >= 0.0),
            aliased);
        covX = min(covX, cRight);
    }

    let maskAlpha = sample_inline_analytic_clip_alpha(
        input.position.xy, uniforms.renderOrigin, input.clipPacked);
    let factor = clamp(dot(input.worldPos, input.gradPlane.xy) + input.gradPlane.z, 0.0, 1.0);
    let fillColor = mix(input.color0, input.color1, factor);
    let finalAlpha = fillColor.a * covY * covX * maskAlpha;
    if (finalAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(fillColor.rgb, finalAlpha);
}
