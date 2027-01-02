// Algorithm: Traverse the retained BVH, reject bounds, analytically test primitive/path geometry, and keep z-ordered hit records.
// Time complexity: Average O(log N + K*(S+R)), worst-case O(N*(S+R)), for N primitives, K candidates, S segments, and result capacity R.
// Space complexity: O(H+R) private/output storage, H capped at 64; optional staged execution adds O(M) GPU scratch for M index references.
// Rectangle edges share four independent vector lanes: constant private state,
// unchanged inclusive crossings/parallel tolerances, no extra dispatch or storage.
struct HitTestQuery {
    point: vec2<f32>,
    region_max: vec2<f32>,
    root_node_index: u32,
    primitive_count: u32,
    node_count: u32,
    primitive_index_count: u32,
    flags: u32,
    path_segment_count: u32,
};

struct HitTestNode {
    bounds_min: vec2<f32>,
    bounds_max: vec2<f32>,
    first_child: u32,
    child_count: u32,
    first_primitive: u32,
    primitive_count: u32,
};

struct HitTestPrimitive {
    bounds_min: vec2<f32>,
    bounds_max: vec2<f32>,
    data0: vec4<f32>,
    data1: vec4<f32>,
    data2: vec4<f32>,
    inverse_transform0: vec4<f32>,
    inverse_transform1: vec4<f32>,
    kind: u32,
    flags: u32,
    id: i32,
    z_index: f32,
    clip_start_segment: u32,
    clip_segment_count: u32,
    clip_fill_rule: u32,
    clip_flags: u32,
};

struct PathSegment {
    p0: vec2<f32>,
    p1: vec2<f32>,
    p2: vec2<f32>,
    p3: vec2<f32>,
    segment_type: u32,
    pad0: u32,
    pad1: u32,
    pad2: u32,
};

struct HitTestResult {
    hit: u32,
    id: i32,
    primitive_index: u32,
    z_index: f32,
    candidate_count: u32,
    nodes_visited: u32,
    precise_tests: u32,
    intersection_detail: u32,
};

@group(0) @binding(0) var<storage, read> query: HitTestQuery;
@group(0) @binding(1) var<storage, read> nodes: array<HitTestNode>;
@group(0) @binding(2) var<storage, read> primitive_indices: array<u32>;
@group(0) @binding(3) var<storage, read> primitives: array<HitTestPrimitive>;
@group(0) @binding(4) var<storage, read_write> results: array<HitTestResult>;
@group(0) @binding(5) var<storage, read> path_segments: array<PathSegment>;

// Internal staged execution only. Original entry points do not access binding 7.
// The host must retain capacity for every visited primitive-index reference.
// Header includes an indirect dispatch at byte 16; records preserve BVH order.
struct HitTestCandidates {
    count: u32,
    overflow: u32,
    pad0: u32,
    pad1: u32,
    dispatch_x: u32,
    dispatch_y: u32,
    dispatch_z: u32,
    pad2: u32,
    records: array<vec2<u32>>,
};
@group(0) @binding(7) var<storage, read_write> candidates: HitTestCandidates;

const FLAG_VISIBLE: u32 = 1u;
const FLAG_HIT_TEST_VISIBLE: u32 = 2u;
const FLAG_POINT_ONLY: u32 = 4u;
const FLAG_REGION_ONLY: u32 = 8u;
const KIND_BOUNDS: u32 = 0u;
const KIND_RECT_FILL: u32 = 1u;
const KIND_RECT_STROKE: u32 = 2u;
const KIND_ELLIPSE_FILL: u32 = 3u;
const KIND_ELLIPSE_STROKE: u32 = 4u;
const KIND_LINE_STROKE: u32 = 5u;
const KIND_PATH_FILL: u32 = 6u;
const KIND_PATH_STROKE: u32 = 7u;
const FILL_RULE_EVEN_ODD: u32 = 0u;
const CAP_FLAT: u32 = 0u;
const CAP_SQUARE: u32 = 1u;
const CAP_ROUND: u32 = 2u;
const CAP_TRIANGLE: u32 = 3u;
const SEGMENT_LINE: u32 = 0u;
const SEGMENT_QUADRATIC: u32 = 1u;
const SEGMENT_CUBIC: u32 = 2u;
const SEGMENT_ARC: u32 = 3u;
const SEGMENT_RATIONAL_QUADRATIC: u32 = 4u;
const SEGMENT_RATIONAL_CUBIC: u32 = 5u;
const PATH_QUADRATIC_STEPS: u32 = 16u;
const PATH_CUBIC_STEPS: u32 = 24u;
const PATH_ARC_STEPS: u32 = 24u;
const QUERY_MODE_BOUNDS: u32 = 2147483648u;
const QUERY_MODE_ELLIPSE_REGION: u32 = 1073741824u;
const QUERY_MODE_WINDOW_CONTAINMENT: u32 = 536870912u;
const QUERY_RESULT_CAPACITY_MASK: u32 = 65535u;
const INTERSECTION_DETAIL_NOT_CALCULATED: u32 = 0u;
const INTERSECTION_DETAIL_EMPTY: u32 = 1u;
const INTERSECTION_DETAIL_FULLY_INSIDE: u32 = 2u;
const INTERSECTION_DETAIL_FULLY_CONTAINS: u32 = 3u;
const INTERSECTION_DETAIL_INTERSECTS: u32 = 4u;

fn finite2(value: vec2<f32>) -> bool {
    return all(abs(value) < vec2<f32>(3.402823e38, 3.402823e38));
}

fn contains_bounds(point: vec2<f32>, min_value: vec2<f32>, max_value: vec2<f32>) -> bool {
    return point.x >= min_value.x && point.x <= max_value.x && point.y >= min_value.y && point.y <= max_value.y;
}

fn intersects_bounds(a_min: vec2<f32>, a_max: vec2<f32>, b_min: vec2<f32>, b_max: vec2<f32>) -> bool {
    return a_max.x >= b_min.x && a_min.x <= b_max.x && a_max.y >= b_min.y && a_min.y <= b_max.y;
}

fn contains_rect_bounds(outer_min: vec2<f32>, outer_max: vec2<f32>, inner_min: vec2<f32>, inner_max: vec2<f32>) -> bool {
    return inner_min.x >= outer_min.x && inner_max.x <= outer_max.x && inner_min.y >= outer_min.y && inner_max.y <= outer_max.y;
}

fn query_uses_bounds() -> bool {
    return (query.flags & QUERY_MODE_BOUNDS) != 0u;
}

fn query_uses_ellipse_region() -> bool {
    return (query.flags & QUERY_MODE_ELLIPSE_REGION) != 0u;
}

fn query_requires_window_containment() -> bool {
    return (query.flags & QUERY_MODE_WINDOW_CONTAINMENT) != 0u;
}

fn query_result_capacity() -> u32 {
    return query.flags & QUERY_RESULT_CAPACITY_MASK;
}

fn effective_result_capacity() -> u32 {
    let requested = query_result_capacity();
    let buffer_len = arrayLength(&results);
    if (requested == 0u || buffer_len <= 1u) {
        return 0u;
    }
    return min(requested, buffer_len - 1u);
}

fn detail_admitted(detail: u32, region_query: bool, force_window: bool) -> bool {
    if (region_query && (force_window || query_requires_window_containment())) {
        return detail == INTERSECTION_DETAIL_FULLY_INSIDE;
    }
    return detail != INTERSECTION_DETAIL_EMPTY;
}

fn query_region_min() -> vec2<f32> {
    return min(query.point, query.region_max);
}

fn query_region_max() -> vec2<f32> {
    return max(query.point, query.region_max);
}

fn query_intersects_bounds(min_value: vec2<f32>, max_value: vec2<f32>) -> bool {
    if (query_uses_ellipse_region()) {
        return rect_intersects_ellipse(min_value, max_value, query_region_min(), query_region_max());
    }

    if (query_uses_bounds()) {
        return intersects_bounds(query_region_min(), query_region_max(), min_value, max_value);
    }

    return contains_bounds(query.point, min_value, max_value);
}

fn transform_to_local(point: vec2<f32>, primitive: HitTestPrimitive) -> vec2<f32> {
    return vec2<f32>(
        point.x * primitive.inverse_transform0.x + point.y * primitive.inverse_transform0.y + primitive.inverse_transform0.z,
        point.x * primitive.inverse_transform1.x + point.y * primitive.inverse_transform1.y + primitive.inverse_transform1.z);
}

fn transform_bounds_to_local_min(region_min: vec2<f32>, region_max: vec2<f32>, primitive: HitTestPrimitive) -> vec2<f32> {
    let p0 = transform_to_local(region_min, primitive);
    let p1 = transform_to_local(vec2<f32>(region_max.x, region_min.y), primitive);
    let p2 = transform_to_local(region_max, primitive);
    let p3 = transform_to_local(vec2<f32>(region_min.x, region_max.y), primitive);
    return min(min(p0, p1), min(p2, p3));
}

fn transform_bounds_to_local_max(region_min: vec2<f32>, region_max: vec2<f32>, primitive: HitTestPrimitive) -> vec2<f32> {
    let p0 = transform_to_local(region_min, primitive);
    let p1 = transform_to_local(vec2<f32>(region_max.x, region_min.y), primitive);
    let p2 = transform_to_local(region_max, primitive);
    let p3 = transform_to_local(vec2<f32>(region_min.x, region_max.y), primitive);
    return max(max(p0, p1), max(p2, p3));
}

fn contains_rounded_rect(point: vec2<f32>, min_value: vec2<f32>, max_value: vec2<f32>, radius: vec2<f32>) -> bool {
    if (!contains_bounds(point, min_value, max_value)) {
        return false;
    }

    let size = max_value - min_value;
    let rx = min(abs(radius.x), size.x * 0.5);
    let ry = min(abs(radius.y), size.y * 0.5);
    if (rx <= 0.0 || ry <= 0.0) {
        return true;
    }

    let left = min_value.x + rx;
    let right = max_value.x - rx;
    let top = min_value.y + ry;
    let bottom = max_value.y - ry;
    if ((point.x >= left && point.x <= right) || (point.y >= top && point.y <= bottom)) {
        return true;
    }

    let center = vec2<f32>(select(right, left, point.x < left), select(bottom, top, point.y < top));
    let normalized = (point - center) / vec2<f32>(rx, ry);
    return dot(normalized, normalized) <= 1.0;
}

fn rect_intersects_rounded_rect(rect_min: vec2<f32>, rect_max: vec2<f32>, min_value: vec2<f32>, max_value: vec2<f32>, radius: vec2<f32>) -> bool {
    if (!intersects_bounds(rect_min, rect_max, min_value, max_value)) {
        return false;
    }

    let size = max_value - min_value;
    let rx = min(abs(radius.x), size.x * 0.5);
    let ry = min(abs(radius.y), size.y * 0.5);
    if (rx <= 0.0 || ry <= 0.0) {
        return true;
    }

    if (intersects_bounds(rect_min, rect_max, vec2<f32>(min_value.x + rx, min_value.y), vec2<f32>(max_value.x - rx, max_value.y)) ||
        intersects_bounds(rect_min, rect_max, vec2<f32>(min_value.x, min_value.y + ry), vec2<f32>(max_value.x, max_value.y - ry))) {
        return true;
    }

    let corner_radius = vec2<f32>(rx, ry);
    return rect_intersects_ellipse(rect_min, rect_max, min_value, min_value + corner_radius * 2.0) ||
        rect_intersects_ellipse(rect_min, rect_max, vec2<f32>(max_value.x - 2.0 * rx, min_value.y), vec2<f32>(max_value.x, min_value.y + 2.0 * ry)) ||
        rect_intersects_ellipse(rect_min, rect_max, vec2<f32>(max_value.x - 2.0 * rx, max_value.y - 2.0 * ry), max_value) ||
        rect_intersects_ellipse(rect_min, rect_max, vec2<f32>(min_value.x, max_value.y - 2.0 * ry), vec2<f32>(min_value.x + 2.0 * rx, max_value.y));
}

fn rounded_rect_contains_rect(rect_min: vec2<f32>, rect_max: vec2<f32>, min_value: vec2<f32>, max_value: vec2<f32>, radius: vec2<f32>) -> bool {
    return contains_rounded_rect(rect_min, min_value, max_value, radius) &&
        contains_rounded_rect(vec2<f32>(rect_max.x, rect_min.y), min_value, max_value, radius) &&
        contains_rounded_rect(rect_max, min_value, max_value, radius) &&
        contains_rounded_rect(vec2<f32>(rect_min.x, rect_max.y), min_value, max_value, radius);
}

