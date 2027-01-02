// Algorithm: Fullscreen end-to-end linear color management resolve shader supporting
//            source EOTF decoding (Linear, sRGB, BT.709, Gamma 2.2/2.4/2.6, ST.2084 PQ,
//            BT.2100 HLG, or general 7-parameter ICC curve), optional 3D ICC LUT
//            evaluation with texel-center alignment and optional PQ shaper domain,
//            3x3 linear gamut conversion, linear exposure/contrast/saturation,
//            luminance-preserving soft gamut desaturation, seven shader-based HDR tone
//            mapping operators (Reinhard, Extended Reinhard, ACES Filmic, AgX, Khronos
//            PBR Neutral, Hable Filmic, ITU-R BT.2390 EETF), output OETF encoding
//            (Linear EDR, scRGB 80-nit, sRGB, BT.709, Gamma, ST.2084 PQ, BT.2100 HLG),
//            and triangular-PDF interleaved gradient noise dithering for integer targets.
// Time complexity: O(1) per vertex and fragment, O(P) over P destination texels.
// Space complexity: O(1) local storage per fragment, one 2D source texture sample,
//                   at most one 3D LUT texture sample, one 240-byte uniform buffer,
//                   and one color attachment write per fragment.

struct ColorResolveUniforms {
    // x: sourceTransfer (0=Linear, 1=Srgb, 2=Bt709, 3=Gamma22, 4=Gamma24, 5=Gamma26, 6=Pq, 7=Hlg, 8=Parametric)
    // y: targetTransfer (0=Linear, 1=Srgb, 2=Bt709, 3=Gamma22, 4=Gamma24, 5=Gamma26, 6=Pq, 7=Hlg, 8=Parametric)
    // z: toneOperator   (0=None, 1=Reinhard, 2=ExtendedReinhard, 3=AcesFilmic, 4=AgX, 5=KhronosPbrNeutral, 6=HableFilmic, 7=Bt2390Eetf)
    // w: gamutMode      (0=None, 1=Clip, 2=SoftDesaturate)
    modes: vec4<f32>,

    // x: sourceIsPremultiplied (0 or 1)
    // y: outputPremultiplied (0 or 1)
    // z: use3DLut (0=None, 1=Standard [0,1] LUT, 2=PQ-Shaped HDR LUT)
    // w: lutGridSize (e.g. 33.0)
    flags0: vec4<f32>,

    // x: enableDithering (0 or 1)
    // y: ditherQuantum (e.g. 1/255 for 8-bit, 1/1023 for 10-bit)
    // z: clampOutput01 (0=preserve extended/HDR, 1=clamp [0,1] for integer SDR/PQ/HLG targets)
    // w: lutShaperMaxPq (max PQ value for HDR 3D LUT shaper domain)
    flags1: vec4<f32>,

    // x: exposureScale (2^EV)
    // y: contrast (1.0 neutral)
    // z: saturation (1.0 neutral)
    // w: whitePoint (4.0 default for ExtendedReinhard/Hable)
    grading: vec4<f32>,

    // x: sourcePaperWhiteNits (default 203.0)
    // y: sourcePeakLuminanceNits (default 1000.0)
    // z: targetPaperWhiteNits (default 203.0)
    // w: targetPeakLuminanceNits (default 203.0 SDR / 1000+ HDR)
    luminance0: vec4<f32>,

    // x: targetMinLuminanceNits (default 0.005)
    // y: linearOutputScale (targetPaperWhite / outputReferenceWhite; 1.0 EDR, paperWhite/80 scRGB)
    // z: sourceHlgGamma (default 1.2)
    // w: targetHlgGamma (default 1.2)
    luminance1: vec4<f32>,

    // Row-major 3x3 linear source-to-target gamut conversion matrix (xyz used, w = 0)
    gamutRow0: vec4<f32>,
    gamutRow1: vec4<f32>,
    gamutRow2: vec4<f32>,

    // Target working-space D65 luminance weights (xyz) + w reserved
    lumaWeights: vec4<f32>,

