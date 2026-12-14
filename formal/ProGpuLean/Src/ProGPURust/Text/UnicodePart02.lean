/-!
  # ProGpuLean.Src.ProGPURust.Text.UnicodePart02
-/

namespace ProGpuLean.Src.ProGPURust.Text.UnicodePart02

/-- Paragraph-scoped isolate matching predicate (`match_isolates`): an isolate initiator
    (`LRI`/`RLI`/`FSI`) at paragraph `paraOpen` may match a `PDI` at paragraph `paraClose`
    ONLY within the same paragraph (never across `ParagraphSeparator` `B`). -/
def bidiIsolateCanPair (paraOpen paraClose : Nat) : Bool :=
  paraOpen == paraClose

theorem bidi_isolate_never_crosses_paragraph (p1 p2 : Nat) (hne : p1 ≠ p2) :
    bidiIsolateCanPair p1 p2 = false := by
  unfold bidiIsolateCanPair
  simp [hne]

/-- **UAX #9 Rule N0 NSM Propagation Model**:
    Given resolved classes indexed by sequence position, applying Rule N0 to a matched bracket
    pair `(openIdx, closeIdx)` with resolved direction `dir` updates BOTH the brackets AND every
    contiguous `NSM` run immediately following `openIdx` AND immediately following `closeIdx`. -/
def isN0Updated (openIdx closeIdx i : Nat) (isNsmAfterOpen isNsmAfterClose : Nat → Bool) : Bool :=
  i == openIdx || i == closeIdx || isNsmAfterOpen i || isNsmAfterClose i

theorem bidi_n0_updates_open_and_close_nsms (openIdx closeIdx i : Nat)
    (hOpen hClose : Nat → Bool)
    (h : i = openIdx ∨ i = closeIdx ∨ hOpen i = true ∨ hClose i = true) :
    isN0Updated openIdx closeIdx i hOpen hClose = true := by
  unfold isN0Updated
  rcases h with rfl | rfl | ho | hc
  · simp
  · simp
  · simp [ho]
  · simp [hc]

/-- Advance from `idx` past any LB9-transparent classes (`CM` / `ZWJ`) to find the next
    non-transparent source base scalar index (or `isTrans.length` at end of input). -/
def lb9NextBase (isTrans : List Bool) (idx : Nat) : Nat :=
  let rec go : List Bool → Nat → Nat
    | [], pos => pos
    | true :: rest, pos => go rest (pos + 1)
    | false :: _, pos => pos
  go (isTrans.drop idx) idx

private theorem lb9_next_base_go_bounds (l : List Bool) (pos : Nat) :
    pos ≤ lb9NextBase.go l pos ∧ lb9NextBase.go l pos ≤ pos + l.length := by
  induction l generalizing pos with
  | nil => simp [lb9NextBase.go]
  | cons b rest ih =>
    cases b with
    | false => simp [lb9NextBase.go]
    | true =>
      simp only [lb9NextBase.go, List.length_cons]
      have h := ih (pos + 1)
      omega

private theorem lb9_next_base_go_not_trans (l : List Bool) (pos : Nat) :
    lb9NextBase.go l pos < pos + l.length → l[lb9NextBase.go l pos - pos]? = some false := by
  induction l generalizing pos with
  | nil =>
    intro hlt
    simp [lb9NextBase.go] at hlt
  | cons b rest ih =>
    cases b with
    | false =>
      intro _
      simp [lb9NextBase.go]
    | true =>
      intro hlt
      simp only [lb9NextBase.go, List.length_cons] at hlt ⊢
      have hb := lb9_next_base_go_bounds rest (pos + 1)
      have hrec := ih (pos + 1) (by omega)
      have hdiff : lb9NextBase.go rest (pos + 1) - pos = (lb9NextBase.go rest (pos + 1) - (pos + 1)) + 1 := by
        omega
      rw [hdiff]
      simpa using hrec

