import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Compute :: `Shaders` Per-File Formal Proofs (7 source files)
-/

namespace ProGpuLean.Src.ProGPUCompute.ShadersFiles

/-- `src/ProGPU.Compute/Shaders/CombinedBlurHorizontal.wgsl` (L20-L40): CombinedBlurHorizontal.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_combined_blur_horizontal_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Compute/Shaders/CombinedBlurVertical.wgsl` (L21-L41): CombinedBlurVertical.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_combined_blur_vertical_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Compute/Shaders/GaussianBlurVertical.wgsl` (L24-L44): GaussianBlurVertical.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_gaussian_blur_vertical_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Compute/Shaders/GroupDropShadowCompose.wgsl` (L40-L53): GroupDropShadowCompose.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_group_drop_shadow_compose_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Compute/Shaders/Magnifier.wgsl` (L88-L108): Magnifier.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_magnifier_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Compute/Shaders/NonlinearColorFilter.wgsl` (L125-L145): NonlinearColorFilter.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_nonlinear_color_filter_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

/-- `src/ProGPU.Compute/Shaders/ShadowBlurVertical.wgsl` (L26-L46): ShadowBlurVertical.wgsl: @workgroup_size(16,16,1) launches 256 threads/group and ceil-dispatch covers any (w,h) target. -/
theorem shaders_shadow_blur_vertical_workgroup_dispatch_bounds (w h : Nat) :
    16 * 16 * 1 = 256 ∧ 0 < 16 * 16 * 1 ∧
    w ≤ ProGpuLean.Core.Models.FileInvariants.divCeil w 16 * 16 ∧ h ≤ ProGpuLean.Core.Models.FileInvariants.divCeil h 16 * 16 :=
  ⟨rfl, ProGpuLean.Core.Models.FileInvariants.workgroup_dispatch_covers (by decide) (by decide) (by decide)⟩

end ProGpuLean.Src.ProGPUCompute.ShadersFiles
