//! Comprehensive unit, glTF/GLB, and live `wgpu` 31 GPU pipeline tests for `progpu::cad3d`.

use progpu::cad3d::{
    CadAlphaMode, CadFeatureEdgeTopology, GpuCadBatchDrawInfoAligned, GpuCadClippingPlane,
    GpuCadCullStats, GpuCadDrawIndexedIndirect, GpuCadDrawIndirect, GpuCadFeatureEdge,
    GpuCadHiZLevelParamsAligned, GpuCadInstance, GpuCadLight, GpuCadMeshBatch, GpuCadPbrMaterial,
    GpuCadVertex, GpuCadViewportUniforms, build_mesh_data, compute_tangents, create_box_mesh,
    extract_feature_edges, extract_frustum_planes, gltf::load_gltf_bytes, mat4_look_at, mat4_mul,
    mat4_perspective_rh, mat4_scale, mat4_translation, transform_aabb,
};
use std::mem::size_of;

#[test]
fn gpu_struct_layouts_match_wgsl_and_csharp_contracts() {
    assert_eq!(size_of::<GpuCadVertex>(), 80);
    assert_eq!(size_of::<GpuCadClippingPlane>(), 48);
    assert_eq!(size_of::<GpuCadViewportUniforms>(), 1024);
    assert_eq!(size_of::<GpuCadPbrMaterial>(), 192);
    assert_eq!(size_of::<GpuCadLight>(), 80);
    assert_eq!(size_of::<GpuCadMeshBatch>(), 64);
    assert_eq!(size_of::<GpuCadInstance>(), 224);
    assert_eq!(size_of::<GpuCadFeatureEdge>(), 80);
    assert_eq!(size_of::<GpuCadDrawIndexedIndirect>(), 20);
    assert_eq!(size_of::<GpuCadDrawIndirect>(), 16);
    assert_eq!(size_of::<GpuCadBatchDrawInfoAligned>(), 256);
    assert_eq!(size_of::<GpuCadCullStats>(), 32);
    assert_eq!(size_of::<GpuCadHiZLevelParamsAligned>(), 256);
}

#[test]
fn frustum_aabb_tangents_and_feature_edges_work_deterministically() {
    let view = mat4_look_at([0.0, 0.0, 5.0], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]);
    let proj = mat4_perspective_rh(60.0_f32.to_radians(), 1.0, 0.5, 50.0);
    let planes = extract_frustum_planes(mat4_mul(view, proj));

    // Origin (0,0,0) must be strictly inside all 6 inward-pointing frustum planes.
    for p in &planes {
        let len = (p[0] * p[0] + p[1] * p[1] + p[2] * p[2]).sqrt();
        assert!((len - 1.0).abs() < 1e-4, "plane normal must be unit length");
        assert!(
            p[3] > 0.0,
            "origin should lie on positive side of frustum plane"
        );
    }
    // Point behind the camera at z = +20 must fail at least the near plane.
    let behind_inside = planes
        .iter()
        .all(|p| p[0] * 0.0 + p[1] * 0.0 + p[2] * 20.0 + p[3] >= 0.0);
    assert!(!behind_inside);

    // Arvo AABB transform under translation + scale.
    let model = mat4_mul(mat4_scale(2.0, 3.0, 4.0), mat4_translation(10.0, -5.0, 2.0));
    let (wmin, wmax) = transform_aabb([-1.0, -1.0, -1.0], [1.0, 1.0, 1.0], model);
    assert!((wmin[0] - 8.0).abs() < 1e-4 && (wmax[0] - 12.0).abs() < 1e-4);
    assert!((wmin[1] - -8.0).abs() < 1e-4 && (wmax[1] - -2.0).abs() < 1e-4);
    assert!((wmin[2] - -2.0).abs() < 1e-4 && (wmax[2] - 6.0).abs() < 1e-4);

    // Box feature edges: 6 faces * 4 edges / 2 = 12 sharp crease edges + 6 face diagonals = 18 unique edges.
    let box_mesh = create_box_mesh(2.0, 2.0, 2.0);
    assert_eq!(box_mesh.vertices.len(), 24);
    assert_eq!(box_mesh.indices.len(), 36);
    assert_eq!(box_mesh.feature_edges.len(), 18);
    let sharp_creases = box_mesh
        .feature_edges
        .iter()
        .filter(|e| {
            e.topology == CadFeatureEdgeTopology::Manifold as u32
                && (e.first_normal[0] * e.second_normal[0]
                    + e.first_normal[1] * e.second_normal[1]
                    + e.first_normal[2] * e.second_normal[2])
                    < 0.1
        })
        .count();
    assert_eq!(sharp_creases, 12);

    // Single quad with two sub-part IDs should report 4 boundary edges + 1 SubPartSeam diagonal.
    let quad_pos = [
        [0.0, 0.0, 0.0],
        [1.0, 0.0, 0.0],
        [1.0, 1.0, 0.0],
        [0.0, 1.0, 0.0],
    ];
    let quad_idx = [0, 1, 2, 0, 2, 3];
    let quad_sp = [1, 1, 1, 2]; // triangle 0 uses i0=0 (sp=1), Wait: i0=0 for both -> split vertex 0
    let split_pos = [
        [0.0, 0.0, 0.0],
        [1.0, 0.0, 0.0],
        [1.0, 1.0, 0.0],
        [0.0, 0.0, 0.0],
        [1.0, 1.0, 0.0],
        [0.0, 1.0, 0.0],
    ];
    let split_idx = [0, 1, 2, 3, 4, 5];
    let split_sp = [1, 1, 1, 2, 2, 2];
    let edges = extract_feature_edges(&split_pos, &split_idx, &split_sp);
    assert_eq!(edges.len(), 5);
    assert_eq!(
        edges
            .iter()
            .filter(|e| e.topology == CadFeatureEdgeTopology::Boundary as u32)
            .count(),
        4
    );
    assert_eq!(
        edges
            .iter()
            .filter(|e| e.topology == CadFeatureEdgeTopology::SubPartSeam as u32)
            .count(),
        1
    );

    // MikkTSpace tangents orthogonal to normal
    let n = [[0.0, 0.0, 1.0]; 4];
    let uv = [[0.0, 0.0], [1.0, 0.0], [1.0, 1.0], [0.0, 1.0]];
    let tans = compute_tangents(&quad_pos, &n, &uv, &quad_idx);
    assert_eq!(tans.len(), 4);
    for t in &tans {
        let len = (t[0] * t[0] + t[1] * t[1] + t[2] * t[2]).sqrt();
        assert!((len - 1.0).abs() < 1e-4);
        assert!(t[2].abs() < 1e-4, "tangent must be orthogonal to +Z normal");
        assert!(t[3].abs() == 1.0);
    }
    let _ = quad_sp;
    let built = build_mesh_data(
        &quad_pos,
        &quad_idx,
        Some(&n),
        None,
        Some(&uv),
        None,
        None,
        None,
        None,
        false,
        true,
    );
    assert_eq!(built.vertices.len(), 4);
}

