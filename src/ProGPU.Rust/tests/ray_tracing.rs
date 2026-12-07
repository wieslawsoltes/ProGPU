//! Unit, shader-validation, CPU reference, and live GPU tests for `progpu::ray_tracing`.

use progpu::ray_tracing::{
    CpuRayTracer, RayTracingBackendPreference, RayTracingCapabilities, RayTracingError,
    RayTracingPresetScene, RayTracingRenderSettings, RayTracingSceneBuffers, RayTracingTier,
};

#[test]
fn preset_scenes_build_valid_bvh_and_buffers() {
    for preset in RayTracingPresetScene::ALL {
        let scene = preset.build();
        assert!(!scene.meshes.is_empty(), "{preset:?} has meshes");
        assert!(!scene.instances.is_empty(), "{preset:?} has instances");
        assert!(!scene.materials.is_empty(), "{preset:?} has materials");
        let buffers = RayTracingSceneBuffers::from_scene(&scene);
        assert_eq!(buffers.hw_triangles.len(), scene.total_triangle_count());
        assert_eq!(buffers.bvh_triangles.len(), buffers.hw_triangles.len());
        assert!(!buffers.bvh_nodes.is_empty());
        assert_eq!(
            buffers.instance_triangle_offsets.len(),
            scene.instances.len()
        );
        assert_eq!(buffers.instance_meta.len(), scene.instances.len());
        assert_eq!(buffers.mesh_triangle_offsets.len(), scene.meshes.len());
        assert!(
            !buffers.mesh_triangles.is_empty(),
            "{preset:?} has unique object-space mesh triangles"
        );
        // Verify root node bounds are finite and non-inverted.
        let root = &buffers.bvh_nodes[0];
        for axis in 0..3 {
            assert!(root.min_bounds[axis].is_finite());
            assert!(root.max_bounds[axis].is_finite());
            assert!(root.min_bounds[axis] <= root.max_bounds[axis]);
        }
    }

    // Verify true BLAS mesh sharing: ShadowBenchmark instantiates 25 spheres from 1 unique mesh,
    // so `mesh_triangles` must be much smaller than expanded `hw_triangles`.
    let bench = RayTracingPresetScene::ShadowBenchmark.build();
    let bench_bufs = RayTracingSceneBuffers::from_scene(&bench);
    assert!(
        bench_bufs.mesh_triangles.len() * 5 < bench_bufs.hw_triangles.len(),
        "expected unique mesh triangle sharing: mesh_triangles={} vs hw_triangles={}",
        bench_bufs.mesh_triangles.len(),
        bench_bufs.hw_triangles.len(),
    );
}

#[test]
fn cpu_ray_tracer_renders_non_trivial_cornell_and_spheres() {
    for preset in [
        RayTracingPresetScene::CornellBox,
        RayTracingPresetScene::ReflectiveSpheres,
    ] {
        let scene = preset.build();
        let buffers = RayTracingSceneBuffers::from_scene(&scene);
        let mut tracer = CpuRayTracer::new();
        let settings = RayTracingRenderSettings {
            width: 48,
            height: 32,
            samples_per_frame: 2,
            max_bounces: 3,
            frame_index: 0,
            ..Default::default()
        };
        let rgba = tracer.render_rgba8(&scene, &buffers, &settings);
        assert_eq!(rgba.len(), 48 * 32 * 4);

        let mut non_black = 0usize;
        let mut min_luma = 255u8;
        let mut max_luma = 0u8;
        for px in rgba.chunks_exact(4) {
            assert_eq!(px[3], 255);
            let luma = ((u16::from(px[0]) + u16::from(px[1]) + u16::from(px[2])) / 3) as u8;
            if luma > 8 {
                non_black += 1;
            }
            min_luma = min_luma.min(luma);
            max_luma = max_luma.max(luma);
        }
        assert!(
            non_black > 48 * 32 / 2,
            "{preset:?} expected majority lit pixels, got {non_black}"
        );
        assert!(
            max_luma.saturating_sub(min_luma) > 40,
            "{preset:?} expected visible lighting contrast, got {min_luma}..{max_luma}"
        );
    }
}

#[test]
fn cpu_only_capabilities_reject_gpu_tiers_cleanly() {
    let caps = RayTracingCapabilities::cpu_only();
    assert_eq!(caps.best_tier, RayTracingTier::CpuReference);
    assert_eq!(
        caps.resolve_tier(RayTracingBackendPreference::Auto)
            .unwrap(),
        RayTracingTier::CpuReference
    );
    assert!(matches!(
        caps.resolve_tier(RayTracingBackendPreference::HardwarePipeline),
        Err(RayTracingError::UnsupportedFeature(_))
    ));
    assert!(matches!(
        caps.resolve_tier(RayTracingBackendPreference::HardwareRayQuery),
        Err(RayTracingError::UnsupportedFeature(_))
    ));
    assert!(matches!(
        caps.resolve_tier(RayTracingBackendPreference::ComputeBvh),
        Err(RayTracingError::UnsupportedFeature(_))
    ));
}

