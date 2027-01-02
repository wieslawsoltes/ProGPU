import ProGpuLean.Core.Models.FileInvariants
import ProGpuLean.Src.ProGPUCompute.ShadersPart02
import ProGpuLean.Interconnected.SceneReplayMaskHitPipeline
import ProGpuLean.Interconnected.TextShapingAtlasRenderPipeline

/-!
  # ProGPU Interconnected Deterministic Frame Capture, GPU Profiler & Replay Gate Proofs
  Formally proves:
  1. 6-section 8-byte aligned `PGFC` v1 archive layout non-overlap and exact total size.
  2. WebGPU timestamp query slot-pair allocation `(2*p, 2*p+1)` disjointness & bounds.
  3. Monotone non-negative GPU timestamp duration math (zero on inversion / zero period).
  4. Saturating 8-bit overdraw accumulation & 6-tier `OverdrawColorFilter` palette closure.
  5. Memory, staging, latency, and overdraw budget evaluation & utilization bounds.
  6. End-to-end deterministic replay gate composing ProGPU's Lean 4 **text-stack** proofs
     (`TextShapingAtlasRenderPipeline`) and **geometry/scene-replay** proofs
     (`SceneReplayMaskHitPipeline`) into a mathematically grounded CI gate.
-/

namespace ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate
open ProGpuLean.Core.Models.FileInvariants
open ProGpuLean.Src.ProGPUCompute.ShadersPart02
open ProGpuLean.Interconnected.SceneReplayMaskHitPipeline
open ProGpuLean.Interconnected.TextShapingAtlasRenderPipeline

def pgfcMagic : Nat := 0x43464750
def pgfcVersion : Nat := 1
def pgfcHeaderSize : Nat := 64
def pgfcPassRecordSize : Nat := 64
def pgfcMemoryRecordSize : Nat := 80
def pgfcTrailerSize : Nat := 64
def pgfcMaxPasses : Nat := 4096
def pgfcMaxTimestampedPasses : Nat := 2048

/-- Exact `PGFC` v1 archive total byte size given section payload sizes. -/
def pgfcArchiveTotalBytes (passCount labelBytes streamBytes overdrawBytes : Nat) : Nat :=
  pgfcHeaderSize + passCount * pgfcPassRecordSize + pgfcMemoryRecordSize +
    alignUp labelBytes 8 + alignUp streamBytes 8 + alignUp overdrawBytes 8 + pgfcTrailerSize

/-- **PGFC v1 7-Section Non-Overlapping & 8-Byte Alignment Theorem**. -/
theorem pgfc_archive_six_section_non_overlapping
    (passCount labelBytes streamBytes overdrawBytes : Nat) :
    let passOff := pgfcHeaderSize
    let memOff := passOff + passCount * pgfcPassRecordSize
    let labelOff := memOff + pgfcMemoryRecordSize
    let streamOff := labelOff + alignUp labelBytes 8
    let odOff := streamOff + alignUp streamBytes 8
    let trailerOff := odOff + alignUp overdrawBytes 8
    let total := trailerOff + pgfcTrailerSize
    passOff ≤ memOff ∧ memOff + pgfcMemoryRecordSize = labelOff ∧
    labelOff + labelBytes ≤ streamOff ∧ streamOff + streamBytes ≤ odOff ∧
    odOff + overdrawBytes ≤ trailerOff ∧
    total = pgfcArchiveTotalBytes passCount labelBytes streamBytes overdrawBytes ∧
    passOff % 8 = 0 ∧ memOff % 8 = 0 ∧ labelOff % 8 = 0 ∧
    streamOff % 8 = 0 ∧ odOff % 8 = 0 ∧ trailerOff % 8 = 0 ∧ total % 8 = 0 := by
  dsimp only [pgfcArchiveTotalBytes, pgfcHeaderSize, pgfcPassRecordSize,
    pgfcMemoryRecordSize, pgfcTrailerSize]
  have hLge := align_up_ge (n := labelBytes) (a := 8) (by decide)
  have hSge := align_up_ge (n := streamBytes) (a := 8) (by decide)
  have hOge := align_up_ge (n := overdrawBytes) (a := 8) (by decide)
  have hLdvd := align_up_dvd (n := labelBytes) (a := 8) (by decide)
  have hSdvd := align_up_dvd (n := streamBytes) (a := 8) (by decide)
  have hOdvd := align_up_dvd (n := overdrawBytes) (a := 8) (by decide)
  omega

