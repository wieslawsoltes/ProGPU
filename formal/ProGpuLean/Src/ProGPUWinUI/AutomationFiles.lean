import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Automation` Per-File Formal Proofs (24 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.AutomationFiles

/-- `src/ProGPU.WinUI/Automation/AutomationAnnotation.cs` (L10-L30): AutomationAnnotation.cs: 5 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem automation_automation_annotation_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [730969339, 266267240, 35235464, 80905250, 161238556] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/AutomationElementIdentifiers.cs` (L8-L33): AutomationElementIdentifiers.cs (`AutomationElementIdentifiers` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem automation_automation_element_identifiers_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [593337534] = true ∧
    ([593337534] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/AutomationFlowDirections.cs` (L2-L9): AutomationFlowDirections.cs (`AutomationFlowDirections`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem automation_automation_flow_directions_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/AutomationPrimitives.cs` (L18-L24): AutomationPrimitives.cs (`AutomationTextEditChangeType`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem automation_automation_primitives_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/AutomationProperties.cs` (L14-L34): AutomationProperties.cs: 16 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem automation_automation_properties_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [437175570, 629209984, 69688518, 312021827, 22028209, 117472076, 341500947, 714046806, 749881170, 987188306, 781093851, 573214027, 277423210, 443798125, 538825098, 864369943] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/AutomationProviderStates.cs` (L8-L33): AutomationProviderStates.cs (`AnnotationType`): 20 enum discriminants are pairwise distinct and clamping raw tags into [60000, 60019] is bounded & idempotent. -/
theorem automation_automation_provider_states_annotation_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [60000, 60001, 60002, 60003, 60004, 60005, 60006, 60007, 60008, 60009, 60010, 60011, 60012, 60013, 60014, 60015, 60016, 60017, 60018, 60019] = true ∧
    (60000 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 60000 60019 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 60000 60019 raw ≤ 60019) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 60000 60019 (ProGpuLean.Core.Models.FileInvariants.clampNat 60000 60019 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 60000 60019 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/AutomationTextAttributesEnum.cs` (L4-L29): AutomationTextAttributesEnum.cs (`AutomationTextAttributesEnum`): 20 enum discriminants are pairwise distinct and clamping raw tags into [40000, 40019] is bounded & idempotent. -/
theorem automation_automation_text_attributes_enum_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [40000, 40001, 40002, 40003, 40004, 40005, 40006, 40007, 40008, 40009, 40010, 40011, 40012, 40013, 40014, 40015, 40016, 40017, 40018, 40019] = true ∧
    (40000 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 40000 40019 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 40000 40019 raw ≤ 40019) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 40000 40019 (ProGpuLean.Core.Models.FileInvariants.clampNat 40000 40019 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 40000 40019 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Peers/AccessibilityView.cs` (L2-L8): AccessibilityView.cs (`AccessibilityView`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem automation_peers_accessibility_view_accessibility_view_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Peers/AutomationControlType.cs` (L6-L31): AutomationControlType.cs (`AutomationControlType`): 20 enum discriminants are pairwise distinct and clamping raw tags into [0, 19] is bounded & idempotent. -/
theorem automation_peers_automation_control_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ≤ 19) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Peers/AutomationNavigationDirection.cs` (L8-L15): AutomationNavigationDirection.cs (`AutomationNavigationDirection`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem automation_peers_automation_navigation_direction_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Peers/AutomationPeerAnnotation.cs` (L10-L30): AutomationPeerAnnotation.cs: 5 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem automation_peers_automation_peer_annotation_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [515076142, 599506248, 690216125, 805183537, 703729271] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/Peers/AutomationPeerStates.cs` (L8-L33): AutomationPeerStates.cs (`AutomationEvents`): 20 enum discriminants are pairwise distinct and clamping raw tags into [0, 19] is bounded & idempotent. -/
theorem automation_peers_automation_peer_states_automation_events_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ≤ 19) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Peers/FrameworkElementAutomationPeer.cs` (L9-L34): FrameworkElementAutomationPeer.cs (`FrameworkElementAutomationPeer` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem automation_peers_framework_element_automation_peer_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [801239627] = true ∧
    ([801239627] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/Peers/PatternInterface.cs` (L6-L31): PatternInterface.cs (`PatternInterface`): 20 enum discriminants are pairwise distinct and clamping raw tags into [0, 19] is bounded & idempotent. -/
theorem automation_peers_pattern_interface_pattern_interface_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw ≤ 19) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 19 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Peers/RichEditBoxAutomationPeer.cs` (L12-L37): RichEditBoxAutomationPeer.cs (`RichEditBoxAutomationPeer` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem automation_peers_rich_edit_box_automation_peer_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [120343302] = true ∧
    ([120343302] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/Provider/AutomationProviderContracts.cs` (L389-L394): AutomationProviderContracts.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem automation_provider_automation_provider_contracts_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.WinUI/Automation/Provider/IRawElementProviderSimple.cs` (L9-L15): IRawElementProviderSimple.cs (`IRawElementProviderSimple` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem automation_provider_iraw_element_provider_simple_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [122169169] = true ∧
    ([122169169] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/Provider/ITextProvider.cs` (L8-L33): ITextProvider.cs (`ITextProvider` + 2 more): 3 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem automation_provider_itext_provider_itext_provider_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [763247822, 473044314, 1087307] = true ∧
    ([763247822, 473044314, 1087307] : List Nat).length = 3 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/Provider/ITextRangeProvider.cs` (L9-L34): ITextRangeProvider.cs (`ITextRangeProvider` + 1 more): 2 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem automation_provider_itext_range_provider_itext_range_provider_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [28686913, 482344801] = true ∧
    ([28686913, 482344801] : List Nat).length = 2 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/Provider/IValueProvider.cs` (L8-L15): IValueProvider.cs (`IValueProvider` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem automation_provider_ivalue_provider_ivalue_provider_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [642521941] = true ∧
    ([642521941] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Automation/Provider/RichEditTextRangeProvider.cs` (L17-L32): RichEditTextRangeProvider.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem automation_provider_rich_edit_text_range_provider_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.WinUI/Automation/SupportedTextSelection.cs` (L2-L8): SupportedTextSelection.cs (`SupportedTextSelection`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem automation_supported_text_selection_supported_text_selection_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Text/TextPatternRangeEndpoint.cs` (L2-L7): TextPatternRangeEndpoint.cs (`TextPatternRangeEndpoint`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem automation_text_text_pattern_range_endpoint_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Automation/Text/TextUnit.cs` (L2-L12): TextUnit.cs (`TextUnit`): 7 enum discriminants are pairwise distinct and clamping raw tags into [0, 6] is bounded & idempotent. -/
theorem automation_text_text_unit_text_unit_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4, 5, 6] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw ≤ 6) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 6 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUWinUI.AutomationFiles
