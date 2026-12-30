#pragma once

// Internal pipeline construction is compiled only after the selected WebGPU C
// header and ProGPU dispatch compatibility layer have declared WGPU types.
#include "progpu_native.h"
#include "progpu_native_gpu_records.hpp"
#include "progpu_webgpu_compat.hpp"

#include <cstdint>

struct progpu_native_engine;

WGPUTextureFormat texture_format(std::uint32_t value) noexcept;

progpu::native::gpu_uniforms create_uniforms(
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale) noexcept;

bool ensure_vector_shader(progpu_native_engine& engine);
bool ensure_image_shader(progpu_native_engine& engine);
bool create_pipeline(progpu_native_engine& engine);
bool ensure_solid_pipeline(progpu_native_engine& engine);
bool create_frame_uniform_binding(progpu_native_engine& engine);

WGPUBindGroup create_analytic_uniform_bind_group_for_buffer(
    progpu_native_engine& engine,
    WGPUBuffer uniform_buffer,
    WGPUBuffer brush_buffer,
    std::uint64_t brush_buffer_size,
    WGPUBuffer gradient_buffer,
    std::uint64_t gradient_buffer_size,
    const char* label);

bool ensure_analytic_material_buffers(
    progpu_native_engine& engine,
    std::uint64_t required_brush_size,
    std::uint64_t required_gradient_size);

bool ensure_analytic_brush_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_size);

bool create_analytic_pipeline(progpu_native_engine& engine);
bool create_analytic_resources(progpu_native_engine& engine);
bool create_analytic_bind_group_layouts(progpu_native_engine& engine);
bool create_analytic_masked_pipeline(progpu_native_engine& engine);
bool create_analytic_family_pipelines(progpu_native_engine& engine);
bool create_analytic_gradient_box_pipeline(progpu_native_engine& engine);
bool create_analytic_gradient_box_masked_pipeline(progpu_native_engine& engine);
bool create_analytic_gradient_box_chain_pipeline(progpu_native_engine& engine);
bool create_analytic_solid_path_pipeline(progpu_native_engine& engine);
bool create_analytic_solid_path_masked_pipeline(progpu_native_engine& engine);
bool create_analytic_solid_path_chain_pipeline(progpu_native_engine& engine);
bool create_analytic_brush_mask_pipeline(progpu_native_engine& engine);
bool create_text_bind_group_layouts(progpu_native_engine& engine);
bool create_text_pipeline(progpu_native_engine& engine);
bool create_text_masked_pipeline(progpu_native_engine& engine);
bool create_semantic_vector_mask_chain_pipeline(progpu_native_engine& engine);
bool create_semantic_text_mask_chain_pipeline(progpu_native_engine& engine);
bool create_semantic_mask_chain_layout(progpu_native_engine& engine);
bool create_semantic_image_mask_chain_pipelines(progpu_native_engine& engine);
bool create_semantic_image_effect_pipelines(progpu_native_engine& engine);
bool create_semantic_image_effect_mask_chain_pipeline(
    progpu_native_engine& engine);
WGPUBindGroup create_semantic_mask_chain_bind_group(
    progpu_native_engine& engine,
    WGPUSampler sampler,
    WGPUTextureView view,
    WGPUBuffer primary_uniform_buffer,
    WGPUBuffer chain_uniform_buffer);
bool create_path_resources(progpu_native_engine& engine);
struct path_raster_pipeline_requirements {
    bool linear_path = false;
    bool cubic_path = false;
    bool single_path = false;
    bool ordinary = false;
    bool inline_signed = false;
    bool linear_winding = false;
    bool split_leaf = false;
    bool split_boolean = false;
    bool split_signed = false;
};
bool ensure_path_raster_pipelines(
    progpu_native_engine& engine,
    const path_raster_pipeline_requirements& required);
// The render pipeline that writes rasters of a coverage staging buffer into the
// path atlas with one draw, as their copies would.
bool ensure_path_scatter_pipeline(progpu_native_engine& engine);
bool create_glyph_resources(progpu_native_engine& engine, bool require_vector_raster = true);
bool create_binary_glyph_resources(progpu_native_engine& engine);
bool ensure_text_style_buffer(
    progpu_native_engine& engine,
    std::uint64_t required_size);

// `preserve_content` copies the tiles of the atlas into the larger one: in the
// open scene encoder when there is one, after the raster work it holds.
bool resize_path_atlas(
    progpu_native_engine& engine,
    std::uint32_t requested_size,
    bool preserve_content);

// `preserve_content` copies the coverage of the atlas into the larger one.
bool resize_glyph_atlas(
    progpu_native_engine& engine,
    std::uint32_t requested_size,
    bool preserve_content);

bool recreate_glyph_atlas(progpu_native_engine& engine);

bool refresh_text_atlas_bind_group(progpu_native_engine& engine);
// The text uniform bind group of the frame uniforms with a style buffer of the
// caller's (the shared page of a tree of retained groups).
WGPUBindGroup create_text_uniform_bind_group_for_buffer(
    progpu_native_engine& engine,
    WGPUBuffer style_buffer,
    std::uint64_t style_buffer_size,
    const char* label);

WGPUBindGroup create_image_texture_bind_group(
    progpu_native_engine& engine,
    WGPUSampler sampler,
    WGPUTextureView view,
    const char* label);

bool create_image_binding_resources(progpu_native_engine& engine);
bool create_image_resources(progpu_native_engine& engine);
bool create_layer_binding_resources(progpu_native_engine& engine);
bool create_layer_resources(progpu_native_engine& engine);

WGPUBindGroup create_layer_mask_bind_group(
    progpu_native_engine& engine,
    WGPUSampler sampler,
    WGPUTextureView view,
    const char* label,
    WGPUBuffer uniform_buffer = nullptr,
    std::uint64_t uniform_offset = 0U);

// Takes a uniform slot for the analytic mask of a clip span and stages the
// uniforms in it. The bind group of the slot comes back with a reference of
// its own for the caller, who gives the slot back when the span goes.
WGPUBindGroup take_layer_mask_slot(
    progpu_native_engine& engine,
    const gpu_mask_sampling_uniforms& uniforms,
    std::uint32_t& slot);

bool create_layer_mask_binding_resources(progpu_native_engine& engine);
bool create_layer_mask_resources(progpu_native_engine& engine);
bool is_advanced_group_blend(std::uint32_t blend_mode) noexcept;

enum class layer_write_channels { all, rgb, alpha };

WGPURenderPipeline get_or_create_fixed_group_blend_pipeline(
    progpu_native_engine& engine,
    std::uint32_t blend_mode,
    bool masked,
    bool& cache_hit,
    bool coverage_only = false,
    layer_write_channels channels = layer_write_channels::all,
    bool linear_byte_opacity = false);

bool ensure_advanced_group_blend_source(
    progpu_native_engine& engine,
    std::uint32_t width,
    std::uint32_t height);

bool create_clip_chain_resources(progpu_native_engine& engine);
bool create_sampled_mask_composition_resources(progpu_native_engine& engine);

bool ensure_clip_buffer(
    progpu_native_engine& engine,
    WGPUBuffer& buffer,
    std::uint64_t& capacity,
    std::uint64_t required,
    progpu::native::webgpu::buffer_usage_flags usage,
    const char* label);

bool rebuild_clip_bind_groups(progpu_native_engine& engine);

bool ensure_clip_textures(
    progpu_native_engine& engine,
    std::uint32_t width,
    std::uint32_t height,
    std::uint32_t atlas_size);
