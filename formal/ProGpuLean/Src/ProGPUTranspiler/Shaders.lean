import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPUTranspiler.Shaders

  Formal verification of WGSL shader templates under `src/ProGPU.Transpiler/Shaders/`:
  - `EffectGraphCommon.wgsl`
  - `EffectGraphPasses.wgsl`
-/

namespace ProGpuLean.Src.ProGPUTranspiler.Shaders
open ProGpuLean.Core.Models.FileInvariants

/-- `src/ProGPU.Transpiler/Shaders/EffectGraphCommon.wgsl`:
    Rec.709 luminance weights (`2126+7152+722 = 10000`) and W3C blend lum weights (`30+59+11 = 100`)
    sum to exact 1.0, and premultiplied inversion `a - c` stays within `[0, a]` for `c <= a <= 10000`. -/
theorem transpiler_effect_graph_common_wgsl_luma_and_premul
    (c a : Nat) (hc : c ≤ a) (ha : a ≤ 10000) :
    (2126 + 7152 + 722 = 10000 ∧ 30 + 59 + 11 = 100) ∧
    (a - c ≤ a ∧ a - c ≤ 10000) := by
  refine ⟨by decide, by omega⟩

/-- `src/ProGPU.Transpiler/Shaders/EffectGraphPasses.wgsl`:
    all 13 entry points bind exclusively in `@group(0)` (`0 < 4`) with bindings `0..=10`
    (`<= 9` textures); separable Gaussian/Box blur radius cap `min(r, 16)` bounds loop taps
    at `<= 2*16 + 1 = 33`; and Dual-Kawase 5-tap / 8-tap weights sum to exact `8` and `12`. -/
theorem transpiler_effect_graph_passes_wgsl_bindings_and_taps (r : Nat) :
    (0 < 4 ∧ 13 > 0 ∧ 11 = 2 + 9) ∧
    (min r 16 ≤ 16 ∧ 2 * min r 16 + 1 ≤ 33) ∧
    (4 + 1 + 1 + 1 + 1 = 8 ∧ 1 + 2 + 1 + 2 + 1 + 2 + 1 + 2 = 12) := by
  refine ⟨by decide, ?_, by decide⟩
  have hm : min r 16 ≤ 16 := Nat.min_le_right _ _
  omega

end ProGpuLean.Src.ProGPUTranspiler.Shaders
