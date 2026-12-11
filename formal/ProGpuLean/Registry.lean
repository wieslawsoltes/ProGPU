import ProGpuLean.Core.AbiLayout

/-!
  # ProGpuLean.Registry

  Canonical registry of all formally verified ProGPU laws, mapping each Lean 4
  theorem name directly to its Rust / WGSL / C++ source anchor.
-/

namespace ProGpuLean.Registry

private def lawsChunk0 : List LawEntry := [
  { theoremName := "ProGpuLean.Core.roundUp_ge"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/records.rs"
    sourceLines := "L1-L120"
    summary     := "WGSL roundUp(k, n) is always >= n for any positive alignment k." },
  { theoremName := "ProGpuLean.Core.roundUp_dvd"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/records.rs"
    sourceLines := "L1-L120"
    summary     := "WGSL roundUp(k, n) is always divisible by k." },
  { theoremName := "ProGpuLean.Core.roundUp_minimal"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/records.rs"
    sourceLines := "L1-L120"
    summary     := "WGSL roundUp(k, n) is the minimal multiple of k that is >= n." },
  { theoremName := "ProGpuLean.Core.roundUp_idempotent"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/records.rs"
    sourceLines := "L1-L120"
    summary     := "WGSL roundUp is idempotent." },
  { theoremName := "ProGpuLean.Core.layoutStruct_nonOverlapping"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/src/Backend/progpu_native_gpu_records.hpp"
    sourceLines := "L1-L260"
    summary     := "Universal WGSL/C struct layout engine places all fields at non-overlapping byte intervals." },
  { theoremName := "ProGpuLean.Core.layoutStruct_size_aligned"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/src/Backend/progpu_native_gpu_records.hpp"
    sourceLines := "L1-L260"
    summary     := "Every laid-out GPU struct has total size divisible by its maximum member alignment." },
  { theoremName := "ProGpuLean.Core.all_23_gpu_structs_abi_sizes"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/records.rs"
    sourceLines := "L1-L260"
    summary     := "Kernel-verified exact byte sizes for all 23 ProGPU Rust/C++/WGSL GPU structs." },
  { theoremName := "ProGpuLean.Core.gpuUniforms_field_offsets"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/records.rs"
    sourceLines := "L1-L60"
    summary     := "Exact field offsets of 224-byte GpuUniforms (including pad0@204 and renderOrigin@208)." },
  { theoremName := "ProGpuLean.Core.gpuSolidBox_clipFlags_offset_60"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeSolidBox.wgsl"
    sourceLines := "L1-L40"
    summary     := "GpuSolidBoxInstance packs clipFlags directly after vec3 params at byte offset 60." },
  { theoremName := "ProGpuLean.Core.solidBoxClipFlags_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeSolidBox.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuSolidBoxInstance.clipFlags bit-packing is a lossless round-trip within 31 bits." }
]

private def lawsChunk1 : List LawEntry := [
  { theoremName := "ProGpuLean.Core.strokeCapsFlags_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeStroke.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuStrokeInstance.capsFlags bit-packing is lossless across caps, aliased, and useMvp." },
  { theoremName := "ProGpuLean.Core.u16Pair_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/TextUpright.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuUprightGlyphInstance atlasXY/atlasWH 16-bit pair packing is lossless." },
  { theoremName := "ProGpuLean.Core.uprightStyle_roundtrip"
    subsystem   := "GPU ABI"
    sourceFile  := "src/ProGPU.Native/Shaders/TextUpright.wgsl"
    sourceLines := "L1-L60"
    summary     := "GpuUprightGlyphInstance.stylePacked packs 20-bit style index + 8-bit coverageTransfer losslessly." },
  { theoremName := "ProGpuLean.Shaders.dynamic_strides_at_256"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/mod.rs"
    sourceLines := "L3115-L3160"
    summary     := "At 256B min alignment, dynamic strides are 256B (MaskSampling 96B, Glyph 48B) and 512B (MaskChain 288B)." },
  { theoremName := "ProGpuLean.Shaders.slotOffset_aligned"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/mod.rs"
    sourceLines := "L3115-L3160"
    summary     := "Every dynamic uniform slot offset is divisible by max(min_uniform_buffer_offset_alignment, 256)." },
  { theoremName := "ProGpuLean.Shaders.dynamic_slots_disjoint"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/mod.rs"
    sourceLines := "L3115-L3160"
    summary     := "Distinct frame dynamic-offset uniform slots never overlap (commit bf6620750 safety proof)." },
  { theoremName := "ProGpuLean.Shaders.dynBuffer_flush_sound"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/mod.rs"
    sourceLines := "L3115-L3200"
    summary     := "Dynamic uniform buffer flush preserves generation-keyed bind-group validity and disjoint suffix writes." },
  { theoremName := "ProGpuLean.Shaders.engine_layouts_bindings_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/pipelines.rs"
    sourceLines := "L294-L541"
    summary     := "All core EngineLayouts bind-group slot tables have strictly unique binding indices." },
  { theoremName := "ProGpuLean.Shaders.linearizeTid_lt"
    subsystem   := "Shaders"
    sourceFile  := "eng/wgpu-hlsl/README.md"
    sourceLines := "L1-L35"
    summary     := "3D workgroup thread linearization tid = x + W*(y + H*z) always lies in [0, W*H*D)." },
  { theoremName := "ProGpuLean.Shaders.delinearize_linearize"
    subsystem   := "Shaders"
    sourceFile  := "eng/wgpu-hlsl/README.md"
    sourceLines := "L1-L35"
    summary     := "Workgroup thread linearization is a bijection between 3D local invocation IDs and [0, W*H*D)." }
]

