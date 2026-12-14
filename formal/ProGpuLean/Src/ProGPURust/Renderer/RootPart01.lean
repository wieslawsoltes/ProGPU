import ProGpuLean.Core.Models.BlendAndColor

/-!
  # ProGpuLean.Src.ProGPURust.Renderer.RootPart01
-/

namespace ProGpuLean.Src.ProGPURust.Renderer.RootPart01
open ProGpuLean.Core.Models.BlendAndColor

/-- Porter-Duff modes using `DstAlpha` / `OneMinusDstAlpha` in `LayerBlend::fixed()`. -/
inductive R8AffectedBlend
  | dstOver | srcIn | srcOut | srcAtop | dstAtop | xorMode
  deriving Repr, DecidableEq

/-- True Porter-Duff scalar coverage blending for `R8Unorm` (where destination alpha IS `dst`). -/
def r8TrueBlend (m : R8AffectedBlend) (src dst : Nat) : Nat :=
  match m with
  | .dstOver => dst + mulU src (UNIT - dst)
  | .srcIn   => mulU src dst
  | .srcOut  => mulU src (UNIT - dst)
  | .srcAtop => mulU src dst + mulU dst (UNIT - src)
  | .dstAtop => mulU src (UNIT - dst) + mulU dst src
  | .xorMode => mulU src (UNIT - dst) + mulU dst (UNIT - src)

/-- Hardware `R8Unorm` blend when `BlendFactor::DstAlpha` evaluates to constant `1.0` (`255`)
    and `OneMinusDstAlpha` evaluates to `0.0` (`0`)! -/
def r8BuggyDstAlphaBlend (m : R8AffectedBlend) (src dst : Nat) : Nat :=
  match m with
  | .dstOver => dst + mulU src 0              -- drops src!
  | .srcIn   => mulU src UNIT                 -- ignores dst!
  | .srcOut  => mulU src 0                    -- always 0!
  | .srcAtop => mulU src UNIT + mulU dst (UNIT - src)
  | .dstAtop => mulU src 0 + mulU dst src
  | .xorMode => mulU src 0 + mulU dst (UNIT - src)

/-- **PROVEN BUG (`bounded_mask/pipeline.rs:142-146`)**: On an `R8Unorm` target (`DstAlpha ≡ 1`),
    ALL SIX `DstAlpha`-dependent Porter-Duff modes diverge from true R8 blending at `(src = 128, dst = 128)`! -/
theorem r8unorm_dst_alpha_breaks_all_6_modes (m : R8AffectedBlend) :
    r8BuggyDstAlphaBlend m 128 128 ≠ r8TrueBlend m 128 128 := by
  cases m <;> decide

end ProGpuLean.Src.ProGPURust.Renderer.RootPart01
