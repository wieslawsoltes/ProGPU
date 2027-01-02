// Algorithm: Apply primary color grading (exposure, white-balance temperature/tint, lift/gamma/gain, 3x4 affine color transform) followed by a 3D LUT lookup with trilinear or 6-simplex tetrahedral interpolation and keyframed blend intensity.
// Time complexity: O(1) per output texel (at most 8 3D-texture loads for trilinear or 4 for tetrahedral interpolation), O(P) over P output pixels.
// Space complexity: O(1) shader-private storage plus one 3D LUT texture and one 144-byte uniform parameter block.

struct LutGradeParams {
    affineRed: vec4<f32>,
    affineGreen: vec4<f32>,
    affineBlue: vec4<f32>,
    // xyz = lift offset, w = exposure linear multiplier (2^stops)
    liftAndExposure: vec4<f32>,
    // xyz = inverse gamma (1 / gamma), w = temperature shift [-1, 1]
    gammaAndTemp: vec4<f32>,
    // xyz = gain multiplier, w = tint shift [-1, 1]
    gainAndTint: vec4<f32>,
    // xyz = LUT domain minimum, w = LUT blend intensity [0, 1]
    domainMinAndIntensity: vec4<f32>,
    // xyz = LUT domain maximum, w = LUT cube edge dimension as f32
    domainMaxAndSize: vec4<f32>,
    // x = lutEnabled (0/1), y = interpolationMode (0=trilinear, 1=tetrahedral),
    // z = colorSpaceMode (0=direct, 1=srgb->linear->lut->srgb, 2=linear->srgb->lut->linear),
    // w = lutSize u32
    flags: vec4<u32>,
};

@group(0) @binding(0) var inputTex: texture_2d<f32>;
@group(0) @binding(1) var outputTex: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(2) var lutTex3d: texture_3d<f32>;
@group(0) @binding(3) var<uniform> params: LutGradeParams;

fn srgb_to_linear_channel(c: f32) -> f32 {
    let clamped = clamp(c, 0.0, 1.0);
    if (clamped <= 0.04045) {
        return clamped / 12.92;
    }
    return pow((clamped + 0.055) / 1.055, 2.4);
}

fn linear_to_srgb_channel(c: f32) -> f32 {
    let clamped = clamp(c, 0.0, 1.0);
    if (clamped <= 0.0031308) {
        return clamped * 12.92;
    }
    return 1.055 * pow(clamped, 1.0 / 2.4) - 0.055;
}

fn srgb_to_linear(rgb: vec3<f32>) -> vec3<f32> {
    return vec3<f32>(
        srgb_to_linear_channel(rgb.r),
        srgb_to_linear_channel(rgb.g),
        srgb_to_linear_channel(rgb.b));
}

fn linear_to_srgb(rgb: vec3<f32>) -> vec3<f32> {
    return vec3<f32>(
        linear_to_srgb_channel(rgb.r),
        linear_to_srgb_channel(rgb.g),
        linear_to_srgb_channel(rgb.b));
}

fn load_lut(rIdx: i32, gIdx: i32, bIdx: i32, maxIdx: i32) -> vec3<f32> {
    let coord = clamp(vec3<i32>(rIdx, gIdx, bIdx), vec3<i32>(0), vec3<i32>(maxIdx));
    return textureLoad(lutTex3d, coord, 0).rgb;
}

fn sample_lut_trilinear(scaled: vec3<f32>, maxIdx: i32) -> vec3<f32> {
    let baseF = floor(scaled);
    let frac = scaled - baseF;
    let r0 = i32(baseF.r);
    let g0 = i32(baseF.g);
    let b0 = i32(baseF.b);
    let r1 = min(r0 + 1, maxIdx);
    let g1 = min(g0 + 1, maxIdx);
    let b1 = min(b0 + 1, maxIdx);

    let c000 = load_lut(r0, g0, b0, maxIdx);
    let c100 = load_lut(r1, g0, b0, maxIdx);
    let c010 = load_lut(r0, g1, b0, maxIdx);
    let c110 = load_lut(r1, g1, b0, maxIdx);
    let c001 = load_lut(r0, g0, b1, maxIdx);
    let c101 = load_lut(r1, g0, b1, maxIdx);
    let c011 = load_lut(r0, g1, b1, maxIdx);
    let c111 = load_lut(r1, g1, b1, maxIdx);

    let c00 = mix(c000, c100, frac.r);
    let c10 = mix(c010, c110, frac.r);
    let c01 = mix(c001, c101, frac.r);
    let c11 = mix(c011, c111, frac.r);
    let c0 = mix(c00, c10, frac.g);
    let c1 = mix(c01, c11, frac.g);
    return mix(c0, c1, frac.b);
}

