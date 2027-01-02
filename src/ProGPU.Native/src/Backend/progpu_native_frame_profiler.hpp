#pragma once

#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace progpu::profiler {

inline constexpr std::uint32_t kPgfcMagic = 0x43464750U; // "PGFC"
inline constexpr std::uint32_t kPgfcVersion = 1U;
inline constexpr std::uint32_t kPgfcEndianMarker = 0x01020304U;
inline constexpr std::size_t kPgfcAlignment = 8U;
inline constexpr std::size_t kPgfcHeaderSize = 64U;
inline constexpr std::size_t kPgfcPassRecordSize = 64U;
inline constexpr std::size_t kPgfcMemoryRecordSize = 80U;
inline constexpr std::size_t kPgfcTrailerSize = 64U;
inline constexpr std::uint32_t kPgfcMaxPasses = 4096U;
/// Maximum passes with hardware WebGPU timestamp pairs in a single query set (WebGPU cap: 4096 queries).
inline constexpr std::uint32_t kPgfcMaxTimestampedPasses = 2048U;
inline constexpr std::uint32_t kPgfcMaxTimestampQueries = kPgfcMaxTimestampedPasses * 2U;
inline constexpr std::uint32_t kPgfcMaxLabelBytes = 1024U * 1024U;
inline constexpr std::uint32_t kPgfcMaxCommandStreamBytes = 512U * 1024U * 1024U;
inline constexpr std::uint32_t kPgfcMaxOverdrawPixels = 64U * 1024U * 1024U;
inline constexpr std::uint32_t kPgfcNoParentPass = 0xffffffffU;
inline constexpr std::uint32_t kPgfcNoTimestampSlot = 0xffffffffU;
inline constexpr std::uint32_t kOverdrawBoxFlagDisabled = 2U;

inline constexpr std::uint64_t kFnv1aOffsetBasis = 0xcbf29ce484222325ULL;
inline constexpr std::uint64_t kFnv1aPrime = 0x00000100000001b3ULL;

inline constexpr std::uint32_t kCaptureFlagHasTimestamps = 1U << 0U;
inline constexpr std::uint32_t kCaptureFlagHasOverdraw = 1U << 1U;
inline constexpr std::uint32_t kCaptureFlagHasCommandStream = 1U << 2U;
inline constexpr std::uint32_t kCaptureFlagHasFramebufferHash = 1U << 3U;
inline constexpr std::uint32_t kCaptureFlagHasFormalAttestation = 1U << 4U;

inline constexpr std::uint32_t kMemoryBudgetFlagGpuExceeded = 1U << 0U;
inline constexpr std::uint32_t kMemoryBudgetFlagStagingExceeded = 1U << 1U;
inline constexpr std::uint32_t kMemoryBudgetFlagPassTimeExceeded = 1U << 2U;
inline constexpr std::uint32_t kMemoryBudgetFlagOverdrawExceeded = 1U << 3U;

inline constexpr std::uint32_t kReplayGateFlagCommandStreamMatched = 1U << 0U;
inline constexpr std::uint32_t kReplayGateFlagPassGraphMatched = 1U << 1U;
inline constexpr std::uint32_t kReplayGateFlagOverdrawMatched = 1U << 2U;
inline constexpr std::uint32_t kReplayGateFlagMemoryBudgetPassed = 1U << 3U;
inline constexpr std::uint32_t kReplayGateFlagTextProofAttested = 1U << 4U;
inline constexpr std::uint32_t kReplayGateFlagGeometryProofAttested = 1U << 5U;
inline constexpr std::uint32_t kReplayGateFlagFramebufferMatched = 1U << 6U;

enum class frame_pass_kind : std::uint32_t {
    render = 1U,
    compute = 2U,
    copy = 3U,
    mask = 4U,
    overdraw = 5U,
    present = 6U,
};

struct frame_pass_record final {
    std::uint32_t pass_index = 0U;
    frame_pass_kind kind = frame_pass_kind::render;
    std::uint32_t parent_pass_index = kPgfcNoParentPass;
    std::uint32_t draw_calls = 0U;
    std::uint32_t dispatch_calls = 0U;
    std::uint32_t primitive_count = 0U;
    std::uint32_t begin_timestamp_slot = kPgfcNoTimestampSlot;
    std::uint32_t end_timestamp_slot = kPgfcNoTimestampSlot;
    std::uint64_t gpu_begin_ticks = 0ULL;
    std::uint64_t gpu_end_ticks = 0ULL;
    std::uint64_t gpu_duration_ns = 0ULL;
    std::uint64_t cpu_encode_ns = 0ULL;
    std::string label;
};

