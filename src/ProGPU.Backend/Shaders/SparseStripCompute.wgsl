// Algorithm: Compute-driven Vello-style sparse-strip 2D/3D vector path pipeline: adaptive GPU curve flattening (Wang flatness bound for lines/quadratics/cubics), 4x4 tile clipping and binning, GPU bitonic sort by (path_index, tile_y, tile_x), parallel prefix-sum tile/row compaction, exact Green's Theorem analytical 4x4 area integration with per-row backdrop winding propagation, painter-ordered sparse-strip coalescing, and optional pure-compute fine compositing.
// Time complexity: O(C*S + T_seg * log^2(T_seg) + T_act + R_act + P_cov), where C is raw curves, S <= 32 adaptive subdivisions per curve, T_seg is tile-clipped segments, T_act is unique active 4x4 edge tiles, R_act is active (path, tile_y) rows, and P_cov is covered pixels in fine rasterization. Interior filled spans of arbitrary width emit one O(1) strip record with zero per-pixel edge work.
// Space complexity: O(C*S + T_seg + T_act + N_strips + N_alpha_cols) bounded device storage with explicit overflow counters (fail-closed) and <= 6 KiB workgroup shared memory per dispatch; zero CPU tessellation and zero per-scale path atlas textures.

const SPARSE_SEG_LINE: u32 = 0u;
const SPARSE_SEG_QUAD: u32 = 1u;
const SPARSE_SEG_CUBIC: u32 = 2u;

const SPARSE_FILL_NONZERO: u32 = 0u;
const SPARSE_FILL_EVENODD: u32 = 1u;

const SPARSE_PAINT_SOLID: u32 = 0u;
const SPARSE_PAINT_LINEAR_GRADIENT: u32 = 1u;
const SPARSE_PAINT_RADIAL_GRADIENT: u32 = 2u;

const SPARSE_MAX_SUBDIV: u32 = 32u;
const SPARSE_FLATTEN_TOL: f32 = 0.25;
const SPARSE_SENTINEL: u32 = 0xFFFFFFFFu;
const SPARSE_FLAG_SOLID_SPAN: u32 = 0x10000u;

const OVERFLOW_FLAT_LINES: u32 = 1u;
const OVERFLOW_TILE_SEGS: u32 = 2u;
const OVERFLOW_ACTIVE_TILES: u32 = 4u;
const OVERFLOW_ACTIVE_ROWS: u32 = 8u;
const OVERFLOW_STRIPS: u32 = 16u;
const OVERFLOW_ALPHA_COLS: u32 = 32u;

// Indirect dispatch slot indices (each slot is 4 x u32 = 16 bytes for clean alignment,
// with dispatchWorkgroupsIndirect consuming the first 3 u32s: x, y, z).
const INDIRECT_BIN: u32 = 0u;
const INDIRECT_PAD: u32 = 1u;
const INDIRECT_SORT_LOCAL: u32 = 2u;
const INDIRECT_SCAN_TILES_LOCAL: u32 = 3u;
const INDIRECT_SCAN_TILES_BLOCKS: u32 = 4u;
const INDIRECT_SCATTER_TILES: u32 = 5u;
const INDIRECT_RASTERIZE_TILES: u32 = 6u;
const INDIRECT_COUNT_ROWS: u32 = 7u;
const INDIRECT_SCAN_ROWS_LOCAL: u32 = 8u;
const INDIRECT_SCAN_ROWS_BLOCKS: u32 = 9u;
const INDIRECT_EMIT_STRIPS: u32 = 10u;
// Slots 12.. are reserved for outer bitonic sort dispatches (up to 160 steps).
const INDIRECT_SORT_STEPS_BASE: u32 = 12u;

struct SparseStripUniforms {
    viewport_width: u32,
    viewport_height: u32,
    tile_cols: u32,
    tile_rows: u32,
    path_count: u32,
    raw_segment_count: u32,
    max_flat_lines: u32,
    max_tile_segments: u32,
    max_active_tiles: u32,
    max_active_rows: u32,
    max_strips: u32,
    max_alpha_cols: u32,
    dpi_scale: f32,
    clear_r: f32,
    clear_g: f32,
    clear_b: f32,
    clear_a: f32,
    sort_step_count: u32,
    pad0: u32,
    pad1: u32,
};

struct SparsePathDescriptor {
    transform: mat4x4<f32>,
    color: vec4<f32>,
    clip_rect: vec4<f32>,
    paint_params0: vec4<f32>,
    paint_params1: vec4<f32>,
    fill_rule: u32,
    paint_type: u32,
    stop_offset: u32,
    stop_count: u32,
};

struct SparseCurveSegment {
    p0: vec2<f32>,
    p1: vec2<f32>,
    p2: vec2<f32>,
    p3: vec2<f32>,
    segment_type: u32,
    path_index: u32,
    flags: u32,
    pad0: u32,
};

struct FlatLine {
    p0: vec2<f32>,
    p1: vec2<f32>,
    path_index: u32,
    dir_flag: u32,
    pad0: u32,
    pad1: u32,
};

struct TileSegment {
    p0: vec2<f32>,
    p1: vec2<f32>,
    dir_flag: u32,
    pad0: u32,
};

struct TileSortEntry {
    path_index: u32,
    tile_xy: u32,
    seg_index: u32,
    pad0: u32,
};

struct ActiveTile {
    path_index: u32,
    tile_xy: u32,
    seg_start: u32,
    seg_end: u32,
    row_delta: vec4<f32>,
};

struct ActiveRow {
    path_index: u32,
    tile_y: u32,
    tile_start: u32,
    tile_end: u32,
    strip_count: u32,
    alpha_count: u32,
    strip_offset: u32,
    alpha_offset: u32,
};

struct SparseStrip {
    path_index: u32,
    tile_x_and_y: u32,
    tile_count_flags: u32,
    alpha_or_offset: u32,
};

struct SparseGradientStop {
    color: vec4<f32>,
    offset: f32,
    pad0: f32,
    pad1: f32,
    pad2: f32,
};

struct SparseCounters {
    flat_line_count: atomic<u32>,
    tile_seg_count: atomic<u32>,
    active_tile_seg_count: u32,
    padded_sort_count: u32,
    active_tile_count: u32,
    active_row_count: u32,
    strip_count: u32,
    alpha_col_count: u32,
    overflow_flags: atomic<u32>,
    pad0: u32,
    pad1: u32,
    pad2: u32,
};

struct DispatchIndirectSlot {
    x: u32,
    y: u32,
    z: u32,
    pad: u32,
};

struct DrawIndirectArgs {
    vertex_count: u32,
    instance_count: u32,
    first_vertex: u32,
    first_instance: u32,
};

struct SortStepUniform {
    stage_k: u32,
    step_j: u32,
    pad0: u32,
    pad1: u32,
};

struct SortStepSpec {
    stage_k: u32,
    step_j: u32,
    is_local_merge: u32,
    pad0: u32,
};

