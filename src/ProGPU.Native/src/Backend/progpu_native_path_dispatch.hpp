#pragma once

#include "progpu_native_gpu_records.hpp"
#include <algorithm>
#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <span>
#include <stdexcept>
#include <vector>

namespace progpu::native {

struct path_raster_dispatch {
    std::uint64_t offset;
    std::uint64_t bytes;
    std::uint32_t x;
    std::uint32_t y;
    std::uint32_t count;
};

struct path_raster_dispatch_plan {
    std::vector<std::byte> uniforms;
    std::vector<path_raster_dispatch> groups;
};

// Original ProGPU.Vector/PathAtlas.cs size-batch policy at 5853d276.
// Each shader Z slice still receives one unchanged 48-byte uniform. Only its
// binding position changes; source/record/output identities and shader math do
// not. O(N log N) CPU ordering, O(N) storage, no work for retained warm frames.
inline path_raster_dispatch_plan group_single_path_dispatches(
    std::span<const gpu_path_uniforms> source) {
    if (source.size() > (1U << 20U))
        throw std::length_error("The native path dispatch inventory exceeds its bound.");
    std::vector<std::uint32_t> order;
    order.reserve(source.size());
    for (std::size_t i = 0; i < source.size(); ++i) {
        if (source[i].path_op_kind != 0U)
            throw std::invalid_argument("Only independent single paths may be regrouped.");
        order.push_back(static_cast<std::uint32_t>(i));
    }
    // Division before addition keeps all uint32 widths/heights representable.
    const auto x = [&](std::uint32_t i) {
        return source[i].width / 64U + (source[i].width % 64U != 0U);
    };
    const auto y = [&](std::uint32_t i) {
        return source[i].height / 16U + (source[i].height % 16U != 0U);
    };
    std::sort(order.begin(), order.end(), [&](std::uint32_t a, std::uint32_t b) {
        if (x(a) != x(b)) return x(a) < x(b);
        if (y(a) != y(b)) return y(a) < y(b);
        return a < b;
    });
    path_raster_dispatch_plan result;
    result.groups.reserve(source.size());
    result.uniforms.reserve(source.size() * sizeof(gpu_path_uniforms));
    for (std::size_t first = 0; first < order.size();) {
        std::size_t end = first + 1U;
        while (end < order.size() && end - first < 65535U &&
            x(order[end]) == x(order[first]) && y(order[end]) == y(order[first])) ++end;
        const std::size_t offset = (result.uniforms.size() + 255U) & ~std::size_t{255U};
        const std::size_t bytes = (end - first) * sizeof(gpu_path_uniforms);
        result.uniforms.resize(offset + bytes);
        for (std::size_t i = first; i < end; ++i)
            std::memcpy(result.uniforms.data() + offset + (i - first) * sizeof(gpu_path_uniforms),
                &source[order[i]], sizeof(gpu_path_uniforms));
        result.groups.push_back({offset, bytes, x(order[first]), y(order[first]),
            static_cast<std::uint32_t>(end - first)});
        first = end;
    }
    return result;
}

// Per-path specialization bucketing for no-compute fragment rasterization.
// Buckets: 0=linear, 1=cubic, 2=single, 3=ordinary, 4=signed, 5=linear_winding.
// Reorders path_uniforms in place into at most 6 contiguous slices so mixed
// frames never downgrade simple linear/cubic paths into curved/boolean megashaders.
struct no_compute_path_buckets {
    std::array<std::uint32_t, 6U> offsets{};
    std::array<std::uint32_t, 6U> counts{};
};

inline no_compute_path_buckets bucket_no_compute_path_uniforms(
    std::vector<gpu_path_uniforms>& uniforms,
    std::span<const gpu_path_record> records,
    std::span<const progpu_native_path_segment> segments) {
    no_compute_path_buckets result{};
    if (uniforms.empty()) {
        return result;
    }
    constexpr std::uint32_t program_flag = 0x80000000U;
    constexpr std::uint32_t signed_flag = 0x40000000U;
    constexpr std::uint32_t empty_token = 0x40000000U;
    constexpr std::uint32_t token_value_mask = 0x3FFFFFFFU;
    constexpr std::uint32_t leaf_index_mask = 0x1FFFFFFFU;

    const auto classify_record = [&](std::uint32_t rec_idx, bool& all_linear, bool& all_line_or_cubic) noexcept {
        if (rec_idx >= records.size()) {
            all_linear = false;
            all_line_or_cubic = false;
            return;
        }
        const auto& rec = records[rec_idx];
        const std::size_t start = rec.start_segment;
        const std::size_t count = rec.segment_count;
        if (start > segments.size() || count > segments.size() - start) {
            all_linear = false;
            all_line_or_cubic = false;
            return;
        }
        for (std::size_t s = 0U; s < count; ++s) {
            const auto kind = segments[start + s].kind;
            if (kind != PROGPU_NATIVE_PATH_SEGMENT_LINE) {
                all_linear = false;
                if (kind != PROGPU_NATIVE_PATH_SEGMENT_CUBIC) {
                    all_line_or_cubic = false;
                    return;
                }
            }
        }
    };

    const auto classify_uniform = [&](const gpu_path_uniforms& u) noexcept -> std::uint32_t {
        if (u.path_op_kind == 0U) {
            bool all_linear = true;
            bool all_line_or_cubic = true;
            classify_record(u.path_index, all_linear, all_line_or_cubic);
            return all_linear ? 0U : (all_line_or_cubic ? 1U : 2U);
        }
        const bool is_program = (u.path_op_kind & program_flag) != 0U;
        const bool is_signed = is_program && ((u.path_op_kind & signed_flag) != 0U);
        if (!is_signed) {
            return 3U;
        }
        bool all_linear = true;
        bool all_line_or_cubic = true;
        const std::uint32_t prog_count = u.path_op_kind & token_value_mask;
        for (std::uint32_t i = 0U; i < prog_count && all_linear; ++i) {
            const std::uint32_t idx = u.path_index_b + i;
            if (idx >= records.size()) {
                all_linear = false;
                break;
            }
            const std::uint32_t token = records[idx].start_segment;
            if ((token & program_flag) == 0U && token != empty_token) {
                classify_record(u.path_index + (token & leaf_index_mask), all_linear, all_line_or_cubic);
            }
        }
        return all_linear ? 5U : 4U;
    };

    std::vector<std::uint8_t> buckets;
    buckets.resize(uniforms.size());
    std::uint32_t non_empty_buckets = 0U;
    for (std::size_t i = 0U; i < uniforms.size(); ++i) {
        const std::uint32_t b = classify_uniform(uniforms[i]);
        buckets[i] = static_cast<std::uint8_t>(b);
        if (result.counts[b] == 0U) {
            ++non_empty_buckets;
        }
        ++result.counts[b];
    }
    std::uint32_t cursor = 0U;
    for (std::size_t b = 0U; b < 6U; ++b) {
        result.offsets[b] = cursor;
        cursor += result.counts[b];
    }
    if (non_empty_buckets <= 1U) {
        return result;
    }
    std::vector<gpu_path_uniforms> reordered(uniforms.size());
    std::array<std::uint32_t, 6U> write_pos = result.offsets;
    for (std::size_t i = 0U; i < uniforms.size(); ++i) {
        const std::uint32_t b = buckets[i];
        reordered[write_pos[b]++] = uniforms[i];
    }
    uniforms = std::move(reordered);
    return result;
}

} // namespace progpu::native
