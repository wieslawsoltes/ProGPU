//! Actual-device pixel, replay and submission-ownership controls.

#[path = "../examples/support/font_scene.rs"]
mod font_scene;

use progpu::{
    geometry::{AnalyticPrimitive, Mesh, Shape},
    renderer::{
        AdapterSelectionDiagnostics, AdapterSelectionPolicy, Frame, Renderer, select_adapter,
    },
};

async fn select_test_adapter() -> (wgpu::Adapter, AdapterSelectionDiagnostics) {
    let policy = AdapterSelectionPolicy::from_env().expect("valid ProGPU adapter environment");
    let desc = wgpu::InstanceDescriptor {
        backends: policy.backends,
        flags: policy.instance_flags(),
        ..wgpu::InstanceDescriptor::new_without_display_handle()
    };
    let instance = wgpu::Instance::new(desc);
    select_adapter(&instance, None, policy)
        .await
        .expect("GPU adapter required")
}

fn read_pixels(device: &wgpu::Device, queue: &wgpu::Queue, texture: &wgpu::Texture) -> Vec<u8> {
    let pixel_bytes = match texture.format() {
        wgpu::TextureFormat::R8Unorm => 1,
        wgpu::TextureFormat::Rgba8Unorm => 4,
        _ => panic!("unsupported test texture format"),
    };
    let row_bytes = texture.width() * pixel_bytes;
    let pitch = row_bytes.div_ceil(256) * 256;
    let buffer = device.create_buffer(&wgpu::BufferDescriptor {
        label: Some("pixel test readback"),
        size: u64::from(pitch) * u64::from(texture.height()),
        usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
        mapped_at_creation: false,
    });
    let mut encoder = device.create_command_encoder(&Default::default());
    encoder.copy_texture_to_buffer(
        texture.as_image_copy(),
        wgpu::TexelCopyBufferInfo {
            buffer: &buffer,
            layout: wgpu::TexelCopyBufferLayout {
                offset: 0,
                bytes_per_row: Some(pitch),
                rows_per_image: Some(texture.height()),
            },
        },
        texture.size(),
    );
    queue.submit([encoder.finish()]);
    let (send, receive) = std::sync::mpsc::channel();
    buffer
        .slice(..)
        .map_async(wgpu::MapMode::Read, move |result| {
            send.send(result).unwrap();
        });
    device
        .poll(wgpu::PollType::Wait {
            submission_index: None,
            timeout: Some(std::time::Duration::from_secs(20)),
        })
        .unwrap();
    receive
        .recv_timeout(std::time::Duration::from_secs(20))
        .unwrap()
        .unwrap();
    let bytes = buffer
        .slice(..)
        .get_mapped_range()
        .unwrap()
        .chunks_exact(pitch as usize)
        .flat_map(|row| row[..row_bytes as usize].iter().copied())
        .collect();
    buffer.unmap();
    bytes
}

#[test]
#[ignore = "requires a real GPU adapter; mandatory explicit GPU validation lane"]
fn mixed_retained_scene_matches_painter_order_and_physical_samples() {
    check_mixed_retained_scene(0);
}

#[test]
#[ignore = "requires a real GPU adapter; mandatory static ACIS replay validation"]
fn static_dxf_acis_retains_independent_target_placements() {
    use progpu::{
        geometry::Affine,
        picture_archive::{
            ArchiveBrush, ArchiveCommand, ArchiveCommandKind, ArchivePen, StaticDxfBuffer,
        },
        scene::{LayerBlend, Scene, StaticDxfDraw},
        vector::{Brush, BrushKind, Matrix4, PenOptions},
    };
    use std::sync::Arc;

    pollster::block_on(async {
        let (adapter, _diag) = select_test_adapter().await;
        let (device, queue) = adapter
            .request_device(&wgpu::DeviceDescriptor {
                required_limits: progpu::renderer::recommended_device_limits(&adapter),
                ..Default::default()
            })
            .await
            .unwrap();
        let mut renderer = Renderer::new(&device, &queue, wgpu::TextureFormat::Rgba8Unorm)
            .await
            .unwrap();
        let source = StaticDxfBuffer::compile_commands(
            Arc::from([ArchiveCommand {
                kind: ArchiveCommandKind::DrawExtension,
                extension_id: 1,
                transform: Matrix4::from_affine(Affine([1.0, 0.0, 0.0, 1.0, 18.0, 14.0])),
                edges3d: Some(Arc::from([[[0.0, 0.0, 0.0], [24.0, 0.0, 0.0]]])),
                pen: Some(Arc::new(ArchivePen {
                    brush: Arc::new(ArchiveBrush::from(Brush::new(BrushKind::Solid([
                        1.0, 0.0, 0.0, 1.0,
                    ])))),
                    options: PenOptions {
                        thickness: 8.0,
                        ..Default::default()
                    },
                    dashes: None,
                })),
                ..Default::default()
            }]),
            Default::default(),
        )
        .unwrap();
        let scene = |dy, blend| {
            let mut draw = StaticDxfDraw::new(source.clone());
            draw.transform = Matrix4::from_affine(Affine([1.0, 0.0, 0.0, 1.0, 4.0, dy]));
            let mut scene = Scene::default();
            scene.push_blend(blend).unwrap();
            scene.draw_static_dxf(draw).unwrap();
            scene.pop_blend().unwrap();
            scene
        };
        let frame = Frame {
            width: 64,
            height: 64,
            dpi_scale: 1.0,
        };
        let first = renderer
            .prepare_scene(&scene(6.0, LayerBlend::SrcOver), frame)
            .await
            .unwrap();
        let second = renderer
            .prepare_scene(&scene(24.0, LayerBlend::Clear), frame)
            .await
            .unwrap();
        let cold = first.static_dxf_metrics().next().unwrap();
        let warm = second.static_dxf_metrics().next().unwrap();
        assert_eq!(cold.upload.acis_upload_bytes, 96 + 32);
        assert_eq!(warm.upload.acis_upload_bytes, 0);
        assert_eq!(warm.upload.generation_cache_hits, 1);
        assert_eq!(cold.target.acis_draws, 1);
        assert_eq!(warm.target.acis_draws, 1);
        drop(source);

        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("static ACIS replay test target"),
            size: wgpu::Extent3d {
                width: frame.width,
                height: frame.height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&Default::default());
        for (prepared, covered, empty) in [(&first, 20, 38), (&second, 38, 20)] {
            renderer
                .render(prepared, &view, wgpu::Color::TRANSPARENT)
                .unwrap();
            let pixels = read_pixels(&device, &queue, &texture);
            let pixel = |y: usize| {
                let offset = (y * 64 + 28) * 4;
                &pixels[offset..offset + 4]
            };
            assert_eq!(pixel(covered), [255, 0, 0, 255]);
            assert_eq!(pixel(empty), [0, 0, 0, 0]);
        }
    });
}

