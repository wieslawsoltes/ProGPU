// Persistent GPU-Resident Spatial Index & Compute Hit-Testing Shaders.
// Algorithm: 30-bit Morton LBVH + dynamic CSR tiled spatial grid + 2-level TLAS
// for O(log N) / O(1) point pick, hover batch, Window/Crossing marquee, and radius snap.
// Time complexity: O(N) build/refit/binning, O(log N) LBVH or O(1) CSR-cell queries, O(G) TLAS refit.
// Space complexity: 32B/entity + 32B/BVH node + dynamic CSR entries (no fixed per-cell or 256-result cap).

struct SpatialIndexParams {
    scene_bounds: vec4<f32>,    // (min_x, min_y, max_x, max_y)
    counts: vec4<u32>,          // (entity_count, bvh_node_count, group_count, segment_count)
    grid_info: vec4<u32>,       // (grid_width, grid_height, max_cells_per_entity, root_bvh_node)
    query_counts: vec4<u32>,    // (point_query_count, radius_query_count, entity_span_count, flags)
    inv_camera_row0: vec4<f32>, // (m11, m21, m31, use_inv_camera)
    inv_camera_row1: vec4<f32>, // (m12, m22, m32, reserved)
    grid_bases: vec4<u32>,      // (grid_offsets_base, grid_entries_base, grid_offsets_len, grid_entries_len)
    refit_range: vec4<u32>,     // (level_start, level_count, use_level_node_map, reserved)
};

// Compact 32-byte world/local-space spatial entity record (no CPU vertex duplication).
struct SpatialEntity {
    min_x: f32,
    min_y: f32,
    max_x: f32,
    max_y: f32,
    entity_id: u32,
    owner_id: u32,
    z_order: u32,
    kind_flags: u32,
};

// Optional 16-byte auxiliary span linking an entity to analytic segments/curves and a TLAS group.
struct SpatialEntitySpan {
    first_segment: u32,
    segment_count: u32,
    group_index: u32,
    stroke_half_width: f32,
};

// 48-byte analytic segment/curve record (line, quadratic Bezier, cubic Bezier, arc).
struct SpatialSegment {
    p0_x: f32,
    p0_y: f32,
    p1_x: f32,
    p1_y: f32,
    p2_x: f32,
    p2_y: f32,
    p3_x: f32,
    p3_y: f32,
    segment_kind: u32,
    entity_index: u32,
    half_width: f32,
    flags: u32,
};

// 32-byte binary LBVH node.
struct SpatialBvhNode {
    min_x: f32,
    min_y: f32,
    max_x: f32,
    max_y: f32,
    left_or_first: u32,
    right_or_count: u32,
    parent: u32,
    flags: u32,
};

// 64-byte 2-level TLAS group instance (row-vector affine inv_transform + world AABB + BLAS root).
struct SpatialGroupInstance {
    inv_m11: f32,
    inv_m12: f32,
    inv_m21: f32,
    inv_m22: f32,
    inv_m31: f32,
    inv_m32: f32,
    world_min_x: f32,
    world_min_y: f32,
    world_max_x: f32,
    world_max_y: f32,
    blas_root: u32,
    blas_node_count: u32,
    owner_id: u32,
    z_order: u32,
    flags: u32,
    group_id: u32,
};

struct SpatialMortonEntry {
    code: u32,
    entity_index: u32,
};

struct SpatialPointQuery {
    x: f32,
    y: f32,
    pick_tolerance: f32,
    filter_mask: u32,
};

struct SpatialRadiusQuery {
    x: f32,
    y: f32,
    radius: f32,
    filter_mask: u32,
};

struct SpatialMarqueeQuery {
    rect_bounds: vec4<f32>,     // (min_x, min_y, max_x, max_y)
    options: vec4<u32>,         // (mode: 0=Window/1=Crossing, shape: 0=Rect/1=Ellipse, filter_mask, reserved)
    inv_camera_row0: vec4<f32>, // (m11, m21, m31, use_inv_camera)
    inv_camera_row1: vec4<f32>, // (m12, m22, m32, reserved)
};

// 32-byte hit/snap/marquee output record.
struct SpatialHitResult {
    hit: u32,
    entity_id: u32,
    owner_id: u32,
    entity_index: u32,
    z_order: u32,
    distance: f32,
    hit_x: f32,
    hit_y: f32,
};

struct SpatialMarqueeOutput {
    total_matches: atomic<u32>,
    overflow_count: atomic<u32>,
    capacity: u32,
    reserved: u32,
    results: array<SpatialHitResult>,
};

// Shared persistent scene buffers in bind group 0 (6 storage buffers).
// `sorted_entity_indices` also packs `[grid_offsets..., grid_entries...]` at `params.grid_bases.xy`
// so `cs_query_point_grid_batch` can scan both the world CSR grid and 2-level TLAS within
// WebGPU's default 8-storage-buffer-per-stage limit.
@group(0) @binding(0) var<uniform> params: SpatialIndexParams;
@group(0) @binding(1) var<storage, read> entities: array<SpatialEntity>;
@group(0) @binding(2) var<storage, read> entity_spans: array<SpatialEntitySpan>;
@group(0) @binding(3) var<storage, read> segments: array<SpatialSegment>;
@group(0) @binding(4) var<storage, read_write> bvh_nodes: array<SpatialBvhNode>;
@group(0) @binding(5) var<storage, read> sorted_entity_indices: array<u32>;
@group(0) @binding(6) var<storage, read> group_instances: array<SpatialGroupInstance>;

// Stage-specific buffers in bind group 1 (each entry point uses <= 8 total storage buffers).
@group(1) @binding(0) var<storage, read_write> morton_entries: array<SpatialMortonEntry>;
@group(1) @binding(1) var<storage, read> refit_level_nodes: array<u32>;
@group(1) @binding(2) var<storage, read_write> grid_cell_counts: array<atomic<u32>>;
@group(1) @binding(3) var<storage, read> grid_cell_offsets: array<u32>;
@group(1) @binding(4) var<storage, read_write> grid_cell_cursors: array<atomic<u32>>;
@group(1) @binding(5) var<storage, read_write> grid_cell_entries: array<u32>;
@group(1) @binding(6) var<storage, read> point_queries: array<SpatialPointQuery>;
@group(1) @binding(7) var<storage, read_write> point_results: array<SpatialHitResult>;
@group(1) @binding(8) var<uniform> marquee_query: SpatialMarqueeQuery;
@group(1) @binding(9) var<storage, read_write> marquee_output: SpatialMarqueeOutput;
@group(1) @binding(10) var<storage, read> radius_queries: array<SpatialRadiusQuery>;
@group(1) @binding(11) var<storage, read_write> radius_results: array<SpatialHitResult>;

const INVALID_INDEX: u32 = 4294967295u;
const ENTITY_KIND_MASK: u32 = 15u;
const ENTITY_KIND_AABB: u32 = 0u;
const ENTITY_KIND_RECT: u32 = 1u;
const ENTITY_KIND_ELLIPSE: u32 = 2u;
const ENTITY_KIND_LINE: u32 = 3u;
const ENTITY_KIND_POLYLINE: u32 = 4u;
const ENTITY_KIND_CUBIC_BEZIER: u32 = 5u;
const ENTITY_KIND_ARC: u32 = 6u;
const ENTITY_KIND_POINT: u32 = 7u;

const ENTITY_FLAG_HIDDEN: u32 = 16u;
const ENTITY_FLAG_NON_PICKABLE: u32 = 32u;
const ENTITY_FLAG_HAS_SEGMENTS: u32 = 64u;
const ENTITY_FLAG_GROUP_LOCAL: u32 = 128u;

const SEGMENT_KIND_LINE: u32 = 0u;
const SEGMENT_KIND_QUADRATIC: u32 = 1u;
const SEGMENT_KIND_CUBIC: u32 = 2u;
const SEGMENT_KIND_ARC: u32 = 3u;

const BVH_FLAG_LEAF: u32 = 1u;
const BVH_FLAG_VALID: u32 = 2u;

const GROUP_FLAG_HIDDEN: u32 = 1u;
const GROUP_FLAG_NON_PICKABLE: u32 = 2u;
const GROUP_FLAG_ACTIVE: u32 = 4u;

const MARQUEE_MODE_WINDOW: u32 = 0u;
const MARQUEE_MODE_CROSSING: u32 = 1u;
const MARQUEE_SHAPE_RECT: u32 = 0u;
const MARQUEE_SHAPE_ELLIPSE: u32 = 1u;

const BEZIER_SUBDIVISIONS: u32 = 24u;
const ARC_SUBDIVISIONS: u32 = 24u;

struct ClosestPointInfo {
    point: vec2<f32>,
    dist_sq: f32,
    inside: bool,
    inside_strict: bool,
    stroke_hw: f32,
};

struct Affine2D {
    m11: f32,
    m12: f32,
    m21: f32,
    m22: f32,
    m31: f32,
    m32: f32,
};

fn affine_identity() -> Affine2D {
    return Affine2D(1.0, 0.0, 0.0, 1.0, 0.0, 0.0);
}

fn affine_transform(pt: vec2<f32>, a: Affine2D) -> vec2<f32> {
    return vec2<f32>(
        pt.x * a.m11 + pt.y * a.m21 + a.m31,
        pt.x * a.m12 + pt.y * a.m22 + a.m32
    );
}

fn affine_determinant(a: Affine2D) -> f32 {
    return a.m11 * a.m22 - a.m12 * a.m21;
}

fn affine_invert(a: Affine2D) -> Affine2D {
    let det = affine_determinant(a);
    if (abs(det) < 1e-12) {
        return affine_identity();
    }
    let inv_det = 1.0 / det;
    return Affine2D(
        a.m22 * inv_det,
        -a.m12 * inv_det,
        -a.m21 * inv_det,
        a.m11 * inv_det,
        (a.m21 * a.m32 - a.m31 * a.m22) * inv_det,
        (a.m31 * a.m12 - a.m11 * a.m32) * inv_det
    );
}

// Compose `b(a(pt))` for row-vector affine matrices.
fn affine_compose(a: Affine2D, b: Affine2D) -> Affine2D {
    return Affine2D(
        a.m11 * b.m11 + a.m12 * b.m21,
        a.m11 * b.m12 + a.m12 * b.m22,
        a.m21 * b.m11 + a.m22 * b.m21,
        a.m21 * b.m12 + a.m22 * b.m22,
        a.m31 * b.m11 + a.m32 * b.m21 + b.m31,
        a.m31 * b.m12 + a.m32 * b.m22 + b.m32
    );
}

// Exact largest singular value (spectral norm) of the 2x2 linear part of `a`.
fn affine_max_scale(a: Affine2D) -> f32 {
    let frob2 = a.m11 * a.m11 + a.m12 * a.m12 + a.m21 * a.m21 + a.m22 * a.m22;
    let det = affine_determinant(a);
    let disc = max(0.0, frob2 * frob2 - 4.0 * det * det);
    return max(sqrt(max(0.0, 0.5 * (frob2 + sqrt(disc)))), 1e-6);
}

