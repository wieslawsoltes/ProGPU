use super::*;
/// Original direct rectangle, retaining straight finite color without clamping.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectRect {
    /// Original logical rectangle X origin.
    pub x: f32,
    /// Original logical rectangle Y origin.
    pub y: f32,
    /// Original logical rectangle width.
    pub width: f32,
    /// Original logical rectangle height.
    pub height: f32,
    /// Original straight rectangle color.
    pub color: wire::Color,
}
/// Packed original cap/join flags and one-based dash-style reference.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectPolyline {
    /// First point in the original shared point inventory.
    pub point_offset: usize,
    /// Number of consecutive points selected by the polyline.
    pub point_count: usize,
    /// Original straight stroke color.
    pub color: wire::Color,
    /// Original native stroke transform.
    pub transform: wire::Affine2d,
    /// Original stroke width before execution frame lowering.
    pub stroke_thickness: f32,
    /// Original miter limit for admitted joins.
    pub miter_limit: f32,
    /// Original polyline cap, join and stroke flags.
    pub flags: u32,
    /// Original one-based dash style selection, or zero for solid.
    pub dash_style: u32,
}
/// Original authored dash placement and source interval inventory reference.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectDashStyle {
    /// First interval in the original shared double inventory.
    pub interval_offset: usize,
    /// Number of consecutive original dash intervals.
    pub interval_count: usize,
    /// Original double dash offset.
    pub offset: f64,
    /// Original dash cap policy.
    pub cap: u32,
    /// Reserved original dash style word. Must be zero.
    pub reserved: u32,
}
/// Original direct spline stroke declaration.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectSpline {
    /// Original path points, stroke style and transform.
    pub stroke: NativeDirectPolyline,
    /// First knot in the original shared double inventory.
    pub knot_offset: usize,
    /// Number of consecutive original knot values.
    pub knot_count: usize,
    /// First weight in the original shared double inventory.
    pub weight_offset: usize,
    /// Number of consecutive original weight values.
    pub weight_count: usize,
    /// Original spline degree.
    pub degree: u32,
    /// Reserved original spline word. Must be zero.
    pub reserved: u32,
}
/// Complete direct geometry arenas. Construction retains raw source bytes;
/// detailed admission occurs after the original retained-group cache lookup.
#[derive(Clone, Debug, Default)]
pub struct NativeDirectGeometry {
    /// Original native geometry primitive records.
    pub primitives: Arc<[wire::GeometryPrimitive]>,
    /// Original points addressed by polyline and spline declarations.
    pub points: Arc<[wire::Point]>,
    /// Original ordered direct polyline records.
    pub polylines: Arc<[NativeDirectPolyline]>,
    /// Shared original double dash, knot and weight source inventory.
    pub doubles: Arc<[f64]>,
    /// Original dash style descriptors.
    pub dash_styles: Arc<[NativeDirectDashStyle]>,
    /// Original ordered direct spline records.
    pub splines: Arc<[NativeDirectSpline]>,
    /// Original geometry retention and execution flags.
    pub flags: u32,
    /// Nonzero exactly when RETAIN_COMPILED_PAYLOAD is selected.
    pub content_revision: u32,
}
impl NativeDirectGeometry {
    /// Report whether the original geometry flags select retained payload ownership.
    pub fn retains_payload(&self) -> bool {
        self.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0
    }
    /// Report whether the original source flags request payload hash capture.
    pub fn captures_hash(&self) -> bool {
        self.flags & GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH != 0
    }
    /// Validate original source counts before geometry preparation.
    pub fn preflight_counts(&self) -> Result<(), Error> {
        let [p, l, s, d] = [
            self.primitives.len(),
            self.polylines.len(),
            self.splines.len(),
            self.dash_styles.len(),
        ];
        if self.flags
            & !(GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH | GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD)
            != 0
            || self.retains_payload() != (self.content_revision != 0)
            || [p, l, s, d].into_iter().any(|n| n > 1 << 24)
            || self.points.len() > 1 << 28
            || self.doubles.len() > 1 << 28
            || p > u32::MAX as usize / 6
            || p > usize::MAX / 6
            || [p, l, s].into_iter().any(|n| n > usize::MAX / 256)
            || p.checked_add(l)
                .and_then(|n| n.checked_add(s))
                .is_none_or(|n| n > 1 << 24)
        {
            return Err(Error::InvalidInput);
        }
        Ok(())
    }
}
/// Raw immutable direct input; no fabricated retained-scene dependency.
#[derive(Clone, Debug)]
pub enum NativeDirectVectorSource {
    /// Original optimized solid rectangle inventory.
    Solid(Arc<[NativeDirectRect]>),
    /// Original native analytic primitive inventory.
    Analytic(Arc<[wire::AnalyticPrimitive]>),
    /// Original native geometry, points and stroke inventory.
    Geometry(Arc<NativeDirectGeometry>),
}
impl NativeDirectVectorSource {
    /// Return the original direct vector family selected by the source.
    pub fn family(&self) -> NativeDirectVectorFamily {
        match self {
            Self::Solid(_) => NativeDirectVectorFamily::Solid,
            Self::Analytic(_) => NativeDirectVectorFamily::Analytic,
            Self::Geometry(_) => NativeDirectVectorFamily::Geometry,
        }
    }
    /// Original pre-group inventory/flag limits, without traversing primitives.
    pub fn preflight_counts(&self) -> Result<(), Error> {
        let count = match self {
            Self::Solid(v) => v.len(),
            Self::Analytic(v) => v.len(),
            Self::Geometry(v) => return v.preflight_counts(),
        };
        if count > u32::MAX as usize / 6 || count > usize::MAX / 6 {
            return Err(Error::InvalidInput);
        }
        Ok(())
    }
}
