// Algorithm: Rasterize ordinary or bounded postfix path-expression coverage by supersampling each atlas texel and applying analytic winding tests. Driver-sensitive translated overlaps rasterize one full 64-sample mask per leaf in phase batches, then evaluate the original postfix program before the single R8 coverage average.
// Time complexity: O(A*(S+N)) per expression texel for A anti-aliasing samples, total leaf segment visits S, and N postfix instructions; ordinary paths are O(A*S).
// Space complexity: O(D) private expression-stack storage for depth D<=16. Split mask programs retain two u32 sample words per leaf texel. Exact signed-winding programs retain 64 i32-compatible words per leaf texel plus one two-word predicate mask until the bounded pack pass. Ordinary paths write one packed u32 per four R8 texels.
// Join opposite crossing directions before accumulation so FXC need not inline
// the same vector update twice. Original admission and arithmetic stay ordered.
const BOOLEAN_PROGRAM_FLAG: u32 = 0x80000000u;
const SIGNED_WINDING_PROGRAM_FLAG: u32 = 0x40000000u;
const BOOLEAN_EMPTY_TOKEN: u32 = 0x40000000u;
const WINDING_LEAF_TOKEN_FLAG: u32 = 0x20000000u;
const BOOLEAN_TOKEN_VALUE_MASK: u32 = 0x3fffffffu;
const BOOLEAN_LEAF_INDEX_MASK: u32 = 0x1fffffffu;
const MAX_BOOLEAN_STACK_DEPTH: u32 = 16u;
const CURVE_ROOT_STEPS: u32 = 8u;

struct PathUniforms {
    xStart: f32,
    yStart: f32,
    scaleX: f32,
    scaleY: f32,
    pathIndex: u32,
    outputOffsetWords: u32,
    outputRowWords: u32,
    width: u32,
    height: u32,
    sampleGrid: u32,
    pathIndexB: u32,
    pathOpKind: u32,
};

struct PathRecord {
    startSegment: u32,
    segmentCount: u32,
    minX: f32,
    minY: f32,
    maxX: f32,
    maxY: f32,
    fillRule: u32,
    _pad1: u32,
};

struct CoverageCombineUniforms {
    sourceOffsetWords: u32,
    sourceStrideWords: u32,
    sourceCount: u32,
    programIndex: u32,
    programCount: u32,
    destinationOffsetWords: u32,
    destinationRowWords: u32,
    width: u32,
    height: u32,
    sampleGrid: u32,
};

struct Segment {
    p0: vec2<f32>,
    p1: vec2<f32>,
    p2: vec2<f32>,
    p3: vec2<f32>,
    segmentType: u32,
    _pad0: u32,
    _pad1: u32,
    _pad2: u32,
};

@group(0) @binding(0) var<storage, read> pathUniforms: array<PathUniforms>;
@group(0) @binding(1) var<storage, read> pathRecords: array<PathRecord>;
@group(0) @binding(2) var<storage, read> segments: array<Segment>;
@group(0) @binding(3) var<storage, read_write> coverageOutput: array<u32>;
@group(0) @binding(4) var<storage, read> coverageCombineUniforms: array<CoverageCombineUniforms>;

struct QuadraticRoots {
    values: vec2<f32>,
    count: u32,
};

struct SampleRow {
    low: vec4<f32>,
    high: vec4<f32>,
};

struct WindingRow {
    low: vec4<i32>,
    high: vec4<i32>,
};

fn solve_quadratic(a: f32, b: f32, c: f32) -> QuadraticRoots {
    var result = QuadraticRoots(vec2<f32>(0.0), 0u);
    if (abs(a) < 0.00001) {
        if (abs(b) > 0.00001) {
            result.values.x = -c / b;
            result.count = 1u;
        }
    } else {
        let d = b * b - 4.0 * a * c;
        if (d == 0.0) {
            result.values.x = -b / (2.0 * a);
            result.count = 1u;
        } else {
            if (d > 0.0) {
                let sqrt_d = sqrt(d);
                result.values = vec2<f32>(
                    (-b - sqrt_d) / (2.0 * a),
                    (-b + sqrt_d) / (2.0 * a));
                result.count = 2u;
            }
        }
    }
    return result;
}

