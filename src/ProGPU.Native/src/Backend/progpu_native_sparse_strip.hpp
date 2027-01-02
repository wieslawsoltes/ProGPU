#pragma once

#include "progpu_native.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace progpu::native::sparse_strip {

inline constexpr std::uint32_t kMaxSubdiv = 32U;
inline constexpr float kFlattenTolerance = 0.25F;
inline constexpr std::uint32_t kSentinel = 0xFFFFFFFFU;
inline constexpr std::uint32_t kFlagSolidSpan = 0x10000U;

inline constexpr std::uint32_t kIndirectBin = 0U;
inline constexpr std::uint32_t kIndirectPad = 1U;
inline constexpr std::uint32_t kIndirectSortLocal = 2U;
inline constexpr std::uint32_t kIndirectScanTilesLocal = 3U;
inline constexpr std::uint32_t kIndirectScanTilesBlocks = 4U;
inline constexpr std::uint32_t kIndirectScatterTiles = 5U;
inline constexpr std::uint32_t kIndirectRasterizeTiles = 6U;
inline constexpr std::uint32_t kIndirectCountRows = 7U;
inline constexpr std::uint32_t kIndirectScanRowsLocal = 8U;
inline constexpr std::uint32_t kIndirectScanRowsBlocks = 9U;
inline constexpr std::uint32_t kIndirectEmitStrips = 10U;
inline constexpr std::uint32_t kIndirectSortStepsBase = 12U;

// Exact WGSL layout structs verified by static_assert against SparseStripCompute.wgsl
// and SparseStripComposite.wgsl.

struct SparseStripUniforms {
    std::uint32_t viewport_width = 0U;
    std::uint32_t viewport_height = 0U;
    std::uint32_t tile_cols = 0U;
    std::uint32_t tile_rows = 0U;
    std::uint32_t path_count = 0U;
    std::uint32_t raw_segment_count = 0U;
    std::uint32_t max_flat_lines = 0U;
    std::uint32_t max_tile_segments = 0U;
    std::uint32_t max_active_tiles = 0U;
    std::uint32_t max_active_rows = 0U;
    std::uint32_t max_strips = 0U;
    std::uint32_t max_alpha_cols = 0U;
    float dpi_scale = 1.0F;
    float clear_r = 0.0F;
    float clear_g = 0.0F;
    float clear_b = 0.0F;
    float clear_a = 0.0F;
    std::uint32_t sort_step_count = 0U;
    std::uint32_t pad0 = 0U;
    std::uint32_t pad1 = 0U;
};
static_assert(sizeof(SparseStripUniforms) == 80U, "SparseStripUniforms WGSL size mismatch");

struct SparseCompositeUniforms {
    std::uint32_t viewport_width = 0U;
    std::uint32_t viewport_height = 0U;
    std::uint32_t max_alpha_cols = 0U;
    std::uint32_t pad0 = 0U;
    float dpi_scale = 1.0F;
    float pad1 = 0.0F;
    float pad2 = 0.0F;
    float pad3 = 0.0F;
};
static_assert(sizeof(SparseCompositeUniforms) == 32U, "SparseCompositeUniforms WGSL size mismatch");

static_assert(sizeof(progpu_native_sparse_strip_path_desc) == 144U,
    "SparsePathDescriptor WGSL size mismatch");
static_assert(sizeof(progpu_native_sparse_strip_segment) == 48U,
    "SparseCurveSegment WGSL size mismatch");
static_assert(sizeof(progpu_native_sparse_strip_gradient_stop) == 32U,
    "SparseGradientStop WGSL size mismatch");

struct FlatLine {
    float p0[2] = {0.0F, 0.0F};
    float p1[2] = {0.0F, 0.0F};
    std::uint32_t path_index = 0U;
    std::uint32_t dir_flag = 0U;
    std::uint32_t pad0 = 0U;
    std::uint32_t pad1 = 0U;
};
static_assert(sizeof(FlatLine) == 32U, "FlatLine WGSL size mismatch");

struct TileSegment {
    float p0[2] = {0.0F, 0.0F};
    float p1[2] = {0.0F, 0.0F};
    std::uint32_t dir_flag = 0U;
    std::uint32_t pad0 = 0U;
};
static_assert(sizeof(TileSegment) == 24U, "TileSegment WGSL size mismatch");

struct TileSortEntry {
    std::uint32_t path_index = 0U;
    std::uint32_t tile_xy = 0U;
    std::uint32_t seg_index = 0U;
    std::uint32_t pad0 = 0U;
};
static_assert(sizeof(TileSortEntry) == 16U, "TileSortEntry WGSL size mismatch");

