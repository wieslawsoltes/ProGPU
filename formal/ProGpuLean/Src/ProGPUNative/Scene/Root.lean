/-!
  # ProGpuLean.Src.ProGPUNative.Scene.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Scene.Root

def pathBoolMaxInstructions : Nat := 63

/-- Bit-packed path boolean descriptor (`PROGRAM | SIGNED | WINDING | index`) is injective for `index ≤ 63`. -/
def packPathBoolFlags (isSigned isWinding : Bool) (idx : Nat) : Nat :=
  0x80000000 + (if isSigned then 0x40000000 else 0) + (if isWinding then 0x20000000 else 0) + idx

theorem path_bool_flag_pack_injective (s1 w1 s2 w2 : Bool) (i1 i2 : Nat)
    (hi1 : i1 ≤ pathBoolMaxInstructions) (hi2 : i2 ≤ pathBoolMaxInstructions)
    (heq : packPathBoolFlags s1 w1 i1 = packPathBoolFlags s2 w2 i2) :
    s1 = s2 ∧ w1 = w2 ∧ i1 = i2 := by
  unfold packPathBoolFlags pathBoolMaxInstructions at *
  cases s1 <;> cases w1 <;> cases s2 <;> cases w2 <;> simp at heq ⊢ <;> omega

/-- Preflight path budget step in `progpu_native_semantic_render_execution.cpp`:
    charges `tileBytes` only when `isNewTile = true`, and `segCount` only when the
    `PATH_BATCH` resource has not already been shared (`isNewResource = true`). -/
def preflightPathStep (cov segs tileBytes segCount : Nat) (isNewTile isNewResource : Bool) : Nat × Nat :=
  (cov + if isNewTile then tileBytes else 0, segs + if isNewResource then segCount else 0)

/-- `progpu_native_semantic_render_execution.cpp`: replaying an already-seen path tile and
    shared `PATH_BATCH` resource leaves `(coverageBytes, segmentCount)` unchanged (preserving
    `coverageBytes ≤ maxCoverage`), while distinct new tiles strictly add `tileBytes` so
    genuinely distinct paths exceeding `maxCoverage` still fail closed. -/
theorem semantic_path_preflight_dedup_budget_invariant
    (cov segs tileBytes segCount maxCoverage : Nat) :
    preflightPathStep cov segs tileBytes segCount false false = (cov, segs) ∧
    (cov ≤ maxCoverage → (preflightPathStep cov segs tileBytes segCount false false).1 ≤ maxCoverage) ∧
    (preflightPathStep cov segs tileBytes segCount true true).1 = cov + tileBytes ∧
    (cov + tileBytes > maxCoverage → (preflightPathStep cov segs tileBytes segCount true true).1 > maxCoverage) := by
  unfold preflightPathStep
  refine ⟨by simp, ?_, by simp, ?_⟩
  · intro h; simp [h]
  · intro h; simp [h]

/-- `try_merge_semantic_path_draw` eligibility predicate in `progpu_native_semantic_draw_merge.hpp`. -/
def canMergePathDraw (s1 s2 : Bool) (first1 count1 first2 count2 : Nat) : Bool :=
  (s1 == s2) && decide (0 < count1) && decide (0 < count2) && decide (first1 + count1 = first2)

/-- Whether a semantic analytic gradient-box or solid-only path draw routes to monolithic `Vector.wgsl`
    under any mask mode (`0 = unmasked`, `1 = single mask`, `2 = mask chain`). -/
def usesVectorMonolith (isGradientBox isSolidPath : Bool) (_maskMode : Nat) : Bool :=
  !(isGradientBox || isSolidPath)

/-- `progpu_native_semantic_draw_merge.hpp` / `progpu_native_semantic_draw_execution.cpp`:
    solid-only and non-solid path draws never merge into one batch, and neither gradient-box
    draws nor solid-only path draws ever fall back to monolithic `Vector.wgsl` regardless of
    unmasked, single-masked, or mask-chained clipping. -/
theorem semantic_path_solid_only_merge_and_routing_invariant
    (s1 s2 : Bool) (f1 c1 f2 c2 maskMode : Nat) :
    (canMergePathDraw s1 s2 f1 c1 f2 c2 = true → s1 = s2) ∧
    usesVectorMonolith true false maskMode = false ∧
    usesVectorMonolith false true maskMode = false := by
  unfold canMergePathDraw usesVectorMonolith
  refine ⟨?_, rfl, rfl⟩
  intro h
  cases s1 <;> cases s2 <;> simp at h ⊢

/-- Whether a semantic layer mask binding is localized into `source_extent` (advanced-blend
    scratch resolve space) rather than parent `target_extent` (`progpu_native_semantic_render_execution.cpp`). -/
