import ProGpuLean.Core.Models.ShapingAndScripts

/-!
  # ProGpuLean.Src.ProGPUText.Root
-/

namespace ProGpuLean.Src.ProGPUText.Root
open ProGpuLean.Core.Models.ShapingAndScripts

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

/-- CFF2 `blend` stack reduction (`Cff1OutlineSource.cs:Blend`):
    given `operandCount >= count * (regions + 1)`, dropping `count * regions` region deltas
    never underflows and leaves at least `count` default values on the stack. -/
def cff2BlendRemaining (operandCount count regions : Nat) : Nat :=
  operandCount - count * regions

theorem cff2_blend_stack_pop_preserves_defaults (operandCount count regions : Nat)
    (hBound : count * (regions + 1) ≤ operandCount) :
    count * regions ≤ operandCount ∧ count ≤ cff2BlendRemaining operandCount count regions := by
  unfold cff2BlendRemaining
  have hmul : count * (regions + 1) = count * regions + count := Nat.mul_succ count regions
  omega

end ProGpuLean.Src.ProGPUText.Root
