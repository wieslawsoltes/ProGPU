//! Compute-driven Vello-style sparse-strip vector rasterization engine.
//!
//! Shares the canonical `SparseStripCompute.wgsl` and `SparseStripComposite.wgsl`
//! shaders verbatim across C#, C++, and Rust with zero CPU path tessellation and
//! zero `PathAtlas` allocations. Provides four execution paths governed by
//! [`ExecutionPreference`]:
//! - [`SparseStripExecutionPath::NativeCompute`]: full 5-stage GPU compute pipeline
//!   with indirect workgroup dispatches and hardware indirect strip compositing (or
//!   pure-compute compositing).
//! - [`SparseStripExecutionPath::RasterShader`]: SIMD CPU sparse-strip preparation
//!   paired with GPU hardware-blended instanced fragment compositing.
//! - [`SparseStripExecutionPath::IntrinsicSimdCpu`]: `wide::f32x4` vectorized CPU
//!   4-row Green's Theorem tile integration and premultiplied RGBA8 compositing.
//! - [`SparseStripExecutionPath::ScalarCpu`]: exact scalar reference oracle.

use crate::{
    Error,
    path::{ExecutionPreference, FillRule},
    vector::Matrix4,
};
use bytemuck::{Pod, Zeroable};
use wide::f32x4;

/// Line curve segment tag matching `SPARSE_SEG_LINE` in `SparseStripCompute.wgsl`.
pub const SPARSE_SEG_LINE: u32 = 0;
/// Quadratic Bezier segment tag matching `SPARSE_SEG_QUAD`.
pub const SPARSE_SEG_QUAD: u32 = 1;
/// Cubic Bezier segment tag matching `SPARSE_SEG_CUBIC`.
pub const SPARSE_SEG_CUBIC: u32 = 2;

/// Solid paint type matching `SPARSE_PAINT_SOLID`.
pub const SPARSE_PAINT_SOLID: u32 = 0;
/// Linear gradient paint type matching `SPARSE_PAINT_LINEAR_GRADIENT`.
pub const SPARSE_PAINT_LINEAR_GRADIENT: u32 = 1;
/// Radial gradient paint type matching `SPARSE_PAINT_RADIAL_GRADIENT`.
pub const SPARSE_PAINT_RADIAL_GRADIENT: u32 = 2;

/// Interior solid-span flag bit matching `SPARSE_FLAG_SOLID_SPAN`.
pub const SPARSE_FLAG_SOLID_SPAN: u32 = 0x10000;

/// Maximum Wang flattening subdivisions per analytic curve segment.
pub const SPARSE_MAX_SUBDIV: u32 = 32;
/// Screen-space flattening tolerance in physical pixels.
pub const SPARSE_FLATTEN_TOL: f32 = 0.25;

/// Indirect slot indices matching `SparseStripCompute.wgsl`.
pub const INDIRECT_BIN: u32 = 0;
/// Indirect dispatch slot for trailing bitonic sort padding.
pub const INDIRECT_PAD: u32 = 1;
/// Indirect dispatch slot for workgroup-local bitonic sort.
pub const INDIRECT_SORT_LOCAL: u32 = 2;
/// Indirect dispatch slot for local tile/row prefix scan.
pub const INDIRECT_SCAN_TILES_LOCAL: u32 = 3;
/// Indirect dispatch slot for scattering sorted active tiles and rows.
pub const INDIRECT_SCATTER_TILES: u32 = 5;
/// Indirect dispatch slot for exact Green's Theorem 4x4 tile rasterization.
pub const INDIRECT_RASTERIZE_TILES: u32 = 6;
/// Indirect dispatch slot for per-row strip and alpha column counting.
pub const INDIRECT_COUNT_ROWS: u32 = 7;
/// Indirect dispatch slot for local row strip/alpha offset scan.
pub const INDIRECT_SCAN_ROWS_LOCAL: u32 = 8;
/// Indirect dispatch slot for coalesced painter-ordered sparse strip emission.
pub const INDIRECT_EMIT_STRIPS: u32 = 10;
/// Base indirect dispatch slot for outer bitonic sort passes.
pub const INDIRECT_SORT_STEPS_BASE: u32 = 12;

/// Resolved execution path reported for diagnostics and differential testing.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum SparseStripExecutionPath {
    /// Full 5-stage GPU compute strip generation + GPU indirect/compute compositing.
    NativeCompute,
    /// SIMD CPU strip generation + GPU instanced hardware-blended fragment compositing.
    RasterShader,
    /// Portable `wide::f32x4` SIMD CPU end-to-end rasterization.
    IntrinsicSimdCpu,
    /// Scalar CPU reference oracle.
    ScalarCpu,
}

/// Resolve sparse-strip execution preference fail-closed against device capabilities.
pub fn resolve_sparse_strip_execution(
    preference: ExecutionPreference,
    compute_supported: bool,
) -> Result<SparseStripExecutionPath, Error> {
    match preference {
        ExecutionPreference::Automatic => Ok(if compute_supported {
            SparseStripExecutionPath::NativeCompute
        } else {
            SparseStripExecutionPath::RasterShader
        }),
        ExecutionPreference::NativeCompute => {
            if compute_supported {
                Ok(SparseStripExecutionPath::NativeCompute)
            } else {
                Err(Error::UnsupportedExecution)
            }
        }
        ExecutionPreference::GpuShader => Ok(SparseStripExecutionPath::RasterShader),
        ExecutionPreference::CpuSimd => Ok(SparseStripExecutionPath::IntrinsicSimdCpu),
        ExecutionPreference::ScalarReference => Ok(SparseStripExecutionPath::ScalarCpu),
    }
}

/// Uniform block matching `SparseUniforms` in `SparseStripCompute.wgsl` (80 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseStripUniforms {
    /// Physical target width in pixels.
    pub viewport_width: u32,
    /// Physical target height in pixels.
    pub viewport_height: u32,
    /// Number of 4-pixel-wide tile columns.
    pub tile_cols: u32,
    /// Number of 4-pixel-tall tile rows.
    pub tile_rows: u32,
    /// Number of queued paths in the frame.
    pub path_count: u32,
    /// Number of queued raw curve segments in the frame.
    pub raw_segment_count: u32,
    /// Flat line staging capacity.
    pub max_flat_lines: u32,
    /// Clipped tile segment staging capacity.
    pub max_tile_segments: u32,
    /// Unique active tile capacity.
    pub max_active_tiles: u32,
    /// Unique active row capacity.
    pub max_active_rows: u32,
    /// Emitted sparse strip capacity.
    pub max_strips: u32,
    /// Packed 4-row alpha column capacity.
    pub max_alpha_cols: u32,
    /// Physical pixels per logical unit.
    pub dpi_scale: f32,
    /// Clear red channel (straight or premultiplied per shader contract).
    pub clear_r: f32,
    /// Clear green channel.
    pub clear_g: f32,
    /// Clear blue channel.
    pub clear_b: f32,
    /// Clear alpha channel.
    pub clear_a: f32,
    /// Number of outer bitonic sort step specs.
    pub sort_step_count: u32,
    /// Reserved alignment padding.
    pub pad0: u32,
    /// Reserved alignment padding.
    pub pad1: u32,
}
const _: () = assert!(size_of::<SparseStripUniforms>() == 80);

/// Uniform block matching `SparseCompositeUniforms` in `SparseStripComposite.wgsl` (32 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseCompositeUniforms {
    /// Physical target width in pixels.
    pub viewport_width: u32,
    /// Physical target height in pixels.
    pub viewport_height: u32,
    /// Maximum readable alpha column index.
    pub max_alpha_cols: u32,
    /// Reserved alignment padding.
    pub pad0: u32,
    /// Physical pixels per logical unit.
    pub dpi_scale: f32,
    /// Reserved alignment padding.
    pub pad1: f32,
    /// Reserved alignment padding.
    pub pad2: f32,
    /// Reserved alignment padding.
    pub pad3: f32,
}
const _: () = assert!(size_of::<SparseCompositeUniforms>() == 32);

/// Per-path transform, clip, fill-rule, and paint record (144 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparsePathDescriptor {
    /// Row-vector 4x4 transform mapping local coordinates to logical canvas coordinates.
    pub transform: [[f32; 4]; 4],
    /// Straight RGBA solid color (alpha already includes path & brush opacity).
    pub color: [f32; 4],
    /// Physical pixel clip rectangle `[min_x, min_y, max_x, max_y]`.
    pub clip_rect: [f32; 4],
    /// Paint geometry parameters (linear `[ax, ay, bx, by]` or radial `[cx, cy, r, 0]`).
    pub paint_params0: [f32; 4],
    /// Secondary paint parameters (`[spread_method, 0, 0, opacity]`).
    pub paint_params1: [f32; 4],
    /// Fill rule (`0` = NonZero, `1` = EvenOdd).
    pub fill_rule: u32,
    /// Paint type (`0` = Solid, `1` = LinearGradient, `2` = RadialGradient).
    pub paint_type: u32,
    /// Offset into gradient stops buffer.
    pub stop_offset: u32,
    /// Number of stops in gradient stops buffer.
    pub stop_count: u32,
}
const _: () = assert!(size_of::<SparsePathDescriptor>() == 144);

/// Raw analytic curve segment input (48 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseCurveSegment {
    /// Start control point.
    pub p0: [f32; 2],
    /// Second control point (end point for lines).
    pub p1: [f32; 2],
    /// Third control point (end point for quadratics).
    pub p2: [f32; 2],
    /// Fourth control point (end point for cubics).
    pub p3: [f32; 2],
    /// Curve kind (`SPARSE_SEG_LINE`, `SPARSE_SEG_QUAD`, `SPARSE_SEG_CUBIC`).
    pub segment_type: u32,
    /// Owning path index in painter's order.
    pub path_index: u32,
    /// Reserved flags.
    pub flags: u32,
    /// Reserved padding.
    pub pad0: u32,
}
const _: () = assert!(size_of::<SparseCurveSegment>() == 48);

/// Flattened monotone-Y screen-space line segment (32 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseFlatLine {
    /// Top endpoint (`p0[1] <= p1[1]`).
    pub p0: [f32; 2],
    /// Bottom endpoint.
    pub p1: [f32; 2],
    /// Owning path index.
    pub path_index: u32,
    /// `1` if original segment ran downward, `0` if upward.
    pub dir_flag: u32,
    /// Reserved padding.
    pub pad0: u32,
    /// Reserved padding.
    pub pad1: u32,
}
const _: () = assert!(size_of::<SparseFlatLine>() == 32);

/// Clipped tile-local segment (24 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseTileSegment {
    /// Tile-local top endpoint in `[0, 4]`.
    pub p0: [f32; 2],
    /// Tile-local bottom endpoint in `[0, 4]`.
    pub p1: [f32; 2],
    /// Winding direction flag (`1` downward, `0` upward).
    pub dir_flag: u32,
    /// Reserved padding.
    pub pad0: u32,
}
const _: () = assert!(size_of::<SparseTileSegment>() == 24);

/// Sort key entry for GPU bitonic sort (16 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseTileSortEntry {
    /// Owning path index.
    pub path_index: u32,
    /// Packed `(tile_y << 16) | tile_x`.
    pub tile_xy: u32,
    /// Index into `tile_segments`.
    pub seg_index: u32,
    /// Reserved padding.
    pub pad0: u32,
}
const _: () = assert!(size_of::<SparseTileSortEntry>() == 16);

