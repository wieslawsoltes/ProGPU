#pragma once

#include <stddef.h>
#include <stdint.h>

#include "progpu_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/* Synchronized Engineering CAD 3D visualization modes across WGSL, C#, Rust, and C++. */
typedef enum progpu_native_cad_visualization_mode {
    PROGPU_NATIVE_CAD_VIZ_PBR_REALISTIC = 0,
    PROGPU_NATIVE_CAD_VIZ_CAD_SHADED = 1,
    PROGPU_NATIVE_CAD_VIZ_GOOCH_TECHNICAL = 2,
    PROGPU_NATIVE_CAD_VIZ_MATCAP_CLAY = 3,
    PROGPU_NATIVE_CAD_VIZ_ZEBRA_STRIPES = 4,
    PROGPU_NATIVE_CAD_VIZ_SCALAR_COLORMAP = 5,
    PROGPU_NATIVE_CAD_VIZ_CURVATURE_ANALYSIS = 6,
    PROGPU_NATIVE_CAD_VIZ_DRAFT_ANGLE_ANALYSIS = 7,
    PROGPU_NATIVE_CAD_VIZ_NORMALS_DIAGNOSTIC = 8,
    PROGPU_NATIVE_CAD_VIZ_FLAT_UNLIT = 9,
    PROGPU_NATIVE_CAD_VIZ_HIDDEN_LINE = 10
} progpu_native_cad_visualization_mode;

/* Synchronized scientific colormap palettes across WGSL, C#, Rust, and C++. */
typedef enum progpu_native_cad_colormap {
    PROGPU_NATIVE_CAD_COLORMAP_VIRIDIS = 0,
    PROGPU_NATIVE_CAD_COLORMAP_PLASMA = 1,
    PROGPU_NATIVE_CAD_COLORMAP_TURBO = 2,
    PROGPU_NATIVE_CAD_COLORMAP_COOLWARM = 3,
    PROGPU_NATIVE_CAD_COLORMAP_GRAYSCALE = 4,
    PROGPU_NATIVE_CAD_COLORMAP_INFERNO = 5
} progpu_native_cad_colormap;

/* Synchronized GPU compute culling bitmask. */
typedef enum progpu_native_cad_culling_flags {
    PROGPU_NATIVE_CAD_CULL_NONE = 0,
    PROGPU_NATIVE_CAD_CULL_FRUSTUM = 1u << 0,
    PROGPU_NATIVE_CAD_CULL_HIZ_OCCLUSION = 1u << 1,
    PROGPU_NATIVE_CAD_CULL_SECTION_BOUNDS = 1u << 2,
    PROGPU_NATIVE_CAD_CULL_SINGLE_FRAME_DEPTH_PREPASS = 1u << 3
} progpu_native_cad_culling_flags;

/* 80-byte CAD mega-buffer vertex matching CadVertex (WGSL), GpuCadVertex (C#/Rust). */
typedef struct progpu_native_cad_vertex {
    float position_scalar[4];
    float normal_subpart[4];
    float tangent[4];
    float uv01[4];
    float color[4];
} progpu_native_cad_vertex;

/* 48-byte analytic clipping / section plane matching CadClippingPlane (WGSL). */
typedef struct progpu_native_cad_clipping_plane {
    float plane_equation[4];
    float cap_color[4];
    float hatch_params[4];
} progpu_native_cad_clipping_plane;

/* 80-byte CAD light entry matching CadLight (WGSL). */
typedef struct progpu_native_cad_light {
    float metadata[4];
    float color[4];
    float position_range[4];
    float direction_inner_cos[4];
    float attenuation_outer_cos[4];
} progpu_native_cad_light;

/* 1024-byte CAD viewport uniform block matching CadViewportUniforms (WGSL/C#/Rust). */
typedef struct progpu_native_cad_viewport_uniforms {
    float projection[16];
    float view[16];
    float view_projection[16];
    float inverse_view_projection[16];
    float camera_position_near[4];
    float camera_forward_far[4];
    float viewport_params[4];
    float hiz_params[4];
    uint32_t cull_instance_count;
    uint32_t cull_batch_count;
    uint32_t cull_flags;
    uint32_t active_clip_plane_count;
    uint32_t visualization_mode;
    uint32_t colormap;
    uint32_t light_count;
    uint32_t render_flags;
    float ambient_and_env[4];
    float ground_and_exposure[4];
    float wireframe_color[4];
    float wireframe_params[4];
    float edge_visible_color[4];
    float edge_occluded_color[4];
    float edge_options0[4];
    float edge_options1[4];
    float scientific_params[4];
    float draft_pull_direction[4];
    float frustum_planes[24];
    progpu_native_cad_clipping_plane clip_planes[8];
    float section_cap_params[4];
    float section_cap_origin[4];
} progpu_native_cad_viewport_uniforms;

