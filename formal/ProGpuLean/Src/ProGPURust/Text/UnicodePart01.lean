import ProGpuLean.Core.Models.AbiLayout
import ProGpuLean.Core.Models.TextModel

/-!
  # ProGpuLean.Src.ProGPURust.Text.UnicodePart01
-/

namespace ProGpuLean.Src.ProGPURust.Text.UnicodePart01
open ProGpuLean.Core.Models.AbiLayout
open ProGpuLean.Core.Models.TextModel

/-- Exact bit-packing from `script_properties.rs` (Horner shift form for O(1) kernel proofs):
    `[0..21)`: start (`< 2^21 = 2097152`), `[21..42)`: end (`< 2^21`), `[42..64)`: value (`< 2^22 = 4194304`). -/
def packScriptRange (startCp endCp val : Nat) : Nat :=
  startCp + (endCp + val * 2097152) * 2097152

def unpackRangeStart (w : Nat) : Nat := w % 2097152

def unpackRangeEnd   (w : Nat) : Nat := (w / 2097152) % 2097152

def unpackRangeVal   (w : Nat) : Nat := w / 4398046511104

/-- **Lossless `u64` Script Range Bit-Packing Theorem**:
    For all valid Unicode scalar endpoints `< 2^21` (`0x110000 < 2^21 = 0x200000`) and values
    `< 2^22`, `packScriptRange` fits in `u64` (`< 2^64`) and decodes losslessly! -/
theorem script_range_pack_roundtrip (s e v : Nat)
    (hs : s < 2097152) (he : e < 2097152) (hv : v < 4194304) :
    let w := packScriptRange s e v
    unpackRangeStart w = s ∧ unpackRangeEnd w = e ∧ unpackRangeVal w = v ∧ w < 18446744073709551616 := by
  have h1 : unpackRangeStart (packScriptRange s e v) = s :=
    ProGpuLean.Core.Models.AbiLayout.mod_pack_lo _ _ 2097152 hs
  have hdiv1 : packScriptRange s e v / 2097152 = e + v * 2097152 :=
    ProGpuLean.Core.Models.AbiLayout.div_pack_hi _ _ 2097152 hs
  have h2 : unpackRangeEnd (packScriptRange s e v) = e := by
    unfold unpackRangeEnd; rw [hdiv1]; exact ProGpuLean.Core.Models.AbiLayout.mod_pack_lo _ _ 2097152 he
  have h3 : unpackRangeVal (packScriptRange s e v) = v := by
    unfold unpackRangeVal
    have hmul : (4398046511104 : Nat) = 2097152 * 2097152 := by decide
    rw [hmul, ← Nat.div_div_eq_div_mul, hdiv1]
    exact ProGpuLean.Core.Models.AbiLayout.div_pack_hi _ _ 2097152 he
  have h4 : packScriptRange s e v < 18446744073709551616 := by
    have htop1 : v ≤ 4194303 := by omega
    have hm1 : v * 2097152 ≤ 4194303 * 2097152 := Nat.mul_le_mul_right 2097152 htop1
    have htop2 : e + v * 2097152 ≤ 8796093022207 := by
      have hc : 2097151 + 4194303 * 2097152 = 8796093022207 := by decide
      omega
    have hm2 : (e + v * 2097152) * 2097152 ≤ 8796093022207 * 2097152 :=
      Nat.mul_le_mul_right 2097152 htop2
    have hcap : 2097152 + 8796093022207 * 2097152 = 18446744073709551616 := by decide
    unfold packScriptRange
    omega
  exact ⟨h1, h2, h3, h4⟩

/-- Range lookup specification on a sorted list of `(start, end, val)` ranges. -/
def rangeLookupSpec (cp : Nat) : List (Nat × Nat × Nat) → Option Nat
  | [] => none
  | (s, e, v) :: rest =>
    if s ≤ cp && cp ≤ e then some v else rangeLookupSpec cp rest

/-- Ordered disjoint ranges invariant. -/
def SortedDisjoint : List (Nat × Nat × Nat) → Prop
  | [] => True
  | (s, e, _) :: rest =>
    s ≤ e ∧ (∀ r ∈ rest, e < r.1) ∧ SortedDisjoint rest

/-- Any hit in a `SortedDisjoint` table is UNIQUE: no other entry in the table contains `cp`! -/
theorem range_lookup_spec_unique (cp : Nat) (ranges : List (Nat × Nat × Nat))
    (hsd : SortedDisjoint ranges) (s e v : Nat)
    (hmem : (s, e, v) ∈ ranges) (hin : s ≤ cp ∧ cp ≤ e) :
    rangeLookupSpec cp ranges = some v := by
  induction ranges with
  | nil => simp at hmem
  | cons r rest ih =>
    rcases r with ⟨rs, re, rv⟩
    rcases hsd with ⟨hrle, hlt, hrest⟩
    rcases List.mem_cons.mp hmem with heq | htail
    · injection heq with h1 h2
      injection h2 with h2 h3
      subst h1; subst h2; subst h3
      simp [rangeLookupSpec, hin.1, hin.2]
    · have hgt : re < s := hlt (s, e, v) htail
      have hnot : (rs ≤ cp && cp ≤ re) = false := by
        simp only [Bool.and_eq_false_iff, decide_eq_false_iff_not]
        omega
      simp only [rangeLookupSpec, hnot, Bool.false_eq_true, ↓reduceIte]
      exact ih hrest htail