#[test]
fn canonical_ray_tracing_shaders_validate_with_explicit_naga_capabilities() {
    let cases = [
        (
            "RayTracingComputeBvh.wgsl",
            progpu::shaders::RAY_TRACING_COMPUTE_BVH,
            naga::valid::Capabilities::empty(),
        ),
        (
            "RayTracingQuery.wgsl",
            progpu::shaders::RAY_TRACING_QUERY,
            naga::valid::Capabilities::RAY_QUERY,
        ),
        (
            "RayTracingQueryVertexReturn.wgsl",
            progpu::shaders::RAY_TRACING_QUERY_VERTEX_RETURN,
            naga::valid::Capabilities::RAY_QUERY
                | naga::valid::Capabilities::RAY_HIT_VERTEX_POSITION,
        ),
        (
            "RayTracingPipeline.wgsl",
            progpu::shaders::RAY_TRACING_PIPELINE,
            naga::valid::Capabilities::RAY_TRACING_PIPELINE
                | naga::valid::Capabilities::PRIMITIVE_INDEX,
        ),
        (
            "RayTracingPipelineReorder.wgsl",
            progpu::shaders::RAY_TRACING_PIPELINE_REORDER,
            naga::valid::Capabilities::RAY_TRACING_PIPELINE
                | naga::valid::Capabilities::RAY_TRACING_INVOCATION_REORDER
                | naga::valid::Capabilities::PRIMITIVE_INDEX,
        ),
    ];

    for (name, source, caps) in cases {
        let module = naga::front::wgsl::parse_str(source)
            .unwrap_or_else(|e| panic!("{name}: {}", e.emit_to_string(source)));
        naga::valid::Validator::new(naga::valid::ValidationFlags::all(), caps)
            .validate(&module)
            .unwrap_or_else(|e| panic!("{name}: {}", e.emit_to_string(source)));
        assert!(!module.entry_points.is_empty(), "{name}");
    }
}

#[cfg(feature = "gpu")]
#[test]
#[ignore = "requires a live WebGPU adapter"]
fn gpu_compute_bvh_ray_tracer_renders_and_matches_cpu_reference() {
    use progpu::ray_tracing::{RayTracingRenderer, request_ray_tracing_device};

    let instance =
        progpu::wgpu::Instance::new(progpu::wgpu::InstanceDescriptor::new_without_display_handle());
    let adapter = pollster::block_on(instance.request_adapter(
        &progpu::wgpu::RequestAdapterOptions {
            power_preference: progpu::wgpu::PowerPreference::HighPerformance,
            compatible_surface: None,
            force_fallback_adapter: false,
            apply_limit_buckets: false,
        },
    ))
    .expect("WebGPU adapter required");

    let adapter_caps = RayTracingCapabilities::from_adapter(&adapter);
    assert!(adapter_caps.supports_compute_bvh);

    let (device, queue, dev_caps) = pollster::block_on(request_ray_tracing_device(
        &adapter,
        Some("ProGPU RayTracing GPU Test"),
        progpu::wgpu::Features::empty(),
        progpu::wgpu::ExperimentalFeatures::disabled(),
    ))
    .expect("request_ray_tracing_device failed");

    let mut renderer =
        RayTracingRenderer::new(device, queue, dev_caps.adapter_summary).expect("renderer init");
    let scene = RayTracingPresetScene::CornellBox.build();
    let buffers = RayTracingSceneBuffers::from_scene(&scene);
    renderer.set_scene(scene.clone()).expect("set_scene");

    let mut settings = RayTracingRenderSettings {
        width: 96,
        height: 64,
        samples_per_frame: 4,
        max_bounces: 4,
        frame_index: 0,
        enable_accumulation: true,
        backend_preference: RayTracingBackendPreference::ComputeBvh,
        ..Default::default()
    };

    let stats0 = renderer.render_frame(&settings).expect("frame 0");
    assert_eq!(stats0.active_tier, RayTracingTier::ComputeBvh);
    assert_eq!(stats0.accumulated_frames, 1);

    settings.frame_index = 1;
    let stats1 = renderer.render_frame(&settings).expect("frame 1");
    assert_eq!(stats1.accumulated_frames, 2);
    assert_eq!(stats1.total_samples_per_pixel, 8);

    let (w, h, gpu_rgba) = renderer.read_rgba8_blocking().expect("readback");
    assert_eq!((w, h), (96, 64));

    let mut cpu = CpuRayTracer::new();
    let mut cpu_settings = settings;
    cpu_settings.frame_index = 0;
    let _ = cpu.render_rgba8(&scene, &buffers, &cpu_settings);
    cpu_settings.frame_index = 1;
    let cpu_rgba = cpu.render_rgba8(&scene, &buffers, &cpu_settings);

    // Compare overall average channel luminance (Monte Carlo noise differs slightly on
    // GPU vs CPU floating point rounding, so mean brightness and RGB balance must closely agree).
    let mean_rgb = |bytes: &[u8]| -> [f64; 3] {
        let mut sum = [0.0f64; 3];
        let count = (bytes.len() / 4) as f64;
        for px in bytes.chunks_exact(4) {
            sum[0] += f64::from(px[0]);
            sum[1] += f64::from(px[1]);
            sum[2] += f64::from(px[2]);
        }
        [sum[0] / count, sum[1] / count, sum[2] / count]
    };
    let gpu_mean = mean_rgb(&gpu_rgba);
    let cpu_mean = mean_rgb(&cpu_rgba);
    for c in 0..3 {
        assert!(
            gpu_mean[c] > 20.0,
            "GPU channel {c} unexpectedly dark: {gpu_mean:?}"
        );
        assert!(
            (gpu_mean[c] - cpu_mean[c]).abs() < 12.0,
            "GPU vs CPU channel {c} mean mismatch: gpu={gpu_mean:?}, cpu={cpu_mean:?}"
        );
    }

    // Requesting HardwarePipeline on a device without EXPERIMENTAL_RAY_TRACING_PIPELINES
    // must return UnsupportedFeature cleanly rather than panicking.
    let mut hw_settings = settings;
    hw_settings.backend_preference = RayTracingBackendPreference::HardwarePipeline;
    assert!(matches!(
        renderer.render_frame(&hw_settings),
        Err(RayTracingError::UnsupportedFeature(_))
    ));
}