fn camera_inverse_affine(row0: vec4<f32>, row1: vec4<f32>) -> Affine2D {
    return Affine2D(row0.x, row1.x, row0.y, row1.y, row0.z, row1.z);
}

fn apply_camera_inverse(pt: vec2<f32>, row0: vec4<f32>, row1: vec4<f32>) -> vec2<f32> {
    if (row0.w <= 0.5) {
        return pt;
    }
    return vec2<f32>(
        pt.x * row0.x + pt.y * row0.y + row0.z,
        pt.x * row1.x + pt.y * row1.y + row1.z
    );
}

fn camera_scale_factor(row0: vec4<f32>, row1: vec4<f32>) -> f32 {
    if (row0.w <= 0.5) {
        return 1.0;
    }
    return affine_max_scale(camera_inverse_affine(row0, row1));
}

fn entity_passes_filter(entity: SpatialEntity, filter_mask: u32) -> bool {
    if ((entity.kind_flags & (ENTITY_FLAG_HIDDEN | ENTITY_FLAG_NON_PICKABLE)) != 0u) {
        return false;
    }
    if (filter_mask != 0u && (entity.kind_flags & filter_mask) == 0u) {
        return false;
    }
    return true;
}

fn expand_bits_15(v_in: u32) -> u32 {
    var v = v_in & 0x00007FFFu;
    v = (v | (v << 8u)) & 0x00FF00FFu;
    v = (v | (v << 4u)) & 0x0F0F0F0Fu;
    v = (v | (v << 2u)) & 0x33333333u;
    v = (v | (v << 1u)) & 0x55555555u;
    return v;
}

fn morton_encode_2d(nx: f32, ny: f32) -> u32 {
    let cx = clamp(nx, 0.0, 1.0);
    let cy = clamp(ny, 0.0, 1.0);
    let ix = u32(min(cx * 32767.0, 32767.0));
    let iy = u32(min(cy * 32767.0, 32767.0));
    return expand_bits_15(ix) | (expand_bits_15(iy) << 1u);
}

fn cross2(a: vec2<f32>, b: vec2<f32>) -> f32 {
    return a.x * b.y - a.y * b.x;
}

fn point_to_aabb_dist_sq(pt: vec2<f32>, bmin: vec2<f32>, bmax: vec2<f32>) -> f32 {
    let clamped = clamp(pt, bmin, bmax);
    let delta = pt - clamped;
    return dot(delta, delta);
}

fn point_in_rect(pt: vec2<f32>, rmin: vec2<f32>, rmax: vec2<f32>) -> bool {
    return pt.x >= rmin.x && pt.x <= rmax.x && pt.y >= rmin.y && pt.y <= rmax.y;
}

fn rect_intersects_rect(a_min: vec2<f32>, a_max: vec2<f32>, b_min: vec2<f32>, b_max: vec2<f32>) -> bool {
    return a_max.x >= b_min.x && a_min.x <= b_max.x && a_max.y >= b_min.y && a_min.y <= b_max.y;
}

fn rect_contains_rect(outer_min: vec2<f32>, outer_max: vec2<f32>, inner_min: vec2<f32>, inner_max: vec2<f32>) -> bool {
    return inner_min.x >= outer_min.x && inner_max.x <= outer_max.x &&
           inner_min.y >= outer_min.y && inner_max.y <= outer_max.y;
}

fn point_in_triangle(p: vec2<f32>, a: vec2<f32>, b: vec2<f32>, c: vec2<f32>) -> bool {
    let d0 = cross2(b - a, p - a);
    let d1 = cross2(c - b, p - b);
    let d2 = cross2(a - c, p - c);
    let has_neg = (d0 < 0.0) || (d1 < 0.0) || (d2 < 0.0);
    let has_pos = (d0 > 0.0) || (d1 > 0.0) || (d2 > 0.0);
    return !(has_neg && has_pos);
}

fn point_in_quad(p: vec2<f32>, q0: vec2<f32>, q1: vec2<f32>, q2: vec2<f32>, q3: vec2<f32>) -> bool {
    return point_in_triangle(p, q0, q1, q2) || point_in_triangle(p, q0, q2, q3);
}

fn point_in_ellipse(pt: vec2<f32>, emin: vec2<f32>, emax: vec2<f32>) -> bool {
    let radii = (emax - emin) * 0.5;
    if (radii.x <= 1e-8 || radii.y <= 1e-8) {
        return point_in_rect(pt, emin, emax);
    }
    let center = (emin + emax) * 0.5;
    let norm = (pt - center) / radii;
    return dot(norm, norm) <= 1.0;
}

fn rect_intersects_ellipse(rmin: vec2<f32>, rmax: vec2<f32>, emin: vec2<f32>, emax: vec2<f32>) -> bool {
    let radii = (emax - emin) * 0.5;
    if (radii.x <= 1e-8 || radii.y <= 1e-8) {
        return rect_intersects_rect(rmin, rmax, emin, emax);
    }
    let center = (emin + emax) * 0.5;
    let closest = clamp(center, rmin, rmax);
    let norm = (closest - center) / radii;
    return dot(norm, norm) <= 1.0;
}

fn closest_point_on_line(pt: vec2<f32>, p0: vec2<f32>, p1: vec2<f32>) -> ClosestPointInfo {
    let ab = p1 - p0;
    let len_sq = dot(ab, ab);
    var t = 0.0;
    if (len_sq > 1e-12) {
        t = clamp(dot(pt - p0, ab) / len_sq, 0.0, 1.0);
    }
    let proj = p0 + ab * t;
    let d = pt - proj;
    let d2 = dot(d, d);
    return ClosestPointInfo(proj, d2, false, false, 0.0);
}

// Iterative safeguarded Newton-bisection (Eberly) closest point on an axis-aligned ellipse.
fn closest_point_on_ellipse(pt: vec2<f32>, bmin: vec2<f32>, bmax: vec2<f32>) -> ClosestPointInfo {
    let center = (bmin + bmax) * 0.5;
    let radii = max((bmax - bmin) * 0.5, vec2<f32>(0.0, 0.0));
    if (radii.x <= 1e-6 || radii.y <= 1e-6) {
        let clamped = clamp(pt, bmin, bmax);
        let d = pt - clamped;
        let d2 = dot(d, d);
        return ClosestPointInfo(clamped, d2, d2 == 0.0, d2 == 0.0, 0.0);
    }
    let delta = pt - center;
    let norm = delta / radii;
    if (dot(norm, norm) <= 1.0) {
        return ClosestPointInfo(pt, 0.0, true, true, 0.0);
    }

    let sx = select(-1.0, 1.0, delta.x >= 0.0);
    let sy = select(-1.0, 1.0, delta.y >= 0.0);
    let swapped = radii.y > radii.x;
    let e0 = select(radii.x, radii.y, swapped);
    let e1 = select(radii.y, radii.x, swapped);
    let y0 = select(abs(delta.x), abs(delta.y), swapped);
    let y1 = select(abs(delta.y), abs(delta.x), swapped);

    var x0 = e0;
    var x1 = 0.0;
    let ratio = e1 / e0;
    if (ratio < 1e-5) {
        x0 = min(y0, e0);
        x1 = 0.0;
    } else if (y1 > 0.0) {
        if (y0 > 0.0) {
            let z0 = y0 / e0;
            let z1 = y1 / e1;
            let r = ratio * ratio;
            var lo = max(0.0, max(z0 - 1.0, r * (z1 - 1.0)));
            var hi = max(lo, length(vec2<f32>(z0, z1)) - 1.0);
            var s = 0.5 * (lo + hi);
            for (var iter = 0u; iter < 12u; iter = iter + 1u) {
                let a = z0 / (s + 1.0);
                let b = (r * z1) / (s + r);
                let g = a * a + b * b - 1.0;
                if (abs(g) <= 1e-6) {
                    break;
                }
                if (g > 0.0) {
                    lo = s;
                } else {
                    hi = s;
                }
                let dg = -2.0 * ((a * a) / (s + 1.0) + (b * b) / (s + r));
                let s_newton = s - g / min(dg, -1e-12);
                if (s_newton > lo && s_newton < hi) {
                    s = s_newton;
                } else {
                    s = 0.5 * (lo + hi);
                }
            }
            x0 = (e0 * z0) / (s + 1.0);
            x1 = (e1 * r * z1) / (s + r);
        } else {
            x0 = 0.0;
            x1 = e1;
        }
    }

    let local_closest = vec2<f32>(
        select(x0, x1, swapped) * sx,
        select(x1, x0, swapped) * sy
    );
    let boundary = center + local_closest;
    let d = pt - boundary;
    return ClosestPointInfo(boundary, dot(d, d), false, false, 0.0);
}

fn eval_quadratic(p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>, t: f32) -> vec2<f32> {
    let u = 1.0 - t;
    return (u * u) * p0 + (2.0 * u * t) * p1 + (t * t) * p2;
}

fn eval_cubic(p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>, p3: vec2<f32>, t: f32) -> vec2<f32> {
    let u = 1.0 - t;
    let uu = u * u;
    let tt = t * t;
    return (uu * u) * p0 + (3.0 * uu * t) * p1 + (3.0 * u * tt) * p2 + (tt * t) * p3;
}

fn eval_cubic_1d(p0: f32, p1: f32, p2: f32, p3: f32, t: f32) -> f32 {
    let u = 1.0 - t;
    let uu = u * u;
    let tt = t * t;
    return (uu * u) * p0 + (3.0 * uu * t) * p1 + (3.0 * u * tt) * p2 + (tt * t) * p3;
}

fn eval_cubic_deriv(p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>, p3: vec2<f32>, t: f32) -> vec2<f32> {
    let u = 1.0 - t;
    return 3.0 * (u * u) * (p1 - p0) + 6.0 * u * t * (p2 - p1) + 3.0 * (t * t) * (p3 - p2);
}

fn cubic_axis_bounds(p0: f32, p1: f32, p2: f32, p3: f32) -> vec2<f32> {
    var lo = min(p0, p3);
    var hi = max(p0, p3);
    let a = -p0 + 3.0 * p1 - 3.0 * p2 + p3;
    let b = 2.0 * (p0 - 2.0 * p1 + p2);
    let c = p1 - p0;
    if (abs(a) < 1e-9) {
        if (abs(b) > 1e-9) {
            let t = -c / b;
            if (t > 0.0 && t < 1.0) {
                let v = eval_cubic_1d(p0, p1, p2, p3, t);
                lo = min(lo, v);
                hi = max(hi, v);
            }
        }
    } else {
        let disc = b * b - 4.0 * a * c;
        if (disc >= 0.0) {
            let sq = sqrt(disc);
            let inv = 0.5 / a;
            let t0 = (-b - sq) * inv;
            let t1 = (-b + sq) * inv;
            if (t0 > 0.0 && t0 < 1.0) {
                let v0 = eval_cubic_1d(p0, p1, p2, p3, t0);
                lo = min(lo, v0);
                hi = max(hi, v0);
            }
            if (t1 > 0.0 && t1 < 1.0) {
                let v1 = eval_cubic_1d(p0, p1, p2, p3, t1);
                lo = min(lo, v1);
                hi = max(hi, v1);
            }
        }
    }
    return vec2<f32>(lo, hi);
}

