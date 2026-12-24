//! Exact `#[repr(C)]` GPU record layouts matching `progpu_native_gpu_records.hpp` and WGSL shaders.

use bytemuck::{Pod, Zeroable};

/// Frame transform & viewport uniforms (224 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuUniforms {
    pub projection: [f32; 16],
    pub mvp: [f32; 16],
    pub view: [f32; 16],
    pub canvas_size: [f32; 2],
    pub dpi_scale: f32,
    pub pad0: f32,
    pub render_origin: [f32; 2],
    pub pad1: [f32; 2],
}
const _: () = assert!(size_of::<GpuUniforms>() == 224);

impl GpuUniforms {
    /// Creates orthographic logical-to-NDC projection uniforms matching C++ `create_uniforms`.
    pub fn ortho(
        width: u32,
        height: u32,
        dpi_scale: f32,
        render_origin: [f32; 2],
        canonical_text: bool,
    ) -> Self {
        let w = (width as f32 / dpi_scale).max(1.0e-6);
        let h = (height as f32 / dpi_scale).max(1.0e-6);
        let sx = 2.0 / w;
        let sy = -2.0 / h;
        let projection = [
            sx, 0.0, 0.0, 0.0, 0.0, sy, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, -1.0, 1.0, 0.0, 1.0,
        ];
        let identity = [
            1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0,
        ];
        Self {
            projection,
            mvp: identity,
            view: identity,
            canvas_size: [w, h],
            dpi_scale,
            pad0: if canonical_text { -1.0 } else { 0.0 },
            render_origin,
            pad1: [0.0, 0.0],
        }
    }
}

/// Mask sampling / inline analytic clip record (96 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub(crate) struct GpuMaskSamplingUniforms {
    pub coordinate0: [f32; 4],
    pub coordinate1: [f32; 4],
    pub bounds: [f32; 4],
    pub corner_radii_x: [f32; 4],
    pub corner_radii_y: [f32; 4],
    pub options: [f32; 4],
}
const _: () = assert!(size_of::<GpuMaskSamplingUniforms>() == 96);

/// Three-entry analytic mask chain uniform block (288 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuMaskChainUniforms {
    pub masks: [GpuMaskSamplingUniforms; 3],
}
const _: () = assert!(size_of::<GpuMaskChainUniforms>() == 288);

/// Converts a finite `f32` to IEEE-754 binary16 (round-to-nearest-even), matching `pack_f16` in
/// `progpu_native_gpu_records.hpp` and WGSL `unpack2x16float`.
#[inline]
pub(crate) fn pack_f16(value: f32) -> u16 {
    if !value.is_finite() {
        return 0;
    }
    let bits = value.to_bits();
    let sign = ((bits >> 16) & 0x8000) as u16;
    let abs_bits = bits & 0x7FFF_FFFF;
    // 0x477F_F000 (65520.0) is the smallest finite f32 that rounds to +Inf (0x7C00) in binary16.
    if abs_bits >= 0x477F_F000 {
        return sign | 0x7BFF;
    }
    if abs_bits < 0x3880_0000 {
        if abs_bits < 0x3300_0000 {
            return sign;
        }
        let exp = (abs_bits >> 23) as i32;
        let shift = 113 - exp;
        let mant = (abs_bits & 0x007F_FFFF) | 0x0080_0000;
        let round_bit = 1u32 << (shift + 12);
        let rounded = mant + round_bit - 1 + ((mant >> (shift + 13)) & 1);
        return sign | (rounded >> (shift + 13)) as u16;
    }
    let exp = ((abs_bits >> 23) - 112) << 10;
    let mant = abs_bits & 0x007F_FFFF;
    let rounded = mant + 0x0FFF + ((mant >> 13) & 1);
    sign | (exp + (rounded >> 13)) as u16
}

#[inline]
pub(crate) fn pack_2x16_float(a: f32, b: f32) -> u32 {
    (pack_f16(a) as u32) | ((pack_f16(b) as u32) << 16)
}

