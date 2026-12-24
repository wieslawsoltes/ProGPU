/-!
  # ProGpuLean.Src.ProGPUText.Bidi
-/

namespace ProGpuLean.Src.ProGPUText.Bidi

def hasOddLevel (levels : List Nat) : Bool := levels.any (fun l => l % 2 == 1)

theorem bidi_paragraph_all_even_levels_skip_reorder (levels : List Nat) :
    hasOddLevel levels = false ↔ ∀ l ∈ levels, l % 2 = 0 := by
  unfold hasOddLevel
  induction levels with
  | nil => simp
  | cons x xs ih =>
    simp only [List.any_cons, Bool.or_eq_false_iff, beq_eq_false_iff_ne, List.mem_cons, forall_eq_or_imp]
    rw [ih]
    constructor
    · rintro ⟨hx, hxs⟩; exact ⟨by omega, hxs⟩
    · rintro ⟨hx, hxs⟩; exact ⟨by omega, hxs⟩

end ProGpuLean.Src.ProGPUText.Bidi
