/-!
  # ProGpuLean.Src.ProGPURust.Vector.VertexMesh
-/

namespace ProGpuLean.Src.ProGPURust.Vector.VertexMesh

theorem coons_patch_grid_indices_in_bounds_and_u16_safe (nx ny x y : Nat)
    (hnx : nx ≤ 200) (hny : ny ≤ 200) (hx : x < nx) (hy : y < ny) :
    let stride := ny + 1
    let total := (nx + 1) * stride
    (x + 1) * stride + (y + 1) < total ∧ total ≤ 40401 ∧ 40401 < 65536 := by
  dsimp
  have h1 : (x + 1) * (ny + 1) + (y + 1) < (x + 2) * (ny + 1) := by
    have : (x + 2) * (ny + 1) = (x + 1) * (ny + 1) + (ny + 1) := by rw [Nat.succ_mul]
    omega
  have h2 : (x + 2) * (ny + 1) ≤ (nx + 1) * (ny + 1) := Nat.mul_le_mul_right _ (by omega)
  have h3 : (nx + 1) * (ny + 1) ≤ 201 * 201 := Nat.mul_le_mul (by omega) (by omega)
  omega

end ProGpuLean.Src.ProGPURust.Vector.VertexMesh
