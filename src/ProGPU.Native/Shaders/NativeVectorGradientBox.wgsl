// Algorithm: Lean split gradient-box fragment/vertex shader using analytic signed-distance box coverage and linear/radial/conical/sweep gradient evaluation.
// Time complexity: O(S) per fragment for S gradient stops (O(1) for solid brushes).
// Space complexity: O(1) per invocation.
// Lean native gradient-box shader split out of Vector.wgsl.
// Keeps the exact Brush and GradientStop ABI from RegisteredMaterialCommon.wgsl
// without compiling hatch, noise, path-gradient, arc, ellipse, spline, shadow, mesh, or path-atlas math.
struct Brush {
    brushType: u32,
    opacity: f32,
    gradientStart: vec2<f32>,
    gradientEnd: vec2<f32>,
    gradientCenter: vec2<f32>,
    gradientRadius: f32,
    stopCount: u32,
    gradientRadiusY: f32,
    spreadMethod: u32,
    colorInterpolationMode: u32,
    stopOffset: u32,
    stopColors0: vec4<f32>,
    stopColors1: vec4<f32>,
    stopColors2: vec4<f32>,
    stopColors3: vec4<f32>,
    stopColors4: vec4<f32>,
    stopColors5: vec4<f32>,
    stopColors6: vec4<f32>,
    stopColors7: vec4<f32>,
    stopOffsets0: vec4<f32>,
    stopOffsets1: vec4<f32>,
    coordinateTransform0: vec4<f32>,
    coordinateTransform1: vec4<f32>,
};

struct GradientStop {
    color: vec4<f32>,
    offset: f32,
};

struct Uniforms {
    projection: mat4x4<f32>,
    mvp: mat4x4<f32>,
    view: mat4x4<f32>,
    canvasSize: vec2<f32>,
    dpiScale: f32,
    pad0: f32,
    renderOrigin: vec2<f32>,
    pad1: vec2<f32>,
};

struct MaskSamplingUniforms {
    coordinate0: vec4<f32>,
    coordinate1: vec4<f32>,
    bounds: vec4<f32>,
    cornerRadiiX: vec4<f32>,
    cornerRadiiY: vec4<f32>,
    options: vec4<f32>,
};

struct MaskChainUniforms {
    masks: array<MaskSamplingUniforms, 3>,
};

@group(0) @binding(0) var<uniform> uniforms: Uniforms;
@group(0) @binding(1) var<storage, read> brushes: array<Brush>;
@group(0) @binding(2) var<storage, read> gradientStops: array<GradientStop>;
@group(2) @binding(0) var maskSampler: sampler;
@group(2) @binding(1) var maskTexture: texture_2d<f32>;
@group(2) @binding(2) var<uniform> maskSampling: MaskSamplingUniforms;
@group(2) @binding(3) var<uniform> maskChain: MaskChainUniforms;

struct VertexInput {
    @location(0) position: vec2<f32>,
    @location(1) color: vec4<f32>,
    @location(2) texCoord: vec2<f32>,
    @location(3) brushIndex: f32,
    @location(4) shapeSize: vec2<f32>,
    @location(5) cornerRadius: f32,
    @location(6) strokeThickness: f32,
    @location(7) shapeType: f32,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) texCoord: vec2<f32>,
    @location(2) brushIndex: f32,
    @location(3) shapeSize: vec2<f32>,
    @location(4) cornerRadius: f32,
    @location(5) shapeType: f32,
};

