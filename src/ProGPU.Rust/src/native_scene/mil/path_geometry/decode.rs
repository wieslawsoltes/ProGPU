//! Serialized figure links, exact segment payloads, and distinct fill/stroke topology.
use super::*;

const FILLED: u32 = 0x08;
const CLOSED: u32 = 0x04;
const NO_STROKE: u32 = 0x04;
const SMOOTH_JOIN: u32 = 0x08;

struct Bytes<'a>(&'a [u8]);

impl Bytes<'_> {
    fn number<const N: usize>(&self, offset: usize) -> Result<[u8; N]> {
        let end = offset.checked_add(N).ok_or(MALFORMED)?;
        self.0
            .get(offset..end)
            .ok_or(MALFORMED)?
            .try_into()
            .map_err(|_| MALFORMED)
    }

    fn word(&self, offset: usize) -> Result<u32> {
        Ok(u32::from_le_bytes(self.number(offset)?))
    }

    fn double(&self, offset: usize) -> Result<f64> {
        Ok(f64::from_le_bytes(self.number(offset)?))
    }

    fn point(&self, offset: usize) -> Result<Point> {
        let x = self.double(offset)?;
        let y = self.double(offset + 8)?;
        if !finite_f32(x) || !finite_f32(y) {
            return Err(MALFORMED);
        }
        Ok(Point {
            x: x as f32,
            y: y as f32,
        })
    }
}

#[derive(Clone, Copy)]
struct StrokeEdge {
    segment: PathSegment,
    stroked: bool,
    smooth: u8,
}

struct Figure {
    analytic: Vec<PathSegment>,
    point_guidelines: Vec<PathSegment>,
    edges: Vec<StrokeEdge>,
    per_point_arc: bool,
    per_point_supported: bool,
}

pub(super) fn decode(
    packet: MilPathPacket<'_>,
    cache: stroke::Cache,
) -> Result<Arc<MilPathGeometry>> {
    if packet.fill_rule > 1 || packet.figures.len() < 48 {
        return Err(MALFORMED);
    }
    let bytes = Bytes(packet.figures);
    let extent = bytes.word(0)? as usize;
    let flags = bytes.word(4)?;
    let recorded = [
        bytes.double(8)?,
        bytes.double(16)?,
        bytes.double(24)?,
        bytes.double(32)?,
    ];
    let figure_count = bytes.word(40)? as usize;
    if extent != packet.figures.len()
        || flags & !0x1f != 0
        || bytes.word(44)? != 0
        || figure_count > MAX_PATH_RECORDS
    {
        return Err(MALFORMED);
    }
    let recorded_bounds = flags & 2 != 0;
    if recorded_bounds
        && (!recorded.into_iter().all(finite_f32)
            || recorded[2] < recorded[0]
            || recorded[3] < recorded[1])
    {
        return Err(MALFORMED);
    }
    let mut computed = None;
    let mut result = MilPathGeometry {
        transform_handle: packet.transform_handle,
        native_fill_rule: if packet.fill_rule == 0 {
            FILL_RULE_EVEN_ODD
        } else {
            FILL_RULE_NON_ZERO
        },
        bounds: recorded,
        segments: Vec::new(),
        per_point_segments: Vec::new(),
        contours: Vec::new(),
        per_point_supported: true,
        cache: Some(cache),
    };
    let mut any_per_point_arc = false;
    let mut offset = 48;
    let mut previous_bytes = 0;
    for _ in 0..figure_count {
        let data = Bytes(bytes.0.get(offset..).ok_or(MALFORMED)?);
        if data.0.len() < 40 || data.word(0)? != previous_bytes {
            return Err(MALFORMED);
        }
        let flags = data.word(4)?;
        let count = data.word(8)? as usize;
        let figure_bytes = data.word(12)?;
        let start = data.point(16)?;
        let last = data.word(32)? as usize;
        if flags & !0x1f != 0
            || data.word(36)? != 0
            || count > MAX_PATH_RECORDS
            || figure_bytes < 40
        {
            return Err(MALFORMED);
        }
        let data = Bytes(data.0.get(..figure_bytes as usize).ok_or(MALFORMED)?);
        let mut current = start;
        let mut figure = Figure {
            analytic: Vec::new(),
            point_guidelines: Vec::new(),
            edges: Vec::new(),
            per_point_arc: false,
            per_point_supported: true,
        };
        include(&mut computed, start);
        let mut at = 40;
        let mut previous = 0;
        let mut actual_last = 0;
        for _ in 0..count {
            actual_last = at;
            let size = parse_segment(
                Bytes(data.0.get(at..).ok_or(MALFORMED)?),
                previous,
                &mut current,
                &mut computed,
                &mut figure,
            )?;
            at += size;
            previous = u32::try_from(size).map_err(|_| MALFORMED)?;
        }
        if at != figure_bytes as usize || actual_last != last {
            return Err(MALFORMED);
        }
        if flags & FILLED != 0 {
            extend(&mut result.segments, &figure.analytic)?;
            extend(&mut result.per_point_segments, &figure.point_guidelines)?;
            any_per_point_arc |= figure.per_point_arc;
            result.per_point_supported &= figure.per_point_supported;
            if current != start {
                append(&mut result.segments, line(current, start))?;
                append(&mut result.per_point_segments, line(current, start))?;
            }
        }
        let closed = flags & CLOSED != 0;
        if closed && current != start {
            append(
                &mut figure.edges,
                StrokeEdge {
                    segment: line(current, start),
                    stroked: true,
                    smooth: 0,
                },
            )?;
        }
        split_strokes(&figure.edges, closed, &mut result.contours)?;
        offset = offset.checked_add(figure_bytes as usize).ok_or(MALFORMED)?;
        previous_bytes = figure_bytes;
    }
    if offset != bytes.0.len() {
        return Err(MALFORMED);
    }
    if !any_per_point_arc || !result.per_point_supported {
        result.per_point_segments = Vec::new();
    }
    if !recorded_bounds {
        result.bounds = computed.unwrap_or([0.0; 4]);
    }
    Ok(Arc::new(result))
}

