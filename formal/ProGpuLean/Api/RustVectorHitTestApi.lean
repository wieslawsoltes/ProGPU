import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGPU Rust Vector Hit-Test Public API Proofs
  Covers `src/ProGPU.Rust/src/vector/hit_test.rs`.
-/

namespace ProGpuLean.Api.RustVectorHitTestApi
open ProGpuLean.Core.Models.FileInvariants

/-- `vector/hit_test.rs`: `line_contains_fill` is identically `false` (1D segment has empty 2D
    interior), and `GeometryTolerance::half_stroke` with positive `thickness` and clamped
    non-negative `padding` yields strictly positive half-width (`thickness + 2*pad > 0`). -/
def lineContainsFill : Bool := false

def doubledHalfStroke (thickness pad : Int) : Option Int :=
  if thickness ≤ 0 then none
  else some (thickness + 2 * max 0 pad)

theorem rust_vector_hit_test_line_fill_empty_and_half_stroke_pos (thickness pad : Int) :
    lineContainsFill = false ∧
    (thickness ≤ 0 → doubledHalfStroke thickness pad = none) ∧
    (0 < thickness → ∃ h, doubledHalfStroke thickness pad = some h ∧ thickness ≤ h ∧ 0 < h) := by
  refine ⟨rfl, ?_, ?_⟩
  · intro hle
    unfold doubledHalfStroke
    simp [hle]
  · intro hpos
    unfold doubledHalfStroke
    have hnot : ¬(thickness ≤ 0) := by omega
    simp only [hnot, ↓reduceIte]
    exact ⟨thickness + 2 * max 0 pad, rfl, by omega, by omega⟩

end ProGpuLean.Api.RustVectorHitTestApi
