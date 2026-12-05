//! Direct2D ellipse and rounded rectangle ownership and analytic fill.
use super::{
    Affine2d, E, NativeFillMode, NativeGeometryRect, NativePathRecorder, NativeRecordedPath,
    NativeSimplifiedGeometrySink, Point, World, finite, tolerance_sq,
};
use super::{rectangle, shape::geometry_error};
use crate::native_geometry::query::arc::narrow;

const CONTROL_SCALE: f64 = 0.5522847498307936;

#[derive(Clone, Copy, Debug)]
pub(super) struct Ellipse {
    pub(super) center: Point,
    pub(super) radii: [f32; 2],
}

impl Ellipse {
    pub(super) fn path(self) -> Result<NativeRecordedPath, E> {
        if !finite(self.center) || !valid_radii(self.radii) {
            return Err(E::InvalidArgument);
        }
        let [x, y] = [self.center.x, self.center.y].map(f64::from);
        let [rx, ry] = self.radii.map(f64::from);
        let [cx, cy] = [rx * CONTROL_SCALE, ry * CONTROL_SCALE];
        let coordinates = [
            [x + rx, y],
            [x + rx, y + cy],
            [x + cx, y + ry],
            [x, y + ry],
            [x - cx, y + ry],
            [x - rx, y + cy],
            [x - rx, y],
            [x - rx, y - cy],
            [x - cx, y - ry],
            [x, y - ry],
            [x + cx, y - ry],
            [x + rx, y - cy],
            [x + rx, y],
        ];
        let points = cast(coordinates)?;
        let mut path = NativePathRecorder::new();
        begin(&mut path, points[0]);
        for (index, group) in points[1..].chunks_exact(3).enumerate() {
            let curve: [Point; 3] = group.try_into().expect("ellipse cubic");
            path.add_cubics(&[curve]);
            if index < 3 {
                path.add_lines(&[curve[2]]);
            }
        }
        finish(path)
    }

    pub(super) fn fill_contains(
        self,
        point: Point,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        let local = local(point, tolerance, world)?;
        let (Some([x, y]), [rx, ry]) = (local, self.radii.map(f64::from)) else {
            return Ok(false);
        };
        if rx == 0.0 || ry == 0.0 {
            return Ok(false);
        }
        normalized_hit(
            (x - f64::from(self.center.x)) / rx,
            (y - f64::from(self.center.y)) / ry,
        )
    }
}

#[derive(Clone, Copy, Debug)]
pub(super) struct RoundedRectangle {
    pub(super) rect: NativeGeometryRect,
    pub(super) radii: [f32; 2],
}

impl RoundedRectangle {
    pub(super) fn path(self) -> Result<NativeRecordedPath, E> {
        if !rectangle::valid(self.rect) || !valid_radii(self.radii) {
            return Err(E::InvalidArgument);
        }
        let [left, top, right, bottom] = self.edges();
        let [rx, ry] = self.effective_radii();
        let [cx, cy] = [rx * CONTROL_SCALE, ry * CONTROL_SCALE];
        let coordinates = [
            [left + rx, top],
            [right - rx, top],
            [right - rx + cx, top],
            [right, top + ry - cy],
            [right, top + ry],
            [right, bottom - ry],
            [right, bottom - ry + cy],
            [right - rx + cx, bottom],
            [right - rx, bottom],
            [left + rx, bottom],
            [left + rx - cx, bottom],
            [left, bottom - ry + cy],
            [left, bottom - ry],
            [left, top + ry],
            [left, top + ry - cy],
            [left + rx - cx, top],
            [left + rx, top],
        ];
        let points = cast(coordinates)?;
        let mut path = NativePathRecorder::new();
        begin(&mut path, points[0]);
        for group in points[1..].chunks_exact(4) {
            let [line, a, b, end] = <[Point; 4]>::try_from(group).expect("rounded corner");
            path.add_lines(&[line]);
            path.add_cubics(&[[a, b, end]]);
        }
        finish(path)
    }

    pub(super) fn fill_contains(
        self,
        point: Point,
        tolerance: f32,
        world: Option<Affine2d>,
    ) -> Result<bool, E> {
        let Some([x, y]) = local(point, tolerance, world)? else {
            return Ok(false);
        };
        let [left, top, right, bottom] = self.edges();
        if x < left || x > right || y < top || y > bottom {
            return Ok(false);
        }
        let [rx, ry] = self.effective_radii();
        let inner_x = [left + rx, right - rx];
        let inner_y = [top + ry, bottom - ry];
        if rx == 0.0
            || ry == 0.0
            || (inner_x[0]..=inner_x[1]).contains(&x)
            || (inner_y[0]..=inner_y[1]).contains(&y)
        {
            return Ok(true);
        }
        let cx = if x < inner_x[0] {
            inner_x[0]
        } else {
            inner_x[1]
        };
        let cy = if y < inner_y[0] {
            inner_y[0]
        } else {
            inner_y[1]
        };
        normalized_hit((x - cx) / rx, (y - cy) / ry)
    }

    fn edges(self) -> [f64; 4] {
        let r = self.rect;
        [r.left, r.top, r.right, r.bottom].map(f64::from)
    }

    fn effective_radii(self) -> [f64; 2] {
        let [left, top, right, bottom] = self.edges();
        let [rx, ry] = self.radii.map(f64::from);
        [rx.min((right - left) * 0.5), ry.min((bottom - top) * 0.5)]
    }
}

fn valid_radii(radii: [f32; 2]) -> bool {
    radii.into_iter().all(|v| v.is_finite() && v >= 0.0)
}

fn cast<const N: usize>(source: [[f64; 2]; N]) -> Result<[Point; N], E> {
    let mut points = [Point::default(); N];
    for (point, coord) in points.iter_mut().zip(source) {
        *point = narrow(coord)?;
    }
    Ok(points)
}

fn begin(path: &mut NativePathRecorder, start: Point) {
    <NativePathRecorder as NativeSimplifiedGeometrySink>::set_fill_mode(
        path,
        NativeFillMode::Winding,
    );
    <NativePathRecorder as NativeSimplifiedGeometrySink>::set_segment_flags(path, 0);
    <NativePathRecorder as NativeSimplifiedGeometrySink>::begin_figure(path, start, true);
}

fn finish(mut path: NativePathRecorder) -> Result<NativeRecordedPath, E> {
    path.end_figure(true).map_err(geometry_error)?;
    path.finish().map_err(geometry_error)
}

fn local(point: Point, tolerance: f32, world: Option<Affine2d>) -> Result<Option<[f64; 2]>, E> {
    tolerance_sq(tolerance)?;
    if !finite(point) {
        return Err(E::InvalidArgument);
    }
    let m = World::new(world)?.matrix();
    let [a, b, c, d, x, y] = [m.m11, m.m12, m.m21, m.m22, m.m31, m.m32].map(f64::from);
    let determinant = a * d - b * c;
    if determinant == 0.0 {
        return Ok(None);
    }
    let x = f64::from(point.x) - x;
    let y = f64::from(point.y) - y;
    Ok(Some([
        (x * d - y * c) / determinant,
        (-x * b + y * a) / determinant,
    ]))
}

fn normalized_hit(x: f64, y: f64) -> Result<bool, E> {
    let distance = x * x + y * y;
    if !distance.is_finite() {
        return Err(E::InvalidArgument);
    }
    Ok(distance <= 1.0)
}
