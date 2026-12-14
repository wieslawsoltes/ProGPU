/-!
  # ProGpuLean.Src.ProGPURust.Mesh3D.Gpu
-/

namespace ProGpuLean.Src.ProGPURust.Mesh3D.Gpu

def mesh3dBaseCost (w h samples : Nat) : Nat :=
  w * h * 4 * (1 + samples + if samples > 1 then samples else 0)

theorem mesh3d_gpu_cost_align4_and_blur_cap_u32_safe (w h samples one : Nat)
    (hone : one ≤ 256 * 1024 * 1024) :
    mesh3dBaseCost w h samples % 4 = 0 ∧
    mesh3dBaseCost w h 1 = 8 * (w * h) ∧
    one * 2 ≤ 512 * 1024 * 1024 ∧
    one * 2 < 4294967296 := by
  unfold mesh3dBaseCost
  refine ⟨?_, ?_, by omega, by omega⟩
  · have : w * h * 4 * (1 + samples + if samples > 1 then samples else 0) =
           4 * (w * h * (1 + samples + if samples > 1 then samples else 0)) := by
      rw [Nat.mul_right_comm (w * h) 4, Nat.mul_comm (w * h * _) 4]
    rw [this]; exact Nat.mul_mod_right 4 _
  · simp; omega

end ProGpuLean.Src.ProGPURust.Mesh3D.Gpu
