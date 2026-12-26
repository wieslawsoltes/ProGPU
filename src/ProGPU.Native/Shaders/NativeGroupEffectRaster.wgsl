// Algorithm: Fullscreen-triangle fragment-shader equivalents of GaussianBlurHorizontal.wgsl, GaussianBlurVertical.wgsl, and GroupDropShadowCompose.wgsl without compute passes or storage textures.
// Time complexity: O(R) per output texel for horizontal/vertical Gaussian or Box blur radius R, and O(1) per texel for drop-shadow composition.
// Space complexity: O(1) local storage per fragment and one RGBA8Unorm color attachment write.

struct BlurParams {
    sigma: f32,
    radius: u32,
    kernelType: u32,
    padding1: u32,
};

struct DropShadowParams {
    offset: vec2<f32>,
    padding: vec2<f32>,
    color: vec4<f32>,
};

@group(0) @binding(0) var inputTex: texture_2d<f32>;
@group(0) @binding(1) var blurredTex: texture_2d<f32>;
@group(0) @binding(2) var<uniform> blurParams: BlurParams;
@group(0) @binding(3) var<uniform> shadowParams: DropShadowParams;

@vertex
fn vs_fullscreen(@builtin(vertex_index) vertex_index: u32) -> @builtin(position) vec4<f32> {
    var position = vec2<f32>(-1.0, -1.0);
    if (vertex_index == 1u) {
        position = vec2<f32>(3.0, -1.0);
    } else if (vertex_index == 2u) {
        position = vec2<f32>(-1.0, 3.0);
    }
    return vec4<f32>(position, 0.0, 1.0);
}

fn sample_input(x: i32, y: i32, size: vec2<u32>) -> vec4<f32> {
    if (x < 0 || y < 0 || x >= i32(size.x) || y >= i32(size.y)) {
        return vec4<f32>(0.0);
    }
    return textureLoad(inputTex, vec2<i32>(x, y), 0);
}

@fragment
fn fs_blur_horizontal(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let size = textureDimensions(inputTex);
    let x = i32(pos.x);
    let y = i32(pos.y);

    if (x >= i32(size.x) || y >= i32(size.y)) {
        return vec4<f32>(0.0);
    }

    if (blurParams.radius == 0u) {
        return textureLoad(inputTex, vec2<i32>(x, y), 0);
    }

    let radius = i32(min(blurParams.radius, 128u));
    let interior = x >= radius && x + radius < i32(size.x);
    if (blurParams.kernelType == 1u) {
        var boxColor = textureLoad(inputTex, vec2<i32>(x, y), 0);
        if (interior) {
            for (var offset = 1; offset <= radius; offset = offset + 1) {
                boxColor = boxColor +
                    textureLoad(inputTex, vec2<i32>(x - offset, y), 0) +
                    textureLoad(inputTex, vec2<i32>(x + offset, y), 0);
            }
        } else {
            for (var offset = 1; offset <= radius; offset = offset + 1) {
                boxColor = boxColor +
                    sample_input(x - offset, y, size) +
                    sample_input(x + offset, y, size);
            }
        }
        let sampleCount = f32(radius * 2 + 1);
        return boxColor / sampleCount;
    }

    if (blurParams.sigma <= 0.0001) {
        return textureLoad(inputTex, vec2<i32>(x, y), 0);
    }

    var color = textureLoad(inputTex, vec2<i32>(x, y), 0);
    var weightSum = 1.0;
    let inverseVariance = 0.5 / (blurParams.sigma * blurParams.sigma);
    var weight = exp(-inverseVariance);
    let ratioStep = exp(-2.0 * inverseVariance);
    var weightRatio = weight * ratioStep;
    if (interior) {
        for (var offset = 1; offset <= radius; offset = offset + 1) {
            color = color +
                (textureLoad(inputTex, vec2<i32>(x - offset, y), 0) +
                 textureLoad(inputTex, vec2<i32>(x + offset, y), 0)) * weight;
            weightSum = weightSum + 2.0 * weight;
            weight = weight * weightRatio;
            weightRatio = weightRatio * ratioStep;
        }
    } else {
        for (var offset = 1; offset <= radius; offset = offset + 1) {
            color = color +
                (sample_input(x - offset, y, size) + sample_input(x + offset, y, size)) * weight;
            weightSum = weightSum + 2.0 * weight;
            weight = weight * weightRatio;
            weightRatio = weightRatio * ratioStep;
        }
    }

    return color / weightSum;
}

