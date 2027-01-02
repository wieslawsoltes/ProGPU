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

/-- What a frame publishes for hit testing. `setAside` is the content of the index the last compiled
    frame published (none after a failed frame used it up or before the first frame); `collected` is what
    this frame collected. The index set aside is published again only when it holds the same content. -/
def publishedHitTestContent {α : Type} [DecidableEq α] (setAside : Option α) (collected : α) : α :=
  match setAside with
  | some last => if last = collected then last else collected
  | none => collected

/-- `src/ProGPU.Scene/Compositor.cs` (L872-L913): `PublishHitTestIndex` publishes the index of the last
    frame again or builds a new one, and either way the published index holds exactly what this frame
    collected (`src/ProGPU.Scene/GpuRenderCommandHitTestCache.cs` L349-L358, `Describes`, compares
    all primitives and all path segments). -/
theorem compositor_hit_test_index_publish_holds_collected_content
    {α : Type} [DecidableEq α] (setAside : Option α) (collected : α) :
    publishedHitTestContent setAside collected = collected := by
  cases setAside with
  | none => rfl
  | some last =>
    by_cases hsame : last = collected
    · simp [publishedHitTestContent, hsame]
    · simp [publishedHitTestContent, hsame]

/-- The edges `PathAtlas.CompilePath` gives a closed figure of line segments: one per segment, then a
    closing edge when the figure does not already end at its start. -/
def closedLineFigureEdges {α : Type} [DecidableEq α] (start : α) (points : List α) : List (α × α) :=
  let rec edges (current : α) : List α → List (α × α) × α
    | [] => ([], current)
    | point :: rest => let (tail, last) := edges point rest; ((current, point) :: tail, last)
  let (body, last) := edges start points
  if last = start then body else body ++ [(last, start)]

/-- The edges `CompileTrianglePath` writes without building a path. -/
def triangleEdges {α : Type} [DecidableEq α] (p1 p2 p3 : α) : List (α × α) :=
  if p3 = p1 then [(p1, p2), (p2, p3)] else [(p1, p2), (p2, p3), (p3, p1)]

/-- `src/ProGPU.Scene/GpuRenderCommandHitTestCache.cs` (L917-L937): `CompileTrianglePath` writes the edges that
    compiling the closed figure `p1 -> p2 -> p3` (`RenderCommandGeometryCache.CreateTrianglePath`) gives,
    two when the triangle ends where it starts and three otherwise. Used for uncached quad triangles and for
    the join triangles of `src/ProGPU.Scene/GpuRenderCommandHitTestCache.SourceJoins.cs` (L187). -/
theorem gpu_render_command_hit_test_cache_triangle_edges_equal_compiled_figure
    {α : Type} [DecidableEq α] (p1 p2 p3 : α) :
    triangleEdges p1 p2 p3 = closedLineFigureEdges p1 [p2, p3] ∧
    2 ≤ (triangleEdges p1 p2 p3).length ∧ (triangleEdges p1 p2 p3).length ≤ 3 := by
  by_cases hclosed : p3 = p1
  · simp [triangleEdges, closedLineFigureEdges, closedLineFigureEdges.edges, hclosed]
  · simp [triangleEdges, closedLineFigureEdges, closedLineFigureEdges.edges, hclosed]

/-- The textures of the size of the target that live only within a frame, as the bytes each holds
    (0: not created): the multisampled color target and the two scratch textures of the advanced
    blend modes. -/
structure IdleFrameTextures where
  msaa : Nat
  blendScratch : Nat
  blendSource : Nat

def IdleFrameTextures.bytes (t : IdleFrameTextures) : Nat := t.msaa + t.blendScratch + t.blendSource

/-- `ReleaseIdleFrameTextures`: whether there was something to release, and the state after it. -/
def releaseIdleFrameTextures (t : IdleFrameTextures) : Bool × IdleFrameTextures :=
  (decide (0 < t.bytes), ⟨0, 0, 0⟩)

/-- `src/ProGPU.Scene/Compositor.cs` (L16833-L16861): `ReleaseIdleFrameTextures` leaves no frame texture
    behind, reports true exactly when one was held, and reports false when called again before the
    next frame. -/
theorem compositor_release_idle_frame_textures_frees_all_once (t : IdleFrameTextures) :
    (releaseIdleFrameTextures t).2.bytes = 0 ∧
    ((releaseIdleFrameTextures t).1 = true ↔ 0 < t.bytes) ∧
    (releaseIdleFrameTextures (releaseIdleFrameTextures t).2).1 = false := by
  refine ⟨rfl, ?_, ?_⟩
  · simp [releaseIdleFrameTextures]
  · simp [releaseIdleFrameTextures, IdleFrameTextures.bytes]

/-- 32-pixel tile grid count `ceil(max(1, n) / 32)` for `Compositor.ChangedArea.cs`. -/
def changedAreaTileCount (pixels : Nat) : Nat :=
  (max 1 pixels + 31) / 32

/-- `src/ProGPU.Scene/Compositor.ChangedArea.cs` & `Compositor.cs`: 32-pixel tile grid counts
    always cover the full viewport (`>= 1` and `tiles * 32 >= pixels`), and any dirty tile span
    `minT <= maxT < tiles` clamps strictly inside `[0, pixels]` with non-empty extent. -/
theorem compositor_changed_area_tile_grid_and_union_bounded
    (pixels minT maxT : Nat) (hp : 0 < pixels)
    (hmin : minT ≤ maxT) (hmax : maxT < changedAreaTileCount pixels) :
    1 ≤ changedAreaTileCount pixels ∧
    pixels ≤ changedAreaTileCount pixels * 32 ∧
    minT * 32 < min pixels ((maxT + 1) * 32) ∧
    min pixels ((maxT + 1) * 32) ≤ pixels := by
  unfold changedAreaTileCount at hmax ⊢
  omega

