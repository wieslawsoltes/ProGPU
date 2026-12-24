import ProGpuLean.Core.Models.RasterAndBatching
import ProGpuLean.Core.Models.ShapingAndScripts
import ProGpuLean.Src.ProGPUNative.Text.Shaping

/-!
  # ProGpuLean.Src.ProGPURust.Text.NativePipeline
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativePipeline
open ProGpuLean.Core.Models.RasterAndBatching
open ProGpuLean.Core.Models.ShapingAndScripts
open ProGpuLean.Src.ProGPUNative.Text.Shaping

/-- Exact FreeType `FT_MulFix` 16.16 fixed-point scaling with symmetric rounding
    (`native_pipeline/complex/native_device/binding.rs`). -/
def ftMulFix (v s : Int) : Int :=
  let prod := v * s
  if prod ≥ 0 then (prod + 32768) / 65536
  else -((-prod + 32768) / 65536)

theorem ft_mul_fix_identity (v : Int) : ftMulFix v 65536 = v := by
  unfold ftMulFix
  by_cases hv : v * 65536 ≥ 0
  · simp only [hv, ↓reduceIte]
    have hnonneg : 0 ≤ v := by omega
    have h1 : (v * 65536 + 32768) / 65536 = v := by omega
    exact h1
  · simp only [hv, ↓reduceIte]
    have hneg : v < 0 := by omega
    have h2 : -((-(v * 65536) + 32768) / 65536) = v := by omega
    exact h2

theorem ft_mul_fix_odd_symmetry (v s : Int) :
    ftMulFix (-v) s = -(ftMulFix v s) := by
  unfold ftMulFix
  have hmul : (-v) * s = -(v * s) := Int.neg_mul v s
  rw [hmul]
  by_cases hz : v * s = 0
  · simp [hz]
  · by_cases hp : v * s > 0
    · have h1 : ¬ (0 ≤ -(v * s)) := by omega
      have h2 : 0 ≤ v * s := by omega
      simp only [ge_iff_le, h1, h2, ↓reduceIte]
      have : -(-(v * s)) = v * s := Int.neg_neg _
      rw [this]
    · have h1 : 0 ≤ -(v * s) := by omega
      have h2 : ¬ (0 ≤ v * s) := by omega
      simp only [ge_iff_le, h1, h2, ↓reduceIte]
      have : -(-((-(v * s) + 32768) / 65536)) = (-(v * s) + 32768) / 65536 := Int.neg_neg _
      rw [this]

def GLYPH_PUBLIC_FLAG_MASK   : Nat := 7             -- bits [0..3)

/-- If only public flags (`≤ 7`) occupy the low bits before Hangul tagging, clearing Hangul
    bits restores `(flags & ~7) == 0` required by `hinted_source_import_validation`. -/
theorem hangul_clear_preserves_public_flags (pubFlags hangulFeat : Nat)
    (hpub : pubFlags ≤ GLYPH_PUBLIC_FLAG_MASK) (hfeat : hangulFeat < 4) :
    clearHangulFlags (packHangulFlags pubFlags hangulFeat) ≤ GLYPH_PUBLIC_FLAG_MASK := by
  have h := hangul_flags_disjoint_and_roundtrip pubFlags hangulFeat
    (by unfold GLYPH_PUBLIC_FLAG_MASK GLYPH_HANGUL_BASE at *; omega) hfeat
  rw [h.2.1]
  exact hpub

/-- Correct combining-mark cluster merge when reordering `[dest..=idx]` in a monotone cluster
    sequence: every glyph in `[dest..=idx]` (INCLUDING `dest` itself!) receives the minimum
    cluster across `[dest..=idx]`, which equals `cs[dest]` when `cs` is already monotone. -/
def mergeReorderedRange (cs : List Nat) (dest idx : Nat) (merged : Nat) : List Nat :=
  cs.take dest ++ List.replicate (idx - dest + 1) merged ++ cs.drop (idx + 1)

