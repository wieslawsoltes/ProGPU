import ProGpuLean.Core.Models.ShapingAndScripts

/-!
  # ProGpuLean.Src.ProGPU.Text
-/

namespace ProGpuLean.Text

/-- Witness proving the buggy `destination + 1..=index` CPU update violates `IsMonotoneClusters`. -/
theorem mark_reorder_buggy_counterexample : ¬ IsMonotoneClusters [0, 2, 1] := by
  intro h
  rcases h with ⟨_, h21, _⟩
  omega

def GSUB_MAX_NESTING_DEPTH : Nat := 64

/-- Valid GSUB Extension target type (`1..=8`, strictly forbidding self-referential `7`). -/
def gsubExtensionTargetValid (extType : Nat) : Bool :=
  1 ≤ extType && extType ≤ 8 && extType != 7

theorem gsub_extension_forbids_self_recursion :
    gsubExtensionTargetValid 7 = false := by decide

end ProGpuLean.Text
