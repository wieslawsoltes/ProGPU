//! Band-accelerated GPU quadratic & cubic curve glyph rendering (Slug architecture).
//!
//! Shares the canonical `SlugGlyph.wgsl` shader verbatim across C#, C++, and Rust.
//! Glyph outlines (both TrueType quadratics and CFF cubics) are compiled once per
//! unique `(font_id, glyph_id)` into horizontal and vertical spatial bands sorted
//! descending by `max_x` / `max_y` for early-exit evaluation. Zooming, panning,
//! 3D perspective camera rotation, and arbitrary DPI changes require zero glyph
//! atlas allocations and zero curve buffer re-uploads.

use crate::{
    Error,
    font::ManagedFont,
    path::{ExecutionPreference, FillRule},
    vector::Matrix4,
};
use bytemuck::{Pod, Zeroable};
use std::collections::HashMap;
use wide::f32x4;

/// Line curve kind tag matching `SLUG_CURVE_LINE` in `SlugGlyph.wgsl`.
pub const SLUG_CURVE_LINE: u32 = 0;
/// Quadratic Bezier curve kind tag matching `SLUG_CURVE_QUAD`.
pub const SLUG_CURVE_QUAD: u32 = 1;
/// Monotone-split cubic Bezier curve kind tag matching `SLUG_CURVE_CUBIC`.
pub const SLUG_CURVE_CUBIC: u32 = 2;

/// Maximum horizontal or vertical spatial bands per glyph axis.
pub const SLUG_MAX_BANDS_PER_AXIS: u32 = 16;

/// Antialiasing evaluation mode for Slug glyphs.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum SlugGlyphSampleMode {
    /// Analytical dual-axis weighted coverage using screen-space Jacobian derivatives.
    #[default]
    Analytic = 0,
    /// Binary aliased point-in-glyph evaluation.
    Aliased = 1,
    /// 2x2 rotated-grid supersampling (RGSS) for extreme oblique 3D grazing angles.
    Supersampled2x2 = 2,
}

/// Resolved execution path reported for Slug curve glyph rendering.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum SlugExecutionPath {
    /// Direct hardware vertex/fragment shader evaluation with `dpdx`/`dpdy` Jacobian AA.
    RasterShader,
    /// Compute-shader evaluation (`cs_slug_glyph`) with exact planar inverse homography.
    NativeCompute,
    /// Portable `wide::f32x4` SIMD CPU evaluator.
    IntrinsicSimdCpu,
    /// Scalar CPU reference oracle.
    ScalarCpu,
}

/// Resolve Slug glyph execution preference fail-closed against device capabilities.
pub fn resolve_slug_execution(
    preference: ExecutionPreference,
    compute_supported: bool,
) -> Result<SlugExecutionPath, Error> {
    match preference {
        ExecutionPreference::Automatic | ExecutionPreference::GpuShader => {
            Ok(SlugExecutionPath::RasterShader)
        }
        ExecutionPreference::NativeCompute => {
            if compute_supported {
                Ok(SlugExecutionPath::NativeCompute)
            } else {
                Err(Error::UnsupportedExecution)
            }
        }
        ExecutionPreference::CpuSimd => Ok(SlugExecutionPath::IntrinsicSimdCpu),
        ExecutionPreference::ScalarReference => Ok(SlugExecutionPath::ScalarCpu),
    }
}

/// Uniform block matching `SlugUniforms` in `SlugGlyph.wgsl` (96 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SlugUniforms {
    /// View-projection matrix mapping logical/3D world space into clip space.
    pub view_projection: [[f32; 4]; 4],
    /// Physical viewport `[width, height]` in pixels.
    pub viewport: [f32; 2],
    /// Physical pixels per logical unit.
    pub dpi_scale: f32,
    /// Number of queued glyph instances for compute execution.
    pub instance_count: u32,
    /// Physical target width (integer).
    pub target_width: u32,
    /// Physical target height (integer).
    pub target_height: u32,
    /// Reserved alignment padding.
    pub pad0: u32,
    /// Reserved alignment padding.
    pub pad1: u32,
}
const _: () = assert!(size_of::<SlugUniforms>() == 96);

/// Resolution-independent glyph band header matching `SlugGlyphHeader` (48 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SlugGlyphHeader {
    /// Minimum em-space bounding box `[min_x, min_y]`.
    pub bounds_min: [f32; 2],
    /// Maximum em-space bounding box `[max_x, max_y]`.
    pub bounds_max: [f32; 2],
    /// Offset of horizontal band descriptors in `bands`.
    pub h_band_offset: u32,
    /// Number of horizontal bands (`1..=16`).
    pub h_band_count: u32,
    /// Offset of vertical band descriptors in `bands`.
    pub v_band_offset: u32,
    /// Number of vertical bands (`1..=16`).
    pub v_band_count: u32,
    /// Offset into `curves`.
    pub curve_offset: u32,
    /// Number of curves in this glyph.
    pub curve_count: u32,
    /// Winding fill rule (`0` = NonZero, `1` = EvenOdd).
    pub fill_rule: u32,
    /// Reserved padding.
    pub pad0: u32,
}
const _: () = assert!(size_of::<SlugGlyphHeader>() == 48);

/// Band slice record matching `SlugBand` (8 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
pub struct SlugBand {
    /// Offset into `band_indices`.
    pub offset: u32,
    /// Number of curve indices in this band.
    pub count: u32,
}
const _: () = assert!(size_of::<SlugBand>() == 8);

/// Analytic glyph curve entry matching `SlugCurve` (64 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SlugCurve {
    /// Control point 0.
    pub p0: [f32; 2],
    /// Control point 1.
    pub p1: [f32; 2],
    /// Control point 2.
    pub p2: [f32; 2],
    /// Control point 3.
    pub p3: [f32; 2],
    /// Tight axis-aligned minimum bounds `[min_x, min_y]`.
    pub min_bounds: [f32; 2],
    /// Tight axis-aligned maximum bounds `[max_x, max_y]`.
    pub max_bounds: [f32; 2],
    /// Curve kind (`SLUG_CURVE_LINE`, `SLUG_CURVE_QUAD`, `SLUG_CURVE_CUBIC`).
    pub curve_kind: u32,
    /// Reserved padding.
    pub pad0: u32,
    /// Reserved padding.
    pub pad1: u32,
    /// Reserved padding.
    pub pad2: u32,
}
const _: () = assert!(size_of::<SlugCurve>() == 64);

