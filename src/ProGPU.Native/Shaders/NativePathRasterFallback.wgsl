// Algorithm: Instanced fragment-shader path and clip coverage rasterizer reusing PathRasterizerCommon.wgsl analytic 8x8 supersampled crossing and winding math directly into an R8Unorm atlas target without compute shaders or staging buffers.
// Time complexity: O(S + A*(S_active + N)) per atlas texel via inverted segment-outer loops, flat varyings, exact Y-span culling, and selective field loads.
// Space complexity: O(1) per invocation for single/linear/cubic paths and O(D) private expression-stack storage for D<=16.
// In raster-fallback mode, PathUniforms.outputOffsetWords packs (atlas_y << 16u) | atlas_x
// and PathUniforms.outputRowWords carries atlas_size.

fn combine_winding_predicate_lanes(
    windingA: vec4<i32>,
    windingB: vec4<i32>,
    pathOpKind: u32) -> vec4<i32> {
    let insideA = windingA != vec4<i32>(0);
    let insideB = windingB != vec4<i32>(0);
    var inside = insideA;
    switch pathOpKind {
        case 1u: { inside = select(vec4<bool>(false), !insideB, insideA); }
        case 2u: { inside = select(vec4<bool>(false), insideB, insideA); }
        case 3u: { inside = select(insideB, vec4<bool>(true), insideA); }
        case 4u: { inside = insideA != insideB; }
        case 5u: { inside = select(vec4<bool>(false), !insideA, insideB); }
        default: {}
    }
    return select(vec4<i32>(0), vec4<i32>(1), inside);
}

fn combine_winding_predicates(
    windingA: WindingRow,
    windingB: WindingRow,
    pathOpKind: u32) -> WindingRow {
    return WindingRow(
        combine_winding_predicate_lanes(
            windingA.low,
            windingB.low,
            pathOpKind),
        combine_winding_predicate_lanes(
            windingA.high,
            windingB.high,
            pathOpKind));
}

