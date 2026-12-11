/-
  ProGpuLean.Shaders.EuclideanAA
  ==============================
  Phase 5 formal specifications and proofs for Euclidean linear anti-aliasing
  (`Vector.wgsl`, `NativeAnalyticClipCommon.wgsl`, `NativeSolidBox.wgsl`,
  `NativeStroke.wgsl`, `NativeVectorSolidRect.wgsl`, `NativeVectorSolidBoxFamily.wgsl`)
  and native-scene compiler / wire safety invariants (`compiler.rs`, `wire.rs`).
-/

namespace ProGpuLean.Shaders

/-- Manhattan (L1) filter width in integer-scaled derivative coordinates. -/
def l1FilterWidth (dx dy : Int) : Nat :=
  dx.natAbs + dy.natAbs

/-- Squared Euclidean (L2) filter width in integer-scaled derivative coordinates. -/
def euclidFilterWidthSq (dx dy : Int) : Nat :=
  dx.natAbs * dx.natAbs + dy.natAbs * dy.natAbs

/-- Exact axis-aligned reduction matching WGSL `select(select(length, |dx|, dy==0), |dy|, dx==0)`. -/
def axisReducedWidth (dx dy : Int) : Option Nat :=
  if dx == 0 then some dy.natAbs
  else if dy == 0 then some dx.natAbs
  else none

/-- Clamped positive filter width matching `max(fw, 0.0001)` (`fwMin = 1` in `1e-4` units). -/
def clampFilterWidth (fw fwMin : Nat) : Nat :=
  max fw fwMin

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

/-- Safe rounded-rectangle corner-radius clamp guarding against negative `hw` / `hh`. -/
def safeCornerRadiusClamp (r hw hh : Int) : Int :=
  let maxR := max 0 (min hw hh)
  if r ≤ 0 then 0 else if maxR ≤ r then maxR else r

/-- Exact glyph bounding-box scissor intersection check (physical pixels). -/
def glyphBoundsIntersectsScissor (gx gy x0 y0 x1 y1 scX0 scY0 scX1 scY1 : Int) : Bool :=
  !(gx + x1 ≤ scX0 || gx + x0 ≥ scX1 || gy + y1 ≤ scY0 || gy + y0 ≥ scY1)

/-- Coarse hardcoded 256-px margin scissor reject (proves unsoundness on large atlas tiles). -/
def coarseGlyphMarginReject (gx gy margin scX0 scY0 scX1 scY1 : Int) : Bool :=
  gx + margin ≤ scX0 || gx - margin ≥ scX1 || gy + margin ≤ scY0 || gy - margin ≥ scY1

/-- Wire record bounds safety check (`bytes.len() >= WIRE_SIZE`). -/
def wireReadSafe (bytesLen wireSize fieldOffset fieldSize : Nat) : Prop :=
  wireSize ≤ bytesLen → fieldOffset + fieldSize ≤ wireSize → fieldOffset + fieldSize ≤ bytesLen

/-- Law 1: Axis-aligned horizontal gradient (`dy = 0`) reduces Euclidean AA to exact `|dx| = L1`. -/
theorem euclid_fw_axis_x (dx : Int) :
    euclidFilterWidthSq dx 0 = dx.natAbs * dx.natAbs ∧
    l1FilterWidth dx 0 = dx.natAbs := by
  unfold euclidFilterWidthSq l1FilterWidth
  simp

/-- Law 2: Axis-aligned vertical gradient (`dx = 0`) reduces Euclidean AA to exact `|dy| = L1`. -/
theorem euclid_fw_axis_y (dy : Int) :
    euclidFilterWidthSq 0 dy = dy.natAbs * dy.natAbs ∧
    l1FilterWidth 0 dy = dy.natAbs := by
  unfold euclidFilterWidthSq l1FilterWidth
  simp

/-- Law 3: Euclidean filter width never exceeds Manhattan L1 (`L2² ≤ L1²`). -/
theorem euclid_fw_sq_le_l1_sq (dx dy : Int) :
    euclidFilterWidthSq dx dy ≤ l1FilterWidth dx dy * l1FilterWidth dx dy := by
  unfold euclidFilterWidthSq l1FilterWidth
  generalize dx.natAbs = a
  generalize dy.natAbs = b
  have h1 : (a + b) * (a + b) = a * a + a * b + (b * a + b * b) := by
    simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
  omega

