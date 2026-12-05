// Algorithm: Inline-clipped retained-image shader reusing the shared frame-wide analyticClips storage buffer to avoid per-image mask passes and span breaks.
// Prefixed with TextureImageSamplingCommon.wgsl and NativeAnalyticClipCommon.wgsl.
// Time complexity: O(1) texture sample + O(k) inline clips for k in 0..5.
// Space complexity: O(1) per vertex/fragment; reuses vector_vertex stride with clipPacked at location(7).
struct VertexInput {
    @location(0) position: vec2<f32>,
    @location(1) color: vec4<f32>,
    @location(2) texCoord: vec2<f32>,
    @location(3) patchKind: f32,
    @location(4) cubicResampler: vec2<f32>,
    @location(5) colorBlendMode: f32,
    @location(6) patchOpacity: f32,
    @location(7) clipPacked: u32,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) texCoord: vec2<f32>,
    @location(2) @interpolate(flat) cubicResampler: vec2<f32>,
    @location(3) @interpolate(flat) patchKind: f32,
    @location(4) @interpolate(flat) colorBlendMode: f32,
    @location(5) @interpolate(flat) patchOpacity: f32,
    @location(6) @interpolate(flat) clipPacked: u32,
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
@group(0) @binding(1) var<storage, read> analyticClips: array<NativeMaskSampling>;
@group(1) @binding(0) var texSampler: sampler;
@group(1) @binding(1) var texTexture: texture_2d<f32>;

@vertex
fn vs_main(input: VertexInput) -> VertexOutput {
    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(input.position, 0.0, 1.0);
    output.color = input.color;
    output.texCoord = input.texCoord;
    output.cubicResampler = input.cubicResampler;
    output.patchKind = input.patchKind;
    output.colorBlendMode = input.colorBlendMode;
    output.patchOpacity = input.patchOpacity;
    output.clipPacked = input.clipPacked;
    return output;
}

fn is_tile_page(input: VertexOutput) -> bool {
    return texture_is_tile_page(input.patchKind);
}

fn texture_image_sample_input(input: VertexOutput) -> TextureImageSampleInput {
    return TextureImageSampleInput(input.color, input.texCoord,
        input.cubicResampler, input.patchKind, input.patchOpacity);
}

@fragment
fn fs_retained_image_inline_clipped(input: VertexOutput) -> @location(0) vec4<f32> {
    let textureCoord = input.texCoord;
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

    let ordinary = input.patchKind < 0.5;
    let premultiplied = select(
        (input.patchKind > 1.5 && input.patchKind < 2.5),
        is_tile_page(input) || input.color.g > 0.5,
        ordinary);
    let premul = vec4<f32>(color.rgb * select(color.a, 1.0, premultiplied), color.a);
    let clipAlpha = sample_inline_analytic_clip_alpha(
        input.position.xy, uniforms.renderOrigin, input.clipPacked);
    if (clipAlpha <= 0.0) {
        discard;
    }
    return premul * clipAlpha;
}
