// Algorithm: Lean unmasked retained-image quad renderer prefixed with TextureImageSamplingCommon.wgsl.
// Time complexity: O(1) per vertex and O(1) or O(k) per fragment for bilinear/bicubic image sampling.
// Space complexity: O(1) per invocation.
// Lean unmasked retained-image shader split out of Texture.wgsl.
// Prefixed with TextureImageSamplingCommon.wgsl; strips mask sampling, mask chains,
// color matrix, layer linear unorm, and coverage entry points from the hot image path.
struct VertexInput {
    @location(0) position: vec2<f32>,
    @location(1) color: vec4<f32>,
    @location(2) texCoord: vec2<f32>,
    @location(3) patchKind: f32,
    @location(4) cubicResampler: vec2<f32>,
    @location(5) colorBlendMode: f32,
    @location(6) patchOpacity: f32,
    @location(7) projectiveQ: f32,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) texCoord: vec2<f32>,
    @location(2) @interpolate(flat) cubicResampler: vec2<f32>,
    @location(3) @interpolate(flat) patchKind: f32,
    @location(4) @interpolate(flat) colorBlendMode: f32,
    @location(5) @interpolate(flat) patchOpacity: f32,
    @location(6) projectiveQ: f32,
};

struct Uniforms {
    projection: mat4x4<f32>,
    mvp: mat4x4<f32>,
    view: mat4x4<f32>,
    canvasSize: vec2<f32>,
    dpiScale: f32,
    boundedSourcePass: f32,
    renderOrigin: vec2<f32>,
    pad1: vec2<f32>,
};

@group(0) @binding(0) var<uniform> uniforms: Uniforms;
@group(1) @binding(0) var texSampler: sampler;
@group(1) @binding(1) var texTexture: texture_2d<f32>;

@vertex
fn vs_main(input: VertexInput) -> VertexOutput {
    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(input.position, 0.0, 1.0);
    output.color = input.color;
    let projectiveQ = select(1.0, input.projectiveQ, abs(input.projectiveQ) > 0.000001);
    output.texCoord = input.texCoord * projectiveQ;
    output.projectiveQ = projectiveQ;
    output.cubicResampler = input.cubicResampler;
    output.patchKind = input.patchKind;
    output.colorBlendMode = input.colorBlendMode;
    output.patchOpacity = input.patchOpacity;
    return output;
}

fn is_tile_page(input: VertexOutput) -> bool {
    return texture_is_tile_page(input.patchKind);
}

fn texture_image_sample_input(input: VertexOutput) -> TextureImageSampleInput {
    return TextureImageSampleInput(input.color, input.texCoord,
        input.cubicResampler, input.patchKind, input.patchOpacity);
}

fn atlas_screen(backdrop: vec3<f32>, source: vec3<f32>) -> vec3<f32> {
    return backdrop + source - backdrop * source;
}

fn atlas_hard_light_component(backdrop: f32, source: f32) -> f32 {
    if (source <= 0.5) {
        return backdrop * (2.0 * source);
    }
    return backdrop + (2.0 * source - 1.0) - backdrop * (2.0 * source - 1.0);
}

fn atlas_hard_light(backdrop: vec3<f32>, source: vec3<f32>) -> vec3<f32> {
    return vec3<f32>(
        atlas_hard_light_component(backdrop.r, source.r),
        atlas_hard_light_component(backdrop.g, source.g),
        atlas_hard_light_component(backdrop.b, source.b));
}

fn atlas_color_dodge_component(backdrop: f32, source: f32) -> f32 {
    if (backdrop <= 0.0) { return 0.0; }
    if (source >= 1.0) { return 1.0; }
    return min(1.0, backdrop / (1.0 - source));
}

fn atlas_color_dodge(backdrop: vec3<f32>, source: vec3<f32>) -> vec3<f32> {
    return vec3<f32>(
        atlas_color_dodge_component(backdrop.r, source.r),
        atlas_color_dodge_component(backdrop.g, source.g),
        atlas_color_dodge_component(backdrop.b, source.b));
}

fn atlas_color_burn_component(backdrop: f32, source: f32) -> f32 {
    if (backdrop >= 1.0) { return 1.0; }
    if (source <= 0.0) { return 0.0; }
    return 1.0 - min(1.0, (1.0 - backdrop) / source);
}

