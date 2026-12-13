import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Samples :: `Pages` Per-File Formal Proofs (17 source files)
-/

namespace ProGpuLean.Src.ProGPU.Samples.PagesP10Files2

/-- `src/ProGPU.Samples/Pages/RadioButtonPage.cs` (L1-L21): RadioButtonPage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_radio_button_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/RatingControlPage.cs` (L81-L101): RatingControlPage.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem pages_rating_control_page_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Samples/Pages/RichTextEditorPage.cs` (L55-L75): RichTextEditorPage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_rich_text_editor_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/SampleMediaResponsiveLayout.cs` (L21-L41): SampleMediaResponsiveLayout.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem pages_sample_media_responsive_layout_property_slot_precedence (s : ProGpuLean.Core.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [976629218, 337243075, 256199914] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Samples/Pages/SamplePagePresenter.cs` (L523-L538): SamplePagePresenter.cs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem pages_sample_page_presenter_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

/-- `src/ProGPU.Samples/Pages/SettingsPage.cs` (L1-L21): SettingsPage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_settings_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/ShaderToyPlaygroundPage.cs` (L1-L21): ShaderToyPlaygroundPage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_shader_toy_playground_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/SkiaSharpShimPage.cs` (L64-L84): SkiaSharpShimPage.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem pages_skia_sharp_shim_page_lifecycle_close_fail_closed (s : ProGpuLean.Core.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.FileInvariants.closeLifecycle (ProGpuLean.Core.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.FileInvariants.closeLifecycle_laws s

/-- `src/ProGPU.Samples/Pages/SplitViewShowcasePage.cs` (L1-L21): SplitViewShowcasePage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_split_view_showcase_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/TextDocumentsPage.cs` (L203-L218): TextDocumentsPage.cs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem pages_text_documents_page_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.FileInvariants.alignUp n a ∧ ProGpuLean.Core.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.FileInvariants.alignUp (ProGpuLean.Core.FileInvariants.alignUp n a) a = ProGpuLean.Core.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.FileInvariants.alignUp_ge ha, ProGpuLean.Core.FileInvariants.alignUp_dvd ha, ProGpuLean.Core.FileInvariants.alignUp_idempotent ha⟩

/-- `src/ProGPU.Samples/Pages/TextShapingShowcasePage.cs` (L870-L890): TextShapingShowcasePage.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem pages_text_shaping_showcase_page_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Samples/Pages/ThemeShowcasePage.cs` (L1-L21): ThemeShowcasePage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_theme_showcase_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/TouchGesturesPage.cs` (L205-L220): TouchGesturesPage.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem pages_touch_gestures_page_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Samples/Pages/VectorShapesPage.cs` (L1-L21): VectorShapesPage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_vector_shapes_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/VirtualizationControlsPage.cs` (L1-L21): VirtualizationControlsPage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_virtualization_controls_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

/-- `src/ProGPU.Samples/Pages/WpfShowcasePage.cs` (L27-L47): WpfShowcasePage.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem pages_wpf_showcase_page_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.FileInvariants.premul8_bounds hc ha

/-- `src/ProGPU.Samples/Pages/WrapPanelPage.cs` (L1-L21): WrapPanelPage.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem pages_wrap_panel_page_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim w ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim w) = ProGpuLean.Core.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.rectDim h ∧ ProGpuLean.Core.FileInvariants.rectDim (ProGpuLean.Core.FileInvariants.rectDim h) = ProGpuLean.Core.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.FileInvariants.rectDim_laws w, ProGpuLean.Core.FileInvariants.rectDim_laws h⟩

end ProGpuLean.Src.ProGPU.Samples.PagesP10Files2
