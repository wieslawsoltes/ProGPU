/-!
  # ProGpuLean.Core.Models.EffectsAndFilters
-/

namespace ProGpuLean.Core.Models.EffectsAndFilters

/-- `BLOCK_VECTORS = 88`, `LIGHTS_START = 6`, `LIGHT_VECTORS = 10` (`LayerEffects.wgsl:343`). -/
def LAYER_EFFECT_BLOCK_VECTORS : Nat := 88

/-- Exact integer tile addressing matching `MatrixConvolution.wgsl:31-52` (`size > 0`). -/
def positiveMod (x n : Int) : Int :=
  let r := x % n
  if r < 0 then r + n else r

theorem positive_mod_bounds (x : Int) (n : Nat) (hn : n > 0) :
    0 ≤ positiveMod x n ∧ positiveMod x n < (n : Int) := by
  simp only [positiveMod]
  have hpos : (0 : Int) < n := Int.ofNat_pos.mpr hn
  have h1 : 0 ≤ x % (n : Int) := Int.emod_nonneg x (Int.ne_of_gt hpos)
  have h2 : x % (n : Int) < (n : Int) := Int.emod_lt_of_pos x hpos
  split <;> omega

end ProGpuLean.Core.Models.EffectsAndFilters