// Binding groups are kept compact (<= 7 storage bindings per entry point) to stay
// well inside WebGPU's mandatory 8-storage-buffer-per-stage limit.
@group(0) @binding(0) var<uniform> uniforms: SparseStripUniforms;
@group(0) @binding(1) var<storage, read> paths: array<SparsePathDescriptor>;
@group(0) @binding(2) var<storage, read> raw_segments: array<SparseCurveSegment>;
@group(0) @binding(3) var<storage, read_write> flat_lines: array<FlatLine>;
@group(0) @binding(4) var<storage, read_write> counters: SparseCounters;
@group(0) @binding(5) var<storage, read_write> indirect_slots: array<DispatchIndirectSlot>;
@group(0) @binding(6) var<storage, read_write> tile_segments: array<TileSegment>;
@group(0) @binding(7) var<storage, read_write> sort_entries: array<TileSortEntry>;
@group(0) @binding(8) var<uniform> sort_step: SortStepUniform;
@group(0) @binding(9) var<storage, read> sort_step_specs: array<SortStepSpec>;

@group(1) @binding(0) var<storage, read_write> tile_scan_meta: array<vec2<u32>>;
@group(1) @binding(1) var<storage, read_write> block_totals: array<vec2<u32>>;
@group(1) @binding(2) var<storage, read_write> active_tiles: array<ActiveTile>;
@group(1) @binding(3) var<storage, read_write> active_rows: array<ActiveRow>;
@group(1) @binding(4) var<storage, read_write> tile_local_areas: array<vec4<f32>>;
@group(1) @binding(5) var<storage, read_write> sparse_strips: array<SparseStrip>;
@group(1) @binding(6) var<storage, read_write> strip_alphas: array<u32>;
@group(1) @binding(7) var<storage, read_write> draw_indirect: DrawIndirectArgs;
@group(1) @binding(8) var<storage, read> gradient_stops: array<SparseGradientStop>;
@group(1) @binding(9) var<storage, read_write> compute_pixels: array<u32>;

// Shared workgroup storage for local bitonic sort (512 elements = 6 KiB) and scans (256 elements = 2 KiB).
var<workgroup> sh_sort_keys: array<vec2<u32>, 512>;
var<workgroup> sh_sort_vals: array<u32, 512>;
var<workgroup> sh_scan: array<vec2<u32>, 256>;

fn transform_point(m: mat4x4<f32>, p: vec2<f32>, dpi: f32) -> vec2<f32> {
    let hp = m * vec4<f32>(p, 0.0, 1.0);
    let w = select(hp.w, 1.0e-5, abs(hp.w) < 1.0e-5);
    return (hp.xy / w) * dpi;
}

fn eval_quad(p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>, t: f32) -> vec2<f32> {
    let omt = 1.0 - t;
    return omt * omt * p0 + 2.0 * omt * t * p1 + t * t * p2;
}

fn eval_cubic(p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>, p3: vec2<f32>, t: f32) -> vec2<f32> {
    let omt = 1.0 - t;
    let omt2 = omt * omt;
    let t2 = t * t;
    return omt2 * omt * p0 + 3.0 * omt2 * t * p1 + 3.0 * omt * t2 * p2 + t2 * t * p3;
}

fn emit_flat_line_clipped(raw_a: vec2<f32>, raw_b: vec2<f32>, path_index: u32, clip_rect: vec4<f32>) {
    if (raw_a.y == raw_b.y) {
        return;
    }

    var a = raw_a;
    var b = raw_b;
    var dir_flag = 1u;
    if (a.y > b.y) {
        let tmp = a;
        a = b;
        b = tmp;
        dir_flag = 0u;
    }

    let vp_w = f32(uniforms.viewport_width);
    let vp_h = f32(uniforms.viewport_height);
    let min_y = max(0.0, clip_rect.y);
    let max_y = min(vp_h, clip_rect.w);
    if (b.y <= min_y || a.y >= max_y || max_y <= min_y) {
        return;
    }

    let dy_full = b.y - a.y;
    if (a.y < min_y) {
        let t = (min_y - a.y) / dy_full;
        a = vec2<f32>(mix(a.x, b.x, t), min_y);
    }
    if (b.y > max_y) {
        let t = (max_y - a.y) / (b.y - a.y);
        b = vec2<f32>(mix(a.x, b.x, t), max_y);
    }
    if (b.y <= a.y) {
        return;
    }

    // Segments strictly right of the viewport cannot contribute to left-to-right winding.
    if (min(a.x, b.x) >= vp_w) {
        return;
    }

    // Clip against x = vp_w first (discard portion with x > vp_w).
    if (max(a.x, b.x) > vp_w) {
        let t = (vp_w - a.x) / (b.x - a.x);
        let y_cross = mix(a.y, b.y, t);
        if (a.x > vp_w) {
            a = vec2<f32>(vp_w, y_cross);
        } else {
            b = vec2<f32>(vp_w, y_cross);
        }
        if (b.y <= a.y) {
            return;
        }
    }

    // Segments strictly left of x = 0 still affect backdrop winding; clamp X to 0.
    if (max(a.x, b.x) <= 0.0) {
        let idx = atomicAdd(&counters.flat_line_count, 1u);
        if (idx < uniforms.max_flat_lines) {
            flat_lines[idx] = FlatLine(vec2<f32>(0.0, a.y), vec2<f32>(0.0, b.y), path_index, dir_flag, 0u, 0u);
        } else {
            atomicOr(&counters.overflow_flags, OVERFLOW_FLAT_LINES);
        }
        return;
    }

    // If the segment crosses x = 0, split into a clamped left-edge segment and an interior segment.
    if (min(a.x, b.x) < 0.0) {
        let t = (0.0 - a.x) / (b.x - a.x);
        let y_cross = mix(a.y, b.y, t);
        var left_a: vec2<f32>;
        var left_b: vec2<f32>;
        var in_a: vec2<f32>;
        var in_b: vec2<f32>;
        if (a.x < 0.0) {
            left_a = vec2<f32>(0.0, a.y);
            left_b = vec2<f32>(0.0, y_cross);
            in_a = vec2<f32>(0.0, y_cross);
            in_b = b;
        } else {
            in_a = a;
            in_b = vec2<f32>(0.0, y_cross);
            left_a = vec2<f32>(0.0, y_cross);
            left_b = vec2<f32>(0.0, b.y);
        }
        if (left_b.y > left_a.y) {
            let idx0 = atomicAdd(&counters.flat_line_count, 1u);
            if (idx0 < uniforms.max_flat_lines) {
                flat_lines[idx0] = FlatLine(left_a, left_b, path_index, dir_flag, 0u, 0u);
            } else {
                atomicOr(&counters.overflow_flags, OVERFLOW_FLAT_LINES);
            }
        }
        if (in_b.y > in_a.y) {
            let idx1 = atomicAdd(&counters.flat_line_count, 1u);
            if (idx1 < uniforms.max_flat_lines) {
                flat_lines[idx1] = FlatLine(in_a, in_b, path_index, dir_flag, 0u, 0u);
            } else {
                atomicOr(&counters.overflow_flags, OVERFLOW_FLAT_LINES);
            }
        }
        return;
    }

    let idx = atomicAdd(&counters.flat_line_count, 1u);
    if (idx < uniforms.max_flat_lines) {
        flat_lines[idx] = FlatLine(a, b, path_index, dir_flag, 0u, 0u);
    } else {
        atomicOr(&counters.overflow_flags, OVERFLOW_FLAT_LINES);
    }
}