fn build_sample_row_x(pixelX: f32, sampleGrid: u32, scaleX: f32) -> SampleRow {
    return SampleRow(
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
}

fn sample_y_for_row(py: f32, sampleY: u32, sampleGrid: u32, scaleY: f32) -> f32 {
    return (py + (f32(sampleY) + 0.5) / f32(sampleGrid)) / scaleY;
}

fn add_linear_segment_to_row(
    winding: ptr<function, WindingRow>,
    samples: SampleRow,
    sampleY: f32,
    a: vec2<f32>,
    b: vec2<f32>) {
    let upward = a.y <= sampleY;
    if (select(b.y <= sampleY, b.y > sampleY, upward)) {
        add_line_crossing(winding, samples, sampleY, a, b, select(-1, 1, upward));
    }
}

fn count_row_covered(winding: WindingRow, sampleGrid: u32, fillRule: u32, validMask: u32) -> u32 {
    return countOneBits(winding_row_coverage_mask(winding, sampleGrid, fillRule) & validMask);
}

// Fast single-pass linear path rasterizer: loads each segment's (p0, p1) ONCE per pixel
// (1 texelFetch instead of 24), skips non-overlapping segments via exact Y-span bounds,
// and keeps original vertical-edge and canonical nonvertical integer crossing math intact.
fn single_path_coverage_byte_linear(
    px: f32,
    py: f32,
    scaleX: f32,
    scaleY: f32,
    sampleGridRaw: u32,
    startSegment: u32,
    segmentCount: u32,
    fillRule: u32,
    recMinX: f32,
    recMinY: f32,
    recMaxX: f32,
    recMaxY: f32) -> u32 {
    let sampleGrid = clamp(sampleGridRaw, 1u, 8u);
    let firstSampleX = path_sample_x(px, 0u, sampleGrid, scaleX);
    let lastSampleX = path_sample_x(px, sampleGrid - 1u, sampleGrid, scaleX);
    let y0 = sample_y_for_row(py, 0u, sampleGrid, scaleY);
    let yLast = sample_y_for_row(py, sampleGrid - 1u, sampleGrid, scaleY);
    let pxMinY = min(y0, yLast);
    let pxMaxY = max(y0, yLast);
    if (pxMaxY < recMinY || pxMinY > recMaxY ||
        lastSampleX < recMinX || firstSampleX > recMaxX) {
        return 0u;
    }

    let samplePositionsX = build_sample_row_x(px, sampleGrid, scaleX);
    let validMask = (1u << sampleGrid) - 1u;
    let endIdx = startSegment + segmentCount;
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);

    if (sampleGrid <= 4u) {
        let y1 = select(y0, sample_y_for_row(py, 1u, sampleGrid, scaleY), sampleGrid > 1u);
        let y2 = select(y0, sample_y_for_row(py, 2u, sampleGrid, scaleY), sampleGrid > 2u);
        let y3 = select(y0, sample_y_for_row(py, 3u, sampleGrid, scaleY), sampleGrid > 3u);
        var w0 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w1 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w2 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w3 = WindingRow(vec4<i32>(0), vec4<i32>(0));

        for (var i: u32 = startSegment; i < endIdx; i = i + 1u) {
            let A = segments[i].p0;
            let B = segments[i].p1;
            if (A.y == B.y) {
                continue;
            }
            let segMinY = min(A.y, B.y);
            let segMaxY = max(A.y, B.y);
            if (pxMaxY < segMinY || pxMinY >= segMaxY) {
                continue;
            }
            add_linear_segment_to_row(&w0, samplePositionsX, y0, A, B);
            if (sampleGrid > 1u) {
                add_linear_segment_to_row(&w1, samplePositionsX, y1, A, B);
            }
            if (sampleGrid > 2u) {
                add_linear_segment_to_row(&w2, samplePositionsX, y2, A, B);
            }
            if (sampleGrid > 3u) {
                add_linear_segment_to_row(&w3, samplePositionsX, y3, A, B);
            }
        }

        var covered = count_row_covered(w0, sampleGrid, fillRule, validMask);
        if (sampleGrid > 1u) {
            covered = covered + count_row_covered(w1, sampleGrid, fillRule, validMask);
        }
        if (sampleGrid > 2u) {
            covered = covered + count_row_covered(w2, sampleGrid, fillRule, validMask);
        }
        if (sampleGrid > 3u) {
            covered = covered + count_row_covered(w3, sampleGrid, fillRule, validMask);
        }
        return min(255u, u32(round(f32(covered) * sampleWeight * 255.0)));
    }

    let y1 = sample_y_for_row(py, 1u, sampleGrid, scaleY);
    let y2 = sample_y_for_row(py, 2u, sampleGrid, scaleY);
    let y3 = sample_y_for_row(py, 3u, sampleGrid, scaleY);
    let y4 = sample_y_for_row(py, 4u, sampleGrid, scaleY);
    let y5 = select(y4, sample_y_for_row(py, 5u, sampleGrid, scaleY), sampleGrid > 5u);
    let y6 = select(y4, sample_y_for_row(py, 6u, sampleGrid, scaleY), sampleGrid > 6u);
    let y7 = select(y4, sample_y_for_row(py, 7u, sampleGrid, scaleY), sampleGrid > 7u);
    var w0 = WindingRow(vec4<i32>(0), vec4<i32>(0));
    var w1 = WindingRow(vec4<i32>(0), vec4<i32>(0));
    var w2 = WindingRow(vec4<i32>(0), vec4<i32>(0));
    var w3 = WindingRow(vec4<i32>(0), vec4<i32>(0));
    var w4 = WindingRow(vec4<i32>(0), vec4<i32>(0));
    var w5 = WindingRow(vec4<i32>(0), vec4<i32>(0));
    var w6 = WindingRow(vec4<i32>(0), vec4<i32>(0));
    var w7 = WindingRow(vec4<i32>(0), vec4<i32>(0));

    for (var i: u32 = startSegment; i < endIdx; i = i + 1u) {
        let A = segments[i].p0;
        let B = segments[i].p1;
        if (A.y == B.y) {
            continue;
        }
        let segMinY = min(A.y, B.y);
        let segMaxY = max(A.y, B.y);
        if (pxMaxY < segMinY || pxMinY >= segMaxY) {
            continue;
        }
        add_linear_segment_to_row(&w0, samplePositionsX, y0, A, B);
        add_linear_segment_to_row(&w1, samplePositionsX, y1, A, B);
        add_linear_segment_to_row(&w2, samplePositionsX, y2, A, B);
        add_linear_segment_to_row(&w3, samplePositionsX, y3, A, B);
        add_linear_segment_to_row(&w4, samplePositionsX, y4, A, B);
        if (sampleGrid > 5u) {
            add_linear_segment_to_row(&w5, samplePositionsX, y5, A, B);
        }
        if (sampleGrid > 6u) {
            add_linear_segment_to_row(&w6, samplePositionsX, y6, A, B);
        }
        if (sampleGrid > 7u) {
            add_linear_segment_to_row(&w7, samplePositionsX, y7, A, B);
        }
    }

    var covered =
        count_row_covered(w0, sampleGrid, fillRule, validMask) +
        count_row_covered(w1, sampleGrid, fillRule, validMask) +
        count_row_covered(w2, sampleGrid, fillRule, validMask) +
        count_row_covered(w3, sampleGrid, fillRule, validMask) +
        count_row_covered(w4, sampleGrid, fillRule, validMask);
    if (sampleGrid > 5u) {
        covered = covered + count_row_covered(w5, sampleGrid, fillRule, validMask);
    }
    if (sampleGrid > 6u) {
        covered = covered + count_row_covered(w6, sampleGrid, fillRule, validMask);
    }
    if (sampleGrid > 7u) {
        covered = covered + count_row_covered(w7, sampleGrid, fillRule, validMask);
    }
    return min(255u, u32(round(f32(covered) * sampleWeight * 255.0)));
}

