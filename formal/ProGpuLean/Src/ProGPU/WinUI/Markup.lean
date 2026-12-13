/-!
  # ProGpuLean.Src.ProGPU.WinUI.Markup
-/

namespace ProGpuLean.WinUI.Markup

def evalCondXaml (posResult isNegated : Bool) : Bool :=
  if isNegated then !posResult else posResult

theorem conditional_xaml_negation_duality_and_empty_eval (p : Bool) :
    evalCondXaml p true = !(evalCondXaml p false) ∧
    evalCondXaml false false = false ∧
    evalCondXaml false true = true := by
  cases p <;> decide

end ProGpuLean.WinUI.Markup