/-- Allocates a WebGPU timestamp query slot pair `(2*p, 2*p+1)` within the 4096-query WebGPU limit. -/
def allocateTimestampPair (passIndex maxPasses : Nat) : Option (Nat × Nat) :=
  if passIndex < maxPasses ∧ maxPasses ≤ pgfcMaxTimestampedPasses then
    some (passIndex * 2, passIndex * 2 + 1)
  else none

/-- **WebGPU Timestamp Query Pair Disjointness & Bounds Theorem**. -/
theorem timestamp_query_slot_pairs_disjoint_and_in_bounds
    (p1 p2 maxPasses b1 e1 b2 e2 : Nat)
    (h1 : allocateTimestampPair p1 maxPasses = some (b1, e1))
    (h2 : allocateTimestampPair p2 maxPasses = some (b2, e2)) :
    b1 < e1 ∧ e1 < maxPasses * 2 ∧ maxPasses * 2 ≤ 4096 ∧
    (p1 ≠ p2 → b1 ≠ b2 ∧ b1 ≠ e2 ∧ e1 ≠ b2 ∧ e1 ≠ e2) := by
  unfold allocateTimestampPair pgfcMaxTimestampedPasses at h1 h2
  split at h1
  · split at h2
    · injection h1 with hp1; injection hp1 with hb1 he1
      injection h2 with hp2; injection hp2 with hb2 he2
      omega
    · contradiction
  · contradiction

/-- Exact integer-scaled WebGPU timestamp duration in nanoseconds (`periodNum / periodDen`). -/
def timestampDurationNs (beginTicks endTicks periodNum periodDen : Nat) : Nat :=
  if endTicks ≤ beginTicks ∨ periodNum = 0 ∨ periodDen = 0 then 0
  else ((endTicks - beginTicks) * periodNum) / periodDen

/-- **WebGPU Timestamp Duration Monotonicity & Zero-on-Inversion Theorem**. -/
theorem timestamp_duration_monotone_and_zero_on_inversion
    (b e1 e2 pNum pDen : Nat) (hle : e1 ≤ e2) :
    (e1 ≤ b → timestampDurationNs b e1 pNum pDen = 0) ∧
    timestampDurationNs b e1 0 pDen = 0 ∧
    timestampDurationNs b e1 pNum 0 = 0 ∧
    timestampDurationNs b e1 pNum pDen ≤ timestampDurationNs b e2 pNum pDen := by
  refine ⟨?_, ?_, ?_, ?_⟩
  · intro hinv; unfold timestampDurationNs; simp [hinv]
  · unfold timestampDurationNs; simp
  · unfold timestampDurationNs; simp
  · unfold timestampDurationNs
    by_cases h0 : pNum = 0 ∨ pDen = 0
    · rcases h0 with h | h <;> simp [h]
    · have hpNum : pNum ≠ 0 := fun h => h0 (Or.inl h)
      have hpDen : pDen ≠ 0 := fun h => h0 (Or.inr h)
      by_cases he1 : e1 ≤ b
      · simp [he1, hpNum, hpDen]
      · have he2 : ¬ (e2 ≤ b) := by omega
        simp only [he1, he2, hpNum, hpDen, or_self, ↓reduceIte]
        exact Nat.div_le_div_right (Nat.mul_le_mul_right _ (by omega))

/-- Saturating 8-bit overdraw pixel accumulation matching `FrameOverdrawAccumulate.wgsl`. -/
def accumulateOverdrawPixel (acc weight : Nat) : Nat := min (acc + weight) 255