fn rect_intersects_rect_stroke(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let stroke = abs(primitive.data1.z);
    if (stroke <= 0.0) {
        return false;
    }

    let tolerance = max(0.0, primitive.data1.w);
    let half_stroke = stroke * 0.5 + tolerance;
    let original_min = primitive.data0.xy;
    let original_max = primitive.data0.zw;
    let outer_min = original_min - vec2<f32>(half_stroke, half_stroke);
    let outer_max = original_max + vec2<f32>(half_stroke, half_stroke);
    let outer_radius = abs(primitive.data1.xy) + vec2<f32>(half_stroke, half_stroke);
    if (!rect_intersects_rounded_rect(rect_min, rect_max, outer_min, outer_max, outer_radius)) {
        return false;
    }

    let inner_min = original_min + vec2<f32>(half_stroke, half_stroke);
    let inner_max = original_max - vec2<f32>(half_stroke, half_stroke);
    if (inner_max.x <= inner_min.x || inner_max.y <= inner_min.y) {
        return true;
    }

    let inner_radius = max(vec2<f32>(0.0, 0.0), abs(primitive.data1.xy) - vec2<f32>(half_stroke, half_stroke));
    return !rounded_rect_contains_rect(rect_min, rect_max, inner_min, inner_max, inner_radius);
}

fn rect_contains_ellipse_region(rect_min: vec2<f32>, rect_max: vec2<f32>, query_center: vec2<f32>, query_inverse_radii: vec2<f32>) -> bool {
    if (rect_max.x < rect_min.x || rect_max.y < rect_min.y) {
        return false;
    }

    let query_radii = ellipse_radii_from_inverse(query_inverse_radii);
    if (query_radii.x <= 0.0 || query_radii.y <= 0.0) {
        return false;
    }

    let query_min = query_center - query_radii;
    let query_max = query_center + query_radii;
    return contains_rect_bounds(rect_min, rect_max, query_min, query_max);
}

fn rounded_rect_intersects_ellipse_region(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, min_value: vec2<f32>, max_value: vec2<f32>, radius: vec2<f32>) -> bool {
    let query_radii = ellipse_radii_from_inverse(query_inverse_radii);
    if (query_radii.x <= 0.0 || query_radii.y <= 0.0) {
        return false;
    }

    let query_min = query_center - query_radii;
    let query_max = query_center + query_radii;
    if (!intersects_bounds(query_min, query_max, min_value, max_value)) {
        return false;
    }

    let size = max_value - min_value;
    let rx = min(abs(radius.x), size.x * 0.5);
    let ry = min(abs(radius.y), size.y * 0.5);
    if (rx <= 0.0 || ry <= 0.0) {
        return rect_intersects_ellipse_from_inverse_radii(min_value, max_value, query_center, query_inverse_radii);
    }

    if (rect_intersects_ellipse_from_inverse_radii(
            vec2<f32>(min_value.x + rx, min_value.y),
            vec2<f32>(max_value.x - rx, max_value.y),
            query_center,
            query_inverse_radii) ||
        rect_intersects_ellipse_from_inverse_radii(
            vec2<f32>(min_value.x, min_value.y + ry),
            vec2<f32>(max_value.x, max_value.y - ry),
            query_center,
            query_inverse_radii)) {
        return true;
    }

    let corner_inverse_radii = vec2<f32>(1.0 / rx, 1.0 / ry);
    return ellipses_may_intersect(query_center, query_inverse_radii, vec2<f32>(min_value.x + rx, min_value.y + ry), corner_inverse_radii) ||
        ellipses_may_intersect(query_center, query_inverse_radii, vec2<f32>(max_value.x - rx, min_value.y + ry), corner_inverse_radii) ||
        ellipses_may_intersect(query_center, query_inverse_radii, vec2<f32>(max_value.x - rx, max_value.y - ry), corner_inverse_radii) ||
        ellipses_may_intersect(query_center, query_inverse_radii, vec2<f32>(min_value.x + rx, max_value.y - ry), corner_inverse_radii);
}

fn rounded_rect_contains_ellipse_region(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, min_value: vec2<f32>, max_value: vec2<f32>, radius: vec2<f32>) -> bool {
    if (!rect_contains_ellipse_region(min_value, max_value, query_center, query_inverse_radii)) {
        return false;
    }

    let size = max_value - min_value;
    let rx = min(abs(radius.x), size.x * 0.5);
    let ry = min(abs(radius.y), size.y * 0.5);
    if (rx <= 0.0 || ry <= 0.0) {
        return true;
    }

    return rect_contains_ellipse_region(
            vec2<f32>(min_value.x + rx, min_value.y),
            vec2<f32>(max_value.x - rx, max_value.y),
            query_center,
            query_inverse_radii) ||
        rect_contains_ellipse_region(
            vec2<f32>(min_value.x, min_value.y + ry),
            vec2<f32>(max_value.x, max_value.y - ry),
            query_center,
            query_inverse_radii);
}

fn rect_stroke_intersects_ellipse_region(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let stroke = abs(primitive.data1.z);
    if (stroke <= 0.0) {
        return false;
    }

    let tolerance = max(0.0, primitive.data1.w);
    let half_stroke = stroke * 0.5 + tolerance;
    let original_min = primitive.data0.xy;
    let original_max = primitive.data0.zw;
    let outer_min = original_min - vec2<f32>(half_stroke, half_stroke);
    let outer_max = original_max + vec2<f32>(half_stroke, half_stroke);
    let outer_radius = abs(primitive.data1.xy) + vec2<f32>(half_stroke, half_stroke);
    if (!rounded_rect_intersects_ellipse_region(query_center, query_inverse_radii, outer_min, outer_max, outer_radius)) {
        return false;
    }

    let inner_min = original_min + vec2<f32>(half_stroke, half_stroke);
    let inner_max = original_max - vec2<f32>(half_stroke, half_stroke);
    if (inner_max.x <= inner_min.x || inner_max.y <= inner_min.y) {
        return true;
    }

    let inner_radius = max(vec2<f32>(0.0, 0.0), abs(primitive.data1.xy) - vec2<f32>(half_stroke, half_stroke));
    return !rounded_rect_contains_ellipse_region(query_center, query_inverse_radii, inner_min, inner_max, inner_radius);
}

fn contains_rect_stroke(point: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let stroke = abs(primitive.data1.z);
    if (stroke <= 0.0) {
        return false;
    }

    let tolerance = max(0.0, primitive.data1.w);
    let half_stroke = stroke * 0.5 + tolerance;
    let original_min = primitive.data0.xy;
    let original_max = primitive.data0.zw;
    let outer_min = original_min - vec2<f32>(half_stroke, half_stroke);
    let outer_max = original_max + vec2<f32>(half_stroke, half_stroke);
    let outer_radius = abs(primitive.data1.xy) + vec2<f32>(half_stroke, half_stroke);
    if (!contains_rounded_rect(point, outer_min, outer_max, outer_radius)) {
        return false;
    }

    let inner_min = original_min + vec2<f32>(half_stroke, half_stroke);
    let inner_max = original_max - vec2<f32>(half_stroke, half_stroke);
    if (inner_max.x <= inner_min.x || inner_max.y <= inner_min.y) {
        return true;
    }

    let inner_radius = max(vec2<f32>(0.0, 0.0), abs(primitive.data1.xy) - vec2<f32>(half_stroke, half_stroke));
    return !contains_rounded_rect(point, inner_min, inner_max, inner_radius);
}

fn contains_ellipse(point: vec2<f32>, min_value: vec2<f32>, max_value: vec2<f32>) -> bool {
    if (!contains_bounds(point, min_value, max_value)) {
        return false;
    }

    let radii = (max_value - min_value) * 0.5;
    if (radii.x <= 0.0 || radii.y <= 0.0) {
        return false;
    }

    let center = (min_value + max_value) * 0.5;
    let normalized = (point - center) / radii;
    return dot(normalized, normalized) <= 1.0;
}

fn contains_ellipse_from_inverse_radii(point: vec2<f32>, center: vec2<f32>, inverse_radii: vec2<f32>) -> bool {
    if (inverse_radii.x <= 0.0 || inverse_radii.y <= 0.0) {
        return false;
    }

    let normalized = (point - center) * inverse_radii;
    return dot(normalized, normalized) <= 1.0;
}

fn contains_cached_ellipse(point: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    return contains_bounds(point, primitive.data0.xy, primitive.data0.zw) &&
        contains_ellipse_from_inverse_radii(point, primitive.data2.xy, primitive.data2.zw);
}

fn rect_intersects_ellipse(rect_min: vec2<f32>, rect_max: vec2<f32>, ellipse_min: vec2<f32>, ellipse_max: vec2<f32>) -> bool {
    let radii = (ellipse_max - ellipse_min) * 0.5;
    if (radii.x <= 0.0 || radii.y <= 0.0) {
        return false;
    }

    let center = (ellipse_min + ellipse_max) * 0.5;
    let closest = clamp(center, rect_min, rect_max);
    let normalized = (closest - center) / radii;
    return dot(normalized, normalized) <= 1.0;
}

fn rect_intersects_ellipse_from_inverse_radii(rect_min: vec2<f32>, rect_max: vec2<f32>, center: vec2<f32>, inverse_radii: vec2<f32>) -> bool {
    if (inverse_radii.x <= 0.0 || inverse_radii.y <= 0.0) {
        return false;
    }

    let closest = clamp(center, rect_min, rect_max);
    let normalized = (closest - center) * inverse_radii;
    return dot(normalized, normalized) <= 1.0;
}

fn rect_intersects_cached_ellipse(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    return rect_intersects_ellipse_from_inverse_radii(rect_min, rect_max, primitive.data2.xy, primitive.data2.zw);
}

fn ellipse_contains_rect(rect_min: vec2<f32>, rect_max: vec2<f32>, ellipse_min: vec2<f32>, ellipse_max: vec2<f32>) -> bool {
    return contains_ellipse(rect_min, ellipse_min, ellipse_max) &&
        contains_ellipse(vec2<f32>(rect_max.x, rect_min.y), ellipse_min, ellipse_max) &&
        contains_ellipse(rect_max, ellipse_min, ellipse_max) &&
        contains_ellipse(vec2<f32>(rect_min.x, rect_max.y), ellipse_min, ellipse_max);
}

fn ellipse_contains_rect_from_inverse_radii(rect_min: vec2<f32>, rect_max: vec2<f32>, center: vec2<f32>, inverse_radii: vec2<f32>) -> bool {
    return contains_ellipse_from_inverse_radii(rect_min, center, inverse_radii) &&
        contains_ellipse_from_inverse_radii(vec2<f32>(rect_max.x, rect_min.y), center, inverse_radii) &&
        contains_ellipse_from_inverse_radii(rect_max, center, inverse_radii) &&
        contains_ellipse_from_inverse_radii(vec2<f32>(rect_min.x, rect_max.y), center, inverse_radii);
}

fn cached_ellipse_contains_rect(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    return ellipse_contains_rect_from_inverse_radii(rect_min, rect_max, primitive.data2.xy, primitive.data2.zw);
}

fn ellipse_inverse_radii_from_bounds(min_value: vec2<f32>, max_value: vec2<f32>) -> vec2<f32> {
    let radii = (max_value - min_value) * 0.5;
    if (radii.x <= 0.0 || radii.y <= 0.0) {
        return vec2<f32>(0.0, 0.0);
    }

    return vec2<f32>(1.0 / radii.x, 1.0 / radii.y);
}

fn ellipse_radii_from_inverse(inverse_radii: vec2<f32>) -> vec2<f32> {
    if (inverse_radii.x <= 0.0 || inverse_radii.y <= 0.0) {
        return vec2<f32>(0.0, 0.0);
    }

    return vec2<f32>(1.0 / inverse_radii.x, 1.0 / inverse_radii.y);
}

fn ellipse_centers_close(a: vec2<f32>, b: vec2<f32>) -> bool {
    return abs(a.x - b.x) <= 0.00001 && abs(a.y - b.y) <= 0.00001;
}

fn ellipses_may_intersect(a_center: vec2<f32>, a_inverse_radii: vec2<f32>, b_center: vec2<f32>, b_inverse_radii: vec2<f32>) -> bool {
    let a_radii = ellipse_radii_from_inverse(a_inverse_radii);
    let b_radii = ellipse_radii_from_inverse(b_inverse_radii);
    if (a_radii.x <= 0.0 || a_radii.y <= 0.0 || b_radii.x <= 0.0 || b_radii.y <= 0.0) {
        return false;
    }

    let radii_sum = a_radii + b_radii;
    let normalized = (b_center - a_center) / radii_sum;
    return dot(normalized, normalized) <= 1.0;
}

fn ellipse_contains_ellipse_same_center(container_center: vec2<f32>, container_inverse_radii: vec2<f32>, contained_center: vec2<f32>, contained_inverse_radii: vec2<f32>) -> bool {
    if (!ellipse_centers_close(container_center, contained_center)) {
        return false;
    }

    let container_radii = ellipse_radii_from_inverse(container_inverse_radii);
    let contained_radii = ellipse_radii_from_inverse(contained_inverse_radii);
    if (container_radii.x <= 0.0 || container_radii.y <= 0.0 || contained_radii.x <= 0.0 || contained_radii.y <= 0.0) {
        return false;
    }

    return contained_radii.x <= container_radii.x + 0.00001 &&
        contained_radii.y <= container_radii.y + 0.00001;
}

