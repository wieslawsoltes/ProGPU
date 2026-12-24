/-!
  # ProGpuLean.Src.ProGPUNative.Direct2D.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Direct2D.Root

/-- Direct2D typed scope stack (`Clip` vs `Layer`) rejects mismatched pop operations. -/
inductive D2dScope | clip | layer deriving DecidableEq, Repr

def d2dPop (expected : D2dScope) (stack : List D2dScope) : Option (List D2dScope) :=
  match stack with
  | top :: rest => if top == expected then some rest else none
  | [] => none

theorem d2d_scope_rejects_mismatch (rest : List D2dScope) :
    d2dPop .clip (.layer :: rest) = none ∧ d2dPop .layer (.clip :: rest) = none := by
  simp [d2dPop]

end ProGpuLean.Src.ProGPUNative.Direct2D.Root