private def lawsChunk2 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.hlsl_zero_init_exact_partition"
    subsystem   := "Shaders"
    sourceFile  := "eng/wgpu-hlsl/README.md"
    sourceLines := "L16-L35"
    summary     := "Distributed HLSL workgroup zero-initialization writes every array index by exactly one thread (race-free)." },
  { theoremName := "ProGpuLean.Shaders.pdSrcOver_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L270-L304"
    summary     := "Porter-Duff SrcOver universally preserves bounds and premultiplied invariant (rgb <= a <= 255)." },
  { theoremName := "ProGpuLean.Shaders.pdDstOver_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl"
    sourceLines := "L1-L120"
    summary     := "Porter-Duff DstOver universally preserves premultiplied invariant." },
  { theoremName := "ProGpuLean.Shaders.pdSrcIn_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl"
    sourceLines := "L1-L120"
    summary     := "Porter-Duff SrcIn universally preserves premultiplied invariant." },
  { theoremName := "ProGpuLean.Shaders.pdSrcOut_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl"
    sourceLines := "L1-L120"
    summary     := "Porter-Duff SrcOut universally preserves premultiplied invariant." },
  { theoremName := "ProGpuLean.Shaders.pdSrcOver_transparent_src"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L270-L304"
    summary     := "SrcOver with transparent source (0, 0) is the exact identity on any valid destination pixel." },
  { theoremName := "ProGpuLean.Shaders.pdSrcOver_opaque_src"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L270-L304"
    summary     := "SrcOver with opaque source (c, 255) equals source regardless of destination." },
  { theoremName := "ProGpuLean.Shaders.unpremultiplyClamped_in_unit"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl"
    sourceLines := "L206-L212"
    summary     := "Clamped unpremultiply universally lands inside [0, 1]^3 even for overbright inputs." },
  { theoremName := "ProGpuLean.Shaders.unpremultiply_agree_when_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/GroupBlend.wgsl"
    sourceLines := "L172-L175"
    summary     := "Clamped and unclamped unpremultiply agree identically on all valid premultiplied pixels (c <= a)." },
  { theoremName := "ProGpuLean.Shaders.unpremultiplyUnclamped_exceeds_unit_on_overbright"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl"
    sourceLines := "L206-L212"
    summary     := "Constructive counterexample proving why AdvancedBlend/GroupBlend unpremultiply must clamp to [0, 1]." }
]

private def lawsChunk3 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.arithmeticComposite_enforces_premul"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ArithmeticComposite.wgsl"
    sourceLines := "L1-L60"
    summary     := "ArithmeticComposite premultiplied enforcement guarantees rgb <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.rop3_standard_opcodes_exact"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/AdvancedBlend.wgsl"
    sourceLines := "L218-L235"
    summary     := "evaluate_rop3 matches exact Windows GDI truth tables for BLACKNESS..SRCPAINT across all 8 input bits." },
  { theoremName := "ProGpuLean.Shaders.gaussianBlur_recurrence_exact"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl"
    sourceLines := "L59-L72"
    summary     := "GaussianBlurHorizontal O(R) multiplicative recurrence satisfies E(k) = k^2 by induction." },
  { theoremName := "ProGpuLean.Shaders.glyphRgbFir5_preserves_constant"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl"
    sourceLines := "L16-L18"
    summary     := "glyph_rgb_fir5 (208/24/24 + 128)/256 preserves flat coverages identically." },
  { theoremName := "ProGpuLean.Shaders.glyphRgbFir5_bounds_and_no_overflow"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl"
    sourceLines := "L16-L18"
    summary     := "glyph_rgb_fir5 stays within [0, 255] with numerator <= 65408 (zero u32 overflow)." },
  { theoremName := "ProGpuLean.Shaders.glyphRgbFir5_monotone"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl"
    sourceLines := "L16-L18"
    summary     := "glyph_rgb_fir5 is monotone in all three coverage taps." },
  { theoremName := "ProGpuLean.Text.flags_codec_roundtrip_valid_domain"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/paint/placement.rs"
    sourceLines := "L225-L255"
    summary     := "placement::flags <-> TextGlyphGeometryCommon.wgsl round-trips losslessly when transfer == 0 or mode == Grayscale." },
  { theoremName := "ProGpuLean.Text.flags_codec_aliased_transfer_collision"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
    sourceLines := "L57-L78"
    summary     := "Constructive witness: unguarded Aliased + transfer=1 collides with colorGlyph=true, ClearType, useMvp=true." },
  { theoremName := "ProGpuLean.Text.flags_codec_guarded_always_safe"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/paint/placement.rs"
    sourceLines := "L225-L255"
    summary     := "Hardened placement::flags universally preserves (mvp, mode, color) across all inputs." },
  { theoremName := "ProGpuLean.Text.rgbTransfer_no_underflow"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/GlyphRgbComposite.wgsl"
    sourceLines := "L63-L68"
    summary     := "Valid non-zero RGB coverageTransfer lies in [14, 78], preventing negative exponent numerator." }
]

