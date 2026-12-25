//! Cross-platform Direct2D 1.1 integration tests.

use progpu::geometry::Affine;
use progpu::native_geometry::{NativeFillMode, NativePathEdge, NativeStrokeProperties};
use progpu::native_scene::direct2d::*;
use progpu::native_scene::wire;

fn target_props(scene_id: u64) -> Direct2dTargetProperties {
    Direct2dTargetProperties {
        pixel_size: [256, 256],
        dpi: [96.0, 96.0],
        scene_id,
        generation: 1,
    }
}

#[test]
fn direct2d_1_1_device_context_command_list_effect_and_image_brush_pipeline() {
    let factory = Direct2dFactory::new();
    let dc = factory
        .create_scene_device_context(
            target_props(501),
            Some(Direct2dPixelFormat {
                format: Direct2dPixelFormat::BGRA8_UNORM,
                alpha: Direct2dAlphaMode::Premultiplied,
            }),
        )
        .expect("create scene device context");

    let red = dc
        .render_target()
        .create_solid_color_brush(
            wire::Color {
                r: 1.0,
                g: 0.2,
                b: 0.1,
                a: 1.0,
            },
            Direct2dBrushProperties::default(),
        )
        .expect("red brush");

    // Record a Direct2D 1.1 command list
    let list = dc.create_command_list();
    assert!(!list.is_closed().unwrap());
    dc.set_target(Some(list.clone()))
        .expect("set command list target");
    dc.begin_draw().expect("begin command list draw");
    dc.fill_rectangle(Direct2dRect::new(4.0, 4.0, 64.0, 44.0), &red)
        .expect("fill rect into command list");
    dc.fill_ellipse(wire::Point { x: 32.0, y: 24.0 }, [12.0, 10.0], &red)
        .expect("fill ellipse into command list");
    assert!(dc.end_draw().expect("end command list draw").status.is_ok());
    list.close().expect("close command list");
    assert!(list.is_closed().unwrap());
    assert_eq!(list.command_count().unwrap(), 2);

    let list_bounds = list.local_bounds().expect("command list bounds");
    assert_eq!(list_bounds, Direct2dRect::new(4.0, 4.0, 64.0, 44.0));

    // Double close fails with WrongState
    assert_eq!(list.close(), Err(Direct2dError::WrongState));

    // Restore scene target
    dc.set_target(None).expect("restore scene target");

    // Build an effect DAG: CommandList -> GaussianBlur -> Opacity
    let blur = dc.create_effect(Direct2dEffectKind::GaussianBlur);
    blur.set_input(0, Some(Direct2dImage::CommandList(list.clone())))
        .expect("set blur input");
    blur.set_property(0, Direct2dEffectProperty::Float(4.0))
        .expect("set blur sigma");

    let blur_bounds = dc
        .get_image_local_bounds(&blur.output_image())
        .expect("blur local bounds");
    // GaussianBlur expands by 3 * sigma = 12 DIPs on each side
    assert!((blur_bounds.left - (-8.0)).abs() < 1e-3);
    assert!((blur_bounds.right - 76.0).abs() < 1e-3);

    let opacity_fx = dc.create_effect(Direct2dEffectKind::Opacity);
    opacity_fx
        .set_input(0, Some(blur.output_image()))
        .expect("chain blur into opacity");
    opacity_fx
        .set_property(0, Direct2dEffectProperty::Float(0.75))
        .expect("set opacity");

    // ImageBrush from CommandList
    let image_brush = dc
        .create_image_brush(
            Direct2dImage::CommandList(list.clone()),
            list_bounds,
            Direct2dExtendMode::Clamp,
            Direct2dExtendMode::Clamp,
            Direct2dInterpolationMode::Linear,
            Direct2dBrushProperties {
                opacity: 0.9,
                transform: Affine::IDENTITY,
            },
        )
        .expect("create image brush");

    // Draw into semantic scene
    dc.begin_draw().expect("begin scene draw");
    dc.clear(Some(wire::Color {
        r: 0.05,
        g: 0.05,
        b: 0.1,
        a: 1.0,
    }))
    .expect("clear");
    dc.draw_image(
        &Direct2dImage::CommandList(list.clone()),
        Some(wire::Point { x: 10.0, y: 10.0 }),
        None,
        Direct2dInterpolationMode::Linear,
        Direct2dCompositeMode::SourceOver,
    )
    .expect("draw command list");
    dc.draw_image(
        &opacity_fx.output_image(),
        Some(wire::Point { x: 100.0, y: 10.0 }),
        None,
        Direct2dInterpolationMode::HighQualityCubic,
        Direct2dCompositeMode::SourceOver,
    )
    .expect("draw effect DAG");
    dc.fill_rectangle_with_image_brush(Direct2dRect::new(10.0, 100.0, 90.0, 150.0), &image_brush)
        .expect("fill rectangle with image brush");

    let report = dc.end_draw().expect("end scene draw");
    assert!(report.status.is_ok());

    let scene = dc.scene().expect("completed semantic scene");
    assert!(scene.clear_color().is_some());
    assert!(scene.scene().metrics().draw_count >= 3);
    assert!(!scene.scene().envelope().bytes().is_empty());
}

