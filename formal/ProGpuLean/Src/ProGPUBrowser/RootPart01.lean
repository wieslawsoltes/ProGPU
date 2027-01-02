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

/-- `src/ProGPU.Browser/BrowserGpuProtocol.cs`:
    opcode `ImportExternalTexture = 75` is strictly distinct from `CopyExternalMediaFrame = 74`,
    and external video option flags (`1<<8, 1<<9, 1<<10`) are disjoint from color-space bits `0..7`. -/
theorem browser_gpu_protocol_opcode75_external_texture_distinct :
    (74 ≠ 75) ∧ ((255 : Nat) &&& (256 ||| 512 ||| 1024) = 0) ∧
    (256 &&& 512 = 0 ∧ 256 &&& 1024 = 0 ∧ 512 &&& 1024 = 0) := by
  decide

end ProGpuLean.Src.ProGPUBrowser.RootPart01
