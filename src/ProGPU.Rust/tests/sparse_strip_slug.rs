//! Rust parity integration & GPU differential tests for GPU-driven Sparse-Strip
//! vector rendering and Slug quadratic/cubic curve glyph rendering.

use progpu::{
    Error,
    font::ManagedFont,
    path::{ExecutionPreference, FillRule},
    text::slug::{
        SLUG_CURVE_LINE, SlugCurve, SlugExecutionPath, SlugGlyphCache, SlugGlyphSampleMode,
        append_monotone_cubic, render_slug_glyphs_scalar, render_slug_glyphs_simd,
        resolve_slug_execution,
    },
    vector::{
        Matrix4,
        sparse_strip::{
            SPARSE_SEG_CUBIC, SPARSE_SEG_LINE, SPARSE_SEG_QUAD, SparseCurveSegment,
            SparseGradientStop, SparsePaint, SparseStripExecutionPath, SparseStripScene,
            render_sparse_strips_scalar, render_sparse_strips_simd, resolve_sparse_strip_execution,
        },
    },
};

fn rect_curves(x0: f32, y0: f32, x1: f32, y1: f32) -> Vec<SparseCurveSegment> {
    let mk = |a: [f32; 2], b: [f32; 2]| SparseCurveSegment {
        p0: a,
        p1: b,
        segment_type: SPARSE_SEG_LINE,
        ..Default::default()
    };
    vec![
        mk([x0, y0], [x1, y0]),
        mk([x1, y0], [x1, y1]),
        mk([x1, y1], [x0, y1]),
        mk([x0, y1], [x0, y0]),
    ]
}

fn build_complex_vector_scene() -> SparseStripScene {
    let mut scene = SparseStripScene::new();

    // 1. Large solid rectangle exercising O(1) interior solid spans
    let bg_rect = rect_curves(8.0, 8.0, 118.0, 86.0);
    scene.add_curves(
        &bg_rect,
        Matrix4::IDENTITY,
        FillRule::NonZero,
        &SparsePaint::Solid([0.15, 0.35, 0.65, 1.0]),
        1.0,
        None,
    );

    // 2. Concentric EvenOdd ring
    let mut ring = rect_curves(18.0, 16.0, 64.0, 74.0);
    ring.extend(rect_curves(30.0, 28.0, 52.0, 62.0));
    scene.add_curves(
        &ring,
        Matrix4::IDENTITY,
        FillRule::EvenOdd,
        &SparsePaint::Solid([0.90, 0.25, 0.20, 1.0]),
        1.0,
        None,
    );

    // 3. Curved cubic + quadratic droplet with linear gradient
    let droplet = vec![
        SparseCurveSegment {
            p0: [92.0, 16.0],
            p1: [118.0, 36.0],
            p2: [118.0, 68.0],
            p3: [92.0, 78.0],
            segment_type: SPARSE_SEG_CUBIC,
            ..Default::default()
        },
        SparseCurveSegment {
            p0: [92.0, 78.0],
            p1: [64.0, 66.0],
            p2: [72.0, 40.0],
            segment_type: SPARSE_SEG_QUAD,
            ..Default::default()
        },
        SparseCurveSegment {
            p0: [72.0, 40.0],
            p1: [78.0, 24.0],
            p2: [92.0, 16.0],
            segment_type: SPARSE_SEG_QUAD,
            ..Default::default()
        },
    ];
    scene.add_curves(
        &droplet,
        Matrix4::IDENTITY,
        FillRule::NonZero,
        &SparsePaint::LinearGradient {
            start: [68.0, 16.0],
            end: [114.0, 76.0],
            spread: 0,
            stops: vec![
                SparseGradientStop {
                    color: [0.10, 0.90, 0.35, 0.85],
                    offset: 0.0,
                    ..Default::default()
                },
                SparseGradientStop {
                    color: [0.95, 0.80, 0.15, 0.85],
                    offset: 1.0,
                    ..Default::default()
                },
            ],
            opacity: 1.0,
        },
        1.0,
        None,
    );

    // 4. Clipped radial gradient circle
    let k = 0.552_284_8_f32;
    let r = 22.0f32;
    let c = r * k;
    let cx = 64.0f32;
    let cy = 48.0f32;
    let circle = vec![
        SparseCurveSegment {
            p0: [cx + r, cy],
            p1: [cx + r, cy + c],
            p2: [cx + c, cy + r],
            p3: [cx, cy + r],
            segment_type: SPARSE_SEG_CUBIC,
            ..Default::default()
        },
        SparseCurveSegment {
            p0: [cx, cy + r],
            p1: [cx - c, cy + r],
            p2: [cx - r, cy + c],
            p3: [cx - r, cy],
            segment_type: SPARSE_SEG_CUBIC,
            ..Default::default()
        },
        SparseCurveSegment {
            p0: [cx - r, cy],
            p1: [cx - r, cy - c],
            p2: [cx - c, cy - r],
            p3: [cx, cy - r],
            segment_type: SPARSE_SEG_CUBIC,
            ..Default::default()
        },
        SparseCurveSegment {
            p0: [cx, cy - r],
            p1: [cx + c, cy - r],
            p2: [cx + r, cy - c],
            p3: [cx + r, cy],
            segment_type: SPARSE_SEG_CUBIC,
            ..Default::default()
        },
    ];
    scene.add_curves(
        &circle,
        Matrix4::IDENTITY,
        FillRule::NonZero,
        &SparsePaint::RadialGradient {
            center: [cx, cy],
            radius: r,
            spread: 0,
            stops: vec![
                SparseGradientStop {
                    color: [1.0, 1.0, 1.0, 0.75],
                    offset: 0.0,
                    ..Default::default()
                },
                SparseGradientStop {
                    color: [0.25, 0.10, 0.85, 0.75],
                    offset: 1.0,
                    ..Default::default()
                },
            ],
            opacity: 1.0,
        },
        1.0,
        Some([0.0, 0.0, 128.0, 56.0]),
    );

    scene
}