def layerMaskInSourceSpace (advancedBlend finalSampleShader : Bool) : Bool :=
  advancedBlend && !finalSampleShader

/-- Origin selected for semantic layer mask localization given `(srcX, srcY)` and `(dstX, dstY)`. -/
def selectMaskTargetOrigin (advancedBlend finalSampleShader : Bool) (src dst : Nat × Nat) : Nat × Nat :=
  if layerMaskInSourceSpace advancedBlend finalSampleShader then src else dst

/-- `progpu_native_semantic_render_execution.cpp`: whenever an isolated layer composites via
    `encode_semantic_advanced_blend` (and not `final_sample_shader`), its mask binding is localized
    to `source_extent`, so source-local fragment coordinates `(fx, fy)` recover exact world pixel
    coordinates `(fx + srcX, fy + srcY)`. Direct and final-shader composites localize to `target_extent`. -/
theorem semantic_advanced_blend_mask_target_uses_source_extent
    (src dst frag : Nat × Nat) :
    selectMaskTargetOrigin true false src dst = src ∧
    selectMaskTargetOrigin true true src dst = dst ∧
    selectMaskTargetOrigin false false src dst = dst ∧
    ((selectMaskTargetOrigin true false src dst).1 + frag.1 = src.1 + frag.1 ∧
     (selectMaskTargetOrigin true false src dst).2 + frag.2 = src.2 + frag.2) := by
  unfold selectMaskTargetOrigin layerMaskInSourceSpace
  simp

/-- `progpu_native_semantic_draw_execution.cpp` / `progpu_native_semantic_render_execution.cpp`:
    browser WebGPU (`browserMode = true`) routes solid paths and masked gradient boxes through
    the shared `Vector.wgsl` pipeline set to avoid extra SwiftShader JIT compilations, while
    native backends (`browserMode = false`) keep the lean split pipelines. -/
def usesSplitSolidPathPipeline (browserMode solidOnly : Bool) : Bool :=
  !browserMode && solidOnly

def usesSplitGradientBoxPipeline (browserMode masked : Bool) : Bool :=
  if browserMode then !masked else true

theorem browser_shared_vector_pipeline_routing_sound (masked solidOnly : Bool) :
    usesSplitSolidPathPipeline true solidOnly = false ∧
    usesSplitSolidPathPipeline false true = true ∧
    usesSplitGradientBoxPipeline true true = false ∧
    usesSplitGradientBoxPipeline true false = true ∧
    usesSplitGradientBoxPipeline false masked = true := by
  cases masked <;> cases solidOnly <;> decide

/-- `src/ProGPU.Native/src/Scene/progpu_native_group_tree.hpp`:
    semantic group clip equality short-circuits on `PROGPU_NATIVE_GROUP_CLIP_NONE = 0` and forms a
    reflexive, symmetric equivalence relation across clip kind, rect, and rounded-rect radii. -/
def groupClipEq (k1 x1 r1 k2 x2 r2 : Nat) : Bool :=
  if k1 != k2 then false
  else if k1 == 0 then true
  else if x1 != x2 then false
  else if k1 == 2 then r1 == r2
  else true

theorem native_group_tree_clip_equality_equiv (k1 x1 r1 k2 x2 r2 : Nat) :
    groupClipEq k1 x1 r1 k1 x1 r1 = true ∧
    groupClipEq k1 x1 r1 k2 x2 r2 = groupClipEq k2 x2 r2 k1 x1 r1 ∧
    groupClipEq 0 x1 r1 0 x2 r2 = true := by
  unfold groupClipEq
  refine ⟨?_, ?_, by simp⟩
  · by_cases h0 : k1 = 0
    · simp [h0]
    · by_cases h2 : k1 = 2 <;> simp [h0, h2]
  · by_cases hk : k1 = k2
    · subst hk
      by_cases h0 : k1 = 0
      · simp [h0]
      · by_cases hx : x1 = x2
        · subst hx
          by_cases h2 : k1 = 2
          · by_cases hr : r1 = r2
            · subst hr; simp [h2]
            · have hf1 : (r1 == r2) = false := beq_false_of_ne hr
              have hf2 : (r2 == r1) = false := beq_false_of_ne (Ne.symm hr)
              simp [h2, hf1, hf2]
          · simp [h0, h2]
        · have hne : x2 ≠ x1 := Ne.symm hx
          simp [h0, hx, hne]
    · have hne : k2 ≠ k1 := Ne.symm hk
      simp [hk, hne]

end ProGpuLean.Src.ProGPUNative.Scene.Root