fn cubic_exact_bounds(p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>, p3: vec2<f32>) -> vec4<f32> {
    let xb = cubic_axis_bounds(p0.x, p1.x, p2.x, p3.x);
    let yb = cubic_axis_bounds(p0.y, p1.y, p2.y, p3.y);
    return vec4<f32>(xb.x, yb.x, xb.y, yb.y);
}

fn quadratic_exact_bounds(p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>) -> vec4<f32> {
    var bmin = min(p0, p2);
    var bmax = max(p0, p2);
    let dx = p0.x - 2.0 * p1.x + p2.x;
    if (abs(dx) > 1e-9) {
        let tx = (p0.x - p1.x) / dx;
        if (tx > 0.0 && tx < 1.0) {
            let pt = eval_quadratic(p0, p1, p2, tx);
            bmin = min(bmin, pt);
            bmax = max(bmax, pt);
        }
    }
    let dy = p0.y - 2.0 * p1.y + p2.y;
    if (abs(dy) > 1e-9) {
        let ty = (p0.y - p1.y) / dy;
        if (ty > 0.0 && ty < 1.0) {
            let pt = eval_quadratic(p0, p1, p2, ty);
            bmin = min(bmin, pt);
            bmax = max(bmax, pt);
        }
    }
    return vec4<f32>(bmin.x, bmin.y, bmax.x, bmax.y);
}

fn eval_arc_point(seg: SpatialSegment, t: f32) -> vec2<f32> {
    let center = vec2<f32>(seg.p0_x, seg.p0_y);
    let radii = vec2<f32>(seg.p1_x, seg.p1_y);
    let angle = seg.p2_x + seg.p2_y * t;
    let rot = seg.p3_x;
    let local_pt = vec2<f32>(cos(angle) * radii.x, sin(angle) * radii.y);
    let cr = cos(rot);
    let sr = sin(rot);
    return center + vec2<f32>(
        local_pt.x * cr - local_pt.y * sr,
        local_pt.x * sr + local_pt.y * cr
    );
}

fn closest_point_on_cubic(pt: vec2<f32>, p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>, p3: vec2<f32>) -> ClosestPointInfo {
    var best_pt = p0;
    var best_d2 = dot(pt - p0, pt - p0);
    var best_t = 0.0;
    var prev = p0;
    let inv_steps = 1.0 / f32(BEZIER_SUBDIVISIONS);
    for (var i = 1u; i <= BEZIER_SUBDIVISIONS; i = i + 1u) {
        let t1 = f32(i) * inv_steps;
        let curr = eval_cubic(p0, p1, p2, p3, t1);
        let seg_info = closest_point_on_line(pt, prev, curr);
        if (seg_info.dist_sq < best_d2) {
            best_d2 = seg_info.dist_sq;
            best_pt = seg_info.point;
            let t0 = f32(i - 1u) * inv_steps;
            let chord = curr - prev;
            let cl2 = dot(chord, chord);
            let frac = select(0.0, clamp(dot(seg_info.point - prev, chord) / cl2, 0.0, 1.0), cl2 > 1e-12);
            best_t = t0 + frac * inv_steps;
        }
        prev = curr;
    }

    // Refine with bounded Gauss-Newton steps for exact curve distance.
    var t = best_t;
    for (var iter = 0u; iter < 4u; iter = iter + 1u) {
        let c = eval_cubic(p0, p1, p2, p3, t);
        let dc = eval_cubic_deriv(p0, p1, p2, p3, t);
        let diff = c - pt;
        let denom = dot(dc, dc);
        if (denom <= 1e-12) {
            break;
        }
        let next_t = clamp(t - dot(diff, dc) / denom, 0.0, 1.0);
        let next_c = eval_cubic(p0, p1, p2, p3, next_t);
        let next_d2 = dot(next_c - pt, next_c - pt);
        if (next_d2 < best_d2) {
            best_d2 = next_d2;
            best_pt = next_c;
            t = next_t;
        } else {
            break;
        }
    }
    return ClosestPointInfo(best_pt, best_d2, false, false, 0.0);
}

fn closest_point_on_quadratic(pt: vec2<f32>, p0: vec2<f32>, p1: vec2<f32>, p2: vec2<f32>) -> ClosestPointInfo {
    var best_pt = p0;
    var best_d2 = dot(pt - p0, pt - p0);
    var prev = p0;
    let steps = 16u;
    let inv_steps = 1.0 / f32(steps);
    for (var i = 1u; i <= steps; i = i + 1u) {
        let curr = eval_quadratic(p0, p1, p2, f32(i) * inv_steps);
        let seg_info = closest_point_on_line(pt, prev, curr);
        if (seg_info.dist_sq < best_d2) {
            best_d2 = seg_info.dist_sq;
            best_pt = seg_info.point;
        }
        prev = curr;
    }
    return ClosestPointInfo(best_pt, best_d2, false, false, 0.0);
}

fn closest_point_on_arc(pt: vec2<f32>, seg: SpatialSegment) -> ClosestPointInfo {
    var prev = eval_arc_point(seg, 0.0);
    var best_pt = prev;
    var best_d2 = dot(pt - prev, pt - prev);
    let inv_steps = 1.0 / f32(ARC_SUBDIVISIONS);
    for (var i = 1u; i <= ARC_SUBDIVISIONS; i = i + 1u) {
        let curr = eval_arc_point(seg, f32(i) * inv_steps);
        let seg_info = closest_point_on_line(pt, prev, curr);
        if (seg_info.dist_sq < best_d2) {
            best_d2 = seg_info.dist_sq;
            best_pt = seg_info.point;
        }
        prev = curr;
    }
    return ClosestPointInfo(best_pt, best_d2, false, false, 0.0);
}

fn closest_point_on_segment(pt: vec2<f32>, seg: SpatialSegment) -> ClosestPointInfo {
    let p0 = vec2<f32>(seg.p0_x, seg.p0_y);
    let p1 = vec2<f32>(seg.p1_x, seg.p1_y);
    if (seg.segment_kind == SEGMENT_KIND_LINE) {
        return closest_point_on_line(pt, p0, p1);
    }
    if (seg.segment_kind == SEGMENT_KIND_QUADRATIC) {
        let p2 = vec2<f32>(seg.p2_x, seg.p2_y);
        return closest_point_on_quadratic(pt, p0, p1, p2);
    }
    if (seg.segment_kind == SEGMENT_KIND_CUBIC) {
        let p2 = vec2<f32>(seg.p2_x, seg.p2_y);
        let p3 = vec2<f32>(seg.p3_x, seg.p3_y);
        return closest_point_on_cubic(pt, p0, p1, p2, p3);
    }
    return closest_point_on_arc(pt, seg);
}

fn segment_intersects_rect(p0: vec2<f32>, p1: vec2<f32>, rmin: vec2<f32>, rmax: vec2<f32>) -> bool {
    var t0 = 0.0;
    var t1 = 1.0;
    let d = p1 - p0;
    if (abs(d.x) < 1e-12) {
        if (p0.x < rmin.x || p0.x > rmax.x) {
            return false;
        }
    } else {
        let inv_x = 1.0 / d.x;
        let tx0 = (rmin.x - p0.x) * inv_x;
        let tx1 = (rmax.x - p0.x) * inv_x;
        t0 = max(t0, min(tx0, tx1));
        t1 = min(t1, max(tx0, tx1));
    }
    if (abs(d.y) < 1e-12) {
        if (p0.y < rmin.y || p0.y > rmax.y) {
            return false;
        }
    } else {
        let inv_y = 1.0 / d.y;
        let ty0 = (rmin.y - p0.y) * inv_y;
        let ty1 = (rmax.y - p0.y) * inv_y;
        t0 = max(t0, min(ty0, ty1));
        t1 = min(t1, max(ty0, ty1));
    }
    return t0 <= t1;
}

fn segment_dist_sq_to_rect(p0: vec2<f32>, p1: vec2<f32>, rmin: vec2<f32>, rmax: vec2<f32>) -> f32 {
    if (segment_intersects_rect(p0, p1, rmin, rmax)) {
        return 0.0;
    }
    var best = point_to_aabb_dist_sq(p0, rmin, rmax);
    best = min(best, point_to_aabb_dist_sq(p1, rmin, rmax));
    best = min(best, closest_point_on_line(rmin, p0, p1).dist_sq);
    best = min(best, closest_point_on_line(vec2<f32>(rmax.x, rmin.y), p0, p1).dist_sq);
    best = min(best, closest_point_on_line(rmax, p0, p1).dist_sq);
    best = min(best, closest_point_on_line(vec2<f32>(rmin.x, rmax.y), p0, p1).dist_sq);
    return best;
}

fn segment_dist_sq_to_quad(
    p0: vec2<f32>,
    p1: vec2<f32>,
    q0: vec2<f32>,
    q1: vec2<f32>,
    q2: vec2<f32>,
    q3: vec2<f32>,
    fwd_cam: Affine2D,
    qmin: vec2<f32>,
    qmax: vec2<f32>
) -> f32 {
    if (segment_intersects_rect(affine_transform(p0, fwd_cam), affine_transform(p1, fwd_cam), qmin, qmax)) {
        return 0.0;
    }
    var best = closest_point_on_line(p0, q0, q1).dist_sq;
    best = min(best, closest_point_on_line(p0, q1, q2).dist_sq);
    best = min(best, closest_point_on_line(p0, q2, q3).dist_sq);
    best = min(best, closest_point_on_line(p0, q3, q0).dist_sq);
    best = min(best, closest_point_on_line(p1, q0, q1).dist_sq);
    best = min(best, closest_point_on_line(p1, q1, q2).dist_sq);
    best = min(best, closest_point_on_line(p1, q2, q3).dist_sq);
    best = min(best, closest_point_on_line(p1, q3, q0).dist_sq);
    best = min(best, closest_point_on_line(q0, p0, p1).dist_sq);
    best = min(best, closest_point_on_line(q1, p0, p1).dist_sq);
    best = min(best, closest_point_on_line(q2, p0, p1).dist_sq);
    best = min(best, closest_point_on_line(q3, p0, p1).dist_sq);
    return best;
}

fn quad_intersects_rect(q0: vec2<f32>, q1: vec2<f32>, q2: vec2<f32>, q3: vec2<f32>, rmin: vec2<f32>, rmax: vec2<f32>) -> bool {
    if (point_in_rect(q0, rmin, rmax) || point_in_rect(q1, rmin, rmax) ||
        point_in_rect(q2, rmin, rmax) || point_in_rect(q3, rmin, rmax)) {
        return true;
    }
    if (point_in_quad(rmin, q0, q1, q2, q3) ||
        point_in_quad(vec2<f32>(rmax.x, rmin.y), q0, q1, q2, q3) ||
        point_in_quad(rmax, q0, q1, q2, q3) ||
        point_in_quad(vec2<f32>(rmin.x, rmax.y), q0, q1, q2, q3)) {
        return true;
    }
    return segment_intersects_rect(q0, q1, rmin, rmax) ||
           segment_intersects_rect(q1, q2, rmin, rmax) ||
           segment_intersects_rect(q2, q3, rmin, rmax) ||
           segment_intersects_rect(q3, q0, rmin, rmax);
}

