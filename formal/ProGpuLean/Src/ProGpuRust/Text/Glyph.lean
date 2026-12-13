import ProGpuLean.Core.Models.AtlasPacking
import ProGpuLean.Core.Models.RasterAndBatching

/-!
  # ProGpuLean.Src.ProGpuRust.Text.Glyph
-/

namespace ProGpuLean.Text

def ATLAS_GUTTER      : Nat := 2

def COPY_ROW_ALIGN    : Nat := 256

def COPY_OFFSET_ALIGN : Nat := 512

def MAX_ATLAS_SIZE    : Nat := 4096

/-- Containment inside `[gutter, atlasSize - gutter]^2`. -/
def AtlasRect.WithinBounds (r : AtlasRect) (atlasSize gutter : Nat) : Prop :=
  gutter ≤ r.x ∧ gutter ≤ r.y ∧ r.x + r.w + gutter ≤ atlasSize ∧ r.y + r.h + gutter ≤ atlasSize

/-- Two rects are separated by at least `gutter` texels horizontally OR vertically (zero bleed!). -/
def AtlasRect.GutterDisjoint (a b : AtlasRect) (gutter : Nat) : Prop :=
  a.x + a.w + gutter ≤ b.x ∨ b.x + b.w + gutter ≤ a.x ∨
  a.y + a.h + gutter ≤ b.y ∨ b.y + b.h + gutter ≤ a.y

/-- Exact mirror of `((v.max(8) + 7) & !7).min(atlasSize - 4)`. -/
def roundClass8 (v atlasSize : Nat) : Nat :=
  let clamped := max v 8
  let rounded := ((clamped + 7) / 8) * 8
  min rounded (atlasSize - 4)

/-- `roundClass8` never exceeds `atlasSize - 4`, and always covers `v` whenever `v ≤ atlasSize - 4`. -/
theorem roundClass8_bounds (v atlasSize : Nat) (hv : v ≤ atlasSize - 4) :
    v ≤ roundClass8 v atlasSize ∧ roundClass8 v atlasSize ≤ atlasSize - 4 := by
  unfold roundClass8
  dsimp only
  omega

structure ShelfRow where
  y      : Nat
  height : Nat
  nextX  : Nat
  rects  : List AtlasRect
  deriving Repr, DecidableEq

/-- Invariant of a single shelf row: every rect sits at `[x, x + w)` within `[gutter, nextX - gutter]`
    and `[y, y + h]` inside `[row.y, row.y + row.height]`. -/
def ShelfRow.WellFormed (row : ShelfRow) (atlasSize gutter : Nat) : Prop :=
  gutter ≤ row.y ∧ row.y + row.height + gutter ≤ atlasSize ∧
  gutter ≤ row.nextX ∧ row.nextX ≤ atlasSize ∧
  (∀ r ∈ row.rects,
    gutter ≤ r.x ∧ r.x + r.w + gutter ≤ row.nextX ∧
    r.y = row.y ∧ r.h ≤ row.height)

/-- Allocate `(w, h)` on `row` if it fits (`h ≤ row.height` and `row.nextX + w + gutter ≤ atlasSize`). -/
def ShelfRow.alloc (row : ShelfRow) (w h atlasSize gutter : Nat) : Option (AtlasRect × ShelfRow) :=
  if h ≤ row.height && row.nextX + w + gutter ≤ atlasSize then
    let r : AtlasRect := { x := row.nextX, y := row.y, w := w, h := h }
    some (r, { row with nextX := row.nextX + w + gutter, rects := r :: row.rects })
  else none

/-- **Shelf Allocation Bounds & Gutter-Disjointness Theorem**:
    Every rect allocated by `ShelfRow.alloc`:
    1. Lies strictly inside `[gutter, atlasSize - gutter]^2`.
    2. Is separated by `≥ gutter` texels from EVERY previously allocated rect in the row.
    3. Preserves `ShelfRow.WellFormed`! -/
