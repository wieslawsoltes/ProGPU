/-!
  # ProGpuLean.Src.ProGPURust.Image.Root
-/

namespace ProGpuLean.Src.ProGPURust.Image.Root

private theorem int_sq_nonneg (x : Int) : 0 ≤ x * x := by
  cases x with
  | ofNat n => exact Int.natCast_nonneg (n * n)
  | negSucc n =>
    have : Int.negSucc n * Int.negSucc n = ((n + 1) * (n + 1) : Nat) := by rfl
    rw [this]; exact Int.natCast_nonneg _

theorem image_atlas_transform_anchor_maps_to_translation (c s tx ty ax ay : Int) :
    let ox := tx - c * ax + s * ay
    let oy := ty - s * ax - c * ay
    0 ≤ c * c + s * s ∧
    c * ax - s * ay + ox = tx ∧
    s * ax + c * ay + oy = ty := by
  dsimp
  have h1 := int_sq_nonneg c
  have h2 := int_sq_nonneg s
  omega

end ProGpuLean.Src.ProGPURust.Image.Root
