#pragma once

#include "progpu_webgpu_compat.hpp"

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <span>
#include <string_view>
#include <vector>

// Pipeline keys and the record of the pipelines a host used (#465, proposal 1
// of #462). Every pipeline the engine creates is named by a key before it is
// created: its family, a variant within the family, the colour format it
// writes and, for pipelines made from a program the host supplies, the hash of
// that program. The pipelines of fixed families are kept by key, so a second
// request of the same key reuses the pipeline; every key is noted in the order
// of its first use, which is the record a host stores and gives back on its
// next start (docs/native/pipelines.md).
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
    std::uint32_t reserved1 = 0U;
    // The hash of a host program (shader effects, layer effect programs), or 0.
    std::uint64_t program = 0U;

    friend bool operator==(const pipeline_key&, const pipeline_key&) = default;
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

inline std::uint64_t mix_blend(std::uint64_t hash, const WGPUBlendComponent& component) noexcept {
    hash = mix(hash, static_cast<std::uint64_t>(component.operation));
    hash = mix(hash, static_cast<std::uint64_t>(component.srcFactor));
    return mix(hash, static_cast<std::uint64_t>(component.dstFactor));
}

// What a render pipeline descriptor selects. With handles, the fingerprint
// that two requests of one key must agree on; without them, the stable
// variant of the key, the same in every run.
inline std::uint64_t of(const WGPURenderPipelineDescriptor& descriptor, bool handles = true) noexcept {
    std::uint64_t hash = 0xCBF29CE484222325ULL;
    // Not the layout: some families make theirs for each creation.
    if (handles) {
        hash = mix(hash, static_cast<const void*>(descriptor.vertex.module));
        if (descriptor.fragment != nullptr) {
            hash = mix(hash, static_cast<const void*>(descriptor.fragment->module));
        }
    } else {
        hash = mix(hash, webgpu::label_text(descriptor.label));
    }
    hash = mix(hash, webgpu::label_text(descriptor.vertex.entryPoint));
    hash = mix(hash, static_cast<std::uint64_t>(descriptor.vertex.bufferCount));
    for (std::size_t index = 0U; index < descriptor.vertex.bufferCount; ++index) {
        const auto& buffer = descriptor.vertex.buffers[index];
        hash = mix(hash, static_cast<std::uint64_t>(buffer.arrayStride));
        hash = mix(hash, static_cast<std::uint64_t>(buffer.stepMode));
        for (std::size_t attribute = 0U; attribute < buffer.attributeCount; ++attribute) {
            hash = mix(hash, static_cast<std::uint64_t>(buffer.attributes[attribute].format));
            hash = mix(hash, static_cast<std::uint64_t>(buffer.attributes[attribute].offset));
            hash = mix(hash, static_cast<std::uint64_t>(buffer.attributes[attribute].shaderLocation));
        }
    }
    hash = mix(hash, static_cast<std::uint64_t>(descriptor.primitive.topology));
    hash = mix(hash, static_cast<std::uint64_t>(descriptor.primitive.stripIndexFormat));
    hash = mix(hash, static_cast<std::uint64_t>(descriptor.primitive.frontFace));
    hash = mix(hash, static_cast<std::uint64_t>(descriptor.primitive.cullMode));
    if (descriptor.depthStencil != nullptr) {
        hash = mix(hash, static_cast<std::uint64_t>(descriptor.depthStencil->format));
        hash = mix(hash, static_cast<std::uint64_t>(descriptor.depthStencil->depthWriteEnabled));
        hash = mix(hash, static_cast<std::uint64_t>(descriptor.depthStencil->depthCompare));
    }
    hash = mix(hash, static_cast<std::uint64_t>(descriptor.multisample.count));
    hash = mix(hash, static_cast<std::uint64_t>(descriptor.multisample.mask));
    if (descriptor.fragment != nullptr) {
        const auto& fragment = *descriptor.fragment;
        hash = mix(hash, webgpu::label_text(fragment.entryPoint));
        for (std::size_t index = 0U; index < fragment.targetCount; ++index) {
            const auto& target = fragment.targets[index];
            hash = mix(hash, static_cast<std::uint64_t>(target.format));
            hash = mix(hash, static_cast<std::uint64_t>(target.writeMask));
            if (target.blend != nullptr) {
                hash = mix_blend(hash, target.blend->color);
                hash = mix_blend(hash, target.blend->alpha);
            }
        }
    }
    return hash;
}

inline std::uint64_t of(const WGPUComputePipelineDescriptor& descriptor, bool handles = true) noexcept {
    std::uint64_t hash = 0xCBF29CE484222325ULL;
    if (handles) {
        hash = mix(hash, static_cast<const void*>(descriptor.compute.module));
    } else {
        hash = mix(hash, webgpu::label_text(descriptor.label));
    }
    return mix(hash, webgpu::label_text(descriptor.compute.entryPoint));
}

inline std::uint32_t fold(std::uint64_t hash) noexcept {
    return static_cast<std::uint32_t>(hash ^ (hash >> 32U));
}

} // namespace pipeline_fingerprint