/-- **UAX #14 LB9 Next-Base Transparency Theorem**:
    `lb9NextBase isTrans idx` ALWAYS lands either at `isTrans.length` (EOF) or at a strictly
    non-transparent scalar (`isTrans[res]? = some false`), never reading an LB9-rewritten `CM`/`ZWJ`. -/
theorem lb9_next_base_sound (isTrans : List Bool) (idx : Nat) (hidx : idx ≤ isTrans.length) :
    let res := lb9NextBase isTrans idx
    idx ≤ res ∧ res ≤ isTrans.length ∧ (res < isTrans.length → isTrans[res]? = some false) := by
  dsimp only [lb9NextBase]
  have hb := lb9_next_base_go_bounds (isTrans.drop idx) idx
  have hlen : (isTrans.drop idx).length = isTrans.length - idx := List.length_drop idx isTrans
  refine ⟨hb.1, by omega, ?_⟩
  intro hlt
  have hnt := lb9_next_base_go_not_trans (isTrans.drop idx) idx (by omega)
  rw [List.getElem?_drop] at hnt
  have heq : idx + (lb9NextBase.go (isTrans.drop idx) idx - idx) = lb9NextBase.go (isTrans.drop idx) idx := by
    omega
  rw [heq] at hnt
  exact hnt

def GRAPHEME_STAGE1_LEN    : Nat := 8704

def GRAPHEME_STAGE2_STRIDE : Nat := 128

def GRAPHEME_MAX_STAGE1    : Nat := 155

def GRAPHEME_TABLE_BYTES   : Nat := 28672

def graphemeStage1Index (cp : Nat) : Nat := cp / GRAPHEME_STAGE2_STRIDE

def graphemeStage2Index (cp stage1Val : Nat) : Nat :=
  GRAPHEME_STAGE1_LEN + stage1Val * GRAPHEME_STAGE2_STRIDE + (cp % GRAPHEME_STAGE2_STRIDE)

/-- **UAX #29 2-Stage Grapheme Table Bounds Theorem**:
    For ALL valid Unicode scalars `cp ≤ 0x10FFFF` (`1114111`) and every valid stage-1 entry
    `stage1Val ≤ 155`, both stage-1 and stage-2 lookups are strictly in-bounds of
    `grapheme_properties_16.bin` (`28,672` bytes). -/
theorem grapheme_table_in_bounds (cp stage1Val : Nat)
    (hcp : cp ≤ 1114111) (hs1 : stage1Val ≤ GRAPHEME_MAX_STAGE1) :
    graphemeStage1Index cp < GRAPHEME_STAGE1_LEN ∧
    graphemeStage2Index cp stage1Val < GRAPHEME_TABLE_BYTES := by
  unfold graphemeStage1Index graphemeStage2Index GRAPHEME_STAGE1_LEN GRAPHEME_STAGE2_STRIDE
    GRAPHEME_MAX_STAGE1 GRAPHEME_TABLE_BYTES at *
  omega

/-- UAX #15 D117 canonical composition eligibility:
    composition into `starter` requires BOTH that `starter` has `ccc == 0` (true starter,
    fixing the non-starter index-0 bug!) AND that no intervening combining mark blocked `markCcc`. -/
def nfcCanCompose (starterCcc prevCcc markCcc : Nat) : Bool :=
  (starterCcc == 0) && (prevCcc == 0 || prevCcc < markCcc)

theorem nfc_compose_requires_starter_and_unblocked (starterCcc prevCcc markCcc : Nat) :
    nfcCanCompose starterCcc prevCcc markCcc = true ↔
      starterCcc = 0 ∧ (prevCcc = 0 ∨ prevCcc < markCcc) := by
  unfold nfcCanCompose
  simp only [Bool.and_eq_true, Bool.or_eq_true, beq_iff_eq, decide_eq_true_eq]

theorem nfc_non_starter_blocks_composition (starterCcc prevCcc markCcc : Nat)
    (hne : starterCcc ≠ 0) :
    nfcCanCompose starterCcc prevCcc markCcc = false := by
  unfold nfcCanCompose
  simp [hne]

end ProGpuLean.Src.ProGPURust.Text.UnicodePart02
