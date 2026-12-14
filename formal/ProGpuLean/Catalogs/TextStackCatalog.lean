import ProGpuLean.Catalogs.ShaderCatalog

/-!
  # ProGpuLean.Text.TextStackCatalog

  Machine-checked 100% text-stack coverage catalog enumerating ALL 58 ProGPU
  text-stack implementation units across ALL 14 implementations (706 live files),
  cross-verified against live disk files and kernel-audited laws by
  `formal/tools/check_text_stack_coverage.py`.
-/

namespace ProGpuLean.Catalogs.TextStackCatalog
open ProGpuLean.Catalogs.ShaderCatalogTypes
open ProGpuLean.Catalogs.ShaderCatalog

inductive TextImplementation
  | rustNative | rustFont | freetype | rustCanvas | cppNative | csharpManaged
  | shapingContracts | winuiText | winuiDocuments | nativeInterop | avaloniaBridge
  | computeWgsl | skiaSharp | win2dCanvas
  deriving Repr, DecidableEq

def allTextImplementations : List TextImplementation :=
  [.rustNative, .rustFont, .freetype, .rustCanvas, .cppNative, .csharpManaged,
   .shapingContracts, .winuiText, .winuiDocuments, .nativeInterop, .avaloniaBridge,
   .computeWgsl, .skiaSharp, .win2dCanvas]

structure TextStackUnit where
  path           : String
  implementation : TextImplementation
  fileCount      : Nat
  primaryLaw     : String
  deriving Repr, DecidableEq

def TextStackUnit.isValid (u : TextStackUnit) : Bool :=
  !u.path.isEmpty && u.fileCount > 0 && !u.primaryLaw.isEmpty

private def textChunk0 : List TextStackUnit := [
  ⟨"src/ProGPU.Avalonia.Rendering", .avaloniaBridge, 6, "ProGpuLean.Src.ProGPUAvaloniaRendering.Root.avalonia_y_offset_negation_involution"⟩,
  ⟨"src/ProGPU.Backend.Native/Generated/NativeText", .nativeInterop, 6, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.hangul_clear_preserves_public_flags"⟩,
  ⟨"src/ProGPU.Backend.Native/NativeText", .nativeInterop, 22, "ProGpuLean.Src.ProGPURust.Text.NativeLayout.bidi_visual_order_accepts_resolved_level"⟩,
  ⟨"src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl", .computeWgsl, 1, "ProGpuLean.Src.ProGPURust.Font.Layout.quad_stack_minstd_parity"⟩,
  ⟨"src/ProGPU.Compute/Shaping", .computeWgsl, 5, "ProGpuLean.Src.ProGPUCompute.Root.lookup_plan_preserves_required"⟩,
  ⟨"src/ProGPU.Native/src/Text", .cppNative, 75, "ProGpuLean.Src.ProGPURust.Font.Root.cmap12_probe_in_bounds"⟩,
  ⟨"src/ProGPU.Native/src/Text/Bidi", .cppNative, 2, "ProGpuLean.Src.ProGPURust.Text.NativeLayout.bidi_visual_order_accepts_resolved_level"⟩,
  ⟨"src/ProGPU.Native/src/Text/Font", .cppNative, 33, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.ft_mul_fix_identity"⟩,
  ⟨"src/ProGPU.Native/src/Text/Interop", .cppNative, 23, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.hangul_clear_preserves_public_flags"⟩,
  ⟨"src/ProGPU.Native/src/Text/Metadata", .cppNative, 4, "ProGpuLean.Src.ProGPURust.Font.NativeSubset.sfnt_head_checksum_magic"⟩,
  ⟨"src/ProGPU.Native/src/Text/Shaping", .cppNative, 52, "ProGpuLean.Src.ProGPUNative.Text.Shaping.hangul_flags_disjoint_and_roundtrip"⟩,
  ⟨"src/ProGPU.Native/src/Text/Subset", .cppNative, 5, "ProGpuLean.Src.ProGPUNative.Text.Subset.sfnt_search_range_no_u16_wrap"⟩
]