#[test]
fn gltf_and_glb_loader_parses_pbr_materials_and_instanced_nodes() {
    // Build a real valid binary GLB v2 payload in memory with 1 triangle, 1 clearcoat PBR material,
    // and 2 scene nodes referencing the same mesh at different translations.
    let mut bin = Vec::<u8>::new();
    let verts: [[f32; 3]; 3] = [[-1.0, -1.0, 0.0], [1.0, -1.0, 0.0], [0.0, 1.0, 0.0]];
    let norms: [[f32; 3]; 3] = [[0.0, 0.0, 1.0]; 3];
    let indices: [u16; 3] = [0, 1, 2];
    for v in &verts {
        for c in v {
            bin.extend_from_slice(&c.to_le_bytes());
        }
    }
    for n in &norms {
        for c in n {
            bin.extend_from_slice(&c.to_le_bytes());
        }
    }
    let idx_offset = bin.len();
    for &i in &indices {
        bin.extend_from_slice(&i.to_le_bytes());
    }
    while !bin.len().is_multiple_of(4) {
        bin.push(0);
    }

    let json = format!(
        r#"{{
  "asset": {{ "version": "2.0" }},
  "scene": 0,
  "scenes": [{{ "nodes": [0, 1] }}],
  "nodes": [
    {{ "mesh": 0, "translation": [-2.0, 0.0, 0.0] }},
    {{ "mesh": 0, "translation": [2.0, 0.0, 0.0] }}
  ],
  "materials": [{{
    "name": "AnodizedRed",
    "doubleSided": true,
    "alphaMode": "BLEND",
    "pbrMetallicRoughness": {{
      "baseColorFactor": [0.9, 0.15, 0.1, 0.65],
      "metallicFactor": 0.85,
      "roughnessFactor": 0.22
    }},
    "extensions": {{
      "KHR_materials_clearcoat": {{ "clearcoatFactor": 0.9, "clearcoatRoughnessFactor": 0.05 }},
      "KHR_materials_ior": {{ "ior": 1.6 }},
      "KHR_materials_emissive_strength": {{ "emissiveStrength": 2.5 }}
    }}
  }}],
  "meshes": [{{
    "primitives": [{{
      "attributes": {{ "POSITION": 0, "NORMAL": 1 }},
      "indices": 2,
      "material": 0
    }}]
  }}],
  "buffers": [{{ "byteLength": {} }}],
  "bufferViews": [
    {{ "buffer": 0, "byteOffset": 0, "byteLength": 36 }},
    {{ "buffer": 0, "byteOffset": 36, "byteLength": 36 }},
    {{ "buffer": 0, "byteOffset": {}, "byteLength": 6 }}
  ],
  "accessors": [
    {{ "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3" }},
    {{ "bufferView": 1, "componentType": 5126, "count": 3, "type": "VEC3" }},
    {{ "bufferView": 2, "componentType": 5123, "count": 3, "type": "SCALAR" }}
  ]
}}"#,
        bin.len(),
        idx_offset
    );

    let mut json_bytes = json.into_bytes();
    while !json_bytes.len().is_multiple_of(4) {
        json_bytes.push(b' ');
    }

    let total_len = 12 + 8 + json_bytes.len() + 8 + bin.len();
    let mut glb = Vec::with_capacity(total_len);
    glb.extend_from_slice(&0x4654_6C67u32.to_le_bytes()); // "glTF"
    glb.extend_from_slice(&2u32.to_le_bytes());
    glb.extend_from_slice(&(total_len as u32).to_le_bytes());
    glb.extend_from_slice(&(json_bytes.len() as u32).to_le_bytes());
    glb.extend_from_slice(&0x4E4F_534Au32.to_le_bytes()); // "JSON"
    glb.extend_from_slice(&json_bytes);
    glb.extend_from_slice(&(bin.len() as u32).to_le_bytes());
    glb.extend_from_slice(&0x004E_4942u32.to_le_bytes()); // "BIN\0"
    glb.extend_from_slice(&bin);

    let scene = load_gltf_bytes(&glb).expect("GLB must parse cleanly");
    assert_eq!(scene.meshes.len(), 1);
    assert_eq!(scene.materials.len(), 1);
    assert_eq!(scene.instances.len(), 2);
    assert_eq!(scene.materials[0].alpha_mode, CadAlphaMode::Blend);
    assert!((scene.materials[0].clearcoat_factor - 0.9).abs() < 1e-4);
    assert!((scene.materials[0].ior - 1.6).abs() < 1e-4);
    assert!((scene.materials[0].emissive_strength - 2.5).abs() < 1e-4);
    assert!((scene.instances[0].model[3][0] - -2.0).abs() < 1e-4);
    assert!((scene.instances[1].model[3][0] - 2.0).abs() < 1e-4);
}

