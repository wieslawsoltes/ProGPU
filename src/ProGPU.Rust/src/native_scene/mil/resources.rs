//! Native scalar, transform, geometry, material and drawing resources.
//! Records retain original owned packet bytes independently of realized values.
use super::*;
use std::collections::HashSet;

#[derive(Clone)]
pub(super) struct Record {
    pub kind: MilCommand,
    pub(super) bytes: Arc<[u8]>,
    pub dependencies: Arc<[u32]>,
}
impl Record {
    pub fn view(&self) -> MilCommandView<'_> {
        MilCommandView {
            kind: self.kind,
            packet: &self.bytes,
            offset: 0,
        }
    }
}

#[derive(Clone, Copy)]
enum DependencyType {
    Exact(u32),
    Transform,
    Geometry,
    Brush,
    Drawing,
    Image,
}
impl DependencyType {
    fn accepts(self, kind: u32) -> bool {
        match self {
            Self::Exact(value) => value == kind,
            Self::Transform => is_transform(kind),
            Self::Geometry => is_geometry(kind),
            Self::Brush => is_brush(kind),
            Self::Drawing => (TYPE_GEOMETRY_DRAWING..=TYPE_DRAWING_GROUP).contains(&kind),
            Self::Image => matches!(kind, 59 | 95..=97),
        }
    }
}

impl ResourceGraph {
    pub(super) fn record(&self, handle: u32, kind: u32) -> Result<&Record> {
        match &self.require(handle, kind)?.body {
            Body::Record(record) => Ok(record),
            _ => Err(MilStatus::InvalidHandle),
        }
    }
    pub(super) fn typed_record(
        &self,
        handle: u32,
        accepts: impl FnOnce(u32) -> bool,
    ) -> Result<&Record> {
        let resource = self
            .resources
            .get(&handle)
            .filter(|r| accepts(r.kind))
            .ok_or(MilStatus::InvalidHandle)?;
        match &resource.body {
            Body::Record(record) => Ok(record),
            _ => Err(MilStatus::InvalidHandle),
        }
    }

