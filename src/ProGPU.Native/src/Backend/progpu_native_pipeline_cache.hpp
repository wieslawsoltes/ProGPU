#pragma once

#include "progpu_native_pipeline_key.hpp"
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

namespace pipeline_fingerprint {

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
    static constexpr std::size_t used_capacity = pipeline_record_capacity;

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
            std::find_if(used_.begin(), used_.end(), [&](const pipeline_key& existing) noexcept {
                return existing == key;
            }) != used_.end()) {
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

} // namespace progpu::native