theorem shelfRow_alloc_sound (row : ShelfRow) (w h atlasSize gutter : Nat)
    (hwf : row.WellFormed atlasSize gutter)
    (r : AtlasRect) (row' : ShelfRow)
    (halloc : row.alloc w h atlasSize gutter = some (r, row')) :
    r.WithinBounds atlasSize gutter ∧
    (∀ prev ∈ row.rects, prev.GutterDisjoint r gutter) ∧
    row'.WellFormed atlasSize gutter := by
  rcases hwf with ⟨hy, hyh, hnx, hnxmax, hrects⟩
  unfold ShelfRow.alloc at halloc
  by_cases hcond : (h ≤ row.height && row.nextX + w + gutter ≤ atlasSize) = true
  · simp only [hcond, ↓reduceIte, Option.some.injEq, Prod.mk.injEq] at halloc
    rcases halloc with ⟨rfl, rfl⟩
    simp only [Bool.and_eq_true, decide_eq_true_eq] at hcond
    rcases hcond with ⟨hh, hfit⟩
    refine ⟨?_, ?_, ?_⟩
    · exact ⟨hnx, hy, hfit, by dsimp only; omega⟩
    · intro prev hprev
      have hp := hrects prev hprev
      exact Or.inl hp.2.1
    · refine ⟨hy, hyh, ?_, hfit, ?_⟩
      · dsimp only; omega
      · intro q hq
        rcases List.mem_cons.mp hq with rfl | hmem
        · exact ⟨hnx, Nat.le_refl _, rfl, hh⟩
        · have hp := hrects q hmem
          exact ⟨hp.1, by dsimp only; omega, hp.2.2.1, hp.2.2.2⟩
  · simp [hcond] at halloc

/-- **Power-of-2 Atlas Growth Preservation Theorem**:
    Doubling `atlasSize` (`atlasSize' ≥ atlasSize`) keeps ALL existing origins fixed and
    strictly preserves `WithinBounds` and `ShelfRow.WellFormed`! -/
theorem atlas_growth_preserves_wellFormed (row : ShelfRow) (atlasSize atlasSize' gutter : Nat)
    (hwf : row.WellFormed atlasSize gutter) (hgrow : atlasSize ≤ atlasSize') :
    row.WellFormed atlasSize' gutter := by
  rcases hwf with ⟨hy, hyh, hnx, hnxmax, hrects⟩
  exact ⟨hy, by omega, hnx, by omega, hrects⟩

structure CacheEntry where
  id    : Nat
  frame : Nat
  waste : Nat
  deriving Repr, DecidableEq

/-- Candidate filter mirroring `GlyphAtlas::evict`: strictly excludes `entry.frame == currentFrame`. -/
def evictCandidates (entries : List CacheEntry) (currentFrame : Nat) : List CacheEntry :=
  entries.filter (fun e => e.frame != currentFrame)

/-- Pick lexicographic minimum `(frame, waste)` among eligible eviction candidates. -/
def pickLruVictim (entries : List CacheEntry) (currentFrame : Nat) : Option CacheEntry :=
  (evictCandidates entries currentFrame).foldl (fun best e =>
    match best with
    | none => some e
    | some b =>
      if e.frame < b.frame || (e.frame == b.frame && e.waste < b.waste) then some e else some b) none

private theorem foldl_victim_in_list (xs : List CacheEntry) (init : Option CacheEntry)
    (hinit : ∀ b, init = some b → b ∈ xs ∨ init = init)
    (P : CacheEntry → Prop) (hP_xs : ∀ e ∈ xs, P e) (hP_init : ∀ b, init = some b → P b) :
    ∀ v, xs.foldl (fun best e =>
      match best with
      | none => some e
      | some b =>
        if e.frame < b.frame || (e.frame == b.frame && e.waste < b.waste) then some e else some b) init = some v →
    P v := by
  induction xs generalizing init with
  | nil => intro v hv; exact hP_init v hv
  | cons e es ih =>
    intro v hv
    simp only [List.foldl] at hv
    apply ih _ (fun _ _ => Or.inr rfl) (fun x hx => hP_xs x (List.mem_cons_of_mem _ hx)) _ v hv
    intro b hb
    cases init with
    | none =>
      injection hb with hb; rw [← hb]
      exact hP_xs e (List.mem_cons_self _ _)
    | some b0 =>
      by_cases hc : (e.frame < b0.frame || (e.frame == b0.frame && e.waste < b0.waste)) = true
      · simp only [hc, ↓reduceIte, Option.some.injEq] at hb
        rw [← hb]; exact hP_xs e (List.mem_cons_self _ _)
      · simp only [hc, Bool.false_eq_true, ↓reduceIte, Option.some.injEq] at hb
        rw [← hb]; exact hP_init b0 rfl

/-- **Current-Frame Eviction Immunity Theorem**:
    `pickLruVictim` NEVER evicts any entry used during `currentFrame`! -/
theorem pickLruVictim_never_evicts_current_frame (entries : List CacheEntry) (currentFrame : Nat)
    (v : CacheEntry) (hv : pickLruVictim entries currentFrame = some v) :
    v.frame ≠ currentFrame := by
  unfold pickLruVictim at hv
  apply foldl_victim_in_list (evictCandidates entries currentFrame) none (fun _ h => by cases h)
    (fun e => e.frame ≠ currentFrame) _ (fun _ h => by cases h) v hv
  intro e he
  have hf := (List.mem_filter.mp he).2
  simpa using hf

end ProGpuLean.Text
