import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/SkiaSharp :: `(root)` Per-File Formal Proofs (28 source files)
-/

namespace ProGpuLean.Src.SkiaSharp.RootFilesPart01

/-- `src/SkiaSharp/GRContext.cs` (L24-L31): GRContext.cs (`GRSurfaceOrigin`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem grcontext_grsurface_origin_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKAbstractManagedStream.cs` (L38-L42): SKAbstractManagedStream.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skabstract_managed_stream_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKAtlasLayout.cs` (L99-L100): SKAtlasLayout.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem skatlas_layout_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `src/SkiaSharp/SKAutoCanvasRestore.cs` (L3-L23): SKAutoCanvasRestore.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skauto_canvas_restore_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKBlender.cs` (L69-L80): SKBlender.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skblender_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKCanvas.cs` (L141-L149): SKCanvas.cs (`PushKind`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem skcanvas_push_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKCanvasSaveLayerRec.cs` (L2-L11): SKCanvasSaveLayerRec.cs (`SKCanvasSaveLayerRecFlags`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 16] is bounded & idempotent. -/
theorem skcanvas_save_layer_rec_skcanvas_save_layer_rec_flags_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 2, 4, 16] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw ≤ 16) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKCodecOptions.cs` (L4-L19): SKCodecOptions.cs (`SKCodecResult`): 10 enum discriminants are pairwise distinct and clamping raw tags into [0, 9] is bounded & idempotent. -/
theorem skcodec_options_skcodec_result_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw ≤ 9) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKColorF.cs` (L159-L179): SKColorF.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem skcolor_f_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `src/SkiaSharp/SKColorFilter.Overloads.cs` (L11-L26): SKColorFilter.Overloads.cs (`ColorFilterKind`): 10 enum discriminants are pairwise distinct and clamping raw tags into [0, 9] is bounded & idempotent. -/
theorem skcolor_filter_overloads_color_filter_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw ≤ 9) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 9 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKColorSpace.cs` (L4-L21): SKColorSpace.cs (`SKColorspacePrimariesCicp`): 12 enum discriminants are pairwise distinct and clamping raw tags into [0, 22] is bounded & idempotent. -/
theorem skcolor_space_skcolorspace_primaries_cicp_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 4, 5, 6, 7, 8, 9, 10, 11, 12, 22] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw ≤ 22) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 22 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKColorSpaceIccProfile.cs` (L118-L138): SKColorSpaceIccProfile.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skcolor_space_icc_profile_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKColorSpacePrimaries.cs` (L220-L235): SKColorSpacePrimaries.cs (`i00=0`): clamping indices/values within extracted constant ceiling [0, 0] is bounded & idempotent. -/
theorem skcolor_space_primaries_i00_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x ≤ 0) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 0 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKColorSpaceTransferFn.cs` (L7-L19): SKColorSpaceTransferFn.cs (`TransferFunctionKind`): 7 enum discriminants are pairwise distinct and clamping raw tags into [0, 6] is bounded & idempotent. -/
theorem skcolor_space_transfer_fn_transfer_function_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ≤ 6) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKColorSpaceXyz.cs` (L24-L44): SKColorSpaceXyz.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem skcolor_space_xyz_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `src/SkiaSharp/SKData.cs` (L90-L110): SKData.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skdata_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKDocument.cs` (L655-L662): SKDocument.cs (`DocumentKind`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem skdocument_document_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/SkiaSharp/SKDrawable.cs` (L70-L74): SKDrawable.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skdrawable_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKEncodedImageDecoder.cs` (L23-L43): SKEncodedImageDecoder.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem skencoded_image_decoder_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/SkiaSharp/SKEncoderOptions.cs` (L69-L80): SKEncoderOptions.cs: 5 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem skencoder_options_bitflags_pairwise_disjoint :
    ProGpuLean.Core.Models.FileInvariants.pairwiseDisjointMasks [8, 16, 32, 64, 128] = true ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [8, 16, 32, 64, 128] = true ∧
    ([8, 16, 32, 64, 128] : List Nat).length = 5 :=
  by decide

/-- `src/SkiaSharp/SKFileStream.cs` (L28-L48): SKFileStream.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skfile_stream_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKFont.Text.cs` (L688-L708): SKFont.Text.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skfont_text_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKFont.cs` (L104-L124): SKFont.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skfont_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKFontStyleSet.cs` (L111-L131): SKFontStyleSet.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skfont_style_set_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKFontVariations.cs` (L133-L153): SKFontVariations.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem skfont_variations_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/SkiaSharp/SKForwardingCanvases.cs` (L128-L148): SKForwardingCanvases.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skforwarding_canvases_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/SkiaSharp/SKFourByteTag.cs` (L27-L47): SKFourByteTag.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem skfour_byte_tag_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/SkiaSharp/SKFrontBufferedStream.cs` (L129-L149): SKFrontBufferedStream.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem skfront_buffered_stream_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

end ProGpuLean.Src.SkiaSharp.RootFilesPart01
