import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry.Catalogs
open ProGpuLean.Core.LawEntry

def laws : List LawEntry := [
  LawEntry.mk "ProGpuLean.Catalogs.CodebaseCatalog.progpu_codebase_catalog_all_valid" "Codebase/Catalog" "formal/ProGpuLean/Catalogs/CodebaseCatalog.lean" "L1-L260" "Every ProGPU codebase unit has non-empty path, positive live file count, and kernel-audited primary law.",
  LawEntry.mk "ProGpuLean.Catalogs.CodebaseCatalog.progpu_codebase_catalog_count" "Codebase/Catalog" "formal/ProGpuLean/Catalogs/CodebaseCatalog.lean" "L1-L295" "100.0% ProGPU codebase catalog enumerates all 109 units (4,026 live source files) across all 10 domains.",
  LawEntry.mk "ProGpuLean.Catalogs.CodebaseCatalog.progpu_codebase_catalog_covers_all_domains" "Codebase/Catalog" "formal/ProGpuLean/Catalogs/CodebaseCatalog.lean" "L1-L295" "Every one of ProGPU's 10 architectural domains is covered by the machine-checked codebase catalog.",
  LawEntry.mk "ProGpuLean.Catalogs.CodebaseCatalog.progpu_codebase_catalog_unique_paths" "Codebase/Catalog" "formal/ProGpuLean/Catalogs/CodebaseCatalog.lean" "L1-L295" "All 109 ProGPU codebase catalog entries have strictly unique paths (O(N) chunked sorted proof).",
  LawEntry.mk "ProGpuLean.Catalogs.ShaderCatalog.progpu_shader_catalog_count" "Shaders" "formal/ProGpuLean/Catalogs/ShaderCatalog.lean" "L1-L278" "100% ProGPU shader catalog enumerates all 151 shaders (149 shader files + 2 inline generators).",
  LawEntry.mk "ProGpuLean.Catalogs.ShaderCatalog.progpu_shader_catalog_family_partition" "Shaders" "formal/ProGpuLean/Catalogs/ShaderCatalog.lean" "L1-L278" "All 151 ProGPU shaders partition cleanly across 6 proof families (15 + 29 + 31 + 14 + 30 + 32 = 151).",
  LawEntry.mk "ProGpuLean.Catalogs.ShaderCatalog.progpu_shader_catalog_unique_paths" "Shaders" "formal/ProGpuLean/Catalogs/ShaderCatalog.lean" "L1-L278" "All 151 entries in the ProGPU shader catalog have strictly unique paths.",
  LawEntry.mk "ProGpuLean.Catalogs.ShaderCatalog.progpu_shader_catalog_wgpu_limits" "Shaders" "formal/ProGpuLean/Catalogs/ShaderCatalog.lean" "L1-L278" "All 151 ProGPU shaders satisfy WebGPU bind-group (< 4), workgroup (<= 256), and non-empty law invariants.",
  LawEntry.mk "ProGpuLean.Catalogs.TextStackCatalog.progpu_text_catalog_all_valid" "Text/Catalog" "formal/ProGpuLean/Catalogs/TextStackCatalog.lean" "L1-L180" "Every ProGPU text-stack unit has non-empty path, positive live file count, and audited primary law.",
  LawEntry.mk "ProGpuLean.Catalogs.TextStackCatalog.progpu_text_catalog_count" "Text/Catalog" "formal/ProGpuLean/Catalogs/TextStackCatalog.lean" "L1-L180" "100% ProGPU text-stack catalog enumerates all 58 implementation units across all 14 implementations (706 files).",
  LawEntry.mk "ProGpuLean.Catalogs.TextStackCatalog.progpu_text_catalog_covers_all_implementations" "Text/Catalog" "formal/ProGpuLean/Catalogs/TextStackCatalog.lean" "L1-L180" "Every one of ProGPU's 14 text implementations is covered by the machine-checked text-stack catalog.",
  LawEntry.mk "ProGpuLean.Catalogs.TextStackCatalog.progpu_text_catalog_unique_paths" "Text/Catalog" "formal/ProGpuLean/Catalogs/TextStackCatalog.lean" "L1-L180" "All 58 ProGPU text-stack catalog entries have strictly unique paths (O(N) sorted proof)."
]

end ProGpuLean.Registry.Catalogs
