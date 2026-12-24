import ProGpuLean.Core.Models.BlendAndColor
import ProGpuLean.Src.ProGPUNative.Shaders.RootPart01

/-!
  # ProGpuLean.Src.ProGPUNative.Shaders.RootPart02
-/

namespace ProGpuLean.Src.ProGPUNative.Shaders.RootPart02
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Src.ProGPUNative.Shaders.RootPart01

/-- Linear AA coverage in `[0, scale]` matching `clamp(0.5 - dist / fw, 0, 1)`
    with fixed-point denominator `fw > 0`:
    `alpha = clamp((fw - 2 * dist) * scale / (2 * fw), 0, scale)`. -/
def linearAaCoverage (dist : Int) (fw scale : Nat) : Nat :=
  if fw == 0 then 0
  else
    let num : Int := (fw : Int) - 2 * dist
    if num ≤ 0 then 0
    else
      let raw := (num.toNat * scale) / (2 * fw)
      min scale raw

/-- 2×2 fragment quad vertical finite difference `dpdy(f)` across `yNeg` and `yPos`. -/
def quadDpdyAbs (yNeg yPos : Int) : Int :=
  (Int.ofNat yPos.natAbs) - (Int.ofNat yNeg.natAbs)

/-- Analytic unit gradient projection `dot((0, signY), (0, localDy))` before `abs()`. -/
def analyticStrokeGdy (signY localDy : Int) : Int :=
  signY * localDy

/-- Law 5: Clamped Euclidean filter width is strictly positive (`≥ fwMin`), preventing division by zero
    and guaranteeing strict `smoothstep(-0.5*fw, 0.5*fw, d)` edge ordering. -/
theorem euclid_fw_clamped_pos (fw fwMin : Nat) (hMin : 0 < fwMin) :
    0 < clampFilterWidth fw fwMin ∧
    -(clampFilterWidth fw fwMin : Int) < (clampFilterWidth fw fwMin : Int) := by
  unfold clampFilterWidth
  constructor
  · exact Nat.lt_of_lt_of_le hMin (Nat.le_max_right fw fwMin)
  · have hpos : 0 < max fw fwMin := Nat.lt_of_lt_of_le hMin (Nat.le_max_right fw fwMin)
    omega

/-- Law 6: `NativeAnalyticClipCommon.wgsl` linear AA produces exact interior coverage `scale` (`1.0`)
    whenever `2 * dist ≤ -fw` (`dist ≤ -0.5 * fw`), and stays inside `[0, scale]` everywhere. -/
theorem analytic_clip_interior_exact (dist : Int) (fw scale : Nat) (hFw : 0 < fw) :
    linearAaCoverage dist fw scale ≤ scale ∧
    (2 * dist ≤ -(fw : Int) → linearAaCoverage dist fw scale = scale) := by
  unfold linearAaCoverage
  have hne : (fw == 0) = false := by
    cases fw with
    | zero => cases hFw
    | succ n => rfl
  simp only [hne, Bool.false_eq_true, ↓reduceIte]
  constructor
  · split
    · exact Nat.zero_le scale
    · exact Nat.min_le_left scale _
  · intro hInt
    have hPos : ¬((fw : Int) - 2 * dist ≤ 0) := by omega
    simp only [hPos, ↓reduceIte]
    have hGe : 2 * fw ≤ ((fw : Int) - 2 * dist).toNat := by omega
    have hMul : 2 * fw * scale ≤ ((fw : Int) - 2 * dist).toNat * scale :=
      Nat.mul_le_mul_right scale hGe
    have hDiv : scale ≤ (((fw : Int) - 2 * dist).toNat * scale) / (2 * fw) := by
      have h2fw : 0 < 2 * fw := by omega
      exact (Nat.le_div_iff_mul_le h2fw).mpr (by rw [Nat.mul_comm]; exact hMul)
    exact Nat.min_eq_left hDiv

/-- Law 7: Formal counterexample proving `dpdy(abs(y))` collapses to `0` on odd-integer pixels
    (`yNeg = -1, yPos = +1` in half-pixel units), clamping `fw = 1` (`0.0001`) and driving
    sub-pixel strokes (`dist > 0`) to zero alpha (`NativeStroke.wgsl` bug witness). -/
theorem quad_abs_fold_vanishes_witness :
    quadDpdyAbs (-1) 1 = 0 ∧
    clampFilterWidth (quadDpdyAbs (-1) 1).natAbs 1 = 1 ∧
    linearAaCoverage 100 1 255 = 0 := by
  decide