#[test]
fn direct2d_1_1_unit_mode_state_block1_and_path_point_and_segment() {
    let factory = Direct2dFactory::new();
    let dc = factory
        .create_scene_device_context(
            Direct2dTargetProperties {
                pixel_size: [200, 200],
                dpi: [192.0, 192.0], // 2x DPI
                scene_id: 502,
                generation: 1,
            },
            None,
        )
        .expect("create high-DPI device context");

    // UnitMode::Pixels scales logical coordinates by 96 / dpi (= 0.5 at 192 DPI)
    dc.set_unit_mode(Direct2dUnitMode::Pixels).unwrap();
    dc.set_primitive_blend(Direct2dPrimitiveBlend::Add).unwrap();
    dc.set_transform(Affine([1.0, 0.0, 0.0, 1.0, 20.0, 40.0]))
        .unwrap();

    let state_block = factory
        .create_drawing_state_block1(None, None)
        .expect("create state block 1");
    dc.save_drawing_state1(&state_block).unwrap();

    // Mutate state, then restore
    dc.set_unit_mode(Direct2dUnitMode::Dips).unwrap();
    dc.set_primitive_blend(Direct2dPrimitiveBlend::SourceOver)
        .unwrap();
    dc.set_transform(Affine::IDENTITY).unwrap();

    dc.restore_drawing_state1(&state_block).unwrap();
    assert_eq!(dc.unit_mode().unwrap(), Direct2dUnitMode::Pixels);
    assert_eq!(dc.primitive_blend().unwrap(), Direct2dPrimitiveBlend::Add);
    assert_eq!(
        dc.transform().unwrap(),
        Affine([1.0, 0.0, 0.0, 1.0, 20.0, 40.0])
    );

    // Check world bounds respect UnitMode::Pixels scaling (0.5x at 192 DPI)
    let list = dc.create_command_list();
    let brush = dc
        .render_target()
        .create_solid_color_brush(
            wire::Color {
                r: 1.0,
                g: 1.0,
                b: 1.0,
                a: 1.0,
            },
            Direct2dBrushProperties::default(),
        )
        .unwrap();
    dc.set_target(Some(list.clone())).unwrap();
    dc.begin_draw().unwrap();
    dc.set_transform(Affine::IDENTITY).unwrap();
    dc.fill_rectangle(Direct2dRect::new(0.0, 0.0, 100.0, 80.0), &brush)
        .unwrap();
    assert!(dc.end_draw().unwrap().status.is_ok());
    list.close().unwrap();
    dc.set_target(None).unwrap();
    dc.set_transform(Affine::IDENTITY).unwrap();
    let world = dc
        .get_image_world_bounds(&Direct2dImage::CommandList(list))
        .unwrap();
    assert!((world.right - 50.0).abs() < 1e-3);
    assert!((world.bottom - 40.0).abs() < 1e-3);

    // PathGeometry1 ComputePointAndSegmentAtLength
    let path = factory.create_path_geometry();
    {
        let mut sink = path.open().expect("open path sink");
        sink.set_fill_mode(NativeFillMode::Alternate).unwrap();
        sink.begin_figure(wire::Point { x: 0.0, y: 0.0 }, true)
            .unwrap();
        sink.add_edges(&[
            NativePathEdge::Line(wire::Point { x: 100.0, y: 0.0 }),
            NativePathEdge::Line(wire::Point { x: 100.0, y: 100.0 }),
        ])
        .unwrap();
        sink.end_figure(false).unwrap();
        sink.close().unwrap();
    }
    let desc = path
        .compute_point_and_segment_at_length(50.0, 0, None, 0.25)
        .expect("compute point and segment");
    assert!((desc.point.x - 50.0).abs() < 1e-2);
    assert!(desc.point.y.abs() < 1e-2);
    assert!((desc.unit_tangent.x - 1.0).abs() < 1e-2);
    assert_eq!(desc.end_segment, 0);

    // CLSID roundtrip for all 25 built-in effects
    let kinds = [
        Direct2dEffectKind::GaussianBlur,
        Direct2dEffectKind::DirectionalBlur,
        Direct2dEffectKind::ColorMatrix,
        Direct2dEffectKind::AffineTransform2D,
        Direct2dEffectKind::Crop,
        Direct2dEffectKind::Border,
        Direct2dEffectKind::Flood,
        Direct2dEffectKind::Composite,
        Direct2dEffectKind::Blend,
        Direct2dEffectKind::Shadow,
        Direct2dEffectKind::Opacity,
        Direct2dEffectKind::Saturation,
        Direct2dEffectKind::HueRotation,
        Direct2dEffectKind::Scale,
        Direct2dEffectKind::Tile,
        Direct2dEffectKind::ConvolveMatrix,
        Direct2dEffectKind::Brightness,
        Direct2dEffectKind::Contrast,
        Direct2dEffectKind::Exposure,
        Direct2dEffectKind::Tint,
        Direct2dEffectKind::Grayscale,
        Direct2dEffectKind::Invert,
        Direct2dEffectKind::Sepia,
        Direct2dEffectKind::Vignette,
        Direct2dEffectKind::OpacityMetadata,
    ];
    for kind in kinds {
        assert_eq!(Direct2dEffectKind::from_clsid(kind.clsid()), Some(kind));
    }

    // Stroke style creation check
    let _style = factory
        .create_stroke_style(NativeStrokeProperties::default(), &[])
        .expect("default stroke style");
}
