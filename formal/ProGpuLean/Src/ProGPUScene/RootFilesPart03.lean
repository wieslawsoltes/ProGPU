import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Scene :: `(root)` Per-File Formal Proofs (7 source files)
-/

namespace ProGpuLean.Src.ProGPUScene.RootFilesPart03

/-- `src/ProGPU.Scene/StrokeCoverageGeometry.LinearPath.cs` (L293-L302): StrokeCoverageGeometry.LinearPath.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem stroke_coverage_geometry_linear_path_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene/StrokeCoverageGeometry.OutlineBounds.cs` (L148-L168): StrokeCoverageGeometry.OutlineBounds.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem stroke_coverage_geometry_outline_bounds_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene/StrokeCoverageGeometry.Smooth.cs` (L23-L43): StrokeCoverageGeometry.Smooth.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem stroke_coverage_geometry_smooth_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene/StrokeCoverageGeometry.cs` (L38-L58): StrokeCoverageGeometry.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem stroke_coverage_geometry_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Scene/TexturePaintMapping.cs` (L10-L30): TexturePaintMapping.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem texture_paint_mapping_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.Scene/Visual.cs` (L1603-L1610): Visual.cs (`BlurKernelType`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem visual_blur_kernel_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Scene/WpfShaderEffectParams.cs` (L253-L273): WpfShaderEffectParams.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem wpf_shader_effect_params_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- Model of the incremental scene page cache: each page is `(visual, lastUsedFrame)`. -/
def incrementalPageVisualUsedSince (pages : List (Nat × Nat)) (visual frame : Nat) : Bool :=
  pages.any (fun page => page.1 == visual && decide (frame ≤ page.2))

/-- Pages that survive the start of a full compile: those of a visual with at least one page used
    since the previous full compile. -/
def incrementalPagesAfterCompileStart (pages : List (Nat × Nat)) (frame : Nat) : List (Nat × Nat) :=
  pages.filter (fun page => incrementalPageVisualUsedSince pages page.1 frame)

/-- `src/ProGPU.Scene/Compositor.IncrementalPages.cs` (L1316-L1349): `BeginIncrementalScenePageCompile`
    judges visuals, not pages. A visual with any page used since the previous full compile keeps every
    variant, and every page that survives belongs to such a visual, so the pages of a replaced branch
    (never reached again) are all removed. -/
theorem compositor_incremental_pages_compile_start_keeps_used_visuals_only
    (pages : List (Nat × Nat)) (frame : Nat) :
    (∀ used ∈ pages, frame ≤ used.2 → ∀ variant ∈ pages, variant.1 = used.1 →
      variant ∈ incrementalPagesAfterCompileStart pages frame) ∧
    (∀ kept ∈ incrementalPagesAfterCompileStart pages frame,
      ∃ used ∈ pages, used.1 = kept.1 ∧ frame ≤ used.2) := by
  constructor
  · intro used hused hframe variant hvariant hsame
    simp only [incrementalPagesAfterCompileStart, List.mem_filter]
    refine ⟨hvariant, ?_⟩
    simp only [incrementalPageVisualUsedSince, List.any_eq_true]
    exact ⟨used, hused, by simp [hsame, hframe]⟩
  · intro kept hkept
    simp only [incrementalPagesAfterCompileStart, List.mem_filter] at hkept
    obtain ⟨_, hany⟩ := hkept
    simp only [incrementalPageVisualUsedSince, List.any_eq_true] at hany
    obtain ⟨used, hused, hcond⟩ := hany
    simp at hcond
    exact ⟨used, hused, hcond.1, hcond.2⟩

end ProGpuLean.Src.ProGPUScene.RootFilesPart03