/// 64-byte instanced solid rectangle / 4-corner rounded-rect / ellipse / shadow record for
/// `NativeSolidBox.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuSolidBoxInstance {
    pub center_half: [f32; 4],
    pub axes: [f32; 4],
    pub color: [f32; 4],
    pub radii_packed: [u32; 2],
    pub params_packed: u32,
    pub clip_flags: u32,
}
const _: () = assert!(size_of::<GpuSolidBoxInstance>() == 64);

/// 32-byte instanced GPU-expanded analytic stroke segment for `NativeStroke.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuStrokeInstance {
    pub endpoints: [f32; 4],
    pub color_rgba8: u32,
    pub half_width: f32,
    pub caps_flags: u32,
    pub clip_packed: u32,
}
const _: () = assert!(size_of::<GpuStrokeInstance>() == 32);

/// 48-byte instanced analytical monotone-X area trapezoid for `NativeMonotoneArea.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuMonotoneAreaInstance {
    pub top_segment: [f32; 4],
    pub grad_plane: [f32; 4],
    pub color0_rgba8: u32,
    pub color1_rgba8: u32,
    pub flags: u32,
    pub clip_packed: u32,
}
const _: () = assert!(size_of::<GpuMonotoneAreaInstance>() == 48);

/// 96-byte general positioned glyph instance for `Text.wgsl` and `NativeTextClip.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuGlyphInstance {
    pub snapped_logical_position: [f32; 2],
    pub basis_x: [f32; 2],
    pub basis_y: [f32; 2],
    pub bear_size: [f32; 4],
    pub texture_coordinates: [f32; 4],
    pub color: [f32; 4],
    pub scale_bold_italic_flags: [f32; 4],
    pub brush_index: f32,
    pub clip_packed: u32,
}
const _: () = assert!(size_of::<GpuGlyphInstance>() == 96);

/// 32-byte compact upright glyph instance for `TextUpright.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuUprightGlyphInstance {
    pub pos_xy: [f32; 2],
    pub atlas_xy: u32,
    pub atlas_wh: u32,
    pub style_packed: u32,
    pub color_rgba8: u32,
    pub clip_packed: u32,
    pub flags: u32,
}
const _: () = assert!(size_of::<GpuUprightGlyphInstance>() == 32);

/// 32-byte GPU text style storage entry matching `Text.wgsl` & `TextUpright.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuTextStyle {
    pub color: [f32; 4],
    pub text_rendering_mode: u32,
    pub pad0: u32,
    pub pad1: u32,
    pub pad2: u32,
}
const _: () = assert!(size_of::<GpuTextStyle>() == 32);

/// 32-byte scatter raster entry for `NativePathScatter.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuScatterRaster {
    pub atlas_x: u32,
    pub atlas_y: u32,
    pub width: u32,
    pub height: u32,
    pub offset: u32,
    pub row_bytes: u32,
    pub atlas_size: u32,
    pub reserved: u32,
}
const _: () = assert!(size_of::<GpuScatterRaster>() == 32);

/// 32-byte path record for `PathRasterizer.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuPathRecord {
    pub start_segment: u32,
    pub segment_count: u32,
    pub min_x: f32,
    pub min_y: f32,
    pub max_x: f32,
    pub max_y: f32,
    pub fill_rule: u32,
    pub pad1: u32,
}
const _: () = assert!(size_of::<GpuPathRecord>() == 32);

/// 48-byte path rasterizer dispatch uniform entry for `PathRasterizer.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuPathUniforms {
    pub x_start: f32,
    pub y_start: f32,
    pub scale_x: f32,
    pub scale_y: f32,
    pub path_index: u32,
    pub output_offset_words: u32,
    pub output_row_words: u32,
    pub width: u32,
    pub height: u32,
    pub sample_grid: u32,
    pub path_index_b: u32,
    pub path_op_kind: u32,
}
const _: () = assert!(size_of::<GpuPathUniforms>() == 48);