// The key of a pipeline of a family, from the descriptor it is made from.
inline pipeline_key key_of(
    pipeline_family family,
    const WGPURenderPipelineDescriptor& descriptor,
    std::uint64_t program = 0U) noexcept {
    pipeline_key key{};
    key.family = static_cast<std::uint16_t>(family);
    key.variant = pipeline_fingerprint::fold(pipeline_fingerprint::of(descriptor, false));
    key.color_format = descriptor.fragment != nullptr && descriptor.fragment->targetCount != 0U
        ? static_cast<std::uint32_t>(descriptor.fragment->targets[0].format)
        : 0U;
    key.program = program;
    return key;
}

inline pipeline_key key_of(
    pipeline_family family,
    const WGPUComputePipelineDescriptor& descriptor,
    std::uint64_t program = 0U) noexcept {
    pipeline_key key{};
    key.family = static_cast<std::uint16_t>(family);
    key.variant = pipeline_fingerprint::fold(pipeline_fingerprint::of(descriptor, false));
    key.program = program;
    return key;
}

// The engine's pipelines by key, and the keys in their order of first use.
class pipeline_cache final {
public:
    // At most this many keys are noted; a record names at most this many.
    static constexpr std::size_t used_capacity = 4096U;

    pipeline_cache() = default;
    pipeline_cache(const pipeline_cache&) = delete;
    pipeline_cache& operator=(const pipeline_cache&) = delete;

    ~pipeline_cache() {
        release();
    }

    // Returns a pipeline of the key that the caller owns (one reference), made
    // from the descriptor or reused from an earlier request of the same key.
    WGPURenderPipeline render(
        WGPUDevice device,
        const pipeline_key& key,
        const WGPURenderPipelineDescriptor& descriptor) noexcept {
        note(key);
        const bool kept = !pipeline_family_is_programmed(key.family);
        const std::uint64_t fingerprint = pipeline_fingerprint::of(descriptor, true);
        if (kept) {
            for (const auto& entry : render_entries_) {
                if (entry.key == key) {
                    if (entry.fingerprint == fingerprint) {
                        wgpuRenderPipelineAddRef(entry.pipeline);
                        ++reused_;
                        return entry.pipeline;
                    }
                    // The key does not name what the descriptor asks for:
                    // make it and keep the first, so nothing wrong is reused.
                    ++mismatches_;
                    return wgpuDeviceCreateRenderPipeline(device, &descriptor);
                }
            }
        }
        WGPURenderPipeline pipeline = wgpuDeviceCreateRenderPipeline(device, &descriptor);
        if (pipeline != nullptr && kept) {
            try {
                render_entries_.push_back({key, fingerprint, pipeline});
                wgpuRenderPipelineAddRef(pipeline);
            } catch (...) {
            }
        }
        return pipeline;
    }

    WGPURenderPipeline render(
        WGPUDevice device,
        pipeline_family family,
        const WGPURenderPipelineDescriptor& descriptor,
        std::uint64_t program = 0U) noexcept {
        return render(device, key_of(family, descriptor, program), descriptor);
    }

    WGPUComputePipeline compute(
        WGPUDevice device,
        pipeline_family family,
        const WGPUComputePipelineDescriptor& descriptor,
        std::uint64_t program = 0U) noexcept {
        return compute(device, key_of(family, descriptor, program), descriptor);
    }

    // Compute pipelines are noted by key and made; their owners keep them.
    WGPUComputePipeline compute(
        WGPUDevice device,
        const pipeline_key& key,
        const WGPUComputePipelineDescriptor& descriptor) noexcept {
        note(key);
        return wgpuDeviceCreateComputePipeline(device, &descriptor);
    }

    std::span<const pipeline_key> used() const noexcept {
        return used_;
    }

    std::span<const pipeline_key> requested() const noexcept {
        return requested_;
    }

    // The keys of a record read back, for the prewarm (#466). Replaces the
    // keys read before.
    bool set_requested(std::span<const pipeline_key> keys) noexcept {
        try {
            requested_.assign(keys.begin(), keys.end());
            return true;
        } catch (...) {
            requested_.clear();
            return false;
        }
    }

    std::uint64_t reused() const noexcept { return reused_; }
    std::uint64_t mismatches() const noexcept { return mismatches_; }

    void release() noexcept {
        for (auto& entry : render_entries_) {
            if (entry.pipeline != nullptr) {
                wgpuRenderPipelineRelease(entry.pipeline);
            }
        }
        render_entries_.clear();
    }

private:
    struct render_entry final {
        pipeline_key key;
        std::uint64_t fingerprint = 0U;
        WGPURenderPipeline pipeline = nullptr;
    };

    void note(const pipeline_key& key) noexcept {
        if (used_.size() >= used_capacity ||
            std::find(used_.begin(), used_.end(), key) != used_.end()) {
            return;
        }
        try {
            used_.push_back(key);
        } catch (...) {
        }
    }

    std::vector<render_entry> render_entries_;
    std::vector<pipeline_key> used_;
    std::vector<pipeline_key> requested_;
    std::uint64_t reused_ = 0U;
    std::uint64_t mismatches_ = 0U;
};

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
        value.key_count > pipeline_cache::used_capacity ||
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
