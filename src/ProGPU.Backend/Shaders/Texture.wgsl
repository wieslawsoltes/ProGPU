// Algorithm: Transform batched image/lattice/atlas quads, sample occupied zero-origin tile pages with per-tap clamp/repeat/mirror addressing independent of pooled allocation size, emit fixed-color cells without sampling, or sample nearest, linear, Mitchell-Netravali cubic, or a retained-cache Fant-style bounded area footprint; atlas sprites optionally combine sampled source and per-sprite destination colors with a Skia blend mode; semantic color processing optionally applies Skia-compatible post-transform luminance-to-alpha.
// Time complexity: O(1) per invocation; fixed-color cells perform no image sample, native nearest/linear uses one sampler operation, explicit nearest/linear uses 1/4 base-level texel loads, cubic and Fant filtering perform fixed 4x4 sample footprints (explicit full-image and occupied-page Fant use 4 bilinear loads per stratum, at most 64 loads), optional semantic color processing performs five fixed dot products plus one luminance dot product, atlas color blending uses bounded scalar work, and semantic mask chains evaluate at most four analytic rounded masks.
// Space complexity: O(1) local storage and bounded texture bandwidth per fragment; texture masks add one sample plus a fixed axis-aligned or affine UV transform, color matrices add one 96-byte uniform record containing 80 bytes of coefficients, and nested analytic masks use one primary 96-byte record plus one fixed 288-byte continuation record without another texture.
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
    @location(7) @interpolate(flat) sourceLayerOpacity: f32,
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

@vertex
fn vs_main(input: VertexInput) -> VertexOutput {
    var output: VertexOutput;
    var pos = input.position;
    output.position = uniforms.projection * vec4<f32>(pos, 0.0, 1.0);
    output.color = input.color;
    let projectiveQ = select(1.0, input.projectiveQ, abs(input.projectiveQ) > 0.000001);
    output.texCoord = input.texCoord * projectiveQ;
    output.projectiveQ = projectiveQ;
    output.cubicResampler = input.cubicResampler;
    output.patchKind = input.patchKind;
    output.colorBlendMode = input.colorBlendMode;
    output.patchOpacity = input.patchOpacity;
    output.sourceLayerOpacity = input.color.a;
    return output;
}

    @group(1) @binding(0) var texSampler: sampler;
@group(1) @binding(1) var texTexture: texture_2d<f32>;
@group(2) @binding(0) var maskSampler: sampler;
@group(2) @binding(1) var maskTexture: texture_2d<f32>;

@group(2) @binding(2) var<uniform> maskSampling: MaskSamplingUniforms;
@group(3) @binding(2) var<uniform> colorMatrixSampling: MaskSamplingUniforms;

struct MaskChainUniforms {
    masks: array<MaskSamplingUniforms, 3>,
};

@group(2) @binding(3) var<uniform> maskChain: MaskChainUniforms;