// Inverted 4-row-blocked single-path rasterizer for cubic-only and general curves:
// bounds register usage for high GPU occupancy while cutting segment fetches 4x-8x
// and rejecting non-overlapping segments before cubic/quadratic root solving.
fn single_path_coverage_byte_curved(
    px: f32,
    py: f32,
    scaleX: f32,
    scaleY: f32,
    sampleGridRaw: u32,
    startSegment: u32,
    segmentCount: u32,
    fillRule: u32,
    recMinX: f32,
    recMinY: f32,
    recMaxX: f32,
    recMaxY: f32,
    cubicOnly: bool) -> u32 {
    let sampleGrid = clamp(sampleGridRaw, 1u, 8u);
    let firstSampleX = path_sample_x(px, 0u, sampleGrid, scaleX);
    let lastSampleX = path_sample_x(px, sampleGrid - 1u, sampleGrid, scaleX);
    let yFirst = sample_y_for_row(py, 0u, sampleGrid, scaleY);
    let yLast = sample_y_for_row(py, sampleGrid - 1u, sampleGrid, scaleY);
    let pxMinY = min(yFirst, yLast);
    let pxMaxY = max(yFirst, yLast);
    if (pxMaxY < recMinY || pxMinY > recMaxY ||
        lastSampleX < recMinX || firstSampleX > recMaxX) {
        return 0u;
    }

    let samplePositionsX = build_sample_row_x(px, sampleGrid, scaleX);
    let validMask = (1u << sampleGrid) - 1u;
    let endIdx = startSegment + segmentCount;
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    var coveredSamples = 0u;

    for (var rowBase = 0u; rowBase < sampleGrid; rowBase = rowBase + 4u) {
        let rowsInBlock = min(4u, sampleGrid - rowBase);
        let y0 = sample_y_for_row(py, rowBase, sampleGrid, scaleY);
        let y1 = select(y0, sample_y_for_row(py, rowBase + 1u, sampleGrid, scaleY), rowsInBlock > 1u);
        let y2 = select(y0, sample_y_for_row(py, rowBase + 2u, sampleGrid, scaleY), rowsInBlock > 2u);
        let y3 = select(y0, sample_y_for_row(py, rowBase + 3u, sampleGrid, scaleY), rowsInBlock > 3u);
        let blockLastY = sample_y_for_row(py, rowBase + rowsInBlock - 1u, sampleGrid, scaleY);
        let blockMinY = min(y0, blockLastY);
        let blockMaxY = max(y0, blockLastY);
        if (blockMaxY < recMinY || blockMinY > recMaxY) {
            continue;
        }

        var w0 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w1 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w2 = WindingRow(vec4<i32>(0), vec4<i32>(0));
        var w3 = WindingRow(vec4<i32>(0), vec4<i32>(0));

        for (var i: u32 = startSegment; i < endIdx; i = i + 1u) {
            let segType = segments[i].segmentType;
            if (segType == 0u) {
                let A = segments[i].p0;
                let B = segments[i].p1;
                if (A.y == B.y) {
                    continue;
                }
                let segMinY = min(A.y, B.y);
                let segMaxY = max(A.y, B.y);
                if (blockMaxY < segMinY || blockMinY >= segMaxY) {
                    continue;
                }
                add_linear_segment_to_row(&w0, samplePositionsX, y0, A, B);
                if (rowsInBlock > 1u) {
                    add_linear_segment_to_row(&w1, samplePositionsX, y1, A, B);
                }
                if (rowsInBlock > 2u) {
                    add_linear_segment_to_row(&w2, samplePositionsX, y2, A, B);
                }
                if (rowsInBlock > 3u) {
                    add_linear_segment_to_row(&w3, samplePositionsX, y3, A, B);
                }
            } else {
                let seg = segments[i];
                if (segType == 2u || (!cubicOnly && segType == 5u)) {
                    let sMinY = min(min(seg.p0.y, seg.p1.y), min(seg.p2.y, seg.p3.y));
                    let sMaxY = max(max(seg.p0.y, seg.p1.y), max(seg.p2.y, seg.p3.y));
                    if (blockMaxY < sMinY || blockMinY > sMaxY) {
                        continue;
                    }
                } else if (!cubicOnly && (segType == 1u || segType == 4u)) {
                    let sMinY = min(seg.p0.y, min(seg.p1.y, seg.p2.y));
                    let sMaxY = max(seg.p0.y, max(seg.p1.y, seg.p2.y));
                    if (blockMaxY < sMinY || blockMinY > sMaxY) {
                        continue;
                    }
                }
                add_segment_winding(&w0, seg, samplePositionsX, y0, false, cubicOnly);
                if (rowsInBlock > 1u) {
                    add_segment_winding(&w1, seg, samplePositionsX, y1, false, cubicOnly);
                }
                if (rowsInBlock > 2u) {
                    add_segment_winding(&w2, seg, samplePositionsX, y2, false, cubicOnly);
                }
                if (rowsInBlock > 3u) {
                    add_segment_winding(&w3, seg, samplePositionsX, y3, false, cubicOnly);
                }
            }
        }

        coveredSamples = coveredSamples + count_row_covered(w0, sampleGrid, fillRule, validMask);
        if (rowsInBlock > 1u) {
            coveredSamples = coveredSamples + count_row_covered(w1, sampleGrid, fillRule, validMask);
        }
        if (rowsInBlock > 2u) {
            coveredSamples = coveredSamples + count_row_covered(w2, sampleGrid, fillRule, validMask);
        }
        if (rowsInBlock > 3u) {
            coveredSamples = coveredSamples + count_row_covered(w3, sampleGrid, fillRule, validMask);
        }
    }

    return min(255u, u32(round(f32(coveredSamples) * sampleWeight * 255.0)));
}