/-- Law 8: Hoisting `dpdx/dpdy(localPos)` before `abs()` and projecting the analytic unit normal
    `(0, ±1)` preserves exact non-zero filter width `|localDy|` even across odd-integer pixels. -/
theorem analytic_grad_preserves_fw (localDy : Int) (hNz : localDy ≠ 0) :
    (analyticStrokeGdy 1 localDy).natAbs = localDy.natAbs ∧
    (analyticStrokeGdy (-1) localDy).natAbs = localDy.natAbs ∧
    0 < (analyticStrokeGdy 1 localDy).natAbs := by
  unfold analyticStrokeGdy
  refine ⟨by simp, by simp, ?_⟩
  omega

/-- Vertex shader outputs `texCoord' = texCoord * q`.
    BUGGY fragment divides by `abs(q)`: for `q < 0`, `(u * q) / |q| = -u` (sign flipped!).
    FIXED fragment preserves sign of `q`: `(u * q) / q = u`! -/
def projectiveDivideBuggy (u q : Int) : Int := (u * q) / (if q < 0 then -q else q)

def projectiveDivideFixed (u q : Int) : Int := (u * q) / q

theorem projective_q_buggy_flips_sign_when_negative :
    projectiveDivideBuggy 100 (-2) = -100 ∧ projectiveDivideFixed 100 (-2) = 100 := by decide

theorem projective_q_fixed_exact (u q : Int) (hq : q ≠ 0) :
    projectiveDivideFixed u q = u := by
  unfold projectiveDivideFixed
  exact Int.mul_ediv_cancel u hq

/-- `NativeAnalyticClipCommon.wgsl`: `count = clipPacked >> 24`, `base = clipPacked & 0xFFFFFF`. -/
def packClipRange (base count : Nat) : Nat := base + count * 16777216

def unpackClipBase (w : Nat) : Nat := w % 16777216

def unpackClipCount (w : Nat) : Nat := w / 16777216

theorem clip_range_roundtrip (base count : Nat) (hb : base < 16777216) :
    unpackClipBase (packClipRange base count) = base ∧
    unpackClipCount (packClipRange base count) = count := by
  unfold packClipRange unpackClipBase unpackClipCount
  omega

/-- `NativePathScatter.wgsl`: byte offset `at` maps to word `at / 4`, shift `(at % 4) * 8`. -/
def scatterWordIdx (byteOff : Nat) : Nat := byteOff / 4

def scatterBitShift (byteOff : Nat) : Nat := (byteOff % 4) * 8

theorem scatter_byte_bijection (byteOff : Nat) :
    scatterWordIdx byteOff * 4 + scatterBitShift byteOff / 8 = byteOff ∧
    scatterBitShift byteOff ≤ 24 := by
  unfold scatterWordIdx scatterBitShift
  omega

/-- True 1D interval overlap coverage on `[0, 255]` for two half-planes `cLeft, cRight ∈ [0, 255]`:
    `clamp(cLeft + cRight - 255, 0, 255)`. -/
def intervalOverlapCov (cLeft cRight : Nat) : Nat :=
  if cLeft + cRight ≤ UNIT then 0 else min (cLeft + cRight - UNIT) UNIT

/-- When a sliver has width `0.2` centered in a pixel (`cLeft = 0.6, cRight = 0.6`, i.e. `153, 153`),
    true overlap is `0.2` (`51`), whereas `min(153, 153) = 153` (`0.6`, 3× ghosting!). -/
theorem monotone_area_min_overestimates_subpixel_sliver :
    intervalOverlapCov 153 153 = 51 ∧ min 153 153 = 153 := by decide

theorem interval_overlap_cov_le_min (cLeft cRight : Nat) (hl : cLeft ≤ UNIT) (hr : cRight ≤ UNIT) :
    intervalOverlapCov cLeft cRight ≤ min cLeft cRight := by
  unfold intervalOverlapCov UNIT at *; split <;> omega

def HIT_RESULT_COUNT : Nat := 65

def HIT_TEXEL_COUNT : Nat := 130

def readbackResultIndex (texelIdx : Nat) : Nat := texelIdx / 2

def readbackIsOddHalf (texelIdx : Nat) : Bool := texelIdx % 2 == 1

theorem hit_test_readback_bounds (texelIdx : Nat) (h : texelIdx < HIT_TEXEL_COUNT) :
    readbackResultIndex texelIdx < HIT_RESULT_COUNT := by
  unfold readbackResultIndex HIT_TEXEL_COUNT HIT_RESULT_COUNT at *; omega

end ProGpuLean.Src.ProGPUNative.Shaders.RootPart02
