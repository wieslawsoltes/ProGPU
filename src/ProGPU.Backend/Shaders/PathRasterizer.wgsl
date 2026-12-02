// Algorithm: Convert analytic path winding or bounded postfix predicates into supersampled R8 coverage, with phased mask combination for driver-sensitive overlaps; proven line-only and line/cubic entries share the exact winding/sample/packing math while excluding unneeded curve families from compilation.
// Time complexity: O(A*(S+N)) per texel for A supersamples, S segment visits, and N bounded postfix instructions.
// Space complexity: O(1) private storage for single/linear/cubic paths, O(D) expression-stack storage for D<=16; split mask programs retain two u32 words per leaf texel. Linear/cubic admission additionally reads S segment kinds once per four-texel word, with O(1) state.
// Managed PathAtlas uses the ordinary predicate entry. Native signed programs
// retain their existing inline/staged policy; proven all-line inline batches
// use the separate linear-winding entry with the same signed semantics.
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
                    record, linearOnly);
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
    // The original outer Nonzero group retains signed magnitude, including
    // even values. Match the staged evaluator's nonzero predicate.
    return winding_row_coverage_mask(stack[0], sampleGrid, 0u);
}

fn signed_winding_program_row_coverage_mask(
    pixelX: f32, sampleY: f32, sampleGrid: u32, scaleX: f32,
    pathIndex: u32, programIndex: u32, encodedProgramCount: u32) -> u32 {
    return signed_winding_program_row_coverage_mask_impl(pixelX, sampleY,
        sampleGrid, scaleX, pathIndex, programIndex, encodedProgramCount, false);
}

// A proven single-path batch additionally avoids compiling any Boolean program
// or second-operand traversal. Arithmetic and the shared winding predicate are
// unchanged; this is pipeline specialization, not a different raster algorithm.
fn single_path_coverage_byte_classified(
    x: u32, y: u32, uniforms: PathUniforms, linearOnly: bool, cubicOnly: bool) -> u32 {
    let record = pathRecords[uniforms.pathIndex];
    let px = uniforms.xStart + f32(x);
    let py = uniforms.yStart + f32(y);
    var coveredSamples = 0u;
    let sampleGrid = clamp(uniforms.sampleGrid, 1u, 8u);
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    for (var sampleY = 0u; sampleY < sampleGrid; sampleY = sampleY + 1u) {
        let samplePositionY = py + (f32(sampleY) + 0.5) / f32(sampleGrid);
        let samplePathY = samplePositionY / uniforms.scaleY;
        let mask = winding_row_coverage_mask(
            row_winding_classified(px, samplePathY, sampleGrid, uniforms.scaleX,
                record, linearOnly, cubicOnly),
            sampleGrid, record.fillRule);
        let validMask = (1u << sampleGrid) - 1u;
        coveredSamples = coveredSamples + countOneBits(mask & validMask);
    }
    return min(255u, u32(round(f32(coveredSamples) * sampleWeight * 255.0)));
}

fn single_path_coverage_byte_impl(x: u32, y: u32, uniforms: PathUniforms, linearOnly: bool) -> u32 {
    return single_path_coverage_byte_classified(x, y, uniforms, linearOnly, false);
}

fn single_path_coverage_byte(x: u32, y: u32, uniforms: PathUniforms) -> u32 {
    return single_path_coverage_byte_impl(x, y, uniforms, false);
}

// Ordinary paths and mask-only boolean programs use a separate entry point so
// D3D12 drivers do not compile the substantially larger signed-winding stack
// evaluator into the overwhelmingly common coverage pipeline.
fn ordinary_path_coverage_byte(x: u32, y: u32, uniforms: PathUniforms) -> u32 {
    let pathIndex = uniforms.pathIndex;
    let record = pathRecords[pathIndex];
    let px = uniforms.xStart + f32(x);
    let py = uniforms.yStart + f32(y);
    var coveredSamples = 0u;
    let sampleGrid = clamp(uniforms.sampleGrid, 1u, 8u);
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    for (var sampleY = 0u; sampleY < sampleGrid; sampleY = sampleY + 1u) {
        let samplePositionY = py + (f32(sampleY) + 0.5) / f32(sampleGrid);
        let samplePathY = samplePositionY / uniforms.scaleY;
        var combinedMask = 0u;
        if ((uniforms.pathOpKind & BOOLEAN_PROGRAM_FLAG) != 0u) {
            combinedMask = boolean_program_row_coverage_mask(
                px,
                samplePathY,
                sampleGrid,
                uniforms.scaleX,
                pathIndex,
                uniforms.pathIndexB,
                uniforms.pathOpKind);
        } else {
            let maskA = row_coverage_mask(
                px,
                samplePathY,
                sampleGrid,
                uniforms.scaleX,
                record);
            combinedMask = maskA;
            if (uniforms.pathOpKind != 0u) {
                let recordB = pathRecords[uniforms.pathIndexB];
                let maskB = row_coverage_mask(
                    px,
                    samplePathY,
                    sampleGrid,
                    uniforms.scaleX,
                    recordB);
                combinedMask = combine_coverage_masks(
                    maskA,
                    maskB,
                    uniforms.pathOpKind);
            }
        }
        let validMask = (1u << sampleGrid) - 1u;
        coveredSamples = coveredSamples + countOneBits(combinedMask & validMask);
    }
    return min(255u, u32(round(f32(coveredSamples) * sampleWeight * 255.0)));
}