    // Source parametric curve parameters: (g, a, b, c) and (d, e, f, 0)
    srcPara0: vec4<f32>,
    srcPara1: vec4<f32>,

    // Target parametric curve parameters: (g, a, b, c) and (d, e, f, 0)
    dstPara0: vec4<f32>,
    dstPara1: vec4<f32>,

    // Source UV subrect (xy = origin, zw = size; default 0, 0, 1, 1)
    sourceUvRect: vec4<f32>,
};

@group(0) @binding(0) var resolveSampler: sampler;
@group(0) @binding(1) var sourceTexture: texture_2d<f32>;
@group(0) @binding(2) var<uniform> params: ColorResolveUniforms;
@group(0) @binding(3) var lut3DTexture: texture_3d<f32>;

struct VertexOutput {
    @builtin(position) position: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vertexIndex: u32) -> VertexOutput {
    var positions = array<vec2<f32>, 3>(
        vec2<f32>(-1.0, -1.0),
        vec2<f32>(3.0, -1.0),
        vec2<f32>(-1.0, 3.0));
    var uvs = array<vec2<f32>, 3>(
        vec2<f32>(0.0, 1.0),
        vec2<f32>(2.0, 1.0),
        vec2<f32>(0.0, -1.0));
    var output: VertexOutput;
    output.position = vec4<f32>(positions[vertexIndex], 0.0, 1.0);
    output.uv = uvs[vertexIndex];
    return output;
}

fn signed_pow(x: f32, exponent: f32) -> f32 {
    let a = abs(x);
    if (a == 0.0) {
        return 0.0;
    }
    return select(-1.0, 1.0, x >= 0.0) * pow(a, exponent);
}

fn srgb_to_linear_channel(c: f32) -> f32 {
    let a = abs(c);
    let r = select(pow((a + 0.055) / 1.055, 2.4), a / 12.92, a <= 0.04045);
    return select(-r, r, c >= 0.0);
}

fn linear_to_srgb_channel(c: f32) -> f32 {
    let a = abs(c);
    let r = select(1.055 * pow(a, 1.0 / 2.4) - 0.055, a * 12.92, a <= 0.0031308);
    return select(-r, r, c >= 0.0);
}

fn bt709_to_linear_channel(c: f32) -> f32 {
    let a = abs(c);
    let r = select(pow((a + 0.099296827) / 1.099296827, 1.0 / 0.45), a / 4.5, a < 0.081242858);
    return select(-r, r, c >= 0.0);
}

fn linear_to_bt709_channel(c: f32) -> f32 {
    let a = abs(c);
    let r = select(1.099296827 * pow(a, 0.45) - 0.099296827, a * 4.5, a < 0.018053969);
    return select(-r, r, c >= 0.0);
}

fn pq_to_linear_nits(pq: vec3<f32>) -> vec3<f32> {
    let v = clamp(pq, vec3<f32>(0.0), vec3<f32>(1.0));
    let inv_m1 = 1.0 / 0.1593017578125;
    let inv_m2 = 1.0 / 78.84375;
    let c1 = 0.8359375;
    let c2 = 18.8515625;
    let c3 = 18.6875;
    let vp = pow(v, vec3<f32>(inv_m2));
    let num = max(vp - vec3<f32>(c1), vec3<f32>(0.0));
    let den = max(vec3<f32>(c2) - c3 * vp, vec3<f32>(0.000001));
    return pow(num / den, vec3<f32>(inv_m1)) * 10000.0;
}

fn linear_nits_to_pq(nits: vec3<f32>) -> vec3<f32> {
    let y = clamp(nits / 10000.0, vec3<f32>(0.0), vec3<f32>(1.0));
    let m1 = 0.1593017578125;
    let m2 = 78.84375;
    let c1 = 0.8359375;
    let c2 = 18.8515625;
    let c3 = 18.6875;
    let ym1 = pow(y, vec3<f32>(m1));
    let num = vec3<f32>(c1) + c2 * ym1;
    let den = vec3<f32>(1.0) + c3 * ym1;
    return pow(num / den, vec3<f32>(m2));
}