/// Per-instance glyph placement record matching `SlugGlyphInstance` (208 bytes).
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct SlugGlyphInstance {
    /// Model matrix mapping em-space `(x, y, 0, 1)` into world/logical space.
    pub transform: [[f32; 4]; 4],
    /// Packed 3x3 exact planar inverse homography mapping NDC `(nx, ny, 1)` back to em-space.
    pub inv_transform: [[f32; 4]; 4],
    /// Straight RGBA color.
    pub color: [f32; 4],
    /// Glyph em-space min bounds.
    pub bounds_min: [f32; 2],
    /// Glyph em-space max bounds.
    pub bounds_max: [f32; 2],
    /// Index into `headers`.
    pub glyph_index: u32,
    /// Sample mode (`SlugGlyphSampleMode as u32`).
    pub sample_mode: u32,
    /// Bit 0 = optical stem darkening enabled.
    pub flags: u32,
    /// Non-zero if `clip_rect` is active.
    pub clip_enabled: u32,
    /// Physical clip rectangle `[min_x, min_y, max_x, max_y]`.
    pub clip_rect: [f32; 4],
    /// `[coverage_gamma, dilation_pixels, stem_boost, 0.0]`.
    pub extra: [f32; 4],
}
const _: () = assert!(size_of::<SlugGlyphInstance>() == 208);

/// Compute the exact 3x3 planar inverse homography mapping NDC `(nx, ny, 1)` onto the
/// local `z = 0` glyph plane for an arbitrary 3D perspective `mvp = model * view_projection`.
pub fn compute_planar_inverse_homography(mvp: &[[f32; 4]; 4]) -> [[f32; 4]; 4] {
    // Row-vector convention: [x, y, 0, 1] * mvp = [cx, cy, cz, cw]
    // [cx, cy, cw] = [x, y, 1] * H where H rows are rows 0, 1, 3 of mvp columns (0, 1, 3).
    let a = mvp[0][0];
    let b = mvp[0][1];
    let c = mvp[0][3];
    let d = mvp[1][0];
    let e = mvp[1][1];
    let f = mvp[1][3];
    let g = mvp[3][0];
    let h = mvp[3][1];
    let i = mvp[3][3];

    let c00 = e * i - f * h;
    let c01 = -(d * i - f * g);
    let c02 = d * h - e * g;
    let c10 = -(b * i - c * h);
    let c11 = a * i - c * g;
    let c12 = -(a * h - b * g);
    let c20 = b * f - c * e;
    let c21 = -(a * f - c * d);
    let c22 = a * e - b * d;

    let det = a * c00 + b * c01 + c * c02;
    if det.abs() < 1.0e-12 {
        return Matrix4::IDENTITY.0;
    }
    let inv_det = 1.0 / det;
    // Pack H^{-1} rows (adjugate transposed * inv_det) into rows 0, 1, 3 columns 0, 1, 3
    // matching `slug_unproject_em` in `SlugGlyph.wgsl`.
    [
        [c00 * inv_det, c10 * inv_det, 0.0, c20 * inv_det],
        [c01 * inv_det, c11 * inv_det, 0.0, c21 * inv_det],
        [0.0, 0.0, 1.0, 0.0],
        [c02 * inv_det, c12 * inv_det, 0.0, c22 * inv_det],
    ]
}

fn mat4_mul(a: &[[f32; 4]; 4], b: &[[f32; 4]; 4]) -> [[f32; 4]; 4] {
    let mut out = [[0.0f32; 4]; 4];
    for r in 0..4 {
        for c in 0..4 {
            out[r][c] =
                a[r][0] * b[0][c] + a[r][1] * b[1][c] + a[r][2] * b[2][c] + a[r][3] * b[3][c];
        }
    }
    out
}

fn normalize_curve_bounds(mut c: SlugCurve) -> SlugCurve {
    match c.curve_kind {
        SLUG_CURVE_LINE => {
            c.min_bounds = [c.p0[0].min(c.p1[0]), c.p0[1].min(c.p1[1])];
            c.max_bounds = [c.p0[0].max(c.p1[0]), c.p0[1].max(c.p1[1])];
        }
        SLUG_CURVE_QUAD => {
            c.min_bounds = [
                c.p0[0].min(c.p1[0]).min(c.p2[0]),
                c.p0[1].min(c.p1[1]).min(c.p2[1]),
            ];
            c.max_bounds = [
                c.p0[0].max(c.p1[0]).max(c.p2[0]),
                c.p0[1].max(c.p1[1]).max(c.p2[1]),
            ];
        }
        _ => {
            c.min_bounds = [
                c.p0[0].min(c.p1[0]).min(c.p2[0]).min(c.p3[0]),
                c.p0[1].min(c.p1[1]).min(c.p2[1]).min(c.p3[1]),
            ];
            c.max_bounds = [
                c.p0[0].max(c.p1[0]).max(c.p2[0]).max(c.p3[0]),
                c.p0[1].max(c.p1[1]).max(c.p2[1]).max(c.p3[1]),
            ];
        }
    }
    c
}

fn cubic_extrema_roots(p0: f32, p1: f32, p2: f32, p3: f32, out: &mut Vec<f32>) {
    // Derivative: 3 * (a t^2 + 2 b t + c)
    let a = -p0 + 3.0 * p1 - 3.0 * p2 + p3;
    let b = 2.0 * (p0 - 2.0 * p1 + p2);
    let c = p1 - p0;
    if a.abs() < 1.0e-7 {
        if b.abs() > 1.0e-7 {
            let t = -c / b;
            if t > 1.0e-4 && t < 1.0 - 1.0e-4 {
                out.push(t);
            }
        }
        return;
    }
    let disc = b * b - 4.0 * a * c;
    if disc >= 0.0 {
        let s = disc.sqrt();
        let inv2a = 0.5 / a;
        let t0 = (-b - s) * inv2a;
        let t1 = (-b + s) * inv2a;
        if t0 > 1.0e-4 && t0 < 1.0 - 1.0e-4 {
            out.push(t0);
        }
        if t1 > 1.0e-4 && t1 < 1.0 - 1.0e-4 {
            out.push(t1);
        }
    }
}

fn split_cubic_at(
    p0: [f32; 2],
    p1: [f32; 2],
    p2: [f32; 2],
    p3: [f32; 2],
    t: f32,
) -> ([[f32; 2]; 4], [[f32; 2]; 4]) {
    let lerp = |u: [f32; 2], v: [f32; 2]| [u[0] + (v[0] - u[0]) * t, u[1] + (v[1] - u[1]) * t];
    let p01 = lerp(p0, p1);
    let p12 = lerp(p1, p2);
    let p23 = lerp(p2, p3);
    let p012 = lerp(p01, p12);
    let p123 = lerp(p12, p23);
    let mid = lerp(p012, p123);
    ([p0, p01, p012, mid], [mid, p123, p23, p3])
}