/// 48-byte path/glyph segment matching `PathRasterizerCommon.wgsl` and `GlyphRasterizer.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuSegment {
    pub p0: [f32; 2],
    pub p1: [f32; 2],
    pub p2: [f32; 2],
    pub p3: [f32; 2],
    pub segment_type: u32,
    pub pad0: u32,
    pub pad1: u32,
    pub pad2: u32,
}
const _: () = assert!(size_of::<GpuSegment>() == 48);

/// 32-byte glyph record for `GlyphRasterizer.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuGlyphRecord {
    pub start_segment: u32,
    pub segment_count: u32,
    pub min_x: f32,
    pub min_y: f32,
    pub max_x: f32,
    pub max_y: f32,
    pub pad0: u32,
    pub pad1: u32,
}
const _: () = assert!(size_of::<GpuGlyphRecord>() == 32);

/// 48-byte glyph rasterizer uniform for `GlyphRasterizer.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuGlyphUniforms {
    pub x_start: f32,
    pub y_start: f32,
    pub scale: f32,
    pub glyph_index: u32,
    pub output_offset_words: u32,
    pub output_row_words: u32,
    pub width: u32,
    pub height: u32,
    pub subpixel_x: f32,
    pub atlas_x: f32,
    pub atlas_y: f32,
    pub pad2: f32,
}
const _: () = assert!(size_of::<GpuGlyphUniforms>() == 48);

/// 32-byte group blend uniforms for `GroupBlend.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuGroupBlendUniforms {
    pub backdrop: [f32; 4],
    pub blend_mode: u32,
    pub padding: [u32; 3],
}
const _: () = assert!(size_of::<GpuGroupBlendUniforms>() == 32);

/// 96-byte advanced destination-aware blend uniforms for `AdvancedBlend.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuAdvancedBlendUniforms {
    pub source_origin: [f32; 2],
    pub source_extent: [f32; 2],
    pub blend_mode: u32,
    pub operation_kind: u32,
    pub raster_operation_code: u32,
    pub pattern_kind: u32,
    pub pattern_color: [f32; 4],
    pub pattern_background_color: [f32; 4],
    pub pattern_origin: [f32; 2],
    pub pattern_mask_low: u32,
    pub pattern_mask_high: u32,
    pub pattern_flags: u32,
    pub padding: u32,
    pub pattern_texture_extent: [f32; 2],
}
const _: () = assert!(size_of::<GpuAdvancedBlendUniforms>() == 96);

/// 16-byte Gaussian blur parameters for `GaussianBlurHorizontal.wgsl` / `GaussianBlurVertical.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuGaussianBlurParams {
    pub sigma: f32,
    pub radius: u32,
    pub kernel_type: u32,
    pub padding1: u32,
}
const _: () = assert!(size_of::<GpuGaussianBlurParams>() == 16);

/// 32-byte drop-shadow composition parameters for `GroupDropShadowCompose.wgsl`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, Pod, Zeroable)]
pub(crate) struct GpuDropShadowParams {
    pub offset: [f32; 2],
    pub padding: [f32; 2],
    pub color: [f32; 4],
}
const _: () = assert!(size_of::<GpuDropShadowParams>() == 32);

/// Packs straight RGBA float color `[0..1]` into `u32` (matches WGSL `unpack4x8unorm`).
#[inline]
pub(crate) fn pack_rgba8(r: f32, g: f32, b: f32, a: f32) -> u32 {
    let rb = (r.clamp(0.0, 1.0) * 255.0 + 0.5) as u32;
    let gb = (g.clamp(0.0, 1.0) * 255.0 + 0.5) as u32;
    let bb = (b.clamp(0.0, 1.0) * 255.0 + 0.5) as u32;
    let ab = (a.clamp(0.0, 1.0) * 255.0 + 0.5) as u32;
    (rb & 0xFF) | ((gb & 0xFF) << 8) | ((bb & 0xFF) << 16) | ((ab & 0xFF) << 24)
}