@vertex
fn vs_gradient_box(input: VertexInput) -> VertexOutput {
    var encodedShapeType = input.shapeType;
    let aliasedEdge = encodedShapeType >= 1000.0;
    if (aliasedEdge) {
        encodedShapeType = encodedShapeType - 1000.0;
    }

    var position = input.position;
    var baseType = encodedShapeType;
    if (encodedShapeType >= 195.0) {
        position = (uniforms.mvp * vec4<f32>(position, 0.0, 1.0)).xy;
        baseType = encodedShapeType - 200.0;
    } else if (encodedShapeType >= 95.0) {
        position = (uniforms.view * vec4<f32>(position, 0.0, 1.0)).xy;
        baseType = encodedShapeType - 100.0;
    }

    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(position, 0.0, 1.0);
    output.color = input.color;
    output.texCoord = input.texCoord;
    output.brushIndex = input.brushIndex;
    output.shapeSize = input.shapeSize;
    output.cornerRadius = input.cornerRadius;
    output.shapeType = select(baseType, baseType + 1000.0, aliasedEdge);
    return output;
}

fn box_distance_gradient(
    coordinate: vec2<f32>,
    halfSize: vec2<f32>,
    cornerRadius: f32) -> vec3<f32> {
    let q = abs(coordinate) - (halfSize - vec2<f32>(cornerRadius));
    let outside = max(q, vec2<f32>(0.0));
    let outsideLength = length(outside);
    let distance = outsideLength + min(max(q.x, q.y), 0.0) - cornerRadius;
    let coordinateSign = select(
        vec2<f32>(-1.0),
        vec2<f32>(1.0),
        coordinate >= vec2<f32>(0.0));
    var gradient: vec2<f32>;
    if (outsideLength > 0.000001) {
        gradient = (outside / outsideLength) * coordinateSign;
    } else {
        gradient = select(
            vec2<f32>(0.0, coordinateSign.y),
            vec2<f32>(coordinateSign.x, 0.0),
            q.x >= q.y);
    }
    return vec3<f32>(distance, gradient);
}

fn transform_brush_coordinate(brush: Brush, coord: vec2<f32>) -> vec2<f32> {
    let p = vec3<f32>(coord, 1.0);
    return vec2<f32>(
        dot(p, brush.coordinateTransform0.xyz),
        dot(p, brush.coordinateTransform1.xyz));
}

fn apply_gradient_spread(t: f32, spreadMethod: u32) -> f32 {
    if (spreadMethod == 4u) {
        return clamp(t, 0.0, 1.0);
    }
    if (spreadMethod == 1u) {
        let period = fract(t * 0.5) * 2.0;
        return select(period, 2.0 - period, period > 1.0);
    }
    if (spreadMethod == 2u) {
        return fract(t);
    }
    return t;
}

fn srgb_to_linear_color(color: vec4<f32>) -> vec3<f32> {
    let rgb = color.rgb;
    let safe = max((rgb + vec3<f32>(0.055)) / 1.055, vec3<f32>(0.0));
    return select(pow(safe, vec3<f32>(2.4)), rgb / 12.92, rgb <= vec3<f32>(0.04045));
}

fn linear_to_srgb_color(color: vec3<f32>) -> vec3<f32> {
    let clamped = max(color, vec3<f32>(0.0));
    let curved = 1.055 * pow(clamped, vec3<f32>(1.0 / 2.4)) - vec3<f32>(0.055);
    let converted = select(curved, clamped * 12.92, clamped <= vec3<f32>(0.0031308));
    let exactEndpoint = (color == vec3<f32>(0.0)) | (color == vec3<f32>(1.0));
    return select(converted, color, exactEndpoint);
}

fn interpolate_gradient_color(brush: Brush, startColor: vec4<f32>, endColor: vec4<f32>, factor: f32) -> vec4<f32> {
    if (brush.colorInterpolationMode == 1u) {
        let linearColor = mix(srgb_to_linear_color(startColor), srgb_to_linear_color(endColor), factor);
        return vec4<f32>(linear_to_srgb_color(linearColor), mix(startColor.a, endColor.a, factor));
    }
    return mix(startColor, endColor, factor);
}