fn assert_images_close(
    expected: &[u32],
    actual: &[u32],
    width: u32,
    height: u32,
    max_channel_diff: i32,
    max_mismatch_fraction: f64,
) {
    assert_eq!(expected.len(), actual.len());
    let mut mismatches = 0usize;
    let mut worst = 0i32;
    for (&a, &b) in expected.iter().zip(actual.iter()) {
        let dr = ((a & 255) as i32 - (b & 255) as i32).abs();
        let dg = (((a >> 8) & 255) as i32 - ((b >> 8) & 255) as i32).abs();
        let db = (((a >> 16) & 255) as i32 - ((b >> 16) & 255) as i32).abs();
        let da = (((a >> 24) & 255) as i32 - ((b >> 24) & 255) as i32).abs();
        let d = dr.max(dg).max(db).max(da);
        if d > worst {
            worst = d;
        }
        if d > max_channel_diff {
            mismatches += 1;
        }
    }
    let frac = mismatches as f64 / f64::from(width * height);
    assert!(
        frac <= max_mismatch_fraction,
        "differential exceeded threshold: {mismatches}/{} ({:.3}% > {:.3}%), worst diff {worst}",
        width * height,
        frac * 100.0,
        max_mismatch_fraction * 100.0
    );
}

fn ortho_projection(width: u32, height: u32) -> Matrix4 {
    Matrix4([
        [2.0 / width as f32, 0.0, 0.0, 0.0],
        [0.0, -2.0 / height as f32, 0.0, 0.0],
        [0.0, 0.0, 1.0, 0.0],
        [-1.0, 1.0, 0.0, 1.0],
    ])
}

#[test]
fn execution_policy_resolves_and_fails_closed() {
    assert_eq!(
        resolve_sparse_strip_execution(ExecutionPreference::Automatic, true).unwrap(),
        SparseStripExecutionPath::NativeCompute
    );
    assert_eq!(
        resolve_sparse_strip_execution(ExecutionPreference::Automatic, false).unwrap(),
        SparseStripExecutionPath::RasterShader
    );
    assert!(matches!(
        resolve_sparse_strip_execution(ExecutionPreference::NativeCompute, false),
        Err(Error::UnsupportedExecution)
    ));
    assert_eq!(
        resolve_sparse_strip_execution(ExecutionPreference::CpuSimd, false).unwrap(),
        SparseStripExecutionPath::IntrinsicSimdCpu
    );
    assert_eq!(
        resolve_sparse_strip_execution(ExecutionPreference::ScalarReference, false).unwrap(),
        SparseStripExecutionPath::ScalarCpu
    );

    assert_eq!(
        resolve_slug_execution(ExecutionPreference::Automatic, true).unwrap(),
        SlugExecutionPath::RasterShader
    );
    assert_eq!(
        resolve_slug_execution(ExecutionPreference::NativeCompute, true).unwrap(),
        SlugExecutionPath::NativeCompute
    );
    assert!(matches!(
        resolve_slug_execution(ExecutionPreference::NativeCompute, false),
        Err(Error::UnsupportedExecution)
    ));
}