/// Unique active 4x4 tile descriptor (32 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseActiveTile {
    /// Owning path index.
    pub path_index: u32,
    /// Packed `(tile_y << 16) | tile_x`.
    pub tile_xy: u32,
    /// Inclusive start index in sorted tile segment list.
    pub seg_start: u32,
    /// Exclusive end index in sorted tile segment list.
    pub seg_end: u32,
    /// Four-row right-edge signed winding delta propagated into tiles to the right.
    pub row_delta: [f32; 4],
}
const _: () = assert!(size_of::<SparseActiveTile>() == 32);

/// Unique active `(path, tile_y)` row descriptor (32 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseActiveRow {
    /// Owning path index.
    pub path_index: u32,
    /// Lower 16 bits = `tile_y`; upper 8 bits = packed `fill_rule`.
    pub tile_y: u32,
    /// Inclusive start tile index in `active_tiles`.
    pub tile_start: u32,
    /// Exclusive end tile index in `active_tiles`.
    pub tile_end: u32,
    /// Number of sparse strips emitted by this row.
    pub strip_count: u32,
    /// Number of packed 4-row alpha columns emitted by this row.
    pub alpha_count: u32,
    /// Exclusive prefix-sum offset into `sparse_strips`.
    pub strip_offset: u32,
    /// Exclusive prefix-sum offset into `strip_alphas`.
    pub alpha_offset: u32,
}
const _: () = assert!(size_of::<SparseActiveRow>() == 32);

/// Emitted sparse strip record consumed by `SparseStripComposite.wgsl` (16 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseStripRecord {
    /// Owning path index (monotonically non-decreasing for strict painter's order).
    pub path_index: u32,
    /// Packed `(tile_y << 16) | tile_x`.
    pub tile_x_and_y: u32,
    /// Lower 16 bits = horizontal tile count; bit 16 (`SPARSE_FLAG_SOLID_SPAN`) = solid interior span.
    pub tile_count_flags: u32,
    /// Packed 4-row R8 coverage word (solid span) or offset into `strip_alphas` (edge strip).
    pub alpha_or_offset: u32,
}
const _: () = assert!(size_of::<SparseStripRecord>() == 16);

/// Gradient stop entry (32 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SparseGradientStop {
    /// Straight RGBA color.
    pub color: [f32; 4],
    /// Normalized stop offset in `[0, 1]`.
    pub offset: f32,
    /// Reserved padding.
    pub pad0: f32,
    /// Reserved padding.
    pub pad1: f32,
    /// Reserved padding.
    pub pad2: f32,
}
const _: () = assert!(size_of::<SparseGradientStop>() == 32);

/// GPU pipeline telemetry and explicit overflow flags (48 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
pub struct SparseCounters {
    /// Number of flattened screen-space line segments.
    pub flat_line_count: u32,
    /// Number of 4x4 clipped tile segments.
    pub tile_seg_count: u32,
    /// Clamped active tile segment count entering sort.
    pub active_tile_seg_count: u32,
    /// Power-of-two padded sort count.
    pub padded_sort_count: u32,
    /// Unique active 4x4 tiles rasterized.
    pub active_tile_count: u32,
    /// Unique active `(path, tile_y)` rows processed.
    pub active_row_count: u32,
    /// Total coalesced sparse strips emitted (edge + solid interior spans).
    pub strip_count: u32,
    /// Total packed 4-row alpha columns emitted.
    pub alpha_col_count: u32,
    /// Non-zero bitmask if any staging capacity overflowed.
    pub overflow_flags: u32,
    /// Reserved padding.
    pub pad0: u32,
    /// Reserved padding.
    pub pad1: u32,
    /// Reserved padding.
    pub pad2: u32,
}
const _: () = assert!(size_of::<SparseCounters>() == 48);

/// Indirect compute dispatch slot (16 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
pub struct SparseDispatchIndirectSlot {
    /// Workgroup count X.
    pub x: u32,
    /// Workgroup count Y.
    pub y: u32,
    /// Workgroup count Z.
    pub z: u32,
    /// Reserved padding.
    pub pad: u32,
}
const _: () = assert!(size_of::<SparseDispatchIndirectSlot>() == 16);

/// Indirect draw arguments written by `cs_scan_row_blocks` (16 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
pub struct SparseDrawIndirectArgs {
    /// Always 6 vertices per instanced strip quad.
    pub vertex_count: u32,
    /// Total emitted sparse strips.
    pub instance_count: u32,
    /// First vertex (0).
    pub first_vertex: u32,
    /// First instance (0).
    pub first_instance: u32,
}
const _: () = assert!(size_of::<SparseDrawIndirectArgs>() == 16);

/// Dynamic-offset 256-byte aligned uniform entry for outer bitonic sort passes.
#[repr(C)]
#[derive(Clone, Copy, Debug, PartialEq, Eq, Pod, Zeroable)]
pub struct SparseSortStepUniformAligned {
    /// Bitonic stage `k`.
    pub stage_k: u32,
    /// Bitonic compare distance `j`.
    pub step_j: u32,
    /// Reserved padding to 256-byte WebGPU dynamic uniform alignment.
    pub pad: [u32; 62],
}
const _: () = assert!(size_of::<SparseSortStepUniformAligned>() == 256);

/// Sort step dispatch specification uploaded to `sort_step_specs` (16 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
pub struct SparseSortStepSpec {
    /// Bitonic stage `k`.
    pub stage_k: u32,
    /// Bitonic compare distance `j`.
    pub step_j: u32,
    /// `1` to dispatch `cs_bitonic_merge_local`, `0` for `cs_bitonic_sort_step`.
    pub is_local_merge: u32,
    /// Reserved padding.
    pub pad0: u32,
}
const _: () = assert!(size_of::<SparseSortStepSpec>() == 16);

/// Paint specification for queuing a vector path into a sparse-strip batch.
#[derive(Clone, Debug)]
pub enum SparsePaint {
    /// Straight RGBA solid color.
    Solid([f32; 4]),
    /// Linear gradient in local coordinates (`start`, `end`, `spread`, `stops`, `opacity`).
    LinearGradient {
        /// Start point in local coordinates.
        start: [f32; 2],
        /// End point in local coordinates.
        end: [f32; 2],
        /// Spread mode (`0` = Pad, `1` = Reflect, `2` = Repeat).
        spread: u32,
        /// Gradient color stops.
        stops: Vec<SparseGradientStop>,
        /// Brush opacity multiplier in `[0, 1]`.
        opacity: f32,
    },
    /// Circular radial gradient in local coordinates (`center`, `radius`, `spread`, `stops`, `opacity`).
    RadialGradient {
        /// Center in local coordinates.
        center: [f32; 2],
        /// Radius in local coordinates.
        radius: f32,
        /// Spread mode (`0` = Pad, `1` = Reflect, `2` = Repeat).
        spread: u32,
        /// Gradient color stops.
        stops: Vec<SparseGradientStop>,
        /// Brush opacity multiplier in `[0, 1]`.
        opacity: f32,
    },
}

/// CPU-assembled sparse-strip scene input shared by CPU SIMD, Scalar oracle, and GPU engine.
#[derive(Clone, Debug, Default)]
pub struct SparseStripScene {
    /// Path descriptors in painter's order.
    pub paths: Vec<SparsePathDescriptor>,
    /// Raw analytic curve segments referencing `paths`.
    pub raw_segments: Vec<SparseCurveSegment>,
    /// Concatenated gradient stops referenced by `paths`.
    pub gradient_stops: Vec<SparseGradientStop>,
}

impl SparseStripScene {
    /// Create an empty scene batch.
    pub fn new() -> Self {
        Self::default()
    }

    /// Clear all queued paths, curve segments, and gradient stops for a new frame.
    pub fn clear(&mut self) {
        self.paths.clear();
        self.raw_segments.clear();
        self.gradient_stops.clear();
    }

    /// Queue a path defined by explicit analytic curves (lines, quadratics, cubics).
    /// Returns the assigned path index, or `None` if `curves` is empty.
    pub fn add_curves(
        &mut self,
        curves: &[SparseCurveSegment],
        transform: Matrix4,
        fill_rule: FillRule,
        paint: &SparsePaint,
        opacity: f32,
        clip_rect: Option<[f32; 4]>,
    ) -> Option<u32> {
        if curves.is_empty() {
            return None;
        }
        let path_index = self.paths.len() as u32;
        for seg in curves {
            let mut copy = *seg;
            copy.path_index = path_index;
            self.raw_segments.push(copy);
        }

        let clip = clip_rect.unwrap_or([0.0, 0.0, 1.0e9, 1.0e9]);
        let eff_opacity = opacity.clamp(0.0, 1.0);
        let fill_rule_u32 = match fill_rule {
            FillRule::NonZero => 0,
            FillRule::EvenOdd => 1,
        };

        let desc = match paint {
            SparsePaint::Solid(c) => SparsePathDescriptor {
                transform: transform.0,
                color: [c[0], c[1], c[2], c[3] * eff_opacity],
                clip_rect: clip,
                paint_params0: [0.0; 4],
                paint_params1: [0.0, 0.0, 0.0, eff_opacity],
                fill_rule: fill_rule_u32,
                paint_type: SPARSE_PAINT_SOLID,
                stop_offset: 0,
                stop_count: 0,
            },
            SparsePaint::LinearGradient {
                start,
                end,
                spread,
                stops,
                opacity: brush_op,
            } => {
                let stop_offset = self.gradient_stops.len() as u32;
                self.gradient_stops.extend_from_slice(stops);
                let a = transform.transform_point(*start);
                let b = transform.transform_point(*end);
                SparsePathDescriptor {
                    transform: transform.0,
                    color: [1.0; 4],
                    clip_rect: clip,
                    paint_params0: [a[0], a[1], b[0], b[1]],
                    paint_params1: [
                        *spread as f32,
                        0.0,
                        0.0,
                        eff_opacity * brush_op.clamp(0.0, 1.0),
                    ],
                    fill_rule: fill_rule_u32,
                    paint_type: SPARSE_PAINT_LINEAR_GRADIENT,
                    stop_offset,
                    stop_count: stops.len() as u32,
                }
            }
            SparsePaint::RadialGradient {
                center,
                radius,
                spread,
                stops,
                opacity: brush_op,
            } => {
                let stop_offset = self.gradient_stops.len() as u32;
                self.gradient_stops.extend_from_slice(stops);
                let c = transform.transform_point(*center);
                let sx = (transform.0[0][0] * transform.0[0][0]
                    + transform.0[0][1] * transform.0[0][1])
                    .sqrt();
                let sy = (transform.0[1][0] * transform.0[1][0]
                    + transform.0[1][1] * transform.0[1][1])
                    .sqrt();
                let scale = sx.max(sy).max(1.0e-5);
                SparsePathDescriptor {
                    transform: transform.0,
                    color: [1.0; 4],
                    clip_rect: clip,
                    paint_params0: [c[0], c[1], *radius * scale, 0.0],
                    paint_params1: [
                        *spread as f32,
                        0.0,
                        0.0,
                        eff_opacity * brush_op.clamp(0.0, 1.0),
                    ],
                    fill_rule: fill_rule_u32,
                    paint_type: SPARSE_PAINT_RADIAL_GRADIENT,
                    stop_offset,
                    stop_count: stops.len() as u32,
                }
            }
        };

        self.paths.push(desc);
        Some(path_index)
    }
}

