/-!
  # ProGpuLean.Core.Models.BlendAndColor
-/

namespace ProGpuLean.Core.Models.BlendAndColor

/-- Exact integer scaled channel in `[0, 255]` (representing `c / 255`). -/
def UNIT : Nat := 255

/-- Exact scaled product `(a * b) / 255` on `[0, 255]`. -/
def mulU (a b : Nat) : Nat := (a * b) / UNIT

/-- Premultiplied single-channel + alpha pixel. -/
structure PremulPixel where
  c : Nat -- premultiplied color channel (`0 ≤ c ≤ a ≤ 255`)
  a : Nat -- alpha channel (`0 ≤ a ≤ 255`)
  deriving Repr, DecidableEq

def PremulPixel.Valid (p : PremulPixel) : Prop :=
  p.c ≤ p.a ∧ p.a ≤ UNIT

theorem mul_u_le_left (a b : Nat) (hb : b ≤ UNIT) : mulU a b ≤ a := by
  unfold mulU UNIT at *
  have h1 : a * b ≤ 255 * a := by
    rw [Nat.mul_comm 255 a]
    exact Nat.mul_le_mul_left a hb
  exact Nat.div_le_of_le_mul h1

theorem mul_u_le_right (a b : Nat) (ha : a ≤ UNIT) : mulU a b ≤ b := by
  unfold mulU
  rw [Nat.mul_comm]
  exact mul_u_le_left b a ha

theorem mul_u_monotone (a1 a2 b : Nat) (h : a1 ≤ a2) : mulU a1 b ≤ mulU a2 b := by
  unfold mulU UNIT
  have h1 : a1 * b ≤ a2 * b := Nat.mul_le_mul_right b h
  omega

/-- Porter-Duff `SrcOver`: `out = src + dst * (1 - src.a)`. -/
def pdSrcOver (src dst : PremulPixel) : PremulPixel :=
  let invSa := UNIT - src.a
  { c := src.c + mulU dst.c invSa
    a := src.a + mulU dst.a invSa }

/-- Porter-Duff `DstOver`: `out = dst + src * (1 - dst.a)`. -/
def pdDstOver (src dst : PremulPixel) : PremulPixel :=
  pdSrcOver dst src

end ProGpuLean.Core.Models.BlendAndColor
