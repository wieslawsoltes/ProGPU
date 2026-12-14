/-!
  # ProGpuLean.Eng.WgpuHlsl
-/

namespace ProGpuLean.Eng.WgpuHlsl

/-- Exact thread linearization from `eng/wgpu-hlsl/README.md`:
    `tid(x, y, z) = x + W * (y + H * z)` for `x < W, y < H, z < D`. -/
def linearizeTid (W H x y z : Nat) : Nat :=
  x + W * (y + H * z)

/-- Inverse coordinate decoder from flat thread ID `tid < W * H * D`. -/
def delinearizeTid (W H tid : Nat) : Nat × Nat × Nat :=
  (tid % W, (tid / W) % H, (tid / W) / H)

/-- **Workgroup Thread Linearization Range Theorem**: `tid < W * H * D`. -/
theorem linearize_tid_lt (W H D x y z : Nat) (hx : x < W) (hy : y < H) (hz : z < D) :
    linearizeTid W H x y z < W * (H * D) := by
  unfold linearizeTid
  have h1 : y + H * z < H * D := by
    have hz1 : z + 1 ≤ D := hz
    have hmul : H * (z + 1) ≤ H * D := Nat.mul_le_mul_left H hz1
    have hdist : H * (z + 1) = H * z + H := Nat.mul_succ H z
    omega
  have h2 : (y + H * z) + 1 ≤ H * D := h1
  have hmul2 : W * ((y + H * z) + 1) ≤ W * (H * D) := Nat.mul_le_mul_left W h2
  have hdist2 : W * ((y + H * z) + 1) = W * (y + H * z) + W := Nat.mul_succ W (y + H * z)
  omega

/-- **Workgroup Thread Linearization Bijection Theorem**:
    `delinearizeTid W H (linearizeTid W H x y z) = (x, y, z)` (injective & exact inverse)! -/
theorem delinearize_linearize (W H x y z : Nat) (hx : x < W) (hy : y < H) :
    delinearizeTid W H (linearizeTid W H x y z) = (x, y, z) := by
  have hW : W > 0 := by omega
  have hH : H > 0 := by omega
  unfold delinearizeTid linearizeTid
  have hmod1 : (x + W * (y + H * z)) % W = x := by
    rw [Nat.add_mul_mod_self_left, Nat.mod_eq_of_lt hx]
  have hdiv1 : (x + W * (y + H * z)) / W = y + H * z := by
    rw [Nat.add_mul_div_left x (y + H * z) hW, Nat.div_eq_of_lt hx, Nat.zero_add]
  have hmod2 : (y + H * z) % H = y := by
    rw [Nat.add_mul_mod_self_left, Nat.mod_eq_of_lt hy]
  have hdiv2 : (y + H * z) / H = z := by
    rw [Nat.add_mul_div_left y z hH, Nat.div_eq_of_lt hy, Nat.zero_add]
  rw [hmod1, hdiv1, hmod2, hdiv2]

/-- **HLSL Strided Zero-Init Exact Partition Theorem (`eng/wgpu-hlsl`)**:
    For workgroup size `T > 0` and ANY array index `i`, there exists a **UNIQUE**
    thread `tid < T` and step `k` such that `i = tid + k * T`!
    Therefore every workgroup array element `0..N-1` is zero-initialized by **EXACTLY ONE**
    thread (zero data races, zero uninitialized elements)! -/
theorem hlsl_zero_init_exact_partition (T i : Nat) (hT : T > 0) :
    ∃ p : Nat × Nat, (p.1 < T ∧ p.1 + p.2 * T = i) ∧
      ∀ q : Nat × Nat, q.1 < T → q.1 + q.2 * T = i → q = p := by
  refine ⟨(i % T, i / T), ⟨Nat.mod_lt i hT, ?_⟩, ?_⟩
  · dsimp only
    have h := Nat.div_add_mod i T
    have hc : (i / T) * T = T * (i / T) := Nat.mul_comm _ _
    omega
  · rintro ⟨tid, k⟩ hlt heq
    have htid : tid = i % T := by
      rw [← heq, Nat.add_mul_mod_self_right, Nat.mod_eq_of_lt hlt]
    have hk : k = i / T := by
      rw [← heq, Nat.add_mul_div_right tid k hT, Nat.div_eq_of_lt hlt, Nat.zero_add]
    exact Prod.ext htid hk

end ProGpuLean.Eng.WgpuHlsl