fn parse_segment(
    data: Bytes<'_>,
    previous: u32,
    current: &mut Point,
    computed: &mut Option<[f64; 4]>,
    figure: &mut Figure,
) -> Result<usize> {
    let kind = data.word(0)?;
    let flags = data.word(4)?;
    if data.word(8)? != previous || flags & !0x3f != 0 {
        return Err(MALFORMED);
    }
    let stroked = flags & NO_STROKE == 0;
    let smooth = u8::from(flags & SMOOTH_JOIN != 0);
    if kind == 4 {
        let data = Bytes(data.0.get(..64).ok_or(MALFORMED)?);
        let large = data.word(12)?;
        let end = data.point(16)?;
        let radii = [data.double(32)?, data.double(40)?];
        let rotation = data.double(48)?;
        let sweep = data.word(56)?;
        if large > 1
            || sweep > 1
            || data.word(60)? != 0
            || !finite_f32(rotation)
            || radii
                .into_iter()
                .any(|radius| !finite_f32(radius) || radius < 0.0)
        {
            return Err(MALFORMED);
        }
        let request = arc::Endpoint {
            start: *current,
            end,
            radii: radii.map(|radius| radius as f32),
            degrees: rotation as f32,
            large: large != 0,
            clockwise: sweep != 0,
        };
        let mut stroke = line(*current, end);
        if let Some(segment) = request.resolve() {
            stroke = segment;
            append(&mut figure.analytic, segment)?;
            if let Some(cubics) = request.wpf_cubics() {
                extend(&mut figure.point_guidelines, cubics.as_slice())?;
                figure.per_point_arc = true;
            } else {
                append(&mut figure.point_guidelines, segment)?;
                figure.per_point_supported = false;
            }
            include(computed, segment.p0);
            include(computed, segment.p1);
            for point in arc::extrema(segment, request.degrees).into_iter().flatten() {
                include(computed, point);
            }
        } else if *current != end {
            append(&mut figure.analytic, stroke)?;
            append(&mut figure.point_guidelines, stroke)?;
            include(computed, stroke.p0);
            include(computed, stroke.p1);
        }
        append(
            &mut figure.edges,
            StrokeEdge {
                segment: stroke,
                stroked,
                smooth,
            },
        )?;
        *current = end;
        return Ok(64);
    }
    let (native, stride) = match kind {
        1 | 5 => (PATH_SEGMENT_LINE, 1),
        2 | 6 => (PATH_SEGMENT_CUBIC, 3),
        3 | 7 => (PATH_SEGMENT_QUADRATIC, 2),
        _ => return Err(MALFORMED),
    };
    let raw_count = data.word(12)? as usize;
    let count = if kind >= 5 {
        raw_count
    } else {
        if raw_count != 0 {
            return Err(MALFORMED);
        }
        stride
    };
    if count == 0 || count % stride != 0 {
        return Err(MALFORMED);
    }
    let size = 16usize
        .checked_add(count.checked_mul(16).ok_or(MALFORMED)?)
        .ok_or(MALFORMED)?;
    let data = Bytes(data.0.get(..size).ok_or(MALFORMED)?);
    let expanded = count / stride;
    figure
        .analytic
        .try_reserve(expanded)
        .map_err(|_| CAPACITY)?;
    figure
        .point_guidelines
        .try_reserve(expanded)
        .map_err(|_| CAPACITY)?;
    figure.edges.try_reserve(expanded).map_err(|_| CAPACITY)?;
    for index in (0..count).step_by(stride) {
        let mut points = [Point::default(); 4];
        points[0] = *current;
        include(computed, points[0]);
        for (next, point) in points[1..=stride].iter_mut().enumerate() {
            *point = data.point(16 + (index + next) * 16)?;
            include(computed, *point);
        }
        let [p0, p1, p2, p3] = points;
        let segment = PathSegment {
            p0,
            p1,
            p2,
            p3,
            kind: native,
            ..Default::default()
        };
        figure.analytic.push(segment);
        figure.point_guidelines.push(segment);
        figure.edges.push(StrokeEdge {
            segment,
            stroked,
            smooth,
        });
        *current = segment_end(segment);
    }
    Ok(size)
}