/// Output of CPU sparse-strip generation (consumed by CPU SIMD, Scalar oracle, and GPU Hybrid mode).
#[derive(Clone, Debug, Default)]
pub struct SparseStripBuildOutput {
    /// Emitted painter-ordered sparse strips (edge strips and O(1) solid interior spans).
    pub strips: Vec<SparseStripRecord>,
    /// Packed 4-row R8 alpha columns referenced by edge strips.
    pub alpha_columns: Vec<u32>,
    /// Counters matching `SparseCounters`.
    pub counters: SparseCounters,
}

fn transform_point_projective(m: &[[f32; 4]; 4], p: [f32; 2], dpi: f32) -> [f32; 2] {
    let x = p[0] * m[0][0] + p[1] * m[1][0] + m[3][0];
    let y = p[0] * m[0][1] + p[1] * m[1][1] + m[3][1];
    let w_raw = p[0] * m[0][3] + p[1] * m[1][3] + m[3][3];
    let w = if w_raw.abs() < 1.0e-5 { 1.0e-5 } else { w_raw };
    [(x / w) * dpi, (y / w) * dpi]
}

fn eval_quad(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2], t: f32) -> [f32; 2] {
    let omt = 1.0 - t;
    let a = omt * omt;
    let b = 2.0 * omt * t;
    let c = t * t;
    [
        a * p0[0] + b * p1[0] + c * p2[0],
        a * p0[1] + b * p1[1] + c * p2[1],
    ]
}

fn eval_cubic(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2], p3: [f32; 2], t: f32) -> [f32; 2] {
    let omt = 1.0 - t;
    let omt2 = omt * omt;
    let t2 = t * t;
    let a = omt2 * omt;
    let b = 3.0 * omt2 * t;
    let c = 3.0 * omt * t2;
    let d = t2 * t;
    [
        a * p0[0] + b * p1[0] + c * p2[0] + d * p3[0],
        a * p0[1] + b * p1[1] + c * p2[1] + d * p3[1],
    ]
}

fn vec2_len(dx: f32, dy: f32) -> f32 {
    (dx * dx + dy * dy).sqrt()
}

fn emit_flat_line_clipped(
    raw_a: [f32; 2],
    raw_b: [f32; 2],
    path_index: u32,
    clip_rect: [f32; 4],
    vp_w: f32,
    vp_h: f32,
    out: &mut Vec<SparseFlatLine>,
) {
    if raw_a[1] == raw_b[1] {
        return;
    }
    let (mut a, mut b, dir_flag) = if raw_a[1] <= raw_b[1] {
        (raw_a, raw_b, 1u32)
    } else {
        (raw_b, raw_a, 0u32)
    };

    let min_y = clip_rect[1].max(0.0);
    let max_y = clip_rect[3].min(vp_h);
    if b[1] <= min_y || a[1] >= max_y || max_y <= min_y {
        return;
    }
    if a[1] < min_y {
        let t = (min_y - a[1]) / (b[1] - a[1]);
        a = [a[0] + (b[0] - a[0]) * t, min_y];
    }
    if b[1] > max_y {
        let t = (max_y - a[1]) / (b[1] - a[1]);
        b = [a[0] + (b[0] - a[0]) * t, max_y];
    }
    if b[1] <= a[1] || a[0].min(b[0]) >= vp_w {
        return;
    }

    if a[0].max(b[0]) > vp_w {
        let t = (vp_w - a[0]) / (b[0] - a[0]);
        let y_cross = a[1] + (b[1] - a[1]) * t;
        if a[0] > vp_w {
            a = [vp_w, y_cross];
        } else {
            b = [vp_w, y_cross];
        }
        if b[1] <= a[1] {
            return;
        }
    }

    if a[0].max(b[0]) <= 0.0 {
        out.push(SparseFlatLine {
            p0: [0.0, a[1]],
            p1: [0.0, b[1]],
            path_index,
            dir_flag,
            pad0: 0,
            pad1: 0,
        });
        return;
    }

    if a[0].min(b[0]) < 0.0 {
        let t = -a[0] / (b[0] - a[0]);
        let y_cross = a[1] + (b[1] - a[1]) * t;
        let (left_a, left_b, in_a, in_b) = if a[0] < 0.0 {
            ([0.0, a[1]], [0.0, y_cross], [0.0, y_cross], b)
        } else {
            ([0.0, y_cross], [0.0, b[1]], a, [0.0, y_cross])
        };
        if left_b[1] > left_a[1] {
            out.push(SparseFlatLine {
                p0: left_a,
                p1: left_b,
                path_index,
                dir_flag,
                pad0: 0,
                pad1: 0,
            });
        }
        if in_b[1] > in_a[1] {
            out.push(SparseFlatLine {
                p0: in_a,
                p1: in_b,
                path_index,
                dir_flag,
                pad0: 0,
                pad1: 0,
            });
        }
        return;
    }

    out.push(SparseFlatLine {
        p0: a,
        p1: b,
        path_index,
        dir_flag,
        pad0: 0,
        pad1: 0,
    });
}

fn fill_rule_cov_scalar(winding: f32, fill_rule: u32) -> f32 {
    if fill_rule == 1 {
        let a = winding.abs();
        let m = a - 2.0 * (a * 0.5).floor();
        (1.0 - (1.0 - m).abs()).clamp(0.0, 1.0)
    } else {
        winding.abs().clamp(0.0, 1.0)
    }
}

fn fill_rule_cov_simd(winding: f32x4, fill_rule: u32) -> f32x4 {
    let zero = f32x4::ZERO;
    let one = f32x4::ONE;
    let a = winding.abs();
    if fill_rule == 1 {
        let half = a * f32x4::splat(0.5);
        let m = a - f32x4::splat(2.0) * half.floor();
        (one - (one - m).abs()).max(zero).min(one)
    } else {
        a.max(zero).min(one)
    }
}

fn pack_cov4(c0: f32, c1: f32, c2: f32, c3: f32) -> u32 {
    let a0 = (c0.clamp(0.0, 1.0) * 255.0).round() as u32;
    let a1 = (c1.clamp(0.0, 1.0) * 255.0).round() as u32;
    let a2 = (c2.clamp(0.0, 1.0) * 255.0).round() as u32;
    let a3 = (c3.clamp(0.0, 1.0) * 255.0).round() as u32;
    a0 | (a1 << 8) | (a2 << 16) | (a3 << 24)
}

#[derive(Clone, Copy)]
struct CpuBinnedSegment {
    key: u64,
    path_index: u32,
    tile_x: u32,
    tile_y: u32,
    p0: [f32; 2],
    p1: [f32; 2],
    dir_flag: u32,
}

