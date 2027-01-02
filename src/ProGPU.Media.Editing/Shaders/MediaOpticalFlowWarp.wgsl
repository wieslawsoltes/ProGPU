// Algorithm: Synthesize retimed intermediate video frames using occlusion-aware bidirectional motion-compensated warping with bilinear texture reconstruction, plus nearest, frame-blend, unidirectional, and flow-visualization modes.
// Time complexity: O(1) per output texel (bounded bilinear taps on prev/next frames and bidirectional flow consistency check), O(P) over P output pixels.
// Space complexity: O(1) shader-private storage plus three sampled 2D textures, one RGBA8 storage output texture, and one 32-byte uniform block.

struct OpticalFlowWarpParams {
    // x = blendAlpha [0, 1], y = occlusionThreshold (pixels), z = flowScale, w = visualizeMaxMag
    scalars: vec4<f32>,
    // x = mode (0=Nearest, 1=FrameBlend, 2=OpticalFlowLinear, 3=OpticalFlowBidirectional, 4=VisualizeFlow)
    config: vec4<u32>,
};

@group(0) @binding(0) var prevTex: texture_2d<f32>;
@group(0) @binding(1) var nextTex: texture_2d<f32>;
@group(0) @binding(2) var flowTex: texture_2d<f32>;
@group(0) @binding(3) var outputTex: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(4) var<uniform> params: OpticalFlowWarpParams;

fn sample_bilinear(tex: texture_2d<f32>, pos: vec2<f32>, dims: vec2<i32>) -> vec4<f32> {
    let maxCoord = vec2<f32>(dims - vec2<i32>(1));
    let clamped = clamp(pos, vec2<f32>(0.0), maxCoord);
    let p0 = vec2<i32>(floor(clamped));
    let p1 = min(p0 + vec2<i32>(1), dims - vec2<i32>(1));
    let f = clamped - vec2<f32>(p0);

    let c00 = textureLoad(tex, p0, 0);
    let c10 = textureLoad(tex, vec2<i32>(p1.x, p0.y), 0);
    let c01 = textureLoad(tex, vec2<i32>(p0.x, p1.y), 0);
    let c11 = textureLoad(tex, p1, 0);
    let c0 = mix(c00, c10, f.x);
    let c1 = mix(c01, c11, f.x);
    return mix(c0, c1, f.y);
}

fn hsv_to_rgb(h: f32, s: f32, v: f32) -> vec3<f32> {
    let c = v * s;
    let hPrime = fract(h) * 6.0;
    let hMod2 = hPrime - 2.0 * floor(hPrime * 0.5);
    let x = c * (1.0 - abs(hMod2 - 1.0));
    var rgb = vec3<f32>(0.0);
    if (hPrime < 1.0) {
        rgb = vec3<f32>(c, x, 0.0);
    } else if (hPrime < 2.0) {
        rgb = vec3<f32>(x, c, 0.0);
    } else if (hPrime < 3.0) {
        rgb = vec3<f32>(0.0, c, x);
    } else if (hPrime < 4.0) {
        rgb = vec3<f32>(0.0, x, c);
    } else if (hPrime < 5.0) {
        rgb = vec3<f32>(x, 0.0, c);
    } else {
        rgb = vec3<f32>(c, 0.0, x);
    }
    return rgb + vec3<f32>(v - c);
}

@compute @workgroup_size(16, 16)
fn cs_main(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let dims = vec2<i32>(outSize);
    let p = vec2<i32>(id.xy);
    let pf = vec2<f32>(p);
    let alpha = clamp(params.scalars.x, 0.0, 1.0);
    let mode = params.config.x;

    if (mode == 0u) {
        let chosen = select(textureLoad(prevTex, p, 0), textureLoad(nextTex, p, 0), alpha >= 0.5);
        textureStore(outputTex, p, chosen);
        return;
    }

    if (mode == 1u) {
        let c0 = textureLoad(prevTex, p, 0);
        let c1 = textureLoad(nextTex, p, 0);
        textureStore(outputTex, p, mix(c0, c1, alpha));
        return;
    }

    let flowScale = params.scalars.z;
    let flow = textureLoad(flowTex, p, 0) * flowScale;
    let fwd = flow.xy;
    let bwd = flow.zw;

    if (mode == 4u) {
        let mag = length(fwd);
        let maxMag = max(params.scalars.w, 1.0);
        let normMag = clamp(mag / maxMag, 0.0, 1.0);
        let angle = atan2(fwd.y, fwd.x);
        let hue = (angle + 3.14159265) / (2.0 * 3.14159265);
        let vis = hsv_to_rgb(hue, normMag, clamp(0.15 + 0.85 * normMag, 0.0, 1.0));
        textureStore(outputTex, p, vec4<f32>(vis, 1.0));
        return;
    }

    // Midpoint symmetric velocity estimate for intermediate time t = alpha:
    // A feature moving by +fwd from prev->next sits at pf at time alpha if it
    // originated at (pf - alpha * fwd) in prev and arrives at (pf + (1-alpha) * fwd) in next.
    let vMid = 0.5 * (fwd - bwd);

    if (mode == 2u) {
        let samplePrev = sample_bilinear(prevTex, pf - alpha * fwd, dims);
        let sampleNext = sample_bilinear(nextTex, pf + (1.0 - alpha) * fwd, dims);
        textureStore(outputTex, p, clamp(mix(samplePrev, sampleNext, alpha), vec4<f32>(0.0), vec4<f32>(1.0)));
        return;
    }

    // Mode 3: Occlusion-aware bidirectional motion-compensated warp.
    let posPrev = pf - alpha * vMid;
    let posNext = pf + (1.0 - alpha) * vMid;
    let colorPrev = sample_bilinear(prevTex, posPrev, dims);
    let colorNext = sample_bilinear(nextTex, posNext, dims);

    // Evaluate forward-backward consistency at the warped source/destination locations
    let flowAtPrev = sample_bilinear(flowTex, posPrev, dims).xy * flowScale;
    let flowAtNext = sample_bilinear(flowTex, posNext, dims).zw * flowScale;
    let fbErrorPrev = length(flowAtPrev + sample_bilinear(flowTex, posPrev + flowAtPrev, dims).zw * flowScale);
    let fbErrorNext = length(flowAtNext + sample_bilinear(flowTex, posNext + flowAtNext, dims).xy * flowScale);

    let occThresh = max(params.scalars.y, 0.25);
    let confPrev = exp(-(fbErrorPrev * fbErrorPrev) / (2.0 * occThresh * occThresh));
    let confNext = exp(-(fbErrorNext * fbErrorNext) / (2.0 * occThresh * occThresh));

    let w0 = (1.0 - alpha) * (0.05 + 0.95 * confPrev);
    let w1 = alpha * (0.05 + 0.95 * confNext);
    let wSum = max(w0 + w1, 1e-5);
    let synthesized = (colorPrev * w0 + colorNext * w1) / wSum;
    textureStore(outputTex, p, clamp(synthesized, vec4<f32>(0.0), vec4<f32>(1.0)));
}