// A curve crosses the sample row where the cubic with these Bernstein values of
// y - sampleY is zero. Closed-form roots lose the crossings of nearly straight
// curves to rounding, which leaves a row's winding open and draws a line across
// the whole path. The curve is split where it turns in y instead: whether a part
// crosses the row follows from the side of its two ends alone, neighbouring parts
// share an end, and the ends of the curve are compared as those of a line are. The
// crossings of a closed contour therefore cancel whatever the rounding is.
fn cubic_value(k: vec4<f32>, t: f32) -> f32 {
    let s = 1.0 - t;
    return ((k.x * s + 3.0 * k.y * t) * s + 3.0 * k.z * t * t) * s + k.w * t * t * t;
}

// The parameters where the cubic turns, in order. One that is absent is 0.
fn cubic_turns(k: vec4<f32>) -> vec2<f32> {
    let d0 = k.y - k.x;
    let d1 = k.z - k.y;
    let d2 = k.w - k.z;
    let discriminant = d1 * d1 - d0 * d2;
    if (discriminant <= 0.0) {
        return vec2<f32>(0.0);
    }
    // Roots of d0 (1-t)^2 + 2 d1 t (1-t) + d2 t^2 as t / (1-t), without cancellation.
    let q = -(d1 + select(-1.0, 1.0, d1 >= 0.0) * sqrt(discriminant));
    var turns = vec2<f32>(0.0);
    if (q * d2 > 0.0) {
        turns.x = q / (q + d2);
    }
    if (q * d0 > 0.0) {
        turns.y = d0 / (d0 + q);
    }
    return vec2<f32>(min(turns.x, turns.y), max(turns.x, turns.y));
}

// The crossing between two parameters whose values lie on different sides of zero.
fn cubic_root_between(k: vec4<f32>, start: f32, end: f32, rising: bool) -> f32 {
    var low = start;
    var high = end;
    var t = 0.5 * (start + end);
    for (var step = 0u; step < CURVE_ROOT_STEPS; step = step + 1u) {
        let value = cubic_value(k, t);
        let before = (value <= 0.0) == rising;
        low = select(low, t, before);
        high = select(t, high, before);
        let s = 1.0 - t;
        let slope = 3.0 * ((k.y - k.x) * s * s + 2.0 * (k.z - k.y) * s * t + (k.w - k.z) * t * t);
        let next = t - value / select(slope, 1.0, slope == 0.0);
        t = select(0.5 * (low + high), next, slope != 0.0 && next >= low && next <= high);
    }
    return t;
}


fn quadratic_root_at(roots: QuadraticRoots, index: u32) -> f32 {
    if (index == 0u) {
        return roots.values.x;
    }
    return roots.values.y;
}

fn add_crossing(
    winding: ptr<function, WindingRow>,
    samplePositionsX: SampleRow,
    intersectX: f32,
    direction: i32) {
    let direction4 = vec4<i32>(direction);
    (*winding).low = (*winding).low + select(
        vec4<i32>(0),
        direction4,
        samplePositionsX.low < vec4<f32>(intersectX));
    (*winding).high = (*winding).high + select(
        vec4<i32>(0),
        direction4,
        samplePositionsX.high < vec4<f32>(intersectX));
}

