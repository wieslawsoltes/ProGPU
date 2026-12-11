// Algorithm: Lean split solid-box and opaque-fill fragment/vertex shader using analytic signed-distance box coverage.
// Time complexity: O(1) per vertex and fragment.
// Space complexity: O(1) per invocation.
// Lean native solid-box and opaque-fill family shader split out of Vector.wgsl.
// Keeps the exact Brush and GradientStop ABI from RegisteredMaterialCommon.wgsl
// without compiling gradient, hatch, noise, arc, ellipse, spline, shadow, or mesh math.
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

struct GradientStop {
    color: vec4<f32>,
    offset: f32,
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
@group(0) @binding(1) var<storage, read> brushes: array<Brush>;
@group(0) @binding(2) var<storage, read> gradientStops: array<GradientStop>;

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
    @location(3) shapeSize: vec2<f32>,
    @location(4) cornerRadius: f32,
    @location(5) shapeType: f32,
};

@vertex
fn vs_solid_box_family(input: VertexInput) -> VertexOutput {
    var encodedShapeType = input.shapeType;
    let aliasedEdge = encodedShapeType >= 1000.0;
    if (aliasedEdge) {
        encodedShapeType = encodedShapeType - 1000.0;
    }

    var position = input.position;
    var baseType = encodedShapeType;
    if (encodedShapeType >= 195.0) {
        position = (uniforms.mvp * vec4<f32>(position, 0.0, 1.0)).xy;
        baseType = encodedShapeType - 200.0;
    } else if (encodedShapeType >= 95.0) {
        position = (uniforms.view * vec4<f32>(position, 0.0, 1.0)).xy;
        baseType = encodedShapeType - 100.0;
    }

    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(position, 0.0, 1.0);
    output.color = input.color;
    output.texCoord = input.texCoord;
    output.brushIndex = input.brushIndex;
    output.shapeSize = input.shapeSize;
    output.cornerRadius = input.cornerRadius;
    output.shapeType = select(baseType, baseType + 1000.0, aliasedEdge);
    return output;
}

fn box_distance_gradient(
    coordinate: vec2<f32>,
    halfSize: vec2<f32>,
    cornerRadius: f32) -> vec3<f32> {
    let q = abs(coordinate) - (halfSize - vec2<f32>(cornerRadius));
    let outside = max(q, vec2<f32>(0.0));
    let outsideLength = length(outside);
    let distance = outsideLength + min(max(q.x, q.y), 0.0) - cornerRadius;
    let coordinateSign = select(
        vec2<f32>(-1.0),
        vec2<f32>(1.0),
        coordinate >= vec2<f32>(0.0));
    var gradient: vec2<f32>;
    if (outsideLength > 0.000001) {
        gradient = (outside / outsideLength) * coordinateSign;
    } else {
        gradient = select(
            vec2<f32>(0.0, coordinateSign.y),
            vec2<f32>(coordinateSign.x, 0.0),
            q.x >= q.y);
    }
    return vec3<f32>(distance, gradient);
}

@fragment
fn fs_solid_box_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let atlasCoordDx = dpdx(input.texCoord);
    let atlasCoordDy = dpdy(input.texCoord);
    var encodedShapeType = input.shapeType;
    let aliasedEdge = encodedShapeType >= 1000.0;
    if (aliasedEdge) {
        encodedShapeType = encodedShapeType - 1000.0;
    }
    let sType = u32(round(encodedShapeType));
    var shapeAlpha: f32;
    if (sType == 0u) {
        let edgeDistance = abs(input.texCoord) - input.shapeSize * 0.5;
        let edgeWidth = max(
            vec2<f32>(
                select(length(vec2<f32>(atlasCoordDx.x, atlasCoordDy.x)), abs(atlasCoordDx.x), atlasCoordDy.x == 0.0),
                select(length(vec2<f32>(atlasCoordDx.y, atlasCoordDy.y)), abs(atlasCoordDy.y), atlasCoordDx.y == 0.0)),
            vec2<f32>(0.0001));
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
        let distanceGradient = box_distance_gradient(
            input.texCoord,
            input.shapeSize * 0.5,
            input.cornerRadius);
        let d = distanceGradient.x;
        let gradient = distanceGradient.yz;
        let gdx = dot(gradient, atlasCoordDx);
        let gdy = dot(gradient, atlasCoordDy);
        let fw = max(
            select(select(length(vec2<f32>(gdx, gdy)), abs(gdx), gdy == 0.0), abs(gdy), gdx == 0.0),
            0.0001);
        let antialiasedAlpha = select(clamp(0.5 - d / fw, 0.0, 1.0), 1.0, d <= -0.5 * fw);
        let aliasedAlpha = select(0.0, 1.0, d <= 0.0);
        shapeAlpha = select(antialiasedAlpha, aliasedAlpha, aliasedEdge);
    }
    if (shapeAlpha <= 0.0) {
        discard;
    }
    let opacity = brushes[u32(round(input.brushIndex))].opacity;
    return vec4<f32>(input.color.rgb, input.color.a * opacity * shapeAlpha);
}

@fragment
fn fs_opaque_fill(input: VertexOutput) -> @location(0) vec4<f32> {
    return input.color;
}
