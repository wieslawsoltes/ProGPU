//! Unit tests and strict `naga` WGSL validation for the Unified WGSL Effect Graph.

use super::compiler::{CompiledInputSourceKind, compile, validate};
use super::ir::{
    EffectBlendMode, EffectGlassShapeKind, EffectGraphBuilder, EffectGraphDefinition, EffectNode,
    EffectNodeKind, EffectPixelFormat, EffectSamplerMode, EffectTransferFunction,
    EffectTransitionKind, EffectYuvColorSpace, MAX_DEPTH, MAX_NODES,
};
use super::materials::{
    LiquidGlassOptions, TransitionOptions, VideoFilterGraphOptions, WinUiAcrylicOptions,
    WinUiMicaOptions, create_macos26_liquid_glass, create_transition, create_video_filter_graph,
    create_winui_acrylic, create_winui_mica, create_winui_mica_alt,
};

fn validate_wgsl_with_naga(label: &str, wgsl: &str) {
    let module = naga::front::wgsl::parse_str(wgsl).unwrap_or_else(|err| {
        panic!("WGSL parse failure in {label}:\n{}\n--- SOURCE ---\n{wgsl}", err.emit_to_string(wgsl))
    });
    naga::valid::Validator::new(
        naga::valid::ValidationFlags::all(),
        naga::valid::Capabilities::all(),
    )
    .validate(&module)
    .unwrap_or_else(|err| {
        panic!(
            "WGSL validation failure in {label}:\n{}\n--- SOURCE ---\n{wgsl}",
            err.emit_to_string(wgsl)
        )
    });
    assert!(
        module.entry_points.iter().any(|e| e.name == "vs_main"),
        "{label}: missing vs_main entry point"
    );
    assert!(
        module.entry_points.iter().any(|e| e.name == "fs_main"),
        "{label}: missing fs_main entry point"
    );
}

fn validate_all_passes(label: &str, graph: &EffectGraphDefinition) -> super::compiler::CompiledEffectGraph {
    let compiled = compile(graph).unwrap_or_else(|errs| panic!("{label}: compile failed: {errs:?}"));
    assert!(!compiled.passes.is_empty(), "{label}: expected at least one pass");
    for pass in &compiled.passes {
        validate_wgsl_with_naga(&format!("{label}::{}", pass.label), &pass.wgsl_source);
        assert_eq!(
            pass.uniform_byte_size % 16,
            0,
            "{label}::{} uniform block must be 16-byte aligned",
            pass.label
        );
    }
    compiled
}

#[test]
fn native_canonical_effect_graph_shaders_validate_with_naga() {
    let shaders = [
        (
            "NativeEffectGraphDualKawase.wgsl",
            include_str!("../../../ProGPU.Native/Shaders/NativeEffectGraphDualKawase.wgsl"),
        ),
        (
            "NativeEffectGraphAcrylicMica.wgsl",
            include_str!("../../../ProGPU.Native/Shaders/NativeEffectGraphAcrylicMica.wgsl"),
        ),
        (
            "NativeEffectGraphLiquidGlass.wgsl",
            include_str!("../../../ProGPU.Native/Shaders/NativeEffectGraphLiquidGlass.wgsl"),
        ),
        (
            "NativeEffectGraphTransition.wgsl",
            include_str!("../../../ProGPU.Native/Shaders/NativeEffectGraphTransition.wgsl"),
        ),
    ];
    for (name, source) in shaders {
        validate_wgsl_with_naga(name, source);
    }
}