fn signed_winding_program_row_coverage_mask_impl(
    pixelX: f32,
    sampleY: f32,
    sampleGrid: u32,
    scaleX: f32,
    pathIndex: u32,
    programIndex: u32,
    encodedProgramCount: u32,
    linearOnly: bool) -> u32 {
    var stack: array<WindingRow, 16>;
    var stackCount = 0u;
    let programCount = encodedProgramCount & BOOLEAN_TOKEN_VALUE_MASK;
    for (var instructionIndex = 0u;
         instructionIndex < programCount;
         instructionIndex = instructionIndex + 1u) {
        let token = pathRecords[programIndex + instructionIndex].startSegment;
        if ((token & BOOLEAN_PROGRAM_FLAG) != 0u) {
            let operation = token & BOOLEAN_LEAF_INDEX_MASK;
            if (operation == 8u) {
                if (stackCount < 1u) {
                    return 0u;
                }
                stack[stackCount - 1u].low =
                    -stack[stackCount - 1u].low;
                stack[stackCount - 1u].high =
                    -stack[stackCount - 1u].high;
            } else {
                if (stackCount < 2u) {
                    return 0u;
                }
                let windingB = stack[stackCount - 1u];
                let windingA = stack[stackCount - 2u];
                stackCount = stackCount - 1u;
                if (operation == 7u) {
                    stack[stackCount - 1u] = WindingRow(
                        windingA.low + windingB.low,
                        windingA.high + windingB.high);
                } else {
                    stack[stackCount - 1u] = combine_winding_predicates(
                        windingA,
                        windingB,
                        operation);
                }
            }
        } else {
            if (stackCount >= MAX_BOOLEAN_STACK_DEPTH) {
                return 0u;
            }
            var winding = WindingRow(vec4<i32>(0), vec4<i32>(0));
            if (token != BOOLEAN_EMPTY_TOKEN) {
                let record = pathRecords[
                    pathIndex + (token & BOOLEAN_LEAF_INDEX_MASK)];
                winding = row_winding_impl(
                    pixelX,
                    sampleY,
                    sampleGrid,
                    scaleX,
                    record,
                    linearOnly);
                if ((token & WINDING_LEAF_TOKEN_FLAG) == 0u) {
                    winding = winding_fill_predicate(
                        winding,
                        record.fillRule);
                }
            }
            stack[stackCount] = winding;
            stackCount = stackCount + 1u;
        }
    }

    if (stackCount != 1u) {
        return 0u;
    }
    return winding_row_coverage_mask(stack[0], sampleGrid, 0u);
}