struct frame_memory_budget_policy final {
    std::uint64_t max_gpu_bytes = 0ULL;
    std::uint64_t max_staging_bytes = 0ULL;
    std::uint64_t suspend_target_bytes = 0ULL;
    std::uint64_t max_frame_gpu_duration_ns = 0ULL;
    std::uint32_t max_overdraw_depth = 0U;
    std::uint32_t max_mean_overdraw_milli = 0U;

    [[nodiscard]] constexpr bool is_valid() const noexcept {
        return !(suspend_target_bytes > 0ULL && max_gpu_bytes > 0ULL &&
                 suspend_target_bytes > max_gpu_bytes);
    }
};

struct frame_memory_budget_record final {
    std::uint64_t max_gpu_bytes = 0ULL;
    std::uint64_t max_staging_bytes = 0ULL;
    std::uint64_t suspend_target_bytes = 0ULL;
    std::uint64_t owned_buffer_bytes = 0ULL;
    std::uint64_t owned_texture_bytes = 0ULL;
    std::uint64_t staging_upload_bytes = 0ULL;
    std::uint64_t peak_gpu_bytes = 0ULL;
    std::uint32_t owned_buffer_count = 0U;
    std::uint32_t owned_texture_count = 0U;
    std::uint32_t budget_flags = 0U;
    std::uint32_t utilization_bps = 0U;
    float timestamp_period_ns = 1.0f;

    [[nodiscard]] constexpr std::uint64_t total_owned_gpu_bytes() const noexcept {
        return (owned_buffer_bytes > UINT64_MAX - owned_texture_bytes)
            ? UINT64_MAX
            : (owned_buffer_bytes + owned_texture_bytes);
    }

    [[nodiscard]] constexpr bool is_within_budget() const noexcept {
        return budget_flags == 0U;
    }
};

struct frame_overdraw_box final {
    std::uint32_t min_x = 0U;
    std::uint32_t min_y = 0U;
    std::uint32_t max_x = 0U;
    std::uint32_t max_y = 0U;
    std::uint32_t weight = 1U;
    std::uint32_t pass_index = 0U;
    std::uint32_t flags = 1U;
    std::uint32_t reserved = 0U;
};
static_assert(sizeof(frame_overdraw_box) == 32U);

struct overdraw_heatmap_stats final {
    std::uint32_t width = 0U;
    std::uint32_t height = 0U;
    std::uint32_t covered_pixels = 0U;
    std::uint64_t total_overdraw = 0ULL;
    std::uint32_t max_overdraw = 0U;
    std::uint32_t mean_overdraw_milli = 0U;
    std::uint32_t buckets[7] = {0U, 0U, 0U, 0U, 0U, 0U, 0U};
};

struct frame_determinism_trailer final {
    std::uint64_t command_stream_hash = 0ULL;
    std::uint64_t pass_graph_hash = 0ULL;
    std::uint64_t overdraw_hash = 0ULL;
    std::uint64_t framebuffer_hash = 0ULL;
    std::uint64_t text_proof_digest = 0ULL;
    std::uint64_t geometry_proof_digest = 0ULL;
    std::uint32_t gate_flags = 0U;
    std::uint64_t archive_checksum = 0ULL;
};

struct frame_graph_capture final {
    std::uint64_t frame_index = 0ULL;
    std::uint32_t viewport_width = 0U;
    std::uint32_t viewport_height = 0U;
    float dpi_scale = 1.0f;
    std::uint32_t target_format = 0U;
    std::uint32_t flags = 0U;
    std::vector<frame_pass_record> passes;
    frame_memory_budget_record memory_budget{};
    std::vector<std::uint8_t> command_stream;
    std::uint32_t overdraw_width = 0U;
    std::uint32_t overdraw_height = 0U;
    std::vector<std::uint8_t> overdraw_grid;
    frame_determinism_trailer trailer{};

    [[nodiscard]] std::uint64_t total_gpu_duration_ns() const noexcept;
    [[nodiscard]] std::uint64_t total_cpu_encode_ns() const noexcept;
    [[nodiscard]] overdraw_heatmap_stats overdraw_stats() const noexcept;
};

