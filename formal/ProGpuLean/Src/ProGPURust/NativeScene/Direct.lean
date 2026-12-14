/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Direct
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Direct

def directUploadBytes (rowBytes width height : Nat) : Nat :=
  rowBytes * (height - 1) + width * 4

theorem direct_image_strided_upload_bytes_bounded (rowBytes width height : Nat)
    (hh : 1 ≤ height) (hr : width * 4 ≤ rowBytes) :
    width * height * 4 ≤ directUploadBytes rowBytes width height ∧
    directUploadBytes rowBytes width height ≤ rowBytes * height := by
  unfold directUploadBytes
  have h1 : width * 4 * (height - 1) ≤ rowBytes * (height - 1) := Nat.mul_le_mul_right _ hr
  have h2 : width * height * 4 = width * 4 * (height - 1) + width * 4 := by
    cases height with
    | zero => omega
    | succ k =>
      simp only [Nat.add_sub_cancel]
      have ha : width * (k + 1) = width * k + width := Nat.mul_succ width k
      rw [ha, Nat.add_mul, Nat.mul_right_comm width k 4]
  have h3 : rowBytes * height = rowBytes * (height - 1) + rowBytes := by
    cases height with
    | zero => omega
    | succ k => simp [Nat.mul_succ]
  omega

end ProGpuLean.Src.ProGPURust.NativeScene.Direct