#[test]
fn five_pointwise_nodes_fuse_into_one_wgsl_pass() {
    let mut b = EffectGraphBuilder::new("FivePointwise", EffectPixelFormat::Rgba8Unorm);
    let src = b.add(|id| EffectNode::content(id, EffectSamplerMode::LinearClamp));
    let identity_matrix = [
        1.0, 0.0, 0.0, 0.0,
        0.0, 1.0, 0.0, 0.0,
        0.0, 0.0, 1.0, 0.0,
        0.0, 0.0, 0.0, 1.0,
        0.0, 0.0, 0.0, 0.0,
    ];
    let cm = b.add(|id| EffectNode::color_matrix(id, src, identity_matrix, false));
    let sat = b.add(|id| EffectNode::saturation(id, cm, 1.3));
    let bc = b.add(|id| EffectNode::brightness_contrast(id, sat, 0.05, 1.15));
    let sep = b.add(|id| EffectNode::sepia(id, bc, 0.25));
    let tint = b.add(|id| EffectNode::tint(id, sep, [0.9, 0.95, 1.0, 0.3], 0.8));
    let graph = b.build(tint);

    let compiled = validate_all_passes("FivePointwise", &graph);
    assert_eq!(compiled.passes.len(), 1, "5 pointwise nodes must fuse into 1 pass");
    assert_eq!(compiled.intermediate_slot_count, 0, "zero intermediate slots needed");
    assert_eq!(compiled.passes[0].fused_node_ids.len(), 6);
    assert_eq!(compiled.passes[0].output_slot, None);
}

#[test]
fn planar_yuv_video_filter_chain_fuses_into_one_pass() {
    let identity_matrix = [
        1.05, 0.0, 0.0, 0.0,
        0.0, 1.0, 0.0, 0.0,
        0.0, 0.0, 0.95, 0.0,
        0.0, 0.0, 0.0, 1.0,
        0.0, 0.0, 0.0, 0.0,
    ];
    let opts = VideoFilterGraphOptions {
        is_planar_yuv: true,
        is_p010: true,
        yuv_color_space: EffectYuvColorSpace::Bt2020,
        transfer_function: EffectTransferFunction::Pq,
        full_range: false,
        apply_pq_tonemap: true,
        output_scrgb: false,
        output_format: EffectPixelFormat::Rgba16Float,
        ..VideoFilterGraphOptions::default()
    };
    let stages: Vec<Box<dyn FnOnce(u32, u32) -> EffectNode>> = vec![
        Box::new(move |id, prev| EffectNode::color_matrix(id, prev, identity_matrix, false)),
        Box::new(|id, prev| EffectNode::saturation(id, prev, 1.15)),
        Box::new(|id, prev| EffectNode::brightness_contrast(id, prev, 0.02, 1.08)),
        Box::new(|id, prev| EffectNode::tint(id, prev, [1.0, 0.96, 0.92, 0.15], 1.0)),
    ];
    let graph = create_video_filter_graph(&opts, stages);
    let compiled = validate_all_passes("PlanarVideoFused", &graph);
    assert_eq!(compiled.passes.len(), 1, "PlanarYuv + PQ + 4 color stages must fuse into 1 pass");
    assert_eq!(compiled.intermediate_slot_count, 0);
    assert_eq!(compiled.passes[0].inputs.len(), 2);
    assert_eq!(compiled.passes[0].inputs[0].source_kind, CompiledInputSourceKind::PlanarLuma);
    assert_eq!(compiled.passes[0].inputs[1].source_kind, CompiledInputSourceKind::PlanarChroma);
}