fn ellipse_stroke_intersects_ellipse_region(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let stroke = abs(primitive.data1.x);
    if (stroke <= 0.0) {
        return false;
    }

    let tolerance = max(0.0, primitive.data1.y);
    let half_stroke = stroke * 0.5 + tolerance;
    let primitive_center = primitive.data2.xy;
    let primitive_radii = ellipse_radii_from_inverse(primitive.data2.zw);
    if (primitive_radii.x <= 0.0 || primitive_radii.y <= 0.0) {
        return false;
    }

    let outer_inverse_radii = vec2<f32>(1.0, 1.0) / (primitive_radii + vec2<f32>(half_stroke, half_stroke));
    if (!ellipses_may_intersect(query_center, query_inverse_radii, primitive_center, outer_inverse_radii)) {
        return false;
    }

    let inner_radii = primitive_radii - vec2<f32>(half_stroke, half_stroke);
    if (inner_radii.x <= 0.0 || inner_radii.y <= 0.0) {
        return true;
    }

    let inner_inverse_radii = vec2<f32>(1.0, 1.0) / inner_radii;
    return !ellipse_contains_ellipse_same_center(primitive_center, inner_inverse_radii, query_center, query_inverse_radii);
}

fn rect_intersects_ellipse_stroke(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let stroke = abs(primitive.data1.x);
    if (stroke <= 0.0) {
        return false;
    }

    let tolerance = max(0.0, primitive.data1.y);
    let half_stroke = stroke * 0.5 + tolerance;
    let center = primitive.data2.xy;
    let inverse_radii = primitive.data2.zw;
    if (inverse_radii.x <= 0.0 || inverse_radii.y <= 0.0) {
        return false;
    }

    let radii = vec2<f32>(1.0 / inverse_radii.x, 1.0 / inverse_radii.y);
    let outer_inverse_radii = vec2<f32>(1.0, 1.0) / (radii + vec2<f32>(half_stroke, half_stroke));
    if (!rect_intersects_ellipse_from_inverse_radii(rect_min, rect_max, center, outer_inverse_radii)) {
        return false;
    }

    let inner_radii = radii - vec2<f32>(half_stroke, half_stroke);
    if (inner_radii.x <= 0.0 || inner_radii.y <= 0.0) {
        return true;
    }

    let inner_inverse_radii = vec2<f32>(1.0, 1.0) / inner_radii;
    return !ellipse_contains_rect_from_inverse_radii(rect_min, rect_max, center, inner_inverse_radii);
}

fn contains_ellipse_stroke(point: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let stroke = abs(primitive.data1.x);
    if (stroke <= 0.0) {
        return false;
    }

    let tolerance = max(0.0, primitive.data1.y);
    let half_stroke = stroke * 0.5 + tolerance;
    let center = primitive.data2.xy;
    let inverse_radii = primitive.data2.zw;
    if (inverse_radii.x <= 0.0 || inverse_radii.y <= 0.0) {
        return false;
    }

    let radii = vec2<f32>(1.0 / inverse_radii.x, 1.0 / inverse_radii.y);
    let outer_inverse_radii = vec2<f32>(1.0, 1.0) / (radii + vec2<f32>(half_stroke, half_stroke));
    if (!contains_ellipse_from_inverse_radii(point, center, outer_inverse_radii)) {
        return false;
    }

    let inner_radii = radii - vec2<f32>(half_stroke, half_stroke);
    if (inner_radii.x <= 0.0 || inner_radii.y <= 0.0) {
        return true;
    }

    let inner_inverse_radii = vec2<f32>(1.0, 1.0) / inner_radii;
    return !contains_ellipse_from_inverse_radii(point, center, inner_inverse_radii);
}

fn cross2(a: vec2<f32>, b: vec2<f32>) -> f32 {
    return a.x * b.y - a.y * b.x;
}

// Four independent points share triangle edges, retaining the scalar sign test
// (including its boundary and degenerate-triangle behavior) without four copies.
fn points_in_triangle4(px: vec4<f32>, py: vec4<f32>, a: vec2<f32>, b: vec2<f32>, c: vec2<f32>) -> vec4<bool> {
    let ab = b - a;
    let bc = c - b;
    let ca = a - c;
    let d0 = ab.x * (py - vec4<f32>(a.y)) - ab.y * (px - vec4<f32>(a.x));
    let d1 = bc.x * (py - vec4<f32>(b.y)) - bc.y * (px - vec4<f32>(b.x));
    let d2 = ca.x * (py - vec4<f32>(c.y)) - ca.y * (px - vec4<f32>(c.x));
    let zero = vec4<f32>(0.0);
    let has_neg = (d0 < zero) | (d1 < zero) | (d2 < zero);
    let has_pos = (d0 > zero) | (d1 > zero) | (d2 > zero);
    return !(has_neg & has_pos);
}

fn point_in_triangle(point: vec2<f32>, a: vec2<f32>, b: vec2<f32>, c: vec2<f32>) -> bool {
    return points_in_triangle4(vec4<f32>(point.x), vec4<f32>(point.y), a, b, c).x;
}

fn contains_triangle_cap(point: vec2<f32>, base_center: vec2<f32>, outward: vec2<f32>, half_stroke: f32) -> bool {
    let normal = vec2<f32>(-outward.y, outward.x);
    let a = base_center - normal * half_stroke;
    let b = base_center + normal * half_stroke;
    let c = base_center + outward * half_stroke;
    return point_in_triangle(point, a, b, c);
}

fn contains_line_cap(point: vec2<f32>, center: vec2<f32>, direction: vec2<f32>, signed_distance: f32, along: f32, half_stroke: f32, cap: u32, is_start: bool) -> bool {
    if (cap == CAP_SQUARE) {
        return abs(signed_distance) <= half_stroke && abs(along) <= half_stroke;
    }

    if (cap == CAP_ROUND) {
        let delta = point - center;
        return dot(delta, delta) <= half_stroke * half_stroke;
    }

    if (cap == CAP_TRIANGLE) {
        let outward = select(direction, -direction, is_start);
        return contains_triangle_cap(point, center, outward, half_stroke);
    }

    return false;
}

fn contains_line_stroke(point: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start = primitive.data0.xy;
    let end = primitive.data0.zw;
    let stroke = abs(primitive.data1.x);
    if (stroke <= 0.0) {
        return false;
    }

    let tolerance = max(0.0, primitive.data1.y);
    let half_stroke = stroke * 0.5 + tolerance;
    let direction = primitive.data2.xy;
    let segment_length = primitive.data2.z;
    let start_cap = u32(primitive.data1.z);
    let end_cap = u32(primitive.data1.w);
    if (segment_length <= 0.0001) {
        if (start_cap == CAP_FLAT && end_cap == CAP_FLAT) {
            return false;
        }

        let delta = point - start;
        return dot(delta, delta) <= half_stroke * half_stroke;
    }

    let offset = point - start;
    let along = dot(offset, direction);
    let signed_distance = cross2(offset, direction);
    if (along >= 0.0 && along <= segment_length && abs(signed_distance) <= half_stroke) {
        return true;
    }

    if (along < 0.0) {
        return contains_line_cap(point, start, direction, signed_distance, along, half_stroke, start_cap, true);
    }

    return contains_line_cap(point, end, direction, signed_distance, along - segment_length, half_stroke, end_cap, false);
}

fn distance_squared_to_segment(point: vec2<f32>, start: vec2<f32>, end: vec2<f32>) -> f32 {
    let segment = end - start;
    let length_squared = dot(segment, segment);
    if (length_squared <= 0.00000001) {
        let delta = point - start;
        return dot(delta, delta);
    }

    let t = clamp(dot(point - start, segment) / length_squared, 0.0, 1.0);
    let projection = start + segment * t;
    let delta = point - projection;
    return dot(delta, delta);
}

fn segment_intersects_ellipse_region(start: vec2<f32>, end: vec2<f32>, query_center: vec2<f32>, query_inverse_radii: vec2<f32>) -> bool {
    if (query_inverse_radii.x <= 0.0 || query_inverse_radii.y <= 0.0) {
        return false;
    }

    let normalized_start = (start - query_center) * query_inverse_radii;
    let normalized_end = (end - query_center) * query_inverse_radii;
    return distance_squared_to_segment(vec2<f32>(0.0, 0.0), normalized_start, normalized_end) <= 1.0;
}

fn stroked_segment_intersects_ellipse_region(start: vec2<f32>, end: vec2<f32>, half_stroke: f32, query_center: vec2<f32>, query_inverse_radii: vec2<f32>) -> bool {
    if (half_stroke <= 0.0 || query_inverse_radii.x <= 0.0 || query_inverse_radii.y <= 0.0) {
        return false;
    }

    let normalized_start = (start - query_center) * query_inverse_radii;
    let normalized_end = (end - query_center) * query_inverse_radii;
    let normalized_stroke_radius = half_stroke * max(query_inverse_radii.x, query_inverse_radii.y);
    let hit_radius = 1.0 + normalized_stroke_radius;
    return distance_squared_to_segment(vec2<f32>(0.0, 0.0), normalized_start, normalized_end) <= hit_radius * hit_radius;
}

fn quad_intersects_ellipse_region(
    a: vec2<f32>,
    b: vec2<f32>,
    c: vec2<f32>,
    d: vec2<f32>,
    query_center: vec2<f32>,
    query_inverse_radii: vec2<f32>) -> bool {
    if (contains_ellipse_from_inverse_radii(a, query_center, query_inverse_radii) ||
        contains_ellipse_from_inverse_radii(b, query_center, query_inverse_radii) ||
        contains_ellipse_from_inverse_radii(c, query_center, query_inverse_radii) ||
        contains_ellipse_from_inverse_radii(d, query_center, query_inverse_radii) ||
        point_in_quad(query_center, a, b, c, d)) {
        return true;
    }

    return segment_intersects_ellipse_region(a, b, query_center, query_inverse_radii) ||
        segment_intersects_ellipse_region(b, c, query_center, query_inverse_radii) ||
        segment_intersects_ellipse_region(c, d, query_center, query_inverse_radii) ||
        segment_intersects_ellipse_region(d, a, query_center, query_inverse_radii);
}

fn triangle_cap_intersects_ellipse_region(
    center: vec2<f32>,
    direction: vec2<f32>,
    half_stroke: f32,
    query_center: vec2<f32>,
    query_inverse_radii: vec2<f32>) -> bool {
    let normal = vec2<f32>(-direction.y, direction.x);
    let a = center - normal * half_stroke;
    let b = center + normal * half_stroke;
    let c = center + direction * half_stroke;
    if (contains_ellipse_from_inverse_radii(a, query_center, query_inverse_radii) ||
        contains_ellipse_from_inverse_radii(b, query_center, query_inverse_radii) ||
        contains_ellipse_from_inverse_radii(c, query_center, query_inverse_radii) ||
        point_in_triangle(query_center, a, b, c)) {
        return true;
    }

    return segment_intersects_ellipse_region(a, b, query_center, query_inverse_radii) ||
        segment_intersects_ellipse_region(b, c, query_center, query_inverse_radii) ||
        segment_intersects_ellipse_region(c, a, query_center, query_inverse_radii);
}

fn capped_line_stroke_intersects_ellipse_region(
    start: vec2<f32>,
    end: vec2<f32>,
    half_stroke: f32,
    start_cap: u32,
    end_cap: u32,
    query_center: vec2<f32>,
    query_inverse_radii: vec2<f32>) -> bool {
    if (half_stroke <= 0.0 || query_inverse_radii.x <= 0.0 || query_inverse_radii.y <= 0.0) {
        return false;
    }

    let delta = end - start;
    let segment_length = length(delta);
    if (segment_length <= 0.0001) {
        if (start_cap == CAP_FLAT && end_cap == CAP_FLAT) {
            return false;
        }

        let cap_inverse_radii = vec2<f32>(1.0 / half_stroke, 1.0 / half_stroke);
        return ellipses_may_intersect(
            query_center,
            query_inverse_radii,
            start,
            cap_inverse_radii);
    }

    let direction = delta / segment_length;
    let normal = vec2<f32>(-direction.y, direction.x);
    let start_extension = select(0.0, half_stroke, start_cap == CAP_SQUARE);
    let end_extension = select(0.0, half_stroke, end_cap == CAP_SQUARE);
    let body_start = start - direction * start_extension;
    let body_end = end + direction * end_extension;
    let a = body_start + normal * half_stroke;
    let b = body_end + normal * half_stroke;
    let c = body_end - normal * half_stroke;
    let d = body_start - normal * half_stroke;
    if (quad_intersects_ellipse_region(
            a,
            b,
            c,
            d,
            query_center,
            query_inverse_radii)) {
        return true;
    }

    let cap_inverse_radii = vec2<f32>(1.0 / half_stroke, 1.0 / half_stroke);
    if (start_cap == CAP_ROUND &&
        ellipses_may_intersect(query_center, query_inverse_radii, start, cap_inverse_radii)) {
        return true;
    }

    if (end_cap == CAP_ROUND &&
        ellipses_may_intersect(query_center, query_inverse_radii, end, cap_inverse_radii)) {
        return true;
    }

    if (start_cap == CAP_TRIANGLE &&
        triangle_cap_intersects_ellipse_region(
            start,
            -direction,
            half_stroke,
            query_center,
            query_inverse_radii)) {
        return true;
    }

    return end_cap == CAP_TRIANGLE &&
        triangle_cap_intersects_ellipse_region(
            end,
            direction,
            half_stroke,
            query_center,
            query_inverse_radii);
}

