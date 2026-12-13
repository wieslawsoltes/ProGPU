import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsGeometryRayTracingPart2 : List LawEntry := [
  { theoremName := "ProGpuLean.Geometry.hit_bvh_forward_child_acyclic"
    subsystem   := "Geometry/HitTest"
    sourceFile  := "src/ProGPU.Native/src/HitTesting/progpu_native_hit_testing_validation.hpp"
    sourceLines := "L1-L90"
    summary     := "Strict forward-index BVH child ordering prevents parent/child cycles." },
  { theoremName := "ProGpuLean.Geometry.rt_bvh_stack_accommodates_max_depth"
    subsystem   := "Geometry/RayTracing"
    sourceFile  := "src/ProGPU.Rust/src/ray_tracing/bvh.rs"
    sourceLines := "L1-L90"
    summary     := "Ray-tracing BVH traversal stack (32) strictly accommodates MAX_DEPTH (28) + 2." },
  { theoremName := "ProGpuLean.Geometry.rt_bvh_negative_tiny_dir_preserves_positive_hit_slab"
    subsystem   := "Geometry/RayTracing"
    sourceFile  := "src/ProGPU.Rust/src/ray_tracing/bvh.rs"
    sourceLines := "L850-L875"
    summary     := "Sign-preserving inverse ray direction keeps hit slab positive for tiny negative components (matches WGSL)." },
  { theoremName := "ProGpuLean.Geometry.rt_barycentric_valid"
    subsystem   := "Geometry/RayTracing"
    sourceFile  := "src/ProGPU.Rust/src/ray_tracing/bvh.rs"
    sourceLines := "L875-L920"
    summary     := "Möller-Trumbore barycentric constraints 0 <= u, v and u + v <= 1 ensure w = 1 - u - v in [0, 1]." },
  { theoremName := "ProGpuLean.Geometry.mesh3d_perspective_depth_endpoints"
    subsystem   := "Geometry/Mesh3D"
    sourceFile  := "src/ProGPU.Rust/src/mesh3d/camera.rs"
    sourceLines := "L1-L90"
    summary     := "Mesh3D right-handed perspective depth maps near -> 0 and far -> 1 with strictly positive denominators." },
  { theoremName := "ProGpuLean.Geometry.mesh3d_perspective_depth_strict_mono"
    subsystem   := "Geometry/Mesh3D"
    sourceFile  := "src/ProGPU.Rust/src/mesh3d/camera.rs"
    sourceLines := "L1-L90"
    summary     := "Mesh3D perspective NDC depth is strictly monotonically increasing on [near, far]." },
  { theoremName := "ProGpuLean.Geometry.wavefront_tile_grid_covers"
    subsystem   := "Geometry/Compute"
    sourceFile  := "src/ProGPU.Compute/WavefrontVectorEngine.cs"
    sourceLines := "L305-L320"
    summary     := "WavefrontVectorEngine 16x16 tile grid always covers [0, extent) with < 16 pixels slack." },
  { theoremName := "ProGpuLean.Geometry.wavefront_dispatch_covers"
    subsystem   := "Geometry/Compute"
    sourceFile  := "src/ProGPU.Compute/WavefrontVectorEngine.cs"
    sourceLines := "L305-L330"
    summary     := "Compute dispatch ceiling division covers every item for any positive workgroup size." },
  { theoremName := "ProGpuLean.Geometry.vector_fill_rule_encoding_involution"
    subsystem   := "Geometry/Vector"
    sourceFile  := "src/ProGPU.Vector/PathAtlas.cs"
    sourceLines := "L69-L86"
    summary     := "GpuPathFillRuleEncoding bit inversion (EvenOdd <-> Nonzero) is an exact involution." },
  { theoremName := "ProGpuLean.Geometry.canvas_axis_clip_rejects_perspective"
    subsystem   := "Geometry/Canvas"
    sourceFile  := "src/ProGPU.Rust/src/canvas/clip.rs"
    sourceLines := "L175-L185"
    summary     := "Canvas axis-aligned clip classification rejects every projective matrix with perspective terms." },
  { theoremName := "ProGpuLean.Geometry.d2d_scope_rejects_mismatch"
    subsystem   := "Geometry/Direct2D"
    sourceFile  := "src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_render_target.cpp"
    sourceLines := "L1-L90"
    summary     := "Direct2D typed scope stack strictly rejects mismatched PopClip vs PopLayer calls." },
  { theoremName := "ProGpuLean.Geometry.dxf_sab_checked_advance_in_bounds"
    subsystem   := "Geometry/DXF"
    sourceFile  := "src/ProGPU.Dxf/AcisSabParser.cs"
    sourceLines := "L150-L170"
    summary     := "Checked ACIS SAB long-string offset advance prevents int32 wraparound and stays <= total." },
  { theoremName := "ProGpuLean.DirectManaged.direct2d_recorder_target_positive_area"
    subsystem   := "Direct2D"
    sourceFile  := "src/ProGPU.Direct2D/ProGpuDirect2DSceneRecorder.cs"
    sourceLines := "L12-L18"
    summary     := "ProGpuDirect2DSceneRecorder validates strictly positive pixel dimensions and positive DPI." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_geometry_dash_effective_count_even"
    subsystem   := "Native/Geometry"
    sourceFile  := "src/ProGPU.Native/src/Geometry/progpu_native_curve_dash.hpp"
    sourceLines := "L190-L198"
    summary     := "Curve dash pattern doubling yields even effective_count >= 2 preserving dash/gap parity." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_hit_query_summary_slot_always_in_bounds"
    subsystem   := "Rust/HitQuery"
    sourceFile  := "src/ProGPU.Rust/src/hit_query/gpu/readback.rs"
    sourceLines := "L212-L222"
    summary     := "Hit-query readback reserves >= 1 summary slot with exact 32-byte record alignment." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_native_geometry_two_rect_grid_bounds"
    subsystem   := "Rust/NativeGeometry"
    sourceFile  := "src/ProGPU.Rust/src/native_geometry/query/compat/rectangle_boolean.rs"
    sourceLines := "L58-L81"
    summary     := "Two-rectangle Boolean grid has <= 9 cells and <= 36 boundary edges fitting fixed [GridEdge; 36]." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_paint_shoelace_edge_antisymmetric"
    subsystem   := "Rust/Paint"
    sourceFile  := "src/ProGPU.Rust/src/paint/fill_path/winding.rs"
    sourceLines := "L49-L62"
    summary     := "Shoelace 2D cross-product term is antisymmetric under edge reversal." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_paint_shoelace_triangle_translation_invariant"
    subsystem   := "Rust/Paint"
    sourceFile  := "src/ProGPU.Rust/src/paint/fill_path/winding.rs"
    sourceLines := "L49-L62"
    summary     := "Shoelace signed polygon area is strictly invariant under 2D translation." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_vector_round_rect_scaled_radii_non_overlap"
    subsystem   := "Rust/Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/round_rect.rs"
    sourceLines := "L190-L200"
    summary     := "Nine-patch corner radius proportional scaling guarantees scale*(l+r)<=W and scale*(t+b)<=H." }
]

end ProGpuLean.Registry
