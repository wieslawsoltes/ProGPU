// Algorithm: Split fullscreen layer-effect separable/2D bounded kernel convolution fragment shader.
// Time complexity: O(k_x * k_y) texel loads per fragment for bounded kernel dimensions.
// Space complexity: O(1) per invocation.
fn kernel_element(index: i32) -> f32 {
    return block[2 + index / 4][index % 4];
}

fn kernel_source(pixel: vec2<i32>) -> vec4<f32> {
    if (block[1].w > 0.5) {
        return textureLoad(firstInput, clamp(pixel, vec2<i32>(0), area_size() - vec2<i32>(1)), 0);
    }
    if (!in_area(pixel)) {
        return vec4<f32>(0.0);
    }
    return textureLoad(firstInput, pixel, 0);
}

@fragment
fn fs_convolution(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    let pixel = pixel_of(position);
    if (!in_area(pixel)) {
        return vec4<f32>(0.0);
    }
    let columns = i32(block[0].z);
    let rows = i32(block[0].w);
    let keep_alpha = block[1].z > 0.5;
    let middle = vec2<i32>(columns / 2, rows / 2);
    var total = vec4<f32>(0.0);
    for (var row = 0; row < rows; row++) {
        for (var column = 0; column < columns; column++) {
            let weight = kernel_element(columns * rows - 1 - (row * columns + column));
            var texel = kernel_source(pixel + vec2<i32>(column, row) - middle);
            if (keep_alpha) {
                var straight = vec3<f32>(0.0);
                if (texel.a > 0.0) {
                    straight = texel.rgb / texel.a;
                }
                texel = vec4<f32>(straight, texel.a);
            }
            total += texel * weight;
        }
    }
    var out = total * block[1].x + vec4<f32>(block[1].y);
    if (keep_alpha) {
        let alpha = textureLoad(firstInput, pixel, 0).a;
        out = vec4<f32>(out.rgb * alpha, alpha);
    } else {
        out.a = clamp(out.a, 0.0, 1.0);
    }
    return vec4<f32>(clamp(out.rgb, vec3<f32>(0.0), vec3<f32>(out.a)), out.a);
}