fn ordinary_path_coverage_byte(
    px: f32,
    py: f32,
    scaleX: f32,
    scaleY: f32,
    sampleGridRaw: u32,
    pathIndex: u32,
    pathIndexB: u32,
    pathOpKind: u32,
    record: PathRecord) -> u32 {
    var coveredSamples = 0u;
    let sampleGrid = clamp(sampleGridRaw, 1u, 8u);
    let validMask = (1u << sampleGrid) - 1u;
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    for (var sampleY = 0u; sampleY < sampleGrid; sampleY = sampleY + 1u) {
        let samplePathY = sample_y_for_row(py, sampleY, sampleGrid, scaleY);
        var combinedMask = 0u;
        if ((pathOpKind & BOOLEAN_PROGRAM_FLAG) != 0u) {
            combinedMask = boolean_program_row_coverage_mask(
                px,
                samplePathY,
                sampleGrid,
                scaleX,
                pathIndex,
                pathIndexB,
                pathOpKind);
        } else {
            let maskA = row_coverage_mask(
                px,
                samplePathY,
                sampleGrid,
                scaleX,
                record);
            combinedMask = maskA;
            if (pathOpKind != 0u) {
                let recordB = pathRecords[pathIndexB];
                let maskB = row_coverage_mask(
                    px,
                    samplePathY,
                    sampleGrid,
                    scaleX,
                    recordB);
                combinedMask = combine_coverage_masks(
                    maskA,
                    maskB,
                    pathOpKind);
            }
        }
        coveredSamples = coveredSamples + countOneBits(combinedMask & validMask);
    }
    return min(255u, u32(round(f32(coveredSamples) * sampleWeight * 255.0)));
}

fn path_coverage_byte_impl(
    px: f32,
    py: f32,
    scaleX: f32,
    scaleY: f32,
    sampleGridRaw: u32,
    pathIndex: u32,
    pathIndexB: u32,
    pathOpKind: u32,
    record: PathRecord,
    linearOnly: bool) -> u32 {
    var coveredSamples = 0u;
    let sampleGrid = clamp(sampleGridRaw, 1u, 8u);
    let validMask = (1u << sampleGrid) - 1u;
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    for (var sampleY = 0u; sampleY < sampleGrid; sampleY = sampleY + 1u) {
        let samplePathY = sample_y_for_row(py, sampleY, sampleGrid, scaleY);
        var combinedMask = 0u;
        if ((pathOpKind & BOOLEAN_PROGRAM_FLAG) != 0u) {
            if ((pathOpKind & SIGNED_WINDING_PROGRAM_FLAG) != 0u) {
                combinedMask = signed_winding_program_row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    scaleX,
                    pathIndex,
                    pathIndexB,
                    pathOpKind,
                    linearOnly);
            } else {
                combinedMask = boolean_program_row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    scaleX,
                    pathIndex,
                    pathIndexB,
                    pathOpKind,
                    linearOnly);
            }
        } else {
            let maskA = row_coverage_mask_impl(
                px,
                samplePathY,
                sampleGrid,
                scaleX,
                record,
                linearOnly);
            combinedMask = maskA;
            if (pathOpKind != 0u) {
                let recordB = pathRecords[pathIndexB];
                let maskB = row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    scaleX,
                    recordB,
                    linearOnly);
                combinedMask = combine_coverage_masks(
                    maskA,
                    maskB,
                    pathOpKind);
            }
        }
        coveredSamples = coveredSamples + countOneBits(combinedMask & validMask);
    }
    return min(255u, u32(round(f32(coveredSamples) * sampleWeight * 255.0)));
}