fn build_strips_impl(
    scene: &SparseStripScene,
    viewport_width: u32,
    viewport_height: u32,
    dpi_scale: f32,
    use_simd: bool,
) -> SparseStripBuildOutput {
    let mut output = SparseStripBuildOutput::default();
    if scene.paths.is_empty()
        || scene.raw_segments.is_empty()
        || viewport_width == 0
        || viewport_height == 0
    {
        return output;
    }

    let tile_cols = viewport_width.div_ceil(4);
    let tile_rows = viewport_height.div_ceil(4);
    let vp_w = viewport_width as f32;
    let vp_h = viewport_height as f32;

    // 1. Adaptive Wang flattening
    let mut flat_lines = Vec::with_capacity(scene.raw_segments.len() * 4);
    for seg in &scene.raw_segments {
        let Some(path) = scene.paths.get(seg.path_index as usize) else {
            continue;
        };
        match seg.segment_type {
            SPARSE_SEG_LINE => {
                let p0 = transform_point_projective(&path.transform, seg.p0, dpi_scale);
                let p1 = transform_point_projective(&path.transform, seg.p1, dpi_scale);
                emit_flat_line_clipped(
                    p0,
                    p1,
                    seg.path_index,
                    path.clip_rect,
                    vp_w,
                    vp_h,
                    &mut flat_lines,
                );
            }
            SPARSE_SEG_QUAD => {
                let p0 = transform_point_projective(&path.transform, seg.p0, dpi_scale);
                let p1 = transform_point_projective(&path.transform, seg.p1, dpi_scale);
                let p2 = transform_point_projective(&path.transform, seg.p2, dpi_scale);
                let dev = 0.25 * vec2_len(p0[0] - 2.0 * p1[0] + p2[0], p0[1] - 2.0 * p1[1] + p2[1]);
                let count = ((dev.max(0.0) / SPARSE_FLATTEN_TOL).sqrt().ceil() as u32)
                    .clamp(1, SPARSE_MAX_SUBDIV);
                let inv = 1.0 / count as f32;
                let mut prev = p0;
                for i in 1..=count {
                    let cur = if i == count {
                        p2
                    } else {
                        eval_quad(p0, p1, p2, i as f32 * inv)
                    };
                    emit_flat_line_clipped(
                        prev,
                        cur,
                        seg.path_index,
                        path.clip_rect,
                        vp_w,
                        vp_h,
                        &mut flat_lines,
                    );
                    prev = cur;
                }
            }
            SPARSE_SEG_CUBIC => {
                let p0 = transform_point_projective(&path.transform, seg.p0, dpi_scale);
                let p1 = transform_point_projective(&path.transform, seg.p1, dpi_scale);
                let p2 = transform_point_projective(&path.transform, seg.p2, dpi_scale);
                let p3 = transform_point_projective(&path.transform, seg.p3, dpi_scale);
                let d0 = vec2_len(p0[0] - 2.0 * p1[0] + p2[0], p0[1] - 2.0 * p1[1] + p2[1]);
                let d1 = vec2_len(p1[0] - 2.0 * p2[0] + p3[0], p1[1] - 2.0 * p2[1] + p3[1]);
                let dev = 0.75 * d0.max(d1);
                let count = ((dev.max(0.0) / SPARSE_FLATTEN_TOL).sqrt().ceil() as u32)
                    .clamp(1, SPARSE_MAX_SUBDIV);
                let inv = 1.0 / count as f32;
                let mut prev = p0;
                for i in 1..=count {
                    let cur = if i == count {
                        p3
                    } else {
                        eval_cubic(p0, p1, p2, p3, i as f32 * inv)
                    };
                    emit_flat_line_clipped(
                        prev,
                        cur,
                        seg.path_index,
                        path.clip_rect,
                        vp_w,
                        vp_h,
                        &mut flat_lines,
                    );
                    prev = cur;
                }
            }
            _ => {}
        }
    }

    // 2. Exact 4x4 tile clipping & binning
    let mut binned = Vec::with_capacity(flat_lines.len() * 2);
    for line in &flat_lines {
        let a = line.p0;
        let b = line.p1;
        if b[1] <= a[1] {
            continue;
        }
        let ty0 = ((a[1] / 4.0).floor() as i32).clamp(0, tile_rows as i32 - 1) as u32;
        let ty1 = (((b[1] - 1.0e-5) / 4.0).floor() as i32).clamp(0, tile_rows as i32 - 1) as u32;
        let inv_dy = 1.0 / (b[1] - a[1]);

        for ty in ty0..=ty1 {
            let row_top = (ty * 4) as f32;
            let row_bot = row_top + 4.0;
            let sy0 = a[1].max(row_top);
            let sy1 = b[1].min(row_bot);
            if sy1 <= sy0 {
                continue;
            }
            let t0 = (sy0 - a[1]) * inv_dy;
            let t1 = (sy1 - a[1]) * inv_dy;
            let sx0 = a[0] + (b[0] - a[0]) * t0;
            let sx1 = a[0] + (b[0] - a[0]) * t1;
            let min_x = sx0.min(sx1);
            let max_x = sx0.max(sx1);

            let tx0 = ((min_x / 4.0).floor() as i32).clamp(0, tile_cols as i32 - 1) as u32;
            let tx1 = (((max_x - 1.0e-5).max(min_x) / 4.0).floor() as i32)
                .clamp(0, tile_cols as i32 - 1) as u32;

            if tx0 == tx1 || (sx1 - sx0).abs() < 1.0e-6 {
                let ox = (tx0 * 4) as f32;
                let key = ((line.path_index as u64) << 32) | ((ty as u64) << 16) | (tx0 as u64);
                binned.push(CpuBinnedSegment {
                    key,
                    path_index: line.path_index,
                    tile_x: tx0,
                    tile_y: ty,
                    p0: [(sx0 - ox).clamp(0.0, 4.0), sy0 - row_top],
                    p1: [(sx1 - ox).clamp(0.0, 4.0), sy1 - row_top],
                    dir_flag: line.dir_flag,
                });
            } else {
                let inv_dx = 1.0 / (sx1 - sx0);
                for tx in tx0..=tx1 {
                    let col_l = (tx * 4) as f32;
                    let col_r = col_l + 4.0;
                    let mut u0 = (col_l - sx0) * inv_dx;
                    let mut u1 = (col_r - sx0) * inv_dx;
                    if u0 > u1 {
                        std::mem::swap(&mut u0, &mut u1);
                    }
                    let c0 = u0.max(0.0);
                    let c1 = u1.min(1.0);
                    if c1 <= c0 {
                        continue;
                    }
                    let cx0 = sx0 + (sx1 - sx0) * c0;
                    let cy0 = sy0 + (sy1 - sy0) * c0;
                    let cx1 = sx0 + (sx1 - sx0) * c1;
                    let cy1 = sy0 + (sy1 - sy0) * c1;
                    if cy1 <= cy0 {
                        continue;
                    }
                    let key = ((line.path_index as u64) << 32) | ((ty as u64) << 16) | (tx as u64);
                    binned.push(CpuBinnedSegment {
                        key,
                        path_index: line.path_index,
                        tile_x: tx,
                        tile_y: ty,
                        p0: [
                            (cx0 - col_l).clamp(0.0, 4.0),
                            (cy0 - row_top).clamp(0.0, 4.0),
                        ],
                        p1: [
                            (cx1 - col_l).clamp(0.0, 4.0),
                            (cy1 - row_top).clamp(0.0, 4.0),
                        ],
                        dir_flag: line.dir_flag,
                    });
                }
            }
        }
    }

    // 3. Deterministic painter-order sort by (path_index, tile_y, tile_x)
    binned.sort_unstable_by_key(|s| s.key);

    // 4. Exact Green's Theorem 4x4 tile integration & row-wise sparse strip coalescing
    let mut active_tile_count = 0u32;
    let mut active_row_count = 0u32;

    let mut row_start = 0usize;
    while row_start < binned.len() {
        let path_index = binned[row_start].path_index;
        let tile_y = binned[row_start].tile_y;
        let fill_rule = scene.paths[path_index as usize].fill_rule;
        active_row_count += 1;

        let mut row_end = row_start + 1;
        while row_end < binned.len()
            && binned[row_end].path_index == path_index
            && binned[row_end].tile_y == tile_y
        {
            row_end += 1;
        }

        let mut backdrop = [0.0f32; 4];
        let mut idx = row_start;
        let mut has_prev = false;
        let mut prev_tx = 0u32;

        while idx < row_end {
            let first_tx = binned[idx].tile_x;

            if has_prev && first_tx > prev_tx + 1 {
                let solid_word = pack_cov4(
                    fill_rule_cov_scalar(backdrop[0], fill_rule),
                    fill_rule_cov_scalar(backdrop[1], fill_rule),
                    fill_rule_cov_scalar(backdrop[2], fill_rule),
                    fill_rule_cov_scalar(backdrop[3], fill_rule),
                );
                if solid_word != 0 {
                    output.strips.push(SparseStripRecord {
                        path_index,
                        tile_x_and_y: (tile_y << 16) | (prev_tx + 1),
                        tile_count_flags: (first_tx - prev_tx - 1) | SPARSE_FLAG_SOLID_SPAN,
                        alpha_or_offset: solid_word,
                    });
                }
            }

            let run_col_start = output.alpha_columns.len() as u32;
            let mut run_len = 0u32;
            let mut expected_tx = first_tx;

            while idx < row_end && binned[idx].tile_x == expected_tx {
                let tx = binned[idx].tile_x;
                let mut tile_end = idx + 1;
                while tile_end < row_end && binned[tile_end].tile_x == tx {
                    tile_end += 1;
                }
                active_tile_count += 1;

                let mut area = [[0.0f32; 4]; 4];
                let mut row_delta = [0.0f32; 4];

                if use_simd {
                    let v_zero = f32x4::ZERO;
                    let v_one = f32x4::ONE;
                    let v_col_l = f32x4::from([0.0, 1.0, 2.0, 3.0]);
                    let v_col_r = f32x4::from([1.0, 2.0, 3.0, 4.0]);

                    for seg in &binned[idx..tile_end] {
                        let sign = if seg.dir_flag != 0 { 1.0f32 } else { -1.0f32 };
                        let p0 = seg.p0;
                        let p1 = seg.p1;
                        let dy_total = p1[1] - p0[1];
                        if dy_total <= 1.0e-7 {
                            continue;
                        }
                        let inv_dy = 1.0 / dy_total;
                        let dx_total = p1[0] - p0[0];

                        for r in 0..4usize {
                            let y0 = p0[1].max(r as f32);
                            let y1 = p1[1].min((r + 1) as f32);
                            let dy = y1 - y0;
                            if dy <= 0.0 {
                                continue;
                            }
                            let t0 = (y0 - p0[1]) * inv_dy;
                            let t1 = (y1 - p0[1]) * inv_dy;
                            let x0 = p0[0] + dx_total * t0;
                            let x1 = p0[0] + dx_total * t1;
                            let signed_dy = sign * dy;
                            row_delta[r] += signed_dy;

                            let x_min = x0.min(x1);
                            let x_max = x0.max(x1);
                            let row_vec = if (x_max - x_min) < 1.0e-6 {
                                let frac = (v_col_r - f32x4::splat(x_min)).max(v_zero).min(v_one);
                                f32x4::from(area[r]) + f32x4::splat(signed_dy) * frac
                            } else {
                                let inv_dx = f32x4::splat(1.0 / (x_max - x_min));
                                let u0 = ((v_col_l - f32x4::splat(x_min)) * inv_dx)
                                    .max(v_zero)
                                    .min(v_one);
                                let u1 = ((v_col_r - f32x4::splat(x_min)) * inv_dx)
                                    .max(v_zero)
                                    .min(v_one);
                                let sub_dy = (u1 - u0) * f32x4::splat(dy);
                                let mid_x = f32x4::splat(x_min)
                                    + f32x4::splat(x_max - x_min) * ((u0 + u1) * f32x4::splat(0.5));
                                let trap = sub_dy * (v_col_r - mid_x);
                                let right_full =
                                    (f32x4::splat(dy) - (u1 * f32x4::splat(dy))) * v_one;
                                // Note: for pixels strictly right of x_max, right_full = 0 when u1 == 1;
                                // actually pixels strictly right have u0 == 1 && u1 == 1 -> full dy!
                                // Match exact piecewise formula:
                                // if col_r <= x_min -> 0
                                // if col_l >= x_max -> dy
                                // else -> trap + (dy - u1*dy) ONLY when x_max < col_r?
                                // Wait: exact integral of (col_r - x(y)) dy for x <= col_r is:
                                // for segment piece inside [col_l, col_r]: trap = sub_dy * (col_r - mid_x)
                                // PLUS any portion of the segment strictly left of col_l (which has full width 1.0!):
                                // length of segment with x < col_l is u0 * dy!
                                let _ = right_full;
                                let left_full = u0 * f32x4::splat(dy);
                                f32x4::from(area[r]) + f32x4::splat(sign) * (trap + left_full)
                            };
                            area[r] = row_vec.to_array();
                        }
                    }

                    let c0 = fill_rule_cov_simd(
                        f32x4::from(area[0]) + f32x4::splat(backdrop[0]),
                        fill_rule,
                    )
                    .to_array();
                    let c1 = fill_rule_cov_simd(
                        f32x4::from(area[1]) + f32x4::splat(backdrop[1]),
                        fill_rule,
                    )
                    .to_array();
                    let c2 = fill_rule_cov_simd(
                        f32x4::from(area[2]) + f32x4::splat(backdrop[2]),
                        fill_rule,
                    )
                    .to_array();
                    let c3 = fill_rule_cov_simd(
                        f32x4::from(area[3]) + f32x4::splat(backdrop[3]),
                        fill_rule,
                    )
                    .to_array();
                    for col in 0..4usize {
                        output
                            .alpha_columns
                            .push(pack_cov4(c0[col], c1[col], c2[col], c3[col]));
                    }
                } else {
                    for seg in &binned[idx..tile_end] {
                        let sign = if seg.dir_flag != 0 { 1.0f32 } else { -1.0f32 };
                        let p0 = seg.p0;
                        let p1 = seg.p1;
                        let dy_total = p1[1] - p0[1];
                        if dy_total <= 1.0e-7 {
                            continue;
                        }
                        let inv_dy = 1.0 / dy_total;
                        let dx_total = p1[0] - p0[0];

                        for r in 0..4usize {
                            let y0 = p0[1].max(r as f32);
                            let y1 = p1[1].min((r + 1) as f32);
                            let dy = y1 - y0;
                            if dy <= 0.0 {
                                continue;
                            }
                            let t0 = (y0 - p0[1]) * inv_dy;
                            let t1 = (y1 - p0[1]) * inv_dy;
                            let x0 = p0[0] + dx_total * t0;
                            let x1 = p0[0] + dx_total * t1;
                            let signed_dy = sign * dy;
                            row_delta[r] += signed_dy;

                            let x_min = x0.min(x1);
                            let x_max = x0.max(x1);
                            for (c, cell) in area[r].iter_mut().enumerate() {
                                let cl = c as f32;
                                let cr = cl + 1.0;
                                if x_min >= cr {
                                    continue;
                                }
                                if x_max <= cl {
                                    *cell += signed_dy;
                                } else if (x_max - x_min) < 1.0e-6 {
                                    *cell += signed_dy * (cr - x_min).clamp(0.0, 1.0);
                                } else {
                                    let inv_dx = 1.0 / (x_max - x_min);
                                    let u0 = ((cl - x_min) * inv_dx).clamp(0.0, 1.0);
                                    let u1 = ((cr - x_min) * inv_dx).clamp(0.0, 1.0);
                                    let sub_dy = (u1 - u0) * dy;
                                    let mid_x = x_min + (x_max - x_min) * 0.5 * (u0 + u1);
                                    let trap = sub_dy * (cr - mid_x);
                                    let left_full = u0 * dy;
                                    *cell += sign * (trap + left_full);
                                }
                            }
                        }
                    }

                    for col in 0..4usize {
                        let w0 = fill_rule_cov_scalar(area[0][col] + backdrop[0], fill_rule);
                        let w1 = fill_rule_cov_scalar(area[1][col] + backdrop[1], fill_rule);
                        let w2 = fill_rule_cov_scalar(area[2][col] + backdrop[2], fill_rule);
                        let w3 = fill_rule_cov_scalar(area[3][col] + backdrop[3], fill_rule);
                        output.alpha_columns.push(pack_cov4(w0, w1, w2, w3));
                    }
                }

                for r in 0..4usize {
                    backdrop[r] += row_delta[r];
                }
                prev_tx = tx;
                has_prev = true;
                expected_tx += 1;
                run_len += 1;
                idx = tile_end;
            }

            output.strips.push(SparseStripRecord {
                path_index,
                tile_x_and_y: (tile_y << 16) | first_tx,
                tile_count_flags: run_len,
                alpha_or_offset: run_col_start,
            });
        }

        if has_prev && prev_tx + 1 < tile_cols {
            let tail_word = pack_cov4(
                fill_rule_cov_scalar(backdrop[0], fill_rule),
                fill_rule_cov_scalar(backdrop[1], fill_rule),
                fill_rule_cov_scalar(backdrop[2], fill_rule),
                fill_rule_cov_scalar(backdrop[3], fill_rule),
            );
            if tail_word != 0 {
                output.strips.push(SparseStripRecord {
                    path_index,
                    tile_x_and_y: (tile_y << 16) | (prev_tx + 1),
                    tile_count_flags: (tile_cols - prev_tx - 1) | SPARSE_FLAG_SOLID_SPAN,
                    alpha_or_offset: tail_word,
                });
            }
        }

        row_start = row_end;
    }

    output.counters = SparseCounters {
        flat_line_count: flat_lines.len() as u32,
        tile_seg_count: binned.len() as u32,
        active_tile_seg_count: binned.len() as u32,
        padded_sort_count: binned.len().next_power_of_two().max(512) as u32,
        active_tile_count,
        active_row_count,
        strip_count: output.strips.len() as u32,
        alpha_col_count: output.alpha_columns.len() as u32,
        overflow_flags: 0,
        pad0: 0,
        pad1: 0,
        pad2: 0,
    };
    output
}

