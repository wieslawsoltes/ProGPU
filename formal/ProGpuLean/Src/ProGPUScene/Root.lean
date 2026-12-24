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

/-- One-shot command reservation in `DrawingContext.Append` (`src/ProGPU.Scene/RenderCommand.cs`,
    PR #587): reserving `required = existing + incoming` once before appending guarantees final
    capacity covers all commands; when `existing = 0` and `capacity < incoming`, the retained
    exact allocation matches `incoming` identically. -/
def appendReservedCapacity (existing capacity incoming : Nat) : Nat :=
  let required := existing + incoming
  if capacity < required then
    if existing == 0 then required else max capacity required
  else
    capacity

theorem append_context_reserves_capacity_once (existing capacity incoming : Nat) :
    existing + incoming ≤ appendReservedCapacity existing capacity incoming ∧
    (existing = 0 → capacity < incoming → appendReservedCapacity existing capacity incoming = incoming) := by
  dsimp only [appendReservedCapacity]
  by_cases hcap : capacity < existing + incoming
  · by_cases hex : existing = 0
    · subst hex
      have hlt : capacity < incoming := by omega
      simp [hlt]
    · have hb : (existing == 0) = false := beq_false_of_ne hex
      simp [hcap, hb, hex]
      exact Nat.le_max_right _ _
  · simp [hcap]
    omega

end ProGpuLean.Src.ProGPUScene.Root
