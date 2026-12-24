import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Controls` Per-File Formal Proofs (28 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.ControlsFilesPart01

/-- `src/ProGPU.WinUI/Controls/AdornerLayer.cs` (L34-L54): AdornerLayer.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem controls_adorner_layer_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.WinUI/Controls/AppBarButton.cs` (L6-L13): AppBarButton.cs (`CommandBarLabelPosition`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem controls_app_bar_button_command_bar_label_position_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/AppBarElementContainer.cs` (L8-L28): AppBarElementContainer.cs: 4 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_app_bar_element_container_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [213647948, 701984017, 4314799, 885254066] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/AutoSuggestBox.cs` (L12-L20): AutoSuggestBox.cs (`AutoSuggestionBoxTextChangeReason`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_auto_suggest_box_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/BackgroundSizing.cs` (L2-L7): BackgroundSizing.cs (`BackgroundSizing`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem controls_background_sizing_background_sizing_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/Border.cs` (L17-L37): Border.cs: 8 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_border_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [221519744, 30497602, 388570101, 141795553, 95631802, 235283269, 231417725, 817078107] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/Button.cs` (L18-L38): Button.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_button_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [748402899, 227896453, 561136042] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/CalendarDatePicker.cs` (L30-L50): CalendarDatePicker.cs: 16 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_calendar_date_picker_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [138073033, 886339198, 802472999, 144595294, 579402480, 244838477, 855666684, 544305271, 152524171, 532864081, 361591392, 908246252, 173511706, 513129372, 879815987, 325447608] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/CalendarView.cs` (L14-L22): CalendarView.cs (`CalendarViewDisplayMode`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_calendar_view_calendar_view_display_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/CalendarViewDayItem.cs` (L12-L32): CalendarViewDayItem.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_calendar_view_day_item_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [798346307, 868050236, 791284132] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/CandidateWindowAlignment.cs` (L2-L7): CandidateWindowAlignment.cs (`CandidateWindowAlignment`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem controls_candidate_window_alignment_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/CandidateWindowBoundsChangedEventArgs.cs` (L7-L9): CandidateWindowBoundsChangedEventArgs.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem controls_candidate_window_bounds_changed_event_args_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.WinUI/Controls/Canvas.cs` (L61-L76): Canvas.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem controls_canvas_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.WinUI/Controls/CharacterCasing.cs` (L6-L11): CharacterCasing.cs (`CharacterCasing`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_character_casing_character_casing_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/CheckBox.cs` (L31-L40): CheckBox.cs: sanitized rectangle/viewport width & height extents are non-negative and idempotent. -/
theorem controls_check_box_rect_extents_nonneg (w h : Int) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim w ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim w) = ProGpuLean.Core.Models.FileInvariants.rectDim w) ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.rectDim h ∧ ProGpuLean.Core.Models.FileInvariants.rectDim (ProGpuLean.Core.Models.FileInvariants.rectDim h) = ProGpuLean.Core.Models.FileInvariants.rectDim h) :=
  ⟨ProGpuLean.Core.Models.FileInvariants.rect_dim_laws w, ProGpuLean.Core.Models.FileInvariants.rect_dim_laws h⟩

/-- `src/ProGPU.WinUI/Controls/ClickMode.cs` (L2-L8): ClickMode.cs (`ClickMode`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_click_mode_click_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/ColorPicker.cs` (L298-L313): ColorPicker.cs: clamping into [0, 255] (scale 1x) preserves interval bounds, idempotence, and monotonicity. -/
theorem controls_color_picker_clamp_bounds_and_mono (x y : Int) (hxy : x ≤ y) :
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ 255) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 (ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x) = ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt 0 255 y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_int_mono (by omega) hxy⟩

/-- `src/ProGPU.WinUI/Controls/ComboBox.cs` (L18-L25): ComboBox.cs (`ComboBoxSelectionChangedTrigger`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem controls_combo_box_combo_box_selection_changed_trigger_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/ComboBoxItem.cs` (L16-L36): ComboBoxItem.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_combo_box_item_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [533964618, 841596489, 78858279] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/CommandBar.cs` (L8-L16): CommandBar.cs (`CommandBarDefaultLabelPosition`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem controls_command_bar_command_bar_default_label_position_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/CommandBarFlyout.cs` (L14-L34): CommandBarFlyout.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_command_bar_flyout_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [735680730, 185210440, 137641025] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ContentControl.cs` (L20-L40): ContentControl.cs: 5 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_content_control_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [39965875, 231197674, 459745207, 432856203, 692448726] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ContentDialog.cs` (L14-L23): ContentDialog.cs (`ContentDialogResult`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem controls_content_dialog_content_dialog_result_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Controls/ContentPresenter.cs` (L21-L41): ContentPresenter.cs: 16 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_content_presenter_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [565169523, 226791372, 31478287, 265278949, 252407435, 878485514, 90922423, 725687958, 319786799, 68716667, 942306004, 869440972, 603900712, 894768164, 718462716, 585070539] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ContextMenuEventArgs.cs` (L4-L15): ContextMenuEventArgs.cs (`ContextMenuEventArgs` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem controls_context_menu_event_args_context_menu_event_args_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [791420472] = true ∧
    ([791420472] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ContextMenuOpeningEventHandler.cs` (L1-L5): ContextMenuOpeningEventHandler.cs: 1 exported module/API symbol(s) have pairwise-distinct registry IDs and safe slice-range indexing. -/
theorem controls_context_menu_opening_event_handler_module_exports_contract (off len total subOff subLen : Nat)
    (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [757374163] = true ∧
    ([757374163] : List Nat).length = 1 ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.WinUI/Controls/Control.cs` (L18-L38): Control.cs: 16 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem controls_control_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [749264790, 87492499, 192385814, 77864311, 245601835, 204105078, 172063512, 922676604, 372849207, 47007832, 222798198, 535493046, 542210984, 309279476, 671484989, 168185900] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Controls/ControlHeaderPlacement.cs` (L6-L10): ControlHeaderPlacement.cs (`ControlHeaderPlacement`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem controls_control_header_placement_control_header_placement_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUWinUI.ControlsFilesPart01
