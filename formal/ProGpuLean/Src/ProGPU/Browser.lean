import ProGpuLean.Core.Models.BlendAndColor

/-!
  # ProGpuLean.Src.ProGPU.Browser
-/

namespace ProGpuLean.Shaders

/-- `BrowserMediaComposition.wgsl`: clamps RGB and `alpha = sampled.a * opacity` to `[0, 255]`,
    then premultiplies — provably satisfying `PremulPixel.Valid` for ALL inputs! -/
theorem browserMediaComposition_premul_valid (filtered rgbAlpha layerOpacity : Nat) :
    let a := min (mulU (min rgbAlpha UNIT) (min layerOpacity UNIT)) UNIT
    let c := mulU (min filtered UNIT) a
    PremulPixel.Valid ⟨c, a⟩ := by
  simp only [PremulPixel.Valid]
  refine ⟨mulU_le_right _ _ (Nat.min_le_right _ _), Nat.min_le_right _ _⟩

end ProGpuLean.Shaders
