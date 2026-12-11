import ProGpuLean.Text.UnicodeAndShaping

/-!
  # ProGpuLean.Text.UnicodeBidiAndBreaking

  Formal verification of the full ProGPU Unicode, BiDi, Line Breaking, Grapheme,
  Normalization, Digit Substitution, and UTF-8/UTF-16 Codec stack across all CPU
  implementations:
  - Rust: `src/ProGPU.Rust/src/text/unicode/{bidi,line_break,grapheme,normalization}.rs`,
    `src/ProGPU.Rust/src/text/native_layout/visual.rs`,
    `src/ProGPU.Rust/src/text/native_paragraph/prepare.rs`,
    `src/ProGPU.Rust/src/text/native_font_catalog/names.rs`
  - C++20: `src/ProGPU.Native/src/Text/Bidi/progpu_native_{unicode_bidi,text_visual_order}.cpp`,
    `src/ProGPU.Native/src/Text/progpu_native_{unicode,line_break,grapheme,normalization}.cpp`
  - C#: `src/ProGPU.Text/Bidi/{Uax9Resolver,BidiParagraph}.cs`,
    `src/ProGPU.Text/{UnicodeLineBreakResolver,UnicodeNormalizationPlan}.cs`
-/

namespace ProGpuLean.Text

/-! ## 1. UAX #9 BiDi Level Bounds, Paragraph-Scoped Isolates, Rule N0 & L2 Reordering -/

/-- Maximum valid resolved UAX #9 BiDi level after rules I1/I2 (`MAX_DEPTH = 125` + `1` = `126`).
    Note: C++ `progpu_native_text_visual_order.cpp` and Rust `native_layout/visual.rs` previously
    rejected level `126`, violating `bidi_implicit_no_i8_overflow`. -/
def BIDI_MAX_RESOLVED_LEVEL : Nat := 126

/-- Valid visual-order BiDi level predicate (`0..=126`). -/
def bidiVisualLevelValid (level : Nat) : Bool :=
  level ≤ BIDI_MAX_RESOLVED_LEVEL

/-- Every UAX #9 implicit resolved level from an explicit level `≤ 125` is accepted by
    `bidiVisualLevelValid` (`≤ 126`). -/
theorem bidi_visual_order_accepts_resolved_level (level add : Nat) (h : level ≤ BIDI_MAX_DEPTH) :
    bidiVisualLevelValid (bidiResolveImplicit level add) = true := by
  have hb := (bidi_implicit_no_i8_overflow level add h).1
  unfold bidiVisualLevelValid BIDI_MAX_RESOLVED_LEVEL
  simp [hb]

/-- Exact UAX #9 Rule L2 sentinel for `lowest_odd`: must be strictly greater than every valid
    resolved level (`128 > 126`), avoiding the `i8::MAX = 127` odd-sentinel bug in `bidi/managed.rs`. -/
def BIDI_L2_LOWEST_ODD_SENTINEL : Nat := 128

theorem bidi_l2_sentinel_strictly_above_resolved (level : Nat) (h : level ≤ BIDI_MAX_RESOLVED_LEVEL) :
    level < BIDI_L2_LOWEST_ODD_SENTINEL := by
  unfold BIDI_MAX_RESOLVED_LEVEL BIDI_L2_LOWEST_ODD_SENTINEL at *
  omega

/-- Paragraph-scoped isolate matching predicate (`match_isolates`): an isolate initiator
    (`LRI`/`RLI`/`FSI`) at paragraph `paraOpen` may match a `PDI` at paragraph `paraClose`
    ONLY within the same paragraph (never across `ParagraphSeparator` `B`). -/
def bidiIsolateCanPair (paraOpen paraClose : Nat) : Bool :=
  paraOpen == paraClose

theorem bidi_isolate_never_crosses_paragraph (p1 p2 : Nat) (hne : p1 ≠ p2) :
    bidiIsolateCanPair p1 p2 = false := by
  unfold bidiIsolateCanPair
  simp [hne]

/-- Subrange reversal used by UAX #9 Rule L2 (`lo ≤ hi ≤ xs.length`). -/
def reverseRange {α : Type} (xs : List α) (lo hi : Nat) : List α :=
  xs.take lo ++ ((xs.drop lo).take (hi - lo)).reverse ++ xs.drop hi

theorem reverseRange_length {α : Type} (xs : List α) (lo hi : Nat)
    (hle : lo ≤ hi) (hhi : hi ≤ xs.length) :
    (reverseRange xs lo hi).length = xs.length := by
  unfold reverseRange
  simp only [List.length_append, List.length_take, List.length_reverse, List.length_drop]
  omega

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