#[cfg(feature = "gpu")]
#[test]
#[ignore = "requires a live WebGPU adapter"]
fn gpu_dynamic_transforms_materials_and_cached_bind_groups() {
    use progpu::ray_tracing::{
        RayTracingInstance, RayTracingMaterial, RayTracingRenderer, request_ray_tracing_device,
    };

    let instance =
        progpu::wgpu::Instance::new(progpu::wgpu::InstanceDescriptor::new_without_display_handle());
    let adapter = pollster::block_on(instance.request_adapter(
        &progpu::wgpu::RequestAdapterOptions {
            power_preference: progpu::wgpu::PowerPreference::HighPerformance,
            compatible_surface: None,
            force_fallback_adapter: false,
            apply_limit_buckets: false,
        },
    ))
    .expect("WebGPU adapter required");

    let (device, queue, dev_caps) = pollster::block_on(request_ray_tracing_device(
        &adapter,
        Some("ProGPU Dynamic RT Test"),
        progpu::wgpu::Features::empty(),
        progpu::wgpu::ExperimentalFeatures::disabled(),
    ))
    .expect("request_ray_tracing_device failed");

    let mut renderer =
        RayTracingRenderer::new_with_capabilities(device, queue, dev_caps).expect("renderer init");
    let scene = RayTracingPresetScene::HardwarePrismShowcase.build();
    renderer.set_scene(scene.clone()).expect("set_scene");

    let settings = RayTracingRenderSettings {
        width: 96,
        height: 64,
        samples_per_frame: 2,
        max_bounces: 3,
        frame_index: 0,
        enable_accumulation: false,
        backend_preference: RayTracingBackendPreference::ComputeBvh,
        ..Default::default()
    };
    let stats0 = renderer.render_frame(&settings).expect("frame 0");
    assert_eq!(stats0.active_tier, RayTracingTier::ComputeBvh);
    let (_, _, rgba0) = renderer.read_rgba8_blocking().expect("readback 0");

    // 1. Update an instance transform and verify pixels visibly change.
    let _ = renderer
        .update_instance_transforms(&[(1, RayTracingInstance::translation(3.5, 2.0, 0.0), 0xFF)])
        .expect("update_instance_transforms");
    renderer.render_frame(&settings).expect("moved frame");
    let (_, _, rgba_moved) = renderer.read_rgba8_blocking().expect("moved readback");
    let diff_pixels = rgba0
        .chunks_exact(4)
        .zip(rgba_moved.chunks_exact(4))
        .filter(|(a, b)| a != b)
        .count();
    assert!(
        diff_pixels > 50,
        "expected visible change after instance transform update, got {diff_pixels}"
    );

    // 2. Update materials in place (zero BVH/AS rebuild) and verify red shift.
    let mut new_mats = scene.materials.clone();
    new_mats.fill(RayTracingMaterial::Diffuse {
        albedo: [0.95, 0.15, 0.15],
    });
    renderer
        .update_materials_and_lights(&new_mats, &scene.lights, scene.sky)
        .expect("update_materials_and_lights");
    renderer.render_frame(&settings).expect("mat frame");
    let (_, _, rgba_red) = renderer.read_rgba8_blocking().expect("mat readback");
    let mean_rgb = |bytes: &[u8]| -> [f64; 3] {
        let mut sum = [0.0f64; 3];
        let count = (bytes.len() / 4) as f64;
        for px in bytes.chunks_exact(4) {
            sum[0] += f64::from(px[0]);
            sum[1] += f64::from(px[1]);
            sum[2] += f64::from(px[2]);
        }
        [sum[0] / count, sum[1] / count, sum[2] / count]
    };
    let red_mean = mean_rgb(&rgba_red);
    assert!(
        red_mean[0] > red_mean[1] + 15.0,
        "expected red-shifted image after in-place material update, got {red_mean:?}"
    );
}
