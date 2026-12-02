// Algorithm: Compact 32-byte upright instanced glyph shader with inline storage-buffer analytic
// clipping and exact 1:1 textureLoad fast path (bit-exact with v0.1.0-preview.70 text quality).
// Time complexity: O(1) per vertex and fragment (plus O(k) for k in 0..4 inline clips).
// Space complexity: 32 bytes per glyph instance (3x smaller than legacy 96-byte gpu_glyph_instance).
struct TextStyle {
    color: vec4<f32>,
    textRenderingMode: u32,
    pad0: u32,
    pad1: u32,
    pad2: u32,
};

struct VertexInput {
    @builtin(vertex_index) vertexIndex: u32,
    @location(0) posXY: vec2<f32>,
    @location(1) atlasXY: u32,
    @location(2) atlasWH: u32,
    @location(3) stylePacked: u32,
    @location(4) colorRGBA: u32,
    @location(5) clipPacked: u32,
    @location(6) flags: u32,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) texCoord: vec2<f32>,
    @location(2) @interpolate(flat) texelBounds: vec4<f32>,
    @location(3) @interpolate(flat) physicalGlyphFrame: vec4<f32>,
    @location(4) @interpolate(flat) strokeAndGamma: vec2<f32>,
    @location(5) @interpolate(flat) clipPacked: u32,
    @location(6) @interpolate(flat) canonicalAndExact: u32,
};

struct Uniforms {
    projection: mat4x4<f32>,
    mvp: mat4x4<f32>,
    view: mat4x4<f32>,
    canvasSize: vec2<f32>,
    dpiScale: f32,
    pad0: f32,
    renderOrigin: vec2<f32>,
    pad1: vec2<f32>,
};

@group(0) @binding(0) var<uniform> uniforms: Uniforms;
@group(0) @binding(1) var<storage, read> textStyles: array<TextStyle>;
@group(0) @binding(2) var<storage, read> analyticClips: array<NativeMaskSampling>;

@group(1) @binding(0) var atlasSampler: sampler;
@group(1) @binding(1) var atlasTexture: texture_2d<f32>;
@group(1) @binding(2) var colorAtlasTexture: texture_2d<f32>;

@vertex
fn vs_main(input: VertexInput) -> VertexOutput {
    var local_uv = vec2<f32>(0.0, 0.0);
    if (input.vertexIndex == 1u) {
        local_uv = vec2<f32>(1.0, 0.0);
    } else if (input.vertexIndex == 2u || input.vertexIndex == 4u) {
        local_uv = vec2<f32>(1.0, 1.0);
    } else if (input.vertexIndex == 5u) {
        local_uv = vec2<f32>(0.0, 1.0);
    }

    let atlasMin = vec2<f32>(f32(input.atlasXY & 0xFFFFu), f32(input.atlasXY >> 16u));
    let atlasSizePx = vec2<f32>(f32(input.atlasWH & 0xFFFFu), f32(input.atlasWH >> 16u));
    let atlasMax = atlasMin + atlasSizePx;
    let logicalSize = atlasSizePx / uniforms.dpiScale;
    let finalPosLogical = input.posXY + local_uv * logicalSize;

    let styleIndex = input.stylePacked & 0xFFFFFu;
    let coverageTransfer = f32((input.stylePacked >> 20u) & 0xFFu);
    let style = textStyles[styleIndex];
    let aliasedText = style.textRenderingMode == 1u;

    let q0 = input.posXY;
    let q2 = q0 + logicalSize;
    let physicalFrame = vec4<f32>(q0 * uniforms.dpiScale, (q2 - q0) * uniforms.dpiScale);
    let canonical = select(0u, 1u, uniforms.pad0 == -1.0 && all(physicalFrame.zw > vec2<f32>(0.0)));
    let exactOneToOne = canonical == 1u &&
        all(abs(physicalFrame.zw - atlasSizePx) < vec2<f32>(0.0005)) &&
        all(abs(physicalFrame.xy - round(physicalFrame.xy)) < vec2<f32>(0.0005));

    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(finalPosLogical, 0.0, 1.0);
    output.color = style.color;
    output.texCoord = mix(atlasMin, atlasMax, local_uv);
    output.texelBounds = vec4<f32>(atlasMin + vec2<f32>(0.5), atlasMax - vec2<f32>(0.5));
    output.physicalGlyphFrame = select(vec4<f32>(0.0, 0.0, 1.0, 1.0), physicalFrame, canonical == 1u);
    output.strokeAndGamma = vec2<f32>(
        select(1.15, -coverageTransfer, coverageTransfer > 0.0),
        select(1.43, -1.43, aliasedText));
    output.clipPacked = input.clipPacked;
    output.canonicalAndExact = canonical | select(0u, 2u, exactOneToOne);
    return output;
}

@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    let canonical = input.canonicalAndExact & 1u;
    let exactOneToOne = (input.canonicalAndExact & 2u) != 0u;
    let atlasMin = input.texelBounds.xy - vec2<f32>(0.5);
    let atlasSpan = input.texelBounds.zw + vec2<f32>(0.5) - atlasMin;
    let texCoord = select(
        input.texCoord,
        atlasMin + (input.position.xy - input.physicalGlyphFrame.xy) * (atlasSpan / input.physicalGlyphFrame.zw),
        canonical == 1u);

    let coverageDims = textureDimensions(atlasTexture);
    let atlasSize = vec2<f32>(f32(coverageDims.x), f32(coverageDims.y));
    let atlasCoord = clamp(texCoord, input.texelBounds.xy, input.texelBounds.zw) / atlasSize;
    let atlasCoordDx = dpdx(atlasCoord);
    let atlasCoordDy = dpdy(atlasCoord);

    let maskAlpha = sample_inline_analytic_clip_alpha(input.position.xy, uniforms.renderOrigin, input.clipPacked);
    if (maskAlpha <= 0.0) {
        discard;
    }

    var alpha: f32;
    if (exactOneToOne) {
        let texel = vec2<i32>(floor(clamp(texCoord, input.texelBounds.xy, input.texelBounds.zw)));
        alpha = textureLoad(atlasTexture, texel, 0).r;
    } else {
        alpha = textureSampleGrad(atlasTexture, atlasSampler, atlasCoord, atlasCoordDx, atlasCoordDy).r;
    }

    let aliasedText = input.strokeAndGamma.y < 0.0;
    let gamma = abs(input.strokeAndGamma.y);
    let grayscaleAlpha = text_coverage_to_alpha(alpha, input.strokeAndGamma.x, gamma, aliasedText);
    return vec4<f32>(input.color.rgb, input.color.a * grayscaleAlpha * maskAlpha);
}
