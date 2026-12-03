#pragma once

#include <cstddef>
#include <cstdint>
#include <cstring>
#include <span>
#include <string_view>
#include <vector>

// Pipeline keys and the record of the pipelines a host used (#465, proposal 1
// of #462), apart from WebGPU: progpu_native_pipeline_cache.hpp makes the keys
// from pipeline descriptors and keeps the pipelines by them.
namespace progpu::native {

// The layout of pipeline_key and the numbering of its families and variants.
// A change of either makes the records of older builds unreadable, so it
// changes this number.
inline constexpr std::uint16_t pipeline_key_layout_version = 1U;

enum class pipeline_family : std::uint16_t {
    none = 0,
    solid_rectangle = 1,
    analytic_primitive = 2,
    retained_image = 3,
    group_composite = 4,
    masked_group_composite = 5,
    fixed_group_blend = 6,
    advanced_group_blend = 7,
    path_raster = 8,
    binary_glyph_scan = 9,
    glyph_raster = 10,
    image_mask = 11,
    layer_effect = 12,
    sampled_mask_composition = 13,
    clip_path = 14,
    clip_compose = 15,
    destination_blend = 16,
    target_clear = 17,
    group_effect = 18,
    shader_effect = 19,
    image_blur = 20,
    image_effect = 21,
    glyph_paint = 22,
    brush_mask = 23,
    mask_chain = 24,
    masked_text = 25,
    masked_vector = 26,
    retained_3d = 27,
    rgb_glyph_composite = 28,
    rgb_glyph_raster = 29,
    hit_test = 30,
    layer_effect_program = 31,
    native_fast_ui = 32,
    count
};

// 24 bytes, no padding: the record stores keys as they are.
struct pipeline_key final {
    std::uint16_t family = 0U;
    std::uint16_t reserved0 = 0U;
    // Which pipeline of the family: a stable hash of what its descriptor
    // selects (label, entry points, vertex layout, primitive, depth, targets
    // with their formats, blend and write channels), without any handle.
    std::uint32_t variant = 0U;
    std::uint32_t color_format = 0U;
    // The parameters a family needs to make this variant again, in the
    // family's own encoding (the prewarm reads them), or 0.
    std::uint32_t recipe = 0U;
    // The hash of a host program (shader effects, layer effect programs), or 0.
    std::uint64_t program = 0U;

    friend bool operator==(const pipeline_key& left, const pipeline_key& right) noexcept {
        return left.family == right.family &&
            left.reserved0 == right.reserved0 &&
            left.variant == right.variant &&
            left.color_format == right.color_format &&
            left.reserved1 == right.reserved1 &&
            left.program == right.program;
    }
};
static_assert(sizeof(pipeline_key) == 24U);

// Families whose pipelines are made from a program the host supplies. They are
// noted in the record but not kept here: their owners keep them within a
// budget of their own.
inline bool pipeline_family_is_programmed(std::uint16_t family) noexcept {
    return family == static_cast<std::uint16_t>(pipeline_family::shader_effect) ||
        family == static_cast<std::uint16_t>(pipeline_family::layer_effect_program);
}

inline bool pipeline_family_is_known(std::uint16_t family) noexcept {
    return family != 0U && family < static_cast<std::uint16_t>(pipeline_family::count);
}

namespace pipeline_fingerprint {

inline std::uint64_t mix(std::uint64_t hash, std::uint64_t value) noexcept {
    hash ^= value + 0x9E3779B97F4A7C15ULL + (hash << 6U) + (hash >> 2U);
    return hash;
}

inline std::uint64_t mix(std::uint64_t hash, std::string_view text) noexcept {
    for (const char character : text) {
        hash = (hash ^ static_cast<unsigned char>(character)) * 0x100000001B3ULL;
    }
    return mix(hash, text.size());
}

inline std::uint64_t mix(std::uint64_t hash, const void* pointer) noexcept {
    return mix(hash, static_cast<std::uint64_t>(reinterpret_cast<std::uintptr_t>(pointer)));
}

} // namespace pipeline_fingerprint

// Records name at most this many keys.
inline constexpr std::size_t pipeline_record_capacity = 4096U;

// The record: a header, then the keys in their order of first use.
namespace pipeline_record {

inline constexpr std::uint32_t magic = 0x52504750U; // "PGPR"
inline constexpr std::uint16_t format_version = 1U;

struct header final {
    std::uint32_t magic = 0U;
    std::uint16_t format_version = 0U;
    std::uint16_t key_layout_version = 0U;
    // A hash of the engine's shader sources and of PROGPU_NATIVE_ABI_VERSION.
    std::uint64_t build = 0U;
    // A hash of the device's limits, which tell adapters and drivers apart;
    // the pinned wgpu-native cannot name the adapter of a device.
    std::uint64_t adapter = 0U;
    std::uint32_t target_format = 0U;
    std::uint32_t key_count = 0U;
};
static_assert(sizeof(header) == 32U);

// Writes the record into bytes (when it fits) and returns its size.
inline std::size_t write(
    std::span<std::byte> bytes,
    const header& identity,
    std::span<const pipeline_key> keys) noexcept {
    const std::size_t size = sizeof(header) + keys.size_bytes();
    if (bytes.size() < size) {
        return size;
    }
    header value = identity;
    value.magic = magic;
    value.format_version = format_version;
    value.key_layout_version = pipeline_key_layout_version;
    value.key_count = static_cast<std::uint32_t>(keys.size());
    std::memcpy(bytes.data(), &value, sizeof(value));
    if (!keys.empty()) {
        std::memcpy(bytes.data() + sizeof(value), keys.data(), keys.size_bytes());
    }
    return size;
}

// The keys of a record written for the same build, adapter and target format.
// A record of another build, adapter or format, or a truncated or malformed
// one, yields no keys: it is not an error. Keys of unknown families are
// skipped.
inline std::vector<pipeline_key> read(
    std::span<const std::byte> bytes,
    const header& identity) {
    std::vector<pipeline_key> keys;
    header value{};
    if (bytes.size() < sizeof(value)) {
        return keys;
    }
    std::memcpy(&value, bytes.data(), sizeof(value));
    if (value.magic != magic || value.format_version != format_version ||
        value.key_layout_version != pipeline_key_layout_version ||
        value.build != identity.build || value.adapter != identity.adapter ||
        value.target_format != identity.target_format ||
        value.key_count > pipeline_record_capacity ||
        bytes.size() != sizeof(value) + static_cast<std::size_t>(value.key_count) * sizeof(pipeline_key)) {
        return keys;
    }
    keys.reserve(value.key_count);
    for (std::size_t index = 0U; index < value.key_count; ++index) {
        pipeline_key key{};
        std::memcpy(&key, bytes.data() + sizeof(value) + index * sizeof(key), sizeof(key));
        if (pipeline_family_is_known(key.family)) {
            keys.push_back(key);
        }
    }
    return keys;
}

} // namespace pipeline_record

} // namespace progpu::native
