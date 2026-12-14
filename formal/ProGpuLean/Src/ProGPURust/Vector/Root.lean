/-!
  # ProGpuLean.Src.ProGPURust.Vector.Root
-/

namespace ProGpuLean.Src.ProGPURust.Vector.Root

/-- Integer scaled 9-patch corner radius scaling (`round_rect.rs:L196`). -/
theorem rust_vector_round_rect_scaled_radii_non_overlap (w h l r t b : Nat)
    (_hlr : 0 < l + r) (_htb : 0 < t + b) :
    let scaleNum := min 1000 (min ((w * 1000) / (l + r)) ((h * 1000) / (t + b)))
    (scaleNum * (l + r)) / 1000 ≤ w ∧ (scaleNum * (t + b)) / 1000 ≤ h := by
  dsimp only
  let s := min 1000 (min (w * 1000 / (l + r)) (h * 1000 / (t + b)))
  have hs1 : s ≤ w * 1000 / (l + r) := Nat.le_trans (Nat.min_le_right _ _) (Nat.min_le_left _ _)
  have hs2 : s ≤ h * 1000 / (t + b) := Nat.le_trans (Nat.min_le_right _ _) (Nat.min_le_right _ _)
  have hm1 : s * (l + r) ≤ (w * 1000 / (l + r)) * (l + r) := Nat.mul_le_mul_right _ hs1
  have hm2 : (w * 1000 / (l + r)) * (l + r) ≤ w * 1000 := Nat.div_mul_le_self _ _
  have hm3 : s * (t + b) ≤ (h * 1000 / (t + b)) * (t + b) := Nat.mul_le_mul_right _ hs2
  have hm4 : (h * 1000 / (t + b)) * (t + b) ≤ h * 1000 := Nat.div_mul_le_self _ _
  change (s * (l + r)) / 1000 ≤ w ∧ (s * (t + b)) / 1000 ≤ h
  constructor <;> omega

end ProGpuLean.Src.ProGPURust.Vector.Root
