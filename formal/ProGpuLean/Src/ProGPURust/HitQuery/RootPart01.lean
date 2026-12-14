/-!
  # ProGpuLean.Src.ProGPURust.HitQuery.RootPart01
-/

namespace ProGpuLean.Src.ProGPURust.HitQuery.RootPart01

-- 11. src/ProGPU.Rust/src/hit_query (`gpu/readback.rs:L212-222`)
def hitReadbackRecordCount (cap : Option Nat) : Nat :=
  match cap with
  | none => 1
  | some n => n + 1

theorem rust_hit_query_summary_slot_always_in_bounds (cap : Option Nat) :
    1 ≤ hitReadbackRecordCount cap ∧
    (hitReadbackRecordCount cap * 32) % 32 = 0 := by
  cases cap with
  | none => decide
  | some n =>
    unfold hitReadbackRecordCount
    exact ⟨Nat.succ_pos n, Nat.mul_mod_left (n + 1) 32⟩

end ProGpuLean.Src.ProGPURust.HitQuery.RootPart01
