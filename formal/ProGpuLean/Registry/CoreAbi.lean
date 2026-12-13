import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsCoreAbi : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.linearizeTid_lt"
    subsystem   := "Shaders"
    sourceFile  := "eng/wgpu-hlsl/README.md"
    sourceLines := "L1-L35"
    summary     := "3D workgroup thread linearization tid = x + W*(y + H*z) always lies in [0, W*H*D)." },
  { theoremName := "ProGpuLean.Shaders.delinearize_linearize"
    subsystem   := "Shaders"
    sourceFile  := "eng/wgpu-hlsl/README.md"
    sourceLines := "L1-L35"
    summary     := "Workgroup thread linearization is a bijection between 3D local invocation IDs and [0, W*H*D)." },
  { theoremName := "ProGpuLean.Shaders.hlsl_zero_init_exact_partition"
    subsystem   := "Shaders"
    sourceFile  := "eng/wgpu-hlsl/README.md"
    sourceLines := "L16-L35"
    summary     := "Distributed HLSL workgroup zero-initialization writes every array index by exactly one thread (race-free)." },
  { theoremName := "ProGpuLean.Vector.affine_mul_identity_left"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/geometry.rs"
    sourceLines := "L10-L80"
    summary     := "2D Affine identity is a left identity under composition." },
  { theoremName := "ProGpuLean.Vector.affine_mul_identity_right"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/geometry.rs"
    sourceLines := "L10-L80"
    summary     := "2D Affine identity is a right identity under composition." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_count"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Catalogs/ShaderCatalog.lean"
    sourceLines := "L1-L265"
    summary     := "100% ProGPU shader catalog enumerates all 136 shaders (134 shader files + 2 inline generators)." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_unique_paths"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Catalogs/ShaderCatalog.lean"
    sourceLines := "L1-L265"
    summary     := "All 136 entries in the ProGPU shader catalog have strictly unique paths." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_wgpu_limits"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Catalogs/ShaderCatalog.lean"
    sourceLines := "L1-L265"
    summary     := "All 136 ProGPU shaders satisfy WebGPU bind-group (< 4), workgroup (<= 256), and non-empty law invariants." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_family_partition"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Catalogs/ShaderCatalog.lean"
    sourceLines := "L1-L265"
    summary     := "All 136 ProGPU shaders partition cleanly across 6 proof families (13 + 21 + 27 + 14 + 29 + 32 = 136)." },
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_count"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Catalogs/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "100% ProGPU text-stack catalog enumerates all 58 implementation units across all 14 implementations (706 files)." },
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_unique_paths"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Catalogs/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "All 58 ProGPU text-stack catalog entries have strictly unique paths (O(N) sorted proof)." },
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_all_valid"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Catalogs/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "Every ProGPU text-stack unit has non-empty path, positive live file count, and audited primary law." },
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_covers_all_implementations"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Catalogs/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "Every one of ProGPU's 14 text implementations is covered by the machine-checked text-stack catalog." },
  { theoremName := "ProGpuLean.Scene.effect_ping_pong_hazard_free"
    subsystem   := "Scene/Effects"
    sourceFile  := "src/ProGPU.Rust/src/effects.rs"
    sourceLines := "L1-L120"
    summary     := "3-slot blur/drop-shadow ping-pong planner is universally free of read/write texture aliasing." },
  { theoremName := "ProGpuLean.Geometry.hit_page_layout_non_overlapping"
    subsystem   := "Geometry/HitTest"
    sourceFile  := "src/ProGPU.Rust/src/hit_query.rs"
    sourceLines := "L1-L120"
    summary     := "Hit-testing GPU auxiliary page sections are 16-byte aligned and pairwise non-overlapping." },
  { theoremName := "ProGpuLean.Geometry.canvas_save_restore_roundtrip"
    subsystem   := "Geometry/Canvas"
    sourceFile  := "src/ProGPU.Rust/src/canvas.rs"
    sourceLines := "L1-L90"
    summary     := "Canvas save/restore roundtrips depth and never underflows save_count below 1." },
  { theoremName := "ProGpuLean.Geometry.canvas_restore_to_count_never_underflows"
    subsystem   := "Geometry/Canvas"
    sourceFile  := "src/ProGPU.Rust/src/canvas.rs"
    sourceLines := "L1-L90"
    summary     := "Canvas restore_to_count clamps target >= 1 and never increases stack depth." },
  { theoremName := "ProGpuLean.Imaging.picture_archive_command_count_bounded"
    subsystem   := "Imaging/Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive.rs"
    sourceLines := "L1-L120"
    summary     := "PictureArchive v10 pre-allocation guard count * 136 <= remaining blocks OOM command bombs." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_count"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "100.0% ProGPU codebase catalog enumerates all 102 units (3,853 live source files) across all 10 domains." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_unique_paths"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "All 102 ProGPU codebase catalog entries have strictly unique paths (O(N) chunked sorted proof)." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_all_valid"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "Every ProGPU codebase unit has non-empty path, positive live file count, and kernel-audited primary law." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_covers_all_domains"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "Every one of ProGPU's 10 architectural domains is covered by the machine-checked codebase catalog." },
  { theoremName := "ProGpuLean.Runtime.npm_wasm_magic_and_flat_name_valid"
    subsystem   := "Packaging/Npm"
    sourceFile  := "eng/progpu-pack-npm.mjs"
    sourceLines := "L44-L95"
    summary     := "npm runtime pack validates WebAssembly v1 magic header and flat archive path without directory traversal." },
  { theoremName := "ProGpuLean.Runtime.nuget_runtime_closures_distinct_and_complete"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "eng/progpu-package-list.sh"
    sourceLines := "L128-L190"
    summary     := "Avalonia (11) and Drawing (14) NuGet runtime package closures have distinct entries containing Native.Sdk and BinaryCompatibility." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_include_conv_kernel_indices_in_bounds"
    subsystem   := "Native/ABI"
    sourceFile  := "src/ProGPU.Native/include/progpu_native_layer_effects.h"
    sourceLines := "L22-L72"
    summary     := "5x5 layer-effect convolution kernel bounds cols*rows <= 25 with center and 180-deg indices in bounds." }
]

end ProGpuLean.Registry