// Stage 1: Transform raw analytic curves and adaptively flatten via Wang's formula.
@compute @workgroup_size(64)
fn cs_flatten_paths(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let seg_idx = global_id.x;
    if (seg_idx >= uniforms.raw_segment_count) {
        return;
    }

    let seg = raw_segments[seg_idx];
    let path = paths[seg.path_index];
    let dpi = uniforms.dpi_scale;

    if (seg.segment_type == SPARSE_SEG_LINE) {
        let p0 = transform_point(path.transform, seg.p0, dpi);
        let p1 = transform_point(path.transform, seg.p1, dpi);
        emit_flat_line_clipped(p0, p1, seg.path_index, path.clip_rect);
        return;
    }

    if (seg.segment_type == SPARSE_SEG_QUAD) {
        let p0 = transform_point(path.transform, seg.p0, dpi);
        let p1 = transform_point(path.transform, seg.p1, dpi);
        let p2 = transform_point(path.transform, seg.p2, dpi);
        let dev = 0.25 * length(p0 - 2.0 * p1 + p2);
        let count = clamp(u32(ceil(sqrt(max(dev, 0.0) / SPARSE_FLATTEN_TOL))), 1u, SPARSE_MAX_SUBDIV);
        var prev = p0;
        let inv_count = 1.0 / f32(count);
        for (var i = 1u; i <= count; i = i + 1u) {
            let cur = select(eval_quad(p0, p1, p2, f32(i) * inv_count), p2, i == count);
            emit_flat_line_clipped(prev, cur, seg.path_index, path.clip_rect);
            prev = cur;
        }
        return;
    }

    if (seg.segment_type == SPARSE_SEG_CUBIC) {
        let p0 = transform_point(path.transform, seg.p0, dpi);
        let p1 = transform_point(path.transform, seg.p1, dpi);
        let p2 = transform_point(path.transform, seg.p2, dpi);
        let p3 = transform_point(path.transform, seg.p3, dpi);
        let d0 = length(p0 - 2.0 * p1 + p2);
        let d1 = length(p1 - 2.0 * p2 + p3);
        let dev = 0.75 * max(d0, d1);
        let count = clamp(u32(ceil(sqrt(max(dev, 0.0) / SPARSE_FLATTEN_TOL))), 1u, SPARSE_MAX_SUBDIV);
        var prev = p0;
        let inv_count = 1.0 / f32(count);
        for (var i = 1u; i <= count; i = i + 1u) {
            let cur = select(eval_cubic(p0, p1, p2, p3, f32(i) * inv_count), p3, i == count);
            emit_flat_line_clipped(prev, cur, seg.path_index, path.clip_rect);
            prev = cur;
        }
    }
}

@compute @workgroup_size(1)
fn cs_prepare_bin_dispatch() {
    let flat_count = min(atomicLoad(&counters.flat_line_count), uniforms.max_flat_lines);
    let wg = (flat_count + 63u) / 64u;
    indirect_slots[INDIRECT_BIN] = DispatchIndirectSlot(wg, 1u, 1u, 0u);
}

fn emit_tile_segment(path_index: u32, tx: u32, ty: u32, local_a: vec2<f32>, local_b: vec2<f32>, dir_flag: u32) {
    if (local_b.y <= local_a.y) {
        return;
    }
    let idx = atomicAdd(&counters.tile_seg_count, 1u);
    if (idx < uniforms.max_tile_segments) {
        tile_segments[idx] = TileSegment(local_a, local_b, dir_flag, 0u);
        sort_entries[idx] = TileSortEntry(path_index, (ty << 16u) | tx, idx, 0u);
    } else {
        atomicOr(&counters.overflow_flags, OVERFLOW_TILE_SEGS);
    }
}

// Stage 2: Clip flattened screen-space segments into exact 4x4 tiles.
@compute @workgroup_size(64)
fn cs_bin_tile_segments(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let flat_count = min(atomicLoad(&counters.flat_line_count), uniforms.max_flat_lines);
    let line_idx = global_id.x;
    if (line_idx >= flat_count) {
        return;
    }

    let line = flat_lines[line_idx];
    let p0 = line.p0;
    let p1 = line.p1;
    if (p1.y <= p0.y || uniforms.tile_cols == 0u || uniforms.tile_rows == 0u) {
        return;
    }

    let ty_min = min(uniforms.tile_rows - 1u, u32(floor(max(p0.y, 0.0) * 0.25)));
    let ty_max = min(uniforms.tile_rows - 1u, u32(floor(max(p1.y - 1.0e-5, p0.y) * 0.25)));
    let inv_dy = 1.0 / (p1.y - p0.y);

    for (var ty = ty_min; ty <= ty_max; ty = ty + 1u) {
        let row_y0 = f32(ty * 4u);
        let row_y1 = row_y0 + 4.0;
        let ya = max(p0.y, row_y0);
        let yb = min(p1.y, row_y1);
        if (yb <= ya) {
            continue;
        }
        let xa = mix(p0.x, p1.x, (ya - p0.y) * inv_dy);
        let xb = mix(p0.x, p1.x, (yb - p0.y) * inv_dy);

        let left_x = min(xa, xb);
        let right_x = max(xa, xb);
        let tx_min = min(uniforms.tile_cols - 1u, u32(floor(max(left_x, 0.0) * 0.25)));
        let tx_max = min(uniforms.tile_cols - 1u, u32(floor(max(right_x - 1.0e-5, left_x) * 0.25)));

        if (tx_min == tx_max) {
            let ox = f32(tx_min * 4u);
            emit_tile_segment(
                line.path_index,
                tx_min,
                ty,
                vec2<f32>(clamp(xa - ox, 0.0, 4.0), clamp(ya - row_y0, 0.0, 4.0)),
                vec2<f32>(clamp(xb - ox, 0.0, 4.0), clamp(yb - row_y0, 0.0, 4.0)),
                line.dir_flag);
        } else {
            let dx = xb - xa;
            let inv_dx = 1.0 / dx;
            for (var tx = tx_min; tx <= tx_max; tx = tx + 1u) {
                let ox = f32(tx * 4u);
                let tx_lo = ox;
                let tx_hi = ox + 4.0;
                var cx0 = clamp(xa, tx_lo, tx_hi);
                var cx1 = clamp(xb, tx_lo, tx_hi);
                if (cx0 == cx1) {
                    continue;
                }
                let cy0 = ya + (cx0 - xa) * inv_dx * (yb - ya);
                let cy1 = ya + (cx1 - xa) * inv_dx * (yb - ya);
                if (cy0 <= cy1) {
                    emit_tile_segment(
                        line.path_index,
                        tx,
                        ty,
                        vec2<f32>(clamp(cx0 - ox, 0.0, 4.0), clamp(cy0 - row_y0, 0.0, 4.0)),
                        vec2<f32>(clamp(cx1 - ox, 0.0, 4.0), clamp(cy1 - row_y0, 0.0, 4.0)),
                        line.dir_flag);
                } else {
                    emit_tile_segment(
                        line.path_index,
                        tx,
                        ty,
                        vec2<f32>(clamp(cx1 - ox, 0.0, 4.0), clamp(cy1 - row_y0, 0.0, 4.0)),
                        vec2<f32>(clamp(cx0 - ox, 0.0, 4.0), clamp(cy0 - row_y0, 0.0, 4.0)),
                        line.dir_flag);
                }
            }
        }
    }
}

fn next_power_of_two_min_512(value: u32) -> u32 {
    if (value == 0u) {
        return 0u;
    }
    var p = 512u;
    while (p < value && p < uniforms.max_tile_segments) {
        p = p << 1u;
    }
    return min(p, uniforms.max_tile_segments);
}