#[test]
fn canonical_materials_compile_and_validate_with_naga() {
    // WinUI Acrylic (DualKawase 2 + single fused post-blur Acrylic pass = 5 passes)
    let acrylic = create_winui_acrylic(&WinUiAcrylicOptions::default());
    let c_acrylic = validate_all_passes("WinUiAcrylic", &acrylic);
    assert_eq!(c_acrylic.passes.len(), 5);
    assert!(c_acrylic.passes[4].fused_node_ids.len() >= 6);
    assert_eq!(c_acrylic.intermediate_slot_count, 3);

    // WinUI Mica & MicaAlt
    let mica = create_winui_mica(&WinUiMicaOptions::default());
    let c_mica = validate_all_passes("WinUiMica", &mica);
    assert_eq!(c_mica.passes.len(), 3);

    let mica_alt = create_winui_mica_alt(&WinUiMicaOptions {
        dark_theme: true,
        use_fallback: true,
        ..WinUiMicaOptions::default()
    });
    let c_mica_alt = validate_all_passes("WinUiMicaAlt", &mica_alt);
    assert_eq!(c_mica_alt.passes.len(), 3);
    assert_eq!(
        c_mica.pipeline_cache_key, c_mica_alt.pipeline_cache_key,
        "Mica and MicaAlt share structural pipeline key; only uniforms differ"
    );

    // macOS 26 Liquid Glass (RoundedRect, Capsule, MergedSdf + ReduceTransparency/IncreaseContrast)
    let glass_rr = create_macos26_liquid_glass(&LiquidGlassOptions::default());
    let c_glass_rr = validate_all_passes("LiquidGlassRoundedRect", &glass_rr);
    assert_eq!(c_glass_rr.passes.len(), 5);
    assert_eq!(c_glass_rr.intermediate_slot_count, 3);

    let glass_cap = create_macos26_liquid_glass(&LiquidGlassOptions {
        shape_kind: EffectGlassShapeKind::Capsule,
        refraction_strength: 0.9,
        chromatic_dispersion: 0.35,
        ..LiquidGlassOptions::default()
    });
    let _ = validate_all_passes("LiquidGlassCapsule", &glass_cap);

    let glass_merged = create_macos26_liquid_glass(&LiquidGlassOptions {
        shape_kind: EffectGlassShapeKind::MergedSdf,
        secondary_glass_rects: vec![[0.3, 0.5, 0.15, 0.25], [0.7, 0.5, 0.15, 0.25]],
        reduce_transparency: true,
        increase_contrast: true,
        dark_mode: true,
        ..LiquidGlassOptions::default()
    });
    let _ = validate_all_passes("LiquidGlassMergedSdf", &glass_merged);
}

#[test]
fn transitions_and_spatial_ops_validate_with_naga() {
    for kind in [
        EffectTransitionKind::Dissolve,
        EffectTransitionKind::Mask,
        EffectTransitionKind::Wipe,
        EffectTransitionKind::BlurCrossFade,
    ] {
        let g = create_transition(&TransitionOptions {
            kind,
            progress: 0.35,
            has_mask_image: kind == EffectTransitionKind::Mask,
            ..TransitionOptions::default()
        });
        let compiled = validate_all_passes(&format!("Transition_{kind:?}"), &g);
        assert_eq!(compiled.passes.len(), 1);
    }

    let custom_tr = create_transition(&TransitionOptions {
        kind: EffectTransitionKind::CustomWgsl,
        progress: 0.5,
        custom_wgsl: Some(
            "fn transition_main(uv: vec2<f32>, from_c: vec4<f32>, to_c: vec4<f32>, progress: f32) -> vec4<f32> { return mix(from_c, to_c, smoothstep(0.0, 1.0, progress + (uv.x - 0.5) * 0.25)); }".to_string(),
        ),
        ..TransitionOptions::default()
    });
    let _ = validate_all_passes("Transition_CustomWgsl", &custom_tr);

    // Spatial chain: GaussianBlur -> BoxBlur -> Convolve5x5 -> DropShadow -> DisplacementMap -> CustomWgslPass (with 3 extra textures)
    let mut b = EffectGraphBuilder::new("AllSpatial", EffectPixelFormat::Rgba8Unorm);
    let c = b.add(|id| EffectNode::content(id, EffectSamplerMode::LinearClamp));
    let img0 = b.add(|id| EffectNode::image(id, 0, EffectSamplerMode::LinearRepeat));
    let img1 = b.add(|id| EffectNode::image(id, 1, EffectSamplerMode::LinearClamp));
    let g = b.add(|id| EffectNode::gaussian_blur(id, c, 2.5));
    let bx = b.add(|id| EffectNode::box_blur(id, g, 2.0));
    let mut kernel = [0.0_f32; 25];
    kernel[12] = 1.0;
    let conv = b.add(|id| EffectNode::convolve_matrix(id, bx, kernel, 1.0, 0.0, true));
    let ds = b.add(|id| EffectNode::drop_shadow(id, conv, 3.0, [2.0, 4.0], [0.0, 0.0, 0.0, 0.5], false));
    let disp = b.add(|id| EffectNode::displacement_map(id, ds, img0, [8.0, 8.0]));
    let custom_pass = b.add(|id| {
        EffectNode::custom_wgsl_pass(
            id,
            disp,
            &[img0, img1],
            "fn effect_main(uv: vec2<f32>) -> vec4<f32> { let a = textureSampleLevel(u_tex0, u_sampler, uv, 0.0); let b = textureSampleLevel(u_tex1, u_sampler, uv, 0.0); let c = textureSampleLevel(u_tex2, u_sampler, uv, 0.0); return mix(a, b, clamp(c.a * u_pass.p[0].x, 0.0, 1.0)); }",
            vec![0.5, 0.0, 0.0, 0.0],
            EffectSamplerMode::LinearClamp,
            false,
        )
    });
    let compiled = validate_all_passes("AllSpatial", &b.build(custom_pass));
    assert!(compiled.total_halo_pixels > 0);
    // Ping-pong pooling must reuse far fewer slots than total passes!
    assert!(
        (compiled.intermediate_slot_count as usize) < compiled.passes.len(),
        "Expected pooled slot reuse ({} slots for {} passes)",
        compiled.intermediate_slot_count,
        compiled.passes.len()
    );
}

