#pragma once

#include "progpu_native.h"

#ifndef PROGPU_NATIVE_EXPORT
#  define PROGPU_NATIVE_EXPORT PROGPU_NATIVE_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

/*
 * Persistent world-space GPU-resident spatial index and compute hit-testing ABI.
 *
 * Uses a 30-bit Morton Karras binary LBVH, an adaptive dynamic CSR tiled spatial grid
 * (with unlimited per-cell entries and an overflow bucket for oversized entities), and a
 * 2-level TLAS for O(G) group transform refits without rebuilding entity BLAS trees.
 *
 * Thread safety: concurrent read queries (query_point, query_hover_batch, query_marquee,
 * query_radius, get_stats) are thread-safe and share a read lock; mutations
 * (upload_entities, upsert_group_tlas, build_or_refit) acquire an exclusive write lock.
 */
typedef struct progpu_native_spatial_index progpu_native_spatial_index;

#define PROGPU_NATIVE_SPATIAL_INVALID_INDEX UINT32_C(0xffffffff)

#if defined(__cplusplus)
enum : uint32_t {
#else
enum {
#endif
    PROGPU_NATIVE_SPATIAL_ENTITY_KIND_MASK = 0x0000000fU,
    PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HIDDEN = 1U << 4U,
    PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_NON_PICKABLE = 1U << 5U,
    PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_HAS_SEGMENTS = 1U << 6U,
    PROGPU_NATIVE_SPATIAL_ENTITY_FLAG_GROUP_LOCAL = 1U << 7U,
    PROGPU_NATIVE_SPATIAL_ENTITY_CATEGORY_SHIFT = 8U,

    PROGPU_NATIVE_SPATIAL_BVH_FLAG_LEAF = 1U << 0U,
    PROGPU_NATIVE_SPATIAL_BVH_FLAG_VALID = 1U << 1U,

    PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NONE = 0U,
    PROGPU_NATIVE_SPATIAL_GROUP_FLAG_HIDDEN = 1U << 0U,
    PROGPU_NATIVE_SPATIAL_GROUP_FLAG_NON_PICKABLE = 1U << 1U,
    PROGPU_NATIVE_SPATIAL_GROUP_FLAG_ACTIVE = 1U << 2U,