/// Split a cubic Bezier curve at all X and Y monotonicity extrema so each sub-cubic
/// has at most one root per horizontal or vertical ray (exact Newton-Raphson / bisection).
pub fn append_monotone_cubic(
    p0: [f32; 2],
    p1: [f32; 2],
    p2: [f32; 2],
    p3: [f32; 2],
    out: &mut Vec<SlugCurve>,
) {
    let mut ts = Vec::with_capacity(4);
    cubic_extrema_roots(p0[0], p1[0], p2[0], p3[0], &mut ts);
    cubic_extrema_roots(p0[1], p1[1], p2[1], p3[1], &mut ts);
    ts.sort_by(|a, b| a.total_cmp(b));

    let mut cur = [p0, p1, p2, p3];
    let mut prev_t = 0.0f32;
    for t in ts {
        if t - prev_t <= 1.0e-4 || 1.0 - t <= 1.0e-4 {
            continue;
        }
        let local_t = (t - prev_t) / (1.0 - prev_t);
        let (left, right) = split_cubic_at(cur[0], cur[1], cur[2], cur[3], local_t);
        out.push(normalize_curve_bounds(SlugCurve {
            p0: left[0],
            p1: left[1],
            p2: left[2],
            p3: left[3],
            curve_kind: SLUG_CURVE_CUBIC,
            ..Default::default()
        }));
        cur = right;
        prev_t = t;
    }
    out.push(normalize_curve_bounds(SlugCurve {
        p0: cur[0],
        p1: cur[1],
        p2: cur[2],
        p3: cur[3],
        curve_kind: SLUG_CURVE_CUBIC,
        ..Default::default()
    }));
}

/// Resolution-independent glyph curve & spatial band cache.
#[derive(Clone, Debug, Default)]
pub struct SlugGlyphCache {
    font_glyph_map: HashMap<(u64, u16), u32>,
    headers: Vec<SlugGlyphHeader>,
    bands: Vec<SlugBand>,
    band_indices: Vec<u32>,
    curves: Vec<SlugCurve>,
    generation: u32,
}

/// Cached glyph header index and em-space bounding box `(header_index, bounds_min, bounds_max)`.
pub type CachedSlugGlyphEntry = (u32, [f32; 2], [f32; 2]);

impl SlugGlyphCache {
    /// Create an empty cache.
    pub fn new() -> Self {
        Self::default()
    }

    /// Current cache mutation generation (incremented only when new glyphs are inserted).
    pub fn generation(&self) -> u32 {
        self.generation
    }

    /// Number of unique cached glyphs.
    pub fn glyph_count(&self) -> usize {
        self.headers.len()
    }

    /// Cached headers slice.
    pub fn headers(&self) -> &[SlugGlyphHeader] {
        &self.headers
    }

    /// Cached band descriptors slice.
    pub fn bands(&self) -> &[SlugBand] {
        &self.bands
    }

    /// Cached curve indices per band slice.
    pub fn band_indices(&self) -> &[u32] {
        &self.band_indices
    }

    /// Cached curves slice.
    pub fn curves(&self) -> &[SlugCurve] {
        &self.curves
    }

    /// Get or compile a glyph from a [`ManagedFont`] into resolution-independent spatial bands.
    pub fn get_or_add_managed_font_glyph(
        &mut self,
        font_id: u64,
        font: &ManagedFont,
        glyph_id: u16,
    ) -> Result<Option<CachedSlugGlyphEntry>, Error> {
        if let Some(&idx) = self.font_glyph_map.get(&(font_id, glyph_id)) {
            let hdr = self.headers[idx as usize];
            return Ok(Some((idx, hdr.bounds_min, hdr.bounds_max)));
        }

        let outline = match font.glyph_outline(glyph_id) {
            Ok(Some(o)) => o,
            Ok(None) => return Ok(None),
            Err(_) => return Err(Error::InvalidInput),
        };

        let mut curves = Vec::new();
        for fig in outline.figures() {
            let mut cur = fig.start;
            for seg in &fig.segments {
                match seg.kind {
                    0 => {
                        let p1 = seg.points[1];
                        curves.push(normalize_curve_bounds(SlugCurve {
                            p0: cur,
                            p1,
                            curve_kind: SLUG_CURVE_LINE,
                            ..Default::default()
                        }));
                        cur = p1;
                    }
                    1 => {
                        let p1 = seg.points[1];
                        let p2 = seg.points[2];
                        curves.push(normalize_curve_bounds(SlugCurve {
                            p0: cur,
                            p1,
                            p2,
                            curve_kind: SLUG_CURVE_QUAD,
                            ..Default::default()
                        }));
                        cur = p2;
                    }
                    2 => {
                        let p1 = seg.points[1];
                        let p2 = seg.points[2];
                        let p3 = seg.points[3];
                        append_monotone_cubic(cur, p1, p2, p3, &mut curves);
                        cur = p3;
                    }
                    _ => {}
                }
            }
            if (cur[0] - fig.start[0]).abs() > 1.0e-5 || (cur[1] - fig.start[1]).abs() > 1.0e-5 {
                curves.push(normalize_curve_bounds(SlugCurve {
                    p0: cur,
                    p1: fig.start,
                    curve_kind: SLUG_CURVE_LINE,
                    ..Default::default()
                }));
            }
        }

        let Some((header_idx, min_b, max_b)) = self.add_curves(&curves, FillRule::NonZero) else {
            return Ok(None);
        };
        self.font_glyph_map.insert((font_id, glyph_id), header_idx);
        Ok(Some((header_idx, min_b, max_b)))
    }

    /// Directly add analytic curves (lines, quadratics, monotone cubics) as a cached glyph entry.
    pub fn add_curves(
        &mut self,
        raw_curves: &[SlugCurve],
        fill_rule: FillRule,
    ) -> Option<(u32, [f32; 2], [f32; 2])> {
        if raw_curves.is_empty() {
            return None;
        }
        let curve_offset = self.curves.len() as u32;
        let mut min_x = f32::MAX;
        let mut min_y = f32::MAX;
        let mut max_x = f32::MIN;
        let mut max_y = f32::MIN;

        for &raw in raw_curves {
            let c = normalize_curve_bounds(raw);
            min_x = min_x.min(c.min_bounds[0]);
            min_y = min_y.min(c.min_bounds[1]);
            max_x = max_x.max(c.max_bounds[0]);
            max_y = max_y.max(c.max_bounds[1]);
            self.curves.push(c);
        }

        let curve_count = raw_curves.len() as u32;
        let band_count = (curve_count / 2).clamp(1, SLUG_MAX_BANDS_PER_AXIS);
        let ext_x = (max_x - min_x).max(1.0e-5);
        let ext_y = (max_y - min_y).max(1.0e-5);
        let eps_x = ext_x * 1.0e-4;
        let eps_y = ext_y * 1.0e-4;

        let h_band_offset = self.bands.len() as u32;
        let mut members = Vec::<u32>::new();
        for b in 0..band_count {
            let by0 = min_y + (b as f32 / band_count as f32) * ext_y - eps_y;
            let by1 = min_y + ((b + 1) as f32 / band_count as f32) * ext_y + eps_y;
            members.clear();
            for i in 0..curve_count {
                let c = &self.curves[(curve_offset + i) as usize];
                if c.max_bounds[1] >= by0 && c.min_bounds[1] <= by1 {
                    members.push(curve_offset + i);
                }
            }
            // Sort descending by max_x so horizontal ray-cast early-exits cleanly.
            members.sort_by(|&a, &b_idx| {
                self.curves[b_idx as usize].max_bounds[0]
                    .total_cmp(&self.curves[a as usize].max_bounds[0])
            });
            let idx_off = self.band_indices.len() as u32;
            self.band_indices.extend_from_slice(&members);
            self.bands.push(SlugBand {
                offset: idx_off,
                count: members.len() as u32,
            });
        }

        let v_band_offset = self.bands.len() as u32;
        for b in 0..band_count {
            let bx0 = min_x + (b as f32 / band_count as f32) * ext_x - eps_x;
            let bx1 = min_x + ((b + 1) as f32 / band_count as f32) * ext_x + eps_x;
            members.clear();
            for i in 0..curve_count {
                let c = &self.curves[(curve_offset + i) as usize];
                if c.max_bounds[0] >= bx0 && c.min_bounds[0] <= bx1 {
                    members.push(curve_offset + i);
                }
            }
            // Sort descending by max_y so vertical ray-cast early-exits cleanly.
            members.sort_by(|&a, &b_idx| {
                self.curves[b_idx as usize].max_bounds[1]
                    .total_cmp(&self.curves[a as usize].max_bounds[1])
            });
            let idx_off = self.band_indices.len() as u32;
            self.band_indices.extend_from_slice(&members);
            self.bands.push(SlugBand {
                offset: idx_off,
                count: members.len() as u32,
            });
        }

        let header_idx = self.headers.len() as u32;
        self.headers.push(SlugGlyphHeader {
            bounds_min: [min_x, min_y],
            bounds_max: [max_x, max_y],
            h_band_offset,
            h_band_count: band_count,
            v_band_offset,
            v_band_count: band_count,
            curve_offset,
            curve_count,
            fill_rule: match fill_rule {
                FillRule::NonZero => 0,
                FillRule::EvenOdd => 1,
            },
            pad0: 0,
        });
        self.generation = self.generation.wrapping_add(1);
        Some((header_idx, [min_x, min_y], [max_x, max_y]))
    }
}

