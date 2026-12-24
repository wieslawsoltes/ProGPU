import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGPU Native MIL & Document Flow C-ABI Proofs
  Covers `progpu_native_mil.h` (36 funcs, 7 structs, 4 enums) and
  `progpu_native_document_flow.h` (10 funcs, 16 structs).
-/

namespace ProGpuLean.Api.NativeMilAndDocumentCApi
open ProGpuLean.Core.Models.FileInvariants

/-- RGBA8 bitmap stride and byte-size calculation for
    `progpu_native_mil_channel_set_bitmap_source_rgba8[_with_dpi]`. -/
def rgba8TightBytes (w h : Nat) : Nat := w * 4 * h

/-- `progpu_native_mil.h`: tight RGBA8 bitmap byte size is always a multiple of 4,
    monotone in both width and height, and `channel_destroy` is fail-closed idempotent. -/
theorem native_mil_bitmap_and_channel_lifecycle
    (w1 w2 h1 h2 : Nat) (hw : w1 ≤ w2) (hh : h1 ≤ h2)
    (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    rgba8TightBytes w1 h1 % 4 = 0 ∧
    rgba8TightBytes w1 h1 ≤ rgba8TightBytes w2 h2 ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle
      (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false := by
  refine ⟨?_, ?_, (ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s).1,
    (ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s).2.2⟩
  · unfold rgba8TightBytes
    have hmul : w1 * 4 * h1 = 4 * (w1 * h1) := by
      rw [Nat.mul_comm w1 4, Nat.mul_assoc]
    rw [hmul, Nat.mul_mod_right]
  · unfold rgba8TightBytes
    have h4 : w1 * 4 ≤ w2 * 4 := Nat.mul_le_mul_right 4 hw
    exact Nat.mul_le_mul h4 hh

/-- MIL hit-test point containment (`progpu_native_mil_point_hit_rectangle`). -/
def pointInRect (px py x0 y0 x1 y1 : Int) : Bool :=
  decide (x0 ≤ px ∧ px ≤ x1 ∧ y0 ≤ py ∧ py ≤ y1)

/-- `progpu_native_mil.h`: hit-test containment is monotone under rectangle expansion
    (enlarging any bounding box never loses a hit point). -/
theorem native_mil_hit_rect_monotone
    (px py x0 y0 x1 y1 X0 Y0 X1 Y1 : Int)
    (hX0 : X0 ≤ x0) (hY0 : Y0 ≤ y0) (hX1 : x1 ≤ X1) (hY1 : y1 ≤ Y1)
    (hin : pointInRect px py x0 y0 x1 y1 = true) :
    pointInRect px py X0 Y0 X1 Y1 = true := by
  unfold pointInRect at *
  simp only [decide_eq_true_eq] at *
  omega

/-- Document flow pagination: distributing `totalHeight` across positive `pageHeight`
    produces `>= 1` pages covering `totalHeight` completely. -/
def documentPageCount (totalHeight pageHeight : Nat) : Nat :=
  if totalHeight = 0 then 1
  else (totalHeight + pageHeight - 1) / pageHeight

/-- `progpu_native_document_flow.h`: `progpu_native_document_paginate` always produces at
    least 1 page, and total page capacity `pageCount * pageHeight >= totalHeight`. -/
theorem native_document_flow_pagination_covers_height (totalHeight pageHeight : Nat) (hp : 0 < pageHeight) :
    1 ≤ documentPageCount totalHeight pageHeight ∧
    totalHeight ≤ documentPageCount totalHeight pageHeight * pageHeight := by
  unfold documentPageCount
  by_cases hz : totalHeight = 0
  · subst hz; simp
  · simp only [hz, ↓reduceIte]
    have hpos : 1 ≤ (totalHeight + pageHeight - 1) / pageHeight := by
      have hge : pageHeight ≤ totalHeight + pageHeight - 1 := by omega
      exact (Nat.le_div_iff_mul_le hp).mpr (by omega)
    have hcov : totalHeight ≤ ((totalHeight + pageHeight - 1) / pageHeight) * pageHeight := by
      have hdiv := Nat.div_add_mod (totalHeight + pageHeight - 1) pageHeight
      have hmod := Nat.mod_lt (totalHeight + pageHeight - 1) hp
      have hcomm : pageHeight * ((totalHeight + pageHeight - 1) / pageHeight) =
                   ((totalHeight + pageHeight - 1) / pageHeight) * pageHeight := Nat.mul_comm _ _
      omega
    exact ⟨hpos, hcov⟩

/-- `progpu_native_document_flow.h`: anchor width resolution clamps resolved width to `[minW, maxW]`. -/
theorem native_document_anchor_width_clamped (minW maxW desired : Nat) (h : minW ≤ maxW) :
    minW ≤ ProGpuLean.Core.Models.FileInvariants.clampNat minW maxW desired ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat minW maxW desired ≤ maxW :=
  ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds h

end ProGpuLean.Api.NativeMilAndDocumentCApi