fn rounded_mask_alpha_local(
    local: vec2<f32>,
    dlocalDx: vec2<f32>,
    dlocalDy: vec2<f32>,
    bounds: vec4<f32>,
    radiiX: vec4<f32>,
    radiiY: vec4<f32>) -> f32 {
    let edgeX = max(bounds.x - local.x, local.x - bounds.z);
    let edgeY = max(bounds.y - local.y, local.y - bounds.w);
    let edge = max(edgeX, edgeY);
    let edgeFw = select(
        abs(dlocalDx.y) + abs(dlocalDy.y),
        abs(dlocalDx.x) + abs(dlocalDy.x),
        edgeX >= edgeY);
    var center = vec2<f32>(0.0);
    var radius = vec2<f32>(0.0);
    var usesCorner = false;
    if (local.x < bounds.x + radiiX.x && local.y < bounds.y + radiiY.x) {
        radius = vec2<f32>(radiiX.x, radiiY.x);
        center = vec2<f32>(bounds.x + radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.y && local.y < bounds.y + radiiY.y) {
        radius = vec2<f32>(radiiX.y, radiiY.y);
        center = vec2<f32>(bounds.z - radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.z && local.y > bounds.w - radiiY.z) {
        radius = vec2<f32>(radiiX.z, radiiY.z);
        center = vec2<f32>(bounds.z - radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x < bounds.x + radiiX.w && local.y > bounds.w - radiiY.w) {
        radius = vec2<f32>(radiiX.w, radiiY.w);
        center = vec2<f32>(bounds.x + radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    }
    let safeRadius = max(radius, vec2<f32>(0.000001));
    let delta = local - center;
    let ellipsePoint = delta / safeRadius;
    let ellipse = dot(ellipsePoint, ellipsePoint) - 1.0;
    let ellipseGrad = 2.0 * delta / (safeRadius * safeRadius);
    let ellipseFw = abs(dot(ellipseGrad, dlocalDx)) + abs(dot(ellipseGrad, dlocalDy));
    let implicit = select(edge, ellipse, usesCorner);
    let antialiasWidth = max(select(edgeFw, ellipseFw, usesCorner), 0.0001);
    return clamp(0.5 - implicit / antialiasWidth, 0.0, 1.0);
}

fn analytic_rounded_mask_alpha_for(position: vec2<f32>, sampling: MaskSamplingUniforms) -> f32 {
    let local = vec2<f32>(
        dot(vec3<f32>(position, 1.0), sampling.coordinate0.xyz),
        dot(vec3<f32>(position, 1.0), sampling.coordinate1.xyz));
    if (sampling.options.x == 5.0) {
        // Explicit target-axis source clip only: exact rectangular pixel area.
        // The CPU retains projected physical edges and the unit-pixel frame.
        // O(1), no derivatives, samples, epsilon or rounded-distance corner.
        let pixel = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.y);
        let overlap = max(min(local + 0.5 * pixel, sampling.bounds.zw) -
            max(local - 0.5 * pixel, sampling.bounds.xy), vec2<f32>(0.0));
        let coverage = clamp(overlap / pixel, vec2<f32>(0.0), vec2<f32>(1.0));
        return coverage.x * coverage.y;
    }
    let dlocalDx = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.x);
    let dlocalDy = vec2<f32>(sampling.coordinate0.y, sampling.coordinate1.y);
    let outerAlpha = rounded_mask_alpha_local(local, dlocalDx, dlocalDy, sampling.bounds, sampling.cornerRadiiX, sampling.cornerRadiiY);
    if (sampling.options.x < 2.5) {
        return outerAlpha;
    }
    if (sampling.options.x > 3.5) {
        let innerAlpha = rounded_mask_alpha_local(
            local,
            dlocalDx,
            dlocalDy,
            vec4<f32>(sampling.coordinate0.w, sampling.coordinate1.w, sampling.options.z, sampling.options.w),
            vec4<f32>(0.0),
            vec4<f32>(0.0));
        return outerAlpha * (1.0 - innerAlpha);
    }
    let inset = sampling.options.z;
    let innerAlpha = rounded_mask_alpha_local(
        local,
        dlocalDx,
        dlocalDy,
        sampling.bounds + vec4<f32>(inset, inset, -inset, -inset),
        max(sampling.cornerRadiiX - vec4<f32>(inset), vec4<f32>(0.0)),
        max(sampling.cornerRadiiY - vec4<f32>(inset), vec4<f32>(0.0)));
    return outerAlpha * (1.0 - innerAlpha);
}

fn analytic_rounded_mask_alpha(position: vec2<f32>) -> f32 {
    return analytic_rounded_mask_alpha_for(position, maskSampling);
}

fn sample_mask_chain_alpha(position: vec2<f32>) -> f32 {
    let targetPosition = position + uniforms.renderOrigin;
    var alpha = 1.0;
    for (var index = 0u; index < 3u; index++) {
        let sampling = maskChain.masks[index];
        if (sampling.options.x > 1.5) {
            alpha *= analytic_rounded_mask_alpha_for(targetPosition, sampling) * sampling.options.y;
        }
    }
    return alpha;
}

fn sample_mask_alpha(position: vec2<f32>) -> f32 {
    if (maskSampling.options.x < 0.5) {
        return 1.0;
    }

    let targetPosition = position + uniforms.renderOrigin;
    if (maskSampling.options.x > 1.5) {
        return analytic_rounded_mask_alpha(targetPosition) *
            maskSampling.options.y;
    }
    return sample_texture_mask_alpha(targetPosition, maskSampling, maskTexture, maskSampler);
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

// Sprite is the blend source and the optional per-sprite color is the destination, matching SkCanvas.drawAtlas.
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

fn texture_fs_main_with_mask(input: VertexOutput, maskAlpha: f32) -> vec4<f32> {
    let textureCoord = input.texCoord / max(abs(input.projectiveQ), 0.000001);
    let textureCoordDx = dpdx(textureCoord);
    let textureCoordDy = dpdy(textureCoord);
    let addressModes = select(
        vec2<f32>(0.0),
        vec2<f32>(input.colorBlendMode, input.patchOpacity),
        input.patchKind < 0.5);
    let addressedTexCoord = address_texture_coordinates(
        textureCoord,
        addressModes);
    if (maskAlpha <= 0.0) {
        discard;
    }

    // patchKind 1 carries straight fixed color; 2 carries premultiplied fixed color.
    if (input.patchKind > 0.5 && input.patchKind < 2.5) {
        if (input.patchKind > 1.5) {
            return vec4<f32>(input.color.rgb * maskAlpha, input.color.a * maskAlpha);
        }
        return vec4<f32>(input.color.rgb, input.color.a * maskAlpha);
    }

    var texColor = sample_image(texture_image_sample_input(input), addressedTexCoord, addressModes,
        textureCoordDx, textureCoordDy);
    if (input.color.b < -0.5) {
        texColor.a = 1.0;
    }

    // patchKind 3 carries straight atlas samples; 4 carries premultiplied atlas samples.
    if (input.patchKind > 2.5) {
        var source = texColor;
        if (input.patchKind > 3.5) {
            source = atlas_unpremultiply(source);
        }
        let blended = blend_atlas_color(source, input.color, u32(round(input.colorBlendMode)));
        let coverage = abs(input.patchOpacity) * maskAlpha;
        if (input.patchKind > 3.5) {
            return vec4<f32>(blended.rgb * blended.a * coverage, blended.a * coverage);
        }
        return vec4<f32>(blended.rgb, blended.a * coverage);
    }

    let opacity = abs(input.color.a);
    let sourceIsPremultiplied = is_tile_page(input) || input.color.g > 0.5;
    let rgbScale = select(input.color.r, opacity, is_tile_page(input));
    let coverage = opacity * maskAlpha;
    // A ROP3 bounded source is a GDI device-color input: source alpha does not
    // participate in the Boolean truth table. Preserve geometry/mask coverage
    // in alpha while materializing straight RGB, including straight alpha-zero
    // bitmap pixels.
    if (uniforms.boundedSourcePass > 1.5) {
        var rasterRgb = texColor.rgb;
        if (sourceIsPremultiplied) {
            rasterRgb = atlas_unpremultiply(texColor).rgb;
        }
        return vec4<f32>(rasterRgb, maskAlpha);
    }
    if (sourceIsPremultiplied) {
        return vec4<f32>(texColor.rgb * rgbScale * maskAlpha, texColor.a * coverage);
    }

    return vec4<f32>(texColor.rgb * rgbScale, texColor.a * coverage);
}

fn texture_fs_main(input: VertexOutput) -> vec4<f32> {
    let fragmentOrigin = select(
        vec2<f32>(0.0),
        uniforms.canvasSize,
        uniforms.boundedSourcePass > 0.5);
    let maskAlpha = sample_mask_alpha(input.position.xy + fragmentOrigin);
    return texture_fs_main_with_mask(input, maskAlpha);
}

@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    return texture_fs_main(input);
}

@fragment
fn fs_main_chain(input: VertexOutput) -> @location(0) vec4<f32> {
    let fragmentOrigin = select(
        vec2<f32>(0.0),
        uniforms.canvasSize,
        uniforms.boundedSourcePass > 0.5);
    let position = input.position.xy + fragmentOrigin;
    let maskAlpha = sample_mask_alpha(position) *
        sample_mask_chain_alpha(position);
    return texture_fs_main_with_mask(input, maskAlpha);
}

@fragment
fn fs_main_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return texture_fs_main_with_mask(input, 1.0);
}

// A retained stream may interleave straight uploads and premultiplied picture
// captures in one image pipeline. Normalize once to premultiplied output and
// use One/SrcOver blending; never multiply an already-premultiplied sample twice.
fn retained_image_premultiplied(input: VertexOutput, color: vec4<f32>) -> vec4<f32> {
    let ordinary = input.patchKind < 0.5;
    let premultiplied = select(
        (input.patchKind > 1.5 && input.patchKind < 2.5) || input.patchKind > 3.5,
        is_tile_page(input) || input.color.g > 0.5,
        ordinary);
    return vec4<f32>(color.rgb * select(color.a, 1.0, premultiplied), color.a);
}

@fragment
fn fs_retained_image(input: VertexOutput) -> @location(0) vec4<f32> {
    return retained_image_premultiplied(input, texture_fs_main(input));
}

@fragment
fn fs_retained_image_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return retained_image_premultiplied(input, texture_fs_main_with_mask(input, 1.0));
}

