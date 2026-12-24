import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI.Charts :: `Components` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUICharts.ComponentsFiles

/-- `src/ProGPU.WinUI.Charts/Components/DataZoomComponent.cs` (L11-L31): DataZoomComponent.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem components_data_zoom_component_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.WinUI.Charts/Components/LegendComponent.cs` (L134-L154): LegendComponent.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem components_legend_component_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

end ProGpuLean.Src.ProGPUWinUICharts.ComponentsFiles
