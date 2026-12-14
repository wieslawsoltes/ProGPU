import ProGpuLean.Core.Models.BlendAndColor
import ProGpuLean.Core.Models.RasterAndBatching

/-!
  # ProGpuLean.Src.ProGPUCompute.ShadersPart01
-/

namespace ProGpuLean.Src.ProGPUCompute.ShadersPart01
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Core.Models.RasterAndBatching

/-- Porter-Duff `Clear`: `(0, 0)`. -/
def pdClear (_ _ : PremulPixel) : PremulPixel := ⟨0, 0⟩

/-- **Porter-Duff `SrcOver` Preserves Premultiplied Invariant (`c ≤ a ≤ 255`)**! -/
theorem pd_src_over_valid (src dst : PremulPixel) (hs : src.Valid) (hd : dst.Valid) :
    (pdSrcOver src dst).Valid := by
  rcases hs with ⟨hsc, hsa⟩
  rcases hd with ⟨hdc, hda⟩
  refine ⟨?_, ?_⟩
  · simp only [pdSrcOver]
    have hmc : mulU dst.c (UNIT - src.a) ≤ mulU dst.a (UNIT - src.a) := mul_u_monotone dst.c dst.a _ hdc
    omega
  · simp only [pdSrcOver]
    have hma : mulU dst.a (UNIT - src.a) ≤ UNIT - src.a := mul_u_le_right dst.a (UNIT - src.a) hda
    omega

/-- `SrcOver` with transparent source `(0, 0)` is the exact identity on `dst`. -/
theorem pd_src_over_transparent_src (dst : PremulPixel) (hd : dst.Valid) :
    pdSrcOver ⟨0, 0⟩ dst = dst := by
  rcases dst with ⟨dc, da⟩
  rcases hd with ⟨hdc, hda⟩
  simp only [pdSrcOver, mulU, UNIT, Nat.sub_zero, Nat.zero_add]
  have h1 : dc * 255 / 255 = dc := Nat.mul_div_cancel dc (by omega)
  have h2 : da * 255 / 255 = da := Nat.mul_div_cancel da (by omega)
  rw [h1, h2]

/-- `SrcOver` with opaque source `(c, 255)` equals `src`. -/
theorem pd_src_over_opaque_src (c : Nat) (dst : PremulPixel) :
    pdSrcOver ⟨c, UNIT⟩ dst = ⟨c, UNIT⟩ := by
  simp [pdSrcOver, mulU, UNIT]

/-- `DstOver(src, dst) = SrcOver(dst, src)` duality. -/
theorem pd_dst_over_eq_swap_src_over (src dst : PremulPixel) :
    pdDstOver src dst = pdSrcOver dst src := rfl

/-- W3C separable channel blend operators on exact `[0, 255]` straight channels. -/
def blendMultiply   (b s : Nat) : Nat := mulU b s

def blendScreen     (b s : Nat) : Nat := b + s - mulU b s

def blendDarken     (b s : Nat) : Nat := min b s

def blendLighten    (b s : Nat) : Nat := max b s

def blendDifference (b s : Nat) : Nat := if b ≥ s then b - s else s - b

def blendExclusion  (b s : Nat) : Nat := b + s - 2 * mulU b s

/-- All 6 core W3C separable blend modes are strictly commutative! -/
theorem w3c_separable_commutative (b s : Nat) :
    blendMultiply b s = blendMultiply s b ∧
    blendScreen b s = blendScreen s b ∧
    blendDarken b s = blendDarken s b ∧
    blendLighten b s = blendLighten s b ∧
    blendDifference b s = blendDifference s b ∧
    blendExclusion b s = blendExclusion s b := by
  have hm : mulU b s = mulU s b := by unfold mulU; rw [Nat.mul_comm]
  refine ⟨hm, ?_, Nat.min_comm b s, Nat.max_comm b s, ?_, ?_⟩
  · unfold blendScreen; rw [hm, Nat.add_comm]
  · unfold blendDifference; by_cases h1 : b ≥ s <;> by_cases h2 : s ≥ b <;> simp [h1, h2] <;> omega
  · unfold blendExclusion; rw [hm, Nat.add_comm]

/-- All 6 core W3C separable blend modes preserve the `[0, 255]` unit channel range! -/
theorem w3c_separable_bounds (b s : Nat) (hb : b ≤ UNIT) (hs : s ≤ UNIT) :
    blendMultiply b s ≤ UNIT ∧
    blendScreen b s ≤ UNIT ∧
    blendDarken b s ≤ UNIT ∧
    blendLighten b s ≤ UNIT ∧
    blendDifference b s ≤ UNIT ∧
    blendExclusion b s ≤ UNIT := by
  have hm1 : mulU b s ≤ b := mul_u_le_left b s hs
  have hm2 : mulU b s ≤ s := mul_u_le_right b s hb
  -- Also prove exact screen upper bound: `b + s - (b*s)/255 ≤ 255` since `(255-b)*(255-s) ≥ 0`
  have hscreen : b + s - mulU b s ≤ UNIT := by
    unfold mulU UNIT at *
    have hprod : (255 - b) * (255 - s) ≥ 0 := Nat.zero_le _
    have h1 : (b + s) * 255 ≤ 255 * 255 + b * s := by
      have hcomp : (255 - b) * 255 + b * 255 = 255 * 255 := by
        rw [← Nat.add_mul]; omega
      have hle : (255 - b) * s ≤ (255 - b) * 255 := Nat.mul_le_mul_left _ hs
      have h2 : (255 - b) * s + b * s = 255 * s := by
        rw [← Nat.add_mul]
        have hsum : 255 - b + b = 255 := by omega
        rw [hsum]
      have hcomm1 : 255 * s = s * 255 := Nat.mul_comm _ _
      rw [Nat.add_mul]
      omega
    have hdiv := Nat.div_add_mod (b * s) 255
    have hlt := Nat.mod_lt (b * s) (by omega : 255 > 0)
    -- `b * s = 255 * (b * s / 255) + mod`, so if `b + s > 255 + (b*s)/255` then `(b+s)*255 ≥ (256 + q)*255 > 255*255 + b*s`!
    apply Nat.le_of_not_lt
    intro hgt
    have hge : b + s ≥ 256 + (b * s) / 255 := by omega
    have hmul := Nat.mul_le_mul_right 255 hge
    rw [Nat.add_mul] at hmul
    have hcomm2 : (b * s) / 255 * 255 = 255 * ((b * s) / 255) := Nat.mul_comm _ _
    omega
  refine ⟨Nat.le_trans hm1 hb, hscreen, by unfold blendDarken; omega,
          by unfold blendLighten; omega, by unfold blendDifference; split <;> omega, ?_⟩
  unfold blendExclusion
  omega

/-- Identity & annihilator laws for `Multiply` and `Screen` on `[0, 255]`. -/
theorem w3c_multiply_screen_identities (b : Nat) (_hb : b ≤ UNIT) :
    blendMultiply b UNIT = b ∧ blendMultiply b 0 = 0 ∧
    blendScreen b 0 = b ∧ blendScreen b UNIT = UNIT := by
  unfold blendMultiply blendScreen mulU UNIT at *
  have h1 : b * 255 / 255 = b := Nat.mul_div_cancel b (by omega)
  simp [h1]
  omega

/-- Exact integer mirror of `ArithmeticComposite.wgsl` with `enforcePremultiplied`:
    clamps channels to `[0, 255]` and clamps `rgb ≤ a`. -/
def arithmeticCompositeClamp (r g b a : Int) (enforcePremul : Bool) : Nat × Nat × Nat × Nat :=
  let clampC (x : Int) : Nat := if x ≤ 0 then 0 else if x ≥ 255 then 255 else x.toNat
  let a' := clampC a
  let r' := clampC r
  let g' := clampC g
  let b' := clampC b
  if enforcePremul then (min r' a', min g' a', min b' a', a')
  else (r', g', b', a')

theorem arithmetic_composite_enforces_premul (r g b a : Int) :
    let (r', g', b', a') := arithmeticCompositeClamp r g b a true
    r' ≤ a' ∧ g' ≤ a' ∧ b' ≤ a' ∧ a' ≤ 255 := by
  simp only [arithmeticCompositeClamp, ↓reduceIte]
  refine ⟨Nat.min_le_right _ _, Nat.min_le_right _ _, Nat.min_le_right _ _, ?_⟩
  split
  · omega
  · split <;> omega

/-- The core exponent recurrence underlying `GaussianBlurHorizontal.wgsl:59-72`:
    starting from `E(0) = 0` and stepping `E(k+1) = E(k) + (2*k + 1)`,
    we obtain `E(k) = k^2` for ALL `k : Nat`!
    This proves `w_k = exp(-E(k) * a) = exp(-k^2 * a)` using only 2 `exp()` calls total! -/
def blurExponentRec : Nat → Nat
  | 0     => 0
  | k + 1 => blurExponentRec k + (2 * k + 1)

theorem gaussian_blur_recurrence_exact (k : Nat) :
    blurExponentRec k = k * k := by
  induction k with
  | zero => rfl
  | succ n ih =>
    simp only [blurExponentRec, ih]
    have hmul : (n + 1) * (n + 1) = n * n + 2 * n + 1 := by
      rw [Nat.add_mul, Nat.mul_add, Nat.mul_add]
      omega
    omega

/-- Horizontal packing maps pixel `x` to packed texel `x / 4` and lane `x % 4`. -/
def shadowPackTexel (x : Nat) : Nat := x / 4

def shadowPackLane (x : Nat) : Nat := x % 4

def shadowUnpackX (texel lane : Nat) : Nat := texel * 4 + lane

theorem shadow_pack_roundtrip (x : Nat) :
    shadowUnpackX (shadowPackTexel x) (shadowPackLane x) = x := by
  unfold shadowUnpackX shadowPackTexel shadowPackLane
  omega

theorem shadow_pack_lane_lt4 (x : Nat) : shadowPackLane x < 4 := by
  unfold shadowPackLane; omega

theorem shadow_pack_texel_in_bounds (x width : Nat) (hx : x < width) :
    shadowPackTexel x < (width + 3) / 4 := by
  unfold shadowPackTexel; omega

end ProGpuLean.Src.ProGPUCompute.ShadersPart01