#[test]
fn all_pointwise_ops_and_blends_validate_with_naga() {
    let mut b = EffectGraphBuilder::new("AllPointwise", EffectPixelFormat::Rgba8Unorm);
    let c = b.add(|id| EffectNode::content(id, EffectSamplerMode::LinearClamp));
    let col = b.add(|id| EffectNode::color_source(id, [0.3, 0.6, 0.9, 0.8]));
    let mut cur = b.add(|id| EffectNode::invert(id, c, 0.2));
    cur = b.add(|id| EffectNode::linear_transfer(id, cur, [1.0, 1.0, 1.0, 1.0], [0.0; 4]));
    cur = b.add(|id| EffectNode::blend(id, cur, col, EffectBlendMode::Overlay, 0.6));
    cur = b.add(|id| EffectNode::blend(id, cur, col, EffectBlendMode::SoftLight, 0.5));
    cur = b.add(|id| EffectNode::blend(id, cur, col, EffectBlendMode::VividLight, 0.4));
    cur = b.add(|id| EffectNode::blend(id, cur, col, EffectBlendMode::LinearBurn, 0.3));
    cur = b.add(|id| EffectNode::blend(id, cur, col, EffectBlendMode::Dissolve, 0.2));
    cur = b.add(|id| EffectNode::arithmetic_composite(id, cur, col, [0.0, 0.8, 0.2, 0.0], true));
    let mask = b.add(|id| EffectNode::luminance_to_alpha(id, col));
    cur = b.add(|id| EffectNode::alpha_mask(id, cur, mask, false));
    cur = b.add(|id| EffectNode::material_noise(id, cur, [1.0; 4], 0.03, [0.0, 0.0]));
    cur = b.add(|id| EffectNode::scene_lighting(id, cur, [0.3, 0.4, 0.85], [1.0; 4], [0.25, 0.75, 0.35, 24.0]));
    cur = b.add(|id| EffectNode::opacity(id, cur, 0.95));

    let compiled = validate_all_passes("AllPointwise", &b.build(cur));
    assert_eq!(compiled.passes.len(), 1);
    assert_eq!(compiled.intermediate_slot_count, 0);
}