@fragment
fn fs_blur_vertical(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let size = textureDimensions(inputTex);
    let x = i32(pos.x);
    let y = i32(pos.y);

    if (x >= i32(size.x) || y >= i32(size.y)) {
        return vec4<f32>(0.0);
    }

    if (blurParams.radius == 0u) {
        return textureLoad(inputTex, vec2<i32>(x, y), 0);
    }

    let radius = i32(min(blurParams.radius, 128u));
    let interior = y >= radius && y + radius < i32(size.y);
    if (blurParams.kernelType == 1u) {
        var boxColor = textureLoad(inputTex, vec2<i32>(x, y), 0);
        if (interior) {
            for (var offset = 1; offset <= radius; offset = offset + 1) {
                boxColor = boxColor +
                    textureLoad(inputTex, vec2<i32>(x, y - offset), 0) +
                    textureLoad(inputTex, vec2<i32>(x, y + offset), 0);
            }
        } else {
            for (var offset = 1; offset <= radius; offset = offset + 1) {
                boxColor = boxColor +
                    sample_input(x, y - offset, size) +
                    sample_input(x, y + offset, size);
            }
        }
        let sampleCount = f32(radius * 2 + 1);
        return boxColor / sampleCount;
    }

    if (blurParams.sigma <= 0.0001) {
        return textureLoad(inputTex, vec2<i32>(x, y), 0);
    }

    var color = textureLoad(inputTex, vec2<i32>(x, y), 0);
    var weightSum = 1.0;
    let inverseVariance = 0.5 / (blurParams.sigma * blurParams.sigma);
    var weight = exp(-inverseVariance);
    let ratioStep = exp(-2.0 * inverseVariance);
    var weightRatio = weight * ratioStep;
    if (interior) {
        for (var offset = 1; offset <= radius; offset = offset + 1) {
            color = color +
                (textureLoad(inputTex, vec2<i32>(x, y - offset), 0) +
                 textureLoad(inputTex, vec2<i32>(x, y + offset), 0)) * weight;
            weightSum = weightSum + 2.0 * weight;
            weight = weight * weightRatio;
            weightRatio = weightRatio * ratioStep;
        }
    } else {
        for (var offset = 1; offset <= radius; offset = offset + 1) {
            color = color +
                (sample_input(x, y - offset, size) + sample_input(x, y + offset, size)) * weight;
            weightSum = weightSum + 2.0 * weight;
            weight = weight * weightRatio;
            weightRatio = weightRatio * ratioStep;
        }
    }

    return color / weightSum;
}

fn load_blurred_alpha(coordinate: vec2<i32>, size: vec2<u32>) -> f32 {
    if (coordinate.x < 0 || coordinate.y < 0 ||
        coordinate.x >= i32(size.x) || coordinate.y >= i32(size.y)) {
        return 0.0;
    }
    return textureLoad(blurredTex, coordinate, 0).a;
}

fn sample_blurred_alpha(position: vec2<f32>, size: vec2<u32>) -> f32 {
    let base = vec2<i32>(floor(position));
    let fraction = fract(position);
    if (base.x >= 0 && base.y >= 0 && base.x + 1 < i32(size.x) && base.y + 1 < i32(size.y)) {
        let top = mix(
            textureLoad(blurredTex, base, 0).a,
            textureLoad(blurredTex, base + vec2<i32>(1, 0), 0).a,
            fraction.x);
        let bottom = mix(
            textureLoad(blurredTex, base + vec2<i32>(0, 1), 0).a,
            textureLoad(blurredTex, base + vec2<i32>(1, 1), 0).a,
            fraction.x);
        return mix(top, bottom, fraction.y);
    }
    let top = mix(
        load_blurred_alpha(base, size),
        load_blurred_alpha(base + vec2<i32>(1, 0), size),
        fraction.x);
    let bottom = mix(
        load_blurred_alpha(base + vec2<i32>(0, 1), size),
        load_blurred_alpha(base + vec2<i32>(1, 1), size),
        fraction.x);
    return mix(top, bottom, fraction.y);
}

@fragment
fn fs_drop_shadow(@builtin(position) pos: vec4<f32>) -> @location(0) vec4<f32> {
    let size = textureDimensions(inputTex);
    let x = i32(pos.x);
    let y = i32(pos.y);
    if (x >= i32(size.x) || y >= i32(size.y)) {
        return vec4<f32>(0.0);
    }

    let coordinate = vec2<i32>(x, y);
    let source = textureLoad(inputTex, coordinate, 0);
    let shadowAlpha = sample_blurred_alpha(
        vec2<f32>(f32(x), f32(y)) - shadowParams.offset,
        size) * shadowParams.color.a;
    let shadow = vec4<f32>(shadowParams.color.rgb * shadowAlpha, shadowAlpha);
    return source + shadow * (1.0 - source.a);
}