struct PathRasterFallbackVertex {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) origin_scale: vec4<f32>,
    @location(1) @interpolate(flat) atlas_rect: vec4<u32>,
    @location(2) @interpolate(flat) path_meta: vec4<u32>,
    @location(3) @interpolate(flat) rec_meta: vec4<u32>,
    @location(4) @interpolate(flat) rec_bounds: vec4<f32>,
};

@vertex
fn vs_path_raster_fallback(
    @builtin(vertex_index) vertex: u32,
    @builtin(instance_index) instance: u32) -> PathRasterFallbackVertex {
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(0.0, 1.0),
        vec2<f32>(0.0, 1.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0));
    let u = pathUniforms[instance];
    let rec = pathRecords[u.pathIndex];
    let atlas_x = u.outputOffsetWords & 0xFFFFu;
    let atlas_y = u.outputOffsetWords >> 16u;
    let size = f32(u.outputRowWords);
    let texel = vec2<f32>(f32(atlas_x), f32(atlas_y)) +
        corners[vertex] * vec2<f32>(f32(u.width), f32(u.height));
    var output: PathRasterFallbackVertex;
    output.position = vec4<f32>(
        texel.x / size * 2.0 - 1.0,
        1.0 - texel.y / size * 2.0,
        0.0,
        1.0);
    output.origin_scale = vec4<f32>(u.xStart, u.yStart, u.scaleX, u.scaleY);
    output.atlas_rect = vec4<u32>(atlas_x, atlas_y, u.width, u.height);
    output.path_meta = vec4<u32>(u.sampleGrid, u.pathIndex, u.pathIndexB, u.pathOpKind);
    output.rec_meta = vec4<u32>(rec.startSegment, rec.segmentCount, rec.fillRule, 0u);
    output.rec_bounds = vec4<f32>(rec.minX, rec.minY, rec.maxX, rec.maxY);
    return output;
}