#[test]
fn cpu_simd_matches_scalar_oracle_for_sparse_strips_and_slug() {
    let width = 128u32;
    let height = 96u32;
    let clear = [0.05f32, 0.08, 0.12, 1.0];
    let scene = build_complex_vector_scene();

    let mut scalar_px = vec![0u32; (width * height) as usize];
    let mut simd_px = vec![0u32; (width * height) as usize];
    let scalar_out = render_sparse_strips_scalar(&scene, width, height, 1.0, clear, &mut scalar_px);
    let simd_out = render_sparse_strips_simd(&scene, width, height, 1.0, clear, &mut simd_px);

    assert!(scalar_out.counters.strip_count > 0);
    assert_eq!(
        scalar_out.counters.strip_count,
        simd_out.counters.strip_count
    );
    assert_images_close(&scalar_px, &simd_px, width, height, 1, 0.001);

    // Slug CPU SIMD vs Scalar on real authored TrueType quadratic font + monotone cubic glyph
    let font_bytes = include_bytes!("../../../tests/Shared/ProGPU-Authored-Curve-Scan-1.ttf");
    let font = ManagedFont::new(font_bytes.as_slice(), 0).expect("valid test font");
    let mut cache = SlugGlyphCache::new();
    let mut instances = Vec::new();
    for (idx, glyph_id) in [1u16, 2u16, 3u16].into_iter().enumerate() {
        if let Ok(Some((hdr_idx, min_b, max_b))) =
            cache.get_or_add_managed_font_glyph(1, &font, glyph_id)
        {
            let em_scale = 48.0 / f32::from(font.metadata().units_per_em.max(1));
            let tx = 14.0 + idx as f32 * 30.0;
            let ty = 72.0;
            instances.push(progpu::text::slug::SlugGlyphInstance {
                transform: [
                    [em_scale, 0.0, 0.0, 0.0],
                    [0.0, -em_scale, 0.0, 0.0],
                    [0.0, 0.0, 1.0, 0.0],
                    [tx, ty, 0.0, 1.0],
                ],
                color: [0.95, 0.92, 0.85, 1.0],
                bounds_min: min_b,
                bounds_max: max_b,
                glyph_index: hdr_idx,
                sample_mode: SlugGlyphSampleMode::Analytic as u32,
                extra: [0.0, 1.0, 0.0, 0.0],
                ..Default::default()
            });
        }
    }

    // Add a monotone-split CFF-style cubic Bezier outline
    let mut cubic_curves = Vec::new();
    append_monotone_cubic(
        [0.0, 44.0],
        [0.0, 10.0],
        [26.0, 0.0],
        [26.0, 24.0],
        &mut cubic_curves,
    );
    append_monotone_cubic(
        [26.0, 24.0],
        [26.0, 44.0],
        [12.0, 48.0],
        [0.0, 44.0],
        &mut cubic_curves,
    );
    cubic_curves.push(SlugCurve {
        p0: [0.0, 44.0],
        p1: [0.0, 44.0],
        curve_kind: SLUG_CURVE_LINE,
        ..Default::default()
    });
    let (cubic_hdr, cmin, cmax) = cache
        .add_curves(&cubic_curves, FillRule::NonZero)
        .expect("cubic glyph");
    instances.push(progpu::text::slug::SlugGlyphInstance {
        transform: [
            [1.0, 0.0, 0.0, 0.0],
            [0.0, 1.0, 0.0, 0.0],
            [0.0, 0.0, 1.0, 0.0],
            [92.0, 22.0, 0.0, 1.0],
        ],
        color: [0.25, 0.92, 0.65, 1.0],
        bounds_min: cmin,
        bounds_max: cmax,
        glyph_index: cubic_hdr,
        sample_mode: SlugGlyphSampleMode::Analytic as u32,
        extra: [0.0, 1.0, 0.0, 0.0],
        ..Default::default()
    });

    let proj = ortho_projection(width, height);
    let mut slug_scalar = vec![0u32; (width * height) as usize];
    let mut slug_simd = vec![0u32; (width * height) as usize];
    render_slug_glyphs_scalar(
        &cache,
        &instances,
        &proj.0,
        width,
        height,
        0xFF10_1418,
        &mut slug_scalar,
    );
    render_slug_glyphs_simd(
        &cache,
        &instances,
        &proj.0,
        width,
        height,
        0xFF10_1418,
        &mut slug_simd,
    );

    let ink = slug_scalar.iter().filter(|&&p| p != 0xFF10_1418).count();
    assert!(ink > 200, "expected > 200 Slug CPU ink pixels, got {ink}");
    assert_images_close(&slug_scalar, &slug_simd, width, height, 1, 0.001);
}

