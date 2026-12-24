/-!
  # ProGpuLean.Src.ProGPURust.Scene.CachedPicture
-/

namespace ProGpuLean.Src.ProGPURust.Scene.CachedPicture

def visitorEnter (depth remaining : Nat) : Option Nat :=
  if depth ≥ 256 || remaining == 0 then none else some (remaining - 1)

theorem scene_dependency_visitor_bounded_termination (depth rem rem' : Nat)
    (h : visitorEnter depth rem = some rem') :
    depth < 256 ∧ rem' < rem ∧ rem' + 1 = rem := by
  unfold visitorEnter at h
  split at h
  · cases h
  · cases h
    rename_i hcond
    simp only [Bool.or_eq_true, decide_eq_true_eq, beq_iff_eq] at hcond
    omega

end ProGpuLean.Src.ProGPURust.Scene.CachedPicture