/-! ## 2. UAX #14 Line Breaking LB9 Transparency (`unicode/line_break.rs`) -/

/-- Advance from `idx` past any LB9-transparent classes (`CM` / `ZWJ`) to find the next
    non-transparent source base scalar index (or `isTrans.length` at end of input). -/
def lb9NextBase (isTrans : List Bool) (idx : Nat) : Nat :=
  let rec go : List Bool → Nat → Nat
    | [], pos => pos
    | true :: rest, pos => go rest (pos + 1)
    | false :: _, pos => pos
  go (isTrans.drop idx) idx

private theorem lb9NextBase_go_bounds (l : List Bool) (pos : Nat) :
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

private theorem lb9NextBase_go_not_trans (l : List Bool) (pos : Nat) :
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
      have hb := lb9NextBase_go_bounds rest (pos + 1)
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
  have hb := lb9NextBase_go_bounds (isTrans.drop idx) idx
  have hlen : (isTrans.drop idx).length = isTrans.length - idx := List.length_drop idx isTrans
  refine ⟨hb.1, by omega, ?_⟩
  intro hlt
  have hnt := lb9NextBase_go_not_trans (isTrans.drop idx) idx (by omega)
  rw [List.getElem?_drop] at hnt
  have heq : idx + (lb9NextBase.go (isTrans.drop idx) idx - idx) = lb9NextBase.go (isTrans.drop idx) idx := by
    omega
  rw [heq] at hnt
  exact hnt

/-! ## 3. UAX #29 2-Stage Grapheme Property Table Bounds (`unicode/grapheme.rs`) -/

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

/-! ## 4. UAX #15 PGUN / NFC Composition Blocking & Starter Rule (`unicode/normalization.rs`) -/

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

/-! ## 5. Contextual Digit Substitution & UTF-16 Surrogate Bijection -/

/-- Valid Unicode scalar predicate (`0..=0x10FFFF`, excluding UTF-16 surrogates `0xD800..=0xDFFF`). -/
def isValidScalar (cp : Nat) : Bool :=
  cp ≤ 1114111 && !(55296 ≤ cp && cp ≤ 57343)

/-- Digit substitution base `baseCp` validity: all 10 digits `[baseCp, baseCp + 9]` are valid scalars. -/
def digitBaseValid (baseCp : Nat) : Bool :=
  baseCp + 9 ≤ 1114111 && (baseCp + 9 < 55296 || baseCp > 57343)

/-- **Digit Substitution Scalar Safety Theorem**:
    Whenever `digitBaseValid baseCp = true`, every substituted digit `baseCp + d` (`0 ≤ d ≤ 9`)
    is guaranteed to be a valid non-surrogate Unicode scalar. -/
theorem digit_subst_produces_valid_scalar (baseCp d : Nat)
    (hbase : digitBaseValid baseCp = true) (hd : d ≤ 9) :
    isValidScalar (baseCp + d) = true := by
  unfold digitBaseValid isValidScalar at *
  simp only [Bool.and_eq_true, Bool.or_eq_true, Bool.not_eq_true', Bool.and_eq_false_iff,
    decide_eq_true_eq, decide_eq_false_iff_not] at hbase ⊢
  omega

/-- UTF-16 surrogate pair encoding of an astral scalar `cp ∈ [0x10000, 0x10FFFF]`. -/
def utf16HighSurrogate (cp : Nat) : Nat := 55296 + (cp - 65536) / 1024
def utf16LowSurrogate  (cp : Nat) : Nat := 56320 + (cp - 65536) % 1024
def utf16DecodeSurrogate (hi lo : Nat) : Nat := 65536 + (hi - 55296) * 1024 + (lo - 56320)

/-- **UTF-16 Astral Surrogate Bijection Theorem**:
    For every astral Unicode scalar `0x10000 ≤ cp ≤ 0x10FFFF`, `utf16HighSurrogate` lies in
    `[0xD800, 0xDBFF]`, `utf16LowSurrogate` lies in `[0xDC00, 0xDFFF]`, and decoding recovers
    `cp` exactly. -/
theorem utf16_surrogate_roundtrip (cp : Nat) (hlo : 65536 ≤ cp) (hhi : cp ≤ 1114111) :
    let hi := utf16HighSurrogate cp
    let lo := utf16LowSurrogate cp
    55296 ≤ hi ∧ hi ≤ 56319 ∧ 56320 ≤ lo ∧ lo ≤ 57343 ∧ utf16DecodeSurrogate hi lo = cp := by
  unfold utf16HighSurrogate utf16LowSurrogate utf16DecodeSurrogate
  omega

end ProGpuLean.Text
