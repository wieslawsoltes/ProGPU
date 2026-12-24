/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.DamageChunkCullingAndNan

  Deep formal verification of ProGPU's damage region collapse, partial-chunk range upload
  (`range_upload.rs`), and IEEE-754 `NaN` scissor wraparound prevention (`scissor.rs`):
  1. `> maxRects` damage bounding-union collapse conservative over-approximation.
  2. `RangeUploadMirror` 256B exact blocks & 2048B page-hash chunks, explicitly proving
     soundness for partial trailing chunks (`len % 256 ≠ 0`, `len % 2048 ≠ 0`).
  3. Explicit IEEE-754 `NaN` scissor wraparound counterexample (`0u32.wrapping_sub(50) == 4294967246`)
     and fail-closed `!is_finite()` fix (`scissor.rs:108-122, 150-176, 238-264`).
  4. Outward integer pixel snapping enclosing all finite intervals.
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.DamageChunkCullingAndNan

structure IRect where
  l : Int
  t : Int
  r : Int
  b : Int
  deriving DecidableEq, Repr

def IRect.containsPt (rc : IRect) (x y : Int) : Prop :=
  rc.l ≤ x ∧ x < rc.r ∧ rc.t ≤ y ∧ y < rc.b

def IRect.union (a b : IRect) : IRect :=
  ⟨min a.l b.l, min a.t b.t, max a.r b.r, max a.b b.b⟩

def IRect.unionAll : List IRect → Option IRect
  | [] => none
  | [r] => some r
  | r :: rs =>
    match IRect.unionAll rs with
    | none => some r
    | some u => some (r.union u)

def collapseDamage (maxRects : Nat) (rects : List IRect) : List IRect :=
  if rects.length > maxRects then
    match IRect.unionAll rects with
    | none => []
    | some u => [u]
  else rects

def coveredByAny (rects : List IRect) (x y : Int) : Prop :=
  ∃ r ∈ rects, r.containsPt x y

private theorem union_contains_left (a b : IRect) (x y : Int) (h : a.containsPt x y) :
    (a.union b).containsPt x y := by
  rcases h with ⟨h1, h2, h3, h4⟩
  dsimp only [IRect.union, IRect.containsPt]
  omega

private theorem union_contains_right (a b : IRect) (x y : Int) (h : b.containsPt x y) :
    (a.union b).containsPt x y := by
  rcases h with ⟨h1, h2, h3, h4⟩
  dsimp only [IRect.union, IRect.containsPt]
  omega

private theorem union_all_covers_mem : ∀ (rs : List IRect) (r : IRect),
    r ∈ rs → ∃ u, IRect.unionAll rs = some u ∧ ∀ x y, r.containsPt x y → u.containsPt x y
  | [], _, h => nomatch h
  | [a], r, h => by
    simp only [List.mem_singleton] at h
    subst h
    exact ⟨r, rfl, fun _ _ hx => hx⟩
  | a :: b :: rest, r, h => by
    rcases List.mem_cons.mp h with hEq | hrest
    · subst hEq
      obtain ⟨u, hu, _⟩ := union_all_covers_mem (b :: rest) b List.mem_cons_self
      refine ⟨r.union u, ?_, fun x y hx => union_contains_left r u x y hx⟩
      simp only [IRect.unionAll, hu]
    · obtain ⟨u, hu, hcov⟩ := union_all_covers_mem (b :: rest) r hrest
      refine ⟨a.union u, ?_, fun x y hx => union_contains_right a u x y (hcov x y hx)⟩
      simp only [IRect.unionAll, hu]

/-- **Law 1 (Damage Collapse Conservative Over-Approximation)**:
    Collapsing `> maxRects` dirty rectangles into their single union ALWAYS covers every pixel
    inside any input dirty rectangle and caps the emitted rect count at `max 1 maxRects`! -/
theorem progpu_damage_collapse_over_approximates_all_rects (maxRects : Nat) (rects : List IRect) :
    (∀ x y, coveredByAny rects x y → coveredByAny (collapseDamage maxRects rects) x y) ∧
    (collapseDamage maxRects rects).length ≤ max 1 maxRects := by
  unfold collapseDamage
  by_cases hgt : rects.length > maxRects
  · simp only [hgt, ↓reduceIte]
    constructor
    · intro x y ⟨r, hmem, hpt⟩
      obtain ⟨u, hu, hcov⟩ := union_all_covers_mem rects r hmem
      rw [hu]
      exact ⟨u, List.mem_cons_self, hcov x y hpt⟩
    · cases IRect.unionAll rects <;> simp <;> omega
  · simp only [hgt, ↓reduceIte]
    exact ⟨fun _ _ h => h, by omega⟩

/-- Exact chunk sizing constants from `src/ProGPU.Rust/src/native_scene/engine/range_upload.rs`. -/
def RANGE_UPLOAD_BLOCK : Nat := 256
def PAGE_HASH_CHUNK_BYTES : Nat := 2048

def chunkCount (chunkSize totalLen : Nat) : Nat :=
  (totalLen + chunkSize - 1) / chunkSize

def chunkEnd (chunkSize chunkIdx totalLen : Nat) : Nat :=
  min ((chunkIdx + 1) * chunkSize) totalLen