fn line_stroke_intersects_ellipse_region(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let stroke = abs(primitive.data1.x);
    if (stroke <= 0.0 || query_inverse_radii.x <= 0.0 || query_inverse_radii.y <= 0.0) {
        return false;
    }

    let half_stroke = (stroke * 0.5) + max(0.0, primitive.data1.y);
    let start_cap = u32(primitive.data1.z);
    let end_cap = u32(primitive.data1.w);
    return capped_line_stroke_intersects_ellipse_region(
        primitive.data0.xy,
        primitive.data0.zw,
        half_stroke,
        start_cap,
        end_cap,
        query_center,
        query_inverse_radii);
}

fn distance_squared_to_rect(point: vec2<f32>, rect_min: vec2<f32>, rect_max: vec2<f32>) -> f32 {
    let closest = clamp(point, rect_min, rect_max);
    let delta = point - closest;
    return dot(delta, delta);
}

// Original segment predicate evaluated for four independent c/d pairs. Keep
// multiply/subtract order and the two distinct parallel/collinear tolerances.
fn segments_intersect4(a: vec2<f32>, b: vec2<f32>, cx: vec4<f32>, cy: vec4<f32>, dx: vec4<f32>, dy: vec4<f32>) -> vec4<bool> {
    let ab = b - a;
    let cdx = dx - cx;
    let cdy = dy - cy;
    let denominator = ab.x * cdy - ab.y * cdx;
    let cax = cx - vec4<f32>(a.x);
    let cay = cy - vec4<f32>(a.y);
    let ca_cross_ab = cax * ab.y - cay * ab.x;
    let parallel = abs(denominator) <= vec4<f32>(0.000001);
    let ab_min = min(a, b);
    let ab_max = max(a, b);
    let collinear_hit = !(abs(ca_cross_ab) > vec4<f32>(0.0001)) &
        (vec4<f32>(ab_max.x) >= min(cx, dx)) & (vec4<f32>(ab_min.x) <= max(cx, dx)) &
        (vec4<f32>(ab_max.y) >= min(cy, dy)) & (vec4<f32>(ab_min.y) <= max(cy, dy));
    // WGSL select evaluates both operands; do not divide parallel lanes by zero.
    let divisor = select(denominator, vec4<f32>(1.0), parallel);
    let t = (cax * cdy - cay * cdx) / divisor;
    let u = ca_cross_ab / divisor;
    let crossing_hit = (t >= vec4<f32>(0.0)) & (t <= vec4<f32>(1.0)) &
        (u >= vec4<f32>(0.0)) & (u <= vec4<f32>(1.0));
    return select(crossing_hit, collinear_hit, parallel);
}

fn segment_intersects_rect(start: vec2<f32>, end: vec2<f32>, rect_min: vec2<f32>, rect_max: vec2<f32>) -> bool {
    if (contains_bounds(start, rect_min, rect_max) || contains_bounds(end, rect_min, rect_max)) {
        return true;
    }

    let cx = vec4<f32>(rect_min.x, rect_max.x, rect_max.x, rect_min.x);
    let cy = vec4<f32>(rect_min.y, rect_min.y, rect_max.y, rect_max.y);
    return any(segments_intersect4(start, end, cx, cy, cx.yzwx, cy.yzwx));
}

fn point_in_quad(point: vec2<f32>, a: vec2<f32>, b: vec2<f32>, c: vec2<f32>, d: vec2<f32>) -> bool {
    return point_in_triangle(point, a, b, c) || point_in_triangle(point, a, c, d);
}

fn quad_intersects_rect(a: vec2<f32>, b: vec2<f32>, c: vec2<f32>, d: vec2<f32>, rect_min: vec2<f32>, rect_max: vec2<f32>) -> bool {
    if (contains_bounds(a, rect_min, rect_max) ||
        contains_bounds(b, rect_min, rect_max) ||
        contains_bounds(c, rect_min, rect_max) ||
        contains_bounds(d, rect_min, rect_max)) {
        return true;
    }

    let px = vec4<f32>(rect_min.x, rect_max.x, rect_max.x, rect_min.x);
    let py = vec4<f32>(rect_min.y, rect_min.y, rect_max.y, rect_max.y);
    if (any(points_in_triangle4(px, py, a, b, c) | points_in_triangle4(px, py, a, c, d))) {
        return true;
    }

    return segment_intersects_rect(a, b, rect_min, rect_max) ||
        segment_intersects_rect(b, c, rect_min, rect_max) ||
        segment_intersects_rect(c, d, rect_min, rect_max) ||
        segment_intersects_rect(d, a, rect_min, rect_max);
}

fn stroked_segment_intersects_rect(start: vec2<f32>, end: vec2<f32>, rect_min: vec2<f32>, rect_max: vec2<f32>, half_stroke: f32) -> bool {
    if (half_stroke <= 0.0) {
        return false;
    }

    if (segment_intersects_rect(start, end, rect_min, rect_max)) {
        return true;
    }

    let stroke_squared = half_stroke * half_stroke;
    if (distance_squared_to_rect(start, rect_min, rect_max) <= stroke_squared ||
        distance_squared_to_rect(end, rect_min, rect_max) <= stroke_squared) {
        return true;
    }

    let top_left = rect_min;
    let top_right = vec2<f32>(rect_max.x, rect_min.y);
    let bottom_right = rect_max;
    let bottom_left = vec2<f32>(rect_min.x, rect_max.y);
    return distance_squared_to_segment(top_left, start, end) <= stroke_squared ||
        distance_squared_to_segment(top_right, start, end) <= stroke_squared ||
        distance_squared_to_segment(bottom_right, start, end) <= stroke_squared ||
        distance_squared_to_segment(bottom_left, start, end) <= stroke_squared;
}

fn triangle_cap_intersects_rect(center: vec2<f32>, direction: vec2<f32>, half_stroke: f32, rect_min: vec2<f32>, rect_max: vec2<f32>) -> bool {
    let normal = vec2<f32>(-direction.y, direction.x);
    let a = center - normal * half_stroke;
    let b = center + normal * half_stroke;
    let c = center + direction * half_stroke;
    if (contains_bounds(a, rect_min, rect_max) ||
        contains_bounds(b, rect_min, rect_max) ||
        contains_bounds(c, rect_min, rect_max)) {
        return true;
    }

    let px = vec4<f32>(rect_min.x, rect_max.x, rect_max.x, rect_min.x);
    let py = vec4<f32>(rect_min.y, rect_min.y, rect_max.y, rect_max.y);
    if (any(points_in_triangle4(px, py, a, b, c))) {
        return true;
    }

    return segment_intersects_rect(a, b, rect_min, rect_max) ||
        segment_intersects_rect(b, c, rect_min, rect_max) ||
        segment_intersects_rect(c, a, rect_min, rect_max);
}

fn capped_line_stroke_intersects_rect(
    start: vec2<f32>,
    end: vec2<f32>,
    half_stroke: f32,
    start_cap: u32,
    end_cap: u32,
    rect_min: vec2<f32>,
    rect_max: vec2<f32>) -> bool {
    if (half_stroke <= 0.0) {
        return false;
    }

    let delta = end - start;
    let segment_length = length(delta);
    if (segment_length <= 0.0001) {
        if (start_cap == CAP_FLAT && end_cap == CAP_FLAT) {
            return false;
        }

        return distance_squared_to_rect(start, rect_min, rect_max) <= half_stroke * half_stroke;
    }

    let direction = delta / segment_length;
    let normal = vec2<f32>(-direction.y, direction.x);
    let start_extension = select(0.0, half_stroke, start_cap == CAP_SQUARE);
    let end_extension = select(0.0, half_stroke, end_cap == CAP_SQUARE);
    let body_start = start - direction * start_extension;
    let body_end = end + direction * end_extension;
    let a = body_start + normal * half_stroke;
    let b = body_end + normal * half_stroke;
    let c = body_end - normal * half_stroke;
    let d = body_start - normal * half_stroke;
    if (quad_intersects_rect(a, b, c, d, rect_min, rect_max)) {
        return true;
    }

    if (start_cap == CAP_ROUND &&
        distance_squared_to_rect(start, rect_min, rect_max) <= half_stroke * half_stroke) {
        return true;
    }

    if (end_cap == CAP_ROUND &&
        distance_squared_to_rect(end, rect_min, rect_max) <= half_stroke * half_stroke) {
        return true;
    }

    if (start_cap == CAP_TRIANGLE &&
        triangle_cap_intersects_rect(start, -direction, half_stroke, rect_min, rect_max)) {
        return true;
    }

    return end_cap == CAP_TRIANGLE &&
        triangle_cap_intersects_rect(end, direction, half_stroke, rect_min, rect_max);
}

fn line_stroke_intersects_rect(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start = primitive.data0.xy;
    let end = primitive.data0.zw;
    let stroke = abs(primitive.data1.x);
    if (stroke <= 0.0) {
        return false;
    }

    let half_stroke = (stroke * 0.5) + max(0.0, primitive.data1.y);
    let start_cap = u32(primitive.data1.z);
    let end_cap = u32(primitive.data1.w);
    return capped_line_stroke_intersects_rect(
        start,
        end,
        half_stroke,
        start_cap,
        end_cap,
        rect_min,
        rect_max);
}

fn evaluate_quadratic(start: vec2<f32>, control: vec2<f32>, end: vec2<f32>, t: f32) -> vec2<f32> {
    let u = 1.0 - t;
    return (u * u * start) + (2.0 * u * t * control) + (t * t * end);
}

fn evaluate_quadratic_segment(segment: PathSegment, t: f32) -> vec2<f32> {
    if (segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) {
        let u = 1.0 - t;
        let weight = bitcast<f32>(segment.pad0);
        let denominator = (u * u) + (2.0 * weight * u * t) + (t * t);
        return ((u * u * segment.p0) +
            (2.0 * weight * u * t * segment.p1) +
            (t * t * segment.p2)) / denominator;
    }

    return evaluate_quadratic(segment.p0, segment.p1, segment.p2, t);
}

fn evaluate_cubic(start: vec2<f32>, control0: vec2<f32>, control1: vec2<f32>, end: vec2<f32>, t: f32) -> vec2<f32> {
    let u = 1.0 - t;
    let tt = t * t;
    let uu = u * u;
    return (uu * u * start) +
        (3.0 * uu * t * control0) +
        (3.0 * u * tt * control1) +
        (tt * t * end);
}

fn evaluate_cubic_segment(segment: PathSegment, t: f32) -> vec2<f32> {
    if (segment.segment_type == SEGMENT_RATIONAL_CUBIC) {
        let u = 1.0 - t;
        let uu = u * u;
        let tt = t * t;
        let weight1 = bitcast<f32>(segment.pad0);
        let weight2 = bitcast<f32>(segment.pad1);
        let denominator = (uu * u) +
            (3.0 * weight1 * uu * t) +
            (3.0 * weight2 * u * tt) +
            (tt * t);
        return ((uu * u * segment.p0) +
            (3.0 * weight1 * uu * t * segment.p1) +
            (3.0 * weight2 * u * tt * segment.p2) +
            (tt * t * segment.p3)) / denominator;
    }

    return evaluate_cubic(segment.p0, segment.p1, segment.p2, segment.p3, t);
}

fn evaluate_arc(segment: PathSegment, t: f32) -> vec2<f32> {
    let theta_start = bitcast<f32>(segment.pad0);
    let delta_theta = bitcast<f32>(segment.pad1);
    let rotation = bitcast<f32>(segment.pad2);
    let theta = theta_start + delta_theta * t;
    let local = vec2<f32>(cos(theta) * segment.p3.x, sin(theta) * segment.p3.y);
    let c = cos(rotation);
    let s = sin(rotation);
    return segment.p2 + vec2<f32>(
        (local.x * c) - (local.y * s),
        (local.x * s) + (local.y * c));
}

struct PathFillState {
    boundary: vec4<bool>,
    even_odd: vec4<bool>,
    winding: vec4<i32>,
};

// Four independent query samples share one segment load and curve evaluation.
// This keeps rectangle corners out of four separately inlined path walkers.
// Point queries splat one sample and consume lane x; all thresholds, 16/24-step
// curve sampling, half-open crossing tests and fill rules are unchanged.
fn accumulate_path_fill_edge(point_x: vec4<f32>, point_y: vec4<f32>, start: vec2<f32>, end: vec2<f32>, tolerance: f32, fill_rule: u32, state: PathFillState) -> PathFillState {
    var next = state;
    let segment = end - start;
    let length_squared = dot(segment, segment);
    let start_dx = point_x - start.x;
    let start_dy = point_y - start.y;
    var distance_squared = start_dx * start_dx + start_dy * start_dy;
    if (length_squared > 0.00000001) {
        let t = clamp((start_dx * segment.x + start_dy * segment.y) / length_squared,
            vec4<f32>(0.0), vec4<f32>(1.0));
        let dx = point_x - (start.x + segment.x * t);
        let dy = point_y - (start.y + segment.y * t);
        distance_squared = dx * dx + dy * dy;
    }
    let boundary = distance_squared <= vec4<f32>(tolerance * tolerance);
    next.boundary = next.boundary | boundary;

    // A horizontal edge cannot cross the ray. Avoid division by zero even in
    // inactive lanes; a boundary lane remains a hit regardless of later edges.
    if (segment.y != 0.0) {
        let crosses_y = (vec4<f32>(start.y) > point_y) != (vec4<f32>(end.y) > point_y);
        let crossing_lanes = crosses_y & !boundary;
        if (fill_rule == FILL_RULE_EVEN_ODD) {
            let intersection_x = (segment.x * start_dy / segment.y) + start.x;
            next.even_odd = next.even_odd != (crossing_lanes & (point_x < intersection_x));
        } else {
            let cross = segment.x * start_dy - segment.y * start_dx;
            let upward = (vec4<f32>(start.y) <= point_y) &
                (vec4<f32>(end.y) > point_y) & (cross > vec4<f32>(0.0));
            let downward = (vec4<f32>(start.y) > point_y) &
                (vec4<f32>(end.y) <= point_y) & (cross < vec4<f32>(0.0));
            next.winding = next.winding + select(vec4<i32>(0), vec4<i32>(1), crossing_lanes & upward)
                - select(vec4<i32>(0), vec4<i32>(1), crossing_lanes & downward);
        }
    }

    return next;
}

