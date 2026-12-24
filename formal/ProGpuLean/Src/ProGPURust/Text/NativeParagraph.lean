/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeParagraph
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeParagraph

structure SelRect where
  line  : Nat
  left  : Int
  right : Int
  deriving Repr, DecidableEq

/-- Canonical shared merge predicate for Pass-1 count and Pass-2 emit (matching
    `vertical/interaction.rs`): merges adjacent cluster rectangles on the same line
    whenever `next.left ≤ cur.right + tol`. -/
def selTouches (cur next : SelRect) (tol : Int) : Bool :=
  cur.line == next.line && next.left ≤ cur.right + tol

def selMerge (cur next : SelRect) : SelRect :=
  { line := cur.line, left := min cur.left next.left, right := max cur.right next.right }

/-- Pass 2: Emit merged selection rectangles using the shared `selTouches`/`selMerge` step. -/
def emitSelRectsAux (tol : Int) (cur : SelRect) : List SelRect → List SelRect
  | [] => [cur]
  | r :: rest =>
    if selTouches cur r tol then emitSelRectsAux tol (selMerge cur r) rest
    else cur :: emitSelRectsAux tol r rest

def emitSelRects (tol : Int) : List SelRect → List SelRect
  | [] => []
  | r :: rest => emitSelRectsAux tol r rest

/-- Pass 1: Count merged selection rectangles using the EXACT SAME `selTouches`/`selMerge` state! -/
def countSelRectsAux (tol : Int) (cur : SelRect) : List SelRect → Nat
  | [] => 1
  | r :: rest =>
    if selTouches cur r tol then countSelRectsAux tol (selMerge cur r) rest
    else 1 + countSelRectsAux tol r rest

def countSelRects (tol : Int) : List SelRect → Nat
  | [] => 0
  | r :: rest => countSelRectsAux tol r rest

private theorem count_sel_rects_aux_eq_emit (tol : Int) (cur : SelRect) (rs : List SelRect) :
    (emitSelRectsAux tol cur rs).length = countSelRectsAux tol cur rs := by
  induction rs generalizing cur with
  | nil => rfl
  | cons r rest ih =>
    simp only [emitSelRectsAux, countSelRectsAux]
    split
    · exact ih (selMerge cur r)
    · simp [ih r, Nat.add_comm]

/-- **Selection Count/Emit Exact Bijection Theorem**:
    When Pass 1 (`selection_count`) and Pass 2 (`selection_into`) share the exact same merge
    state `(cur.left, cur.right)`, `emit.length == count` ALWAYS holds with zero OOB panic risk! -/
theorem selection_count_eq_emit_length (tol : Int) (rs : List SelRect) :
    (emitSelRects tol rs).length = countSelRects tol rs := by
  cases rs with
  | nil => rfl
  | cons r rest => exact count_sel_rects_aux_eq_emit tol r rest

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

end ProGpuLean.Src.ProGPURust.Text.NativeParagraph
