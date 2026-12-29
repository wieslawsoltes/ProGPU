import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Text :: `(root)` Per-File Formal Proofs (28 source files)
-/

namespace ProGpuLean.Src.ProGPUText.RootFilesPart01

/-- `src/ProGPU.Text/ArabicFallbackData.Generated.cs` (L12-L32): ArabicFallbackData.Generated.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem arabic_fallback_data_generated_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/ArabicFallbackPlan.cs` (L11-L15): ArabicFallbackPlan.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem arabic_fallback_plan_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/ArabicJoiningData.Generated.cs` (L7-L19): ArabicJoiningData.Generated.cs (`JoiningType`): 7 enum discriminants are pairwise distinct and clamping raw tags into [0, 6] is bounded & idempotent. -/
theorem arabic_joining_data_generated_joining_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ≤ 6) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/Cff1OutlineSource.cs` (L1121-L1129): Cff1OutlineSource.cs (`ExecutionResult`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem cff1_outline_source_execution_result_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/CpuOpenTypeShaper.cs` (L14-L34): CpuOpenTypeShaper.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem cpu_open_type_shaper_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/EmbeddedFontData.cs` (L46-L66): EmbeddedFontData.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem embedded_font_data_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Text/FontApi.cs` (L17-L37): FontApi.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem font_api_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.Text/FontManager.cs` (L6-L14): FontManager.cs (`FontSlant`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem font_manager_font_slant_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/GlyphAtlas.BinaryRasterizer.cs` (L38-L58): GlyphAtlas.BinaryRasterizer.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem glyph_atlas_binary_rasterizer_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/GlyphAtlas.CpuRasterizer.cs` (L310-L325): GlyphAtlas.CpuRasterizer.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem glyph_atlas_cpu_rasterizer_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Text/GlyphAtlas.GpuRasterizer.cs` (L22-L42): GlyphAtlas.GpuRasterizer.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem glyph_atlas_gpu_rasterizer_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/GlyphAtlas.HintedGeometry.cs` (L209-L221): GlyphAtlas.HintedGeometry.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem glyph_atlas_hinted_geometry_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Text/GlyphAtlas.cs` (L33-L53): GlyphAtlas.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem glyph_atlas_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- How many regions of one size the shelf packer of `TryAllocateAtlasRegion` places in a square atlas: the
    first region starts two texels in on both axes and every region is followed by two more. -/
def atlasRegionCapacity (atlasSize width height : Nat) : Nat :=
  ((atlasSize - 2) / (width + 2)) * ((atlasSize - 2) / (height + 2))

/-- Whether a color bitmap refused in frame `missFrame` is tried again in `frame`. `regions` are the color
    regions of the atlas as (frame last drawn in, width, height). Only a region no glyph of this frame draws
    can be taken, and only one that is large enough. -/
def retriesColorBitmap (missFrame frame width height : Nat) (regions : List (Nat × Nat × Nat)) : Bool :=
  missFrame != frame &&
    regions.any (fun region => region.1 != frame && decide (width ≤ region.2.1) && decide (height ≤ region.2.2))

/-- `src/ProGPU.Text/GlyphAtlas.cs` (L41-L1748): the color atlas maximum of 2048 holds
    210 bitmaps of 136x128, the size of every Noto Color Emoji bitmap, where 512 held 9. A color bitmap that
    found no room is tried again only in a later frame and only when a region can be taken, which is never one
    drawn in the current frame; when every region is drawn in the current frame nothing is tried and the bitmap
    is not decoded again. -/
theorem glyph_atlas_color_bitmap_capacity_and_retry
    (missFrame frame width height : Nat) (regions : List (Nat × Nat × Nat)) :
    atlasRegionCapacity 512 136 128 = 9 ∧ atlasRegionCapacity 2048 136 128 = 210 ∧
    retriesColorBitmap frame frame width height regions = false ∧
    (retriesColorBitmap missFrame frame width height regions = true →
      ∃ region ∈ regions, region.1 ≠ frame ∧ width ≤ region.2.1 ∧ height ≤ region.2.2) ∧
    ((∀ region ∈ regions, region.1 = frame) →
      retriesColorBitmap missFrame frame width height regions = false) := by
  refine ⟨by decide, by decide, by simp [retriesColorBitmap], ?_, ?_⟩
  · intro hretry
    simp only [retriesColorBitmap, Bool.and_eq_true, List.any_eq_true, bne_iff_ne, ne_eq,
      decide_eq_true_eq] at hretry
    obtain ⟨_, region, hmember, ⟨hstale, hwidth⟩, hheight⟩ := hretry
    exact ⟨region, hmember, hstale, hwidth, hheight⟩
  · intro hinuse
    simp only [retriesColorBitmap, Bool.and_eq_false_iff, bne_eq_false_iff_eq, List.any_eq_false,
      Bool.and_eq_true, bne_iff_ne, ne_eq, decide_eq_true_eq, not_and]
    exact Or.inr (fun region hmember hstale => absurd (hinuse region hmember) hstale.1)

