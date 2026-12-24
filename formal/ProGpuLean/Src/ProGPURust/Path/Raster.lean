/-!
  # ProGpuLean.Src.ProGPURust.Path.Raster
-/

namespace ProGpuLean.Src.ProGPURust.Path.Raster

def align256Plan (size : Nat) : Nat := ((size + 255) / 256) * 256

theorem path_raster_plan_256_align_and_leaf_disjoint (size stride i j : Nat)
    (hs : stride % 4 = 0) (_hpos : 0 < stride) (hij : i < j) :
    let src := align256Plan size
    src % 256 = 0 ∧ size ≤ src ∧ src < size + 256 ∧
    (src + stride * i) % 4 = 0 ∧
    (src + stride * i) / 4 + stride / 4 ≤ (src + stride * j) / 4 := by
  unfold align256Plan
  have h1 : stride * i + stride ≤ stride * j := by
    have : stride * (i + 1) ≤ stride * j := Nat.mul_le_mul_left stride (by omega)
    simpa [Nat.mul_succ] using this
  have h4 : (stride * i) % 4 = 0 := by
    rcases Nat.dvd_of_mod_eq_zero hs with ⟨k, rfl⟩
    have : 4 * k * i = 4 * (k * i) := Nat.mul_assoc 4 k i
    rw [this]; exact Nat.mul_mod_right 4 _
  dsimp
  omega

end ProGpuLean.Src.ProGPURust.Path.Raster