private def lawsChunk4 : List LawEntry := [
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
  { theoremName := "ProGpuLean.Text.barycentric_inverse_exact"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
    sourceLines := "L100-L220"
    summary     := "Certified physical coverage frame 2x2 adjugate recovers exact rational barycentric UVs." },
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
  { theoremName := "ProGpuLean.Text.maxRectsSplit_sound"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/path/managed_atlas/packing.rs"
    sourceLines := "L1-L180"
    summary     := "Every residual sub-rect from PathAtlas MaxRects::split is contained in free and disjoint from placed." },
  { theoremName := "ProGpuLean.Text.rectsIncompatible_symm"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/path/managed_atlas/packing.rs"
    sourceLines := "L280-L380"
    summary     := "PathAtlas pairwise bin incompatibility relation is symmetric." },
  { theoremName := "ProGpuLean.Text.scriptRange_pack_roundtrip"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Rust/src/text/unicode/script_properties.rs"
    sourceLines := "L1-L70"
    summary     := "script_properties u64 range packing [0..21)/[21..42)/[42..64) round-trips losslessly within 64 bits." }
]

private def lawsChunk5 : List LawEntry := [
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
  { theoremName := "ProGpuLean.Vector.halfplane_i32_no_overflow"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathRasterizerCommon.wgsl"
    sourceLines := "L206-L250"
    summary     := "Exact 1/16-grid i32 half-plane cross products stay <= 1,073,610,756 < i32::MAX (zero overflow)." }
]

private def lawsChunk6 : List LawEntry := [
  { theoremName := "ProGpuLean.Vector.halfplane_endpoint_reversal_negates_cross"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathRasterizerCommon.wgsl"
    sourceLines := "L206-L250"
    summary     := "Reversing a segment's endpoints exactly negates its half-plane cross product (winding antisymmetry)." },
  { theoremName := "ProGpuLean.Vector.boolOp_algebra_laws"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathRasterizer.wgsl"
    sourceLines := "L1-L120"
    summary     := "PathRasterizer Boolean VM operations satisfy commutativity, RevDiff duality, and De Morgan's law." },
  { theoremName := "ProGpuLean.Vector.tiled_backdrop_prefix_sum_exact"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathRasterizer.wgsl"
    sourceLines := "L120-L260"
    summary     := "Tiled workgroup tileBackdrop difference-array prefix sum recovers exact indicator w on [yMin, yMax)." },
  { theoremName := "ProGpuLean.Vector.affine_mul_identity_left"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/geometry.rs"
    sourceLines := "L10-L80"
    summary     := "2D Affine identity is a left identity under composition." },
  { theoremName := "ProGpuLean.Vector.affine_mul_identity_right"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/geometry.rs"
    sourceLines := "L10-L80"
    summary     := "2D Affine identity is a right identity under composition." },
  { theoremName := "ProGpuLean.Vector.affine_apply_mul"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/transform.rs"
    sourceLines := "L1-L90"
    summary     := "Applying composed 2D affine matrix (a * b) equals applying a then b." },
  { theoremName := "ProGpuLean.Vector.scissor_intersect_comm"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/scissor.rs"
    sourceLines := "L1-L90"
    summary     := "NativeScissor intersection is commutative." },
  { theoremName := "ProGpuLean.Vector.scissor_intersect_idem"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/scissor.rs"
    sourceLines := "L1-L90"
    summary     := "NativeScissor intersection is idempotent." },
  { theoremName := "ProGpuLean.Vector.scissor_intersect_shrinks"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/scissor.rs"
    sourceLines := "L1-L90"
    summary     := "NativeScissor intersection monotonically shrinks inside both operands." },
  { theoremName := "ProGpuLean.Vector.cursor_restore_after_save"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/state.rs"
    sourceLines := "L1-L120"
    summary     := "NativeStateCursor restore immediately after save recovers the exact saved state (depth < 64)." }
]

