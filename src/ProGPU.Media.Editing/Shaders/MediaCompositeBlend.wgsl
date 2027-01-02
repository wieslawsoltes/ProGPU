// Algorithm: Multi-layer GPU compute compositor supporting solid-color generation, direct frame copy, normalized foreground placement with bilinear scaling, optional alpha masking, opacity, and Porter-Duff/separable blend modes.
// Time complexity: O(1) per output texel, O(P) over P destination pixels.
// Space complexity: O(1) shader-private storage plus sampled background/foreground/mask textures, one RGBA8 storage output, and one 64-byte uniform block.

struct CompositeParams {
    // xy = normalized top-left, zw = normalized width/height
    destRect: vec4<f32>,
    // Solid color fill (straight RGBA) for cs_solid_color
    solidColor: vec4<f32>,
    // x = opacity [0, 1], y = useMask (0/1), z = reserved, w = reserved
    scalars: vec4<f32>,
    // x = blendMode (0=SrcOver, 1=Multiply, 2=Screen, 3=Overlay, 4=Plus, 5=Darken, 6=Lighten, 7=Difference, 8=SoftLight, 9=HardLight)
    config: vec4<u32>,
};

@group(0) @binding(0) var bgTex: texture_2d<f32>;
@group(0) @binding(1) var fgTex: texture_2d<f32>;
@group(0) @binding(2) var maskTex: texture_2d<f32>;
@group(0) @binding(3) var outputTex: texture_storage_2d<rgba8unorm, write>;
@group(0) @binding(4) var<uniform> params: CompositeParams;

fn sample_bilinear_uv(tex: texture_2d<f32>, uv: vec2<f32>) -> vec4<f32> {
    let dims = vec2<i32>(textureDimensions(tex));
    let maxCoord = vec2<f32>(dims - vec2<i32>(1));
    let pos = clamp(uv * vec2<f32>(dims) - vec2<f32>(0.5), vec2<f32>(0.0), maxCoord);
    let p0 = vec2<i32>(floor(pos));
    let p1 = min(p0 + vec2<i32>(1), dims - vec2<i32>(1));
    let f = pos - vec2<f32>(p0);

    let c00 = textureLoad(tex, p0, 0);
    let c10 = textureLoad(tex, vec2<i32>(p1.x, p0.y), 0);
    let c01 = textureLoad(tex, vec2<i32>(p0.x, p1.y), 0);
    let c11 = textureLoad(tex, p1, 0);
    return mix(mix(c00, c10, f.x), mix(c01, c11, f.x), f.y);
}

fn overlay_c(d: f32, s: f32) -> f32 {
    if (d <= 0.5) {
        return 2.0 * d * s;
    }
    return 1.0 - 2.0 * (1.0 - d) * (1.0 - s);
}

fn soft_light_c(d: f32, s: f32) -> f32 {
    if (s <= 0.5) {
        return d - (1.0 - 2.0 * s) * d * (1.0 - d);
    }
    let g = select(sqrt(d), ((16.0 * d - 12.0) * d + 4.0) * d, d <= 0.25);
    return d + (2.0 * s - 1.0) * (g - d);
}

fn blend_rgb(dst: vec3<f32>, src: vec3<f32>, mode: u32) -> vec3<f32> {
    if (mode == 1u) { return dst * src; }
    if (mode == 2u) { return 1.0 - (1.0 - dst) * (1.0 - src); }
    if (mode == 3u) { return vec3<f32>(overlay_c(dst.r, src.r), overlay_c(dst.g, src.g), overlay_c(dst.b, src.b)); }
    if (mode == 4u) { return min(dst + src, vec3<f32>(1.0)); }
    if (mode == 5u) { return min(dst, src); }
    if (mode == 6u) { return max(dst, src); }
    if (mode == 7u) { return abs(dst - src); }
    if (mode == 8u) { return vec3<f32>(soft_light_c(dst.r, src.r), soft_light_c(dst.g, src.g), soft_light_c(dst.b, src.b)); }
    if (mode == 9u) { return vec3<f32>(overlay_c(src.r, dst.r), overlay_c(src.g, dst.g), overlay_c(src.b, dst.b)); }
    return src;
}

@compute @workgroup_size(16, 16)
fn cs_solid_color(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }
    textureStore(outputTex, vec2<i32>(id.xy), params.solidColor);
}

@compute @workgroup_size(16, 16)
fn cs_copy(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }
    let uv = (vec2<f32>(id.xy) + vec2<f32>(0.5)) / vec2<f32>(outSize);
    let sampled = sample_bilinear_uv(bgTex, uv);
    textureStore(outputTex, vec2<i32>(id.xy), sampled);
}

@compute @workgroup_size(16, 16)
fn cs_composite(@builtin(global_invocation_id) id: vec3<u32>) {
    let outSize = textureDimensions(outputTex);
    if (id.x >= outSize.x || id.y >= outSize.y) {
        return;
    }

    let p = vec2<i32>(id.xy);
    let dst = textureLoad(bgTex, p, 0);
    let normPos = (vec2<f32>(id.xy) + vec2<f32>(0.5)) / vec2<f32>(outSize);
    let rectMin = params.destRect.xy;
    let rectSize = params.destRect.zw;
    if (rectSize.x <= 0.0 || rectSize.y <= 0.0) {
        textureStore(outputTex, p, dst);
        return;
    }

    let localUv = (normPos - rectMin) / rectSize;
    if (localUv.x < 0.0 || localUv.y < 0.0 || localUv.x > 1.0 || localUv.y > 1.0) {
        textureStore(outputTex, p, dst);
        return;
    }

    let fg = sample_bilinear_uv(fgTex, localUv);
    var maskAlpha = 1.0;
    if (params.scalars.y > 0.5) {
        maskAlpha = sample_bilinear_uv(maskTex, normPos).a;
    }

    let srcAlpha = clamp(fg.a * params.scalars.x * maskAlpha, 0.0, 1.0);
    if (srcAlpha <= 0.0) {
        textureStore(outputTex, p, dst);
        return;
    }

    let blendMode = params.config.x;
    var outRgb: vec3<f32>;
    var outAlpha: f32;
    if (blendMode == 4u) {
        outAlpha = clamp(dst.a + srcAlpha, 0.0, 1.0);
        if (outAlpha > 1e-5) {
            outRgb = (dst.rgb * dst.a + fg.rgb * srcAlpha) / outAlpha;
        } else {
            outRgb = vec3<f32>(0.0);
        }
    } else {
        let blended = blend_rgb(dst.rgb, fg.rgb, blendMode);
        let composed = (1.0 - dst.a) * fg.rgb + dst.a * blended;
        outAlpha = srcAlpha + dst.a * (1.0 - srcAlpha);
        if (outAlpha > 1e-5) {
            outRgb = (composed * srcAlpha + dst.rgb * dst.a * (1.0 - srcAlpha)) / outAlpha;
        } else {
            outRgb = vec3<f32>(0.0);
        }
    }

    textureStore(outputTex, p, vec4<f32>(clamp(outRgb, vec3<f32>(0.0), vec3<f32>(1.0)), clamp(outAlpha, 0.0, 1.0)));
}