#[test]
fn gltf_supports_ext_mesh_gpu_instancing_transmission_sparse_strip_fan_and_external_file() {
    use progpu::cad3d::gltf::load_gltf_file;

    // 1. Test EXT_mesh_gpu_instancing + KHR_materials_transmission + sparse POSITION accessor +
    //    TriangleStrip (mode 5) + root-only traversal when `scenes` is omitted.
    let mut bin = Vec::<u8>::new();
    // Base positions: 4 vertices of a quad (will override vertex 3 via sparse accessor!)
    let base_pos: [[f32; 3]; 4] = [
        [0.0, 0.0, 0.0],
        [1.0, 0.0, 0.0],
        [0.0, 1.0, 0.0],
        [0.0, 0.0, 0.0], // overwritten to [1.0, 1.0, 0.0] by sparse accessor
    ];
    for v in &base_pos {
        for c in v {
            bin.extend_from_slice(&c.to_le_bytes());
        }
    }
    let sparse_idx_off = bin.len(); // 48
    bin.extend_from_slice(&3u16.to_le_bytes());
    while !bin.len().is_multiple_of(4) {
        bin.push(0);
    }
    let sparse_val_off = bin.len(); // 52
    for c in [1.0f32, 1.0, 0.0] {
        bin.extend_from_slice(&c.to_le_bytes());
    }
    let inst_trans_off = bin.len(); // 64
    let inst_translations: [[f32; 3]; 3] = [[1.0, 0.0, 0.0], [3.0, 0.0, 0.0], [5.0, 0.0, 0.0]];
    for t in &inst_translations {
        for c in t {
            bin.extend_from_slice(&c.to_le_bytes());
        }
    }
    let inst_ids_off = bin.len(); // 100
    for id in [101u32, 202, 303] {
        bin.extend_from_slice(&id.to_le_bytes());
    }

    let tmp_dir = std::env::temp_dir().join(format!("progpu_cad3d_gltf_{}", std::process::id()));
    let _ = std::fs::create_dir_all(&tmp_dir);
    let bin_path = tmp_dir.join("mesh.bin");
    let gltf_path = tmp_dir.join("assembly.gltf");
    std::fs::write(&bin_path, &bin).unwrap();

    // Note: `scenes` intentionally omitted; node 0 is parent of node 1 so child must NOT duplicate!
    let json = format!(
        r#"{{
  "asset": {{ "version": "2.0" }},
  "nodes": [
    {{ "translation": [10.0, 0.0, 0.0], "children": [1] }},
    {{
      "mesh": 0,
      "extensions": {{
        "EXT_mesh_gpu_instancing": {{
          "attributes": {{
            "TRANSLATION": 1,
            "_ID": 2
          }}
        }}
      }}
    }}
  ],
  "materials": [{{
    "name": "OpticalGlass",
    "extensions": {{
      "KHR_materials_transmission": {{ "transmissionFactor": 0.85 }},
      "KHR_materials_ior": {{ "ior": 1.52 }}
    }}
  }}],
  "meshes": [{{
    "primitives": [{{
      "mode": 5,
      "attributes": {{ "POSITION": 0 }},
      "material": 0
    }}]
  }}],
  "buffers": [{{ "uri": "mesh.bin", "byteLength": {} }}],
  "bufferViews": [
    {{ "buffer": 0, "byteOffset": 0, "byteLength": 48 }},
    {{ "buffer": 0, "byteOffset": {}, "byteLength": 2 }},
    {{ "buffer": 0, "byteOffset": {}, "byteLength": 12 }},
    {{ "buffer": 0, "byteOffset": {}, "byteLength": 36 }},
    {{ "buffer": 0, "byteOffset": {}, "byteLength": 12 }}
  ],
  "accessors": [
    {{
      "bufferView": 0,
      "componentType": 5126,
      "count": 4,
      "type": "VEC3",
      "sparse": {{
        "count": 1,
        "indices": {{ "bufferView": 1, "componentType": 5123 }},
        "values": {{ "bufferView": 2 }}
      }}
    }},
    {{ "bufferView": 3, "componentType": 5126, "count": 3, "type": "VEC3" }},
    {{ "bufferView": 4, "componentType": 5125, "count": 3, "type": "SCALAR" }}
  ]
}}"#,
        bin.len(),
        sparse_idx_off,
        sparse_val_off,
        inst_trans_off,
        inst_ids_off
    );
    std::fs::write(&gltf_path, &json).unwrap();

    let scene = load_gltf_file(&gltf_path).expect("external .gltf + .bin must load cleanly");
    let _ = std::fs::remove_dir_all(&tmp_dir);

    assert_eq!(scene.meshes.len(), 1);
    // TriangleStrip of 4 vertices => 2 triangles => 6 indices
    assert_eq!(scene.meshes[0].indices.len(), 6);
    // Sparse override applied to vertex 3 => (1, 1, 0)
    assert!((scene.meshes[0].vertices[3].position_scalar[0] - 1.0).abs() < 1e-4);
    assert!((scene.meshes[0].vertices[3].position_scalar[1] - 1.0).abs() < 1e-4);
    // KHR_materials_transmission + glTF 2.0 default metallic=1.0, roughness=1.0
    assert!((scene.materials[0].transmission_factor - 0.85).abs() < 1e-4);
    assert_eq!(scene.materials[0].alpha_mode, CadAlphaMode::Blend);
    assert!(scene.materials[0].is_transparent());
    assert!((scene.materials[0].metallic_factor - 1.0).abs() < 1e-4);
    assert!((scene.materials[0].roughness_factor - 1.0).abs() < 1e-4);
    // Root-only traversal (no duplicate child!) + 3 GPU instances shifted by parent +10 in X
    assert_eq!(scene.instances.len(), 3);
    assert_eq!(scene.instances[0].object_id, 101);
    assert_eq!(scene.instances[1].object_id, 202);
    assert_eq!(scene.instances[2].object_id, 303);
    assert!((scene.instances[0].model[3][0] - 11.0).abs() < 1e-4);
    assert!((scene.instances[1].model[3][0] - 13.0).abs() < 1e-4);
    assert!((scene.instances[2].model[3][0] - 15.0).abs() < 1e-4);
}

