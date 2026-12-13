import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsTextStackPart2 : List LawEntry := [
  { theoremName := "ProGpuLean.Text.gpos_cursive_btt_includes_offset"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Native/src/Text/Shaping/progpu_native_open_type_gpos.cpp"
    sourceLines := "L650-L700"
    summary     := "BottomToTop GPOS cursive advance_y includes current glyph offset_y matching OpenTypeShaping.wgsl." },
  { theoremName := "ProGpuLean.Text.stch_clamped_within_256"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/complex/stretch.rs"
    sourceLines := "L85-L115"
    summary     := "Clamping Arabic stch copies before overlap computation bounds total run glyphs to <= 256." },
  { theoremName := "ProGpuLean.Text.stch_post_clamp_excess_conserved"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/complex/stretch.rs"
    sourceLines := "L85-L115"
    summary     := "Post-clamp stch overlap and remainder exactly conserve excess width." },
  { theoremName := "ProGpuLean.Text.sara_am_merge_start_safe"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/script_actions.rs"
    sourceLines := "L425-L440"
    summary     := "Thai/Lao Sara Am saturating merge start stays >= 0 even when Sara Am begins at index 0." },
  { theoremName := "ProGpuLean.Text.use_leading_cgj_distinct_from_standard"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/script_actions/use_shaping.rs"
    sourceLines := "L30-L65"
    summary     := "Leading USE CGJ glyphs tagged USE_NON_CLUSTER (7) never collide with USE_STANDARD_CLUSTER (0)." },
  { theoremName := "ProGpuLean.Text.simd_i32_add_overflow_exact"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/kern.rs"
    sourceLines := "L230-L245"
    summary     := "BitVec 32 proof that ((sum ^ a) & !(a ^ b)).msb detects signed 32-bit addition overflow iff a + b outside [-2^31, 2^31-1]." },
  { theoremName := "ProGpuLean.Text.layout_ellipsis_fits_capacity"
    subsystem   := "Text/Layout"
    sourceFile  := "src/ProGPU.Rust/src/text/native_layout/scan.rs"
    sourceLines := "L330-L345"
    summary     := "Reserving glyph_capacity = glyphCount + 1 when trimming is enabled guarantees synthetic ellipsis never overflows output.glyphs." },
  { theoremName := "ProGpuLean.Text.selection_count_eq_emit_length"
    subsystem   := "Text/Paragraph"
    sourceFile  := "src/ProGPU.Rust/src/text/native_paragraph/interaction.rs"
    sourceLines := "L395-L450"
    summary     := "Shared selection merge predicate guarantees Pass-1 selection_count equals Pass-2 emitted rectangle count identically." },
  { theoremName := "ProGpuLean.Text.flow_obstacle_subtract_valid"
    subsystem   := "Text/Layout"
    sourceFile  := "src/ProGPU.Rust/src/text/native_layout/flow/intervals.rs"
    sourceLines := "L1-L120"
    summary     := "Subtracting a floating obstacle from a flow interval produces non-empty, contained, obstacle-disjoint sub-intervals." },
  { theoremName := "ProGpuLean.Text.tab_advance_strict_progress_and_aligned"
    subsystem   := "Text/Layout"
    sourceFile  := "src/ProGPU.Rust/src/text/native_layout/scan.rs"
    sourceLines := "L135-L150"
    summary     := "Positive tab-stop advance strictly progresses position and aligns to exact interval multiples." },
  { theoremName := "ProGpuLean.Text.paginate_fit_eq_emit"
    subsystem   := "Text/Document"
    sourceFile  := "src/ProGPU.Rust/src/text/native_document/paginate.rs"
    sourceLines := "L85-L120"
    summary     := "Sharing exact line-bottom calculation between binary-search fits() and emission prevents re-association rejection." },
  { theoremName := "ProGpuLean.Text.closed_band_equal_edge_detects_boundary"
    subsystem   := "Text/TextBlob"
    sourceFile  := "src/ProGPU.Rust/src/text/text_blob/intercepts.rs"
    sourceLines := "L70-L145"
    summary     := "Closed intercept band containment detects boundary edges on equal-edge strips (lower == upper)." },
  { theoremName := "ProGpuLean.Text.cmap12_probe_in_bounds"
    subsystem   := "Text/Fonts"
    sourceFile  := "src/ProGPU.Rust/src/font/managed_cmap.rs"
    sourceLines := "L125-L155"
    summary     := "Validated cmap Format 12 header (16 + groupCount*12 <= tableLen) keeps every binary-search probe strictly in bounds." },
  { theoremName := "ProGpuLean.Text.avar_clamp_in_bounds"
    subsystem   := "Text/Fonts"
    sourceFile  := "src/ProGPU.Rust/src/font/variations.rs"
    sourceLines := "L215-L245"
    summary     := "Clamped avar variation outputs always lie within F2Dot14 [-16384, +16384]." },
  { theoremName := "ProGpuLean.Text.avar_clamp_idempotent"
    subsystem   := "Text/Fonts"
    sourceFile  := "src/ProGPU.Native/src/Text/progpu_native_font_variations.cpp"
    sourceLines := "L190-L220"
    summary     := "F2Dot14 clamping is idempotent across repeated avar remapping stages." },
  { theoremName := "ProGpuLean.Text.gvar_omitted_axis_zeroes_positive_peak"
    subsystem   := "Text/Fonts"
    sourceFile  := "src/ProGPU.Native/src/Text/progpu_native_gvar_tuples.cpp"
    sourceLines := "L125-L150"
    summary     := "Evaluating omitted trailing variation axes at 0.0 zeroes tuples with non-zero peaks outside 0." },
  { theoremName := "ProGpuLean.Text.gvar_unvaried_base_accumulation_comm"
    subsystem   := "Text/Fonts"
    sourceFile  := "src/ProGPU.Rust/src/font/gvar/apply.rs"
    sourceLines := "L190-L265"
    summary     := "Computing gvar IUP deltas from unvaried base coordinates makes multi-tuple accumulation commutative and order-independent." },
  { theoremName := "ProGpuLean.Text.cpal_foreground_distinct"
    subsystem   := "Text/Color"
    sourceFile  := "src/ProGPU.Native/src/Text/progpu_native_cpal.cpp"
    sourceLines := "L45-L65"
    summary     := "CPAL foreground color sentinel 0xFFFF is strictly distinct from all valid palette indices." },
  { theoremName := "ProGpuLean.Text.svg_use_budget_strict_descent"
    subsystem   := "Text/Color"
    sourceFile  := "src/ProGPU.Rust/src/text/native_font_provider/svg/layers.rs"
    sourceLines := "L350-L390"
    summary     := "Global OT-SVG <use> expansion budget strictly descends on every expansion, preventing 2^64 DAG blowup." },
  { theoremName := "ProGpuLean.Text.svg_extended_decimal_shift_safe"
    subsystem   := "Text/Color"
    sourceFile  := "src/ProGPU.Rust/src/text/native_font_provider/svg/number/extended.rs"
    sourceLines := "L1-L120"
    summary     := "OT-SVG 80/128-bit decimal-to-f32 right-shift stays in [0, 64] without underflow or >= 64 bit shift UB." },
  { theoremName := "ProGpuLean.Text.round_half_pos_inf_exact"
    subsystem   := "Text/Hinting"
    sourceFile  := "src/ProGPU.Rust/src/text/hinted_replay.rs"
    sourceLines := "L300-L315"
    summary     := "26.6 fixed-point half-toward-+inf rounding maps +32->1, +31->0, -32->0, -33->-1 exactly." },
  { theoremName := "ProGpuLean.Text.round_half_pos_inf_monotone"
    subsystem   := "Text/Hinting"
    sourceFile  := "src/ProGPU.Rust/src/text/hinted_replay.rs"
    sourceLines := "L300-L315"
    summary     := "26.6 fixed-point half-toward-+inf rounding is order-preserving (monotone)." },
  { theoremName := "ProGpuLean.Text.ft_mul_fix_identity"
    subsystem   := "Text/Hinting"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/complex/native_device/binding.rs"
    sourceLines := "L56-L88"
    summary     := "FreeType FT_MulFix with unit 16.16 scale 65536 is the exact identity on design coordinates." },
  { theoremName := "ProGpuLean.Text.ft_mul_fix_odd_symmetry"
    subsystem   := "Text/Hinting"
    sourceFile  := "src/ProGPU.Rust/src/text/native_pipeline/complex/native_device/binding.rs"
    sourceLines := "L56-L88"
    summary     := "FreeType FT_MulFix symmetric rounding satisfies exact odd symmetry ftMulFix(-v, s) = -ftMulFix(v, s)." },
  { theoremName := "ProGpuLean.Text.quarter_pixel_phase_exact"
    subsystem   := "Text/Paint"
    sourceFile  := "src/ProGPU.Rust/src/text/paint/placement.rs"
    sourceLines := "L138-L155"
    summary     := "Quarter-pixel atlas phase decomposition yields phase in 0..=3 with exact reconstruction 4*floor + phase = x4." },
  { theoremName := "ProGpuLean.Text.sfnt_search_range_no_u16_wrap"
    subsystem   := "Text/Subset"
    sourceFile  := "src/ProGPU.Native/src/Text/Subset/progpu_native_sfnt_subset_tables.cpp"
    sourceLines := "L11-L28"
    summary     := "Restricting SFNT subset table count to < 4096 keeps searchRange strictly < 65536 (preventing u16 wrap to 0)." },
  { theoremName := "ProGpuLean.Text.sfnt_head_checksum_magic"
    subsystem   := "Text/Subset"
    sourceFile  := "src/ProGPU.Rust/src/font/native_subset/tables.rs"
    sourceLines := "L100-L125"
    summary     := "Computing head.checkSumAdjustment with zeroed field restores exact OpenType checksum magic 0xB1B0AFBA mod 2^32." },
  { theoremName := "ProGpuLean.Text.subset_preserves_notdef_at_zero"
    subsystem   := "Text/Subset"
    sourceFile  := "src/ProGPU.Native/src/Text/Subset/progpu_native_sfnt_subset_compact.cpp"
    sourceLines := "L1-L40"
    summary     := "GID compaction preserves .notdef at glyph index 0." },
  { theoremName := "ProGpuLean.DirectManaged.fonts_inter_slant_match_strictly_dominates_weight"
    subsystem   := "Text/Fonts"
    sourceFile  := "src/ProGPU.Fonts.Inter/InterFontFamily.cs"
    sourceLines := "L108-L126"
    summary     := "InterFontFamily 10000 slant penalty strictly dominates any [100,900] weight difference." },
  { theoremName := "ProGpuLean.DirectManaged.fonts_noto_symbols_precedes_cjk"
    subsystem   := "Text/Fonts"
    sourceFile  := "src/ProGPU.Fonts.Noto/NotoFontFamily.cs"
    sourceLines := "L32-L43"
    summary     := "NotoFontFamily registers Symbols fallback strictly before CJK JP with unique family names." },
  { theoremName := "ProGpuLean.DirectManaged.text_shaping_buffer_growth_bounded"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Text.Shaping/ShapingBuffer.cs"
    sourceLines := "L12-L70"
    summary     := "ShapingBuffer exponential growth satisfies req <= newCapacity <= maxGlyphCount." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_freetype_load_flags_injective_and_contains_common"
    subsystem   := "Rust/FreeType"
    sourceFile  := "src/ProGPU.Rust/freetype/src/lib.rs"
    sourceLines := "L52-L63"
    summary     := "FreeType OutlineTarget::load_flags is injective across all 4 variants and preserves common=32904 bits." }
]

end ProGpuLean.Registry