@fragment
fn fs_retained_image_chain(input: VertexOutput) -> @location(0) vec4<f32> {
    let fragmentOrigin = select(vec2<f32>(0.0), uniforms.canvasSize, uniforms.boundedSourcePass > 0.5);
    let position = input.position.xy + fragmentOrigin;
    let maskAlpha = sample_mask_alpha(position) * sample_mask_chain_alpha(position);
    return retained_image_premultiplied(input, texture_fs_main_with_mask(input, maskAlpha));
}

// Semantic retained images lower all fused affine color operations to this
// straight-RGBA 4x5 matrix. A 96-byte mask-shaped record stores the five vec4
// rows; the independent group-three record lets a state mask remain bound at
// group two without materializing an intermediate texture.
fn color_matrix_fs_main_with_mask(
    input: VertexOutput,
    matrix: MaskSamplingUniforms,
    maskAlpha: f32) -> vec4<f32> {
    let textureCoord = input.texCoord / max(abs(input.projectiveQ), 0.000001);
    let textureCoordDx = dpdx(textureCoord);
    let textureCoordDy = dpdy(textureCoord);
    let addressModes = select(
        vec2<f32>(0.0),
        vec2<f32>(input.colorBlendMode, input.patchOpacity),
        input.patchKind < 0.5);
    let addressedTexCoord = address_texture_coordinates(
        textureCoord,
        addressModes);
    var source = sample_image(texture_image_sample_input(input), addressedTexCoord, addressModes,
        textureCoordDx, textureCoordDy);
    if (input.color.b < -0.5) {
        source.a = 1.0;
    }
    if (is_tile_page(input) || input.color.g > 0.5) {
        source = atlas_unpremultiply(source);
    }
    var transformed = vec4<f32>(
        dot(source, matrix.coordinate0) + matrix.cornerRadiiY.x,
        dot(source, matrix.coordinate1) + matrix.cornerRadiiY.y,
        dot(source, matrix.bounds) + matrix.cornerRadiiY.z,
        dot(source, matrix.cornerRadiiX) + matrix.cornerRadiiY.w);
    if (matrix.options.x > 0.5) {
        let luminance = dot(
            transformed.rgb,
            vec3<f32>(0.2126, 0.7152, 0.0722));
        transformed = vec4<f32>(
            0.0,
            0.0,
            0.0,
            luminance * transformed.a);
    }
    transformed = clamp(
        transformed,
        vec4<f32>(0.0),
        vec4<f32>(1.0));
    return vec4<f32>(
        transformed.rgb * select(input.color.r, abs(input.color.a), is_tile_page(input)),
        transformed.a * abs(input.color.a) * maskAlpha);
}