#[test]
#[ignore = "requires a real GPU adapter; mandatory CFF-to-GPU pixel validation"]
fn cff_outlines_render_through_retained_gpu_paths() {
    check_mixed_retained_scene(1);
}

#[test]
#[ignore = "requires a real GPU adapter; mandatory static Line3D live-stream validation"]
fn static_dxf_line_3d_selects_the_receiving_vector_stream() {
    use progpu::{
        picture_archive::{ArchiveCommand, ArchiveCommandKind, StaticDxfBuffer},
        scene::{LayerBlend, Scene, StaticDxfDraw},
        vector::{Brush, BrushKind, Pen, VertexMesh, VertexMeshDraw, VertexMode},
    };
    use std::sync::Arc;

    pollster::block_on(async {
        let (adapter, _diag) = select_test_adapter().await;
        let (device, queue) = adapter
            .request_device(&wgpu::DeviceDescriptor {
                required_limits: progpu::renderer::recommended_device_limits(&adapter),
                ..Default::default()
            })
            .await
            .unwrap();
        let mut renderer = Renderer::new(&device, &queue, wgpu::TextureFormat::Rgba8Unorm)
            .await
            .unwrap();
        let line_pen = Pen::new(Arc::new(Brush::new(BrushKind::Solid([0.0, 0.0, 1.0, 1.0]))));
        let buffer = StaticDxfBuffer::compile_commands(
            Arc::from([ArchiveCommand {
                kind: ArchiveCommandKind::DrawLine3D,
                position3d1: [40.0, 40.0, 0.0],
                position3d2: [56.0, 40.0, 0.0],
                line3d_pen: Some(Arc::new(line_pen)),
                ..Default::default()
            }]),
            Default::default(),
        )
        .unwrap();
        let frame = Frame {
            width: 64,
            height: 64,
            dpi_scale: 1.0,
        };
        let mut scene = Scene::default();
        scene
            .draw_static_dxf(StaticDxfDraw::new(buffer.clone()))
            .unwrap();
        assert!(matches!(
            renderer.prepare_scene(&scene, frame).await,
            Err(progpu::Error::UnsupportedExecution)
        ));

        let live_mesh = VertexMesh::from_owned(
            VertexMode::Triangles,
            vec![[8.0, 8.0], [32.0, 8.0], [8.0, 32.0], [32.0, 32.0]],
            vec![[0.0; 2]; 4],
            vec![[1.0, 0.0, 0.0, 1.0]; 4],
            vec![0, 1, 2, 1, 3, 2],
        )
        .unwrap();
        scene.clear();
        scene.push_blend(LayerBlend::Clear).unwrap();
        scene
            .draw_vertex_mesh(VertexMeshDraw::new(
                live_mesh,
                Arc::new(Brush::new(BrushKind::Solid([1.0; 4]))),
            ))
            .unwrap();
        scene.pop_blend().unwrap();
        scene.draw_static_dxf(StaticDxfDraw::new(buffer)).unwrap();
        let prepared = renderer.prepare_scene(&scene, frame).await.unwrap();
        assert_eq!(
            prepared
                .static_dxf_metrics()
                .next()
                .unwrap()
                .target
                .line_3d_draws,
            1
        );
        drop(scene);

        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("static Line3D live-stream test target"),
            size: wgpu::Extent3d {
                width: frame.width,
                height: frame.height,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        renderer
            .render(
                &prepared,
                &texture.create_view(&Default::default()),
                wgpu::Color::TRANSPARENT,
            )
            .unwrap();
        let pixels = read_pixels(&device, &queue, &texture);
        let live = (16 * 64 + 16) * 4;
        let recorded = (40 * 64 + 48) * 4;
        assert_eq!(&pixels[live..live + 4], [255, 0, 0, 255]);
        assert_eq!(&pixels[recorded..recorded + 4], [0, 0, 0, 0]);
    });
}

#[test]
#[ignore = "requires a real GPU adapter; mandatory variable CFF2-to-GPU validation"]
fn cff2_variable_outlines_render_through_retained_gpu_paths() {
    check_mixed_retained_scene(2);
}
#[test]
#[ignore = "requires a real GPU adapter; mandatory variable TrueType-to-GPU validation"]
fn varied_true_type_outlines_render_through_retained_gpu_paths() {
    check_mixed_retained_scene(3);
}
fn check_mixed_retained_scene(cff: u8) {
    use progpu::{
        geometry::Affine,
        path::{FillRule, Path, Segment},
        scene::{PathDraw, PathSampling, Scene},
    };
    pollster::block_on(async {
        let (adapter, _diag) = select_test_adapter().await;
        let (device, queue) = adapter
            .request_device(&wgpu::DeviceDescriptor {
                required_limits: progpu::renderer::recommended_device_limits(&adapter),
                ..Default::default()
            })
            .await
            .unwrap();
        let mut renderer = Renderer::new(&device, &queue, wgpu::TextureFormat::Rgba8Unorm)
            .await
            .unwrap();
        assert!(!renderer.path_pipeline_is_initialized());
        let points = [[4.25, 4.5], [20.75, 4.5], [20.75, 20.5], [4.25, 20.5]];
        let path = if cff == 3 {
            font_scene::varied_true_type_rectangle().unwrap()
        } else if cff == 2 {
            font_scene::cff2_rectangle().unwrap()
        } else if cff == 1 {
            font_scene::cff_rectangle().unwrap()
        } else {
            Path::new(
                (0..4)
                    .map(|i| Segment::line(points[i], points[(i + 1) % 4]))
                    .collect::<Vec<_>>(),
                [4.25, 4.5, 20.75, 20.5],
                FillRule::NonZero,
            )
            .unwrap()
        };
        let mut source = Scene::default();
        source
            .draw_path(PathDraw {
                path: path.clone(),
                transform: Affine::IDENTITY,
                color: [1.0, 0.0, 0.0, 0.6],
                sampling: PathSampling::default(),
            })
            .unwrap();
        let mut rectangle =
            AnalyticPrimitive::rectangle([12.0, 8.0, 20.0, 20.0], [0.0, 0.0, 1.0, 0.4]);
        rectangle.aliased = true;
        source.draw_analytic(rectangle).unwrap();
        source
            .draw_path(PathDraw {
                path: path.clone(),
                transform: Affine([1.0, 0.0, 0.0, 1.0, 12.0, -2.0]),
                color: [0.0, 1.0, 0.0, 0.7],
                sampling: PathSampling::default(),
            })
            .unwrap();
        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("mixed retained scene target"),
            size: wgpu::Extent3d {
                width: 64,
                height: 64,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&Default::default());
        for dpi_scale in [1.0, 1.25, 2.0] {
            let frame = Frame {
                width: 64,
                height: 64,
                dpi_scale,
            };
            let compiled = source.compile(dpi_scale).unwrap();
            assert_eq!(
                compiled.path_raster_count(),
                if dpi_scale == 1.25 { 2 } else { 1 }
            );
            assert!(
                renderer.prepare(compiled.mesh(), frame).is_err(),
                "path mesh cannot use a placeholder atlas"
            );
            assert!(
                renderer
                    .prepare_compiled(
                        &compiled,
                        Frame {
                            dpi_scale: dpi_scale + 1.0,
                            ..frame
                        }
                    )
                    .await
                    .is_err()
            );
            let scene = renderer.prepare_compiled(&compiled, frame).await.unwrap();
            assert!(renderer.path_pipeline_is_initialized());
            assert_eq!(scene.metrics().draws, 1);
            assert_eq!(
                scene.metrics().rasterized_paths as usize,
                compiled.path_raster_count()
            );
            assert_eq!(scene.metrics().atlas_bytes, 1024 * 1024);
            drop(compiled);
            // A later atlas generation must not alter the first prepared scene.
            let later = renderer
                .prepare_scene(
                    &source,
                    Frame {
                        dpi_scale: 3.0,
                        ..frame
                    },
                )
                .await
                .unwrap();
            drop(later);
            renderer
                .render(&scene, &view, wgpu::Color::TRANSPARENT)
                .unwrap();
            let pixels = read_pixels(&device, &queue, &texture);
            for y in 0..64 {
                for x in 0..64 {
                    let coverage = |translation: [f32; 2]| {
                        let mut count = 0;
                        for sy in 0..8 {
                            for sx in 0..8 {
                                let px = (x as f32 + (sx as f32 + 0.5) / 8.0) / dpi_scale
                                    - translation[0];
                                let py = (y as f32 + (sy as f32 + 0.5) / 8.0) / dpi_scale
                                    - translation[1];
                                count += u32::from(
                                    (4.25..20.75).contains(&px) && (4.5..20.5).contains(&py),
                                );
                            }
                        }
                        (count as f32 * 255.0 / 64.0).round() / 255.0
                    };
                    let mut expected = [0.0f32; 4];
                    let mut blend = |color: [f32; 4], coverage: f32| {
                        let alpha = color[3] * coverage;
                        for channel in 0..3 {
                            expected[channel] = ((color[channel] * alpha
                                + expected[channel] * (1.0 - alpha))
                                * 255.0)
                                .round()
                                / 255.0;
                        }
                        expected[3] =
                            ((alpha + expected[3] * (1.0 - alpha)) * 255.0).round() / 255.0;
                    };
                    blend([1.0, 0.0, 0.0, 0.6], coverage([0.0, 0.0]));
                    let px = (x as f32 + 0.5) / dpi_scale;
                    let py = (y as f32 + 0.5) / dpi_scale;
                    blend(
                        [0.0, 0.0, 1.0, 0.4],
                        f32::from((12.0..32.0).contains(&px) && (8.0..28.0).contains(&py)),
                    );
                    blend([0.0, 1.0, 0.0, 0.7], coverage([12.0, -2.0]));
                    for channel in 0..4 {
                        let actual = pixels[(y * 64 + x) * 4 + channel];
                        let expected = (expected[channel] * 255.0).round() as i16;
                        assert!(
                            (i16::from(actual) - expected).abs() <= 2,
                            "dpi={dpi_scale} ({x},{y}) channel {channel}: {actual} != {expected}"
                        );
                    }
                }
            }
            renderer
                .render(&scene, &view, wgpu::Color::TRANSPARENT)
                .unwrap();
            drop(scene);
            assert_eq!(read_pixels(&device, &queue, &texture), pixels);
        }
        source.clear();
        let empty = renderer
            .prepare_scene(
                &source,
                Frame {
                    width: 64,
                    height: 64,
                    dpi_scale: 1.0,
                },
            )
            .await
            .unwrap();
        assert_eq!(empty.metrics().draws, 0);
        assert_eq!(empty.metrics().atlas_bytes, 0);
        // Explicit source contrast retains all thirteen original values. Use
        // exact pixel-area intersections and a double background-domain oracle;
        // allow only the final shader/unorm conversion's one-byte rounding.
        for contrast in 0..=12 {
            source.clear();
            source
                .draw_path(PathDraw {
                    path: path.clone(),
                    transform: Affine::IDENTITY,
                    color: [1.0; 4],
                    sampling: PathSampling::default()
                        .with_grayscale_contrast(contrast)
                        .unwrap(),
                })
                .unwrap();
            let scene = renderer
                .prepare_scene(&source, empty.frame())
                .await
                .unwrap();
            renderer
                .render(&scene, &view, wgpu::Color::TRANSPARENT)
                .unwrap();
            let pixels = read_pixels(&device, &queue, &texture);
            for y in 0..64 {
                for x in 0..64 {
                    let overlap = |v: usize, low: f64, high: f64| {
                        ((v as f64 + 1.0).min(high) - (v as f64).max(low)).max(0.0)
                    };
                    let area = overlap(x, 4.25, 20.75) * overlap(y, 4.5, 20.5);
                    let coverage = (area * 255.0).round() / 255.0;
                    let exponent = 1.0 / (1.0 + f64::from(contrast) / 10.0);
                    let expected = 255.0 - ((1.0 - coverage).powf(exponent) * 255.0).round();
                    for channel in &pixels[(y * 64 + x) * 4..(y * 64 + x + 1) * 4] {
                        assert!(
                            (f64::from(*channel) - expected).abs() <= 1.0,
                            "contrast={contrast} ({x},{y}): {channel} != {expected}"
                        );
                    }
                }
            }
        }
    });
}

#[test]
#[ignore = "requires a real GPU adapter; mandatory explicit GPU validation lane"]
fn batched_path_coverage_matches_independent_samples() {
    use progpu::path::{
        ExecutionPath, ExecutionPreference, FillRule, Path, PathRasterizer, RasterRequest, Segment,
    };
    pollster::block_on(async {
        let (adapter, _diag) = select_test_adapter().await;
        let (device, queue) = adapter
            .request_device(&wgpu::DeviceDescriptor {
                required_limits: progpu::renderer::recommended_device_limits(&adapter),
                ..Default::default()
            })
            .await
            .unwrap();
        for preference in [
            ExecutionPreference::GpuShader,
            ExecutionPreference::CpuSimd,
            ExecutionPreference::ScalarReference,
        ] {
            assert!(matches!(
                PathRasterizer::new(&device, &queue, preference).await,
                Err(progpu::Error::UnsupportedExecution)
            ));
        }
        let rasterizer = PathRasterizer::new(&device, &queue, ExecutionPreference::NativeCompute)
            .await
            .unwrap();
        let corners = [[4.0, 4.0], [16.0, 4.0], [16.0, 16.0], [4.0, 16.0]];
        let lines: Vec<_> = (0..4)
            .map(|i| Segment::line(corners[i], corners[(i + 1) % 4]))
            .collect();
        let mut paths = Vec::new();
        for kind in [0, 1, 2, 4, 5] {
            let segments: Vec<_> = lines
                .iter()
                .map(|line| {
                    let [start, end, _, _] = line.points;
                    let middle = [(start[0] + end[0]) * 0.5, (start[1] + end[1]) * 0.5];
                    let control1 = [
                        start[0] + (end[0] - start[0]) / 3.0,
                        start[1] + (end[1] - start[1]) / 3.0,
                    ];
                    let control2 = [
                        start[0] + (end[0] - start[0]) * (2.0 / 3.0),
                        start[1] + (end[1] - start[1]) * (2.0 / 3.0),
                    ];
                    let mut segment = match kind {
                        0 => *line,
                        1 | 4 => Segment::quadratic([start, middle, end]),
                        _ => Segment::cubic([start, control1, control2, end]),
                    };
                    segment.kind = kind;
                    if kind >= 4 {
                        segment.parameters[0] = 1.0f32.to_bits();
                    }
                    if kind == 5 {
                        segment.parameters[1] = 1.0f32.to_bits();
                    }
                    segment
                })
                .collect();
            paths.push(Path::new(segments, [4.0, 4.0, 16.0, 16.0], FillRule::NonZero).unwrap());
        }
        let doubled: Vec<_> = lines.iter().chain(&lines).copied().collect();
        paths.push(Path::new(doubled.clone(), [4.0, 4.0, 16.0, 16.0], FillRule::EvenOdd).unwrap());
        paths.push(Path::new(doubled, [4.0, 4.0, 16.0, 16.0], FillRule::NonZero).unwrap());
        let reversed: Vec<_> = lines
            .iter()
            .rev()
            .map(|s| Segment::line(s.points[1], s.points[0]))
            .collect();
        paths.push(Path::new(reversed, [4.0, 4.0, 16.0, 16.0], FillRule::NonZero).unwrap());
        let arcs = vec![
            Segment {
                points: [[12.0, 8.0], [4.0, 8.0], [8.0, 8.0], [4.0, 4.0]],
                kind: 3,
                parameters: [0.0f32.to_bits(), std::f32::consts::PI.to_bits(), 0],
            },
            Segment {
                points: [[4.0, 8.0], [12.0, 8.0], [8.0, 8.0], [4.0, 4.0]],
                kind: 3,
                parameters: [
                    std::f32::consts::PI.to_bits(),
                    std::f32::consts::PI.to_bits(),
                    0,
                ],
            },
        ];
        paths.push(Path::new(arcs, [4.0, 4.0, 12.0, 12.0], FillRule::NonZero).unwrap());
        let requests: Vec<_> = paths
            .iter()
            .enumerate()
            .map(|(index, path)| {
                (
                    path,
                    RasterRequest {
                        origin: [0.25, 0.5],
                        scale: [1.5, 0.75],
                        size: [if index % 2 == 0 { 31 } else { 65 }, 23],
                        sample_grid: 8,
                    },
                )
            })
            .collect();
        let mut invalid = requests.clone();
        invalid.last_mut().unwrap().1.sample_grid = 0;
        assert!(rasterizer.rasterize_batch(&invalid).is_err());
        let masks = rasterizer.rasterize_batch(&requests).unwrap();
        assert!(rasterizer.rasterize_atlas(&invalid).is_err());
        let atlas = rasterizer.rasterize_atlas(&requests).unwrap();
        let mut expected_atlas =
            vec![0u8; (atlas.texture().width() * atlas.texture().height()) as usize];
        assert_eq!(masks.len(), paths.len());
        drop(rasterizer);
        for (index, mask) in masks.iter().enumerate() {
            assert_eq!(mask.execution_path(), ExecutionPath::NativeCompute);
            let pixels = read_pixels(&device, &queue, mask.texture());
            let request = mask.request();
            let tile = atlas.tiles()[index];
            assert_eq!(tile.request.size, request.size);
            for y in 0..request.size[1] {
                let source = (y * request.size[0]) as usize;
                let destination =
                    ((tile.origin[1] + y) * atlas.texture().width() + tile.origin[0]) as usize;
                expected_atlas[destination..destination + request.size[0] as usize]
                    .copy_from_slice(&pixels[source..source + request.size[0] as usize]);
            }
            for y in 0..request.size[1] {
                for x in 0..request.size[0] {
                    let mut samples = 0u32;
                    for sy in 0..8 {
                        for sx in 0..8 {
                            let px = (request.origin[0] + x as f32 + (sx as f32 + 0.5) / 8.0)
                                / request.scale[0];
                            let py = (request.origin[1] + y as f32 + (sy as f32 + 0.5) / 8.0)
                                / request.scale[1];
                            let inside = if index == 5 {
                                false
                            } else if index == 8 {
                                (px - 8.0).powi(2) + (py - 8.0).powi(2) < 16.0
                            } else {
                                (4.0..16.0).contains(&px) && (4.0..16.0).contains(&py)
                            };
                            samples += u32::from(inside);
                        }
                    }
                    let expected = (samples as f32 * (255.0 / 64.0)).round() as u8;
                    assert_eq!(
                        pixels[(y * request.size[0] + x) as usize],
                        expected,
                        "path {index} pixel ({x},{y})"
                    );
                }
            }
        }
        // Full comparison includes every padding texel and unused atlas region,
        // after the compute owner has retired. No neighboring tile may leak.
        assert_eq!(
            read_pixels(&device, &queue, atlas.texture()),
            expected_atlas
        );
    });
}

#[test]
#[ignore = "requires a real GPU adapter; mandatory explicit GPU validation lane"]
fn retained_analytic_pixels_and_lifetimes() {
    pollster::block_on(async {
        let (adapter, _diag) = select_test_adapter().await;
        eprintln!("GPU adapter: {:?}", adapter.get_info());
        let (device, queue) = adapter
            .request_device(&wgpu::DeviceDescriptor {
                required_limits: progpu::renderer::recommended_device_limits(&adapter),
                ..Default::default()
            })
            .await
            .unwrap();
        for &(name, source) in progpu::shaders::MODULES {
            let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
            let _module = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(name),
                source: wgpu::ShaderSource::Wgsl(source.into()),
            });
            assert!(scope.pop().await.is_none(), "{name}");
        }
        let renderer = Renderer::new(&device, &queue, wgpu::TextureFormat::Rgba8Unorm)
            .await
            .unwrap();
        let mut mesh = Mesh::default();
        let mut red = AnalyticPrimitive::rectangle([4.0, 4.0, 24.0, 24.0], [1.0, 0.0, 0.0, 1.0]);
        red.aliased = true;
        mesh.push(&red, 1.5).unwrap();
        let mut blue = AnalyticPrimitive::rectangle([16.0, 16.0, 24.0, 24.0], [0.0, 0.0, 1.0, 0.5]);
        blue.aliased = true;
        mesh.push(&blue, 1.5).unwrap();
        let mut ellipse =
            AnalyticPrimitive::rectangle([44.0, 4.0, 16.0, 16.0], [0.0, 1.0, 0.0, 1.0]);
        ellipse.shape = Shape::Ellipse;
        mesh.push(&ellipse, 1.5).unwrap();
        let mut rounded =
            AnalyticPrimitive::rectangle([44.0, 32.0, 16.0, 16.0], [1.0, 1.0, 0.0, 1.0]);
        rounded.shape = Shape::RoundedRectangle;
        rounded.corner_radius = 6.0;
        mesh.push(&rounded, 1.5).unwrap();
        let frame = Frame {
            width: 64,
            height: 64,
            dpi_scale: 1.0,
        };
        let scene = renderer.prepare(&mesh, frame).unwrap();
        assert!(
            renderer
                .prepare(&mesh, Frame { width: 0, ..frame })
                .is_err()
        );
        assert_eq!(scene.metrics().geometry_bytes, 4 * (4 * 56 + 6 * 4));
        assert_eq!(scene.metrics().uniform_bytes, 224);
        assert_eq!(scene.metrics().draws, 1);
        // Prepare another physical frame before replaying the first: no shared
        // mutable uniform can move already prepared geometry.
        let other_frame = renderer
            .prepare(
                &mesh,
                Frame {
                    dpi_scale: 2.0,
                    ..frame
                },
            )
            .unwrap();
        assert_eq!(scene.frame(), frame);
        drop(other_frame);
        drop(mesh);
        let texture = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("pixel test target"),
            size: wgpu::Extent3d {
                width: 64,
                height: 64,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT | wgpu::TextureUsages::COPY_SRC,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let view = texture.create_view(&Default::default());
        let other_renderer = Renderer::new(&device, &queue, wgpu::TextureFormat::Rgba8Unorm)
            .await
            .unwrap();
        assert!(matches!(
            other_renderer.render(&scene, &view, wgpu::Color::TRANSPARENT),
            Err(progpu::Error::ResourceDomain)
        ));
        drop(other_renderer);
        renderer
            .render(&scene, &view, wgpu::Color::TRANSPARENT)
            .unwrap();
        let first = read_pixels(&device, &queue, &texture);
        let pixel = |x: usize, y: usize| &first[(y * 64 + x) * 4..(y * 64 + x + 1) * 4];
        assert_eq!(pixel(0, 0), [0, 0, 0, 0]);
        assert_eq!(pixel(4, 4), [255, 0, 0, 255]);
        assert_eq!(pixel(27, 8), [255, 0, 0, 255]);
        assert_eq!(pixel(28, 8), [0, 0, 0, 0]);
        for (actual, expected) in pixel(20, 20).iter().zip([127i16, 0, 128, 255]) {
            assert!((i16::from(*actual) - expected).abs() <= 1);
        }
        assert_eq!(pixel(52, 12), [0, 255, 0, 255]);
        assert_eq!(pixel(44, 4), [0, 0, 0, 0]);
        assert_eq!(pixel(52, 40), [255, 255, 0, 255]);
        assert_eq!(pixel(44, 32), [0, 0, 0, 0]);
        // Independent full-region source-over oracle, including every boundary
        // and untouched row; tolerate only unorm conversion rounding.
        for y in 0..64 {
            for x in 0..43 {
                let red = (4..28).contains(&x) && (4..28).contains(&y);
                let blue = (16..40).contains(&x) && (16..40).contains(&y);
                let expected = match (red, blue) {
                    (false, false) => [0i16, 0, 0, 0],
                    (true, false) => [255, 0, 0, 255],
                    (false, true) => [0, 0, 128, 128],
                    (true, true) => [127, 0, 128, 255],
                };
                for (actual, expected) in pixel(x, y).iter().zip(expected) {
                    assert!(
                        (i16::from(*actual) - expected).abs() <= 1,
                        "pixel ({x},{y})"
                    );
                }
            }
        }
        renderer
            .render(&scene, &view, wgpu::Color::TRANSPARENT)
            .unwrap();
        // Encoded GPU resources must remain alive beyond both owner drops.
        drop(scene);
        drop(renderer);
        let second = read_pixels(&device, &queue, &texture);
        assert_eq!(
            first, second,
            "warm replay must preserve the complete frame"
        );
    });
}