/-- Clipped 1D interval against `[0, limit]` and FNV-1a 64-bit byte step. -/
def clipRange (lo hi limit : Nat) : Nat × Nat :=
  let c0 := min lo limit
  let c1 := min hi limit
  if c0 ≤ c1 then (c0, c1) else (c1, c1)

def fnv1aStep (hash byte : Nat) : Nat :=
  ((hash ^^^ (byte % 256)) * 0x100000001b3) % (2 ^ 64)

/-- **Overdraw Saturation, Palette Closure, Box Clipping & FNV-1a Determinism Theorem**. -/
theorem overdraw_accumulate_saturation_and_palette_sound
    (acc weight lo hi limit hash byte : Nat) :
    accumulateOverdrawPixel acc weight ≤ 255 ∧
    accumulateOverdrawPixel acc 0 = min acc 255 ∧
    (weight ≥ 1 → ∃ idx, overdrawBucket (accumulateOverdrawPixel acc weight) = some idx ∧ idx < 6) ∧
    (acc + weight ≥ 6 → overdrawBucket (accumulateOverdrawPixel acc weight) = some 5) ∧
    ((clipRange lo hi limit).1 ≤ (clipRange lo hi limit).2 ∧ (clipRange lo hi limit).2 ≤ limit) ∧
    fnv1aStep hash byte < 2 ^ 64 := by
  refine ⟨?_, ?_, ?_, ?_, ?_, ?_⟩
  · unfold accumulateOverdrawPixel; omega
  · unfold accumulateOverdrawPixel; simp
  · intro hw
    have hpos : accumulateOverdrawPixel acc weight ≥ 1 := by unfold accumulateOverdrawPixel; omega
    refine ⟨min (accumulateOverdrawPixel acc weight - 1) 5, ?_, by omega⟩
    unfold overdrawBucket
    have hne : accumulateOverdrawPixel acc weight ≠ 0 := by omega
    simp [hne]
  · intro hge
    apply overdraw_bucket_saturates_at_6
    unfold accumulateOverdrawPixel; omega
  · unfold clipRange; dsimp only; split <;> dsimp only <;> omega
  · unfold fnv1aStep; exact Nat.mod_lt _ (by decide)

structure BudgetPolicy where
  maxGpuBytes : Nat
  maxStagingBytes : Nat
  suspendTargetBytes : Nat
  maxDurationNs : Nat
  maxOverdrawDepth : Nat
  maxMeanOverdrawMilli : Nat
  deriving DecidableEq

def budgetPolicyValid (p : BudgetPolicy) : Bool :=
  !(decide (p.suspendTargetBytes > 0) && decide (p.maxGpuBytes > 0) &&
    decide (p.suspendTargetBytes > p.maxGpuBytes))

def utilizationBps (owned maxGpu : Nat) : Nat :=
  if maxGpu = 0 then 0 else (owned * 10000) / maxGpu

def budgetWithinLimits (p : BudgetPolicy) (owned staging durNs maxOd meanOd : Nat) : Bool :=
  budgetPolicyValid p &&
  (decide (p.maxGpuBytes = 0) || decide (owned ≤ p.maxGpuBytes)) &&
  (decide (p.maxStagingBytes = 0) || decide (staging ≤ p.maxStagingBytes)) &&
  (decide (p.maxDurationNs = 0) || decide (durNs ≤ p.maxDurationNs)) &&
  (decide (p.maxOverdrawDepth = 0) || decide (maxOd ≤ p.maxOverdrawDepth)) &&
  (decide (p.maxMeanOverdrawMilli = 0) || decide (meanOd ≤ p.maxMeanOverdrawMilli))

