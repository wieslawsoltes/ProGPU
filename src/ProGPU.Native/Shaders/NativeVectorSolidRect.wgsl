// Algorithm: Lean split solid-rectangle fragment/vertex shader sharing Vector.wgsl vertex and uniform ABI.
// Time complexity: O(1) per vertex and fragment.
// Space complexity: O(1) per invocation.
// Lean native solid-rectangle shader split out of Vector.wgsl for fast startup
// compilation and minimal fragment register pressure. Exact same VertexInput ABI
// and @group(0) @binding(0) Uniforms layout as Vector.wgsl.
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
    @location(2) shapeSize: vec2<f32>,
    @location(3) strokeThickness: f32,
    @location(4) shapeType: f32,
};

@vertex
fn vs_solid_rect(input: VertexInput) -> VertexOutput {
    var encodedShapeType = input.shapeType;
    let aliasedEdge = encodedShapeType >= 1000.0;
    if (aliasedEdge) {
        encodedShapeType = encodedShapeType - 1000.0;
    }

    var position = input.position;
    if (encodedShapeType >= 195.0) {
        position = (uniforms.mvp * vec4<f32>(position, 0.0, 1.0)).xy;
    } else if (encodedShapeType >= 95.0) {
        position = (uniforms.view * vec4<f32>(position, 0.0, 1.0)).xy;
    }

    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(position, 0.0, 1.0);
    output.color = input.color;
    output.texCoord = input.texCoord;
    output.shapeSize = input.shapeSize;
    output.strokeThickness = input.strokeThickness;
    output.shapeType = select(0.0, 1000.0, aliasedEdge);
    return output;
}

fn solid_rect_distance(coordinate: vec2<f32>, shapeSize: vec2<f32>) -> f32 {
    let distanceVector = abs(coordinate) - shapeSize * 0.5;
    return length(max(distanceVector, vec2<f32>(0.0))) +
        min(max(distanceVector.x, distanceVector.y), 0.0);
}

@fragment
fn fs_solid_rect_main_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let aliasedEdge = input.shapeType >= 1000.0;
    let edgeDistance = abs(input.texCoord) - input.shapeSize * 0.5;
    let texDx = dpdx(input.texCoord);
    let texDy = dpdy(input.texCoord);
    let edgeWidth = max(
        vec2<f32>(
            select(length(vec2<f32>(texDx.x, texDy.x)), abs(texDx.x), texDy.x == 0.0),
            select(length(vec2<f32>(texDx.y, texDy.y)), abs(texDy.y), texDx.y == 0.0)),
        vec2<f32>(0.0001));
    let distance = solid_rect_distance(input.texCoord, input.shapeSize);
    let strokeDistance = abs(distance) - input.strokeThickness * 0.5;
    let sdx = dpdx(strokeDistance);
    let sdy = dpdy(strokeDistance);
    let strokeFilterWidth = max(
        select(select(length(vec2<f32>(sdx, sdy)), abs(sdx), sdy == 0.0), abs(sdy), sdx == 0.0),
        0.0001);

    var shapeAlpha = 1.0;
    if (input.strokeThickness <= 0.0) {
        let antialiasedCoverage = select(
            clamp(vec2<f32>(0.5) - edgeDistance / edgeWidth, vec2<f32>(0.0), vec2<f32>(1.0)),
            vec2<f32>(1.0),
            edgeDistance <= -0.5 * edgeWidth);
        let aliasedCoverage = select(
            vec2<f32>(0.0),
            vec2<f32>(1.0),
            edgeDistance <= vec2<f32>(0.0));
        let coverage = select(antialiasedCoverage, aliasedCoverage, aliasedEdge);
        shapeAlpha = coverage.x * coverage.y;
    } else {
        let antialiasedAlpha = select(
            clamp(0.5 - strokeDistance / strokeFilterWidth, 0.0, 1.0),
            1.0,
            strokeDistance <= -0.5 * strokeFilterWidth);
        let aliasedAlpha = select(0.0, 1.0, strokeDistance <= 0.0);
        shapeAlpha = select(antialiasedAlpha, aliasedAlpha, aliasedEdge);
    }

    if (shapeAlpha <= 0.0) {
        discard;
    }
    return vec4<f32>(input.color.rgb, input.color.a * shapeAlpha);
}