private theorem replicate_monotone (n m : Nat) : IsMonotoneClusters (List.replicate n m) := by
  induction n with
  | zero => trivial
  | succ k ih =>
    cases k with
    | zero => trivial
    | succ k' => exact ⟨Nat.le_refl m, ih⟩

private theorem get_last_opt_append_nonempty {α : Type} (xs ys : List α) (hne : ys ≠ []) :
    (xs ++ ys).getLast? = ys.getLast? := by
  induction xs with
  | nil => rfl
  | cons x rest ih =>
    simp only [List.cons_append, List.getLast?_cons, ih]
    cases ys with
    | nil => contradiction
    | cons y yt =>
      rw [List.getLast?_cons]
      rfl

private theorem monotone_append (xs ys : List Nat)
    (hx : IsMonotoneClusters xs) (hy : IsMonotoneClusters ys)
    (hbridge : ∀ a b, xs.getLast? = some a → ys.head? = some b → a ≤ b) :
    IsMonotoneClusters (xs ++ ys) := by
  induction xs with
  | nil => simpa using hy
  | cons x rest ih =>
    cases rest with
    | nil =>
      cases ys with
      | nil => trivial
      | cons y ys' => exact ⟨hbridge x y rfl rfl, hy⟩
    | cons x2 rest' =>
      rcases hx with ⟨h12, htail⟩
      exact ⟨h12, ih htail (fun a b ha hb => hbridge a b (by simpa using ha) hb)⟩

/-- **Monotone Cluster Preservation Theorem (Combining-Mark Reorder)**:
    Assigning `merged` (where every prefix cluster `≤ merged` and `merged ≤` every suffix cluster)
    across the FULL closed range `[dest..=idx]` preserves `IsMonotoneClusters`!
    By contrast, the buggy CPU loop updating only `[dest+1..=idx]` breaks monotonicity `[0, 2, 1]`. -/
theorem mark_reorder_preserves_monotone (cs : List Nat) (dest idx merged : Nat)
    (hpre : IsMonotoneClusters (cs.take dest))
    (hsuf : IsMonotoneClusters (cs.drop (idx + 1)))
    (hlo : ∀ a, (cs.take dest).getLast? = some a → a ≤ merged)
    (hhi : ∀ b, (cs.drop (idx + 1)).head? = some b → merged ≤ b) :
    IsMonotoneClusters (mergeReorderedRange cs dest idx merged) := by
  unfold mergeReorderedRange
  have hrep : IsMonotoneClusters (List.replicate (idx - dest + 1) merged) :=
    replicate_monotone (idx - dest + 1) merged
  have h1 : IsMonotoneClusters (cs.take dest ++ List.replicate (idx - dest + 1) merged) := by
    apply monotone_append _ _ hpre hrep
    intro a b ha hb
    have hbeq : b = merged := by
      simp [List.replicate] at hb
      exact hb.symm
    subst hbeq
    exact hlo a ha
  apply monotone_append _ _ h1 hsuf
  intro a b ha hb
  have haeq : a = merged := by
    have hne : (List.replicate (idx - dest + 1) merged) ≠ [] := by simp [List.replicate]
    rw [get_last_opt_append_nonempty _ _ hne] at ha
    have hlast : ∀ k, (List.replicate (k + 1) merged).getLast? = some merged := by
      intro k
      induction k with
      | zero => rfl
      | succ k' ihk =>
        rw [List.replicate_succ, List.getLast?_cons, ihk]
        rfl
    rw [hlast (idx - dest)] at ha
    injection ha with ha'
    exact ha'.symm
  subst haeq
  exact hhi b hb

/-- GSUB `run_digest` refresh condition (`ordinary_stages.rs`):
    refreshing whenever `applied = true` (even if `countChanged = false` and `lookupDigest = none`)
    preserves the digest superset invariant. -/
def shouldRefreshRunDigest (countChanged applied : Bool) : Bool :=
  countChanged || applied

theorem run_digest_refreshed_on_any_mutation (countChanged : Bool) :
    shouldRefreshRunDigest countChanged true = true := by
  unfold shouldRefreshRunDigest
  simp