#[test]
fn pipeline_cache_key_stable_across_uniform_animation() {
    let t0 = compile(&create_transition(&TransitionOptions {
        kind: EffectTransitionKind::Wipe,
        progress: 0.0,
        smoothness: 0.05,
        wipe_angle_radians: 0.0,
        ..TransitionOptions::default()
    }))
    .unwrap();
    let t1 = compile(&create_transition(&TransitionOptions {
        kind: EffectTransitionKind::Wipe,
        progress: 0.87,
        smoothness: 0.15,
        wipe_angle_radians: 1.57,
        ..TransitionOptions::default()
    }))
    .unwrap();
    assert_eq!(t0.pipeline_cache_key, t1.pipeline_cache_key);
    assert_eq!(t0.structural_hash, t1.structural_hash);

    // Liquid Glass dynamic uniform changes keep identical pipeline key.
    let g0 = compile(&create_macos26_liquid_glass(&LiquidGlassOptions {
        refraction_strength: 0.4,
        specular_angle_radians: -0.5,
        reduce_transparency: false,
        ..LiquidGlassOptions::default()
    }))
    .unwrap();
    let g1 = compile(&create_macos26_liquid_glass(&LiquidGlassOptions {
        refraction_strength: 1.1,
        specular_angle_radians: 1.2,
        reduce_transparency: true,
        ..LiquidGlassOptions::default()
    }))
    .unwrap();
    assert_eq!(g0.pipeline_cache_key, g1.pipeline_cache_key);

    // Dynamic uniform buffer update works in-place without recompiling.
    let mut bufs = t0.create_mutable_uniform_buffers();
    let tr_node_id = t0.passes[0].fused_node_ids[0];
    assert!(t0.update_node_uniforms(&mut bufs, tr_node_id, &[2.0, 0.75], 0));
    assert_eq!(bufs[0][5], 0.75);
}

#[test]
fn dual_kawase_pyramid_reuses_pooled_slots() {
    let mut b = EffectGraphBuilder::new("Kawase3", EffectPixelFormat::Rgba8Unorm);
    let bg = b.add(|id| EffectNode::backdrop(id, EffectSamplerMode::LinearClamp));
    let blur = b.add(|id| EffectNode::dual_kawase_blur(id, bg, 2.0, 3));
    let compiled = validate_all_passes("Kawase3", &b.build(blur));
    assert_eq!(compiled.passes.len(), 6);
    assert_eq!(compiled.intermediate_slot_count, 3, "6-pass pyramid reuses 3 slots");
    // Verify no pass reads and writes the same slot simultaneously.
    for p in &compiled.passes {
        if let Some(out_slot) = p.output_slot {
            for inp in &p.inputs {
                if inp.source_kind == CompiledInputSourceKind::IntermediateSlot {
                    assert_ne!(inp.slot_index, out_slot, "pass {} read/write slot hazard", p.pass_index);
                }
            }
        }
    }
}

#[test]
fn validator_rejects_cycles_excess_depth_and_excess_nodes() {
    // 1. Cycle detection
    let mut n1 = EffectNode::new(1, EffectNodeKind::Opacity);
    n1.inputs = vec![2];
    n1.parameters = vec![1.0];
    let mut n2 = EffectNode::new(2, EffectNodeKind::Opacity);
    n2.inputs = vec![1];
    n2.parameters = vec![1.0];
    let cyc = EffectGraphDefinition::new(vec![n1, n2], 2, EffectPixelFormat::Rgba8Unorm, "Cycle");
    let errs = validate(&cyc);
    assert!(errs.iter().any(|e| e.code == "CYCLE_DETECTED"), "{errs:?}");

    // 2. Max depth (> 32)
    let mut b = EffectGraphBuilder::new("TooDeep", EffectPixelFormat::Rgba8Unorm);
    let mut cur = b.add(|id| EffectNode::content(id, EffectSamplerMode::LinearClamp));
    for _ in 0..MAX_DEPTH {
        let prev = cur;
        cur = b.add(|id| EffectNode::opacity(id, prev, 0.99));
    }
    let errs = validate(&b.build(cur));
    assert!(errs.iter().any(|e| e.code == "MAX_DEPTH_EXCEEDED"), "{errs:?}");

    // 3. Max nodes (> 256)
    let mut nodes = Vec::with_capacity(MAX_NODES + 1);
    nodes.push(EffectNode::content(1, EffectSamplerMode::LinearClamp));
    for i in 2..=(MAX_NODES as u32 + 1) {
        nodes.push(EffectNode::opacity(i, 1, 1.0));
    }
    let too_big = EffectGraphDefinition::new(nodes, 2, EffectPixelFormat::Rgba8Unorm, "TooMany");
    let errs = validate(&too_big);
    assert!(errs.iter().any(|e| e.code == "MAX_NODES_EXCEEDED"), "{errs:?}");
}