fn sample_gradient_color(brush: Brush, t: f32) -> vec4<f32> {
    let stopCount = brush.stopCount;
    if (stopCount == 0u) {
        return vec4<f32>(0.0, 0.0, 0.0, 0.0);
    }
    if ((brush.spreadMethod & 0x40000000u) != 0u) {
        if (t < 0.0) {
            return brush.stopColors0;
        }
        if (t > 1.0) {
            return brush.stopColors1;
        }
    }
    var previousColor = gradientStops[brush.stopOffset].color;
    var previousOffset = gradientStops[brush.stopOffset].offset;
    var endColor = previousColor;
    var factor = 0.0;
    var found = false;
    var i = 1u;
    loop {
        if (i >= stopCount) {
            break;
        }
        let currentColor = gradientStops[brush.stopOffset + i].color;
        let currentOffset = gradientStops[brush.stopOffset + i].offset;
        if (t < currentOffset) {
            endColor = currentColor;
            factor = clamp((t - previousOffset) / max(currentOffset - previousOffset, 0.0001), 0.0, 1.0);
            found = true;
            break;
        }
        previousColor = currentColor;
        previousOffset = currentOffset;
        i = i + 1u;
    }
    if (found) {
        return interpolate_gradient_color(brush, previousColor, endColor, factor);
    }
    return previousColor;
}

fn solve_two_point_conical_gradient(brush: Brush, coord: vec2<f32>) -> vec2<f32> {
    let centerDelta = brush.gradientCenter - brush.gradientStart;
    let radiusDelta = brush.gradientRadiusY - brush.gradientRadius;
    let point = coord - brush.gradientStart;
    let a = dot(centerDelta, centerDelta) - radiusDelta * radiusDelta;
    let b = -2.0 * (dot(point, centerDelta) + brush.gradientRadius * radiusDelta);
    let c = dot(point, point) - brush.gradientRadius * brush.gradientRadius;

    if (abs(a) < 0.00001) {
        if (abs(b) > 0.00001) {
            let root = -c / b;
            let radius = brush.gradientRadius + root * radiusDelta;
            if (radius >= -0.00001) {
                return vec2<f32>(root, 1.0);
            }
        }
        return vec2<f32>(0.0, 0.0);
    }

    let discriminant = (b * b) - (4.0 * a * c);
    if (discriminant < 0.0) {
        return vec2<f32>(0.0, 0.0);
    }

    let sqrtDiscriminant = sqrt(discriminant);
    let denominator = 2.0 * a;
    let root0 = (-b - sqrtDiscriminant) / denominator;
    let root1 = (-b + sqrtDiscriminant) / denominator;
    let root0Valid = (brush.gradientRadius + root0 * radiusDelta) >= -0.00001;
    let root1Valid = (brush.gradientRadius + root1 * radiusDelta) >= -0.00001;

    if (root0Valid && root1Valid) {
        return vec2<f32>(max(root0, root1), 1.0);
    }
    if (root0Valid) {
        return vec2<f32>(root0, 1.0);
    }
    if (root1Valid) {
        return vec2<f32>(root1, 1.0);
    }
    return vec2<f32>(0.0, 0.0);
}

