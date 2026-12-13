import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsSceneCompositorPart2 : List LawEntry := [
  { theoremName := "ProGpuLean.Scene.scene_builder_push_layer_preserves_bounds"
    subsystem   := "Scene/Builder"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/builder/scopes.rs"
    sourceLines := "L1-L90"
    summary     := "Accepted materialized layer pushes preserve depth <= 64 and layer budget <= 256 MiB." },
  { theoremName := "ProGpuLean.Scene.scene_residency_budget_conserves"
    subsystem   := "Scene/Compositor"
    sourceFile  := "src/ProGPU.Rust/src/composition/cached_picture.rs"
    sourceLines := "L1-L80"
    summary     := "Residency budget reservation stays within limit and releases cleanly to prior usage." },
  { theoremName := "ProGpuLean.Scene.mil_packet_strict_progress"
    subsystem   := "Scene/MIL"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/mil/protocol.rs"
    sourceLines := "L1-L90"
    summary     := "Every valid MIL packet strictly advances stream offset by >= 8 bytes on 4-byte alignment." },
  { theoremName := "ProGpuLean.Scene.buffer_capacity_encloses_required"
    subsystem   := "Scene/Backend"
    sourceFile  := "src/ProGPU.Native/src/Backend/progpu_native_buffer_capacity.hpp"
    sourceLines := "L11-L30"
    summary     := "Checked GPU buffer capacity growth always satisfies required <= cap <= maximum." },
  { theoremName := "ProGpuLean.Scene.buffer_capacity_rejects_oversize"
    subsystem   := "Scene/Backend"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/range_upload.rs"
    sourceLines := "L255-L345"
    summary     := "Requests exceeding maximum buffer size are strictly rejected instead of under-allocating." },
  { theoremName := "ProGpuLean.Scene.scissor_intersect_comm"
    subsystem   := "Scene/Scissor"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/scissor.rs"
    sourceLines := "L1-L90"
    summary     := "Physical scissor intersection is commutative." },
  { theoremName := "ProGpuLean.Scene.scissor_intersect_contained_left"
    subsystem   := "Scene/Scissor"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/scissor.rs"
    sourceLines := "L1-L90"
    summary     := "Non-empty scissor intersection is strictly contained in its input rectangle." },
  { theoremName := "ProGpuLean.Scene.path_atlas_exact_f32_bound"
    subsystem   := "Scene/Atlas"
    sourceFile  := "src/ProGPU.Scene/PathAtlasPixelMapping.cs"
    sourceLines := "L1-L60"
    summary     := "PathAtlasPixelMapping integer limit 8388608 equals exact binary32 precision bound 2^23." },
  { theoremName := "ProGpuLean.Scene.avalonia_dirty_region_count_bounded"
    subsystem   := "Scene/Avalonia"
    sourceFile  := "src/ProGPU.Avalonia.Rendering/AvaloniaDirtyRegion.cs"
    sourceLines := "L1-L90"
    summary     := "AvaloniaDirtyRegion collapse keeps independent rectangle count strictly in [1, 64]." },
  { theoremName := "ProGpuLean.Geometry.path_bool_flag_pack_injective"
    subsystem   := "Geometry/PathBool"
    sourceFile  := "src/ProGPU.Native/src/Scene/progpu_native_path_boolean_validation.hpp"
    sourceLines := "L1-L90"
    summary     := "Path Boolean descriptor bit-packing (PROGRAM|SIGNED|WINDING|index) is injective for index <= 63." },
  { theoremName := "ProGpuLean.Shaders.wire_record_read_bounds_safe"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/wire.rs"
    sourceLines := "L119-L136"
    summary     := "PGS1 wire record deserialization WIRE_SIZE prefix check guarantees all field reads remain in bounds." },
  { theoremName := "ProGpuLean.Shaders.corner_radius_safe_clamp"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/compiler.rs"
    sourceLines := "L2950-L2968"
    summary     := "Guarded rounded-rectangle corner_radius clamp with max(0, min(hw, hh)) prevents panic on negative/NaN streams." },
  { theoremName := "ProGpuLean.Shaders.opaque_rect_patch_margin_sound"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/compiler.rs"
    sourceLines := "L2920-L2935"
    summary     := "PixelBounds 1/16 px margin strictly dominates the 1e-3 px opaque axis-rect alignment tolerance." },
  { theoremName := "ProGpuLean.Shaders.glyph_precull_exact_vs_256_witness"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/compiler.rs"
    sourceLines := "L4154-L4210"
    summary     := "Proves hardcoded 256px glyph pre-cull drops valid large atlas tiles while exact outline-bounds pre-cull is sound." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_iosurface_pitch_256_aligned"
    subsystem   := "Avalonia/Interop"
    sourceFile  := "src/ProGPU.Avalonia/GpuSharingInterop.cs"
    sourceLines := "L98-L103"
    summary     := "IOSurface bytesPerRow is 256-byte aligned and tightly encloses width*4." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_rendering_v11_contract_valid"
    subsystem   := "Avalonia/V11"
    sourceFile  := "src/ProGPU.Avalonia.Rendering.V11/ProGPU.Avalonia.Rendering.V11.csproj"
    sourceLines := "L3-L14"
    summary     := "ProGPU.Avalonia.Rendering.V11 targets net10.0, defines AVALONIA11, and is packable." },
  { theoremName := "ProGpuLean.DirectManaged.silknet_fb_growth_ge_req_and_no_overflow"
    subsystem   := "Avalonia/SilkNet"
    sourceFile  := "src/ProGPU.Avalonia.SilkNet/FramebufferStorage.cs"
    sourceLines := "L23-L45"
    summary     := "FramebufferStorage geometric growth always satisfies requestedBytes without overflowing int.MaxValue." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_silknet_v11_contract_valid"
    subsystem   := "Avalonia/V11"
    sourceFile  := "src/ProGPU.Avalonia.SilkNet.V11/ProGPU.Avalonia.SilkNet.V11.csproj"
    sourceLines := "L3-L14"
    summary     := "ProGPU.Avalonia.SilkNet.V11 targets net10.0, defines AVALONIA11, and is packable." },
  { theoremName := "ProGpuLean.DirectManaged.backend_native_tile_composite_valid_iff"
    subsystem   := "Backend/Native"
    sourceFile  := "src/ProGPU.Backend.Native/NativeSceneTileComposite.cs"
    sourceLines := "L27-L34"
    summary     := "NativeSceneTileComposite.IsValid enforces address modes <= 2, zero reserved fields, and positive extents." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_mil_cache_raster_axis_bounded"
    subsystem   := "Native/Mil"
    sourceFile  := "src/ProGPU.Native/src/Mil/progpu_native_cache_raster_frame.hpp"
    sourceLines := "L36-L54"
    summary     := "MIL cache raster axis guard prevents uint32 overflow and clamps pixels to [1, limit]." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_backdrop_extent_positive_and_subrect_in_unit"
    subsystem   := "Rust/Backdrop"
    sourceFile  := "src/ProGPU.Rust/src/backdrop/vertices.rs"
    sourceLines := "L41-L58"
    summary     := "Backdrop texture extent clamp max(1, v) prevents zero-division and keeps valid subrects in unit UV." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_effects_workgroup16_exact_cover"
    subsystem   := "Rust/Effects"
    sourceFile  := "src/ProGPU.Rust/src/effects/gpu.rs"
    sourceLines := "L194-L195"
    summary     := "16x16 compute dispatch ceiling division (size+15)/16 gives minimal complete pixel coverage." }
]

end ProGpuLean.Registry