private def lawsChunk7 : List LawEntry := [
  { theoremName := "ProGpuLean.Vector.levelGrid_distinct_keys_strict_order"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/draw_bounds.rs"
    sourceLines := "L145-L320"
    summary     := "LevelGrid assigns strictly increasing levels to overlapping distinct-key draws (painter's-order soundness)." },
  { theoremName := "ProGpuLean.Vector.levelGrid_mixed_key_collision_witness"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/draw_bounds.rs"
    sourceLines := "L145-L250"
    summary     := "Documents sentinel precondition: passing key == MIXED_KEY (u32::MAX) breaks painter-order level bump." },
  { theoremName := "ProGpuLean.Vector.rangeUpload_single_covering_range_exact"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/range_upload.rs"
    sourceLines := "L1-L140"
    summary     := "Applying covering dirty upload ranges makes GPU mirror byte-for-byte identical to CPU buffer." },
  { theoremName := "ProGpuLean.Vector.align4_bounds_and_div"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/range_upload.rs"
    sourceLines := "L1-L140"
    summary     := "4-byte upload range alignment covers [lo, hi) with 4-byte-aligned offset and length." }
]

private def lawsChunk8 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.w3c_separable_commutative"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L50-L150"
    summary     := "W3C separable blends (Multiply, Screen, Darken, Lighten, Difference, Exclusion) are strictly commutative." },
  { theoremName := "ProGpuLean.Shaders.w3c_separable_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L50-L150"
    summary     := "All 6 W3C separable blend modes preserve the [0, 255] unit channel interval without overflow." },
  { theoremName := "ProGpuLean.Shaders.w3c_multiply_screen_identities"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageBlend.wgsl"
    sourceLines := "L50-L150"
    summary     := "Multiply and Screen satisfy exact white/black identity and annihilator laws on [0, 255]." },
  { theoremName := "ProGpuLean.Vector.bvh_aabb_union_sound"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl"
    sourceLines := "L1-L120"
    summary     := "BVH AABB union containment soundness proves hierarchical culling never drops a true hit." }
]

private def lawsChunk9 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.shadowPack_roundtrip"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ShadowBlurHorizontal.wgsl"
    sourceLines := "L1-L65"
    summary     := "ShadowBlur 4-lane RGBA8 packing (x/4, x%4) is an exact round-trip bijection." },
  { theoremName := "ProGpuLean.Shaders.morphDilate_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/Morphology.wgsl"
    sourceLines := "L1-L38"
    summary     := "Morphology dilate (componentwise max) universally preserves premultiplied alpha invariant c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.morphErode_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/Morphology.wgsl"
    sourceLines := "L1-L38"
    summary     := "Morphology erode (componentwise min) universally preserves premultiplied alpha invariant c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.morph_erode_le_self_le_dilate"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/Morphology.wgsl"
    sourceLines := "L1-L38"
    summary     := "Morphology satisfies exact lattice sandwich ordering erode <= center <= dilate." },
  { theoremName := "ProGpuLean.Shaders.layerEffect_clamped_lights_in_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/LayerEffects.wgsl"
    sourceLines := "L340-L363"
    summary     := "Clamping LayerEffects light count to 8 guarantees zero OOB reads past block[88]." },
  { theoremName := "ProGpuLean.Shaders.layerEffect_unclamped_lights_oob"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/LayerEffects.wgsl"
    sourceLines := "L340-L346"
    summary     := "Bug witness: unclamped light count 9 overflows LayerEffects uniform block[88] (end = 96)." },
  { theoremName := "ProGpuLean.Shaders.convBlockIndex_344_in_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeLayerEffectConvolution.wgsl"
    sourceLines := "L1-L40"
    summary     := "Convolution kernel tap index < 344 always indexes strictly inside uniform block[88]." },
  { theoremName := "ProGpuLean.Shaders.colorTableIndex_in_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ColorTable.wgsl"
    sourceLines := "L12-L36"
    summary     := "ColorTable 4x256 LUT lookup always lands strictly inside [0, 1024)." },
  { theoremName := "ProGpuLean.Shaders.colorTableIndex_channels_disjoint"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ColorTable.wgsl"
    sourceLines := "L12-L36"
    summary     := "Distinct RGBA channels map to disjoint 256-entry slices of ColorTable LUT." },
  { theoremName := "ProGpuLean.Shaders.overdrawBucket_in_palette"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/OverdrawColorFilter.wgsl"
    sourceLines := "L1-L52"
    summary     := "OverdrawColorFilter maps non-zero overdraw counts strictly into palette indices [0, 6)." }
]

