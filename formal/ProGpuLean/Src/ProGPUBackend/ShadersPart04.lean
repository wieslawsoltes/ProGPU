import ProGpuLean.Core.Models.BlendAndColor
import ProGpuLean.Core.Models.EffectsAndFilters
import ProGpuLean.Core.Models.PlacementAndCoverage
import ProGpuLean.Src.ProGPUBackend.ShadersPart03

/-!
  # ProGpuLean.Src.ProGPUBackend.ShadersPart04
-/

namespace ProGpuLean.Src.ProGPUBackend.ShadersPart04
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Core.Models.EffectsAndFilters
open ProGpuLean.Core.Models.PlacementAndCoverage
open ProGpuLean.Src.ProGPUBackend.ShadersPart03

/-- EvenOdd fill rule (`fillRule == 1`): inside iff `winding` is odd. -/
def fillEvenOdd (w : Int) : Bool := w.natAbs % 2 == 1

/-- Reversing contour orientation negates winding, leaving BOTH fill rules invariant! -/
theorem fill_rules_orientation_invariant (w : Int) :
    fillNonZero (-w) = fillNonZero w ∧ fillEvenOdd (-w) = fillEvenOdd w := by
  unfold fillNonZero fillEvenOdd
  constructor
  · by_cases hw : w = 0
    · simp [hw]
    · have hnw : -w ≠ 0 := by omega
      have h1 : (-w == 0) = false := beq_false_of_ne hnw
      have h2 : (w == 0) = false := beq_false_of_ne hw
      simp [bne, h1, h2]
  · simp [Int.natAbs_neg]

/-- EvenOdd implies NonZero (every odd winding is non-zero). -/
theorem even_odd_implies_non_zero (w : Int) (h : fillEvenOdd w = true) :
    fillNonZero w = true := by
  unfold fillEvenOdd fillNonZero at *
  by_cases hw : w = 0
  · subst hw; simp at h
  · simp only [bne_iff_ne, ne_eq, hw, not_false_eq_true]

/-- `ClipCompose.wgsl`: `op = 0` intersect (`prev * node`), `op = 1` difference (`prev * (1 - node)`). -/
def clipComposeAlpha (op : Nat) (prev node : Nat) : Nat :=
  if op % 2 == 0 then mulU prev node else mulU prev (UNIT - node)

theorem clip_compose_alpha_bounded (op prev node : Nat)
    (hp : prev ≤ UNIT) (hn : node ≤ UNIT) :
    clipComposeAlpha op prev node ≤ prev ∧ clipComposeAlpha op prev node ≤ UNIT := by
  unfold clipComposeAlpha
  split
  · have h1 := mul_u_le_left prev node hn
    exact ⟨h1, Nat.le_trans h1 hp⟩
  · have h1 := mul_u_le_left prev (UNIT - node) (by unfold UNIT; omega)
    exact ⟨h1, Nat.le_trans h1 hp⟩

/-- `ClipCompose.wgsl` packs `sourceOrigin.x` in high 16 bits of `operation` and `opFlags` in low 16 bits. -/
def packClipComposeWord (flags origin : Nat) : Nat := flags + origin * 65536

def unpackClipComposeFlags (w : Nat) : Nat := w % 65536

def unpackClipComposeOrigin (w : Nat) : Nat := w / 65536

theorem clip_compose_word_roundtrip (flags origin : Nat) (hf : flags < 65536) :
    unpackClipComposeFlags (packClipComposeWord flags origin) = flags ∧
    unpackClipComposeOrigin (packClipComposeWord flags origin) = origin := by
  unfold packClipComposeWord unpackClipComposeFlags unpackClipComposeOrigin
  omega

/-- Exact integer modulo for `Repeat` (`mode = 2`) and `Reflect` (`mode = 1`) gradient spread
    on scaled `[0, 1000]` domain (`period = 1000` / `2000`). -/
def gradientSpread (mode : Nat) (t : Int) : Option Nat :=
  match mode with
  | 0 | 4 => -- Pad / Clamp
    if t ≤ 0 then some 0 else if t ≥ 1000 then some 1000 else some t.toNat
  | 1 => -- Reflect
    let m := positiveMod t 2000
    if m ≤ 1000 then some m.toNat else some (2000 - m).toNat
  | 2 => -- Repeat
    some (positiveMod t 1000).toNat
  | 3 => -- Decal (transparent outside `[0, 1000]`)
    if t < 0 ∨ t > 1000 then none else some t.toNat
  | _ =>
    if t ≤ 0 then some 0 else if t ≥ 1000 then some 1000 else some t.toNat

theorem gradient_spread_in_unit (mode : Nat) (t : Int) (out : Nat)
    (h : gradientSpread mode t = some out) : out ≤ 1000 := by
  unfold gradientSpread at h
  match mode with
  | 0 => simp only at h; split at h <;> (try split at h) <;> (injection h with hEq; omega)
  | 4 => simp only at h; split at h <;> (try split at h) <;> (injection h with hEq; omega)
  | 1 =>
    simp only at h
    have hb : 0 ≤ positiveMod t 2000 ∧ positiveMod t 2000 < 2000 := positive_mod_bounds t 2000 (by omega)
    split at h <;> (injection h with hEq; omega)
  | 2 =>
    simp only at h
    have hb : 0 ≤ positiveMod t 1000 ∧ positiveMod t 1000 < 1000 := positive_mod_bounds t 1000 (by omega)
    injection h with hEq; omega
  | 3 =>
    simp only at h
    split at h
    · contradiction
    · injection h with hEq; omega
  | mode + 5 =>
    simp only at h; split at h <;> (try split at h) <;> (injection h with hEq; omega)

/-- `RegisteredMaterialCommon.wgsl:779-789` 8×8 GDI hatch bitmask signed-safe coordinate wrap. -/
def gdiHatchCoord (x : Int) : Nat :=
  (positiveMod x 8).toNat

theorem gdi_hatch_coord_lt8 (x : Int) : gdiHatchCoord x < 8 := by
  unfold gdiHatchCoord
  have hb : 0 ≤ positiveMod x 8 ∧ positiveMod x 8 < 8 := positive_mod_bounds x 8 (by omega)
  omega



/-- **CONSTRUCTIVE COLLISION WITNESS (Why the Guard Matters!)**:
    In unguarded `placement::flags`, `Aliased + mvp=false + color=false + transfer=1`
    produces `raw = 15`, which `TextGlyphGeometryCommon.wgsl` misdecodes as
    `transfer = 0, color = true, mode = ClearType` (wrong atlas + wrong filter)! -/
theorem flags_codec_aliased_transfer_collision :
    encodeFlagsRaw false .aliased false 1 = 15 ∧
    decodeFlagsWgsl (encodeFlagsRaw false .aliased false 1) =
      { mvp := false, mode := .clearType, color := true, transfer := 0 } := by
  decide

def isValidGrayscaleTransfer (enc : Nat) : Bool := enc ≤ 78

def isValidRgbTransfer (enc : Nat) : Bool := enc == 0 || (14 ≤ enc && enc ≤ 78)

/-- `GlyphRgbComposite.wgsl:63-68` hardcodes `exponent = 0.5 + (enc - 14)/32` whenever `enc ≠ 0`.
    Proves that every valid RGB transfer code satisfies `enc = 0 ∨ 14 ≤ enc ≤ 78` (no negative numerator!). -/
theorem rgb_transfer_no_underflow (enc : Nat) (h : isValidRgbTransfer enc = true) (hne : enc ≠ 0) :
    14 ≤ enc ∧ enc ≤ 78 := by
  unfold isValidRgbTransfer at h
  simp only [Bool.or_eq_true, beq_iff_eq, Bool.and_eq_true, decide_eq_true_eq] at h
  rcases h with rfl | hrange
  · exact absurd rfl hne
  · exact hrange

/-- Exact integer/rational proof of the barycentric inverse in `TextGlyphGeometryCommon.wgsl`:
    For a quad with origin `o` and linearly independent edge vectors `e1 = (e1x, e1y)`,
    `e2 = (e2x, e2y)` with `det = e1x * e2y - e1y * e2x ≠ 0`, any point
    `p = o + u * e1 + v * e2` recovers exact `(u * det, v * det)` via the 2×2 adjugate! -/
theorem barycentric_inverse_exact (ox oy e1x e1y e2x e2y u v : Int) :
    let px := ox + u * e1x + v * e2x
    let py := oy + u * e1y + v * e2y
    let det := e1x * e2y - e1y * e2x
    let numU := (px - ox) * e2y - (py - oy) * e2x
    let numV := e1x * (py - oy) - e1y * (px - ox)
    numU = u * det ∧ numV = v * det := by
  constructor
  · have h1 : ox + u * e1x + v * e2x - ox = u * e1x + v * e2x := by omega
    have h2 : oy + u * e1y + v * e2y - oy = u * e1y + v * e2y := by omega
    rw [h1, h2]
    rw [Int.add_mul, Int.add_mul, Int.mul_sub]
    have c1 : u * e1x * e2y = u * (e1x * e2y) := Int.mul_assoc _ _ _
    have c2 : u * e1y * e2x = u * (e1y * e2x) := Int.mul_assoc _ _ _
    have c3 : v * e2x * e2y = v * e2y * e2x := by
      rw [Int.mul_assoc, Int.mul_comm e2x e2y, ← Int.mul_assoc]
    omega
  · have h1 : ox + u * e1x + v * e2x - ox = u * e1x + v * e2x := by omega
    have h2 : oy + u * e1y + v * e2y - oy = u * e1y + v * e2y := by omega
    rw [h1, h2]
    rw [Int.mul_add, Int.mul_add, Int.mul_sub]
    have c1 : e1x * (v * e2y) = v * (e1x * e2y) := by
      rw [← Int.mul_assoc, Int.mul_comm e1x v, Int.mul_assoc]
    have c2 : e1y * (v * e2x) = v * (e1y * e2x) := by
      rw [← Int.mul_assoc, Int.mul_comm e1y v, Int.mul_assoc]
    have c3 : e1x * (u * e1y) = e1y * (u * e1x) := by
      rw [← Int.mul_assoc, Int.mul_comm e1x u, Int.mul_assoc, Int.mul_comm e1x e1y,
          ← Int.mul_assoc, Int.mul_comm u e1y, Int.mul_assoc]
    omega



def I32_MAX : Int := 2147483647

def HALFPLANE_BOUND : Int := 16383

end ProGpuLean.Src.ProGPUBackend.ShadersPart04
