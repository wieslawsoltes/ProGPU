import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI.Charts :: `Components` Per-File Formal Proofs (2 source files)
-/

namespace ProGpuLean.Src.ProGPU.WinUI.Charts.ComponentsP9Files

/-- `src/ProGPU.WinUI.Charts/Components/DataZoomComponent.cs` (L11-L31): DataZoomComponent.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem components_data_zoom_component_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.WinUI.Charts/Components/LegendComponent.cs` (L134-L154): LegendComponent.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem components_legend_component_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.FileInvariants.premul8_bounds hc ha

end ProGpuLean.Src.ProGPU.WinUI.Charts.ComponentsP9Files
