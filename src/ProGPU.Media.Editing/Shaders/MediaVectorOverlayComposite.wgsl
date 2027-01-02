// Algorithm: Composite a ProGPU.Vector PathAtlas R8 coverage tile onto a video frame using an inverse keyframed 2D affine transform, ProGPU.Vector brush evaluation (solid, linear gradient, radial gradient with spread modes), tint, opacity, and Porter-Duff/separable blend modes.
// Time complexity: O(1) per pixel plus O(log S) or O(S) over bounded gradient stops S (<= 64), O(P) over P destination pixels.
// Space complexity: O(1) shader-private storage plus one shared PathAtlas texture, one 176-byte uniform block, and one read-only gradient-stop storage buffer.

struct VectorOverlayParams {
    // Inverse 2D affine transform mapping destination pixel (x + 0.5, y + 0.5)
    // into unscaled path-local coordinates:
    //   localX = invRow0.x * px + invRow0.y * py + invRow0.z
    //   localY = invRow1.x * px + invRow1.y * py + invRow1.z
    // invRow0.w = rasterScaleX, invRow1.w = rasterScaleY
    invRow0: vec4<f32>,
    invRow1: vec4<f32>,
    // xy = PathInfo.MinX / MinY (in rasterized pixel coordinates)
    // zw = PathInfo.Width / Height (in atlas pixels)
    pathRect: vec4<f32>,
    // xy = PathInfo.X / Y (atlas top-left pixel origin)
    // z = subpixelX, w = subpixelY
    atlasOrigin: vec4<f32>,
    // Solid fill or tint color (straight RGBA)
    tintColor: vec4<f32>,
    // Gradient geometry:
    //   Linear: xy = StartPoint, zw = EndPoint (path-local)
    //   Radial: xy = Center, zw = GradientOrigin (path-local)
    gradGeom0: vec4<f32>,
    // Radial: x = RadiusX, y = RadiusY, z = opacity [0, 1], w = reserved
    gradGeom1: vec4<f32>,
    // 2D affine gradient CoordinateTransform rows (geometry-local -> gradient-local):
    //   gradX = gradTransformRow0.x * localX + gradTransformRow0.y * localY + gradTransformRow0.z
    //   gradY = gradTransformRow1.x * localX + gradTransformRow1.y * localY + gradTransformRow1.z
    gradTransformRow0: vec4<f32>,
    gradTransformRow1: vec4<f32>,
    // x = brushType (0=Solid, 1=LinearGradient, 2=RadialGradient)
    // y = spreadMethod (0=Pad, 1=Reflect, 2=Repeat, 3=Decal)
    // z = stopCount, w = blendMode (0=SrcOver, 1=Multiply, 2=Screen, 3=Overlay, 4=Plus, 5=Darken, 6=Lighten, 7=Difference, 8=SoftLight, 9=HardLight)
    config: vec4<u32>,
    // x = stopOffset, y = colorInterpolationMode (0=SRgb, 1=ScRgb), z = reserved, w = reserved
    extra: vec4<u32>,
};

struct GradientStopGpu {
    color: vec4<f32>,
    // x = offset, yzw = padding
    stopInfo: vec4<f32>,
};

@group(0) @binding(0) var baseTex: texture_2d<f32>;
@group(0) @binding(1) var outputTex: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(2) var pathAtlasTex: texture_2d<f32>;
@group(0) @binding(3) var<uniform> params: VectorOverlayParams;
@group(0) @binding(4) var<storage, read> stops: array<GradientStopGpu>;

fn srgb_to_linear_c(c: f32) -> f32 {
    let v = clamp(c, 0.0, 1.0);
    if (v <= 0.04045) {
        return v / 12.92;
    }
    return pow((v + 0.055) / 1.055, 2.4);
}

fn linear_to_srgb_c(c: f32) -> f32 {
    let v = clamp(c, 0.0, 1.0);
    if (v <= 0.0031308) {
        return v * 12.92;
    }
    return 1.055 * pow(v, 1.0 / 2.4) - 0.055;
}