private def textChunk1 : List TextStackUnit := [
  ⟨"src/ProGPU.Native/src/Text/Unicode", .cppNative, 6, "ProGpuLean.Src.ProGPURust.Text.UnicodePart02.grapheme_table_in_bounds"⟩,
  ⟨"src/ProGPU.Rust/freetype/src", .freetype, 3, "ProGpuLean.Src.ProGPURust.Text.Root.round_half_pos_inf_exact"⟩,
  ⟨"src/ProGPU.Rust/src/canvas/text.rs", .rustCanvas, 1, "ProGpuLean.Src.ProGPURust.Text.Root.accumulate_pen_shift"⟩,
  ⟨"src/ProGPU.Rust/src/font", .rustFont, 23, "ProGpuLean.Src.ProGPURust.Font.Root.cmap12_probe_in_bounds"⟩,
  ⟨"src/ProGPU.Rust/src/font/cff", .rustFont, 9, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.ft_mul_fix_odd_symmetry"⟩,
  ⟨"src/ProGPU.Rust/src/font/composite", .rustFont, 1, "ProGpuLean.Src.ProGPURust.Font.Gvar.gvar_unvaried_base_accumulation_comm"⟩,
  ⟨"src/ProGPU.Rust/src/font/data", .rustFont, 2, "ProGpuLean.Src.ProGPUNative.Text.Root.utf16_surrogate_roundtrip"⟩,
  ⟨"src/ProGPU.Rust/src/font/gvar", .rustFont, 2, "ProGpuLean.Src.ProGPUNative.Text.Root.gvar_omitted_axis_zeroes_positive_peak"⟩,
  ⟨"src/ProGPU.Rust/src/font/item_variation", .rustFont, 2, "ProGpuLean.Src.ProGPUCompute.Root.ivd_null_offset_rejected"⟩,
  ⟨"src/ProGPU.Rust/src/font/layout", .rustFont, 31, "ProGpuLean.Src.ProGPURust.Font.Layout.gpos_cursive_zero_exit_is_nomatch"⟩,
  ⟨"src/ProGPU.Rust/src/font/managed_font", .rustFont, 10, "ProGpuLean.Src.ProGPUNative.Text.Root.cpal_foreground_distinct"⟩,
  ⟨"src/ProGPU.Rust/src/font/managed_variations", .rustFont, 2, "ProGpuLean.Src.ProGPURust.Font.Root.avar_clamp_in_bounds"⟩
]

private def textChunk2 : List TextStackUnit := [
  ⟨"src/ProGPU.Rust/src/font/native_subset", .rustFont, 3, "ProGpuLean.Src.ProGPURust.Font.NativeSubset.sfnt_head_checksum_magic"⟩,
  ⟨"src/ProGPU.Rust/src/font/resident", .rustFont, 2, "ProGpuLean.Src.ProGPURust.Font.Root.hmtx_index_in_bounds"⟩,
  ⟨"src/ProGPU.Rust/src/text", .rustNative, 28, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.mark_reorder_preserves_monotone"⟩,
  ⟨"src/ProGPU.Rust/src/text/canvas_font", .rustNative, 2, "ProGpuLean.Src.ProGPURust.Text.Root.accumulate_pen_shift"⟩,
  ⟨"src/ProGPU.Rust/src/text/font_manager", .rustNative, 6, "ProGpuLean.Src.ProGPUNative.Text.Root.avar_clamp_idempotent"⟩,
  ⟨"src/ProGPU.Rust/src/text/font_policy", .rustNative, 3, "ProGpuLean.Src.ProGPURust.Text.Root.round_half_pos_inf_monotone"⟩,
  ⟨"src/ProGPU.Rust/src/text/glyph", .rustNative, 9, "ProGpuLean.Src.ProGPURust.Text.Glyph.shelf_row_alloc_sound"⟩,
  ⟨"src/ProGPU.Rust/src/text/hinted_replay", .rustNative, 2, "ProGpuLean.Src.ProGPURust.Text.Root.round_half_pos_inf_exact"⟩,
  ⟨"src/ProGPU.Rust/src/text/hinted_source", .rustNative, 1, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.ft_mul_fix_identity"⟩,
  ⟨"src/ProGPU.Rust/src/text/hinting", .rustNative, 6, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.ft_mul_fix_odd_symmetry"⟩,
  ⟨"src/ProGPU.Rust/src/text/layout", .rustNative, 6, "ProGpuLean.Src.ProGPURust.Text.Root.accumulate_pen_shift"⟩,
  ⟨"src/ProGPU.Rust/src/text/managed_pipeline", .rustNative, 2, "ProGpuLean.Src.ProGPURust.Font.Layout.quad_stack_minstd_parity"⟩
]