private def lawsChunk10 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.tileAddress_in_bounds"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/MatrixConvolution.wgsl"
    sourceLines := "L31-L52"
    summary     := "All four MatrixConvolution tile modes (Clamp, Repeat, Mirror, Decal) only yield in-bounds indices < size." },
  { theoremName := "ProGpuLean.Shaders.dispOffset_neutral"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/DisplacementMap.wgsl"
    sourceLines := "L17-L63"
    summary     := "DisplacementMap neutral 0.5 channel value produces exact zero pixel displacement." },
  { theoremName := "ProGpuLean.Shaders.dropShadow_buggy_div_zero_on_negative_radius"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/DropShadow.wgsl"
    sourceLines := "L27-L41"
    summary     := "Bug witness: negative blurRadius causes 0 loop iterations and count = 0 division by zero." },
  { theoremName := "ProGpuLean.Shaders.dropShadow_fixed_always_positive"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/DropShadow.wgsl"
    sourceLines := "L27-L41"
    summary     := "Clamping DropShadow blurRadius >= 0 guarantees positive tap count >= 1 (never div-by-0)." },
  { theoremName := "ProGpuLean.Shaders.imageLighting_buggy_pow_zero_zero"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageLighting.wgsl"
    sourceLines := "L49-L52"
    summary     := "Bug witness: eager WGSL select evaluates pow(0, 0) UB outside spotlight cone when spotExponent <= 0." },
  { theoremName := "ProGpuLean.Shaders.imageLighting_fixed_always_safe"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/ImageLighting.wgsl"
    sourceLines := "L49-L52"
    summary     := "Branched spotlight attenuation only invokes pow on strictly positive bases (100% UB-free)." },
  { theoremName := "ProGpuLean.Shaders.backdropMaterial_13tap_weights_unity"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/BackdropMaterial.wgsl"
    sourceLines := "L1-L90"
    summary     := "BackdropMaterial 13-tap blur ring weights sum exactly to 1.0." },
  { theoremName := "ProGpuLean.Shaders.boxBlur_avg_preserves_premul"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl"
    sourceLines := "L40-L50"
    summary     := "Box/Gaussian averaging over valid premultiplied samples preserves c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.clamped_premul_always_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/TextureLayerCompositor.wgsl"
    sourceLines := "L1-L95"
    summary     := "Clamping RGB and alpha to [0, 255] before premultiplying always produces valid premultiplied pixels." },
  { theoremName := "ProGpuLean.Shaders.halfPlaneCross_no_i32_overflow"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathRasterizerCommon.wgsl"
    sourceLines := "L224-L228"
    summary     := "Clamping fixed-point coordinates to [-16383, 16383] proves exact i32 half-plane cross products never overflow." }
]

private def lawsChunk11 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.unclamped_halfPlaneCross_overflows_i32"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathRasterizer.wgsl"
    sourceLines := "L772-L809"
    summary     := "Counterexample: unclamped tiled path coordinates overflow signed 32-bit half-plane multiplication." },
  { theoremName := "ProGpuLean.Shaders.fillRules_orientation_invariant"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathSignedWindingEvaluate.wgsl"
    sourceLines := "L1-L201"
    summary     := "Both NonZero and EvenOdd fill rules are invariant under contour orientation reversal (w -> -w)." },
  { theoremName := "ProGpuLean.Shaders.evenOdd_implies_nonZero"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Backend/Shaders/PathOpRecordFinalizer.wgsl"
    sourceLines := "L1-L64"
    summary     := "Every point inside under EvenOdd winding is also inside under NonZero winding." },
  { theoremName := "ProGpuLean.Shaders.clipComposeAlpha_bounded"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/ClipCompose.wgsl"
    sourceLines := "L1-L96"
    summary     := "ClipCompose intersect and difference mask operations are monotonically bounded in [0, prev] <= 255." },
  { theoremName := "ProGpuLean.Shaders.clipComposeWord_roundtrip"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/ClipCompose.wgsl"
    sourceLines := "L1-L96"
    summary     := "ClipCompose 16-bit packed operation flags + sourceOrigin round-trip losslessly." },
  { theoremName := "ProGpuLean.Shaders.clipRange_roundtrip"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeAnalyticClipCommon.wgsl"
    sourceLines := "L1-L100"
    summary     := "NativeAnalyticClipCommon 24-bit base + 8-bit count clipPacked encoding round-trips losslessly." },
  { theoremName := "ProGpuLean.Shaders.scatter_byte_bijection"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/NativePathScatter.wgsl"
    sourceLines := "L1-L60"
    summary     := "NativePathScatter R8 coverage word/shift unpacking is a bijection with shift <= 24." },
  { theoremName := "ProGpuLean.Shaders.intervalOverlapCov_le_min"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl"
    sourceLines := "L115-L130"
    summary     := "True 1D interval overlap coverage clamp(cL + cR - 1, 0, 1) is always <= min(cL, cR)." },
  { theoremName := "ProGpuLean.Shaders.monotoneArea_min_overestimates_subpixel_sliver"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeMonotoneArea.wgsl"
    sourceLines := "L115-L130"
    summary     := "Counterexample: min(cLeft, cRight) overestimates subpixel sliver coverage by 3x vs interval overlap." },
  { theoremName := "ProGpuLean.Shaders.hitTestReadback_bounds"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Native/Shaders/HitTestReadback.wgsl"
    sourceLines := "L1-L40"
    summary     := "HitTestReadback maps 130 RGBA32U texels strictly within 65 HitTestResult entries." }
]