@compute @workgroup_size(1)
fn cs_prepare_sort_dispatch() {
    let n = min(atomicLoad(&counters.tile_seg_count), uniforms.max_tile_segments);
    let padded_n = next_power_of_two_min_512(n);
    counters.active_tile_seg_count = n;
    counters.padded_sort_count = padded_n;
    counters.active_tile_count = 0u;
    counters.active_row_count = 0u;
    counters.strip_count = 0u;
    counters.alpha_col_count = 0u;

    draw_indirect = DrawIndirectArgs(6u, 0u, 0u, 0u);

    let pad_count = select(0u, padded_n - n, padded_n > n);
    indirect_slots[INDIRECT_PAD] = DispatchIndirectSlot((pad_count + 63u) / 64u, 1u, 1u, 0u);
    indirect_slots[INDIRECT_SORT_LOCAL] = DispatchIndirectSlot(padded_n / 512u, 1u, 1u, 0u);

    let tile_scan_blocks = select(0u, (n + 255u) / 256u, n > 0u);
    indirect_slots[INDIRECT_SCAN_TILES_LOCAL] = DispatchIndirectSlot(tile_scan_blocks, 1u, 1u, 0u);
    indirect_slots[INDIRECT_SCAN_TILES_BLOCKS] = DispatchIndirectSlot(select(0u, 1u, n > 0u), 1u, 1u, 0u);
    indirect_slots[INDIRECT_SCATTER_TILES] = DispatchIndirectSlot((n + 63u) / 64u, 1u, 1u, 0u);

    // Zero downstream slots in case n == 0.
    indirect_slots[INDIRECT_RASTERIZE_TILES] = DispatchIndirectSlot(0u, 1u, 1u, 0u);
    indirect_slots[INDIRECT_COUNT_ROWS] = DispatchIndirectSlot(0u, 1u, 1u, 0u);
    indirect_slots[INDIRECT_SCAN_ROWS_LOCAL] = DispatchIndirectSlot(0u, 1u, 1u, 0u);
    indirect_slots[INDIRECT_SCAN_ROWS_BLOCKS] = DispatchIndirectSlot(0u, 1u, 1u, 0u);
    indirect_slots[INDIRECT_EMIT_STRIPS] = DispatchIndirectSlot(0u, 1u, 1u, 0u);

    for (var s = 0u; s < uniforms.sort_step_count; s = s + 1u) {
        let spec = sort_step_specs[s];
        var wg = 0u;
        if (padded_n >= spec.stage_k) {
            wg = select((padded_n / 2u + 255u) / 256u, padded_n / 512u, spec.is_local_merge != 0u);
        }
        indirect_slots[INDIRECT_SORT_STEPS_BASE + s] = DispatchIndirectSlot(wg, 1u, 1u, 0u);
    }
}

@compute @workgroup_size(64)
fn cs_pad_sort_entries(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let idx = counters.active_tile_seg_count + global_id.x;
    if (idx >= counters.padded_sort_count) {
        return;
    }
    sort_entries[idx] = TileSortEntry(SPARSE_SENTINEL, SPARSE_SENTINEL, SPARSE_SENTINEL, 0u);
}

fn sort_key_gt(ka: vec2<u32>, va: u32, kb: vec2<u32>, vb: u32) -> bool {
    if (ka.x != kb.x) {
        return ka.x > kb.x;
    }
    if (ka.y != kb.y) {
        return ka.y > kb.y;
    }
    return va > vb;
}

// Stage 3a: Workgroup-local bitonic sort for 512 elements per workgroup (stages k = 2..512).
@compute @workgroup_size(256)
fn cs_bitonic_sort_local(
    @builtin(workgroup_id) wg_id: vec3<u32>,
    @builtin(local_invocation_id) local_id: vec3<u32>) {
    let base = wg_id.x * 512u;
    let lid = local_id.x;

    let e0 = sort_entries[base + lid];
    let e1 = sort_entries[base + lid + 256u];
    sh_sort_keys[lid] = vec2<u32>(e0.path_index, e0.tile_xy);
    sh_sort_vals[lid] = e0.seg_index;
    sh_sort_keys[lid + 256u] = vec2<u32>(e1.path_index, e1.tile_xy);
    sh_sort_vals[lid + 256u] = e1.seg_index;
    workgroupBarrier();

    for (var k = 2u; k <= 512u; k = k << 1u) {
        for (var j = k >> 1u; j > 0u; j = j >> 1u) {
            let low_mask = j - 1u;
            let a = ((lid & ~low_mask) << 1u) | (lid & low_mask);
            let b = a | j;
            let ascending = ((base + a) & k) == 0u;
            let ka = sh_sort_keys[a];
            let va = sh_sort_vals[a];
            let kb = sh_sort_keys[b];
            let vb = sh_sort_vals[b];
            let should_swap = select(sort_key_gt(kb, vb, ka, va), sort_key_gt(ka, va, kb, vb), ascending);
            if (should_swap) {
                sh_sort_keys[a] = kb;
                sh_sort_vals[a] = vb;
                sh_sort_keys[b] = ka;
                sh_sort_vals[b] = va;
            }
            workgroupBarrier();
        }
    }

    sort_entries[base + lid] = TileSortEntry(sh_sort_keys[lid].x, sh_sort_keys[lid].y, sh_sort_vals[lid], 0u);
    sort_entries[base + lid + 256u] = TileSortEntry(sh_sort_keys[lid + 256u].x, sh_sort_keys[lid + 256u].y, sh_sort_vals[lid + 256u], 0u);
}

// Stage 3b: Global bitonic compare-exchange step for j >= 512.
@compute @workgroup_size(256)
fn cs_bitonic_sort_step(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let gid = global_id.x;
    let half_n = counters.padded_sort_count >> 1u;
    if (gid >= half_n) {
        return;
    }

    let j = sort_step.step_j;
    let k = sort_step.stage_k;
    let low_mask = j - 1u;
    let a = ((gid & ~low_mask) << 1u) | (gid & low_mask);
    let b = a | j;
    let ascending = (a & k) == 0u;

    let ea = sort_entries[a];
    let eb = sort_entries[b];
    let ka = vec2<u32>(ea.path_index, ea.tile_xy);
    let kb = vec2<u32>(eb.path_index, eb.tile_xy);
    let should_swap = select(sort_key_gt(kb, eb.seg_index, ka, ea.seg_index), sort_key_gt(ka, ea.seg_index, kb, eb.seg_index), ascending);
    if (should_swap) {
        sort_entries[a] = eb;
        sort_entries[b] = ea;
    }
}

// Stage 3c: Workgroup-local bitonic merge for all trailing inner steps j = 256..1 of stage k >= 1024.
@compute @workgroup_size(256)
fn cs_bitonic_merge_local(
    @builtin(workgroup_id) wg_id: vec3<u32>,
    @builtin(local_invocation_id) local_id: vec3<u32>) {
    let base = wg_id.x * 512u;
    let lid = local_id.x;
    let k = sort_step.stage_k;

    let e0 = sort_entries[base + lid];
    let e1 = sort_entries[base + lid + 256u];
    sh_sort_keys[lid] = vec2<u32>(e0.path_index, e0.tile_xy);
    sh_sort_vals[lid] = e0.seg_index;
    sh_sort_keys[lid + 256u] = vec2<u32>(e1.path_index, e1.tile_xy);
    sh_sort_vals[lid + 256u] = e1.seg_index;
    workgroupBarrier();

    let ascending = (base & k) == 0u;
    for (var j = 256u; j > 0u; j = j >> 1u) {
        let low_mask = j - 1u;
        let a = ((lid & ~low_mask) << 1u) | (lid & low_mask);
        let b = a | j;
        let ka = sh_sort_keys[a];
        let va = sh_sort_vals[a];
        let kb = sh_sort_keys[b];
        let vb = sh_sort_vals[b];
        let should_swap = select(sort_key_gt(kb, vb, ka, va), sort_key_gt(ka, va, kb, vb), ascending);
        if (should_swap) {
            sh_sort_keys[a] = kb;
            sh_sort_vals[a] = vb;
            sh_sort_keys[b] = ka;
            sh_sort_vals[b] = va;
        }
        workgroupBarrier();
    }

    sort_entries[base + lid] = TileSortEntry(sh_sort_keys[lid].x, sh_sort_keys[lid].y, sh_sort_vals[lid], 0u);
    sort_entries[base + lid + 256u] = TileSortEntry(sh_sort_keys[lid + 256u].x, sh_sort_keys[lid + 256u].y, sh_sort_vals[lid + 256u], 0u);
}

// Stage 4a: Local inclusive scan of unique active tiles and active (path, tile_y) rows.
@compute @workgroup_size(256)
fn cs_scan_unique_tiles_local(
    @builtin(workgroup_id) wg_id: vec3<u32>,
    @builtin(local_invocation_id) local_id: vec3<u32>) {
    let lid = local_id.x;
    let gid = wg_id.x * 256u + lid;
    let n = counters.active_tile_seg_count;

    var is_new_tile = 0u;
    var is_new_row = 0u;
    if (gid < n) {
        let cur = sort_entries[gid];
        if (gid == 0u) {
            is_new_tile = 1u;
            is_new_row = 1u;
        } else {
            let prev = sort_entries[gid - 1u];
            if (cur.path_index != prev.path_index || cur.tile_xy != prev.tile_xy) {
                is_new_tile = 1u;
            }
            if (cur.path_index != prev.path_index || (cur.tile_xy >> 16u) != (prev.tile_xy >> 16u)) {
                is_new_row = 1u;
            }
        }
    }

    sh_scan[lid] = vec2<u32>(is_new_tile, is_new_row);
    workgroupBarrier();

    // Hillis-Steele inclusive scan across 256 lanes.
    for (var offset = 1u; offset < 256u; offset = offset << 1u) {
        var addend = vec2<u32>(0u);
        if (lid >= offset) {
            addend = sh_scan[lid - offset];
        }
        workgroupBarrier();
        sh_scan[lid] = sh_scan[lid] + addend;
        workgroupBarrier();
    }

    if (gid < n) {
        let inc = sh_scan[lid];
        tile_scan_meta[gid] = vec2<u32>(
            (inc.x & 0x7FFFFFFFu) | (is_new_tile << 31u),
            (inc.y & 0x7FFFFFFFu) | (is_new_row << 31u));
    }

    if (lid == 255u) {
        block_totals[wg_id.x] = sh_scan[255];
    }
}

// Stage 4b: Exclusive prefix scan over all block totals (supports unlimited blocks via chunked carry).
@compute @workgroup_size(256)
fn cs_scan_block_totals(@builtin(local_invocation_id) local_id: vec3<u32>) {
    let lid = local_id.x;
    let n = counters.active_tile_seg_count;
    let num_blocks = (n + 255u) / 256u;
    let max_blocks = (uniforms.max_tile_segments + 255u) / 256u;
    var carry = vec2<u32>(0u);

    for (var chunk_start = 0u; chunk_start < max_blocks; chunk_start = chunk_start + 256u) {
        let idx = chunk_start + lid;
        var val = vec2<u32>(0u);
        if (idx < num_blocks) {
            val = block_totals[idx];
        }
        sh_scan[lid] = val;
        workgroupBarrier();

        for (var offset = 1u; offset < 256u; offset = offset << 1u) {
            var addend = vec2<u32>(0u);
            if (lid >= offset) {
                addend = sh_scan[lid - offset];
            }
            workgroupBarrier();
            sh_scan[lid] = sh_scan[lid] + addend;
            workgroupBarrier();
        }

        if (idx < num_blocks) {
            // Convert inclusive chunk scan to exclusive offset + running carry.
            block_totals[idx] = carry + sh_scan[lid] - val;
        }
        carry = carry + sh_scan[255];
        workgroupBarrier();
    }

    if (lid == 0u) {
        let total_tiles = min(carry.x, uniforms.max_active_tiles);
        let total_rows = min(carry.y, uniforms.max_active_rows);
        if (carry.x > uniforms.max_active_tiles) {
            atomicOr(&counters.overflow_flags, OVERFLOW_ACTIVE_TILES);
        }
        if (carry.y > uniforms.max_active_rows) {
            atomicOr(&counters.overflow_flags, OVERFLOW_ACTIVE_ROWS);
        }
        counters.active_tile_count = total_tiles;
        counters.active_row_count = total_rows;
        indirect_slots[INDIRECT_RASTERIZE_TILES] = DispatchIndirectSlot((total_tiles + 63u) / 64u, 1u, 1u, 0u);
        indirect_slots[INDIRECT_COUNT_ROWS] = DispatchIndirectSlot((total_rows + 63u) / 64u, 1u, 1u, 0u);
        indirect_slots[INDIRECT_SCAN_ROWS_LOCAL] = DispatchIndirectSlot((total_rows + 255u) / 256u, 1u, 1u, 0u);
        indirect_slots[INDIRECT_SCAN_ROWS_BLOCKS] = DispatchIndirectSlot(select(0u, 1u, total_rows > 0u), 1u, 1u, 0u);
        indirect_slots[INDIRECT_EMIT_STRIPS] = DispatchIndirectSlot((total_rows + 63u) / 64u, 1u, 1u, 0u);
    }
}

// Stage 4c: Scatter sorted active tiles and active rows without atomics.
@compute @workgroup_size(64)
fn cs_scatter_active_tiles(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let gid = global_id.x;
    let n = counters.active_tile_seg_count;
    if (gid >= n) {
        return;
    }

    let blk = block_totals[gid >> 8u];
    let scan_entry = tile_scan_meta[gid];
    let is_new_tile = (scan_entry.x >> 31u) != 0u;
    let is_new_row = (scan_entry.y >> 31u) != 0u;
    let tile_id = blk.x + (scan_entry.x & 0x7FFFFFFFu) - 1u;
    let row_id = blk.y + (scan_entry.y & 0x7FFFFFFFu) - 1u;
    let entry = sort_entries[gid];

    if (is_new_tile) {
        if (tile_id < uniforms.max_active_tiles) {
            active_tiles[tile_id].path_index = entry.path_index;
            active_tiles[tile_id].tile_xy = entry.tile_xy;
            active_tiles[tile_id].seg_start = gid;
        }
        if (gid > 0u && tile_id > 0u && (tile_id - 1u) < uniforms.max_active_tiles) {
            active_tiles[tile_id - 1u].seg_end = gid;
        }
    }
    if (gid == n - 1u && tile_id < uniforms.max_active_tiles) {
        active_tiles[tile_id].seg_end = n;
    }

    if (is_new_row) {
        if (row_id < uniforms.max_active_rows) {
            active_rows[row_id].path_index = entry.path_index;
            active_rows[row_id].tile_y = entry.tile_xy >> 16u;
            active_rows[row_id].tile_start = tile_id;
        }
        if (gid > 0u && row_id > 0u && (row_id - 1u) < uniforms.max_active_rows) {
            active_rows[row_id - 1u].tile_end = min(tile_id, counters.active_tile_count);
        }
    }
    if (gid == n - 1u && row_id < uniforms.max_active_rows) {
        active_rows[row_id].tile_end = counters.active_tile_count;
    }
}

