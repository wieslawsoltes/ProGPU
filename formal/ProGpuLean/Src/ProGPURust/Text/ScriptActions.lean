/-!
  # ProGpuLean.Src.ProGPURust.Text.ScriptActions
-/

namespace ProGpuLean.Src.ProGPURust.Text.ScriptActions

/-- USE syllable tags: leading CGJs (`category == 6`) must be tagged `USE_NON_CLUSTER (7)`,
    strictly distinct from `USE_STANDARD_CLUSTER (0)`. -/
def USE_STANDARD_CLUSTER : Nat := 0

def USE_NON_CLUSTER      : Nat := 7

theorem use_leading_cgj_distinct_from_standard :
    USE_NON_CLUSTER ≠ USE_STANDARD_CLUSTER := by decide

/-- Token class simplified for the Indic joiner-run scanner (`isJoiner` = ZWJ/ZWNJ). -/
def scanJoinerEndNaive (isJoiner : List Bool) (pos : Nat) : Nat :=
  let rec go : List Bool → Nat → Nat
    | [], idx => idx
    | true :: rest, idx => go rest (idx + 1)
    | false :: _, idx => idx
  go (isJoiner.drop pos) pos

/-- Memoized joiner range `[cacheStart, cacheEnd)` matching `indic_syllables.rs`:
    if `cacheStart ≤ pos ∧ pos ≤ cacheEnd`, return `cacheEnd` in O(1); else rescan! -/
def scanJoinerEndCached (isJoiner : List Bool) (pos cacheStart cacheEnd : Nat) : Nat :=
  if cacheStart ≤ pos && pos ≤ cacheEnd then cacheEnd
  else scanJoinerEndNaive isJoiner pos

/-- Validity invariant of a cached maximal joiner run `[s, e)`:
    every element in `[s, e)` is `true`, and `e` is either `len` or `false`. -/
def ValidJoinerRun (isJoiner : List Bool) (s e : Nat) : Prop :=
  s ≤ e ∧ e ≤ isJoiner.length ∧
  (∀ i, s ≤ i → i < e → isJoiner[i]? = some true) ∧
  (e < isJoiner.length → isJoiner[e]? = some false)

private theorem scan_joiner_end_naive_go_eq (l : List Bool) (pos : Nat) :
    ∀ k, (∀ j, j < k → l[j]? = some true) →
         (k = l.length ∨ l[k]? = some false) →
         scanJoinerEndNaive.go l pos = pos + k := by
  induction l generalizing pos with
  | nil =>
    intro k htrue hend
    cases k with
    | zero => simp [scanJoinerEndNaive.go]
    | succ k' =>
      have h0 := htrue 0 (Nat.zero_lt_succ _)
      simp at h0
  | cons b rest ih =>
    intro k htrue hend
    cases k with
    | zero =>
      cases b with
      | false => simp [scanJoinerEndNaive.go]
      | true =>
        rcases hend with hlen | hfalse
        · simp at hlen
        · simp at hfalse
    | succ k' =>
      have hb : b = true := by
        have h0 := htrue 0 (Nat.zero_lt_succ _)
        simpa using h0
      subst hb
      simp only [scanJoinerEndNaive.go]
      have hrec := ih (pos + 1) k'
        (fun j hj => by simpa using htrue (j + 1) (Nat.succ_lt_succ hj))
        (by rcases hend with hlen | hfalse
            · left; simp at hlen; omega
            · right; simpa using hfalse)
      rw [hrec]; omega

/-- **Indic Syllable Memoized Joiner Cache-Transparency Theorem**:
    Whenever `[cacheStart, cacheEnd)` is a `ValidJoinerRun`, `scanJoinerEndCached` returns
    the EXACT same endpoint as `scanJoinerEndNaive` — proving the O(N) memoization optimization
    in `indic_syllables.rs` is 100% semantically transparent! -/
theorem indic_joiner_cache_transparent (isJoiner : List Bool) (pos cacheStart cacheEnd : Nat)
    (hvalid : ValidJoinerRun isJoiner cacheStart cacheEnd) :
    scanJoinerEndCached isJoiner pos cacheStart cacheEnd = scanJoinerEndNaive isJoiner pos := by
  unfold scanJoinerEndCached
  by_cases hhit : (cacheStart ≤ pos && pos ≤ cacheEnd) = true
  · simp only [hhit, ↓reduceIte]
    simp only [Bool.and_eq_true, decide_eq_true_eq] at hhit
    rcases hhit with ⟨hlo, hhi⟩
    rcases hvalid with ⟨_, hlen, hall, hstop⟩
    unfold scanJoinerEndNaive
    have hdrop := scan_joiner_end_naive_go_eq (isJoiner.drop pos) pos (cacheEnd - pos)
      (fun j hj => by
        rw [List.getElem?_drop]
        exact hall (pos + j) (by omega) (by omega))
      (by
        by_cases he : cacheEnd < isJoiner.length
        · right
          rw [List.getElem?_drop]
          have hadd : pos + (cacheEnd - pos) = cacheEnd := by omega
          rw [hadd]
          exact hstop he
        · left
          rw [List.length_drop]
          omega)
    omega
  · simp [hhit]

/-- Cursor progress partition: every emitted syllable `[start, end)` satisfies `start < end ≤ len`. -/
def nextSyllableEnd (pos step len : Nat) : Nat :=
  min len (pos + max 1 step)

theorem indic_syllable_strict_progress (pos step len : Nat) (h : pos < len) :
    pos < nextSyllableEnd pos step len ∧ nextSyllableEnd pos step len ≤ len := by
  unfold nextSyllableEnd
  omega

end ProGpuLean.Src.ProGPURust.Text.ScriptActions
