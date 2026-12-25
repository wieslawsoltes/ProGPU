// Algorithm: Instanced fragment-shader path and clip coverage rasterizer reusing PathRasterizerCommon.wgsl analytic 8x8 supersampled crossing and winding math directly into an R8Unorm atlas target without compute shaders or staging buffers.
// Time complexity: O(A*(S+N)) per atlas texel for A supersamples, S segment visits, and N bounded postfix instructions.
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

fn single_path_coverage_byte_classified(
    x: u32,
    y: u32,
    uniforms: PathUniforms,
    linearOnly: bool,
    cubicOnly: bool) -> u32 {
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
            row_winding_classified(
                px,
                samplePathY,
                sampleGrid,
                uniforms.scaleX,
                record,
                linearOnly,
                cubicOnly),
            sampleGrid,
            record.fillRule);
        let validMask = (1u << sampleGrid) - 1u;
        coveredSamples = coveredSamples + countOneBits(mask & validMask);
    }
    return min(255u, u32(round(f32(coveredSamples) * sampleWeight * 255.0)));
}

fn ordinary_path_coverage_byte(
    x: u32,
    y: u32,
    uniforms: PathUniforms) -> u32 {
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

fn path_coverage_byte_impl(
    x: u32,
    y: u32,
    uniforms: PathUniforms,
    linearOnly: bool) -> u32 {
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
            if ((uniforms.pathOpKind & SIGNED_WINDING_PROGRAM_FLAG) != 0u) {
                combinedMask = signed_winding_program_row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    uniforms.scaleX,
                    pathIndex,
                    uniforms.pathIndexB,
                    uniforms.pathOpKind,
                    linearOnly);
            } else {
                combinedMask = boolean_program_row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    uniforms.scaleX,
                    pathIndex,
                    uniforms.pathIndexB,
                    uniforms.pathOpKind,
                    linearOnly);
            }
        } else {
            let maskA = row_coverage_mask_impl(
                px,
                samplePathY,
                sampleGrid,
                uniforms.scaleX,
                record,
                linearOnly);
            combinedMask = maskA;
            if (uniforms.pathOpKind != 0u) {
                let recordB = pathRecords[uniforms.pathIndexB];
                let maskB = row_coverage_mask_impl(
                    px,
                    samplePathY,
                    sampleGrid,
                    uniforms.scaleX,
                    recordB,
                    linearOnly);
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

struct PathRasterFallbackVertex {
    @builtin(position) position: vec4<f32>,
    @location(0) @interpolate(flat) raster_index: u32,
};

@vertex
fn vs_path_raster_fallback(
    @builtin(vertex_index) vertex: u32,
    @builtin(instance_index) instance: u32) -> PathRasterFallbackVertex {
    var corners = array<vec2<f32>, 6>(
        vec2<f32>(0.0, 0.0), vec2<f32>(1.0, 0.0), vec2<f32>(0.0, 1.0),
        vec2<f32>(0.0, 1.0), vec2<f32>(1.0, 0.0), vec2<f32>(1.0, 1.0));
    let u = pathUniforms[instance];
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
    output.raster_index = instance;
    return output;
}

@fragment
fn fs_path_raster_linear(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let u = pathUniforms[input.raster_index];
    let x = u32(input.position.x) - (u.outputOffsetWords & 0xFFFFu);
    let y = u32(input.position.y) - (u.outputOffsetWords >> 16u);
    if (x >= u.width || y >= u.height) {
        discard;
    }
    let cov = single_path_coverage_byte_classified(x, y, u, true, false);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_cubic(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let u = pathUniforms[input.raster_index];
    let x = u32(input.position.x) - (u.outputOffsetWords & 0xFFFFu);
    let y = u32(input.position.y) - (u.outputOffsetWords >> 16u);
    if (x >= u.width || y >= u.height) {
        discard;
    }
    let cov = single_path_coverage_byte_classified(x, y, u, false, true);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_single(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let u = pathUniforms[input.raster_index];
    let x = u32(input.position.x) - (u.outputOffsetWords & 0xFFFFu);
    let y = u32(input.position.y) - (u.outputOffsetWords >> 16u);
    if (x >= u.width || y >= u.height) {
        discard;
    }
    let cov = single_path_coverage_byte_classified(x, y, u, false, false);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_ordinary(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let u = pathUniforms[input.raster_index];
    let x = u32(input.position.x) - (u.outputOffsetWords & 0xFFFFu);
    let y = u32(input.position.y) - (u.outputOffsetWords >> 16u);
    if (x >= u.width || y >= u.height) {
        discard;
    }
    let cov = ordinary_path_coverage_byte(x, y, u);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_signed(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let u = pathUniforms[input.raster_index];
    let x = u32(input.position.x) - (u.outputOffsetWords & 0xFFFFu);
    let y = u32(input.position.y) - (u.outputOffsetWords >> 16u);
    if (x >= u.width || y >= u.height) {
        discard;
    }
    let cov = path_coverage_byte_impl(x, y, u, false);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}

@fragment
fn fs_path_raster_linear_winding(input: PathRasterFallbackVertex) -> @location(0) vec4<f32> {
    let u = pathUniforms[input.raster_index];
    let x = u32(input.position.x) - (u.outputOffsetWords & 0xFFFFu);
    let y = u32(input.position.y) - (u.outputOffsetWords >> 16u);
    if (x >= u.width || y >= u.height) {
        discard;
    }
    let cov = path_coverage_byte_impl(x, y, u, true);
    return vec4<f32>(f32(cov) / 255.0, 0.0, 0.0, 1.0);
}