// Compare the original line half-plane exactly when its endpoints and every
// sample lie on a bounded 1/16 grid. Division may round an on-edge sample to the
// other side, including at an original endpoint. Signed products and their
// difference fit i32: coordinates are at most 16383, deltas at most 32766.
// Other mappings retain the ordinary floating-point intersection below.
fn add_nonvertical_line_crossing(
    winding: ptr<function, WindingRow>,
    samples: SampleRow,
    sampleY: f32,
    a: vec2<f32>,
    b: vec2<f32>,
    direction: i32) {
    let qa = a * 16.0;
    let qb = b * 16.0;
    let qy = sampleY * 16.0;
    let qlow = samples.low * 16.0;
    let qhigh = samples.high * 16.0;
    let rangeAdmitted = all(abs(qa) <= vec2<f32>(16383.0)) &&
        all(abs(qb) <= vec2<f32>(16383.0)) && abs(qy) <= 16383.0 &&
        all(abs(qlow) <= vec4<f32>(16383.0)) &&
        all(abs(qhigh) <= vec4<f32>(16383.0));
    // Bound the candidate integer arithmetic even for an unadmitted mapping.
    // The original coordinates still decide admission and the floating result.
    let ia = vec2<i32>(clamp(qa, vec2<f32>(-16383.0), vec2<f32>(16383.0)));
    let ib = vec2<i32>(clamp(qb, vec2<f32>(-16383.0), vec2<f32>(16383.0)));
    let iy = i32(clamp(qy, -16383.0, 16383.0));
    let low = vec4<i32>(clamp(qlow, vec4<f32>(-16383.0), vec4<f32>(16383.0)));
    let high = vec4<i32>(clamp(qhigh, vec4<f32>(-16383.0), vec4<f32>(16383.0)));
    let exactAdmitted = rangeAdmitted && all(qa == vec2<f32>(ia)) &&
        all(qb == vec2<f32>(ib)) && qy == f32(iy) &&
        all(qlow == vec4<f32>(low)) && all(qhigh == vec4<f32>(high));
    let delta = ib - ia;
    let left = vec4<i32>(delta.x * (iy - ia.y));
    let rightLow = vec4<i32>(delta.y) * (low - vec4<i32>(ia.x));
    let rightHigh = vec4<i32>(delta.y) * (high - vec4<i32>(ia.x));
    var crossesLow = left < rightLow;
    var crossesHigh = left < rightHigh;
    if (direction > 0) {
        crossesLow = left > rightLow;
        crossesHigh = left > rightHigh;
    }
    // Keep admission in the selected result, not an early-return branch.
    // The latter faults in the ARM64 DX12/WARP ordinary Boolean pipeline.
    let t = (sampleY - a.y) / (b.y - a.y);
    let intersectX = a.x + t * (b.x - a.x);
    let lowCrossing = select(samples.low < vec4<f32>(intersectX), crossesLow, exactAdmitted);
    let highCrossing = select(samples.high < vec4<f32>(intersectX), crossesHigh, exactAdmitted);
    (*winding).low += select(vec4<i32>(0), vec4<i32>(direction), lowCrossing);
    (*winding).high += select(vec4<i32>(0), vec4<i32>(direction), highCrossing);
}

fn add_line_crossing(
    winding: ptr<function, WindingRow>,
    samples: SampleRow,
    sampleY: f32,
    a: vec2<f32>,
    b: vec2<f32>,
    direction: i32) {
    if (a.x == b.x) {
        // On an exactly vertical edge the admitted integer half-plane is the
        // same strict X comparison in either direction. Retain the original
        // floating expression: extreme finite Y coordinates can overflow its
        // intermediate subtraction, and must not acquire a new crossing.
        let t = (sampleY - a.y) / (b.y - a.y);
        let intersectX = a.x + t * (b.x - a.x);
        add_crossing(winding, samples, intersectX, direction);
    } else {
        add_nonvertical_line_crossing(winding, samples, sampleY, a, b, direction);
    }
}

fn winding_is_inside(winding: i32, fill_rule: u32) -> bool {
    return select(
        winding != 0,
        abs(winding) % 2 == 1,
        fill_rule == 1u);
}