fn slug_root_code(y0: f32, y1: f32, y2: f32) -> u32 {
    let shift = ((if y0 > 0.0 { 1u32 } else { 0u32 })
        | (if y1 > 0.0 { 2u32 } else { 0u32 })
        | (if y2 > 0.0 { 4u32 } else { 0u32 }))
        * 2;
    (0x2E74u32 >> shift) & 3
}

fn slug_eval_axis_line(p0: [f32; 2], p1: [f32; 2], inv_px: f32) -> f32 {
    let y0 = p0[1];
    let y1 = p1[1];
    if (y0 <= 0.0 && y1 <= 0.0) || (y0 > 0.0 && y1 > 0.0) {
        return 0.0;
    }
    let dy = y1 - y0;
    if dy.abs() < 1.0e-7 {
        return 0.0;
    }
    let t = -y0 / dy;
    let x = p0[0] + (p1[0] - p0[0]) * t;
    let cov = (x * inv_px + 0.5).clamp(0.0, 1.0);
    if y0 <= 0.0 && y1 > 0.0 { cov } else { -cov }
}

fn slug_eval_axis_quad(p0: [f32; 2], p1: [f32; 2], p2: [f32; 2], inv_px: f32) -> f32 {
    let code = slug_root_code(p0[1], p1[1], p2[1]);
    if code == 0 {
        return 0.0;
    }
    let a = p0[1] - 2.0 * p1[1] + p2[1];
    let b = p0[1] - p1[1];
    let c = p0[1];
    let (t1, t2) = if a.abs() < 1.0e-6 {
        let t = if b.abs() < 1.0e-7 { 0.0 } else { 0.5 * c / b };
        (t, t)
    } else {
        let d = (b * b - a * c).max(0.0).sqrt();
        ((b - d) / a, (b + d) / a)
    };

    let mut contrib = 0.0f32;
    if (code & 1) != 0 {
        let omt = 1.0 - t1;
        let x = omt * omt * p0[0] + 2.0 * omt * t1 * p1[0] + t1 * t1 * p2[0];
        contrib += (x * inv_px + 0.5).clamp(0.0, 1.0);
    }
    if (code & 2) != 0 {
        let omt = 1.0 - t2;
        let x = omt * omt * p0[0] + 2.0 * omt * t2 * p1[0] + t2 * t2 * p2[0];
        contrib -= (x * inv_px + 0.5).clamp(0.0, 1.0);
    }
    contrib
}

fn slug_eval_axis_cubic(
    p0: [f32; 2],
    p1: [f32; 2],
    p2: [f32; 2],
    p3: [f32; 2],
    inv_px: f32,
) -> f32 {
    let y0 = p0[1];
    let y3 = p3[1];
    if (y0 <= 0.0 && y3 <= 0.0) || (y0 > 0.0 && y3 > 0.0) {
        return 0.0;
    }
    let up = y0 <= 0.0 && y3 > 0.0;
    let mut lo = 0.0f32;
    let mut hi = 1.0f32;
    for _ in 0..14 {
        let mid = 0.5 * (lo + hi);
        let omt = 1.0 - mid;
        let ym = omt * omt * omt * y0
            + 3.0 * omt * omt * mid * p1[1]
            + 3.0 * omt * mid * mid * p2[1]
            + mid * mid * mid * y3;
        if (up && ym <= 0.0) || (!up && ym > 0.0) {
            lo = mid;
        } else {
            hi = mid;
        }
    }
    let t = 0.5 * (lo + hi);
    let omt = 1.0 - t;
    let x = omt * omt * omt * p0[0]
        + 3.0 * omt * omt * t * p1[0]
        + 3.0 * omt * t * t * p2[0]
        + t * t * t * p3[0];
    let cov = (x * inv_px + 0.5).clamp(0.0, 1.0);
    if up { cov } else { -cov }
}

