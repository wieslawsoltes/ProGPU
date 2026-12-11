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

private def lawsChunk17 : List LawEntry := [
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
    summary     := "Assigning merged cluster across the full closed range [dest..=idx] preserves MonotoneCharacters cluster monotonicity." }
]

private def lawsChunk18 : List LawEntry := [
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
    summary     := "OpenType GPOS CursivePos exitAnchorOffset == 0 yields noMatch (not invalidFace) for right-joining-only Arabic glyphs." },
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
  { theoremName := "ProGpuLean.Text.lookup_plan_preserves_required"
    subsystem   := "Text/Compute"
    sourceFile  := "src/ProGPU.Compute/GpuOpenTypeLookupPlanCompiler.cs"
    sourceLines := "L233-L285"
    summary     := "Merging shared lookup indices in GpuOpenTypeLookupPlanCompiler preserves LangSys required=true status." },
  { theoremName := "ProGpuLean.Text.lookup_plan_preserves_global"
    subsystem   := "Text/Compute"
    sourceFile  := "src/ProGPU.Compute/GpuOpenTypeLookupPlanCompiler.cs"
    sourceLines := "L270-L285"
    summary     := "Merging shared lookup indices preserves global feature scope against ranged feature overwrites." },
  { theoremName := "ProGpuLean.Text.layout_ellipsis_fits_capacity"
    subsystem   := "Text/Layout"
    sourceFile  := "src/ProGPU.Rust/src/text/native_layout/scan.rs"
    sourceLines := "L330-L345"
    summary     := "Reserving glyph_capacity = glyphCount + 1 when trimming is enabled guarantees synthetic ellipsis never overflows output.glyphs." },
  { theoremName := "ProGpuLean.Text.selection_count_eq_emit_length"
    subsystem   := "Text/Paragraph"
    sourceFile  := "src/ProGPU.Rust/src/text/native_paragraph/interaction.rs"
    sourceLines := "L395-L450"
    summary     := "Shared selection merge predicate guarantees Pass-1 selection_count equals Pass-2 emitted rectangle count identically." }
]

private def lawsChunk19 : List LawEntry := [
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
  { theoremName := "ProGpuLean.Text.tom_safe_shift_in_bounds"
    subsystem   := "Text/WinUI"
    sourceFile  := "src/ProGPU.WinUI/Text/RichEditTextRange.cs"
    sourceLines := "L260-L405"
    summary     := "Overflow-free TOM position shifting clamps MinUnitCount/MaxUnitCount safely to [0, storyLen]." },
  { theoremName := "ProGpuLean.Text.tom_range_normalize_valid"
    subsystem   := "Text/WinUI"
    sourceFile  := "src/ProGPU.WinUI/Text/RichEditTextRange.cs"
    sourceLines := "L50-L120"
    summary     := "TOM range normalization guarantees 0 <= startPos <= endPos <= storyLen." },
  { theoremName := "ProGpuLean.Text.tom_track_preserves_caret_and_bounds"
    subsystem   := "Text/WinUI"
    sourceFile  := "src/ProGPU.WinUI/Text/RichEditTextRange.cs"
    sourceLines := "L188-L240"
    summary     := "TOM edit boundary tracking honors RangeGravity and preserves [0, newStoryLen] bounds without expanding carets." },
  { theoremName := "ProGpuLean.Text.avalonia_y_offset_negation_involution"
    subsystem   := "Text/Avalonia"
    sourceFile  := "src/ProGPU.Avalonia.Rendering/ProGpuTextShaper.cs"
    sourceLines := "L75-L90"
    summary     := "Mapping OpenType Y-up offsets to Avalonia Y-down coordinates via negation is an exact involution." },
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
  { theoremName := "ProGpuLean.Text.ivd_null_offset_rejected"
    subsystem   := "Text/Compute"
    sourceFile  := "src/ProGPU.Compute/GpuOpenTypeShapingPlan.cs"
    sourceLines := "L246-L268"
    summary     := "ItemVariationStore NULL ItemVariationData offset (0) is rejected before reading inner delta rows." },
  { theoremName := "ProGpuLean.Text.cpal_foreground_distinct"
    subsystem   := "Text/Color"
    sourceFile  := "src/ProGPU.Native/src/Text/progpu_native_cpal.cpp"
    sourceLines := "L45-L65"
    summary     := "CPAL foreground color sentinel 0xFFFF is strictly distinct from all valid palette indices." }
]

private def lawsChunk20 : List LawEntry := [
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
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_count"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Text/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "100% ProGPU text-stack catalog enumerates all 58 implementation units across all 14 implementations (706 files)." },
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_unique_paths"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Text/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "All 58 ProGPU text-stack catalog entries have strictly unique paths (O(N) sorted proof)." },
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_all_valid"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Text/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "Every ProGPU text-stack unit has non-empty path, positive live file count, and audited primary law." },
  { theoremName := "ProGpuLean.Text.progpu_text_catalog_covers_all_implementations"
    subsystem   := "Text/Catalog"
    sourceFile  := "formal/ProGpuLean/Text/TextStackCatalog.lean"
    sourceLines := "L1-L180"
    summary     := "Every one of ProGPU's 14 text implementations is covered by the machine-checked text-stack catalog." }
]

private def lawsChunk21 : List LawEntry := [
  { theoremName := "ProGpuLean.Scene.scene_span_disjoint_iff"
    subsystem   := "Scene/Wire"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/envelope.rs"
    sourceLines := "L1-L90"
    summary     := "ByteSpan overlap check is exact iff half-open spans are mathematically disjoint." },
  { theoremName := "ProGpuLean.Scene.scene_empty_span_never_overlaps"
    subsystem   := "Scene/Wire"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/envelope.rs"
    sourceLines := "L1-L90"
    summary     := "Zero-length scene stream spans never overlap any other section." },
  { theoremName := "ProGpuLean.Scene.scene_arena_slice_in_bounds"
    subsystem   := "Scene/Wire"
    sourceFile  := "src/ProGPU.Scene.Native/NativeBrushTableBuilder.cs"
    sourceLines := "L1-L80"
    summary     := "Every valid arena sub-slice stays strictly within the total binary scene stream." },
  { theoremName := "ProGpuLean.Scene.scene_builder_push_pop_layer_roundtrip"
    subsystem   := "Scene/Builder"
    sourceFile  := "src/ProGPU.Rust/src/scene/layer.rs"
    sourceLines := "L1-L90"
    summary     := "Pushing and popping a materialized layer restores exact builder stack and layer byte budget." },
  { theoremName := "ProGpuLean.Scene.scene_builder_push_layer_preserves_bounds"
    subsystem   := "Scene/Builder"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/builder/scopes.rs"
    sourceLines := "L1-L90"
    summary     := "Accepted materialized layer pushes preserve depth <= 64 and layer budget <= 256 MiB." },
  { theoremName := "ProGpuLean.Scene.scene_residency_budget_conserves"
    subsystem   := "Scene/Compositor"
    sourceFile  := "src/ProGPU.Rust/src/composition/cached_picture.rs"
    sourceLines := "L1-L80"
    summary     := "Residency budget reservation stays within limit and releases cleanly to prior usage." },
  { theoremName := "ProGpuLean.Scene.mil_packet_strict_progress"
    subsystem   := "Scene/MIL"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/mil/protocol.rs"
    sourceLines := "L1-L90"
    summary     := "Every valid MIL packet strictly advances stream offset by >= 8 bytes on 4-byte alignment." },
  { theoremName := "ProGpuLean.Scene.effect_ping_pong_hazard_free"
    subsystem   := "Scene/Effects"
    sourceFile  := "src/ProGPU.Rust/src/effects.rs"
    sourceLines := "L1-L120"
    summary     := "3-slot blur/drop-shadow ping-pong planner is universally free of read/write texture aliasing." },
  { theoremName := "ProGpuLean.Scene.buffer_capacity_encloses_required"
    subsystem   := "Scene/Backend"
    sourceFile  := "src/ProGPU.Native/src/Backend/progpu_native_buffer_capacity.hpp"
    sourceLines := "L11-L30"
    summary     := "Checked GPU buffer capacity growth always satisfies required <= cap <= maximum." },
  { theoremName := "ProGpuLean.Scene.buffer_capacity_rejects_oversize"
    subsystem   := "Scene/Backend"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/range_upload.rs"
    sourceLines := "L255-L345"
    summary     := "Requests exceeding maximum buffer size are strictly rejected instead of under-allocating." }
]