fn add_arc_crossing(
    dx: f32,
    sample_y: f32,
    center: vec2<f32>,
    rx: f32,
    ry: f32,
    delta_theta: f32,
    cos_phi: f32,
    sin_phi: f32,
    start_unit: vec2<f32>,
    end_unit: vec2<f32>,
    sample_positions_x: SampleRow,
    winding: ptr<function, WindingRow>) {
    let intersect_x = center.x + dx;
    let dy = sample_y - center.y;
    let local_x = dx * cos_phi + dy * sin_phi;
    let local_y = -dx * sin_phi + dy * cos_phi;
    let unit = vec2<f32>(local_x / rx, local_y / ry);
    let counter_clockwise_start = select(
        end_unit,
        start_unit,
        delta_theta > 0.0);
    let counter_clockwise_end = select(
        start_unit,
        end_unit,
        delta_theta > 0.0);
    let start_cross =
        counter_clockwise_start.x * unit.y -
        counter_clockwise_start.y * unit.x;
    let end_cross =
        unit.x * counter_clockwise_end.y -
        unit.y * counter_clockwise_end.x;
    let sweep = abs(delta_theta);
    let pi = 3.141592653589793;
    let pi2 = 6.283185307179586;
    let epsilon = 0.00001;
    let within_sweep = select(
        start_cross >= -epsilon && end_cross >= -epsilon,
        start_cross >= -epsilon || end_cross >= -epsilon,
        sweep > pi) || sweep >= pi2 - epsilon;
    if (!within_sweep || sweep <= epsilon) {
        return;
    }
    let start_distance = unit - start_unit;
    let end_distance = unit - end_unit;
    let at_start = dot(start_distance, start_distance) <= epsilon * epsilon;
    let at_end = dot(end_distance, end_distance) <= epsilon * epsilon;

    let deriv_y = delta_theta *
        (-rx * unit.y * sin_phi +
            ry * unit.x * cos_phi);

    // Preserve direction-aware half-open path intervals: upward [0,1),
    // downward (0,1].
    if ((deriv_y > 0.0 && !at_end) || (deriv_y < 0.0 && !at_start)) {
        add_crossing(winding, sample_positions_x, intersect_x,
            select(-1, 1, deriv_y > 0.0));
    }
}

fn path_sample_x(
    pixel_x: f32,
    lane: u32,
    sample_grid: u32,
    scale_x: f32) -> f32 {
    let sample_offset_x =
        (f32(lane) + 0.5) / f32(sample_grid);
    return (pixel_x + sample_offset_x) / scale_x;
}