fn contains_path_fill_samples(point_x: vec4<f32>, point_y: vec4<f32>, start_segment: u32, segment_count: u32, fill_rule: u32) -> vec4<bool> {
    if (segment_count == 0u || start_segment >= query.path_segment_count) {
        return vec4<bool>(false);
    }

    let end_segment = min(start_segment + segment_count, query.path_segment_count);
    var state: PathFillState;
    state.boundary = vec4<bool>(false);
    state.even_odd = vec4<bool>(false);
    state.winding = vec4<i32>(0);

    var segment_index = start_segment;
    loop {
        if (segment_index >= end_segment) {
            break;
        }

        let segment = path_segments[segment_index];
        if (segment.segment_type == SEGMENT_LINE) {
            state = accumulate_path_fill_edge(point_x, point_y, segment.p0, segment.p1, 0.0001, fill_rule, state);
        } else if (segment.segment_type == SEGMENT_QUADRATIC ||
            segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_QUADRATIC_STEPS) {
                    break;
                }

                let next_point = evaluate_quadratic_segment(segment, f32(step) / f32(PATH_QUADRATIC_STEPS));
                state = accumulate_path_fill_edge(point_x, point_y, previous, next_point, 0.0001, fill_rule, state);
                previous = next_point;
                step = step + 1u;
            }
        } else if (segment.segment_type == SEGMENT_CUBIC ||
            segment.segment_type == SEGMENT_RATIONAL_CUBIC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_CUBIC_STEPS) {
                    break;
                }

                let next_point = evaluate_cubic_segment(segment, f32(step) / f32(PATH_CUBIC_STEPS));
                state = accumulate_path_fill_edge(point_x, point_y, previous, next_point, 0.0001, fill_rule, state);
                previous = next_point;
                step = step + 1u;
            }
        } else if (segment.segment_type == SEGMENT_ARC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_ARC_STEPS) {
                    break;
                }

                let next_point = evaluate_arc(segment, f32(step) / f32(PATH_ARC_STEPS));
                state = accumulate_path_fill_edge(point_x, point_y, previous, next_point, 0.0001, fill_rule, state);
                previous = next_point;
                step = step + 1u;
            }
        }

        if (all(state.boundary)) {
            return state.boundary;
        }

        segment_index = segment_index + 1u;
    }

    if (fill_rule == FILL_RULE_EVEN_ODD) {
        return state.boundary | state.even_odd;
    }

    return state.boundary | (state.winding != vec4<i32>(0));
}

fn contains_path_fill_segments(point: vec2<f32>, start_segment: u32, segment_count: u32, fill_rule: u32) -> bool {
    return contains_path_fill_samples(vec4<f32>(point.x), vec4<f32>(point.y),
        start_segment, segment_count, fill_rule).x;
}

fn contains_path_fill(point: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    let fill_rule = u32(primitive.data1.z + 0.5);
    return contains_path_fill_segments(point, start_segment, segment_count, fill_rule);
}

fn path_fill_segments_intersect_rect_range(rect_min: vec2<f32>, rect_max: vec2<f32>, start_segment: u32, segment_count: u32) -> bool {
    if (segment_count == 0u || start_segment >= query.path_segment_count) {
        return false;
    }

    let end_segment = min(start_segment + segment_count, query.path_segment_count);
    var segment_index = start_segment;
    loop {
        if (segment_index >= end_segment) {
            break;
        }

        let segment = path_segments[segment_index];
        if (segment.segment_type == SEGMENT_LINE) {
            if (segment_intersects_rect(segment.p0, segment.p1, rect_min, rect_max)) {
                return true;
            }
        } else if (segment.segment_type == SEGMENT_QUADRATIC ||
            segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_QUADRATIC_STEPS) {
                    break;
                }

                let next_point = evaluate_quadratic_segment(segment, f32(step) / f32(PATH_QUADRATIC_STEPS));
                if (segment_intersects_rect(previous, next_point, rect_min, rect_max)) {
                    return true;
                }

                previous = next_point;
                step = step + 1u;
            }
        } else if (segment.segment_type == SEGMENT_CUBIC ||
            segment.segment_type == SEGMENT_RATIONAL_CUBIC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_CUBIC_STEPS) {
                    break;
                }

                let next_point = evaluate_cubic_segment(segment, f32(step) / f32(PATH_CUBIC_STEPS));
                if (segment_intersects_rect(previous, next_point, rect_min, rect_max)) {
                    return true;
                }

                previous = next_point;
                step = step + 1u;
            }
        } else if (segment.segment_type == SEGMENT_ARC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_ARC_STEPS) {
                    break;
                }

                let next_point = evaluate_arc(segment, f32(step) / f32(PATH_ARC_STEPS));
                if (segment_intersects_rect(previous, next_point, rect_min, rect_max)) {
                    return true;
                }

                previous = next_point;
                step = step + 1u;
            }
        }

        segment_index = segment_index + 1u;
    }

    return false;
}

fn path_fill_segments_intersect_rect(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    return path_fill_segments_intersect_rect_range(rect_min, rect_max, start_segment, segment_count);
}

fn path_fill_segments_intersect_ellipse_region_range(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, start_segment: u32, segment_count: u32) -> bool {
    if (segment_count == 0u || start_segment >= query.path_segment_count) {
        return false;
    }

    let end_segment = min(start_segment + segment_count, query.path_segment_count);
    var segment_index = start_segment;
    loop {
        if (segment_index >= end_segment) {
            break;
        }

        let segment = path_segments[segment_index];
        if (segment.segment_type == SEGMENT_LINE) {
            if (segment_intersects_ellipse_region(segment.p0, segment.p1, query_center, query_inverse_radii)) {
                return true;
            }
        } else if (segment.segment_type == SEGMENT_QUADRATIC ||
            segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_QUADRATIC_STEPS) {
                    break;
                }

                let next_point = evaluate_quadratic_segment(segment, f32(step) / f32(PATH_QUADRATIC_STEPS));
                if (segment_intersects_ellipse_region(previous, next_point, query_center, query_inverse_radii)) {
                    return true;
                }

                previous = next_point;
                step = step + 1u;
            }
        } else if (segment.segment_type == SEGMENT_CUBIC ||
            segment.segment_type == SEGMENT_RATIONAL_CUBIC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_CUBIC_STEPS) {
                    break;
                }

                let next_point = evaluate_cubic_segment(segment, f32(step) / f32(PATH_CUBIC_STEPS));
                if (segment_intersects_ellipse_region(previous, next_point, query_center, query_inverse_radii)) {
                    return true;
                }

                previous = next_point;
                step = step + 1u;
            }
        } else if (segment.segment_type == SEGMENT_ARC) {
            var previous = segment.p0;
            var step = 1u;
            loop {
                if (step > PATH_ARC_STEPS) {
                    break;
                }

                let next_point = evaluate_arc(segment, f32(step) / f32(PATH_ARC_STEPS));
                if (segment_intersects_ellipse_region(previous, next_point, query_center, query_inverse_radii)) {
                    return true;
                }

                previous = next_point;
                step = step + 1u;
            }
        }

        segment_index = segment_index + 1u;
    }

    return false;
}

fn path_fill_segments_intersect_ellipse_region(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    return path_fill_segments_intersect_ellipse_region_range(query_center, query_inverse_radii, start_segment, segment_count);
}

fn classify_path_fill_rect_intersection_detail_range(rect_min: vec2<f32>, rect_max: vec2<f32>, start_segment: u32, segment_count: u32, fill_rule: u32) -> u32 {
    let corners_inside = contains_path_fill_samples(
        vec4<f32>(rect_min.x, rect_max.x, rect_max.x, rect_min.x),
        vec4<f32>(rect_min.y, rect_min.y, rect_max.y, rect_max.y),
        start_segment, segment_count, fill_rule);
    let path_boundary_intersects_region = path_fill_segments_intersect_rect_range(rect_min, rect_max, start_segment, segment_count);
    if (all(corners_inside)) {
        if (!path_boundary_intersects_region) {
            return INTERSECTION_DETAIL_FULLY_CONTAINS;
        }

        return INTERSECTION_DETAIL_INTERSECTS;
    }

    if (any(corners_inside) || path_boundary_intersects_region) {
        return INTERSECTION_DETAIL_INTERSECTS;
    }

    return INTERSECTION_DETAIL_EMPTY;
}