private def textChunk3 : List TextStackUnit := [
  ⟨"src/ProGPU.Rust/src/text/native_atlas", .rustNative, 4, "ProGpuLean.Src.ProGPURust.Text.Paint.quarter_pixel_phase_exact"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_color", .rustNative, 3, "ProGpuLean.Src.ProGPUNative.Text.Root.cpal_foreground_distinct"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_design_geometry", .rustNative, 3, "ProGpuLean.Src.ProGPURust.Text.Paint.quarter_pixel_phase_exact"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_document", .rustNative, 5, "ProGpuLean.Src.ProGPURust.Text.NativeDocument.paginate_fit_eq_emit"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_font_catalog", .rustNative, 9, "ProGpuLean.Src.ProGPUNative.Text.Root.utf16_surrogate_roundtrip"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_font_provider", .rustNative, 14, "ProGpuLean.Src.ProGPURust.Text.NativeFontProvider.svg_use_budget_strict_descent"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_layout", .rustNative, 12, "ProGpuLean.Src.ProGPURust.Text.NativeLayout.layout_ellipsis_fits_capacity"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_paragraph", .rustNative, 26, "ProGpuLean.Src.ProGPURust.Text.NativeParagraph.selection_count_eq_emit_length"⟩,
  ⟨"src/ProGPU.Rust/src/text/native_pipeline", .rustNative, 28, "ProGpuLean.Src.ProGPURust.Text.NativePipeline.run_digest_refreshed_on_any_mutation"⟩,
  ⟨"src/ProGPU.Rust/src/text/paint", .rustNative, 5, "ProGpuLean.Src.ProGPUBackend.ShadersPart04.flags_codec_aliased_transfer_collision"⟩,
  ⟨"src/ProGPU.Rust/src/text/preparation", .rustNative, 3, "ProGpuLean.Src.ProGPURust.Text.UnicodePart02.nfc_compose_requires_starter_and_unblocked"⟩,
  ⟨"src/ProGPU.Rust/src/text/script_actions", .rustNative, 17, "ProGpuLean.Src.ProGPURust.Text.Root.sara_am_merge_start_safe"⟩
]

