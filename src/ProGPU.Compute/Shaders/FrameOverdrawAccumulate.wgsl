// Algorithm: Accumulate saturated per-pixel draw-overlap counts from batched frame draw boxes into an overdraw heatmap texture and 64-bit carry-safe workgroup-reduced atomic histogram summary.
// Time complexity: O(B) per output texel for B batched draw boxes, with O(1) workgroup-shared reduction and one global atomic flush per 16x16 workgroup.
// Space complexity: O(1) thread-local storage plus 40 bytes of workgroup-shared counters; uniform parameters occupy a fixed 112-byte block and summary counters occupy 48 bytes.
// A 16x16 workgroup covers 256 output texels. Mode 0 writes raw normalized count
// in all RGBA channels so OverdrawColorFilter.wgsl can colorize it; mode 1 writes
// the premultiplied six-tier overdraw heatmap directly (0 = transparent, 1..5 ->
// palette 0..4, 6+ -> palette 5).

struct FrameOverdrawBox {
    min_x: u32,
    min_y: u32,
    max_x: u32,
    max_y: u32,
    weight: u32,
    pass_index: u32,
    flags: u32,
    reserved: u32,
};

struct FrameOverdrawParams {
    target_width: u32,
    target_height: u32,
    box_count: u32,
    colorize_mode: u32,
    color0: vec4<f32>,
    color1: vec4<f32>,
    color2: vec4<f32>,
    color3: vec4<f32>,
    color4: vec4<f32>,
    color5: vec4<f32>,
};

struct FrameOverdrawSummary {
    covered_pixels: atomic<u32>,
    total_overdraw: atomic<u32>,
    max_overdraw: atomic<u32>,
    total_overdraw_hi: atomic<u32>,
    buckets: array<atomic<u32>, 7>,
    tail_pad: atomic<u32>,
};

@group(0) @binding(0) var<uniform> frame_params: FrameOverdrawParams;
@group(0) @binding(1) var<storage, read> draw_boxes: array<FrameOverdrawBox>;
@group(0) @binding(2) var heatmap_tex: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(3) var<storage, read_write> overdraw_stats: FrameOverdrawSummary;

var<workgroup> wg_covered_pixels: atomic<u32>;
var<workgroup> wg_total_overdraw: atomic<u32>;
var<workgroup> wg_max_overdraw: atomic<u32>;
var<workgroup> wg_buckets: array<atomic<u32>, 7>;

const OVERDRAW_BOX_FLAG_DISABLED: u32 = 2u;

fn select_overdraw_color(tier: u32) -> vec4<f32> {
    switch tier {
        case 0u: { return frame_params.color0; }
        case 1u: { return frame_params.color1; }
        case 2u: { return frame_params.color2; }
        case 3u: { return frame_params.color3; }
        case 4u: { return frame_params.color4; }
        default: { return frame_params.color5; }
    }
}

@compute @workgroup_size(16, 16, 1)
fn main(
    @builtin(global_invocation_id) gid: vec3<u32>,
    @builtin(local_invocation_index) local_idx: u32,
) {
    if (local_idx == 0u) {
        atomicStore(&wg_covered_pixels, 0u);
        atomicStore(&wg_total_overdraw, 0u);
        atomicStore(&wg_max_overdraw, 0u);
    }
    if (local_idx < 7u) {
        atomicStore(&wg_buckets[local_idx], 0u);
    }
    workgroupBarrier();

    let in_bounds = gid.x < frame_params.target_width && gid.y < frame_params.target_height;
    if (in_bounds) {
        var accum_count: u32 = 0u;
        let total_boxes = min(frame_params.box_count, arrayLength(&draw_boxes));
        for (var box_idx: u32 = 0u; box_idx < total_boxes; box_idx = box_idx + 1u) {
            let item = draw_boxes[box_idx];
            if ((item.flags & OVERDRAW_BOX_FLAG_DISABLED) == 0u &&
                item.weight > 0u &&
                gid.x >= item.min_x && gid.x < item.max_x &&
                gid.y >= item.min_y && gid.y < item.max_y) {
                let w_clamped = min(item.weight, 255u);
                accum_count = min(accum_count + w_clamped, 255u);
            }
        }

        let bucket_idx = min(accum_count, 6u);
        atomicAdd(&wg_buckets[bucket_idx], 1u);
        if (accum_count > 0u) {
            atomicAdd(&wg_covered_pixels, 1u);
            atomicAdd(&wg_total_overdraw, accum_count);
            atomicMax(&wg_max_overdraw, accum_count);
        }

        let coord = vec2<i32>(i32(gid.x), i32(gid.y));
        if (frame_params.colorize_mode == 0u) {
            let norm_val = f32(accum_count) / 255.0;
            textureStore(heatmap_tex, coord, vec4<f32>(norm_val, norm_val, norm_val, norm_val));
        } else if (accum_count == 0u) {
            textureStore(heatmap_tex, coord, vec4<f32>(0.0, 0.0, 0.0, 0.0));
        } else {
            let selected = clamp(select_overdraw_color(min(accum_count - 1u, 5u)), vec4<f32>(0.0), vec4<f32>(1.0));
            textureStore(heatmap_tex, coord, vec4<f32>(selected.rgb * selected.a, selected.a));
        }
    }

    workgroupBarrier();

    if (local_idx == 0u) {
        let cov = atomicLoad(&wg_covered_pixels);
        if (cov > 0u) {
            atomicAdd(&overdraw_stats.covered_pixels, cov);
        }
        let tot = atomicLoad(&wg_total_overdraw);
        if (tot > 0u) {
            let prev_lo = atomicAdd(&overdraw_stats.total_overdraw, tot);
            if (prev_lo > 0xFFFFFFFFu - tot) {
                atomicAdd(&overdraw_stats.total_overdraw_hi, 1u);
            }
        }
        let mx = atomicLoad(&wg_max_overdraw);
        if (mx > 0u) {
            atomicMax(&overdraw_stats.max_overdraw, mx);
        }
    }
    if (local_idx < 7u) {
        let b = atomicLoad(&wg_buckets[local_idx]);
        if (b > 0u) {
            atomicAdd(&overdraw_stats.buckets[local_idx], b);
        }
    }
}