@fragment
fn fs_main_color_matrix_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return color_matrix_fs_main_with_mask(input, maskSampling, 1.0);
}

@fragment
fn fs_main_color_matrix(input: VertexOutput) -> @location(0) vec4<f32> {
    let fragmentOrigin = select(
        vec2<f32>(0.0),
        uniforms.canvasSize,
        uniforms.boundedSourcePass > 0.5);
    let maskAlpha = sample_mask_alpha(input.position.xy + fragmentOrigin);
    return color_matrix_fs_main_with_mask(
        input,
        colorMatrixSampling,
        maskAlpha);
}

@fragment
fn fs_main_color_matrix_chain(input: VertexOutput) -> @location(0) vec4<f32> {
    let fragmentOrigin = select(
        vec2<f32>(0.0),
        uniforms.canvasSize,
        uniforms.boundedSourcePass > 0.5);
    let position = input.position.xy + fragmentOrigin;
    let maskAlpha = sample_mask_alpha(position) *
        sample_mask_chain_alpha(position);
    return color_matrix_fs_main_with_mask(
        input,
        colorMatrixSampling,
        maskAlpha);
}

@fragment
fn fs_main_premultiplied(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = texture_fs_main(input);
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_main_premultiplied_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = texture_fs_main_with_mask(input, 1.0);
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_mask(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = texture_fs_main(input);
    // Premultiplied R8 coverage: transparent fragments preserve earlier ink.
    return vec4<f32>(color.a, 0.0, 0.0, color.a);
}

@fragment
fn fs_mask_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = texture_fs_main_with_mask(input, 1.0);
    // Premultiplied R8 coverage: transparent fragments preserve earlier ink.
    return vec4<f32>(color.a, 0.0, 0.0, color.a);
}

