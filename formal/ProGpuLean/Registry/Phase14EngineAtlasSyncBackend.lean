import ProGpuLean.Core.LawEntry

namespace ProGpuLean.Registry

def lawsPhase14EngineAtlasSyncBackend : List LawEntry := [
  -- ProGPU.Rust Engine, LevelGrid, RangeUpload, pack_f16 & Atlas/Text (src/ProGPU.Rust)
  LawEntry.mk "ProGpuLean.Performance.LevelGridAndRangeUploadPerf.level_grid_bailout_and_sort_key_order_preserving" "Performance/LevelGrid" "src/ProGPU.Rust/src/native_scene/engine/draw_bounds.rs" "L1-L160" "LevelGrid SEARCH_LIMIT bailout strictly exceeds cellHighest and (level<<4)|family preserves exact order.",
  LawEntry.mk "ProGpuLean.Performance.LevelGridAndRangeUploadPerf.align_up_sat_bounded_and_exact" "Performance/RangeUpload" "src/ProGPU.Rust/src/native_scene/engine/range_upload.rs" "L339-L355" "align_up_u64 saturating multiplication prevents u64::MAX wraparound while preserving exact alignment.",
  LawEntry.mk "ProGpuLean.Performance.LevelGridAndRangeUploadPerf.pack_f16_threshold_fix_eliminates_inf" "Performance/Records" "src/ProGPU.Rust/src/native_scene/engine/records.rs" "L75-L102" "pack_f16 0x477F_F000 (65520.0) saturation eliminates +Inf (0x7C00) for all finite f32 inputs.",
  LawEntry.mk "ProGpuLean.Performance.LevelGridAndRangeUploadPerf.transformed_aabb_encloses_corners_and_culls_translated" "Performance/Culling" "src/ProGPU.Rust/src/native_scene/engine/compiler.rs" "L5528-L5590" "cmd_culled_by_scissor transformed 4-corner AABB encloses all corners and accurately culls translated offscreen draws.",
  LawEntry.mk "ProGpuLean.Performance.AtlasPackingAndTextBidiBounds.atlas_height_class_ge_and_multiple_of_8" "Performance/Atlas" "src/ProGPU.Rust/src/text/glyph/atlas/packing.rs" "L1-L120" "Atlas 8px height-class quantization produces multiples of 8 >= max(v, 8).",
  LawEntry.mk "ProGpuLean.Performance.AtlasPackingAndTextBidiBounds.atlas_evict_never_returns_colr_zero_origin" "Performance/Atlas" "src/ProGPU.Rust/src/text/glyph/atlas/packing.rs" "L142-L175" "GlyphAtlas::evict skips region=none COLR sentinels so [0,0] perimeter gutter and shelf-0 glyphs are never overwritten.",
  LawEntry.mk "ProGpuLean.Performance.LevelGridAndRangeUploadPerf.atlas_empty_shelf_growth_preserves_max_tile_fit" "Performance/Atlas" "src/ProGPU.Rust/src/native_scene/engine/atlas.rs" "L331-L345" "Guarding row_height > 0 during atlas growth preserves shelf_y=2 so 4092px tiles fit in MAX_ATLAS_SIZE=4096.",
  LawEntry.mk "ProGpuLean.Performance.AtlasPackingAndTextBidiBounds.subpixel_quarter_quantization_phase_and_eighth_error" "Performance/Text" "src/ProGPU.Rust/src/text/paint/placement.rs" "L100-L120" "Quarter-pixel glyph placement produces phase in [0,3] with exact rounding error <= 1/8 px.",
  LawEntry.mk "ProGpuLean.Performance.AtlasPackingAndTextBidiBounds.bidi_stack_in_bounds_and_line_wrap_terminates" "Performance/Text" "src/ProGPU.Rust/src/text/unicode/bidi/resolve.rs" "L55-L120" "BiDi explicit stack stays <= 126 < 127 (zero OOB) and ManagedTextLayout wrapping terminates in <= N lines.",
  -- ProGPU.Native Mask Slots, Sync, WGSL Shaders & Browser Bridge (src/ProGPU.Native)
  LawEntry.mk "ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint.mask_slot_table_three_state_conservation_and_anti_aba" "Performance/MaskSlots" "src/ProGPU.Native/src/Backend/progpu_native_mask_uniform_slots.hpp" "L1-L120" "MaskSlotTable conserves free+taken+given=pages*256 across take/give/recycle with in-flight anti-ABA safety.",
  LawEntry.mk "ProGpuLean.Performance.NativeMaskSlotsAndSyncFootprint.webgpu_sync_recording_safe_and_inflight_bounded" "Performance/Sync" "src/ProGPU.Native/src/Backend/progpu_native_webgpu_synchronization.hpp" "L1-L120" "Active recording batches never retire early and throttling bounds in-flight GPU submissions <= 64.",
  LawEntry.mk "ProGpuLean.Performance.WgslAnalyticClipAndShadowBounds.wgsl_mirrored_clip_positive_and_drop_shadow_bounded" "Performance/Shaders" "src/ProGPU.Native/Shaders/NativeAnalyticClipCommon.wgsl" "L60-L75" "NativeAnalyticClipCommon abs(pixel) preserves mirrored clips and DropShadow radius <= 128 caps taps <= 66049.",
  LawEntry.mk "ProGpuLean.Performance.BrowserBridgeRefCountSafety.bridge_add_ref_never_wraps_to_zero" "Performance/Bridge" "src/ProGPU.Native/browser/Bridge/progpu_native_browser_bridge.cpp" "L378-L396" "Browser bridge add_ref_handle saturates at UINT32_MAX, preventing wraparound-to-0 premature release.",
  -- ProGPU.Backend Readback Buffer Safety (src/ProGPU.Backend)
  LawEntry.mk "ProGpuLean.Performance.BackendReadbackAndRingSafety.readback_buffer_alloc_cap_monotone_no_spurious_realloc" "Performance/Backend" "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs" "L60-L100" "Tracking _allocatedBufferSize separately prevents spurious GPU staging buffer reallocation on shrink-then-grow.",
  LawEntry.mk "ProGpuLean.Performance.BackendReadbackAndRingSafety.readback_64bit_row_copy_in_bounds" "Performance/Backend" "src/ProGPU.Backend/GpuTextureReadbackBuffer.cs" "L345-L358" "64-bit (nuint) multi-layer row copy offsets stay strictly within images*rowsPerImage*bytesPerRow without uint wrap."
]

end ProGpuLean.Registry
