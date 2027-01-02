// Algorithm: Single-pass color-managed image and planar YUV (NV12 / P010) effect shader
//            supporting perspective spherical projection, bounded 2D Gaussian blur,
//            electro-optical decoding (Linear, sRGB, BT.709, Gamma 2.2/2.4/2.6, ST.2084 PQ,
//            BT.2100 HLG), 3x3 linear gamut conversion, linear-light or perceptual grading,
//            4x5 affine color matrix, soft gamut compression, seven HDR tone mapping
//            operators (Reinhard, Extended Reinhard, ACES Filmic, AgX, Khronos PBR Neutral,
//            Hable Filmic, ITU-R BT.2390 EETF), target OETF encoding, and affine analytic
//            or texture mask composition without clamping extended FP16 HDR outputs.
// Time complexity: O(1) per vertex and fragment (blur radius clamped to 5; mask chain fixed at 3).
// Space complexity: O(1) shader-private storage, one 432-byte uniform block, up to 2 source planes,
//                   and at most 1 texture mask sample.

struct VSUniforms {
    projection: mat4x4<f32>,
    mvp: mat4x4<f32>,
    view: mat4x4<f32>,
    canvasSize: vec2<f32>,
    dpiScale: f32,
    boundedSourcePass: f32,
    renderOrigin: vec2<f32>,
    pad1: vec2<f32>,
};

@group(0) @binding(0) var<uniform> uniforms: VSUniforms;

struct ColorManagedEffectUniforms {
    colorMatrixRed: vec4<f32>,
    colorMatrixGreen: vec4<f32>,
    colorMatrixBlue: vec4<f32>,
    colorMatrixAlpha: vec4<f32>,
    colorMatrixOffset: vec4<f32>,
    effects0: vec4<f32>,
    effects1: vec4<f32>,
    texture0: vec4<f32>,
    flags0: vec4<f32>,
    yuvRange: vec4<f32>,
    yuvRed: vec4<f32>,
    yuvGreen: vec4<f32>,
    yuvBlue: vec4<f32>,
    spherical0: vec4<f32>,
    sphericalUvRect: vec4<f32>,
    sphericalRotation0: vec4<f32>,
    sphericalRotation1: vec4<f32>,
    sphericalRotation2: vec4<f32>,
    // Color management extension block (9 x vec4 = 144 bytes; total = 432 bytes)
    // x: sourceTransfer, y: targetTransfer, z: toneOperator, w: gamutMode
    cmModes: vec4<f32>,
    // x: exposureScale, y: whitePoint, z: clampOutput01, w: linearEffects
    cmGrading: vec4<f32>,
    // x: srcPaperWhiteNits, y: srcPeakNits, z: dstPaperWhiteNits, w: dstPeakNits
    cmLum0: vec4<f32>,
    // x: minDstNits, y: linearOutScale, z: srcHlgGamma, w: dstHlgGamma
    cmLum1: vec4<f32>,
    cmGamutRow0: vec4<f32>,
    cmGamutRow1: vec4<f32>,
    cmGamutRow2: vec4<f32>,
    cmLumaWeights: vec4<f32>,
    // x: toneContrast, y: toneSaturation, z: reserved, w: reserved
    cmToneGrading: vec4<f32>,
};

@group(1) @binding(0) var<uniform> effect: ColorManagedEffectUniforms;

@group(2) @binding(0) var texSampler: sampler;
@group(2) @binding(1) var texTexture: texture_2d<f32>;
@group(2) @binding(2) var chromaTexture: texture_2d<f32>;

@group(3) @binding(0) var maskSampler: sampler;
@group(3) @binding(1) var maskTexture: texture_2d<f32>;

struct MaskSamplingUniforms {
    coordinate0: vec4<f32>,
    coordinate1: vec4<f32>,
    bounds: vec4<f32>,
    cornerRadiiX: vec4<f32>,
    cornerRadiiY: vec4<f32>,
    options: vec4<f32>,
};

@group(3) @binding(2) var<uniform> maskSampling: MaskSamplingUniforms;

struct MaskChainUniforms {
    masks: array<MaskSamplingUniforms, 3>,
};

@group(3) @binding(3) var<uniform> maskChain: MaskChainUniforms;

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
    let ellipseFw = abs(dot(ellipseGrad, dlocalDx)) + abs(dot(ellipseGrad, dlocalDy));
    let implicit = select(edge, ellipse, usesCorner);
    let antialiasWidth = max(select(edgeFw, ellipseFw, usesCorner), 0.0001);
    return clamp(0.5 - implicit / antialiasWidth, 0.0, 1.0);
}

fn analytic_rounded_mask_alpha_for(position: vec2<f32>, sampling: MaskSamplingUniforms) -> f32 {
    let local = vec2<f32>(
        dot(vec3<f32>(position, 1.0), sampling.coordinate0.xyz),
        dot(vec3<f32>(position, 1.0), sampling.coordinate1.xyz));
    let dlocalDx = vec2<f32>(sampling.coordinate0.x, sampling.coordinate1.x);
    let dlocalDy = vec2<f32>(sampling.coordinate0.y, sampling.coordinate1.y);
    let outerAlpha = rounded_mask_alpha_local(local, dlocalDx, dlocalDy, sampling.bounds, sampling.cornerRadiiX, sampling.cornerRadiiY);
    if (sampling.options.x < 2.5) {
        return outerAlpha;
    }
    if (sampling.options.x > 3.5) {
        let innerAlpha = rounded_mask_alpha_local(
            local, dlocalDx, dlocalDy,
            vec4<f32>(sampling.coordinate0.w, sampling.coordinate1.w, sampling.options.z, sampling.options.w),
            vec4<f32>(0.0), vec4<f32>(0.0));
        return outerAlpha * (1.0 - innerAlpha);
    }
    let inset = sampling.options.z;
    let innerAlpha = rounded_mask_alpha_local(
        local, dlocalDx, dlocalDy,
        sampling.bounds + vec4<f32>(inset, inset, -inset, -inset),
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
        return analytic_rounded_mask_alpha_for(targetPosition, maskSampling) * maskSampling.options.y;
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

struct VertexInput {
    @location(0) position: vec2<f32>,
    @location(1) color: vec4<f32>,
    @location(2) texCoord: vec2<f32>,
};

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) color: vec4<f32>,
    @location(1) texCoord: vec2<f32>,
};

@vertex
fn vs_main(input: VertexInput) -> VertexOutput {
    var output: VertexOutput;
    output.position = uniforms.projection * vec4<f32>(input.position, 0.0, 1.0);
    output.color = input.color;
    output.texCoord = input.texCoord;
    return output;
}

fn signed_pow(x: f32, exponent: f32) -> f32 {
    let a = abs(x);
    if (a == 0.0) { return 0.0; }
    return select(-1.0, 1.0, x >= 0.0) * pow(a, exponent);
}

fn srgb_to_linear_ch(c: f32) -> f32 {
    let a = abs(c);
    let r = select(pow((a + 0.055) / 1.055, 2.4), a / 12.92, a <= 0.04045);
    return select(-r, r, c >= 0.0);
}

fn linear_to_srgb_ch(c: f32) -> f32 {
    let a = abs(c);
    let r = select(1.055 * pow(a, 1.0 / 2.4) - 0.055, a * 12.92, a <= 0.0031308);
    return select(-r, r, c >= 0.0);
}

fn bt709_to_linear_ch(c: f32) -> f32 {
    let a = abs(c);
    let r = select(pow((a + 0.099296827) / 1.099296827, 1.0 / 0.45), a / 4.5, a < 0.081242858);
    return select(-r, r, c >= 0.0);
}

fn linear_to_bt709_ch(c: f32) -> f32 {
    let a = abs(c);
    let r = select(1.099296827 * pow(a, 0.45) - 0.099296827, a * 4.5, a < 0.018053969);
    return select(-r, r, c >= 0.0);
}

fn pq_to_linear_nits(pq: vec3<f32>) -> vec3<f32> {
    let v = clamp(pq, vec3<f32>(0.0), vec3<f32>(1.0));
    let vp = pow(v, vec3<f32>(1.0 / 78.84375));
    let num = max(vp - vec3<f32>(0.8359375), vec3<f32>(0.0));
    let den = max(vec3<f32>(18.8515625) - 18.6875 * vp, vec3<f32>(0.000001));
    return pow(num / den, vec3<f32>(1.0 / 0.1593017578125)) * 10000.0;
}

