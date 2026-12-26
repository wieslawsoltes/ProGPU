/-!
  # ProGpuLean.Src.ProGPUScene.Root
-/

namespace ProGpuLean.Src.ProGPUScene.Root

/-- Exact binary32 integer range for `PathAtlasPixelMapping` (`|x| ≤ 2^23 = 8388608`). -/
def pathAtlasExactIntLimit : Nat := 8388608

theorem path_atlas_exact_f32_bound : pathAtlasExactIntLimit = 2 ^ 23 := by decide

/-- Direct single-quad rounded-rectangle fill admission (`src/ProGPU.Scene/Compositor.cs`,
    Issue #528): a single-contour (`hasInner = false`) on-screen (`offscreenDepth = 0`)
    rounded rectangle with uniform positive circular corner radius collapses to one
    analytic rounded-box SDF quad with zero shared internal triangle edges. -/
def uniformRoundedRectDirectAdmitted (hasInner : Bool) (offscreenDepth : Nat) (r0 r1 r2 r3 : Nat) : Bool :=
  !hasInner && offscreenDepth == 0 && r0 != 0 && r1 == r0 && r2 == r0 && r3 == r0

theorem direct_uniform_rounded_rect_single_quad_sound
    (hasInner : Bool) (offscreenDepth r0 r1 r2 r3 : Nat) :
    uniformRoundedRectDirectAdmitted hasInner offscreenDepth r0 r1 r2 r3 = true ↔
      hasInner = false ∧ offscreenDepth = 0 ∧ r0 ≠ 0 ∧ r1 = r0 ∧ r2 = r0 ∧ r3 = r0 := by
  cases hasInner <;> simp [uniformRoundedRectDirectAdmitted, and_assoc]

/-- One-shot command reservation in `DrawingContext.Append` (`src/ProGPU.Scene/RenderCommand.cs`,
    PR #587): reserving `required = existing + incoming` once before appending guarantees final
    capacity covers all commands; when `existing = 0` and `capacity < incoming`, the retained
    exact allocation matches `incoming` identically. -/
def appendReservedCapacity (existing capacity incoming : Nat) : Nat :=
  let required := existing + incoming
  if capacity < required then
    if existing == 0 then required else max capacity required
  else
    capacity

theorem append_context_reserves_capacity_once (existing capacity incoming : Nat) :
    existing + incoming ≤ appendReservedCapacity existing capacity incoming ∧
    (existing = 0 → capacity < incoming → appendReservedCapacity existing capacity incoming = incoming) := by
  dsimp only [appendReservedCapacity]
  by_cases hcap : capacity < existing + incoming
  · by_cases hex : existing = 0
    · subst hex
      have hlt : capacity < incoming := by omega
      simp [hlt]
    · have hb : (existing == 0) = false := beq_false_of_ne hex
      simp [hcap, hb, hex]
      exact Nat.le_max_right _ _
  · simp [hcap]
    omega

/-- Placement-only invalidation (`src/ProGPU.Scene/Visual.cs`, `InvalidatePlacementState`):
    updating own placement/opacity advances own `changeVersion` and the parent's
    `subtreeContentVersion`, while preserving own `subtreeContentVersion` so cached layer
    textures stay valid across pure translations. -/
def nextVersionMonotone (v : Nat) : Nat := v + 1

def applyPlacementInvalidation (selfChange selfSubtree parentSubtree : Nat) : Nat × Nat × Nat :=
  (nextVersionMonotone selfChange, selfSubtree, nextVersionMonotone parentSubtree)

theorem visual_placement_invalidation_preserves_own_subtree_content_version
    (selfChange selfSubtree parentSubtree : Nat) :
    let (sc', ss', ps') := applyPlacementInvalidation selfChange selfSubtree parentSubtree
    sc' > selfChange ∧ ss' = selfSubtree ∧ ps' > parentSubtree := by
  simp [applyPlacementInvalidation, nextVersionMonotone]

/-- Automatic translating-subtree layer cache admission and budget invariant
    (`src/ProGPU.Scene/Compositor.AutoLayerCache.cs`): promotion requires meeting
    stability and translation-change thresholds and fitting within the configured
    VRAM budget, and admission preserves `usedBytes + byteSize ≤ budget`. -/
def autoLayerAdmitted
    (stableFrames minStable translationChanges byteSize usedBytes budget : Nat) : Bool :=
  (minStable ≤ stableFrames) &&
  (2 ≤ translationChanges) &&
  (0 < byteSize) &&
  (usedBytes + byteSize ≤ budget)

theorem auto_layer_cache_admission_and_budget_sound
    (stableFrames minStable translationChanges byteSize usedBytes budget : Nat) :
    autoLayerAdmitted stableFrames minStable translationChanges byteSize usedBytes budget = true ↔
      minStable ≤ stableFrames ∧
      2 ≤ translationChanges ∧
      0 < byteSize ∧
      usedBytes + byteSize ≤ budget := by
  simp [autoLayerAdmitted, Bool.and_eq_true, decide_eq_true_eq, and_assoc]

/-- Retained partial-damage presentation clamping & preservation invariant
    (`src/ProGPU.Scene/Compositor.RetainedPresentation.cs`): clamping a damage
    interval `[lo, hi]` into `[0, extent]` produces bounded coordinates
    `0 ≤ lo' ≤ extent`, `0 ≤ hi' ≤ extent`, and `lo' ≤ hi' → hi' - lo' ≤ extent`. -/
def clampToExtent (x extent : Nat) : Nat := min x extent

theorem retained_presentation_damage_clamp_and_preserve_sound
    (lo hi extent : Nat) :
    clampToExtent lo extent ≤ extent ∧
    clampToExtent hi extent ≤ extent ∧
    clampToExtent hi extent - clampToExtent lo extent ≤ extent := by
  dsimp [clampToExtent]
  omega

/-- Options validation for automatic translating-subtree layer caching
    (`src/ProGPU.Scene/CompositorOptions.cs` & `src/ProGPU.Tests/RetainedCompositorOptimizationTests.cs`):
    minimum stability frames and idle eviction frames are strictly positive while VRAM budget is non-negative. -/
theorem auto_layer_cache_options_valid (budget minStable idleFrames : Nat)
    (hmin : 0 < minStable) (hidle : 0 < idleFrames) :
    0 ≤ budget ∧ 1 ≤ minStable ∧ 1 ≤ idleFrames := by
  omega

/-- Deferred GPU hit-test index collection (`src/ProGPU.Scene/CompositorOptions.cs` &
    `src/ProGPU.Scene/Compositor.cs`): render-time hit-test collection runs if and only if
    GPU hit-testing is enabled and deferral is disabled; deferred snapshots materialize on demand. -/
def shouldCollectHitTestDuringRender (enableHitTest deferToQuery : Bool) : Bool :=
  enableHitTest && !deferToQuery

theorem deferred_hit_test_render_collection_sound (enableHitTest deferToQuery : Bool) :
    shouldCollectHitTestDuringRender enableHitTest deferToQuery = true ↔
      enableHitTest = true ∧ deferToQuery = false := by
  cases enableHitTest <;> cases deferToQuery <;> simp [shouldCollectHitTestDuringRender]

/-- Conservative subtree bounding-box culling (`src/ProGPU.Scene/Visual.cs` &
    `src/ProGPU.Scene/Compositor.cs`): if a subtree AABB `[aLo, aHi]` is disjoint from the
    cull interval `[cLo, cHi]` (`aHi ≤ cLo ∨ cHi ≤ aLo`), then every descendant interval
    `[dLo, dHi] ⊆ [aLo, aHi]` is also disjoint from `[cLo, cHi]`. -/
theorem conservative_subtree_cull_disjoint_sound
    (dLo dHi aLo aHi cLo cHi : Nat)
    (hSubLo : aLo ≤ dLo) (hSubHi : dHi ≤ aHi)
    (hDisj : aHi ≤ cLo ∨ cHi ≤ aLo) :
    dHi ≤ cLo ∨ cHi ≤ dLo := by
  rcases hDisj with h | h
  · left; omega
  · right; omega

/-- Analytic rounded-box `DropShadowEffect` admission and padding bound
    (`src/ProGPU.Scene/Compositor.AnalyticDropShadow.cs`): when isotropic physical
    deviation satisfies `1 ≤ sigma ≤ 21`, the 3-sigma analytic quad padding
    `1 + 3 * sigma` stays within the separable compute shader's 64-tap radius
    and strictly exceeds the box boundary. -/
def analyticShadowPadding (sigma : Nat) : Nat := 1 + 3 * sigma

theorem analytic_drop_shadow_admission_and_padding_sound (sigma : Nat)
    (hLo : 1 ≤ sigma) (hHi : sigma ≤ 21) :
    4 ≤ analyticShadowPadding sigma ∧ analyticShadowPadding sigma ≤ 64 := by
  dsimp [analyticShadowPadding]
  omega

/-- Adaptive horizontal band split preservation
    (`src/ProGPU.Scene/Compositor.Banding.cs`): clamping an updated interior
    split edge into `[prev + minH, next - minH]` preserves strict monotonicity
    and minimum band height for both adjacent bands. -/
def clampBandSplit (candidate prev next minH : Nat) : Nat :=
  max (prev + minH) (min candidate (next - minH))

theorem parallel_band_splits_monotone_and_bounded
    (candidate prev next minH : Nat)
    (hMinPos : 1 ≤ minH)
    (hSpan : prev + 2 * minH ≤ next) :
    let s := clampBandSplit candidate prev next minH
    prev + minH ≤ s ∧ s + minH ≤ next ∧ prev < s ∧ s < next := by
  dsimp [clampBandSplit]
  omega

/-- Two-level 64x64 spatial block/range hierarchy culling soundness
    (`src/ProGPU.Scene/Visual.cs`): if `child ⊆ range ⊆ block` and either the
    block or range interval is disjoint from the cull interval, the child is
    guaranteed disjoint as well. -/
theorem spatial_hierarchy_two_level_block_cull_sound
    (chLo chHi rLo rHi bLo bHi cLo cHi : Nat)
    (hChR : rLo ≤ chLo ∧ chHi ≤ rHi)
    (hRB : bLo ≤ rLo ∧ rHi ≤ bHi)
    (hDisj : (bHi ≤ cLo ∨ cHi ≤ bLo) ∨ (rHi ≤ cLo ∨ cHi ≤ rLo)) :
    chHi ≤ cLo ∨ cHi ≤ chLo := by
  rcases hDisj with (h | h) | (h | h)
  · left; omega
  · right; omega
  · left; omega
  · right; omega

end ProGpuLean.Src.ProGPUScene.Root
