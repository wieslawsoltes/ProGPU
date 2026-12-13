import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsTextStackPart1 : List LawEntry := [
  { theoremName := "ProGpuLean.Text.flags_codec_roundtrip_valid_domain"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/paint/placement.rs"
    sourceLines := "L225-L255"
    summary     := "placement::flags <-> TextGlyphGeometryCommon.wgsl round-trips losslessly when transfer == 0 or mode == Grayscale." },
  { theoremName := "ProGpuLean.Text.flags_codec_guarded_always_safe"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/paint/placement.rs"
    sourceLines := "L225-L255"
    summary     := "Hardened placement::flags universally preserves (mvp, mode, color) across all inputs." },
  { theoremName := "ProGpuLean.Text.snapQuarterPx16_error_bound"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/paint/placement.rs"
    sourceLines := "L1-L120"
    summary     := "Quarter-pixel subpixel snapping stays within <= 1/8 px of original pen coordinate." },
  { theoremName := "ProGpuLean.Text.snapQuarterPx16_idempotent"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/paint/placement.rs"
    sourceLines := "L1-L120"
    summary     := "Quarter-pixel subpixel snapping is strictly idempotent." },
  { theoremName := "ProGpuLean.Text.roundClass8_bounds"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/glyph/atlas/packing.rs"
    sourceLines := "L1-L90"
    summary     := "GlyphAtlas 8px height/width class rounding covers v and stays within atlasSize - 4." },
  { theoremName := "ProGpuLean.Text.shelfRow_alloc_sound"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/glyph/atlas/packing.rs"
    sourceLines := "L1-L160"
    summary     := "Shelf allocation guarantees [gutter, size-gutter]^2 bounds and >= 2px gutter disjointness (zero bleed)." },
  { theoremName := "ProGpuLean.Text.atlas_growth_preserves_wellFormed"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/glyph/atlas/packing.rs"
    sourceLines := "L160-L230"
    summary     := "Power-of-2 atlas growth keeps all existing glyph origins fixed and preserves bounds & disjointness." },
  { theoremName := "ProGpuLean.Text.pickLruVictim_never_evicts_current_frame"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/glyph/atlas/packing.rs"
    sourceLines := "L230-L310"
    summary     := "GlyphAtlas LRU eviction never evicts any glyph entry used during the current frame." },
  { theoremName := "ProGpuLean.Text.scriptRange_pack_roundtrip"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/script_properties.rs"
    sourceLines := "L1-L70"
    summary     := "script_properties u64 range packing [0..21)/[21..42)/[42..64) round-trips losslessly within 64 bits." },
  { theoremName := "ProGpuLean.Text.rangeLookupSpec_unique"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/script_properties.rs"
    sourceLines := "L1-L70"
    summary     := "Lookup on sorted disjoint Unicode property ranges uniquely identifies the containing interval." },
  { theoremName := "ProGpuLean.Text.indic_joiner_cache_transparent"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/script_actions/indic_syllables.rs"
    sourceLines := "L1-L188"
    summary     := "Indic syllable O(N) memoized joiner range cache returns identical endpoints to naive scanning." },
  { theoremName := "ProGpuLean.Text.indic_syllable_strict_progress"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/script_actions/indic_syllables.rs"
    sourceLines := "L1-L188"
    summary     := "Indic syllable cursor advances strictly forward and never exceeds input length." },
  { theoremName := "ProGpuLean.Text.sortCccRun_isSorted"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/normalization.rs"
    sourceLines := "L1-L140"
    summary     := "Canonical combining mark insertion sort always produces non-decreasing CCC order." },
  { theoremName := "ProGpuLean.Text.sortCccRun_length"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/normalization.rs"
    sourceLines := "L1-L140"
    summary     := "CCC combining mark reordering preserves exact run length (zero dropped/duplicated scalars)." },
  { theoremName := "ProGpuLean.Text.bidi_implicit_no_i8_overflow"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/bidi/resolve.rs"
    sourceLines := "L420-L470"
    summary     := "Under single-paragraph precondition (level <= 125), UAX #9 I1/I2 levels stay <= 126 (zero i8 overflow)." },
  { theoremName := "ProGpuLean.Text.bidi_l2_reverse_involutive"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/bidi/resolve.rs"
    sourceLines := "L470-L530"
    summary     := "UAX #9 L2 visual run reversal is involutive and length-preserving." },
  { theoremName := "ProGpuLean.Text.hmtxIndex_in_bounds"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/font/horizontal.rs"
    sourceLines := "L1-L80"
    summary     := "hmtx metric lookup clamping always stays strictly within number_of_horizontal_metrics." },
  { theoremName := "ProGpuLean.Text.accumulatePen_shift"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/layout.rs"
    sourceLines := "L1-L150"
    summary     := "Sequential glyph pen advance accumulation is translation-invariant (telescoping sum)." },
  { theoremName := "ProGpuLean.Text.bidi_visual_order_accepts_resolved_level"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/native_layout/visual.rs"
    sourceLines := "L1-L40"
    summary     := "Every UAX #9 implicit resolved level from explicit level <= 125 is valid (<= 126) for visual reordering." },
  { theoremName := "ProGpuLean.Text.bidi_l2_sentinel_strictly_above_resolved"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/bidi/managed.rs"
    sourceLines := "L208-L246"
    summary     := "UAX #9 Rule L2 lowest_odd sentinel 128 strictly exceeds every valid resolved BiDi level <= 126." },
  { theoremName := "ProGpuLean.Text.bidi_isolate_never_crosses_paragraph"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/bidi/resolve.rs"
    sourceLines := "L92-L105"
    summary     := "UAX #9 isolate pairing strictly rejects matching initiators and PDI across a ParagraphSeparator (B)." },
  { theoremName := "ProGpuLean.Text.reverseRange_length"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Native/src/Text/Bidi/progpu_native_text_visual_order.cpp"
    sourceLines := "L1-L120"
    summary     := "UAX #9 Rule L2 subrange reversal preserves exact run length." },
  { theoremName := "ProGpuLean.Text.bidi_n0_updates_open_and_close_nsms"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/bidi/resolve.rs"
    sourceLines := "L307-L318"
    summary     := "UAX #9 Rule N0 propagates resolved bracket direction to NSMs immediately after both opening and closing brackets." },
  { theoremName := "ProGpuLean.Text.lb9_next_base_sound"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/line_break.rs"
    sourceLines := "L294-L515"
    summary     := "UAX #14 LB9 next-base lookahead always lands at EOF or a non-transparent base scalar (never CM/ZWJ)." },
  { theoremName := "ProGpuLean.Text.grapheme_table_in_bounds"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/grapheme.rs"
    sourceLines := "L1-L90"
    summary     := "UAX #29 2-stage grapheme lookup is strictly in bounds of grapheme_properties_16.bin (28,672 bytes) for all Unicode scalars." },
  { theoremName := "ProGpuLean.Text.nfc_compose_requires_starter_and_unblocked"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/normalization.rs"
    sourceLines := "L325-L370"
    summary     := "UAX #15 D117 canonical composition holds iff starter has ccc=0 and no intervening mark blocks markCcc." },
  { theoremName := "ProGpuLean.Text.nfc_non_starter_blocks_composition"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/normalization.rs"
    sourceLines := "L325-L370"
    summary     := "Non-starter elements (ccc != 0) can never act as NFC composition starters." },
  { theoremName := "ProGpuLean.Text.digit_subst_produces_valid_scalar"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Rust/src/text/native_paragraph/prepare.rs"
    sourceLines := "L155-L195"
    summary     := "Contextual digit substitution from any validated zero base produces valid non-surrogate Unicode scalars for digits 0..9." },
  { theoremName := "ProGpuLean.Text.utf16_surrogate_roundtrip"
    subsystem   := "Text/Unicode"
    sourceFile  := "src/ProGPU.Native/src/Text/progpu_native_unicode.cpp"
    sourceLines := "L1-L180"
    summary     := "UTF-16 astral scalar encoding maps [0x10000, 0x10FFFF] bijectively into [0xD800..0xDBFF] x [0xDC00..0xDFFF]." },
  { theoremName := "ProGpuLean.Text.hangul_flags_disjoint_and_roundtrip"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_hangul.cpp"
    sourceLines := "L16-L55"
    summary     := "Hangul Jamo 2-bit feature flags at bit 28 (0x30000000) unpack losslessly without colliding with bits 0..27." },
  { theoremName := "ProGpuLean.Text.hangul_clear_preserves_public_flags"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/complex/ordinary_stages.rs"
    sourceLines := "L120-L140"
    summary     := "Clearing bit 28..29 Hangul flags restores exact public glyph flags (<= 7) required by interop validation." },
  { theoremName := "ProGpuLean.Text.quad_stack_minstd_parity"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/font/layout/gsub.rs"
    sourceLines := "L655-L680"
    summary     := "Schrage MINSTD yields exact 48271*s mod (2^31-1) without 32-bit overflow or zero-latch across Rust, C++, C#, and WGSL." },
  { theoremName := "ProGpuLean.Text.mark_reorder_preserves_monotone"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/complex/input.rs"
    sourceLines := "L330-L355"
    summary     := "Assigning merged cluster across the full closed range [dest..=idx] preserves MonotoneCharacters cluster monotonicity." },
  { theoremName := "ProGpuLean.Text.mark_reorder_buggy_counterexample"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Text/OpenTypeTextShaper.cs"
    sourceLines := "L5245-L5262"
    summary     := "Counterexample witness proving updating only [dest+1..=idx] breaks MonotoneCharacters ([0, 2, 1])." },
  { theoremName := "ProGpuLean.Text.gsub_extension_forbids_self_recursion"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Text/OpenTypeTextShaper.cs"
    sourceLines := "L2650-L2665"
    summary     := "GSUB Extension (Type 7) strictly forbids nested extensionLookupType == 7 to prevent stack overflow." },
  { theoremName := "ProGpuLean.Text.gsub_mult_delete_no_skip_and_terminates"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/font/layout/gsub.rs"
    sourceLines := "L150-L195"
    summary     := "GSUB MultipleSubstitution deletion (replCount = 0) re-examines position while strictly decreasing remaining glyphs." },
  { theoremName := "ProGpuLean.Text.run_digest_refreshed_on_any_mutation"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/complex/ordinary_stages.rs"
    sourceLines := "L304-L355"
    summary     := "Refreshing run_digest whenever any lookup applied preserves the GlyphSetDigest superset invariant." },
  { theoremName := "ProGpuLean.Text.gpos_cursive_zero_exit_is_nomatch"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/font/layout/native_gpos/primitive.rs"
    sourceLines := "L425-L445"
    summary     := "OpenType GPOS CursivePos exitAnchorOffset == 0 yields noMatch (not invalidFace) for right-joining-only Arabic glyphs." }
]

end ProGpuLean.Registry
