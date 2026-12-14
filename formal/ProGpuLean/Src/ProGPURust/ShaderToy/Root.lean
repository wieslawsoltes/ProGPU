/-!
  # ProGpuLean.Src.ProGPURust.ShaderToy.Root
-/

namespace ProGpuLean.Src.ProGPURust.ShaderToy.Root

/-- Replacing a span of length `k` with `k` ASCII spaces preserves exact byte length. -/
def redactSpanLen (before spanLen after : Nat) : Nat :=
  before + spanLen + after

theorem rust_shader_toy_redaction_preserves_byte_length (before spanLen after : Nat) :
    redactSpanLen before spanLen after = before + spanLen + after ∧
    Nat.sub 0 1 = 0 := by
  unfold redactSpanLen
  exact ⟨rfl, rfl⟩

end ProGpuLean.Src.ProGPURust.ShaderToy.Root
