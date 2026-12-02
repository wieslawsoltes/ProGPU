use super::*;
/// Original direct rectangle, retaining straight finite color without clamping.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectRect {
    pub x: f32,
    pub y: f32,
    pub width: f32,
    pub height: f32,
    pub color: wire::Color,
}
/// Packed original cap/join flags and one-based dash-style reference.
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectPolyline {
    pub point_offset: usize,
    pub point_count: usize,
    pub color: wire::Color,
    pub transform: wire::Affine2d,
    pub stroke_thickness: f32,
    pub miter_limit: f32,
    pub flags: u32,
    pub dash_style: u32,
}
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectDashStyle {
    pub interval_offset: usize,
    pub interval_count: usize,
    pub offset: f64,
    pub cap: u32,
    pub reserved: u32,
}
#[derive(Clone, Copy, Debug, Default, PartialEq)]
pub struct NativeDirectSpline {
    pub stroke: NativeDirectPolyline,
    pub knot_offset: usize,
    pub knot_count: usize,
    pub weight_offset: usize,
    pub weight_count: usize,
    pub degree: u32,
    pub reserved: u32,
}
/// Complete direct geometry arenas. Construction retains raw source bytes;
/// detailed admission occurs after the original retained-group cache lookup.
#[derive(Clone, Debug, Default)]
pub struct NativeDirectGeometry {
    pub primitives: Arc<[wire::GeometryPrimitive]>,
    pub points: Arc<[wire::Point]>,
    pub polylines: Arc<[NativeDirectPolyline]>,
    pub doubles: Arc<[f64]>,
    pub dash_styles: Arc<[NativeDirectDashStyle]>,
    pub splines: Arc<[NativeDirectSpline]>,
    pub flags: u32,
    /// Nonzero exactly when RETAIN_COMPILED_PAYLOAD is selected.
    pub content_revision: u32,
}
impl NativeDirectGeometry {
    pub fn retains_payload(&self) -> bool {
        self.flags & GEOMETRY_FRAME_RETAIN_COMPILED_PAYLOAD != 0
    }
    pub fn captures_hash(&self) -> bool {
        self.flags & GEOMETRY_FRAME_CAPTURE_PAYLOAD_HASH != 0
    }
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
    Solid(Arc<[NativeDirectRect]>),
    Analytic(Arc<[wire::AnalyticPrimitive]>),
    Geometry(Arc<NativeDirectGeometry>),
}
impl NativeDirectVectorSource {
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