fn atlas_color_burn(backdrop: vec3<f32>, source: vec3<f32>) -> vec3<f32> {
    return vec3<f32>(
        atlas_color_burn_component(backdrop.r, source.r),
        atlas_color_burn_component(backdrop.g, source.g),
        atlas_color_burn_component(backdrop.b, source.b));
}

fn atlas_soft_light_component(backdrop: f32, source: f32) -> f32 {
    if (source <= 0.5) {
        return backdrop - (1.0 - 2.0 * source) * backdrop * (1.0 - backdrop);
    }
    var curve = sqrt(backdrop);
    if (backdrop <= 0.25) {
        curve = ((16.0 * backdrop - 12.0) * backdrop + 4.0) * backdrop;
    }
    return backdrop + (2.0 * source - 1.0) * (curve - backdrop);
}

fn atlas_soft_light(backdrop: vec3<f32>, source: vec3<f32>) -> vec3<f32> {
    return vec3<f32>(
        atlas_soft_light_component(backdrop.r, source.r),
        atlas_soft_light_component(backdrop.g, source.g),
        atlas_soft_light_component(backdrop.b, source.b));
}

fn atlas_luminosity(color: vec3<f32>) -> f32 {
    return dot(color, vec3<f32>(0.3, 0.59, 0.11));
}

fn atlas_saturation(color: vec3<f32>) -> f32 {
    return max(max(color.r, color.g), color.b) - min(min(color.r, color.g), color.b);
}

fn atlas_clip_color(input: vec3<f32>) -> vec3<f32> {
    var color = input;
    let lightness = atlas_luminosity(color);
    let minimum = min(min(color.r, color.g), color.b);
    let maximum = max(max(color.r, color.g), color.b);
    if (minimum < 0.0 && lightness > minimum) {
        color = vec3<f32>(lightness) +
            (color - vec3<f32>(lightness)) * lightness / (lightness - minimum);
    }
    if (maximum > 1.0 && maximum > lightness) {
        color = vec3<f32>(lightness) +
            (color - vec3<f32>(lightness)) * (1.0 - lightness) / (maximum - lightness);
    }
    return color;
}

fn atlas_set_luminosity(color: vec3<f32>, lightness: f32) -> vec3<f32> {
    return atlas_clip_color(color + vec3<f32>(lightness - atlas_luminosity(color)));
}

fn atlas_set_saturation(color: vec3<f32>, targetSaturation: f32) -> vec3<f32> {
    let minimum = min(min(color.r, color.g), color.b);
    let maximum = max(max(color.r, color.g), color.b);
    if (maximum <= minimum) {
        return vec3<f32>(0.0);
    }
    return (color - vec3<f32>(minimum)) * targetSaturation / (maximum - minimum);
}

fn atlas_advanced_blend(backdrop: vec3<f32>, source: vec3<f32>, mode: u32) -> vec3<f32> {
    switch mode {
        case 14u: { return atlas_screen(backdrop, source); }
        case 15u: { return atlas_hard_light(source, backdrop); }
        case 16u: { return min(backdrop, source); }
        case 17u: { return max(backdrop, source); }
        case 18u: { return atlas_color_dodge(backdrop, source); }
        case 19u: { return atlas_color_burn(backdrop, source); }
        case 20u: { return atlas_hard_light(backdrop, source); }
        case 21u: { return atlas_soft_light(backdrop, source); }
        case 22u: { return abs(backdrop - source); }
        case 23u: { return backdrop + source - 2.0 * backdrop * source; }
        case 24u: { return backdrop * source; }
        case 25u: {
            return atlas_set_luminosity(
                atlas_set_saturation(source, atlas_saturation(backdrop)),
                atlas_luminosity(backdrop));
        }
        case 26u: {
            return atlas_set_luminosity(
                atlas_set_saturation(backdrop, atlas_saturation(source)),
                atlas_luminosity(backdrop));
        }
        case 27u: { return atlas_set_luminosity(source, atlas_luminosity(backdrop)); }
        case 28u: { return atlas_set_luminosity(backdrop, atlas_luminosity(source)); }
        default: { return source; }
    }
}