fn path_coverage_byte_impl(x: u32, y: u32, uniforms: PathUniforms, linearOnly: bool) -> u32 {
    let pathIndex = uniforms.pathIndex;
    let record = pathRecords[pathIndex];

    let px = uniforms.xStart + f32(x);
    let py = uniforms.yStart + f32(y);

    var coveredSamples = 0u;
    let sampleGrid = clamp(uniforms.sampleGrid, 1u, 8u);
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    for (var sampleY = 0u; sampleY < sampleGrid; sampleY = sampleY + 1u) {
        let samplePositionY = py + (f32(sampleY) + 0.5) / f32(sampleGrid);
        let samplePathY = samplePositionY / uniforms.scaleY;
        var combinedMask = 0u;
        if ((uniforms.pathOpKind & BOOLEAN_PROGRAM_FLAG) != 0u) {
            if ((uniforms.pathOpKind &
                    SIGNED_WINDING_PROGRAM_FLAG) != 0u) {
                combinedMask = signed_winding_program_row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    uniforms.scaleX,
                    pathIndex,
                    uniforms.pathIndexB,
                    uniforms.pathOpKind, linearOnly);
            } else {
                combinedMask = boolean_program_row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    uniforms.scaleX,
                    pathIndex,
                    uniforms.pathIndexB,
                    uniforms.pathOpKind, linearOnly);
            }
        } else {
            let maskA = row_coverage_mask_impl(
                px,
                samplePathY,
                sampleGrid,
                uniforms.scaleX,
                record, linearOnly);
            combinedMask = maskA;
            if (uniforms.pathOpKind != 0u) {
                let recordB = pathRecords[uniforms.pathIndexB];
                let maskB = row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    uniforms.scaleX,
                    recordB, linearOnly);
                combinedMask = combine_coverage_masks(
                    maskA,
                    maskB,
                    uniforms.pathOpKind);
            }
        }
        let validMask = (1u << sampleGrid) - 1u;
        coveredSamples = coveredSamples + countOneBits(combinedMask & validMask);
    }
    return min(255u, u32(round(f32(coveredSamples) * sampleWeight * 255.0)));
}

fn path_coverage_byte(x: u32, y: u32, uniforms: PathUniforms) -> u32 {
    return path_coverage_byte_impl(x, y, uniforms, false);
}

fn path_sample_mask(x: u32, y: u32, uniforms: PathUniforms) -> vec2<u32> {
    let record = pathRecords[uniforms.pathIndex];
    let px = uniforms.xStart + f32(x);
    let py = uniforms.yStart + f32(y);
    let sampleGrid = clamp(uniforms.sampleGrid, 1u, 8u);
    var samples = vec2<u32>(0u);
    for (var sampleY = 0u; sampleY < sampleGrid; sampleY = sampleY + 1u) {
        let samplePositionY = py + (f32(sampleY) + 0.5) / f32(sampleGrid);
        let samplePathY = samplePositionY / uniforms.scaleY;
        let rowMask = row_coverage_mask(
            px,
            samplePathY,
            sampleGrid,
            uniforms.scaleX,
            record);
        if (sampleY < 4u) {
            samples.x = samples.x | (rowMask << (sampleY * 8u));
        } else {
            samples.y = samples.y | (rowMask << ((sampleY - 4u) * 8u));
        }
    }
    return samples;
}

