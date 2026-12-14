import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGPU Rust GPU & Vector Hit-Testing Public API Proofs
  Covers `src/ProGPU.Rust/src/native_scene/engine_gpu/renderer/hit_test.rs` and
  `src/ProGPU.Rust/src/vector/hit_test.rs`.
-/

namespace ProGpuLean.Api.RustHitTestApi
open ProGpuLean.Core.Models.FileInvariants

/-- `renderer/hit_test.rs`: `NativeHitQueryError::status` maps `InvalidRequest -> 1`,
    `Unsupported -> 2`, `Query -> 6`; every error variant produces a strictly non-zero status. -/
inductive NativeHitQueryErrorKind where
  | invalidRequest
  | unsupported
  | query
  deriving DecidableEq

def NativeHitQueryErrorKind.status : NativeHitQueryErrorKind → Nat
  | .invalidRequest => 1
  | .unsupported => 2
  | .query => 6

theorem rust_renderer_hit_query_error_nonzero_and_distinct (e : NativeHitQueryErrorKind) :
    e.status ≠ 0 ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [1, 2, 6] = true ∧
    (NativeHitQueryErrorKind.invalidRequest.status = 1 ∧
     NativeHitQueryErrorKind.unsupported.status = 2 ∧
     NativeHitQueryErrorKind.query.status = 6) := by
  refine ⟨?_, by decide, rfl, rfl, rfl⟩
  cases e <;> decide

/-- `renderer/hit_test.rs`: retained `UploadedIndex::matches` requires exact equality of
    scene identity, `resource_index`, and 64-bit `hash` (equivalence relation). -/
structure IndexKey where
  sceneId : Nat
  resourceIndex : Nat
  hash : Nat
  deriving DecidableEq

def indexKeyMatches (a b : IndexKey) : Bool := decide (a = b)

theorem rust_renderer_hit_index_cache_key_equiv (a b : IndexKey) :
    indexKeyMatches a a = true ∧
    indexKeyMatches a b = indexKeyMatches b a ∧
    (indexKeyMatches a b = true ↔ a = b) := by
  unfold indexKeyMatches
  refine ⟨by simp, ?_, by simp⟩
  by_cases h : a = b
  · subst h; simp
  · have h2 : b ≠ a := fun hba => h hba.symm
    simp [h, h2]

end ProGpuLean.Api.RustHitTestApi
