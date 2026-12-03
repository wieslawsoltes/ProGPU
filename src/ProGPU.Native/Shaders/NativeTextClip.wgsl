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
    return text_glyph_color_with_mask_alpha(input.color, texCoord, input.texelBounds,
        input.textMode, input.cornerRadius, input.strokeThickness, maskAlpha);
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
