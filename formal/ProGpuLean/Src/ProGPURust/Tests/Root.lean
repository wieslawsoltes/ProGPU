/-!
  # ProGpuLean.Src.ProGPURust.Tests.Root
-/

namespace ProGpuLean.Src.ProGPURust.Tests.Root

-- 21. src/ProGPU.Rust/tests (`ray_tracing.rs:L73-81`)
def rgb8Luma (r g b : Nat) : Nat := (r + g + b) / 3

theorem rust_tests_ray_tracing_luma_bounds (r g b : Nat)
    (hr : r ≤ 255) (hg : g ≤ 255) (hb : b ≤ 255) :
    r + g + b ≤ 765 ∧
    rgb8Luma r g b ≤ 255 ∧
    min r (min g b) ≤ rgb8Luma r g b ∧
    rgb8Luma r g b ≤ max r (max g b) := by
  unfold rgb8Luma
  omega

end ProGpuLean.Src.ProGPURust.Tests.Root