private def lawsChunk12 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.gpuHitTesting_ellipses_may_intersect_false_negative"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl"
    sourceLines := "L503-L513"
    summary     := "Bug witness: ellipses_may_intersect falsely rejects intersecting perpendicular ellipses (10,1) and (1,10)." },
  { theoremName := "ProGpuLean.Shaders.gpuHitTesting_endpoint_cap_rejects_u_shape"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Vector/Shaders/GpuHitTesting.wgsl"
    sourceLines := "L1603-L1658"
    summary     := "Bug witness: point_passes_path_endpoint_caps falsely rejects interior segments of U-shaped flat-capped strokes." },
  { theoremName := "ProGpuLean.Shaders.r8unorm_dstAlpha_breaks_all_6_modes"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Rust/src/renderer/bounded_mask/pipeline.rs"
    sourceLines := "L142-L146"
    summary     := "Bug proof: R8Unorm DstAlpha===1 breaks all 6 DstAlpha-dependent Porter-Duff blend modes." },
  { theoremName := "ProGpuLean.Shaders.gradientSpread_in_unit"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl"
    sourceLines := "L35-L53"
    summary     := "All 5 gradient spread modes (Pad, Reflect, Repeat, Decal, Clamp) produce coordinates in [0, 1]." },
  { theoremName := "ProGpuLean.Shaders.gdiHatchCoord_lt8"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl"
    sourceLines := "L779-L789"
    summary     := "Signed-safe 8x8 GDI hatch bitmask coordinate wrapping always lands in [0, 8)." },
  { theoremName := "ProGpuLean.Shaders.segLenSq_zero_iff"
    subsystem   := "Vector"
    sourceFile  := "src/ProGPU.Compute/Shaders/Wavefront.wgsl"
    sourceLines := "L260-L265"
    summary     := "Wavefront segment squared length is zero iff endpoints coincide (exact zero-div precondition)." },
  { theoremName := "ProGpuLean.Shaders.glyph8x8Quantize_monotone"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/GlyphRasterizer.wgsl"
    sourceLines := "L1-L405"
    summary     := "GlyphRasterizer 8x8 supersampling quantization (255/64) is monotone and bounded in [0, 255]." },
  { theoremName := "ProGpuLean.Shaders.retainedGlyph_eager_cbrt_always_ub"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Scene/Shaders/RetainedGlyph.wgsl"
    sourceLines := "L213-L215"
    summary     := "Bug proof: eager WGSL select(pow(v,1/3), -pow(-v,1/3)) triggers negative/zero pow UB for every v." },
  { theoremName := "ProGpuLean.Shaders.retainedGlyph_branched_cbrt_always_safe"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Scene/Shaders/RetainedGlyph.wgsl"
    sourceLines := "L213-L215"
    summary     := "Fixed branched signed_cbrt only passes strictly positive bases to pow (100% UB-free)." },
  { theoremName := "ProGpuLean.Shaders.binaryGlyph_dual_load_covers_512"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/BinaryGlyphRasterizer.wgsl"
    sourceLines := "L130-L160"
    summary     := "BinaryGlyphRasterizer @workgroup_size(256) dual loads cover all 512 workgroup event slots without OOB." }
]

private def lawsChunk13 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.rgbSubpixelBlend_bounded"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/GlyphRgbComposite.wgsl"
    sourceLines := "L1-L101"
    summary     := "GlyphRgbComposite byte-quantized per-channel subpixel blend preserves [0, 255] and constant colors." },
  { theoremName := "ProGpuLean.Shaders.text_fs_main_chain_buggy_violates_uniformity"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/Text.wgsl"
    sourceLines := "L80-L87"
    summary     := "Bug witness: discarding before text_fs_main_with_mask_alpha violates WGSL derivative uniformity." },
  { theoremName := "ProGpuLean.Shaders.text_fs_main_chain_fixed_uniform"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Backend/Shaders/Text.wgsl"
    sourceLines := "L80-L87"
    summary     := "Fixed Text.wgsl fs_main_chain evaluates derivatives before conditional discard (uniform)." },
  { theoremName := "ProGpuLean.Shaders.opentype_glyphState_pack_roundtrip"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L216-L243"
    summary     := "OpenTypeShaping GlyphState 3-field ligature/multiple bitfield packing is a lossless 32-bit bijection." },
  { theoremName := "ProGpuLean.Shaders.hangul_compose_decompose_roundtrip"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L1771-L1789"
    summary     := "OpenTypeShaping Hangul algorithmic composition/decomposition is a bijection on 19x21x28 = 11172 syllables." },
  { theoremName := "ProGpuLean.Shaders.opentype_minstd_u32_overflow_bug"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L3252-L3255"
    summary     := "Bug witness: (state * 48271u) % 2147483647u overflows u32 and diverges from true MINSTD." },
  { theoremName := "ProGpuLean.Shaders.minstdSchrage_no_u32_overflow"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L3252-L3255"
    summary     := "Schrage's 32-bit MINSTD intermediates (48271*(s%44488) and 3399*(s/44488)) stay strictly < 2^31-1." },
  { theoremName := "ProGpuLean.Shaders.minstdSchrage_exact"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"
    sourceLines := "L3252-L3255"
    summary     := "Schrage's 32-bit MINSTD method equals exact mathematical (s * 48271) mod (2^31 - 1) for all 1 <= s < m." },
  { theoremName := "ProGpuLean.Shaders.mipTargetSize_pos"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/MipGenerator.wgsl"
    sourceLines := "L1-L30"
    summary     := "MipGenerator targetSize = max(1, sourceSize/2) is always >= 1 (div-by-0 free)." },
  { theoremName := "ProGpuLean.Shaders.catmullRom_partition_of_unity"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
    sourceLines := "L23-L42"
    summary     := "Catmull-Rom 4-tap cubic filter weights form an exact partition of unity (sum identically = 1)." }
]