fn eval_col_trapezoid(px0: f32, xa: f32, xb: f32, x_min: f32, x_max: f32, dx: f32, dy: f32, dir: f32) -> f32 {
    let px1 = px0 + 1.0;
    var contrib = 0.0;
    if (x_max <= px0) {
        contrib = dy;
    } else if (x_min < px1) {
        if (abs(dx) < 1.0e-6) {
            let cx = clamp(0.5 * (xa + xb), px0, px1);
            contrib = dy * (px1 - cx);
        } else {
            let inv_dx = 1.0 / abs(dx);
            let left_span = max(0.0, px0 - x_min);
            let dy_left = dy * (left_span * inv_dx);
            let c0 = clamp(x_min, px0, px1);
            let c1 = clamp(x_max, px0, px1);
            let dy_in = dy * ((c1 - c0) * inv_dx);
            let area_in = dy_in * (px1 - 0.5 * (c0 + c1));
            contrib = dy_left + area_in;
        }
    }
    return dir * contrib;
}

// Exact Green's Theorem analytical 4-column signed area contribution for one clipped
// line sub-segment inside a single pixel row y in [row_y, row_y + 1].
fn accumulate_row_trapezoid(xa: f32, xb: f32, dy: f32, dir: f32) -> vec4<f32> {
    let x_min = min(xa, xb);
    let x_max = max(xa, xb);
    let dx = xb - xa;
    return vec4<f32>(
        eval_col_trapezoid(0.0, xa, xb, x_min, x_max, dx, dy, dir),
        eval_col_trapezoid(1.0, xa, xb, x_min, x_max, dx, dy, dir),
        eval_col_trapezoid(2.0, xa, xb, x_min, x_max, dx, dy, dir),
        eval_col_trapezoid(3.0, xa, xb, x_min, x_max, dx, dy, dir));
}

// Stage 4d: Evaluate exact analytical 4x4 coverage and right-edge row winding delta per active tile.
@compute @workgroup_size(64)
fn cs_rasterize_active_tiles(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let tile_id = global_id.x;
    if (tile_id >= counters.active_tile_count) {
        return;
    }

    let tile = active_tiles[tile_id];
    var area0 = vec4<f32>(0.0);
    var area1 = vec4<f32>(0.0);
    var area2 = vec4<f32>(0.0);
    var area3 = vec4<f32>(0.0);
    var d0 = 0.0;
    var d1 = 0.0;
    var d2 = 0.0;
    var d3 = 0.0;

    for (var s = tile.seg_start; s < tile.seg_end; s = s + 1u) {
        let seg_idx = sort_entries[s].seg_index;
        let seg = tile_segments[seg_idx];
        let p0 = seg.p0;
        let p1 = seg.p1;
        let seg_dy = p1.y - p0.y;
        if (seg_dy <= 0.0) {
            continue;
        }
        let dir = select(-1.0, 1.0, seg.dir_flag != 0u);
        let inv_seg_dy = 1.0 / seg_dy;

        let ya0 = max(p0.y, 0.0);
        let yb0 = min(p1.y, 1.0);
        let dy0 = yb0 - ya0;
        if (dy0 > 0.0) {
            let xa = mix(p0.x, p1.x, (ya0 - p0.y) * inv_seg_dy);
            let xb = mix(p0.x, p1.x, (yb0 - p0.y) * inv_seg_dy);
            area0 = area0 + accumulate_row_trapezoid(xa, xb, dy0, dir);
            d0 = d0 + dir * dy0;
        }

        let ya1 = max(p0.y, 1.0);
        let yb1 = min(p1.y, 2.0);
        let dy1 = yb1 - ya1;
        if (dy1 > 0.0) {
            let xa = mix(p0.x, p1.x, (ya1 - p0.y) * inv_seg_dy);
            let xb = mix(p0.x, p1.x, (yb1 - p0.y) * inv_seg_dy);
            area1 = area1 + accumulate_row_trapezoid(xa, xb, dy1, dir);
            d1 = d1 + dir * dy1;
        }

        let ya2 = max(p0.y, 2.0);
        let yb2 = min(p1.y, 3.0);
        let dy2 = yb2 - ya2;
        if (dy2 > 0.0) {
            let xa = mix(p0.x, p1.x, (ya2 - p0.y) * inv_seg_dy);
            let xb = mix(p0.x, p1.x, (yb2 - p0.y) * inv_seg_dy);
            area2 = area2 + accumulate_row_trapezoid(xa, xb, dy2, dir);
            d2 = d2 + dir * dy2;
        }

        let ya3 = max(p0.y, 3.0);
        let yb3 = min(p1.y, 4.0);
        let dy3 = yb3 - ya3;
        if (dy3 > 0.0) {
            let xa = mix(p0.x, p1.x, (ya3 - p0.y) * inv_seg_dy);
            let xb = mix(p0.x, p1.x, (yb3 - p0.y) * inv_seg_dy);
            area3 = area3 + accumulate_row_trapezoid(xa, xb, dy3, dir);
            d3 = d3 + dir * dy3;
        }
    }

    active_tiles[tile_id].row_delta = vec4<f32>(d0, d1, d2, d3);
    let base = tile_id * 4u;
    tile_local_areas[base + 0u] = area0;
    tile_local_areas[base + 1u] = area1;
    tile_local_areas[base + 2u] = area2;
    tile_local_areas[base + 3u] = area3;
}

fn fill_rule_cov4(winding: vec4<f32>, fill_rule: u32) -> vec4<f32> {
    if (fill_rule == SPARSE_FILL_EVENODD) {
        let a = abs(winding);
        let m = a - 2.0 * floor(a * 0.5);
        return clamp(vec4<f32>(1.0) - abs(vec4<f32>(1.0) - m), vec4<f32>(0.0), vec4<f32>(1.0));
    }
    return clamp(abs(winding), vec4<f32>(0.0), vec4<f32>(1.0));
}

fn pack_cov4_u8(cov: vec4<f32>) -> u32 {
    let a0 = u32(round(clamp(cov.x, 0.0, 1.0) * 255.0));
    let a1 = u32(round(clamp(cov.y, 0.0, 1.0) * 255.0));
    let a2 = u32(round(clamp(cov.z, 0.0, 1.0) * 255.0));
    let a3 = u32(round(clamp(cov.w, 0.0, 1.0) * 255.0));
    return a0 | (a1 << 8u) | (a2 << 16u) | (a3 << 24u);
}