fn linear_nits_to_pq(nits: vec3<f32>) -> vec3<f32> {
    let y = clamp(nits / 10000.0, vec3<f32>(0.0), vec3<f32>(1.0));
    let ym1 = pow(y, vec3<f32>(0.1593017578125));
    return pow((vec3<f32>(0.8359375) + 18.8515625 * ym1) / (vec3<f32>(1.0) + 18.6875 * ym1), vec3<f32>(78.84375));
}

fn hlg_inv_oetf_ch(v_in: f32) -> f32 {
    let v = max(v_in, 0.0);
    if (v <= 0.5) { return (v * v) / 3.0; }
    return (exp((v - 0.55991073) / 0.17883277) + 0.28466892) / 12.0;
}

fn hlg_oetf_ch(v_in: f32) -> f32 {
    let v = max(v_in, 0.0);
    if (v <= 1.0 / 12.0) { return sqrt(3.0 * v); }
    return 0.17883277 * log(max(12.0 * v - 0.28466892, 0.000001)) + 0.55991073;
}

fn decode_eotf(rgb: vec3<f32>, kind: u32) -> vec3<f32> {
    if (kind == 0u) { return rgb; }
    if (kind == 1u) { return vec3<f32>(srgb_to_linear_ch(rgb.r), srgb_to_linear_ch(rgb.g), srgb_to_linear_ch(rgb.b)); }
    if (kind == 2u) { return vec3<f32>(bt709_to_linear_ch(rgb.r), bt709_to_linear_ch(rgb.g), bt709_to_linear_ch(rgb.b)); }
    if (kind == 3u) { return vec3<f32>(signed_pow(rgb.r, 2.2), signed_pow(rgb.g, 2.2), signed_pow(rgb.b, 2.2)); }
    if (kind == 4u) { return vec3<f32>(signed_pow(rgb.r, 2.4), signed_pow(rgb.g, 2.4), signed_pow(rgb.b, 2.4)); }
    if (kind == 5u) { return vec3<f32>(signed_pow(rgb.r, 2.6), signed_pow(rgb.g, 2.6), signed_pow(rgb.b, 2.6)); }
    if (kind == 6u) {
        return pq_to_linear_nits(rgb) / max(effect.cmLum0.x, 1.0);
    }
    if (kind == 7u) {
        let e = vec3<f32>(hlg_inv_oetf_ch(rgb.r), hlg_inv_oetf_ch(rgb.g), hlg_inv_oetf_ch(rgb.b));
        let ys = max(dot(e, vec3<f32>(0.2627002, 0.6779981, 0.0593017)), 0.0);
        let gamma = max(effect.cmLum1.z, 1.0);
        let gain = select(0.0, pow(ys, gamma - 1.0), ys > 0.0);
        return e * ((max(effect.cmLum0.y, 1.0) / max(effect.cmLum0.x, 1.0)) * gain);
    }
    return rgb;
}

fn encode_oetf(linear: vec3<f32>, kind: u32) -> vec3<f32> {
    if (kind == 0u) { return linear * effect.cmLum1.y; }
    if (kind == 1u) { return vec3<f32>(linear_to_srgb_ch(linear.r), linear_to_srgb_ch(linear.g), linear_to_srgb_ch(linear.b)); }
    if (kind == 2u) { return vec3<f32>(linear_to_bt709_ch(linear.r), linear_to_bt709_ch(linear.g), linear_to_bt709_ch(linear.b)); }
    if (kind == 3u) { return vec3<f32>(signed_pow(linear.r, 1.0 / 2.2), signed_pow(linear.g, 1.0 / 2.2), signed_pow(linear.b, 1.0 / 2.2)); }
    if (kind == 4u) { return vec3<f32>(signed_pow(linear.r, 1.0 / 2.4), signed_pow(linear.g, 1.0 / 2.4), signed_pow(linear.b, 1.0 / 2.4)); }
    if (kind == 5u) { return vec3<f32>(signed_pow(linear.r, 1.0 / 2.6), signed_pow(linear.g, 1.0 / 2.6), signed_pow(linear.b, 1.0 / 2.6)); }
    if (kind == 6u) {
        return linear_nits_to_pq(max(linear, vec3<f32>(0.0)) * max(effect.cmLum0.z, 1.0));
    }
    if (kind == 7u) {
        let norm = max(linear * (max(effect.cmLum0.z, 1.0) / max(effect.cmLum0.w, 1.0)), vec3<f32>(0.0));
        let yd = dot(norm, vec3<f32>(0.2627002, 0.6779981, 0.0593017));
        let gamma = max(effect.cmLum1.w, 1.0);
        let invGain = select(0.0, pow(yd, (1.0 - gamma) / gamma), yd > 0.000000000001);
        let e = norm * invGain;
        return vec3<f32>(hlg_oetf_ch(e.r), hlg_oetf_ch(e.g), hlg_oetf_ch(e.b));
    }
    return linear;
}

