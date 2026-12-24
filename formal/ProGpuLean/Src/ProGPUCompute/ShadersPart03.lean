import ProGpuLean.Core.Models.BlendAndColor
import ProGpuLean.Core.Models.TextAndGlyphShaders
import ProGpuLean.Src.ProGPUCompute.ShadersPart02

/-!
  # ProGpuLean.Src.ProGPUCompute.ShadersPart03
-/

namespace ProGpuLean.Src.ProGPUCompute.ShadersPart03
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Core.Models.TextAndGlyphShaders
open ProGpuLean.Src.ProGPUCompute.ShadersPart02

/-- **Fixed Guarantee**: branched spotlight attenuation NEVER invokes undefined `pow` for ANY `(coneCos, spotExp)`! -/
theorem image_lighting_fixed_always_safe (coneCos spotExp : Int) :
    imageLightingSpotFixedSafe coneCos spotExp = true := by
  unfold imageLightingSpotFixedSafe powWellDefined
  split
  · rename_i h
    have hb : (decide (coneCos > 0)) = true := by simp [h]
    simp [hb]
  · rfl

/-- Box blur (`GaussianBlurHorizontal/Vertical.wgsl`, `kernelType == 1`):
    averaging `2*R + 1` valid premultiplied pixels (`c_i ≤ a_i ≤ 255`) preserves `c ≤ a ≤ 255`. -/
theorem box_blur_avg_preserves_premul (sumC sumA count : Nat)
    (hcnt : count > 0) (hle : sumC ≤ sumA) (hbound : sumA ≤ count * UNIT) :
    (sumC / count) ≤ (sumA / count) ∧ (sumA / count) ≤ UNIT := by
  refine ⟨?_, Nat.div_le_of_le_mul hbound⟩
  have h1 : sumC / count * count ≤ sumC := Nat.div_mul_le_self sumC count
  have h2 : sumC / count * count ≤ sumA := Nat.le_trans h1 hle
  exact (Nat.le_div_iff_mul_le hcnt).mpr h2

/-- `OpenTypeShaping.wgsl:216-243`: `GlyphState.ligature_component` packs:
    - `[0..15]`: `ligComp` (`< 65536`)
    - `[16..23]`: `ligCount` (`< 256`)
    - `[24..31]`: `multComp` (`< 256`) -/
def packGlyphStateLig (ligComp ligCount multComp : Nat) : Nat :=
  ligComp + 65536 * (ligCount + 256 * multComp)

def unpackLigComp (w : Nat) : Nat := w % 65536

def unpackLigCount (w : Nat) : Nat := (w / 65536) % 256

def unpackMultComp (w : Nat) : Nat := w / 16777216

theorem opentype_glyph_state_pack_roundtrip (lc ln mc : Nat)
    (hlc : lc < 65536) (hln : ln < 256) (hmc : mc < 256) :
    let w := packGlyphStateLig lc ln mc
    unpackLigComp w = lc ∧ unpackLigCount w = ln ∧ unpackMultComp w = mc ∧ w < 4294967296 := by
  unfold packGlyphStateLig unpackLigComp unpackLigCount unpackMultComp
  have h1 : (lc + 65536 * (ln + 256 * mc)) % 65536 = lc := by omega
  have h2 : (lc + 65536 * (ln + 256 * mc)) / 65536 = ln + 256 * mc := by omega
  have h3 : (lc + 65536 * (ln + 256 * mc)) / 16777216 = mc := by omega
  have h4 : lc + 65536 * (ln + 256 * mc) < 4294967296 := by omega
  refine ⟨h1, ?_, h3, h4⟩
  rw [h2]; omega

/-- Hangul algorithmic composition/decomposition (`OpenTypeShaping.wgsl:1771-1789`):
    `SBase = 0xAC00`, `LCount = 19`, `VCount = 21`, `TCount = 28`, `NCount = 588`, `SCount = 11172`. -/
def HANGUL_SBASE : Nat := 0xAC00

def HANGUL_LCOUNT : Nat := 19

def HANGUL_VCOUNT : Nat := 21

def HANGUL_TCOUNT : Nat := 28