// One segment's crossings of one sample row, added to the row's winding.
// The order of segments does not change the integer winding sums.
fn add_segment_winding(
    winding: ptr<function, WindingRow>,
    seg: Segment,
    samplePositionsX: SampleRow,
    sampleY: f32,
    linearOnly: bool,
    cubicOnly: bool) {
    if (linearOnly || seg.segmentType == 0u) {
        let A = seg.p0;
        let B = seg.p1;
        if (A.y == B.y) {
            return;
        }
        let upward = A.y <= sampleY;
        if (select(B.y <= sampleY, B.y > sampleY, upward)) {
            add_line_crossing(winding, samplePositionsX, sampleY, A, B,
                select(-1, 1, upward));
        }
    } else if (!cubicOnly && seg.segmentType == 1u) {
        let A = seg.p0;
        let B = seg.p1;
        let C = seg.p2;
        if (sampleY < min(A.y, min(B.y, C.y)) ||
            sampleY > max(A.y, max(B.y, C.y))) {
            return;
        }

        let a = A.y - 2.0 * B.y + C.y;
        let b = 2.0 * (B.y - A.y);
        let c = A.y - sampleY;

        let roots = solve_quadratic(a, b, c);

        // A quadratic contributes at most two roots, so this loop is fixed
        // and does not depend on path size or zoom.
        for (var r: u32 = 0u; r < roots.count; r = r + 1u) {
            let t = quadratic_root_at(roots, r);
            if (t >= -0.01 && t <= 1.01) {
                let t_eval = clamp(t, 0.00001, 0.99999);
                let omt_eval = 1.0 - t_eval;
                let deriv_y = 2.0 * omt_eval * (B.y - A.y) + 2.0 * t_eval * (C.y - B.y);

                var is_valid = false;
                if (t < 0.005) {
                    if (deriv_y > 0.0) {
                        is_valid = (sampleY >= A.y);
                    } else if (deriv_y < 0.0) {
                        is_valid = (sampleY < A.y);
                    }
                } else if (t > 0.995) {
                    if (deriv_y > 0.0) {
                        is_valid = (sampleY < C.y);
                    } else if (deriv_y < 0.0) {
                        is_valid = (sampleY >= C.y);
                    }
                } else {
                    is_valid = true;
                }

                if (is_valid) {
                    let tc = clamp(t, 0.0, 1.0);
                    let omt = 1.0 - tc;
                    let x_t = omt * omt * A.x + 2.0 * omt * tc * B.x + tc * tc * C.x;
                    if (deriv_y > 0.0 || deriv_y < 0.0) {
                        add_crossing(winding, samplePositionsX, x_t,
                            select(-1, 1, deriv_y > 0.0));
                    }
                }
            }
        }
    } else if (!cubicOnly && seg.segmentType == 4u) {
        let A = seg.p0;
        let B = seg.p1;
        let C = seg.p2;
        let weight = bitcast<f32>(seg._pad0);

        // Solve Ny(t) - sampleY*W(t) in the power basis. Positive
        // weights keep W(t) positive throughout the segment.
        let ay = A.y - sampleY;
        let by = B.y - sampleY;
        let cy = C.y - sampleY;
        let a = ay - 2.0 * weight * by + cy;
        let b = 2.0 * (weight * by - ay);
        let c = ay;
        let coefficient_scale = max(max(abs(a), abs(b)), abs(c));
        let roots = solve_quadratic(
            a / max(coefficient_scale, 1.0e-30),
            b / max(coefficient_scale, 1.0e-30),
            c / max(coefficient_scale, 1.0e-30));

        for (var r: u32 = 0u; r < roots.count; r = r + 1u) {
            let t = quadratic_root_at(roots, r);
            if (t >= -0.01 && t <= 1.01) {
                let t_eval = clamp(t, 0.00001, 0.99999);
                let omt_eval = 1.0 - t_eval;
                let numerator_y = omt_eval * omt_eval * A.y
                    + 2.0 * weight * omt_eval * t_eval * B.y
                    + t_eval * t_eval * C.y;
                let denominator = omt_eval * omt_eval
                    + 2.0 * weight * omt_eval * t_eval
                    + t_eval * t_eval;
                let numerator_derivative_y =
                    2.0 * omt_eval * (weight * B.y - A.y)
                    + 2.0 * t_eval * (C.y - weight * B.y);
                let denominator_derivative =
                    2.0 * omt_eval * (weight - 1.0)
                    + 2.0 * t_eval * (1.0 - weight);
                let deriv_y = numerator_derivative_y * denominator
                    - numerator_y * denominator_derivative;

                // Preserve the direction-aware half-open intervals exactly:
                // upward [0,1), downward (0,1].
                var is_valid = false;
                if (t < 0.005) {
                    if (deriv_y > 0.0) {
                        is_valid = (sampleY >= A.y);
                    } else if (deriv_y < 0.0) {
                        is_valid = (sampleY < A.y);
                    }
                } else if (t > 0.995) {
                    if (deriv_y > 0.0) {
                        is_valid = (sampleY < C.y);
                    } else if (deriv_y < 0.0) {
                        is_valid = (sampleY >= C.y);
                    }
                } else {
                    is_valid = true;
                }

                if (is_valid) {
                    let tc = clamp(t, 0.0, 1.0);
                    let omt = 1.0 - tc;
                    let rational_denominator = omt * omt
                        + 2.0 * weight * omt * tc
                        + tc * tc;
                    let x_t = (omt * omt * A.x
                        + 2.0 * weight * omt * tc * B.x
                        + tc * tc * C.x) / rational_denominator;
                    if (deriv_y > 0.0 || deriv_y < 0.0) {
                        add_crossing(winding, samplePositionsX, x_t,
                            select(-1, 1, deriv_y > 0.0));
                    }
                }
            }
        }
    } else if (seg.segmentType == 2u || (!cubicOnly && seg.segmentType == 5u)) {
        let A = seg.p0;
        let D_pt = seg.p3;
        let hull = vec4<f32>(A.y, seg.p1.y, seg.p2.y, D_pt.y);
        if (all(hull < vec4<f32>(sampleY)) || all(hull > vec4<f32>(sampleY))) {
            return;
        }
        let rational = !cubicOnly && seg.segmentType == 5u;
        let weight1 = select(1.0, bitcast<f32>(seg._pad0), rational);
        let weight2 = select(1.0, bitcast<f32>(seg._pad1), rational);

        // Homogeneous numerators of x and of y - sampleY, and the denominator.
        // Polynomial cubics are the unit-weight case. Positive weights keep the
        // denominator positive, so the zeros of the y numerator are the
        // crossings of a rational cubic too.
        let kx = vec4<f32>(A.x, weight1 * seg.p1.x, weight2 * seg.p2.x, D_pt.x);
        let ky = vec4<f32>(
            A.y - sampleY,
            weight1 * (seg.p1.y - sampleY),
            weight2 * (seg.p2.y - sampleY),
            D_pt.y - sampleY);
        let kw = vec4<f32>(1.0, weight1, weight2, 1.0);

        // At most three monotone parts, so the loop is fixed and independent
        // of path size, zoom, and control geometry. The ends of the curve are
        // compared as the ends of a line are: upward [0,1), downward (0,1].
        let turns = cubic_turns(ky);
        var start = 0.0;
        var startBelow = A.y <= sampleY;
        for (var part = 0u; part < 3u; part = part + 1u) {
            let isLast = part == 2u;
            let end = select(select(turns.x, turns.y, part == 1u), 1.0, isLast);
            if (end <= start) {
                continue;
            }
            let endBelow = select(cubic_value(ky, end) <= 0.0, D_pt.y <= sampleY, isLast);
            if (startBelow != endBelow) {
                // An end of the curve that lies on the row is the crossing itself,
                // as it is for a line.
                var t = cubic_root_between(ky, start, end, startBelow);
                if (start == 0.0 && ky.x == 0.0) {
                    t = 0.0;
                } else if (isLast && ky.w == 0.0) {
                    t = 1.0;
                }
                add_crossing(winding, samplePositionsX,
                    cubic_value(kx, t) / cubic_value(kw, t),
                    select(-1, 1, startBelow));
            }
            start = end;
            startBelow = endBelow;
        }
    } else if (!cubicOnly && seg.segmentType == 3u) {
        let p0 = seg.p0;
        let p1 = seg.p1;
        let center = seg.p2;
        let r = seg.p3;
        let rx = r.x;
        let ry = r.y;

        let delta_theta = bitcast<f32>(seg._pad1);
        let phi = bitcast<f32>(seg._pad2);

        let cos_phi = cos(phi);
        let sin_phi = sin(phi);
        let start_delta = p0 - center;
        let end_delta = p1 - center;
        let start_unit = vec2<f32>(
            (start_delta.x * cos_phi + start_delta.y * sin_phi) / rx,
            (-start_delta.x * sin_phi + start_delta.y * cos_phi) / ry);
        let end_unit = vec2<f32>(
            (end_delta.x * cos_phi + end_delta.y * sin_phi) / rx,
            (-end_delta.x * sin_phi + end_delta.y * cos_phi) / ry);

        let dy = sampleY - center.y;

        let rx2 = rx * rx;
        let ry2 = ry * ry;

        let A_val = (cos_phi * cos_phi) / rx2 + (sin_phi * sin_phi) / ry2;
        let B_val = 2.0 * dy * cos_phi * sin_phi * (1.0 / rx2 - 1.0 / ry2);
        let C_val = dy * dy * ((sin_phi * sin_phi) / rx2 + (cos_phi * cos_phi) / ry2) - 1.0;

        let discriminant = B_val * B_val - 4.0 * A_val * C_val;
        if (discriminant >= 0.0) {
            let sqrt_d = sqrt(discriminant);
            let dx1 = (-B_val - sqrt_d) / (2.0 * A_val);
            let dx2 = (-B_val + sqrt_d) / (2.0 * A_val);

            add_arc_crossing(
                dx1,
                sampleY,
                center,
                rx,
                ry,
                delta_theta,
                cos_phi,
                sin_phi,
                start_unit,
                end_unit,
                samplePositionsX,
                winding);
            add_arc_crossing(
                dx2,
                sampleY,
                center,
                rx,
                ry,
                delta_theta,
                cos_phi,
                sin_phi,
                start_unit,
                end_unit,
                samplePositionsX,
                winding);
        }
    }
}

