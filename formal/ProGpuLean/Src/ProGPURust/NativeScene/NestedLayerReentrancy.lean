/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.NestedLayerReentrancy

  Deep formal verification of ProGPU's nested layer stack, scratch reuse, and per-stream
  compiler caches (`builder/scopes.rs`, `engine/compiler.rs`, `engine/mod.rs`):
  1. Strict LIFO `save` / `push_layer` / `pop_layer` / `restore` stack pairing with
     `MAX_STACK_DEPTH = 64` and `MAX_MATERIALIZED_LAYERS = 16`.
  2. Per-stream `GroupTree` node cache reset (`compiler.rs:1152-1159`): proves resetting
     `unit_brush_res = SCENE_NO_INDEX` and `glyph_key_tile_res = SCENE_NO_INDEX` eliminates
     cross-node misrender when distinct nodes share `resource_index = 0`.
  3. Pooled `LayerSlot` monotonic grow-only capacity invariant (`tex_w ≥ max(slot_widths)`),
     proving WebGPU `set_scissor_rect` never exceeds attachment dimensions (contrasting with
     mid-frame `ensure_size` shrink witness).
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.NestedLayerReentrancy

def MAX_STACK_DEPTH : Nat := 64
def MAX_MATERIALIZED_LAYERS : Nat := 16
def SCENE_NO_INDEX : Nat := 4294967295

/-- Scope frame kind matching `builder/scopes.rs` (`1 = save`, `2 = non-mat layer`, `3 = mat layer`). -/
inductive ScopeKind where
  | save
  | passthroughLayer
  | materializedLayer
  deriving DecidableEq, Repr

structure ScopeStack where
  frames   : List ScopeKind
  matCount : Nat
  deriving DecidableEq, Repr

def pushScope (s : ScopeStack) (k : ScopeKind) : Option ScopeStack :=
  if s.frames.length ≥ MAX_STACK_DEPTH then none
  else
    let nextMat := if k == .materializedLayer then s.matCount + 1 else s.matCount
    if nextMat > MAX_MATERIALIZED_LAYERS then none
    else some { frames := k :: s.frames, matCount := nextMat }

def popScope (s : ScopeStack) (expected : ScopeKind) : Option ScopeStack :=
  match s.frames with
  | [] => none
  | top :: rest =>
    if top == expected then
      let nextMat := if top == .materializedLayer then s.matCount - 1 else s.matCount
      some { frames := rest, matCount := nextMat }
    else none

/-- **Law 1 (Nested Layer LIFO Push/Pop Isolation & Budget Bounds)**:
    Pushing any valid scope `k` on `s` (within `MAX_STACK_DEPTH = 64`, `MAX_MATERIALIZED_LAYERS = 16`)
    and immediately popping `k` restores `s` identically AND enforces `frames.length ≤ 64` &
    `matCount ≤ 16`; popping a mismatched kind ALWAYS fails closed (`none`)! -/
theorem progpu_nested_layer_lifo_isolation_and_bounds
    (s : ScopeStack) (k wrong : ScopeKind) (hne : k ≠ wrong)
    (hd : s.frames.length < MAX_STACK_DEPTH)
    (hm : s.matCount < MAX_MATERIALIZED_LAYERS) :
    ∃ s1, pushScope s k = some s1 ∧
      s1.frames.length ≤ MAX_STACK_DEPTH ∧
      s1.matCount ≤ MAX_MATERIALIZED_LAYERS ∧
      popScope s1 k = some s ∧
      popScope s1 wrong = none := by
  have hnotd : ¬(s.frames.length ≥ MAX_STACK_DEPTH) := by omega
  have hnotm : ¬((if k == .materializedLayer then s.matCount + 1 else s.matCount) > MAX_MATERIALIZED_LAYERS) := by
    cases k <;> simp <;> omega
  refine ⟨⟨k :: s.frames, if k == .materializedLayer then s.matCount + 1 else s.matCount⟩, ?_, ?_, ?_, ?_, ?_⟩
  · unfold pushScope
    simp only [hnotd, hnotm, ↓reduceIte]
  · simp only [List.length_cons]; omega
  · cases k <;> simp <;> omega
  · unfold popScope
    cases k <;> simp
  · unfold popScope
    have hbf : (k == wrong) = false := beq_false_of_ne hne
    simp only [hbf, Bool.false_eq_true, ↓reduceIte]