fn pq_to_linear_nits_scalar(pq: f32) -> f32 {
    return pq_to_linear_nits(vec3<f32>(pq)).x;
}

fn linear_nits_to_pq_scalar(nits: f32) -> f32 {
    return linear_nits_to_pq(vec3<f32>(nits)).x;
}

fn hlg_inverse_oetf_channel(ePrime: f32) -> f32 {
    let v = max(ePrime, 0.0);
    let a = 0.17883277;
    let b = 0.28466892;
    let c = 0.55991073;
    if (v <= 0.5) {
        return (v * v) / 3.0;
    }
    return (exp((v - c) / a) + b) / 12.0;
}

fn hlg_oetf_channel(e: f32) -> f32 {
    let v = max(e, 0.0);
    let a = 0.17883277;
    let b = 0.28466892;
    let c = 0.55991073;
    if (v <= 1.0 / 12.0) {
        return sqrt(3.0 * v);
    }
    return a * log(max(12.0 * v - b, 0.000001)) + c;
}

fn parametric_to_linear_channel(x: f32, p0: vec4<f32>, p1: vec4<f32>) -> f32 {
    let a_val = abs(x);
    let g = p0.x;
    let a = p0.y;
    let b = p0.z;
    let c = p0.w;
    let d = p1.x;
    let e = p1.y;
    let f = p1.z;
    var r = 0.0;
    if (a_val < d) {
        r = c * a_val + f;
    } else {
        r = pow(max(a * a_val + b, 0.0), g) + e;
    }
    return select(-r, r, x >= 0.0);
}

fn linear_to_parametric_channel(y: f32, p0: vec4<f32>, p1: vec4<f32>) -> f32 {
    let a_val = abs(y);
    let g = p0.x;
    let a = p0.y;
    let b = p0.z;
    let c = p0.w;
    let d = p1.x;
    let e = p1.y;
    let f = p1.z;
    let linThreshold = c * d + f;
    var r = a_val;
    if (d > 0.0 && c > 0.0 && a_val < linThreshold) {
        r = (a_val - f) / c;
    } else if (abs(a) > 0.0000001 && abs(g) > 0.0000001) {
        r = (pow(max(a_val - e, 0.0), 1.0 / g) - b) / a;
    }
    r = max(r, 0.0);
    return select(-r, r, y >= 0.0);
}

fn decode_source_eotf(rgb: vec3<f32>, kind: u32) -> vec3<f32> {
    if (kind == 0u) {
        return rgb;
    }
    if (kind == 1u) {
        return vec3<f32>(
            srgb_to_linear_channel(rgb.r),
            srgb_to_linear_channel(rgb.g),
            srgb_to_linear_channel(rgb.b));
    }
    if (kind == 2u) {
        return vec3<f32>(
            bt709_to_linear_channel(rgb.r),
            bt709_to_linear_channel(rgb.g),
            bt709_to_linear_channel(rgb.b));
    }
    if (kind == 3u) {
        return vec3<f32>(signed_pow(rgb.r, 2.2), signed_pow(rgb.g, 2.2), signed_pow(rgb.b, 2.2));
    }
    if (kind == 4u) {
        return vec3<f32>(signed_pow(rgb.r, 2.4), signed_pow(rgb.g, 2.4), signed_pow(rgb.b, 2.4));
    }
    if (kind == 5u) {
        return vec3<f32>(signed_pow(rgb.r, 2.6), signed_pow(rgb.g, 2.6), signed_pow(rgb.b, 2.6));
    }
    if (kind == 6u) {
        let paperWhite = max(params.luminance0.x, 1.0);
        return pq_to_linear_nits(rgb) / paperWhite;
    }
    if (kind == 7u) {
        let e = vec3<f32>(
            hlg_inverse_oetf_channel(rgb.r),
            hlg_inverse_oetf_channel(rgb.g),
            hlg_inverse_oetf_channel(rgb.b));
        let ys = max(dot(e, vec3<f32>(0.2627002, 0.6779981, 0.0593017)), 0.0);
        let gamma = max(params.luminance1.z, 1.0);
        let gain = select(0.0, pow(ys, gamma - 1.0), ys > 0.0);
        let paperWhite = max(params.luminance0.x, 1.0);
        let peakNits = max(params.luminance0.y, 1.0);
        return e * ((peakNits / paperWhite) * gain);
    }
    if (kind == 8u) {
        return vec3<f32>(
            parametric_to_linear_channel(rgb.r, params.srcPara0, params.srcPara1),
            parametric_to_linear_channel(rgb.g, params.srcPara0, params.srcPara1),
            parametric_to_linear_channel(rgb.b, params.srcPara0, params.srcPara1));
    }
    return rgb;
}

