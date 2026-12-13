import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase8SceneCompositor : List LawEntry := [
  { theoremName := "ProGpuLean.NativeScene.EngineResources.shelf_atlas_place_bounds_and_border"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine_resources/glyph/atlas.rs"
    sourceLines := "L28-L59"
    summary     := "Glyph atlas shelf placement preserves >=2px border, fits within grown size <=4096, and advances row height monotonically." },
  { theoremName := "ProGpuLean.NativeScene.EngineGpu.mask_slot_page_bijection_and_256_alignment"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine_gpu/mask/slots.rs"
    sourceLines := "L5-L65"
    summary     := "Paged mask uniform slot index (STRIDE=256, SLOTS_PER_PAGE=256) yields exact page/local bijection, 256B alignment, and 96B uniform containment inside 65536B page." },
  { theoremName := "ProGpuLean.NativeScene.Direct.direct_image_strided_upload_bytes_bounded"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/direct/image/packet.rs"
    sourceLines := "L125-L160"
    summary     := "Direct image upload byte span row_bytes*(height-1)+width*4 is bounded tightly between dense width*height*4 and full row_bytes*height." },
  { theoremName := "ProGpuLean.NativeScene.Semantic.semantic_coverage_mask_admission_bounds"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/semantic/layer_mask.rs"
    sourceLines := "L67-L86"
    summary     := "Admitted semantic layer coverage masks have 16B-aligned 80B header, dimensions in [1,16384], and strided size between w*h and row_bytes*h." },
  { theoremName := "ProGpuLean.NativeScene.Direct2D.d2d_lock_storage_format_partition_and_gen_mono"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/direct2d/bitmap/lock_storage.rs"
    sourceLines := "L30-L130"
    summary     := "Direct2D bitmap lock storage classifies all 5 pixel formats exhaustively and strictly increases generation on memory copy while invalidating capture." },
  { theoremName := "ProGpuLean.NativeScene.Wire.wire_layer_metrics_200b_zero_padding_alignment"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/wire/layer_metrics.rs"
    sourceLines := "L4-L18"
    summary     := "Wire LayerMetrics packs 30 u32 + 10 u64 fields into 200 bytes (8B-aligned) with every u64 field naturally 8-byte aligned." },
  { theoremName := "ProGpuLean.NativeScene.Identity.append_only_suffix_preorder_and_bound"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/identity/suffix.rs"
    sourceLines := "L6-L70"
    summary     := "Scene append_only_suffix eligibility forms a reflexive transitive preorder and returns suffix start index <= next.command_count." },
  { theoremName := "ProGpuLean.NativeScene.EngineMaterials.brush_and_stop_capacity_24bit_guard"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine_materials/brush.rs"
    sourceLines := "L41-L155"
    summary     := "Sentinel-0 brush/stop tables enforce 24-bit brush index (< 2^24) and overflow-free gradient stop cap <= 65536." },
  { theoremName := "ProGpuLean.NativeScene.LayerEffects.layer_effect_program_bindings_and_uniform_align16"
    subsystem   := "Native Scene"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/layer_effects/gpu/program.rs"
    sourceLines := "L29-L152"
    summary     := "Layer effect GPU programs bind 3+imageCount contiguous slots and upload 16B-aligned uniform_size+16 >= 32 bytes." },
  { theoremName := "ProGpuLean.NativeSceneBuilder.scene_builder_geometric_growth_safe"
    subsystem   := "Native C++ Scene"
    sourceFile  := "src/ProGPU.Native/src/Scene/Builder/progpu_native_scene_builder_capacity.hpp"
    sourceLines := "L11-L23"
    summary     := "Native C++ scene builder geometric capacity growth is overflow-free, satisfies required <= target <= maximum, and doubles when current <= maximum/2." },
  { theoremName := "ProGpuLean.Scene.Extensions.pooled_removal_buffer_doubling_fits_next"
    subsystem   := "Managed Scene"
    sourceFile  := "src/ProGPU.Scene/Extensions/PooledRemovalBuffer.cs"
    sourceLines := "L9-L36"
    summary     := "PooledRemovalBuffer rents at least 1 slot and doubling capacity on full buffer strictly accommodates count+1 items." },
  { theoremName := "ProGpuLean.Scene.Properties.scene_assembly_internals_visible_to_whitelist"
    subsystem   := "Managed Scene"
    sourceFile  := "src/ProGPU.Scene/Properties/AssemblyInfo.cs"
    sourceLines := "L3-L33"
    summary     := "ProGPU.Scene InternalsVisibleTo whitelist grants access exclusively to 4 pairwise-distinct strong-named friend assemblies." },
  { theoremName := "ProGpuLean.Composition.Visual.property_set_kind_injective_and_lookup_tri_state"
    subsystem   := "Composition"
    sourceFile  := "src/ProGPU.Rust/src/composition/visual/property_set.rs"
    sourceLines := "L7-L103"
    summary     := "CompositionPropertyValue maps all 9 payload kinds without cross-kind coercion; lookup returns Succeeded iff stored kind matches requested kind." },
  { theoremName := "ProGpuLean.Composition.CachedPicture.cached_picture_acquire_cycle_and_depth256_guard"
    subsystem   := "Composition"
    sourceFile  := "src/ProGPU.Rust/src/composition/cached_picture/lookup.rs"
    sourceLines := "L100-L149"
    summary     := "CachedPicture acquire fails closed when closed and rejects duplicate keys or depth >= 256, preserving acyclicity and creating.len <= 256." },
  { theoremName := "ProGpuLean.Scene.CachedPicture.scene_dependency_visitor_bounded_termination"
    subsystem   := "Rust Scene"
    sourceFile  := "src/ProGPU.Rust/src/scene/cached_picture/dependencies.rs"
    sourceLines := "L8-L44"
    summary     := "Scene cached-picture dependency visitor strictly bounds recursion depth < 256 and decrements remaining visit budget <= 16384." },
  { theoremName := "ProGpuLean.Scene.Text.late_camera_force_use_mvp_idempotent_and_preserves_bucket"
    subsystem   := "Rust Scene"
    sourceFile  := "src/ProGPU.Rust/src/scene/text/late_camera.rs"
    sourceLines := "L36-L51"
    summary     := "Late-camera force_use_mvp rewrites base flag in {-2,-1,0,1,2,3} into {-2,1,3}, preserves bucket/color bits, and is strictly idempotent." }
]

end ProGpuLean.Registry