fn classify_path_fill_rect_intersection_detail(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> u32 {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    let fill_rule = u32(primitive.data1.z + 0.5);
    return classify_path_fill_rect_intersection_detail_range(rect_min, rect_max, start_segment, segment_count, fill_rule);
}

fn classify_path_fill_ellipse_region_intersection_detail_range(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, start_segment: u32, segment_count: u32, fill_rule: u32) -> u32 {
    let radii = ellipse_radii_from_inverse(query_inverse_radii);
    if (radii.x <= 0.0 || radii.y <= 0.0) {
        return INTERSECTION_DETAIL_EMPTY;
    }

    let boundary_intersects_region = path_fill_segments_intersect_ellipse_region_range(query_center, query_inverse_radii, start_segment, segment_count);
    if (boundary_intersects_region ||
        contains_path_fill_segments(query_center, start_segment, segment_count, fill_rule)) {
        return INTERSECTION_DETAIL_INTERSECTS;
    }
    let cardinal_inside = contains_path_fill_samples(
        vec4<f32>(query_center.x + radii.x, query_center.x - radii.x, query_center.x, query_center.x),
        vec4<f32>(query_center.y, query_center.y, query_center.y + radii.y, query_center.y - radii.y),
        start_segment, segment_count, fill_rule);
    if (any(cardinal_inside)) {
        return INTERSECTION_DETAIL_INTERSECTS;
    }

    return INTERSECTION_DETAIL_EMPTY;
}

fn classify_path_fill_ellipse_region_intersection_detail(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, primitive: HitTestPrimitive) -> u32 {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    let fill_rule = u32(primitive.data1.z + 0.5);
    return classify_path_fill_ellipse_region_intersection_detail_range(query_center, query_inverse_radii, start_segment, segment_count, fill_rule);
}

fn path_stroke_line_hit(
    point: vec2<f32>,
    start: vec2<f32>,
    end: vec2<f32>,
    half_stroke: f32,
    start_cap: u32,
    end_cap: u32,
    is_first_piece: bool,
    is_last_piece: bool) -> bool {
    let delta = end - start;
    let segment_length = length(delta);
    if (segment_length <= 0.0001) {
        let effective_start_cap = select(CAP_ROUND, start_cap, is_first_piece);
        let effective_end_cap = select(CAP_ROUND, end_cap, is_last_piece);
        if (effective_start_cap == CAP_FLAT && effective_end_cap == CAP_FLAT) {
            return false;
        }

        let point_delta = point - start;
        return dot(point_delta, point_delta) <= half_stroke * half_stroke;
    }

    let direction = delta / segment_length;
    let offset = point - start;
    let along = dot(offset, direction);
    let signed_distance = cross2(offset, direction);
    if (along >= 0.0 && along <= segment_length && abs(signed_distance) <= half_stroke) {
        return true;
    }

    if (along < 0.0) {
        let cap = select(CAP_ROUND, start_cap, is_first_piece);
        return contains_line_cap(point, start, direction, signed_distance, along, half_stroke, cap, true);
    }

    let cap = select(CAP_ROUND, end_cap, is_last_piece);
    return contains_line_cap(point, end, direction, signed_distance, along - segment_length, half_stroke, cap, false);
}

fn path_segment_end_point(segment: PathSegment) -> vec2<f32> {
    if (segment.segment_type == SEGMENT_QUADRATIC ||
        segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) {
        return segment.p2;
    }

    if (segment.segment_type == SEGMENT_CUBIC ||
        segment.segment_type == SEGMENT_RATIONAL_CUBIC) {
        return segment.p3;
    }

    return segment.p1;
}

fn evaluate_arc_tangent(segment: PathSegment, t: f32) -> vec2<f32> {
    let theta_start = bitcast<f32>(segment.pad0);
    let delta_theta = bitcast<f32>(segment.pad1);
    let rotation = bitcast<f32>(segment.pad2);
    let theta = theta_start + delta_theta * t;
    let local = vec2<f32>(
        -sin(theta) * segment.p3.x,
        cos(theta) * segment.p3.y) * delta_theta;
    let c = cos(rotation);
    let s = sin(rotation);
    return vec2<f32>(
        (local.x * c) - (local.y * s),
        (local.x * s) + (local.y * c));
}

fn path_segment_start_tangent(segment: PathSegment) -> vec2<f32> {
    if (segment.segment_type == SEGMENT_LINE) {
        return segment.p1 - segment.p0;
    }

    if (segment.segment_type == SEGMENT_QUADRATIC ||
        segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) {
        let first = segment.p1 - segment.p0;
        return select(segment.p2 - segment.p0, first, dot(first, first) > 0.000000000001);
    }

    if (segment.segment_type == SEGMENT_CUBIC ||
        segment.segment_type == SEGMENT_RATIONAL_CUBIC) {
        let first = segment.p1 - segment.p0;
        if (dot(first, first) > 0.000000000001) {
            return first;
        }

        let second = segment.p2 - segment.p0;
        return select(segment.p3 - segment.p0, second, dot(second, second) > 0.000000000001);
    }

    let tangent = evaluate_arc_tangent(segment, 0.0);
    return select(segment.p1 - segment.p0, tangent, dot(tangent, tangent) > 0.000000000001);
}

fn path_segment_end_tangent(segment: PathSegment) -> vec2<f32> {
    if (segment.segment_type == SEGMENT_LINE) {
        return segment.p1 - segment.p0;
    }

    if (segment.segment_type == SEGMENT_QUADRATIC ||
        segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) {
        let last = segment.p2 - segment.p1;
        return select(segment.p2 - segment.p0, last, dot(last, last) > 0.000000000001);
    }

    if (segment.segment_type == SEGMENT_CUBIC ||
        segment.segment_type == SEGMENT_RATIONAL_CUBIC) {
        let last = segment.p3 - segment.p2;
        if (dot(last, last) > 0.000000000001) {
            return last;
        }

        let previous = segment.p3 - segment.p1;
        return select(segment.p3 - segment.p0, previous, dot(previous, previous) > 0.000000000001);
    }

    let tangent = evaluate_arc_tangent(segment, 1.0);
    return select(segment.p1 - segment.p0, tangent, dot(tangent, tangent) > 0.000000000001);
}

fn point_passes_path_endpoint_caps(
    point: vec2<f32>,
    half_stroke: f32,
    start_segment: u32,
    end_segment: u32,
    start_cap: u32,
    end_cap: u32) -> bool {
    if (start_cap != CAP_ROUND) {
        let first = path_segments[start_segment];
        let direction_delta = path_segment_start_tangent(first);
        let direction_length = length(direction_delta);
        if (direction_length > 0.000001) {
            let direction = direction_delta / direction_length;
            let offset = point - first.p0;
            let along = dot(offset, direction);
            if (along < 0.0 &&
                !contains_line_cap(
                    point,
                    first.p0,
                    direction,
                    cross2(offset, direction),
                    along,
                    half_stroke,
                    start_cap,
                    true)) {
                return false;
            }
        }
    }

    if (end_cap != CAP_ROUND) {
        let last = path_segments[end_segment - 1u];
        let end_point = path_segment_end_point(last);
        let direction_delta = path_segment_end_tangent(last);
        let direction_length = length(direction_delta);
        if (direction_length > 0.000001) {
            let direction = direction_delta / direction_length;
            let offset = point - end_point;
            let along = dot(offset, direction);
            if (along > 0.0 &&
                !contains_line_cap(
                    point,
                    end_point,
                    direction,
                    cross2(offset, direction),
                    along,
                    half_stroke,
                    end_cap,
                    false)) {
                return false;
            }
        }
    }

    return true;
}

// The three stroke query shapes share segment sampling, not hit predicates.
// Retain the original 1/16/24 pieces, analytic evaluation and endpoint order.
// Unknown segment types contribute no piece, exactly as the original branches.
fn path_stroke_sample_count(segment: PathSegment) -> u32 {
    if (segment.segment_type == SEGMENT_LINE) { return 1u; }
    if (segment.segment_type == SEGMENT_QUADRATIC || segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) { return PATH_QUADRATIC_STEPS; }
    if (segment.segment_type == SEGMENT_CUBIC || segment.segment_type == SEGMENT_RATIONAL_CUBIC) { return PATH_CUBIC_STEPS; }
    if (segment.segment_type == SEGMENT_ARC) { return PATH_ARC_STEPS; }
    return 0u;
}

fn path_stroke_sample(segment: PathSegment, step: u32, count: u32) -> vec2<f32> {
    if (segment.segment_type == SEGMENT_LINE) { return segment.p1; }
    let t = f32(step) / f32(count);
    if (segment.segment_type == SEGMENT_QUADRATIC || segment.segment_type == SEGMENT_RATIONAL_QUADRATIC) { return evaluate_quadratic_segment(segment, t); }
    if (segment.segment_type == SEGMENT_CUBIC || segment.segment_type == SEGMENT_RATIONAL_CUBIC) { return evaluate_cubic_segment(segment, t); }
    return evaluate_arc(segment, t);
}

fn contains_path_stroke(point: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    let stroke = abs(primitive.data1.z);
    if (stroke <= 0.0 || segment_count == 0u || start_segment >= query.path_segment_count) {
        return false;
    }

    let half_stroke = (stroke * 0.5) + max(0.0, primitive.data1.w);
    let start_cap = u32(primitive.data2.x + 0.5);
    let end_cap = u32(primitive.data2.y + 0.5);
    let end_segment = min(start_segment + segment_count, query.path_segment_count);
    if (!point_passes_path_endpoint_caps(
            point,
            half_stroke,
            start_segment,
            end_segment,
            start_cap,
            end_cap)) {
        return false;
    }

    var segment_index = start_segment;
    loop {
        if (segment_index >= end_segment) {
            break;
        }

        let segment = path_segments[segment_index];
        let sample_count = path_stroke_sample_count(segment);
        var previous = segment.p0;
        var step = 1u;
        loop {
            if (step > sample_count) { break; }
            let next_point = path_stroke_sample(segment, step, sample_count);
            if (path_stroke_line_hit(
                    point,
                    previous,
                    next_point,
                    half_stroke,
                    start_cap,
                    end_cap,
                    segment_index == start_segment && step == 1u,
                    segment_index + 1u == end_segment && step == sample_count)) {
                return true;
            }
            previous = next_point;
            step = step + 1u;
        }

        segment_index = segment_index + 1u;
    }

    return false;
}

fn path_stroke_piece_intersects_rect(
    start: vec2<f32>,
    end: vec2<f32>,
    half_stroke: f32,
    start_cap: u32,
    end_cap: u32,
    is_first_piece: bool,
    is_last_piece: bool,
    rect_min: vec2<f32>,
    rect_max: vec2<f32>) -> bool {
    return capped_line_stroke_intersects_rect(
        start,
        end,
        half_stroke,
        select(CAP_ROUND, start_cap, is_first_piece),
        select(CAP_ROUND, end_cap, is_last_piece),
        rect_min,
        rect_max);
}

fn path_stroke_intersects_rect(rect_min: vec2<f32>, rect_max: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    let stroke = abs(primitive.data1.z);
    if (stroke <= 0.0 || segment_count == 0u || start_segment >= query.path_segment_count) {
        return false;
    }

    let half_stroke = (stroke * 0.5) + max(0.0, primitive.data1.w);
    let start_cap = u32(primitive.data2.x + 0.5);
    let end_cap = u32(primitive.data2.y + 0.5);
    let end_segment = min(start_segment + segment_count, query.path_segment_count);
    var segment_index = start_segment;
    loop {
        if (segment_index >= end_segment) {
            break;
        }

        let segment = path_segments[segment_index];
        let sample_count = path_stroke_sample_count(segment);
        var previous = segment.p0;
        var step = 1u;
        loop {
            if (step > sample_count) { break; }
            let next_point = path_stroke_sample(segment, step, sample_count);
            if (path_stroke_piece_intersects_rect(
                    previous,
                    next_point,
                    half_stroke,
                    start_cap,
                    end_cap,
                    segment_index == start_segment && step == 1u,
                    segment_index + 1u == end_segment && step == sample_count,
                    rect_min,
                    rect_max)) {
                return true;
            }
            previous = next_point;
            step = step + 1u;
        }

        segment_index = segment_index + 1u;
    }

    return false;
}

fn path_stroke_piece_intersects_ellipse_region(
    start: vec2<f32>,
    end: vec2<f32>,
    half_stroke: f32,
    start_cap: u32,
    end_cap: u32,
    is_first_piece: bool,
    is_last_piece: bool,
    query_center: vec2<f32>,
    query_inverse_radii: vec2<f32>) -> bool {
    return capped_line_stroke_intersects_ellipse_region(
        start,
        end,
        half_stroke,
        select(CAP_ROUND, start_cap, is_first_piece),
        select(CAP_ROUND, end_cap, is_last_piece),
        query_center,
        query_inverse_radii);
}

fn path_stroke_intersects_ellipse_region(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    let start_segment = u32(primitive.data1.x + 0.5);
    let segment_count = u32(primitive.data1.y + 0.5);
    let stroke = abs(primitive.data1.z);
    if (stroke <= 0.0 || segment_count == 0u || start_segment >= query.path_segment_count) {
        return false;
    }

    let half_stroke = (stroke * 0.5) + max(0.0, primitive.data1.w);
    let start_cap = u32(primitive.data2.x + 0.5);
    let end_cap = u32(primitive.data2.y + 0.5);
    let end_segment = min(start_segment + segment_count, query.path_segment_count);
    var segment_index = start_segment;
    loop {
        if (segment_index >= end_segment) {
            break;
        }

        let segment = path_segments[segment_index];
        let sample_count = path_stroke_sample_count(segment);
        var previous = segment.p0;
        var step = 1u;
        loop {
            if (step > sample_count) { break; }
            let next_point = path_stroke_sample(segment, step, sample_count);
            if (path_stroke_piece_intersects_ellipse_region(
                    previous,
                    next_point,
                    half_stroke,
                    start_cap,
                    end_cap,
                    segment_index == start_segment && step == 1u,
                    segment_index + 1u == end_segment && step == sample_count,
                    query_center,
                    query_inverse_radii)) {
                return true;
            }
            previous = next_point;
            step = step + 1u;
        }

        segment_index = segment_index + 1u;
    }

    return false;
}

fn primitive_is_hit_test_visible(primitive: HitTestPrimitive) -> bool {
    let region_query = query_uses_bounds() || query_uses_ellipse_region();
    let excluded_kind = select(FLAG_REGION_ONLY, FLAG_POINT_ONLY, region_query);
    return (primitive.flags & FLAG_VISIBLE) != 0u &&
        (primitive.flags & FLAG_HIT_TEST_VISIBLE) != 0u &&
        (primitive.flags & excluded_kind) == 0u;
}

fn primitive_is_axis_aligned(primitive: HitTestPrimitive) -> bool {
    return abs(primitive.inverse_transform0.y) <= 0.00001 && abs(primitive.inverse_transform1.x) <= 0.00001;
}

fn primitive_has_clip(primitive: HitTestPrimitive) -> bool {
    return primitive.clip_segment_count != 0u &&
        primitive.clip_start_segment < query.path_segment_count &&
        primitive.clip_flags != 0u;
}

fn point_inside_primitive_clip(point: vec2<f32>, primitive: HitTestPrimitive) -> bool {
    if (!primitive_has_clip(primitive)) {
        return true;
    }

    return contains_path_fill_segments(
        point,
        primitive.clip_start_segment,
        primitive.clip_segment_count,
        primitive.clip_fill_rule);
}

fn primitive_clip_intersection_detail_for_bounds(region_min: vec2<f32>, region_max: vec2<f32>, primitive: HitTestPrimitive) -> u32 {
    if (!primitive_has_clip(primitive)) {
        return INTERSECTION_DETAIL_INTERSECTS;
    }

    return classify_path_fill_rect_intersection_detail_range(
        region_min,
        region_max,
        primitive.clip_start_segment,
        primitive.clip_segment_count,
        primitive.clip_fill_rule);
}

fn primitive_clip_intersection_detail_for_ellipse(query_center: vec2<f32>, query_inverse_radii: vec2<f32>, primitive: HitTestPrimitive) -> u32 {
    if (!primitive_has_clip(primitive)) {
        return INTERSECTION_DETAIL_INTERSECTS;
    }

    return classify_path_fill_ellipse_region_intersection_detail_range(
        query_center,
        query_inverse_radii,
        primitive.clip_start_segment,
        primitive.clip_segment_count,
        primitive.clip_fill_rule);
}

fn primitive_can_fully_contain_query_bounds(primitive: HitTestPrimitive) -> bool {
    if (primitive_has_clip(primitive)) {
        return false;
    }

    if (primitive.kind == KIND_BOUNDS) {
        return primitive_is_axis_aligned(primitive);
    }

    if (primitive.kind == KIND_RECT_FILL) {
        return primitive_is_axis_aligned(primitive) && abs(primitive.data1.x) <= 0.00001 && abs(primitive.data1.y) <= 0.00001;
    }

    return false;
}

fn primitive_uses_precise_bounds_region_test(primitive: HitTestPrimitive) -> bool {
    return primitive_has_clip(primitive) ||
        (primitive_is_axis_aligned(primitive) &&
            primitive.kind >= KIND_RECT_FILL && primitive.kind <= KIND_PATH_STROKE);
}

fn primitive_uses_precise_ellipse_region_test(primitive: HitTestPrimitive) -> bool {
    return primitive_has_clip(primitive) ||
        (primitive_is_axis_aligned(primitive) &&
            primitive.kind <= KIND_PATH_STROKE);
}

fn classify_ellipse_region_intersection_detail(primitive: HitTestPrimitive, clip_tested: bool) -> u32 {
    let region_min = query_region_min();
    let region_max = query_region_max();
    if (!rect_intersects_ellipse(primitive.bounds_min, primitive.bounds_max, region_min, region_max)) {
        return INTERSECTION_DETAIL_EMPTY;
    }

    let query_center_for_clip = (region_min + region_max) * 0.5;
    let query_inverse_radii_for_clip = ellipse_inverse_radii_from_bounds(region_min, region_max);
    if (!clip_tested && primitive_clip_intersection_detail_for_ellipse(query_center_for_clip, query_inverse_radii_for_clip, primitive) == INTERSECTION_DETAIL_EMPTY) {
        return INTERSECTION_DETAIL_EMPTY;
    }

    if (primitive_uses_precise_ellipse_region_test(primitive)) {
        let local_region_min = transform_bounds_to_local_min(region_min, region_max, primitive);
        let local_region_max = transform_bounds_to_local_max(region_min, region_max, primitive);
        let primitive_min = primitive.data0.xy;
        let primitive_max = primitive.data0.zw;
        if (primitive.kind == KIND_ELLIPSE_FILL) {
            let query_center = (local_region_min + local_region_max) * 0.5;
            let query_inverse_radii = ellipse_inverse_radii_from_bounds(local_region_min, local_region_max);
            let primitive_center = primitive.data2.xy;
            let primitive_inverse_radii = primitive.data2.zw;
            if (!ellipses_may_intersect(query_center, query_inverse_radii, primitive_center, primitive_inverse_radii)) {
                return INTERSECTION_DETAIL_EMPTY;
            }

            if (ellipse_contains_ellipse_same_center(query_center, query_inverse_radii, primitive_center, primitive_inverse_radii)) {
                return INTERSECTION_DETAIL_FULLY_INSIDE;
            }

            if (ellipse_contains_ellipse_same_center(primitive_center, primitive_inverse_radii, query_center, query_inverse_radii)) {
                return INTERSECTION_DETAIL_FULLY_CONTAINS;
            }
        } else if (primitive.kind == KIND_ELLIPSE_STROKE) {
            let query_center = (local_region_min + local_region_max) * 0.5;
            let query_inverse_radii = ellipse_inverse_radii_from_bounds(local_region_min, local_region_max);
            if (!ellipse_stroke_intersects_ellipse_region(query_center, query_inverse_radii, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        } else if (primitive.kind == KIND_RECT_FILL) {
            let query_center = (local_region_min + local_region_max) * 0.5;
            let query_inverse_radii = ellipse_inverse_radii_from_bounds(local_region_min, local_region_max);
            if (!rounded_rect_intersects_ellipse_region(query_center, query_inverse_radii, primitive_min, primitive_max, primitive.data1.xy)) {
                return INTERSECTION_DETAIL_EMPTY;
            }

            if (abs(primitive.data1.x) <= 0.00001 && abs(primitive.data1.y) <= 0.00001) {
                if (contains_rect_bounds(primitive_min, primitive_max, local_region_min, local_region_max)) {
                    return INTERSECTION_DETAIL_FULLY_CONTAINS;
                }

                if (ellipse_contains_rect(primitive_min, primitive_max, local_region_min, local_region_max)) {
                    return INTERSECTION_DETAIL_FULLY_INSIDE;
                }
            } else {
                if (rounded_rect_contains_ellipse_region(query_center, query_inverse_radii, primitive_min, primitive_max, primitive.data1.xy)) {
                    return INTERSECTION_DETAIL_FULLY_CONTAINS;
                }
            }
        } else if (primitive.kind == KIND_RECT_STROKE) {
            let query_center = (local_region_min + local_region_max) * 0.5;
            let query_inverse_radii = ellipse_inverse_radii_from_bounds(local_region_min, local_region_max);
            if (!rect_stroke_intersects_ellipse_region(query_center, query_inverse_radii, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        } else if (primitive.kind == KIND_LINE_STROKE) {
            let query_center = (local_region_min + local_region_max) * 0.5;
            let query_inverse_radii = ellipse_inverse_radii_from_bounds(local_region_min, local_region_max);
            if (!line_stroke_intersects_ellipse_region(query_center, query_inverse_radii, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        } else if (primitive.kind == KIND_PATH_FILL) {
            let query_center = (local_region_min + local_region_max) * 0.5;
            let query_inverse_radii = ellipse_inverse_radii_from_bounds(local_region_min, local_region_max);
            return classify_path_fill_ellipse_region_intersection_detail(query_center, query_inverse_radii, primitive);
        } else if (primitive.kind == KIND_PATH_STROKE) {
            let query_center = (local_region_min + local_region_max) * 0.5;
            let query_inverse_radii = ellipse_inverse_radii_from_bounds(local_region_min, local_region_max);
            if (!path_stroke_intersects_ellipse_region(query_center, query_inverse_radii, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        } else {
            if (!rect_intersects_ellipse(primitive_min, primitive_max, local_region_min, local_region_max)) {
                return INTERSECTION_DETAIL_EMPTY;
            }

            if (contains_rect_bounds(primitive_min, primitive_max, local_region_min, local_region_max)) {
                return INTERSECTION_DETAIL_FULLY_CONTAINS;
            }

            if (ellipse_contains_rect(primitive_min, primitive_max, local_region_min, local_region_max)) {
                return INTERSECTION_DETAIL_FULLY_INSIDE;
            }
        }
    }

    return INTERSECTION_DETAIL_INTERSECTS;
}

fn classify_bounds_intersection_detail(primitive: HitTestPrimitive, clip_tested: bool) -> u32 {
    let region_min = query_region_min();
    let region_max = query_region_max();
    if (!intersects_bounds(region_min, region_max, primitive.bounds_min, primitive.bounds_max)) {
        return INTERSECTION_DETAIL_EMPTY;
    }

    if (!clip_tested && primitive_clip_intersection_detail_for_bounds(region_min, region_max, primitive) == INTERSECTION_DETAIL_EMPTY) {
        return INTERSECTION_DETAIL_EMPTY;
    }

    if (contains_rect_bounds(region_min, region_max, primitive.bounds_min, primitive.bounds_max)) {
        return INTERSECTION_DETAIL_FULLY_INSIDE;
    }

    if (primitive_uses_precise_bounds_region_test(primitive)) {
        let local_region_min = transform_bounds_to_local_min(region_min, region_max, primitive);
        let local_region_max = transform_bounds_to_local_max(region_min, region_max, primitive);
        if (primitive.kind == KIND_RECT_FILL) {
            if (!rect_intersects_rounded_rect(local_region_min, local_region_max, primitive.data0.xy, primitive.data0.zw, primitive.data1.xy)) {
                return INTERSECTION_DETAIL_EMPTY;
            }

            if (rounded_rect_contains_rect(local_region_min, local_region_max, primitive.data0.xy, primitive.data0.zw, primitive.data1.xy)) {
                return INTERSECTION_DETAIL_FULLY_CONTAINS;
            }
        } else if (primitive.kind == KIND_RECT_STROKE) {
            if (!rect_intersects_rect_stroke(local_region_min, local_region_max, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        } else if (primitive.kind == KIND_ELLIPSE_FILL) {
            if (!rect_intersects_cached_ellipse(local_region_min, local_region_max, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }

            if (cached_ellipse_contains_rect(local_region_min, local_region_max, primitive)) {
                return INTERSECTION_DETAIL_FULLY_CONTAINS;
            }
        } else if (primitive.kind == KIND_ELLIPSE_STROKE) {
            if (!rect_intersects_ellipse_stroke(local_region_min, local_region_max, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        } else if (primitive.kind == KIND_LINE_STROKE) {
            if (!line_stroke_intersects_rect(local_region_min, local_region_max, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        } else if (primitive.kind == KIND_PATH_FILL) {
            return classify_path_fill_rect_intersection_detail(local_region_min, local_region_max, primitive);
        } else if (primitive.kind == KIND_PATH_STROKE) {
            if (!path_stroke_intersects_rect(local_region_min, local_region_max, primitive)) {
                return INTERSECTION_DETAIL_EMPTY;
            }
        }
    }

    if (primitive_can_fully_contain_query_bounds(primitive) && contains_rect_bounds(primitive.bounds_min, primitive.bounds_max, region_min, region_max)) {
        return INTERSECTION_DETAIL_FULLY_CONTAINS;
    }

    return INTERSECTION_DETAIL_INTERSECTS;
}

fn precise_hit(point: vec2<f32>, primitive: HitTestPrimitive, clip_tested: bool) -> bool {
    if (!primitive_is_hit_test_visible(primitive)) {
        return false;
    }

    if (!contains_bounds(point, primitive.bounds_min, primitive.bounds_max)) {
        return false;
    }

    if (!clip_tested && !point_inside_primitive_clip(point, primitive)) {
        return false;
    }

    let local_point = transform_to_local(point, primitive);

    if (primitive.kind == KIND_BOUNDS) {
        return contains_bounds(local_point, primitive.data0.xy, primitive.data0.zw);
    }

    if (primitive.kind == KIND_RECT_FILL) {
        return contains_rounded_rect(local_point, primitive.data0.xy, primitive.data0.zw, primitive.data1.xy);
    }

    if (primitive.kind == KIND_RECT_STROKE) {
        return contains_rect_stroke(local_point, primitive);
    }

    if (primitive.kind == KIND_ELLIPSE_FILL) {
        return contains_cached_ellipse(local_point, primitive);
    }

    if (primitive.kind == KIND_ELLIPSE_STROKE) {
        return contains_ellipse_stroke(local_point, primitive);
    }

    if (primitive.kind == KIND_LINE_STROKE) {
        return contains_line_stroke(local_point, primitive);
    }

    if (primitive.kind == KIND_PATH_FILL) {
        return contains_path_fill(local_point, primitive);
    }

    if (primitive.kind == KIND_PATH_STROKE) {
        return contains_path_stroke(local_point, primitive);
    }

    return false;
}

fn write_hit_result(slot: u32, primitive_index: u32, primitive: HitTestPrimitive, intersection_detail: u32) {
    results[slot].hit = 1u;
    results[slot].id = primitive.id;
    results[slot].primitive_index = primitive_index;
    results[slot].z_index = primitive.z_index;
    results[slot].intersection_detail = intersection_detail;
}

fn clear_hit_result(slot: u32) {
    results[slot].hit = 0u;
    results[slot].id = -1;
    results[slot].primitive_index = 4294967295u;
    results[slot].z_index = -3.4028234663852886e38;
    results[slot].intersection_detail = INTERSECTION_DETAIL_NOT_CALCULATED;
}

fn stored_result_count(capacity: u32) -> u32 {
    var count = 0u;
    loop {
        if (count >= capacity) {
            break;
        }

        if (results[count + 1u].hit == 0u) {
            break;
        }

        count = count + 1u;
    }

    return count;
}

fn find_stored_hit_slot(id: i32, stored_count: u32) -> u32 {
    var slot = 1u;
    loop {
        if (slot > stored_count) {
            break;
        }

        if (results[slot].hit != 0u && results[slot].id == id) {
            return slot;
        }

        slot = slot + 1u;
    }

    return 0u;
}

fn remove_stored_hit_slot(slot: u32, stored_count: u32) {
    var current = slot;
    loop {
        if (current >= stored_count) {
            break;
        }

        results[current] = results[current + 1u];
        current = current + 1u;
    }

    clear_hit_result(stored_count);
}

fn record_hit(primitive_index: u32, primitive: HitTestPrimitive, intersection_detail: u32) {
    let capacity = effective_result_capacity();
    if (capacity == 0u) {
        if (results[0].hit == 0u || primitive.z_index >= results[0].z_index) {
            write_hit_result(0u, primitive_index, primitive, intersection_detail);
        }

        return;
    }

    // List participation is reduced by the invoking traversal/merge. This
    // helper owns only ordered slots (or the single-owner summary above).
    var stored_count = stored_result_count(capacity);
    let existing_slot = find_stored_hit_slot(primitive.id, stored_count);
    if (existing_slot != 0u) {
        if (results[existing_slot].z_index >= primitive.z_index) {
            return;
        }

        remove_stored_hit_slot(existing_slot, stored_count);
        stored_count = stored_count - 1u;
    }

    if (stored_count >= capacity && primitive.z_index <= results[capacity].z_index) {
        return;
    }

    var result_count = stored_count;
    if (result_count < capacity) {
        result_count = result_count + 1u;
    }

    var slot = result_count;
    loop {
        if (slot <= 1u) {
            break;
        }

        let previous = results[slot - 1u];
        if (previous.hit != 0u && previous.z_index > primitive.z_index) {
            break;
        }

        results[slot] = previous;
        slot = slot - 1u;
    }

    write_hit_result(slot, primitive_index, primitive, intersection_detail);
}

fn retain_candidate(primitive_index: u32) {
    if (candidates.count >= arrayLength(&candidates.records)) {
        candidates.overflow = 1u;
        return;
    }
    candidates.records[candidates.count] = vec2<u32>(primitive_index, INTERSECTION_DETAIL_EMPTY);
    candidates.count = candidates.count + 1u;
}

// One traversal runs per invocation. Keep its stack invocation-private instead
// of copying an array through the resumable iterator's inout aggregate: FXC
// otherwise forces the dynamic stack-push loop to unroll and rejects it.
// This is not workgroup memory; invocations never share traversal state.
var<private> query_stack: array<u32, 64>;

struct QueryTraversal {
    stack_count: u32,
    node: HitTestNode,
    local_primitive: u32,
    in_node: bool,
    nodes_visited: u32,
    candidate_count: u32,
    precise_tests: u32,
};

fn begin_query_traversal() -> QueryTraversal {
    var state: QueryTraversal;
    query_stack[0] = query.root_node_index;
    state.stack_count = 1u;
    state.nodes_visited = results[0].nodes_visited;
    state.candidate_count = results[0].candidate_count;
    state.precise_tests = results[0].precise_tests;
    return state;
}

fn publish_query_counters(state: ptr<function, QueryTraversal>) {
    results[0].nodes_visited = (*state).nodes_visited;
    results[0].candidate_count = (*state).candidate_count;
    results[0].precise_tests = (*state).precise_tests;
}

fn count_query_candidate(state: ptr<function, QueryTraversal>, primitive: HitTestPrimitive, region_query: bool) {
    (*state).candidate_count = (*state).candidate_count + 1u;
    let region_precise = select(0u, 1u, primitive_uses_precise_bounds_region_test(primitive));
    (*state).precise_tests = (*state).precise_tests + select(1u, region_precise, region_query);
}

// Both dispatch strategies consume this iterator. It retains original node,
// local-reference and LIFO child order without making legacy pipelines depend
// on the optional candidate buffer through an unreachable function argument.
fn next_query_candidate(state: ptr<function, QueryTraversal>, region_query: bool) -> u32 {
    loop {
        if (!(*state).in_node) {
            if ((*state).stack_count == 0u) { return 4294967295u; }
            (*state).stack_count = (*state).stack_count - 1u;
            let node_index = query_stack[(*state).stack_count];
            if (node_index >= query.node_count) { continue; }
            let node = nodes[node_index];
            (*state).nodes_visited = (*state).nodes_visited + 1u;
            if (!query_intersects_bounds(node.bounds_min, node.bounds_max)) { continue; }
            (*state).node = node;
            (*state).local_primitive = 0u;
            (*state).in_node = true;
        }
        loop {
            if ((*state).local_primitive >= (*state).node.primitive_count) { break; }
            let primitive_lookup = (*state).node.first_primitive + (*state).local_primitive;
            (*state).local_primitive = (*state).local_primitive + 1u;
            if (primitive_lookup < query.primitive_index_count) {
                let primitive_index = primitive_indices[primitive_lookup];
                if (primitive_index < query.primitive_count) {
                    let primitive = primitives[primitive_index];
                    if (region_query) {
                        if (primitive_is_hit_test_visible(primitive) && query_intersects_bounds(primitive.bounds_min, primitive.bounds_max)) {
                            return primitive_index;
                        }
                    } else if (contains_bounds(query.point, primitive.bounds_min, primitive.bounds_max)) {
                        return primitive_index;
                    }
                }
            }
        }
        (*state).in_node = false;
        var child = 0u;
        loop {
            if (child >= (*state).node.child_count) {
                break;
            }

            if ((*state).stack_count < 64u) {
                query_stack[(*state).stack_count] = (*state).node.first_child + child;
                (*state).stack_count = (*state).stack_count + 1u;
            }

            child = child + 1u;
        }
    }
    return 4294967295u;
}

fn query_scene_ex(global_id: vec3<u32>, region_query: bool, ellipse_region: bool, force_window: bool) {
    if (global_id.x != 0u || query.node_count == 0u || query.primitive_count == 0u || !finite2(query.point) || !finite2(query.region_max)) { return; }
    var traversal = begin_query_traversal();
    var hit_count = results[0].hit;
    loop {
        let primitive_index = next_query_candidate(&traversal, region_query);
        if (primitive_index == 4294967295u) { break; }
        let primitive = primitives[primitive_index];
        count_query_candidate(&traversal, primitive, region_query);
        var detail = INTERSECTION_DETAIL_EMPTY;
        if (ellipse_region) {
            detail = classify_ellipse_region_intersection_detail(primitive, false);
        } else if (region_query) {
            detail = classify_bounds_intersection_detail(primitive, false);
        } else if (precise_hit(query.point, primitive, false)) {
            detail = INTERSECTION_DETAIL_NOT_CALCULATED;
        }
        if (detail_admitted(detail, region_query, force_window)) {
            hit_count = hit_count + 1u;
            record_hit(primitive_index, primitive, detail);
        }
    }
    publish_query_counters(&traversal);
    if (query_result_capacity() != 0u) { results[0].hit = hit_count; }
}

fn query_scene(global_id: vec3<u32>, region_query: bool, ellipse_region: bool) {
    query_scene_ex(global_id, region_query, ellipse_region, false);
}

// Keep one traversal and exact primitive policy. A constant point specialization
// lets native shader compilers eliminate other query families before compiling
// the requested pipeline. Each family preserves the same primitive algorithms.
@compute @workgroup_size(1)
fn cs_point(@builtin(global_invocation_id) global_id: vec3<u32>) {
    if (query_uses_bounds() || query_uses_ellipse_region()) {
        return;
    }
    query_scene(global_id, false, false);
}

@compute @workgroup_size(1)
fn cs_bounds(@builtin(global_invocation_id) global_id: vec3<u32>) {
    if (!query_uses_bounds() || query_uses_ellipse_region()) {
        return;
    }
    query_scene(global_id, true, false);
}

@compute @workgroup_size(1)
fn cs_bounds_window(@builtin(global_invocation_id) global_id: vec3<u32>) {
    if (!query_uses_bounds() || query_uses_ellipse_region()) {
        return;
    }
    query_scene_ex(global_id, true, false, true);
}

@compute @workgroup_size(1)
fn cs_ellipse(@builtin(global_invocation_id) global_id: vec3<u32>) {
    if (!query_uses_bounds() || !query_uses_ellipse_region()) {
        return;
    }
    query_scene(global_id, true, true);
}

@compute @workgroup_size(1)
fn cs_main(@builtin(global_invocation_id) global_id: vec3<u32>) {
    query_scene(global_id, query_uses_bounds(), query_uses_ellipse_region());
}

// Optional staged query: single-invocation ordered collection, independent
// 64-lane clip/primitive classification, single-invocation ordered merge.
// Separate dispatches own storage dependencies; no CPU candidate readback occurs.
// Geometry, clips and result insertion are shared with the original entrypoints.
@compute @workgroup_size(1)
fn cs_collect(@builtin(global_invocation_id) global_id: vec3<u32>) {
    if (any(global_id != vec3<u32>(0u))) { return; }
    candidates.count = 0u;
    candidates.overflow = 0u;
    if (query.node_count != 0u && query.primitive_count != 0u && finite2(query.point) && finite2(query.region_max)) {
        var traversal = begin_query_traversal();
        loop {
            let primitive_index = next_query_candidate(&traversal, query_uses_bounds());
            if (primitive_index == 4294967295u) { break; }
            count_query_candidate(&traversal, primitives[primitive_index], query_uses_bounds());
            retain_candidate(primitive_index);
        }
        publish_query_counters(&traversal);
    }
    candidates.dispatch_x = max(1u, (candidates.count + 63u) / 64u);
    candidates.dispatch_y = 1u;
    candidates.dispatch_z = 1u;
}

fn classify_candidate_clip(index: u32, region_query: bool, ellipse_region: bool) {
    if (candidates.overflow != 0u || index >= candidates.count) { return; }
    let primitive = primitives[candidates.records[index].x];
    var admitted = true;
    if (ellipse_region) {
        let region_min = query_region_min();
        let region_max = query_region_max();
        admitted = primitive_clip_intersection_detail_for_ellipse(
            (region_min + region_max) * 0.5,
            ellipse_inverse_radii_from_bounds(region_min, region_max), primitive) != INTERSECTION_DETAIL_EMPTY;
    } else if (region_query) {
        admitted = primitive_clip_intersection_detail_for_bounds(query_region_min(), query_region_max(), primitive) != INTERSECTION_DETAIL_EMPTY;
    } else {
        admitted = point_inside_primitive_clip(query.point, primitive);
    }
    candidates.records[index].y = select(INTERSECTION_DETAIL_EMPTY, INTERSECTION_DETAIL_NOT_CALCULATED, admitted);
}

fn classify_candidate(index: u32, kind: u32, region_query: bool, ellipse_region: bool) {
    if (candidates.overflow != 0u || index >= candidates.count) { return; }
    if (candidates.records[index].y == INTERSECTION_DETAIL_EMPTY) { return; }
    let primitive_index = candidates.records[index].x;
    var primitive = primitives[primitive_index];
    if (kind < 8u) {
        if (primitive.kind != kind) { return; }
    } else if (primitive.kind < 8u) { return; }
    // Equal for admitted kinds; all unknown kinds share the original default
    // branch. A constant discriminant lets compilers remove other families.
    primitive.kind = kind;
    var detail = INTERSECTION_DETAIL_EMPTY;
    if (region_query) {
        if (ellipse_region) {
            detail = classify_ellipse_region_intersection_detail(primitive, true);
        } else {
            detail = classify_bounds_intersection_detail(primitive, true);
        }
    } else if (precise_hit(query.point, primitive, true)) {
        detail = INTERSECTION_DETAIL_NOT_CALCULATED;
    }
    candidates.records[index].y = detail;
}

@compute @workgroup_size(1)
fn cs_merge(@builtin(global_invocation_id) global_id: vec3<u32>) {
    if (any(global_id != vec3<u32>(0u))) { return; }
    // Reserved failure marker: admitted indices contain fewer than UINT_MAX
    // references, so no valid summary count can collide. Hosts reject before
    // publishing any owner result; the ordinary readback carries the failure.
    if (candidates.overflow != 0u) { results[0].hit = 0xffffffffu; return; }
    var hit_count = results[0].hit;
    for (var index = 0u; index < candidates.count; index = index + 1u) {
        let candidate = candidates.records[index];
        if (detail_admitted(candidate.y, query_uses_bounds(), false)) {
            hit_count = hit_count + 1u;
            record_hit(candidate.x, primitives[candidate.x], candidate.y);
        }
    }
    // Keep the reduction invocation-local. List summary counts participating
    // primitives (including duplicate owners), not the number of retained slots.
    if (query_result_capacity() != 0u) { results[0].hit = hit_count; }
}

@compute @workgroup_size(64)
fn cs_point_clip(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate_clip(id.x, false, false); }
@compute @workgroup_size(64)
fn cs_bounds_clip(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate_clip(id.x, true, false); }
@compute @workgroup_size(64)
fn cs_ellipse_clip(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate_clip(id.x, true, true); }
@compute @workgroup_size(64)
fn cs_point_bounds(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 0u, false, false); }
@compute @workgroup_size(64)
fn cs_point_rect_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 1u, false, false); }
@compute @workgroup_size(64)
fn cs_point_rect_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 2u, false, false); }
@compute @workgroup_size(64)
fn cs_point_ellipse_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 3u, false, false); }
@compute @workgroup_size(64)
fn cs_point_ellipse_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 4u, false, false); }
@compute @workgroup_size(64)
fn cs_point_line_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 5u, false, false); }
@compute @workgroup_size(64)
fn cs_point_path_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 6u, false, false); }
@compute @workgroup_size(64)
fn cs_point_path_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 7u, false, false); }
@compute @workgroup_size(64)
fn cs_point_other(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 8u, false, false); }
@compute @workgroup_size(64)
fn cs_bounds_bounds(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 0u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_rect_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 1u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_rect_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 2u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_ellipse_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 3u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_ellipse_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 4u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_line_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 5u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_path_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 6u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_path_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 7u, true, false); }
@compute @workgroup_size(64)
fn cs_bounds_other(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 8u, true, false); }
@compute @workgroup_size(64)
fn cs_ellipse_bounds(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 0u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_rect_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 1u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_rect_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 2u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_ellipse_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 3u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_ellipse_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 4u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_line_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 5u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_path_fill(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 6u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_path_stroke(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 7u, true, true); }
@compute @workgroup_size(64)
fn cs_ellipse_other(@builtin(global_invocation_id) id: vec3<u32>) { classify_candidate(id.x, 8u, true, true); }