fn quad_intersects_ellipse(q0: vec2<f32>, q1: vec2<f32>, q2: vec2<f32>, q3: vec2<f32>, emin: vec2<f32>, emax: vec2<f32>) -> bool {
    let radii = (emax - emin) * 0.5;
    if (radii.x <= 1e-8 || radii.y <= 1e-8) {
        return quad_intersects_rect(q0, q1, q2, q3, emin, emax);
    }
    let center = (emin + emax) * 0.5;
    let u0 = (q0 - center) / radii;
    let u1 = (q1 - center) / radii;
    let u2 = (q2 - center) / radii;
    let u3 = (q3 - center) / radii;
    let origin = vec2<f32>(0.0, 0.0);
    if (point_in_quad(origin, u0, u1, u2, u3)) {
        return true;
    }
    return closest_point_on_line(origin, u0, u1).dist_sq <= 1.0 ||
           closest_point_on_line(origin, u1, u2).dist_sq <= 1.0 ||
           closest_point_on_line(origin, u2, u3).dist_sq <= 1.0 ||
           closest_point_on_line(origin, u3, u0).dist_sq <= 1.0;
}

fn segment_intersects_ellipse(p0: vec2<f32>, p1: vec2<f32>, emin: vec2<f32>, emax: vec2<f32>, pad: f32) -> bool {
    let radii = (emax - emin) * 0.5 + vec2<f32>(pad, pad);
    if (radii.x <= 1e-8 || radii.y <= 1e-8) {
        return false;
    }
    let center = (emin + emax) * 0.5;
    let np0 = (p0 - center) / radii;
    let np1 = (p1 - center) / radii;
    return closest_point_on_line(vec2<f32>(0.0, 0.0), np0, np1).dist_sq <= 1.0;
}

fn world_tolerance_accepts(
    local_pt: vec2<f32>,
    world_pt: vec2<f32>,
    world_tol: f32,
    to_world_active: bool,
    to_world: Affine2D,
    info: ClosestPointInfo
) -> bool {
    if (!info.inside) {
        return false;
    }
    if (!to_world_active || info.inside_strict) {
        return true;
    }
    let world_hit = affine_transform(info.point, to_world);
    let world_dist = length(world_pt - world_hit);
    let local_dist = sqrt(info.dist_sq);
    let boundary_scale = select(1.0, max(0.0, 1.0 - info.stroke_hw / max(local_dist, 1e-12)), info.stroke_hw > 0.0);
    return (world_dist * boundary_scale) <= world_tol;
}

fn eval_entity_closest(
    pt: vec2<f32>,
    entity_idx: u32,
    entity: SpatialEntity,
    pick_tolerance: f32,
    prefer_inside: bool,
    world_pt: vec2<f32>,
    world_tol: f32,
    to_world_active: bool,
    to_world: Affine2D
) -> ClosestPointInfo {
    let kind = entity.kind_flags & ENTITY_KIND_MASK;
    let bmin = vec2<f32>(entity.min_x, entity.min_y);
    let bmax = vec2<f32>(entity.max_x, entity.max_y);

    if ((entity.kind_flags & ENTITY_FLAG_HAS_SEGMENTS) != 0u && entity_idx < params.query_counts.z) {
        let span = entity_spans[entity_idx];
        let seg_count = span.segment_count;
        let first_seg = span.first_segment;
        if (seg_count > 0u && first_seg < params.counts.w) {
            let limit = min(first_seg + seg_count, params.counts.w);
            var best_pt = pt;
            var best_d2 = 3.402823e38;
            var best_metric_d2 = 3.402823e38;
            var best_inside = false;
            var best_strict = false;
            var best_hw = 0.0;
            for (var s = first_seg; s < limit; s = s + 1u) {
                let seg = segments[s];
                let raw = closest_point_on_segment(pt, seg);
                let stroke_hw = max(span.stroke_half_width, seg.half_width);
                let total_hw = stroke_hw + pick_tolerance;
                let strict = raw.dist_sq <= stroke_hw * stroke_hw;
                let local_in = strict || (raw.dist_sq <= total_hw * total_hw);
                var info = ClosestPointInfo(raw.point, raw.dist_sq, local_in, strict, stroke_hw);
                let accepted_in = select(
                    local_in,
                    world_tolerance_accepts(pt, world_pt, world_tol, to_world_active, to_world, info),
                    prefer_inside && to_world_active
                );
                info.inside = accepted_in;
                var metric_d2 = raw.dist_sq;
                if (to_world_active) {
                    let wh = affine_transform(raw.point, to_world);
                    let wd = world_pt - wh;
                    metric_d2 = dot(wd, wd);
                }
                var is_better = false;
                if (prefer_inside) {
                    if (strict != best_strict) {
                        is_better = strict;
                    } else if (accepted_in != best_inside) {
                        is_better = accepted_in;
                    } else {
                        is_better = metric_d2 < best_metric_d2;
                    }
                } else {
                    is_better = metric_d2 < best_metric_d2;
                }
                if (is_better) {
                    best_pt = raw.point;
                    best_d2 = raw.dist_sq;
                    best_metric_d2 = metric_d2;
                    best_inside = accepted_in;
                    best_strict = strict;
                    best_hw = stroke_hw;
                }
            }
            return ClosestPointInfo(best_pt, best_d2, best_inside, best_strict, best_hw);
        }
    }

    if (kind == ENTITY_KIND_ELLIPSE) {
        var info = closest_point_on_ellipse(pt, bmin, bmax);
        info.inside = info.inside_strict || (info.dist_sq <= pick_tolerance * pick_tolerance);
        return info;
    }

    if (kind == ENTITY_KIND_POINT) {
        let center = (bmin + bmax) * 0.5;
        let d = pt - center;
        let d2 = dot(d, d);
        let base_r = max(bmax.x - bmin.x, bmax.y - bmin.y) * 0.5;
        let strict = d2 <= base_r * base_r;
        let r = base_r + pick_tolerance;
        return ClosestPointInfo(center, d2, strict || (d2 <= r * r), strict, base_r);
    }

    let clamped = clamp(pt, bmin, bmax);
    let d = pt - clamped;
    let d2 = dot(d, d);
    let strict = d2 == 0.0;
    return ClosestPointInfo(clamped, d2, strict || (d2 <= pick_tolerance * pick_tolerance), strict, 0.0);
}

fn is_better_point_hit(
    cand_z: u32,
    cand_dist: f32,
    cand_id: u32,
    cand_idx: u32,
    best: SpatialHitResult
) -> bool {
    if (best.hit == 0u) {
        return true;
    }
    if (cand_z != best.z_order) {
        return cand_z > best.z_order;
    }
    if (cand_dist != best.distance) {
        return cand_dist < best.distance;
    }
    if (cand_id != best.entity_id) {
        return cand_id > best.entity_id;
    }
    return cand_idx > best.entity_index;
}

fn is_better_radius_hit(
    cand_dist: f32,
    cand_z: u32,
    cand_id: u32,
    cand_idx: u32,
    best: SpatialHitResult
) -> bool {
    if (best.hit == 0u) {
        return true;
    }
    if (cand_dist != best.distance) {
        return cand_dist < best.distance;
    }
    if (cand_z != best.z_order) {
        return cand_z > best.z_order;
    }
    if (cand_id != best.entity_id) {
        return cand_id > best.entity_id;
    }
    return cand_idx > best.entity_index;
}

// Stackless parent-pointer BVH traversal (supports arbitrary tree depth with zero dropped subtrees).
fn traverse_bvh_point(
    root_node: u32,
    local_pt: vec2<f32>,
    world_pt: vec2<f32>,
    local_tol: f32,
    world_tol: f32,
    filter_mask: u32,
    z_override_active: bool,
    group_z: u32,
    to_world_active: bool,
    to_world: Affine2D,
    best_in: SpatialHitResult
) -> SpatialHitResult {
    var best = best_in;
    if (root_node == INVALID_INDEX || root_node >= params.counts.y) {
        return best;
    }
    let tol_vec = vec2<f32>(local_tol, local_tol);
    var curr = root_node;
    var prev = INVALID_INDEX;
    let max_steps = params.counts.y * 4u + 4u;

    for (var step = 0u; step < max_steps; step = step + 1u) {
        if (curr == INVALID_INDEX || curr >= params.counts.y) {
            break;
        }
        let node = bvh_nodes[curr];
        let is_root = curr == root_node;
        let go_up = select(node.parent, INVALID_INDEX, is_root);

        if (prev == node.parent || (is_root && prev == INVALID_INDEX)) {
            var enter = (node.flags & BVH_FLAG_VALID) != 0u;
            if (enter) {
                let nmin = vec2<f32>(node.min_x, node.min_y) - tol_vec;
                let nmax = vec2<f32>(node.max_x, node.max_y) + tol_vec;
                enter = point_in_rect(local_pt, nmin, nmax);
            }
            if (!enter) {
                prev = curr;
                curr = go_up;
                continue;
            }
            if ((node.flags & BVH_FLAG_LEAF) != 0u) {
                let first = node.left_or_first;
                let count = node.right_or_count;
                for (var k = 0u; k < count; k = k + 1u) {
                    let sorted_slot = first + k;
                    if (sorted_slot >= params.counts.x) {
                        break;
                    }
                    let entity_idx = sorted_entity_indices[sorted_slot];
                    if (entity_idx >= params.counts.x) {
                        continue;
                    }
                    let entity = entities[entity_idx];
                    if (!entity_passes_filter(entity, filter_mask)) {
                        continue;
                    }
                    let emin = vec2<f32>(entity.min_x, entity.min_y) - tol_vec;
                    let emax = vec2<f32>(entity.max_x, entity.max_y) + tol_vec;
                    if (!point_in_rect(local_pt, emin, emax)) {
                        continue;
                    }
                    let info = eval_entity_closest(
                        local_pt,
                        entity_idx,
                        entity,
                        local_tol,
                        true,
                        world_pt,
                        world_tol,
                        to_world_active,
                        to_world
                    );
                    if (world_tolerance_accepts(local_pt, world_pt, world_tol, to_world_active, to_world, info)) {
                        let world_hit = select(info.point, affine_transform(info.point, to_world), to_world_active);
                        let dist = select(sqrt(info.dist_sq), length(world_pt - world_hit), to_world_active);
                        let eff_z = select(entity.z_order, max(entity.z_order, group_z), z_override_active);
                        if (is_better_point_hit(eff_z, dist, entity.entity_id, entity_idx, best)) {
                            best.hit = 1u;
                            best.entity_id = entity.entity_id;
                            best.owner_id = entity.owner_id;
                            best.entity_index = entity_idx;
                            best.z_order = eff_z;
                            best.distance = dist;
                            best.hit_x = world_hit.x;
                            best.hit_y = world_hit.y;
                        }
                    }
                }
                prev = curr;
                curr = go_up;
                continue;
            }
            let left_idx = node.left_or_first;
            let right_idx = node.right_or_count;
            if (left_idx < params.counts.y && left_idx != curr) {
                prev = curr;
                curr = left_idx;
            } else if (right_idx < params.counts.y && right_idx != curr) {
                prev = curr;
                curr = right_idx;
            } else {
                prev = curr;
                curr = go_up;
            }
        } else if (prev == node.left_or_first && node.right_or_count != node.left_or_first) {
            let right_idx = node.right_or_count;
            if (right_idx < params.counts.y && right_idx != curr) {
                prev = curr;
                curr = right_idx;
            } else {
                prev = curr;
                curr = go_up;
            }
        } else {
            prev = curr;
            curr = go_up;
        }
    }
    return best;
}

