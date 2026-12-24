// Algorithm: Evaluate up to four inline storage-buffer analytic rounded/axis clips per fragment using exact analytical Jacobian derivatives (uniform-control-flow safe across all WebGPU backends).
// Time complexity: O(k) for k in 0..4 clips (O(1) single branch when unclipped).
// Space complexity: O(1) local storage; reads from shared frame-wide analyticClips storage buffer.
struct NativeMaskSampling {
    coordinate0: vec4<f32>,
    coordinate1: vec4<f32>,
    bounds: vec4<f32>,
    cornerRadiiX: vec4<f32>,
    cornerRadiiY: vec4<f32>,
    options: vec4<f32>,
};

fn native_rounded_mask_alpha_analytic(
    local: vec2<f32>,
    dlocalDx: vec2<f32>,
    dlocalDy: vec2<f32>,
    bounds: vec4<f32>,
    radiiX: vec4<f32>,
    radiiY: vec4<f32>) -> f32 {
    let edgeX = max(bounds.x - local.x, local.x - bounds.z);
    let edgeY = max(bounds.y - local.y, local.y - bounds.w);
    let edge = max(edgeX, edgeY);
    let edgeFwX = select(length(vec2<f32>(dlocalDx.x, dlocalDy.x)), abs(dlocalDx.x), dlocalDy.x == 0.0);
    let edgeFwY = select(length(vec2<f32>(dlocalDx.y, dlocalDy.y)), abs(dlocalDy.y), dlocalDx.y == 0.0);
    let edgeFw = select(edgeFwY, edgeFwX, edgeX >= edgeY);

    var center = vec2<f32>(0.0);
    var radius = vec2<f32>(0.0);
    var usesCorner = false;
    if (local.x < bounds.x + radiiX.x && local.y < bounds.y + radiiY.x) {
        radius = vec2<f32>(radiiX.x, radiiY.x);
        center = vec2<f32>(bounds.x + radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.y && local.y < bounds.y + radiiY.y) {
        radius = vec2<f32>(radiiX.y, radiiY.y);
        center = vec2<f32>(bounds.z - radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.z && local.y > bounds.w - radiiY.z) {
        radius = vec2<f32>(radiiX.z, radiiY.z);
        center = vec2<f32>(bounds.z - radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x < bounds.x + radiiX.w && local.y > bounds.w - radiiY.w) {
        radius = vec2<f32>(radiiX.w, radiiY.w);
        center = vec2<f32>(bounds.x + radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    }

    let safeRadius = max(radius, vec2<f32>(0.000001));
    let delta = local - center;
    let ellipsePoint = delta / safeRadius;
    let ellipse = dot(ellipsePoint, ellipsePoint) - 1.0;
    let ellipseGrad = 2.0 * delta / (safeRadius * safeRadius);
    let ellipseFw = length(vec2<f32>(dot(ellipseGrad, dlocalDx), dot(ellipseGrad, dlocalDy)));

    let implicit = select(edge, ellipse, usesCorner);
    let antialiasWidth = max(select(edgeFw, ellipseFw, usesCorner), 0.0001);
    return select(clamp(0.5 - implicit / antialiasWidth, 0.0, 1.0), 1.0, implicit <= -0.5 * antialiasWidth);
}

fn native_analytic_clip_alpha_for(position: vec2<f32>, sampling: NativeMaskSampling) -> f32 {
    let local = vec2<f32>(
        dot(vec3<f32>(position, 1.0), sampling.coordinate0.xyz),
        dot(vec3<f32>(position, 1.0), sampling.coordinate1.xyz));
    if (sampling.options.x == 5.0) {
        let pixel = max(abs(vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.y)), vec2<f32>(0.0001));
        let overlap = max(
            min(local + 0.5 * pixel, sampling.bounds.zw) -
            max(local - 0.5 * pixel, sampling.bounds.xy),
            vec2<f32>(0.0));
        let coverage = clamp(overlap / pixel, vec2<f32>(0.0), vec2<f32>(1.0));
        return coverage.x * coverage.y;
    }
    let dlocalDx = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.x);
    let dlocalDy = vec2<f32>(sampling.coordinate0.y, sampling.coordinate1.y);
    let outerAlpha = native_rounded_mask_alpha_analytic(
        local, dlocalDx, dlocalDy, sampling.bounds, sampling.cornerRadiiX, sampling.cornerRadiiY);
    if (sampling.options.x < 2.5) {
        return outerAlpha;
    }
    if (sampling.options.x > 3.5) {
        let innerAlpha = native_rounded_mask_alpha_analytic(
            local,
            dlocalDx,
            dlocalDy,
            vec4<f32>(sampling.coordinate0.w, sampling.coordinate1.w, sampling.options.z, sampling.options.w),
            vec4<f32>(0.0),
            vec4<f32>(0.0));
        return outerAlpha * (1.0 - innerAlpha);
    }
    let inset = sampling.options.z;
    let innerAlpha = native_rounded_mask_alpha_analytic(
        local,
        dlocalDx,
        dlocalDy,
        sampling.bounds + vec4<f32>(inset, inset, -inset, -inset),
        max(sampling.cornerRadiiX - vec4<f32>(inset), vec4<f32>(0.0)),
        max(sampling.cornerRadiiY - vec4<f32>(inset), vec4<f32>(0.0)));
    return outerAlpha * (1.0 - innerAlpha);
}

fn sample_inline_analytic_clip_alpha(position: vec2<f32>, renderOrigin: vec2<f32>, clipPacked: u32) -> f32 {
    if (clipPacked == 0u) {
        return 1.0;
    }
    let count = clipPacked >> 24u;
    let base = clipPacked & 0x00FFFFFFu;
    let targetPosition = position + renderOrigin;
    var alpha = 1.0;
    for (var i = 0u; i < count; i = i + 1u) {
        let clip = analyticClips[base + i];
        if (clip.options.x == 6.0) {
            // Exact hardware scissor-rect equivalent in attachment pixel coordinates.
            if (position.x < clip.bounds.x || position.x >= clip.bounds.z ||
                position.y < clip.bounds.y || position.y >= clip.bounds.w) {
                return 0.0;
            }
        } else {
            alpha = alpha * native_analytic_clip_alpha_for(targetPosition, clip) * clip.options.y;
        }
    }
    return alpha;
}
