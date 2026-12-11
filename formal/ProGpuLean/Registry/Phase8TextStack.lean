import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase8TextStack : List LawEntry := [
  { theoremName := "ProGpuLean.NativeText.Font.binary_glyph_descriptor_masks_disjoint_and_max_256"
    subsystem   := "Native C++ Text"
    sourceFile  := "src/ProGPU.Native/src/Text/Font/progpu_native_binary_glyph_contract.hpp"
    sourceLines := "L10-L65"
    summary     := "Native binary glyph descriptor bitmasks {7, 256, 512, 20774912} are pairwise disjoint and outline segment count is bounded by 256." },
  { theoremName := "ProGpuLean.NativeText.Interop.owned_output_range_overlaps_symmetric_and_exact"
    subsystem   := "Native C++ Text"
    sourceFile  := "src/ProGPU.Native/src/Text/Interop/progpu_native_owned_allocation_internal.hpp"
    sourceLines := "L12-L36"
    summary     := "Native owned_output_range::overlaps is symmetric, false on empty spans, and equivalent to non-empty half-open interval intersection." },
  { theoremName := "ProGpuLean.NativeText.Unicode.unicode_pair_bsearch_midpoint_in_bounds"
    subsystem   := "Native C++ Text"
    sourceFile  := "src/ProGPU.Native/src/Text/Unicode/progpu_native_unicode_directional.cpp"
    sourceLines := "L17-L34"
    summary     := "Unicode directional pair binary search midpoint low+(high-low)/2 guarantees in-bounds pair offset 2*mid+1 < pairs_len and strict interval shrink." },
  { theoremName := "ProGpuLean.NativeText.Metadata.sfnt_os2_head_weight_width_clamp_and_italic_mono"
    subsystem   := "Native C++ Text"
    sourceFile  := "src/ProGPU.Native/src/Text/Metadata/progpu_native_sfnt_metadata.cpp"
    sourceLines := "L21-L46"
    summary     := "SFNT OS/2 and head metadata extraction clamps weight in [1,1000], width in [1,9], and preserves italic monotonicity under OR." },
  { theoremName := "ProGpuLean.ManagedText.Bidi.bidi_paragraph_all_even_levels_skip_reorder"
    subsystem   := "Managed Text"
    sourceFile  := "src/ProGPU.Text/Bidi/BidiParagraph.cs"
    sourceLines := "L152-L183"
    summary     := "Managed BidiParagraph L2 reorder skips visual permutation iff all embedding levels are even and otherwise reverses in-bounds subranges preserving length." },
  { theoremName := "ProGpuLean.ManagedText.Properties.text_assembly_internals_visible_to_7_friends"
    subsystem   := "Managed Text"
    sourceFile  := "src/ProGPU.Text/Properties/AssemblyInfo.cs"
    sourceLines := "L3-L57"
    summary     := "ProGPU.Text InternalsVisibleTo whitelist grants access exclusively to 7 pairwise-distinct strong-named friend assemblies." },
  { theoremName := "ProGpuLean.Font.ManagedFont.vorg_table_count_guard_implies_record_in_bounds"
    subsystem   := "Rust Font"
    sourceFile  := "src/ProGPU.Rust/src/font/managed_font/metrics.rs"
    sourceLines := "L135-L160"
    summary     := "VORG table header guard count <= (len - 8) / 4 guarantees overflow-free in-bounds 4-byte record access 8 + mid*4 + 4 <= len." },
  { theoremName := "ProGpuLean.Font.Cff.cff_fdselect_upper_bound_index_safe"
    subsystem   := "Rust Font"
    sourceFile  := "src/ProGPU.Rust/src/font/cff/fd_select.rs"
    sourceLines := "L110-L185"
    summary     := "CFF FDSelect upper-bound lookup on a valid range partition starting at 0 with >=1 range yields index low-1 < ranges without underflow." },
  { theoremName := "ProGpuLean.Font.ItemVariation.vvar_delta_index_map_bitfield_split_roundtrip"
    subsystem   := "Rust Font"
    sourceFile  := "src/ProGPU.Rust/src/font/item_variation/vertical.rs"
    sourceLines := "L5-L68"
    summary     := "VVAR DeltaSetIndexMap bitfield split (packed >>> bits, packed &&& ((1 <<< bits) - 1)) satisfies inner < 2^bits and exact reconstruction." },
  { theoremName := "ProGpuLean.Font.ManagedVariations.delta_index_map_header_width_and_clamp_bounds"
    subsystem   := "Rust Font"
    sourceFile  := "src/ProGPU.Rust/src/font/managed_variations/parse.rs"
    sourceLines := "L102-L147"
    summary     := "DeltaSetIndexMap header byte-count lies in [1,4], inner bit-width lies in [1,16], and clamped lookup stays strictly in bounds." },
  { theoremName := "ProGpuLean.Font.Resident.sfnt_search_range_identity_and_simd_checksum_comm"
    subsystem   := "Rust Font"
    sourceFile  := "src/ProGPU.Rust/src/font/resident/extract.rs"
    sourceLines := "L362-L431"
    summary     := "Resident SFNT builder preserves searchRange+rangeShift=16*n, 4B alignment, and u32x4 SIMD vs scalar checksum equivalence mod 2^32." },
  { theoremName := "ProGpuLean.Font.Composite.composite_variation_phantom_capacity_and_topology"
    subsystem   := "Rust Font"
    sourceFile  := "src/ProGPU.Rust/src/font/composite/varied.rs"
    sourceLines := "L56-L169"
    summary     := "Composite glyph variation adds 4 phantom points monotonically and publishes only when point and segment counts match topology." },
  { theoremName := "ProGpuLean.Text.NativeFontCatalog.font_catalog_lex_distance_zero_iff_exact"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/native_font_catalog/matching.rs"
    sourceLines := "L6-L28"
    summary     := "Font matching distance slant*10000 + |dWidth|*1000 + |dWeight| is a strict lexicographic metric with distance=0 iff exact match." },
  { theoremName := "ProGpuLean.Text.FontManager.metadata_reader_checked_bounds_equiv"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/font_manager/metadata.rs"
    sourceLines := "L27-L38"
    summary     := "MetadataReader overflow-free guard (offset <= length && len <= length - offset) is equivalent to offset + len <= length." },
  { theoremName := "ProGpuLean.Text.Hinting.hinted_font_cache_fifo_cursor_and_cap16"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/hinting/cache.rs"
    sourceLines := "L40-L103"
    summary     := "NativeHintedFontCache (CAPACITY=16) preserves cursor < 16 and live_entries <= 16 across circular FIFO insertions." },
  { theoremName := "ProGpuLean.Text.LayoutSub.find_grapheme_err_index_no_underflow"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/layout/edit.rs"
    sourceLines := "L243-L251"
    summary     := "Grapheme boundary binary search with 0 <= pos < last guarantees insertion index >= 1 (no underflow) and g + 1 < len." },
  { theoremName := "ProGpuLean.Text.NativeAtlas.quarter_pixel_phase_carry_conserves_pos"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/native_atlas/placement.rs"
    sourceLines := "L99-L111"
    summary     := "Quarter-pixel phase carry normalizes rounded in [0,4] to phase < 4 while conserving 4*integer + phase." },
  { theoremName := "ProGpuLean.Text.FontPolicy.unhinted_scan_mask_preserves_guard_bit_0x100"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/font_policy/scan.rs"
    sourceLines := "L7-L142"
    summary     := "UNHINTED_SCAN_MASK = 7 | 0x200 | (0x38 << 16) is disjoint from guard bit 0x100, so masked splice preserves 0x100." },
  { theoremName := "ProGpuLean.Text.NativeColor.color_path_cache_cap_4096_and_phase_128"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/native_color/layers.rs"
    sourceLines := "L38-L76"
    summary     := "Color glyph path cache clear-at-4096 maintains len <= 4096 after insert and 1/128-phase quantization stays in [0,127]." },
  { theoremName := "ProGpuLean.Text.NativeDesignGeometry.design_outline_decoder_priority_total"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/native_design_geometry/outline.rs"
    sourceLines := "L34-L68"
    summary     := "NativeDesignOutline deterministically prioritizes TrueType (varied if gvar+nonzero) over CFF1 over CFF2 over Unsupported." },
  { theoremName := "ProGpuLean.Text.Preparation.gsub_script_list_6b_records_disjoint"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/preparation/script.rs"
    sourceLines := "L13-L149"
    summary     := "GSUB ScriptList record offsets start + 2 + i*6 are strictly increasing and pairwise disjoint 6-byte slices." },
  { theoremName := "ProGpuLean.Text.Typeface.font_style_request_normalized_idempotent"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/typeface/style.rs"
    sourceLines := "L131-L151"
    summary     := "FontStyleRequest::normalized maps (0,0) to (400,5), clamps weight in [1,1000] and width in [1,9], and is idempotent." },
  { theoremName := "ProGpuLean.Text.CanvasFont.canvas_font_utf16_surrogate_decode_bijection"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/canvas_font/encoding.rs"
    sourceLines := "L35-L79"
    summary     := "UTF-16 surrogate pair decoding maps [0xD800,0xDBFF]x[0xDC00,0xDFFF] bijectively onto supplementary scalars [0x10000,0x10FFFF]." },
  { theoremName := "ProGpuLean.Text.HintedReplay.hinted_replay_shader_flag_packing_injective"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/hinted_replay/resolve.rs"
    sourceLines := "L138-L144"
    summary     := "Hinted replay flag encoding base + 16*enc with base in {-2,-1,0,1} is strictly injective." },
  { theoremName := "ProGpuLean.Text.ManagedPipeline.managed_pipeline_cluster_monotonicity_reverse"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/managed_pipeline/position.rs"
    sourceLines := "L142-L151"
    summary     := "Local adjacent cluster monotonicity predicate (a != b -> (a < b) = forward) reverses direction cleanly across LTR/RTL flip." },
  { theoremName := "ProGpuLean.Text.HintedSource.hinted_source_line_span_partition_exact"
    subsystem   := "Rust Text"
    sourceFile  := "src/ProGPU.Rust/src/text/hinted_source/geometry.rs"
    sourceLines := "L349-L368"
    summary     := "Hinted source layout validation enforces contiguous non-empty line glyph spans covering [0, fitted) with no gaps or overflow." }
]

end ProGpuLean.Registry