private def lawsChunk22 : List LawEntry := [
  { theoremName := "ProGpuLean.Scene.scissor_intersect_comm"
    subsystem   := "Scene/Scissor"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/scissor.rs"
    sourceLines := "L1-L90"
    summary     := "Physical scissor intersection is commutative." },
  { theoremName := "ProGpuLean.Scene.scissor_intersect_contained_left"
    subsystem   := "Scene/Scissor"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/execution/scissor.rs"
    sourceLines := "L1-L90"
    summary     := "Non-empty scissor intersection is strictly contained in its input rectangle." },
  { theoremName := "ProGpuLean.Scene.path_atlas_exact_f32_bound"
    subsystem   := "Scene/Atlas"
    sourceFile  := "src/ProGPU.Scene/PathAtlasPixelMapping.cs"
    sourceLines := "L1-L60"
    summary     := "PathAtlasPixelMapping integer limit 8388608 equals exact binary32 precision bound 2^23." },
  { theoremName := "ProGpuLean.Scene.avalonia_dirty_region_count_bounded"
    subsystem   := "Scene/Avalonia"
    sourceFile  := "src/ProGPU.Avalonia.Rendering/AvaloniaDirtyRegion.cs"
    sourceLines := "L1-L90"
    summary     := "AvaloniaDirtyRegion collapse keeps independent rectangle count strictly in [1, 64]." },
  { theoremName := "ProGpuLean.Geometry.path_bool_step_in_bounds"
    subsystem   := "Geometry/PathBool"
    sourceFile  := "src/ProGPU.Rust/src/path/program.rs"
    sourceLines := "L1-L120"
    summary     := "Validated Path Boolean RPN stack steps remain strictly within [1, 16] without underflow/overflow." },
  { theoremName := "ProGpuLean.Geometry.path_bool_flag_pack_injective"
    subsystem   := "Geometry/PathBool"
    sourceFile  := "src/ProGPU.Native/src/Scene/progpu_native_path_boolean_validation.hpp"
    sourceLines := "L1-L90"
    summary     := "Path Boolean descriptor bit-packing (PROGRAM|SIGNED|WINDING|index) is injective for index <= 63." },
  { theoremName := "ProGpuLean.Geometry.align16_multiple_and_ge"
    subsystem   := "Geometry/HitTest"
    sourceFile  := "src/ProGPU.Rust/src/mask/clip.rs"
    sourceLines := "L1-L60"
    summary     := "16-byte page alignment always rounds upward to a multiple of 16." },
  { theoremName := "ProGpuLean.Geometry.hit_page_layout_non_overlapping"
    subsystem   := "Geometry/HitTest"
    sourceFile  := "src/ProGPU.Rust/src/hit_query.rs"
    sourceLines := "L1-L120"
    summary     := "Hit-testing GPU auxiliary page sections are 16-byte aligned and pairwise non-overlapping." },
  { theoremName := "ProGpuLean.Geometry.hit_bvh_forward_child_acyclic"
    subsystem   := "Geometry/HitTest"
    sourceFile  := "src/ProGPU.Native/src/HitTesting/progpu_native_hit_testing_validation.hpp"
    sourceLines := "L1-L90"
    summary     := "Strict forward-index BVH child ordering prevents parent/child cycles." },
  { theoremName := "ProGpuLean.Geometry.rt_bvh_stack_accommodates_max_depth"
    subsystem   := "Geometry/RayTracing"
    sourceFile  := "src/ProGPU.Rust/src/ray_tracing/bvh.rs"
    sourceLines := "L1-L90"
    summary     := "Ray-tracing BVH traversal stack (32) strictly accommodates MAX_DEPTH (28) + 2." }
]

private def lawsChunk23 : List LawEntry := [
  { theoremName := "ProGpuLean.Geometry.rt_bvh_negative_tiny_dir_preserves_positive_hit_slab"
    subsystem   := "Geometry/RayTracing"
    sourceFile  := "src/ProGPU.Rust/src/ray_tracing/bvh.rs"
    sourceLines := "L850-L875"
    summary     := "Sign-preserving inverse ray direction keeps hit slab positive for tiny negative components (matches WGSL)." },
  { theoremName := "ProGpuLean.Geometry.rt_barycentric_valid"
    subsystem   := "Geometry/RayTracing"
    sourceFile  := "src/ProGPU.Rust/src/ray_tracing/bvh.rs"
    sourceLines := "L875-L920"
    summary     := "Möller-Trumbore barycentric constraints 0 <= u, v and u + v <= 1 ensure w = 1 - u - v in [0, 1]." },
  { theoremName := "ProGpuLean.Geometry.mesh3d_perspective_depth_endpoints"
    subsystem   := "Geometry/Mesh3D"
    sourceFile  := "src/ProGPU.Rust/src/mesh3d/camera.rs"
    sourceLines := "L1-L90"
    summary     := "Mesh3D right-handed perspective depth maps near -> 0 and far -> 1 with strictly positive denominators." },
  { theoremName := "ProGpuLean.Geometry.mesh3d_perspective_depth_strict_mono"
    subsystem   := "Geometry/Mesh3D"
    sourceFile  := "src/ProGPU.Rust/src/mesh3d/camera.rs"
    sourceLines := "L1-L90"
    summary     := "Mesh3D perspective NDC depth is strictly monotonically increasing on [near, far]." },
  { theoremName := "ProGpuLean.Geometry.wavefront_tile_grid_covers"
    subsystem   := "Geometry/Compute"
    sourceFile  := "src/ProGPU.Compute/WavefrontVectorEngine.cs"
    sourceLines := "L305-L320"
    summary     := "WavefrontVectorEngine 16x16 tile grid always covers [0, extent) with < 16 pixels slack." },
  { theoremName := "ProGpuLean.Geometry.wavefront_dispatch_covers"
    subsystem   := "Geometry/Compute"
    sourceFile  := "src/ProGPU.Compute/WavefrontVectorEngine.cs"
    sourceLines := "L305-L330"
    summary     := "Compute dispatch ceiling division covers every item for any positive workgroup size." },
  { theoremName := "ProGpuLean.Geometry.vector_fill_rule_encoding_involution"
    subsystem   := "Geometry/Vector"
    sourceFile  := "src/ProGPU.Vector/PathAtlas.cs"
    sourceLines := "L69-L86"
    summary     := "GpuPathFillRuleEncoding bit inversion (EvenOdd <-> Nonzero) is an exact involution." },
  { theoremName := "ProGpuLean.Geometry.canvas_save_restore_roundtrip"
    subsystem   := "Geometry/Canvas"
    sourceFile  := "src/ProGPU.Rust/src/canvas.rs"
    sourceLines := "L1-L90"
    summary     := "Canvas save/restore roundtrips depth and never underflows save_count below 1." },
  { theoremName := "ProGpuLean.Geometry.canvas_restore_to_count_never_underflows"
    subsystem   := "Geometry/Canvas"
    sourceFile  := "src/ProGPU.Rust/src/canvas.rs"
    sourceLines := "L1-L90"
    summary     := "Canvas restore_to_count clamps target >= 1 and never increases stack depth." },
  { theoremName := "ProGpuLean.Geometry.canvas_axis_clip_rejects_perspective"
    subsystem   := "Geometry/Canvas"
    sourceFile  := "src/ProGPU.Rust/src/canvas/clip.rs"
    sourceLines := "L175-L185"
    summary     := "Canvas axis-aligned clip classification rejects every projective matrix with perspective terms." },
  { theoremName := "ProGpuLean.Geometry.d2d_scope_rejects_mismatch"
    subsystem   := "Geometry/Direct2D"
    sourceFile  := "src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_render_target.cpp"
    sourceLines := "L1-L90"
    summary     := "Direct2D typed scope stack strictly rejects mismatched PopClip vs PopLayer calls." },
  { theoremName := "ProGpuLean.Geometry.dxf_sab_checked_advance_in_bounds"
    subsystem   := "Geometry/DXF"
    sourceFile  := "src/ProGPU.Dxf/AcisSabParser.cs"
    sourceLines := "L150-L170"
    summary     := "Checked ACIS SAB long-string offset advance prevents int32 wraparound and stays <= total." }
]