fn apply_spread(t: f32, spreadMethod: u32) -> vec2<f32> {
    if (spreadMethod == 0u) {
        return vec2<f32>(clamp(t, 0.0, 1.0), 1.0);
    }
    if (spreadMethod == 1u) {
        let absT = abs(t);
        let p = absT - 2.0 * floor(absT * 0.5);
        let reflected = select(2.0 - p, p, p <= 1.0);
        return vec2<f32>(reflected, 1.0);
    }
    if (spreadMethod == 2u) {
        return vec2<f32>(fract(t), 1.0);
    }
    // Decal
    let inside = select(0.0, 1.0, t >= 0.0 && t <= 1.0);
    return vec2<f32>(clamp(t, 0.0, 1.0), inside);
}

fn evaluate_gradient_stops(tRaw: f32, spreadMethod: u32, stopOffset: u32, stopCount: u32, linearInterp: bool) -> vec4<f32> {
    if (stopCount == 0u) {
        return vec4<f32>(1.0);
    }
    let spread = apply_spread(tRaw, spreadMethod);
    if (spread.y <= 0.0) {
        return vec4<f32>(0.0);
    }
    let t = spread.x;
    if (stopCount == 1u) {
        return stops[stopOffset].color;
    }

    let firstStop = stops[stopOffset];
    if (t <= firstStop.stopInfo.x) {
        return firstStop.color;
    }
    let lastStop = stops[stopOffset + stopCount - 1u];
    if (t >= lastStop.stopInfo.x) {
        return lastStop.color;
    }

    var color = lastStop.color;
    for (var i = 0u; i + 1u < stopCount; i = i + 1u) {
        let s0 = stops[stopOffset + i];
        let s1 = stops[stopOffset + i + 1u];
        if (t >= s0.stopInfo.x && t <= s1.stopInfo.x) {
            let span = max(s1.stopInfo.x - s0.stopInfo.x, 1e-6);
            let frac = clamp((t - s0.stopInfo.x) / span, 0.0, 1.0);
            if (linearInterp) {
                let c0 = vec3<f32>(srgb_to_linear_c(s0.color.r), srgb_to_linear_c(s0.color.g), srgb_to_linear_c(s0.color.b));
                let c1 = vec3<f32>(srgb_to_linear_c(s1.color.r), srgb_to_linear_c(s1.color.g), srgb_to_linear_c(s1.color.b));
                let mixedLin = mix(c0, c1, frac);
                color = vec4<f32>(
                    linear_to_srgb_c(mixedLin.r),
                    linear_to_srgb_c(mixedLin.g),
                    linear_to_srgb_c(mixedLin.b),
                    mix(s0.color.a, s1.color.a, frac));
            } else {
                color = mix(s0.color, s1.color, frac);
            }
            break;
        }
    }
    return color;
}

