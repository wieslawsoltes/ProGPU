/-!
  # ProGpuLean.Src.ProGPURust.HitQuery.RootPart02
-/

namespace ProGpuLean.Src.ProGPURust.HitQuery.RootPart02

def MAX_HIT_RESULTS : Nat := 256

theorem hit_query_gpu_buffers_pos_and_4b_aligned (nodes idx prim seg : Nat) (hn : 1 ≤ nodes) :
    (MAX_HIT_RESULTS + 1) * 32 = 8224 ∧
    (0 < 40 ∧ 40 % 4 = 0) ∧
    (0 < nodes * 32 ∧ (nodes * 32) % 4 = 0) ∧
    (0 < max idx 1 * 4 ∧ (max idx 1 * 4) % 4 = 0) ∧
    (0 < max prim 1 * 128 ∧ (max prim 1 * 128) % 4 = 0) ∧
    (0 < max seg 1 * 48 ∧ (max seg 1 * 48) % 4 = 0) ∧
    (0 < 32 ∧ 32 % 4 = 0) ∧
    (0 < 8224 ∧ 8224 % 4 = 0) := by
  unfold MAX_HIT_RESULTS
  omega

end ProGpuLean.Src.ProGPURust.HitQuery.RootPart02