/-- **Memory Budget Enforcement & Basis-Point Utilization Theorem**. -/
theorem memory_budget_utilization_and_enforcement_sound
    (p : BudgetPolicy) (owned staging durNs maxOd meanOd : Nat)
    (hok : budgetWithinLimits p owned staging durNs maxOd meanOd = true)
    (hpos : p.maxGpuBytes > 0) :
    owned ≤ p.maxGpuBytes ∧ p.suspendTargetBytes ≤ p.maxGpuBytes ∧
    utilizationBps owned p.maxGpuBytes ≤ 10000 := by
  unfold budgetWithinLimits budgetPolicyValid at hok
  simp only [Bool.and_eq_true, Bool.or_eq_true, Bool.not_eq_true', Bool.and_eq_false_iff,
    decide_eq_true_eq, decide_eq_false_iff_not] at hok
  have hOwn : owned ≤ p.maxGpuBytes := by omega
  have hSusp : p.suspendTargetBytes ≤ p.maxGpuBytes := by omega
  refine ⟨hOwn, hSusp, ?_⟩
  unfold utilizationBps
  have hne : p.maxGpuBytes ≠ 0 := by omega
  simp only [hne, ↓reduceIte]
  exact Nat.div_le_of_le_mul (Nat.mul_le_mul_right 10000 hOwn)

structure ReplayDigest where
  streamHash : Nat
  passGraphHash : Nat
  overdrawHash : Nat
  framebufferHash : Nat
  textProofDigest : Nat
  geometryProofDigest : Nat
  deriving DecidableEq

/-- Fail-closed replay gate predicate: non-zero baseline framebuffer hash or proof digest cannot drop to 0. -/
def replayGatePasses (base rep : ReplayDigest) (budgetOk requireFormal : Bool) : Bool :=
  decide (base.streamHash = rep.streamHash) &&
  decide (base.passGraphHash = rep.passGraphHash) &&
  decide (base.overdrawHash = rep.overdrawHash) &&
  (decide (base.framebufferHash = 0) || decide (base.framebufferHash = rep.framebufferHash)) &&
  budgetOk &&
  (!requireFormal || (decide (rep.textProofDigest ≠ 0) &&
    (decide (base.textProofDigest = 0) || decide (base.textProofDigest = rep.textProofDigest)))) &&
  (!requireFormal || (decide (rep.geometryProofDigest ≠ 0) &&
    (decide (base.geometryProofDigest = 0) || decide (base.geometryProofDigest = rep.geometryProofDigest))))

/-- **Replay Gate Reflexivity, Transitivity & Fail-Closed Drift Rejection Theorem**. -/
theorem replay_gate_reflexive_transitive_and_fail_closed (d1 d2 d3 : ReplayDigest) :
    (d1.textProofDigest ≠ 0 → d1.geometryProofDigest ≠ 0 → replayGatePasses d1 d1 true true = true) ∧
    (replayGatePasses d1 d2 true true = true → replayGatePasses d2 d3 true true = true →
      replayGatePasses d1 d3 true true = true) ∧
    (d1.framebufferHash ≠ 0 → d2.framebufferHash = 0 → replayGatePasses d1 d2 true false = false) ∧
    (d2.textProofDigest = 0 → replayGatePasses d1 d2 true true = false) ∧
    (d2.geometryProofDigest = 0 → replayGatePasses d1 d2 true true = false) := by
  refine ⟨?_, ?_, ?_, ?_, ?_⟩
  · intro ht hg; unfold replayGatePasses; simp [ht, hg]
  · intro h12 h23
    unfold replayGatePasses at h12 h23 ⊢
    simp only [Bool.and_eq_true, Bool.or_eq_true, Bool.not_true, Bool.false_or, decide_eq_true_eq] at h12 h23 ⊢
    refine ⟨⟨⟨⟨⟨⟨h12.1.1.1.1.1.1.trans h23.1.1.1.1.1.1, h12.1.1.1.1.1.2.trans h23.1.1.1.1.1.2⟩,
      h12.1.1.1.1.2.trans h23.1.1.1.1.2⟩, ?_⟩, trivial⟩, ⟨h23.1.2.1, ?_⟩⟩, ⟨h23.2.1, ?_⟩⟩
    · rcases h12.1.1.1.2 with h0 | heq
      · exact Or.inl h0
      · rcases h23.1.1.1.2 with h20 | heq2
        · exact Or.inl (heq.trans h20)
        · exact Or.inr (heq.trans heq2)
    · rcases h12.1.2.2 with h0 | heq
      · exact Or.inl h0
      · rcases h23.1.2.2 with h20 | heq2
        · exact Or.inl (heq.trans h20)
        · exact Or.inr (heq.trans heq2)
    · rcases h12.2.2 with h0 | heq
      · exact Or.inl h0
      · rcases h23.2.2 with h20 | heq2
        · exact Or.inl (heq.trans h20)
        · exact Or.inr (heq.trans heq2)
  · intro hfb1 hfb2; unfold replayGatePasses; simp [hfb1, hfb2]
  · intro ht0; unfold replayGatePasses; simp [ht0]
  · intro hg0; unfold replayGatePasses; simp [hg0]