fn include(extent: &mut Option<[f64; 4]>, Point { x, y }: Point) {
    let (x, y) = (f64::from(x), f64::from(y));
    let bounds = extent.get_or_insert([x, y, x, y]);
    if x < bounds[0] {
        bounds[0] = x;
    }
    if y < bounds[1] {
        bounds[1] = y;
    }
    if x > bounds[2] {
        bounds[2] = x;
    }
    if y > bounds[3] {
        bounds[3] = y;
    }
}

fn split_strokes(
    edges: &[StrokeEdge],
    closed: bool,
    output: &mut Vec<StrokeContour>,
) -> Result<()> {
    if edges.is_empty() {
        return Ok(());
    }
    let gap = edges.iter().position(|edge| !edge.stroked);
    if closed && gap.is_none() {
        return append(output, contour(edges, 0, edges.len(), true, false, false)?);
    }
    let shift = if closed {
        (gap.ok_or(MALFORMED)? + 1) % edges.len()
    } else {
        0
    };
    let mut cursor = 0;
    let stroked = |index: usize| edges[(shift + index) % edges.len()].stroked;
    while cursor < edges.len() {
        while cursor < edges.len() && !stroked(cursor) {
            cursor += 1;
        }
        let first = cursor;
        while cursor < edges.len() && stroked(cursor) {
            cursor += 1;
        }
        if cursor != first {
            append(
                output,
                contour(
                    edges,
                    shift + first,
                    cursor - first,
                    false,
                    closed || first != 0,
                    closed || cursor != edges.len(),
                )?,
            )?;
        }
    }
    Ok(())
}

fn contour(
    edges: &[StrokeEdge],
    first: usize,
    count: usize,
    closed: bool,
    start_uses_dash_cap: bool,
    end_uses_dash_cap: bool,
) -> Result<StrokeContour> {
    let mut result = StrokeContour {
        points: reserve(count + usize::from(!closed))?,
        segments: reserve(count)?,
        smooth_joins: reserve(count)?,
        closed,
        start_uses_dash_cap,
        end_uses_dash_cap,
    };
    result.points.push(edges[first % edges.len()].segment.p0);
    for (index, edge) in (0..count)
        .map(|k| edges[(first + k) % edges.len()])
        .enumerate()
    {
        result.segments.push(edge.segment);
        result.smooth_joins.push(edge.smooth);
        if !closed || index + 1 < count {
            result.points.push(segment_end(edge.segment));
        }
    }
    Ok(result)
}
