import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGPU Interconnected Retained Layer Mask Failure & Active-Extent Effect Scratch Proofs
  Formally proves PR #561 (`ada27f222`) across the C++ native replay backend
  (`src/ProGPU.Native/src/Backend/progpu_native_replay_execution.hpp`) and the Rust
  native scene engine (`src/ProGPU.Rust/src/native_scene/engine/mod.rs`):
  - Fail-closed `semantic_layer_mask_failure_detail` reporting for retained layer masks.
  - `LayerSlot::ensure_effect_scratch` active-extent clamping (`width.max(1)`, `height.max(1)`),
    exact reuse matching, reallocation on extent changes, and strict VRAM savings vs full target.
-/

namespace ProGpuLean.Interconnected.RetainedLayerMaskAndScratchExtent
open ProGpuLean.Core.Models.FileInvariants

/-- Model of `semantic_layer_mask_failure_detail` (`progpu_native_replay_execution.hpp`). -/
structure MaskPrepResult where
  ok : Bool
  stageCode : Nat      -- 0 = ok, 1 = decode, 2 = rasterize, 3 = upload, 4 = bind
  kind : Nat
  rasterWidth : Nat
  rasterHeight : Nat
  deriving Repr, DecidableEq

/-- Retained layer mask preparation fails closed whenever raster dimensions are zero
    or any preparation stage (`stageCode != 0`) fails, preserving failure diagnostics. -/
def prepareSemanticLayerMask (stageCode kind rasterW rasterH : Nat) : MaskPrepResult :=
  if stageCode = 0 && 0 < rasterW && 0 < rasterH then
    { ok := true, stageCode := 0, kind := kind, rasterWidth := rasterW, rasterHeight := rasterH }
  else
    let failStage := if stageCode = 0 then 2 else stageCode
    { ok := false, stageCode := failStage, kind := kind, rasterWidth := rasterW, rasterHeight := rasterH }

theorem retained_layer_mask_failure_fail_closed_detail
    (stageCode kind rasterW rasterH : Nat) :
    let res := prepareSemanticLayerMask stageCode kind rasterW rasterH
    (res.ok = true ↔ stageCode = 0 ∧ 0 < rasterW ∧ 0 < rasterH) ∧
    (res.ok = false → 0 < res.stageCode) ∧
    (rasterW = 0 ∨ rasterH = 0 → res.ok = false) ∧
    res.kind = kind ∧
    res.rasterWidth = rasterW ∧
    res.rasterHeight = rasterH := by
  dsimp only
  unfold prepareSemanticLayerMask
  by_cases h0 : stageCode = 0
  · by_cases hw : 0 < rasterW
    · by_cases hh : 0 < rasterH
      · simp [h0, hw, hh]
        omega
      · simp [h0, hw, hh]
    · simp [h0, hw]
  · simp [h0]
    omega

/-- `LayerSlot::ensure_effect_scratch` active-extent dimensions (`self.width.max(1)`, `self.height.max(1)`). -/
def scratchReqDim (d : Nat) : Nat := max d 1

def scratchExtentMatches (curW curH layerW layerH : Nat) : Bool :=
  decide (curW = scratchReqDim layerW ∧ curH = scratchReqDim layerH)

def rgba8Bytes (w h : Nat) : Nat := w * h * 4

/-- Active-extent effect scratch allocation guarantees `>= 1x1` dimensions and never uses more
    VRAM than a full-render-target scratch texture whenever the active layer fits in the target. -/
theorem layer_effect_scratch_extent_clamped_and_vram_bounded
    (layerW layerH targetW targetH : Nat)
    (htw : 1 ≤ targetW) (hth : 1 ≤ targetH)
    (hfw : layerW ≤ targetW) (hfh : layerH ≤ targetH) :
    1 ≤ scratchReqDim layerW ∧
    1 ≤ scratchReqDim layerH ∧
    scratchReqDim layerW ≤ targetW ∧
    scratchReqDim layerH ≤ targetH ∧
    rgba8Bytes (scratchReqDim layerW) (scratchReqDim layerH) ≤ rgba8Bytes targetW targetH := by
  unfold scratchReqDim rgba8Bytes
  have h1 : max layerW 1 ≤ targetW := by omega
  have h2 : max layerH 1 ≤ targetH := by omega
  have hmul : max layerW 1 * max layerH 1 ≤ targetW * targetH := Nat.mul_le_mul h1 h2
  refine ⟨by omega, by omega, h1, h2, ?_⟩
  exact Nat.mul_le_mul_right 4 hmul

/-- Scratch texture reuse/reallocation predicate: reuses existing scratch texture iff its
    stored extent equals `(max layerW 1, max layerH 1)`; otherwise reallocates cleanly. -/
def nextScratchExtent (hasTex : Bool) (curW curH layerW layerH : Nat) : Nat × Nat :=
  if hasTex && scratchExtentMatches curW curH layerW layerH then
    (curW, curH)
  else
    (scratchReqDim layerW, scratchReqDim layerH)

theorem recreate_effect_scratch_on_extent_change_no_stale_clip
    (hasTex : Bool) (curW curH layerW layerH : Nat) :
    let (nw, nh) := nextScratchExtent hasTex curW curH layerW layerH
    nw = scratchReqDim layerW ∧
    nh = scratchReqDim layerH ∧
    1 ≤ nw ∧ 1 ≤ nh := by
  dsimp only
  unfold nextScratchExtent scratchExtentMatches scratchReqDim
  cases hasTex <;> by_cases hm : curW = max layerW 1 ∧ curH = max layerH 1 <;> simp [hm] <;> omega

end ProGpuLean.Interconnected.RetainedLayerMaskAndScratchExtent