    PROGPU_NATIVE_SPATIAL_BUILD_FULL = 0U,
    PROGPU_NATIVE_SPATIAL_BUILD_REFIT_ONLY = 1U << 0U,
    PROGPU_NATIVE_SPATIAL_BUILD_ENABLE_TILED_GRID = 1U << 1U,
    PROGPU_NATIVE_SPATIAL_BUILD_DISABLE_TILED_GRID = 1U << 2U
};

typedef enum progpu_native_spatial_entity_kind {
    PROGPU_NATIVE_SPATIAL_ENTITY_AABB = 0,
    PROGPU_NATIVE_SPATIAL_ENTITY_RECT = 1,
    PROGPU_NATIVE_SPATIAL_ENTITY_ELLIPSE = 2,
    PROGPU_NATIVE_SPATIAL_ENTITY_LINE = 3,
    PROGPU_NATIVE_SPATIAL_ENTITY_POLYLINE = 4,
    PROGPU_NATIVE_SPATIAL_ENTITY_CUBIC_BEZIER = 5,
    PROGPU_NATIVE_SPATIAL_ENTITY_ARC = 6,
    PROGPU_NATIVE_SPATIAL_ENTITY_POINT = 7
} progpu_native_spatial_entity_kind;

typedef enum progpu_native_spatial_segment_kind {
    PROGPU_NATIVE_SPATIAL_SEGMENT_LINE = 0,
    PROGPU_NATIVE_SPATIAL_SEGMENT_QUADRATIC_BEZIER = 1,
    PROGPU_NATIVE_SPATIAL_SEGMENT_CUBIC_BEZIER = 2,
    PROGPU_NATIVE_SPATIAL_SEGMENT_ARC = 3
} progpu_native_spatial_segment_kind;

typedef enum progpu_native_spatial_marquee_mode {
    /* Window selection: entity must lie completely inside the marquee region. */
    PROGPU_NATIVE_SPATIAL_MARQUEE_WINDOW = 0,
    /* Crossing selection: entity intersects, touches, or lies inside the marquee region. */
    PROGPU_NATIVE_SPATIAL_MARQUEE_CROSSING = 1
} progpu_native_spatial_marquee_mode;

typedef enum progpu_native_spatial_marquee_shape {
    PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_RECT = 0,
    PROGPU_NATIVE_SPATIAL_MARQUEE_SHAPE_ELLIPSE = 1
} progpu_native_spatial_marquee_shape;

typedef enum progpu_native_spatial_backend_kind {
    PROGPU_NATIVE_SPATIAL_BACKEND_CPU = 0,
    PROGPU_NATIVE_SPATIAL_BACKEND_GPU_COMPUTE = 1
} progpu_native_spatial_backend_kind;

/* Compact 32-byte spatial entity matching GpuSpatialIndex.wgsl::SpatialEntity. */
typedef struct progpu_native_spatial_entity {
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    uint32_t entity_id;
    uint32_t owner_id;
    uint32_t z_order;
    uint32_t kind_flags;
} progpu_native_spatial_entity;

/* Optional 16-byte span linking an entity to analytic segments and a TLAS group. */
typedef struct progpu_native_spatial_entity_span {
    uint32_t first_segment;
    uint32_t segment_count;
    uint32_t group_index;
    float stroke_half_width;
} progpu_native_spatial_entity_span;

/* 48-byte analytic segment/curve primitive matching GpuSpatialIndex.wgsl::SpatialSegment. */
typedef struct progpu_native_spatial_segment {
    float p0_x;
    float p0_y;
    float p1_x;
    float p1_y;
    float p2_x;
    float p2_y;
    float p3_x;
    float p3_y;
    uint32_t segment_kind;
    uint32_t entity_index;
    float half_width;
    uint32_t flags;
} progpu_native_spatial_segment;

/* 32-byte binary LBVH node matching GpuSpatialIndex.wgsl::SpatialBvhNode. */
typedef struct progpu_native_spatial_bvh_node {
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    uint32_t left_or_first;
    uint32_t right_or_count;
    uint32_t parent;
    uint32_t flags;
} progpu_native_spatial_bvh_node;

/* 64-byte TLAS group instance matching GpuSpatialIndex.wgsl::SpatialGroupInstance. */
typedef struct progpu_native_spatial_group_instance {
    float inv_m11;
    float inv_m12;
    float inv_m21;
    float inv_m22;
    float inv_m31;
    float inv_m32;
    float world_min_x;
    float world_min_y;
    float world_max_x;
    float world_max_y;
    uint32_t blas_root;
    uint32_t blas_node_count;
    uint32_t owner_id;
    uint32_t z_order;
    uint32_t flags;
    uint32_t group_id;
} progpu_native_spatial_group_instance;

/* 32-byte spatial query hit result matching GpuSpatialIndex.wgsl::SpatialHitResult. */
typedef struct progpu_native_spatial_hit_result {
    uint32_t hit;
    uint32_t entity_id;
    uint32_t owner_id;
    uint32_t entity_index;
    uint32_t z_order;
    float distance;
    float hit_x;
    float hit_y;
} progpu_native_spatial_hit_result;

typedef struct progpu_native_spatial_index_create_desc {
    uint32_t struct_size;
    uint32_t flags;
    /* Optional owning engine for GPU compute dispatch; NULL selects deterministic CPU mode. */
    progpu_native_engine* engine;
    /* Upper bound per grid axis (0 uses default 256). */
    uint32_t max_grid_dimension;
    /* Maximum covered cells before routing an oversized entity to the CSR overflow bucket (0 uses default 64). */
    uint32_t max_cells_per_entity;
} progpu_native_spatial_index_create_desc;

typedef struct progpu_native_spatial_group_tlas_desc {
    uint32_t struct_size;
    uint32_t group_id;
    uint32_t owner_id;
    uint32_t z_order;
    uint32_t flags;
    uint32_t first_entity;
    uint32_t entity_count;
    uint32_t has_explicit_inv_transform;
    progpu_native_affine_2d world_transform;
    progpu_native_affine_2d inv_transform;
} progpu_native_spatial_group_tlas_desc;

typedef struct progpu_native_spatial_point_query_desc {
    uint32_t struct_size;
    float x;
    float y;
    float pick_tolerance;
    uint32_t filter_mask;
    uint32_t use_inv_camera;
    progpu_native_affine_2d inv_camera;
} progpu_native_spatial_point_query_desc;

typedef struct progpu_native_spatial_marquee_query_desc {
    uint32_t struct_size;
    float min_x;
    float min_y;
    float max_x;
    float max_y;
    uint32_t mode;
    uint32_t shape;
    uint32_t filter_mask;
    uint32_t use_inv_camera;
    progpu_native_affine_2d inv_camera;
} progpu_native_spatial_marquee_query_desc;

typedef struct progpu_native_spatial_radius_query_desc {
    uint32_t struct_size;
    float x;
    float y;
    float radius;
    uint32_t filter_mask;
    uint32_t use_inv_camera;
    progpu_native_affine_2d inv_camera;
} progpu_native_spatial_radius_query_desc;

typedef struct progpu_native_spatial_index_stats {
    uint32_t struct_size;
    uint32_t entity_count;
    uint32_t segment_count;
    uint32_t bvh_node_count;
    uint32_t group_count;
    uint32_t grid_width;
    uint32_t grid_height;
    uint32_t grid_entry_count;
    uint32_t grid_overflow_count;
    uint32_t backend_kind;
    uint64_t blas_generation;
    uint64_t tlas_generation;
    float scene_min_x;
    float scene_min_y;
    float scene_max_x;
    float scene_max_y;
} progpu_native_spatial_index_stats;

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_create(
    const progpu_native_spatial_index_create_desc* desc,
    progpu_native_spatial_index** out_index);

PROGPU_NATIVE_EXPORT void progpu_native_spatial_index_destroy(
    progpu_native_spatial_index* index);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_upload_entities(
    progpu_native_spatial_index* index,
    const progpu_native_spatial_entity* entities,
    uint32_t entity_count,
    const progpu_native_spatial_entity_span* spans,
    uint32_t span_count,
    const progpu_native_spatial_segment* segments,
    uint32_t segment_count);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_upsert_group_tlas(
    progpu_native_spatial_index* index,
    const progpu_native_spatial_group_tlas_desc* group_desc);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_remove_group_tlas(
    progpu_native_spatial_index* index,
    uint32_t group_id);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_clear_groups(
    progpu_native_spatial_index* index);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_build_or_refit(
    progpu_native_spatial_index* index,
    uint32_t build_flags);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_point(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_point_query_desc* query,
    progpu_native_spatial_hit_result* out_results,
    uint32_t result_capacity,
    uint32_t* out_written_count,
    uint32_t* out_total_matches);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_hover_batch(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_point_query_desc* queries,
    uint32_t query_count,
    progpu_native_spatial_hit_result* out_top_hits);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_marquee(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_marquee_query_desc* query,
    progpu_native_spatial_hit_result* out_results,
    uint32_t result_capacity,
    uint32_t* out_written_count,
    uint32_t* out_total_matches);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_query_radius(
    const progpu_native_spatial_index* index,
    const progpu_native_spatial_radius_query_desc* query,
    progpu_native_spatial_hit_result* out_nearest_hit);

PROGPU_NATIVE_EXPORT progpu_native_status progpu_native_spatial_index_get_stats(
    const progpu_native_spatial_index* index,
    progpu_native_spatial_index_stats* out_stats);

PROGPU_NATIVE_EXPORT uint32_t progpu_native_spatial_index_get_wgsl_entry_point_count(void);

PROGPU_NATIVE_EXPORT const char* progpu_native_spatial_index_get_wgsl_entry_point(
    uint32_t index);

#ifdef __cplusplus
}
#endif