fn encode_target_oetf(linear: vec3<f32>, kind: u32) -> vec3<f32> {
    if (kind == 0u) {
        return linear * params.luminance1.y;
    }
    if (kind == 1u) {
        return vec3<f32>(
            linear_to_srgb_channel(linear.r),
            linear_to_srgb_channel(linear.g),
            linear_to_srgb_channel(linear.b));
    }
    if (kind == 2u) {
        return vec3<f32>(
            linear_to_bt709_channel(linear.r),
            linear_to_bt709_channel(linear.g),
            linear_to_bt709_channel(linear.b));
    }
    if (kind == 3u) {
        return vec3<f32>(signed_pow(linear.r, 1.0 / 2.2), signed_pow(linear.g, 1.0 / 2.2), signed_pow(linear.b, 1.0 / 2.2));
    }
    if (kind == 4u) {
        return vec3<f32>(signed_pow(linear.r, 1.0 / 2.4), signed_pow(linear.g, 1.0 / 2.4), signed_pow(linear.b, 1.0 / 2.4));
    }
    if (kind == 5u) {
        return vec3<f32>(signed_pow(linear.r, 1.0 / 2.6), signed_pow(linear.g, 1.0 / 2.6), signed_pow(linear.b, 1.0 / 2.6));
    }
    if (kind == 6u) {
        let paperWhite = max(params.luminance0.z, 1.0);
        return linear_nits_to_pq(max(linear, vec3<f32>(0.0)) * paperWhite);
    }
    if (kind == 7u) {
        let paperWhite = max(params.luminance0.z, 1.0);
        let peakNits = max(params.luminance0.w, 1.0);
        let norm = max(linear * (paperWhite / peakNits), vec3<f32>(0.0));
        let yd = dot(norm, vec3<f32>(0.2627002, 0.6779981, 0.0593017));
        let gamma = max(params.luminance1.w, 1.0);
        let invGain = select(0.0, pow(yd, (1.0 - gamma) / gamma), yd > 0.000000000001);
        let e = norm * invGain;
        return vec3<f32>(
            hlg_oetf_channel(e.r),
            hlg_oetf_channel(e.g),
            hlg_oetf_channel(e.b));
    }
    if (kind == 8u) {
        return vec3<f32>(
            linear_to_parametric_channel(linear.r, params.dstPara0, params.dstPara1),
            linear_to_parametric_channel(linear.g, params.dstPara0, params.dstPara1),
            linear_to_parametric_channel(linear.b, params.dstPara0, params.dstPara1));
    }
    return linear;
}

fn apply_linear_contrast_channel(c: f32, contrast: f32) -> f32 {
    let a = abs(c);
    if (a <= 0.0000001) {
        return 0.0;
    }
    let val = 0.18 * pow(a / 0.18, contrast);
    return select(-val, val, c >= 0.0);
}

fn apply_gamut_mapping(rgb: vec3<f32>, mode: u32, lumaWeights: vec3<f32>) -> vec3<f32> {
    if (mode == 0u) {
        return rgb;
    }
    if (mode == 1u) {
        return max(rgb, vec3<f32>(0.0));
    }
    let minCh = min(rgb.r, min(rgb.g, rgb.b));
    if (minCh >= 0.0) {
        return rgb;
    }
    let luma = max(dot(rgb, lumaWeights), 0.0);
    if (luma <= 0.000001) {
        return max(rgb, vec3<f32>(0.0));
    }
    let denom = luma - minCh;
    let t = select(1.0, clamp(-minCh / denom, 0.0, 1.0), denom > 0.000001);
    return max(mix(rgb, vec3<f32>(luma), t), vec3<f32>(0.0));
}