/-- **Mathematically Grounded CI Replay Gate Composition Theorem**:
    Composes `PGFC` v1 replay verification with ProGPU's Lean 4 text-stack proofs
    (`TextShapingAtlasRenderPipeline`) and geometry/scene-replay proofs (`SceneReplayMaskHitPipeline`). -/
theorem deterministic_replay_gate_composes_text_and_geometry_proofs
    (base rep : ReplayDigest) (hGate : replayGatePasses base rep true true = true)
    (shelf : ShelfAlloc) (gw gh : Nat) (hShelf : canPlaceOnShelf shelf gw gh = true)
    (cStart cEnd textLen bidiLevel : Nat)
    (hCluster : cStart ≤ cEnd ∧ cEnd ≤ textLen) (hBidi : bidiLevel ≤ maxBidiDepth)
    (sc sa dc da : Nat) (hs : sc ≤ sa) (hsa : sa ≤ 255) (hd : dc ≤ da) (hda : da ≤ 255)
    (vp layer : ClipRect) (px py : Int) (st : ReplayStacks) :
    base.streamHash = rep.streamHash ∧ base.passGraphHash = rep.passGraphHash ∧
    base.overdrawHash = rep.overdrawHash ∧
    (base.framebufferHash ≠ 0 → base.framebufferHash = rep.framebufferHash) ∧
    rep.textProofDigest ≠ 0 ∧ rep.geometryProofDigest ≠ 0 ∧
    (placeOnShelf shelf gw gh).cursorX ≤ shelf.atlasW ∧ bidiLevel ≤ 125 ∧
    premulOverChannel sc sa dc ≤ premulOverAlpha sa da ∧
    ((vp.intersect layer).contains px py ↔ vp.contains px py ∧ layer.contains px py) ∧
    (popLayer (pushLayer st)).layerDepth = st.layerDepth := by
  unfold replayGatePasses at hGate
  simp only [Bool.and_eq_true, Bool.or_eq_true, Bool.not_true, Bool.false_or, decide_eq_true_eq] at hGate
  have hShelfP := text_shaping_atlas_shelf_in_bounds_and_disjoint shelf gw gh hShelf
  have hBidiP := shaping_bidi_cluster_and_level_preservation cStart cEnd textLen bidiLevel hCluster hBidi
  have hPremul := text_rasterizer_to_group_blend_premul_closure sc sa dc da hs hsa hd hda
  have hScissor := scissor_clip_hit_test_composition_sound vp layer px py
  have hStack := scene_replay_layer_push_pop_stack_and_monotonic_mask_cursor st
  refine ⟨hGate.1.1.1.1.1.1, hGate.1.1.1.1.1.2, hGate.1.1.1.1.2, ?_,
    hGate.1.2.1, hGate.2.1, hShelfP.2.1, hBidiP.2.2, hPremul.1, hScissor, hStack.1⟩
  intro hnz
  rcases hGate.1.1.1.2 with h0 | heq
  · exact absurd h0 hnz
  · exact heq

end ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate
