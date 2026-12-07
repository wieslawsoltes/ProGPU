//! ProGPU Ray Tracing sample: renders all curated ray tracing scenes on GPU (Hardware RT
//! Pipeline / Hardware Ray Query / Compute SAH-BVH) or CPU reference, supporting both headless
//! PNG capture (`--headless`) and interactive desktop presentation (`--features window`).

use progpu::ray_tracing::{
    RayTracingBackendPreference, RayTracingCamera, RayTracingCapabilities, RayTracingPresetScene,
    RayTracingRenderSettings, RayTracingRenderer, RayTracingToneMapping,
    request_ray_tracing_device,
};
use std::path::PathBuf;
use std::time::Instant;

struct CliOptions {
    headless: bool,
    scene: RayTracingPresetScene,
    width: u32,
    height: u32,
    frames: u32,
    samples: u32,
    bounces: u32,
    backend: RayTracingBackendPreference,
    out_path: Option<PathBuf>,
}

fn parse_args() -> CliOptions {
    let mut opts = CliOptions {
        headless: true,
        scene: RayTracingPresetScene::CornellBox,
        width: 640,
        height: 400,
        frames: 8,
        samples: 2,
        bounces: 5,
        backend: RayTracingBackendPreference::Auto,
        out_path: None,
    };

    let args: Vec<String> = std::env::args().skip(1).collect();
    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--headless" => opts.headless = true,
            "--scene" if i + 1 < args.len() => {
                i += 1;
                opts.scene = match args[i].to_ascii_lowercase().as_str() {
                    "cornell" | "cornell_box" => RayTracingPresetScene::CornellBox,
                    "spheres" | "reflective" => RayTracingPresetScene::ReflectiveSpheres,
                    "prism" | "blas" => RayTracingPresetScene::HardwarePrismShowcase,
                    "glass" | "torus" => RayTracingPresetScene::GlassGallery,
                    "grid" | "benchmark" => RayTracingPresetScene::ShadowBenchmark,
                    _ => RayTracingPresetScene::CornellBox,
                };
            }
            "--width" if i + 1 < args.len() => {
                i += 1;
                opts.width = args[i].parse().unwrap_or(opts.width).max(32);
            }
            "--height" if i + 1 < args.len() => {
                i += 1;
                opts.height = args[i].parse().unwrap_or(opts.height).max(32);
            }
            "--frames" if i + 1 < args.len() => {
                i += 1;
                opts.frames = args[i].parse().unwrap_or(opts.frames).max(1);
            }
            "--samples" if i + 1 < args.len() => {
                i += 1;
                opts.samples = args[i].parse().unwrap_or(opts.samples).max(1);
            }
            "--bounces" if i + 1 < args.len() => {
                i += 1;
                opts.bounces = args[i].parse().unwrap_or(opts.bounces).clamp(1, 16);
            }
            "--backend" if i + 1 < args.len() => {
                i += 1;
                opts.backend = match args[i].to_ascii_lowercase().as_str() {
                    "pipeline" => RayTracingBackendPreference::HardwarePipeline,
                    "query" => RayTracingBackendPreference::HardwareRayQuery,
                    "compute" | "bvh" => RayTracingBackendPreference::ComputeBvh,
                    "cpu" => RayTracingBackendPreference::CpuReference,
                    _ => RayTracingBackendPreference::Auto,
                };
            }
            "--out" if i + 1 < args.len() => {
                i += 1;
                opts.out_path = Some(PathBuf::from(&args[i]));
            }
            _ => {}
        }
        i += 1;
    }
    opts
}

fn main() {
    let opts = parse_args();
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
    .expect("WebGPU adapter required for ProGPU ray_tracing sample");

    let adapter_caps = RayTracingCapabilities::from_adapter(&adapter);
    println!("Adapter: {}", adapter_caps.adapter_summary);
    println!(
        "Adapter best tier: {}",
        adapter_caps.best_tier.display_name()
    );
    println!(
        "Adapter features: rt_pipelines={} rt_indirect={} ser={:?} ray_query={} compute_bvh={}",
        adapter_caps.supports_ray_tracing_pipelines,
        adapter_caps.supports_ray_tracing_pipelines_indirect,
        adapter_caps.invocation_reorder_mode,
        adapter_caps.supports_ray_query,
        adapter_caps.supports_compute_bvh,
    );
    println!("Note: {}", adapter_caps.hardware_pipeline_note);

    // ProGPU keeps `#![forbid(unsafe_code)]`; safe hosts pass `ExperimentalFeatures::disabled()`
    // to use portable GPU Compute SAH-BVH, while host apps that opt into wgpu 31's experimental
    // ray tracing extensions pass `ExperimentalFeatures::enabled()`.
    let (device, queue, device_caps) = pollster::block_on(request_ray_tracing_device(
        &adapter,
        Some("ProGPU RayTracing Sample"),
        progpu::wgpu::Features::empty(),
        progpu::wgpu::ExperimentalFeatures::disabled(),
    ))
    .expect("request_ray_tracing_device failed");

    let mut renderer = RayTracingRenderer::new_with_capabilities(device, queue, device_caps)
        .expect("RayTracingRenderer::new_with_capabilities failed");

    let mut scene = opts.scene.build();
    let (target, yaw, pitch, dist, fov) = opts.scene.default_orbit();
    scene.camera = RayTracingCamera::orbit(target, yaw, pitch, dist, fov);
    renderer.set_scene(scene).expect("set_scene failed");

    let mut settings = RayTracingRenderSettings {
        width: opts.width,
        height: opts.height,
        samples_per_frame: opts.samples,
        max_bounces: opts.bounces,
        frame_index: 0,
        enable_shadows: true,
        enable_reflections: true,
        enable_ambient_occlusion: false,
        enable_accumulation: true,
        exposure: 1.15,
        tone_mapping: RayTracingToneMapping::AcesFilmic,
        backend_preference: opts.backend,
    };

    let start = Instant::now();
    let mut last_stats = None;
    for frame in 0..opts.frames {
        settings.frame_index = frame;
        last_stats = Some(
            renderer
                .render_frame(&settings)
                .expect("render_frame failed"),
        );
    }
    let (w, h, rgba) = renderer
        .read_rgba8_blocking()
        .expect("read_rgba8_blocking failed");
    let elapsed = start.elapsed();

    if let Some(stats) = last_stats {
        let total_rays = stats.estimated_total_rays * (opts.frames as u64);
        let mrays_per_sec = (total_rays as f64 / 1.0e6) / elapsed.as_secs_f64().max(1.0e-6);
        println!(
            "Rendered '{}' ({w}x{h}) on {} in {:.1}ms ({} accumulated spp, {} tris, {} BVH nodes, ~{:.1} Mrays/s, compacted={}, vertex_return={}, ser={}, indirect={}, blas_builds={}, tlas_updates={})",
            opts.scene.title(),
            stats.active_tier.display_name(),
            elapsed.as_secs_f64() * 1000.0,
            stats.total_samples_per_pixel,
            stats.triangle_count,
            stats.bvh_node_count,
            mrays_per_sec,
            stats.blas_compacted,
            stats.using_vertex_return,
            stats.using_invocation_reorder,
            stats.using_indirect_dispatch,
            stats.blas_build_count,
            stats.tlas_update_count,
        );
    }

    if let Some(out_path) = opts.out_path {
        let img = image::RgbaImage::from_raw(w, h, rgba).expect("valid RGBA8 buffer");
        img.save(&out_path).expect("failed to save PNG");
        println!("Saved {}", out_path.display());
    }
}