fn agx_contrast_approx(x: vec3<f32>) -> vec3<f32> {
    let x2 = x * x;
    let x4 = x2 * x2;
    return 15.5 * x4 * x2
         - 40.14 * x4 * x
         + 31.96 * x4
         - 6.868 * x2 * x
         + 0.4298 * x2
         + 0.1191 * x
         - 0.00232;
}

fn hable_curve(x: vec3<f32>) -> vec3<f32> {
    let A = 0.15;
    let B = 0.50;
    let C = 0.10;
    let D = 0.20;
    let E = 0.02;
    let F = 0.30;
    return ((x * (A * x + vec3<f32>(C * B)) + vec3<f32>(D * E)) /
            (x * (A * x + vec3<f32>(B)) + vec3<f32>(D * F))) - vec3<f32>(E / F);
}

fn hable_curve_scalar(x: f32) -> f32 {
    return hable_curve(vec3<f32>(x)).x;
}

fn apply_tone_mapping(c: vec3<f32>, op: u32, lumaWeights: vec3<f32>) -> vec3<f32> {
    if (op == 0u) {
        return c;
    }

    let paperWhite = max(params.luminance0.z, 1.0);
    let dstPeak = max(params.luminance0.w, paperWhite);
    let headroom = max(dstPeak / paperWhite, 1.0);
    let pos = max(c, vec3<f32>(0.0));

    if (op == 1u) {
        // Luminance-preserving Reinhard scaled to display headroom
        let luma = dot(pos, lumaWeights);
        if (luma <= 0.000001) {
            return vec3<f32>(0.0);
        }
        let mapped = luma / (1.0 + luma / headroom);
        return pos * (mapped / luma);
    }

    if (op == 2u) {
        // Extended Reinhard with configurable white point
        let luma = dot(pos, lumaWeights);
        if (luma <= 0.000001) {
            return vec3<f32>(0.0);
        }
        let lNorm = luma / headroom;
        let w = max(params.grading.w, 1.001);
        let mapped = headroom * (lNorm * (1.0 + lNorm / (w * w)) / (1.0 + lNorm));
        return pos * (mapped / luma);
    }

    if (op == 3u) {
        // Stephen Hill ACES Filmic (RRT+ODT fit)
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
        // Troy Sobotka / Blender 4.0 AgX
        let minEv = -12.47393;
        let maxEv = 4.026069;
        let norm = pos / headroom;
        var val = vec3<f32>(
            0.842479062253094 * norm.r + 0.0784335999999992 * norm.g + 0.0792237451477643 * norm.b,
            0.0423282422610123 * norm.r + 0.878468636469772 * norm.g + 0.0791661274605434 * norm.b,
            0.0423756549057051 * norm.r + 0.0784336 * norm.g + 0.879142973793104 * norm.b);
        val = max(val, vec3<f32>(0.0000000001));
        val = clamp((log2(val) - vec3<f32>(minEv)) / (maxEv - minEv), vec3<f32>(0.0), vec3<f32>(1.0));
        val = agx_contrast_approx(val);
        val = vec3<f32>(
            1.19687900512017 * val.r - 0.0980208811401368 * val.g - 0.0990297440797205 * val.b,
            -0.0528968517574562 * val.r + 1.15190312990417 * val.g - 0.0989611768448433 * val.b,
            -0.0529716355144438 * val.r - 0.0980434501171241 * val.g + 1.15107367264116 * val.b);
        val = clamp(val, vec3<f32>(0.0), vec3<f32>(1.0));
        return pow(val, vec3<f32>(2.2)) * headroom;
    }

    if (op == 5u) {
        // Khronos PBR Neutral
        var color = pos / headroom;
        let startCompression = 0.76;
        let desaturation = 0.15;
        let x = min(color.r, min(color.g, color.b));
        let offset = select(0.04, x - 6.25 * x * x, x < 0.08);
        color = color - vec3<f32>(offset);
        let peak = max(color.r, max(color.g, color.b));
        if (peak < startCompression) {
            return max(color, vec3<f32>(0.0)) * headroom;
        }
        let d = 1.0 - startCompression;
        let newPeak = 1.0 - d * d / (peak + d - startCompression);
        color = color * (newPeak / peak);
        let g = 1.0 - 1.0 / (desaturation * (peak - newPeak) + 1.0);
        return max(mix(color, vec3<f32>(newPeak), g), vec3<f32>(0.0)) * headroom;
    }

    if (op == 6u) {
        // Hable / Uncharted 2 Filmic
        let norm = pos / headroom;
        let w = max(params.grading.w, 1.001);
        let invWhite = 1.0 / hable_curve_scalar(w);
        return max(hable_curve(norm) * invWhite, vec3<f32>(0.0)) * headroom;
    }

    if (op == 7u) {
        // ITU-R BT.2390-10 EETF in perceptual PQ domain
        let luma = dot(pos, lumaWeights);
        if (luma <= 0.000001) {
            return vec3<f32>(0.0);
        }
        let srcPeak = max(params.luminance0.y, dstPeak);
        let minNits = clamp(params.luminance1.x, 0.0, dstPeak * 0.1);
        let lumaNits = luma * paperWhite;
        if (srcPeak <= dstPeak + 0.001) {
            let clampedNits = min(lumaNits, dstPeak);
            return pos * (clampedNits / max(lumaNits, 0.000001));
        }
        let lb = linear_nits_to_pq_scalar(minNits);
        let lw = linear_nits_to_pq_scalar(srcPeak);
        let minLum = lb;
        let maxLum = linear_nits_to_pq_scalar(dstPeak);
        let pqRange = max(lw - lb, 0.000001);
        let minLumNorm = clamp((minLum - lb) / pqRange, 0.0, 1.0);
        let maxLumNorm = clamp((maxLum - lb) / pqRange, 0.01, 1.0);
        let ks = 1.5 * maxLumNorm - 0.5;
        let e1 = clamp((linear_nits_to_pq_scalar(lumaNits) - lb) / pqRange, 0.0, 1.0);
        var e2 = e1;
        if (e1 >= ks) {
            let t = clamp((e1 - ks) / max(1.0 - ks, 0.000001), 0.0, 1.0);
            let t2 = t * t;
            let t3 = t2 * t;
            e2 = (2.0 * t3 - 3.0 * t2 + 1.0) * ks
               + (t3 - 2.0 * t2 + t) * (1.0 - ks)
               + (-2.0 * t3 + 3.0 * t2) * maxLumNorm;
        }
        let e3 = e2 + minLumNorm * pow(1.0 - e2, 4.0);
        let e4 = e3 * pqRange + lb;
        let mappedNits = pq_to_linear_nits_scalar(e4);
        return pos * (mappedNits / max(lumaNits, 0.000001));
    }

    return c;
}