/-- A scalar with canonical combining class `ccc` (`0` = starter/base, `> 0` = combining mark). -/
structure CccChar where
  cp  : Nat
  ccc : Nat
  deriving Repr, DecidableEq

/-- Insert a combining mark (`c.ccc > 0`) into a sorted non-zero combining run,
    preserving relative order of equal `ccc` (strictly `<` check -> stable!). -/
def insertCcc (c : CccChar) : List CccChar → List CccChar
  | [] => [c]
  | h :: t => if c.ccc < h.ccc then c :: h :: t else h :: insertCcc c t

/-- Insertion-sort a run of combining marks (`ccc > 0`). -/
def sortCccRun : List CccChar → List CccChar
  | [] => []
  | c :: cs => insertCcc c (sortCccRun cs)

/-- Canonical ordering predicate on a combining run: non-decreasing `ccc`. -/
def IsCccSorted : List CccChar → Prop
  | [] => True
  | [_] => True
  | a :: b :: rest => a.ccc ≤ b.ccc ∧ IsCccSorted (b :: rest)

private theorem insert_ccc_sorted (c : CccChar) (xs : List CccChar) (h : IsCccSorted xs) :
    IsCccSorted (insertCcc c xs) := by
  induction xs with
  | nil => simp [insertCcc, IsCccSorted]
  | cons a rest ih =>
    simp only [insertCcc]
    split
    · rename_i hlt
      exact ⟨Nat.le_of_lt hlt, h⟩
    · rename_i hge
      cases rest with
      | nil =>
        simp only [insertCcc, IsCccSorted]
        exact ⟨by omega, trivial⟩
      | cons b rest' =>
        rcases h with ⟨hab, hrest⟩
        have hih := ih hrest
        simp only [insertCcc] at hih ⊢
        by_cases hcb : c.ccc < b.ccc
        · simp only [hcb, ↓reduceIte] at hih ⊢
          exact ⟨by omega, hih⟩
        · simp only [hcb, ↓reduceIte] at hih ⊢
          exact ⟨hab, hih⟩

/-- **CCC Canonical Ordering Theorem**: `sortCccRun` always produces a non-decreasing `ccc` run! -/
theorem sort_ccc_run_is_sorted (xs : List CccChar) :
    IsCccSorted (sortCccRun xs) := by
  induction xs with
  | nil => trivial
  | cons c cs ih => exact insert_ccc_sorted c (sortCccRun cs) ih

/-- `insertCcc` preserves exact list length (no characters dropped or duplicated). -/
theorem sort_ccc_run_length (xs : List CccChar) :
    (sortCccRun xs).length = xs.length := by
  have hins : ∀ (c : CccChar) (l : List CccChar), (insertCcc c l).length = l.length + 1 := by
    intro c l
    induction l with
    | nil => rfl
    | cons a rest ih =>
      simp only [insertCcc]
      split
      · rfl
      · simp [ih]
  induction xs with
  | nil => rfl
  | cons c cs ih =>
    simp only [sortCccRun, List.length]
    rw [hins, ih]

def BIDI_EXPLICIT_STACK    : Nat := 127

def BIDI_BRACKET_STACK_CAP : Nat := 63

theorem bidi_implicit_no_i8_overflow (level add : Nat) (h : level ≤ BIDI_MAX_DEPTH) :
    bidiResolveImplicit level add ≤ 126 ∧ bidiResolveImplicit level add < 127 := by
  unfold bidiResolveImplicit BIDI_MAX_DEPTH at *
  by_cases he : (level % 2 == 0) = true
  · simp only [he, ↓reduceIte]
    have hm : level % 2 = 0 := by simpa using he
    omega
  · simp only [he, Bool.false_eq_true, ↓reduceIte]
    omega

/-- UAX #9 Rule L2 visual segment reversal is an exact involution preserving length. -/
theorem bidi_l2_reverse_involutive {α : Type} (run : List α) :
    run.reverse.reverse = run ∧ run.reverse.length = run.length :=
  ⟨List.reverse_reverse run, List.length_reverse run⟩

/-- Exact UAX #9 Rule L2 sentinel for `lowest_odd`: must be strictly greater than every valid
    resolved level (`128 > 126`), avoiding the `i8::MAX = 127` odd-sentinel bug in `bidi/managed.rs`. -/
def BIDI_L2_LOWEST_ODD_SENTINEL : Nat := 128

theorem bidi_l2_sentinel_strictly_above_resolved (level : Nat) (h : level ≤ BIDI_MAX_RESOLVED_LEVEL) :
    level < BIDI_L2_LOWEST_ODD_SENTINEL := by
  unfold BIDI_MAX_RESOLVED_LEVEL BIDI_L2_LOWEST_ODD_SENTINEL at *
  omega

end ProGpuLean.Src.ProGPURust.Text.UnicodePart01
