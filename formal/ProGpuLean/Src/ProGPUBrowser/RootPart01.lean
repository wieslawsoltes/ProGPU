import ProGpuLean.Core.Models.BlendAndColor

/-!
  # ProGpuLean.Src.ProGPUBrowser.RootPart01
-/

namespace ProGpuLean.Src.ProGPUBrowser.RootPart01
open ProGpuLean.Core.Models.BlendAndColor

/-- `BrowserMediaComposition.wgsl`: clamps RGB and `alpha = sampled.a * opacity` to `[0, 255]`,
    then premultiplies — provably satisfying `PremulPixel.Valid` for ALL inputs! -/
theorem browser_media_composition_premul_valid (filtered rgbAlpha layerOpacity : Nat) :
    let a := min (mulU (min rgbAlpha UNIT) (min layerOpacity UNIT)) UNIT
    let c := mulU (min filtered UNIT) a
    PremulPixel.Valid ⟨c, a⟩ := by
  simp only [PremulPixel.Valid]
  refine ⟨mul_u_le_right _ _ (Nat.min_le_right _ _), Nat.min_le_right _ _⟩

end ProGpuLean.Src.ProGPUBrowser.RootPart01
