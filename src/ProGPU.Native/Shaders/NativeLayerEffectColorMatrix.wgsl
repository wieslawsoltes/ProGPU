// Algorithm: Split fullscreen layer-effect affine 5x4 color-matrix transform fragment shader.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per invocation.
fn through_matrix(color: vec4<f32>) -> vec4<f32> {
    let sum = color.r * block[1] + color.g * block[2] + color.b * block[3] + color.a * block[4] + block[5];
    return clamp(sum, vec4<f32>(0.0), vec4<f32>(1.0));
}

@fragment
fn fs_color_matrix(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    let pixel = pixel_of(position);
    if (!in_area(pixel)) {
        return vec4<f32>(0.0);
    }
    let texel = textureLoad(firstInput, pixel, 0);
    if (block[0].z > 0.5) {
        let out = through_matrix(texel);
        return vec4<f32>(min(out.rgb, vec3<f32>(out.a)), out.a);
    }
    let out = through_matrix(vec4<f32>(unpremultiplied(texel), texel.a));
    return vec4<f32>(out.rgb * out.a, out.a);
}
