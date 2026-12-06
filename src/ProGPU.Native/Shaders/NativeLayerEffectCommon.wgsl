// Algorithm: Shared fullscreen triangle vertex stage, uniform parameter block, and bounds helpers for split layer effects.
// Time complexity: O(1) per vertex and per helper call.
// Space complexity: O(1) per invocation (88 vec4<f32> shared uniform block).
// Shared vertex stage, uniform block, and pixel helpers for split layer-effect shaders.
const BLOCK_VECTORS: u32 = 88u;
@group(0) @binding(0) var<uniform> block: array<vec4<f32>, BLOCK_VECTORS>;
@group(0) @binding(1) var firstInput: texture_2d<f32>;
@group(0) @binding(2) var secondInput: texture_2d<f32>;

@vertex
fn vs_layer_effect(@builtin(vertex_index) index: u32) -> @builtin(position) vec4<f32> {
    var corners = array<vec2<f32>, 3>(vec2<f32>(-1.0, -1.0), vec2<f32>(3.0, -1.0), vec2<f32>(-1.0, 3.0));
    return vec4<f32>(corners[index], 0.0, 1.0);
}

fn area_size() -> vec2<i32> {
    return vec2<i32>(block[0].xy);
}

fn in_area(pixel: vec2<i32>) -> bool {
    return all(pixel >= vec2<i32>(0)) && all(pixel < area_size());
}

fn pixel_of(position: vec4<f32>) -> vec2<i32> {
    return vec2<i32>(floor(position.xy));
}

fn unpremultiplied(color: vec4<f32>) -> vec3<f32> {
    if (color.a <= 0.0) {
        return vec3<f32>(0.0);
    }
    return min(color.rgb / color.a, vec3<f32>(1.0));
}

fn through_rows(x: vec4<f32>, y: vec4<f32>, point: vec2<f32>) -> vec2<f32> {
    let row = vec3<f32>(point, 1.0);
    return vec2<f32>(dot(x.xyz, row), dot(y.xyz, row));
}
