/-!
  # ProGpuLean.Src.ProGPURust.Effects.Root
-/

namespace ProGpuLean.Src.ProGPURust.Effects.Root

-- 10. src/ProGPU.Rust/src/effects (`gpu.rs:L194-195`)
def effectsWorkgroups16 (size : Nat) : Nat := (size + 15) / 16

theorem rust_effects_workgroup16_exact_cover (size : Nat) (h : 1 ≤ size) :
    1 ≤ effectsWorkgroups16 size ∧
    size ≤ 16 * effectsWorkgroups16 size ∧
    16 * (effectsWorkgroups16 size - 1) < size := by
  unfold effectsWorkgroups16
  omega

end ProGpuLean.Src.ProGPURust.Effects.Root