fn cm_gamut_map(rgb: vec3<f32>, mode: u32, lumaWeights: vec3<f32>) -> vec3<f32> {
    if (mode == 0u) { return rgb; }
    if (mode == 1u) { return max(rgb, vec3<f32>(0.0)); }
    let minCh = min(rgb.r, min(rgb.g, rgb.b));
    if (minCh >= 0.0) { return rgb; }
    let luma = max(dot(rgb, lumaWeights), 0.0);
    if (luma <= 0.000001) { return max(rgb, vec3<f32>(0.0)); }
    let denom = luma - minCh;
    let t = select(1.0, clamp(-minCh / denom, 0.0, 1.0), denom > 0.000001);
    return max(mix(rgb, vec3<f32>(luma), t), vec3<f32>(0.0));
}

fn cm_agx_contrast(x: vec3<f32>) -> vec3<f32> {
    let x2 = x * x;
    let x4 = x2 * x2;
    return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}

fn cm_hable(x: vec3<f32>) -> vec3<f32> {
    return ((x * (0.15 * x + vec3<f32>(0.05)) + vec3<f32>(0.004)) /
            (x * (0.15 * x + vec3<f32>(0.50)) + vec3<f32>(0.06))) - vec3<f32>(0.02 / 0.30);
}

fn cm_tone_map(c: vec3<f32>, op: u32, lumaWeights: vec3<f32>) -> vec3<f32> {
    if (op == 0u) { return c; }
    let paperWhite = max(effect.cmLum0.z, 1.0);
    let dstPeak = max(effect.cmLum0.w, paperWhite);
    let headroom = max(dstPeak / paperWhite, 1.0);
    let pos = max(c, vec3<f32>(0.0));

    if (op == 1u) {
        let luma = dot(pos, lumaWeights);
        if (luma <= 0.000001) { return vec3<f32>(0.0); }
        return pos * ((luma / (1.0 + luma / headroom)) / luma);
    }
    if (op == 2u) {
        let luma = dot(pos, lumaWeights);
        if (luma <= 0.000001) { return vec3<f32>(0.0); }
        let lNorm = luma / headroom;
        let w = max(effect.cmGrading.y, 1.001);
        let mapped = headroom * (lNorm * (1.0 + lNorm / (w * w)) / (1.0 + lNorm));
        return pos * (mapped / luma);
    }
    if (op == 3u) {
        let norm = pos / headroom;
        let v = vec3<f32>(
            0.59719 * norm.r + 0.35458 * norm.g + 0.04823 * norm.b,
            0.07600 * norm.r + 0.90834 * norm.g + 0.01566 * norm.b,
            0.02840 * norm.r + 0.13383 * norm.g + 0.83777 * norm.b);
        let a = v * (v + vec3<f32>(0.0245786)) - vec3<f32>(0.000090537);
        let b = v * (0.983729 * v + vec3<f32>(0.4329510)) + vec3<f32>(0.238081);
        let rrt = a / b;
        let mapped = vec3<f32>(
            1.60475 * rrt.r - 0.53108 * rrt.g - 0.07367 * rrt.b,
            -0.10208 * rrt.r + 1.10813 * rrt.g - 0.00605 * rrt.b,
            -0.00327 * rrt.r - 0.07276 * rrt.g + 1.07602 * rrt.b);
        return clamp(mapped, vec3<f32>(0.0), vec3<f32>(1.0)) * headroom;
    }
    if (op == 4u) {
        let norm = pos / headroom;
        var val = vec3<f32>(
            0.842479062253094 * norm.r + 0.0784335999999992 * norm.g + 0.0792237451477643 * norm.b,
            0.0423282422610123 * norm.r + 0.878468636469772 * norm.g + 0.0791661274605434 * norm.b,
            0.0423756549057051 * norm.r + 0.0784336 * norm.g + 0.879142973793104 * norm.b);
        val = max(val, vec3<f32>(0.0000000001));
        val = clamp((log2(val) - vec3<f32>(-12.47393)) / (4.026069 - (-12.47393)), vec3<f32>(0.0), vec3<f32>(1.0));
        val = cm_agx_contrast(val);
        val = vec3<f32>(
            1.19687900512017 * val.r - 0.0980208811401368 * val.g - 0.0990297440797205 * val.b,
            -0.0528968517574562 * val.r + 1.15190312990417 * val.g - 0.0989611768448433 * val.b,
            -0.0529716355144438 * val.r - 0.0980434501171241 * val.g + 1.15107367264116 * val.b);
        return pow(clamp(val, vec3<f32>(0.0), vec3<f32>(1.0)), vec3<f32>(2.2)) * headroom;
    }
    if (op == 5u) {
        var color = pos / headroom;
        let x = min(color.r, min(color.g, color.b));
        let offset = select(0.04, x - 6.25 * x * x, x < 0.08);
        color = color - vec3<f32>(offset);
        let peak = max(color.r, max(color.g, color.b));
        if (peak < 0.76) { return max(color, vec3<f32>(0.0)) * headroom; }
        let d = 0.24;
        let newPeak = 1.0 - d * d / (peak + d - 0.76);
        color = color * (newPeak / peak);
        let g = 1.0 - 1.0 / (0.15 * (peak - newPeak) + 1.0);
        return max(mix(color, vec3<f32>(newPeak), g), vec3<f32>(0.0)) * headroom;
    }
    if (op == 6u) {
        let norm = pos / headroom;
        let w = max(effect.cmGrading.y, 1.001);
        let invWhite = 1.0 / cm_hable(vec3<f32>(w)).x;
        return max(cm_hable(norm) * invWhite, vec3<f32>(0.0)) * headroom;
    }
    if (op == 7u) {
        let luma = dot(pos, lumaWeights);
        if (luma <= 0.000001) { return vec3<f32>(0.0); }
        let srcPeak = max(effect.cmLum0.y, dstPeak);
        let minNits = clamp(effect.cmLum1.x, 0.0, dstPeak * 0.1);
        let lumaNits = luma * paperWhite;
        if (srcPeak <= dstPeak + 0.001) {
            return pos * (min(lumaNits, dstPeak) / max(lumaNits, 0.000001));
        }
        let lb = linear_nits_to_pq(vec3<f32>(minNits)).x;
        let lw = linear_nits_to_pq(vec3<f32>(srcPeak)).x;
        let maxLum = linear_nits_to_pq(vec3<f32>(dstPeak)).x;
        let pqRange = max(lw - lb, 0.000001);
        let maxLumNorm = clamp((maxLum - lb) / pqRange, 0.01, 1.0);
        let ks = 1.5 * maxLumNorm - 0.5;
        let e1 = clamp((linear_nits_to_pq(vec3<f32>(lumaNits)).x - lb) / pqRange, 0.0, 1.0);
        var e2 = e1;
        if (e1 >= ks) {
            let t = clamp((e1 - ks) / max(1.0 - ks, 0.000001), 0.0, 1.0);
            let t2 = t * t;
            let t3 = t2 * t;
            e2 = (2.0 * t3 - 3.0 * t2 + 1.0) * ks + (t3 - 2.0 * t2 + t) * (1.0 - ks) + (-2.0 * t3 + 3.0 * t2) * maxLumNorm;
        }
        let mappedNits = pq_to_linear_nits(vec3<f32>(e2 * pqRange + lb)).x;
        return pos * (mappedNits / max(lumaNits, 0.000001));
    }
    return c;
}