private def lawsChunk24 : List LawEntry := [
  { theoremName := "ProGpuLean.Imaging.zlib_standard_headers_valid"
    subsystem   := "Imaging/Compression"
    sourceFile  := "src/ProGPU.Native/src/Compression/progpu_native_zlib.cpp"
    sourceLines := "L1-L90"
    summary     := "RFC 1950 Zlib header validator accepts standard 0x789C/0x7801 and rejects FDICT and CINFO > 7." },
  { theoremName := "ProGpuLean.Imaging.adler32_step_in_bounds"
    subsystem   := "Imaging/Compression"
    sourceFile  := "src/ProGPU.Native/src/Compression/progpu_native_zlib.cpp"
    sourceLines := "L1-L90"
    summary     := "Adler-32 update keeps both accumulators strictly below prime modulus 65521." },
  { theoremName := "ProGpuLean.Imaging.deflate_empty_distance_admitted_for_literals"
    subsystem   := "Imaging/Compression"
    sourceFile  := "src/ProGPU.Rust/src/image/png/deflate.rs"
    sourceLines := "L80-L90"
    summary     := "RFC 1951 §3.2.7 literal-only dynamic DEFLATE blocks with HDIST=0 (distance lengths [0]) are admitted." },
  { theoremName := "ProGpuLean.Imaging.png_adam7_total_pixels_exact"
    subsystem   := "Imaging/PNG"
    sourceFile  := "src/ProGPU.Rust/src/image/png/layout.rs"
    sourceLines := "L1-L90"
    summary     := "Sum of pixels across all 7 PNG Adam7 interlacing passes equals w * h for every arbitrary (w, h)." },
  { theoremName := "ProGpuLean.Imaging.png_paeth_selects_input"
    subsystem   := "Imaging/PNG"
    sourceFile  := "src/ProGPU.Rust/src/image/png/filter.rs"
    sourceLines := "L1-L80"
    summary     := "RFC 2083 PNG Paeth predictor always returns one of its three byte neighbors {a, b, c}." },
  { theoremName := "ProGpuLean.Imaging.gif_lzw_min_code_size_invariant"
    subsystem   := "Imaging/GIF"
    sourceFile  := "src/ProGPU.Rust/src/image/native_codec/raster_decode/gif.rs"
    sourceLines := "L50-L185"
    summary     := "GIF89a LZW min_code_size in [2, 8] guarantees next_code < 2^width on init; min_code_size=1 breaks growth." },
  { theoremName := "ProGpuLean.Imaging.premul_fast_exact_and_bounded"
    subsystem   := "Imaging/Raster"
    sourceFile  := "src/ProGPU.Rust/src/image/raster/color.rs"
    sourceLines := "L1-L90"
    summary     := "Exhaustive 256x256 proof: SIMD premul equals exact (v*a + 127)/255 and always satisfies rgb <= alpha." },
  { theoremName := "ProGpuLean.Imaging.premul_bicubic_clamp_preserves_invariant"
    subsystem   := "Imaging/Raster"
    sourceFile  := "src/ProGPU.Rust/src/image/raster/resize.rs"
    sourceLines := "L220-L250"
    summary     := "Clamping bicubic premultiplied resize channels to [0, alpha] enforces rgb <= alpha." },
  { theoremName := "ProGpuLean.Imaging.raster_byte_count_le_padded"
    subsystem   := "Imaging/Raster"
    sourceFile  := "src/ProGPU.Rust/src/image/raster/info.rs"
    sourceLines := "L1-L90"
    summary     := "Unpadded-last-row raster byte size never exceeds full h * row_bytes padded allocation." },
  { theoremName := "ProGpuLean.Imaging.icc_parametric_type2_continuity"
    subsystem   := "Imaging/ColorSpace"
    sourceFile  := "src/ProGPU.Rust/src/image/color_space/icc.rs"
    sourceLines := "L215-L235"
    summary     := "ICC v4 Parametric Curve Type 2 continuity at knot d = -b/a holds iff power-branch offset e = f." },
  { theoremName := "ProGpuLean.Imaging.picture_archive_command_count_bounded"
    subsystem   := "Imaging/Archive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive.rs"
    sourceLines := "L1-L120"
    summary     := "PictureArchive v10 pre-allocation guard count * 136 <= remaining blocks OOM command bombs." },
  { theoremName := "ProGpuLean.Imaging.d3d9_reg_type_standard_vectors"
    subsystem   := "Imaging/ShaderEffect"
    sourceFile  := "src/ProGPU.Rust/src/shader_effect/bytecode.rs"
    sourceLines := "L1-L120"
    summary     := "D3D9 pixel-shader register type bit decoding matches temp/const/texcoord/color-out/sampler tokens." },
  { theoremName := "ProGpuLean.Imaging.d3d9_bytecode_len_valid"
    subsystem   := "Imaging/ShaderEffect"
    sourceFile  := "src/ProGPU.Rust/src/shader_effect/bytecode.rs"
    sourceLines := "L1-L90"
    summary     := "Validated D3D9 bytecode length in [8, 65536] mod 4 yields [2, 16384] DWORD tokens." }
]