struct frame_replay_verification_report final {
    bool passed = false;
    std::uint32_t gate_flags = 0U;
    std::uint32_t budget_violations = 0U;
    bool command_stream_matched = false;
    bool pass_graph_matched = false;
    bool overdraw_matched = false;
    bool framebuffer_matched = false;
    bool text_proof_attested = false;
    bool geometry_proof_attested = false;
    std::uint64_t baseline_gpu_duration_ns = 0ULL;
    std::uint64_t replay_gpu_duration_ns = 0ULL;
    std::uint64_t replay_owned_gpu_bytes = 0ULL;
    std::uint32_t replay_max_overdraw = 0U;
    std::uint32_t replay_mean_overdraw_milli = 0U;
    std::string failure_summary;
};

[[nodiscard]] bool try_align_up_8(std::uint64_t value, std::uint64_t& aligned) noexcept;
[[nodiscard]] std::uint64_t compute_fnv1a64(
    const std::uint8_t* data, std::size_t size, std::uint64_t seed = kFnv1aOffsetBasis) noexcept;
[[nodiscard]] std::uint64_t compute_pass_graph_hash(
    const std::vector<frame_pass_record>& passes) noexcept;
[[nodiscard]] std::uint64_t compute_overdraw_hash(
    std::uint32_t width, std::uint32_t height, const std::vector<std::uint8_t>& grid) noexcept;

[[nodiscard]] bool try_allocate_timestamp_pair(
    std::uint32_t pass_index,
    std::uint32_t max_passes,
    std::uint32_t& begin_slot,
    std::uint32_t& end_slot) noexcept;

[[nodiscard]] std::uint64_t compute_timestamp_duration_ns(
    std::uint64_t begin_ticks,
    std::uint64_t end_ticks,
    float timestamp_period_ns) noexcept;

[[nodiscard]] bool try_compute_logical_texture_bytes(
    std::uint32_t width,
    std::uint32_t height,
    std::uint32_t depth_or_layers,
    std::uint32_t mip_levels,
    std::uint32_t sample_count,
    std::uint32_t texel_bytes,
    bool is_volume_3d,
    std::uint64_t& total_bytes) noexcept;

[[nodiscard]] bool evaluate_memory_budget(
    const frame_memory_budget_policy& policy,
    std::uint64_t owned_buffer_bytes,
    std::uint64_t owned_texture_bytes,
    std::uint64_t staging_upload_bytes,
    std::uint64_t peak_gpu_bytes,
    std::uint32_t owned_buffer_count,
    std::uint32_t owned_texture_count,
    std::uint64_t total_gpu_duration_ns,
    const overdraw_heatmap_stats& overdraw_stats,
    float timestamp_period_ns,
    frame_memory_budget_record& out_record) noexcept;

[[nodiscard]] int classify_overdraw_bucket(std::uint8_t count) noexcept;

[[nodiscard]] bool rasterize_overdraw_grid(
    std::uint32_t width,
    std::uint32_t height,
    const frame_overdraw_box* boxes,
    std::size_t box_count,
    std::vector<std::uint8_t>& out_grid);

[[nodiscard]] overdraw_heatmap_stats summarize_overdraw_grid(
    std::uint32_t width,
    std::uint32_t height,
    const std::uint8_t* grid,
    std::size_t grid_size) noexcept;

[[nodiscard]] std::vector<std::uint8_t> colorize_overdraw_grid_rgba8(
    std::uint32_t width,
    std::uint32_t height,
    const std::uint8_t* grid,
    std::size_t grid_size);

void finalize_capture_trailer(frame_graph_capture& capture) noexcept;

[[nodiscard]] bool encode_pgfc(
    const frame_graph_capture& capture,
    std::vector<std::uint8_t>& out_bytes);

[[nodiscard]] bool decode_pgfc(
    const std::uint8_t* data,
    std::size_t size,
    frame_graph_capture& out_capture);

[[nodiscard]] frame_replay_verification_report verify_deterministic_replay(
    const frame_graph_capture& baseline,
    const frame_graph_capture& replay,
    const frame_memory_budget_policy& budget_policy,
    bool require_formal_attestation);

[[nodiscard]] std::string export_chrome_trace_json(const frame_graph_capture& capture);

/// Builds the canonical cross-language PGFC v1 fixture shared identically by C++, Rust, and C#.
[[nodiscard]] frame_graph_capture build_canonical_cross_language_fixture(
    std::uint64_t text_proof_digest,
    std::uint64_t geometry_proof_digest,
    std::uint64_t gpu_pass0_ns = 1500ULL,
    std::uint64_t gpu_pass1_ns = 4200ULL);

} // namespace progpu::profiler
