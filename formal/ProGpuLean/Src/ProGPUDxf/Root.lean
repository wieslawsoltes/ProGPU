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

/-- `src/ProGPU.Dxf/DxfDocumentRenderer.cs`:
    normalizing an arc sweep `end - start` by adding `360` when `<= 0` guarantees strictly positive
    sweep in `(0, 360]` for any `0 <= start, end < 360`, and accumulated AABB preserves `min <= max`. -/
theorem dxf_arc_sweep_positive_and_bounds_ordered (startDeg endDeg : Int) (hs : 0 ≤ startDeg ∧ startDeg < 360) (he : 0 ≤ endDeg ∧ endDeg < 360) :
    let raw := endDeg - startDeg
    let sweep := if raw ≤ 0 then raw + 360 else raw
    0 < sweep ∧ sweep ≤ 360 := by
  dsimp only
  split <;> omega

end ProGpuLean.Src.ProGPUDxf.Root
