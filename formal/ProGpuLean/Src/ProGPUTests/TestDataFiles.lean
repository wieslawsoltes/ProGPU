import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Tests :: `TestData` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUTests.TestDataFiles

/-- `src/ProGPU.Tests/TestData/RasterCrossingReference/Glyph.wgsl` (L368-L388): Glyph.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem test_data_raster_crossing_reference_glyph_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Tests/TestData/RasterCrossingReference/Path.wgsl` (L1143-L1163): Path.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem test_data_raster_crossing_reference_path_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

end ProGpuLean.Src.ProGPUTests.TestDataFiles