// Stackless near-first parent-pointer BVH traversal for nearest-entity radius snapping.
fn traverse_bvh_radius(
    root_node: u32,
    local_pt: vec2<f32>,
    world_pt: vec2<f32>,
    local_radius: f32,
    filter_mask: u32,
    z_override_active: bool,
    group_z: u32,
    to_world_active: bool,
    to_world: Affine2D,
    best_in: SpatialHitResult
) -> SpatialHitResult {
    var best = best_in;
    if (root_node == INVALID_INDEX || root_node >= params.counts.y) {
        return best;
    }
    let max_r2_local = local_radius * local_radius;
    var curr = root_node;
    var prev = INVALID_INDEX;
    let max_steps = params.counts.y * 4u + 4u;

    for (var step = 0u; step < max_steps; step = step + 1u) {
        if (curr == INVALID_INDEX || curr >= params.counts.y) {
            break;
        }
        let node = bvh_nodes[curr];
        let is_root = curr == root_node;
        let go_up = select(node.parent, INVALID_INDEX, is_root);
        let prune_d2 = select(min(max_r2_local, best.distance * best.distance), max_r2_local, to_world_active);

        if (prev == node.parent || (is_root && prev == INVALID_INDEX)) {
            var enter = (node.flags & BVH_FLAG_VALID) != 0u;
            if (enter) {
                let node_d2 = point_to_aabb_dist_sq(local_pt, vec2<f32>(node.min_x, node.min_y), vec2<f32>(node.max_x, node.max_y));
                enter = node_d2 <= prune_d2;
            }
            if (!enter) {
                prev = curr;
                curr = go_up;
                continue;
            }
            if ((node.flags & BVH_FLAG_LEAF) != 0u) {
                let first = node.left_or_first;
                let count = node.right_or_count;
                for (var k = 0u; k < count; k = k + 1u) {
                    let sorted_slot = first + k;
                    if (sorted_slot >= params.counts.x) {
                        break;
                    }
                    let entity_idx = sorted_entity_indices[sorted_slot];
                    if (entity_idx >= params.counts.x) {
                        continue;
                    }
                    let entity = entities[entity_idx];
                    if (!entity_passes_filter(entity, filter_mask)) {
                        continue;
                    }
                    let ed2 = point_to_aabb_dist_sq(local_pt, vec2<f32>(entity.min_x, entity.min_y), vec2<f32>(entity.max_x, entity.max_y));
                    if (ed2 > max_r2_local) {
                        continue;
                    }
                    let info = eval_entity_closest(
                        local_pt,
                        entity_idx,
                        entity,
                        0.0,
                        false,
                        world_pt,
                        0.0,
                        to_world_active,
                        to_world
                    );
                    let world_hit = select(info.point, affine_transform(info.point, to_world), to_world_active);
                    let dist = select(sqrt(info.dist_sq), length(world_pt - world_hit), to_world_active);
                    let eff_z = select(entity.z_order, max(entity.z_order, group_z), z_override_active);
                    if (dist <= best.distance && is_better_radius_hit(dist, eff_z, entity.entity_id, entity_idx, best)) {
                        best.hit = 1u;
                        best.entity_id = entity.entity_id;
                        best.owner_id = entity.owner_id;
                        best.entity_index = entity_idx;
                        best.z_order = eff_z;
                        best.distance = dist;
                        best.hit_x = world_hit.x;
                        best.hit_y = world_hit.y;
                    }
                }
                prev = curr;
                curr = go_up;
                continue;
            }
            let left_idx = node.left_or_first;
            let right_idx = node.right_or_count;
            let left_valid = left_idx < params.counts.y && left_idx != curr;
            let right_valid = right_idx < params.counts.y && right_idx != curr;
            var left_d2 = 3.402823e38;
            var right_d2 = 3.402823e38;
            if (left_valid) {
                let ln = bvh_nodes[left_idx];
                left_d2 = point_to_aabb_dist_sq(local_pt, vec2<f32>(ln.min_x, ln.min_y), vec2<f32>(ln.max_x, ln.max_y));
            }
            if (right_valid) {
                let rn = bvh_nodes[right_idx];
                right_d2 = point_to_aabb_dist_sq(local_pt, vec2<f32>(rn.min_x, rn.min_y), vec2<f32>(rn.max_x, rn.max_y));
            }
            let left_near = left_d2 <= right_d2;
            let near_idx = select(right_idx, left_idx, left_near);
            let near_valid = select(right_valid, left_valid, left_near);
            let near_d2 = select(right_d2, left_d2, left_near);
            let far_idx = select(left_idx, right_idx, left_near);
            let far_valid = select(left_valid, right_valid, left_near);
            let far_d2 = select(left_d2, right_d2, left_near);
            if (near_valid && near_d2 <= prune_d2) {
                prev = curr;
                curr = near_idx;
            } else if (far_valid && far_d2 <= prune_d2) {
                prev = curr;
                curr = far_idx;
            } else {
                prev = curr;
                curr = go_up;
            }
        } else {
            let left_idx = node.left_or_first;
            let right_idx = node.right_or_count;
            let left_valid = left_idx < params.counts.y && left_idx != curr;
            let right_valid = right_idx < params.counts.y && right_idx != curr;
            var left_d2 = 3.402823e38;
            var right_d2 = 3.402823e38;
            if (left_valid) {
                let ln = bvh_nodes[left_idx];
                left_d2 = point_to_aabb_dist_sq(local_pt, vec2<f32>(ln.min_x, ln.min_y), vec2<f32>(ln.max_x, ln.max_y));
            }
            if (right_valid) {
                let rn = bvh_nodes[right_idx];
                right_d2 = point_to_aabb_dist_sq(local_pt, vec2<f32>(rn.min_x, rn.min_y), vec2<f32>(rn.max_x, rn.max_y));
            }
            let left_near = left_d2 <= right_d2;
            let near_idx = select(right_idx, left_idx, left_near);
            let far_idx = select(left_idx, right_idx, left_near);
            let far_valid = select(left_valid, right_valid, left_near);
            let far_d2 = select(left_d2, right_d2, left_near);
            if (prev == near_idx && far_idx != near_idx && far_valid && far_d2 <= prune_d2) {
                prev = curr;
                curr = far_idx;
            } else {
                prev = curr;
                curr = go_up;
            }
        }
    }
    return best;
}

fn segment_matches_marquee_chord(
    p0_w: vec2<f32>,
    p1_w: vec2<f32>,
    hw_world: f32,
    rmin: vec2<f32>,
    rmax: vec2<f32>,
    rotated_cam: bool,
    fwd_cam: Affine2D,
    qmin: vec2<f32>,
    qmax: vec2<f32>,
    q0: vec2<f32>,
    q1: vec2<f32>,
    q2: vec2<f32>,
    q3: vec2<f32>,
    shape: u32
) -> bool {
    if (rotated_cam) {
        if (shape == MARQUEE_SHAPE_ELLIPSE) {
            let p0_q = affine_transform(p0_w, fwd_cam);
            let p1_q = affine_transform(p1_w, fwd_cam);
            let hw_q = hw_world * affine_max_scale(fwd_cam);
            return segment_intersects_ellipse(p0_q, p1_q, qmin, qmax, hw_q);
        }
        return segment_dist_sq_to_quad(p0_w, p1_w, q0, q1, q2, q3, fwd_cam, qmin, qmax) <= hw_world * hw_world;
    }
    if (shape == MARQUEE_SHAPE_ELLIPSE) {
        return segment_intersects_ellipse(p0_w, p1_w, rmin, rmax, hw_world);
    }
    return segment_dist_sq_to_rect(p0_w, p1_w, rmin, rmax) <= hw_world * hw_world;
}

fn point_inside_marquee_window(
    pt_world: vec2<f32>,
    rmin: vec2<f32>,
    rmax: vec2<f32>,
    rotated_cam: bool,
    fwd_cam: Affine2D,
    qmin: vec2<f32>,
    qmax: vec2<f32>,
    shape: u32
) -> bool {
    let pt = select(pt_world, affine_transform(pt_world, fwd_cam), rotated_cam);
    let bmin = select(rmin, qmin, rotated_cam);
    let bmax = select(rmax, qmax, rotated_cam);
    if (shape == MARQUEE_SHAPE_ELLIPSE) {
        return point_in_ellipse(pt, bmin, bmax);
    }
    return point_in_rect(pt, bmin, bmax);
}