fn sample_icc_3d_lut(rgb: vec3<f32>, mode: u32, gridSize: f32) -> vec3<f32> {
    let scale = (gridSize - 1.0) / max(gridSize, 1.0);
    let offset = 0.5 / max(gridSize, 1.0);
    var coord = clamp(rgb, vec3<f32>(0.0), vec3<f32>(1.0));
    if (mode == 2u) {
        let paperWhite = max(params.luminance0.x, 1.0);
        let maxPq = max(params.flags1.w, 0.001);
        coord = clamp(linear_nits_to_pq(max(rgb, vec3<f32>(0.0)) * paperWhite) / maxPq, vec3<f32>(0.0), vec3<f32>(1.0));
    }
    let uvw = coord * scale + vec3<f32>(offset);
    return textureSampleLevel(lut3DTexture, resolveSampler, uvw, 0.0).rgb;
}

// Triangular-PDF Interleaved Gradient Noise dithering (Jimenez 2014) in [-0.5, +0.5] LSB
fn triangular_dither(pixelCoord: vec2<f32>) -> f32 {
    let n1 = fract(52.9829189 * fract(dot(pixelCoord, vec2<f32>(0.06711056, 0.00583715))));
    let n2 = fract(52.9829189 * fract(dot(pixelCoord + vec2<f32>(17.0, 31.0), vec2<f32>(0.06711056, 0.00583715))));
    return (n1 + n2) - 1.0;
}