// Stage 4e: Count sparse strips and alpha columns per active (path, tile_y) row so final
// emission runs lock-free in exact painter's order.
@compute @workgroup_size(64)
fn cs_count_row_strips(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let row_id = global_id.x;
    if (row_id >= counters.active_row_count) {
        return;
    }

    let row = active_rows[row_id];
    let fill_rule = paths[row.path_index].fill_rule;
    var backdrop = vec4<f32>(0.0);
    var strip_cnt = 0u;
    var alpha_cnt = 0u;

    var has_prev = false;
    var prev_tx = 0u;
    var in_edge_run = false;

    for (var t = row.tile_start; t < row.tile_end; t = t + 1u) {
        let tile = active_tiles[t];
        let tx = tile.tile_xy & 0xFFFFu;

        if (has_prev && tx > prev_tx + 1u) {
            in_edge_run = false;
            let solid_word = pack_cov4_u8(fill_rule_cov4(backdrop, fill_rule));
            if (solid_word != 0u) {
                strip_cnt = strip_cnt + 1u;
            }
        }

        if (!in_edge_run) {
            strip_cnt = strip_cnt + 1u;
            in_edge_run = true;
        }
        alpha_cnt = alpha_cnt + 4u;

        backdrop = backdrop + tile.row_delta;
        prev_tx = tx;
        has_prev = true;
    }

    if (has_prev && prev_tx + 1u < uniforms.tile_cols) {
        let tail_word = pack_cov4_u8(fill_rule_cov4(backdrop, fill_rule));
        if (tail_word != 0u) {
            strip_cnt = strip_cnt + 1u;
        }
    }

    active_rows[row_id].tile_y = (row.tile_y & 0xFFFFu) | ((fill_rule & 0xFFu) << 24u);
    active_rows[row_id].strip_count = strip_cnt;
    active_rows[row_id].alpha_count = alpha_cnt;
}

@compute @workgroup_size(256)
fn cs_scan_row_counts_local(
    @builtin(workgroup_id) wg_id: vec3<u32>,
    @builtin(local_invocation_id) local_id: vec3<u32>) {
    let lid = local_id.x;
    let gid = wg_id.x * 256u + lid;
    let n = counters.active_row_count;

    var val = vec2<u32>(0u);
    if (gid < n) {
        val = vec2<u32>(active_rows[gid].strip_count, active_rows[gid].alpha_count);
    }
    sh_scan[lid] = val;
    workgroupBarrier();

    for (var offset = 1u; offset < 256u; offset = offset << 1u) {
        var addend = vec2<u32>(0u);
        if (lid >= offset) {
            addend = sh_scan[lid - offset];
        }
        workgroupBarrier();
        sh_scan[lid] = sh_scan[lid] + addend;
        workgroupBarrier();
    }

    if (gid < n) {
        let exc = sh_scan[lid] - val;
        active_rows[gid].strip_offset = exc.x;
        active_rows[gid].alpha_offset = exc.y;
    }
    if (lid == 255u) {
        block_totals[wg_id.x] = sh_scan[255];
    }
}

@compute @workgroup_size(256)
fn cs_scan_row_blocks(@builtin(local_invocation_id) local_id: vec3<u32>) {
    let lid = local_id.x;
    let n = counters.active_row_count;
    let num_blocks = (n + 255u) / 256u;
    let max_blocks = (uniforms.max_active_rows + 255u) / 256u;
    var carry = vec2<u32>(0u);

    for (var chunk_start = 0u; chunk_start < max_blocks; chunk_start = chunk_start + 256u) {
        let idx = chunk_start + lid;
        var val = vec2<u32>(0u);
        if (idx < num_blocks) {
            val = block_totals[idx];
        }
        sh_scan[lid] = val;
        workgroupBarrier();

        for (var offset = 1u; offset < 256u; offset = offset << 1u) {
            var addend = vec2<u32>(0u);
            if (lid >= offset) {
                addend = sh_scan[lid - offset];
            }
            workgroupBarrier();
            sh_scan[lid] = sh_scan[lid] + addend;
            workgroupBarrier();
        }

        if (idx < num_blocks) {
            block_totals[idx] = carry + sh_scan[lid] - val;
        }
        carry = carry + sh_scan[255];
        workgroupBarrier();
    }

    if (lid == 0u) {
        let clamped_strips = min(carry.x, uniforms.max_strips);
        let clamped_cols = min(carry.y, uniforms.max_alpha_cols);
        if (carry.x > uniforms.max_strips) {
            atomicOr(&counters.overflow_flags, OVERFLOW_STRIPS);
        }
        if (carry.y > uniforms.max_alpha_cols) {
            atomicOr(&counters.overflow_flags, OVERFLOW_ALPHA_COLS);
        }
        counters.strip_count = clamped_strips;
        counters.alpha_col_count = clamped_cols;
        draw_indirect = DrawIndirectArgs(6u, clamped_strips, 0u, 0u);
    }
}

// Stage 4f: Emit coalesced edge sparse strips and interior solid spans in deterministic painter's order.
@compute @workgroup_size(64)
fn cs_emit_sparse_strips(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let row_id = global_id.x;
    if (row_id >= counters.active_row_count) {
        return;
    }

    let row = active_rows[row_id];
    let blk = block_totals[row_id >> 8u];
    var out_strip = blk.x + row.strip_offset;
    var out_col = blk.y + row.alpha_offset;

    let tile_y = row.tile_y & 0xFFFFu;
    let fill_rule = row.tile_y >> 24u;
    var backdrop = vec4<f32>(0.0);

    var t = row.tile_start;
    var has_prev = false;
    var prev_tx = 0u;

    while (t < row.tile_end) {
        let first_tile = active_tiles[t];
        let first_tx = first_tile.tile_xy & 0xFFFFu;

        if (has_prev && first_tx > prev_tx + 1u) {
            let solid_word = pack_cov4_u8(fill_rule_cov4(backdrop, fill_rule));
            if (solid_word != 0u) {
                if (out_strip < uniforms.max_strips) {
                    sparse_strips[out_strip] = SparseStrip(
                        row.path_index,
                        (tile_y << 16u) | (prev_tx + 1u),
                        (first_tx - prev_tx - 1u) | SPARSE_FLAG_SOLID_SPAN,
                        solid_word);
                }
                out_strip = out_strip + 1u;
            }
        }

        // Coalesce a contiguous horizontal run of active edge tiles into one sparse strip.
        let run_col_start = out_col;
        var run_len = 0u;
        var expected_tx = first_tx;
        while (t < row.tile_end) {
            let cur_tile = active_tiles[t];
            let cur_tx = cur_tile.tile_xy & 0xFFFFu;
            if (cur_tx != expected_tx) {
                break;
            }

            let area_base = t * 4u;
            let row0 = tile_local_areas[area_base + 0u] + vec4<f32>(backdrop.x);
            let row1 = tile_local_areas[area_base + 1u] + vec4<f32>(backdrop.y);
            let row2 = tile_local_areas[area_base + 2u] + vec4<f32>(backdrop.z);
            let row3 = tile_local_areas[area_base + 3u] + vec4<f32>(backdrop.w);

            let cov0 = fill_rule_cov4(row0, fill_rule);
            let cov1 = fill_rule_cov4(row1, fill_rule);
            let cov2 = fill_rule_cov4(row2, fill_rule);
            let cov3 = fill_rule_cov4(row3, fill_rule);

            // Pack each 4-pixel-tall column (rows 0..3) into one u32 word without dynamic vector indexing.
            if (out_col < uniforms.max_alpha_cols) {
                strip_alphas[out_col] = pack_cov4_u8(vec4<f32>(cov0.x, cov1.x, cov2.x, cov3.x));
            }
            if (out_col + 1u < uniforms.max_alpha_cols) {
                strip_alphas[out_col + 1u] = pack_cov4_u8(vec4<f32>(cov0.y, cov1.y, cov2.y, cov3.y));
            }
            if (out_col + 2u < uniforms.max_alpha_cols) {
                strip_alphas[out_col + 2u] = pack_cov4_u8(vec4<f32>(cov0.z, cov1.z, cov2.z, cov3.z));
            }
            if (out_col + 3u < uniforms.max_alpha_cols) {
                strip_alphas[out_col + 3u] = pack_cov4_u8(vec4<f32>(cov0.w, cov1.w, cov2.w, cov3.w));
            }
            out_col = out_col + 4u;

            backdrop = backdrop + cur_tile.row_delta;
            prev_tx = cur_tx;
            has_prev = true;
            expected_tx = expected_tx + 1u;
            run_len = run_len + 1u;
            t = t + 1u;
        }

        if (out_strip < uniforms.max_strips) {
            sparse_strips[out_strip] = SparseStrip(
                row.path_index,
                (tile_y << 16u) | first_tx,
                run_len,
                run_col_start);
        }
        out_strip = out_strip + 1u;
    }

    if (has_prev && prev_tx + 1u < uniforms.tile_cols) {
        let tail_word = pack_cov4_u8(fill_rule_cov4(backdrop, fill_rule));
        if (tail_word != 0u) {
            if (out_strip < uniforms.max_strips) {
                sparse_strips[out_strip] = SparseStrip(
                    row.path_index,
                    (tile_y << 16u) | (prev_tx + 1u),
                    (uniforms.tile_cols - prev_tx - 1u) | SPARSE_FLAG_SOLID_SPAN,
                    tail_word);
            }
            out_strip = out_strip + 1u;
        }
    }
}

