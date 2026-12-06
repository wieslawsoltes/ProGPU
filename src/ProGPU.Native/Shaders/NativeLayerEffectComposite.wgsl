// Algorithm: Split fullscreen layer-effect blend, arithmetic, and mask-invert composite fragment shader.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per invocation.
fn perceived(color: vec3<f32>) -> f32 {
    return dot(color, vec3<f32>(0.3, 0.59, 0.11));
}

fn burned(backdrop: f32, source: f32) -> f32 {
    if (backdrop >= 1.0) {
        return 1.0;
    }
    if (source <= 0.0) {
        return 0.0;
    }
    return 1.0 - min((1.0 - backdrop) / source, 1.0);
}

fn dodged(backdrop: f32, source: f32) -> f32 {
    if (backdrop <= 0.0) {
        return 0.0;
    }
    if (source >= 1.0) {
        return 1.0;
    }
    return min(backdrop / (1.0 - source), 1.0);
}

fn blended_channel(mode: u32, backdrop: f32, source: f32) -> f32 {
    switch mode {
        case 6u { return max(backdrop + source - 1.0, 0.0); }
        case 14u {
            if (source <= 0.5) {
                return burned(backdrop, 2.0 * source);
            }
            return dodged(backdrop, 2.0 * source - 1.0);
        }
        case 15u { return clamp(backdrop + 2.0 * source - 1.0, 0.0, 1.0); }
        case 16u {
            if (source <= 0.5) {
                return min(backdrop, 2.0 * source);
            }
            return max(backdrop, 2.0 * source - 1.0);
        }
        case 17u { return select(0.0, 1.0, backdrop + source >= 1.0); }
        case 24u { return max(backdrop - source, 0.0); }
        case 25u {
            if (source <= 0.0) {
                return select(1.0, 0.0, backdrop <= 0.0);
            }
            return min(backdrop / source, 1.0);
        }
        default { return source; }
    }
}

fn blended(mode: u32, backdrop: vec3<f32>, source: vec3<f32>) -> vec3<f32> {
    if (mode == 7u) {
        return select(backdrop, source, perceived(source) < perceived(backdrop));
    }
    if (mode == 8u) {
        return select(backdrop, source, perceived(source) > perceived(backdrop));
    }
    return vec3<f32>(
        blended_channel(mode, backdrop.r, source.r),
        blended_channel(mode, backdrop.g, source.g),
        blended_channel(mode, backdrop.b, source.b));
}

fn cell_noise(index: u32) -> f32 {
    var value = index ^ 0x9E3779B9u;
    value = value * 0x85EBCA6Bu;
    value = value ^ (value >> 13u);
    value = value * 0xC2B2AE35u;
    value = value ^ (value >> 16u);
    return f32(value & 0xFFFFu) / 65535.0;
}

fn dissolve_cell(position: vec2<f32>) -> u32 {
    let grid = block[2];
    let cells = block[3].xy;
    let local = through_rows(block[4], block[5], position);
    let at = clamp(floor((local - grid.xy) / grid.zw * cells), vec2<f32>(0.0), cells - vec2<f32>(1.0));
    return u32(at.y) * u32(cells.x) + u32(at.x);
}

@fragment
fn fs_composite(@builtin(position) position: vec4<f32>) -> @location(0) vec4<f32> {
    let pixel = pixel_of(position);
    if (!in_area(pixel)) {
        return vec4<f32>(0.0);
    }
    let first = textureLoad(firstInput, pixel, 0);
    let second = textureLoad(secondInput, pixel, 0);
    let operation = u32(block[0].z);
    if (operation == 1u) {
        let k = block[1];
        let sum = k.x * first * second + k.y * first + k.z * second + vec4<f32>(k.w);
        let out = clamp(sum, vec4<f32>(0.0), vec4<f32>(1.0));
        return vec4<f32>(min(out.rgb, vec3<f32>(out.a)), out.a);
    }
    if (operation == 2u) {
        let inverted = second.a * (vec3<f32>(first.a) - first.rgb) + (1.0 - second.a) * first.rgb;
        return vec4<f32>(clamp(inverted, vec3<f32>(0.0), vec3<f32>(first.a)), first.a);
    }
    let mode = u32(block[0].w);
    let backdrop = unpremultiplied(first);
    let source = unpremultiplied(second);
    if (mode == 4u) {
        if (second.a > 0.0 && cell_noise(dissolve_cell(position.xy)) < second.a) {
            return vec4<f32>(source, 1.0);
        }
        return first;
    }
    let alpha = second.a + first.a - second.a * first.a;
    if (alpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    let color = (1.0 - second.a) * first.a * backdrop + (1.0 - first.a) * second.a * source +
        second.a * first.a * blended(mode, backdrop, source);
    return vec4<f32>(clamp(color, vec3<f32>(0.0), vec3<f32>(alpha)), alpha);
}
