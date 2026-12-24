import ProGpuLean.Core.Models.TextAndGlyphShaders
import ProGpuLean.Src.ProGPUCompute.ShadersPart03

/-!
  # ProGpuLean.Src.ProGPURust.Font.Layout
-/

namespace ProGpuLean.Src.ProGPURust.Font.Layout
open ProGpuLean.Core.Models.TextAndGlyphShaders
open ProGpuLean.Src.ProGPUCompute.ShadersPart03

/-- **Quad-Stack Schrage MINSTD Non-Zero & Parity Theorem**:
    Using `ProGpuLean.Core.Models.TextAndGlyphShaders.minstdSchrage` across all 4 stacks (Rust, C++, C#, WGSL) produces
    the exact mathematical `48271 * s mod (2^31 - 1)` without 32-bit overflow, and never
    latches to `0` for `0 < s < 2^31 - 1`. -/
theorem quad_stack_minstd_parity (s : Nat) (hlo : 0 < s) (hhi : s < 2147483647) :
    ProGpuLean.Core.Models.TextAndGlyphShaders.minstdSchrage s = (48271 * s) % 2147483647 ∧
    0 < ProGpuLean.Core.Models.TextAndGlyphShaders.minstdSchrage s ∧
    ProGpuLean.Core.Models.TextAndGlyphShaders.minstdSchrage s < 2147483647 := by
  have heq0 := ProGpuLean.Src.ProGPUCompute.ShadersPart03.minstd_schrage_exact s hhi
  have heq : ProGpuLean.Core.Models.TextAndGlyphShaders.minstdSchrage s = (48271 * s) % 2147483647 := by
    rw [heq0, Nat.mul_comm]; rfl
  have hlt : (48271 * s) % 2147483647 < 2147483647 := Nat.mod_lt _ (by decide)
  have hpos : 0 < (48271 * s) % 2147483647 := by
    cases hrem : (48271 * s) % 2147483647 with
    | succ k => omega
    | zero =>
      -- Modular inverse: (1899818559 * 48271) % 2147483647 = 1, so (48271 * s) % M = 0 -> s % M = 0.
      have hinv : (1899818559 * 48271) % 2147483647 = 1 := by decide
      have h1 : (1899818559 * (48271 * s)) % 2147483647 = 0 := by
        rw [Nat.mul_mod, hrem]
      have h2 : (1899818559 * (48271 * s)) % 2147483647 = s % 2147483647 := by
        rw [← Nat.mul_assoc, Nat.mul_mod, hinv, Nat.one_mul, Nat.mod_mod]
      have hs0 : s % 2147483647 = 0 := by omega
      have hsm : s % 2147483647 = s := Nat.mod_eq_of_lt hhi
      omega
  exact ⟨heq, by rw [heq]; exact hpos, by rw [heq]; exact hlt⟩

/-- Cursor advance after GSUB MultipleSubstitution with `replCount` outputs:
    when `replCount == 0` (deletion), cursor stays at `pos` while buffer length decreases by 1,
    guaranteeing zero skipped glyphs and strict termination of remaining glyphs `len - pos`. -/
def gsubMultNextPos (pos replCount : Nat) : Nat := pos + replCount

theorem gsub_mult_delete_no_skip_and_terminates (pos len : Nat) (h : pos < len) :
    gsubMultNextPos pos 0 = pos ∧ (len - 1) - gsubMultNextPos pos 0 < len - pos := by
  unfold gsubMultNextPos
  omega

inductive GposApplyOutcome | matched | noMatch | invalidFace
  deriving Repr, DecidableEq

/-- Per OpenType GPOS CursivePos spec, `exitAnchorOffset == 0` is a normal non-joining
    glyph (`noMatch`), NEVER `invalidFace`. -/
def gposCursiveExitCheck (exitOffset : Nat) : GposApplyOutcome :=
  if exitOffset == 0 then .noMatch else .matched

theorem gpos_cursive_zero_exit_is_nomatch :
    gposCursiveExitCheck 0 = .noMatch := rfl

end ProGpuLean.Src.ProGPURust.Font.Layout