// Four adjacent pixels are packed by one invocation so the storage buffer has
// the exact byte layout required by WebGPU copyBufferToTexture for R8Unorm.
@compute @workgroup_size(16, 16)
fn cs_main(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = pathUniforms[global_id.z];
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
            coverageWord = coverageWord | (path_coverage_byte(x, y, uniforms) << (lane * 8u));
        }
    }

    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

// This is a separate signed/Boolean specialization, not the single-path entry.
// The host proves the complete uploaded segment inventory is linear. The raw
// shader independently rejects a later curve or unknown kind before any write.
@compute @workgroup_size(16, 16)
fn cs_main_linear_winding(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = pathUniforms[global_id.z];
    let wordX = global_id.x;
    let y = global_id.y;
    let firstX = wordX * 4u;
    if (firstX >= uniforms.width || y >= uniforms.height) {
        return;
    }
    for (var index = 0u; index < arrayLength(&segments); index++) {
        if (segments[index].segmentType != 0u) {
            return;
        }
    }
    var coverageWord = 0u;
    for (var lane = 0u; lane < 4u; lane++) {
        let x = firstX + lane;
        if (x < uniforms.width) {
            coverageWord |= path_coverage_byte_impl(x, y, uniforms, true) << (lane * 8u);
        }
    }
    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

@compute @workgroup_size(16, 16)
fn cs_main_single_path(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = pathUniforms[global_id.z];
    let wordX = global_id.x;
    let y = global_id.y;
    let firstX = wordX * 4u;
    if (uniforms.pathOpKind != 0u || firstX >= uniforms.width || y >= uniforms.height) {
        return;
    }
    var coverageWord = 0u;
    for (var lane = 0u; lane < 4u; lane = lane + 1u) {
        let x = firstX + lane;
        if (x < uniforms.width) {
            coverageWord = coverageWord | (single_path_coverage_byte(x, y, uniforms) << (lane * 8u));
        }
    }
    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

@compute @workgroup_size(16, 16)
fn cs_main_linear_path(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = pathUniforms[global_id.z];
    let wordX = global_id.x;
    let y = global_id.y;
    let firstX = wordX * 4u;
    if (uniforms.pathOpKind != 0u || firstX >= uniforms.width || y >= uniforms.height ||
        uniforms.pathIndex >= arrayLength(&pathRecords)) {
        return;
    }
    // Host dispatch proves the complete batch is linear. Retain a fail-closed
    // raw entrypoint as well: a curve or unknown kind is never treated as a line.
    let record = pathRecords[uniforms.pathIndex];
    let segmentLength = arrayLength(&segments);
    if (record.startSegment > segmentLength ||
        record.segmentCount > segmentLength - record.startSegment) {
        return;
    }
    for (var index = 0u; index < record.segmentCount; index++) {
        if (segments[record.startSegment + index].segmentType != 0u) {
            return;
        }
    }
    var coverageWord = 0u;
    for (var lane = 0u; lane < 4u; lane++) {
        let x = firstX + lane;
        if (x < uniforms.width) {
            coverageWord |= single_path_coverage_byte_impl(x, y, uniforms, true) << (lane * 8u);
        }
    }
    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

@compute @workgroup_size(16, 16)
fn cs_main_cubic_path(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = pathUniforms[global_id.z];
    let wordX = global_id.x;
    let y = global_id.y;
    let firstX = wordX * 4u;
    if (uniforms.pathOpKind != 0u || firstX >= uniforms.width || y >= uniforms.height ||
        uniforms.pathIndex >= arrayLength(&pathRecords)) {
        return;
    }
    // Admit the complete original record, including segments after a cubic.
    // Other curve families keep their ordinary pipeline and original arithmetic.
    let record = pathRecords[uniforms.pathIndex];
    let segmentLength = arrayLength(&segments);
    if (record.startSegment > segmentLength ||
        record.segmentCount > segmentLength - record.startSegment) {
        return;
    }
    for (var index = 0u; index < record.segmentCount; index++) {
        let kind = segments[record.startSegment + index].segmentType;
        if (kind != 0u && kind != 2u) {
            return;
        }
    }
    var coverageWord = 0u;
    for (var lane = 0u; lane < 4u; lane++) {
        let x = firstX + lane;
        if (x < uniforms.width) {
            coverageWord |= single_path_coverage_byte_classified(
                x, y, uniforms, false, true) << (lane * 8u);
        }
    }
    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

@compute @workgroup_size(16, 16)
fn cs_main_ordinary(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = pathUniforms[global_id.z];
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
            coverageWord = coverageWord |
                (ordinary_path_coverage_byte(x, y, uniforms) << (lane * 8u));
        }
    }

    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

@compute @workgroup_size(16, 16)
fn cs_split_leaf(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = pathUniforms[global_id.z];
    let x = global_id.x;
    let y = global_id.y;
    if (x >= uniforms.width || y >= uniforms.height) {
        return;
    }
    let samples = path_sample_mask(x, y, uniforms);
    let outputIndex = uniforms.outputOffsetWords +
        y * uniforms.outputRowWords + x * 2u;
    coverageOutput[outputIndex] = samples.x;
    coverageOutput[outputIndex + 1u] = samples.y;
}

fn combine_sample_masks(
    maskA: vec2<u32>,
    maskB: vec2<u32>,
    operation: u32) -> vec2<u32> {
    return vec2<u32>(
        combine_coverage_masks(maskA.x, maskB.x, operation),
        combine_coverage_masks(maskA.y, maskB.y, operation));
}

fn split_boolean_program_sample_mask(
    uniforms: CoverageCombineUniforms,
    x: u32,
    y: u32) -> vec2<u32> {
    var stack: array<vec2<u32>, 16>;
    var stackCount = 0u;
    let programCount = uniforms.programCount & BOOLEAN_TOKEN_VALUE_MASK;
    for (var instructionIndex = 0u;
         instructionIndex < programCount;
         instructionIndex = instructionIndex + 1u) {
        let token = pathRecords[
            uniforms.programIndex + instructionIndex].startSegment;
        if ((token & BOOLEAN_PROGRAM_FLAG) != 0u) {
            if (stackCount < 2u) {
                return vec2<u32>(0u);
            }
            let maskB = stack[stackCount - 1u];
            let maskA = stack[stackCount - 2u];
            stackCount = stackCount - 1u;
            stack[stackCount - 1u] = combine_sample_masks(
                maskA,
                maskB,
                token & BOOLEAN_TOKEN_VALUE_MASK);
        } else {
            if (stackCount >= MAX_BOOLEAN_STACK_DEPTH) {
                return vec2<u32>(0u);
            }
            var samples = vec2<u32>(0u);
            if (token != BOOLEAN_EMPTY_TOKEN) {
                if (token >= uniforms.sourceCount) {
                    return vec2<u32>(0u);
                }
                let sourceIndex = uniforms.sourceOffsetWords +
                    token * uniforms.sourceStrideWords +
                    (y * uniforms.width + x) * 2u;
                samples = vec2<u32>(
                    coverageOutput[sourceIndex],
                    coverageOutput[sourceIndex + 1u]);
            }
            stack[stackCount] = samples;
            stackCount = stackCount + 1u;
        }
    }
    return select(vec2<u32>(0u), stack[0], stackCount == 1u);
}

@compute @workgroup_size(16, 16)
fn cs_split_boolean_combine(
    @builtin(global_invocation_id) global_id: vec3<u32>) {
    let uniforms = coverageCombineUniforms[global_id.z];
    let wordX = global_id.x;
    let y = global_id.y;
    if (wordX * 4u >= uniforms.width || y >= uniforms.height) {
        return;
    }
    var coverageWord = 0u;
    let sampleGrid = clamp(uniforms.sampleGrid, 1u, 8u);
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    for (var lane = 0u; lane < 4u; lane = lane + 1u) {
        let x = wordX * 4u + lane;
        if (x < uniforms.width) {
            let samples = split_boolean_program_sample_mask(
                uniforms,
                x,
                y);
            let coveredSamples =
                countOneBits(samples.x) + countOneBits(samples.y);
            let coverage = min(
                255u,
                u32(round(
                    f32(coveredSamples) * sampleWeight * 255.0)));
            coverageWord = coverageWord | (coverage << (lane * 8u));
        }
    }
    coverageOutput[
        uniforms.destinationOffsetWords +
        y * uniforms.destinationRowWords + wordX] = coverageWord;
}

// Tiled single-path coverage (docs/native/fast-paths.md). A workgroup owns a
// tile of 64 x 16 texels. Before any texel is evaluated, its invocations visit
// the record's segments once, together, and sort each segment against the
// tile's sample bounds:
// - a segment above, below or left of every sample adds no crossing to it;
// - a line right of every sample crosses each sample row it spans at every
//   sample of the row, so it adds its direction to those rows' backdrop;
// - any other segment is listed in the rows of texels its Y range meets, and a
//   texel visits only the segments of its row.
// Winding is an integer sum, so the order of the visits does not matter, and
// every visit keeps the arithmetic of add_segment_winding (for a line, the
// terms that do not depend on the texel are computed once per sample row): the
// coverage is that of the untiled entries. A left or right test keeps a margin
// above the rounding of an intersection's X, and a sample row's Y is computed
// once per tile and read by every texel of the row. A row that lists more
// segments than it holds evaluates every segment, as untiled.
const TILE_ROW_CAPACITY: u32 = 64u;

var<workgroup> tileRejected: atomic<u32>;
var<workgroup> tileRowCount: array<atomic<u32>, 16>;
var<workgroup> tileRowSegments: array<u32, 1024>;
var<workgroup> tileBackdrop: array<atomic<i32>, 128>;
var<workgroup> tileSampleY: array<f32, 128>;

fn tile_x_margin(a: f32, b: f32) -> f32 {
    return 1.0e-6 + 1.0e-5 * max(abs(a), abs(b));
}

// Lists a segment in the rows of texels whose sample rows its Y range meets.
fn tile_list_segment(index: u32, segmentMinY: f32, segmentMaxY: f32, sampleGrid: u32, rowCount: u32) {
    for (var row = 0u; row * sampleGrid < rowCount; row = row + 1u) {
        let first = tileSampleY[row * sampleGrid];
        let last = tileSampleY[row * sampleGrid + sampleGrid - 1u];
        if (segmentMaxY < min(first, last) || segmentMinY > max(first, last)) {
            continue;
        }
        let slot = atomicAdd(&tileRowCount[row], 1u);
        if (slot < TILE_ROW_CAPACITY) {
            tileRowSegments[row * TILE_ROW_CAPACITY + slot] = index;
        }
    }
}

// kinds: 0 admits every kind, 1 only lines, 2 lines and polynomial cubics; a
// record with another kind is rejected whole, before any write, as untiled.
fn tile_classify_segment(
    index: u32,
    kinds: u32,
    minSampleX: f32,
    maxSampleX: f32,
    minSampleY: f32,
    maxSampleY: f32,
    rowCount: u32,
    sampleGrid: u32) {
    let seg = segments[index];
    let kind = seg.segmentType;
    if ((kinds == 1u && kind != 0u) ||
        (kinds == 2u && kind != 0u && kind != 2u)) {
        atomicStore(&tileRejected, 1u);
        return;
    }
    if (kind == 0u) {
        let A = seg.p0;
        let B = seg.p1;
        if (A.y == B.y || max(A.y, B.y) < minSampleY || min(A.y, B.y) > maxSampleY) {
            return;
        }
        let segmentMinX = min(A.x, B.x);
        let segmentMaxX = max(A.x, B.x);
        let margin = tile_x_margin(segmentMinX, segmentMaxX);
        if (segmentMaxX + margin < minSampleX) {
            return;
        }
        if (segmentMinX - margin > maxSampleX) {
            // The rows it crosses are consecutive (a row's Y is monotonic in its
            // index): their direction is added at the first and taken away after
            // the last, and the prefix sum after this pass makes the backdrop.
            var first = rowCount;
            var end = rowCount;
            for (var row = 0u; row < rowCount; row = row + 1u) {
                let sampleY = tileSampleY[row];
                let rowUpward = A.y <= sampleY;
                let crosses = select(B.y <= sampleY, B.y > sampleY, rowUpward);
                if (crosses && first == rowCount) {
                    first = row;
                }
                if (!crosses && first != rowCount && end == rowCount) {
                    end = row;
                }
            }
            if (first != rowCount) {
                let direction = select(-1, 1, A.y < B.y);
                atomicAdd(&tileBackdrop[first], direction);
                if (end < rowCount) {
                    atomicAdd(&tileBackdrop[end], -direction);
                }
            }
            return;
        }
        tile_list_segment(index, min(A.y, B.y), max(A.y, B.y), sampleGrid, rowCount);
        return;
    }
    var segmentMinY = -3.0e38;
    var segmentMaxY = 3.0e38;
    if (kind == 1u || kind == 2u) {
        let D = select(seg.p2, seg.p3, kind == 2u);
        segmentMinY = min(min(seg.p0.y, seg.p1.y), min(seg.p2.y, D.y));
        segmentMaxY = max(max(seg.p0.y, seg.p1.y), max(seg.p2.y, D.y));
        if (segmentMaxY < minSampleY || segmentMinY > maxSampleY) {
            return;
        }
        let segmentMinX = min(min(seg.p0.x, seg.p1.x), min(seg.p2.x, D.x));
        let segmentMaxX = max(max(seg.p0.x, seg.p1.x), max(seg.p2.x, D.x));
        if (segmentMaxX + tile_x_margin(segmentMinX, segmentMaxX) < minSampleX) {
            return;
        }
    }
    tile_list_segment(index, segmentMinY, segmentMaxY, sampleGrid, rowCount);
}

fn tile_sample_positions(px: f32, sampleGrid: u32, scaleX: f32) -> SampleRow {
    return SampleRow(
        vec4<f32>(
            path_sample_x(px, 0u, sampleGrid, scaleX),
            path_sample_x(px, 1u, sampleGrid, scaleX),
            path_sample_x(px, 2u, sampleGrid, scaleX),
            path_sample_x(px, 3u, sampleGrid, scaleX)),
        vec4<f32>(
            path_sample_x(px, 4u, sampleGrid, scaleX),
            path_sample_x(px, 5u, sampleGrid, scaleX),
            path_sample_x(px, 6u, sampleGrid, scaleX),
            path_sample_x(px, 7u, sampleGrid, scaleX)));
}

// Whether a texel's samples lie left or right of the record's bounds: its
// winding is then zero, as in row_winding_classified.
fn tile_outside_x(px: f32, sampleGrid: u32, scaleX: f32, record: PathRecord) -> bool {
    return path_sample_x(px, sampleGrid - 1u, sampleGrid, scaleX) < record.minX ||
        path_sample_x(px, 0u, sampleGrid, scaleX) > record.maxX;
}

fn tile_coverage(covered: u32, sampleGrid: u32) -> u32 {
    let sampleWeight = 1.0 / f32(sampleGrid * sampleGrid);
    return min(255u, u32(round(f32(covered) * sampleWeight * 255.0)));
}

// Whether every lane of q is a whole number within the bounded 1/16 grid of
// add_nonvertical_line_crossing (q is already multiplied by 16).
fn tile_on_grid(q: vec4<f32>) -> bool {
    return all(abs(q) <= vec4<f32>(16383.0)) && all(q == vec4<f32>(vec4<i32>(q)));
}

// One texel's crossings of a line in one sample row, with the arithmetic of
// add_line_crossing: the exact half-plane test where the segment, the row and
// the texel's samples are all on the 1/16 grid, else the comparison with the
// intersection's X. The intersection, the segment's and the row's admission
// and integer terms do not depend on the texel and are computed once.
fn tile_line_texel(
    winding: ptr<function, WindingRow>,
    samples: SampleRow,
    exactLow: vec4<i32>,
    exactHigh: vec4<i32>,
    exact: bool,
    intersectX: f32,
    left: i32,
    deltaY: i32,
    anchorX: i32,
    direction: i32) {
    var crossesLow = samples.low < vec4<f32>(intersectX);
    var crossesHigh = samples.high < vec4<f32>(intersectX);
    if (exact) {
        let rightLow = vec4<i32>(deltaY) * (exactLow - vec4<i32>(anchorX));
        let rightHigh = vec4<i32>(deltaY) * (exactHigh - vec4<i32>(anchorX));
        crossesLow = select(vec4<i32>(left) < rightLow, vec4<i32>(left) > rightLow, direction > 0);
        crossesHigh = select(vec4<i32>(left) < rightHigh, vec4<i32>(left) > rightHigh, direction > 0);
    }
    (*winding).low += select(vec4<i32>(0), vec4<i32>(direction), crossesLow);
    (*winding).high += select(vec4<i32>(0), vec4<i32>(direction), crossesHigh);
}

// The coverage of one texel of a row of the tile. A row that lists no segment
// has the backdrop's winding at every sample of a sample row.
fn tiled_texel_coverage(
    x: u32,
    row: u32,
    uniforms: PathUniforms,
    record: PathRecord,
    sampleGrid: u32,
    listed: u32,
    linearOnly: bool,
    cubicOnly: bool) -> u32 {
    let scaleX = uniforms.scaleX;
    let px = uniforms.xStart + f32(x);
    if (tile_outside_x(px, sampleGrid, scaleX, record)) {
        return 0u;
    }
    let validMask = (1u << sampleGrid) - 1u;
    var covered = 0u;
    if (listed == 0u) {
        for (var sampleRow = 0u; sampleRow < sampleGrid; sampleRow = sampleRow + 1u) {
            let rowIndex = row * sampleGrid + sampleRow;
            let sampleY = tileSampleY[rowIndex];
            if (sampleY >= record.minY && sampleY <= record.maxY) {
                let backdrop = vec4<i32>(atomicLoad(&tileBackdrop[rowIndex]));
                covered = covered + countOneBits(winding_row_coverage_mask(
                    WindingRow(backdrop, backdrop), sampleGrid, record.fillRule) & validMask);
            }
        }
        return tile_coverage(covered, sampleGrid);
    }
    let samples = tile_sample_positions(px, sampleGrid, scaleX);
    let exactLow = vec4<i32>(samples.low * 16.0);
    let exactHigh = vec4<i32>(samples.high * 16.0);
    let exactTexel = tile_on_grid(samples.low * 16.0) && tile_on_grid(samples.high * 16.0);
    for (var sampleRow = 0u; sampleRow < sampleGrid; sampleRow = sampleRow + 1u) {
        let rowIndex = row * sampleGrid + sampleRow;
        let sampleY = tileSampleY[rowIndex];
        if (sampleY < record.minY || sampleY > record.maxY) {
            continue;
        }
        let qy = sampleY * 16.0;
        let rowExact = exactTexel && abs(qy) <= 16383.0 && qy == f32(i32(qy));
        let iy = i32(qy);
        let backdrop = vec4<i32>(atomicLoad(&tileBackdrop[rowIndex]));
        var winding = WindingRow(backdrop, backdrop);
        for (var i = 0u; i < listed; i = i + 1u) {
            let seg = segments[tileRowSegments[row * TILE_ROW_CAPACITY + i]];
            if (linearOnly || seg.segmentType == 0u) {
                let A = seg.p0;
                let B = seg.p1;
                if (A.y == B.y) {
                    continue;
                }
                let upward = A.y <= sampleY;
                if (!select(B.y <= sampleY, B.y > sampleY, upward)) {
                    continue;
                }
                let t = (sampleY - A.y) / (B.y - A.y);
                let intersectX = A.x + t * (B.x - A.x);
                let qa = A * 16.0;
                let qb = B * 16.0;
                // A vertical line keeps the floating comparison, as add_line_crossing.
                let exact = rowExact && A.x != B.x &&
                    all(abs(qa) <= vec2<f32>(16383.0)) && all(abs(qb) <= vec2<f32>(16383.0)) &&
                    all(qa == vec2<f32>(vec2<i32>(qa))) && all(qb == vec2<f32>(vec2<i32>(qb)));
                let ia = vec2<i32>(qa);
                let delta = vec2<i32>(qb) - ia;
                tile_line_texel(&winding, samples, exactLow, exactHigh, exact, intersectX,
                    delta.x * (iy - ia.y), delta.y, ia.x, select(-1, 1, upward));
            } else {
                add_segment_winding(&winding, seg, samples, sampleY, linearOnly, cubicOnly);
            }
        }
        covered = covered + countOneBits(
            winding_row_coverage_mask(winding, sampleGrid, record.fillRule) & validMask);
    }
    return tile_coverage(covered, sampleGrid);
}

fn tiled_single_path(localId: vec3<u32>, groupId: vec3<u32>, kinds: u32) {
    let uniforms = pathUniforms[groupId.z];
    let tileX0 = groupId.x * 64u;
    let tileY0 = groupId.y * 16u;
    if (uniforms.pathOpKind != 0u || tileX0 >= uniforms.width || tileY0 >= uniforms.height) {
        return;
    }
    if (kinds != 0u && uniforms.pathIndex >= arrayLength(&pathRecords)) {
        return;
    }
    let record = pathRecords[uniforms.pathIndex];
    let segmentLength = arrayLength(&segments);
    if (kinds != 0u && (record.startSegment > segmentLength ||
        record.segmentCount > segmentLength - record.startSegment)) {
        return;
    }
    let sampleGrid = clamp(uniforms.sampleGrid, 1u, 8u);
    let invocation = localId.y * 16u + localId.x;
    // The tile's counts and sums start at zero. WGSL zero-initializes workgroup
    // memory, but a WebGPU implementation may compile compute pipelines without
    // that initialization (wgpu-native does); the pass would then start from what
    // an earlier workgroup left in the same memory. The barrier after the sample
    // rows orders these stores before every read.
    if (invocation < 128u) {
        atomicStore(&tileBackdrop[invocation], 0);
    }
    if (invocation < 16u) {
        atomicStore(&tileRowCount[invocation], 0u);
    }
    if (invocation == 0u) {
        atomicStore(&tileRejected, 0u);
    }
    let lastRow = min(15u, uniforms.height - 1u - tileY0);
    let rowCount = (lastRow + 1u) * sampleGrid;
    if (invocation < rowCount) {
        let py = uniforms.yStart + f32(tileY0 + invocation / sampleGrid);
        let samplePositionY = py + (f32(invocation % sampleGrid) + 0.5) / f32(sampleGrid);
        tileSampleY[invocation] = samplePositionY / uniforms.scaleY;
    }
    workgroupBarrier();
    let firstY = tileSampleY[0];
    let lastY = tileSampleY[rowCount - 1u];
    let lastX = min(tileX0 + 63u, uniforms.width - 1u);
    let firstX = path_sample_x(uniforms.xStart + f32(tileX0), 0u, sampleGrid, uniforms.scaleX);
    let lastXSample = path_sample_x(uniforms.xStart + f32(lastX), sampleGrid - 1u, sampleGrid, uniforms.scaleX);
    let minSampleX = min(firstX, lastXSample);
    let maxSampleX = max(firstX, lastXSample);
    let minSampleY = min(firstY, lastY);
    let maxSampleY = max(firstY, lastY);
    for (var base = 0u; base < record.segmentCount; base = base + 256u) {
        if (invocation < record.segmentCount - base) {
            tile_classify_segment(record.startSegment + base + invocation, kinds,
                minSampleX, maxSampleX, minSampleY, maxSampleY, rowCount, sampleGrid);
        }
    }
    workgroupBarrier();
    if (invocation == 0u) {
        var sum = 0;
        for (var row = 0u; row < rowCount; row = row + 1u) {
            sum = sum + atomicLoad(&tileBackdrop[row]);
            atomicStore(&tileBackdrop[row], sum);
        }
    }
    workgroupBarrier();
    if (atomicLoad(&tileRejected) != 0u) {
        return;
    }
    let y = tileY0 + localId.y;
    let wordX = groupId.x * 16u + localId.x;
    let firstTexel = wordX * 4u;
    if (firstTexel >= uniforms.width || y >= uniforms.height) {
        return;
    }
    let listed = atomicLoad(&tileRowCount[localId.y]);
    let linearOnly = kinds == 1u;
    let cubicOnly = kinds == 2u;
    var coverageWord = 0u;
    if (listed > TILE_ROW_CAPACITY) {
        for (var lane = 0u; lane < 4u; lane = lane + 1u) {
            let x = firstTexel + lane;
            if (x < uniforms.width) {
                coverageWord = coverageWord | (single_path_coverage_byte_classified(
                    x, y, uniforms, linearOnly, cubicOnly) << (lane * 8u));
            }
        }
    } else {
        for (var lane = 0u; lane < 4u; lane = lane + 1u) {
            let x = firstTexel + lane;
            if (x < uniforms.width) {
                coverageWord = coverageWord | (tiled_texel_coverage(x, localId.y, uniforms, record,
                    sampleGrid, listed, linearOnly, cubicOnly) << (lane * 8u));
            }
        }
    }
    coverageOutput[uniforms.outputOffsetWords + y * uniforms.outputRowWords + wordX] = coverageWord;
}

@compute @workgroup_size(16, 16)
fn cs_tiled_single_path(
    @builtin(local_invocation_id) localId: vec3<u32>,
    @builtin(workgroup_id) groupId: vec3<u32>) {
    tiled_single_path(localId, groupId, 0u);
}

@compute @workgroup_size(16, 16)
fn cs_tiled_linear_path(
    @builtin(local_invocation_id) localId: vec3<u32>,
    @builtin(workgroup_id) groupId: vec3<u32>) {
    tiled_single_path(localId, groupId, 1u);
}

@compute @workgroup_size(16, 16)
fn cs_tiled_cubic_path(
    @builtin(local_invocation_id) localId: vec3<u32>,
    @builtin(workgroup_id) groupId: vec3<u32>) {
    tiled_single_path(localId, groupId, 2u);
}
