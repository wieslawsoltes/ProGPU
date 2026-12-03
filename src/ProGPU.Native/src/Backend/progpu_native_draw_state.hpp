#pragma once

#include "progpu_native.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <cstring>

struct resolved_draw_state {
    float opacity = 1.0F;
    float group_opacity = 1.0F;
    std::uint32_t group_revision = 0U;
    std::uint32_t group_blend_mode = PROGPU_NATIVE_BLEND_SRC_OVER;
    bool has_clip = false;
    bool has_drawable_clip = true;
    std::uint32_t clip_x = 0U;
    std::uint32_t clip_y = 0U;
    std::uint32_t clip_width = 0U;
    std::uint32_t clip_height = 0U;
    bool has_group_mask = false;
    progpu_native_group_mask group_mask{};
    bool has_group_effect = false;
    progpu_native_group_effect group_effect{};
    std::uint32_t effect_count = 0U;
    std::uint32_t effect_chain_revision = 0U;
    std::array<progpu_native_group_effect,
        PROGPU_NATIVE_MAX_GROUP_EFFECTS> group_effects{};
};

// The content identities of the engine: a 64-bit hash that reads eight bytes
// per step. One call covers one byte range; a range split over two calls at a
// multiple of eight bytes gives the same value, any other split does not. The
// values live in memory only: nothing stores or compares them across
// processes.
//
// It is inline: the content hashes of a scene append thousands of fields of
// four and eight bytes per frame, and a call with a known size compiles to a
// few instructions.
inline std::uint64_t append_content_hash64(
    std::uint64_t hash,
    const void* data,
    std::size_t size) noexcept {
    constexpr std::uint64_t multiplier = 0x9E3779B97F4A7C15ULL;
    const auto* bytes = static_cast<const std::uint8_t*>(data);
    while (size >= sizeof(std::uint64_t)) {
        std::uint64_t word = 0U;
        std::memcpy(&word, bytes, sizeof(word));
        hash = (hash ^ word) * multiplier;
        hash ^= hash >> 32U;
        bytes += sizeof(word);
        size -= sizeof(word);
    }
    if (size != 0U) {
        // The count of the remaining bytes sits in the top byte, so a short
        // tail differs from the same bytes followed by zeros.
        std::uint64_t word = static_cast<std::uint64_t>(size) << 56U;
        for (std::size_t index = 0U; index < size; ++index) {
            word |= static_cast<std::uint64_t>(bytes[index]) << (index * 8U);
        }
        hash = (hash ^ word) * multiplier;
        hash ^= hash >> 32U;
    }
    return hash;
}

// The identity of a whole scene stream: the bytes in four interleaved lanes of
// the content hash, folded at the end, so that the multiplications of one lane
// do not wait for another's. A stream of megabytes is hashed on every changed
// frame; one lane is a chain of dependent multiplications. Its values are not
// those of append_content_hash64 over the same bytes, and only streams hashed
// by this function are compared with each other.
inline std::uint64_t scene_stream_hash(const void* data, std::size_t size) noexcept {
    constexpr std::uint64_t multiplier = 0x9E3779B97F4A7C15ULL;
    constexpr std::uint64_t seed = 14695981039346656037ULL;
    const auto* bytes = static_cast<const std::uint8_t*>(data);
    std::uint64_t lanes[4]{seed, seed ^ 0x243F6A8885A308D3ULL, seed ^ 0x13198A2E03707344ULL,
        seed ^ 0xA4093822299F31D0ULL};
    while (size >= 4U * sizeof(std::uint64_t)) {
        for (std::uint64_t& lane : lanes) {
            std::uint64_t word = 0U;
            std::memcpy(&word, bytes, sizeof(word));
            lane = (lane ^ word) * multiplier;
            lane ^= lane >> 32U;
            bytes += sizeof(word);
        }
        size -= 4U * sizeof(std::uint64_t);
    }
    std::uint64_t hash = append_content_hash64(lanes[0], lanes + 1, 3U * sizeof(std::uint64_t));
    return append_content_hash64(hash, bytes, size);
}

void normalize_group_mask_radii(
    progpu_native_group_mask& mask) noexcept;

bool resolve_draw_state(
    const progpu_native_draw_state* state,
    std::uintptr_t target_view,
    std::uint32_t target_width,
    std::uint32_t target_height,
    float dpi_scale,
    resolved_draw_state& resolved) noexcept;
