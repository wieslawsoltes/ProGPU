import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Tests :: `Shaders` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUTests.ShadersFiles

/-- `src/ProGPU.Tests/Shaders/HitGeometryLanes.wgsl` (L26-L46): HitGeometryLanes.wgsl: @workgroup_size(1,1,1) launches 1 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_hit_geometry_lanes_workgroup_dispatch_bounds (w h : Nat) :
    1 * 1 * 1 = 1 ∧ 0 < 1 * 1 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 1 * 1 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 1 * 1 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

end ProGpuLean.Src.ProGPUTests.ShadersFiles