fn rounded_mask_alpha_local(
    local: vec2<f32>,
    dlocalDx: vec2<f32>,
    dlocalDy: vec2<f32>,
    bounds: vec4<f32>,
    radiiX: vec4<f32>,
    radiiY: vec4<f32>) -> f32 {
    let edgeX = max(bounds.x - local.x, local.x - bounds.z);
    let edgeY = max(bounds.y - local.y, local.y - bounds.w);
    let edge = max(edgeX, edgeY);
    let edgeFw = select(
        abs(dlocalDx.y) + abs(dlocalDy.y),
        abs(dlocalDx.x) + abs(dlocalDy.x),
        edgeX >= edgeY);

    var center = vec2<f32>(0.0);
    var radius = vec2<f32>(0.0);
    var usesCorner = false;
    if (local.x < bounds.x + radiiX.x &&
        local.y < bounds.y + radiiY.x) {
        radius = vec2<f32>(radiiX.x, radiiY.x);
        center = vec2<f32>(bounds.x + radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.y &&
               local.y < bounds.y + radiiY.y) {
        radius = vec2<f32>(radiiX.y, radiiY.y);
        center = vec2<f32>(bounds.z - radius.x, bounds.y + radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x > bounds.z - radiiX.z &&
               local.y > bounds.w - radiiY.z) {
        radius = vec2<f32>(radiiX.z, radiiY.z);
        center = vec2<f32>(bounds.z - radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    } else if (local.x < bounds.x + radiiX.w &&
               local.y > bounds.w - radiiY.w) {
        radius = vec2<f32>(radiiX.w, radiiY.w);
        center = vec2<f32>(bounds.x + radius.x, bounds.w - radius.y);
        usesCorner = all(radius > vec2<f32>(0.0));
    }

    let safeRadius = max(radius, vec2<f32>(0.000001));
    let delta = local - center;
    let ellipsePoint = delta / safeRadius;
    let ellipse = dot(ellipsePoint, ellipsePoint) - 1.0;
    let ellipseGrad = 2.0 * delta / (safeRadius * safeRadius);
    let ellipseFw = abs(dot(ellipseGrad, dlocalDx)) + abs(dot(ellipseGrad, dlocalDy));
    let implicit = select(edge, ellipse, usesCorner);
    let antialiasWidth = max(select(edgeFw, ellipseFw, usesCorner), 0.0001);
    return clamp(0.5 - implicit / antialiasWidth, 0.0, 1.0);
}

fn analytic_rounded_mask_alpha_for(position: vec2<f32>, sampling: MaskSamplingUniforms) -> f32 {
    let local = vec2<f32>(
        dot(vec3<f32>(position, 1.0), sampling.coordinate0.xyz),
        dot(vec3<f32>(position, 1.0), sampling.coordinate1.xyz));
    if (sampling.options.x == 5.0) {
        let pixel = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.y);
        let overlap = max(min(local + 0.5 * pixel, sampling.bounds.zw) -
            max(local - 0.5 * pixel, sampling.bounds.xy), vec2<f32>(0.0));
        let coverage = clamp(overlap / pixel, vec2<f32>(0.0), vec2<f32>(1.0));
        return coverage.x * coverage.y;
    }
    let dlocalDx = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.x);
    let dlocalDy = vec2<f32>(sampling.coordinate0.y, sampling.coordinate1.y);
    let outerAlpha = rounded_mask_alpha_local(
        local, dlocalDx, dlocalDy, sampling.bounds, sampling.cornerRadiiX, sampling.cornerRadiiY);
    if (sampling.options.x < 2.5) {
        return outerAlpha;
    }
    if (sampling.options.x > 3.5) {
        let innerAlpha = rounded_mask_alpha_local(
            local,
            dlocalDx,
            dlocalDy,
            vec4<f32>(sampling.coordinate0.w, sampling.coordinate1.w, sampling.options.z, sampling.options.w),
            vec4<f32>(0.0),
            vec4<f32>(0.0));
        return outerAlpha * (1.0 - innerAlpha);
    }
    let inset = sampling.options.z;
    let innerBounds = sampling.bounds + vec4<f32>(inset, inset, -inset, -inset);
    let innerAlpha = rounded_mask_alpha_local(
        local,
        dlocalDx,
        dlocalDy,
        innerBounds,
        max(sampling.cornerRadiiX - vec4<f32>(inset), vec4<f32>(0.0)),
        max(sampling.cornerRadiiY - vec4<f32>(inset), vec4<f32>(0.0)));
    return outerAlpha * (1.0 - innerAlpha);
}

fn sample_mask_alpha(position: vec2<f32>) -> f32 {
    if (maskSampling.options.x < 0.5) {
        return 1.0;
    }
    let targetPosition = position + uniforms.renderOrigin;
    if (maskSampling.options.x > 1.5) {
        return analytic_rounded_mask_alpha_for(targetPosition, maskSampling) *
            maskSampling.options.y;
    }
    var uv = (targetPosition - maskSampling.coordinate0.xy) * maskSampling.coordinate1.xy;
    if (maskSampling.options.z > 0.5) {
        uv = vec2<f32>(
            dot(vec3<f32>(targetPosition, 1.0), maskSampling.coordinate0.xyz),
            dot(vec3<f32>(targetPosition, 1.0), maskSampling.coordinate1.xyz));
    }
    let sample = textureSample(maskTexture, maskSampler, clamp(uv, vec2<f32>(0.0), vec2<f32>(1.0)));
    let sampled = select(sample.r, sample.a, maskSampling.options.w > 1.5);
    let inside = all(uv >= vec2<f32>(0.0)) && all(uv <= vec2<f32>(1.0));
    let textureOpacity = select(1.0, maskSampling.options.y, maskSampling.options.w > 0.5);
    return select(0.0, sampled * textureOpacity, inside);
}

fn sample_mask_chain_alpha(position: vec2<f32>) -> f32 {
    let targetPosition = position + uniforms.renderOrigin;
    var alpha = 1.0;
    for (var index = 0u; index < 3u; index++) {
        let sampling = maskChain.masks[index];
        if (sampling.options.x > 1.5) {
            alpha *= analytic_rounded_mask_alpha_for(targetPosition, sampling) * sampling.options.y;
        }
    }
    return alpha;
}

fn gradient_box_fs(input: VertexOutput, maskAlpha: f32) -> vec4<f32> {
    let atlasCoordDx = dpdx(input.texCoord);
    let atlasCoordDy = dpdy(input.texCoord);
    var encodedShapeType = input.shapeType;
    let aliasedEdge = encodedShapeType >= 1000.0;
    if (aliasedEdge) {
        encodedShapeType = encodedShapeType - 1000.0;
    }
    let sType = u32(round(encodedShapeType));
    var shapeAlpha: f32;
    if (sType == 0u) {
        let edgeDistance = abs(input.texCoord) - input.shapeSize * 0.5;
        let edgeWidth = max(
            vec2<f32>(
                select(length(vec2<f32>(atlasCoordDx.x, atlasCoordDy.x)), abs(atlasCoordDx.x), atlasCoordDy.x == 0.0),
                select(length(vec2<f32>(atlasCoordDx.y, atlasCoordDy.y)), abs(atlasCoordDy.y), atlasCoordDx.y == 0.0)),
            vec2<f32>(0.0001));
        let antialiasedCoverage = vec2<f32>(1.0) - smoothstep(
            -0.5 * edgeWidth,
            0.5 * edgeWidth,
            edgeDistance);
        let aliasedCoverage = select(
            vec2<f32>(0.0),
            vec2<f32>(1.0),
            edgeDistance <= vec2<f32>(0.0));
        let coverage = select(antialiasedCoverage, aliasedCoverage, aliasedEdge);
        shapeAlpha = coverage.x * coverage.y;
    } else {
        let distanceGradient = box_distance_gradient(
            input.texCoord,
            input.shapeSize * 0.5,
            input.cornerRadius);
        let d = distanceGradient.x;
        let gradient = distanceGradient.yz;
        let gdx = dot(gradient, atlasCoordDx);
        let gdy = dot(gradient, atlasCoordDy);
        let fw = max(
            select(select(length(vec2<f32>(gdx, gdy)), abs(gdx), gdy == 0.0), abs(gdy), gdx == 0.0),
            0.0001);
        let antialiasedAlpha = 1.0 - smoothstep(-0.5 * fw, 0.5 * fw, d);
        let aliasedAlpha = select(0.0, 1.0, d <= 0.0);
        shapeAlpha = select(antialiasedAlpha, aliasedAlpha, aliasedEdge);
    }
    if (shapeAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }

    let brush = brushes[u32(round(input.brushIndex))];
    if (brush.brushType == 0u) {
        return vec4<f32>(input.color.rgb, input.color.a * brush.opacity * shapeAlpha * maskAlpha);
    }

    let evalCoord = input.color.xy + input.texCoord;
    let brushCoord = transform_brush_coordinate(brush, evalCoord);
    var t: f32 = 0.0;
    var gradientCoverage: f32 = 1.0;

    if (brush.brushType == 1u) {
        let gradVec = brush.gradientEnd - brush.gradientStart;
        let lenSq = dot(gradVec, gradVec);
        if (lenSq > 0.0001) {
            t = dot(brushCoord - brush.gradientStart, gradVec) / lenSq;
        }
    } else if (brush.brushType == 2u) {
        let rx = brush.gradientRadius;
        let ry = brush.gradientRadiusY;
        if (rx > 0.0001 || ry > 0.0001) {
            let radii = vec2<f32>(max(rx, 0.0001), max(ry, 0.0001));
            let point = (brushCoord - brush.gradientCenter) / radii;
            let origin = (brush.gradientStart - brush.gradientCenter) / radii;
            let direction = point - origin;
            let a = dot(direction, direction);
            if (a > 0.0001) {
                let b = 2.0 * dot(origin, direction);
                let c = dot(origin, origin) - 1.0;
                let discriminant = max((b * b) - (4.0 * a * c), 0.0);
                let boundary = (-b + sqrt(discriminant)) / (2.0 * a);
                if (boundary > 0.0001) {
                    t = 1.0 / boundary;
                }
            }
        }
    } else if (brush.brushType == 5u) {
        let solution = solve_two_point_conical_gradient(brush, brushCoord);
        t = solution.x;
        gradientCoverage = solution.y;
    } else if (brush.brushType == 6u) {
        let direction = brushCoord - brush.gradientCenter;
        var angleTurns = atan2(direction.y, direction.x) / (2.0 * 3.141592653589793);
        if (angleTurns < 0.0) {
            angleTurns = angleTurns + 1.0;
        }
        let angleDegrees = angleTurns * 360.0;
        let angleSpan = max(brush.gradientStart.y - brush.gradientStart.x, 0.000001);
        t = (angleDegrees - brush.gradientStart.x) / angleSpan;
    }

    var finalColor: vec4<f32>;
    if (gradientCoverage <= 0.0) {
        if ((brush.spreadMethod & 0x80000000u) != 0u) {
            finalColor = vec4<f32>(brush.stopColors0.rgb, brush.stopColors0.a * brush.opacity);
        } else {
            finalColor = vec4<f32>(0.0);
        }
    } else if ((brush.spreadMethod & 0x3fffffffu) == 3u && (t < 0.0 || t > 1.0)) {
        finalColor = vec4<f32>(0.0);
    } else {
        t = apply_gradient_spread(t, brush.spreadMethod & 0x3fffffffu);
        let gradColor = sample_gradient_color(brush, t);
        finalColor = vec4<f32>(gradColor.rgb, gradColor.a * brush.opacity);
    }

    return vec4<f32>(finalColor.rgb, finalColor.a * shapeAlpha * maskAlpha);
}

@fragment
fn fs_gradient_box_unmasked(input: VertexOutput) -> @location(0) vec4<f32> {
    return gradient_box_fs(input, 1.0);
}

@fragment
fn fs_gradient_box_masked(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = gradient_box_fs(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    return color;
}

@fragment
fn fs_gradient_box_masked_premultiplied(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy);
    let color = gradient_box_fs(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    return vec4<f32>(color.rgb * color.a, color.a);
}

@fragment
fn fs_gradient_box_chain(input: VertexOutput) -> @location(0) vec4<f32> {
    let maskAlpha = sample_mask_alpha(input.position.xy) *
        sample_mask_chain_alpha(input.position.xy);
    let color = gradient_box_fs(input, maskAlpha);
    if (maskAlpha <= 0.0) {
        return vec4<f32>(0.0);
    }
    return color;
}