/-- **Law 2 (Partial Trailing Chunk Range-Upload Soundness, `range_upload.rs:87, 158-163`)**:
    For BOTH 256-byte exact blocks AND 2048-byte page-hash chunks, every byte index `i < totalLen`
    belongs to chunk `c = i / chunkSize < chunkCount` with `c * chunkSize ≤ i < chunkEnd ≤ totalLen`,
    covering every partial trailing chunk (`totalLen % chunkSize ≠ 0`) with zero OOB reads! -/
theorem progpu_range_upload_partial_tail_chunk_sound (totalLen i : Nat) (hi : i < totalLen) :
    let c256 := i / RANGE_UPLOAD_BLOCK
    let c2048 := i / PAGE_HASH_CHUNK_BYTES
    (c256 < chunkCount RANGE_UPLOAD_BLOCK totalLen ∧
     c256 * RANGE_UPLOAD_BLOCK ≤ i ∧
     i < chunkEnd RANGE_UPLOAD_BLOCK c256 totalLen ∧
     chunkEnd RANGE_UPLOAD_BLOCK c256 totalLen ≤ totalLen) ∧
    (c2048 < chunkCount PAGE_HASH_CHUNK_BYTES totalLen ∧
     c2048 * PAGE_HASH_CHUNK_BYTES ≤ i ∧
     i < chunkEnd PAGE_HASH_CHUNK_BYTES c2048 totalLen ∧
     chunkEnd PAGE_HASH_CHUNK_BYTES c2048 totalLen ≤ totalLen) := by
  unfold chunkCount chunkEnd RANGE_UPLOAD_BLOCK PAGE_HASH_CHUNK_BYTES
  omega

/-- IEEE-754 float value with explicit `NaN` (`F32Val`). -/
inductive F32Val where
  | nan
  | finite (v : Int)  -- scaled integer pixels (tenths)
  deriving DecidableEq, Repr

def F32Val.le : F32Val → F32Val → Bool
  | .finite a, .finite b => decide (a ≤ b)
  | _, _ => false

def F32Val.isFinite : F32Val → Bool
  | .finite _ => true
  | .nan => false

def F32Val.toU32Trunc : F32Val → UInt32
  | .nan => 0
  | .finite v => if v ≤ 0 then 0 else UInt32.ofNat (v.toNat / 10)

/-- Pre-fix buggy `resolve_scissor` (`scissor.rs:112-121`):
    `if right <= left` evaluates `false` on `NaN`, then computes
    `(right.ceil() as u32).wrapping_sub(left.floor() as u32)` with `drawable = true`! -/
def resolveScissorBuggy (left right : F32Val) : Bool × UInt32 × UInt32 :=
  if right.le left then (false, 0, 0)
  else
    let x := left.toU32Trunc
    let w := right.toU32Trunc - x
    (true, x, w)

/-- Hardened `resolve_scissor` (`scissor.rs:112-125`):
    checks `!left.is_finite() || !right.is_finite() || right <= left` -> fails closed (`drawable = false`)! -/
def resolveScissorFixed (left right : F32Val) : Bool × UInt32 × UInt32 :=
  if !left.isFinite || !right.isFinite || right.le left then (false, 0, 0)
  else
    let x := left.toU32Trunc
    let w := right.toU32Trunc - x
    (true, x, w)

/-- **Law 3 (IEEE-754 `NaN` Scissor Wraparound Counterexample & Fail-Closed Fix)**:
    1. Buggy witness: `left = 50.0 (500)`, `right = NaN` yields `(drawable = true, x = 50, w = 4294967246)`
       — wrapping `u32` and expanding the scissor across the entire viewport!
    2. Hardened `resolveScissorFixed` ALWAYS returns `(false, 0, 0)` whenever `left = NaN` OR `right = NaN`! -/
theorem progpu_nan_scissor_wraparound_counterexample_and_fix (l r : F32Val) :
    resolveScissorBuggy (.finite 500) .nan = (true, 50, 4294967246) ∧
    ((l = .nan ∨ r = .nan) → resolveScissorFixed l r = (false, 0, 0)) := by
  refine ⟨by decide, ?_⟩
  intro hnan
  rcases hnan with rfl | rfl <;> simp [resolveScissorFixed, F32Val.isFinite]

/-- Outward integer pixel snapping on tenths (`floor` for `left`, `ceil` for `right`). -/
def floorTenths (x : Int) : Int := x / 10
def ceilTenths (x : Int) : Int := -((-x) / 10)

/-- **Law 4 (Outward Pixel Snapping Conservative Enclosure)**:
    For every finite interval `[l, r]`, outward `floor`/`ceil` pixel bounds satisfy
    `10 * floorTenths l ≤ l` and `r ≤ 10 * ceilTenths r`! -/
theorem progpu_outward_scissor_snap_encloses_all_intervals (l r : Int) :
    10 * floorTenths l ≤ l ∧ r ≤ 10 * ceilTenths r ∧ (l < r → floorTenths l < ceilTenths r) := by
  unfold floorTenths ceilTenths
  omega

end ProGpuLean.Src.ProGPURust.NativeScene.DamageChunkCullingAndNan
