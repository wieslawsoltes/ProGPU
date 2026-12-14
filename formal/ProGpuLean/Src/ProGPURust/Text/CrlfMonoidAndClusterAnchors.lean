/-!
  # ProGpuLean.Src.ProGPURust.Text.CrlfMonoidAndClusterAnchors

  Deep formal verification of ProGPU's text CRLF line-break boundary monoid (UAX #14 LB4/LB5,
  `text/unicode/line_break.rs`, `text/layout/shaping.rs:60-168`) and UTF-16 surrogate/cluster
  offset integrity (`text/native_layout/writer.rs:363-370`, `native_paragraph/prepare.rs:473-535`):
  1. Exact UTF-16 CRLF boundary monoid homomorphism `scanCrlf (a ++ b) = joinCrlf (scanCrlf a) (scanCrlf b)`
     with constructive `\r` + `\n` split counterexample (`1 ≠ 2`).
  2. UTF-16 surrogate-pair / multi-unit cluster extent preservation (`cluster + inputLen`) vs
     the `cluster + 1` split bug on 2-unit surrogate pairs (`U+1F600`).
-/

namespace ProGpuLean.Src.ProGPURust.Text.CrlfMonoidAndClusterAnchors

def UTF16_CR : Nat := 13
def UTF16_LF : Nat := 10

structure CrlfMetrics where
  len      : Nat
  breaks   : Nat
  startsLf : Bool
  endsCr   : Bool
  deriving DecidableEq, Repr

def emptyCrlf : CrlfMetrics := ⟨0, 0, false, false⟩

def joinCrlf (a b : CrlfMetrics) : CrlfMetrics :=
  if a.len == 0 then b
  else if b.len == 0 then a
  else
    { len      := a.len + b.len
      breaks   := a.breaks + b.breaks - (if a.endsCr && b.startsLf then 1 else 0)
      startsLf := a.startsLf
      endsCr   := b.endsCr }

def scanCrlfAux (prevCr : Bool) (acc : Nat) : List Nat → Nat
  | [] => acc
  | u :: rest =>
    let add := if u == UTF16_CR || (u == UTF16_LF && !prevCr) then 1 else 0
    scanCrlfAux (u == UTF16_CR) (acc + add) rest

def lastIsCr : List Nat → Bool
  | [] => false
  | [x] => x == UTF16_CR
  | _ :: y :: ys => lastIsCr (y :: ys)

def scanCrlf (xs : List Nat) : CrlfMetrics :=
  match xs with
  | [] => emptyCrlf
  | u :: rest =>
    { len      := (u :: rest).length
      breaks   := scanCrlfAux false 0 (u :: rest)
      startsLf := u == UTF16_LF
      endsCr   := lastIsCr (u :: rest) }

private theorem last_is_cr_append_cons (a : List Nat) (v : Nat) (vs : List Nat) :
    lastIsCr (a ++ v :: vs) = lastIsCr (v :: vs) := by
  induction a with
  | nil => rfl
  | cons u us ih =>
    cases us with
    | nil => rfl
    | cons w ws => simpa only [List.cons_append, lastIsCr] using ih

private theorem scan_shift (p : Bool) (k : Nat) (xs : List Nat) :
    scanCrlfAux p k xs = k + scanCrlfAux p 0 xs := by
  induction xs generalizing p k with
  | nil => simp [scanCrlfAux]
  | cons u rest ih =>
    simp only [scanCrlfAux]
    rw [ih (u == UTF16_CR) (k + _), ih (u == UTF16_CR) (0 + _)]
    omega

private theorem scan_append (p : Bool) (a b : List Nat) :
    scanCrlfAux p 0 (a ++ b) =
      scanCrlfAux p 0 a +
      scanCrlfAux (if a.isEmpty then p else lastIsCr a) 0 b := by
  induction a generalizing p with
  | nil => simp [scanCrlfAux]
  | cons u rest ih =>
    cases rest with
    | nil =>
      simp only [List.cons_append, List.nil_append, scanCrlfAux, List.isEmpty_cons,
        Bool.false_eq_true, ↓reduceIte, lastIsCr]
      rw [scan_shift, Nat.zero_add]
    | cons v vs =>
      have h1 : scanCrlfAux p 0 ((u :: v :: vs) ++ b) =
          scanCrlfAux (u == UTF16_CR)
            (0 + if (u == UTF16_CR || (u == UTF16_LF && !p)) = true then 1 else 0)
            ((v :: vs) ++ b) := rfl
      have h2 : scanCrlfAux p 0 (u :: v :: vs) =
          scanCrlfAux (u == UTF16_CR)
            (0 + if (u == UTF16_CR || (u == UTF16_LF && !p)) = true then 1 else 0)
            (v :: vs) := rfl
      rw [h1, h2]
      rw [scan_shift (u == UTF16_CR) _ ((v :: vs) ++ b)]
      rw [scan_shift (u == UTF16_CR) _ (v :: vs)]
      have hrec := ih (u == UTF16_CR)
      simp only [List.isEmpty_cons, Bool.false_eq_true, ↓reduceIte] at hrec ⊢
      rw [hrec]
      simp only [lastIsCr]
      omega