private def lawsChunk25 : List LawEntry := [
  { theoremName := "ProGpuLean.Runtime.webgpu_align4_sound"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuBuffer.cs"
    sourceLines := "L1-L80"
    summary     := "WebGPU 4-byte allocation alignment rounds upward to a multiple of 4 with < 4 bytes slack." },
  { theoremName := "ProGpuLean.Runtime.webgpu_align256_sound"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs"
    sourceLines := "L35-L55"
    summary     := "WebGPU 256-byte row-pitch alignment rounds upward to a multiple of 256 with < 256 bytes slack." },
  { theoremName := "ProGpuLean.Runtime.webgpu_checked_write_bounds"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuBuffer.cs"
    sourceLines := "L65-L80"
    summary     := "Checked WriteBytes guard offset <= size and dataLen <= size - offset prevents uint32 wraparound." },
  { theoremName := "ProGpuLean.Runtime.webgpu_aligned_readback_encloses"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuBuffer.cs"
    sourceLines := "L340-L360"
    summary     := "Aligned readback range is aligned to offsetAlignment and 4-byte size while strictly enclosing [off, off+sz)." },
  { theoremName := "ProGpuLean.Runtime.webgpu_mip_dimension_exact"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs"
    sourceLines := "L285-L298"
    summary     := "Guarding mip >= 31 makes GetMipDimension equal exact max(1, dim / 2^mip) without 5-bit shift wrap." },
  { theoremName := "ProGpuLean.Runtime.webgpu_mip_dimension_positive"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs"
    sourceLines := "L285-L298"
    summary     := "GetMipDimension always returns >= 1 for every dimension and mip level." },
  { theoremName := "ProGpuLean.Runtime.upload_ring_no_double_write"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/GpuMappedUploadBufferRing.cs"
    sourceLines := "L1-L90"
    summary     := "Upload buffer ring slot FSM admits writes exclusively in the Mapped state." },
  { theoremName := "ProGpuLean.Runtime.directx_binding_map_injective"
    subsystem   := "Runtime/DirectX"
    sourceFile  := "src/ProGPU.DirectX/ProGpuDirectXNativeBindingMap.cs"
    sourceLines := "L1-L60"
    summary     := "DirectX native binding map stage*512 + kindBase + slot is injective across all valid stage/kind/slot bounds." },
  { theoremName := "ProGpuLean.Runtime.pixel_swizzle_rb_involution"
    subsystem   := "Runtime/Backend"
    sourceFile  := "src/ProGPU.Backend/PixelChannelSwizzler.cs"
    sourceLines := "L1-L80"
    summary     := "RGBA <-> BGRA channel swizzle is an exact self-inverse involution." },
  { theoremName := "ProGpuLean.Runtime.dawn_present_mode_in_inventory"
    subsystem   := "Runtime/Dawn"
    sourceFile  := "src/ProGPU.Backend.Dawn/DawnSurfacePresentModePolicy.cs"
    sourceLines := "L1-L60"
    summary     := "Dawn surface present mode selection always returns a mode advertised in the surface inventory." },
  { theoremName := "ProGpuLean.Runtime.media_split_timestamp_exact"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media/Audio/MediaPcmTimelineMath.cs"
    sourceLines := "L58-L81"
    summary     := "Overflow-safe split frame-to-microsecond formula equals exact floor(frames * 10^6 / sampleRate)." },
  { theoremName := "ProGpuLean.Runtime.media_boundary_frame_bounded"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media/Audio/MediaPcmTimelineMath.cs"
    sourceLines := "L17-L56"
    summary     := "Media boundary frame offset calculation never exceeds maximumFrames." },
  { theoremName := "ProGpuLean.Runtime.media_pcm16_q15_no_int32_overflow"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media/Audio/MediaPcm16WideAccumulator.cs"
    sourceLines := "L230-L250"
    summary     := "Q15 audio scaling s * lvl stays strictly within signed Int32 for all s in [-32768, 32767], lvl in [0, 65536]." },
  { theoremName := "ProGpuLean.Runtime.media_clip_trim_conservation"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media.Editing/MediaEditing.cs"
    sourceLines := "L1-L90"
    summary     := "Media clip trimStart + trimmedDuration + trimEnd equals exact originalDuration." },
  { theoremName := "ProGpuLean.Runtime.media_splice_append_additive"
    subsystem   := "Runtime/Media"
    sourceFile  := "src/ProGPU.Media.Editing/MediaEditing.cs"
    sourceLines := "L1-L90"
    summary     := "Contiguous clip splice duration is additive under composition concatenation." },
  { theoremName := "ProGpuLean.Runtime.win2d_dips_rejects_two_pow_31"
    subsystem   := "Runtime/Win2D"
    sourceFile  := "src/ProGPU.Win2D/CanvasContracts.cs"
    sourceLines := "L205-L218"
    summary     := "Win2D DIPs-to-pixels int32 guard strictly rejects 2^31 (2147483648) instead of wrapping to int.MinValue." },
  { theoremName := "ProGpuLean.Runtime.transpiler_escape_never_reserved"
    subsystem   := "Runtime/Transpiler"
    sourceFile  := "src/ProGPU.Transpiler/ShaderToyTranspiler.cs"
    sourceLines := "L1-L90"
    summary     := "ShaderToyTranspiler identifier escaping never emits any of the 10 reserved WGSL keywords." }
]