// linearOnly is true only behind the complete line-kind admission gate.
// cubicOnly admits only lines and polynomial cubics after complete kind checks.
// Every entry retains original crossing order, roots, half-open Y endpoints,
// sample positions and integer winding; the ordinary wrapper admits all curves.
fn row_winding_classified(
    pixelX: f32,
    sampleY: f32,
    sampleGrid: u32,
    scaleX: f32,
    record: PathRecord,
    linearOnly: bool,
    cubicOnly: bool) -> WindingRow {
    let firstSampleX = path_sample_x(
        pixelX,
        0u,
        sampleGrid,
        scaleX);
    let lastSampleX = path_sample_x(
        pixelX,
        sampleGrid - 1u,
        sampleGrid,
        scaleX);
    if (sampleY < record.minY || sampleY > record.maxY ||
        lastSampleX < record.minX || firstSampleX > record.maxX) {
        return WindingRow(vec4<i32>(0), vec4<i32>(0));
    }
    var winding = WindingRow(vec4<i32>(0), vec4<i32>(0));
    let samplePositionsX = SampleRow(
        vec4<f32>(
            path_sample_x(pixelX, 0u, sampleGrid, scaleX),
            path_sample_x(pixelX, 1u, sampleGrid, scaleX),
            path_sample_x(pixelX, 2u, sampleGrid, scaleX),
            path_sample_x(pixelX, 3u, sampleGrid, scaleX)),
        vec4<f32>(
            path_sample_x(pixelX, 4u, sampleGrid, scaleX),
            path_sample_x(pixelX, 5u, sampleGrid, scaleX),
            path_sample_x(pixelX, 6u, sampleGrid, scaleX),
            path_sample_x(pixelX, 7u, sampleGrid, scaleX)));

    let endIdx = record.startSegment + record.segmentCount;
    for (var i: u32 = record.startSegment; i < endIdx; i = i + 1u) {
        add_segment_winding(&winding, segments[i], samplePositionsX, sampleY,
            linearOnly, cubicOnly);
    }

    return winding;
}