/* 192-byte bindless glTF 2.0 PBR material entry matching CadPbrMaterial (WGSL). */
typedef struct progpu_native_cad_pbr_material {
    float base_color_factor[4];
    float emissive_factor_strength[4];
    float pbr_params[4];
    float extra_params[4];
    int32_t texture_layers0[4];
    int32_t texture_layers1[4];
    float base_color_uv_transform[4];
    float mr_uv_transform[4];
    float normal_uv_transform[4];
    float occlusion_uv_transform[4];
    float emissive_uv_transform[4];
    float uv_rotations[4];
} progpu_native_cad_pbr_material;

/* 64-byte mesh batch entry matching CadMeshBatch (WGSL). */
typedef struct progpu_native_cad_mesh_batch {
    uint32_t first_index;
    uint32_t index_count;
    int32_t base_vertex;
    uint32_t edge_offset;
    uint32_t edge_count;
    uint32_t first_visible_slot;
    uint32_t instance_capacity;
    uint32_t flags;
    float local_bounds_min[4];
    float local_bounds_max[4];
} progpu_native_cad_mesh_batch;

/* 224-byte per-instance GPU descriptor matching CadInstance (WGSL). */
typedef struct progpu_native_cad_instance {
    float model_transform[16];
    float normal_transform[16];
    float world_bounds_center_radius[4];
    float world_bounds_extent[4];
    float tint_color[4];
    float highlight_color[4];
    uint32_t mesh_batch_index;
    uint32_t material_index;
    uint32_t flags;
    uint32_t object_id;
    uint32_t clip_plane_mask;
    float scalar_min;
    float scalar_max;
    float highlight_intensity;
} progpu_native_cad_instance;

/* 80-byte CAD feature edge matching CadFeatureEdge (WGSL). */
typedef struct progpu_native_cad_feature_edge {
    float start_pos[4];
    float end_pos[4];
    float first_normal[4];
    float second_normal[4];
    uint32_t topology;
    uint32_t sub_part_id;
    uint32_t reserved[2];
} progpu_native_cad_feature_edge;

/* 32-byte GPU compute culling telemetry counters matching CadCullStats (WGSL). */
typedef struct progpu_native_cad_cull_stats {
    uint32_t total_instances;
    uint32_t frustum_culled;
    uint32_t occlusion_culled;
    uint32_t section_culled;
    uint32_t hidden_culled;
    uint32_t visible_opaque;
    uint32_t visible_transparent;
    uint32_t visible_edge_instances;
} progpu_native_cad_cull_stats;

/* Capability & GPU layout contract report for the Engineering CAD 3D pipeline. */
typedef struct progpu_native_cad_3d_capabilities {
    uint32_t struct_size;
    uint32_t supports_indirect_instancing;
    uint32_t supports_bindless_texture_array;
    uint32_t supports_compute_frustum_hiz_culling;
    uint32_t supports_analytic_section_planes;
    uint32_t supports_stencil_section_caps;
    uint32_t supports_weighted_blended_oit;
    uint32_t supports_gpu_wireframe_and_edges;
    uint32_t max_clipping_planes;
    uint32_t max_bindless_texture_layers;
    uint32_t max_lights;
    uint32_t gpu_vertex_stride_bytes;
    uint32_t gpu_material_stride_bytes;
    uint32_t gpu_instance_stride_bytes;
    uint32_t gpu_feature_edge_stride_bytes;
} progpu_native_cad_3d_capabilities;

/* Queries the synchronized Engineering CAD 3D pipeline capabilities and ABI strides. */
PROGPU_NATIVE_API progpu_native_status progpu_native_query_cad_3d_capabilities(
    progpu_native_cad_3d_capabilities* out_capabilities);

/* Extracts 6 normalized inward-pointing WebGPU [0,1] frustum planes (24 floats)
 * from a 16-float row-vector view-projection matrix. */
PROGPU_NATIVE_API progpu_native_status progpu_native_cad_3d_extract_frustum_planes(
    const float view_projection_16[16],
    float out_planes_24[24]);

/* Transforms a local AABB into world space via Arvo's exact method for a row-vector 4x4 matrix. */
PROGPU_NATIVE_API progpu_native_status progpu_native_cad_3d_transform_aabb(
    const float local_min_3[3],
    const float local_max_3[3],
    const float model_16[16],
    float out_world_min_3[3],
    float out_world_max_3[3]);

#ifdef __cplusplus
}
#endif
