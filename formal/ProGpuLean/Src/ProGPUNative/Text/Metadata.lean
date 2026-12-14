/-!
  # ProGpuLean.Src.ProGPUNative.Text.Metadata
-/

namespace ProGpuLean.Src.ProGPUNative.Text.Metadata

def clampWeight (w : Nat) : Nat := min 1000 (max 1 w)
def clampWidth (w : Nat) : Nat := min 9 (max 1 w)

theorem sfnt_os2_head_weight_width_clamp_and_italic_mono (w wd : Nat) (os2It headIt : Bool) :
    1 ≤ clampWeight w ∧ clampWeight w ≤ 1000 ∧
    1 ≤ clampWidth wd ∧ clampWidth wd ≤ 9 ∧
    (os2It = true → (os2It || headIt) = true) ∧
    (headIt = true → (os2It || headIt) = true) := by
  unfold clampWeight clampWidth
  refine ⟨by omega, by omega, by omega, by omega, ?_, ?_⟩
  · intro h; simp [h]
  · intro h; simp [h]

end ProGpuLean.Src.ProGPUNative.Text.Metadata
