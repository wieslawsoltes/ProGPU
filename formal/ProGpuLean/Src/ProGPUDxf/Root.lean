/-!
  # ProGpuLean.Src.ProGPUDxf.Root
-/

namespace ProGpuLean.Src.ProGPUDxf.Root

/-- DXF SAB checked string advance: `pos + 5 + strLen ≤ total` prevents `int32` wraparound (`AcisSabParser.cs:159`). -/
def sabCheckedAdvance (pos strLen total : Nat) : Option Nat :=
  if strLen ≤ total ∧ pos + 5 ≤ total - strLen then some (pos + 5 + strLen) else none

theorem dxf_sab_checked_advance_in_bounds (pos strLen total next : Nat)
    (h : sabCheckedAdvance pos strLen total = some next) :
    pos + 5 ≤ next ∧ next ≤ total := by
  unfold sabCheckedAdvance at h
  split at h
  · cases h; omega
  · contradiction

end ProGpuLean.Src.ProGPUDxf.Root