fn segment_matches_marquee(
    seg: SpatialSegment,
    hw_world: f32,
    to_world_active: bool,
    to_world: Affine2D,
    rmin: vec2<f32>,
    rmax: vec2<f32>,
    rotated_cam: bool,
    fwd_cam: Affine2D,
    qmin: vec2<f32>,
    qmax: vec2<f32>,
    q0: vec2<f32>,
    q1: vec2<f32>,
    q2: vec2<f32>,
    q3: vec2<f32>,
    mode: u32,
    shape: u32
) -> bool {
    let p0_local = vec2<f32>(seg.p0_x, seg.p0_y);
    let p1_local = vec2<f32>(seg.p1_x, seg.p1_y);
    if (seg.segment_kind == SEGMENT_KIND_LINE) {
        let p0 = select(p0_local, affine_transform(p0_local, to_world), to_world_active);
        let p1 = select(p1_local, affine_transform(p1_local, to_world), to_world_active);
        if (mode == MARQUEE_MODE_WINDOW) {
            return point_inside_marquee_window(p0, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape) &&
                   point_inside_marquee_window(p1, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape);
        }
        return segment_matches_marquee_chord(p0, p1, hw_world, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, q0, q1, q2, q3, shape);
    }

    let p2_local = vec2<f32>(seg.p2_x, seg.p2_y);
    let p3_local = vec2<f32>(seg.p3_x, seg.p3_y);

    // Exact analytic bounding-box check for Window + Rect on cubic and quadratic Beziers.
    if (mode == MARQUEE_MODE_WINDOW && shape == MARQUEE_SHAPE_RECT) {
        if (seg.segment_kind == SEGMENT_KIND_CUBIC || seg.segment_kind == SEGMENT_KIND_QUADRATIC) {
            var xform = affine_identity();
            if (to_world_active) {
                xform = to_world;
            }
            if (rotated_cam) {
                xform = affine_compose(xform, fwd_cam);
            }
            let bmin = select(rmin, qmin, rotated_cam);
            let bmax = select(rmax, qmax, rotated_cam);
            if (seg.segment_kind == SEGMENT_KIND_CUBIC) {
                let tp0 = affine_transform(p0_local, xform);
                let tp1 = affine_transform(p1_local, xform);
                let tp2 = affine_transform(p2_local, xform);
                let tp3 = affine_transform(p3_local, xform);
                let cb = cubic_exact_bounds(tp0, tp1, tp2, tp3);
                return rect_contains_rect(bmin, bmax, cb.xy, cb.zw);
            }
            let tp0 = affine_transform(p0_local, xform);
            let tp1 = affine_transform(p1_local, xform);
            let tp2 = affine_transform(p2_local, xform);
            let qb = quadratic_exact_bounds(tp0, tp1, tp2);
            return rect_contains_rect(bmin, bmax, qb.xy, qb.zw);
        }
    }

    let steps = select(ARC_SUBDIVISIONS, BEZIER_SUBDIVISIONS, seg.segment_kind == SEGMENT_KIND_CUBIC);
    var prev_local = select(p0_local, eval_arc_point(seg, 0.0), seg.segment_kind == SEGMENT_KIND_ARC);
    var prev = select(prev_local, affine_transform(prev_local, to_world), to_world_active);

    if (mode == MARQUEE_MODE_WINDOW) {
        if (!point_inside_marquee_window(prev, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape)) {
            return false;
        }
        let inv_steps = 1.0 / f32(steps);
        for (var i = 1u; i <= steps; i = i + 1u) {
            let t = f32(i) * inv_steps;
            var curr_local = p0_local;
            if (seg.segment_kind == SEGMENT_KIND_QUADRATIC) {
                curr_local = eval_quadratic(p0_local, p1_local, p2_local, t);
            } else if (seg.segment_kind == SEGMENT_KIND_CUBIC) {
                curr_local = eval_cubic(p0_local, p1_local, p2_local, p3_local, t);
            } else {
                curr_local = eval_arc_point(seg, t);
            }
            let curr = select(curr_local, affine_transform(curr_local, to_world), to_world_active);
            if (!point_inside_marquee_window(curr, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape)) {
                return false;
            }
        }
        return true;
    }

    let inv_steps = 1.0 / f32(steps);
    for (var i = 1u; i <= steps; i = i + 1u) {
        let t = f32(i) * inv_steps;
        var curr_local = p0_local;
        if (seg.segment_kind == SEGMENT_KIND_QUADRATIC) {
            curr_local = eval_quadratic(p0_local, p1_local, p2_local, t);
        } else if (seg.segment_kind == SEGMENT_KIND_CUBIC) {
            curr_local = eval_cubic(p0_local, p1_local, p2_local, p3_local, t);
        } else {
            curr_local = eval_arc_point(seg, t);
        }
        let curr = select(curr_local, affine_transform(curr_local, to_world), to_world_active);
        if (segment_matches_marquee_chord(prev, curr, hw_world, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, q0, q1, q2, q3, shape)) {
            return true;
        }
        prev = curr;
    }
    return false;
}

// ============================================================================
// 1. Morton code generation over world bounds (30-bit 2D Morton codes)
// ============================================================================
@compute @workgroup_size(64)
fn cs_compute_morton(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let idx = global_id.x;
    if (idx >= params.counts.x) {
        return;
    }
    let entity = entities[idx];
    let scene_min = params.scene_bounds.xy;
    let scene_ext = max(params.scene_bounds.zw - scene_min, vec2<f32>(1e-6, 1e-6));
    let centroid = vec2<f32>(entity.min_x + entity.max_x, entity.min_y + entity.max_y) * 0.5;
    let normalized = (centroid - scene_min) / scene_ext;
    morton_entries[idx] = SpatialMortonEntry(morton_encode_2d(normalized.x, normalized.y), idx);
}

// ============================================================================
// 2a. Race-Free Multi-BLAS LBVH Leaf Refit (no cross-workgroup relaxed atomics)
// ============================================================================
@compute @workgroup_size(64)
fn cs_refit_bvh_leaves(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let entity_count = params.counts.x;
    let node_count = params.counts.y;
    let level_start = params.refit_range.x;
    let level_count = params.refit_range.y;
    let use_map = params.refit_range.z != 0u;

    var leaf_idx = global_id.x;
    if (level_count > 0u) {
        if (global_id.x >= level_count) {
            return;
        }
        if (use_map) {
            leaf_idx = refit_level_nodes[level_start + global_id.x];
        } else {
            leaf_idx = level_start + global_id.x;
        }
    }
    if (leaf_idx >= node_count) {
        return;
    }
    let leaf_node = bvh_nodes[leaf_idx];
    if ((leaf_node.flags & BVH_FLAG_VALID) == 0u || (leaf_node.flags & BVH_FLAG_LEAF) == 0u) {
        return;
    }
    var bmin = vec2<f32>(3.402823e38, 3.402823e38);
    var bmax = vec2<f32>(-3.402823e38, -3.402823e38);
    let first = leaf_node.left_or_first;
    let count = leaf_node.right_or_count;
    for (var i = 0u; i < count; i = i + 1u) {
        let slot = first + i;
        if (slot >= entity_count) {
            break;
        }
        let eidx = sorted_entity_indices[slot];
        if (eidx < entity_count) {
            let e = entities[eidx];
            bmin = min(bmin, vec2<f32>(e.min_x, e.min_y));
            bmax = max(bmax, vec2<f32>(e.max_x, e.max_y));
        }
    }
    bvh_nodes[leaf_idx].min_x = bmin.x;
    bvh_nodes[leaf_idx].min_y = bmin.y;
    bvh_nodes[leaf_idx].max_x = bmax.x;
    bvh_nodes[leaf_idx].max_y = bmax.y;
}

// ============================================================================
// 2b. Race-Free Level-by-Level LBVH Internal Refit (one tree depth per pass)
// ============================================================================
@compute @workgroup_size(64)
fn cs_refit_bvh_internal_level(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let level_start = params.refit_range.x;
    let level_count = params.refit_range.y;
    if (global_id.x >= level_count) {
        return;
    }
    let use_map = params.refit_range.z != 0u;
    var node_idx = level_start + global_id.x;
    if (use_map) {
        node_idx = refit_level_nodes[level_start + global_id.x];
    }
    let node_count = params.counts.y;
    if (node_idx >= node_count) {
        return;
    }
    let node = bvh_nodes[node_idx];
    if ((node.flags & BVH_FLAG_VALID) == 0u || (node.flags & BVH_FLAG_LEAF) != 0u) {
        return;
    }
    let left_idx = node.left_or_first;
    let right_idx = node.right_or_count;
    if (left_idx >= node_count || right_idx >= node_count) {
        return;
    }
    let left_node = bvh_nodes[left_idx];
    let right_node = bvh_nodes[right_idx];
    bvh_nodes[node_idx].min_x = min(left_node.min_x, right_node.min_x);
    bvh_nodes[node_idx].min_y = min(left_node.min_y, right_node.min_y);
    bvh_nodes[node_idx].max_x = max(left_node.max_x, right_node.max_x);
    bvh_nodes[node_idx].max_y = max(left_node.max_y, right_node.max_y);
}

// ============================================================================
// 3. Adaptive Tiled CSR Spatial Grid — Pass 1 (atomic cell counts + overflow)
// ============================================================================
@compute @workgroup_size(64)
fn cs_build_tiled_grid_count(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let idx = global_id.x;
    let entity_count = params.counts.x;
    if (idx >= entity_count) {
        return;
    }
    let grid_w = params.grid_info.x;
    let grid_h = params.grid_info.y;
    if (grid_w == 0u || grid_h == 0u) {
        return;
    }
    let entity = entities[idx];
    if ((entity.kind_flags & (ENTITY_FLAG_HIDDEN | ENTITY_FLAG_NON_PICKABLE | ENTITY_FLAG_GROUP_LOCAL)) != 0u) {
        return;
    }
    let scene_min = params.scene_bounds.xy;
    let scene_ext = max(params.scene_bounds.zw - scene_min, vec2<f32>(1e-6, 1e-6));
    let inv_ext = vec2<f32>(f32(grid_w), f32(grid_h)) / scene_ext;

    let min_cell_f = clamp(floor((vec2<f32>(entity.min_x, entity.min_y) - scene_min) * inv_ext), vec2<f32>(0.0), vec2<f32>(f32(grid_w - 1u), f32(grid_h - 1u)));
    let max_cell_f = clamp(floor((vec2<f32>(entity.max_x, entity.max_y) - scene_min) * inv_ext), vec2<f32>(0.0), vec2<f32>(f32(grid_w - 1u), f32(grid_h - 1u)));
    let cx0 = u32(min_cell_f.x);
    let cy0 = u32(min_cell_f.y);
    let cx1 = u32(max_cell_f.x);
    let cy1 = u32(max_cell_f.y);
    let span_cells = (cx1 - cx0 + 1u) * (cy1 - cy0 + 1u);
    let max_cells = max(params.grid_info.z, 1u);
    let overflow_bucket = grid_w * grid_h;

    if (span_cells > max_cells) {
        atomicAdd(&grid_cell_counts[overflow_bucket], 1u);
        return;
    }
    for (var cy = cy0; cy <= cy1; cy = cy + 1u) {
        let row = cy * grid_w;
        for (var cx = cx0; cx <= cx1; cx = cx + 1u) {
            atomicAdd(&grid_cell_counts[row + cx], 1u);
        }
    }
}

