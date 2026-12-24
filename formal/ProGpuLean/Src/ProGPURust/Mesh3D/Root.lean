/-!
  # ProGpuLean.Src.ProGPURust.Mesh3D.Root
-/

namespace ProGpuLean.Src.ProGPURust.Mesh3D.Root

/-- Rational cross-multiplied perspective NDC depth `z_ndc(z) = far * (z - near) / ((far - near) * z)`.
    Exact endpoints: at `z = near` numerator is `0`, at `z = far` numerator equals denominator! -/
theorem mesh3d_perspective_depth_endpoints (near far : Int) (hn : 0 < near) (hf : near < far) :
    let denomNear := (far - near) * near
    let denomFar  := (far - near) * far
    far * (near - near) = 0 ∧
    far * (far - near) = denomFar ∧
    0 < denomNear ∧ 0 < denomFar := by
  have hfn : 0 < far - near := by omega
  have hfar : 0 < far := by omega
  refine ⟨by simp, Int.mul_comm far (far - near), Int.mul_pos hfn hn, Int.mul_pos hfn hfar⟩

/-- Perspective depth is strictly increasing for `near ≤ z1 < z2 ≤ far`. -/
theorem mesh3d_perspective_depth_strict_mono (near far z1 z2 : Int)
    (hn : 0 < near) (h1 : near ≤ z1) (h12 : z1 < z2) (h2 : z2 ≤ far) :
    far * (z1 - near) * ((far - near) * z2) < far * (z2 - near) * ((far - near) * z1) := by
  have hDiff : far * (z2 - near) * ((far - near) * z1) - far * (z1 - near) * ((far - near) * z2) =
      far * (far - near) * near * (z2 - z1) := by
    have hL : (z2 - near) * z1 - (z1 - near) * z2 = near * (z2 - z1) := by
      rw [Int.sub_mul, Int.sub_mul, Int.mul_comm z2 z1, Int.mul_sub]
      omega
    calc far * (z2 - near) * ((far - near) * z1) - far * (z1 - near) * ((far - near) * z2)
        = (far * (far - near)) * ((z2 - near) * z1) - (far * (far - near)) * ((z1 - near) * z2) := by
            congr 1
            · rw [Int.mul_assoc, Int.mul_left_comm (z2 - near) (far - near) z1, ← Int.mul_assoc]
            · rw [Int.mul_assoc, Int.mul_left_comm (z1 - near) (far - near) z2, ← Int.mul_assoc]
      _ = (far * (far - near)) * ((z2 - near) * z1 - (z1 - near) * z2) := (Int.mul_sub _ _ _).symm
      _ = (far * (far - near)) * (near * (z2 - z1)) := by rw [hL]
      _ = far * (far - near) * near * (z2 - z1) := (Int.mul_assoc (far * (far - near)) near (z2 - z1)).symm
  have hPos : 0 < far * (far - near) * near * (z2 - z1) := by
    have hfn : 0 < far - near := by omega
    have hz : 0 < z2 - z1 := by omega
    have hfar : 0 < far := by omega
    have h1p : 0 < far * (far - near) := Int.mul_pos hfar hfn
    have h2p : 0 < far * (far - near) * near := Int.mul_pos h1p hn
    exact Int.mul_pos h2p hz
  omega

end ProGpuLean.Src.ProGPURust.Mesh3D.Root
