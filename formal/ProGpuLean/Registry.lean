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

def allLaws : List LawEntry :=
  lawsChunk0 ++
  lawsChunk1 ++
  lawsChunk2 ++
  lawsChunk3 ++
  lawsChunk4 ++
  lawsChunk5 ++
  lawsChunk6 ++
  lawsChunk7 ++
  lawsChunk8

end ProGpuLean.Registry