/// Build sparse strips on CPU using the scalar reference algorithm.
pub fn build_strips_scalar(
    scene: &SparseStripScene,
    viewport_width: u32,
    viewport_height: u32,
    dpi_scale: f32,
) -> SparseStripBuildOutput {
    build_strips_impl(scene, viewport_width, viewport_height, dpi_scale, false)
}

/// Build sparse strips on CPU using `wide::f32x4` SIMD vectorization.
pub fn build_strips_simd(
    scene: &SparseStripScene,
    viewport_width: u32,
    viewport_height: u32,
    dpi_scale: f32,
) -> SparseStripBuildOutput {
    build_strips_impl(scene, viewport_width, viewport_height, dpi_scale, true)
}

fn eval_gradient(
    path: &SparsePathDescriptor,
    stops: &[SparseGradientStop],
    t_raw: f32,
) -> [f32; 4] {
    if path.stop_count == 0 {
        return path.color;
    }
    let spread = path.paint_params1[0].round() as u32;
    let t = if spread == 1 {
        let p = (t_raw * 0.5).fract() * 2.0;
        let p = if p < 0.0 { p + 2.0 } else { p };
        if p > 1.0 { 2.0 - p } else { p }
    } else if spread == 2 {
        let f = t_raw.fract();
        if f < 0.0 { f + 1.0 } else { f }
    } else {
        t_raw.clamp(0.0, 1.0)
    };

    let base = path.stop_offset as usize;
    let count = path.stop_count as usize;
    let first = stops[base];
    if t <= first.offset || count == 1 {
        return first.color;
    }
    for i in 1..count {
        let prev = stops[base + i - 1];
        let cur = stops[base + i];
        if t <= cur.offset {
            let span = (cur.offset - prev.offset).max(1.0e-6);
            let f = ((t - prev.offset) / span).clamp(0.0, 1.0);
            return [
                prev.color[0] + (cur.color[0] - prev.color[0]) * f,
                prev.color[1] + (cur.color[1] - prev.color[1]) * f,
                prev.color[2] + (cur.color[2] - prev.color[2]) * f,
                prev.color[3] + (cur.color[3] - prev.color[3]) * f,
            ];
        }
    }
    stops[base + count - 1].color
}

fn eval_paint(
    path: &SparsePathDescriptor,
    stops: &[SparseGradientStop],
    pixel_pos: [f32; 2],
    dpi_scale: f32,
) -> [f32; 4] {
    if path.paint_type == SPARSE_PAINT_SOLID {
        return path.color;
    }
    let dpi = dpi_scale.max(1.0e-5);
    let lx = pixel_pos[0] / dpi;
    let ly = pixel_pos[1] / dpi;
    if path.paint_type == SPARSE_PAINT_LINEAR_GRADIENT {
        let ax = path.paint_params0[0];
        let ay = path.paint_params0[1];
        let abx = path.paint_params0[2] - ax;
        let aby = path.paint_params0[3] - ay;
        let denom = (abx * abx + aby * aby).max(1.0e-6);
        let t = ((lx - ax) * abx + (ly - ay) * aby) / denom;
        let c = eval_gradient(path, stops, t);
        return [c[0], c[1], c[2], c[3] * path.paint_params1[3]];
    }
    if path.paint_type == SPARSE_PAINT_RADIAL_GRADIENT {
        let dx = lx - path.paint_params0[0];
        let dy = ly - path.paint_params0[1];
        let radius = path.paint_params0[2].max(1.0e-5);
        let t = (dx * dx + dy * dy).sqrt() / radius;
        let c = eval_gradient(path, stops, t);
        return [c[0], c[1], c[2], c[3] * path.paint_params1[3]];
    }
    path.color
}

fn pack_premul_clear(clear: [f32; 4]) -> u32 {
    let a = clear[3].clamp(0.0, 1.0);
    let r = ((clear[0] * a).clamp(0.0, 1.0) * 255.0).round() as u32;
    let g = ((clear[1] * a).clamp(0.0, 1.0) * 255.0).round() as u32;
    let b = ((clear[2] * a).clamp(0.0, 1.0) * 255.0).round() as u32;
    let au = (a * 255.0).round() as u32;
    r | (g << 8) | (b << 16) | (au << 24)
}