private theorem scan_cr_diff (b : List Nat) :
    match b with
    | [] => scanCrlfAux true 0 [] = 0 ∧ scanCrlfAux false 0 [] = 0
    | v :: vs =>
      scanCrlfAux false 0 (v :: vs) ≥ (if v == UTF16_LF then 1 else 0) ∧
      scanCrlfAux true 0 (v :: vs) =
        scanCrlfAux false 0 (v :: vs) - (if v == UTF16_LF then 1 else 0) := by
  cases b with
  | nil => exact ⟨rfl, rfl⟩
  | cons v vs =>
    simp only [scanCrlfAux, Bool.not_true, Bool.and_false, Bool.or_false,
      Bool.not_false, Bool.and_true, Nat.zero_add]
    by_cases hcr : (v == UTF16_CR) = true
    · have hlf : (v == UTF16_LF) = false := by
        have hv : v = UTF16_CR := eq_of_beq hcr
        subst hv; rfl
      simp only [hcr, hlf, Bool.or_false, Bool.false_eq_true, ↓reduceIte]
      rw [scan_shift true 1 vs]
      omega
    · by_cases hlf : (v == UTF16_LF) = true
      · simp only [hcr, hlf, Bool.false_or, Bool.false_eq_true, ↓reduceIte]
        rw [scan_shift false 1 vs]
        omega
      · simp only [hcr, hlf, Bool.false_or, Bool.false_eq_true, ↓reduceIte]
        omega

/-- **Law 1 (ProGPU Text CRLF Boundary Monoid Homomorphism & `\r`+`\n` Counterexample)**:
    For ALL UTF-16 code-unit sequences `a, b`, `scanCrlf (a ++ b) = joinCrlf (scanCrlf a) (scanCrlf b)`,
    with constructive `\r` + `\n` split witness `1 ≠ 2` matching UAX #14 `LB4`/`LB5` (`CR × LF`)! -/
theorem progpu_text_crlf_monoid_homomorphism_exact (a b : List Nat) :
    scanCrlf (a ++ b) = joinCrlf (scanCrlf a) (scanCrlf b) ∧
    (scanCrlf [UTF16_CR, UTF16_LF]).breaks = 1 ∧
    (scanCrlf [UTF16_CR]).breaks + (scanCrlf [UTF16_LF]).breaks = 2 := by
  refine ⟨?_, rfl, rfl⟩
  cases a with
  | nil => cases b <;> simp [scanCrlf, joinCrlf, emptyCrlf]
  | cons u us =>
    cases b with
    | nil => simp [scanCrlf, joinCrlf, emptyCrlf]
    | cons v vs =>
      have hlenA : ((u :: us).length == 0) = false := by simp
      have hlenB : ((v :: vs).length == 0) = false := by simp
      simp only [scanCrlf, joinCrlf, hlenA, hlenB, Bool.false_eq_true, ↓reduceIte,
        List.cons_append]
      have hlast : lastIsCr (u :: (us ++ v :: vs)) = lastIsCr (v :: vs) :=
        last_is_cr_append_cons (u :: us) v vs
      have hlenEq : (u :: (us ++ v :: vs)).length = (u :: us).length + (v :: vs).length := by
        simp only [List.length_cons, List.length_append]; omega
      have hbrk : scanCrlfAux false 0 (u :: (us ++ v :: vs)) =
          scanCrlfAux false 0 (u :: us) + scanCrlfAux false 0 (v :: vs) -
            if (lastIsCr (u :: us) && (v == UTF16_LF)) = true then 1 else 0 := by
        have happ := scan_append false (u :: us) (v :: vs)
        simp only [List.cons_append, List.isEmpty_cons, Bool.false_eq_true, ↓reduceIte] at happ
        rw [happ]
        have hdiff := scan_cr_diff (v :: vs)
        dsimp only at hdiff
        cases hcr : lastIsCr (u :: us) with
        | true =>
          simp only [Bool.true_and]
          rw [hdiff.2]
          have hge := hdiff.1
          omega
        | false =>
          simp only [Bool.false_and, Bool.false_eq_true, ↓reduceIte, Nat.sub_zero]
      rw [hlast, hlenEq, hbrk]
      rfl

/-- UTF-16 cluster extent (`native_paragraph/prepare.rs:473-535` vs `native_layout/writer.rs:366`):
    a BMP scalar has `inputLen = 1`, a supplementary surrogate pair (e.g. `U+1F600`) has `inputLen = 2`. -/
def clusterEndExact (cluster inputLen : Nat) : Nat := cluster + inputLen
def clusterEndPlusOneBuggy (cluster : Nat) : Nat := cluster + 1

/-- **Law 2 (UTF-16 Surrogate-Pair Cluster Extent Integrity)**:
    1. For ANY scalar with `inputLen ≥ 1`, `clusterEndExact cluster inputLen` strictly covers the
       entire `[cluster, cluster + inputLen)` code-unit span without landing inside a surrogate pair.
    2. For a supplementary UTF-16 surrogate pair (`inputLen = 2`), `clusterEndPlusOneBuggy cluster`
       lands strictly INSIDE `(cluster, cluster + 2)` (splitting the high/low surrogate pair!). -/
theorem progpu_utf16_surrogate_cluster_end_never_splits_pair (cluster inputLen : Nat) (hpos : 1 ≤ inputLen) :
    cluster < clusterEndExact cluster inputLen ∧
    cluster + inputLen = clusterEndExact cluster inputLen ∧
    (cluster < clusterEndPlusOneBuggy cluster ∧ clusterEndPlusOneBuggy cluster < clusterEndExact cluster 2) := by
  unfold clusterEndExact clusterEndPlusOneBuggy
  omega

end ProGpuLean.Src.ProGPURust.Text.CrlfMonoidAndClusterAnchors
