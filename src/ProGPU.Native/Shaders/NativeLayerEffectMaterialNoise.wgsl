// Algorithm: Split fullscreen layer-effect procedural hash material noise fragment shader.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per invocation.
fn material_noise(position: vec2<f32>) -> f32 {
    let value = dot(floor(position), vec2<f32>(12.9898, 78.233));
    return fract(sin(value) * 43758.5453);
}

@fragment
fn fs_material_noise(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    if (!in_area(pixel_of(position))) {
        return vec4<f32>(0.0);
    }
    let opacity = block[0].z;
    return vec4<f32>(block[1].rgb * material_noise(position.xy + block[2].xy) * opacity, opacity);
}
