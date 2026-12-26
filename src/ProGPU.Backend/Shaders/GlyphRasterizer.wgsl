// Algorithm: Rasterize glyph coverage with 8x8 supersampling, sharing analytic line, quadratic, and cubic winding intersections across each eight-sample row.
// Time complexity: O(R*S + A) per texel for R=8 sample rows, A=64 anti-aliasing samples, and S outline segments.
// Space complexity: O(R) fixed vector-lane winding storage plus O(S) read-only segment bandwidth and one packed u32 output write per four R8 texels; no dynamically indexed private arrays are used.
// Join opposite crossing directions before accumulation so FXC need not inline
// the same vector update twice. Original admission and arithmetic stay ordered.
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
@group(0) @binding(5) var<storage, read> rasterUniforms: array<GlyphUniforms>;

struct QuadraticRoots {
    values: vec2<f32>,
    count: u32,
};

struct CubicRoots {
    values: vec3<f32>,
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

fn cbrt(x: f32) -> f32 {
    if (x == 0.0) {
        return 0.0;
    }
    if (x < 0.0) {
        return -pow(-x, 1.0 / 3.0);
    }
    return pow(x, 1.0 / 3.0);
}

fn solve_cubic(a_in: f32, b_in: f32, c_in: f32, d_in: f32) -> CubicRoots {
    var result = CubicRoots(vec3<f32>(0.0), 0u);
    if (abs(a_in) < 0.00001) {
        let quadratic = solve_quadratic(b_in, c_in, d_in);
        result.values = vec3<f32>(
            quadratic.values.x,
            quadratic.values.y,
            0.0);
        result.count = quadratic.count;
        return result;
    }

    let a = b_in / a_in;
    let b = c_in / a_in;
    let c = d_in / a_in;

    let p = b - a * a / 3.0;
    let q = c - a * b / 3.0 + 2.0 * a * a * a / 27.0;

    let D = q * q / 4.0 + p * p * p / 27.0;

    if (D > 0.0) {
        let sqrt_D = sqrt(D);
        let u = cbrt(-q / 2.0 + sqrt_D);
        let v = cbrt(-q / 2.0 - sqrt_D);
        result.values.x = u + v - a / 3.0;
        result.count = 1u;
    } else {
        if (p < 0.0) {
            let r = 2.0 * sqrt(-p / 3.0);
            let denom = r * (-p / 3.0);
            let val = select(0.0, clamp(-q / denom, -1.0, 1.0), denom > 0.0);
            let theta = acos(val);
            let pi = 3.14159265359;
            result.values = vec3<f32>(
                r * cos(theta / 3.0) - a / 3.0,
                r * cos((theta + 2.0 * pi) / 3.0) - a / 3.0,
                r * cos((theta + 4.0 * pi) / 3.0) - a / 3.0);
            result.count = 3u;
        } else {
            result.values.x = -a / 3.0;
            result.count = 1u;
        }
    }
    return result;
}

fn quadratic_root_at(roots: QuadraticRoots, index: u32) -> f32 {
    if (index == 0u) {
        return roots.values.x;
    }
    return roots.values.y;
}

fn cubic_root_at(roots: CubicRoots, index: u32) -> f32 {
    if (index == 0u) {
        return roots.values.x;
    }
    if (index == 1u) {
        return roots.values.y;
    }
    return roots.values.z;
}

fn glyph_sample_x_params(pixel_x: f32, lane: u32, subpixel_x: f32, scale: f32) -> f32 {
    let dx = 0.0625 + f32(lane) * 0.125;
    return (pixel_x + dx - subpixel_x) / scale;
}

fn glyph_sample_x(pixel_x: f32, lane: u32) -> f32 {
    return glyph_sample_x_params(pixel_x, lane, uniforms.subpixelX, uniforms.scale);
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

fn accumulate_line_segment_glyph(
    sample_y: f32,
    sample_xs: SampleRow,
    A: vec2<f32>,
    B: vec2<f32>,
    windings: ptr<function, WindingRow>
) {
    let upward = A.y <= sample_y;
    if (select(B.y <= sample_y, B.y > sample_y, upward)) {
        let t = (sample_y - A.y) / (B.y - A.y);
        let intersectX = A.x + t * (B.x - A.x);
        accumulate_crossing(intersectX, select(-1, 1, upward),
            sample_xs, windings);
    }
}

fn accumulate_quadratic_segment_glyph(
    sample_y: f32,
    sample_xs: SampleRow,
    A: vec2<f32>,
    B: vec2<f32>,
    C: vec2<f32>,
    windings: ptr<function, WindingRow>
) {
    if (sample_y < min(A.y, min(B.y, C.y)) ||
        sample_y > max(A.y, max(B.y, C.y))) {
        return;
    }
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
}

fn accumulate_cubic_segment_glyph(
    sample_y: f32,
    sample_xs: SampleRow,
    A: vec2<f32>,
    B: vec2<f32>,
    C: vec2<f32>,
    D_pt: vec2<f32>,
    windings: ptr<function, WindingRow>
) {
    if (sample_y < min(min(A.y, B.y), min(C.y, D_pt.y)) ||
        sample_y > max(max(A.y, B.y), max(C.y, D_pt.y))) {
        return;
    }
    let a = -A.y + 3.0 * B.y - 3.0 * C.y + D_pt.y;
    let b = 3.0 * A.y - 6.0 * B.y + 3.0 * C.y;
    let c = -3.0 * A.y + 3.0 * B.y;
    let d = A.y - sample_y;

    let roots = solve_cubic(a, b, c, d);

    for (var r: u32 = 0u; r < roots.count; r = r + 1u) {
        let t = cubic_root_at(roots, r);
        if (t >= -0.01 && t <= 1.01) {
            let t_eval = clamp(t, 0.00001, 0.99999);
            let deriv_y = 3.0 * a * t_eval * t_eval + 2.0 * b * t_eval + c;

            var is_valid = false;
            if (t < 0.005) {
                if (deriv_y > 0.0) {
                    is_valid = (sample_y >= A.y);
                } else if (deriv_y < 0.0) {
                    is_valid = (sample_y < A.y);
                }
            } else if (t > 0.995) {
                if (deriv_y > 0.0) {
                    is_valid = (sample_y < D_pt.y);
                } else if (deriv_y < 0.0) {
                    is_valid = (sample_y >= D_pt.y);
                }
            } else {
                is_valid = true;
            }

            if (is_valid) {
                let tc = clamp(t, 0.0, 1.0);
                let omt = 1.0 - tc;
                let x_t = omt * omt * omt * A.x
                        + 3.0 * omt * omt * tc * B.x
                        + 3.0 * omt * tc * tc * C.x
                        + tc * tc * tc * D_pt.x;
                if (deriv_y > 0.0 || deriv_y < 0.0) {
                    accumulate_crossing(x_t, select(-1, 1, deriv_y > 0.0),
                        sample_xs, windings);
                }
            }
        }
    }
}

fn count_glyph_row_covered(windings: WindingRow) -> u32 {
    let low_coverage = select(
        vec4<u32>(0),
        vec4<u32>(1),
        windings.low != vec4<i32>(0));
    let high_coverage = select(
        vec4<u32>(0),
        vec4<u32>(1),
        windings.high != vec4<i32>(0));
    return low_coverage.x + low_coverage.y +
        low_coverage.z + low_coverage.w +
        high_coverage.x + high_coverage.y +
        high_coverage.z + high_coverage.w;
}

fn glyph_sample_row_params(px: f32, subpixel_x: f32, scale: f32) -> SampleRow {
    return SampleRow(
        vec4<f32>(
            glyph_sample_x_params(px, 0u, subpixel_x, scale),
            glyph_sample_x_params(px, 1u, subpixel_x, scale),
            glyph_sample_x_params(px, 2u, subpixel_x, scale),
            glyph_sample_x_params(px, 3u, subpixel_x, scale)),
        vec4<f32>(
            glyph_sample_x_params(px, 4u, subpixel_x, scale),
            glyph_sample_x_params(px, 5u, subpixel_x, scale),
            glyph_sample_x_params(px, 6u, subpixel_x, scale),
            glyph_sample_x_params(px, 7u, subpixel_x, scale)));
}

fn glyph_sample_row(px: f32) -> SampleRow {
    return glyph_sample_row_params(px, uniforms.subpixelX, uniforms.scale);
}

fn accumulate_winding_row(
    sample_y: f32,
    sample_xs: SampleRow,
    start_segment: u32,
    segment_count: u32) -> WindingRow {
    var windings = WindingRow(vec4<i32>(0), vec4<i32>(0));
    let endIdx = start_segment + segment_count;
    for (var i: u32 = start_segment; i < endIdx; i = i + 1u) {
        let segType = segments[i].segmentType;
        if (segType == 0u) {
            let A = segments[i].p0;
            let B = segments[i].p1;
            if (A.y != B.y) {
                accumulate_line_segment_glyph(sample_y, sample_xs, A, B, &windings);
            }
        } else if (segType == 1u) {
            accumulate_quadratic_segment_glyph(
                sample_y, sample_xs, segments[i].p0, segments[i].p1, segments[i].p2, &windings);
        } else if (segType == 2u) {
            accumulate_cubic_segment_glyph(
                sample_y, sample_xs, segments[i].p0, segments[i].p1, segments[i].p2, segments[i].p3, &windings);
        }
    }
    return windings;
}

fn glyph_row_coverage_byte_params(
    sample_xs: SampleRow,
    py: f32,
    scale: f32,
    start_segment: u32,
    segment_count: u32) -> u32 {
    var covered_samples = 0u;
    let endIdx = start_segment + segment_count;

    // Inverted 4-row blocks: loads each segment twice across all 8 rows (4x less
    // segment bandwidth) and skips curves outside the pixel's exact Y band.
    for (var rowBase = 0u; rowBase < 8u; rowBase = rowBase + 4u) {
        let y0 = -(py + (0.0625 + f32(rowBase) * 0.125)) / scale;
        let y1 = -(py + (0.0625 + f32(rowBase + 1u) * 0.125)) / scale;
        let y2 = -(py + (0.0625 + f32(rowBase + 2u) * 0.125)) / scale;
        let y3 = -(py + (0.0625 + f32(rowBase + 3u) * 0.125)) / scale;
        let blockMinY = min(y0, y3);
        let blockMaxY = max(y0, y3);

        var w0 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w1 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w2 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w3 = WindingRow(vec4<i32>(0), vec4<i32>(0));

        for (var i: u32 = start_segment; i < endIdx; i = i + 1u) {
            let segType = segments[i].segmentType;
            if (segType == 0u) {
                let A = segments[i].p0;
                let B = segments[i].p1;
                if (A.y == B.y) {
                    continue;
                }
                if (blockMaxY < min(A.y, B.y) || blockMinY >= max(A.y, B.y)) {
                    continue;
                }
                accumulate_line_segment_glyph(y0, sample_xs, A, B, &w0);
                accumulate_line_segment_glyph(y1, sample_xs, A, B, &w1);
                accumulate_line_segment_glyph(y2, sample_xs, A, B, &w2);
                accumulate_line_segment_glyph(y3, sample_xs, A, B, &w3);
            } else if (segType == 1u) {
                let A = segments[i].p0;
                let B = segments[i].p1;
                let C = segments[i].p2;
                if (blockMaxY < min(A.y, min(B.y, C.y)) || blockMinY > max(A.y, max(B.y, C.y))) {
                    continue;
                }
                accumulate_quadratic_segment_glyph(y0, sample_xs, A, B, C, &w0);
                accumulate_quadratic_segment_glyph(y1, sample_xs, A, B, C, &w1);
                accumulate_quadratic_segment_glyph(y2, sample_xs, A, B, C, &w2);
                accumulate_quadratic_segment_glyph(y3, sample_xs, A, B, C, &w3);
            } else if (segType == 2u) {
                let A = segments[i].p0;
                let B = segments[i].p1;
                let C = segments[i].p2;
                let D_pt = segments[i].p3;
                if (blockMaxY < min(min(A.y, B.y), min(C.y, D_pt.y)) ||
                    blockMinY > max(max(A.y, B.y), max(C.y, D_pt.y))) {
                    continue;
                }
                for (var k = 0u; k < 4u; k = k + 1u) {
                    var sy = y0;
                    if (k == 1u) { sy = y1; }
                    else if (k == 2u) { sy = y2; }
                    else if (k == 3u) { sy = y3; }
                    var wk = WindingRow(vec4<i32>(0), vec4<i32>(0));
                    accumulate_cubic_segment_glyph(sy, sample_xs, A, B, C, D_pt, &wk);
                    if (k == 0u) {
                        w0.low = w0.low + wk.low;
                        w0.high = w0.high + wk.high;
                    } else if (k == 1u) {
                        w1.low = w1.low + wk.low;
                        w1.high = w1.high + wk.high;
                    } else if (k == 2u) {
                        w2.low = w2.low + wk.low;
                        w2.high = w2.high + wk.high;
                    } else {
                        w3.low = w3.low + wk.low;
                        w3.high = w3.high + wk.high;
                    }
                }
            }
        }

        covered_samples = covered_samples +
            count_glyph_row_covered(w0) +
            count_glyph_row_covered(w1) +
            count_glyph_row_covered(w2) +
            count_glyph_row_covered(w3);
    }

    return min(255u, u32(round(f32(covered_samples) * 3.984375)));
}

fn glyph_row_coverage_byte(sample_xs: SampleRow, py: f32, record: GlyphRecord) -> u32 {
    var covered_samples = 0u;
    for (var subY = 0u; subY < 8u; subY = subY + 1u) {
        let dy = 0.0625 + f32(subY) * 0.125;
        let sample_y = -(py + dy) / uniforms.scale;
        let windings = accumulate_winding_row(
            sample_y,
            sample_xs,
            record.startSegment,
            record.segmentCount);
        covered_samples = covered_samples + count_glyph_row_covered(windings);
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
    let lx = i32(position.x) - i32(uniforms.atlasX);
    let ly = i32(position.y) - i32(uniforms.atlasY);
    if (lx < 0 || ly < 0 || u32(lx) >= uniforms.width || u32(ly) >= uniforms.height) {
        discard;
    }
    let coverage = f32(glyph_coverage_byte(u32(lx), u32(ly))) / 255.0;
    return vec4<f32>(coverage, 0.0, 0.0, 1.0);
}

struct GlyphRasterInstancedVertex {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) origin_scale_subx: vec4<f32>,
    @location(1) @interpolate(flat) atlas_rect: vec4<u32>,
    @location(2) @interpolate(flat) seg_range: vec2<u32>,
};

// Instanced single-draw batch entry point for ProGPU.Native no-compute glyph raster:
// rasterizes all N glyphs in one Draw(6, N, 0, 0) without per-glyph viewport/scissor/UBO churn.
// _pad2 carries the R8 atlas edge length in texels.
@vertex
fn vs_raster_fallback_instanced(
    @builtin(vertex_index) vertex: u32,
    @builtin(instance_index) instance: u32) -> GlyphRasterInstancedVertex {
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(0.0, 1.0),
        vec2<f32>(0.0, 1.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0));
    let u = rasterUniforms[instance];
    let rec = glyphRecords[u.glyphIndex];
    let size = u._pad2;
    let texel = vec2<f32>(u.atlasX, u.atlasY) +
        corners[vertex] * vec2<f32>(f32(u.width), f32(u.height));
    var output: GlyphRasterInstancedVertex;
    output.position = vec4<f32>(
        texel.x / size * 2.0 - 1.0,
        1.0 - texel.y / size * 2.0,
        0.0,
        1.0);
    output.origin_scale_subx = vec4<f32>(u.xStart, u.yStart, u.scale, u.subpixelX);
    output.atlas_rect = vec4<u32>(u32(u.atlasX), u32(u.atlasY), u.width, u.height);
    output.seg_range = vec2<u32>(rec.startSegment, rec.segmentCount);
    return output;
}

@fragment
fn fs_raster_fallback_instanced(input: GlyphRasterInstancedVertex) ->
    @location(0) vec4<f32> {
    let lx = i32(input.position.x) - i32(input.atlas_rect.x);
    let ly = i32(input.position.y) - i32(input.atlas_rect.y);
    if (lx < 0 || ly < 0 || u32(lx) >= input.atlas_rect.z || u32(ly) >= input.atlas_rect.w) {
        discard;
    }
    let px = input.origin_scale_subx.x + f32(u32(lx));
    let py = input.origin_scale_subx.y + f32(u32(ly));
    let scale = input.origin_scale_subx.z;
    let subx = input.origin_scale_subx.w;
    let cov = glyph_row_coverage_byte_params(
        glyph_sample_row_params(px, subx, scale),
        py,
        scale,
        input.seg_range.x,
        input.seg_range.y);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}