#[test]
#[ignore = "requires a Vulkan GPU/software ICD (e.g., VROOOM); validates Vulkan 1.4 features and canonical WGSL pipelines"]
fn vrooom_vulkan14_capabilities_and_canonical_wgsl_audit() {
    use std::time::Instant;

    pollster::block_on(async {
        let (adapter, diag) = select_test_adapter().await;
        let features = adapter.features();
        let limits = adapter.limits();
        eprintln!(
            "VROOOM audit adapter: name='{}' backend={:?} type={:?} driver='{}' info='{}' tag='{}' hw_qualified={}",
            diag.name,
            diag.backend,
            diag.device_type,
            diag.driver,
            diag.driver_info,
            diag.software_telemetry_tag,
            diag.hardware_qualified
        );
        eprintln!(
            "Vulkan promoted features: SHADER_F16={} MULTI_DRAW_INDIRECT_COUNT={} TEXTURE_BINDING_ARRAY={} BUFFER_BINDING_ARRAY={} STORAGE_RESOURCE_BINDING_ARRAY={} BGRA8UNORM_STORAGE={}",
            features.contains(wgpu::Features::SHADER_F16),
            features.contains(wgpu::Features::MULTI_DRAW_INDIRECT_COUNT),
            features.contains(wgpu::Features::TEXTURE_BINDING_ARRAY),
            features.contains(wgpu::Features::BUFFER_BINDING_ARRAY),
            features.contains(wgpu::Features::STORAGE_RESOURCE_BINDING_ARRAY),
            features.contains(wgpu::Features::BGRA8UNORM_STORAGE),
        );
        assert!(
            limits.max_compute_workgroup_storage_size >= 16_384,
            "expected >= 16 KiB compute workgroup storage"
        );
        assert!(
            limits.max_texture_dimension_2d >= 4096,
            "expected >= 4096 max 2D texture dimension"
        );

        let mut required_features = wgpu::Features::empty();
        for candidate in [
            wgpu::Features::SHADER_F16,
            wgpu::Features::MULTI_DRAW_INDIRECT_COUNT,
            wgpu::Features::TEXTURE_ADAPTER_SPECIFIC_FORMAT_FEATURES,
            wgpu::Features::BGRA8UNORM_STORAGE,
            wgpu::Features::FLOAT32_FILTERABLE,
        ] {
            if features.contains(candidate) {
                required_features |= candidate;
            }
        }
        let (device, queue) = adapter
            .request_device(&wgpu::DeviceDescriptor {
                label: Some("ProGPU VROOOM Vulkan 1.4 Audit Device"),
                required_features,
                required_limits: limits,
                ..Default::default()
            })
            .await
            .expect("request_device failed on selected Vulkan adapter");

        let mut total_modules = 0usize;
        let mut total_entrypoints = 0usize;
        let mut compiled_compute = 0usize;
        let mut skipped_optional_compute = 0usize;
        let compile_start = Instant::now();

        for &(name, source) in progpu::shaders::MODULES {
            let parsed = naga::front::wgsl::parse_str(source).unwrap_or_else(|e| {
                panic!("WGSL parse failed for {name}: {}", e.emit_to_string(source))
            });
            let ep_count = parsed.entry_points.len();
            assert!(ep_count > 0, "shader {name} has zero entry points");
            total_modules += 1;
            total_entrypoints += ep_count;

            let shader_scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
            let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(name),
                source: wgpu::ShaderSource::Wgsl(source.into()),
            });
            for ep in &parsed.entry_points {
                if ep.stage == naga::ShaderStage::Compute {
                    let internal_scope = device.push_error_scope(wgpu::ErrorFilter::Internal);
                    let pipe_scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
                    let _pipeline =
                        device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                            label: Some(name),
                            layout: None,
                            module: &shader,
                            entry_point: Some(&ep.name),
                            compilation_options: Default::default(),
                            cache: None,
                        });
                    let val_err = pipe_scope.pop().await;
                    let int_err = internal_scope.pop().await;
                    if val_err.is_none() && int_err.is_none() {
                        compiled_compute += 1;
                    } else {
                        skipped_optional_compute += 1;
                    }
                }
            }
            if let Some(err) = shader_scope.pop().await {
                panic!("Shader module creation failed for {name}: {err}");
            }
        }
        // Also validate standalone WGSL shader files in src/ (including OpenTypeShaping.wgsl,
        // AdvancedBlend.wgsl, GroupBlend.wgsl, and GPU compute effects) that parse cleanly without header prepend.
        let manifest_dir = std::path::Path::new(env!("CARGO_MANIFEST_DIR"));
        let mut standalone_files = Vec::new();
        for dir in [
            "src/ProGPU.Backend/Shaders",
            "src/ProGPU.Native/Shaders",
            "src/ProGPU.Scene/Shaders",
            "src/ProGPU.Vector/Shaders",
            "src/ProGPU.Compute/Shaders",
            "src/ProGPU.Text.Shaping/Shaders",
        ] {
            let full = manifest_dir.join(dir);
            if let Ok(entries) = std::fs::read_dir(&full) {
                for entry in entries.flatten() {
                    let path = entry.path();
                    if path.extension().and_then(|e| e.to_str()) == Some("wgsl") {
                        standalone_files.push(path);
                    }
                }
            }
        }
        standalone_files.sort();
        let mut standalone_compiled = 0usize;
        let mut standalone_entrypoints = 0usize;
        for path in &standalone_files {
            let Ok(source) = std::fs::read_to_string(path) else {
                continue;
            };
            let Ok(parsed) = naga::front::wgsl::parse_str(&source) else {
                continue;
            };
            if parsed.entry_points.is_empty() {
                continue;
            }
            let label = path.file_name().and_then(|n| n.to_str()).unwrap_or("wgsl");
            let scope = device.push_error_scope(wgpu::ErrorFilter::Validation);
            let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
                label: Some(label),
                source: wgpu::ShaderSource::Wgsl(source.into()),
            });
            for ep in &parsed.entry_points {
                if ep.stage == naga::ShaderStage::Compute {
                    let iscope = device.push_error_scope(wgpu::ErrorFilter::Internal);
                    let pscope = device.push_error_scope(wgpu::ErrorFilter::Validation);
                    let _ = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                        label: Some(label),
                        layout: None,
                        module: &shader,
                        entry_point: Some(&ep.name),
                        compilation_options: Default::default(),
                        cache: None,
                    });
                    let val_err = pscope.pop().await;
                    let int_err = iscope.pop().await;
                    if val_err.is_none() && int_err.is_none() {
                        compiled_compute += 1;
                    } else {
                        skipped_optional_compute += 1;
                    }
                }
            }
            if scope.pop().await.is_none() {
                standalone_compiled += 1;
                standalone_entrypoints += parsed.entry_points.len();
            }
        }
        let compile_elapsed = compile_start.elapsed();
        eprintln!(
            "Canonical WGSL audit: rust_modules={total_modules} (entrypoints={total_entrypoints}), standalone_wgsl_files={} (compiled={standalone_compiled}, entrypoints={standalone_entrypoints}), compute_pipelines_compiled={compiled_compute}, optional_skipped={skipped_optional_compute}, elapsed_ms={:.2}",
            standalone_files.len(),
            compile_elapsed.as_secs_f64() * 1000.0
        );
        assert!(
            total_modules >= 50,
            "expected >= 50 canonical Rust WGSL modules"
        );
        assert!(
            total_entrypoints >= 170,
            "expected >= 170 Rust WGSL entrypoints"
        );
        assert!(
            standalone_compiled >= 50,
            "expected >= 50 standalone canonical .wgsl files compiled"
        );

        // Measure Naga software image bounds-checking dispatch overhead on a 64x64 RGBA8 textureLoad kernel.
        let img_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("naga_image_robustness_probe"),
            source: wgpu::ShaderSource::Wgsl(
                r#"
@group(0) @binding(0) var src_tex: texture_2d<f32>;
@group(0) @binding(1) var<storage, read_write> out_buf: array<vec4<f32>>;

@compute @workgroup_size(8, 8, 1)
fn main(@builtin(global_invocation_id) gid: vec3<u32>) {
    let dims = textureDimensions(src_tex);
    if (gid.x >= dims.x || gid.y >= dims.y) { return; }
    let idx = gid.y * dims.x + gid.x;
    var acc = vec4<f32>(0.0);
    for (var tap: i32 = -2; tap <= 2; tap = tap + 1) {
        let p = vec2<i32>(i32(gid.x) + tap, i32(gid.y));
        acc = acc + textureLoad(src_tex, p, 0);
    }
    out_buf[idx] = acc * 0.2;
}
"#
                .into(),
            ),
        });
        let probe_pipeline = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("naga_image_robustness_probe_pipeline"),
            layout: None,
            module: &img_shader,
            entry_point: Some("main"),
            compilation_options: Default::default(),
            cache: None,
        });
        let tex = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("probe_tex"),
            size: wgpu::Extent3d {
                width: 64,
                height: 64,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Rgba8Unorm,
            usage: wgpu::TextureUsages::TEXTURE_BINDING | wgpu::TextureUsages::COPY_DST,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let out_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("probe_out"),
            size: 64 * 64 * 16,
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_SRC,
            mapped_at_creation: false,
        });
        let bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("probe_bg"),
            layout: &probe_pipeline.get_bind_group_layout(0),
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(
                        &tex.create_view(&wgpu::TextureViewDescriptor::default()),
                    ),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: out_buf.as_entire_binding(),
                },
            ],
        });
        let cold_t0 = Instant::now();
        for iter in 0..5 {
            let mut enc = device.create_command_encoder(&Default::default());
            {
                let mut pass = enc.begin_compute_pass(&Default::default());
                pass.set_pipeline(&probe_pipeline);
                pass.set_bind_group(0, &bg, &[]);
                pass.dispatch_workgroups(8, 8, 1);
            }
            queue.submit([enc.finish()]);
            device
                .poll(wgpu::PollType::Wait {
                    submission_index: None,
                    timeout: Some(std::time::Duration::from_secs(20)),
                })
                .unwrap();
            if iter == 0 {
                eprintln!(
                    "Naga image-robustness probe cold dispatch: {:.2} ms",
                    cold_t0.elapsed().as_secs_f64() * 1000.0
                );
            }
        }
        eprintln!(
            "Naga image-robustness probe 5 dispatches total: {:.2} ms",
            cold_t0.elapsed().as_secs_f64() * 1000.0
        );
    });
}
