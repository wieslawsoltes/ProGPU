/-!
  # ProGpuLean.Src.ProGPURust.RuntimeEffect.Root
-/

namespace ProGpuLean.Src.ProGPURust.RuntimeEffect.Root

-- 17. src/ProGPU.Rust/src/runtime_effect (`bindings.rs:L37-57`)
def runtimeUniformSizeValid (words maxI32 : Nat) : Option Nat :=
  let bytes := words * 4
  if bytes ≤ maxI32 then some bytes else none

theorem rust_runtime_effect_uniform_size_aligned4_and_bounded (words maxI32 n : Nat)
    (h : runtimeUniformSizeValid words maxI32 = some n) :
    4 ∣ n ∧ n ≤ maxI32 := by
  unfold runtimeUniformSizeValid at h
  dsimp only at h
  split at h
  · injection h with heq; subst heq
    exact ⟨⟨words, by omega⟩, by assumption⟩
  · contradiction

end ProGpuLean.Src.ProGPURust.RuntimeEffect.Root