fn slug_eval_coverage(
    cache: &SlugGlyphCache,
    hdr: &SlugGlyphHeader,
    em: [f32; 2],
    em_per_px: [f32; 2],
    sample_mode: u32,
) -> f32 {
    let inv_px_x = if sample_mode == SlugGlyphSampleMode::Aliased as u32 {
        1.0e6
    } else {
        1.0 / em_per_px[0].max(1.0e-5)
    };
    let inv_px_y = if sample_mode == SlugGlyphSampleMode::Aliased as u32 {
        1.0e6
    } else {
        1.0 / em_per_px[1].max(1.0e-5)
    };

    let ext_x = (hdr.bounds_max[0] - hdr.bounds_min[0]).max(1.0e-5);
    let ext_y = (hdr.bounds_max[1] - hdr.bounds_min[1]).max(1.0e-5);
    let hb_idx = (((em[1] - hdr.bounds_min[1]) / ext_y) * hdr.h_band_count as f32)
        .floor()
        .clamp(0.0, (hdr.h_band_count - 1) as f32) as u32;
    let vb_idx = (((em[0] - hdr.bounds_min[0]) / ext_x) * hdr.v_band_count as f32)
        .floor()
        .clamp(0.0, (hdr.v_band_count - 1) as f32) as u32;

    let hband = cache.bands[(hdr.h_band_offset + hb_idx) as usize];
    let vband = cache.bands[(hdr.v_band_offset + vb_idx) as usize];

    let mut xcov = 0.0f32;
    let mut xwgt = 0.0f32;
    let half_px_x = 0.5 * em_per_px[0];
    for i in 0..hband.count {
        let c = &cache.curves[cache.band_indices[(hband.offset + i) as usize] as usize];
        if c.max_bounds[0] < em[0] - half_px_x {
            break;
        }
        let s0 = [c.p0[0] - em[0], c.p0[1] - em[1]];
        let s1 = [c.p1[0] - em[0], c.p1[1] - em[1]];
        let s2 = [c.p2[0] - em[0], c.p2[1] - em[1]];
        let s3 = [c.p3[0] - em[0], c.p3[1] - em[1]];
        let contrib = match c.curve_kind {
            SLUG_CURVE_LINE => slug_eval_axis_line(s0, s1, inv_px_x),
            SLUG_CURVE_QUAD => slug_eval_axis_quad(s0, s1, s2, inv_px_x),
            _ => slug_eval_axis_cubic(s0, s1, s2, s3, inv_px_x),
        };
        xcov += contrib;
        xwgt = xwgt.max(contrib.abs());
    }

    let mut ycov = 0.0f32;
    let mut ywgt = 0.0f32;
    let half_px_y = 0.5 * em_per_px[1];
    for i in 0..vband.count {
        let c = &cache.curves[cache.band_indices[(vband.offset + i) as usize] as usize];
        if c.max_bounds[1] < em[1] - half_px_y {
            break;
        }
        // Swap (x, y) to evaluate vertical ray along +Y
        let s0 = [c.p0[1] - em[1], c.p0[0] - em[0]];
        let s1 = [c.p1[1] - em[1], c.p1[0] - em[0]];
        let s2 = [c.p2[1] - em[1], c.p2[0] - em[0]];
        let s3 = [c.p3[1] - em[1], c.p3[0] - em[0]];
        let contrib = match c.curve_kind {
            SLUG_CURVE_LINE => -slug_eval_axis_line(s0, s1, inv_px_y),
            SLUG_CURVE_QUAD => -slug_eval_axis_quad(s0, s1, s2, inv_px_y),
            _ => -slug_eval_axis_cubic(s0, s1, s2, s3, inv_px_y),
        };
        ycov += contrib;
        ywgt = ywgt.max(contrib.abs());
    }

    let apply_rule = |w: f32| {
        if hdr.fill_rule == 1 {
            let a = w.abs();
            let m = a - 2.0 * (a * 0.5).floor();
            (1.0 - (1.0 - m).abs()).clamp(0.0, 1.0)
        } else {
            w.abs().clamp(0.0, 1.0)
        }
    };
    let cx = apply_rule(xcov);
    let cy = apply_rule(ycov);
    let w_sum = xwgt + ywgt;
    let cov = if w_sum > 1.0e-5 {
        (cx * xwgt + cy * ywgt) / w_sum
    } else {
        0.5 * (cx + cy)
    };
    if sample_mode == SlugGlyphSampleMode::Aliased as u32 {
        if cov >= 0.5 { 1.0 } else { 0.0 }
    } else {
        cov.clamp(0.0, 1.0)
    }
}

fn unproject_em(inv_h: &[[f32; 4]; 4], nx: f32, ny: f32) -> Option<[f32; 2]> {
    let x = nx * inv_h[0][0] + ny * inv_h[1][0] + inv_h[3][0];
    let y = nx * inv_h[0][1] + ny * inv_h[1][1] + inv_h[3][1];
    let w = nx * inv_h[0][3] + ny * inv_h[1][3] + inv_h[3][3];
    if w.abs() < 1.0e-7 {
        None
    } else {
        Some([x / w, y / w])
    }
}

