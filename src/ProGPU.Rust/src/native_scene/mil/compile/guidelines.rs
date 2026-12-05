//! Original scene guideline projection, glyph baselines and uniform tile frames.
use super::super::guidelines::{DynamicAxes, GuidelineFrame};
use super::*;

pub(super) fn apply_static(
    builder: &mut NativeSceneBuilder,
    scope: &mut Scope,
    axes: [&[f64]; 2],
    composite_only: bool,
) -> Result<()> {
    let [a, b, c, d, x, y] = scope.transform.0;
    if b != 0.0 || c != 0.0 || axes.iter().all(|axis| axis.is_empty()) {
        clear(scope);
        return Ok(());
    }
    let mut mapped = [Vec::new(), Vec::new()];
    for ((axis, target), (scale, translation)) in
        axes.into_iter().zip(&mut mapped).zip([(a, x), (d, y)])
    {
        target
            .try_reserve_exact(axis.len())
            .map_err(|_| MilStatus::CapacityExceeded)?;
        for index in 0..axis.len() {
            let at = if scale < 0.0 {
                axis.len() - index - 1
            } else {
                index
            };
            target.push(f64::from(
                axis[at] as f32 * scale as f32 + translation as f32,
            ));
        }
    }
    let multiple = mapped.iter().any(|axis| axis.len() > 1);
    let per_point = multiple && !composite_only;
    let index = builder
        .add_guideline_set(
            &mapped[0],
            &mapped[1],
            multiple && composite_only,
            per_point,
        )
        .map_err(|_| MilStatus::InvalidGraph)?;
    scope.guidelines = Some(index);
    scope.per_point_guidelines = per_point;
    Ok(())
}

pub(super) fn apply_resource(
    graph: &ResourceGraph,
    builder: &mut NativeSceneBuilder,
    frame: Option<&mut GuidelineFrame>,
    scope: &mut Scope,
    handle: u32,
    composite_only: bool,
) -> Result<()> {
    if handle == 0 {
        clear(scope);
        return Ok(());
    }
    let source = graph.guideline_set(handle)?;
    if !source.is_dynamic() {
        return apply_static(builder, scope, source.axes(), composite_only);
    }
    let frame = frame.ok_or(MilStatus::UnsupportedCommand)?;
    let resolved = frame.resolve_resource(handle, source, scope.transform.0)?;
    apply_dynamic(builder, scope, resolved, composite_only)
}

pub(super) fn apply_compact(
    builder: &mut NativeSceneBuilder,
    frame: Option<&mut GuidelineFrame>,
    scope: &mut Scope,
    owner: Option<(u32, &Arc<[u8]>)>,
    view: MilCommandView<'_>,
) -> Result<()> {
    let frame = frame.ok_or(MilStatus::UnsupportedCommand)?;
    let (handle, owner) = owner.ok_or(MilStatus::UnsupportedCommand)?;
    let resolved = frame.resolve_compact(handle, owner, view, scope.transform.0)?;
    apply_dynamic(builder, scope, resolved, false)
}

fn apply_dynamic(
    builder: &mut NativeSceneBuilder,
    scope: &mut Scope,
    resolved: Option<DynamicAxes>,
    composite_only: bool,
) -> Result<()> {
    let Some(DynamicAxes {
        coordinates: [x, y],
        offsets: [offsets_x, offsets_y],
    }) = resolved
    else {
        clear(scope);
        return Ok(());
    };
    let multiple = x.len() > 1 || y.len() > 1;
    let per_point = multiple && !composite_only;
    let index = builder
        .add_guideline_set_with_offsets(
            &x,
            &y,
            &offsets_x,
            &offsets_y,
            multiple && composite_only,
            per_point,
        )
        .map_err(|_| MilStatus::InvalidGraph)?;
    scope.guidelines = Some(index);
    scope.per_point_guidelines = per_point;
    Ok(())
}

fn clear(scope: &mut Scope) {
    scope.guidelines = None;
    scope.per_point_guidelines = false;
}

/// Resolve one original run baseline and retain its resolved physical offset
/// in a raster-only uniform scope. The native outline placement keeps its Y.
pub(super) fn glyph_baseline(
    builder: &mut NativeSceneBuilder,
    scope: &mut Scope,
    origin: [f32; 2],
    dpi: [f64; 2],
) -> Result<bool> {
    let Some(index) = scope.guidelines else {
        return Ok(false);
    };
    if dpi[0] != dpi[1] {
        return Err(MilStatus::UnsupportedCommand);
    }
    let y = scope.transform.map(origin.map(f64::from))[1] as f32;
    let offset = builder
        .glyph_guideline_offset(index, y, dpi[1] as f32)
        .ok_or(MilStatus::InvalidGraph)?;
    scope.guidelines = Some(
        builder
            .add_guideline_set_with_offsets(
                &[],
                &[f64::from(y)],
                &[],
                &[f64::from(offset)],
                false,
                false,
            )
            .map_err(|_| MilStatus::InvalidGraph)?,
    );
    scope.per_point_guidelines = false;
    Ok(true)
}

/// Bake the admitted uniform selection into both actual float origins. The
/// tile, coverage and compositing scope share the same displacement once.
pub(super) fn uniform_tile(
    builder: &NativeSceneBuilder,
    scope: &mut Scope,
    material: &mut Affine,
    dpi: Option<[f64; 2]>,
) -> Result<()> {
    if scope.per_point_guidelines {
        return Err(MilStatus::UnsupportedCommand);
    }
    let Some(index) = scope.guidelines else {
        return Ok(());
    };
    let [dpi_x, dpi_y] = dpi.ok_or(MilStatus::UnsupportedCommand)?;
    if dpi_x != dpi_y {
        return Err(MilStatus::UnsupportedCommand);
    }
    let offset = builder
        .uniform_guideline_translation(index, dpi_x as f32)
        .ok_or(MilStatus::UnsupportedCommand)?;
    material.0[4] = f64::from(material.0[4] as f32 + offset.x);
    material.0[5] = f64::from(material.0[5] as f32 + offset.y);
    scope.transform.0[4] = f64::from(scope.transform.0[4] as f32 + offset.x);
    scope.transform.0[5] = f64::from(scope.transform.0[5] as f32 + offset.y);
    scope.guidelines = None;
    Ok(())
}
