import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase8GeometryRayTracing : List LawEntry := [
  { theoremName := "ProGpuLean.Vector.PathBuilder.path_builder_copy_points_and_verb_mask_bounds"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/path_builder/queries.rs"
    sourceLines := "L66-L96"
    summary     := "PathBuilder copy_points clamps count <= min(max, dst, src) and verb mask bitflags {1,2,4,8} stay strictly < 16." },
  { theoremName := "ProGpuLean.Vector.LinearCoverage.cubic_bezier_deriv_coeffs_exact_endpoints"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/linear_coverage/bounds.rs"
    sourceLines := "L72-L96"
    summary     := "Cubic Bezier derivative polynomial q*t^2 + l*t + k evaluates exactly to 3*(b-a) at t=0 and 3*(d-c) at t=1." },
  { theoremName := "ProGpuLean.Vector.StrokePaint.bezier_ribbon_tessellation_indices_lt_50"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/stroke_paint/vertices.rs"
    sourceLines := "L150-L156"
    summary     := "24-quad Bezier stroke ribbon tessellation emits 144 indices strictly < 50 (zero out-of-bounds vertex accesses)." },
  { theoremName := "ProGpuLean.Vector.Measure.de_casteljau_midpoint_equals_bernstein"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/measure/curve.rs"
    sourceLines := "L9-L26"
    summary     := "De Casteljau quadratic/cubic subdivision at t=1/2 preserves endpoints, C0 join, and exact Bernstein weights (1,2,1) and (1,3,3,1)." },
  { theoremName := "ProGpuLean.Vector.PackedPath.packed_path_reduced_cubic_deriv_identity"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/packed_path/bounds.rs"
    sourceLines := "L58-L68"
    summary     := "PackedPath reduced cubic derivative coefficients (a,b,c) satisfy a+b+c = v3 - v2 exactly at t=1." },
  { theoremName := "ProGpuLean.Vector.PathEffect.lattice_padded_range_encloses_and_span_exact"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/path_effect/lattice.rs"
    sourceLines := "L89-L102"
    summary     := "Lattice index padding [floor - pad, ceil + pad] encloses [floor, ceil] with exact span (ceil - floor) + 2*pad." },
  { theoremName := "ProGpuLean.Vector.Region.region_scanline_simd4_step_bounds_and_progress"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/region/scan.rs"
    sourceLines := "L97-L152"
    summary     := "Region scanline SIMD4 step count = min(right - x, 4) satisfies 1 <= count <= 4, stays <= right, and strictly shrinks remaining width." },
  { theoremName := "ProGpuLean.Vector.VertexMesh.coons_patch_grid_indices_in_bounds_and_u16_safe"
    subsystem   := "Rust Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/vertex_mesh/patch.rs"
    sourceLines := "L65-L148"
    summary     := "Coons patch tessellation (nx, ny <= 200) guarantees every triangle vertex index < (nx+1)*(ny+1) and fits in u16 (< 65536)." },
  { theoremName := "ProGpuLean.NativeGeometry.Root.segment_flags_xor1_involution_preserves_round_bit"
    subsystem   := "Native Geometry"
    sourceFile  := "src/ProGPU.Rust/src/native_geometry/builder.rs"
    sourceLines := "L108-L160"
    summary     := "Segment flags inversion (flags ^^^ 1) on valid 2-bit flags (<4) stays <4, is an involution, and preserves force-round bit 1." },
  { theoremName := "ProGpuLean.NativeGeometry.Measure.generic_cubic_split_preserves_endpoints_and_join"
    subsystem   := "Native Geometry"
    sourceFile  := "src/ProGPU.Rust/src/native_geometry/measure/curve.rs"
    sourceLines := "L284-L307"
    summary     := "Generic de Casteljau cubic split preserves start/end anchors and C0 midpoint join for any lerp operator." },
  { theoremName := "ProGpuLean.NativeGeometry.SemanticStroke.dash_even_expansion_strictly_alternates_parity"
    subsystem   := "Native Geometry"
    sourceFile  := "src/ProGPU.Rust/src/native_geometry/semantic_stroke/curve_dash.rs"
    sourceLines := "L30-L98"
    summary     := "Doubling odd-length dash arrays produces positive even count, so modular step (i+1)%count strictly flips dash visibility parity." },
  { theoremName := "ProGpuLean.Mesh3D.Gpu.mesh3d_gpu_cost_align4_and_blur_cap_u32_safe"
    subsystem   := "Mesh3D"
    sourceFile  := "src/ProGPU.Rust/src/mesh3d/gpu/cost.rs"
    sourceLines := "L53-L167"
    summary     := "Mesh3D base render target cost is 4B-aligned and blur ping-pong admission <= 256MiB guarantees 2*one <= 512MiB < 2^32." },
  { theoremName := "ProGpuLean.Canvas.Prepare.canvas_picture_preflight_depth256_and_cmd_cap"
    subsystem   := "Canvas"
    sourceFile  := "src/ProGPU.Rust/src/canvas/prepare/gpu.rs"
    sourceLines := "L35-L49"
    summary     := "CanvasPicture GPU preflight strictly caps recursion depth < 256 and total command count <= 1048576." },
  { theoremName := "ProGpuLean.Paint.Root.paint_mask_clip_lut_bounds_and_monotone"
    subsystem   := "Paint"
    sourceFile  := "src/ProGPU.Rust/src/paint/mask_filter.rs"
    sourceLines := "L53-L76"
    summary     := "PaintMaskFilter clip LUT maps values into [0,255], saturates to 255 at >= max, and is monotone non-decreasing." },
  { theoremName := "ProGpuLean.Path.Raster.path_raster_plan_256_align_and_leaf_disjoint"
    subsystem   := "Path Raster"
    sourceFile  := "src/ProGPU.Rust/src/path/raster/program.rs"
    sourceLines := "L88-L135"
    summary     := "Path raster Plan::append 256B alignment satisfies source % 256 = 0, exact 4B word division, and disjoint leaf word slices." },
  { theoremName := "ProGpuLean.HitQuery.Root.hit_query_gpu_buffers_pos_and_4b_aligned"
    subsystem   := "Hit Query"
    sourceFile  := "src/ProGPU.Rust/src/hit_query/gpu.rs"
    sourceLines := "L146-L160"
    summary     := "GPU hit-query buffer sizes (params=40, nodes*32, indices*4, prims*128, segs*48, counts=32, results=8224) are strictly positive and 4B-aligned." },
  { theoremName := "ProGpuLean.ManagedVector.Properties.vector_assembly_internals_visible_to_3_friends"
    subsystem   := "Managed Vector"
    sourceFile  := "src/ProGPU.Vector/Properties/AssemblyInfo.cs"
    sourceLines := "L3-L23"
    summary     := "ProGPU.Vector InternalsVisibleTo whitelist grants access exclusively to 3 pairwise-distinct strong-named friend assemblies." }
]

end ProGpuLean.Registry
