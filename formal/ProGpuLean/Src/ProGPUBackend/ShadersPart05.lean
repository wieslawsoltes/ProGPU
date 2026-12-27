import ProGpuLean.Core.Models.RasterAndBatching
import ProGpuLean.Src.ProGPUBackend.ShadersPart04

/-!
  # ProGpuLean.Src.ProGPUBackend.ShadersPart05
-/

namespace ProGpuLean.Src.ProGPUBackend.ShadersPart05
open ProGpuLean.Core.Models.RasterAndBatching
open ProGpuLean.Src.ProGPUBackend.ShadersPart04

/-- **Exact 1/16-Grid `i32` Half-Plane Non-Overflow Theorem (`PathRasterizerCommon.wgsl:224-231`)**:
    When scaled 1/16-pixel coordinates `ax, ay, bx, by_, px, py ∈ [-16383, 16383]`,
    both cross-product terms `(bx - ax) * (py - ay)` and `(px - ax) * (by_ - ay)` have
    magnitude `≤ 32766 * 32766 = 1,073,610,756 < 2^31 - 1 = 2,147,483,647` —
    PROVING ZERO SIGNED `i32` OVERFLOW IN WGSL! -/
theorem halfplane_i32_no_overflow (ax ay bx by_ px py : Int)
    (hax : -16383 ≤ ax ∧ ax ≤ 16383) (hay : -16383 ≤ ay ∧ ay ≤ 16383)
    (hbx : -16383 ≤ bx ∧ bx ≤ 16383) (hby : -16383 ≤ by_ ∧ by_ ≤ 16383)
    (hpx : -16383 ≤ px ∧ px ≤ 16383) (hpy : -16383 ≤ py ∧ py ≤ 16383) :
    let dx := bx - ax;
    let dy := by_ - ay;
    let lhs := (px - ax) * dy;
    let rhs := dx * (py - ay);
    -I32_MAX ≤ lhs ∧ lhs ≤ I32_MAX ∧
    -I32_MAX ≤ rhs ∧ rhs ≤ I32_MAX := by
  have hbound : ∀ u v : Int, -32766 ≤ u → u ≤ 32766 → -32766 ≤ v → v ≤ 32766 →
      -I32_MAX ≤ u * v ∧ u * v ≤ I32_MAX := by
    intro u v hu1 hu2 hv1 hv2
    have h1 : u.natAbs ≤ 32766 := by omega
    have h2 : v.natAbs ≤ 32766 := by omega
    have hprod : (u * v).natAbs ≤ 32766 * 32766 := by
      rw [Int.natAbs_mul]
      exact Nat.mul_le_mul h1 h2
    have hcap : (32766 * 32766 : Nat) ≤ 2147483647 := by decide
    have hfinal : (u * v).natAbs ≤ 2147483647 := Nat.le_trans hprod hcap
    unfold I32_MAX
    omega
  refine ⟨(hbound (px - ax) (by_ - ay) (by omega) (by omega) (by omega) (by omega)).1,
          (hbound (px - ax) (by_ - ay) (by omega) (by omega) (by omega) (by omega)).2,
          (hbound (bx - ax) (py - ay) (by omega) (by omega) (by omega) (by omega)).1,
          (hbound (bx - ax) (py - ay) (by omega) (by omega) (by omega) (by omega)).2⟩

/-- Exact orientation sign equivalence for upward (`by_ > ay`) and downward (`by_ < ay`) edges:
    flipping endpoints `(a, b) ↦ (b, a)` negates the signed cross-product identically! -/
theorem halfplane_endpoint_reversal_negates_cross (ax ay bx by_ px py : Int) :
    (px - bx) * (ay - by_) - (ax - bx) * (py - by_) =
    -((px - ax) * (by_ - ay) - (bx - ax) * (py - ay)) := by
  have h1 : (px - bx) * (ay - by_) = px * ay - px * by_ - bx * ay + bx * by_ := by
    rw [Int.sub_mul, Int.mul_sub, Int.mul_sub]; omega
  have h2 : (ax - bx) * (py - by_) = ax * py - ax * by_ - bx * py + bx * by_ := by
    rw [Int.sub_mul, Int.mul_sub, Int.mul_sub]; omega
  have h3 : (px - ax) * (by_ - ay) = px * by_ - px * ay - ax * by_ + ax * ay := by
    rw [Int.sub_mul, Int.mul_sub, Int.mul_sub]; omega
  have h4 : (bx - ax) * (py - ay) = bx * py - bx * ay - ax * py + ax * ay := by
    rw [Int.sub_mul, Int.mul_sub, Int.mul_sub]; omega
  omega