/// Scalar CPU reference evaluator for Slug curve glyphs.
pub fn render_slug_glyphs_scalar(
    cache: &SlugGlyphCache,
    instances: &[SlugGlyphInstance],
    view_projection: &[[f32; 4]; 4],
    width: u32,
    height: u32,
    clear_color: u32,
    rgba_pixels: &mut [u32],
) {
    let pixel_count = (width as usize) * (height as usize);
    rgba_pixels[..pixel_count].fill(clear_color);
    if instances.is_empty() || width == 0 || height == 0 {
        return;
    }

    let inv_w = 2.0 / width as f32;
    let inv_h = 2.0 / height as f32;

    for inst in instances {
        let mvp = mat4_mul(&inst.transform, view_projection);
        let inv_hom = compute_planar_inverse_homography(&mvp);
        let hdr = &cache.headers[inst.glyph_index as usize];

        for py in 0..height {
            let cy = py as f32 + 0.5;
            if inst.clip_enabled != 0 && (cy < inst.clip_rect[1] || cy > inst.clip_rect[3]) {
                continue;
            }
            let ny = 1.0 - cy * inv_h;
            let ny_dy = 1.0 - (cy + 1.0) * inv_h;
            for px in 0..width {
                let cx = px as f32 + 0.5;
                if inst.clip_enabled != 0 && (cx < inst.clip_rect[0] || cx > inst.clip_rect[2]) {
                    continue;
                }
                let nx = cx * inv_w - 1.0;
                let nx_dx = (cx + 1.0) * inv_w - 1.0;
                let Some(em) = unproject_em(&inv_hom, nx, ny) else {
                    continue;
                };
                let Some(em_dx) = unproject_em(&inv_hom, nx_dx, ny) else {
                    continue;
                };
                let Some(em_dy) = unproject_em(&inv_hom, nx, ny_dy) else {
                    continue;
                };
                let dx_x = (em_dx[0] - em[0]).abs();
                let dy_x = (em_dy[0] - em[0]).abs();
                let dx_y = (em_dx[1] - em[1]).abs();
                let dy_y = (em_dy[1] - em[1]).abs();
                let em_per_px = [
                    (dx_x * dx_x + dy_x * dy_x).sqrt().max(1.0e-5),
                    (dx_y * dx_y + dy_y * dy_y).sqrt().max(1.0e-5),
                ];

                if em[0] < hdr.bounds_min[0] - em_per_px[0]
                    || em[0] > hdr.bounds_max[0] + em_per_px[0]
                    || em[1] < hdr.bounds_min[1] - em_per_px[1]
                    || em[1] > hdr.bounds_max[1] + em_per_px[1]
                {
                    continue;
                }

                let cov = slug_eval_coverage(cache, hdr, em, em_per_px, inst.sample_mode);
                if cov <= 1.0e-4 {
                    continue;
                }
                let src_a = inst.color[3] * cov;
                let inv_a = 1.0 - src_a;
                let idx = (py * width + px) as usize;
                let dw = rgba_pixels[idx];
                let dr = (dw & 255) as f32 / 255.0;
                let dg = ((dw >> 8) & 255) as f32 / 255.0;
                let db = ((dw >> 16) & 255) as f32 / 255.0;
                let da = ((dw >> 24) & 255) as f32 / 255.0;
                let rr =
                    ((inst.color[0] * src_a + dr * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                let rg =
                    ((inst.color[1] * src_a + dg * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                let rb =
                    ((inst.color[2] * src_a + db * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                let ra = ((src_a + da * inv_a).clamp(0.0, 1.0) * 255.0).round() as u32;
                rgba_pixels[idx] = rr | (rg << 8) | (rb << 16) | (ra << 24);
            }
        }
    }
}

/// Portable `wide::f32x4` SIMD CPU evaluator for Slug curve glyphs.
pub fn render_slug_glyphs_simd(
    cache: &SlugGlyphCache,
    instances: &[SlugGlyphInstance],
    view_projection: &[[f32; 4]; 4],
    width: u32,
    height: u32,
    clear_color: u32,
    rgba_pixels: &mut [u32],
) {
    let pixel_count = (width as usize) * (height as usize);
    rgba_pixels[..pixel_count].fill(clear_color);
    if instances.is_empty() || width == 0 || height == 0 {
        return;
    }

    let inv_w = 2.0 / width as f32;
    let inv_h = 2.0 / height as f32;
    let v_zero = f32x4::ZERO;
    let v_one = f32x4::ONE;
    let v_255 = f32x4::splat(255.0);
    let v_inv255 = f32x4::splat(1.0 / 255.0);
    let lane_offs = f32x4::from([0.5, 1.5, 2.5, 3.5]);

    for inst in instances {
        let mvp = mat4_mul(&inst.transform, view_projection);
        let inv_hom = compute_planar_inverse_homography(&mvp);
        let hdr = &cache.headers[inst.glyph_index as usize];

        let h00 = f32x4::splat(inv_hom[0][0]);
        let h10 = f32x4::splat(inv_hom[1][0]);
        let h30 = f32x4::splat(inv_hom[3][0]);
        let h01 = f32x4::splat(inv_hom[0][1]);
        let h11 = f32x4::splat(inv_hom[1][1]);
        let h31 = f32x4::splat(inv_hom[3][1]);
        let h03 = f32x4::splat(inv_hom[0][3]);
        let h13 = f32x4::splat(inv_hom[1][3]);
        let h33 = f32x4::splat(inv_hom[3][3]);

        for py in 0..height {
            let cy = py as f32 + 0.5;
            if inst.clip_enabled != 0 && (cy < inst.clip_rect[1] || cy > inst.clip_rect[3]) {
                continue;
            }
            let ny = f32x4::splat(1.0 - cy * inv_h);
            let ny_dy = f32x4::splat(1.0 - (cy + 1.0) * inv_h);

            let mut px = 0u32;
            while px < width {
                let lanes = (width - px).min(4);
                let cx = f32x4::splat(px as f32) + lane_offs;
                let nx = cx * f32x4::splat(inv_w) - v_one;
                let nx_dx = (cx + v_one) * f32x4::splat(inv_w) - v_one;

                let w = nx * h03 + ny * h13 + h33;
                let ex = (nx * h00 + ny * h10 + h30) / w;
                let ey = (nx * h01 + ny * h11 + h31) / w;

                let w_dx = nx_dx * h03 + ny * h13 + h33;
                let ex_dx = (nx_dx * h00 + ny * h10 + h30) / w_dx;
                let ey_dx = (nx_dx * h01 + ny * h11 + h31) / w_dx;

                let w_dy = nx * h03 + ny_dy * h13 + h33;
                let ex_dy = (nx * h00 + ny_dy * h10 + h30) / w_dy;
                let ey_dy = (nx * h01 + ny_dy * h11 + h31) / w_dy;

                let dxx = ex_dx - ex;
                let dyx = ex_dy - ex;
                let dxy = ey_dx - ey;
                let dyy = ey_dy - ey;
                let em_px_x = (dxx * dxx + dyx * dyx)
                    .sqrt()
                    .max(f32x4::splat(1.0e-5))
                    .to_array();
                let em_px_y = (dxy * dxy + dyy * dyy)
                    .sqrt()
                    .max(f32x4::splat(1.0e-5))
                    .to_array();
                let ex_a = ex.to_array();
                let ey_a = ey.to_array();
                let w_a = w.to_array();

                for l in 0..lanes as usize {
                    if w_a[l].abs() < 1.0e-7 {
                        continue;
                    }
                    let cpx = px + l as u32;
                    let fx = cpx as f32 + 0.5;
                    if inst.clip_enabled != 0 && (fx < inst.clip_rect[0] || fx > inst.clip_rect[2])
                    {
                        continue;
                    }
                    let em = [ex_a[l], ey_a[l]];
                    let em_per_px = [em_px_x[l], em_px_y[l]];
                    if em[0] < hdr.bounds_min[0] - em_per_px[0]
                        || em[0] > hdr.bounds_max[0] + em_per_px[0]
                        || em[1] < hdr.bounds_min[1] - em_per_px[1]
                        || em[1] > hdr.bounds_max[1] + em_per_px[1]
                    {
                        continue;
                    }
                    let cov = slug_eval_coverage(cache, hdr, em, em_per_px, inst.sample_mode);
                    if cov <= 1.0e-4 {
                        continue;
                    }
                    let src_a = inst.color[3] * cov;
                    let src_vec = f32x4::from([
                        inst.color[0] * src_a,
                        inst.color[1] * src_a,
                        inst.color[2] * src_a,
                        src_a,
                    ]);
                    let inv_vec = f32x4::splat(1.0 - src_a);
                    let idx = (py * width + cpx) as usize;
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
                px += 4;
            }
        }
    }
}

/// GPU-driven Slug curve glyph rendering engine executing canonical `SlugGlyph.wgsl` via `wgpu`.
#[cfg(feature = "gpu")]
pub struct SlugGlyphGpuEngine {
    device: wgpu::Device,
    queue: wgpu::Queue,
    execution_path: SlugExecutionPath,
    shader_module: wgpu::ShaderModule,
    compute_pipeline: wgpu::ComputePipeline,
    cache: SlugGlyphCache,
    instances: Vec<SlugGlyphInstance>,
    headers_buf: Option<wgpu::Buffer>,
    bands_buf: Option<wgpu::Buffer>,
    band_indices_buf: Option<wgpu::Buffer>,
    curves_buf: Option<wgpu::Buffer>,
    uploaded_generation: u32,
    last_frame_uploaded_cache_bytes: u64,
    total_uploaded_cache_bytes: u64,
}

#[cfg(feature = "gpu")]
impl SlugGlyphGpuEngine {
    /// Construct a new Slug glyph GPU engine honoring `preference` fail-closed.
    pub fn new(
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        preference: ExecutionPreference,
    ) -> Result<Self, Error> {
        let limits = device.limits();
        let compute_supported = limits.max_compute_workgroup_size_x >= 64
            && limits.max_storage_buffers_per_shader_stage >= 6;
        let execution_path = resolve_slug_execution(preference, compute_supported)?;

        let shader_module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU SlugGlyph"),
            source: wgpu::ShaderSource::Wgsl(crate::shaders::SLUG_GLYPH.into()),
        });
        let compute_pipeline = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("cs_slug_glyph"),
            layout: None,
            module: &shader_module,
            entry_point: Some("cs_slug_glyph"),
            compilation_options: Default::default(),
            cache: None,
        });

        Ok(Self {
            device: device.clone(),
            queue: queue.clone(),
            execution_path,
            shader_module,
            compute_pipeline,
            cache: SlugGlyphCache::new(),
            instances: Vec::new(),
            headers_buf: None,
            bands_buf: None,
            band_indices_buf: None,
            curves_buf: None,
            uploaded_generation: u32::MAX,
            last_frame_uploaded_cache_bytes: 0,
            total_uploaded_cache_bytes: 0,
        })
    }

    /// Resolved execution path.
    pub fn execution_path(&self) -> SlugExecutionPath {
        self.execution_path
    }

    /// Mutable access to the resolution-independent curve/band cache.
    pub fn cache_mut(&mut self) -> &mut SlugGlyphCache {
        &mut self.cache
    }

    /// Read-only access to the resolution-independent curve/band cache.
    pub fn cache(&self) -> &SlugGlyphCache {
        &self.cache
    }

    /// Bytes uploaded to GPU curve/band cache buffers during the most recent frame
    /// (zero during pinch-zoom, panning, or 3D camera motion after warmup).
    pub fn last_frame_uploaded_cache_bytes(&self) -> u64 {
        self.last_frame_uploaded_cache_bytes
    }

    /// Cumulative bytes uploaded to GPU curve/band cache buffers.
    pub fn total_uploaded_cache_bytes(&self) -> u64 {
        self.total_uploaded_cache_bytes
    }

    /// Reset per-frame instance list while retaining all cached glyph curves on the GPU.
    pub fn begin_frame(&mut self) {
        self.instances.clear();
        self.last_frame_uploaded_cache_bytes = 0;
    }

    /// Queue one glyph from a [`ManagedFont`] with an arbitrary 2D or 3D world transform.
    #[allow(clippy::too_many_arguments)]
    pub fn add_managed_font_glyph(
        &mut self,
        font_id: u64,
        font: &ManagedFont,
        glyph_id: u16,
        font_size: f32,
        world_transform: Matrix4,
        color: [f32; 4],
        sample_mode: SlugGlyphSampleMode,
    ) -> Result<Option<usize>, Error> {
        let Some((hdr_idx, min_b, max_b)) = self
            .cache
            .get_or_add_managed_font_glyph(font_id, font, glyph_id)?
        else {
            return Ok(None);
        };
        let em_scale = font_size / f32::from(font.metadata().units_per_em.max(1));
        let em_to_local = [
            [em_scale, 0.0, 0.0, 0.0],
            [0.0, -em_scale, 0.0, 0.0],
            [0.0, 0.0, 1.0, 0.0],
            [0.0, 0.0, 0.0, 1.0],
        ];
        let model = mat4_mul(&em_to_local, &world_transform.0);
        Ok(Some(self.add_cached_instance(
            hdr_idx,
            min_b,
            max_b,
            Matrix4(model),
            color,
            sample_mode,
        )))
    }

    /// Queue a pre-cached glyph header with an explicit model matrix.
    pub fn add_cached_instance(
        &mut self,
        header_index: u32,
        bounds_min: [f32; 2],
        bounds_max: [f32; 2],
        transform: Matrix4,
        color: [f32; 4],
        sample_mode: SlugGlyphSampleMode,
    ) -> usize {
        let idx = self.instances.len();
        self.instances.push(SlugGlyphInstance {
            transform: transform.0,
            inv_transform: Matrix4::IDENTITY.0,
            color,
            bounds_min,
            bounds_max,
            glyph_index: header_index,
            sample_mode: sample_mode as u32,
            flags: 0,
            clip_enabled: 0,
            clip_rect: [0.0; 4],
            extra: [0.0, 1.0, 0.0, 0.0],
        });
        idx
    }

    fn sync_cache_to_gpu(&mut self) {
        if self.uploaded_generation == self.cache.generation() && self.headers_buf.is_some() {
            return;
        }
        let make_buf = |label: &str, bytes: &[u8]| {
            let size = bytes.len().max(16) as u64;
            let buf = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some(label),
                size,
                usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
                mapped_at_creation: false,
            });
            if !bytes.is_empty() {
                self.queue.write_buffer(&buf, 0, bytes);
            }
            (buf, bytes.len() as u64)
        };

        let (hb, hbytes) = make_buf("Slug Headers", bytemuck::cast_slice(self.cache.headers()));
        let (bb, bbytes) = make_buf("Slug Bands", bytemuck::cast_slice(self.cache.bands()));
        let (ib, ibytes) = make_buf(
            "Slug BandIndices",
            bytemuck::cast_slice(self.cache.band_indices()),
        );
        let (cb, cbytes) = make_buf("Slug Curves", bytemuck::cast_slice(self.cache.curves()));
        self.headers_buf = Some(hb);
        self.bands_buf = Some(bb);
        self.band_indices_buf = Some(ib);
        self.curves_buf = Some(cb);
        self.uploaded_generation = self.cache.generation();

        let uploaded = hbytes + bbytes + ibytes + cbytes;
        self.last_frame_uploaded_cache_bytes = uploaded;
        self.total_uploaded_cache_bytes += uploaded;
    }

    /// Render queued glyph instances into a premultiplied RGBA8 `Vec<u32>` honoring the
    /// resolved execution path (`RasterShader` hardware fragment, `NativeCompute`,
    /// `IntrinsicSimdCpu`, or `ScalarCpu`).
    pub fn render_to_rgba(
        &mut self,
        view_projection: Matrix4,
        width: u32,
        height: u32,
        dpi_scale: f32,
        clear_color: u32,
    ) -> Result<Vec<u32>, Error> {
        let pixel_count = (width as usize) * (height as usize);
        let mut rgba = vec![clear_color; pixel_count];

        if self.instances.is_empty() || width == 0 || height == 0 {
            return Ok(rgba);
        }

        for inst in &mut self.instances {
            let mvp = mat4_mul(&inst.transform, &view_projection.0);
            inst.inv_transform = compute_planar_inverse_homography(&mvp);
        }

        if self.execution_path == SlugExecutionPath::ScalarCpu {
            render_slug_glyphs_scalar(
                &self.cache,
                &self.instances,
                &view_projection.0,
                width,
                height,
                clear_color,
                &mut rgba,
            );
            return Ok(rgba);
        }
        if self.execution_path == SlugExecutionPath::IntrinsicSimdCpu {
            render_slug_glyphs_simd(
                &self.cache,
                &self.instances,
                &view_projection.0,
                width,
                height,
                clear_color,
                &mut rgba,
            );
            return Ok(rgba);
        }

        self.sync_cache_to_gpu();

        let uniforms = SlugUniforms {
            view_projection: view_projection.0,
            viewport: [width as f32, height as f32],
            dpi_scale,
            instance_count: self.instances.len() as u32,
            target_width: width,
            target_height: height,
            pad0: 0,
            pad1: 0,
        };
        let uniforms_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("Slug Uniforms"),
            size: size_of::<SlugUniforms>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        self.queue
            .write_buffer(&uniforms_buf, 0, bytemuck::bytes_of(&uniforms));

        let inst_bytes = bytemuck::cast_slice(&self.instances);
        let instances_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("Slug Instances"),
            size: inst_bytes.len().max(16) as u64,
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: false,
        });
        self.queue.write_buffer(&instances_buf, 0, inst_bytes);

        let hb = self.headers_buf.as_ref().unwrap();
        let bb = self.bands_buf.as_ref().unwrap();
        let ib = self.band_indices_buf.as_ref().unwrap();
        let cb = self.curves_buf.as_ref().unwrap();

        if self.execution_path == SlugExecutionPath::NativeCompute {
            let pixels_buf = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("Slug Compute Pixels"),
                size: (pixel_count * 4).max(256) as u64,
                usage: wgpu::BufferUsages::STORAGE
                    | wgpu::BufferUsages::COPY_DST
                    | wgpu::BufferUsages::COPY_SRC,
                mapped_at_creation: false,
            });
            self.queue
                .write_buffer(&pixels_buf, 0, bytemuck::cast_slice(&rgba));

            let bg = self.device.create_bind_group(&wgpu::BindGroupDescriptor {
                label: Some("Slug Compute BG"),
                layout: &self.compute_pipeline.get_bind_group_layout(0),
                entries: &[
                    wgpu::BindGroupEntry {
                        binding: 0,
                        resource: uniforms_buf.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 1,
                        resource: hb.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 2,
                        resource: bb.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 3,
                        resource: ib.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 4,
                        resource: cb.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 5,
                        resource: instances_buf.as_entire_binding(),
                    },
                    wgpu::BindGroupEntry {
                        binding: 6,
                        resource: pixels_buf.as_entire_binding(),
                    },
                ],
            });

            let readback = self.device.create_buffer(&wgpu::BufferDescriptor {
                label: Some("Slug Compute Readback"),
                size: (pixel_count * 4) as u64,
                usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
                mapped_at_creation: false,
            });
            let mut encoder = self.device.create_command_encoder(&Default::default());
            {
                let mut pass = encoder.begin_compute_pass(&Default::default());
                pass.set_pipeline(&self.compute_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.dispatch_workgroups(width.div_ceil(8), height.div_ceil(8), 1);
            }
            encoder.copy_buffer_to_buffer(&pixels_buf, 0, &readback, 0, (pixel_count * 4) as u64);
            self.queue.submit([encoder.finish()]);

            let (tx, rx) = std::sync::mpsc::channel();
            readback.slice(..).map_async(wgpu::MapMode::Read, move |r| {
                let _ = tx.send(r);
            });
            let _ = self.device.poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: Some(std::time::Duration::from_secs(20)),
            });
            let _ = rx.recv_timeout(std::time::Duration::from_secs(20));
            let mapped = readback.slice(..).get_mapped_range().unwrap();
            rgba.copy_from_slice(bytemuck::cast_slice(&mapped));
            drop(mapped);
            readback.unmap();
            return Ok(rgba);
        }

        // RasterShader hardware fragment pass (direct 3D perspective + dpdx/dpdy Jacobian AA)
        let format = wgpu::TextureFormat::Rgba8Unorm;
        let pipeline = self
            .device
            .create_render_pipeline(&wgpu::RenderPipelineDescriptor {
                label: Some("ProGPU SlugGlyph Render"),
                layout: None,
                vertex: wgpu::VertexState {
                    module: &self.shader_module,
                    entry_point: Some("vs_slug_glyph"),
                    compilation_options: Default::default(),
                    buffers: &[],
                },
                primitive: wgpu::PrimitiveState::default(),
                depth_stencil: None,
                multisample: wgpu::MultisampleState::default(),
                fragment: Some(wgpu::FragmentState {
                    module: &self.shader_module,
                    entry_point: Some("fs_slug_glyph"),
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
            label: Some("Slug Render BG"),
            layout: &pipeline.get_bind_group_layout(0),
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: uniforms_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: hb.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: bb.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: ib.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 4,
                    resource: cb.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 5,
                    resource: instances_buf.as_entire_binding(),
                },
            ],
        });

        let target = self.device.create_texture(&wgpu::TextureDescriptor {
            label: Some("Slug Render Target"),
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
        let cr = f64::from(clear_color & 255) / 255.0;
        let cg = f64::from((clear_color >> 8) & 255) / 255.0;
        let cb_c = f64::from((clear_color >> 16) & 255) / 255.0;
        let ca = f64::from((clear_color >> 24) & 255) / 255.0;

        let row_bytes = width * 4;
        let pitch = row_bytes.div_ceil(256) * 256;
        let staging = self.device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("Slug Readback"),
            size: u64::from(pitch) * u64::from(height),
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });

        let mut encoder = self.device.create_command_encoder(&Default::default());
        {
            let mut rpass = encoder.begin_render_pass(&wgpu::RenderPassDescriptor {
                label: Some("Slug Render Pass"),
                color_attachments: &[Some(wgpu::RenderPassColorAttachment {
                    view: &view,
                    depth_slice: None,
                    resolve_target: None,
                    ops: wgpu::Operations {
                        load: wgpu::LoadOp::Clear(wgpu::Color {
                            r: cr,
                            g: cg,
                            b: cb_c,
                            a: ca,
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
            rpass.draw(0..6, 0..self.instances.len() as u32);
        }
        encoder.copy_texture_to_buffer(
            target.as_image_copy(),
            wgpu::TexelCopyBufferInfo {
                buffer: &staging,
                layout: wgpu::TexelCopyBufferLayout {
                    offset: 0,
                    bytes_per_row: Some(pitch),
                    rows_per_image: Some(height),
                },
            },
            target.size(),
        );
        self.queue.submit([encoder.finish()]);

        let (tx, rx) = std::sync::mpsc::channel();
        staging.slice(..).map_async(wgpu::MapMode::Read, move |r| {
            let _ = tx.send(r);
        });
        let _ = self.device.poll(wgpu::PollType::Wait {
            submission_index: None,
            timeout: Some(std::time::Duration::from_secs(20)),
        });
        let _ = rx.recv_timeout(std::time::Duration::from_secs(20));
        let mapped = staging.slice(..).get_mapped_range().unwrap();
        let w_usize = width as usize;
        for (y, row) in mapped.chunks_exact(pitch as usize).enumerate() {
            let src: &[u32] = bytemuck::cast_slice(&row[..row_bytes as usize]);
            rgba[y * w_usize..(y + 1) * w_usize].copy_from_slice(src);
        }
        drop(mapped);
        staging.unmap();
        Ok(rgba)
    }
}
