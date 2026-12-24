/-!
  # ProGpuLean.Src.ProGPURust.Composition.CachedPicture
-/

namespace ProGpuLean.Src.ProGPURust.Composition.CachedPicture

def acquireEnter (closed : Bool) (creating : List Nat) (key : Nat) : Option (List Nat) :=
  if closed then none
  else if creating.length ≥ 256 || creating.contains key then none
  else some (key :: creating)

theorem cached_picture_acquire_cycle_and_depth256_guard (closed : Bool) (creating : List Nat) (key : Nat)
    (next : List Nat) (h : acquireEnter closed creating key = some next) :
    closed = false ∧ next.length ≤ 256 ∧ creating.contains key = false := by
  unfold acquireEnter at h
  cases closed
  · simp only [Bool.false_eq_true, ↓reduceIte] at h
    split at h
    · cases h
    · rename_i hcond
      cases h
      simp only [Bool.or_eq_true, decide_eq_true_eq, not_or] at hcond
      refine ⟨rfl, by simp; omega, ?_⟩
      cases hc : creating.contains key
      · rfl
      · exact False.elim (hcond.2 hc)
  · simp at h

end ProGpuLean.Src.ProGPURust.Composition.CachedPicture