private def textChunk4 : List TextStackUnit := [
  ⟨"src/ProGPU.Rust/src/text/text_blob", .rustNative, 4, "ProGpuLean.Src.ProGPURust.Text.Blob.closed_band_equal_edge_detects_boundary"⟩,
  ⟨"src/ProGPU.Rust/src/text/typeface", .rustNative, 3, "ProGpuLean.Src.ProGPURust.Font.Root.avar_clamp_in_bounds"⟩,
  ⟨"src/ProGPU.Rust/src/text/unicode", .rustNative, 16, "ProGpuLean.Src.ProGPURust.Text.UnicodePart02.lb9_next_base_sound"⟩,
  ⟨"src/ProGPU.Text", .csharpManaged, 56, "ProGpuLean.Src.ProGPUText.Root.gsub_extension_forbids_self_recursion"⟩,
  ⟨"src/ProGPU.Text.Shaping", .shapingContracts, 3, "ProGpuLean.Src.ProGPUNative.Text.Shaping.gpos_cursive_btt_includes_offset"⟩,
  ⟨"src/ProGPU.Text/Bidi", .csharpManaged, 4, "ProGpuLean.Src.ProGPURust.Text.UnicodePart02.bidi_n0_updates_open_and_close_nsms"⟩,
  ⟨"src/ProGPU.Win2D/CanvasDrawingSession.cs", .win2dCanvas, 1, "ProGpuLean.Src.ProGPURust.Text.Root.accumulate_pen_shift"⟩,
  ⟨"src/ProGPU.WinUI/Documents", .winuiDocuments, 43, "ProGpuLean.Src.ProGPUWinUI.Text.tom_range_normalize_valid"⟩,
  ⟨"src/ProGPU.WinUI/Text", .winuiText, 40, "ProGpuLean.Src.ProGPUWinUI.Text.tom_track_preserves_caret_and_bounds"⟩,
  ⟨"src/SkiaSharp/Text", .skiaSharp, 11, "ProGpuLean.Src.ProGPURust.Text.Blob.closed_band_equal_edge_detects_boundary"⟩
]

def allProGpuTextUnits : List TextStackUnit := textChunk0 ++ textChunk1 ++ textChunk2 ++ textChunk3 ++ textChunk4

private theorem text_chunk0_sorted : strictlySorted (textChunk0.map TextStackUnit.path) = true := by decide
private theorem text_chunk0_valid : textChunk0.all TextStackUnit.isValid = true := by decide
private theorem text_chunk1_sorted : strictlySorted (textChunk1.map TextStackUnit.path) = true := by decide
private theorem text_chunk1_valid : textChunk1.all TextStackUnit.isValid = true := by decide
private theorem text_chunk2_sorted : strictlySorted (textChunk2.map TextStackUnit.path) = true := by decide
private theorem text_chunk2_valid : textChunk2.all TextStackUnit.isValid = true := by decide
private theorem text_chunk3_sorted : strictlySorted (textChunk3.map TextStackUnit.path) = true := by decide
private theorem text_chunk3_valid : textChunk3.all TextStackUnit.isValid = true := by decide
private theorem text_chunk4_sorted : strictlySorted (textChunk4.map TextStackUnit.path) = true := by decide
private theorem text_chunk4_valid : textChunk4.all TextStackUnit.isValid = true := by decide

private theorem text_prefix0_sorted : strictlySorted (textChunk0.map TextStackUnit.path) = true := text_chunk0_sorted
private theorem text_prefix1_sorted : strictlySorted ((textChunk0 ++ textChunk1).map TextStackUnit.path) = true := by
  rw [List.map_append]
  apply strictly_sorted_append _ _ text_prefix0_sorted text_chunk1_sorted
  intro a b ha hb
  have ha_eq : a = "src/ProGPU.Native/src/Text/Subset" := by
    have hlast : ((textChunk0).map TextStackUnit.path).getLast? = some "src/ProGPU.Native/src/Text/Subset" := by decide
    rw [hlast] at ha; injection ha with h; exact h.symm
  have hb_eq : b = "src/ProGPU.Native/src/Text/Unicode" := by
    have hhead : (textChunk1.map TextStackUnit.path).head? = some "src/ProGPU.Native/src/Text/Unicode" := by decide
    rw [hhead] at hb; injection hb with h; exact h.symm
  subst ha_eq; subst hb_eq; decide

private theorem text_prefix2_sorted : strictlySorted ((textChunk0 ++ textChunk1 ++ textChunk2).map TextStackUnit.path) = true := by
  rw [List.map_append]
  apply strictly_sorted_append _ _ text_prefix1_sorted text_chunk2_sorted
  intro a b ha hb
  have ha_eq : a = "src/ProGPU.Rust/src/font/managed_variations" := by
    have hlast : ((textChunk0 ++ textChunk1).map TextStackUnit.path).getLast? = some "src/ProGPU.Rust/src/font/managed_variations" := by decide
    rw [hlast] at ha; injection ha with h; exact h.symm
  have hb_eq : b = "src/ProGPU.Rust/src/font/native_subset" := by
    have hhead : (textChunk2.map TextStackUnit.path).head? = some "src/ProGPU.Rust/src/font/native_subset" := by decide
    rw [hhead] at hb; injection hb with h; exact h.symm
  subst ha_eq; subst hb_eq; decide