struct ActiveTile {
    std::uint32_t path_index = 0U;
    std::uint32_t tile_xy = 0U;
    std::uint32_t seg_start = 0U;
    std::uint32_t seg_end = 0U;
    float row_delta[4] = {0.0F, 0.0F, 0.0F, 0.0F};
};
static_assert(sizeof(ActiveTile) == 32U, "ActiveTile WGSL size mismatch");

struct ActiveRow {
    std::uint32_t path_index = 0U;
    std::uint32_t tile_y = 0U;
    std::uint32_t tile_start = 0U;
    std::uint32_t tile_end = 0U;
    std::uint32_t strip_count = 0U;
    std::uint32_t alpha_count = 0U;
    std::uint32_t strip_offset = 0U;
    std::uint32_t alpha_offset = 0U;
};
static_assert(sizeof(ActiveRow) == 32U, "ActiveRow WGSL size mismatch");

struct SparseStrip {
    std::uint32_t path_index = 0U;
    std::uint32_t tile_x_and_y = 0U;
    std::uint32_t tile_count_flags = 0U;
    std::uint32_t alpha_or_offset = 0U;
};
static_assert(sizeof(SparseStrip) == 16U, "SparseStrip WGSL size mismatch");

struct SparseCountersGpu {
    std::uint32_t flat_line_count = 0U;
    std::uint32_t tile_seg_count = 0U;
    std::uint32_t active_tile_seg_count = 0U;
    std::uint32_t padded_sort_count = 0U;
    std::uint32_t active_tile_count = 0U;
    std::uint32_t active_row_count = 0U;
    std::uint32_t strip_count = 0U;
    std::uint32_t alpha_col_count = 0U;
    std::uint32_t overflow_flags = 0U;
    std::uint32_t pad0 = 0U;
    std::uint32_t pad1 = 0U;
    std::uint32_t pad2 = 0U;
};
static_assert(sizeof(SparseCountersGpu) == 48U, "SparseCounters WGSL size mismatch");

struct DispatchIndirectSlot {
    std::uint32_t x = 0U;
    std::uint32_t y = 0U;
    std::uint32_t z = 0U;
    std::uint32_t pad = 0U;
};
static_assert(sizeof(DispatchIndirectSlot) == 16U, "DispatchIndirectSlot WGSL size mismatch");

struct DrawIndirectArgs {
    std::uint32_t vertex_count = 0U;
    std::uint32_t instance_count = 0U;
    std::uint32_t first_vertex = 0U;
    std::uint32_t first_instance = 0U;
};
static_assert(sizeof(DrawIndirectArgs) == 16U, "DrawIndirectArgs WGSL size mismatch");

struct SortStepSpec {
    std::uint32_t stage_k = 0U;
    std::uint32_t step_j = 0U;
    std::uint32_t is_local_merge = 0U;
    std::uint32_t pad0 = 0U;
};
static_assert(sizeof(SortStepSpec) == 16U, "SortStepSpec WGSL size mismatch");

struct alignas(256) SortStepUniformAligned {
    std::uint32_t stage_k = 0U;
    std::uint32_t step_j = 0U;
    std::uint32_t pad[62] = {};
};
static_assert(sizeof(SortStepUniformAligned) == 256U, "SortStepUniformAligned size mismatch");

struct CpuStripBuildResult {
    std::vector<SparseStrip> strips;
    std::vector<std::uint32_t> alphas;
    SparseCountersGpu counters{};
};

progpu_native_status resolve_execution_path(
    std::uint32_t preference,
    bool compute_supported,
    std::uint32_t* out_path) noexcept;

CpuStripBuildResult build_strips_scalar(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale);

CpuStripBuildResult build_strips_simd(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale);

SparseCountersGpu render_scalar(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    const progpu_native_sparse_strip_gradient_stop* stops,
    std::uint32_t stop_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    std::uint32_t* out_rgba);

SparseCountersGpu render_simd(
    const progpu_native_sparse_strip_path_desc* paths,
    std::uint32_t path_count,
    const progpu_native_sparse_strip_segment* segments,
    std::uint32_t segment_count,
    const progpu_native_sparse_strip_gradient_stop* stops,
    std::uint32_t stop_count,
    std::uint32_t width,
    std::uint32_t height,
    float dpi_scale,
    const float clear_color[4],
    std::uint32_t* out_rgba);

}  // namespace progpu::native::sparse_strip
