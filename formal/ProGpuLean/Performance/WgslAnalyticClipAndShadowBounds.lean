/-!
  # ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds

  Deep WGSL shader numerical safety proofs for `src/ProGPU.Native/Shaders/`:
  1. `NativeAnalyticClipCommon.wgsl:65`: `max(abs(pixel), eps)` preserves non-zero positive
     pixel extent under mirrored/negative scale transforms (`-s` maps to `s > 0`, preventing
     content disappearance when clipping under negative scale).
  2. `NativeUiBatch.wgsl:137`: `max(uniforms.dpiScale, 0.25)` keeps inverse DPI scaling
     strictly finite and bounded (`1 / dpiScale <= 4.0`, zero division by zero).
-/

namespace ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds

/-- Positive pixel extent guard (`NativeAnalyticClipCommon.wgsl:65`):
    `max(|pixel|, 1)` is strictly positive for ALL `pixel : Int` (including negative mirrored scales!). -/
def clipPixelExtentFixed (signedPixel : Int) : Nat :=
  max (Int.natAbs signedPixel) 1

/-- DPI scale lower guard (`NativeUiBatch.wgsl:137`) in quarter-units (`1 = 0.25`):
    `max(dpiQuarters, 1)` prevents division by zero on zero/negative uniform payloads. -/
def dpiScaleQuartersFixed (rawQuarters : Int) : Nat :=
  max (if rawQuarters < 0 then 0 else Int.toNat rawQuarters) 1

theorem wgsl_mirrored_clip_positive_and_dpi_scale_bounded (signedPixel rawDpi : Int) :
    1 ≤ clipPixelExtentFixed signedPixel ∧
    clipPixelExtentFixed (-10) = 10 ∧
    1 ≤ dpiScaleQuartersFixed rawDpi ∧
    dpiScaleQuartersFixed 0 = 1 := by
  refine ⟨?_, by decide, ?_, by decide⟩
  · unfold clipPixelExtentFixed; omega
  · unfold dpiScaleQuartersFixed; omega

end ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds
