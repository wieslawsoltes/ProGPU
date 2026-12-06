// Algorithm: Split fullscreen layer-effect bilinear factor-texture modulation fragment shader.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per invocation.
fn factors_at(unit: vec2<f32>) -> vec3<f32> {
    let size = vec2<i32>(textureDimensions(secondInput));
    let last = size - vec2<i32>(1);
    let at = clamp(unit * vec2<f32>(size) - vec2<f32>(0.5), vec2<f32>(0.0), vec2<f32>(last));
    let low = vec2<i32>(floor(at));
    let high = min(low + vec2<i32>(1), last);
    let part = at - vec2<f32>(low);
    let upper = mix(
        textureLoad(secondInput, low, 0).rgb,
        textureLoad(secondInput, vec2<i32>(high.x, low.y), 0).rgb,
        part.x);
    let lower = mix(
        textureLoad(secondInput, vec2<i32>(low.x, high.y), 0).rgb,
        textureLoad(secondInput, high, 0).rgb,
        part.x);
    return mix(upper, lower, part.y) * block[0].z;
}

@fragment
fn fs_factor_multiply(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    let pixel = pixel_of(position);
    if (!in_area(pixel)) {
        return vec4<f32>(0.0);
    }
    let unit = through_rows(block[1], block[2], position.xy);
    if (any(unit < vec2<f32>(0.0)) || any(unit > vec2<f32>(1.0))) {
        return vec4<f32>(0.0);
    }
    let content = textureLoad(firstInput, pixel, 0);
    return vec4<f32>(min(content.rgb * factors_at(unit), vec3<f32>(content.a)), content.a);
}
