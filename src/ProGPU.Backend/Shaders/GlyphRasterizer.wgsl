// Algorithm: Rasterize glyph coverage with 8x8 supersampling, sharing analytic line, quadratic, and cubic winding intersections across each eight-sample row.
// Time complexity: O(R*S + A) per texel for R=8 sample rows, A=64 anti-aliasing samples, and S outline segments.
// Space complexity: O(R) fixed vector-lane winding storage plus O(S) read-only segment bandwidth and one packed u32 output write per four R8 texels; no dynamically indexed private arrays are used.
// Join opposite crossing directions before accumulation so FXC need not inline
// the same vector update twice. Original admission and arithmetic stay ordered.
const CURVE_ROOT_STEPS: u32 = 8u;

struct GlyphUniforms {
    xStart: f32,
    yStart: f32,
    scale: f32,
    glyphIndex: u32,
    outputOffsetWords: u32,
    outputRowWords: u32,
    width: u32,
    height: u32,
    subpixelX: f32,
    atlasX: f32,
    atlasY: f32,
    _pad2: f32,
};

struct GlyphRecord {
    startSegment: u32,
    segmentCount: u32,
    minX: f32,
    minY: f32,
    maxX: f32,
    maxY: f32,
    _pad0: u32,
    _pad1: u32,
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

@group(0) @binding(0) var<uniform> uniforms: GlyphUniforms;
@group(0) @binding(1) var<storage, read> glyphRecords: array<GlyphRecord>;
@group(0) @binding(2) var<storage, read> segments: array<Segment>;
@group(0) @binding(3) var<storage, read_write> coverageOutput: array<u32>;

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
// y - sample_y is zero. Closed-form roots lose the crossings of nearly straight
// curves to rounding, which leaves a row's winding open and draws a line across
// the whole glyph. The curve is split where it turns in y instead: whether a part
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

fn glyph_sample_x(pixel_x: f32, lane: u32) -> f32 {
    let dx = 0.0625 + f32(lane) * 0.125;
    return (
        pixel_x + dx - uniforms.subpixelX) /
        uniforms.scale;
}

fn accumulate_crossing(
    intersect_x: f32,
    direction: i32,
    sample_xs: SampleRow,
    windings: ptr<function, WindingRow>
) {
    let direction4 = vec4<i32>(direction);
    (*windings).low = (*windings).low + select(
        vec4<i32>(0),
        direction4,
        sample_xs.low < vec4<f32>(intersect_x));
    (*windings).high = (*windings).high + select(
        vec4<i32>(0),
        direction4,
        sample_xs.high < vec4<f32>(intersect_x));
}

fn accumulate_winding_row(
    sample_y: f32,
    sample_xs: SampleRow,
    record: GlyphRecord,
    windings: ptr<function, WindingRow>
) {
    let endIdx = record.startSegment + record.segmentCount;
    for (var i: u32 = record.startSegment; i < endIdx; i = i + 1u) {
        let seg = segments[i];
        if (seg.segmentType == 0u) {
            // Line Segment from A to B
            let A = seg.p0;
            let B = seg.p1;
            if (A.y == B.y) {
                continue;
            }
            let upward = A.y <= sample_y;
            if (select(B.y <= sample_y, B.y > sample_y, upward)) {
                let t = (sample_y - A.y) / (B.y - A.y);
                let intersectX = A.x + t * (B.x - A.x);
                accumulate_crossing(intersectX, select(-1, 1, upward),
                    sample_xs, windings);
            }
        } else if (seg.segmentType == 1u) {
            // Quadratic Bezier from A to C with control point B
            let A = seg.p0;
            let B = seg.p1;
            let C = seg.p2;

            let a = A.y - 2.0 * B.y + C.y;
            let b = 2.0 * (B.y - A.y);
            let c = A.y - sample_y;

            let roots = solve_quadratic(a, b, c);

            for (var r: u32 = 0u; r < roots.count; r = r + 1u) {
                let t = quadratic_root_at(roots, r);
                if (t >= -0.01 && t <= 1.01) {
                    let t_eval = clamp(t, 0.00001, 0.99999);
                    let omt_eval = 1.0 - t_eval;
                    let deriv_y = 2.0 * omt_eval * (B.y - A.y) + 2.0 * t_eval * (C.y - B.y);

                    var is_valid = false;
                    if (t < 0.005) {
                        if (deriv_y > 0.0) {
                            is_valid = (sample_y >= A.y);
                        } else if (deriv_y < 0.0) {
                            is_valid = (sample_y < A.y);
                        }
                    } else if (t > 0.995) {
                        if (deriv_y > 0.0) {
                            is_valid = (sample_y < C.y);
                        } else if (deriv_y < 0.0) {
                            is_valid = (sample_y >= C.y);
                        }
                    } else {
                        is_valid = true;
                    }

                    if (is_valid) {
                        let tc = clamp(t, 0.0, 1.0);
                        let omt = 1.0 - tc;
                        let x_t = omt * omt * A.x + 2.0 * omt * tc * B.x + tc * tc * C.x;
                        if (deriv_y > 0.0 || deriv_y < 0.0) {
                            accumulate_crossing(x_t, select(-1, 1, deriv_y > 0.0),
                                sample_xs, windings);
                        }
                    }
                }
            }
        } else if (seg.segmentType == 2u) {
            let A = seg.p0;
            let D_pt = seg.p3;
            let ky = vec4<f32>(A.y, seg.p1.y, seg.p2.y, D_pt.y) - vec4<f32>(sample_y);
            if (all(ky < vec4<f32>(0.0)) || all(ky > vec4<f32>(0.0))) {
                continue;
            }
            let kx = vec4<f32>(A.x, seg.p1.x, seg.p2.x, D_pt.x);

            // At most three monotone parts. The ends of the curve are compared
            // as the ends of a line are: upward [0,1), downward (0,1].
            let turns = cubic_turns(ky);
            var start = 0.0;
            var start_below = A.y <= sample_y;
            for (var part = 0u; part < 3u; part = part + 1u) {
                let is_last = part == 2u;
                let end = select(select(turns.x, turns.y, part == 1u), 1.0, is_last);
                if (end <= start) {
                    continue;
                }
                let end_below = select(cubic_value(ky, end) <= 0.0, D_pt.y <= sample_y, is_last);
                if (start_below != end_below) {
                    // An end of the curve that lies on the row is the crossing
                    // itself, as it is for a line.
                    var t = cubic_root_between(ky, start, end, start_below);
                    if (start == 0.0 && ky.x == 0.0) {
                        t = 0.0;
                    } else if (is_last && ky.w == 0.0) {
                        t = 1.0;
                    }
                    accumulate_crossing(cubic_value(kx, t), select(-1, 1, start_below),
                        sample_xs, windings);
                }
                start = end;
                start_below = end_below;
            }
        }
    }
}

fn glyph_sample_row(px: f32) -> SampleRow {
    return SampleRow(
        vec4<f32>(
            glyph_sample_x(px, 0u),
            glyph_sample_x(px, 1u),
            glyph_sample_x(px, 2u),
            glyph_sample_x(px, 3u)),
        vec4<f32>(
            glyph_sample_x(px, 4u),
            glyph_sample_x(px, 5u),
            glyph_sample_x(px, 6u),
            glyph_sample_x(px, 7u)));
}

fn glyph_row_coverage_byte(sample_xs: SampleRow, py: f32, record: GlyphRecord) -> u32 {
    var covered_samples = 0u;

    // Fixed 8x8 sampling matches the previous quality policy exactly. Curve roots
    // depend on sample y, not sample x, so one row traversal serves all eight x taps.
    for (var sample_y = 0u; sample_y < 8u; sample_y = sample_y + 1u) {
        let dy = 0.0625 + f32(sample_y) * 0.125;
        let glyph_y = -(py + dy) / uniforms.scale;
        var windings = WindingRow(vec4<i32>(0), vec4<i32>(0));
        accumulate_winding_row(glyph_y, sample_xs, record, &windings);
        let low_coverage = select(
            vec4<u32>(0),
            vec4<u32>(1),
            windings.low != vec4<i32>(0));
        let high_coverage = select(
            vec4<u32>(0),
            vec4<u32>(1),
            windings.high != vec4<i32>(0));
        covered_samples = covered_samples +
            low_coverage.x + low_coverage.y +
            low_coverage.z + low_coverage.w +
            high_coverage.x + high_coverage.y +
            high_coverage.z + high_coverage.w;
    }

    return min(255u, u32(round(f32(covered_samples) * 3.984375)));
}

fn glyph_coverage_byte(x: u32, y: u32) -> u32 {
    let record = glyphRecords[uniforms.glyphIndex];
    let px = uniforms.xStart + f32(x);
    let py = uniforms.yStart + f32(y);
    return glyph_row_coverage_byte(glyph_sample_row(px), py, record);
}

// Four adjacent pixels are packed by one invocation so the storage buffer has
// the exact byte layout required by WebGPU copyBufferToTexture for R8Unorm.
@compute @workgroup_size(16, 16)
fn cs_main(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let wordX = global_id.x;
    let y = global_id.y;
    let firstX = wordX * 4u;
    if (firstX >= uniforms.width || y >= uniforms.height) {
        return;
    }

    var coverageWord = 0u;
    for (var lane = 0u; lane < 4u; lane = lane + 1u) {
        let x = firstX + lane;
        if (x < uniforms.width) {
            coverageWord = coverageWord | (glyph_coverage_byte(x, y) << (lane * 8u));
        }
    }

    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

// The fragment entry is the same per-pixel algorithm without compute-only
// storage writes. A three-vertex viewport-local triangle writes coverage
// directly into the retained R8 atlas on adapters whose compute profile is
// rejected, avoiding CPU readback, repacking, and upload.
@vertex
fn vs_raster_fallback(@builtin(vertex_index) vertex_index: u32) ->
    @builtin(position) vec4<f32> {
    var position = vec2<f32>(-1.0, -1.0);
    if (vertex_index == 1u) {
        position = vec2<f32>(3.0, -1.0);
    } else if (vertex_index == 2u) {
        position = vec2<f32>(-1.0, 3.0);
    }
    return vec4<f32>(position, 0.0, 1.0);
}

@fragment
fn fs_raster_fallback(@builtin(position) position: vec4<f32>) ->
    @location(0) vec4<f32> {
    let local_x = u32(position.x - uniforms.atlasX);
    let local_y = u32(position.y - uniforms.atlasY);
    let coverage = f32(glyph_coverage_byte(local_x, local_y)) / 255.0;
    return vec4<f32>(coverage, 0.0, 0.0, 1.0);
}
