// Algorithm: Native instanced glyph shader with inline storage-buffer analytic clipping and exact tile-local textureLoad fast path for canonical upright grayscale/aliased frames.
// Time complexity: O(1) per vertex and fragment (plus O(k) for k in 0..4 inline clips).
// Space complexity: Reuses exact 96-byte gpu_glyph_instance (clipPacked in offset 92 padding slot).
struct TextStyle {
    color: vec4<f32>,
    textRenderingMode: u32,
    pad0: u32,
    pad1: u32,
    pad2: u32,
};

struct VertexInput {
    @builtin(vertex_index) vertexIndex: u32,
    @location(0) snappedLogicalPos: vec2<f32>,
    @location(1) basisX: vec2<f32>,
    @location(2) basisY: vec2<f32>,
    @location(3) bearSize: vec4<f32>,
    @location(4) texCoords: vec4<f32>,
    @location(5) color: vec4<f32>,
    @location(6) scaleBoldItalicUseMvp: vec4<f32>,
    @location(7) brushIndex: f32,
    @location(8) clipPacked: u32,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) texCoord: vec2<f32>,
    @location(2) cornerRadius: f32,
    @location(3) strokeThickness: f32,
    @location(4) textMode: f32,
    @location(5) @interpolate(flat) texelBounds: vec4<f32>,
    @location(6) @interpolate(flat) physicalGlyphFrame: vec4<f32>,
    @location(7) @interpolate(flat) canonicalPhysicalFrame: u32,
    @location(8) @interpolate(flat) physicalGlyphInverseRow: vec2<f32>,
    @location(9) @interpolate(flat) clipPacked: u32,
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
    let style = textStyles[u32(max(input.brushIndex, 0.0))];
    let frame = text_glyph_vertex(
        TextGlyphInstance(input.vertexIndex, input.snappedLogicalPos, input.basisX,
            input.basisY, input.bearSize, input.texCoords, input.color,
            input.scaleBoldItalicUseMvp, input.brushIndex),
        style.color, style.textRenderingMode, input.brushIndex >= 0.0);
    return VertexOutput(frame.position, frame.color, frame.texCoord,
        frame.cornerRadius, frame.strokeThickness, frame.textMode, frame.texelBounds,
        frame.physicalGlyphFrame, frame.canonicalPhysicalFrame, frame.physicalGlyphInverseRow,
        input.clipPacked);
}

fn native_text_fs(input: VertexOutput) -> vec4<f32> {
    let texCoord = text_glyph_coverage_tex_coord(input.texCoord, input.position.xy,
        input.texelBounds, input.physicalGlyphFrame, input.physicalGlyphInverseRow, input.canonicalPhysicalFrame);
    let maskAlpha = sample_inline_analytic_clip_alpha(input.position.xy, uniforms.renderOrigin, input.clipPacked);

    // Exact integer texel load when canonical 1:1 physical upright grayscale/aliased glyph:
    // completely invariant to atlas growth (#shared-engine) and bit-exact with v0.1.0-preview.70.
    let atlasMin = input.texelBounds.xy - vec2<f32>(0.5);
    let atlasSpan = input.texelBounds.zw + vec2<f32>(0.5) - atlasMin;
    let exactOneToOne = input.canonicalPhysicalFrame == 1u &&
        input.textMode < 1.5 &&
        all(abs(input.physicalGlyphFrame.zw - atlasSpan) < vec2<f32>(0.0005)) &&
        all(abs(input.physicalGlyphFrame.xy - round(input.physicalGlyphFrame.xy)) < vec2<f32>(0.0005));

    // Evaluate filtered derivatives in uniform control flow before branching.
    let coverageDims = textureDimensions(atlasTexture);
    let colorDims = textureDimensions(colorAtlasTexture);
    let selectedDims = select(coverageDims, colorDims, input.textMode > 2.5);
    let selectedSize = vec2<f32>(f32(selectedDims.x), f32(selectedDims.y));
    let atlasCoord = clamp(texCoord, input.texelBounds.xy, input.texelBounds.zw) / selectedSize;
    let atlasCoordDx = dpdx(atlasCoord);
    let atlasCoordDy = dpdy(atlasCoord);

    if (maskAlpha <= 0.0) {
        discard;
    }

    if (exactOneToOne) {
        let texel = vec2<i32>(floor(clamp(texCoord, input.texelBounds.xy, input.texelBounds.zw)));
        let alpha = textureLoad(atlasTexture, texel, 0).r;
        let aliasedText = input.cornerRadius < 0.0;
        let gamma = abs(input.cornerRadius);
        let grayscaleAlpha = text_coverage_to_alpha(alpha, input.strokeThickness, gamma, aliasedText);
        return vec4<f32>(input.color.rgb, input.color.a * grayscaleAlpha * maskAlpha);
    }

    if (input.textMode > 2.5) {
        let atlasColor = textureSampleGrad(colorAtlasTexture, atlasSampler, atlasCoord, atlasCoordDx, atlasCoordDy);
        return vec4<f32>(atlasColor.rgb, atlasColor.a * input.color.a * maskAlpha);
    }

    let atlasColor = textureSampleGrad(atlasTexture, atlasSampler, atlasCoord, atlasCoordDx, atlasCoordDy);
    let alpha = atlasColor.r;
    let aliasedText = input.cornerRadius < 0.0;
    let gamma = abs(input.cornerRadius);
    let grayscaleAlpha = text_coverage_to_alpha(alpha, input.strokeThickness, gamma, aliasedText);

    if (input.textMode > 1.5) {
        let atlasSize = vec2<f32>(f32(coverageDims.x), f32(coverageDims.y));
        let subpixelOffset = vec2<f32>(1.0 / max(atlasSize.x * 3.0, 1.0), 0.0);
        let atlasMinUv = input.texelBounds.xy / atlasSize;
        let atlasMaxUv = input.texelBounds.zw / atlasSize;
        let redCov = textureSampleGrad(atlasTexture, atlasSampler, clamp(atlasCoord - subpixelOffset, atlasMinUv, atlasMaxUv), atlasCoordDx, atlasCoordDy).r;
        let blueCov = textureSampleGrad(atlasTexture, atlasSampler, clamp(atlasCoord + subpixelOffset, atlasMinUv, atlasMaxUv), atlasCoordDx, atlasCoordDy).r;
        let rgbCov = vec3<f32>(
            text_coverage_to_alpha(redCov, input.strokeThickness, gamma, false),
            text_coverage_to_alpha(alpha, input.strokeThickness, gamma, false),
            text_coverage_to_alpha(blueCov, input.strokeThickness, gamma, false)) * input.color.a * maskAlpha;
        let finalAlpha = max(max(rgbCov.r, rgbCov.g), rgbCov.b);
        if (finalAlpha <= 0.0001) {
            return vec4<f32>(0.0);
        }
        return vec4<f32>(input.color.rgb * (rgbCov / finalAlpha), finalAlpha);
    }

    return vec4<f32>(input.color.rgb, input.color.a * grayscaleAlpha * maskAlpha);
}

@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    return native_text_fs(input);
}

@fragment
fn fs_main_premultiplied(input: VertexOutput) -> @location(0) vec4<f32> {
    let color = native_text_fs(input);
    return vec4<f32>(color.rgb * color.a, color.a);
}