fn sample_source(texCoord: vec2<f32>) -> vec4<f32> {
    if (effect.flags0.x > 0.5) {
        let rawY = textureSample(texTexture, texSampler, texCoord).r;
        let rawChroma = textureSample(chromaTexture, texSampler, texCoord).rg;
        let components = vec3<f32>(
            (rawY - effect.yuvRange.x) * effect.yuvRange.y,
            (rawChroma.x - effect.yuvRange.z) * effect.yuvRange.w,
            (rawChroma.y - effect.yuvRange.z) * effect.yuvRange.w);
        return vec4<f32>(
            dot(components, effect.yuvRed.xyz),
            dot(components, effect.yuvGreen.xyz),
            dot(components, effect.yuvBlue.xyz),
            1.0);
    }
    return textureSample(texTexture, texSampler, texCoord);
}

fn project_source_coordinate(texCoord: vec2<f32>) -> vec2<f32> {
    if (effect.spherical0.x < 0.5) { return texCoord; }
    let localCoordinate = (texCoord - effect.sphericalUvRect.xy) / max(effect.sphericalUvRect.zw, vec2<f32>(0.000001));
    let output = vec2<f32>(localCoordinate.x * 2.0 - 1.0, 1.0 - localCoordinate.y * 2.0);
    let tanHalfHorizontal = tan(effect.spherical0.y * 0.5);
    let tanHalfVertical = tanHalfHorizontal / max(effect.spherical0.z, 0.000001);
    let viewRay = normalize(vec3<f32>(output.x * tanHalfHorizontal, output.y * tanHalfVertical, 1.0));
    let direction = normalize(vec3<f32>(
        dot(viewRay, effect.sphericalRotation0.xyz),
        dot(viewRay, effect.sphericalRotation1.xyz),
        dot(viewRay, effect.sphericalRotation2.xyz)));
    let longitude = atan2(direction.x, direction.z);
    let latitude = asin(clamp(direction.y, -1.0, 1.0));
    let equirectangular = vec2<f32>(0.5 + longitude * 0.15915494309189535, 0.5 - latitude * 0.3183098861837907);
    return effect.sphericalUvRect.xy + equirectangular * effect.sphericalUvRect.zw;
}

