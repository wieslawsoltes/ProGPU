import ProGpuLean.Core.Models.BlendAndColor
import ProGpuLean.Core.Models.EffectsAndFilters
import ProGpuLean.Src.ProGPUCompute.ShadersPart01

/-!
  # ProGpuLean.Src.ProGPUBackend.ShadersPart01
-/

namespace ProGpuLean.Src.ProGPUBackend.ShadersPart01
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Core.Models.EffectsAndFilters
open ProGpuLean.Src.ProGPUCompute.ShadersPart01

/-- Porter-Duff `SrcIn`: `out = src * dst.a`. -/
def pdSrcIn (src dst : PremulPixel) : PremulPixel :=
  { c := mulU src.c dst.a, a := mulU src.a dst.a }

/-- Porter-Duff `SrcOut`: `out = src * (1 - dst.a)`. -/
def pdSrcOut (src dst : PremulPixel) : PremulPixel :=
  { c := mulU src.c (UNIT - dst.a), a := mulU src.a (UNIT - dst.a) }

/-- **Porter-Duff `DstOver` Preserves Premultiplied Invariant**. -/
theorem pd_dst_over_valid (src dst : PremulPixel) (hs : src.Valid) (hd : dst.Valid) :
    (pdDstOver src dst).Valid :=
  pd_src_over_valid dst src hd hs

/-- **Porter-Duff `SrcIn` Preserves Premultiplied Invariant**. -/
theorem pd_src_in_valid (src dst : PremulPixel) (hs : src.Valid) (hd : dst.Valid) :
    (pdSrcIn src dst).Valid := by
  rcases hs with ⟨hsc, hsa⟩
  rcases hd with ⟨_, hda⟩
  refine ⟨mul_u_monotone src.c src.a dst.a hsc, ?_⟩
  exact Nat.le_trans (mul_u_le_left src.a dst.a hda) hsa

/-- **Porter-Duff `SrcOut` Preserves Premultiplied Invariant**. -/
theorem pd_src_out_valid (src dst : PremulPixel) (hs : src.Valid) :
    (pdSrcOut src dst).Valid := by
  rcases hs with ⟨hsc, hsa⟩
  refine ⟨mul_u_monotone src.c src.a (UNIT - dst.a) hsc, ?_⟩
  have hle : UNIT - dst.a ≤ UNIT := Nat.sub_le UNIT dst.a
  exact Nat.le_trans (mul_u_le_left src.a (UNIT - dst.a) hle) hsa

/-- Exact scaled unclamped `unpremultiply(c, a) = if a == 0 then 0 else (c * 255) / a`
    (models `AdvancedBlend.wgsl:211` and `GroupBlend.wgsl:173` BEFORE hardening). -/
def unpremultiplyUnclamped (c a : Nat) : Nat :=
  if a == 0 then 0 else (c * UNIT) / a

/-- Clamped `unpremultiply(c, a) = min(255, (c * 255) / a)` (models `ImageBlend.wgsl:20`
    and hardened `AdvancedBlend.wgsl` / `GroupBlend.wgsl`). -/
def unpremultiplyClamped (c a : Nat) : Nat :=
  if a == 0 then 0 else min UNIT ((c * UNIT) / a)

/-- **Clamped `unpremultiply` Universal Unit-Cube Invariant**:
    For ALL inputs `(c, a)` (even overbright `c > a`!), `unpremultiplyClamped c a ≤ 255`! -/
theorem unpremultiply_clamped_in_unit (c a : Nat) :
    unpremultiplyClamped c a ≤ UNIT := by
  unfold unpremultiplyClamped
  split
  · exact Nat.zero_le _
  · exact Nat.min_le_left _ _

/-- On valid premultiplied pixels (`c ≤ a`), unclamped and clamped `unpremultiply` agree identically! -/
theorem unpremultiply_agree_when_valid (c a : Nat) (hca : c ≤ a) :
    unpremultiplyClamped c a = unpremultiplyUnclamped c a := by
  unfold unpremultiplyClamped unpremultiplyUnclamped
  by_cases ha : (a == 0) = true
  · simp [ha]
  · simp only [ha, Bool.false_eq_true, ↓reduceIte]
    have hapos : a > 0 := by simp at ha; omega
    have hle : (c * UNIT) / a ≤ UNIT := by
      have h1 : c * UNIT ≤ a * UNIT := Nat.mul_le_mul_right UNIT hca
      exact Nat.div_le_of_le_mul h1
    exact Nat.min_eq_right hle

/-- **HARDENING COUNTEREXAMPLE**: On an overbright premultiplied input (`c = 200, a = 100`),
    unclamped `unpremultiply` returns `510 > 255` (`2.0 > 1.0`), violating the `[0, 1]^3`
    precondition required by W3C `clip_color`! Clamped `unpremultiply` safely caps at `255`. -/
theorem unpremultiply_unclamped_exceeds_unit_on_overbright :
    unpremultiplyUnclamped 200 100 = 510 ∧
    unpremultiplyUnclamped 200 100 > UNIT ∧
    unpremultiplyClamped 200 100 = UNIT := by
  decide



inductive DispatchPriority | low | normal | high deriving DecidableEq, Repr

def DispatchPriority.code : DispatchPriority → Int
  | .low    => -10
  | .normal => 0
  | .high   => 10



/-- Exact mirror of `evaluate_rop3(code, P, S, D)` on 8-bit channels (`AdvancedBlend.wgsl:218`). -/
def rop3Bit (code pBit sBit dBit : Nat) : Nat :=
  let idx := (pBit % 2) * 4 + (sBit % 2) * 2 + (dBit % 2)
  (code / (2 ^ idx)) % 2

def evaluateRop3 (code p s d : Nat) : Nat :=
  (List.range 8).foldl (fun acc bit =>
    let pb := (p / (2 ^ bit)) % 2
    let sb := (s / (2 ^ bit)) % 2
    let db := (d / (2 ^ bit)) % 2
    acc + rop3Bit code pb sb db * (2 ^ bit)) 0

/-- Single-bit truth-table completeness for key GDI/Windows ROP3 opcodes across ALL
    8 input bit triples `(P, S, D) ∈ {0, 1}^3`! -/
theorem rop3_standard_opcodes_exact :
    ∀ p s d : Fin 2,
      rop3Bit 0x00 p.val s.val d.val = 0 ∧                          -- BLACKNESS
      rop3Bit 0xFF p.val s.val d.val = 1 ∧                          -- WHITENESS
      rop3Bit 0xCC p.val s.val d.val = s.val ∧                      -- SRCCOPY
      rop3Bit 0xAA p.val s.val d.val = d.val ∧                      -- DSTCOPY
      rop3Bit 0xF0 p.val s.val d.val = p.val ∧                      -- PATCOPY
      rop3Bit 0x55 p.val s.val d.val = 1 - d.val ∧                  -- DSTINVERT
      rop3Bit 0x33 p.val s.val d.val = 1 - s.val ∧                  -- NOTSRCCOPY
      rop3Bit 0x66 p.val s.val d.val = (s.val + d.val) % 2 ∧        -- SRCINVERT (XOR)
      rop3Bit 0x88 p.val s.val d.val = s.val * d.val ∧              -- SRCAND
      rop3Bit 0xEE p.val s.val d.val = max s.val d.val := by        -- SRCPAINT (OR)
  decide

/-- Exact mirror of `glyph_rgb_fir5(c, b, a) = (208*c + 24*b + 24*a + 128) / 256`
    from `src/ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl:16-18`. -/
def glyphRgbFir5 (c b a : Nat) : Nat :=
  (208 * c + 24 * b + 24 * a + 128) / 256

/-- Exact partition of unity: `208 + 24 + 24 = 256`. -/
theorem glyph_rgb_fir5_partition_of_unity : 208 + 24 + 24 = 256 := rfl

/-- **Constant Preservation Theorem**: Filtering a flat coverage `x` returns EXACT `x`! -/
theorem glyph_rgb_fir5_preserves_constant (x : Nat) :
    glyphRgbFir5 x x x = x := by
  unfold glyphRgbFir5
  omega

/-- **Output Range & Overflow-Freedom Theorem**:
    For all byte coverages `c, b, a ≤ 255`:
    - Numerator `≤ 65408 < 2^32` (zero `u32` overflow!)
    - Output lies strictly in `[0, 255]`! -/
theorem glyph_rgb_fir5_bounds_and_no_overflow (c b a : Nat)
    (hc : c ≤ 255) (hb : b ≤ 255) (ha : a ≤ 255) :
    208 * c + 24 * b + 24 * a + 128 ≤ 65408 ∧ glyphRgbFir5 c b a ≤ 255 := by
  unfold glyphRgbFir5
  omega

/-- **Monotonicity Theorem**: `glyph_rgb_fir5` is monotone in all three tap arguments. -/
theorem glyph_rgb_fir5_monotone (c1 c2 b1 b2 a1 a2 : Nat)
    (hc : c1 ≤ c2) (hb : b1 ≤ b2) (ha : a1 ≤ a2) :
    glyphRgbFir5 c1 b1 a1 ≤ glyphRgbFir5 c2 b2 a2 := by
  unfold glyphRgbFir5
  omega

def LAYER_EFFECT_LIGHTS_START : Nat := 6

def LAYER_EFFECT_LIGHT_STRIDE : Nat := 10

def LAYER_EFFECT_MAX_LIGHTS : Nat := 8

/-- Last vector index accessed when iterating `count` lights (`0 .. count-1`, 10 vec4s each). -/
def lightBlockEnd (count : Nat) : Nat :=
  LAYER_EFFECT_LIGHTS_START + count * LAYER_EFFECT_LIGHT_STRIDE

/-- **Clamping Light Count to `8` Guarantees Zero OOB Access on `block[88]`**! -/
theorem layer_effect_clamped_lights_in_bounds (rawCount : Nat) :
    lightBlockEnd (min rawCount LAYER_EFFECT_MAX_LIGHTS) ≤ LAYER_EFFECT_BLOCK_VECTORS := by
  unfold lightBlockEnd LAYER_EFFECT_LIGHTS_START LAYER_EFFECT_LIGHT_STRIDE
    LAYER_EFFECT_MAX_LIGHTS LAYER_EFFECT_BLOCK_VECTORS
  omega

/-- **Unclamped Bug Witness**: `count = 9` reads up to `block[95]`, overflowing `block[88]`! -/
theorem layer_effect_unclamped_lights_oob :
    lightBlockEnd 9 > LAYER_EFFECT_BLOCK_VECTORS := by decide

/-- `TargetClear.wgsl` & `TextureLayerCompositor.wgsl` premul clamping closure:
    clamping RGB & alpha to `[0, 255]` then premultiplying `(r * a) / 255` ALWAYS satisfies `Valid`. -/
theorem clamped_premul_always_valid (r a : Nat) :
    PremulPixel.Valid ⟨mulU (min r UNIT) (min a UNIT), min a UNIT⟩ := by
  refine ⟨mul_u_le_right (min r UNIT) (min a UNIT) (Nat.min_le_right r UNIT),
          Nat.min_le_right a UNIT⟩

end ProGpuLean.Src.ProGPUBackend.ShadersPart01
