/-!
  # ProGpuLean.Src.ProGPURust.Paint.RootPart02
-/

namespace ProGpuLean.Src.ProGPURust.Paint.RootPart02

def clipLutAt (lo hi i : Nat) : Nat :=
  if hi ≤ i then 255
  else if lo < hi then
    if i ≤ lo then 0 else ((i - lo) * 255) / (hi - lo)
  else 0

private theorem div_255_le (a b : Nat) (h : a ≤ b) : (a * 255) / b ≤ 255 := by
  have hm : a * 255 ≤ b * 255 := Nat.mul_le_mul_right 255 h
  exact Nat.div_le_of_le_mul hm

private theorem nat_div_mono {x y d : Nat} (h : x ≤ y) : x / d ≤ y / d := by
  cases d with
  | zero => simp
  | succ k =>
    exact Nat.le_div_iff_mul_le (Nat.succ_pos k) |>.2 (Nat.le_trans (Nat.div_mul_le_self x (k + 1)) h)

theorem paint_mask_clip_lut_bounds_and_monotone (lo hi i j : Nat) (hij : i ≤ j) :
    clipLutAt lo hi i ≤ 255 ∧
    (hi ≤ 255 → clipLutAt lo hi 255 = 255) ∧
    clipLutAt lo hi i ≤ clipLutAt lo hi j := by
  unfold clipLutAt
  refine ⟨?_, ?_, ?_⟩
  · split
    · exact Nat.le_refl _
    · split
      · split
        · omega
        · exact div_255_le (i - lo) (hi - lo) (by omega)
      · omega
  · intro h; simp [h]
  · by_cases hj : hi ≤ j
    · simp only [hj, ↓reduceIte]
      split
      · exact Nat.le_refl _
      · split
        · split
          · omega
          · exact div_255_le (i - lo) (hi - lo) (by omega)
        · omega
    · have hi' : ¬ (hi ≤ i) := by omega
      simp only [hj, hi', ↓reduceIte]
      by_cases hlt : lo < hi
      · simp only [hlt, ↓reduceIte]
        by_cases hil : i ≤ lo
        · simp [hil]
        · have hjl : ¬ (j ≤ lo) := by omega
          simp only [hil, hjl, ↓reduceIte]
          exact nat_div_mono (Nat.mul_le_mul_right 255 (by omega))
      · simp [hlt]

end ProGpuLean.Src.ProGPURust.Paint.RootPart02
