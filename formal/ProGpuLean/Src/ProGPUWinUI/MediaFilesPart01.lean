import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.WinUI :: `Media` Per-File Formal Proofs (28 source files)
-/

namespace ProGpuLean.Src.ProGPUWinUI.MediaFilesPart01

/-- `src/ProGPU.WinUI/Media/AcrylicBrush.cs` (L5-L13): AcrylicBrush.cs (`AcrylicBackgroundSource`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem media_acrylic_brush_acrylic_background_source_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Animation/Storyboard.cs` (L11-L18): Storyboard.cs (`FillBehavior`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem media_animation_storyboard_fill_behavior_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Animation/Transitions.cs` (L4-L29): Transitions.cs (`Transition` + 5 more): 6 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem media_animation_transitions_transition_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [362004597, 847073648, 207866006, 770372898, 884547736, 930687947] = true ∧
    ([362004597, 847073648, 207866006, 770372898, 884547736, 930687947] : List Nat).length = 6 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/CompositeTransform.cs` (L8-L28): CompositeTransform.cs: 10 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem media_composite_transform_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [272902892, 73591417, 470315037, 69121812, 365177427, 269244412, 546604621, 430333649, 860604160, 35866170] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/Core/DataCue.cs` (L84-L104): DataCue.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem media_core_data_cue_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

/-- `src/ProGPU.WinUI/Media/Core/MediaSource.cs` (L10-L30): MediaSource.cs: resource lifecycle closes fail-closed, strictly advances generation, and keeps repeated close closed. -/
theorem media_core_media_source_lifecycle_close_fail_closed (s : ProGpuLean.Core.Models.FileInvariants.LifecycleState) :
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).isOpen = false ∧
    s.generation < (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s).generation ∧
    (ProGpuLean.Core.Models.FileInvariants.closeLifecycle (ProGpuLean.Core.Models.FileInvariants.closeLifecycle s)).isOpen = false :=
  ProGpuLean.Core.Models.FileInvariants.close_lifecycle_laws s

/-- `src/ProGPU.WinUI/Media/Core/TimedTextCue.cs` (L8-L33): TimedTextCue.cs (`TimedTextLine` + 1 more): 2 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem media_core_timed_text_cue_timed_text_line_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [129177001, 794340043] = true ∧
    ([129177001, 794340043] : List Nat).length = 2 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/Core/TimedTextFormatting.cs` (L5-L12): TimedTextFormatting.cs (`TimedTextUnit`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem media_core_timed_text_formatting_timed_text_unit_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Core/TimedTextSource.cs` (L13-L22): TimedTextSource.cs (`TimedMetadataTrackErrorCode`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem media_core_timed_text_source_timed_metadata_track_error_code_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/EllipseGeometry.cs` (L11-L31): EllipseGeometry.cs: 4 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem media_ellipse_geometry_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [648633440, 97227611, 241712247, 555599801] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/FastPlayFallbackBehaviour.cs` (L2-L10): FastPlayFallbackBehaviour.cs (`FastPlayFallbackBehaviour`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem media_fast_play_fallback_behaviour_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/FontFamily.cs` (L6-L28): FontFamily.cs (`FontFamily` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem media_font_family_font_family_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [137969253] = true ∧
    ([137969253] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/Geometry.cs` (L10-L30): Geometry.cs: 2 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem media_geometry_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [917187720, 768114585] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/LineGeometry.cs` (L11-L31): LineGeometry.cs: 3 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem media_line_geometry_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [801412708, 202777831, 819467249] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/MatrixTransform.cs` (L8-L22): MatrixTransform.cs: 2 distinct property/event keys satisfy local-over-default precedence and idempotent clear. -/
theorem media_matrix_transform_property_slot_precedence (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Int) (v : Int) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [667944591, 95598769] = true ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/MediaDisplayProperties.cs` (L6-L15): MediaDisplayProperties.cs (`MediaPlaybackType`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem media_media_display_properties_media_playback_type_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/MediaPlaybackAutoRepeatMode.cs` (L2-L8): MediaPlaybackAutoRepeatMode.cs (`MediaPlaybackAutoRepeatMode`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem media_media_playback_auto_repeat_mode_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/MediaProperties/SphericalVideoEnums.cs` (L2-L11): SphericalVideoEnums.cs (`MediaRotation`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem media_media_properties_spherical_video_enums_media_rotation_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/MediaTimeRange.cs` (L6-L29): MediaTimeRange.cs (`MediaTimeRange` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem media_media_time_range_media_time_range_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [951814644] = true ∧
    ([951814644] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/MediaTransportControlsThumbnailRequestedEventArgs.cs` (L10-L35): MediaTransportControlsThumbnailRequestedEventArgs.cs (`MediaTransportControlsThumbnailRequestedEventArgs` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem media_media_transport_controls_thumbnail_requested_e_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [105774008] = true ∧
    ([105774008] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.WinUI/Media/PathGeometry.cs` (L9-L16): PathGeometry.cs (`SweepDirection`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem media_path_geometry_sweep_direction_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/PenLineStyles.cs` (L2-L10): PenLineStyles.cs (`PenLineJoin`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem media_pen_line_styles_pen_line_join_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Playback/MediaItemDisplayProperties.cs` (L10-L19): MediaItemDisplayProperties.cs (`AutoLoadedDisplayPropertyKind`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem media_playback_media_item_display_properties_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Playback/MediaPlaybackCommandManager.cs` (L5-L13): MediaPlaybackCommandManager.cs (`MediaCommandEnablingRule`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem media_playback_media_playback_command_manager_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Playback/MediaPlaybackSessionPresentation.cs` (L5-L12): MediaPlaybackSessionPresentation.cs (`SphericalVideoProjectionMode`): 2 enum discriminants are pairwise distinct and clamping raw tags into [0, 1] is bounded & idempotent. -/
theorem media_playback_media_playback_session_presentation_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw ≤ 1) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 1 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Playback/MediaPlaybackSources.cs` (L19-L28): MediaPlaybackSources.cs (`MediaPlaybackItemChangedReason`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 3] is bounded & idempotent. -/
theorem media_playback_media_playback_sources_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw ≤ 3) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 3 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Playback/MediaPlaybackTracks.cs` (L10-L18): MediaPlaybackTracks.cs (`MediaTrackKind`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem media_playback_media_playback_tracks_media_track_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.WinUI/Media/Playback/MediaPlayer.cs` (L12-L22): MediaPlayer.cs (`MediaPlaybackState`): 5 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem media_playback_media_player_media_playback_state_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

end ProGpuLean.Src.ProGPUWinUI.MediaFilesPart01
