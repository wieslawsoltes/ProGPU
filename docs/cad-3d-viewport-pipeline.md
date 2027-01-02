# Engineering-Grade 3D & CAD Viewport Pipeline

ProGPU upgrades beyond basic WPF `Media3D` compatibility with a full **GPU-driven Engineering 3D, CAD, CAM, and Scientific Visualization pipeline** shared across `.NET` (`ProGPU.Scene` / `ProGPU.WinUI`), Rust (`progpu::cad3d` on `wgpu` 31), and C++ (`ProGPU.Native`).

All existing WPF `Media3D` scenes (`ModelVisual3D`, `GeometryModel3D`, `DiffuseMaterial`, `ProGpuTextureMaterial`, `ProGpuMediaTextureMaterial`) remain 100% backwards compatible via automatic dual-tier routing on [`Viewport3D`](file:///home/antigravity/wieslawsoltes/ProGPU/src/ProGPU.WinUI/Controls/Viewport3D.cs).

---

## 1. Architecture & Multi-Pass Frame Graph

Every frame submitted through `CompositorBuiltInExtensions.CadViewport3D` (`CadViewport3DExtensionPipeline` in C# and `CadViewport3DEngine` in Rust) executes the following canonical WebGPU Core 1.0 pass graph:

```mermaid
flowchart TD
    A["CPU Scene Compilation (Mega-Buffers, Bindless Materials, Texture2DArray Pool)"] --> B{"Single-Frame Occluder Prepass?"}
    B -- Yes --> C["Compute Cull (Occluders Only) -> Depth-Only Indirect Prepass -> CadHiZBuild.wgsl"]
    B -- No --> D["Compute Cull (CadCullCompute.wgsl): Frustum + Section Bounds + Hi-Z Occlusion"]
    C --> D
    D --> E["Opaque PBR Surface Pass (CadPbrSurface.wgsl via DrawIndexedIndirect)"]
    E --> F{"Any Plane with StencilCap?"}
    F -- Yes --> G["Stencil-Parity Front/Back Pass -> Fullscreen Analytic Section Cap Pass"]
    F -- No --> H{"Transparent / OIT Instances?"}
    G --> H
    H -- WBOIT --> I["Dual-MRT Accumulation (Rgba16float + R16float) -> Fullscreen Resolve (CadOitComposite.wgsl)"]
    H -- None --> J["GPU Wireframe (CadWireframe.wgsl) & Feature Edges (CadEdgeHighlight.wgsl)"]
    I --> J
    J --> K["Post-Frame Hi-Z Pyramid Update (CadHiZBuild.wgsl) + Optional GPU Cull Stats Readback"]
```

### Canonical WGSL Shader Suite (`src/ProGPU.Scene/Shaders/`)

All six shaders are embedded as single-source-of-truth modules across `.NET` and Rust and validated by Naga:

| Shader | Entry Points | Role |
|---|---|---|
| `CadHiZBuild.wgsl` | `cs_hiz_copy_depth`, `cs_hiz_copy_depth_msaa`, `cs_hiz_downsample` | Builds a conservative max-depth `R32Float` hierarchical Z-buffer pyramid from 1x or 4x MSAA depth buffers. |
| `CadCullCompute.wgsl` | `cs_reset_indirect`, `cs_cull_instances` | Resets per-batch indirect draw arguments, performs 6-plane frustum, analytic section-plane half-space, and Hi-Z occlusion culling, and atomically compacts visible instance IDs + GPU telemetry counters. |
| `CadPbrSurface.wgsl` | `vs_cad_main`, `fs_cad_opaque`, `fs_cad_oit_accum`, `fs_cad_section_stencil`, `vs_cad_section_cap`, `fs_cad_section_cap` | Evaluates glTF 2.0 Metallic-Roughness + Clearcoat + IOR + studio IBL + ACES tonemapping, analytic clipping planes (discard, anti-aliased rim contours, back-face hatch, stencil caps), WBOIT accumulation, and all CAD/CAM/scientific diagnostic modes. |
| `CadOitComposite.wgsl` | `vs_oit_fullscreen`, `fs_oit_composite`, `fs_oit_composite_msaa` | Resolves McGuire & Bavoil (2013) weighted blended OIT over both 1x and 4x MSAA attachments (`textureLoad` multi-sample resolve without requiring non-portable `Rgba16float` hardware MSAA resolve). |
| `CadWireframe.wgsl` | `vs_cad_wireframe`, `fs_cad_wireframe` | Storage-pulled indexed triangle wireframe with screen-space anti-aliased barycentric strokes and analytic clipping. |
| `CadEdgeHighlight.wgsl` | `vs_cad_edge`, `vs_cad_edge_highlight`, `fs_cad_edge_visible`, `fs_cad_edge_occluded`, `fs_cad_edge_highlight` | GPU-expanded instanced CAD feature edges (boundary, sharp crease, silhouette, B-Rep sub-part seam, non-manifold) with exact 3D analytic segment clipping against all 8 section planes, occluded stipple dashes, and selection/hover halos. |

---

## 2. Synchronized Cross-Stack GPU Memory Layouts

All storage and uniform layouts are byte-identical across WGSL, C# (`[StructLayout(LayoutKind.Explicit)]`), Rust (`#[repr(C)]` `bytemuck::Pod` with compile-time `const assert!`), and C++ (`static_assert(sizeof(...))` in `progpu_native_cad_3d.h`):

| GPU Struct | Size (bytes) | Alignment Notes |
|---|---:|---|
| `CadVertex` / `GpuCadVertex` | `80` | `PositionScalar` (16), `NormalSubPart` (16), `Tangent` (16), `Uv01` (16), `Color` (16) |
| `CadClippingPlane` / `GpuCadClippingPlane` | `48` | `PlaneEquation` (16), `CapColor` (16), `HatchParams` (16) |
| `CadViewportUniforms` / `GpuCadViewportUniforms` | `1024` | Matrices, camera, Hi-Z params, visualization/wireframe/edge styles, 6 frustum planes, 8 clipping planes |
| `CadPbrMaterial` / `GpuCadPbrMaterial` | `192` | PBR factors, Clearcoat, IOR, EmissiveStrength, texture array layer indices, `KHR_texture_transform` |
| `CadLight` / `GpuCadLight` | `80` | Ambient / Directional / Point / Spot with physical inverse-square or custom attenuation |
| `CadMeshBatch` / `GpuCadMeshBatch` | `64` | Local bounds, mega-buffer offsets, compacted opaque/transparent/edge slot bases |
| `CadInstance` / `GpuCadInstance` | `224` | Model matrix, normal matrix, Arvo world AABB, scalar min/max, tint, highlight, flags, 8-bit clip mask |
| `CadFeatureEdge` / `GpuCadFeatureEdge` | `80` | Endpoints, two adjacent face normals, topological classification, sub-part ID |
| `CadBatchDrawInfo` (dynamic uniform) | `256` | `firstInstance = 0` WebGPU Core portability without optional `INDIRECT_FIRST_INSTANCE` |
| `CadCullStats` / `GpuCadCullStats` | `32` | Total, frustum-culled, occlusion-culled, section-culled, hidden-culled, visible opaque/transparent/edge counts |

---

## 3. Core Capabilities

### 3.1 GPU Indirect & Bindless Instancing
- Unique meshes pack into shared **mega vertex, index, and feature-edge buffers**.
- Materials pack into a single storage table referencing a persistent **`texture_2d_array<f32>`** bindless texture pool (`CadTextureArrayPool`, 256×256×64 layers; layer 0 = neutral white, layer 1 = flat tangent normal), eliminating per-material bind-group switches.
- High-density CAD assemblies use [`InstancedMeshVisual3D`](file:///home/antigravity/wieslawsoltes/ProGPU/src/ProGPU.WinUI/Controls/InstancedMeshVisual3D.cs) (`AddGrid`, `AddBoltCircle`) or automatic multi-node instancing from [`GltfReader`](file:///home/antigravity/wieslawsoltes/ProGPU/src/ProGPU.WinUI/Controls/GltfReader.cs).
- Every draw executes via `DrawIndexedIndirect` / `DrawIndirect` with `firstInstance = 0` and 256-byte dynamic uniform batch offsets for universal WebGPU Core portability (Vulkan, Metal, D3D12, WebGPU browsers, lavapipe).

### 3.2 glTF 2.0 PBR Materials & Zero-Dependency Loader
- [`PbrMaterial3D`](file:///home/antigravity/wieslawsoltes/ProGPU/src/ProGPU.WinUI/Controls/PbrMaterial3D.cs) supports Metallic-Roughness, tangent-space normal mapping (MikkTSpace + cotangent screen-space fallback), ambient occlusion, emissive color + `KHR_materials_emissive_strength`, `KHR_materials_clearcoat`, `KHR_materials_ior`, `KHR_materials_unlit`, `KHR_texture_transform`, dual UV sets (`TEXCOORD_0` / `TEXCOORD_1`), `Opaque`/`Mask`/`Blend` alpha modes, and `DoubleSided`.
- Analytical split-sum studio IBL + GGX Smith-Schlick specular + ACES filmic tone mapping.
- [`GltfReader`](file:///home/antigravity/wieslawsoltes/ProGPU/src/ProGPU.WinUI/Controls/GltfReader.cs) (C#) and `progpu::cad3d::gltf::load_gltf_bytes` (Rust) parse both `.gltf` (JSON + base64/external URI) and binary `.glb` containers with automatic multi-node GPU instancing.

### 3.3 GPU Compute Frustum, Section-Bounds & Hi-Z Occlusion Culling
- `CadCullCompute.wgsl` tests every instance's exact Arvo world-space AABB against:
  1. All 6 normalized WebGPU `[0, 1]` camera frustum planes.
  2. All enabled analytic section planes masked by the instance's 8-bit `ClipPlaneMask` (skipping `ClipExempt` parts).
  3. The conservative max-depth `R32Float` Hi-Z pyramid projected over the instance's screen-space AABB footprint (`minZ > hizMaxDepth + bias`).
- Supports both **temporal Hi-Z** (zero-cost reuse of previous frame's depth pyramid) and **single-frame occluder depth prepass** (`CadCullingMode.SingleFrameDepthPrepass`) for deterministic first-frame occlusion culling.
- Optional synchronous GPU readback exposes exact hardware counters via `Viewport3D.LastCadFrameMetrics.CullingStatistics` and `CadRenderOutput.cull_stats`.

### 3.4 Analytic Clipping / Section Planes & Stencil Solid Capping
- Up to 8 simultaneous world-space section planes (`Viewport3D.AddSectionPlane`, `Viewport3D.SetSectionBox`).
- Per-instance 8-bit `ClipPlaneMask` and `CadInstanceFlags.ClipExempt` allow slicing housings while keeping internal shafts/fasteners intact.
- Screen-space anti-aliased **section rim contour highlighting** along cut boundaries, **procedural cross-hatched back-face interior shading**, and **stencil-parity solid section capping** (`CadSectionPlaneFlags.StencilCap`) that fills closed manifold cuts with cross-hatched solid caps.

### 3.5 Weighted Blended Order-Independent Transparency (WBOIT)
- Implements McGuire & Bavoil (2013) dual-MRT WBOIT (`Rgba16float` additive accumulation + `R16float` multiplicative revealage) with configurable depth weighting (`OitDepthWeightScale`), resolving transparently over opaque geometry in a single fullscreen composite pass with both 1x and 4x MSAA support—zero CPU per-triangle depth sorting required.

### 3.6 GPU Wireframe, CAD Feature Edges & Scientific Diagnostics
- **Barycentric Wireframe** (`CadWireframe.wgsl`): storage-pulled anti-aliased wireframe with configurable width, opacity, clip-space depth bias, and highlight width scaling.
- **CAD Feature Edges** (`CadEdgeHighlight.wgsl`): quantized split-normal-aware edge extraction classifies `Boundary`, `Manifold`, `SubPartSeam`, and `NonManifold` edges; the GPU evaluates dynamic dihedral crease angle, view-dependent silhouette detection, analytic 3D segment clipping against active section planes, occluded dashed hidden-line rendering, and X-ray or depth-tested selection/hover highlight halos.
- **CAD / CAM / Scientific Surface Modes**:
  - `ZebraStripes` — view-reflected continuity stripes for Class-A NURBS inspection
  - `ScalarColormap` — Viridis, Plasma, Turbo, Coolwarm, Grayscale palettes with GPU anti-aliased isolines
  - `CurvatureAnalysis` — screen-space mean surface curvature (`dpdx`/`dpdy` normal variation)
  - `DraftAngleAnalysis` — CAM / injection-mold draft angle & undercut zone diagnostics
  - `GoochTechnical`, `MatcapClay`, `CadShaded`, `NormalsDiagnostic`, `FlatUnlit`, `HiddenLine`

---

## 4. Quick-Start Usage

### C# / WinUI (`Viewport3D`)

```csharp
var viewport = new Viewport3D
{
    PipelineMode = Viewport3DPipelineMode.EngineeringCad,
    VisualizationMode = CadVisualizationMode.PbrRealistic,
    CullingMode = CadCullingMode.All | CadCullingMode.SingleFrameDepthPrepass,
    TransparencyMode = CadTransparencyMode.WeightedBlendedOit,
    WireframeStyle = CadWireframeStyle.CadDefault,
    EdgeHighlightStyle = CadEdgeHighlightStyle.EngineeringDefault,
    EnableCullingReadback = true,
};

var bolts = new InstancedMeshVisual3D
{
    Geometry = boltMesh,
    DefaultMaterial = PbrMaterial3D.CreateAnodizedTitanium(),
};
bolts.AddBoltCircle(count: 24, radius: 3.0f);
viewport.Children.Add(bolts);

viewport.AddSectionPlane(
    pointOnPlane: Vector3.Zero,
    keptSideNormal: Vector3.UnitY,
    flags: CadSectionPlaneFlags.Default | CadSectionPlaneFlags.StencilCap);
```

### Rust (`progpu::cad3d`)

```rust
use progpu::cad3d::{
    CadCullingMode, CadInstanceData, CadPbrMaterial, CadViewport3DEngine,
    CadViewportScene, create_box_mesh, mat4_identity,
};

let mut engine = CadViewport3DEngine::new(device, queue)?;
let mut scene = CadViewportScene::default();
scene.meshes.push(create_box_mesh(1.5, 1.5, 1.5));
scene.materials.push(CadPbrMaterial {
    base_color_factor: [0.85, 0.87, 0.90, 1.0],
    metallic_factor: 0.92,
    roughness_factor: 0.24,
    ..Default::default()
});
scene.instances.push(CadInstanceData::new(0, 0, mat4_identity()));
scene.culling_mode = CadCullingMode::ALL;

let frame = engine.render(&scene)?;
assert_eq!(frame.cull_stats.visible_opaque, 1);
```
