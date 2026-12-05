//! Bounds for the original DrawingImage and DrawingGroup resource frames.
use super::*;

impl Compiler<'_> {
    pub(super) fn drawing_bounds(
        &self,
        handle: u32,
        transform: Affine,
        clip: Option<wire::ImageRect>,
        depth: usize,
    ) -> Result<Option<wire::ImageRect>> {
        if depth >= MAX_VISUAL_DEPTH {
            return Err(MilStatus::InvalidGraph);
        }
        let view = self
            .graph
            .typed_record(handle, super::super::images::is_drawing)?
            .view();
        let extent = match view.kind {
            MilCommand::DrawingGroup => {
                return self.drawing_group_bounds(view, transform, clip, depth);
            }
            MilCommand::ImageDrawing | MilCommand::VideoDrawing => {
                let placement = self.graph.animated_rect(view.doubles(8)?, view.word(44)?)?;
                if view.word(40)? == 0 || placement[2] <= 0.0 || placement[3] <= 0.0 {
                    return Ok(None);
                }
                Some(
                    transform
                        .bounds(placement)
                        .map_err(|_| MilStatus::UnsupportedCommand)?,
                )
            }
            MilCommand::GlyphRunDrawing => {
                let drawing = MilGlyphRunDrawing::from_drawing(view)?;
                if drawing.glyph_run == 0 || drawing.foreground_brush == 0 {
                    return Ok(None);
                }
                let bounds = self.graph.glyph_run(drawing.glyph_run)?.bounds();
                if bounds[2] <= 0.0 || bounds[3] <= 0.0 {
                    return Ok(None);
                }
                Some(
                    transform
                        .bounds(bounds)
                        .map_err(|_| MilStatus::UnsupportedCommand)?,
                )
            }
            MilCommand::GeometryDrawing => {
                let geometry = view.word(16)?;
                let pen = view.word(12)?;
                if geometry == 0 {
                    return Ok(None);
                }
                // A zero-width pen with a foreground brush still owns the
                // unwidened source. A brushless pen contributes no paint.
                let contributes =
                    pen != 0 && self.graph.record(pen, TYPE_PEN)?.view().word(24)? != 0;
                if view.word(8)? == 0 && !contributes {
                    return Ok(None);
                }
                let filled = self.geometry_source_bounds(geometry, transform)?;
                let stroked = if contributes {
                    self.geometry_stroke_bounds(geometry, pen, transform)?
                } else {
                    None
                };
                union(filled, stroked)?
            }
            _ => return Err(MilStatus::UnsupportedCommand),
        };
        Ok(extent.filter(|r| positive(*r)).and_then(|extent| {
            if let Some(clip) = clip {
                intersect(extent, clip)
            } else {
                Some(extent)
            }
        }))
    }

    fn drawing_group_bounds(
        &self,
        view: MilCommandView<'_>,
        transform: Affine,
        clip: Option<wire::ImageRect>,
        depth: usize,
    ) -> Result<Option<wire::ImageRect>> {
        let start = view.kind.fixed_header_size();
        if view.packet.len() == start {
            return Ok(None);
        }
        let transform = self.graph.transform(view.word(32)?)?.compose(transform);
        if transform.collapsed() {
            return Ok(None);
        }
        let geometry = view.word(20)?;
        let child_clip = if geometry == 0 {
            clip
        } else {
            let Some(bounds) = self.geometry_source_bounds(geometry, transform)? else {
                return Ok(None);
            };
            let Some(bounds) = clip.map_or_else(|| Some(bounds), |clip| intersect(bounds, clip))
            else {
                return Ok(None);
            };
            Some(bounds)
        };
        let mut edges = None;
        for offset in (start..view.packet.len()).step_by(4) {
            if let Some(bounds) =
                self.drawing_bounds(view.word(offset)?, transform, child_clip, depth + 1)?
            {
                include(&mut edges, bounds);
            }
        }
        finish(edges)
    }
}

pub(super) fn positive(rect: wire::ImageRect) -> bool {
    rect.width > 0.0 && rect.height > 0.0
}

fn intersect(left: wire::ImageRect, right: wire::ImageRect) -> Option<wire::ImageRect> {
    let x = left.x.max(right.x);
    let y = left.y.max(right.y);
    let r = (left.x + left.width).min(right.x + right.width);
    let b = (left.y + left.height).min(right.y + right.height);
    let bounds = wire::ImageRect {
        x,
        y,
        width: r - x,
        height: b - y,
    };
    positive(bounds).then_some(bounds)
}

fn union(
    left: Option<wire::ImageRect>,
    right: Option<wire::ImageRect>,
) -> Result<Option<wire::ImageRect>> {
    let mut edges = None;
    for rectangle in left.into_iter().chain(right) {
        include(&mut edges, rectangle);
    }
    finish(edges)
}

fn include(edges: &mut Option<[f64; 4]>, bounds: wire::ImageRect) {
    if positive(bounds) {
        let [x, y, w, h] = images::rect_doubles(bounds);
        let [l, t, r, b] = edges.get_or_insert([x, y, x + w, y + h]);
        *l = l.min(x);
        *t = t.min(y);
        *r = r.max(x + w);
        *b = b.max(y + h);
    }
}

fn finish(edges: Option<[f64; 4]>) -> Result<Option<wire::ImageRect>> {
    edges
        .map(|[l, t, r, b]| rect([l, t, r - l, b - t]).map_err(|_| MilStatus::UnsupportedCommand))
        .transpose()
}