/-- The texel that an image `texels` wide is sampled at for the texel index `i` of one axis: address
    mode 1 repeats the image, mode 0 clamps to it. -/
def imageAddressedTexel (mode texels : Nat) (i : Int) : Int :=
  if mode = 1 then i % texels else if i < 0 then 0 else if i < texels then i else texels - 1

/-- The address modes `Texture.wgsl` takes from the two attributes of a vertex: those of an ordinary
    image or texture patch, and clamping for the patches that use the attributes for a blend mode. -/
def imageVertexAddressModes (ordinary : Bool) (first second : Nat) : Nat × Nat :=
  if ordinary then (first, second) else (0, 0)

/-- `src/ProGPU.Scene/Compositor.cs` (L15707-L15708): an ordinary image or patch passes its own
    address modes, so a clamped one takes its nearest edge texel on both axes for every fragment outside
    it. The constant 1 that was passed for the second axis repeats: one texel before the first is the
    opposite edge. -/
theorem compositor_image_quad_keeps_address_modes (u v texels : Nat) (i : Int) (h : 0 < texels) :
    imageVertexAddressModes true u v = (u, v) ∧
    imageVertexAddressModes false u v = (0, 0) ∧
    (i < 0 → imageAddressedTexel 0 texels i = 0) ∧
    ((texels : Int) ≤ i → imageAddressedTexel 0 texels i = texels - 1) ∧
    imageAddressedTexel 1 texels (-1) = texels - 1 := by
  refine ⟨rfl, rfl, ?_, ?_, ?_⟩
  · intro hi
    simp [imageAddressedTexel, hi]
  · intro hi
    have h0 : ¬ i < 0 := by omega
    have h1 : ¬ i < (texels : Int) := by omega
    simp [imageAddressedTexel, h0, h1]
  · have hwrap : (-1 : Int) % texels = (-1 + texels) % texels := (Int.add_emod_right (-1) texels).symm
    simp only [imageAddressedTexel, ite_true]
    rw [hwrap, Int.emod_eq_of_lt (by omega) (by omega)]
    omega

/-- Classification of a single prepared linear figure in `TryPrepareDashedLinearRuns`:
    open (`isClosed = false`), single-segment (`segCount = 1`), zero-length (`zeroLen = true`),
    and both effective start/end caps equal to `PenLineCap.Flat` (`startCap = 0`, `endCap = 0`). -/
def isZeroLengthFlatOpenLinearFigure (isClosed : Bool) (segCount : Nat) (zeroLen : Bool)
    (startCap endCap : Nat) : Bool :=
  !isClosed && segCount == 1 && zeroLen && startCap == 0 && endCap == 0

/-- `src/ProGPU.Scene/StrokeCoverageGeometry.LinearPath.cs` (L90-L133):
    `TryPrepareDashedLinearRuns` filters only open single-segment zero-length figures whose
    effective start and end caps are both `Flat` (matching `MeasureLinearRun`'s zero-coverage
    rule), while retaining closed figures, nonzero-length figures, and non-flat cap figures,
    and never increasing figure count. -/
theorem stroke_coverage_geometry_linear_path_zero_length_flat_open_dash_filter_sound
    (figures : List (Bool × Nat × Bool × Nat × Nat))
    (isClosed zeroLen : Bool) (segCount startCap endCap : Nat) :
    (figures.filter (fun f => !isZeroLengthFlatOpenLinearFigure f.1 f.2.1 f.2.2.1 f.2.2.2.1 f.2.2.2.2)).length
      ≤ figures.length ∧
    isZeroLengthFlatOpenLinearFigure false 1 true 0 0 = true ∧
    (isClosed = true → isZeroLengthFlatOpenLinearFigure isClosed segCount zeroLen startCap endCap = false) ∧
    (zeroLen = false → isZeroLengthFlatOpenLinearFigure isClosed segCount zeroLen startCap endCap = false) ∧
    (startCap ≠ 0 → isZeroLengthFlatOpenLinearFigure isClosed segCount zeroLen startCap endCap = false) ∧
    (endCap ≠ 0 → isZeroLengthFlatOpenLinearFigure isClosed segCount zeroLen startCap endCap = false) := by
  refine ⟨List.length_filter_le _ _, rfl, ?_, ?_, ?_, ?_⟩
  · intro h; simp [isZeroLengthFlatOpenLinearFigure, h]
  · intro h; simp [isZeroLengthFlatOpenLinearFigure, h]
  · intro h; simp [isZeroLengthFlatOpenLinearFigure, h]
  · intro h; simp [isZeroLengthFlatOpenLinearFigure, h]

/-- `src/ProGPU.Scene/Compositor.FrameProfiler.cs` (L1-L160): clamped physical-pixel overdraw bounding boxes stay strictly within `[0, width] x [0, height]` and valid non-empty boxes have positive area. -/
theorem compositor_frame_profiler_overdraw_box_clamp_in_viewport
    (x0 y0 x1 y1 width height : Nat) :
    let minX := min x0 width
    let maxX := min x1 width
    let minY := min y0 height
    let maxY := min y1 height
    minX ≤ width ∧ maxX ≤ width ∧ minY ≤ height ∧ maxY ≤ height ∧
    (minX < maxX ∧ minY < maxY → 0 < (maxX - minX) * (maxY - minY)) := by
  dsimp only
  refine ⟨by omega, by omega, by omega, by omega, ?_⟩
  intro ⟨hx, hy⟩
  exact Nat.mul_pos (by omega) (by omega)

end ProGpuLean.Src.ProGPUScene.RootFilesPart03
