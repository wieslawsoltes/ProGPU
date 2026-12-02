//! Original 128-byte typed input geometry, separate from broad-phase bounds.
use super::*;
use bytemuck::{Pod, Zeroable};
/// Exact geometric test selected by an original hit record.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum HitPrimitiveKind {
    /// Test only the admitted local bounding rectangle.
    Bounds = 0,
    /// Test rectangular or rounded rectangular fill.
    RectangleFill = 1,
    /// Test rectangular or rounded rectangular stroke.
    RectangleStroke = 2,
    /// Test ellipse fill.
    EllipseFill = 3,
    /// Test ellipse stroke.
    EllipseStroke = 4,
    /// Test line stroke with its selected endpoint caps.
    LineStroke = 5,
    /// Test winding against the original fill path segments.
    PathFill = 6,
    /// Test the original stroked path segments.
    PathStroke = 7,
}
/// Exact original primitive wire. Geometry data and clip segments remain
/// independent of the clipped broad-phase envelope.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Pod, Zeroable)]
pub struct HitPrimitive {
    /// Minimum world coordinate of the broad-phase envelope.
    pub bounds_min: [f32; 2],
    /// Maximum world coordinate of the broad-phase envelope.
    pub bounds_max: [f32; 2],
    /// First local geometry data vector selected by the primitive kind.
    pub data0: [f32; 4],
    /// Second local geometry data vector selected by the primitive kind.
    pub data1: [f32; 4],
    /// Third local geometry data vector selected by the primitive kind.
    pub data2: [f32; 4],
    /// World-to-local horizontal transform coefficients with translation.
    pub inverse_transform0: [f32; 4],
    /// World-to-local vertical transform coefficients with translation.
    pub inverse_transform1: [f32; 4],
    /// Original geometric test kind.
    pub kind: u32,
    /// Visibility and query participation bits.
    pub flags: u32,
    /// Application hit owner ID.
    pub id: i32,
    /// Original z order used to rank hits.
    pub z_index: f32,
    /// Offset of the original clip's first path segment.
    pub clip_start_segment: u32,
    /// Number of original path segments in this clip.
    pub clip_segment_count: u32,
    /// Original clip geometry fill rule.
    pub clip_fill_rule: u32,
    /// Flags selecting additional path clipping.
    pub clip_flags: u32,
}
impl HitPrimitive {
    /// Primitive is visible.
    pub const VISIBLE: u32 = 1;
    /// Primitive participates in hit testing.
    pub const HIT_TEST_VISIBLE: u32 = 2;
    /// Primitive participates only in point queries.
    pub const POINT_ONLY: u32 = 4;
    /// Primitive participates only in region queries.
    pub const REGION_ONLY: u32 = 8;
    /// Replace this primitive's visibility and query flags after admission.
    pub fn with_flags(mut self, flags: u32) -> Result<Self> {
        if flags & !15 != 0 || flags & 12 == 12 {
            return Err(ArchiveError::InvalidData);
        }
        self.flags = flags;
        Ok(self)
    }
    /// Set the broad-phase world envelope independently of the precise geometry.
    pub fn with_world_bounds(mut self, min: [f32; 2], max: [f32; 2]) -> Self {
        self.bounds_min = min;
        self.bounds_max = max;
        self
    }
    /// Attach an exact clip segment range and original fill rule.
    pub fn with_clip(mut self, start: u32, count: u32, rule: FillRule) -> Self {
        self.clip_start_segment = start;
        self.clip_segment_count = count;
        self.clip_fill_rule = rule as u32;
        self.clip_flags = u32::from(count > 0);
        self
    }
    #[expect(
        clippy::too_many_arguments,
        reason = "the original packed hit record keeps geometry vectors and placement as independent input fields"
    )]
    fn create(
        kind: HitPrimitiveKind,
        id: i32,
        bounds: [f32; 4],
        data0: [f32; 4],
        data1: [f32; 4],
        data2: [f32; 4],
        transform: Matrix4,
        z: f32,
    ) -> Self {
        let bounds = transform_bounds(bounds, transform);
        let inverse = inverse(transform).0;
        Self {
            bounds_min: [bounds[0], bounds[1]],
            bounds_max: [bounds[2], bounds[3]],
            data0,
            data1,
            data2,
            inverse_transform0: [inverse[0][0], inverse[1][0], inverse[3][0], 0.0],
            inverse_transform1: [inverse[0][1], inverse[1][1], inverse[3][1], 0.0],
            kind: kind as u32,
            flags: 3,
            id,
            z_index: z,
            clip_fill_rule: FillRule::Nonzero as u32,
            ..Default::default()
        }
    }
    /// Create a bounds-only primitive in the supplied world transform.
    pub fn bounds(id: i32, b: [f32; 4], transform: Matrix4, z: f32) -> Self {
        Self::create(
            HitPrimitiveKind::Bounds,
            id,
            b,
            b,
            [0.0; 4],
            [0.0; 4],
            transform,
            z,
        )
    }
    /// Create a fill primitive with independent horizontal and vertical corner radii.
    pub fn rectangle_fill(
        id: i32,
        b: [f32; 4],
        radius: [f32; 2],
        transform: Matrix4,
        z: f32,
    ) -> Self {
        Self::create(
            HitPrimitiveKind::RectangleFill,
            id,
            b,
            b,
            [radius[0], radius[1], 0.0, 0.0],
            [0.0; 4],
            transform,
            z,
        )
    }
    /// Create a rounded rectangular stroke primitive with original width and tolerance.
    pub fn rectangle_stroke(
        id: i32,
        b: [f32; 4],
        radius: [f32; 2],
        width: f32,
        tolerance: f32,
        transform: Matrix4,
        z: f32,
    ) -> Self {
        Self::create(
            HitPrimitiveKind::RectangleStroke,
            id,
            padded(b, padding(width, tolerance)),
            b,
            [radius[0], radius[1], width, tolerance],
            [0.0; 4],
            transform,
            z,
        )
    }
    /// Create an ellipse fill from its local enclosing edges.
    pub fn ellipse_fill(id: i32, b: [f32; 4], transform: Matrix4, z: f32) -> Self {
        Self::create(
            HitPrimitiveKind::EllipseFill,
            id,
            b,
            b,
            [0.0; 4],
            ellipse_data(b),
            transform,
            z,
        )
    }
    /// Create an ellipse stroke from its local enclosing edges, width, and tolerance.
    pub fn ellipse_stroke(
        id: i32,
        b: [f32; 4],
        width: f32,
        tolerance: f32,
        transform: Matrix4,
        z: f32,
    ) -> Self {
        Self::create(
            HitPrimitiveKind::EllipseStroke,
            id,
            padded(b, padding(width, tolerance)),
            b,
            [width, tolerance, 0.0, 0.0],
            ellipse_data(b),
            transform,
            z,
        )
    }
    /// Create a directed line stroke primitive with original endpoint cap choices.
    #[expect(
        clippy::too_many_arguments,
        reason = "preserve the public directed line construction API"
    )]
    pub fn line_stroke(
        id: i32,
        a: [f32; 2],
        b: [f32; 2],
        width: f32,
        caps: [PenLineCap; 2],
        tolerance: f32,
        transform: Matrix4,
        z: f32,
    ) -> Self {
        let mut pad = padding(width, tolerance);
        if caps.contains(&PenLineCap::Square) {
            pad *= 2.0f32.sqrt();
        }
        let delta = sub(b, a);
        let length = length(delta);
        let direction = if length.is_finite() && length > 0.0001 {
            [delta[0] / length, delta[1] / length]
        } else {
            [0.0; 2]
        };
        Self::create(
            HitPrimitiveKind::LineStroke,
            id,
            padded(
                [
                    a[0].min(b[0]),
                    a[1].min(b[1]),
                    a[0].max(b[0]),
                    a[1].max(b[1]),
                ],
                pad,
            ),
            [a[0], a[1], b[0], b[1]],
            [
                width,
                tolerance,
                caps[0] as u32 as f32,
                caps[1] as u32 as f32,
            ],
            [
                direction[0],
                direction[1],
                if length.is_finite() { length } else { 0.0 },
                0.0,
            ],
            transform,
            z,
        )
    }
    /// Create a fill primitive that references the original exact path segment range.
    pub fn path_fill(
        id: i32,
        b: [f32; 4],
        start: u32,
        count: u32,
        rule: FillRule,
        transform: Matrix4,
        z: f32,
    ) -> Self {
        Self::create(
            HitPrimitiveKind::PathFill,
            id,
            b,
            b,
            [start as f32, count as f32, rule as u32 as f32, 0.0],
            [0.0; 4],
            transform,
            z,
        )
    }
    /// Create a stroke primitive referencing the original path, width, and caps.
    #[expect(
        clippy::too_many_arguments,
        reason = "preserve the public original path segment range and stroke construction API"
    )]
    pub fn path_stroke(
        id: i32,
        b: [f32; 4],
        start: u32,
        count: u32,
        width: f32,
        tolerance: f32,
        caps: [PenLineCap; 2],
        transform: Matrix4,
        z: f32,
    ) -> Self {
        Self::create(
            HitPrimitiveKind::PathStroke,
            id,
            padded(b, padding(width, tolerance)),
            b,
            [start as f32, count as f32, width, tolerance],
            [caps[0] as u32 as f32, caps[1] as u32 as f32, 0.0, 0.0],
            transform,
            z,
        )
    }
}
fn padding(width: f32, tolerance: f32) -> f32 {
    (width.abs() * 0.5 + tolerance.max(0.0)).max(0.0)
}
fn padded(b: [f32; 4], p: f32) -> [f32; 4] {
    [b[0] - p, b[1] - p, b[2] + p, b[3] + p]
}
fn ellipse_data(b: [f32; 4]) -> [f32; 4] {
    let radii = [(b[2] - b[0]) * 0.5, (b[3] - b[1]) * 0.5];
    let inverse = radii.map(|r| {
        if r.is_finite() && r.abs() > 0.0001 {
            1.0 / r
        } else {
            0.0
        }
    });
    [
        (b[0] + b[2]) * 0.5,
        (b[1] + b[3]) * 0.5,
        inverse[0],
        inverse[1],
    ]
}
const _: () = assert!(size_of::<HitPrimitive>() == 128);