/-- Law 4: Manhattan L1 never exceeds `√2 · L2` (`L1² ≤ 2 · L2²`), bounding AA narrowing ratio. -/
theorem l1_sq_le_two_euclid_fw_sq (dx dy : Int) :
    l1FilterWidth dx dy * l1FilterWidth dx dy ≤ 2 * euclidFilterWidthSq dx dy := by
  unfold euclidFilterWidthSq l1FilterWidth
  generalize dx.natAbs = a
  generalize dy.natAbs = b
  have hsq : (a + b) * (a + b) = a * a + a * b + (b * a + b * b) := by
    simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
  have hba : b * a = a * b := Nat.mul_comm b a
  have hdiff : 2 * (a * b) ≤ a * a + b * b := by
    by_cases hle : a ≤ b
    · obtain ⟨k, rfl⟩ := Nat.exists_eq_add_of_le hle
      have h1 : (a + k) * (a + k) = a * a + a * k + (k * a + k * k) := by
        simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
      have h2 : a * (a + k) = a * a + a * k := Nat.mul_add a a k
      have h3 : k * a = a * k := Nat.mul_comm k a
      omega
    · have hlt : b ≤ a := by omega
      obtain ⟨k, rfl⟩ := Nat.exists_eq_add_of_le hlt
      have h1 : (b + k) * (b + k) = b * b + b * k + (k * b + k * k) := by
        simp [Nat.mul_add, Nat.add_mul, Nat.add_assoc]; omega
      have h2 : (b + k) * b = b * b + k * b := Nat.add_mul b k b
      have h3 : k * b = b * k := Nat.mul_comm k b
      omega
  omega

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

/-- Law 9: `wire.rs` record deserialization bounds check guarantees every field read stays in bounds. -/
theorem wire_record_read_bounds_safe (bytesLen wireSize fieldOffset fieldSize : Nat) :
    wireReadSafe bytesLen wireSize fieldOffset fieldSize := by
  intro hLen hField
  omega

/-- Law 10: Guarded `safeCornerRadiusClamp` always keeps `0 ≤ cr ≤ max(0, min(hw, hh))` without
    violating `min ≤ max` even on malformed streams with negative `hw`/`hh` (witness: `hw = -1`). -/
theorem corner_radius_safe_clamp (r hw hh : Int) :
    0 ≤ safeCornerRadiusClamp r hw hh ∧
    safeCornerRadiusClamp r hw hh ≤ max 0 (min hw hh) ∧
    (min (-1 : Int) 10 < 0) := by
  unfold safeCornerRadiusClamp
  dsimp only
  refine ⟨?_, ?_, by decide⟩
  · split
    · omega
    · split <;> omega
  · split
    · omega
    · split <;> omega

/-- Law 11: `PixelBounds::from_dip_rect` margin `1/16 = 625/10000` strictly dominates the `1e-3 = 10/10000`
    axis-alignment tolerance in `compiler.rs:2924-2928`, covering all AA pixels on retroactive pad patch. -/
theorem opaque_rect_patch_margin_sound (edge rounded : Int)
    (hTol : (edge - rounded).natAbs ≤ 10) :
    edge - 625 < rounded ∧ rounded < edge + 625 := by
  omega

/-- Law 12: Hardcoded `margin = 256` glyph pre-cull falsely drops valid atlas tiles (up to `4092` px)
    whose bbox intersects the scissor, whereas exact outline-bounds pre-cull never drops an intersecting tile. -/
theorem glyph_precull_exact_vs_256_witness :
    (coarseGlyphMarginReject (-280) 50 256 0 0 100 100 = true ∧
     glyphBoundsIntersectsScissor (-280) 50 0 (-20) 300 40 0 0 100 100 = true) ∧
    (∀ gx gy x0 y0 x1 y1 scX0 scY0 scX1 scY1 : Int,
      gx + x1 > scX0 → gx + x0 < scX1 → gy + y1 > scY0 → gy + y0 < scY1 →
      glyphBoundsIntersectsScissor gx gy x0 y0 x1 y1 scX0 scY0 scX1 scY1 = true) := by
  refine ⟨by decide, ?_⟩
  intro gx gy x0 y0 x1 y1 scX0 scY0 scX1 scY1 h1 h2 h3 h4
  unfold glyphBoundsIntersectsScissor
  have b1 : decide (gx + x1 ≤ scX0) = false := by
    rw [decide_eq_false_iff_not]; omega
  have b2 : decide (gx + x0 ≥ scX1) = false := by
    rw [decide_eq_false_iff_not]; omega
  have b3 : decide (gy + y1 ≤ scY0) = false := by
    rw [decide_eq_false_iff_not]; omega
  have b4 : decide (gy + y0 ≥ scY1) = false := by
    rw [decide_eq_false_iff_not]; omega
  simp [b1, b2, b3, b4]

end ProGpuLean.Shaders
