#include "progpu_native_frame_profiler.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <limits>

namespace progpu::profiler {
namespace {

constexpr std::array<std::array<float, 4U>, 6U> kDefaultOverdrawPalette = {{
    {0.16f, 0.50f, 0.96f, 0.55f},
    {0.12f, 0.78f, 0.68f, 0.65f},
    {0.32f, 0.85f, 0.28f, 0.75f},
    {0.96f, 0.80f, 0.14f, 0.82f},
    {0.96f, 0.42f, 0.12f, 0.90f},
    {0.92f, 0.10f, 0.28f, 0.96f},
}};

inline void append_u16_le(std::vector<std::uint8_t>& out, std::uint16_t v) {
    out.push_back(static_cast<std::uint8_t>(v & 0xffU));
    out.push_back(static_cast<std::uint8_t>((v >> 8U) & 0xffU));
}

inline void append_u32_le(std::vector<std::uint8_t>& out, std::uint32_t v) {
    out.push_back(static_cast<std::uint8_t>(v & 0xffU));
    out.push_back(static_cast<std::uint8_t>((v >> 8U) & 0xffU));
    out.push_back(static_cast<std::uint8_t>((v >> 16U) & 0xffU));
    out.push_back(static_cast<std::uint8_t>((v >> 24U) & 0xffU));
}

inline void append_u64_le(std::vector<std::uint8_t>& out, std::uint64_t v) {
    for (unsigned i = 0U; i < 8U; ++i) {
        out.push_back(static_cast<std::uint8_t>((v >> (i * 8U)) & 0xffULL));
    }
}

inline std::uint32_t float_to_bits(float value) noexcept {
    std::uint32_t bits = 0U;
    std::memcpy(&bits, &value, sizeof(bits));
    return bits;
}

inline float bits_to_float(std::uint32_t bits) noexcept {
    float value = 0.0f;
    std::memcpy(&value, &bits, sizeof(value));
    return value;
}

inline std::uint16_t read_u16_le(const std::uint8_t* p) noexcept {
    return static_cast<std::uint16_t>(
        static_cast<std::uint16_t>(p[0]) |
        (static_cast<std::uint16_t>(p[1]) << 8U));
}

inline std::uint32_t read_u32_le(const std::uint8_t* p) noexcept {
    return static_cast<std::uint32_t>(p[0]) |
        (static_cast<std::uint32_t>(p[1]) << 8U) |
        (static_cast<std::uint32_t>(p[2]) << 16U) |
        (static_cast<std::uint32_t>(p[3]) << 24U);
}

inline std::uint64_t read_u64_le(const std::uint8_t* p) noexcept {
    std::uint64_t v = 0ULL;
    for (unsigned i = 0U; i < 8U; ++i) {
        v |= (static_cast<std::uint64_t>(p[i]) << (i * 8U));
    }
    return v;
}

inline std::uint64_t hash_u32_le(std::uint32_t value, std::uint64_t seed) noexcept {
    const std::uint8_t bytes[4] = {
        static_cast<std::uint8_t>(value & 0xffU),
        static_cast<std::uint8_t>((value >> 8U) & 0xffU),
        static_cast<std::uint8_t>((value >> 16U) & 0xffU),
        static_cast<std::uint8_t>((value >> 24U) & 0xffU),
    };
    return compute_fnv1a64(bytes, 4U, seed);
}

inline bool is_valid_utf8(const std::uint8_t* data, std::size_t size) noexcept {
    std::size_t i = 0U;
    while (i < size) {
        const std::uint8_t c = data[i];
        if (c < 0x80U) {
            ++i;
        } else if ((c & 0xe0U) == 0xc0U) {
            if (i + 1U >= size || (data[i + 1U] & 0xc0U) != 0x80U) {
                return false;
            }
            const std::uint32_t cp =
                ((static_cast<std::uint32_t>(c & 0x1fU) << 6U) |
                 static_cast<std::uint32_t>(data[i + 1U] & 0x3fU));
            if (cp < 0x80U) {
                return false;
            }
            i += 2U;
        } else if ((c & 0xf0U) == 0xe0U) {
            if (i + 2U >= size ||
                (data[i + 1U] & 0xc0U) != 0x80U ||
                (data[i + 2U] & 0xc0U) != 0x80U) {
                return false;
            }
            const std::uint32_t cp =
                ((static_cast<std::uint32_t>(c & 0x0fU) << 12U) |
                 (static_cast<std::uint32_t>(data[i + 1U] & 0x3fU) << 6U) |
                 static_cast<std::uint32_t>(data[i + 2U] & 0x3fU));
            if (cp < 0x800U || (cp >= 0xd800U && cp <= 0xdfffU)) {
                return false;
            }
            i += 3U;
        } else if ((c & 0xf8U) == 0xf0U) {
            if (i + 3U >= size ||
                (data[i + 1U] & 0xc0U) != 0x80U ||
                (data[i + 2U] & 0xc0U) != 0x80U ||
                (data[i + 3U] & 0xc0U) != 0x80U) {
                return false;
            }
            const std::uint32_t cp =
                ((static_cast<std::uint32_t>(c & 0x07U) << 18U) |
                 (static_cast<std::uint32_t>(data[i + 1U] & 0x3fU) << 12U) |
                 (static_cast<std::uint32_t>(data[i + 2U] & 0x3fU) << 6U) |
                 static_cast<std::uint32_t>(data[i + 3U] & 0x3fU));
            if (cp < 0x10000U || cp > 0x10ffffU) {
                return false;
            }
            i += 4U;
        } else {
            return false;
        }
    }
    return true;
}

inline const char* pass_kind_name(frame_pass_kind kind) noexcept {
    switch (kind) {
        case frame_pass_kind::render: return "Render";
        case frame_pass_kind::compute: return "Compute";
        case frame_pass_kind::copy: return "Copy";
        case frame_pass_kind::mask: return "Mask";
        case frame_pass_kind::overdraw: return "Overdraw";
        case frame_pass_kind::present: return "Present";
    }
    return "Render";
}

inline void append_json_escaped(std::string& out, std::string_view text) {
    for (const char ch : text) {
        switch (ch) {
            case '\\': out.append("\\\\"); break;
            case '"': out.append("\\\""); break;
            case '\n': out.append("\\n"); break;
            case '\r': out.append("\\r"); break;
            case '\t': out.append("\\t"); break;
            default: out.push_back(ch); break;
        }
    }
}

} // namespace

std::uint64_t frame_graph_capture::total_gpu_duration_ns() const noexcept {
    std::uint64_t total = 0ULL;
    for (const auto& pass : passes) {
        if (pass.gpu_duration_ns > UINT64_MAX - total) {
            return UINT64_MAX;
        }
        total += pass.gpu_duration_ns;
    }
    return total;
}

std::uint64_t frame_graph_capture::total_cpu_encode_ns() const noexcept {
    std::uint64_t total = 0ULL;
    for (const auto& pass : passes) {
        if (pass.cpu_encode_ns > UINT64_MAX - total) {
            return UINT64_MAX;
        }
        total += pass.cpu_encode_ns;
    }
    return total;
}

overdraw_heatmap_stats frame_graph_capture::overdraw_stats() const noexcept {
    return summarize_overdraw_grid(
        overdraw_width,
        overdraw_height,
        overdraw_grid.data(),
        overdraw_grid.size());
}

bool try_align_up_8(std::uint64_t value, std::uint64_t& aligned) noexcept {
    if (value > UINT64_MAX - 7ULL) {
        return false;
    }
    aligned = (value + 7ULL) & ~7ULL;
    return true;
}

std::uint64_t compute_fnv1a64(
    const std::uint8_t* data, std::size_t size, std::uint64_t seed) noexcept {
    std::uint64_t hash = seed;
    if (data == nullptr || size == 0U) {
        return hash;
    }
    for (std::size_t i = 0U; i < size; ++i) {
        hash ^= static_cast<std::uint64_t>(data[i]);
        hash *= kFnv1aPrime;
    }
    return hash;
}

std::uint64_t compute_pass_graph_hash(
    const std::vector<frame_pass_record>& passes) noexcept {
    std::uint64_t hash = hash_u32_le(static_cast<std::uint32_t>(passes.size()), kFnv1aOffsetBasis);
    for (const auto& p : passes) {
        hash = hash_u32_le(p.pass_index, hash);
        hash = hash_u32_le(static_cast<std::uint32_t>(p.kind), hash);
        hash = hash_u32_le(p.parent_pass_index, hash);
        hash = hash_u32_le(p.draw_calls, hash);
        hash = hash_u32_le(p.dispatch_calls, hash);
        hash = hash_u32_le(p.primitive_count, hash);
        hash = hash_u32_le(static_cast<std::uint32_t>(p.label.size()), hash);
        hash = compute_fnv1a64(
            reinterpret_cast<const std::uint8_t*>(p.label.data()),
            p.label.size(),
            hash);
    }
    return hash;
}

std::uint64_t compute_overdraw_hash(
    std::uint32_t width, std::uint32_t height, const std::vector<std::uint8_t>& grid) noexcept {
    std::uint64_t hash = hash_u32_le(width, kFnv1aOffsetBasis);
    hash = hash_u32_le(height, hash);
    return compute_fnv1a64(grid.data(), grid.size(), hash);
}

bool try_allocate_timestamp_pair(
    std::uint32_t pass_index,
    std::uint32_t max_passes,
    std::uint32_t& begin_slot,
    std::uint32_t& end_slot) noexcept {
    if (pass_index >= max_passes || max_passes > kPgfcMaxPasses) {
        begin_slot = kPgfcNoTimestampSlot;
        end_slot = kPgfcNoTimestampSlot;
        return false;
    }
    begin_slot = pass_index * 2U;
    end_slot = begin_slot + 1U;
    return true;
}

std::uint64_t compute_timestamp_duration_ns(
    std::uint64_t begin_ticks,
    std::uint64_t end_ticks,
    float timestamp_period_ns) noexcept {
    if (end_ticks <= begin_ticks ||
        !std::isfinite(timestamp_period_ns) ||
        timestamp_period_ns <= 0.0f) {
        return 0ULL;
    }
    const std::uint64_t delta = end_ticks - begin_ticks;
    const double scaled = static_cast<double>(delta) * static_cast<double>(timestamp_period_ns);
    if (!std::isfinite(scaled) || scaled <= 0.0) {
        return 0ULL;
    }
    if (scaled >= static_cast<double>(UINT64_MAX)) {
        return UINT64_MAX;
    }
    return static_cast<std::uint64_t>(std::llround(scaled));
}

bool try_compute_logical_texture_bytes(
    std::uint32_t width,
    std::uint32_t height,
    std::uint32_t depth_or_layers,
    std::uint32_t mip_levels,
    std::uint32_t sample_count,
    std::uint32_t texel_bytes,
    bool is_volume_3d,
    std::uint64_t& total_bytes) noexcept {
    total_bytes = 0ULL;
    if (width == 0U || height == 0U || depth_or_layers == 0U ||
        mip_levels == 0U || mip_levels > 32U ||
        sample_count == 0U || texel_bytes == 0U) {
        return false;
    }
    std::uint64_t total = 0ULL;
    for (std::uint32_t level = 0U; level < mip_levels; ++level) {
        const auto mul_checked = [](std::uint64_t a, std::uint64_t b, std::uint64_t& out) -> bool {
            if (a != 0ULL && b > UINT64_MAX / a) {
                return false;
            }
            out = a * b;
            return true;
        };
        std::uint64_t bytes = width;
        if (!mul_checked(bytes, height, bytes) ||
            !mul_checked(bytes, depth_or_layers, bytes) ||
            !mul_checked(bytes, sample_count, bytes) ||
            !mul_checked(bytes, texel_bytes, bytes) ||
            bytes > UINT64_MAX - total) {
            return false;
        }
        total += bytes;
        width = std::max<std::uint32_t>(1U, width / 2U);
        height = std::max<std::uint32_t>(1U, height / 2U);
        if (is_volume_3d) {
            depth_or_layers = std::max<std::uint32_t>(1U, depth_or_layers / 2U);
        }
    }
    total_bytes = total;
    return true;
}

bool evaluate_memory_budget(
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
    frame_memory_budget_record& out_record) noexcept {
    if (!policy.is_valid()) {
        return false;
    }
    const std::uint64_t total_owned =
        (owned_buffer_bytes > UINT64_MAX - owned_texture_bytes)
            ? UINT64_MAX
            : (owned_buffer_bytes + owned_texture_bytes);
    const std::uint64_t effective_peak = std::max(peak_gpu_bytes, total_owned);
    std::uint32_t flags = 0U;
    if (policy.max_gpu_bytes > 0ULL && total_owned > policy.max_gpu_bytes) {
        flags |= kMemoryBudgetFlagGpuExceeded;
    }
    if (policy.max_staging_bytes > 0ULL && staging_upload_bytes > policy.max_staging_bytes) {
        flags |= kMemoryBudgetFlagStagingExceeded;
    }
    if (policy.max_frame_gpu_duration_ns > 0ULL &&
        total_gpu_duration_ns > policy.max_frame_gpu_duration_ns) {
        flags |= kMemoryBudgetFlagPassTimeExceeded;
    }
    if ((policy.max_overdraw_depth > 0U &&
         overdraw_stats.max_overdraw > policy.max_overdraw_depth) ||
        (policy.max_mean_overdraw_milli > 0U &&
         overdraw_stats.mean_overdraw_milli > policy.max_mean_overdraw_milli)) {
        flags |= kMemoryBudgetFlagOverdrawExceeded;
    }

    std::uint32_t util_bps = 0U;
    if (policy.max_gpu_bytes > 0ULL) {
        const std::uint64_t q = total_owned / policy.max_gpu_bytes;
        const std::uint64_t r = total_owned % policy.max_gpu_bytes;
        std::uint64_t scaled = 0ULL;
        if (q > UINT64_MAX / 10000ULL) {
            scaled = UINT64_MAX;
        } else {
            const std::uint64_t hi = q * 10000ULL;
            const std::uint64_t lo = (r <= UINT64_MAX / 10000ULL)
                ? ((r * 10000ULL) / policy.max_gpu_bytes)
                : static_cast<std::uint64_t>(
                      (static_cast<long double>(r) * 10000.0L) /
                      static_cast<long double>(policy.max_gpu_bytes));
            scaled = (lo > UINT64_MAX - hi) ? UINT64_MAX : (hi + lo);
        }
        util_bps = scaled > UINT32_MAX ? UINT32_MAX : static_cast<std::uint32_t>(scaled);
    }

    out_record = frame_memory_budget_record{};
    out_record.max_gpu_bytes = policy.max_gpu_bytes;
    out_record.max_staging_bytes = policy.max_staging_bytes;
    out_record.suspend_target_bytes = policy.suspend_target_bytes;
    out_record.owned_buffer_bytes = owned_buffer_bytes;
    out_record.owned_texture_bytes = owned_texture_bytes;
    out_record.staging_upload_bytes = staging_upload_bytes;
    out_record.peak_gpu_bytes = effective_peak;
    out_record.owned_buffer_count = owned_buffer_count;
    out_record.owned_texture_count = owned_texture_count;
    out_record.budget_flags = flags;
    out_record.utilization_bps = util_bps;
    out_record.timestamp_period_ns = timestamp_period_ns;
    return true;
}

int classify_overdraw_bucket(std::uint8_t count) noexcept {
    if (count == 0U) {
        return -1;
    }
    const int shifted = static_cast<int>(count) - 1;
    return shifted > 5 ? 5 : shifted;
}

bool rasterize_overdraw_grid(
    std::uint32_t width,
    std::uint32_t height,
    const frame_overdraw_box* boxes,
    std::size_t box_count,
    std::vector<std::uint8_t>& out_grid) {
    out_grid.clear();
    if (width == 0U || height == 0U) {
        return true;
    }
    const std::uint64_t pixels =
        static_cast<std::uint64_t>(width) * static_cast<std::uint64_t>(height);
    if (pixels > kPgfcMaxOverdrawPixels) {
        return false;
    }
    out_grid.assign(static_cast<std::size_t>(pixels), 0U);
    if (boxes == nullptr || box_count == 0U) {
        return true;
    }
    for (std::size_t i = 0U; i < box_count; ++i) {
        const auto& b = boxes[i];
        if (b.weight == 0U || b.min_x >= b.max_x || b.min_y >= b.max_y) {
            continue;
        }
        const std::uint32_t x0 = std::min(b.min_x, width);
        const std::uint32_t x1 = std::min(b.max_x, width);
        const std::uint32_t y0 = std::min(b.min_y, height);
        const std::uint32_t y1 = std::min(b.max_y, height);
        if (x0 >= x1 || y0 >= y1) {
            continue;
        }
        const std::uint32_t w = std::min<std::uint32_t>(b.weight, 255U);
        for (std::uint32_t y = y0; y < y1; ++y) {
            const std::size_t row =
                static_cast<std::size_t>(y) * static_cast<std::size_t>(width);
            for (std::uint32_t x = x0; x < x1; ++x) {
                const std::size_t idx = row + static_cast<std::size_t>(x);
                const std::uint32_t sum = static_cast<std::uint32_t>(out_grid[idx]) + w;
                out_grid[idx] = static_cast<std::uint8_t>(sum > 255U ? 255U : sum);
            }
        }
    }
    return true;
}

overdraw_heatmap_stats summarize_overdraw_grid(
    std::uint32_t width,
    std::uint32_t height,
    const std::uint8_t* grid,
    std::size_t grid_size) noexcept {
    overdraw_heatmap_stats stats{};
    stats.width = width;
    stats.height = height;
    if (width == 0U || height == 0U || grid == nullptr || grid_size == 0U) {
        return stats;
    }
    const std::uint64_t expected_u64 =
        static_cast<std::uint64_t>(width) * static_cast<std::uint64_t>(height);
    const std::size_t count = static_cast<std::size_t>(
        std::min<std::uint64_t>(expected_u64, static_cast<std::uint64_t>(grid_size)));
    for (std::size_t i = 0U; i < count; ++i) {
        const std::uint8_t c = grid[i];
        const std::size_t b = c > 6U ? 6U : static_cast<std::size_t>(c);
        stats.buckets[b] += 1U;
        if (c > 0U) {
            stats.covered_pixels += 1U;
            stats.total_overdraw += static_cast<std::uint64_t>(c);
            if (static_cast<std::uint32_t>(c) > stats.max_overdraw) {
                stats.max_overdraw = static_cast<std::uint32_t>(c);
            }
        }
    }
    if (stats.covered_pixels > 0U) {
        const std::uint64_t milli =
            (stats.total_overdraw * 1000ULL) / static_cast<std::uint64_t>(stats.covered_pixels);
        stats.mean_overdraw_milli =
            milli > UINT32_MAX ? UINT32_MAX : static_cast<std::uint32_t>(milli);
    }
    return stats;
}

std::vector<std::uint8_t> colorize_overdraw_grid_rgba8(
    std::uint32_t width,
    std::uint32_t height,
    const std::uint8_t* grid,
    std::size_t grid_size) {
    const std::size_t total_pixels =
        static_cast<std::size_t>(width) * static_cast<std::size_t>(height);
    std::vector<std::uint8_t> rgba(total_pixels * 4U, 0U);
    if (grid == nullptr || grid_size == 0U || total_pixels == 0U) {
        return rgba;
    }
    const std::size_t n = std::min(total_pixels, grid_size);
    for (std::size_t i = 0U; i < n; ++i) {
        const int bucket = classify_overdraw_bucket(grid[i]);
        if (bucket < 0) {
            continue;
        }
        const auto& c = kDefaultOverdrawPalette[static_cast<std::size_t>(bucket)];
        const float a = std::clamp(c[3], 0.0f, 1.0f);
        rgba[i * 4U + 0U] =
            static_cast<std::uint8_t>(std::lround(std::clamp(c[0] * a, 0.0f, 1.0f) * 255.0f));
        rgba[i * 4U + 1U] =
            static_cast<std::uint8_t>(std::lround(std::clamp(c[1] * a, 0.0f, 1.0f) * 255.0f));
        rgba[i * 4U + 2U] =
            static_cast<std::uint8_t>(std::lround(std::clamp(c[2] * a, 0.0f, 1.0f) * 255.0f));
        rgba[i * 4U + 3U] =
            static_cast<std::uint8_t>(std::lround(a * 255.0f));
    }
    return rgba;
}

bool encode_pgfc(
    const frame_graph_capture& capture,
    std::vector<std::uint8_t>& out_bytes) {
    out_bytes.clear();
    if (capture.passes.size() > kPgfcMaxPasses ||
        capture.command_stream.size() > kPgfcMaxCommandStreamBytes) {
        return false;
    }
    const std::uint64_t expected_od =
        static_cast<std::uint64_t>(capture.overdraw_width) *
        static_cast<std::uint64_t>(capture.overdraw_height);
    if (expected_od > kPgfcMaxOverdrawPixels ||
        capture.overdraw_grid.size() != static_cast<std::size_t>(expected_od)) {
        return false;
    }

    std::vector<std::uint8_t> label_table;
    for (const auto& p : capture.passes) {
        if (p.label.size() > UINT16_MAX) {
            return false;
        }
        append_u16_le(label_table, static_cast<std::uint16_t>(p.label.size()));
        label_table.insert(label_table.end(), p.label.begin(), p.label.end());
    }
    if (label_table.size() > kPgfcMaxLabelBytes) {
        return false;
    }

    std::uint64_t labels_aligned = 0ULL;
    std::uint64_t stream_aligned = 0ULL;
    std::uint64_t od_aligned = 0ULL;
    if (!try_align_up_8(label_table.size(), labels_aligned) ||
        !try_align_up_8(capture.command_stream.size(), stream_aligned) ||
        !try_align_up_8(capture.overdraw_grid.size(), od_aligned)) {
        return false;
    }

    const std::uint64_t passes_bytes =
        static_cast<std::uint64_t>(capture.passes.size()) * kPgfcPassRecordSize;
    const std::uint64_t total_bytes =
        kPgfcHeaderSize + passes_bytes + kPgfcMemoryRecordSize +
        labels_aligned + stream_aligned + od_aligned + kPgfcTrailerSize;
    if (total_bytes > UINT32_MAX) {
        return false;
    }

    out_bytes.reserve(static_cast<std::size_t>(total_bytes));

    // 1. Header (64 bytes)
    append_u32_le(out_bytes, kPgfcMagic);
    append_u32_le(out_bytes, kPgfcVersion);
    append_u32_le(out_bytes, kPgfcEndianMarker);
    append_u32_le(out_bytes, capture.flags);
    append_u64_le(out_bytes, capture.frame_index);
    append_u32_le(out_bytes, capture.viewport_width);
    append_u32_le(out_bytes, capture.viewport_height);
    append_u32_le(out_bytes, float_to_bits(capture.dpi_scale));
    append_u32_le(out_bytes, capture.target_format);
    append_u32_le(out_bytes, static_cast<std::uint32_t>(capture.passes.size()));
    append_u32_le(out_bytes, static_cast<std::uint32_t>(label_table.size()));
    append_u32_le(out_bytes, static_cast<std::uint32_t>(capture.command_stream.size()));
    append_u32_le(out_bytes, capture.overdraw_width);
    append_u32_le(out_bytes, capture.overdraw_height);
    append_u32_le(out_bytes, static_cast<std::uint32_t>(total_bytes));

    // 2. Pass records (64 bytes each)
    for (const auto& p : capture.passes) {
        append_u32_le(out_bytes, p.pass_index);
        append_u32_le(out_bytes, static_cast<std::uint32_t>(p.kind));
        append_u32_le(out_bytes, p.parent_pass_index);
        append_u32_le(out_bytes, p.draw_calls);
        append_u32_le(out_bytes, p.dispatch_calls);
        append_u32_le(out_bytes, p.primitive_count);
        append_u32_le(out_bytes, p.begin_timestamp_slot);
        append_u32_le(out_bytes, p.end_timestamp_slot);
        append_u64_le(out_bytes, p.gpu_begin_ticks);
        append_u64_le(out_bytes, p.gpu_end_ticks);
        append_u64_le(out_bytes, p.gpu_duration_ns);
        append_u64_le(out_bytes, p.cpu_encode_ns);
    }

    // 3. Memory budget record (80 bytes)
    const auto& m = capture.memory_budget;
    append_u64_le(out_bytes, m.max_gpu_bytes);
    append_u64_le(out_bytes, m.max_staging_bytes);
    append_u64_le(out_bytes, m.suspend_target_bytes);
    append_u64_le(out_bytes, m.owned_buffer_bytes);
    append_u64_le(out_bytes, m.owned_texture_bytes);
    append_u64_le(out_bytes, m.staging_upload_bytes);
    append_u64_le(out_bytes, m.peak_gpu_bytes);
    append_u32_le(out_bytes, m.owned_buffer_count);
    append_u32_le(out_bytes, m.owned_texture_count);
    append_u32_le(out_bytes, m.budget_flags);
    append_u32_le(out_bytes, m.utilization_bps);
    append_u32_le(out_bytes, float_to_bits(m.timestamp_period_ns));
    append_u32_le(out_bytes, 0U);

    // 4. Pass labels (8-byte aligned)
    out_bytes.insert(out_bytes.end(), label_table.begin(), label_table.end());
    out_bytes.resize(out_bytes.size() + static_cast<std::size_t>(labels_aligned - label_table.size()), 0U);

    // 5. Batched command stream (8-byte aligned)
    out_bytes.insert(out_bytes.end(), capture.command_stream.begin(), capture.command_stream.end());
    out_bytes.resize(
        out_bytes.size() + static_cast<std::size_t>(stream_aligned - capture.command_stream.size()), 0U);

    // 6. Overdraw grid (8-byte aligned)
    out_bytes.insert(out_bytes.end(), capture.overdraw_grid.begin(), capture.overdraw_grid.end());
    out_bytes.resize(
        out_bytes.size() + static_cast<std::size_t>(od_aligned - capture.overdraw_grid.size()), 0U);

    // 7. Determinism & Formal Attestation Trailer (64 bytes)
    const std::uint64_t stream_hash = compute_fnv1a64(
        capture.command_stream.data(), capture.command_stream.size(), kFnv1aOffsetBasis);
    const std::uint64_t pass_hash = compute_pass_graph_hash(capture.passes);
    const std::uint64_t od_hash = compute_overdraw_hash(
        capture.overdraw_width, capture.overdraw_height, capture.overdraw_grid);
    append_u64_le(out_bytes, stream_hash);
    append_u64_le(out_bytes, pass_hash);
    append_u64_le(out_bytes, od_hash);
    append_u64_le(out_bytes, capture.trailer.framebuffer_hash);
    append_u64_le(out_bytes, capture.trailer.text_proof_digest);
    append_u64_le(out_bytes, capture.trailer.geometry_proof_digest);
    append_u32_le(out_bytes, capture.trailer.gate_flags);
    append_u32_le(out_bytes, 0U);

    const std::uint64_t checksum = compute_fnv1a64(out_bytes.data(), out_bytes.size(), kFnv1aOffsetBasis);
    append_u64_le(out_bytes, checksum);
    return out_bytes.size() == static_cast<std::size_t>(total_bytes);
}

bool decode_pgfc(
    const std::uint8_t* data,
    std::size_t size,
    frame_graph_capture& out_capture) {
    out_capture = frame_graph_capture{};
    if (data == nullptr || size < kPgfcHeaderSize + kPgfcMemoryRecordSize + kPgfcTrailerSize) {
        return false;
    }
    if (read_u32_le(data + 0U) != kPgfcMagic ||
        read_u32_le(data + 4U) != kPgfcVersion ||
        read_u32_le(data + 8U) != kPgfcEndianMarker) {
        return false;
    }

    const std::uint32_t flags = read_u32_le(data + 12U);
    const std::uint64_t frame_index = read_u64_le(data + 16U);
    const std::uint32_t viewport_width = read_u32_le(data + 24U);
    const std::uint32_t viewport_height = read_u32_le(data + 28U);
    const float dpi_scale = bits_to_float(read_u32_le(data + 32U));
    const std::uint32_t target_format = read_u32_le(data + 36U);
    const std::uint32_t pass_count = read_u32_le(data + 40U);
    const std::uint32_t label_table_bytes = read_u32_le(data + 44U);
    const std::uint32_t command_stream_bytes = read_u32_le(data + 48U);
    const std::uint32_t overdraw_width = read_u32_le(data + 52U);
    const std::uint32_t overdraw_height = read_u32_le(data + 56U);
    const std::uint32_t declared_total = read_u32_le(data + 60U);

    if (pass_count > kPgfcMaxPasses ||
        label_table_bytes > kPgfcMaxLabelBytes ||
        command_stream_bytes > kPgfcMaxCommandStreamBytes) {
        return false;
    }
    const std::uint64_t overdraw_bytes =
        static_cast<std::uint64_t>(overdraw_width) * static_cast<std::uint64_t>(overdraw_height);
    if (overdraw_bytes > kPgfcMaxOverdrawPixels) {
        return false;
    }

    std::uint64_t labels_aligned = 0ULL;
    std::uint64_t stream_aligned = 0ULL;
    std::uint64_t od_aligned = 0ULL;
    if (!try_align_up_8(label_table_bytes, labels_aligned) ||
        !try_align_up_8(command_stream_bytes, stream_aligned) ||
        !try_align_up_8(overdraw_bytes, od_aligned)) {
        return false;
    }

    const std::uint64_t passes_bytes =
        static_cast<std::uint64_t>(pass_count) * kPgfcPassRecordSize;
    const std::uint64_t expected_total =
        kPgfcHeaderSize + passes_bytes + kPgfcMemoryRecordSize +
        labels_aligned + stream_aligned + od_aligned + kPgfcTrailerSize;
    if (static_cast<std::uint64_t>(declared_total) != expected_total ||
        static_cast<std::uint64_t>(size) != expected_total) {
        return false;
    }

    const std::uint64_t stored_checksum = read_u64_le(data + size - 8U);
    const std::uint64_t computed_checksum = compute_fnv1a64(data, size - 8U, kFnv1aOffsetBasis);
    if (stored_checksum != computed_checksum) {
        return false;
    }

    const std::size_t pass_start = kPgfcHeaderSize;
    const std::size_t mem_start = pass_start + static_cast<std::size_t>(passes_bytes);
    const std::size_t label_start = mem_start + kPgfcMemoryRecordSize;
    const std::size_t stream_start = label_start + static_cast<std::size_t>(labels_aligned);
    const std::size_t od_start = stream_start + static_cast<std::size_t>(stream_aligned);
    const std::size_t trailer_start = od_start + static_cast<std::size_t>(od_aligned);

    std::vector<std::string> labels;
    labels.reserve(pass_count);
    std::size_t cursor = 0U;
    for (std::uint32_t i = 0U; i < pass_count; ++i) {
        if (cursor + 2U > label_table_bytes) {
            return false;
        }
        const std::uint16_t len = read_u16_le(data + label_start + cursor);
        cursor += 2U;
        if (cursor + len > label_table_bytes) {
            return false;
        }
        const std::uint8_t* str_ptr = data + label_start + cursor;
        if (!is_valid_utf8(str_ptr, len)) {
            return false;
        }
        labels.emplace_back(reinterpret_cast<const char*>(str_ptr), len);
        cursor += len;
    }
    if (cursor != label_table_bytes) {
        return false;
    }

    std::vector<frame_pass_record> passes;
    passes.reserve(pass_count);
    for (std::uint32_t i = 0U; i < pass_count; ++i) {
        const std::uint8_t* p = data + pass_start + static_cast<std::size_t>(i) * kPgfcPassRecordSize;
        const std::uint32_t kind_raw = read_u32_le(p + 4U);
        if (kind_raw < 1U || kind_raw > 6U) {
            return false;
        }
        frame_pass_record rec{};
        rec.pass_index = read_u32_le(p + 0U);
        rec.kind = static_cast<frame_pass_kind>(kind_raw);
        rec.parent_pass_index = read_u32_le(p + 8U);
        rec.draw_calls = read_u32_le(p + 12U);
        rec.dispatch_calls = read_u32_le(p + 16U);
        rec.primitive_count = read_u32_le(p + 20U);
        rec.begin_timestamp_slot = read_u32_le(p + 24U);
        rec.end_timestamp_slot = read_u32_le(p + 28U);
        rec.gpu_begin_ticks = read_u64_le(p + 32U);
        rec.gpu_end_ticks = read_u64_le(p + 40U);
        rec.gpu_duration_ns = read_u64_le(p + 48U);
        rec.cpu_encode_ns = read_u64_le(p + 56U);
        rec.label = std::move(labels[i]);
        passes.push_back(std::move(rec));
    }

    frame_memory_budget_record mem{};
    mem.max_gpu_bytes = read_u64_le(data + mem_start + 0U);
    mem.max_staging_bytes = read_u64_le(data + mem_start + 8U);
    mem.suspend_target_bytes = read_u64_le(data + mem_start + 16U);
    mem.owned_buffer_bytes = read_u64_le(data + mem_start + 24U);
    mem.owned_texture_bytes = read_u64_le(data + mem_start + 32U);
    mem.staging_upload_bytes = read_u64_le(data + mem_start + 40U);
    mem.peak_gpu_bytes = read_u64_le(data + mem_start + 48U);
    mem.owned_buffer_count = read_u32_le(data + mem_start + 56U);
    mem.owned_texture_count = read_u32_le(data + mem_start + 60U);
    mem.budget_flags = read_u32_le(data + mem_start + 64U);
    mem.utilization_bps = read_u32_le(data + mem_start + 68U);
    mem.timestamp_period_ns = bits_to_float(read_u32_le(data + mem_start + 72U));

    std::vector<std::uint8_t> command_stream(
        data + stream_start, data + stream_start + command_stream_bytes);
    std::vector<std::uint8_t> overdraw_grid(
        data + od_start, data + od_start + static_cast<std::size_t>(overdraw_bytes));

    frame_determinism_trailer trailer{};
    trailer.command_stream_hash = read_u64_le(data + trailer_start + 0U);
    trailer.pass_graph_hash = read_u64_le(data + trailer_start + 8U);
    trailer.overdraw_hash = read_u64_le(data + trailer_start + 16U);
    trailer.framebuffer_hash = read_u64_le(data + trailer_start + 24U);
    trailer.text_proof_digest = read_u64_le(data + trailer_start + 32U);
    trailer.geometry_proof_digest = read_u64_le(data + trailer_start + 40U);
    trailer.gate_flags = read_u32_le(data + trailer_start + 48U);
    trailer.archive_checksum = stored_checksum;

    if (compute_fnv1a64(command_stream.data(), command_stream.size(), kFnv1aOffsetBasis) !=
            trailer.command_stream_hash ||
        compute_pass_graph_hash(passes) != trailer.pass_graph_hash ||
        compute_overdraw_hash(overdraw_width, overdraw_height, overdraw_grid) !=
            trailer.overdraw_hash) {
        return false;
    }

    out_capture.frame_index = frame_index;
    out_capture.viewport_width = viewport_width;
    out_capture.viewport_height = viewport_height;
    out_capture.dpi_scale = dpi_scale;
    out_capture.target_format = target_format;
    out_capture.flags = flags;
    out_capture.passes = std::move(passes);
    out_capture.memory_budget = mem;
    out_capture.command_stream = std::move(command_stream);
    out_capture.overdraw_width = overdraw_width;
    out_capture.overdraw_height = overdraw_height;
    out_capture.overdraw_grid = std::move(overdraw_grid);
    out_capture.trailer = trailer;
    return true;
}

frame_replay_verification_report verify_deterministic_replay(
    const frame_graph_capture& baseline,
    const frame_graph_capture& replay,
    const frame_memory_budget_policy& budget_policy,
    bool require_formal_attestation) {
    frame_replay_verification_report report{};
    const bool stream_eq = baseline.trailer.command_stream_hash == replay.trailer.command_stream_hash;
    const bool graph_eq = baseline.trailer.pass_graph_hash == replay.trailer.pass_graph_hash;
    const bool overdraw_eq = baseline.trailer.overdraw_hash == replay.trailer.overdraw_hash;
    const bool fb_eq = baseline.trailer.framebuffer_hash == 0ULL ||
        replay.trailer.framebuffer_hash == 0ULL ||
        baseline.trailer.framebuffer_hash == replay.trailer.framebuffer_hash;

    const overdraw_heatmap_stats od_stats = replay.overdraw_stats();
    frame_memory_budget_record eval_mem{};
    std::uint32_t budget_violations = 0U;
    std::uint64_t owned_bytes = replay.memory_budget.total_owned_gpu_bytes();
    if (evaluate_memory_budget(
            budget_policy,
            replay.memory_budget.owned_buffer_bytes,
            replay.memory_budget.owned_texture_bytes,
            replay.memory_budget.staging_upload_bytes,
            replay.memory_budget.peak_gpu_bytes,
            replay.memory_budget.owned_buffer_count,
            replay.memory_budget.owned_texture_count,
            replay.total_gpu_duration_ns(),
            od_stats,
            replay.memory_budget.timestamp_period_ns,
            eval_mem)) {
        budget_violations = eval_mem.budget_flags;
        owned_bytes = eval_mem.total_owned_gpu_bytes();
    } else {
        budget_violations = kMemoryBudgetFlagGpuExceeded;
    }

    const bool mem_ok = budget_violations == 0U;
    const bool text_ok = replay.trailer.text_proof_digest != 0ULL &&
        (baseline.trailer.text_proof_digest == 0ULL ||
         baseline.trailer.text_proof_digest == replay.trailer.text_proof_digest);
    const bool geom_ok = replay.trailer.geometry_proof_digest != 0ULL &&
        (baseline.trailer.geometry_proof_digest == 0ULL ||
         baseline.trailer.geometry_proof_digest == replay.trailer.geometry_proof_digest);

    std::uint32_t gate_flags = 0U;
    if (stream_eq) gate_flags |= kReplayGateFlagCommandStreamMatched;
    if (graph_eq) gate_flags |= kReplayGateFlagPassGraphMatched;
    if (overdraw_eq) gate_flags |= kReplayGateFlagOverdrawMatched;
    if (mem_ok) gate_flags |= kReplayGateFlagMemoryBudgetPassed;
    if (text_ok) gate_flags |= kReplayGateFlagTextProofAttested;
    if (geom_ok) gate_flags |= kReplayGateFlagGeometryProofAttested;
    if (fb_eq) gate_flags |= kReplayGateFlagFramebufferMatched;

    const auto append_fail = [&](const char* msg) {
        if (!report.failure_summary.empty()) {
            report.failure_summary.append(", ");
        }
        report.failure_summary.append(msg);
    };
    if (!stream_eq) append_fail("command_stream_hash_mismatch");
    if (!graph_eq) append_fail("pass_graph_hash_mismatch");
    if (!overdraw_eq) append_fail("overdraw_hash_mismatch");
    if (!fb_eq) append_fail("framebuffer_hash_mismatch");
    if (!mem_ok) append_fail("budget_violation");
    if (require_formal_attestation && !text_ok) {
        append_fail("missing_or_drifted_text_proof_digest");
    }
    if (require_formal_attestation && !geom_ok) {
        append_fail("missing_or_drifted_geometry_proof_digest");
    }

    report.passed = report.failure_summary.empty();
    report.gate_flags = gate_flags;
    report.budget_violations = budget_violations;
    report.command_stream_matched = stream_eq;
    report.pass_graph_matched = graph_eq;
    report.overdraw_matched = overdraw_eq;
    report.framebuffer_matched = fb_eq;
    report.text_proof_attested = text_ok;
    report.geometry_proof_attested = geom_ok;
    report.baseline_gpu_duration_ns = baseline.total_gpu_duration_ns();
    report.replay_gpu_duration_ns = replay.total_gpu_duration_ns();
    report.replay_owned_gpu_bytes = owned_bytes;
    report.replay_max_overdraw = od_stats.max_overdraw;
    report.replay_mean_overdraw_milli = od_stats.mean_overdraw_milli;
    return report;
}

std::string export_chrome_trace_json(const frame_graph_capture& capture) {
    const overdraw_heatmap_stats stats = capture.overdraw_stats();
    std::string out;
    out.reserve(1024U);
    out.append("{\"traceEvents\":[");
    std::uint64_t cursor_us = 0ULL;
    char buf[512];
    for (std::size_t i = 0U; i < capture.passes.size(); ++i) {
        const auto& p = capture.passes[i];
        if (i > 0U) {
            out.push_back(',');
        }
        const std::uint64_t raw_ns = p.gpu_duration_ns > 0ULL ? p.gpu_duration_ns : p.cpu_encode_ns;
        const std::uint64_t dur_us = std::max<std::uint64_t>(1ULL, (raw_ns + 500ULL) / 1000ULL);
        const std::uint32_t tid =
            (p.kind == frame_pass_kind::compute || p.kind == frame_pass_kind::overdraw) ? 2U : 1U;
        out.append("{\"name\":\"");
        append_json_escaped(out, p.label);
        std::snprintf(
            buf,
            sizeof(buf),
            "\",\"cat\":\"%s\",\"ph\":\"X\",\"pid\":1,\"tid\":%u,\"ts\":%llu,\"dur\":%llu,"
            "\"args\":{\"passIndex\":%u,\"drawCalls\":%u,\"dispatchCalls\":%u,\"primitives\":%u,"
            "\"gpuDurationNs\":%llu,\"cpuEncodeNs\":%llu}}",
            pass_kind_name(p.kind),
            tid,
            static_cast<unsigned long long>(cursor_us),
            static_cast<unsigned long long>(dur_us),
            p.pass_index,
            p.draw_calls,
            p.dispatch_calls,
            p.primitive_count,
            static_cast<unsigned long long>(p.gpu_duration_ns),
            static_cast<unsigned long long>(p.cpu_encode_ns));
        out.append(buf);
        cursor_us += dur_us;
    }
    std::snprintf(
        buf,
        sizeof(buf),
        "],\"progpuFrameSummary\":{\"frameIndex\":%llu,\"viewport\":[%u,%u],"
        "\"totalGpuDurationNs\":%llu,\"ownedGpuBytes\":%llu,\"maxGpuBytes\":%llu,"
        "\"utilizationBps\":%u,\"maxOverdraw\":%u,\"meanOverdrawMilli\":%u,"
        "\"commandStreamHash\":\"0x%016llx\",\"passGraphHash\":\"0x%016llx\","
        "\"overdrawHash\":\"0x%016llx\"}}",
        static_cast<unsigned long long>(capture.frame_index),
        capture.viewport_width,
        capture.viewport_height,
        static_cast<unsigned long long>(capture.total_gpu_duration_ns()),
        static_cast<unsigned long long>(capture.memory_budget.total_owned_gpu_bytes()),
        static_cast<unsigned long long>(capture.memory_budget.max_gpu_bytes),
        capture.memory_budget.utilization_bps,
        stats.max_overdraw,
        stats.mean_overdraw_milli,
        static_cast<unsigned long long>(capture.trailer.command_stream_hash),
        static_cast<unsigned long long>(capture.trailer.pass_graph_hash),
        static_cast<unsigned long long>(capture.trailer.overdraw_hash));
    out.append(buf);
    return out;
}

frame_graph_capture build_canonical_cross_language_fixture(
    std::uint64_t text_proof_digest,
    std::uint64_t geometry_proof_digest,
    std::uint64_t gpu_pass0_ns,
    std::uint64_t gpu_pass1_ns) {
    frame_memory_budget_policy budget{};
    budget.max_gpu_bytes = 16ULL * 1024ULL * 1024ULL;
    budget.max_staging_bytes = 4ULL * 1024ULL * 1024ULL;
    budget.suspend_target_bytes = 4ULL * 1024ULL * 1024ULL;
    budget.max_frame_gpu_duration_ns = 16000000ULL;
    budget.max_overdraw_depth = 6U;
    budget.max_mean_overdraw_milli = 4000U;

    const frame_overdraw_box boxes[2] = {
        {0U, 0U, 8U, 8U, 1U, 1U, 1U, 0U},
        {4U, 4U, 12U, 12U, 2U, 1U, 1U, 0U},
    };
    std::vector<std::uint8_t> grid;
    (void)rasterize_overdraw_grid(16U, 16U, boxes, 2U, grid);
    const overdraw_heatmap_stats stats = summarize_overdraw_grid(16U, 16U, grid.data(), grid.size());

    frame_memory_budget_record mem{};
    (void)evaluate_memory_budget(
        budget,
        65536ULL,
        20480ULL,
        4096ULL,
        86016ULL,
        1U,
        1U,
        gpu_pass0_ns + gpu_pass1_ns,
        stats,
        10.0f,
        mem);

    frame_graph_capture draft{};
    draft.frame_index = 7ULL;
    draft.viewport_width = 16U;
    draft.viewport_height = 16U;
    draft.dpi_scale = 2.0f;
    draft.target_format = 1U;
    draft.flags = kCaptureFlagHasTimestamps | kCaptureFlagHasOverdraw |
        kCaptureFlagHasCommandStream | kCaptureFlagHasFramebufferHash;
    if (text_proof_digest != 0ULL && geometry_proof_digest != 0ULL) {
        draft.flags |= kCaptureFlagHasFormalAttestation;
    }

    frame_pass_record p0{};
    p0.pass_index = 0U;
    p0.kind = frame_pass_kind::compute;
    p0.parent_pass_index = kPgfcNoParentPass;
    p0.draw_calls = 0U;
    p0.dispatch_calls = 1U;
    p0.primitive_count = 32U;
    p0.begin_timestamp_slot = 0U;
    p0.end_timestamp_slot = 1U;
    p0.gpu_begin_ticks = 1000ULL;
    p0.gpu_end_ticks = 1000ULL + gpu_pass0_ns / 10ULL;
    p0.gpu_duration_ns = gpu_pass0_ns;
    p0.cpu_encode_ns = 0ULL;
    p0.label = "ProGPU::GlyphRasterCompute";

    frame_pass_record p1{};
    p1.pass_index = 1U;
    p1.kind = frame_pass_kind::render;
    p1.parent_pass_index = kPgfcNoParentPass;
    p1.draw_calls = 1U;
    p1.dispatch_calls = 0U;
    p1.primitive_count = 24U;
    p1.begin_timestamp_slot = 2U;
    p1.end_timestamp_slot = 3U;
    p1.gpu_begin_ticks = 2000ULL;
    p1.gpu_end_ticks = 2000ULL + gpu_pass1_ns / 10ULL;
    p1.gpu_duration_ns = gpu_pass1_ns;
    p1.cpu_encode_ns = 0ULL;
    p1.label = "ProGPU::MainRenderPass";

    draft.passes.push_back(std::move(p0));
    draft.passes.push_back(std::move(p1));
    draft.memory_budget = mem;
    draft.command_stream = {0x50U, 0x47U, 0x53U, 0x31U, 1U, 0U, 0U, 0U, 4U, 3U, 2U, 1U, 42U, 0U, 0U, 0U};
    draft.overdraw_width = 16U;
    draft.overdraw_height = 16U;
    draft.overdraw_grid = std::move(grid);
    draft.trailer.framebuffer_hash = 0x1122334455667788ULL;
    draft.trailer.text_proof_digest = text_proof_digest;
    draft.trailer.geometry_proof_digest = geometry_proof_digest;
    draft.trailer.gate_flags = 0U;
    if (mem.is_within_budget()) {
        draft.trailer.gate_flags |= kReplayGateFlagMemoryBudgetPassed;
    }
    if (text_proof_digest != 0ULL) {
        draft.trailer.gate_flags |= kReplayGateFlagTextProofAttested;
    }
    if (geometry_proof_digest != 0ULL) {
        draft.trailer.gate_flags |= kReplayGateFlagGeometryProofAttested;
    }

    std::vector<std::uint8_t> encoded;
    frame_graph_capture decoded{};
    if (encode_pgfc(draft, encoded) && decode_pgfc(encoded.data(), encoded.size(), decoded)) {
        return decoded;
    }
    return draft;
}

} // namespace progpu::profiler