def STCH_MAX_RUN_GLYPHS : Nat := 256

/-- Clamped Arabic stretch (`stch`) copy count: capped BEFORE computing `overlap` & `remaining`
    so emitted glyphs NEVER exceed `256` and excess distribution is exact. -/
def stchClampedCopies (rawCopies baseGlyphs repeatingCount : Nat) : Nat :=
  min rawCopies ((STCH_MAX_RUN_GLYPHS - baseGlyphs) / repeatingCount)

theorem stch_clamped_within_256 (rawCopies baseGlyphs repeatingCount : Nat)
    (hbase : baseGlyphs ≤ STCH_MAX_RUN_GLYPHS) (_hrep : 0 < repeatingCount) :
    baseGlyphs + stchClampedCopies rawCopies baseGlyphs repeatingCount * repeatingCount ≤
      STCH_MAX_RUN_GLYPHS := by
  unfold stchClampedCopies STCH_MAX_RUN_GLYPHS at *
  have hle : min rawCopies ((256 - baseGlyphs) / repeatingCount) ≤ (256 - baseGlyphs) / repeatingCount :=
    Nat.min_le_right _ _
  have hmul : min rawCopies ((256 - baseGlyphs) / repeatingCount) * repeatingCount ≤
      ((256 - baseGlyphs) / repeatingCount) * repeatingCount :=
    Nat.mul_le_mul_right repeatingCount hle
  have hdiv : ((256 - baseGlyphs) / repeatingCount) * repeatingCount ≤ 256 - baseGlyphs :=
    Nat.div_mul_le_self (256 - baseGlyphs) repeatingCount
  omega

/-- Exact excess distribution after clamping `copies`: `overlap * total + remaining = excess`. -/
theorem stch_post_clamp_excess_conserved (excess totalReps : Nat) (_hpos : 0 < totalReps) :
    (excess / totalReps) * totalReps + (excess % totalReps) = excess := by
  have h := Nat.div_add_mod excess totalReps
  rw [Nat.mul_comm]
  exact h

/-- Exact two's-complement 32-bit signed addition overflow predicate used in SIMD kerning
    and device mark positioning: `((sum ^ a) & !(a ^ b)) < 0`. -/
def simdI32AddOverflow (a b : BitVec 32) : Bool :=
  let sum := a + b
  (((sum ^^^ a) &&& (~~~(a ^^^ b))).msb)

/-- **SIMD 32-Bit Signed Overflow Exactness Theorem**:
    `simdI32AddOverflow a b = true` if and only if the exact mathematical sum `a.toInt + b.toInt`
    falls outside signed `i32` range `[-2^31, 2^31 - 1]`. -/
theorem simd_i32_add_overflow_exact (a b : BitVec 32) :
    simdI32AddOverflow a b = true ↔
      a.toInt + b.toInt < -2147483648 ∨ a.toInt + b.toInt ≥ 2147483648 := by
  unfold simdI32AddOverflow
  simp only [BitVec.msb_and, BitVec.msb_xor, BitVec.msb_not]
  have ha := BitVec.toInt_eq_msb_cond a
  have hb := BitVec.toInt_eq_msb_cond b
  have hadd : (a + b).toNat = (a.toNat + b.toNat) % 4294967296 := BitVec.toNat_add a b
  have hna := a.isLt
  have hnb := b.isLt
  have hma : a.msb = decide (2147483648 ≤ a.toNat) := BitVec.msb_eq_decide a
  have hmb : b.msb = decide (2147483648 ≤ b.toNat) := BitVec.msb_eq_decide b
  have hms : (a + b).msb = decide (2147483648 ≤ (a + b).toNat) := BitVec.msb_eq_decide (a + b)
  cases h1 : a.msb <;> cases h2 : b.msb <;> cases h3 : (a + b).msb <;>
    simp_all <;> omega

end ProGpuLean.Src.ProGPURust.Text.NativePipeline