/// End-to-end scalar CPU reference rasterizer for differential verification.
pub fn render_sparse_strips_scalar(
    scene: &SparseStripScene,
    width: u32,
    height: u32,
    dpi_scale: f32,
    clear_color: [f32; 4],
    rgba_pixels: &mut [u32],
) -> SparseStripBuildOutput {
    let clear_u32 = pack_premul_clear(clear_color);
    let pixel_count = (width as usize) * (height as usize);
    rgba_pixels[..pixel_count].fill(clear_u32);

    let built = build_strips_scalar(scene, width, height, dpi_scale);
    for strip in &built.strips {
        let path = &scene.paths[strip.path_index as usize];
        let tile_x = strip.tile_x_and_y & 0xFFFF;
        let tile_y = strip.tile_x_and_y >> 16;
        let tile_cnt = strip.tile_count_flags & 0xFFFF;
        let is_solid = (strip.tile_count_flags & SPARSE_FLAG_SOLID_SPAN) != 0;

        let x0 = tile_x * 4;
        let x1 = (x0 + tile_cnt * 4).min(width);
        let y0 = tile_y * 4;
        let y1 = (y0 + 4).min(height);

        for py in y0..y1 {
            let cy = py as f32 + 0.5;
            if cy < path.clip_rect[1] || cy > path.clip_rect[3] {
                continue;
            }
            let shift = (py & 3) * 8;
            let row_base = (py * width) as usize;
            for px in x0..x1 {
                let cx = px as f32 + 0.5;
                if cx < path.clip_rect[0] || cx > path.clip_rect[2] {
                    continue;
                }
                let word = if is_solid {
                    strip.alpha_or_offset
                } else {
                    built.alpha_columns[(strip.alpha_or_offset + (px - x0)) as usize]
                };
                let cov_byte = (word >> shift) & 255;
                if cov_byte == 0 {
                    continue;
                }
                let paint = eval_paint(path, &scene.gradient_stops, [cx, cy], dpi_scale);
                let src_a = paint[3] * (cov_byte as f32 / 255.0);
                let inv_a = 1.0 - src_a;
                let idx = row_base + px as usize;
                let dw = rgba_pixels[idx];
                let dr = (dw & 255) as f32 / 255.0;
                let dg = ((dw >> 8) & 255) as f32 / 255.0;
                let db = ((dw >> 16) & 255) as f32 / 255.0;
                let da = ((dw >> 24) & 255) as f32 / 255.0;
                let rr = ((paint[0] * src_a + dr * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                let rg = ((paint[1] * src_a + dg * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                let rb = ((paint[2] * src_a + db * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                let ra = ((src_a + da * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                rgba_pixels[idx] = rr | (rg << 8) | (rb << 16) | (ra << 24);
            }
        }
    }
    built
}

/// End-to-end `wide::f32x4` SIMD CPU sparse-strip rasterizer.
pub fn render_sparse_strips_simd(
    scene: &SparseStripScene,
    width: u32,
    height: u32,
    dpi_scale: f32,
    clear_color: [f32; 4],
    rgba_pixels: &mut [u32],
) -> SparseStripBuildOutput {
    let clear_u32 = pack_premul_clear(clear_color);
    let pixel_count = (width as usize) * (height as usize);
    rgba_pixels[..pixel_count].fill(clear_u32);

    let built = build_strips_simd(scene, width, height, dpi_scale);
    let v_zero = f32x4::ZERO;
    let v_one = f32x4::ONE;
    let v_255 = f32x4::splat(255.0);
    let v_inv255 = f32x4::splat(1.0 / 255.0);

    for strip in &built.strips {
        let path = &scene.paths[strip.path_index as usize];
        let tile_x = strip.tile_x_and_y & 0xFFFF;
        let tile_y = strip.tile_x_and_y >> 16;
        let tile_cnt = strip.tile_count_flags & 0xFFFF;
        let is_solid = (strip.tile_count_flags & SPARSE_FLAG_SOLID_SPAN) != 0;

        let x0 = tile_x * 4;
        let x1 = (x0 + tile_cnt * 4).min(width);
        let y0 = tile_y * 4;
        let y1 = (y0 + 4).min(height);

        let fast_solid_unclipped = is_solid
            && path.paint_type == SPARSE_PAINT_SOLID
            && (x0 as f32 + 0.5) >= path.clip_rect[0]
            && ((x1 as f32) - 0.5) <= path.clip_rect[2];

        for py in y0..y1 {
            let cy = py as f32 + 0.5;
            if cy < path.clip_rect[1] || cy > path.clip_rect[3] {
                continue;
            }
            let shift = (py & 3) * 8;
            let row_base = (py * width) as usize;

            if fast_solid_unclipped {
                let cov_byte = (strip.alpha_or_offset >> shift) & 255;
                if cov_byte == 0 {
                    continue;
                }
                let src_a = path.color[3] * (cov_byte as f32 / 255.0);
                let src_vec = f32x4::from([
                    path.color[0] * src_a,
                    path.color[1] * src_a,
                    path.color[2] * src_a,
                    src_a,
                ]);
                let inv_vec = f32x4::splat(1.0 - src_a);
                for px in x0..x1 {
                    let idx = row_base + px as usize;
                    let dw = rgba_pixels[idx];
                    let dst_vec = f32x4::from([
                        (dw & 255) as f32,
                        ((dw >> 8) & 255) as f32,
                        ((dw >> 16) & 255) as f32,
                        ((dw >> 24) & 255) as f32,
                    ]) * v_inv255;
                    let res = ((src_vec + dst_vec * inv_vec).max(v_zero).min(v_one) * v_255)
                        .round()
                        .to_array();
                    rgba_pixels[idx] = (res[0] as u32)
                        | ((res[1] as u32) << 8)
                        | ((res[2] as u32) << 16)
                        | ((res[3] as u32) << 24);
                }
                continue;
            }

            for px in x0..x1 {
                let cx = px as f32 + 0.5;
                if cx < path.clip_rect[0] || cx > path.clip_rect[2] {
                    continue;
                }
                let word = if is_solid {
                    strip.alpha_or_offset
                } else {
                    built.alpha_columns[(strip.alpha_or_offset + (px - x0)) as usize]
                };
                let cov_byte = (word >> shift) & 255;
                if cov_byte == 0 {
                    continue;
                }
                let paint = eval_paint(path, &scene.gradient_stops, [cx, cy], dpi_scale);
                let src_a = paint[3] * (cov_byte as f32 / 255.0);
                let src_vec =
                    f32x4::from([paint[0] * src_a, paint[1] * src_a, paint[2] * src_a, src_a]);
                let inv_vec = f32x4::splat(1.0 - src_a);
                let idx = row_base + px as usize;
                let dw = rgba_pixels[idx];
                let dst_vec = f32x4::from([
                    (dw & 255) as f32,
                    ((dw >> 8) & 255) as f32,
                    ((dw >> 16) & 255) as f32,
                    ((dw >> 24) & 255) as f32,
                ]) * v_inv255;
                let res = ((src_vec + dst_vec * inv_vec).max(v_zero).min(v_one) * v_255)
                    .round()
                    .to_array();
                rgba_pixels[idx] = (res[0] as u32)
                    | ((res[1] as u32) << 8)
                    | ((res[2] as u32) << 16)
                    | ((res[3] as u32) << 24);
            }
        }
    }
    built
}

/// GPU-driven sparse-strip vector rendering engine executing canonical
/// `SparseStripCompute.wgsl` and `SparseStripComposite.wgsl` via `wgpu`.
#[cfg(feature = "gpu")]
pub struct SparseStripGpuEngine {
    device: wgpu::Device,
    queue: wgpu::Queue,
    execution_path: SparseStripExecutionPath,
    flatten_pipeline: wgpu::ComputePipeline,
    prepare_bin_pipeline: wgpu::ComputePipeline,
    bin_tiles_pipeline: wgpu::ComputePipeline,
    prepare_sort_pipeline: wgpu::ComputePipeline,
    pad_sort_pipeline: wgpu::ComputePipeline,
    bitonic_local_pipeline: wgpu::ComputePipeline,
    bitonic_step_pipeline: wgpu::ComputePipeline,
    bitonic_merge_local_pipeline: wgpu::ComputePipeline,
    bitonic_step_bgl: wgpu::BindGroupLayout,
    bitonic_merge_bgl: wgpu::BindGroupLayout,
    scan_tiles_local_pipeline: wgpu::ComputePipeline,
    scan_blocks_pipeline: wgpu::ComputePipeline,
    scatter_tiles_pipeline: wgpu::ComputePipeline,
    rasterize_tiles_pipeline: wgpu::ComputePipeline,
    count_rows_pipeline: wgpu::ComputePipeline,
    scan_rows_local_pipeline: wgpu::ComputePipeline,
    scan_row_blocks_pipeline: wgpu::ComputePipeline,
    emit_strips_pipeline: wgpu::ComputePipeline,
    fine_composite_pipeline: wgpu::ComputePipeline,
    composite_module: wgpu::ShaderModule,
    max_flat_lines: u32,
    max_tile_segments: u32,
    max_active_tiles: u32,
    max_active_rows: u32,
    max_strips: u32,
    max_alpha_cols: u32,
}

#[cfg(feature = "gpu")]
impl SparseStripGpuEngine {
    /// Construct a new sparse-strip GPU engine honoring `preference` fail-closed.
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        preference: ExecutionPreference,
    ) -> Result<Self, Error> {
        let limits = device.limits();
        let compute_supported = limits.max_compute_workgroup_size_x >= 256
            && limits.max_compute_invocations_per_workgroup >= 256
            && limits.max_storage_buffers_per_shader_stage >= 7;
        let execution_path = resolve_sparse_strip_execution(preference, compute_supported)?;

        let compute_module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU SparseStripCompute"),
            source: wgpu::ShaderSource::Wgsl(crate::shaders::SPARSE_STRIP_COMPUTE.into()),
        });
        let composite_module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU SparseStripComposite"),
            source: wgpu::ShaderSource::Wgsl(crate::shaders::SPARSE_STRIP_COMPOSITE.into()),
        });

        let make_auto_compute = |entry: &str| {
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some(entry),
                layout: None,
                module: &compute_module,
                entry_point: Some(entry),
                compilation_options: Default::default(),
                cache: None,
            })
        };

        let bitonic_step_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("SparseStrip BitonicStep BGL"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 4,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 7,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 8,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: true,
                        min_binding_size: wgpu::BufferSize::new(16),
                    },
                    count: None,
                },
            ],
        });
        let bitonic_step_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("SparseStrip BitonicStep PL"),
            bind_group_layouts: &[Some(&bitonic_step_bgl)],
            immediate_size: 0,
        });
        let bitonic_step_pipeline =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("cs_bitonic_sort_step"),
                layout: Some(&bitonic_step_pl),
                module: &compute_module,
                entry_point: Some("cs_bitonic_sort_step"),
                compilation_options: Default::default(),
                cache: None,
            });

        let bitonic_merge_bgl = device.create_bind_group_layout(&wgpu::BindGroupLayoutDescriptor {
            label: Some("SparseStrip BitonicMerge BGL"),
            entries: &[
                wgpu::BindGroupLayoutEntry {
                    binding: 7,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Storage { read_only: false },
                        has_dynamic_offset: false,
                        min_binding_size: None,
                    },
                    count: None,
                },
                wgpu::BindGroupLayoutEntry {
                    binding: 8,
                    visibility: wgpu::ShaderStages::COMPUTE,
                    ty: wgpu::BindingType::Buffer {
                        ty: wgpu::BufferBindingType::Uniform,
                        has_dynamic_offset: true,
                        min_binding_size: wgpu::BufferSize::new(16),
                    },
                    count: None,
                },
            ],
        });
        let bitonic_merge_pl = device.create_pipeline_layout(&wgpu::PipelineLayoutDescriptor {
            label: Some("SparseStrip BitonicMerge PL"),
            bind_group_layouts: &[Some(&bitonic_merge_bgl)],
            immediate_size: 0,
        });
        let bitonic_merge_local_pipeline =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("cs_bitonic_merge_local"),
                layout: Some(&bitonic_merge_pl),
                module: &compute_module,
                entry_point: Some("cs_bitonic_merge_local"),
                compilation_options: Default::default(),
                cache: None,
            });

        Ok(Self {
            device: device.clone(),
            queue: queue.clone(),
            execution_path,
            flatten_pipeline: make_auto_compute("cs_flatten_paths"),
            prepare_bin_pipeline: make_auto_compute("cs_prepare_bin_dispatch"),
            bin_tiles_pipeline: make_auto_compute("cs_bin_tile_segments"),
            prepare_sort_pipeline: make_auto_compute("cs_prepare_sort_dispatch"),
            pad_sort_pipeline: make_auto_compute("cs_pad_sort_entries"),
            bitonic_local_pipeline: make_auto_compute("cs_bitonic_sort_local"),
            bitonic_step_pipeline,
            bitonic_merge_local_pipeline,
            bitonic_step_bgl,
            bitonic_merge_bgl,
            scan_tiles_local_pipeline: make_auto_compute("cs_scan_unique_tiles_local"),
            scan_blocks_pipeline: make_auto_compute("cs_scan_block_totals"),
            scatter_tiles_pipeline: make_auto_compute("cs_scatter_active_tiles"),
            rasterize_tiles_pipeline: make_auto_compute("cs_rasterize_active_tiles"),
            count_rows_pipeline: make_auto_compute("cs_count_row_strips"),
            scan_rows_local_pipeline: make_auto_compute("cs_scan_row_counts_local"),
            scan_row_blocks_pipeline: make_auto_compute("cs_scan_row_blocks"),
            emit_strips_pipeline: make_auto_compute("cs_emit_sparse_strips"),
            fine_composite_pipeline: make_auto_compute("cs_fine_composite_strips"),
            composite_module,
            max_flat_lines: 65_536,
            max_tile_segments: 65_536,
            max_active_tiles: 65_536,
            max_active_rows: 32_768,
            max_strips: 65_536,
            max_alpha_cols: 262_144,
        })
    }

    /// Resolved execution path used by this engine.
    pub fn execution_path(&self) -> SparseStripExecutionPath {
        self.execution_path
    }

    fn build_sort_schedule(
        max_sort_n: u32,
    ) -> (Vec<SparseSortStepSpec>, Vec<SparseSortStepUniformAligned>) {
        let mut specs = Vec::new();
        let mut uniforms = Vec::new();
        let mut k = 1024u32;
        while k <= max_sort_n {
            let mut j = k >> 1;
            while j >= 512 {
                specs.push(SparseSortStepSpec {
                    stage_k: k,
                    step_j: j,
                    is_local_merge: 0,
                    pad0: 0,
                });
                uniforms.push(SparseSortStepUniformAligned {
                    stage_k: k,
                    step_j: j,
                    pad: [0; 62],
                });
                j >>= 1;
            }
            specs.push(SparseSortStepSpec {
                stage_k: k,
                step_j: 256,
                is_local_merge: 1,
                pad0: 0,
            });
            uniforms.push(SparseSortStepUniformAligned {
                stage_k: k,
                step_j: 256,
                pad: [0; 62],
            });
            k <<= 1;
        }
        (specs, uniforms)
    }

    /// Render a `SparseStripScene` end-to-end into a premultiplied RGBA8 `Vec<u32>`
    /// honoring the resolved execution path (`NativeCompute`, `RasterShader` hybrid,
    /// `IntrinsicSimdCpu`, or `ScalarCpu`).
    pub fn render_to_rgba(
        &self,
        scene: &SparseStripScene,
        width: u32,
        height: u32,
        dpi_scale: f32,
        clear_color: [f32; 4],
        use_pure_compute_composite: bool,
    ) -> Result<(Vec<u32>, SparseCounters), Error> {
        let pixel_count = (width as usize) * (height as usize);
        let mut rgba = vec![pack_premul_clear(clear_color); pixel_count];

        if self.execution_path == SparseStripExecutionPath::ScalarCpu {
            let built = render_sparse_strips_scalar(
                scene,
                width,
                height,
                dpi_scale,
                clear_color,
                &mut rgba,
            );
            return Ok((rgba, built.counters));
        }
        if self.execution_path == SparseStripExecutionPath::IntrinsicSimdCpu {
            let built =
                render_sparse_strips_simd(scene, width, height, dpi_scale, clear_color, &mut rgba);
            return Ok((rgba, built.counters));
        }

        if scene.paths.is_empty() || scene.raw_segments.is_empty() || width == 0 || height == 0 {
            return Ok((rgba, SparseCounters::default()));
        }

        let create_init_buf = |label: &str, bytes: &[u8], usage: wgpu::BufferUsages| {
            let padded_len = bytes.len().max(16);
            let buf = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some(label),
                size: padded_len as u64,
                usage: usage | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            if !bytes.is_empty() {
                self.queue.write_buffer(&buf, 0, bytes);
            }
            buf
        };

        let paths_buf = create_init_buf(
            "SS Paths",
            bytemuck::cast_slice(&scene.paths),
            wgpu::BufferUsages::STORAGE,
        );
        let stops_slice: &[SparseGradientStop] = if scene.gradient_stops.is_empty() {
            &[SparseGradientStop::default()]
        } else {
            &scene.gradient_stops
        };
        let stops_buf = create_init_buf(
            "SS Stops",
            bytemuck::cast_slice(stops_slice),
            wgpu::BufferUsages::STORAGE,
        );

        let composite_uniforms = SparseCompositeUniforms {
            viewport_width: width,
            viewport_height: height,
            max_alpha_cols: self.max_alpha_cols,
            pad0: 0,
            dpi_scale,
            pad1: 0.0,
            pad2: 0.0,
            pad3: 0.0,
        };
        let comp_uniforms_buf = create_init_buf(
            "SS Composite Uniforms",
            bytemuck::bytes_of(&composite_uniforms),
            wgpu::BufferUsages::UNIFORM,
        );

        if self.execution_path == SparseStripExecutionPath::RasterShader {
            let built = build_strips_simd(scene, width, height, dpi_scale);
            if built.strips.is_empty() {
                return Ok((rgba, built.counters));
            }
            let strips_buf = create_init_buf(
                "SS Hybrid Strips",
                bytemuck::cast_slice(&built.strips),
                wgpu::BufferUsages::STORAGE,
            );
            let alphas_slice: &[u32] = if built.alpha_columns.is_empty() {
                &[0u32]
            } else {
                &built.alpha_columns
            };
            let alphas_buf = create_init_buf(
                "SS Hybrid Alphas",
                bytemuck::cast_slice(alphas_slice),
                wgpu::BufferUsages::STORAGE,
            );
            let mut encoder = self.device.create_command_encoder(&Default::default());
            let target = self.encode_graphics_composite(
                &mut encoder,
                width,
                height,
                clear_color,
                &comp_uniforms_buf,
                &paths_buf,
                &strips_buf,
                &alphas_buf,
                &stops_buf,
                None,
                built.strips.len() as u32,
            );
            self.queue.submit([encoder.finish()]);
            self.read_texture_rgba(&target, &mut rgba);
            return Ok((rgba, built.counters));
        }

        // NativeCompute full 5-stage GPU pipeline
        let (sort_specs, sort_uniforms) = Self::build_sort_schedule(self.max_tile_segments);
        let uniforms = SparseStripUniforms {
            viewport_width: width,
            viewport_height: height,
            tile_cols: width.div_ceil(4),
            tile_rows: height.div_ceil(4),
            path_count: scene.paths.len() as u32,
            raw_segment_count: scene.raw_segments.len() as u32,
            max_flat_lines: self.max_flat_lines,
            max_tile_segments: self.max_tile_segments,
            max_active_tiles: self.max_active_tiles,
            max_active_rows: self.max_active_rows,
            max_strips: self.max_strips,
            max_alpha_cols: self.max_alpha_cols,
            dpi_scale,
            clear_r: clear_color[0] * clear_color[3],
            clear_g: clear_color[1] * clear_color[3],
            clear_b: clear_color[2] * clear_color[3],
            clear_a: clear_color[3],
            sort_step_count: sort_specs.len() as u32,
            pad0: 0,
            pad1: 0,
        };
        let uniforms_buf = create_init_buf(
            "SS Uniforms",
            bytemuck::bytes_of(&uniforms),
            wgpu::BufferUsages::UNIFORM,
        );
        let raw_segs_buf = create_init_buf(
            "SS RawSegs",
            bytemuck::cast_slice(&scene.raw_segments),
            wgpu::BufferUsages::STORAGE,
        );
        let sort_specs_buf = create_init_buf(
            "SS SortSpecs",
            bytemuck::cast_slice(&sort_specs),
            wgpu::BufferUsages::STORAGE,
        );
        let sort_uniforms_buf = create_init_buf(
            "SS SortStepUniforms",
            bytemuck::cast_slice(&sort_uniforms),
            wgpu::BufferUsages::UNIFORM,
        );
        let counters_buf = create_init_buf(
            "SS Counters",
            bytemuck::bytes_of(&SparseCounters::default()),
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
        );
        let indirect_slot_count = (INDIRECT_SORT_STEPS_BASE as usize) + sort_specs.len() + 4;
        let indirect_slots_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("SS IndirectSlots"),
            size: (indirect_slot_count * size_of::<SparseDispatchIndirectSlot>()) as u64,
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::INDIRECT,
            mapped_at_creation: false,
        });
        let draw_indirect_buf = create_init_buf(
            "SS DrawIndirect",
            bytemuck::bytes_of(&SparseDrawIndirectArgs {
                vertex_count: 6,
                instance_count: 0,
                first_vertex: 0,
                first_instance: 0,
            }),
            wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::INDIRECT,
        );

        let alloc_storage = |label: &str, bytes: usize, extra: wgpu::BufferUsages| {
            self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some(label),
                size: bytes.max(16) as u64,
                usage: wgpu::BufferUsages::STORAGE | extra,
                mapped_at_creation: false,
            })
        };
        let flat_lines_buf = alloc_storage(
            "SS FlatLines",
            self.max_flat_lines as usize * size_of::<SparseFlatLine>(),
            wgpu::BufferUsages::empty(),
        );
        let tile_segs_buf = alloc_storage(
            "SS TileSegs",
            self.max_tile_segments as usize * size_of::<SparseTileSegment>(),
            wgpu::BufferUsages::empty(),
        );
        let sort_entries_buf = alloc_storage(
            "SS SortEntries",
            self.max_tile_segments as usize * size_of::<SparseTileSortEntry>(),
            wgpu::BufferUsages::empty(),
        );
        let scan_meta_buf = alloc_storage(
            "SS TileScanMeta",
            self.max_tile_segments as usize * 8,
            wgpu::BufferUsages::empty(),
        );
        let block_totals_buf = alloc_storage(
            "SS BlockTotals",
            ((self.max_tile_segments as usize).div_ceil(256).max(1)) * 8,
            wgpu::BufferUsages::empty(),
        );
        let active_tiles_buf = alloc_storage(
            "SS ActiveTiles",
            self.max_active_tiles as usize * size_of::<SparseActiveTile>(),
            wgpu::BufferUsages::empty(),
        );
        let active_rows_buf = alloc_storage(
            "SS ActiveRows",
            self.max_active_rows as usize * size_of::<SparseActiveRow>(),
            wgpu::BufferUsages::empty(),
        );
        let tile_areas_buf = alloc_storage(
            "SS TileLocalAreas",
            self.max_active_tiles as usize * 4 * 16,
            wgpu::BufferUsages::empty(),
        );
        let strips_buf = alloc_storage(
            "SS Strips",
            self.max_strips as usize * size_of::<SparseStripRecord>(),
            wgpu::BufferUsages::empty(),
        );
        let alphas_buf = alloc_storage(
            "SS Alphas",
            self.max_alpha_cols as usize * 4,
            wgpu::BufferUsages::empty(),
        );
        let compute_pixels_buf = alloc_storage(
            "SS ComputePixels",
            (pixel_count * 4).max(256),
            wgpu::BufferUsages::COPY_SRC,
        );

        let bg0_buf = |b: u32| -> &wgpu::Buffer {
            match b {
                0 => &uniforms_buf,
                1 => &paths_buf,
                2 => &raw_segs_buf,
                3 => &flat_lines_buf,
                4 => &counters_buf,
                5 => &indirect_slots_buf,
                6 => &tile_segs_buf,
                7 => &sort_entries_buf,
                9 => &sort_specs_buf,
                _ => unreachable!(),
            }
        };
        let bg1_buf = |b: u32| -> &wgpu::Buffer {
            match b {
                0 => &scan_meta_buf,
                1 => &block_totals_buf,
                2 => &active_tiles_buf,
                3 => &active_rows_buf,
                4 => &tile_areas_buf,
                5 => &strips_buf,
                6 => &alphas_buf,
                7 => &draw_indirect_buf,
                8 => &stops_buf,
                9 => &compute_pixels_buf,
                _ => unreachable!(),
            }
        };

        let make_bg0 = |pipeline: &wgpu::ComputePipeline, bindings: &[u32]| {
            let entries: Vec<_> = bindings
                .iter()
                .map(|&b| wgpu::BindGroupEntry {
                    binding: b,
                    resource: bg0_buf(b).as_entire_binding(),
                })
                .collect();
            self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: None,
                layout: &pipeline.get_bind_group_layout(0),
                entries: &entries,
            })
        };
        let make_bg1 = |pipeline: &wgpu::ComputePipeline, bindings: &[u32]| {
            let entries: Vec<_> = bindings
                .iter()
                .map(|&b| wgpu::BindGroupEntry {
                    binding: b,
                    resource: bg1_buf(b).as_entire_binding(),
                })
                .collect();
            self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: None,
                layout: &pipeline.get_bind_group_layout(1),
                entries: &entries,
            })
        };

        let step_bg0 = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("SS BitonicStep BG"),
            layout: &self.bitonic_step_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: counters_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 7,
                    resource: sort_entries_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 8,
                    resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                        buffer: &sort_uniforms_buf,
                        offset: 0,
                        size: wgpu::BufferSize::new(16),
                    }),
                },
            ],
        });
        let merge_bg0 = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("SS BitonicMerge BG"),
            layout: &self.bitonic_merge_bgl,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 7,
                    resource: sort_entries_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 8,
                    resource: wgpu::BindingResource::Buffer(wgpu::BufferBinding {
                        buffer: &sort_uniforms_buf,
                        offset: 0,
                        size: wgpu::BufferSize::new(16),
                    }),
                },
            ],
        });

        let mut encoder = self.device.create_command_encoder(&Default::default());
        {
            let mut pass = encoder.begin_compute_pass(&Default::default());

            // Stage 1: Flatten
            let bg = make_bg0(&self.flatten_pipeline, &[0, 1, 2, 3, 4]);
            pass.set_pipeline(&self.flatten_pipeline);
            pass.set_bind_group(0, &bg, &[]);
            pass.dispatch_workgroups((scene.raw_segments.len() as u32).div_ceil(64), 1, 1);

            // Stage 1b: Prepare bin indirect dispatch
            let bg = make_bg0(&self.prepare_bin_pipeline, &[0, 4, 5]);
            pass.set_pipeline(&self.prepare_bin_pipeline);
            pass.set_bind_group(0, &bg, &[]);
            pass.dispatch_workgroups(1, 1, 1);

            // Stage 2: Tile binning
            let bg = make_bg0(&self.bin_tiles_pipeline, &[0, 3, 4, 6, 7]);
            pass.set_pipeline(&self.bin_tiles_pipeline);
            pass.set_bind_group(0, &bg, &[]);
            pass.dispatch_workgroups_indirect(&indirect_slots_buf, u64::from(INDIRECT_BIN) * 16);

            // Stage 2b: Prepare sort + scan indirect dispatch
            let bg0 = make_bg0(&self.prepare_sort_pipeline, &[0, 4, 5, 9]);
            let bg1 = make_bg1(&self.prepare_sort_pipeline, &[7]);
            pass.set_pipeline(&self.prepare_sort_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups(1, 1, 1);

            // Stage 3a: Pad sort entries
            let bg = make_bg0(&self.pad_sort_pipeline, &[4, 7]);
            pass.set_pipeline(&self.pad_sort_pipeline);
            pass.set_bind_group(0, &bg, &[]);
            pass.dispatch_workgroups_indirect(&indirect_slots_buf, u64::from(INDIRECT_PAD) * 16);

            // Stage 3b: Local bitonic sort
            let bg = make_bg0(&self.bitonic_local_pipeline, &[7]);
            pass.set_pipeline(&self.bitonic_local_pipeline);
            pass.set_bind_group(0, &bg, &[]);
            pass.dispatch_workgroups_indirect(
                &indirect_slots_buf,
                u64::from(INDIRECT_SORT_LOCAL) * 16,
            );

            // Stage 3c: Outer bitonic stages
            for (s, spec) in sort_specs.iter().enumerate() {
                let dyn_off = (s as u32) * 256;
                let ind_off = (u64::from(INDIRECT_SORT_STEPS_BASE) + s as u64) * 16;
                if spec.is_local_merge != 0 {
                    pass.set_pipeline(&self.bitonic_merge_local_pipeline);
                    pass.set_bind_group(0, &merge_bg0, &[dyn_off]);
                } else {
                    pass.set_pipeline(&self.bitonic_step_pipeline);
                    pass.set_bind_group(0, &step_bg0, &[dyn_off]);
                }
                pass.dispatch_workgroups_indirect(&indirect_slots_buf, ind_off);
            }

            // Stage 4a: Scan unique tiles local
            let bg0 = make_bg0(&self.scan_tiles_local_pipeline, &[4, 7]);
            let bg1 = make_bg1(&self.scan_tiles_local_pipeline, &[0, 1]);
            pass.set_pipeline(&self.scan_tiles_local_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups_indirect(
                &indirect_slots_buf,
                u64::from(INDIRECT_SCAN_TILES_LOCAL) * 16,
            );

            // Stage 4b: Scan block totals (single-workgroup direct dispatch avoids INDIRECT+RW conflict)
            let bg0 = make_bg0(&self.scan_blocks_pipeline, &[0, 4, 5]);
            let bg1 = make_bg1(&self.scan_blocks_pipeline, &[1]);
            pass.set_pipeline(&self.scan_blocks_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups(1, 1, 1);

            // Stage 4c: Scatter active tiles and rows
            let bg0 = make_bg0(&self.scatter_tiles_pipeline, &[0, 4, 7]);
            let bg1 = make_bg1(&self.scatter_tiles_pipeline, &[0, 1, 2, 3]);
            pass.set_pipeline(&self.scatter_tiles_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups_indirect(
                &indirect_slots_buf,
                u64::from(INDIRECT_SCATTER_TILES) * 16,
            );

            // Stage 4d: Exact Green's Theorem 4x4 tile rasterization
            let bg0 = make_bg0(&self.rasterize_tiles_pipeline, &[4, 6, 7]);
            let bg1 = make_bg1(&self.rasterize_tiles_pipeline, &[2, 4]);
            pass.set_pipeline(&self.rasterize_tiles_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups_indirect(
                &indirect_slots_buf,
                u64::from(INDIRECT_RASTERIZE_TILES) * 16,
            );

            // Stage 4e: Count row strips & alpha columns
            let bg0 = make_bg0(&self.count_rows_pipeline, &[0, 1, 4]);
            let bg1 = make_bg1(&self.count_rows_pipeline, &[2, 3]);
            pass.set_pipeline(&self.count_rows_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups_indirect(
                &indirect_slots_buf,
                u64::from(INDIRECT_COUNT_ROWS) * 16,
            );

            // Stage 4f: Scan row counts
            let bg0 = make_bg0(&self.scan_rows_local_pipeline, &[4]);
            let bg1 = make_bg1(&self.scan_rows_local_pipeline, &[1, 3]);
            pass.set_pipeline(&self.scan_rows_local_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups_indirect(
                &indirect_slots_buf,
                u64::from(INDIRECT_SCAN_ROWS_LOCAL) * 16,
            );

            let bg0 = make_bg0(&self.scan_row_blocks_pipeline, &[0, 4]);
            let bg1 = make_bg1(&self.scan_row_blocks_pipeline, &[1, 7]);
            pass.set_pipeline(&self.scan_row_blocks_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups(1, 1, 1);

            // Stage 4g: Emit painter-ordered sparse strips
            let bg0 = make_bg0(&self.emit_strips_pipeline, &[0, 4]);
            let bg1 = make_bg1(&self.emit_strips_pipeline, &[1, 2, 3, 4, 5, 6]);
            pass.set_pipeline(&self.emit_strips_pipeline);
            pass.set_bind_group(0, &bg0, &[]);
            pass.set_bind_group(1, &bg1, &[]);
            pass.dispatch_workgroups_indirect(
                &indirect_slots_buf,
                u64::from(INDIRECT_EMIT_STRIPS) * 16,
            );

            if use_pure_compute_composite {
                let bg0 = make_bg0(&self.fine_composite_pipeline, &[0, 1, 4]);
                let bg1 = make_bg1(&self.fine_composite_pipeline, &[5, 6, 8, 9]);
                pass.set_pipeline(&self.fine_composite_pipeline);
                pass.set_bind_group(0, &bg0, &[]);
                pass.set_bind_group(1, &bg1, &[]);
                pass.dispatch_workgroups(width.div_ceil(8), height.div_ceil(8), 1);
            }
        }

        let target_tex = if use_pure_compute_composite {
            None
        } else {
            Some(self.encode_graphics_composite(
                &mut encoder,
                width,
                height,
                clear_color,
                &comp_uniforms_buf,
                &paths_buf,
                &strips_buf,
                &alphas_buf,
                &stops_buf,
                Some(&draw_indirect_buf),
                0,
            ))
        };

        let counters_read = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("SS Counters Readback"),
            size: size_of::<SparseCounters>() as u64,
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        encoder.copy_buffer_to_buffer(
            &counters_buf,
            0,
            &counters_read,
            0,
            size_of::<SparseCounters>() as u64,
        );

        let pixels_read = if use_pure_compute_composite {
            let b = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("SS Pixels Readback"),
                size: (pixel_count * 4) as u64,
                usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
                mapped_at_creation: false,
            });
            encoder.copy_buffer_to_buffer(&compute_pixels_buf, 0, &b, 0, (pixel_count * 4) as u64);
            Some(b)
        } else {
            None
        };

        self.queue.submit([encoder.finish()]);

        let counters = self.read_pod::<SparseCounters>(&counters_read);
        if let Some(pbuf) = pixels_read {
            self.read_u32_slice(&pbuf, &mut rgba);
        } else if let Some(tex) = target_tex {
            self.read_texture_rgba(&tex, &mut rgba);
        }

        Ok((rgba, counters))
    }

    #[allow(clippy::too_many_arguments)]
    fn encode_graphics_composite(
        &self,
        encoder: &mut wgpu::CommandEncoder,
        width: u32,
        height: u32,
        clear_color: [f32; 4],
        comp_uniforms_buf: &wgpu::Buffer,
        paths_buf: &wgpu::Buffer,
        strips_buf: &wgpu::Buffer,
        alphas_buf: &wgpu::Buffer,
        stops_buf: &wgpu::Buffer,
        draw_indirect_buf: Option<&wgpu::Buffer>,
        direct_instance_count: u32,
    ) -> wgpu::Texture {
        let format = wgpu::TextureFormat::Rgba8Unorm;
        let pipeline = self
            .device
            .create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                label: Some("ProGPU SparseStripComposite"),
                layout: None,
                vertex: wgpu::VertexState {
                    module: &self.composite_module,
                    entry_point: Some("vs_sparse_strip"),
                    compilation_options: Default::default(),
                    buffers: &[],
                },
                primitive: wgpu::PrimitiveState::default(),
                depth_stencil: None,
                multisample: wgpu::MultisampleState::default(),
                fragment: Some(wgpu::FragmentState {
                    module: &self.composite_module,
                    entry_point: Some("fs_sparse_strip"),
                    compilation_options: Default::default(),
                    targets: &[Some(wgpu::ColorTargetState {
                        format,
                        blend: Some(wgpu::BlendState::PREMULTIPLIED_ALPHA_BLENDING),
                        write_mask: wgpu::ColorWrites::ALL,
                    })],
                }),
                multiview_mask: None,
                cache: None,
            });

        let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("SS Composite BG"),
            layout: &pipeline.get_bind_group_layout(0),
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: comp_uniforms_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: paths_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: strips_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: alphas_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: stops_buf.as_entire_binding(),
                },
            ],
        });

        let target = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("SS Render Target"),
            size: wgpu::Extent3d {
                width,
                height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = target.create_view(&Default::default());
        {
            let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("SS Composite Pass"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color {
                            r: f64::from(clear_color[0] * clear_color[3]),
                            g: f64::from(clear_color[1] * clear_color[3]),
                            b: f64::from(clear_color[2] * clear_color[3]),
                            a: f64::from(clear_color[3]),
                        }),
                        store: wgpu::StoreOp::Store,
                    },
                })],
                depth_stencil_attachment: None,
                timestamp_writes: None,
                occlusion_query_set: None,
                multiview_mask: None,
            });
            rpass.set_pipeline(&pipeline);
            rpass.set_bind_group(0, &bg, &[]);
            if let Some(ind) = draw_indirect_buf {
                rpass.draw_indirect(ind, 0);
            } else {
                rpass.draw(0..6, 0..direct_instance_count);
            }
        }
        target
    }

    fn map_wait(&self, buffer: &wgpu::Buffer) {
        let (tx, rx) = std::sync::mpsc::channel();
        buffer.slice(..).map_async(wgpu::MapMode::Read, move |r| {
            let _ = tx.send(r);
        });
        let _ = self.device.poll(wgpu::PollType::Wait {
            submission_index: None,
            timeout: Some(std::time::Duration::from_secs(20)),
        });
        let _ = rx.recv_timeout(std::time::Duration::from_secs(20));
    }

    fn read_pod<T: Pod>(&self, buffer: &wgpu::Buffer) -> T {
        self.map_wait(buffer);
        let mapped = buffer.slice(..).get_mapped_range().unwrap();
        let val = *bytemuck::from_bytes::<T>(&mapped[..size_of::<T>()]);
        drop(mapped);
        buffer.unmap();
        val
    }

    fn read_u32_slice(&self, buffer: &wgpu::Buffer, out: &mut [u32]) {
        self.map_wait(buffer);
        let mapped = buffer.slice(..).get_mapped_range().unwrap();
        let words: &[u32] = bytemuck::cast_slice(&mapped);
        out.copy_from_slice(&words[..out.len()]);
        drop(mapped);
        buffer.unmap();
    }

    fn read_texture_rgba(&self, texture: &wgpu::Texture, out: &mut [u32]) {
        let row_bytes = texture.width() * 4;
        let pitch = row_bytes.div_ceil(256) * 256;
        let staging = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("SS Tex Readback"),
            size: u64::from(pitch) * u64::from(texture.height()),
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        let mut encoder = self.device.create_command_encoder(&Default::default());
        encoder.copy_texture_to_buffer(
            texture.as_image_copy(),
            wgpu::TexelCopyBufferInfo {
                buffer: &staging,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(pitch),
                    rows_per_image: Some(texture.height()),
                },
            },
            texture.size(),
        );
        self.queue.submit([encoder.finish()]);
        self.map_wait(&staging);
        let mapped = staging.slice(..).get_mapped_range().unwrap();
        let w = texture.width() as usize;
        for (y, row) in mapped.chunks_exact(pitch as usize).enumerate() {
            let src: &[u32] = bytemuck::cast_slice(&row[..row_bytes as usize]);
            out[y * w..(y + 1) * w].copy_from_slice(src);
        }
        drop(mapped);
        staging.unmap();
    }
}