fn row_winding_impl(
    pixelX: f32, sampleY: f32, sampleGrid: u32, scaleX: f32,
    record: PathRecord, linearOnly: bool) -> WindingRow {
    return row_winding_classified(pixelX, sampleY, sampleGrid, scaleX,
        record, linearOnly, false);
}

fn row_winding(
    pixelX: f32,
    sampleY: f32,
    sampleGrid: u32,
    scaleX: f32,
    record: PathRecord) -> WindingRow {
    return row_winding_impl(pixelX, sampleY, sampleGrid, scaleX, record, false);
}

fn winding_row_coverage_mask(
    winding: WindingRow,
    sampleGrid: u32,
    fillRule: u32) -> u32 {
    var covered = 0u;
    covered = covered | select(
        0u, 1u << 0u,
        sampleGrid > 0u &&
            winding_is_inside(winding.low.x, fillRule));
    covered = covered | select(
        0u, 1u << 1u,
        sampleGrid > 1u &&
            winding_is_inside(winding.low.y, fillRule));
    covered = covered | select(
        0u, 1u << 2u,
        sampleGrid > 2u &&
            winding_is_inside(winding.low.z, fillRule));
    covered = covered | select(
        0u, 1u << 3u,
        sampleGrid > 3u &&
            winding_is_inside(winding.low.w, fillRule));
    covered = covered | select(
        0u, 1u << 4u,
        sampleGrid > 4u &&
            winding_is_inside(winding.high.x, fillRule));
    covered = covered | select(
        0u, 1u << 5u,
        sampleGrid > 5u &&
            winding_is_inside(winding.high.y, fillRule));
    covered = covered | select(
        0u, 1u << 6u,
        sampleGrid > 6u &&
            winding_is_inside(winding.high.z, fillRule));
    covered = covered | select(
        0u, 1u << 7u,
        sampleGrid > 7u &&
            winding_is_inside(winding.high.w, fillRule));
    return covered;
}

