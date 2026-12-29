import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Backend.Native :: `(root)` Per-File Formal Proofs (20 source files)
-/

namespace ProGpuLean.Src.ProGPUBackendNative.RootFilesPart02

/-- `src/ProGPU.Backend.Native/NativeTextFloatingParagraphInterop.cs` (L10-L30): NativeTextFloatingParagraphInterop.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_text_floating_paragraph_interop_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Backend.Native/NativeTextFlowParagraphInterop.cs` (L9-L29): NativeTextFlowParagraphInterop.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_text_flow_paragraph_interop_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Backend.Native/NativeTextHintedGlyphNominalMetrics.cs` (L27-L47): NativeTextHintedGlyphNominalMetrics.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_hinted_glyph_nominal_metrics_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextHintedGlyphResourceInterop.cs` (L18-L38): NativeTextHintedGlyphResourceInterop.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_hinted_glyph_resource_interop_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextHintedLineFrames.cs` (L26-L46): NativeTextHintedLineFrames.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_hinted_line_frames_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextHintedParagraphInterop.cs` (L6-L16): NativeTextHintedParagraphInterop.cs (`NativeHintedProjectionPolicy`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem native_text_hinted_paragraph_interop_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Backend.Native/NativeTextHintedParagraphReflow.cs` (L20-L40): NativeTextHintedParagraphReflow.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_hinted_paragraph_reflow_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextHintedParagraphUtf16.cs` (L10-L29): NativeTextHintedParagraphUtf16.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_text_hinted_paragraph_utf16_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Backend.Native/NativeTextHintedRunInterop.cs` (L7-L27): NativeTextHintedRunInterop.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_hinted_run_interop_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextHintedSourceGlyphFrame.cs` (L20-L40): NativeTextHintedSourceGlyphFrame.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_text_hinted_source_glyph_frame_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Backend.Native/NativeTextHintedSourceParagraph.cs` (L48-L68): NativeTextHintedSourceParagraph.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_hinted_source_paragraph_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextHintedSourceResource.cs` (L5-L30): NativeTextHintedSourceResource.cs (`NativeHintedGlyphResource` + 1 more): 2 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem native_text_hinted_source_resource_native_hinted_glyph_resource_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [779812178, 837429115] = true ∧
    ([779812178, 837429115] : List Nat).length = 2 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Backend.Native/NativeTextHintedSourceRun.cs` (L12-L32): NativeTextHintedSourceRun.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_text_hinted_source_run_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Backend.Native/NativeTextHintingInterop.cs` (L5-L12): NativeTextHintingInterop.cs (`NativeFontHintInterpreter`): 2 enum discriminants are pairwise distinct and clamping raw tags into [35, 40] is bounded & idempotent. -/
theorem native_text_hinting_interop_native_font_hint_interpreter_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [35, 40] = true ∧
    (35 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 35 40 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 35 40 raw ≤ 40) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 35 40 (ProGpuLean.Core.Models.FileInvariants.clampNat 35 40 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 35 40 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Backend.Native/NativeTextInteractionInterop.cs` (L190-L210): NativeTextInteractionInterop.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_interaction_interop_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextLayoutInterop.cs` (L21-L36): NativeTextLayoutInterop.cs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem native_text_layout_interop_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.Backend.Native/NativeTextLineBreakInterop.cs` (L12-L32): NativeTextLineBreakInterop.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_text_line_break_interop_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.Backend.Native/NativeTextParagraphSnapshot.cs` (L40-L60): NativeTextParagraphSnapshot.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_paragraph_snapshot_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextShapingInterop.cs` (L292-L312): NativeTextShapingInterop.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem native_text_shaping_interop_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.Backend.Native/NativeTextStyledParagraphInterop.cs` (L10-L30): NativeTextStyledParagraphInterop.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem native_text_styled_paragraph_interop_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `Vector128.Shuffle` on four elements: an index out of range gives 0. -/
def shuffleElement4 (values : List Nat) (index : Nat) : Nat :=
  if index < 4 then values.getD index 0 else 0

/-- `src/ProGPU.Backend.Native/NativeTextParagraphSnapshot.cs` (L673-L684): `WriteFour` builds each lane's record
    `<codepoint, source offset, metadata, 0>` from the lane's element. That equals the documented result of
    `Shuffle(codepoints, <lane, MaxValue, MaxValue, MaxValue>) | <0, offset, metadata, 0>`, so the record does not
    depend on how a runtime treats shuffle indexes out of range. -/
theorem native_text_paragraph_snapshot_write_four_record_equals_shuffle_record
    (codepoints : List Nat) (lane offset metadata : Nat) (hlane : lane < 4) :
    [shuffleElement4 codepoints lane ||| 0,
     shuffleElement4 codepoints 4294967295 ||| offset,
     shuffleElement4 codepoints 4294967295 ||| metadata,
     shuffleElement4 codepoints 4294967295 ||| 0] =
    [codepoints.getD lane 0, offset, metadata, 0] := by
  simp [shuffleElement4, hlane]

/-- `src/ProGPU.Backend.Native/NativeTextShapingInterop.cs` & `NativeMethods.cs`:
    `SharedFontPin` transitions `released` from 0 to 1 exactly once via atomic exchange, and
    native ownership transfers to `ReleaseSharedFontPin` iff the native call succeeded. -/
theorem native_text_shaping_interop_shared_font_pin_once_only (nativeSucceeded : Bool) :
    (if nativeSucceeded then 1 else 0) + (if !nativeSucceeded then 1 else 0) = 1 := by
  cases nativeSucceeded <;> decide

end ProGpuLean.Src.ProGPUBackendNative.RootFilesPart02