private def lawsChunk14 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.catmullRom_outer_lobe_negative"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
    sourceLines := "L105-L244"
    summary     := "Proves Catmull-Rom outer lobe is negative at f=0.5, requiring clamped unpremultiply before sqrt blends." },
  { theoremName := "ProGpuLean.Shaders.bt709_luma_weights_sum_unity"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/Nv12GpuProcessor.wgsl"
    sourceLines := "L42-L83"
    summary     := "Nv12GpuProcessor ITU-R BT.709 luma weights (0.2126 + 0.7152 + 0.0722) sum exactly to 1.0." },
  { theoremName := "ProGpuLean.Shaders.projectiveQ_buggy_flips_sign_when_negative"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeTextureRetainedUnmasked.wgsl"
    sourceLines := "L49-L241"
    summary     := "Bug witness: dividing signed texCoord*q by abs(q) flips UV sign whenever projectiveQ < 0." },
  { theoremName := "ProGpuLean.Shaders.projectiveQ_fixed_exact"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeTextureRetainedUnmasked.wgsl"
    sourceLines := "L49-L241"
    summary     := "Sign-preserving projective division recovers exact UVs for every non-zero projectiveQ." },
  { theoremName := "ProGpuLean.Shaders.chartScatter_buggy_smoothstep_ub_on_zero_fwidth"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/ChartScatter.wgsl"
    sourceLines := "L60-L62"
    summary     := "Bug witness: smoothstep(0, fwidth(dist), dist) triggers WGSL UB when fwidth(dist) = 0." },
  { theoremName := "ProGpuLean.Shaders.chartScatter_fixed_smoothstep_always_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/ChartScatter.wgsl"
    sourceLines := "L60-L62"
    summary     := "Guarding high = max(fwidth(dist), eps) ensures smoothstep(0, high, dist) always satisfies low < high." },
  { theoremName := "ProGpuLean.Shaders.dxNativeBinding_injective"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.DirectX/ProGpuDirectXNativeBindingMap.cs"
    sourceLines := "L11-L53"
    summary     := "DirectX-to-WGSL binding map is globally injective across all 4 stages x 4 resource kinds under slot limits." },
  { theoremName := "ProGpuLean.Shaders.dxNativeBinding_overflow_collides"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.DirectX/ProGpuDirectXNativeBindingMap.cs"
    sourceLines := "L11-L53"
    summary     := "Counterexample: unchecked CBV slot 64 collides with SRV slot 0 (@binding(64))." },
  { theoremName := "ProGpuLean.Shaders.browserMediaComposition_premul_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Browser/Shaders/BrowserMediaComposition.wgsl"
    sourceLines := "L1-L60"
    summary     := "BrowserMediaComposition clamped affine filter + premultiplication always satisfies c <= a <= 255." },
  { theoremName := "ProGpuLean.Shaders.rtSafeDir_buggy_flips_negative_sign"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L160-L165"
    summary     := "Bug witness: RayTracingComputeBvh safe_dir flips tiny negative ray directions to +1e-8." }
]

