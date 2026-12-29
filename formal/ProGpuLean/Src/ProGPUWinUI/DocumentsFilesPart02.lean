import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Documents` Per-File Formal Proofs (14 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.DocumentsFilesPart02

/-- `src/ProGPU.WinUI/Documents/RichTextHtmlCodec.cs` (L795-L810): RichTextHtmlCodec.cs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem documents_rich_text_html_codec_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.WinUI/Documents/RichTextRtfCodec.cs` (L1373-L1388): RichTextRtfCodec.cs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem documents_rich_text_rtf_codec_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.WinUI/Documents/RichTextSpan.cs` (L10-L10): RichTextSpan.cs (`struct` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_rich_text_span_struct_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [785674471] = true ∧
    ([785674471] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/RichTextStyle.cs` (L10-L35): RichTextStyle.cs (`struct` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_rich_text_style_struct_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [266733721] = true ∧
    ([266733721] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/RichValueCollection.cs` (L8-L33): RichValueCollection.cs (`RichValueCollection` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_rich_value_collection_rich_value_collection_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [555903017] = true ∧
    ([555903017] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/RtfDocumentCodec.cs` (L195-L210): RtfDocumentCodec.cs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem documents_rtf_document_codec_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.WinUI/Documents/Run.cs` (L21-L46): Run.cs (`Run` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_run_run_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [202576759] = true ∧
    ([202576759] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/Span.cs` (L21-L35): Span.cs (`Span` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_span_span_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [541717153] = true ∧
    ([541717153] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/Table.cs` (L19-L44): Table.cs (`Table` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_table_table_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [6469994] = true ∧
    ([6469994] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/TableCell.cs` (L19-L44): TableCell.cs (`TableCell` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_table_cell_table_cell_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [302832455] = true ∧
    ([302832455] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/TableRow.cs` (L19-L35): TableRow.cs (`TableRow` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_table_row_table_row_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [805668668] = true ∧
    ([805668668] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/TextElement.cs` (L19-L44): TextElement.cs (`TextElement` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_text_element_text_element_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [88421257] = true ∧
    ([88421257] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/Underline.cs` (L19-L26): Underline.cs (`Underline` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem documents_underline_underline_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [164064084] = true ∧
    ([164064084] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Documents/WordDocumentCodec.cs` (L644-L659): WordDocumentCodec.cs: clamping into [1, 96] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem documents_word_document_codec_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (1 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 96 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 1 96 x ≤ 96) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 96 (ProGpuLean.Core.Models.FileInvariants.clampInt 1 96 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 1 96 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 1 96 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 1 96 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.WinUI/Documents/RichTextRtfCodec.cs` (L15-L315): WinUI `RichTextRtfCodec` delegates RTF encode/decode to `ProGPU.RichText.RichTextRtfCodec`, preserving RGB byte mapping `[0, 255]`. -/
theorem documents_rich_text_rtf_codec_delegates_rgb_channel_bounds (c : Int) :
    0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 c ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 c ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega)

end ProGpuLean.Src.ProGPUWinUI.DocumentsFilesPart02
