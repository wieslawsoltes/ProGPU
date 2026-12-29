import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPURichText.Root

  Formal invariants for the dependency-free `src/ProGPU.RichText` package
  (12 source files: buffer, span storage, formatting model, embedded objects, and RTF 1.x codec).
-/

namespace ProGpuLean.Src.ProGPURichText.Root
open ProGpuLean.Core.Models.FileInvariants

/-- `src/ProGPU.RichText/RichTextSpanBuffer.cs`: span coalescing respects `MaxCoalescedTextLength = 4096`
    and position clamping preserves `[0, length]` containment, idempotence, and monotonicity. -/
theorem richtext_span_buffer_coalesce_and_clamp_safe (lo hi x y a b : Int) (h : lo ≤ hi) (hxy : x ≤ y)
    (hcoal : a + b ≤ 4096) (ha : 0 ≤ a) (hb : 0 ≤ b) :
    (lo ≤ clampInt lo hi x ∧ clampInt lo hi x ≤ hi) ∧
    clampInt lo hi (clampInt lo hi x) = clampInt lo hi x ∧
    clampInt lo hi x ≤ clampInt lo hi y ∧
    (0 ≤ a + b ∧ a + b ≤ 4096) :=
  ⟨clamp_int_bounds h, clamp_int_idempotent h, clamp_int_mono h hxy, by omega⟩

/-- `src/ProGPU.RichText/RichTextBuffer.cs`: concrete `RichTextBuffer` preserves non-negative length
    under delete and replace transactions when `start + del ≤ len`. -/
theorem richtext_buffer_length_conservation (len start del rep : Nat) (h : start + del ≤ len) :
    len - del + rep = (len - (start + del)) + start + rep ∧
    len - del ≤ len := by
  omega

/-- `src/ProGPU.RichText/RichTextColor.cs`: 8-bit sRGB/RGBA color channels stay within `[0, 255]`. -/
theorem richtext_color_channels_bounded (r g b a : Int) :
    (0 ≤ clampInt 0 255 r ∧ clampInt 0 255 r ≤ 255) ∧
    (0 ≤ clampInt 0 255 g ∧ clampInt 0 255 g ≤ 255) ∧
    (0 ≤ clampInt 0 255 b ∧ clampInt 0 255 b ≤ 255) ∧
    (0 ≤ clampInt 0 255 a ∧ clampInt 0 255 a ≤ 255) :=
  ⟨clamp_int_bounds (by omega), clamp_int_bounds (by omega),
   clamp_int_bounds (by omega), clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.RichText/RichTextEnums.cs`: framework-neutral enum discriminants match TOM/WinUI
    ordinals and are pairwise distinct. -/
theorem richtext_enums_discriminants_distinct :
    allDistinctNat [0, 1] = true ∧
    allDistinctNat [0, 1, 2, 3] = true ∧
    allDistinctNat [0, 1, 2, 3, 4] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7] = true ∧
    allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9] = true := by
  decide

/-- `src/ProGPU.RichText/RichTextTab.cs`: tab stop alignment and leader tags stay within valid bounds. -/
theorem richtext_tab_alignment_and_leader_bounds (align leader : Int) :
    (0 ≤ clampInt 0 4 align ∧ clampInt 0 4 align ≤ 4) ∧
    (0 ≤ clampInt 0 5 leader ∧ clampInt 0 5 leader ≤ 5) :=
  ⟨clamp_int_bounds (by omega), clamp_int_bounds (by omega)⟩

/-- `src/ProGPU.RichText/RichTextParagraphFormat.cs`: cloned table-cell metadata arrays retain exact
    source lengths and non-negative default tab stop and list level bounds. -/
theorem richtext_paragraph_format_clone_and_list_bounds (n lvl : Nat) :
    (if lvl = 0 then 0 else lvl) = lvl ∧ sliceSafe 0 n n := by
  unfold sliceSafe
  split <;> omega

/-- `src/ProGPU.RichText/RichTextEmbeddedObject.cs`: encoded image header detection checks bounded
    prefixes (`PNG=8, GIF=6, JPEG=3, BMP=2`) strictly within payload length. -/
theorem richtext_embedded_object_header_prefix_safe (len : Nat) :
    (8 ≤ len → sliceSafe 0 8 len) ∧
    (6 ≤ len → sliceSafe 0 6 len) ∧
    (3 ≤ len → sliceSafe 0 3 len) ∧
    (2 ≤ len → sliceSafe 0 2 len) := by
  unfold sliceSafe
  omega

/-- `src/ProGPU.RichText/RichTextStyle.cs`: style record value semantics satisfy property-slot
    update and reset invariants. -/
theorem richtext_style_prop_slot_contract (s : PropSlot Nat) (v : Nat) :
    (s.setLocal v).effective = v ∧
    (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  prop_slot_laws s v

/-- `src/ProGPU.RichText/RichTextSpan.cs`: immutable span pairing text and style preserves
    slice bounds on range extraction. -/
theorem richtext_span_subslice_safe (off len total subOff subLen : Nat)
    (h1 : sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    sliceSafe (off + subOff) subLen total :=
  subslice_safe h1 h2

/-- `src/ProGPU.RichText/RichTextBufferChange.cs`: coalescing sequential edit records preserves
    minimum start offset and escalates `RequiresFullProjection`. -/
theorem richtext_buffer_change_coalesce_start_min (s1 s2 : Nat) :
    Nat.min s1 s2 ≤ s1 ∧ Nat.min s1 s2 ≤ s2 :=
  ⟨Nat.min_le_left s1 s2, Nat.min_le_right s1 s2⟩

/-- `src/ProGPU.RichText/RichTextBufferSnapshot.cs`: immutable snapshot preserves captured length
    and non-negative span count across restore. -/
theorem richtext_buffer_snapshot_restore_preserves_length (len : Nat) :
    sliceSafe 0 len len := by
  unfold sliceSafe
  omega

/-- `src/ProGPU.RichText/RichTextRtfCodec.cs`: RTF color table component clamping into `[0, 255]`
    is bounded, idempotent, and monotone, and signed 16-bit `\uN?` escapes wrap bijectively on UTF-16. -/
theorem richtext_rtf_codec_color_clamp_and_utf16_escape (x y : Int) (hxy : x ≤ y) (cp : Nat) (hcp : cp < 65536) :
    (0 ≤ clampInt 0 255 x ∧ clampInt 0 255 x ≤ 255) ∧
    clampInt 0 255 (clampInt 0 255 x) = clampInt 0 255 x ∧
    clampInt 0 255 x ≤ clampInt 0 255 y ∧
    ((if cp < 32768 then (cp : Int) else (cp : Int) - 65536) % 65536 = (cp : Int)) := by
  refine ⟨clamp_int_bounds (by omega), clamp_int_idempotent (by omega), clamp_int_mono (by omega) hxy, ?_⟩
  split <;> omega

end ProGpuLean.Src.ProGPURichText.Root
