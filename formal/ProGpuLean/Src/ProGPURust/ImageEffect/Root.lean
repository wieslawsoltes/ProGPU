/-!
  # ProGpuLean.Src.ProGPURust.ImageEffect.Root
-/

namespace ProGpuLean.Src.ProGPURust.ImageEffect.Root

-- 12. src/ProGPU.Rust/src/image_effect (`managed.rs:L40-58`)
private theorem brahmagupta_two_sq (x y z w : Int) :
    (x * y + w * z) * (x * y + w * z) + (x * z - w * y) * (x * z - w * y) =
    (x * x + w * w) * (y * y + z * z) := by
  have h1 : (x * y + w * z) * (x * y + w * z) =
      x * x * (y * y) + 2 * (x * y * (w * z)) + w * w * (z * z) := by
    simp only [Int.add_mul, Int.mul_add]
    have ha : x * y * (x * y) = x * x * (y * y) := by
      rw [Int.mul_assoc, Int.mul_left_comm y x y, ← Int.mul_assoc]
    have hb : w * z * (w * z) = w * w * (z * z) := by
      rw [Int.mul_assoc, Int.mul_left_comm z w z, ← Int.mul_assoc]
    have hc : w * z * (x * y) = x * y * (w * z) := Int.mul_comm _ _
    omega
  have h2 : (x * z - w * y) * (x * z - w * y) =
      x * x * (z * z) - 2 * (x * y * (w * z)) + w * w * (y * y) := by
    simp only [Int.sub_mul, Int.mul_sub]
    have ha : x * z * (x * z) = x * x * (z * z) := by
      rw [Int.mul_assoc, Int.mul_left_comm z x z, ← Int.mul_assoc]
    have hb : w * y * (w * y) = w * w * (y * y) := by
      rw [Int.mul_assoc, Int.mul_left_comm y w y, ← Int.mul_assoc]
    have hc : x * z * (w * y) = x * y * (w * z) := by
      calc x * z * (w * y) = x * (z * (w * y)) := Int.mul_assoc _ _ _
        _ = x * (y * (w * z)) := by
            congr 1
            rw [Int.mul_comm w y, ← Int.mul_assoc, Int.mul_comm z y, Int.mul_assoc, Int.mul_comm z w]
        _ = x * y * (w * z) := (Int.mul_assoc _ _ _).symm
    have hd : w * y * (x * z) = x * y * (w * z) := by rw [Int.mul_comm, hc]
    omega
  have h3 : (x * x + w * w) * (y * y + z * z) =
      x * x * (y * y) + x * x * (z * z) + w * w * (y * y) + w * w * (z * z) := by
    simp only [Int.add_mul, Int.mul_add]; omega
  omega

/-- Pure-core SO(3) quaternion rotation row-0 norm preservation (`managed.rs:L54`). -/
theorem rust_image_effect_quat_row0_norm_sq (x y z w s : Int)
    (h : x * x + y * y + z * z + w * w = s) :
    let r00 := s - 2 * (y * y + z * z)
    let r01 := 2 * (x * y + w * z)
    let r02 := 2 * (x * z - w * y)
    r00 * r00 + r01 * r01 + r02 * r02 = s * s := by
  dsimp only
  let a := x * x + w * w
  let b := y * y + z * z
  have hs : s = a + b := by omega
  have hr00 : s - 2 * (y * y + z * z) = a - b := by omega
  have hbg := brahmagupta_two_sq x y z w
  have hmid : (2 * (x * y + w * z)) * (2 * (x * y + w * z)) +
      (2 * (x * z - w * y)) * (2 * (x * z - w * y)) = 4 * (a * b) := by
    have p1 : (2 * (x * y + w * z)) * (2 * (x * y + w * z)) =
        4 * ((x * y + w * z) * (x * y + w * z)) := by
      rw [Int.mul_assoc, Int.mul_left_comm (x * y + w * z) 2, ← Int.mul_assoc]; rfl
    have p2 : (2 * (x * z - w * y)) * (2 * (x * z - w * y)) =
        4 * ((x * z - w * y) * (x * z - w * y)) := by
      rw [Int.mul_assoc, Int.mul_left_comm (x * z - w * y) 2, ← Int.mul_assoc]; rfl
    rw [p1, p2, ← Int.mul_add, hbg]
  rw [hr00, Int.add_assoc, hmid, hs]
  have hsq1 : (a - b) * (a - b) = a * a - 2 * (a * b) + b * b := by
    simp only [Int.sub_mul, Int.mul_sub]
    have := Int.mul_comm b a; omega
  have hsq2 : (a + b) * (a + b) = a * a + 2 * (a * b) + b * b := by
    simp only [Int.add_mul, Int.mul_add]
    have := Int.mul_comm b a; omega
  omega

end ProGpuLean.Src.ProGPURust.ImageEffect.Root