#[test]
fn slug_real_opentype_cff_cubic_font_extraction_and_render() {
    let font_path = std::path::Path::new(env!("CARGO_MANIFEST_DIR"))
        .join("src/ProGPU.Fonts.Noto/Fonts/NotoSansCJKjp-Regular.otf");
    let font_bytes = std::fs::read(&font_path).expect("NotoSansCJKjp-Regular.otf must exist");
    let font = ManagedFont::new(font_bytes.as_slice(), 0).expect("valid OpenType CFF font");

    let mut cache = SlugGlyphCache::new();
    let chars = ['の', 'あ', '描'];
    let mut glyph_entries = Vec::new();
    for ch in chars {
        let gid = font.glyph_index(ch as u32).expect("CJK glyph id");
        assert_ne!(gid, 0, "expected non-zero glyph id for {ch}");
        let entry = cache
            .get_or_add_managed_font_glyph(42, &font, gid)
            .expect("CFF glyph extraction succeeded")
            .expect("CFF glyph must produce Slug curves");
        glyph_entries.push(entry);
    }

    let cubic_count = cache
        .curves()
        .iter()
        .filter(|c| c.curve_kind == progpu::text::slug::SLUG_CURVE_CUBIC)
        .count();
    assert!(
        cubic_count > 10,
        "expected genuine OpenType CFF cubic curves in Slug cache, found {cubic_count}"
    );

    let width = 160u32;
    let height = 80u32;
    let proj = ortho_projection(width, height);
    let em_scale = 44.0 / f32::from(font.metadata().units_per_em.max(1));
    let mut instances = Vec::new();
    for (i, &(hdr, bmin, bmax)) in glyph_entries.iter().enumerate() {
        let tx = 8.0 + i as f32 * 50.0;
        let ty = 62.0;
        instances.push(progpu::text::slug::SlugGlyphInstance {
            transform: [
                [em_scale, 0.0, 0.0, 0.0],
                [0.0, -em_scale, 0.0, 0.0],
                [0.0, 0.0, 1.0, 0.0],
                [tx, ty, 0.0, 1.0],
            ],
            color: [0.96, 0.94, 0.90, 1.0],
            bounds_min: bmin,
            bounds_max: bmax,
            glyph_index: hdr,
            sample_mode: SlugGlyphSampleMode::Supersampled2x2 as u32,
            flags: 1,
            extra: [0.0, 1.0, 0.35, 0.0],
            ..Default::default()
        });
    }

    let clear = 0xFF10_1418u32;
    let mut scalar_px = vec![clear; (width * height) as usize];
    let mut simd_px = vec![clear; (width * height) as usize];
    progpu::text::slug::render_slug_glyphs_scalar(
        &cache,
        &instances,
        &proj.0,
        width,
        height,
        clear,
        &mut scalar_px,
    );
    progpu::text::slug::render_slug_glyphs_simd(
        &cache,
        &instances,
        &proj.0,
        width,
        height,
        clear,
        &mut simd_px,
    );

    let ink = scalar_px.iter().filter(|&&p| p != clear).count();
    assert!(
        ink > 500,
        "expected visible OpenType CFF cubic Slug glyphs, got {ink} ink pixels"
    );
    assert_images_close(&scalar_px, &simd_px, width, height, 1, 0.001);
}

