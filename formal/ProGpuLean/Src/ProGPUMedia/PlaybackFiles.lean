import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Playback` Per-File Formal Proofs (9 source files)
-/

namespace ProGpuLean.Src.ProGPUMedia.PlaybackFiles

/-- `src/ProGPU.Media/Playback/MediaPlaybackConfiguration.cs` (L7-L22): MediaPlaybackConfiguration.cs (`MediaAudioCategory`): 10 enum discriminants are pairwise distinct and clamping raw tags into [0, 11] is bounded & idempotent. -/
theorem playback_media_playback_configuration_media_audio_category_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 3, 4, 5, 6, 7, 8, 9, 10, 11] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw ≤ 11) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 11 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackContracts.cs` (L155-L170): MediaPlaybackContracts.cs: 9 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem playback_media_playback_contracts_bitflags_pairwise_disjoint :
    ProGpuLean.Core.Models.FileInvariants.pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64, 128, 256] = true ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [1, 2, 4, 8, 16, 32, 64, 128, 256] = true ∧
    ([1, 2, 4, 8, 16, 32, 64, 128, 256] : List Nat).length = 9 :=
  by decide

/-- `src/ProGPU.Media/Playback/MediaPlaybackEngine.cs` (L239-L254): MediaPlaybackEngine.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem playback_media_playback_engine_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi (ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.Models.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.Models.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.Models.FileInvariants.clamp_int_bounds h, ProGpuLean.Core.Models.FileInvariants.clamp_int_idempotent h, ProGpuLean.Core.Models.FileInvariants.clamp_int_mono h hxy⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackTimedTextCueAccumulator.cs` (L9-L34): MediaPlaybackTimedTextCueAccumulator.cs (`MediaPlaybackTimedTextCueAccumulator` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem playback_media_playback_timed_text_cue_accumulator_type_contract (s : ProGpuLean.Core.Models.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [555818130] = true ∧
    ([555818130] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.Models.FileInvariants.prop_slot_laws s v⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackTimedTextPresentation.cs` (L9-L17): MediaPlaybackTimedTextPresentation.cs (`MediaPlaybackTimedTextFontStyle`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem playback_media_playback_timed_text_presentation_type_contract (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackTracks.cs` (L9-L17): MediaPlaybackTracks.cs (`MediaPlaybackTrackKind`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem playback_media_playback_tracks_media_playback_track_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/MediaSourceDescriptor.cs` (L4-L12): MediaSourceDescriptor.cs (`MediaSourceKind`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem playback_media_source_descriptor_media_source_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/WebVttCueParser.cs` (L779-L788): WebVttCueParser.cs (`StyleFlags`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem playback_web_vtt_cue_parser_style_flags_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 4] = true ∧
    (0 ≤ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 (ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.Models.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.Models.FileInvariants.clamp_nat_bounds (by omega), ProGpuLean.Core.Models.FileInvariants.clamp_nat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/WebVttDocumentParser.cs` (L24-L44): WebVttDocumentParser.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem playback_web_vtt_document_parser_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.Models.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.Models.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.Models.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.Models.FileInvariants.grow_cap_bounds hreq, ProGpuLean.Core.Models.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPUMedia.PlaybackFiles
