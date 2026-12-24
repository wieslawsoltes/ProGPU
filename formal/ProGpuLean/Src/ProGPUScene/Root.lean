/-!
  # ProGpuLean.Src.ProGPUScene.Root
-/

namespace ProGpuLean.Src.ProGPUScene.Root

/-- Exact binary32 integer range for `PathAtlasPixelMapping` (`|x| ≤ 2^23 = 8388608`). -/
def pathAtlasExactIntLimit : Nat := 8388608

theorem path_atlas_exact_f32_bound : pathAtlasExactIntLimit = 2 ^ 23 := by decide

/-- Direct single-quad rounded-rectangle fill admission (`src/ProGPU.Scene/Compositor.cs`,
    Issue #528): a single-contour (`hasInner = false`) on-screen (`offscreenDepth = 0`)
    rounded rectangle with uniform positive circular corner radius collapses to one
    analytic rounded-box SDF quad with zero shared internal triangle edges. -/
def uniformRoundedRectDirectAdmitted (hasInner : Bool) (offscreenDepth : Nat) (r0 r1 r2 r3 : Nat) : Bool :=
  !hasInner && offscreenDepth == 0 && r0 != 0 && r1 == r0 && r2 == r0 && r3 == r0

theorem direct_uniform_rounded_rect_single_quad_sound
    (hasInner : Bool) (offscreenDepth r0 r1 r2 r3 : Nat) :
    uniformRoundedRectDirectAdmitted hasInner offscreenDepth r0 r1 r2 r3 = true ↔
      hasInner = false ∧ offscreenDepth = 0 ∧ r0 ≠ 0 ∧ r1 = r0 ∧ r2 = r0 ∧ r3 = r0 := by
  cases hasInner <;> simp [uniformRoundedRectDirectAdmitted, and_assoc]

end ProGpuLean.Src.ProGPUScene.Root