// ============================================================================
// 4. Adaptive Tiled CSR Spatial Grid — Pass 2 (unlimited dynamic CSR scatter)
// ============================================================================
@compute @workgroup_size(64)
fn cs_build_tiled_grid_scatter(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let idx = global_id.x;
    let entity_count = params.counts.x;
    if (idx >= entity_count) {
        return;
    }
    let grid_w = params.grid_info.x;
    let grid_h = params.grid_info.y;
    if (grid_w == 0u || grid_h == 0u) {
        return;
    }
    let entity = entities[idx];
    if ((entity.kind_flags & (ENTITY_FLAG_HIDDEN | ENTITY_FLAG_NON_PICKABLE | ENTITY_FLAG_GROUP_LOCAL)) != 0u) {
        return;
    }
    let scene_min = params.scene_bounds.xy;
    let scene_ext = max(params.scene_bounds.zw - scene_min, vec2<f32>(1e-6, 1e-6));
    let inv_ext = vec2<f32>(f32(grid_w), f32(grid_h)) / scene_ext;

    let min_cell_f = clamp(floor((vec2<f32>(entity.min_x, entity.min_y) - scene_min) * inv_ext), vec2<f32>(0.0), vec2<f32>(f32(grid_w - 1u), f32(grid_h - 1u)));
    let max_cell_f = clamp(floor((vec2<f32>(entity.max_x, entity.max_y) - scene_min) * inv_ext), vec2<f32>(0.0), vec2<f32>(f32(grid_w - 1u), f32(grid_h - 1u)));
    let cx0 = u32(min_cell_f.x);
    let cy0 = u32(min_cell_f.y);
    let cx1 = u32(max_cell_f.x);
    let cy1 = u32(max_cell_f.y);
    let span_cells = (cx1 - cx0 + 1u) * (cy1 - cy0 + 1u);
    let max_cells = max(params.grid_info.z, 1u);
    let overflow_bucket = grid_w * grid_h;

    if (span_cells > max_cells) {
        let base = grid_cell_offsets[overflow_bucket];
        let local_slot = atomicAdd(&grid_cell_cursors[overflow_bucket], 1u);
        grid_cell_entries[base + local_slot] = idx;
        return;
    }
    for (var cy = cy0; cy <= cy1; cy = cy + 1u) {
        let row = cy * grid_w;
        for (var cx = cx0; cx <= cx1; cx = cx + 1u) {
            let cell = row + cx;
            let base = grid_cell_offsets[cell];
            let local_slot = atomicAdd(&grid_cell_cursors[cell], 1u);
            grid_cell_entries[base + local_slot] = idx;
        }
    }
}

fn query_tlas_groups_point(
    world_pt: vec2<f32>,
    world_tol: f32,
    filter_mask: u32,
    best_in: SpatialHitResult
) -> SpatialHitResult {
    var best = best_in;
    let group_count = params.counts.z;
    let tol_vec = vec2<f32>(world_tol, world_tol);
    for (var g = 0u; g < group_count; g = g + 1u) {
        let grp = group_instances[g];
        if ((grp.flags & GROUP_FLAG_ACTIVE) == 0u || (grp.flags & (GROUP_FLAG_HIDDEN | GROUP_FLAG_NON_PICKABLE)) != 0u) {
            continue;
        }
        let gmin = vec2<f32>(grp.world_min_x, grp.world_min_y) - tol_vec;
        let gmax = vec2<f32>(grp.world_max_x, grp.world_max_y) + tol_vec;
        if (!point_in_rect(world_pt, gmin, gmax)) {
            continue;
        }
        let inv_affine = Affine2D(grp.inv_m11, grp.inv_m12, grp.inv_m21, grp.inv_m22, grp.inv_m31, grp.inv_m32);
        if (abs(affine_determinant(inv_affine)) < 1e-12) {
            continue;
        }
        let fwd_affine = affine_invert(inv_affine);
        let local_pt = affine_transform(world_pt, inv_affine);
        let local_tol = world_tol * affine_max_scale(inv_affine);
        best = traverse_bvh_point(
            grp.blas_root,
            local_pt,
            world_pt,
            local_tol,
            world_tol,
            filter_mask,
            true,
            grp.z_order,
            true,
            fwd_affine,
            best
        );
    }
    return best;
}

// ============================================================================
// 5. Parallel Batch Point-Pick & Hover-Test Query (LBVH + 2-level TLAS)
// ============================================================================
@compute @workgroup_size(64)
fn cs_query_point_batch(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let qid = global_id.x;
    if (qid >= params.query_counts.x) {
        return;
    }
    let q = point_queries[qid];
    let world_pt = apply_camera_inverse(vec2<f32>(q.x, q.y), params.inv_camera_row0, params.inv_camera_row1);
    let world_tol = max(0.0, q.pick_tolerance) * camera_scale_factor(params.inv_camera_row0, params.inv_camera_row1);

    var best = SpatialHitResult(0u, 0u, 0u, INVALID_INDEX, 0u, 3.402823e38, 0.0, 0.0);
    let identity = affine_identity();

    // Query world-space root BLAS.
    if (params.grid_info.w != INVALID_INDEX) {
        best = traverse_bvh_point(
            params.grid_info.w,
            world_pt,
            world_pt,
            world_tol,
            world_tol,
            q.filter_mask,
            false,
            0u,
            false,
            identity,
            best
        );
    }

    // Query active 2-level TLAS group instances without rebuilding entity BLAS.
    best = query_tlas_groups_point(world_pt, world_tol, q.filter_mask, best);

    point_results[qid] = best;
}

// ============================================================================
// 5b. O(1) CSR Tiled Grid Point-Pick Batch Query (world CSR grid + 2-level TLAS)
// ============================================================================
@compute @workgroup_size(64)
fn cs_query_point_grid_batch(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let qid = global_id.x;
    if (qid >= params.query_counts.x) {
        return;
    }
    let q = point_queries[qid];
    let world_pt = apply_camera_inverse(vec2<f32>(q.x, q.y), params.inv_camera_row0, params.inv_camera_row1);
    let world_tol = max(0.0, q.pick_tolerance) * camera_scale_factor(params.inv_camera_row0, params.inv_camera_row1);
    var best = SpatialHitResult(0u, 0u, 0u, INVALID_INDEX, 0u, 3.402823e38, 0.0, 0.0);
    let identity = affine_identity();

    let grid_w = params.grid_info.x;
    let grid_h = params.grid_info.y;
    let offsets_base = params.grid_bases.x;
    let entries_base = params.grid_bases.y;
    let offsets_len = params.grid_bases.z;
    let entries_len = params.grid_bases.w;
    let overflow_bucket = grid_w * grid_h;
    let has_packed_grid = grid_w > 0u && grid_h > 0u && offsets_len > (overflow_bucket + 1u);

    if (has_packed_grid) {
        let scene_min = params.scene_bounds.xy;
        let scene_max = params.scene_bounds.zw;
        let scene_ext = max(scene_max - scene_min, vec2<f32>(1e-6, 1e-6));
        let inv_ext = vec2<f32>(f32(grid_w), f32(grid_h)) / scene_ext;
        let tol_vec = vec2<f32>(world_tol, world_tol);

        if (point_in_rect(world_pt, scene_min - tol_vec, scene_max + tol_vec)) {
            let min_cell_f = clamp(floor((world_pt - tol_vec - scene_min) * inv_ext), vec2<f32>(0.0), vec2<f32>(f32(grid_w - 1u), f32(grid_h - 1u)));
            let max_cell_f = clamp(floor((world_pt + tol_vec - scene_min) * inv_ext), vec2<f32>(0.0), vec2<f32>(f32(grid_w - 1u), f32(grid_h - 1u)));
            let cx0 = u32(min_cell_f.x);
            let cy0 = u32(min_cell_f.y);
            let cx1 = u32(max_cell_f.x);
            let cy1 = u32(max_cell_f.y);

            for (var cy = cy0; cy <= cy1; cy = cy + 1u) {
                for (var cx = cx0; cx <= cx1; cx = cx + 1u) {
                    let cell = cy * grid_w + cx;
                    let start = sorted_entity_indices[offsets_base + cell];
                    let end = min(sorted_entity_indices[offsets_base + cell + 1u], entries_len);
                    for (var cursor = start; cursor < end; cursor = cursor + 1u) {
                        let entity_idx = sorted_entity_indices[entries_base + cursor];
                        if (entity_idx >= params.counts.x) {
                            continue;
                        }
                        let entity = entities[entity_idx];
                        if (!entity_passes_filter(entity, q.filter_mask)) {
                            continue;
                        }
                        if (!point_in_rect(world_pt, vec2<f32>(entity.min_x, entity.min_y) - tol_vec, vec2<f32>(entity.max_x, entity.max_y) + tol_vec)) {
                            continue;
                        }
                        let info = eval_entity_closest(
                            world_pt,
                            entity_idx,
                            entity,
                            world_tol,
                            true,
                            world_pt,
                            world_tol,
                            false,
                            identity
                        );
                        if (info.inside) {
                            let dist = sqrt(info.dist_sq);
                            if (is_better_point_hit(entity.z_order, dist, entity.entity_id, entity_idx, best)) {
                                best = SpatialHitResult(1u, entity.entity_id, entity.owner_id, entity_idx, entity.z_order, dist, info.point.x, info.point.y);
                            }
                        }
                    }
                }
            }
        }

        // Also inspect the dynamic overflow bucket for oversized world entities.
        let ov_start = sorted_entity_indices[offsets_base + overflow_bucket];
        let ov_end = min(sorted_entity_indices[offsets_base + overflow_bucket + 1u], entries_len);
        for (var cursor = ov_start; cursor < ov_end; cursor = cursor + 1u) {
            let entity_idx = sorted_entity_indices[entries_base + cursor];
            if (entity_idx >= params.counts.x) {
                continue;
            }
            let entity = entities[entity_idx];
            if (!entity_passes_filter(entity, q.filter_mask)) {
                continue;
            }
            if (!point_in_rect(world_pt, vec2<f32>(entity.min_x, entity.min_y) - tol_vec, vec2<f32>(entity.max_x, entity.max_y) + tol_vec)) {
                continue;
            }
            let info = eval_entity_closest(
                world_pt,
                entity_idx,
                entity,
                world_tol,
                true,
                world_pt,
                world_tol,
                false,
                identity
            );
            if (info.inside) {
                let dist = sqrt(info.dist_sq);
                if (is_better_point_hit(entity.z_order, dist, entity.entity_id, entity_idx, best)) {
                    best = SpatialHitResult(1u, entity.entity_id, entity.owner_id, entity_idx, entity.z_order, dist, info.point.x, info.point.y);
                }
            }
        }
    } else if (params.grid_info.w != INVALID_INDEX) {
        best = traverse_bvh_point(
            params.grid_info.w,
            world_pt,
            world_pt,
            world_tol,
            world_tol,
            q.filter_mask,
            false,
            0u,
            false,
            identity,
            best
        );
    }

    // Always query active 2-level TLAS group instances so grouped entities are never missed.
    best = query_tlas_groups_point(world_pt, world_tol, q.filter_mask, best);

    point_results[qid] = best;
}

