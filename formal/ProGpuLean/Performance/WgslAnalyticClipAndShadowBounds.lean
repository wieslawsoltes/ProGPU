/-!
  # ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds

  Deep WGSL shader numerical & dispatch-bound proofs (`src/ProGPU.Native/Shaders/`):
  1. `NativeAnalyticClipCommon.wgsl:65`: `max(abs(pixel), eps)` preserves non-zero positive
     pixel extent under mirrored/negative scale transforms (`-s` maps to `s > 0`, preventing
     content disappearance when clipping under negative scale!).
  2. `DropShadow.wgsl:27`: `clamp(radius, 0, 128)` caps 2D kernel taps at `(2 * 128 + 1)^2 = 66,049`
     (eliminating unbounded GPU loop TDR timeouts on huge blur radii).
-/

namespace ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds

def dropShadowMaxRadius : Nat := 128

/-- Positive pixel extent guard (`NativeAnalyticClipCommon.wgsl:65`):
    `max(|pixel|, 1)` is strictly positive for ALL `pixel : Int` (including negative mirrored scales!). -/
def clipPixelExtentFixed (signedPixel : Int) : Nat :=
  max (Int.natAbs signedPixel) 1

/-- Bounded 2D drop-shadow kernel tap count (`DropShadow.wgsl:27`):
    clamping blur radius to `[0, 128]` bounds taps to `≤ 257^2 = 66,049`. -/
def dropShadowTapsFixed (rawRadius : Int) : Nat :=
  let r := min (if rawRadius < 0 then 0 else Int.toNat rawRadius) dropShadowMaxRadius
  (2 * r + 1) * (2 * r + 1)

theorem wgsl_mirrored_clip_positive_and_drop_shadow_bounded (signedPixel rawRadius : Int) :
    1 ≤ clipPixelExtentFixed signedPixel ∧
    clipPixelExtentFixed (-10) = 10 ∧
    dropShadowTapsFixed rawRadius ≤ 66049 := by
  refine ⟨?_, by decide, ?_⟩
  · unfold clipPixelExtentFixed; omega
  · dsimp only [dropShadowTapsFixed, dropShadowMaxRadius]
    have hr : min (if rawRadius < 0 then 0 else rawRadius.toNat) 128 ≤ 128 := Nat.min_le_right _ _
    have h2 : 2 * min (if rawRadius < 0 then 0 else rawRadius.toNat) 128 + 1 ≤ 257 := by omega
    have hm := Nat.mul_le_mul h2 h2
    omega

end ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds
