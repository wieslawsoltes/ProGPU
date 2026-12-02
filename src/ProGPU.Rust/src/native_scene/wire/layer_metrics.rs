//! Original pointer-free layer GPU receipt for direct and retained scene replay.
use super::*;

record!(LayerMetrics, 200, {
    struct_size: u32, texture_width: u32, texture_height: u32, texture_generation: u32,
    allocation_count: u32, content_pass_count: u32, composite_pass_count: u32, cache_hit: u32,
    texture_bytes: u64, vertex_upload_bytes: u64, uniform_upload_bytes: u64,
    mask_kind: u32, mask_revision: u32, mask_bind_group_generation: u32,
    mask_bind_group_cache_hit: u32, mask_uniform_upload_bytes: u64,
    clip_path_count: u32, clip_rasterized_path_count: u32, clip_pass_count: u32,
    clip_cache_hit: u32, clip_path_upload_bytes: u64, clip_coverage_staging_bytes: u64,
    clip_texture_bytes: u64, effect_kind: u32, effect_revision: u32, effect_pass_count: u32,
    effect_cache_hit: u32, effect_uniform_upload_bytes: u64, effect_texture_bytes: u64,
    effect_count: u32, effect_chain_revision: u32, effect_texture_generation: u32,
    effect_allocation_count: u32, blend_mode: u32, blend_source_pass_count: u32,
    blend_pipeline_cache_hit: u32, blend_source_texture_generation: u32,
    blend_source_allocation_count: u32, reserved: u32, blend_source_texture_bytes: u64,
});