fn row_coverage_mask_impl(
    pixelX: f32,
    sampleY: f32,
    sampleGrid: u32,
    scaleX: f32,
    record: PathRecord,
    linearOnly: bool) -> u32 {
    return winding_row_coverage_mask(
        row_winding_impl(pixelX, sampleY, sampleGrid, scaleX, record, linearOnly),
        sampleGrid,
        record.fillRule);
}

fn row_coverage_mask(
    pixelX: f32, sampleY: f32, sampleGrid: u32,
    scaleX: f32, record: PathRecord) -> u32 {
    return row_coverage_mask_impl(pixelX, sampleY, sampleGrid, scaleX, record, false);
}

fn combine_coverage_masks(maskA: u32, maskB: u32, pathOpKind: u32) -> u32 {
    switch pathOpKind {
        case 1u: { return maskA & ~maskB; }
        case 2u: { return maskA & maskB; }
        case 3u: { return maskA | maskB; }
        case 4u: { return maskA ^ maskB; }
        case 5u: { return maskB & ~maskA; }
        default: { return maskA; }
    }
}

fn boolean_program_row_coverage_mask_impl(
    pixelX: f32,
    sampleY: f32,
    sampleGrid: u32,
    scaleX: f32,
    pathIndex: u32,
    programIndex: u32,
    encodedProgramCount: u32,
    linearOnly: bool) -> u32 {
    var stack: array<u32, 16>;
    var stackCount = 0u;
    let programCount = encodedProgramCount & ~BOOLEAN_PROGRAM_FLAG;
    for (var instructionIndex = 0u;
         instructionIndex < programCount;
         instructionIndex = instructionIndex + 1u) {
        let token = pathRecords[programIndex + instructionIndex].startSegment;
        if ((token & BOOLEAN_PROGRAM_FLAG) != 0u) {
            if (stackCount < 2u) {
                return 0u;
            }

            let maskB = stack[stackCount - 1u];
            let maskA = stack[stackCount - 2u];
            stackCount = stackCount - 1u;
            stack[stackCount - 1u] = combine_coverage_masks(
                maskA,
                maskB,
                token & BOOLEAN_TOKEN_VALUE_MASK);
        } else {
            if (stackCount >= MAX_BOOLEAN_STACK_DEPTH) {
                return 0u;
            }

            var mask = 0u;
            if (token != BOOLEAN_EMPTY_TOKEN) {
                let record = pathRecords[pathIndex + token];
                mask = row_coverage_mask_impl(
                    pixelX,
                    sampleY,
                    sampleGrid,
                    scaleX,
                    record, linearOnly);
            }
            stack[stackCount] = mask;
            stackCount = stackCount + 1u;
        }
    }

    return select(0u, stack[0], stackCount == 1u);
}

fn boolean_program_row_coverage_mask(
    pixelX: f32, sampleY: f32, sampleGrid: u32, scaleX: f32,
    pathIndex: u32, programIndex: u32, encodedProgramCount: u32) -> u32 {
    return boolean_program_row_coverage_mask_impl(pixelX, sampleY, sampleGrid,
        scaleX, pathIndex, programIndex, encodedProgramCount, false);
}

fn winding_fill_predicate(
    winding: WindingRow,
    fillRule: u32) -> WindingRow {
    return WindingRow(
        select(
            vec4<i32>(0),
            vec4<i32>(1),
            select(
                winding.low != vec4<i32>(0),
                abs(winding.low) % vec4<i32>(2) == vec4<i32>(1),
                fillRule == 1u)),
        select(
            vec4<i32>(0),
            vec4<i32>(1),
            select(
                winding.high != vec4<i32>(0),
                abs(winding.high) % vec4<i32>(2) == vec4<i32>(1),
                fillRule == 1u)));
}
