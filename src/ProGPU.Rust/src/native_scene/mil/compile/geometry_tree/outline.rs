//! Actual source Boolean boundaries through the owned portable Direct2D core.
use super::{
    leaf::{self, Source},
    program::admit_depth,
    *,
};
use crate::native_geometry::{
    NativeDirect2dGeometry, NativeFillMode, NativeGeometryError, NativeGeometryOutline,
    NativePathRecordingError, NativeRecordedPath,
};

pub(super) fn resolve(
    graph: &ResourceGraph,
    handle: u32,
    tolerance: f32,
) -> Result<NativeGeometryOutline> {
    let geometry = build(graph, handle, tolerance, 1, true)?;
    let native = geometry.to_recorded_path().map_err(recording_error)?;
    let fill = match native.fill_mode() {
        NativeFillMode::Alternate => FILL_RULE_EVEN_ODD,
        NativeFillMode::Winding => FILL_RULE_NON_ZERO,
    };
    native
        .geometry()
        .fill_outline(fill, tolerance, None)
        .map_err(geometry_error)
}

fn build(
    graph: &ResourceGraph,
    handle: u32,
    target_tolerance: f32,
    depth: usize,
    root: bool,
) -> Result<NativeDirect2dGeometry> {
    admit_depth(depth)?;
    if handle == 0 {
        return path(&[], FILL_RULE_NON_ZERO);
    }
    let source = leaf::source(graph, handle)?;
    let transform_handle = match source {
        Source::Group(group) => group.transform,
        Source::Combined(combined) => combined.transform,
        _ => {
            let mut segments = Vec::new();
            let leaf = leaf::append(graph, source, Affine::default(), false, &mut segments)?;
            return path(&segments, leaf.fill_rule);
        }
    };
    let local_transform = if !root && transform_handle != 0 {
        Some(graph.transform(transform_handle)?)
    } else {
        None
    };
    let tolerance = match local_transform {
        Some(transform) => narrowed_tolerance(f64::from(target_tolerance) / scale(transform))?,
        None => target_tolerance,
    };
    let geometry = match source {
        Source::Group(group) => {
            let mut children = Vec::new();
            reserve(&mut children, group.children().len())?;
            for child in group.children() {
                children.push(build(graph, child, tolerance, depth + 1, false)?);
            }
            NativeDirect2dGeometry::group(mode(group.fill_rule), &children)
                .map_err(geometry_error)?
        }
        Source::Combined(combined) => {
            let first = build(graph, combined.operands[0], tolerance, depth + 1, false)?;
            let second = build(graph, combined.operands[1], tolerance, depth + 1, false)?;
            NativeDirect2dGeometry::from_path(
                first
                    .combine(&second, combined.mode, tolerance, None)
                    .map_err(recording_error)?,
            )
        }
        _ => unreachable!("only composite source shapes reach this branch"),
    };
    if let Some(transform) = local_transform {
        NativeDirect2dGeometry::transformed(geometry, transform.wire()?).map_err(geometry_error)
    } else {
        Ok(geometry)
    }
}

fn path(segments: &[wire::PathSegment], fill: u32) -> Result<NativeDirect2dGeometry> {
    Ok(NativeDirect2dGeometry::from_path(
        NativeRecordedPath::from_fill(segments, mode(fill)).map_err(geometry_error)?,
    ))
}

fn mode(fill: u32) -> NativeFillMode {
    if fill == FILL_RULE_EVEN_ODD {
        NativeFillMode::Alternate
    } else {
        NativeFillMode::Winding
    }
}

fn scale(transform: Affine) -> f64 {
    let [a, b, c, d, ..] = transform.0;
    a.hypot(b).hypot(c.hypot(d)).max(1.0)
}

pub(super) fn tolerance(transform: Affine, dpi: f64) -> Result<f32> {
    narrowed_tolerance(0.25 / (dpi * scale(transform)))
}

fn narrowed_tolerance(value: f64) -> Result<f32> {
    let value = value as f32;
    if value.is_finite() && value > 0.0 {
        Ok(value)
    } else {
        Err(MilStatus::UnsupportedCommand)
    }
}

fn geometry_error(error: NativeGeometryError) -> MilStatus {
    match error {
        NativeGeometryError::OutOfMemory => MilStatus::CapacityExceeded,
        _ => MilStatus::UnsupportedCommand,
    }
}

fn recording_error(error: NativePathRecordingError) -> MilStatus {
    match error {
        NativePathRecordingError::Geometry(error) => geometry_error(error),
        NativePathRecordingError::WrongState => MilStatus::UnsupportedCommand,
    }
}
