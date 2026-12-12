#pragma once

#include "progpu_native_engine.hpp"

namespace progpu::native::execution {

bool ensure_native_fast_uniform_layout(progpu_native_engine& engine);
bool ensure_native_solid_box_pipeline(progpu_native_engine& engine);
bool ensure_native_solid_box_opaque_pipeline(progpu_native_engine& engine);
bool ensure_native_stroke_pipeline(progpu_native_engine& engine);
bool ensure_native_fast_pipelines(progpu_native_engine& engine);
bool ensure_native_monotone_area_pipeline(progpu_native_engine& engine);
bool ensure_native_image_clip_pipeline(progpu_native_engine& engine);
bool ensure_native_text_clip_uniform_layout(progpu_native_engine& engine);
bool ensure_native_text_clip_only_pipeline(progpu_native_engine& engine);
bool ensure_native_text_upright_pipeline(progpu_native_engine& engine);
bool ensure_native_ui_batch_pipeline(progpu_native_engine& engine);
bool ensure_native_text_clip_pipeline(progpu_native_engine& engine);
bool ensure_inline_analytic_clip_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes);
bool ensure_native_fast_uniform_bind_group(progpu_native_engine& engine);
bool ensure_native_text_clip_uniform_bind_group(progpu_native_engine& engine);
bool ensure_semantic_layer_fast_bindings(
    progpu_native_engine& engine,
    semantic_layer_slot& slot);
bool ensure_solid_box_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes);
bool ensure_stroke_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes);
bool ensure_monotone_area_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_bytes);
bool create_inline_analytic_mask_uniforms(
    const std::byte* bytes,
    const progpu_native_scene_resource& resource,
    const semantic::scissor& target_extent,
    float dpi_scale,
    const progpu_native_scene_presentation& presentation,
    std::array<gpu_mask_sampling_uniforms, 4U>& out_uniforms,
    std::uint32_t& out_count) noexcept;

} // namespace progpu::native::execution