private def lawsChunk26 : List LawEntry := [
  { theoremName := "ProGpuLean.WinUI.winui_dp_animation_dominates"
    subsystem   := "WinUI/Core"
    sourceFile  := "src/ProGPU.WinUI/Core/DependencyObject.cs"
    sourceLines := "L950-L998"
    summary     := "WinUI 5-tier DependencyObject precedence guarantees Animation(4) dominates all lower value layers." },
  { theoremName := "ProGpuLean.WinUI.winui_dp_set_clear_local_roundtrip"
    subsystem   := "WinUI/Core"
    sourceFile  := "src/ProGPU.WinUI/Core/DependencyObject.cs"
    sourceLines := "L950-L998"
    summary     := "Setting and clearing a previously unset local value restores the exact prior effective value." },
  { theoremName := "ProGpuLean.WinUI.winui_dp_non_inheritable_ignores_parent"
    subsystem   := "WinUI/Core"
    sourceFile  := "src/ProGPU.WinUI/Core/DependencyObject.cs"
    sourceLines := "L980-L992"
    summary     := "Non-inheritable DependencyProperties never leak parent values when cleared." },
  { theoremName := "ProGpuLean.WinUI.winui_vsm_failed_apply_restores_prev"
    subsystem   := "WinUI/VisualState"
    sourceFile  := "src/ProGPU.WinUI/Core/VisualStateManager.cs"
    sourceLines := "L1-L90"
    summary     := "Failed VisualStateManager ApplyState rolls back atomically to the exact previous state." },
  { theoremName := "ProGpuLean.WinUI.winui_dispatcher_high_dominates"
    subsystem   := "WinUI/Dispatching"
    sourceFile  := "src/ProGPU.WinUI/Dispatching/DispatcherQueue.cs"
    sourceLines := "L1-L120"
    summary     := "DispatcherQueue High priority strictly dominates Normal and Low in FIFO order." },
  { theoremName := "ProGpuLean.WinUI.winui_shutdown_tracker_completes_at_zero"
    subsystem   := "WinUI/Dispatching"
    sourceFile  := "src/ProGPU.WinUI/Dispatching/DispatcherQueue.cs"
    sourceLines := "L120-L220"
    summary     := "ShutdownDeferralTracker marks shutdown complete as soon as active deferrals drop to 0 after sealing." },
  { theoremName := "ProGpuLean.WinUI.winui_shutdown_tracker_rejects_after_seal"
    subsystem   := "WinUI/Dispatching"
    sourceFile  := "src/ProGPU.WinUI/Dispatching/DispatcherQueue.cs"
    sourceLines := "L120-L220"
    summary     := "Sealed ShutdownDeferralTracker rejects all subsequent deferral acquisitions." },
  { theoremName := "ProGpuLean.WinUI.winui_frame_back_forward_roundtrip"
    subsystem   := "WinUI/Navigation"
    sourceFile  := "src/ProGPU.WinUI/Controls/Frame.cs"
    sourceLines := "L80-L175"
    summary     := "Frame GoBack followed by GoForward is an exact bijection on (back, current, forward) stacks." },
  { theoremName := "ProGpuLean.WinUI.winui_frame_navigate_clears_forward"
    subsystem   := "WinUI/Navigation"
    sourceFile  := "src/ProGPU.WinUI/Controls/Frame.cs"
    sourceLines := "L80-L175"
    summary     := "Frame Navigate(page) always clears the forward navigation stack." },
  { theoremName := "ProGpuLean.WinUI.winui_range_base_clamp_bounds"
    subsystem   := "WinUI/Controls"
    sourceFile  := "src/ProGPU.WinUI/Controls/Primitives/RangeBase.cs"
    sourceLines := "L1-L90"
    summary     := "RangeBase clamping guarantees Minimum <= Value <= Maximum whenever Minimum <= Maximum." },
  { theoremName := "ProGpuLean.WinUI.charts_linear_scale_endpoints"
    subsystem   := "WinUI/Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/ChartScales.cs"
    sourceLines := "L55-L95"
    summary     := "LinearScale maps DomainMin -> RangeMin and DomainMax -> RangeMax exactly for non-degenerate domains." },
  { theoremName := "ProGpuLean.WinUI.charts_safe_zoom_range_invariant"
    subsystem   := "WinUI/Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/ChartControl.cs"
    sourceLines := "L225-L238"
    summary     := "Safe ChartControl SetZoomRange preserves 0 <= start, start + 2% <= end <= 100% without ArgumentException." },
  { theoremName := "ProGpuLean.WinUI.charts_dpi_snapper_idempotent"
    subsystem   := "WinUI/Charts"
    sourceFile  := "src/ProGPU.WinUI.Charts/ChartScales.cs"
    sourceLines := "L110-L135"
    summary     := "DpiSnapper quarter-pixel grid snapping is idempotent on snapped coordinates." },
  { theoremName := "ProGpuLean.WinUI.virtualization_hipow2_examples"
    subsystem   := "WinUI/Virtualization"
    sourceFile  := "src/ProGPU.Virtualization/VariableSizeIndex.cs"
    sourceLines := "L180-L190"
    summary     := "Fenwick tree HighestPowerOfTwoAtMost matches exact power-of-two bounds." },
  { theoremName := "ProGpuLean.WinUI.virtualization_viewport_range_valid"
    subsystem   := "WinUI/Virtualization"
    sourceFile  := "src/ProGPU.Virtualization/VirtualizingScrollPanel.cs"
    sourceLines := "L85-L105"
    summary     := "VirtualizingScrollPanel clamps realized [start, end] cleanly inside [0, itemsCount - 1]." },
  { theoremName := "ProGpuLean.WinUI.layout_grid_zero_star_safe"
    subsystem   := "WinUI/Layout"
    sourceFile  := "src/ProGPU.Layout/LayoutContainers.cs"
    sourceLines := "L200-L270"
    summary     := "GridPanel zero-star weight guard yields 0 instead of 0/0 NaN and bounds positive shares <= remaining." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_count"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "100.0% ProGPU codebase catalog enumerates all 92 units (3,769 live source files) across all 10 domains." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_unique_paths"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "All 92 ProGPU codebase catalog entries have strictly unique paths (O(N) chunked sorted proof)." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_all_valid"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "Every ProGPU codebase unit has non-empty path, positive live file count, and kernel-audited primary law." },
  { theoremName := "ProGpuLean.progpu_codebase_catalog_covers_all_domains"
    subsystem   := "Codebase/Catalog"
    sourceFile  := "formal/ProGpuLean/CodebaseCatalog.lean"
    sourceLines := "L1-L260"
    summary     := "Every one of ProGPU's 10 architectural domains is covered by the machine-checked codebase catalog." }
]

private def lawsChunk27 : List LawEntry := [
  { theoremName := "ProGpuLean.Shaders.euclid_fw_axis_x"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1081-L1088"
    summary     := "Horizontal axis-aligned Euclidean AA filter width reduces exactly to |dx| = Manhattan L1." },
  { theoremName := "ProGpuLean.Shaders.euclid_fw_axis_y"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1081-L1088"
    summary     := "Vertical axis-aligned Euclidean AA filter width reduces exactly to |dy| = Manhattan L1." },
  { theoremName := "ProGpuLean.Shaders.euclid_fw_sq_le_l1_sq"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1694-L1698"
    summary     := "Squared Euclidean AA filter width never exceeds squared Manhattan L1 width (L2 <= L1)." },
  { theoremName := "ProGpuLean.Shaders.l1_sq_le_two_euclid_fw_sq"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Backend/Shaders/Vector.wgsl"
    sourceLines := "L1694-L1698"
    summary     := "Manhattan L1 width never exceeds sqrt(2) times Euclidean L2 width (L1^2 <= 2 * L2^2)." },
  { theoremName := "ProGpuLean.Shaders.euclid_fw_clamped_pos"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeSolidBox.wgsl"
    sourceLines := "L110-L130"
    summary     := "Clamped positive AA filter width (>= 0.0001) eliminates division-by-zero and preserves smoothstep ordering." },
  { theoremName := "ProGpuLean.Shaders.analytic_clip_interior_exact"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeAnalyticClipCommon.wgsl"
    sourceLines := "L50-L65"
    summary     := "NativeAnalyticClipCommon linear AA saturates to exact interior 1.0 when dist <= -0.5*fw and stays in [0,1]." },
  { theoremName := "ProGpuLean.Shaders.quad_abs_fold_vanishes_witness"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeStroke.wgsl"
    sourceLines := "L90-L145"
    summary     := "Counterexample witness proving dpdx/dpdy(abs(y)) collapses to 0 on odd-integer pixels and drops subpixel strokes." },
  { theoremName := "ProGpuLean.Shaders.analytic_grad_preserves_fw"
    subsystem   := "Shaders/EuclideanAA"
    sourceFile  := "src/ProGPU.Native/Shaders/NativeStroke.wgsl"
    sourceLines := "L90-L145"
    summary     := "Hoisting dpdx/dpdy(localPos) before abs() and projecting the analytic unit SDF gradient preserves non-zero fw." },
  { theoremName := "ProGpuLean.Shaders.wire_record_read_bounds_safe"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/wire.rs"
    sourceLines := "L119-L136"
    summary     := "PGS1 wire record deserialization WIRE_SIZE prefix check guarantees all field reads remain in bounds." },
  { theoremName := "ProGpuLean.Shaders.corner_radius_safe_clamp"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/compiler.rs"
    sourceLines := "L2950-L2968"
    summary     := "Guarded rounded-rectangle corner_radius clamp with max(0, min(hw, hh)) prevents panic on negative/NaN streams." },
  { theoremName := "ProGpuLean.Shaders.opaque_rect_patch_margin_sound"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/compiler.rs"
    sourceLines := "L2920-L2935"
    summary     := "PixelBounds 1/16 px margin strictly dominates the 1e-3 px opaque axis-rect alignment tolerance." },
  { theoremName := "ProGpuLean.Shaders.glyph_precull_exact_vs_256_witness"
    subsystem   := "Scene/Compiler"
    sourceFile  := "src/ProGPU.Rust/src/native_scene/engine/compiler.rs"
    sourceLines := "L4154-L4210"
    summary     := "Proves hardcoded 256px glyph pre-cull drops valid large atlas tiles while exact outline-bounds pre-cull is sound." }
]

private def lawsChunk28 : List LawEntry := [
  { theoremName := "ProGpuLean.Runtime.align8_ge"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter 8-byte arena align8(v) is always >= v." },
  { theoremName := "ProGpuLean.Runtime.align8_dvd"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter 8-byte arena align8(v) is always divisible by 8." },
  { theoremName := "ProGpuLean.Runtime.align8_minimal"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter align8(v) is the minimal 8-byte-aligned bound >= v." },
  { theoremName := "ProGpuLean.Runtime.align8_idempotent"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L131-L133"
    summary     := "SceneWriter align8 is idempotent." },
  { theoremName := "ProGpuLean.Runtime.sceneWriter_new_valid_iff"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L199-L225"
    summary     := "SceneWriter::new and reset require both scene_id and generation to be nonzero." },
  { theoremName := "ProGpuLean.Runtime.scope_save_restore_roundtrip"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L172-L195"
    summary     := "SceneWriter save followed by restore restores the exact scope stack when below MAX_STACK." },
  { theoremName := "ProGpuLean.Runtime.scope_layer_push_pop_roundtrip"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L172-L195"
    summary     := "SceneWriter push_layer followed by pop_layer restores the exact scope stack when below MAX_STACK." },
  { theoremName := "ProGpuLean.Runtime.scope_mismatch_rejected"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L34-L41"
    summary     := "Mismatched restore/pop_layer returns SceneWriteError::UnbalancedStack." },
  { theoremName := "ProGpuLean.Runtime.scope_empty_pop_rejected"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L34-L41"
    summary     := "Popping an empty scene scope stack returns SceneWriteError::UnbalancedStack." },
  { theoremName := "ProGpuLean.Runtime.scope_build_requires_empty"
    subsystem   := "Bindings/Native"
    sourceFile  := "bindings/rust/progpu-native/src/scene_writer.rs"
    sourceLines := "L34-L41"
    summary     := "SceneWriter::build succeeds only when all open save/layer scopes are closed." }
]

private def lawsChunk29 : List LawEntry := [
  { theoremName := "ProGpuLean.Runtime.sdk_and_browser_libraries_valid"
    subsystem   := "Bindings/Sys"
    sourceFile  := "bindings/rust/progpu-native-sys/build.rs"
    sourceLines := "L38-L96"
    summary     := "SDK_LIBRARIES (9) and BROWSER_LIBRARIES (7) have unique archives sharing the 6 core engine archives in exact link order." },
  { theoremName := "ProGpuLean.Runtime.webgpu_header_pin_sha256_valid"
    subsystem   := "Bindings/Sys"
    sourceFile  := "bindings/rust/progpu-native-sys/build.rs"
    sourceLines := "L31-L35"
    summary     := "Pinned webgpu.h SHA-256 checksum is a well-formed 64-character lowercase hexadecimal digest." },
  { theoremName := "ProGpuLean.Runtime.win32Length_ok_iff"
    subsystem   := "Runtime/WindowsPath"
    sourceFile  := "src/ProGPU.Rust/windows-path/src/lib.rs"
    sourceLines := "L81-L83"
    summary     := "win32_length accepts lengths iff <= i32::MAX preventing native API truncation." },
  { theoremName := "ProGpuLean.Runtime.dupenv_slice_nonempty_and_bounded"
    subsystem   := "Runtime/WindowsPath"
    sourceFile  := "src/ProGPU.Rust/windows-path/src/lib.rs"
    sourceLines := "L206-L227"
    summary     := "narrow_environment _dupenv_s guard (2 <= len <= isize::MAX) guarantees non-empty NUL-stripped slice in bounds." },
  { theoremName := "ProGpuLean.Runtime.browser_writer_grow_rejects_over_64mib"
    subsystem   := "Runtime/BrowserNpm"
    sourceFile  := "src/ProGPU.Native/browser/npm/scene.js"
    sourceLines := "L6-L63"
    summary     := "Browser typed scene Writer.grow rejects payloads exceeding the 64 MiB transport limit." },
  { theoremName := "ProGpuLean.Runtime.browser_writer_grow_sufficient_and_bounded"
    subsystem   := "Runtime/BrowserNpm"
    sourceFile  := "src/ProGPU.Native/browser/npm/scene.js"
    sourceLines := "L58-L63"
    summary     := "Browser Writer.grow doubling capacity always accommodates length + size while staying <= 64 MiB." },
  { theoremName := "ProGpuLean.Runtime.gradient_stops_valid_bounds"
    subsystem   := "Runtime/BrowserNpm"
    sourceFile  := "src/ProGPU.Native/browser/npm/scene.js"
    sourceLines := "L42-L50"
    summary     := "Browser linearGradient brush enforces 2..=65536 monotone ordered stops in [0, 1]." },
  { theoremName := "ProGpuLean.Runtime.npm_wasm_magic_and_flat_name_valid"
    subsystem   := "Packaging/Npm"
    sourceFile  := "eng/progpu-pack-npm.mjs"
    sourceLines := "L44-L95"
    summary     := "npm runtime pack validates WebAssembly v1 magic header and flat archive path without directory traversal." },
  { theoremName := "ProGpuLean.Runtime.dx12_rid_windows_only"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "src/ProGPU.Backend.Dx12/buildTransitive/ProGPU.Backend.Dx12.targets"
    sourceLines := "L1-L12"
    summary     := "ProGPU.Backend.Dx12 transitive targets stage native DXC payloads exclusively on win-x64 and win-arm64." },
  { theoremName := "ProGpuLean.Runtime.binary_compat_opt_in_requires_payload"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "src/ProGPU.BinaryCompatibility/build/ProGPU.BinaryCompatibility.targets"
    sourceLines := "L1-L15"
    summary     := "ProGPU.BinaryCompatibility enforces SkiaSharp.dll payload presence when opted in and stays inert otherwise." },
  { theoremName := "ProGpuLean.Runtime.nuget_runtime_closures_distinct_and_complete"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "eng/progpu-package-list.sh"
    sourceLines := "L128-L190"
    summary     := "Avalonia (11) and Drawing (14) NuGet runtime package closures have distinct entries containing Native.Sdk and BinaryCompatibility." }
]

private def lawsChunk30 : List LawEntry := [
  { theoremName := "ProGpuLean.DirectManaged.android_scroll_density_pos_and_precise_iff"
    subsystem   := "Platform/Android"
    sourceFile  := "src/ProGPU.Android/AndroidScrollDeltaPolicy.cs"
    sourceLines := "L14-L36"
    summary     := "AndroidScrollDeltaPolicy normalizes non-positive density to 1 and sets IsPrecise iff dx!=0 or dy!=0." },
  { theoremName := "ProGpuLean.DirectManaged.android_pcm16_mix_slice_in_bounds"
    subsystem   := "Media/Android"
    sourceFile  := "src/ProGPU.Android.Media/AndroidPcm16Mixer.cs"
    sourceLines := "L63-L104"
    summary     := "AndroidPcm16Mixer enforces channelCount in {1,2} and non-overflowing destination slice bounds." },
  { theoremName := "ProGpuLean.DirectManaged.apple_audio_tap_frame_stride_bounded"
    subsystem   := "Media/Apple"
    sourceFile  := "src/ProGPU.Apple.Media/AppleAudioEffectGraph.cs"
    sourceLines := "L772-L795"
    summary     := "AppleAudioTapFormat bounds channels to 1..=64 and per-frame byte stride to [4, 256]." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_iosurface_pitch_256_aligned"
    subsystem   := "Avalonia/Interop"
    sourceFile  := "src/ProGPU.Avalonia/GpuSharingInterop.cs"
    sourceLines := "L98-L103"
    summary     := "IOSurface bytesPerRow is 256-byte aligned and tightly encloses width*4." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_rendering_v11_contract_valid"
    subsystem   := "Avalonia/V11"
    sourceFile  := "src/ProGPU.Avalonia.Rendering.V11/ProGPU.Avalonia.Rendering.V11.csproj"
    sourceLines := "L3-L14"
    summary     := "ProGPU.Avalonia.Rendering.V11 targets net10.0, defines AVALONIA11, and is packable." },
  { theoremName := "ProGpuLean.DirectManaged.silknet_fb_growth_ge_req_and_no_overflow"
    subsystem   := "Avalonia/SilkNet"
    sourceFile  := "src/ProGPU.Avalonia.SilkNet/FramebufferStorage.cs"
    sourceLines := "L23-L45"
    summary     := "FramebufferStorage geometric growth always satisfies requestedBytes without overflowing int.MaxValue." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_silknet_v11_contract_valid"
    subsystem   := "Avalonia/V11"
    sourceFile  := "src/ProGPU.Avalonia.SilkNet.V11/ProGPU.Avalonia.SilkNet.V11.csproj"
    sourceLines := "L3-L14"
    summary     := "ProGPU.Avalonia.SilkNet.V11 targets net10.0, defines AVALONIA11, and is packable." },
  { theoremName := "ProGpuLean.DirectManaged.avalonia_skia_compat_forwards_complete_and_unique"
    subsystem   := "Compat/Avalonia"
    sourceFile  := "src/ProGPU.Avalonia.Skia.BinaryCompatibility/TypeForwards.cs"
    sourceLines := "L3-L5"
    summary     := "Avalonia Skia binary-compatibility shim forwards all 3 distinct lease interfaces." },
  { theoremName := "ProGpuLean.DirectManaged.backend_native_tile_composite_valid_iff"
    subsystem   := "Backend/Native"
    sourceFile  := "src/ProGPU.Backend.Native/NativeSceneTileComposite.cs"
    sourceLines := "L27-L34"
    summary     := "NativeSceneTileComposite.IsValid enforces address modes <= 2, zero reserved fields, and positive extents." },
  { theoremName := "ProGpuLean.DirectManaged.backend_tests_frame_insets_valid_nonneg_sums"
    subsystem   := "Tests/Backend"
    sourceFile  := "src/ProGPU.Backend.Tests/PortableWindowFrameInsetsTests.cs"
    sourceLines := "L30-L60"
    summary     := "Valid PortableWindowFrameInsets have non-negative sides and non-negative horizontal/vertical sums." }
]

private def lawsChunk31 : List LawEntry := [
  { theoremName := "ProGpuLean.DirectManaged.direct2d_recorder_target_positive_area"
    subsystem   := "Direct2D"
    sourceFile  := "src/ProGPU.Direct2D/ProGpuDirect2DSceneRecorder.cs"
    sourceLines := "L12-L18"
    summary     := "ProGpuDirect2DSceneRecorder validates strictly positive pixel dimensions and positive DPI." },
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
  { theoremName := "ProGpuLean.DirectManaged.linux_media_annexb_expansion_bounded"
    subsystem   := "Media/Linux"
    sourceFile  := "src/ProGPU.Linux.Media/IsoBmffNalAccessUnitReader.cs"
    sourceLines := "L16-L74"
    summary     := "ISO-BMFF to Annex-B NAL expansion is bounded by 4x input size." },
  { theoremName := "ProGpuLean.DirectManaged.linux_media_largest_sample_quarter_cap"
    subsystem   := "Media/Linux"
    sourceFile  := "src/ProGPU.Linux.Media/IsoBmffNalAccessUnitReader.cs"
    sourceLines := "L62-L74"
    summary     := "largestSample <= MaximumAccessUnitBytes/4 guarantees 4x Annex-B output stays within 256 MiB." },
  { theoremName := "ProGpuLean.DirectManaged.media_scene_norm_rect_contained_in_unit"
    subsystem   := "Media/Scene"
    sourceFile  := "src/ProGPU.Media.Scene/MediaVideoPresentation.cs"
    sourceLines := "L466-L477"
    summary     := "ClampNormalizedRect guarantees positive extents contained inside [0, 1]^2." },
  { theoremName := "ProGpuLean.DirectManaged.benchmarks_stereo_interleave_disjoint_in_bounds"
    subsystem   := "Benchmarks"
    sourceFile  := "src/ProGPU.Native.Benchmarks/Pcm16SimdBenchmark.cs"
    sourceLines := "L144-L166"
    summary     := "Stereo PCM16 interleave maps frame i to disjoint in-bounds indices 2i and 2i+1." },
  { theoremName := "ProGpuLean.DirectManaged.managed_sample_dims_positive_and_exact_half"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Native.ManagedSample/Program.cs"
    sourceLines := "L32-L37"
    summary     := "ManagedSample software qualification halves 640x360 cleanly to positive 320x180." },
  { theoremName := "ProGpuLean.DirectManaged.native_sdk_archive_only_policy"
    subsystem   := "Packaging/NuGet"
    sourceFile  := "src/ProGPU.Native.Sdk/ProGPU.Native.Sdk.csproj"
    sourceLines := "L3-L11"
    summary     := "ProGPU.Native.Sdk packs static archives only without managed build output or dynamic libraries." },
  { theoremName := "ProGpuLean.DirectManaged.activity_monitor_si_decimals_bounded"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.ActivityMonitor/Presentation/ActivityMetricFormatter.cs"
    sourceLines := "L7-L20"
    summary     := "ActivityMetricFormatter always selects decimal precision in {0, 1, 2}." }
]

private def lawsChunk32 : List LawEntry := [
  { theoremName := "ProGpuLean.DirectManaged.samples_android_media_lifecycle_balanced"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Android/Program.cs"
    sourceLines := "L27-L45"
    summary     := "Android sample media registration is idempotent on launch and clears on destroy." },
  { theoremName := "ProGpuLean.DirectManaged.samples_avalonia_percentile_indices_valid"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Avalonia/AvaloniaSampleBenchmark.cs"
    sourceLines := "L603-L635"
    summary     := "Benchmark percentile linear interpolation keeps lowerIndex <= upperIndex < count." },
  { theoremName := "ProGpuLean.DirectManaged.samples_browser_worklet_gain_nonneg"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Browser/wwwroot/progpu-audio-worklet-smoke.js"
    sourceLines := "L11-L44"
    summary     := "AudioWorklet smoke processor clamps configured gain to finite non-negative values." },
  { theoremName := "ProGpuLean.DirectManaged.samples_desktop_rgba_size_and_counts"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Desktop/NativeRepresentativeSceneSample.cs"
    sourceLines := "L15-L67"
    summary     := "Representative scene enforces exact 192x128x4=98304 RGBA bytes and DrawCount <= CommandCount." },
  { theoremName := "ProGpuLean.DirectManaged.samples_uno_frame_delta_bounded"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.Uno/ProGPU.Samples.Uno/MainPage.xaml.cs"
    sourceLines := "L59-L78"
    summary     := "Uno sample clamps stalled frame deltas > 100ms to 16ms." },
  { theoremName := "ProGpuLean.DirectManaged.samples_ios_release_device_is_pure_aot"
    subsystem   := "Samples"
    sourceFile  := "src/ProGPU.Samples.iOS/ProGPU.Samples.iOS.csproj"
    sourceLines := "L4-L20"
    summary     := "iOS sample disables interpreter on Release ios-arm64 device builds for pure AOT." },
  { theoremName := "ProGpuLean.DirectManaged.tests_headless_adler32_pack_lossless"
    subsystem   := "Tests/Headless"
    sourceFile  := "src/ProGPU.Tests.Headless/PngEncoder.cs"
    sourceLines := "L129-L139"
    summary     := "RFC 1950 Adler-32 mod 65521 keeps s1,s2 < 65536 for lossless 16-bit hi/lo packing." },
  { theoremName := "ProGpuLean.DirectManaged.text_shaping_buffer_growth_bounded"
    subsystem   := "Text/Shaping"
    sourceFile  := "src/ProGPU.Text.Shaping/ShapingBuffer.cs"
    sourceLines := "L12-L70"
    summary     := "ShapingBuffer exponential growth satisfies req <= newCapacity <= maxGlyphCount." },
  { theoremName := "ProGpuLean.DirectManaged.uno_staging_pitch_aligned_and_covers"
    subsystem   := "Platform/Uno"
    sourceFile  := "src/ProGPU.Uno/ProGpuHostControl.cs"
    sourceLines := "L181-L188"
    summary     := "ProGpuHostControl staging row pitch is 256-byte aligned and encloses width*4*height." },
  { theoremName := "ProGpuLean.DirectManaged.winrt_software_bitmap_valid_and_monotone_dispose"
    subsystem   := "WinUI/WinRT"
    sourceFile  := "src/ProGPU.WinRT/Windows/Graphics/Imaging/SoftwareBitmap.cs"
    sourceLines := "L40-L106"
    summary     := "SoftwareBitmap enforces known pixel format, positive dimensions, and monotonic disposal." }
]

private def lawsChunk33 : List LawEntry := [
  { theoremName := "ProGpuLean.DirectManaged.winui_fluent_theme_init_always_reaches_ready"
    subsystem   := "WinUI/Themes"
    sourceFile  := "src/ProGPU.WinUI.Themes.Fluent/FluentThemeResources.cs"
    sourceLines := "L15-L34"
    summary     := "FluentThemeResources ensures module initializer executes before resource dictionary lookup." },
  { theoremName := "ProGpuLean.DirectManaged.windows_media_effect_plan_identity_iff"
    subsystem   := "Media/Windows"
    sourceFile  := "src/ProGPU.Windows.Media/WindowsGpuVideoEffectPlan.cs"
    sourceLines := "L13-L52"
    summary     := "WindowsGpuVideoEffectPlan.IsIdentity holds iff color transform is identity and blur == 0." },
  { theoremName := "ProGpuLean.DirectManaged.ios_scroll_norm_unit_when_imprecise"
    subsystem   := "Platform/iOS"
    sourceFile  := "src/ProGPU.iOS/IosIndirectScrollPolicy.cs"
    sourceLines := "L9-L21"
    summary     := "IosIndirectScrollPolicy normalizes non-zero imprecise scroll deltas to +-1 and preserves precise values." },
  { theoremName := "ProGpuLean.DirectManaged.skiasharp_hex_nibble_expand_exact_8bit"
    subsystem   := "Compat/SkiaSharp"
    sourceFile  := "src/SkiaSharp/SKColor.cs"
    sourceLines := "L109-L157"
    summary     := "SKColor short hex nibble expansion n*17 equals (n<<4)|n and stays <= 255." },
  { theoremName := "ProGpuLean.DirectManaged.skiasharp_nibble_sign_guard_iff"
    subsystem   := "Compat/SkiaSharp"
    sourceFile  := "src/SkiaSharp/SKColor.cs"
    sourceLines := "L109-L128"
    summary     := "SKColor bitwise-OR negative check accepts nibbles iff all 4 channels are non-negative." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_browser_readback_row_256_aligned"
    subsystem   := "Native/Browser"
    sourceFile  := "src/ProGPU.Native/browser/progpu_native_browser_evidence.cpp"
    sourceLines := "L146-L148"
    summary     := "Browser readback row_bytes is 256-byte aligned and tightly encloses width*4." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_include_conv_kernel_indices_in_bounds"
    subsystem   := "Native/ABI"
    sourceFile  := "src/ProGPU.Native/include/progpu_native_layer_effects.h"
    sourceLines := "L22-L72"
    summary     := "5x5 layer-effect convolution kernel bounds cols*rows <= 25 with center and 180-deg indices in bounds." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_geometry_dash_effective_count_even"
    subsystem   := "Native/Geometry"
    sourceFile  := "src/ProGPU.Native/src/Geometry/progpu_native_curve_dash.hpp"
    sourceLines := "L190-L198"
    summary     := "Curve dash pattern doubling yields even effective_count >= 2 preserving dash/gap parity." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_image_png_paeth_range_and_roundtrip"
    subsystem   := "Native/Image"
    sourceFile  := "src/ProGPU.Native/src/Image/progpu_native_png_filter.cpp"
    sourceLines := "L11-L79"
    summary     := "Native PNG Paeth predictor stays in [0,255] without int overflow and unfilters mod 256 losslessly." },
  { theoremName := "ProGpuLean.DirectNativeRust.native_mil_cache_raster_axis_bounded"
    subsystem   := "Native/Mil"
    sourceFile  := "src/ProGPU.Native/src/Mil/progpu_native_cache_raster_frame.hpp"
    sourceLines := "L36-L54"
    summary     := "MIL cache raster axis guard prevents uint32 overflow and clamps pixels to [1, limit]." }
]

private def lawsChunk34 : List LawEntry := [
  { theoremName := "ProGpuLean.DirectNativeRust.native_tests_dawn_flags_rejects_high_bit_and_multi_fallback"
    subsystem   := "Native/Tests"
    sourceFile  := "src/ProGPU.Native/tests/progpu_native_dawn_contract_tests.cpp"
    sourceLines := "L118-L181"
    summary     := "Dawn contract flag oracle rejects unknown high bit 1<<63 and multi-fallback combinations." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_browser_queue_diag_conservation"
    subsystem   := "Rust/Browser"
    sourceFile  := "src/ProGPU.Rust/browser/diagnostics.mjs"
    sourceLines := "L32-L38"
    summary     := "Browser GPU queue diagnostics conserve completed + pending = submitted under out-of-order completions." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_freetype_load_flags_injective_and_contains_common"
    subsystem   := "Rust/FreeType"
    sourceFile  := "src/ProGPU.Rust/freetype/src/lib.rs"
    sourceLines := "L52-L63"
    summary     := "FreeType OutlineTarget::load_flags is injective across all 4 variants and preserves common=32904 bits." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_backdrop_extent_positive_and_subrect_in_unit"
    subsystem   := "Rust/Backdrop"
    sourceFile  := "src/ProGPU.Rust/src/backdrop/vertices.rs"
    sourceLines := "L41-L58"
    summary     := "Backdrop texture extent clamp max(1, v) prevents zero-division and keeps valid subrects in unit UV." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_effects_workgroup16_exact_cover"
    subsystem   := "Rust/Effects"
    sourceFile  := "src/ProGPU.Rust/src/effects/gpu.rs"
    sourceLines := "L194-L195"
    summary     := "16x16 compute dispatch ceiling division (size+15)/16 gives minimal complete pixel coverage." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_hit_query_summary_slot_always_in_bounds"
    subsystem   := "Rust/HitQuery"
    sourceFile  := "src/ProGPU.Rust/src/hit_query/gpu/readback.rs"
    sourceLines := "L212-L222"
    summary     := "Hit-query readback reserves >= 1 summary slot with exact 32-byte record alignment." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_image_effect_quat_row0_norm_sq"
    subsystem   := "Rust/ImageEffect"
    sourceFile  := "src/ProGPU.Rust/src/image_effect/managed.rs"
    sourceLines := "L40-L58"
    summary     := "Spherical-projection quaternion-to-rotation row-0 preserves SO(3) squared norm s^2." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_image_filter_morphology_taps_bounded"
    subsystem   := "Rust/ImageFilter"
    sourceFile  := "src/ProGPU.Rust/src/image_filter/parameters.rs"
    sourceLines := "L10-L35"
    summary     := "MorphologyParams admits only unit axis directions with radius <= 128 (tap count 1..=257)." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_native_geometry_two_rect_grid_bounds"
    subsystem   := "Rust/NativeGeometry"
    sourceFile  := "src/ProGPU.Rust/src/native_geometry/query/compat/rectangle_boolean.rs"
    sourceLines := "L58-L81"
    summary     := "Two-rectangle Boolean grid has <= 9 cells and <= 36 boundary edges fitting fixed [GridEdge; 36]." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_paint_shoelace_edge_antisymmetric"
    subsystem   := "Rust/Paint"
    sourceFile  := "src/ProGPU.Rust/src/paint/fill_path/winding.rs"
    sourceLines := "L49-L62"
    summary     := "Shoelace 2D cross-product term is antisymmetric under edge reversal." }
]

private def lawsChunk35 : List LawEntry := [
  { theoremName := "ProGpuLean.DirectNativeRust.rust_paint_shoelace_triangle_translation_invariant"
    subsystem   := "Rust/Paint"
    sourceFile  := "src/ProGPU.Rust/src/paint/fill_path/winding.rs"
    sourceLines := "L49-L62"
    summary     := "Shoelace signed polygon area is strictly invariant under 2D translation." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_picture_archive_nullable_count_roundtrip"
    subsystem   := "Rust/PictureArchive"
    sourceFile  := "src/ProGPU.Rust/src/picture_archive/io.rs"
    sourceLines := "L52-L61"
    summary     := "PictureArchive nullable count encoding (None=-1, Some(n)=n) round-trips losslessly." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_runtime_effect_uniform_size_aligned4_and_bounded"
    subsystem   := "Rust/RuntimeEffect"
    sourceFile  := "src/ProGPU.Rust/src/runtime_effect/bindings.rs"
    sourceLines := "L37-L57"
    summary     := "RuntimeUniformValue::size is 4-byte aligned and bounded by i32::MAX." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_shader_gradient_weights_partition_of_unity"
    subsystem   := "Rust/Shader"
    sourceFile  := "src/ProGPU.Rust/src/shader/gradient.rs"
    sourceLines := "L96-L111"
    summary     := "Clamped monotone gradient average_color stop intervals telescope to exact partition of unity." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_shader_toy_redaction_preserves_byte_length"
    subsystem   := "Rust/ShaderToy"
    sourceFile  := "src/ProGPU.Rust/src/shader_toy/glsl.rs"
    sourceLines := "L142-L195"
    summary     := "GLSL declaration redaction with ASCII spaces preserves exact source byte length without underflow." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_vector_round_rect_scaled_radii_non_overlap"
    subsystem   := "Rust/Vector"
    sourceFile  := "src/ProGPU.Rust/src/vector/round_rect.rs"
    sourceLines := "L190-L200"
    summary     := "Nine-patch corner radius proportional scaling guarantees scale*(l+r)<=W and scale*(t+b)<=H." },
  { theoremName := "ProGpuLean.DirectNativeRust.rust_tests_ray_tracing_luma_bounds"
    subsystem   := "Rust/Tests"
    sourceFile  := "src/ProGPU.Rust/tests/ray_tracing.rs"
    sourceLines := "L73-L81"
    summary     := "RGB8 ray-tracing test luma (r+g+b)/3 never overflows u16 and lies in [min, max] subset [0, 255]." }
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
  lawsChunk16 ++
  lawsChunk17 ++
  lawsChunk18 ++
  lawsChunk19 ++
  lawsChunk20 ++
  lawsChunk21 ++
  lawsChunk22 ++
  lawsChunk23 ++
  lawsChunk24 ++
  lawsChunk25 ++
  lawsChunk26 ++
  lawsChunk27 ++
  lawsChunk28 ++
  lawsChunk29 ++
  lawsChunk30 ++
  lawsChunk31 ++
  lawsChunk32 ++
  lawsChunk33 ++
  lawsChunk34 ++
  lawsChunk35

end ProGpuLean.Registry
