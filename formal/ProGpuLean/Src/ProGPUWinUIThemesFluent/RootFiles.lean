import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI.Themes.Fluent :: `(root)` Per-File Formal Proofs (1 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUIThemesFluent.RootFiles

/-- `src/ProGPU.WinUI.Themes.Fluent/CompiledFluentResources.cs` (L201-L221): CompiledFluentResources.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem compiled_fluent_resources_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

end ProGpuLean.Src.ProGPUWinUIThemesFluent.RootFiles