#[cfg(feature = "gpu")]
mod gpu_tests {
    use super::*;
    use progpu::cad3d::{
        CadClippingPlane, CadColormap, CadCullingMode, CadEdgeDisplayFlags, CadEdgeHighlightStyle,
        CadInstanceData, CadInstanceFlags, CadPbrMaterial, CadSectionPlaneFlags,
        CadTransparencyMode, CadViewport3DEngine, CadViewportScene, CadVisualizationMode,
        CadWireframeStyle, create_sphere_mesh, mat4_identity,
    };
    use std::sync::{Arc, Mutex};

    static GPU_TEST_LOCK: Mutex<()> = Mutex::new(());

    fn create_headless_device() -> Option<(Arc<wgpu::Device>, Arc<wgpu::Queue>)> {
        let instance = wgpu::Instance::new(wgpu::InstanceDescriptor::new_without_display_handle());
        let adapter = pollster::block_on(instance.request_adapter(&wgpu::RequestAdapterOptions {
            power_preference: wgpu::PowerPreference::LowPower,
            compatible_surface: None,
            force_fallback_adapter: false,
            ..Default::default()
        }))
        .ok()?;
        let (device, queue) = pollster::block_on(adapter.request_device(&wgpu::DeviceDescriptor {
            label: Some("CAD 3D Test Device"),
            required_features: wgpu::Features::empty(),
            required_limits: wgpu::Limits::default(),
            ..Default::default()
        }))
        .ok()?;
        Some((Arc::new(device), Arc::new(queue)))
    }

