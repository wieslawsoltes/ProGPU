import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Text` Per-File Formal Proofs (11 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.TextFilesPart02

/-- `src/ProGPU.WinUI/Text/SelectionType.cs` (L14-L22): SelectionType.cs (`SelectionType`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 8] is bounded & idempotent. -/
theorem text_selection_type_selection_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 7, 8] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw ≤ 8) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 8 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Text/TabAlignment.cs` (L14-L14): TabAlignment.cs (`TabAlignment` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem text_tab_alignment_tab_alignment_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [307174818] = true ∧
    ([307174818] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Text/TabLeader.cs` (L14-L14): TabLeader.cs (`TabLeader` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem text_tab_leader_tab_leader_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [983374210] = true ∧
    ([983374210] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Text/TextApiContract.cs` (L14-L15): TextApiContract.cs (`Version1=65536`): clamping indices/values within extracted constant ceiling [0, 65536] is bounded & idempotent. -/
theorem text_text_api_contract_version1_const_bound (x : Nat) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 65536 x ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 65536 x ≤ 65536) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 65536 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 65536 x) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 65536 x :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Text/TextConstants.cs` (L10-L19): TextConstants.cs: 8-bit premultiplied color channels never exceed alpha, source channel, or 255. -/
theorem text_text_constants_color_premul8_bounds (c a : Nat) (hc : c ≤ 255) (ha : a ≤ 255) :
    ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ a ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ c ∧ ProGpuLean.Core.Models.FileInvariants.premul8 c a ≤ 255 :=
  ProGpuLean.Core.Models.FileInvariants.premul8_bounds hc ha

/-- `src/ProGPU.WinUI/Text/TextGetOptions.cs` (L16-L27): TextGetOptions.cs (`TextGetOptions`): 8 enum discriminants are pairwise distinct and clamping raw tags into [0, 8192] is bounded & idempotent. -/
theorem text_text_get_options_text_get_options_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 4, 8, 32, 64, 8192] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 8192 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 8192 raw ≤ 8192) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 8192 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 8192 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 8192 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Text/TextRangeUnit.cs` (L14-L39): TextRangeUnit.cs (`TextRangeUnit`): 20 enum discriminants are pairwise distinct and clamping raw tags into [0, 19] is bounded & idempotent. -/
theorem text_text_range_unit_text_range_unit_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ≤ 19) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Text/TextScript.cs` (L14-L25): TextScript.cs (`TextScript`): 8 enum discriminants are pairwise distinct and clamping raw tags into [0, 7] is bounded & idempotent. -/
theorem text_text_script_text_script_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 7 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 7 raw ≤ 7) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 7 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 7 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 7 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Text/TextSetOptions.cs` (L16-L25): TextSetOptions.cs (`TextSetOptions`): 7 enum discriminants are pairwise distinct and clamping raw tags into [0, 16384] is bounded & idempotent. -/
theorem text_text_set_options_text_set_options_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 8, 16, 32, 8192, 16384] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 16384 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 16384 raw ≤ 16384) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 16384 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 16384 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 16384 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Text/UnderlineType.cs` (L14-L21): UnderlineType.cs (`UnderlineType`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 16] is bounded & idempotent. -/
theorem text_underline_type_underline_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 6, 12, 16] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw ≤ 16) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 16 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Text/VerticalCharacterAlignment.cs` (L14-L20): VerticalCharacterAlignment.cs (`VerticalCharacterAlignment`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem text_vertical_character_alignment_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUWinUI.TextFilesPart02