@fragment
fn fs_main(input: VertexOutput) -> @location(0) vec4<f32> {
    let sampleUv = params.sourceUvRect.xy + input.uv * params.sourceUvRect.zw;
    let sampled = textureSampleLevel(sourceTexture, resolveSampler, sampleUv, 0.0);
    let alpha = clamp(sampled.a, 0.0, 1.0);

    var rgb = sampled.rgb;
    if (params.flags0.x > 0.5) {
        if (alpha > 0.00001) {
            rgb = sampled.rgb / alpha;
        } else {
            return vec4<f32>(0.0, 0.0, 0.0, 0.0);
        }
    }

    let srcTransfer = u32(params.modes.x + 0.5);
    let dstTransfer = u32(params.modes.y + 0.5);
    let toneOp = u32(params.modes.z + 0.5);
    let gamutMode = u32(params.modes.w + 0.5);
    let lutMode = u32(params.flags0.z + 0.5);

    // 1. Optional pre-linearization 3D LUT (mode 1 operates in source encoded [0,1] domain)
    if (lutMode == 1u) {
        rgb = sample_icc_3d_lut(rgb, 1u, params.flags0.w);
    }

    // 2. Decode source EOTF to scene-referred linear light (1.0 = paper white)
    var linear = decode_source_eotf(rgb, srcTransfer);

    // 3. Optional HDR linear PQ-shaper 3D ICC LUT (mode 2 operates in linear working space)
    if (lutMode == 2u) {
        linear = sample_icc_3d_lut(linear, 2u, params.flags0.w);
    }

    // 4. Linear-light gamut conversion matrix (working -> output primaries)
    linear = vec3<f32>(
        dot(linear, params.gamutRow0.xyz),
        dot(linear, params.gamutRow1.xyz),
        dot(linear, params.gamutRow2.xyz));

    // 5. Linear exposure, contrast, and saturation
    linear = linear * params.grading.x;
    if (abs(params.grading.y - 1.0) > 0.00001) {
        linear = vec3<f32>(
            apply_linear_contrast_channel(linear.r, params.grading.y),
            apply_linear_contrast_channel(linear.g, params.grading.y),
            apply_linear_contrast_channel(linear.b, params.grading.y));
    }
    let lumaWeights = params.lumaWeights.xyz;
    if (abs(params.grading.z - 1.0) > 0.00001) {
        let luma = max(dot(linear, lumaWeights), 0.0);
        linear = vec3<f32>(luma) + (linear - vec3<f32>(luma)) * params.grading.z;
    }

    // 6. Gamut mapping & shader-based tone mapping
    linear = apply_gamut_mapping(linear, gamutMode, lumaWeights);
    linear = apply_tone_mapping(linear, toneOp, lumaWeights);

    // 7. Output OETF encoding (sRGB / BT.709 / PQ / HLG / Linear EDR / scRGB)
    var encoded = encode_target_oetf(linear, dstTransfer);

    // 8. Optional triangular-PDF dithering for integer output targets
    if (params.flags1.x > 0.5 && params.flags1.y > 0.0) {
        let dither = triangular_dither(input.position.xy) * params.flags1.y;
        encoded = encoded + vec3<f32>(dither);
    }

    if (params.flags1.z > 0.5) {
        encoded = clamp(encoded, vec3<f32>(0.0), vec3<f32>(1.0));
    }

    if (params.flags0.y > 0.5) {
        return vec4<f32>(encoded * alpha, alpha);
    }
    return vec4<f32>(encoded, alpha);
}