#[cfg(feature = "gpu")]
#[test]
#[ignore = "requires an actual GPU device"]
fn gpu_sparse_strip_and_slug_differential_and_pinch_zoom_zero_reupload() {
    use progpu::{
        renderer::{AdapterSelectionPolicy, select_adapter},
        text::slug::{SlugGlyphGpuEngine, SlugGlyphInstance},
        vector::sparse_strip::SparseStripGpuEngine,
    };

    pollster::block_on(async {
        let policy = AdapterSelectionPolicy::from_env().expect("valid adapter policy");
        let desc = wgpu::InstanceDescriptor {
            backends: policy.backends,
            flags: policy.instance_flags(),
            ..wgpu::InstanceDescriptor::new_without_display_handle()
        };
        let instance = wgpu::Instance::new(desc);
        let (adapter, _diag) = select_adapter(&instance, None, policy)
            .await
            .expect("Vulkan/Lavapipe GPU adapter required");
        let (device, queue) = adapter
            .request_device(&wgpu::DeviceDescriptor {
                label: Some("SparseStrip/Slug Test Device"),
                ..Default::default()
            })
            .await
            .expect("device creation");

        // 1. SparseStrip 5-path differential verification on real GPU (including semi-transparent clear!)
        let width = 128u32;
        let height = 96u32;
        let clear = [0.20f32, 0.35, 0.55, 0.50];
        let scene = build_complex_vector_scene();

        let gpu_engine =
            SparseStripGpuEngine::new(&device, &queue, ExecutionPreference::NativeCompute)
                .expect("native compute sparse strip");
        let hybrid_engine =
            SparseStripGpuEngine::new(&device, &queue, ExecutionPreference::GpuShader)
                .expect("hybrid sparse strip");
        let simd_engine = SparseStripGpuEngine::new(&device, &queue, ExecutionPreference::CpuSimd)
            .expect("simd sparse strip");
        let scalar_engine =
            SparseStripGpuEngine::new(&device, &queue, ExecutionPreference::ScalarReference)
                .expect("scalar sparse strip");

        let (gpu_indirect, gpu_counters) = gpu_engine
            .render_to_rgba(&scene, width, height, 1.0, clear, false)
            .unwrap();
        let (gpu_compute, comp_counters) = gpu_engine
            .render_to_rgba(&scene, width, height, 1.0, clear, true)
            .unwrap();
        let (hybrid_px, _) = hybrid_engine
            .render_to_rgba(&scene, width, height, 1.0, clear, false)
            .unwrap();
        let (simd_px, _) = simd_engine
            .render_to_rgba(&scene, width, height, 1.0, clear, false)
            .unwrap();
        let (scalar_px, _) = scalar_engine
            .render_to_rgba(&scene, width, height, 1.0, clear, false)
            .unwrap();

        assert_eq!(gpu_counters.overflow_flags, 0);
        assert_eq!(comp_counters.overflow_flags, 0);
        assert!(gpu_counters.strip_count > 0);
        assert_images_close(&scalar_px, &simd_px, width, height, 1, 0.001);
        assert_images_close(&gpu_compute, &gpu_indirect, width, height, 2, 0.002);
        assert_images_close(&scalar_px, &gpu_indirect, width, height, 8, 0.015);
        assert_images_close(&scalar_px, &hybrid_px, width, height, 4, 0.005);

        // 1b. Transformed linear & radial gradients under pinch-zoom camera matrix
        let mut zoom_scene = SparseStripScene::new();
        let zoom_xform = Matrix4([
            [2.2, 0.0, 0.0, 0.0],
            [0.0, 2.2, 0.0, 0.0],
            [0.0, 0.0, 1.0, 0.0],
            [-24.0, -16.0, 0.0, 1.0],
        ]);
        zoom_scene.add_curves(
            &rect_curves(14.0, 12.0, 62.0, 50.0),
            zoom_xform,
            FillRule::NonZero,
            &SparsePaint::LinearGradient {
                start: [14.0, 12.0],
                end: [62.0, 50.0],
                spread: 0,
                stops: vec![
                    SparseGradientStop {
                        color: [0.95, 0.25, 0.15, 1.0],
                        offset: 0.0,
                        ..Default::default()
                    },
                    SparseGradientStop {
                        color: [0.15, 0.45, 0.95, 1.0],
                        offset: 1.0,
                        ..Default::default()
                    },
                ],
                opacity: 1.0,
            },
            1.0,
            None,
        );
        let (zoom_gpu, zoom_cnt) = gpu_engine
            .render_to_rgba(&zoom_scene, width, height, 1.0, [0.0, 0.0, 0.0, 1.0], false)
            .unwrap();
        let (zoom_cpu, _) = scalar_engine
            .render_to_rgba(&zoom_scene, width, height, 1.0, [0.0, 0.0, 0.0, 1.0], false)
            .unwrap();
        assert_eq!(zoom_cnt.overflow_flags, 0);
        assert_images_close(&zoom_cpu, &zoom_gpu, width, height, 4, 0.005);

        // 2. Slug GPU Fragment vs GPU Compute vs SIMD vs Scalar + 20-frame pinch-zoom zero-upload test
        let font_bytes = include_bytes!("../../../tests/Shared/ProGPU-Authored-Curve-Scan-1.ttf");
        let font = ManagedFont::new(font_bytes.as_slice(), 0).expect("valid test font");
        let proj = ortho_projection(width, height);
        let clear_u32 = 0xFF10_1418u32;

        let mut frag_slug =
            SlugGlyphGpuEngine::new(&device, &queue, ExecutionPreference::GpuShader).unwrap();
        let mut comp_slug =
            SlugGlyphGpuEngine::new(&device, &queue, ExecutionPreference::NativeCompute).unwrap();
        let mut simd_slug =
            SlugGlyphGpuEngine::new(&device, &queue, ExecutionPreference::CpuSimd).unwrap();
        let mut scalar_slug =
            SlugGlyphGpuEngine::new(&device, &queue, ExecutionPreference::ScalarReference).unwrap();

        let mut quad_o_curves = Vec::new();
        // Outer TrueType-style quadratic ring + inner counter (em-space 0..1000)
        let mk_q = |p0: [f32; 2], p1: [f32; 2], p2: [f32; 2]| SlugCurve {
            p0,
            p1,
            p2,
            curve_kind: progpu::text::slug::SLUG_CURVE_QUAD,
            ..Default::default()
        };
        quad_o_curves.push(mk_q([500.0, 0.0], [950.0, 0.0], [950.0, 500.0]));
        quad_o_curves.push(mk_q([950.0, 500.0], [950.0, 1000.0], [500.0, 1000.0]));
        quad_o_curves.push(mk_q([500.0, 1000.0], [50.0, 1000.0], [50.0, 500.0]));
        quad_o_curves.push(mk_q([50.0, 500.0], [50.0, 0.0], [500.0, 0.0]));
        // Inner counter (opposite winding)
        quad_o_curves.push(mk_q([500.0, 220.0], [270.0, 220.0], [270.0, 500.0]));
        quad_o_curves.push(mk_q([270.0, 500.0], [270.0, 780.0], [500.0, 780.0]));
        quad_o_curves.push(mk_q([500.0, 780.0], [730.0, 780.0], [730.0, 500.0]));
        quad_o_curves.push(mk_q([730.0, 500.0], [730.0, 220.0], [500.0, 220.0]));

        let mut cubic_curves = Vec::new();
        append_monotone_cubic(
            [0.0, 44.0],
            [0.0, 10.0],
            [26.0, 0.0],
            [26.0, 24.0],
            &mut cubic_curves,
        );
        append_monotone_cubic(
            [26.0, 24.0],
            [26.0, 44.0],
            [12.0, 48.0],
            [0.0, 44.0],
            &mut cubic_curves,
        );

        let populate = |engine: &mut SlugGlyphGpuEngine| {
            engine.begin_frame();
            for (i, gid) in [1u16, 2u16, 3u16].into_iter().enumerate() {
                let world = Matrix4([
                    [1.0, 0.0, 0.0, 0.0],
                    [0.0, 1.0, 0.0, 0.0],
                    [0.0, 0.0, 1.0, 0.0],
                    [12.0 + i as f32 * 20.0, 72.0, 0.0, 1.0],
                ]);
                let _ = engine
                    .add_managed_font_glyph(
                        1,
                        &font,
                        gid,
                        48.0,
                        world,
                        [0.95, 0.92, 0.85, 1.0],
                        SlugGlyphSampleMode::Analytic,
                    )
                    .unwrap();
            }
            let (q_hdr, qmin, qmax) = engine
                .cache_mut()
                .add_curves(&quad_o_curves, FillRule::NonZero)
                .unwrap();
            let q_scale = 0.048f32;
            engine.add_instance(SlugGlyphInstance {
                transform: [
                    [q_scale, 0.0, 0.0, 0.0],
                    [0.0, -q_scale, 0.0, 0.0],
                    [0.0, 0.0, 1.0, 0.0],
                    [34.0, 72.0, 0.0, 1.0],
                ],
                color: [0.95, 0.92, 0.85, 1.0],
                bounds_min: qmin,
                bounds_max: qmax,
                glyph_index: q_hdr,
                sample_mode: SlugGlyphSampleMode::Supersampled2x2 as u32,
                flags: 1,
                extra: [0.0, 1.0, 0.35, 0.0],
                ..Default::default()
            });

            let (c_hdr, cmin, cmax) = engine
                .cache_mut()
                .add_curves(&cubic_curves, FillRule::NonZero)
                .unwrap();
            engine.add_cached_instance(
                c_hdr,
                cmin,
                cmax,
                Matrix4([
                    [1.0, 0.0, 0.0, 0.0],
                    [0.0, 1.0, 0.0, 0.0],
                    [0.0, 0.0, 1.0, 0.0],
                    [90.0, 22.0, 0.0, 1.0],
                ]),
                [0.25, 0.92, 0.65, 1.0],
                SlugGlyphSampleMode::Analytic,
            );
            q_hdr
        };

        let q_hdr = populate(&mut frag_slug);
        populate(&mut comp_slug);
        populate(&mut simd_slug);
        populate(&mut scalar_slug);

        let frag_px = frag_slug
            .render_to_rgba(proj, width, height, 1.0, clear_u32)
            .unwrap();
        let comp_px = comp_slug
            .render_to_rgba(proj, width, height, 1.0, clear_u32)
            .unwrap();
        let simd_px = simd_slug
            .render_to_rgba(proj, width, height, 1.0, clear_u32)
            .unwrap();
        let scalar_px = scalar_slug
            .render_to_rgba(proj, width, height, 1.0, clear_u32)
            .unwrap();

        assert!(frag_slug.total_uploaded_cache_bytes() > 0);
        let ink = frag_px.iter().filter(|&&p| p != clear_u32).count();
        assert!(ink > 400, "expected > 400 GPU Slug ink pixels, got {ink}");

        assert_images_close(&scalar_px, &simd_px, width, height, 1, 0.001);
        assert_images_close(&scalar_px, &comp_px, width, height, 3, 0.005);
        assert_images_close(&comp_px, &frag_px, width, height, 8, 0.02);

        // 20-frame continuous pinch-zoom sweep: ZERO curve/band cache bytes re-uploaded!
        let hdr = frag_slug.cache().headers()[q_hdr as usize];
        for step in 0..20u32 {
            let zoom = 0.25 * (1.28f32).powi(step as i32);
            frag_slug.begin_frame();
            let s = 0.048 * zoom;
            let world = Matrix4([
                [s, 0.0, 0.0, 0.0],
                [0.0, -s, 0.0, 0.0],
                [0.0, 0.0, 1.0, 0.0],
                [64.0 - 160.0 * s, 48.0 + 500.0 * s, 0.0, 1.0],
            ]);
            frag_slug.add_cached_instance(
                q_hdr,
                hdr.bounds_min,
                hdr.bounds_max,
                world,
                [1.0, 1.0, 1.0, 1.0],
                SlugGlyphSampleMode::Analytic,
            );
            let frame_px = frag_slug
                .render_to_rgba(proj, width, height, 1.0, clear_u32)
                .unwrap();
            assert_eq!(
                frag_slug.last_frame_uploaded_cache_bytes(),
                0,
                "zoom {zoom}x must upload 0 cache bytes"
            );
            assert!(
                frame_px.iter().any(|&p| p != clear_u32),
                "zoom {zoom}x rendered empty"
            );
        }
    });
}
