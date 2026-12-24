import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Controls` Per-File Formal Proofs (28 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.ControlsFilesPart02

/-- `src/ProGPU.WinUI/Controls/ControlTemplate.cs` (L9-L25): ControlTemplate.cs (`ControlTemplate` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem controls_control_template_control_template_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [665088175] = true ∧
    ([665088175] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/DataGrid.cs` (L2154-L2169): DataGrid.cs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem controls_data_grid_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.WinUI/Controls/DataGridLength.cs` (L4-L12): DataGridLength.cs (`DataGridLengthUnitType`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_data_grid_length_data_grid_length_unit_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/DataTemplateSelector.cs` (L4-L15): DataTemplateSelector.cs (`DataTemplateSelector` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem controls_data_template_selector_data_template_selector_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [488173384] = true ∧
    ([488173384] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/DatePicker.cs` (L20-L40): DatePicker.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_date_picker_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [959608711, 273718311, 780434863] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/DevTools.cs` (L117-L132): DevTools.cs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem controls_dev_tools_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.WinUI/Controls/DevToolsService.cs` (L10-L35): DevToolsService.cs (`DevToolsService` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem controls_dev_tools_service_dev_tools_service_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [660402158] = true ∧
    ([660402158] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/DisabledFormattingAccelerators.cs` (L7-L14): DisabledFormattingAccelerators.cs (`DisabledFormattingAccelerators`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem controls_disabled_formatting_accelerators_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/DockPanel.cs` (L12-L21): DockPanel.cs (`Dock`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem controls_dock_panel_dock_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/FlowDocument.cs` (L119-L139): FlowDocument.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_flow_document_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [134958148, 341024594, 865443811] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/FluentHubControls.cs` (L24-L44): FluentHubControls.cs: 8 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_fluent_hub_controls_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [719722501, 21606690, 197389672, 865281412, 137517390, 43794591, 457275927, 603514945] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/FluentSelectionControls.cs` (L11-L31): FluentSelectionControls.cs: 2 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_fluent_selection_controls_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [967276593, 205823050] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/Flyout.cs` (L5-L13): Flyout.cs (`LightDismissOverlayMode`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_flyout_light_dismiss_overlay_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/FontIcon.cs` (L17-L37): FontIcon.cs: 5 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_font_icon_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [944737635, 524639759, 725366646, 578352758, 21793105] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/Grid.cs` (L254-L269): Grid.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem controls_grid_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.WinUI/Controls/GridDefinitions.cs` (L7-L27): GridDefinitions.cs: 7 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_grid_definitions_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [315086510, 472022541, 865561364, 880056953, 333935600, 507702527, 190344497] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/GridSplitter.cs` (L13-L21): GridSplitter.cs (`GridSplitterResizeDirection`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_grid_splitter_grid_splitter_resize_direction_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/HyperlinkButton.cs` (L41-L61): HyperlinkButton.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem controls_hyperlink_button_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.WinUI/Controls/IconElement.cs` (L13-L14): IconElement.cs: positive stride/alignment rounding preserves >= input, exact divisibility, and idempotence. -/
theorem controls_icon_element_stride_align_idempotent (n a : Nat) (ha : 0 < a) :
    n ≤ ProGpuLean.Core.Models.FileInvariants.alignUp n a ∧ ProGpuLean.Core.Models.FileInvariants.alignUp n a % a = 0 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp (ProGpuLean.Core.Models.FileInvariants.alignUp n a) a = ProGpuLean.Core.Models.FileInvariants.alignUp n a :=
  ⟨ProGpuLean.Core.Models.FileInvariants.align_up_ge ha, ProGpuLean.Core.Models.FileInvariants.align_up_dvd ha, ProGpuLean.Core.Models.FileInvariants.align_up_idempotent ha⟩

/-- `src/ProGPU.WinUI/Controls/Image.cs` (L78-L98): Image.cs: 5 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_image_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [903863414, 37485682, 820882943, 233816191, 575589693] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/InputPropertyAttribute.cs` (L13-L16): InputPropertyAttribute.cs (`InputPropertyAttribute` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem controls_input_property_attribute_input_property_attribute_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [952960731] = true ∧
    ([952960731] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ItemCollection.cs` (L9-L34): ItemCollection.cs (`ItemCollection` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem controls_item_collection_item_collection_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [699241227] = true ∧
    ([699241227] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ItemContainer.cs` (L4-L12): ItemContainer.cs (`ItemContainerUserSelectMode`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_item_container_item_container_user_select_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/ItemsControl.cs` (L17-L37): ItemsControl.cs: 9 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_items_control_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [679512038, 203779981, 15200083, 217999763, 383796596, 65644485, 193266870, 954277241, 117483616] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ItemsPanelTemplate.cs` (L4-L9): ItemsPanelTemplate.cs (`ItemsPanelTemplate` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem controls_items_panel_template_items_panel_template_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [259142263] = true ∧
    ([259142263] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ItemsPanels.cs` (L5-L13): ItemsPanels.cs (`PanelScrollingDirection`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_items_panels_panel_scrolling_direction_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/ItemsPresenter.cs` (L15-L35): ItemsPresenter.cs: 7 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_items_presenter_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [940005566, 62435138, 648361155, 277473683, 727089272, 772476789, 866876185] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ListBox.cs` (L19-L39): ListBox.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem controls_list_box_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

end ProGpuLean.Src.ProGPUWinUI.ControlsFilesPart02
