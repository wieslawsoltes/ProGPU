import ProGpuLean.Core.Models.AtlasPacking
import ProGpuLean.Core.Models.RasterAndBatching
import ProGpuLean.Src.ProGpuNative.Scene.Root

/-!
  # ProGpuLean.Src.ProGpuRust.Path
-/

namespace ProGpuLean.Geometry

def pathBoolMaxStackDepth : Nat := 16

inductive PathBoolOp
  | leaf
  | empty
  | winding
  | negate
  | binaryOp  -- diff, intersect, union, xor, revdiff, add
  deriving DecidableEq, Repr

def PathBoolOp.usesSigned (op : PathBoolOp) : Bool :=
  match op with | .winding | .negate => true | _ => false

def stepPathBoolDepth (depth : Nat) (op : PathBoolOp) : Option Nat :=
  match op with
  | .leaf | .empty | .winding =>
      if depth < pathBoolMaxStackDepth then some (depth + 1) else none
  | .negate =>
      if depth ≥ 1 then some depth else none
  | .binaryOp =>
      if depth ≥ 2 then some (depth - 1) else none

def validatePathBoolOps (ops : List PathBoolOp) : Bool :=
  if ops.isEmpty || ops.length > pathBoolMaxInstructions then false
  else
    let rec go (d : Nat) : List PathBoolOp → Bool
      | [] => d == 1
      | op :: rest =>
          match stepPathBoolDepth d op with
          | none => false
          | some d' => go d' rest
    go 0 ops

/-- Every single step accepted by `stepPathBoolDepth` stays strictly within `1..=16`. -/
theorem path_bool_step_in_bounds (d d' : Nat) (op : PathBoolOp)
    (hd : d ≤ pathBoolMaxStackDepth)
    (hStep : stepPathBoolDepth d op = some d') :
    1 ≤ d' ∧ d' ≤ pathBoolMaxStackDepth := by
  cases op <;> simp only [stepPathBoolDepth] at hStep <;> split at hStep <;>
    first | contradiction | (injection hStep with hEq; omega)

end ProGpuLean.Geometry

namespace ProGpuLean.Text

def AtlasRect.ContainedIn (sub sup : AtlasRect) : Prop :=
  sup.x ≤ sub.x ∧ sup.y ≤ sub.y ∧ sub.x + sub.w ≤ sup.x + sup.w ∧ sub.y + sub.h ≤ sup.y + sup.h

/-- Exact mirror of `MaxRects::split(free, placed)` generating up to 4 residual free sub-rectangles
    (left, right, top, bottom strips of `free` outside `placed`). -/
def maxRectsSplit (free placed : AtlasRect) : List AtlasRect :=
  let left :=
    if free.x < placed.x then
      [{ x := free.x, y := free.y, w := min free.w (placed.x - free.x), h := free.h }]
    else []
  let right :=
    if placed.x + placed.w < free.x + free.w then
      let rx := max free.x (placed.x + placed.w)
      [{ x := rx, y := free.y, w := free.x + free.w - rx, h := free.h }]
    else []
  let top :=
    if free.y < placed.y then
      [{ x := free.x, y := free.y, w := free.w, h := min free.h (placed.y - free.y) }]
    else []
  let bottom :=
    if placed.y + placed.h < free.y + free.h then
      let by_ := max free.y (placed.y + placed.h)
      [{ x := free.x, y := by_, w := free.w, h := free.y + free.h - by_ }]
    else []
  left ++ right ++ top ++ bottom

/-- **MaxRects Split Soundness Theorem**:
    EVERY sub-rectangle produced by `maxRectsSplit free placed` is BOTH:
    1. Strictly contained inside `free`, AND
    2. Strictly disjoint from `placed`! -/
theorem maxRectsSplit_sound (free placed sub : AtlasRect)
    (hmem : sub ∈ maxRectsSplit free placed) :
    sub.ContainedIn free ∧ sub.Disjoint placed := by
  unfold maxRectsSplit at hmem
  dsimp only at hmem
  simp only [List.mem_append] at hmem
  unfold AtlasRect.ContainedIn AtlasRect.Disjoint
  rcases hmem with ((hL | hR) | hT) | hB
  · by_cases hc : free.x < placed.x
    · simp only [hc, ↓reduceIte, List.mem_singleton] at hL; subst hL
      dsimp only
      refine ⟨⟨Nat.le_refl _, Nat.le_refl _, by omega, Nat.le_refl _⟩, Or.inl (by omega)⟩
    · simp [hc] at hL
  · by_cases hc : placed.x + placed.w < free.x + free.w
    · simp only [hc, ↓reduceIte, List.mem_singleton] at hR; subst hR
      dsimp only
      refine ⟨⟨Nat.le_max_left _ _, Nat.le_refl _, by omega, Nat.le_refl _⟩, Or.inr (Or.inl (by omega))⟩
    · simp [hc] at hR
  · by_cases hc : free.y < placed.y
    · simp only [hc, ↓reduceIte, List.mem_singleton] at hT; subst hT
      dsimp only
      refine ⟨⟨Nat.le_refl _, Nat.le_refl _, Nat.le_refl _, by omega⟩, Or.inr (Or.inr (Or.inl (by omega)))⟩
    · simp [hc] at hT
  · by_cases hc : placed.y + placed.h < free.y + free.h
    · simp only [hc, ↓reduceIte, List.mem_singleton] at hB; subst hB
      dsimp only
      refine ⟨⟨Nat.le_refl _, Nat.le_max_left _ _, Nat.le_refl _, by omega⟩, Or.inr (Or.inr (Or.inr (by omega)))⟩
    · simp [hc] at hB

/-- **Pairwise Incompatibility Symmetry (`path/managed_atlas/packing.rs:incompatible`)**:
    Two rects cannot fit in a `binW × binH` bin together iff neither horizontal nor vertical
    side-by-side placement fits. -/
def rectsIncompatible (a b : AtlasRect) (binW binH : Nat) : Bool :=
  (a.w + b.w > binW) && (a.h + b.h > binH)

theorem rectsIncompatible_symm (a b : AtlasRect) (binW binH : Nat) :
    rectsIncompatible a b binW binH = rectsIncompatible b a binW binH := by
  unfold rectsIncompatible
  have h1 : a.w + b.w = b.w + a.w := Nat.add_comm _ _
  have h2 : a.h + b.h = b.h + a.h := Nat.add_comm _ _
  rw [h1, h2]

end ProGpuLean.Text