private def lawsChunk15 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.rtSafeDir_fixed_nonzero_and_sign_preserving"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L160-L165"
    summary     := "Fixed sign-preserving safe_dir is always non-zero and preserves ray direction sign." },
  { theoremName := "ProGpuLean.Shaders.slabIntersect_sound"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L165-L215"
    summary     := "Ray-AABB slab interval intersection is sound and monotone." },
  { theoremName := "ProGpuLean.Shaders.bvh_push2_requires_sp_le_30"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    sourceLines := "L206-L212"
    summary     := "Pushing 2 BVH child nodes onto a 32-entry stack requires sp < 31 to prevent dropping children." },
  { theoremName := "ProGpuLean.Shaders.mesh3d_dash_divisor_pos"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/Mesh3DEdges.wgsl"
    sourceLines := "L224-L226"
    summary     := "Checking gap > 0 guarantees dash + gap > 0 before occluded dash modulo division." },
  { theoremName := "ProGpuLean.Shaders.specular_zero_on_backface"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/Mesh3DSolid.wgsl"
    sourceLines := "L175-L185"
    summary     := "Back-face specular guard forces zero highlight whenever dot(N, L) <= 0." },
  { theoremName := "ProGpuLean.Shaders.native3d_shading_mode_bounded"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/Native3D.wgsl"
    sourceLines := "L850-L921"
    summary     := "Native3D CAD shading modes partition cleanly into 7 distinct modes [0..6]." },
  { theoremName := "ProGpuLean.Shaders.wpf_constant_index_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl"
    sourceLines := "L1-L50"
    summary     := "D3D9 bytecode constant registers stay strictly within the 32-slot uniform array." },
  { theoremName := "ProGpuLean.Shaders.wpf_sample_clamp_valid_iff"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/WpfBytecodeSampleEffect.wgsl"
    sourceLines := "L55-L60"
    summary     := "Half-texel sample clamping [0.5, extent - 0.5] is well-defined iff extent >= 1.0." },
  { theoremName := "ProGpuLean.Shaders.wrapperPremul_buggy_violates_invariant"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/WpfEffectPremultipliedWrapper.wgsl"
    sourceLines := "L1-L20"
    summary     := "Bug witness: clamping RGB and A independently without min(rgb, a) breaks premultiplied alpha." },
  { theoremName := "ProGpuLean.Shaders.wrapperPremul_fixed_always_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/ShaderToyPremultipliedWrapper.wgsl"
    sourceLines := "L1-L20"
    summary     := "Clamping RGB to [0, a] inside premultiplied wrappers universally guarantees c <= a <= 255." }
]

private def lawsChunk16 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.wpfStraightToPremul_always_valid"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Scene/Shaders/WpfEffectStraightToPremultipliedWrapper.wgsl"
    sourceLines := "L1-L20"
    summary     := "WpfEffectStraightToPremultipliedWrapper always produces valid premultiplied outputs." },
  { theoremName := "ProGpuLean.Shaders.cosmicWaves_smoothstep_bug_and_fix"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Samples/Shaders/CosmicWaves.wgsl"
    sourceLines := "L18-L19"
    summary     := "Proves smoothstep(60, 58) is WGSL UB and 1 - smoothstep(58, 60) is strictly valid." },
  { theoremName := "ProGpuLean.Shaders.raymarch_bounded_steps"
    subsystem   := "Shaders"
    sourceFile  := "src/ProGPU.Samples/Shaders/RaymarchedTorus.wgsl"
    sourceLines := "L1-L70"
    summary     := "RaymarchedTorus sphere-tracing loop terminates within 80 bounded steps." },
  { theoremName := "ProGpuLean.Shaders.binaryGlyphVisitTrace_lane_bounds"
    subsystem   := "Text"
    sourceFile  := "src/ProGPU.Tests/Shaders/BinaryGlyphVisitTrace.wgsl"
    sourceLines := "L1-L40"
    summary     := "BinaryGlyphVisitTrace caps visits at < 70 so 2-word records stay strictly within the 143-word lane stride." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_count"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Shaders/ShaderCatalog.lean"
    sourceLines := "L1-L227"
    summary     := "100% ProGPU shader catalog enumerates all 135 shaders (133 shader files + 2 inline generators)." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_unique_paths"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Shaders/ShaderCatalog.lean"
    sourceLines := "L1-L227"
    summary     := "All 135 entries in the ProGPU shader catalog have strictly unique paths." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_wgpu_limits"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Shaders/ShaderCatalog.lean"
    sourceLines := "L1-L227"
    summary     := "All 135 ProGPU shaders satisfy WebGPU bind-group (< 4), workgroup (<= 256), and non-empty law invariants." },
  { theoremName := "ProGpuLean.Shaders.progpu_shader_catalog_family_partition"
    subsystem   := "Shaders"
    sourceFile  := "formal/ProGpuLean/Shaders/ShaderCatalog.lean"
    sourceLines := "L1-L227"
    summary     := "All 135 ProGPU shaders partition cleanly across 6 proof families (13 + 21 + 26 + 14 + 29 + 32 = 135)." }
]

def allLaws : List LawEntry :=
  lawsChunk0 ++
  lawsChunk1 ++
  lawsChunk2 ++
  lawsChunk3 ++
  lawsChunk4 ++
  lawsChunk5 ++
  lawsChunk6 ++
  lawsChunk7 ++
  lawsChunk8 ++
  lawsChunk9 ++
  lawsChunk10 ++
  lawsChunk11 ++
  lawsChunk12 ++
  lawsChunk13 ++
  lawsChunk14 ++
  lawsChunk15 ++
  lawsChunk16

end ProGpuLean.Registry