fn evaluate_brush(localPos: vec2<f32>) -> vec4<f32> {
    let brushType = params.config.x;
    if (brushType == 0u) {
        return params.tintColor;
    }

    let spreadMethod = params.config.y;
    let stopCount = params.config.z;
    let stopOffset = params.extra.x;
    let linearInterp = params.extra.y != 0u;
    let gradPos = vec2<f32>(
        params.gradTransformRow0.x * localPos.x + params.gradTransformRow0.y * localPos.y + params.gradTransformRow0.z,
        params.gradTransformRow1.x * localPos.x + params.gradTransformRow1.y * localPos.y + params.gradTransformRow1.z);

    var brushColor = vec4<f32>(1.0);
    if (brushType == 1u) {
        let startPt = params.gradGeom0.xy;
        let endPt = params.gradGeom0.zw;
        let axis = endPt - startPt;
        let denom = max(dot(axis, axis), 1e-6);
        let t = dot(gradPos - startPt, axis) / denom;
        brushColor = evaluate_gradient_stops(t, spreadMethod, stopOffset, stopCount, linearInterp);
    } else if (brushType == 2u) {
        let center = params.gradGeom0.xy;
        let origin = params.gradGeom0.zw;
        let radii = vec2<f32>(max(params.gradGeom1.x, 1e-5), max(params.gradGeom1.y, 1e-5));
        let p = (gradPos - center) / radii;
        var f = (origin - center) / radii;
        let fSq = dot(f, f);
        var t = 0.0;
        if (fSq <= 1e-8) {
            t = length(p);
        } else {
            let fLen = sqrt(fSq);
            if (fLen > 0.999) {
                f = f * (0.999 / fLen);
            }
            let v = p - f;
            let a = dot(v, v);
            if (a > 1e-10) {
                let b = dot(f, v);
                let c = dot(f, f) - 1.0;
                let disc = max(b * b - a * c, 0.0);
                let s = (-b + sqrt(disc)) / a;
                t = 1.0 / max(s, 1e-6);
            }
        }
        brushColor = evaluate_gradient_stops(t, spreadMethod, stopOffset, stopCount, linearInterp);
    }
    return brushColor * params.tintColor;
}

fn sample_path_coverage(localPos: vec2<f32>) -> f32 {
    let scale = vec2<f32>(params.invRow0.w, params.invRow1.w);
    let tileW = params.pathRect.z;
    let tileH = params.pathRect.w;
    if (tileW <= 0.0 || tileH <= 0.0) {
        return 0.0;
    }

    // Map path-local coordinate into rasterized tile pixel coordinates
    let tilePos = localPos * scale - params.pathRect.xy + params.atlasOrigin.zw;
    if (tilePos.x < -0.5 || tilePos.y < -0.5 || tilePos.x >= tileW + 0.5 || tilePos.y >= tileH + 0.5) {
        return 0.0;
    }

    // Bilinear sample strictly clamped inside the path's own atlas tile
    let samplePos = tilePos - vec2<f32>(0.5);
    let p0 = vec2<i32>(floor(samplePos));
    let frac = samplePos - vec2<f32>(p0);
    let tileMax = vec2<i32>(i32(tileW) - 1, i32(tileH) - 1);
    let origin = vec2<i32>(i32(params.atlasOrigin.x), i32(params.atlasOrigin.y));

    let c00 = select(0.0, textureLoad(pathAtlasTex, origin + clamp(p0, vec2<i32>(0), tileMax), 0).r,
        p0.x >= 0 && p0.y >= 0 && p0.x <= tileMax.x && p0.y <= tileMax.y);
    let p10 = p0 + vec2<i32>(1, 0);
    let c10 = select(0.0, textureLoad(pathAtlasTex, origin + clamp(p10, vec2<i32>(0), tileMax), 0).r,
        p10.x >= 0 && p10.y >= 0 && p10.x <= tileMax.x && p10.y <= tileMax.y);
    let p01 = p0 + vec2<i32>(0, 1);
    let c01 = select(0.0, textureLoad(pathAtlasTex, origin + clamp(p01, vec2<i32>(0), tileMax), 0).r,
        p01.x >= 0 && p01.y >= 0 && p01.x <= tileMax.x && p01.y <= tileMax.y);
    let p11 = p0 + vec2<i32>(1, 1);
    let c11 = select(0.0, textureLoad(pathAtlasTex, origin + clamp(p11, vec2<i32>(0), tileMax), 0).r,
        p11.x >= 0 && p11.y >= 0 && p11.x <= tileMax.x && p11.y <= tileMax.y);

    let top = mix(c00, c10, frac.x);
    let bot = mix(c01, c11, frac.x);
    return clamp(mix(top, bot, frac.y), 0.0, 1.0);
}

fn blend_channel_overlay(dst: f32, src: f32) -> f32 {
    if (dst <= 0.5) {
        return 2.0 * dst * src;
    }
    return 1.0 - 2.0 * (1.0 - dst) * (1.0 - src);
}