@fragment
fn fs_path_raster_linear(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let lx = i32(input.position.x) - i32(input.atlas_rect.x);
    let ly = i32(input.position.y) - i32(input.atlas_rect.y);
    if (lx < 0 || ly < 0 || u32(lx) >= input.atlas_rect.z || u32(ly) >= input.atlas_rect.w) {
        discard;
    }
    if (input.path_meta.w != 0u) {
        return vec4<f32>(0.0, 0.0, 0.0, 1.0);
    }
    let cov = single_path_coverage_byte_linear(
        input.origin_scale.x + f32(u32(lx)),
        input.origin_scale.y + f32(u32(ly)),
        input.origin_scale.z,
        input.origin_scale.w,
        input.path_meta.x,
        input.rec_meta.x,
        input.rec_meta.y,
        input.rec_meta.z,
        input.rec_bounds.x,
        input.rec_bounds.y,
        input.rec_bounds.z,
        input.rec_bounds.w);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_cubic(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let lx = i32(input.position.x) - i32(input.atlas_rect.x);
    let ly = i32(input.position.y) - i32(input.atlas_rect.y);
    if (lx < 0 || ly < 0 || u32(lx) >= input.atlas_rect.z || u32(ly) >= input.atlas_rect.w) {
        discard;
    }
    if (input.path_meta.w != 0u) {
        return vec4<f32>(0.0, 0.0, 0.0, 1.0);
    }
    let cov = single_path_coverage_byte_curved(
        input.origin_scale.x + f32(u32(lx)),
        input.origin_scale.y + f32(u32(ly)),
        input.origin_scale.z,
        input.origin_scale.w,
        input.path_meta.x,
        input.rec_meta.x,
        input.rec_meta.y,
        input.rec_meta.z,
        input.rec_bounds.x,
        input.rec_bounds.y,
        input.rec_bounds.z,
        input.rec_bounds.w,
        true);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_single(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let lx = i32(input.position.x) - i32(input.atlas_rect.x);
    let ly = i32(input.position.y) - i32(input.atlas_rect.y);
    if (lx < 0 || ly < 0 || u32(lx) >= input.atlas_rect.z || u32(ly) >= input.atlas_rect.w) {
        discard;
    }
    if (input.path_meta.w != 0u) {
        return vec4<f32>(0.0, 0.0, 0.0, 1.0);
    }
    let cov = single_path_coverage_byte_curved(
        input.origin_scale.x + f32(u32(lx)),
        input.origin_scale.y + f32(u32(ly)),
        input.origin_scale.z,
        input.origin_scale.w,
        input.path_meta.x,
        input.rec_meta.x,
        input.rec_meta.y,
        input.rec_meta.z,
        input.rec_bounds.x,
        input.rec_bounds.y,
        input.rec_bounds.z,
        input.rec_bounds.w,
        false);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_ordinary(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let lx = i32(input.position.x) - i32(input.atlas_rect.x);
    let ly = i32(input.position.y) - i32(input.atlas_rect.y);
    if (lx < 0 || ly < 0 || u32(lx) >= input.atlas_rect.z || u32(ly) >= input.atlas_rect.w) {
        discard;
    }
    let rec = PathRecord(
        input.rec_meta.x, input.rec_meta.y,
        input.rec_bounds.x, input.rec_bounds.y,
        input.rec_bounds.z, input.rec_bounds.w,
        input.rec_meta.z, 0u);
    let cov = ordinary_path_coverage_byte(
        input.origin_scale.x + f32(u32(lx)),
        input.origin_scale.y + f32(u32(ly)),
        input.origin_scale.z,
        input.origin_scale.w,
        input.path_meta.x,
        input.path_meta.y,
        input.path_meta.z,
        input.path_meta.w,
        rec);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_signed(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let lx = i32(input.position.x) - i32(input.atlas_rect.x);
    let ly = i32(input.position.y) - i32(input.atlas_rect.y);
    if (lx < 0 || ly < 0 || u32(lx) >= input.atlas_rect.z || u32(ly) >= input.atlas_rect.w) {
        discard;
    }
    let rec = PathRecord(
        input.rec_meta.x, input.rec_meta.y,
        input.rec_bounds.x, input.rec_bounds.y,
        input.rec_bounds.z, input.rec_bounds.w,
        input.rec_meta.z, 0u);
    let cov = path_coverage_byte_impl(
        input.origin_scale.x + f32(u32(lx)),
        input.origin_scale.y + f32(u32(ly)),
        input.origin_scale.z,
        input.origin_scale.w,
        input.path_meta.x,
        input.path_meta.y,
        input.path_meta.z,
        input.path_meta.w,
        rec,
        false);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_linear_winding(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let lx = i32(input.position.x) - i32(input.atlas_rect.x);
    let ly = i32(input.position.y) - i32(input.atlas_rect.y);
    if (lx < 0 || ly < 0 || u32(lx) >= input.atlas_rect.z || u32(ly) >= input.atlas_rect.w) {
        discard;
    }
    let rec = PathRecord(
        input.rec_meta.x, input.rec_meta.y,
        input.rec_bounds.x, input.rec_bounds.y,
        input.rec_bounds.z, input.rec_bounds.w,
        input.rec_meta.z, 0u);
    let cov = path_coverage_byte_impl(
        input.origin_scale.x + f32(u32(lx)),
        input.origin_scale.y + f32(u32(ly)),
        input.origin_scale.z,
        input.origin_scale.w,
        input.path_meta.x,
        input.path_meta.y,
        input.path_meta.z,
        input.path_meta.w,
        rec,
        true);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}