    fn append_dependencies(
        &self,
        view: MilCommandView<'_>,
        fields: &[(usize, DependencyType)],
        values: &mut Vec<u32>,
    ) -> Result<()> {
        values
            .try_reserve(fields.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        for &(offset, kind) in fields {
            let handle = view.word(offset)?;
            self.require_optional(handle, |ty| kind.accepts(ty))?;
            if handle != 0 {
                values.push(handle);
            }
        }
        Ok(())
    }

    fn child_list(
        &self,
        view: MilCommandView<'_>,
        handle: u32,
        byte_offset: usize,
        domain: DependencyType,
        same_family: MilCommand,
        values: &mut Vec<u32>,
    ) -> Result<()> {
        let bytes = view.word(byte_offset)? as usize;
        let initial = view.kind.fixed_header_size();
        if bytes % 4 != 0
            || bytes / 4 > MAX_PATH_RECORDS
            || view.packet.len().checked_sub(initial) != Some(bytes)
        {
            return Err(MilStatus::MalformedBatch);
        }
        values
            .try_reserve(bytes / 4)
            .map_err(|_| MilStatus::CapacityExceeded)?;
        for offset in (initial..initial + bytes).step_by(4) {
            let child = view.word(offset)?;
            if child == 0 {
                return Err(MilStatus::InvalidHandle);
            }
            self.require_optional(child, |ty| domain.accepts(ty))?;
            if self.reaches_record(child, handle, same_family)? {
                return Err(MilStatus::InvalidGraph);
            }
            values.push(child);
        }
        Ok(())
    }

    fn reaches_record(&self, start: u32, target: u32, family: MilCommand) -> Result<bool> {
        let mut pending = vec![start];
        let mut visited = HashSet::new();
        while let Some(handle) = pending.pop() {
            if handle == target {
                return Ok(true);
            }
            if visited.contains(&handle) {
                continue;
            }
            visited
                .try_reserve(1)
                .map_err(|_| MilStatus::CapacityExceeded)?;
            visited.insert(handle);
            if let Some(Resource {
                body: Body::Record(record),
                ..
            }) = self.resources.get(&handle)
            {
                if family == MilCommand::GeometryGroup
                    && matches!(
                        record.kind,
                        MilCommand::GeometryGroup | MilCommand::CombinedGeometry
                    )
                {
                    pending
                        .try_reserve(record.dependencies.len())
                        .map_err(|_| MilStatus::CapacityExceeded)?;
                    pending.extend(record.dependencies.iter().copied().filter(|handle| {
                        self.resources
                            .get(handle)
                            .is_some_and(|entry| is_geometry(entry.kind))
                    }));
                } else if record.kind == family {
                    pending
                        .try_reserve(record.dependencies.len())
                        .map_err(|_| MilStatus::CapacityExceeded)?;
                    pending.extend(record.dependencies.iter().copied());
                }
            }
        }
        Ok(false)
    }

    pub(super) fn apply_record(&mut self, view: MilCommandView<'_>) -> Result<bool> {
        use DependencyType::{Brush, Drawing, Exact, Geometry, Image, Transform};
        use MilCommand::*;
        let kind = match view.kind {
            DoubleResource => TYPE_DOUBLE,
            ColorResource => TYPE_COLOR,
            PointResource => TYPE_POINT,
            RectResource => TYPE_RECT,
            SizeResource => TYPE_SIZE,
            MatrixResource => TYPE_MATRIX,
            Point3dResource => TYPE_POINT_3D,
            Vector3dResource => TYPE_VECTOR_3D,
            QuaternionResource => TYPE_QUATERNION,
            TransformGroup => TYPE_TRANSFORM_GROUP,
            TranslateTransform => TYPE_TRANSLATE_TRANSFORM,
            ScaleTransform => TYPE_SCALE_TRANSFORM,
            SkewTransform => TYPE_SKEW_TRANSFORM,
            RotateTransform => TYPE_ROTATE_TRANSFORM,
            MatrixTransform => TYPE_MATRIX_TRANSFORM,
            LineGeometry => 68,
            RectangleGeometry => TYPE_RECTANGLE_GEOMETRY,
            EllipseGeometry => TYPE_ELLIPSE_GEOMETRY,
            GeometryGroup => TYPE_GEOMETRY_GROUP,
            CombinedGeometry => TYPE_COMBINED_GEOMETRY,
            SolidColorBrush => TYPE_SOLID_BRUSH,
            DashStyle => TYPE_DASH_STYLE,
            Pen => TYPE_PEN,
            GeometryDrawing => TYPE_GEOMETRY_DRAWING,
            GlyphRunDrawing => TYPE_GLYPH_RUN_DRAWING,
            DrawingImage => 59,
            ImageDrawing => 89,
            DrawingGroup => TYPE_DRAWING_GROUP,
            GuidelineSet => TYPE_GUIDELINE_SET,
            _ => return Ok(false),
        };
        let handle = view.word(4)?;
        let variable = matches!(
            view.kind,
            TransformGroup | GeometryGroup | DashStyle | DrawingGroup | GuidelineSet
        );
        if variable {
            if view.packet.len() < view.kind.fixed_header_size() {
                return Err(MilStatus::MalformedBatch);
            }
        } else {
            view.exact()?;
        }
        self.require(handle, kind)?;
        let mut dependencies = Vec::new();
        match view.kind {
            DoubleResource => admit(view.double(8)?.is_finite())?,
            ColorResource | QuaternionResource => {
                admit(view.floats::<4>(8)?.into_iter().all(f32::is_finite))?
            }
            Point3dResource | Vector3dResource => {
                admit(view.floats::<3>(8)?.into_iter().all(f32::is_finite))?
            }
            PointResource => admit(finite_f32(&view.doubles::<2>(8)?))?,
            SizeResource => {
                let size: [f64; 2] = view.doubles(8)?;
                admit(finite_f32(&size) && size.into_iter().all(|v| v >= 0.0))?;
            }
            RectResource => admit_rect(view.doubles(8)?)?,
            MatrixResource => admit(finite_f32(&view.doubles::<6>(8)?))?,
            TransformGroup => {
                self.child_list(
                    view,
                    handle,
                    8,
                    Transform,
                    TransformGroup,
                    &mut dependencies,
                )?;
            }
            TranslateTransform | ScaleTransform | SkewTransform | RotateTransform => {
                match view.kind {
                    TranslateTransform => {
                        admit(finite_f32(&view.doubles::<2>(8)?))?;
                        self.append_dependencies(
                            view,
                            &[(24, Exact(TYPE_DOUBLE)), (28, Exact(TYPE_DOUBLE))],
                            &mut dependencies,
                        )?;
                    }
                    ScaleTransform | SkewTransform => {
                        admit(finite_f32(&view.doubles::<4>(8)?))?;
                        self.append_dependencies(
                            view,
                            &[
                                (40, Exact(TYPE_DOUBLE)),
                                (44, Exact(TYPE_DOUBLE)),
                                (48, Exact(TYPE_DOUBLE)),
                                (52, Exact(TYPE_DOUBLE)),
                            ],
                            &mut dependencies,
                        )?;
                    }
                    RotateTransform => {
                        admit(finite_f32(&view.doubles::<3>(8)?))?;
                        self.append_dependencies(
                            view,
                            &[
                                (32, Exact(TYPE_DOUBLE)),
                                (36, Exact(TYPE_DOUBLE)),
                                (40, Exact(TYPE_DOUBLE)),
                            ],
                            &mut dependencies,
                        )?;
                    }
                    _ => unreachable!("known named transform"),
                }
            }
            MatrixTransform => {
                admit(finite_f32(&view.doubles::<6>(8)?))?;
                self.append_dependencies(view, &[(56, Exact(TYPE_MATRIX))], &mut dependencies)?;
            }
            LineGeometry => {
                admit(finite_f32(&view.doubles::<4>(8)?))?;
                self.append_dependencies(
                    view,
                    &[
                        (40, Transform),
                        (44, Exact(TYPE_POINT)),
                        (48, Exact(TYPE_POINT)),
                    ],
                    &mut dependencies,
                )?;
            }
            RectangleGeometry => {
                let radii: [f64; 2] = view.doubles(8)?;
                admit(finite_f32(&radii) && radii.into_iter().all(|v| v >= 0.0))?;
                admit_rect(view.doubles(24)?)?;
                self.append_dependencies(
                    view,
                    &[
                        (56, Transform),
                        (60, Exact(TYPE_DOUBLE)),
                        (64, Exact(TYPE_DOUBLE)),
                        (68, Exact(TYPE_RECT)),
                    ],
                    &mut dependencies,
                )?;
            }
            EllipseGeometry => {
                let [rx, ry, x, y] = view.doubles::<4>(8)?;
                admit(finite_f32(&[rx, ry, x, y]) && rx >= 0.0 && ry >= 0.0)?;
                self.append_dependencies(
                    view,
                    &[
                        (40, Transform),
                        (44, Exact(TYPE_DOUBLE)),
                        (48, Exact(TYPE_DOUBLE)),
                        (52, Exact(TYPE_POINT)),
                    ],
                    &mut dependencies,
                )?;
            }
            GeometryGroup => {
                admit(view.word(12)? <= 1)?;
                self.append_dependencies(view, &[(8, Transform)], &mut dependencies)?;
                self.child_list(view, handle, 16, Geometry, GeometryGroup, &mut dependencies)?;
            }
            CombinedGeometry => {
                admit(view.word(12)? <= 3)?;
                self.append_dependencies(
                    view,
                    &[(8, Transform), (16, Geometry), (20, Geometry)],
                    &mut dependencies,
                )?;
                for operand in [view.word(16)?, view.word(20)?] {
                    if operand != 0 && self.reaches_record(operand, handle, GeometryGroup)? {
                        return Err(MilStatus::InvalidGraph);
                    }
                }
            }
            SolidColorBrush => {
                admit(
                    (0.0..=1.0).contains(&view.double(8)?)
                        && view.floats::<4>(16)?.into_iter().all(f32::is_finite),
                )?;
                self.append_dependencies(
                    view,
                    &[
                        (32, Exact(TYPE_DOUBLE)),
                        (36, Transform),
                        (40, Transform),
                        (44, Exact(TYPE_COLOR)),
                    ],
                    &mut dependencies,
                )?;
            }
            DashStyle => {
                let bytes = view.word(20)? as usize;
                let start = view.kind.fixed_header_size();
                admit(
                    bytes % 8 == 0
                        && view.packet.len().checked_sub(start) == Some(bytes)
                        && finite_f32(&[view.double(8)?]),
                )?;
                self.append_dependencies(view, &[(16, Exact(TYPE_DOUBLE))], &mut dependencies)?;
                for offset in (start..start + bytes).step_by(8) {
                    let dash = view.double(offset)?;
                    admit(finite_f32(&[dash]) && dash >= 0.0)?;
                }
            }
            Pen => {
                let scalars = view.doubles::<2>(8)?;
                admit(
                    finite_f32(&scalars)
                        && scalars.into_iter().all(|v| v >= 0.0)
                        && view.word(32)? <= 3
                        && view.word(36)? <= 3
                        && view.word(40)? <= 3
                        && view.word(44)? <= 2,
                )?;
                self.append_dependencies(
                    view,
                    &[
                        (24, Brush),
                        (28, Exact(TYPE_DOUBLE)),
                        (48, Exact(TYPE_DASH_STYLE)),
                    ],
                    &mut dependencies,
                )?;
            }
            GeometryDrawing => self.append_dependencies(
                view,
                &[(8, Brush), (12, Exact(TYPE_PEN)), (16, Geometry)],
                &mut dependencies,
            )?,
            GlyphRunDrawing => self.append_dependencies(
                view,
                &[(8, Exact(TYPE_GLYPH_RUN)), (12, Brush)],
                &mut dependencies,
            )?,
            DrawingImage => self.append_dependencies(view, &[(8, Drawing)], &mut dependencies)?,
            ImageDrawing => {
                admit_rect(view.doubles(8)?)?;
                self.append_dependencies(
                    view,
                    &[(40, Image), (44, Exact(TYPE_RECT))],
                    &mut dependencies,
                )?;
            }
            DrawingGroup => {
                admit(
                    (0.0..=1.0).contains(&view.double(8)?)
                        && view.word(40)? <= 1
                        && view.word(44)? <= 3
                        && view.word(48)? <= 1,
                )?;
                self.append_dependencies(
                    view,
                    &[
                        (20, Geometry),
                        (24, Exact(TYPE_DOUBLE)),
                        (28, Brush),
                        (32, Transform),
                        (36, Exact(TYPE_GUIDELINE_SET)),
                    ],
                    &mut dependencies,
                )?;
                self.child_list(view, handle, 16, Drawing, DrawingGroup, &mut dependencies)?;
            }
            GuidelineSet => {
                let x = view.word(8)? as usize;
                let y = view.word(12)? as usize;
                let dynamic = view.word(16)?;
                let start = view.kind.fixed_header_size();
                admit(
                    x % 8 == 0
                        && y % 8 == 0
                        && dynamic <= 1
                        && x.checked_add(y) == view.packet.len().checked_sub(start),
                )?;
                for offset in (start..view.packet.len()).step_by(8) {
                    admit(!view.double(offset)?.is_nan())?;
                }
            }
            _ => unreachable!("resource command selected before its payload"),
        }
        self.update(
            handle,
            Body::Record(Record {
                kind: view.kind,
                bytes: owned(view.packet)?,
                dependencies: dependencies.into(),
            }),
        )?;
        Ok(true)
    }

    pub(super) fn animated_double(&self, initial: f64, handle: u32) -> Result<f64> {
        if handle == 0 {
            return Ok(initial);
        }
        self.record(handle, TYPE_DOUBLE)?.view().double(8)
    }
    pub(super) fn animated_point(&self, initial: [f64; 2], handle: u32) -> Result<[f64; 2]> {
        if handle == 0 {
            return Ok(initial);
        }
        Ok(self
            .record(handle, TYPE_POINT)?
            .view()
            .doubles::<2>(8)?
            .map(|v| f64::from(v as f32)))
    }
    pub(super) fn animated_rect(&self, initial: [f64; 4], handle: u32) -> Result<[f64; 4]> {
        if handle == 0 {
            return Ok(initial);
        }
        self.record(handle, TYPE_RECT)?.view().doubles(8)
    }
    pub(super) fn solid_brush(&self, handle: u32) -> Result<(wire::Color, f64)> {
        let record = self.typed_record(handle, is_brush)?;
        if record.kind != MilCommand::SolidColorBrush {
            return Err(MilStatus::UnsupportedCommand);
        }
        let view = record.view();
        let opacity = self.animated_double(view.double(8)?, view.word(32)?)?;
        let source = view.word(44)?;
        let rgba = if source == 0 {
            view.floats(16)?
        } else {
            self.record(source, TYPE_COLOR)?.view().floats(8)?
        };
        if !(0.0..=1.0).contains(&opacity) || !rgba.into_iter().all(f32::is_finite) {
            return Err(MilStatus::InvalidGraph);
        }
        Ok((color(rgba), opacity))
    }
}

fn admit(valid: bool) -> Result<()> {
    if valid {
        Ok(())
    } else {
        Err(MilStatus::MalformedBatch)
    }
}
fn admit_rect(rect: [f64; 4]) -> Result<()> {
    admit(finite_f32(&rect) && rect[2] >= 0.0 && rect[3] >= 0.0)
}

/// Shared framed visitor for detached drawing ownership and scene revision.
/// Legacy effect fields carry their original managed dependency indices.
pub(super) fn visit_render_dependencies(
    view: MilCommandView<'_>,
    mut visit: impl FnMut(u32) -> Result<()>,
) -> Result<()> {
    use MilCommand::*;
    let offsets: &[usize] = match view.kind {
        DrawLine => &[36],
        DrawLineAnimate => &[36, 40, 44],
        DrawRectangle => &[36, 40],
        DrawRectangleAnimate => &[36, 40, 44],
        DrawRoundedRectangle => &[52, 56],
        DrawRoundedRectangleAnimate => &[52, 56, 60, 64, 68],
        DrawEllipse => &[36, 40],
        DrawEllipseAnimate => &[36, 40, 44, 48, 52],
        DrawGeometry => &[4, 8, 12],
        DrawImage => &[36],
        DrawImageAnimate | DrawVideoAnimate => &[36, 40],
        DrawGlyphRun => &[4, 8],
        DrawDrawing => &[4],
        DrawVideo => &[36],
        PushClip | PushTransform | PushGuidelineSet => &[4],
        PushOpacityMask => &[20],
        PushOpacityAnimate => &[12],
        PushOpacity | PushGuidelineY1 | PushGuidelineY2 | PushEffect | Pop => &[],
        _ => return Err(MilStatus::UnsupportedCommand),
    };
    view.exact()?;
    for &offset in offsets {
        visit(view.word(offset)?)?;
    }
    Ok(())
}