fn eval_sparse_gradient_color(path: SparsePathDescriptor, t_raw: f32) -> vec4<f32> {
    if (path.stop_count == 0u) {
        return path.color;
    }
    let spread = u32(round(path.paint_params1.x));
    var t = t_raw;
    if (spread == 1u) {
        let period = fract(t * 0.5) * 2.0;
        t = select(period, 2.0 - period, period > 1.0);
    } else if (spread == 2u) {
        t = fract(t);
    } else {
        t = clamp(t, 0.0, 1.0);
    }

    let first = gradient_stops[path.stop_offset];
    if (t <= first.offset || path.stop_count == 1u) {
        return first.color;
    }
    for (var i = 1u; i < path.stop_count; i = i + 1u) {
        let prev = gradient_stops[path.stop_offset + i - 1u];
        let cur = gradient_stops[path.stop_offset + i];
        if (t <= cur.offset) {
            let span = max(cur.offset - prev.offset, 1.0e-6);
            return mix(prev.color, cur.color, clamp((t - prev.offset) / span, 0.0, 1.0));
        }
    }
    return gradient_stops[path.stop_offset + path.stop_count - 1u].color;
}

fn eval_sparse_paint(path: SparsePathDescriptor, pixel_pos: vec2<f32>) -> vec4<f32> {
    if (path.paint_type == SPARSE_PAINT_SOLID) {
        return path.color;
    }
    let dpi = max(uniforms.dpi_scale, 1.0e-5);
    let logical_pos = pixel_pos / dpi;
    if (path.paint_type == SPARSE_PAINT_LINEAR_GRADIENT) {
        let a = path.paint_params0.xy;
        let b = path.paint_params0.zw;
        let ab = b - a;
        let denom = max(dot(ab, ab), 1.0e-6);
        let t = dot(logical_pos - a, ab) / denom;
        let c = eval_sparse_gradient_color(path, t);
        return vec4<f32>(c.rgb, c.a * path.paint_params1.w);
    }
    if (path.paint_type == SPARSE_PAINT_RADIAL_GRADIENT) {
        let center = path.paint_params0.xy;
        let radius = max(path.paint_params0.z, 1.0e-5);
        let t = length(logical_pos - center) / radius;
        let c = eval_sparse_gradient_color(path, t);
        return vec4<f32>(c.rgb, c.a * path.paint_params1.w);
    }
    return path.color;
}

fn pack_rgba8_pixel(c: vec4<f32>) -> u32 {
    let r = u32(round(clamp(c.r, 0.0, 1.0) * 255.0));
    let g = u32(round(clamp(c.g, 0.0, 1.0) * 255.0));
    let b = u32(round(clamp(c.b, 0.0, 1.0) * 255.0));
    let a = u32(round(clamp(c.a, 0.0, 1.0) * 255.0));
    return r | (g << 8u) | (b << 16u) | (a << 24u);
}

// Stage 5 (Pure Compute Fine Composite): Composites all painter-ordered sparse strips
// directly into an RGBA8 storage buffer without requiring a graphics render pass or
// Bgra8UnormStorage support.
@compute @workgroup_size(8, 8)
fn cs_fine_composite_strips(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let px = global_id.x;
    let py = global_id.y;
    if (px >= uniforms.viewport_width || py >= uniforms.viewport_height) {
        return;
    }

    let tile_y = py >> 2u;
    let ly = py & 3u;
    let pixel_center = vec2<f32>(f32(px) + 0.5, f32(py) + 0.5);
    var dst = vec4<f32>(
        uniforms.clear_r * uniforms.clear_a,
        uniforms.clear_g * uniforms.clear_a,
        uniforms.clear_b * uniforms.clear_a,
        uniforms.clear_a);

    let total_strips = counters.strip_count;
    for (var i = 0u; i < total_strips; i = i + 1u) {
        let strip = sparse_strips[i];
        let s_ty = strip.tile_x_and_y >> 16u;
        if (s_ty != tile_y) {
            continue;
        }
        let x0 = (strip.tile_x_and_y & 0xFFFFu) * 4u;
        let tile_cnt = strip.tile_count_flags & 0xFFFFu;
        let x1 = x0 + tile_cnt * 4u;
        if (px < x0 || px >= x1) {
            continue;
        }

        let path = paths[strip.path_index];
        if (pixel_center.x < path.clip_rect.x || pixel_center.y < path.clip_rect.y ||
            pixel_center.x > path.clip_rect.z || pixel_center.y > path.clip_rect.w) {
            continue;
        }

        var alpha_word = 0u;
        if ((strip.tile_count_flags & SPARSE_FLAG_SOLID_SPAN) != 0u) {
            alpha_word = strip.alpha_or_offset;
        } else {
            let local_x = px - x0;
            let col_idx = strip.alpha_or_offset + local_x;
            if (col_idx < uniforms.max_alpha_cols) {
                alpha_word = strip_alphas[col_idx];
            }
        }

        let cov_byte = (alpha_word >> (ly * 8u)) & 255u;
        if (cov_byte == 0u) {
            continue;
        }

        let cov = f32(cov_byte) / 255.0;
        let paint = eval_sparse_paint(path, pixel_center);
        let src_a = paint.a * cov;
        let src_rgb = paint.rgb * src_a;
        let inv_a = 1.0 - src_a;
        dst = vec4<f32>(src_rgb + dst.rgb * inv_a, src_a + dst.a * inv_a);
    }

    compute_pixels[py * uniforms.viewport_width + px] = pack_rgba8_pixel(dst);
}