// ============================================================================
// 6. Parallel Marquee Select (Window=FullyInside vs Crossing=Intersects, OBB-aware)
// ============================================================================
@compute @workgroup_size(64)
fn cs_query_marquee(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let entity_idx = global_id.x;
    if (entity_idx >= params.counts.x) {
        return;
    }
    let entity = entities[entity_idx];
    let filter_mask = marquee_query.options.z;
    if (!entity_passes_filter(entity, filter_mask)) {
        return;
    }

    let qmin = min(marquee_query.rect_bounds.xy, marquee_query.rect_bounds.zw);
    let qmax = max(marquee_query.rect_bounds.xy, marquee_query.rect_bounds.zw);
    let use_inv_cam = marquee_query.inv_camera_row0.w > 0.5;
    let inv_cam = camera_inverse_affine(marquee_query.inv_camera_row0, marquee_query.inv_camera_row1);
    let cam_det = affine_determinant(inv_cam);
    if (use_inv_cam && abs(cam_det) < 1e-12) {
        return;
    }
    let rotated_cam = use_inv_cam && (abs(inv_cam.m12) > 1e-6 || abs(inv_cam.m21) > 1e-6);
    var fwd_cam = affine_identity();
    if (use_inv_cam) {
        fwd_cam = affine_invert(inv_cam);
    }

    // Transform marquee rectangle corners via inverse camera into world space.
    let q0 = apply_camera_inverse(qmin, marquee_query.inv_camera_row0, marquee_query.inv_camera_row1);
    let q1 = apply_camera_inverse(vec2<f32>(qmax.x, qmin.y), marquee_query.inv_camera_row0, marquee_query.inv_camera_row1);
    let q2 = apply_camera_inverse(qmax, marquee_query.inv_camera_row0, marquee_query.inv_camera_row1);
    let q3 = apply_camera_inverse(vec2<f32>(qmin.x, qmax.y), marquee_query.inv_camera_row0, marquee_query.inv_camera_row1);
    let rmin = min(min(q0, q1), min(q2, q3));
    let rmax = max(max(q0, q1), max(q2, q3));
    let mode = marquee_query.options.x;
    let shape = marquee_query.options.y;

    var to_world_active = false;
    var to_world = affine_identity();
    var eff_z = entity.z_order;

    if ((entity.kind_flags & ENTITY_FLAG_GROUP_LOCAL) != 0u) {
        if (entity_idx >= params.query_counts.z) {
            return;
        }
        let gidx = entity_spans[entity_idx].group_index;
        if (gidx >= params.counts.z) {
            return;
        }
        let grp = group_instances[gidx];
        if ((grp.flags & GROUP_FLAG_ACTIVE) == 0u || (grp.flags & (GROUP_FLAG_HIDDEN | GROUP_FLAG_NON_PICKABLE)) != 0u) {
            return;
        }
        if (!rect_intersects_rect(rmin, rmax, vec2<f32>(grp.world_min_x, grp.world_min_y), vec2<f32>(grp.world_max_x, grp.world_max_y))) {
            return;
        }
        let inv_affine = Affine2D(grp.inv_m11, grp.inv_m12, grp.inv_m21, grp.inv_m22, grp.inv_m31, grp.inv_m32);
        if (abs(affine_determinant(inv_affine)) < 1e-12) {
            return;
        }
        to_world = affine_invert(inv_affine);
        to_world_active = true;
        eff_z = max(entity.z_order, grp.z_order);
    }

    // Compute world corners and world AABB of the entity.
    let local_min = vec2<f32>(entity.min_x, entity.min_y);
    let local_max = vec2<f32>(entity.max_x, entity.max_y);
    var c0 = local_min;
    var c1 = vec2<f32>(local_max.x, local_min.y);
    var c2 = local_max;
    var c3 = vec2<f32>(local_min.x, local_max.y);
    if (to_world_active) {
        c0 = affine_transform(c0, to_world);
        c1 = affine_transform(c1, to_world);
        c2 = affine_transform(c2, to_world);
        c3 = affine_transform(c3, to_world);
    }
    let emin = min(min(c0, c1), min(c2, c3));
    let emax = max(max(c0, c1), max(c2, c3));

    // Fast broad-phase AABB rejection.
    if (!rect_intersects_rect(rmin, rmax, emin, emax)) {
        return;
    }

    var matched = false;
    let hw_scale = select(1.0, affine_max_scale(to_world), to_world_active);

    if ((entity.kind_flags & ENTITY_FLAG_HAS_SEGMENTS) != 0u && entity_idx < params.query_counts.z) {
        let span = entity_spans[entity_idx];
        let seg_count = span.segment_count;
        let first_seg = span.first_segment;
        if (seg_count > 0u && first_seg < params.counts.w) {
            let limit = min(first_seg + seg_count, params.counts.w);
            if (mode == MARQUEE_MODE_WINDOW) {
                matched = true;
                for (var s = first_seg; s < limit; s = s + 1u) {
                    let seg = segments[s];
                    let hw_world = max(span.stroke_half_width, seg.half_width) * hw_scale;
                    if (!segment_matches_marquee(seg, hw_world, to_world_active, to_world, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, q0, q1, q2, q3, MARQUEE_MODE_WINDOW, shape)) {
                        matched = false;
                        break;
                    }
                }
            } else {
                for (var s = first_seg; s < limit; s = s + 1u) {
                    let seg = segments[s];
                    let hw_world = max(span.stroke_half_width, seg.half_width) * hw_scale;
                    if (segment_matches_marquee(seg, hw_world, to_world_active, to_world, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, q0, q1, q2, q3, MARQUEE_MODE_CROSSING, shape)) {
                        matched = true;
                        break;
                    }
                }
            }
        }
    } else {
        let kind = entity.kind_flags & ENTITY_KIND_MASK;
        if (mode == MARQUEE_MODE_WINDOW) {
            if (kind == ENTITY_KIND_ELLIPSE && (rotated_cam || to_world_active)) {
                let ec = (local_min + local_max) * 0.5;
                let er = (local_max - local_min) * 0.5;
                matched = true;
                for (var k = 0u; k < 16u; k = k + 1u) {
                    let ang = f32(k) * 0.3926990817;
                    let lp = ec + vec2<f32>(cos(ang) * er.x, sin(ang) * er.y);
                    let wp = select(lp, affine_transform(lp, to_world), to_world_active);
                    if (!point_inside_marquee_window(wp, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape)) {
                        matched = false;
                        break;
                    }
                }
            } else if (rotated_cam || to_world_active) {
                matched = point_inside_marquee_window(c0, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape) &&
                          point_inside_marquee_window(c1, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape) &&
                          point_inside_marquee_window(c2, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape) &&
                          point_inside_marquee_window(c3, rmin, rmax, rotated_cam, fwd_cam, qmin, qmax, shape);
            } else if (shape == MARQUEE_SHAPE_ELLIPSE) {
                matched = point_in_ellipse(emin, rmin, rmax) &&
                          point_in_ellipse(vec2<f32>(emax.x, emin.y), rmin, rmax) &&
                          point_in_ellipse(emax, rmin, rmax) &&
                          point_in_ellipse(vec2<f32>(emin.x, emax.y), rmin, rmax);
            } else {
                matched = rect_contains_rect(rmin, rmax, emin, emax);
            }
        } else {
            if (rotated_cam) {
                if (shape == MARQUEE_SHAPE_ELLIPSE) {
                    let qe0 = affine_transform(c0, fwd_cam);
                    let qe1 = affine_transform(c1, fwd_cam);
                    let qe2 = affine_transform(c2, fwd_cam);
                    let qe3 = affine_transform(c3, fwd_cam);
                    matched = quad_intersects_ellipse(qe0, qe1, qe2, qe3, qmin, qmax);
                } else if (kind == ENTITY_KIND_ELLIPSE && !to_world_active) {
                    matched = quad_intersects_ellipse(q0, q1, q2, q3, emin, emax);
                } else {
                    let qe0 = affine_transform(c0, fwd_cam);
                    let qe1 = affine_transform(c1, fwd_cam);
                    let qe2 = affine_transform(c2, fwd_cam);
                    let qe3 = affine_transform(c3, fwd_cam);
                    matched = quad_intersects_rect(qe0, qe1, qe2, qe3, qmin, qmax);
                }
            } else if (to_world_active) {
                if (shape == MARQUEE_SHAPE_ELLIPSE) {
                    matched = quad_intersects_ellipse(c0, c1, c2, c3, rmin, rmax);
                } else {
                    matched = quad_intersects_rect(c0, c1, c2, c3, rmin, rmax);
                }
            } else {
                if (shape == MARQUEE_SHAPE_ELLIPSE) {
                    matched = rect_intersects_ellipse(emin, emax, rmin, rmax);
                } else if (kind == ENTITY_KIND_ELLIPSE) {
                    matched = rect_intersects_ellipse(rmin, rmax, emin, emax);
                } else {
                    matched = true;
                }
            }
        }
    }

    if (!matched) {
        return;
    }

    let slot = atomicAdd(&marquee_output.total_matches, 1u);
    let max_cap = min(marquee_output.capacity, arrayLength(&marquee_output.results));
    if (slot < max_cap) {
        let center = (emin + emax) * 0.5;
        marquee_output.results[slot] = SpatialHitResult(
            1u,
            entity.entity_id,
            entity.owner_id,
            entity_idx,
            eff_z,
            0.0,
            center.x,
            center.y
        );
    } else {
        atomicAdd(&marquee_output.overflow_count, 1u);
    }
}

// ============================================================================
// 7. Parallel Nearest-Entity Radius Snap Query (CAD snap & port/wire snapping)
// ============================================================================
@compute @workgroup_size(64)
fn cs_query_radius_snap(@builtin(global_invocation_id) global_id: vec3<u32>) {
    let qid = global_id.x;
    if (qid >= params.query_counts.y) {
        return;
    }
    let q = radius_queries[qid];
    let world_pt = apply_camera_inverse(vec2<f32>(q.x, q.y), params.inv_camera_row0, params.inv_camera_row1);
    let world_radius = max(0.0, q.radius) * camera_scale_factor(params.inv_camera_row0, params.inv_camera_row1);

    var best = SpatialHitResult(0u, 0u, 0u, INVALID_INDEX, 0u, world_radius, 0.0, 0.0);
    let identity = affine_identity();

    if (params.grid_info.w != INVALID_INDEX) {
        best = traverse_bvh_radius(
            params.grid_info.w,
            world_pt,
            world_pt,
            world_radius,
            q.filter_mask,
            false,
            0u,
            false,
            identity,
            best
        );
    }

    let group_count = params.counts.z;
    for (var g = 0u; g < group_count; g = g + 1u) {
        let grp = group_instances[g];
        if ((grp.flags & GROUP_FLAG_ACTIVE) == 0u || (grp.flags & (GROUP_FLAG_HIDDEN | GROUP_FLAG_NON_PICKABLE)) != 0u) {
            continue;
        }
        let gd2 = point_to_aabb_dist_sq(world_pt, vec2<f32>(grp.world_min_x, grp.world_min_y), vec2<f32>(grp.world_max_x, grp.world_max_y));
        if (gd2 > best.distance * best.distance) {
            continue;
        }
        let inv_affine = Affine2D(grp.inv_m11, grp.inv_m12, grp.inv_m21, grp.inv_m22, grp.inv_m31, grp.inv_m32);
        if (abs(affine_determinant(inv_affine)) < 1e-12) {
            continue;
        }
        let fwd_affine = affine_invert(inv_affine);
        let local_pt = affine_transform(world_pt, inv_affine);
        let local_radius = best.distance * affine_max_scale(inv_affine);
        best = traverse_bvh_radius(
            grp.blas_root,
            local_pt,
            world_pt,
            local_radius,
            q.filter_mask,
            true,
            grp.z_order,
            true,
            fwd_affine,
            best
        );
    }

    if (best.hit == 0u) {
        best.distance = 3.402823e38;
    }
    radius_results[qid] = best;
}