    fn count_non_background(out: &progpu::cad3d::CadRenderOutput, bg: [u8; 3]) -> usize {
        let mut n = 0usize;
        for px in out.rgba.as_chunks::<4>().0 {
            if (px[0] as i32 - bg[0] as i32).abs() > 12
                || (px[1] as i32 - bg[1] as i32).abs() > 12
                || (px[2] as i32 - bg[2] as i32).abs() > 12
            {
                n += 1;
            }
        }
        n
    }

    #[test]
    #[ignore = "requires a live WebGPU adapter"]
    fn live_gpu_indirect_instancing_frustum_and_section_culling() {
        let _guard = GPU_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let Some((device, queue)) = create_headless_device() else {
            return;
        };
        let mut engine = CadViewport3DEngine::new(device, queue).unwrap();

        let mut scene = CadViewportScene {
            width: 128,
            height: 128,
            view: mat4_look_at([0.0, 0.0, 8.0], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
            projection: mat4_perspective_rh(50.0_f32.to_radians(), 1.0, 0.2, 50.0),
            culling_mode: CadCullingMode::FRUSTUM | CadCullingMode::SECTION_BOUNDS,
            clear_color: [0.0, 0.0, 0.0, 1.0],
            ..Default::default()
        };
        scene.meshes.push(create_box_mesh(1.0, 1.0, 1.0));
        scene.materials.push(CadPbrMaterial {
            base_color_factor: [0.2, 0.75, 0.95, 1.0],
            metallic_factor: 0.7,
            roughness_factor: 0.25,
            ..Default::default()
        });

        // 3 visible instances at y >= +0.5
        for i in -1..=1 {
            scene.instances.push(CadInstanceData::new(
                0,
                0,
                mat4_translation(i as f32 * 1.4, 1.0, 0.0),
            ));
        }
        // 2 frustum-culled instances far off-screen to the right and behind camera
        scene
            .instances
            .push(CadInstanceData::new(0, 0, mat4_translation(50.0, 1.0, 0.0)));
        scene
            .instances
            .push(CadInstanceData::new(0, 0, mat4_translation(0.0, 1.0, 25.0)));
        // 2 section-plane culled instances completely below y = 0 (kept side is y >= 0)
        scene.instances.push(CadInstanceData::new(
            0,
            0,
            mat4_translation(-1.0, -2.0, 0.0),
        ));
        scene
            .instances
            .push(CadInstanceData::new(0, 0, mat4_translation(1.0, -2.0, 0.0)));

        scene
            .clipping_planes
            .push(CadClippingPlane::from_point_and_normal(
                [0.0, 0.0, 0.0],
                [0.0, 1.0, 0.0],
                [0.95, 0.5, 0.1, 1.0],
                CadSectionPlaneFlags::DEFAULT,
            ));

        let out = engine.render(&scene).unwrap();
        assert_eq!(out.cull_stats.total_instances, 7);
        assert_eq!(out.cull_stats.frustum_culled, 2);
        assert_eq!(out.cull_stats.section_culled, 2);
        assert_eq!(out.cull_stats.visible_opaque, 3);
        assert!(out.indirect_draw_count >= 1);
        assert!(count_non_background(&out, [0, 0, 0]) > 400);
    }

    #[test]
    #[ignore = "requires a live WebGPU adapter"]
    fn live_gpu_hiz_single_frame_occlusion_culling() {
        let _guard = GPU_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let Some((device, queue)) = create_headless_device() else {
            return;
        };
        let mut engine = CadViewport3DEngine::new(device, queue).unwrap();

        let make_scene = |target_z: f32| {
            let mut scene = CadViewportScene {
                width: 128,
                height: 128,
                view: mat4_look_at([0.0, 0.0, 8.0], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
                projection: mat4_perspective_rh(45.0_f32.to_radians(), 1.0, 0.2, 50.0),
                culling_mode: CadCullingMode::FRUSTUM
                    | CadCullingMode::HIZ_OCCLUSION
                    | CadCullingMode::SINGLE_FRAME_DEPTH_PREPASS,
                clear_color: [0.0, 0.0, 0.0, 1.0],
                ..Default::default()
            };
            scene.meshes.push(create_box_mesh(1.0, 1.0, 1.0));
            scene.materials.push(CadPbrMaterial {
                base_color_factor: [0.3, 0.3, 0.35, 1.0],
                ..Default::default()
            });
            scene.materials.push(CadPbrMaterial {
                base_color_factor: [0.95, 0.15, 0.15, 1.0],
                unlit: true,
                ..Default::default()
            });

            // Giant opaque occluder wall at z = 2.0
            let mut wall = CadInstanceData::new(
                0,
                0,
                mat4_mul(mat4_scale(6.0, 6.0, 0.4), mat4_translation(0.0, 0.0, 2.0)),
            );
            wall.flags = CadInstanceFlags::VISIBLE | CadInstanceFlags::OCCLUDER;
            scene.instances.push(wall);

            // Small target box behind or in front of wall
            let target = CadInstanceData::new(
                0,
                1,
                mat4_mul(
                    mat4_scale(0.8, 0.8, 0.8),
                    mat4_translation(0.0, 0.0, target_z),
                ),
            );
            scene.instances.push(target);
            scene
        };

        // Behind wall at z = -2.0 -> MUST be Hi-Z occlusion culled!
        let hidden = engine.render(&make_scene(-2.0)).unwrap();
        assert!(hidden.used_hiz_occlusion);
        assert_eq!(hidden.cull_stats.occlusion_culled, 1);
        assert_eq!(hidden.cull_stats.visible_opaque, 1);

        // In front of wall at z = 4.0 -> MUST NOT be occlusion culled!
        engine.reset_temporal_hiz();
        let visible = engine.render(&make_scene(4.0)).unwrap();
        assert_eq!(visible.cull_stats.occlusion_culled, 0);
        assert_eq!(visible.cull_stats.visible_opaque, 2);
        let center = visible.pixel(64, 64);
        assert!(
            center[0] > 160 && center[1] < 80,
            "red box must be visible in front of wall, got {:?}",
            center
        );
    }

    #[test]
    #[ignore = "requires a live WebGPU adapter"]
    fn live_gpu_analytic_clipping_and_stencil_section_cap() {
        let _guard = GPU_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let Some((device, queue)) = create_headless_device() else {
            return;
        };
        let mut engine = CadViewport3DEngine::new(device, queue).unwrap();

        let mut scene = CadViewportScene {
            width: 128,
            height: 128,
            view: mat4_look_at([0.0, 3.5, 4.5], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
            projection: mat4_perspective_rh(45.0_f32.to_radians(), 1.0, 0.2, 50.0),
            culling_mode: CadCullingMode::FRUSTUM,
            clear_color: [0.0, 0.0, 0.0, 1.0],
            ..Default::default()
        };
        scene.meshes.push(create_box_mesh(2.4, 2.4, 2.4));
        scene.materials.push(CadPbrMaterial {
            base_color_factor: [0.15, 0.35, 0.85, 1.0],
            metallic_factor: 0.2,
            roughness_factor: 0.5,
            ..Default::default()
        });
        scene
            .instances
            .push(CadInstanceData::new(0, 0, mat4_identity()));

        // Slice horizontally at y = 0 keeping y <= 0 so the camera looking down sees the solid orange cap!
        scene
            .clipping_planes
            .push(CadClippingPlane::from_point_and_normal(
                [0.0, 0.0, 0.0],
                [0.0, -1.0, 0.0],
                [1.0, 0.45, 0.05, 1.0],
                CadSectionPlaneFlags::DEFAULT | CadSectionPlaneFlags::STENCIL_CAP,
            ));

        let out = engine.render(&scene).unwrap();
        assert!(out.used_section_cap);
        let orange_cap_pixels = out
            .rgba
            .as_chunks::<4>()
            .0
            .iter()
            .filter(|px| px[0] > 110 && px[0] > px[2].saturating_add(50))
            .count();
        assert!(
            orange_cap_pixels > 200,
            "expected cross-hatched orange stencil section cap pixels, got {orange_cap_pixels}"
        );
    }

    #[test]
    #[ignore = "requires a live WebGPU adapter"]
    fn live_gpu_weighted_blended_oit_is_order_independent() {
        let _guard = GPU_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let Some((device, queue)) = create_headless_device() else {
            return;
        };
        let mut engine = CadViewport3DEngine::new(device, queue).unwrap();

        let make_oit_scene = |red_first: bool| {
            let mut scene = CadViewportScene {
                width: 96,
                height: 96,
                view: mat4_look_at([0.0, 0.0, 6.0], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
                projection: mat4_perspective_rh(45.0_f32.to_radians(), 1.0, 0.2, 50.0),
                culling_mode: CadCullingMode::FRUSTUM,
                transparency_mode: CadTransparencyMode::WeightedBlendedOit,
                clear_color: [0.05, 0.05, 0.05, 1.0],
                ..Default::default()
            };
            scene.meshes.push(create_box_mesh(2.0, 2.0, 0.1));
            scene.materials.push(CadPbrMaterial {
                base_color_factor: [1.0, 0.1, 0.1, 0.45],
                alpha_mode: CadAlphaMode::Blend,
                double_sided: true,
                unlit: true,
                ..Default::default()
            });
            scene.materials.push(CadPbrMaterial {
                base_color_factor: [0.1, 0.2, 1.0, 0.45],
                alpha_mode: CadAlphaMode::Blend,
                double_sided: true,
                unlit: true,
                ..Default::default()
            });

            let red = CadInstanceData::new(0, 0, mat4_translation(0.0, 0.0, 0.8));
            let blue = CadInstanceData::new(0, 1, mat4_translation(0.0, 0.0, -0.8));
            if red_first {
                scene.instances.push(red);
                scene.instances.push(blue);
            } else {
                scene.instances.push(blue);
                scene.instances.push(red);
            }
            scene
        };

        let out_ab = engine.render(&make_oit_scene(true)).unwrap();
        let out_ba = engine.render(&make_oit_scene(false)).unwrap();
        assert!(out_ab.used_oit && out_ba.used_oit);
        assert_eq!(out_ab.cull_stats.visible_transparent, 2);

        let p_ab = out_ab.pixel(48, 48);
        let p_ba = out_ba.pixel(48, 48);
        assert!(
            p_ab[0] > 40 && p_ab[2] > 40,
            "both red and blue translucent layers must contribute: {:?}",
            p_ab
        );
        for c in 0..4 {
            assert!(
                (p_ab[c] as i32 - p_ba[c] as i32).abs() <= 2,
                "WBOIT must be order-independent: AB={:?}, BA={:?}",
                p_ab,
                p_ba
            );
        }
    }

    #[test]
    #[ignore = "requires a live WebGPU adapter"]
    fn live_gpu_wireframe_edges_and_scientific_visualization_modes() {
        let _guard = GPU_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let Some((device, queue)) = create_headless_device() else {
            return;
        };
        let mut engine = CadViewport3DEngine::new(device, queue).unwrap();

        let render_mode = |engine: &mut CadViewport3DEngine,
                           mode: CadVisualizationMode,
                           colormap: CadColormap,
                           wire: bool,
                           edges: bool| {
            let mut scene = CadViewportScene {
                width: 96,
                height: 96,
                view: mat4_look_at([2.5, 2.0, 3.5], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
                projection: mat4_perspective_rh(45.0_f32.to_radians(), 1.0, 0.2, 50.0),
                visualization_mode: mode,
                culling_mode: CadCullingMode::FRUSTUM,
                wireframe_style: CadWireframeStyle {
                    enabled: wire,
                    color: [1.0, 1.0, 1.0, 1.0],
                    ..Default::default()
                },
                edge_highlight_style: CadEdgeHighlightStyle {
                    display: if edges {
                        CadEdgeDisplayFlags::CAD_DEFAULT | CadEdgeDisplayFlags::OCCLUDED
                    } else {
                        CadEdgeDisplayFlags::NONE
                    },
                    ..Default::default()
                },
                ..Default::default()
            };
            scene.scientific_options.colormap = colormap;
            scene.meshes.push(create_sphere_mesh(1.3, 24, 16));
            scene.materials.push(CadPbrMaterial::default());
            let mut inst = CadInstanceData::new(0, 0, mat4_identity());
            inst.flags = CadInstanceFlags::VISIBLE | CadInstanceFlags::SELECTED;
            scene.instances.push(inst);
            engine.render(&scene).unwrap()
        };

        let pbr = render_mode(
            &mut engine,
            CadVisualizationMode::PbrRealistic,
            CadColormap::Viridis,
            false,
            false,
        );
        let cad_shaded = render_mode(
            &mut engine,
            CadVisualizationMode::CadShaded,
            CadColormap::Viridis,
            false,
            false,
        );
        let zebra = render_mode(
            &mut engine,
            CadVisualizationMode::ZebraStripes,
            CadColormap::Viridis,
            false,
            false,
        );
        let viridis = render_mode(
            &mut engine,
            CadVisualizationMode::ScalarColormap,
            CadColormap::Viridis,
            false,
            false,
        );
        let inferno = render_mode(
            &mut engine,
            CadVisualizationMode::ScalarColormap,
            CadColormap::Inferno,
            false,
            false,
        );
        let draft = render_mode(
            &mut engine,
            CadVisualizationMode::DraftAngleAnalysis,
            CadColormap::Viridis,
            false,
            false,
        );
        let wire_edge = render_mode(
            &mut engine,
            CadVisualizationMode::CadShaded,
            CadColormap::Viridis,
            true,
            true,
        );

        assert_ne!(
            pbr.rgba, cad_shaded.rgba,
            "CadShaded must be distinct from PbrRealistic"
        );
        assert_ne!(pbr.rgba, zebra.rgba);
        assert_ne!(zebra.rgba, viridis.rgba);
        assert_ne!(
            viridis.rgba, inferno.rgba,
            "Inferno colormap must differ from Viridis"
        );
        assert_ne!(viridis.rgba, draft.rgba);
        assert_ne!(cad_shaded.rgba, wire_edge.rgba);
        assert!(count_non_background(&wire_edge, [14, 16, 19]) > 1000);
    }

    #[test]
    #[ignore = "requires a live WebGPU adapter"]
    fn live_gpu_msaa_4x_wboit_sorted_alpha_and_render_into_view() {
        let _guard = GPU_TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
        let Some((device, queue)) = create_headless_device() else {
            return;
        };
        let mut engine = CadViewport3DEngine::new(device.clone(), queue).unwrap();

        // 1. 4x MSAA + WBOIT + Hi-Z + feature edges
        let mut msaa_scene = CadViewportScene {
            width: 96,
            height: 96,
            sample_count: 4,
            view: mat4_look_at([0.0, 0.0, 6.0], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
            projection: mat4_perspective_rh(45.0_f32.to_radians(), 1.0, 0.2, 50.0),
            culling_mode: CadCullingMode::FRUSTUM | CadCullingMode::HIZ_OCCLUSION,
            transparency_mode: CadTransparencyMode::WeightedBlendedOit,
            edge_highlight_style: CadEdgeHighlightStyle {
                display: CadEdgeDisplayFlags::CAD_DEFAULT,
                ..Default::default()
            },
            ..Default::default()
        };
        msaa_scene.meshes.push(create_box_mesh(1.8, 1.8, 0.2));
        msaa_scene.materials.push(CadPbrMaterial {
            base_color_factor: [0.2, 0.8, 0.4, 1.0],
            ..Default::default()
        });
        msaa_scene.materials.push(CadPbrMaterial {
            base_color_factor: [0.95, 0.2, 0.15, 0.45],
            alpha_mode: CadAlphaMode::Blend,
            double_sided: true,
            unlit: true,
            ..Default::default()
        });
        msaa_scene
            .instances
            .push(CadInstanceData::new(0, 0, mat4_translation(0.0, 0.0, -0.6)));
        msaa_scene
            .instances
            .push(CadInstanceData::new(0, 1, mat4_translation(0.0, 0.0, 0.6)));

        let out_msaa = engine.render(&msaa_scene).unwrap();
        assert!(out_msaa.used_oit);
        assert!(count_non_background(&out_msaa, [14, 16, 19]) > 600);

        // 2. render_into_view onto Bgra8Unorm swapchain-style target (zero readback)
        let bgra_tex = device.create_texture(&wgpu::TextureDescriptor {
            label: Some("CAD Bgra8 Test Surface"),
            size: wgpu::Extent3d {
                width: 96,
                height: 96,
                depth_or_array_layers: 1,
            },
            mip_level_count: 1,
            sample_count: 1,
            dimension: wgpu::TextureDimension::D2,
            format: wgpu::TextureFormat::Bgra8Unorm,
            usage: wgpu::TextureUsages::RENDER_ATTACHMENT,
            view_formats: &[],
            texture_binding_view_dimension: None,
        });
        let bgra_view = bgra_tex.create_view(&wgpu::TextureViewDescriptor::default());
        let report = engine
            .render_into_view(&msaa_scene, &bgra_view, wgpu::TextureFormat::Bgra8Unorm)
            .unwrap();
        assert_eq!(report.sample_count, 4);
        assert!(report.used_oit);

        // 3. SortedAlpha must produce consistent front-over-back blending regardless of input order
        let make_sorted = |near_first: bool| {
            let mut s = CadViewportScene {
                width: 64,
                height: 64,
                view: mat4_look_at([0.0, 0.0, 6.0], [0.0, 0.0, 0.0], [0.0, 1.0, 0.0]),
                projection: mat4_perspective_rh(45.0_f32.to_radians(), 1.0, 0.2, 50.0),
                culling_mode: CadCullingMode::FRUSTUM,
                transparency_mode: CadTransparencyMode::SortedAlpha,
                clear_color: [0.0, 0.0, 0.0, 1.0],
                ..Default::default()
            };
            s.meshes.push(create_box_mesh(2.0, 2.0, 0.1));
            s.materials.push(CadPbrMaterial {
                base_color_factor: [1.0, 0.0, 0.0, 0.5],
                alpha_mode: CadAlphaMode::Blend,
                double_sided: true,
                unlit: true,
                ..Default::default()
            });
            s.materials.push(CadPbrMaterial {
                base_color_factor: [0.0, 0.0, 1.0, 0.5],
                alpha_mode: CadAlphaMode::Blend,
                double_sided: true,
                unlit: true,
                ..Default::default()
            });
            let near_red = CadInstanceData::new(0, 0, mat4_translation(0.0, 0.0, 1.0));
            let far_blue = CadInstanceData::new(0, 1, mat4_translation(0.0, 0.0, -1.0));
            if near_first {
                s.instances.push(near_red);
                s.instances.push(far_blue);
            } else {
                s.instances.push(far_blue);
                s.instances.push(near_red);
            }
            s
        };

        let s_ab = engine.render(&make_sorted(true)).unwrap();
        let s_ba = engine.render(&make_sorted(false)).unwrap();
        let p_ab = s_ab.pixel(32, 32);
        let p_ba = s_ba.pixel(32, 32);
        // Near red (alpha=0.5) over far blue (alpha=0.5) => Red channel strictly dominates Blue!
        assert!(
            p_ab[0] > p_ab[2].saturating_add(20),
            "SortedAlpha must composite near red over far blue: {:?}",
            p_ab
        );
        for c in 0..4 {
            assert!(
                (p_ab[c] as i32 - p_ba[c] as i32).abs() <= 2,
                "SortedAlpha depth sorting must match across input orders: AB={:?}, BA={:?}",
                p_ab,
                p_ba
            );
        }
    }
}