fn blend_channel_soft_light(dst: f32, src: f32) -> f32 {
    if (src <= 0.5) {
        return dst - (1.0 - 2.0 * src) * dst * (1.0 - dst);
    }
    let d = select(sqrt(dst), ((16.0 * dst - 12.0) * dst + 4.0) * dst, dst <= 0.25);
    return dst + (2.0 * src - 1.0) * (d - dst);
}

fn blend_rgb(dst: vec3<f32>, src: vec3<f32>, mode: u32) -> vec3<f32> {
    if (mode == 1u) {
        return dst * src;
    }
    if (mode == 2u) {
        return 1.0 - (1.0 - dst) * (1.0 - src);
    }
    if (mode == 3u) {
        return vec3<f32>(
            blend_channel_overlay(dst.r, src.r),
            blend_channel_overlay(dst.g, src.g),
            blend_channel_overlay(dst.b, src.b));
    }
    if (mode == 4u) {
        return min(dst + src, vec3<f32>(1.0));
    }
    if (mode == 5u) {
        return min(dst, src);
    }
    if (mode == 6u) {
        return max(dst, src);
    }
    if (mode == 7u) {
        return abs(dst - src);
    }
    if (mode == 8u) {
        return vec3<f32>(
            blend_channel_soft_light(dst.r, src.r),
            blend_channel_soft_light(dst.g, src.g),
            blend_channel_soft_light(dst.b, src.b));
    }
    if (mode == 9u) {
        return vec3<f32>(
            blend_channel_overlay(src.r, dst.r),
            blend_channel_overlay(src.g, dst.g),
            blend_channel_overlay(src.b, dst.b));
    }
    return src;
}

@compute @workgroup_size(16, 16)
fn cs_main(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let p = vec2<i32>(id.xy);
    let dst = textureLoad(baseTex, p, 0);
    let px = f32(id.x) + 0.5;
    let py = f32(id.y) + 0.5;
    let localPos = vec2<f32>(
        params.invRow0.x * px + params.invRow0.y * py + params.invRow0.z,
        params.invRow1.x * px + params.invRow1.y * py + params.invRow1.z);

    let coverage = sample_path_coverage(localPos);
    if (coverage <= 0.0) {
        textureStore(outputTex, p, dst);
        return;
    }

    let brush = evaluate_brush(localPos);
    let srcAlpha = clamp(brush.a * coverage * params.gradGeom1.z, 0.0, 1.0);
    if (srcAlpha <= 0.0) {
        textureStore(outputTex, p, dst);
        return;
    }

    let srcRgb = clamp(brush.rgb, vec3<f32>(0.0), vec3<f32>(1.0));
    let blendMode = params.config.w;
    var outRgb: vec3<f32>;
    var outAlpha: f32;

    if (blendMode == 4u) {
        // Straight-alpha additive Plus blend
        outAlpha = clamp(dst.a + srcAlpha, 0.0, 1.0);
        if (outAlpha > 1e-5) {
            outRgb = (dst.rgb * dst.a + srcRgb * srcAlpha) / outAlpha;
        } else {
            outRgb = vec3<f32>(0.0);
        }
    } else {
        let blended = blend_rgb(dst.rgb, srcRgb, blendMode);
        // Straight-alpha Porter-Duff compositing with separable blend function
        let composedRgb = (1.0 - dst.a) * srcRgb + dst.a * blended;
        outAlpha = srcAlpha + dst.a * (1.0 - srcAlpha);
        if (outAlpha > 1e-5) {
            outRgb = (composedRgb * srcAlpha + dst.rgb * dst.a * (1.0 - srcAlpha)) / outAlpha;
        } else {
            outRgb = vec3<f32>(0.0);
        }
    }

    textureStore(outputTex, p, vec4<f32>(clamp(outRgb, vec3<f32>(0.0), vec3<f32>(1.0)), clamp(outAlpha, 0.0, 1.0)));
}