def MAX_BOOLEAN_STACK_DEPTH : Nat := 16

inductive BoolOp where
  | union | intersect | difference | xor | revDifference
  deriving Repr, DecidableEq

/-- Exact mirror of `PathRasterizer.wgsl` Boolean combinators on coverage bits. -/
def evalBoolOp (op : BoolOp) (a b : Bool) : Bool :=
  match op with
  | .union         => a || b
  | .intersect     => a && b
  | .difference    => a && !b
  | .xor           => a != b
  | .revDifference => !a && b

theorem bool_op_algebra_laws (a b : Bool) :
    evalBoolOp .union a b = evalBoolOp .union b a ∧
    evalBoolOp .intersect a b = evalBoolOp .intersect b a ∧
    evalBoolOp .xor a b = evalBoolOp .xor b a ∧
    evalBoolOp .revDifference a b = evalBoolOp .difference b a ∧
    !(evalBoolOp .union a b) = evalBoolOp .intersect (!a) (!b) := by
  cases a <;> cases b <;> decide

/-- Difference-array prefix sum model of `PathRasterizer.wgsl` `tileBackdrop[0..128]`:
    adding `+w` at `yMin` and `-w` at `yMax` yields a prefix sum equal to `w` inside
    `[yMin, yMax)` and `0` everywhere else! -/
def diffDelta (yMin yMax : Nat) (w : Int) (row : Nat) : Int :=
  (if row == yMin then w else 0) + (if row == yMax then -w else 0)

def prefixSumTo (f : Nat → Int) : Nat → Int
  | 0     => f 0
  | n + 1 => prefixSumTo f n + f (n + 1)

theorem tiled_backdrop_prefix_sum_exact (yMin yMax : Nat) (w : Int) (h : yMin < yMax) (r : Nat) :
    prefixSumTo (diffDelta yMin yMax w) r =
      if yMin ≤ r && r < yMax then w else 0 := by
  induction r with
  | zero =>
    unfold prefixSumTo diffDelta
    by_cases h0 : yMin = 0
    · subst h0
      have hne : (0 == yMax) = false := by simp; omega
      simp [hne, h]
    · have h1 : (0 == yMin) = false := by simp; omega
      have h2 : (0 == yMax) = false := by simp; omega
      have h3 : ¬(yMin ≤ 0) := by omega
      simp [h1, h2, h3]
  | succ k ih =>
    simp only [prefixSumTo, ih, diffDelta]
    by_cases h1 : k + 1 = yMin
    · have ha : ¬(yMin ≤ k) := by omega
      have hne : ¬(yMin = yMax) := by omega
      simp [h1, ha, h, hne]
    · by_cases h2 : k + 1 = yMax
      · have ha : yMin ≤ k := by omega
        have hb : k < yMax := by omega
        simp [h2, ha, hb]
        omega
      · have hd1 : (k + 1 == yMin) = false := by simp; omega
        have hd2 : (k + 1 == yMax) = false := by simp; omega
        simp only [hd1, hd2, Bool.false_eq_true, ↓reduceIte, Int.add_zero]
        by_cases hlo : yMin ≤ k
        · by_cases hhi : k < yMax
          · have hhi' : k + 1 < yMax := by omega
            have hlo' : yMin ≤ k + 1 := by omega
            simp [hlo, hhi, hlo', hhi']
          · have hhi' : ¬(k + 1 < yMax) := by omega
            simp [hlo, hhi, hhi']
        · have hlo' : ¬(yMin ≤ k + 1) := by omega
          simp [hlo, hlo']

/-- **Cubic Row Winding Depends Only On The Ends (`PathRasterizerCommon.wgsl`, cubic branch of `add_segment_winding`)**:
    The shader splits a cubic at its two turning parameters into at most three parts and adds
    `+1` for a part that starts below the sample row and ends above it, `-1` for the reverse and
    nothing otherwise. `below0 .. below3` are the sides of the four part ends. The sum equals the
    crossing of the line between the two ends of the curve, whatever rounding gave the inner ends,
    so the crossings of a closed contour cancel in every sample row. -/
def cubicPartCrossing (startBelow endBelow : Bool) : Int :=
  if startBelow = endBelow then 0 else if startBelow then 1 else -1

theorem cubic_row_winding_depends_only_on_ends (below0 below1 below2 below3 : Bool) :
    cubicPartCrossing below0 below1 + cubicPartCrossing below1 below2 +
      cubicPartCrossing below2 below3 = cubicPartCrossing below0 below3 := by
  cases below0 <;> cases below1 <;> cases below2 <;> cases below3 <;> decide

end ProGpuLean.Src.ProGPUBackend.ShadersPart05