fn sample_lut_tetrahedral(scaled: vec3<f32>, maxIdx: i32) -> vec3<f32> {
    let baseF = floor(scaled);
    let f = scaled - baseF;
    let r0 = i32(baseF.r);
    let g0 = i32(baseF.g);
    let b0 = i32(baseF.b);
    let r1 = min(r0 + 1, maxIdx);
    let g1 = min(g0 + 1, maxIdx);
    let b1 = min(b0 + 1, maxIdx);

    let c000 = load_lut(r0, g0, b0, maxIdx);
    let c111 = load_lut(r1, g1, b1, maxIdx);

    if (f.r >= f.g) {
        if (f.g >= f.b) {
            let c100 = load_lut(r1, g0, b0, maxIdx);
            let c110 = load_lut(r1, g1, b0, maxIdx);
            return c000 + (c100 - c000) * f.r + (c110 - c100) * f.g + (c111 - c110) * f.b;
        } else if (f.r >= f.b) {
            let c100 = load_lut(r1, g0, b0, maxIdx);
            let c101 = load_lut(r1, g0, b1, maxIdx);
            return c000 + (c100 - c000) * f.r + (c111 - c101) * f.g + (c101 - c100) * f.b;
        } else {
            let c001 = load_lut(r0, g0, b1, maxIdx);
            let c101 = load_lut(r1, g0, b1, maxIdx);
            return c000 + (c101 - c001) * f.r + (c111 - c101) * f.g + (c001 - c000) * f.b;
        }
    } else {
        if (f.b >= f.g) {
            let c001 = load_lut(r0, g0, b1, maxIdx);
            let c011 = load_lut(r0, g1, b1, maxIdx);
            return c000 + (c111 - c011) * f.r + (c011 - c001) * f.g + (c001 - c000) * f.b;
        } else if (f.b >= f.r) {
            let c010 = load_lut(r0, g1, b0, maxIdx);
            let c011 = load_lut(r0, g1, b1, maxIdx);
            return c000 + (c111 - c011) * f.r + (c010 - c000) * f.g + (c011 - c010) * f.b;
        } else {
            let c010 = load_lut(r0, g1, b0, maxIdx);
            let c110 = load_lut(r1, g1, b0, maxIdx);
            return c000 + (c110 - c010) * f.r + (c010 - c000) * f.g + (c111 - c110) * f.b;
        }
    }
}

@compute @workgroup_size(16, 16)
fn cs_main(@builtin(global_invocation_id) id: vec3<u32>) {
    let size = textureDimensions(outputTex);
    if (id.x >= size.x || id.y >= size.y) {
        return;
    }

    let pixel = vec2<i32>(id.xy);
    let sampled = textureLoad(inputTex, pixel, 0);
    var rgb = sampled.rgb;

    // 1. Exposure and white balance (temperature / tint)
    let exposure = params.liftAndExposure.w;
    let temp = params.gammaAndTemp.w;
    let tint = params.gainAndTint.w;
    let wbScale = vec3<f32>(
        1.0 + temp * 0.15 + tint * 0.05,
        1.0 - tint * 0.10,
        1.0 - temp * 0.15 + tint * 0.05);
    rgb = rgb * exposure * wbScale;

    // 2. Lift / Gain / Gamma (ASC-CDL / DaVinci primary grade)
    rgb = rgb * params.gainAndTint.xyz + params.liftAndExposure.xyz;
    let clampedForGamma = max(rgb, vec3<f32>(0.0));
    let safeGammaBase = max(clampedForGamma, vec3<f32>(1e-6));
    rgb = select(vec3<f32>(0.0), pow(safeGammaBase, params.gammaAndTemp.xyz), clampedForGamma > vec3<f32>(0.0));

    // 3. Affine 3x4 color transform (brightness/contrast/saturation/grayscale/sepia/invert)
    let affineIn = vec4<f32>(rgb, 1.0);
    rgb = vec3<f32>(
        dot(params.affineRed, affineIn),
        dot(params.affineGreen, affineIn),
        dot(params.affineBlue, affineIn));

    // 4. Optional 3D LUT lookup with domain mapping and color-space shaper
    let intensity = clamp(params.domainMinAndIntensity.w, 0.0, 1.0);
    if (params.flags.x != 0u && params.flags.w >= 2u && intensity > 0.0) {
        var lutInput = rgb;
        if (params.flags.z == 1u) {
            lutInput = srgb_to_linear(lutInput);
        } else if (params.flags.z == 2u) {
            lutInput = linear_to_srgb(lutInput);
        }

        let domainMin = params.domainMinAndIntensity.xyz;
        let domainMax = params.domainMaxAndSize.xyz;
        let domainSpan = max(domainMax - domainMin, vec3<f32>(1e-6));
        let normalized = clamp((lutInput - domainMin) / domainSpan, vec3<f32>(0.0), vec3<f32>(1.0));
        let maxIdxF = max(params.domainMaxAndSize.w - 1.0, 1.0);
        let maxIdx = i32(params.flags.w) - 1;
        let scaled = normalized * maxIdxF;

        var lutOutput: vec3<f32>;
        if (params.flags.y == 1u) {
            lutOutput = sample_lut_tetrahedral(scaled, maxIdx);
        } else {
            lutOutput = sample_lut_trilinear(scaled, maxIdx);
        }

        if (params.flags.z == 1u) {
            lutOutput = linear_to_srgb(lutOutput);
        } else if (params.flags.z == 2u) {
            lutOutput = srgb_to_linear(lutOutput);
        }

        rgb = mix(rgb, lutOutput, intensity);
    }

    let finalColor = vec4<f32>(clamp(rgb, vec3<f32>(0.0), vec3<f32>(1.0)), sampled.a);
    textureStore(outputTex, pixel, finalColor);
}
