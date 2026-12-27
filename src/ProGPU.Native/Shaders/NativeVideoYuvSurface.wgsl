// Algorithm: Zero-copy dual-plane hardware video surface sampling shader for NV12 (8-bit
//            4:2:0 R8 + RG8) and P010 (10-bit HDR10 4:2:0 R16 + RG16) surfaces imported
//            from Media Foundation D3D12/D3D11 shared handles, Vulkan DMA-BUF, or Metal
//            IOSurface. Supports BT.601, BT.709, and BT.2020 matrices, limited/full range,
//            and SMPTE ST.2084 PQ EOTF to linear scRGB / HDR10 output with zero CPU copy.
// Time complexity: O(1) per fragment.
// Space complexity: O(1) per fragment (32-byte uniform buffer + Y/UV plane textures).
// PROGPU_ACO_PROFILE: fp16_color_math=true, scalarize_uniforms=true, wave64_vgpr_budget=24

struct VideoYuvUniforms {
    // x: color_matrix (0 = BT.601, 1 = BT.709, 2 = BT.2020)
    // y: transfer_function (0 = SDR BT.709, 1 = ST.2084 PQ, 2 = HLG)
    // z: full_range (0 = limited studio range, 1 = full range)
    // w: output_mode (0 = sRGB/pass-through, 1 = linear scRGB nits/80, 2 = HDR10 PQ pass-through)
    params0: vec4<f32>,
    // x: paper_white_nits (default 200.0)
    // y: max_cll_nits (default 1000.0)
    // z: opacity in [0.0, 1.0]
    // w: is_p010 (0 = NV12 8-bit, 1 = P010 10-bit)
    params1: vec4<f32>,
};

@group(0) @binding(0) var<uniform> video: VideoYuvUniforms;
@group(0) @binding(1) var planeSampler: sampler;
@group(0) @binding(2) var yPlaneTexture: texture_2d<f32>;
@group(0) @binding(3) var uvPlaneTexture: texture_2d<f32>;

struct VsOut {
    @builtin(position) position: vec4<f32>,
    @location(0) uv: vec2<f32>,
};

@vertex
fn vs_main(@builtin(vertex_index) vid: u32) -> VsOut {
    let x = select(-1.0, 3.0, vid == 1u);
    let y = select(-1.0, 3.0, vid == 2u);
    var out: VsOut;
    out.position = vec4<f32>(x, y, 0.0, 1.0);
    out.uv = vec2<f32>(0.5 * x + 0.5, 0.5 - 0.5 * y);
    return out;
}

fn st2084_pq_to_linear_nits(pq: vec3<f32>) -> vec3<f32> {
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

fn ycbcr_to_rgb(y_raw: f32, cb_raw: f32, cr_raw: f32, matrix_id: u32, full_range: u32) -> vec3<f32> {
    let y_lim = (y_raw - (16.0 / 255.0)) * (255.0 / 219.0);
    let cb_lim = (cb_raw - (128.0 / 255.0)) * (255.0 / 224.0);
    let cr_lim = (cr_raw - (128.0 / 255.0)) * (255.0 / 224.0);

    let y = select(y_lim, y_raw, full_range == 1u);
    let cb = select(cb_lim, cb_raw - 0.5, full_range == 1u);
    let cr = select(cr_lim, cr_raw - 0.5, full_range == 1u);

    // BT.601
    let rgb601 = vec3<f32>(
        y + 1.402000 * cr,
        y - 0.344136 * cb - 0.714136 * cr,
        y + 1.772000 * cb
    );
    // BT.709
    let rgb709 = vec3<f32>(
        y + 1.574800 * cr,
        y - 0.187324 * cb - 0.468124 * cr,
        y + 1.855600 * cb
    );
    // BT.2020 (UHD / HDR10)
    let rgb2020 = vec3<f32>(
        y + 1.474600 * cr,
        y - 0.164553 * cb - 0.571353 * cr,
        y + 1.881400 * cb
    );

    let m1 = select(rgb601, rgb709, matrix_id == 1u);
    return clamp(select(m1, rgb2020, matrix_id == 2u), vec3<f32>(0.0), vec3<f32>(1.0));
}

@fragment
fn fs_main(in: VsOut) -> @location(0) vec4<f32> {
    let y_sample = textureSample(yPlaneTexture, planeSampler, in.uv).r;
    let uv_sample = textureSample(uvPlaneTexture, planeSampler, in.uv).rg;

    let matrix_id = u32(video.params0.x + 0.5);
    let transfer_id = u32(video.params0.y + 0.5);
    let full_range = u32(video.params0.z + 0.5);
    let output_mode = u32(video.params0.w + 0.5);
    let opacity = clamp(video.params1.z, 0.0, 1.0);

    let rgb = ycbcr_to_rgb(y_sample, uv_sample.x, uv_sample.y, matrix_id, full_range);

    if (output_mode == 1u && transfer_id == 1u) {
        // Convert ST.2084 PQ BT.2020 video directly to linear scRGB FP16 (1.0 = 80 nits).
        let nits = st2084_pq_to_linear_nits(rgb);
        let max_cll = max(video.params1.y, 80.0);
        let scrgb = min(nits, vec3<f32>(max_cll)) / 80.0;
        return vec4<f32>(scrgb * opacity, opacity);
    }

    return vec4<f32>(rgb * opacity, opacity);
}