// Complete row-vector inverse, preserving the original singular-to-Identity
// fallback. Unlike filter admission this primitive constructor does not turn a
// nonfinite determinant into a valid identity-frame input witness.
fn inverse(matrix: Matrix4) -> Matrix4 {
    let m = matrix.0;
    let mut cofactors = [[0.0f32; 4]; 4];
    for (row, out) in cofactors.iter_mut().enumerate() {
        for (column, cofactor) in out.iter_mut().enumerate() {
            let mut v = [0.0; 9];
            let mut index = 0;
            for (r, values) in m.iter().enumerate() {
                if r == row {
                    continue;
                }
                for (c, &value) in values.iter().enumerate() {
                    if c != column {
                        v[index] = value;
                        index += 1;
                    }
                }
            }
            let value = v[0] * (v[4] * v[8] - v[5] * v[7]) - v[1] * (v[3] * v[8] - v[5] * v[6])
                + v[2] * (v[3] * v[7] - v[4] * v[6]);
            *cofactor = if (row + column) % 2 == 0 {
                value
            } else {
                -value
            };
        }
    }
    let determinant = m[0][0] * cofactors[0][0]
        + m[0][1] * cofactors[0][1]
        + m[0][2] * cofactors[0][2]
        + m[0][3] * cofactors[0][3];
    if determinant.abs() < f32::from_bits(1) {
        return Matrix4::IDENTITY;
    }
    let reciprocal = 1.0 / determinant;
    Matrix4(std::array::from_fn(|r| {
        std::array::from_fn(|c| cofactors[c][r] * reciprocal)
    }))
}