fn layer_linear_unorm(input: VertexOutput, maskAlpha: f32) -> vec4<f32> {
    var unscaled = input;
    unscaled.color.r = 1.0;
    unscaled.color.a = select(1.0, -1.0, input.sourceLayerOpacity < 0.0);
    var color = texture_fs_main_with_mask(unscaled, 1.0);
    // Group opacity scales the retained premultiplied source bytes before
    // blending. Its quantized alpha owns the complementary destination weight.
    // Geometric coverage remains independent and is applied after that step.
    // Recover the stored bytes before scaling, and retain the uniform source
    // opacity without raster interpolation. Either normalized-byte arithmetic
    // or an interpolated constant can otherwise move an exact half-byte tie.
    let opacity = abs(input.sourceLayerOpacity);
    if (opacity != 1.0) {
        let sourceBytes = floor(clamp(color, vec4<f32>(0.0), vec4<f32>(1.0)) * 255.0 + 0.5);
        color = floor(sourceBytes * opacity + 0.5) / 255.0;
    }
    return color * maskAlpha;
}

@fragment
fn fs_layer_linear_unorm(input: VertexOutput) -> @location(0) vec4<f32> {
    let fragmentOrigin = select(
        vec2<f32>(0.0), uniforms.canvasSize, uniforms.boundedSourcePass > 0.5);
    return layer_linear_unorm(input, sample_mask_alpha(input.position.xy + fragmentOrigin));
}

@fragment
fn fs_layer_linear_unorm_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return layer_linear_unorm(input, 1.0);
}

// Layer coverage is NOT source alpha. A copied background or transparent Clear
// must not change the opacity/geometric-mask weight of the final replacement.
@fragment
fn fs_layer_coverage(input: VertexOutput) -> @location(0) vec4<f32> {
    let fragmentOrigin = select(
        vec2<f32>(0.0), uniforms.canvasSize, uniforms.boundedSourcePass > 0.5);
    return vec4<f32>(abs(input.color.a) *
        sample_mask_alpha(input.position.xy + fragmentOrigin));
}

@fragment
fn fs_layer_coverage_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return vec4<f32>(abs(input.color.a));
}
