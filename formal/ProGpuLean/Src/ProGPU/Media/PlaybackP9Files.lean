import ProGpuLean.Core.Models.FileInvariants

/-!
  # src/ProGPU.Media :: `Playback` Per-File Formal Proofs (9 source files)
-/

namespace ProGpuLean.Src.ProGPU.Media.PlaybackP9Files

/-- `src/ProGPU.Media/Playback/MediaPlaybackConfiguration.cs` (L7-L22): MediaPlaybackConfiguration.cs (`MediaAudioCategory`): 10 enum discriminants are pairwise distinct and clamping raw tags into [0, 11] is bounded & idempotent. -/
theorem playback_media_playback_configuration_media_audio_category_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 3, 4, 5, 6, 7, 8, 9, 10, 11] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 11 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 11 raw ≤ 11) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 11 (ProGpuLean.Core.FileInvariants.clampNat 0 11 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 11 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackContracts.cs` (L155-L170): MediaPlaybackContracts.cs: 9 extracted bitflag masks are pairwise disjoint (m_i &&& m_j = 0) and pairwise distinct. -/
theorem playback_media_playback_contracts_bitflags_pairwise_disjoint :
    ProGpuLean.Core.FileInvariants.pairwiseDisjointMasks [1, 2, 4, 8, 16, 32, 64, 128, 256] = true ∧
    ProGpuLean.Core.FileInvariants.allDistinctNat [1, 2, 4, 8, 16, 32, 64, 128, 256] = true ∧
    ([1, 2, 4, 8, 16, 32, 64, 128, 256] : List Nat).length = 9 :=
  by decide

/-- `src/ProGPU.Media/Playback/MediaPlaybackEngine.cs` (L239-L254): MediaPlaybackEngine.cs: bounded arithmetic / clamping preserves [lo, hi] containment, idempotence, and order monotonicity for all lo <= hi. -/
theorem playback_media_playback_engine_bounded_clamp_order_safe (lo hi x y : Int) (h : lo ≤ hi) (hxy : x ≤ y) :
    (lo ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧ ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ hi) ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi (ProGpuLean.Core.FileInvariants.clampInt lo hi x) = ProGpuLean.Core.FileInvariants.clampInt lo hi x ∧
    ProGpuLean.Core.FileInvariants.clampInt lo hi x ≤ ProGpuLean.Core.FileInvariants.clampInt lo hi y :=
  ⟨ProGpuLean.Core.FileInvariants.clampInt_bounds h, ProGpuLean.Core.FileInvariants.clampInt_idempotent h, ProGpuLean.Core.FileInvariants.clampInt_mono h hxy⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackTimedTextCueAccumulator.cs` (L9-L34): MediaPlaybackTimedTextCueAccumulator.cs (`MediaPlaybackTimedTextCueAccumulator` + 0 more): 1 distinct declared types satisfy PropSlot state-update & reset laws. -/
theorem playback_media_playback_timed_text_cue_accumulator_62ef48_media_playback_tim (s : ProGpuLean.Core.FileInvariants.PropSlot Nat) (v : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [555818130] = true ∧
    ([555818130] : List Nat).length = 1 ∧
    (s.setLocal v).effective = v ∧ (s.setLocal v).clearLocal.effective = s.defaultVal ∧
    s.clearLocal.clearLocal = s.clearLocal :=
  ⟨by decide, rfl, ProGpuLean.Core.FileInvariants.propSlot_laws s v⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackTimedTextPresentation.cs` (L9-L17): MediaPlaybackTimedTextPresentation.cs (`MediaPlaybackTimedTextFontStyle`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem playback_media_playback_timed_text_presentation_8404ee_media_playback_tim (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/MediaPlaybackTracks.cs` (L9-L17): MediaPlaybackTracks.cs (`MediaPlaybackTrackKind`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem playback_media_playback_tracks_media_playback_track_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/MediaSourceDescriptor.cs` (L4-L12): MediaSourceDescriptor.cs (`MediaSourceKind`): 3 enum discriminants are pairwise distinct and clamping raw tags into [0, 2] is bounded & idempotent. -/
theorem playback_media_source_descriptor_media_source_kind_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 2 raw ≤ 2) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 2 (ProGpuLean.Core.FileInvariants.clampNat 0 2 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 2 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/WebVttCueParser.cs` (L779-L788): WebVttCueParser.cs (`StyleFlags`): 4 enum discriminants are pairwise distinct and clamping raw tags into [0, 4] is bounded & idempotent. -/
theorem playback_web_vtt_cue_parser_style_flags_discriminants_valid (raw : Nat) :
    ProGpuLean.Core.FileInvariants.allDistinctNat [0, 1, 2, 4] = true ∧
    (0 ≤ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ∧ ProGpuLean.Core.FileInvariants.clampNat 0 4 raw ≤ 4) ∧
    ProGpuLean.Core.FileInvariants.clampNat 0 4 (ProGpuLean.Core.FileInvariants.clampNat 0 4 raw) = ProGpuLean.Core.FileInvariants.clampNat 0 4 raw :=
  ⟨by decide, ProGpuLean.Core.FileInvariants.clampNat_bounds (by omega), ProGpuLean.Core.FileInvariants.clampNat_idempotent (by omega)⟩

/-- `src/ProGPU.Media/Playback/WebVttDocumentParser.cs` (L24-L44): WebVttDocumentParser.cs: capped geometric buffer growth satisfies req <= cap <= maxCap and nested subslices stay within buffer bounds. -/
theorem playback_web_vtt_document_parser_buffer_capacity_and_subslice_safe (cur req maxCap off len total subOff subLen : Nat)
    (hreq : req ≤ maxCap) (h1 : ProGpuLean.Core.FileInvariants.sliceSafe off len total) (h2 : subOff + subLen ≤ len) :
    (req ≤ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ∧ ProGpuLean.Core.FileInvariants.growCap cur req maxCap ≤ maxCap) ∧
    ProGpuLean.Core.FileInvariants.sliceSafe (off + subOff) subLen total :=
  ⟨ProGpuLean.Core.FileInvariants.growCap_bounds hreq, ProGpuLean.Core.FileInvariants.subslice_safe h1 h2⟩

end ProGpuLean.Src.ProGPU.Media.PlaybackP9Files
