/-!
  # ProGpuLean.Src.ProGPUNative.Scene.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Scene.Root

def pathBoolMaxInstructions : Nat := 63

/-- Bit-packed path boolean descriptor (`PROGRAM | SIGNED | WINDING | index`) is injective for `index ≤ 63`. -/
def packPathBoolFlags (isSigned isWinding : Bool) (idx : Nat) : Nat :=
  0x80000000 + (if isSigned then 0x40000000 else 0) + (if isWinding then 0x20000000 else 0) + idx

theorem path_bool_flag_pack_injective (s1 w1 s2 w2 : Bool) (i1 i2 : Nat)
    (hi1 : i1 ≤ pathBoolMaxInstructions) (hi2 : i2 ≤ pathBoolMaxInstructions)
    (heq : packPathBoolFlags s1 w1 i1 = packPathBoolFlags s2 w2 i2) :
    s1 = s2 ∧ w1 = w2 ∧ i1 = i2 := by
  unfold packPathBoolFlags pathBoolMaxInstructions at *
  cases s1 <;> cases w1 <;> cases s2 <;> cases w2 <;> simp at heq ⊢ <;> omega

/-- Preflight path budget step in `progpu_native_semantic_render_execution.cpp`:
    charges `tileBytes` only when `isNewTile = true`, and `segCount` only when the
    `PATH_BATCH` resource has not already been shared (`isNewResource = true`). -/
def preflightPathStep (cov segs tileBytes segCount : Nat) (isNewTile isNewResource : Bool) : Nat × Nat :=
  (cov + if isNewTile then tileBytes else 0, segs + if isNewResource then segCount else 0)

/-- `progpu_native_semantic_render_execution.cpp`: replaying an already-seen path tile and
    shared `PATH_BATCH` resource leaves `(coverageBytes, segmentCount)` unchanged (preserving
    `coverageBytes ≤ maxCoverage`), while distinct new tiles strictly add `tileBytes` so
    genuinely distinct paths exceeding `maxCoverage` still fail closed. -/
theorem semantic_path_preflight_dedup_budget_invariant
    (cov segs tileBytes segCount maxCoverage : Nat) :
    preflightPathStep cov segs tileBytes segCount false false = (cov, segs) ∧
    (cov ≤ maxCoverage → (preflightPathStep cov segs tileBytes segCount false false).1 ≤ maxCoverage) ∧
    (preflightPathStep cov segs tileBytes segCount true true).1 = cov + tileBytes ∧
    (cov + tileBytes > maxCoverage → (preflightPathStep cov segs tileBytes segCount true true).1 > maxCoverage) := by
  unfold preflightPathStep
  refine ⟨by simp, ?_, by simp, ?_⟩
  · intro h; simp [h]
  · intro h; simp [h]

end ProGpuLean.Src.ProGPUNative.Scene.Root