fn render_color_managed_effect(input: VertexOutput, maskAlpha: f32) -> vec4<f32> {
    var color = vec4<f32>(0.0);
    let sourceCoordinate = project_source_coordinate(input.texCoord);

    let sigma = effect.effects1.z;
    if (sigma > 0.01) {
        let texSize = vec2<f32>(textureDimensions(texTexture));
        let texel = vec2<f32>(1.0) / texSize;
        var totalWeight = 0.0;
        let radius = i32(clamp(sigma * 2.0, 1.0, 5.0));
        for (var dy = -radius; dy <= radius; dy = dy + 1) {
            for (var dx = -radius; dx <= radius; dx = dx + 1) {
                let offset = vec2<f32>(f32(dx), f32(dy)) * texel;
                let weight = exp(-f32(dx * dx + dy * dy) / (2.0 * sigma * sigma));
                color = color + sample_source(sourceCoordinate + offset) * weight;
                totalWeight = totalWeight + weight;
            }
        }
        color = color / totalWeight;
    } else {
        color = sample_source(sourceCoordinate);
    }

    var straightColor = color;
    if (effect.texture0.z > 0.5) {
        if (straightColor.a > 0.00001) {
            straightColor = vec4<f32>(straightColor.rgb / straightColor.a, straightColor.a);
        } else {
            straightColor = vec4<f32>(0.0);
        }
    }

    let srcTransfer = u32(effect.cmModes.x + 0.5);
    let dstTransfer = u32(effect.cmModes.y + 0.5);
    let toneOp = u32(effect.cmModes.z + 0.5);
    let gamutMode = u32(effect.cmModes.w + 0.5);
    let lumaWeights = effect.cmLumaWeights.xyz;

    // 1. Decode source EOTF -> linear working light, transform gamut primaries, apply linear exposure
    var rgb = decode_eotf(straightColor.rgb, srcTransfer);
    rgb = vec3<f32>(
        dot(rgb, effect.cmGamutRow0.xyz),
        dot(rgb, effect.cmGamutRow1.xyz),
        dot(rgb, effect.cmGamutRow2.xyz));
    rgb = rgb * effect.cmGrading.x;

    // 2. Apply image adjustments (brightness, contrast, saturation, grayscale, sepia, invert, colorMatrix)
    rgb = rgb + vec3<f32>(effect.effects0.x);
    let pivot = select(0.5, 0.18, effect.cmGrading.w > 0.5);
    rgb = (rgb - vec3<f32>(pivot)) * effect.effects0.y + vec3<f32>(pivot);

    let luminance = dot(rgb, lumaWeights);
    rgb = mix(vec3<f32>(luminance), rgb, effect.effects0.z);
    rgb = mix(rgb, vec3<f32>(luminance), effect.effects0.w);

    let sepiaColor = vec3<f32>(
        rgb.r * 0.393 + rgb.g * 0.769 + rgb.b * 0.189,
        rgb.r * 0.349 + rgb.g * 0.686 + rgb.b * 0.168,
        rgb.r * 0.272 + rgb.g * 0.534 + rgb.b * 0.131);
    rgb = mix(rgb, sepiaColor, effect.effects1.x);
    rgb = mix(rgb, vec3<f32>(1.0) - rgb, effect.effects1.y);

    straightColor = vec4<f32>(rgb, straightColor.a);
    if (effect.flags0.w > 0.5) {
        let maskLuminance = dot(straightColor.rgb, lumaWeights);
        straightColor = vec4<f32>(0.0, 0.0, 0.0, maskLuminance * straightColor.a);
    }
    if (effect.flags0.z > 0.5) {
        let matrixSource = straightColor;
        straightColor = vec4<f32>(
            dot(matrixSource, effect.colorMatrixRed) + effect.colorMatrixOffset.r,
            dot(matrixSource, effect.colorMatrixGreen) + effect.colorMatrixOffset.g,
            dot(matrixSource, effect.colorMatrixBlue) + effect.colorMatrixOffset.b,
            dot(matrixSource, effect.colorMatrixAlpha) + effect.colorMatrixOffset.a);
    }

    // 3. Tone-mapper contrast/saturation, gamut mapping, tone mapping, and output OETF
    var finalRgb = straightColor.rgb;
    if (abs(effect.cmToneGrading.x - 1.0) > 0.00001) {
        let c = effect.cmToneGrading.x;
        finalRgb = vec3<f32>(
            select(-0.18 * pow(abs(finalRgb.r) / 0.18, c), 0.18 * pow(abs(finalRgb.r) / 0.18, c), finalRgb.r >= 0.0),
            select(-0.18 * pow(abs(finalRgb.g) / 0.18, c), 0.18 * pow(abs(finalRgb.g) / 0.18, c), finalRgb.g >= 0.0),
            select(-0.18 * pow(abs(finalRgb.b) / 0.18, c), 0.18 * pow(abs(finalRgb.b) / 0.18, c), finalRgb.b >= 0.0));
    }
    if (abs(effect.cmToneGrading.y - 1.0) > 0.00001) {
        let tl = max(dot(finalRgb, lumaWeights), 0.0);
        finalRgb = vec3<f32>(tl) + (finalRgb - vec3<f32>(tl)) * effect.cmToneGrading.y;
    }

    finalRgb = cm_gamut_map(finalRgb, gamutMode, lumaWeights);
    finalRgb = cm_tone_map(finalRgb, toneOp, lumaWeights);
    finalRgb = encode_oetf(finalRgb, dstTransfer);

    if (effect.cmGrading.z > 0.5) {
        finalRgb = clamp(finalRgb, vec3<f32>(0.0), vec3<f32>(1.0));
    }
    let outAlpha = clamp(straightColor.a, 0.0, 1.0);
    let coverage = input.color.a * maskAlpha;
    if (effect.texture0.w > 0.5) {
        return vec4<f32>(finalRgb * outAlpha * input.color.rgb * coverage, outAlpha * coverage);
    }
    return vec4<f32>(finalRgb * input.color.rgb, outAlpha * coverage);
}

@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    var maskAlpha = 1.0;
    if (effect.effects1.w > 0.5) {
        maskAlpha = sample_mask_alpha(input.position.xy);
    }
    return render_color_managed_effect(input, maskAlpha);
}

@fragment
fn fs_main_chain(input: VertexOutput) -> @location(0) vec4<f32> {
    return render_color_managed_effect(input, sample_mask_chain_alpha(input.position.xy));
}