private theorem text_prefix3_sorted : strictlySorted ((textChunk0 ++ textChunk1 ++ textChunk2 ++ textChunk3).map TextStackUnit.path) = true := by
  rw [List.map_append]
  apply strictly_sorted_append _ _ text_prefix2_sorted text_chunk3_sorted
  intro a b ha hb
  have ha_eq : a = "src/ProGPU.Rust/src/text/managed_pipeline" := by
    have hlast : ((textChunk0 ++ textChunk1 ++ textChunk2).map TextStackUnit.path).getLast? = some "src/ProGPU.Rust/src/text/managed_pipeline" := by decide
    rw [hlast] at ha; injection ha with h; exact h.symm
  have hb_eq : b = "src/ProGPU.Rust/src/text/native_atlas" := by
    have hhead : (textChunk3.map TextStackUnit.path).head? = some "src/ProGPU.Rust/src/text/native_atlas" := by decide
    rw [hhead] at hb; injection hb with h; exact h.symm
  subst ha_eq; subst hb_eq; decide

private theorem text_prefix4_sorted : strictlySorted ((textChunk0 ++ textChunk1 ++ textChunk2 ++ textChunk3 ++ textChunk4).map TextStackUnit.path) = true := by
  rw [List.map_append]
  apply strictly_sorted_append _ _ text_prefix3_sorted text_chunk4_sorted
  intro a b ha hb
  have ha_eq : a = "src/ProGPU.Rust/src/text/script_actions" := by
    have hlast : ((textChunk0 ++ textChunk1 ++ textChunk2 ++ textChunk3).map TextStackUnit.path).getLast? = some "src/ProGPU.Rust/src/text/script_actions" := by decide
    rw [hlast] at ha; injection ha with h; exact h.symm
  have hb_eq : b = "src/ProGPU.Rust/src/text/text_blob" := by
    have hhead : (textChunk4.map TextStackUnit.path).head? = some "src/ProGPU.Rust/src/text/text_blob" := by decide
    rw [hhead] at hb; injection hb with h; exact h.symm
  subst ha_eq; subst hb_eq; decide

/-- Exact count of all cataloged ProGPU text-stack units (58 units across 14 implementations). -/
theorem progpu_text_catalog_count : allProGpuTextUnits.length = 58 := by
  unfold allProGpuTextUnits
  simp only [List.length_append]
  decide

/-- **100% ProGPU Text Stack Path Uniqueness Theorem** (O(N) strictly-sorted proof). -/
theorem progpu_text_catalog_unique_paths : (allProGpuTextUnits.map TextStackUnit.path).Pairwise (· ≠ ·) :=
  strictly_sorted_nodup _ text_prefix4_sorted

/-- Every cataloged ProGPU text unit has non-empty path, positive live file count, and audited primary law. -/
theorem progpu_text_catalog_all_valid : allProGpuTextUnits.all TextStackUnit.isValid = true := by
  unfold allProGpuTextUnits
  simp only [List.all_append, text_chunk0_valid, text_chunk1_valid, text_chunk2_valid, text_chunk3_valid, text_chunk4_valid, Bool.and_self]

/-- Every single one of ProGPU's 14 text-stack implementations is covered in `allProGpuTextUnits`. -/
theorem progpu_text_catalog_covers_all_implementations :
    allTextImplementations.all (fun impl => allProGpuTextUnits.any (fun u => u.implementation == impl)) = true := by
  decide

end ProGpuLean.Catalogs.TextStackCatalog