/-- Per-stream `CompilerScratch` brush/glyph fast-path cache (`compiler.rs:1152-1159`). -/
structure StreamCache where
  unitBrushRes    : Nat
  unitBrushTarget : Nat  -- GPU brush index cached for `unitBrushRes`
  glyphKeyRes     : Nat
  glyphKeyTile    : Nat
  deriving DecidableEq, Repr

/-- Entering a new `GroupTree` node resets per-stream fast-path sentinels to `SCENE_NO_INDEX`. -/
def resetStreamCache : StreamCache :=
  ⟨SCENE_NO_INDEX, 0, SCENE_NO_INDEX, 0⟩

def resolveBrushGpu (cache : StreamCache) (resIdx streamBrushGpu : Nat) : Nat :=
  if cache.unitBrushRes == resIdx then cache.unitBrushTarget else streamBrushGpu

/-- **Law 2 (`GroupTree` Per-Stream Cache Reset Prevents Cross-Node Misrender)**:
    When GroupNode A leaves `unitBrushRes = 0, unitBrushTarget = 11` and GroupNode B also
    defines brush table `resIdx = 0` mapping to GPU brush `22`, failing to reset returns
    stale brush `11`, whereas calling `resetStreamCache` guarantees `resolveBrushGpu` ALWAYS
    returns GroupNode B's exact `streamBrushGpu` for every valid `resIdx < SCENE_NO_INDEX`! -/
theorem progpu_group_tree_cache_reset_prevents_cross_node_misrender
    (resIdx streamBrushGpu : Nat) (hvalid : resIdx < SCENE_NO_INDEX) :
    resolveBrushGpu resetStreamCache resIdx streamBrushGpu = streamBrushGpu ∧
    resolveBrushGpu ⟨0, 11, 0, 99⟩ 0 22 = 11 := by
  refine ⟨?_, by decide⟩
  unfold resolveBrushGpu resetStreamCache
  have hne : (SCENE_NO_INDEX == resIdx) = false := beq_false_of_ne (by omega)
  simp only [hne, Bool.false_eq_true, ↓reduceIte]

/-- Pooled `LayerSlot` texture capacity update (`engine/mod.rs:1135-1204`). -/
def ensureCapacityGrowOnly (curCap req : Nat) : Nat := max curCap req
def ensureSizeExactBuggy (curCap req : Nat) : Nat :=
  let _ := curCap
  req

def foldGrowOnly (init : Nat) : List Nat → Nat
  | [] => init
  | r :: rs => foldGrowOnly (ensureCapacityGrowOnly init r) rs

/-- **Law 3 (Pooled `LayerSlot` Grow-Only Scissor Safety vs Mid-Frame Shrink Witness)**:
    Under grow-only `ensureCapacityGrowOnly`, the final texture extent is `≥` EVERY requested
    sibling layer extent in the frame (so WebGPU `set_scissor_rect(0, 0, req, ...)` NEVER fails
    validation), whereas `ensureSizeExactBuggy` shrinks `400 → 100` leaving sibling 1 (`400 > 100`) OOB! -/
theorem progpu_layer_slot_grow_only_prevents_scissor_oob (reqs : List Nat) (init : Nat) :
    (∀ r ∈ reqs, r ≤ foldGrowOnly init reqs) ∧
    ensureSizeExactBuggy 400 100 < 400 := by
  have hmono : ∀ (xs : List Nat) (a : Nat), a ≤ foldGrowOnly a xs := by
    intro xs
    induction xs with
    | nil => intro a; exact Nat.le_refl a
    | cons x rest ih =>
      intro a
      have h1 : a ≤ max a x := Nat.le_max_left a x
      have h2 := ih (max a x)
      exact Nat.le_trans h1 h2
  have hmem : ∀ (xs : List Nat) (a r : Nat), r ∈ xs → r ≤ foldGrowOnly a xs := by
    intro xs
    induction xs with
    | nil => intro _ _ h; cases h
    | cons x rest ih =>
      intro a r hr
      rcases List.mem_cons.mp hr with rfl | hrest
      · exact Nat.le_trans (Nat.le_max_right a r) (hmono rest (max a r))
      · exact ih (max a x) r hrest
  exact ⟨fun r hr => hmem reqs init r hr, by decide⟩

end ProGpuLean.Src.ProGPURust.NativeScene.NestedLayerReentrancy