fn blend_atlas_color(source: vec4<f32>, destinationPremultiplied: vec4<f32>, mode: u32) -> vec4<f32> {
    let sourcePremultiplied = vec4<f32>(source.rgb * source.a, source.a);
    let destination = atlas_unpremultiply(destinationPremultiplied);
    var result = vec4<f32>(0.0);
    switch mode {
        case 0u: { result = vec4<f32>(0.0); }
        case 1u: { result = sourcePremultiplied; }
        case 2u: { result = destinationPremultiplied; }
        case 3u: { result = sourcePremultiplied + destinationPremultiplied * (1.0 - source.a); }
        case 4u: { result = destinationPremultiplied + sourcePremultiplied * (1.0 - destination.a); }
        case 5u: { result = sourcePremultiplied * destination.a; }
        case 6u: { result = destinationPremultiplied * source.a; }
        case 7u: { result = sourcePremultiplied * (1.0 - destination.a); }
        case 8u: { result = destinationPremultiplied * (1.0 - source.a); }
        case 9u: {
            result = sourcePremultiplied * destination.a +
                destinationPremultiplied * (1.0 - source.a);
        }
        case 10u: {
            result = destinationPremultiplied * source.a +
                sourcePremultiplied * (1.0 - destination.a);
        }
        case 11u: {
            result = sourcePremultiplied * (1.0 - destination.a) +
                destinationPremultiplied * (1.0 - source.a);
        }
        case 12u: { result = min(sourcePremultiplied + destinationPremultiplied, vec4<f32>(1.0)); }
        case 13u: { result = sourcePremultiplied * destinationPremultiplied; }
        default: {
            let mixed = clamp(
                atlas_advanced_blend(destination.rgb, source.rgb, mode),
                vec3<f32>(0.0),
                vec3<f32>(1.0));
            result = vec4<f32>(
                sourcePremultiplied.rgb * (1.0 - destination.a) +
                    destinationPremultiplied.rgb * (1.0 - source.a) +
                    mixed * source.a * destination.a,
                source.a + destination.a - source.a * destination.a);
        }
    }
    return atlas_unpremultiply(clamp(result, vec4<f32>(0.0), vec4<f32>(1.0)));
}

@fragment
fn fs_retained_image_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let safeQ = select(min(input.projectiveQ, -0.000001), max(input.projectiveQ, 0.000001), input.projectiveQ >= 0.0);
    let textureCoord = input.texCoord / safeQ;
    let textureCoordDx = dpdx(textureCoord);
    let textureCoordDy = dpdy(textureCoord);
    let addressModes = select(
        vec2<f32>(0.0),
        vec2<f32>(input.colorBlendMode, input.patchOpacity),
        input.patchKind < 0.5);
    let addressedTexCoord = address_texture_coordinates(textureCoord, addressModes);

    var color: vec4<f32>;
    if (input.patchKind > 0.5 && input.patchKind < 2.5) {
        color = input.color;
    } else {
        var texColor = sample_image(texture_image_sample_input(input), addressedTexCoord, addressModes,
            textureCoordDx, textureCoordDy);
        if (input.color.b < -0.5) {
            texColor.a = 1.0;
        }
        if (input.patchKind > 2.5) {
            var source = texColor;
            if (input.patchKind > 3.5) {
                source = atlas_unpremultiply(source);
            }
            let blended = blend_atlas_color(source, input.color, u32(round(input.colorBlendMode)));
            let coverage = abs(input.patchOpacity);
            if (input.patchKind > 3.5) {
                color = vec4<f32>(blended.rgb * blended.a * coverage, blended.a * coverage);
            } else {
                color = vec4<f32>(blended.rgb, blended.a * coverage);
            }
        } else {
            let opacity = abs(input.color.a);
            let sourceIsPremultiplied = is_tile_page(input) || input.color.g > 0.5;
            let rgbScale = select(input.color.r, opacity, is_tile_page(input));
            if (uniforms.boundedSourcePass > 1.5) {
                var rasterRgb = texColor.rgb;
                if (sourceIsPremultiplied) {
                    rasterRgb = atlas_unpremultiply(texColor).rgb;
                }
                color = vec4<f32>(rasterRgb, 1.0);
            } else {
                color = vec4<f32>(texColor.rgb * rgbScale, texColor.a * opacity);
            }
        }
    }

    let ordinary = input.patchKind < 0.5;
    let premultiplied = select(
        (input.patchKind > 1.5 && input.patchKind < 2.5) || input.patchKind > 3.5,
        is_tile_page(input) || input.color.g > 0.5,
        ordinary);
    return vec4<f32>(color.rgb * select(color.a, 1.0, premultiplied), color.a);
}