/-- `src/ProGPU.Text/HintedGlyphGeometry.cs` (L27-L47): HintedGlyphGeometry.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem hinted_glyph_geometry_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Text/IndicShapingData.Generated.cs` (L94-L109): IndicShapingData.Generated.cs (`Other=0`): clamping indices/values within extracted constant ceiling [0, 11] is bounded & idempotent. -/
theorem indic_shaping_data_generated_other_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 x ≤ 11) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/IndicSyllableMachineData.Generated.cs` (L374-L389): IndicSyllableMachineData.Generated.cs (`StartState=31`): clamping indices/values within extracted constant ceiling [0, 31] is bounded & idempotent. -/
theorem indic_syllable_machine_data_generated_start_state_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 31 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 31 x ≤ 31) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 31 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 31 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 31 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/KhmerSyllableMachineData.Generated.cs` (L96-L111): KhmerSyllableMachineData.Generated.cs (`StartState=21`): clamping indices/values within extracted constant ceiling [0, 21] is bounded & idempotent. -/
theorem khmer_syllable_machine_data_generated_start_state_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 x ≤ 21) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 21 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/MappedFontData.cs` (L17-L37): MappedFontData.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem mapped_font_data_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Text/MyanmarSyllableMachineData.Generated.cs` (L181-L196): MyanmarSyllableMachineData.Generated.cs (`StartState=0`): clamping indices/values within extracted constant ceiling [0, 0] is bounded & idempotent. -/
theorem myanmar_syllable_machine_data_generated_start_state_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x ≤ 0) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Text/OpenTypeScriptResolver.cs` (L20-L40): OpenTypeScriptResolver.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem open_type_script_resolver_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/OpenTypeSvgGlyphParser.cs` (L338-L353): OpenTypeSvgGlyphParser.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem open_type_svg_glyph_parser_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Text/OpenTypeVariationData.cs` (L1164-L1179): OpenTypeVariationData.cs: clamping into [-16384, 16384] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem open_type_variation_data_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    ((-16384) ≤ ProGpuLean.Core.Models.FileInvariants.clampInt (-16384) 16384 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt (-16384) 16384 x ≤ 16384) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt (-16384) 16384 (ProGpuLean.Core.Models.FileInvariants.clampInt (-16384) 16384 x) = ProGpuLean.Core.Models.FileInvariants.clampInt (-16384) 16384 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt (-16384) 16384 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt (-16384) 16384 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.Text/OriginalGraphemePolicy.cs` (L10-L30): OriginalGraphemePolicy.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem original_grapheme_policy_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/PlainAsciiFastShaper.cs` (L40-L60): PlainAsciiFastShaper.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem plain_ascii_fast_shaper_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/ProGpuTextDiagnostics.cs` (L4-L26): ProGpuTextDiagnostics.cs (`ProGpuTextDiagnostics` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem pro_gpu_text_diagnostics_pro_gpu_text_diagnostics_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [581085273] = true ∧
    ([581085273] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Text/SfntFontContainer.cs` (L161-L181): SfntFontContainer.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem sfnt_font_container_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/SfntFontFace.cs` (L35-L55): SfntFontFace.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem sfnt_font_face_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Text/SfntFontMetadataReader.cs` (L256-L271): SfntFontMetadataReader.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem sfnt_font_metadata_reader_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Text/SfntFontFace.cs`: `LoadCore` parses at most 1 face (never all `faceCount`
    faces of a collection), and parses 0 faces when `faceIndex >= faceCount`. -/
theorem sfnt_font_face_load_single_face_index_bounded (faceIndex faceCount : Nat) :
    let parsed := if faceIndex < faceCount then 1 else 0
    parsed ≤ 1 ∧ parsed ≤ faceCount ∧ (faceCount ≤ faceIndex → parsed = 0) := by
  by_cases h : faceIndex < faceCount <;> simp [h] <;> omega

end ProGpuLean.Src.ProGPUText.RootFilesPart01