def HANGUL_NCOUNT : Nat := 588

def HANGUL_SCOUNT : Nat := 11172

def hangulCompose (l v t : Nat) : Nat :=
  HANGUL_SBASE + (l * HANGUL_VCOUNT + v) * HANGUL_TCOUNT + t

def hangulDecompose (cp : Nat) : Nat × Nat × Nat :=
  let s := cp - HANGUL_SBASE
  (s / HANGUL_NCOUNT, (s % HANGUL_NCOUNT) / HANGUL_TCOUNT, s % HANGUL_TCOUNT)

theorem hangul_compose_decompose_roundtrip (l v t : Nat)
    (hl : l < HANGUL_LCOUNT) (hv : v < HANGUL_VCOUNT) (ht : t < HANGUL_TCOUNT) :
    hangulDecompose (hangulCompose l v t) = (l, v, t) ∧
    hangulCompose l v t < HANGUL_SBASE + HANGUL_SCOUNT := by
  simp only [hangulCompose, hangulDecompose, HANGUL_SBASE, HANGUL_LCOUNT, HANGUL_VCOUNT,
    HANGUL_TCOUNT, HANGUL_NCOUNT, HANGUL_SCOUNT, Prod.mk.injEq] at *
  refine ⟨⟨by omega, by omega, by omega⟩, by omega⟩

theorem minstd_schrage_identity :
    MINSTD_A * MINSTD_Q + MINSTD_R = MINSTD_M ∧ MINSTD_R < MINSTD_Q := by decide

/-- Direct `u32` multiplication `(state * 48271) mod 2^32` OVERFLOWS `u32` and disagrees
    with true MINSTD `(state * 48271) mod (2^31 - 1)` already at `state = 100000`! -/
theorem opentype_minstd_u32_overflow_bug :
    let state : Nat := 100000
    ((state * MINSTD_A) % 4294967296) % MINSTD_M ≠ (state * MINSTD_A) % MINSTD_M := by decide

theorem minstd_schrage_no_u32_overflow (s : Nat) (hs : s < MINSTD_M) :
    MINSTD_A * (s % MINSTD_Q) < MINSTD_M ∧
    MINSTD_R * (s / MINSTD_Q) < MINSTD_M := by
  unfold MINSTD_A MINSTD_M MINSTD_Q MINSTD_R at *
  constructor <;> omega

theorem minstd_schrage_exact (s : Nat) (hsm : s < MINSTD_M) :
    minstdSchrage s = (s * MINSTD_A) % MINSTD_M := by
  simp only [minstdSchrage]
  have hdiv : s = MINSTD_Q * (s / MINSTD_Q) + (s % MINSTD_Q) := by
    exact (Nat.div_add_mod s MINSTD_Q).symm
  have hmq : MINSTD_A * MINSTD_Q + MINSTD_R = MINSTD_M := by decide
  have ht1 : MINSTD_A * (s % MINSTD_Q) < MINSTD_M := (minstd_schrage_no_u32_overflow s hsm).1
  have ht2 : MINSTD_R * (s / MINSTD_Q) < MINSTD_M := (minstd_schrage_no_u32_overflow s hsm).2
  have hkey : s * MINSTD_A + MINSTD_R * (s / MINSTD_Q) =
      MINSTD_M * (s / MINSTD_Q) + MINSTD_A * (s % MINSTD_Q) := by
    have hs1 : s * MINSTD_A = MINSTD_A * MINSTD_Q * (s / MINSTD_Q) + MINSTD_A * (s % MINSTD_Q) := by
      calc s * MINSTD_A
          = (MINSTD_Q * (s / MINSTD_Q) + s % MINSTD_Q) * MINSTD_A := by rw [← hdiv]
        _ = MINSTD_Q * (s / MINSTD_Q) * MINSTD_A + (s % MINSTD_Q) * MINSTD_A := Nat.add_mul _ _ _
        _ = MINSTD_A * (MINSTD_Q * (s / MINSTD_Q)) + MINSTD_A * (s % MINSTD_Q) := by
            rw [Nat.mul_comm (MINSTD_Q * (s / MINSTD_Q)) MINSTD_A, Nat.mul_comm (s % MINSTD_Q) MINSTD_A]
        _ = MINSTD_A * MINSTD_Q * (s / MINSTD_Q) + MINSTD_A * (s % MINSTD_Q) := by rw [Nat.mul_assoc]
    have hcollect : MINSTD_A * MINSTD_Q * (s / MINSTD_Q) + MINSTD_R * (s / MINSTD_Q) =
        MINSTD_M * (s / MINSTD_Q) := by
      rw [← Nat.add_mul, hmq]
    omega
  split
  · rename_i hgt
    have heq : s * MINSTD_A = MINSTD_M * (s / MINSTD_Q) + (MINSTD_A * (s % MINSTD_Q) - MINSTD_R * (s / MINSTD_Q)) := by
      omega
    rw [heq, Nat.mul_add_mod]
    exact (Nat.mod_eq_of_lt (by omega)).symm
  · rename_i hle
    have hhi_pos : s / MINSTD_Q ≥ 1 := by
      cases hhi0 : s / MINSTD_Q with
      | succ k => omega
      | zero =>
        rw [hhi0] at hle
        omega
    have heq : s * MINSTD_A =
        MINSTD_M * (s / MINSTD_Q - 1) + (MINSTD_A * (s % MINSTD_Q) + MINSTD_M - MINSTD_R * (s / MINSTD_Q)) := by
      have hsub : MINSTD_M * (s / MINSTD_Q) = MINSTD_M * (s / MINSTD_Q - 1) + MINSTD_M := by
        have h1 : s / MINSTD_Q = (s / MINSTD_Q - 1) + 1 := by omega
        calc MINSTD_M * (s / MINSTD_Q)
            = MINSTD_M * ((s / MINSTD_Q - 1) + 1) := by rw [← h1]
          _ = MINSTD_M * (s / MINSTD_Q - 1) + MINSTD_M * 1 := Nat.mul_add _ _ _
          _ = MINSTD_M * (s / MINSTD_Q - 1) + MINSTD_M := by rw [Nat.mul_one]
      omega
    rw [heq, Nat.mul_add_mod]
    exact (Nat.mod_eq_of_lt (by omega)).symm

/-- `OpenTypeShaping.wgsl:2459`: Arabic joining state table has `42` entries (`state ∈ 0..6`, `jt ∈ 0..5`). -/
theorem arabic_state_table_in_bounds (state jt : Nat) (hs : state < 7) (hjt : jt < 6) :
    state * 6 + jt < 42 := by omega

/-- `Wavefront.wgsl:261`: zero-length segment (`p0 = p1`) produces `dot(ab, ab) = 0` → div-by-0. -/
def segLenSq (ax ay bx by_ : Int) : Int :=
  (bx - ax) * (bx - ax) + (by_ - ay) * (by_ - ay)

private theorem int_sq_nonneg (a : Int) : a * a ≥ 0 := by
  by_cases h : a ≥ 0
  · exact Int.mul_nonneg h h
  · have hn : -a ≥ 0 := by omega
    have hm : (-a) * (-a) ≥ 0 := Int.mul_nonneg hn hn
    rw [Int.neg_mul_neg] at hm
    exact hm

theorem seg_len_sq_zero_iff (ax ay bx by_ : Int) :
    segLenSq ax ay bx by_ = 0 ↔ ax = bx ∧ ay = by_ := by
  unfold segLenSq
  constructor
  · intro h
    have h1 : (bx - ax) * (bx - ax) ≥ 0 := int_sq_nonneg (bx - ax)
    have h2 : (by_ - ay) * (by_ - ay) ≥ 0 := int_sq_nonneg (by_ - ay)
    have hx : (bx - ax) * (bx - ax) = 0 := by omega
    have hy : (by_ - ay) * (by_ - ay) = 0 := by omega
    rcases Int.mul_eq_zero.mp hx with hdx | hdx <;>
    rcases Int.mul_eq_zero.mp hy with hdy | hdy <;> omega
  · rintro ⟨rfl, rfl⟩; simp

end ProGpuLean.Src.ProGPUCompute.ShadersPart03
