#pragma once

#include "progpu_webgpu_compat.hpp"

#include <cstdint>
#include <mutex>
#include <unordered_map>

namespace progpu::native {

// Thread-safe device-keyed cache for immutable WGPURenderPipeline handles shared across
// multiple progpu_native_engine instances bound to the same WGPUDevice (e.g. parallel
// band-rendering worker engines). Entries are ref-counted by active engine registrations
// and released before the last engine on a device releases the WGPUDevice itself.
enum class shared_pipeline_kind : std::uint32_t {
    solid_rect = 1U,
    analytic = 2U,
    analytic_masked = 3U,
    analytic_solid_box = 4U,
    analytic_opaque = 5U,
    analytic_mask_chain = 6U,
    analytic_brush_mask = 7U,
    native_solid_box = 8U,
    native_solid_box_opaque = 9U,
    native_stroke = 10U,
    native_text_clip = 11U,
    native_text_upright = 12U,
    text = 13U,
    text_masked = 14U,
    text_mask_chain = 15U,
    image_retained_unmasked = 16U,
};

class shared_device_pipeline_cache final {
public:
    static shared_device_pipeline_cache& instance() noexcept {
        static shared_device_pipeline_cache cache;
        return cache;
    }

    void register_engine(WGPUDevice device) noexcept {
        if (device == nullptr) {
            return;
        }
        std::lock_guard<std::mutex> lock(mutex_);
        ++devices_[device].engine_count;
    }

    void unregister_engine(WGPUDevice device) noexcept {
        if (device == nullptr) {
            return;
        }
        std::unordered_map<std::uint64_t, WGPURenderPipeline> to_release;
        {
            std::lock_guard<std::mutex> lock(mutex_);
            const auto it = devices_.find(device);
            if (it == devices_.end()) {
                return;
            }
            if (it->second.engine_count > 1U) {
                --it->second.engine_count;
                return;
            }
            to_release.swap(it->second.pipelines);
            devices_.erase(it);
        }
        for (const auto& entry : to_release) {
            if (entry.second != nullptr) {
                wgpuRenderPipelineRelease(entry.second);
            }
        }
    }

    WGPURenderPipeline get(
        WGPUDevice device,
        WGPUTextureFormat format,
        shared_pipeline_kind kind) noexcept {
        if (device == nullptr) {
            return nullptr;
        }
        const std::uint64_t key = make_key(format, kind);
        std::lock_guard<std::mutex> lock(mutex_);
        const auto dev_it = devices_.find(device);
        if (dev_it == devices_.end()) {
            return nullptr;
        }
        const auto it = dev_it->second.pipelines.find(key);
        if (it == dev_it->second.pipelines.end() || it->second == nullptr) {
            return nullptr;
        }
        wgpuRenderPipelineAddRef(it->second);
        return it->second;
    }

    void put(
        WGPUDevice device,
        WGPUTextureFormat format,
        shared_pipeline_kind kind,
        WGPURenderPipeline pipeline) noexcept {
        if (device == nullptr || pipeline == nullptr) {
            return;
        }
        const std::uint64_t key = make_key(format, kind);
        std::lock_guard<std::mutex> lock(mutex_);
        const auto dev_it = devices_.find(device);
        if (dev_it == devices_.end()) {
            return;
        }
        auto& slot = dev_it->second.pipelines[key];
        if (slot == nullptr) {
            wgpuRenderPipelineAddRef(pipeline);
            slot = pipeline;
        }
    }

private:
    struct device_entry {
        std::uint64_t engine_count = 0U;
        std::unordered_map<std::uint64_t, WGPURenderPipeline> pipelines;
    };

    static std::uint64_t make_key(
        WGPUTextureFormat format,
        shared_pipeline_kind kind) noexcept {
        return (static_cast<std::uint64_t>(static_cast<std::uint32_t>(format)) << 32U) |
            static_cast<std::uint64_t>(static_cast<std::uint32_t>(kind));
    }

    std::mutex mutex_;
    std::unordered_map<WGPUDevice, device_entry> devices_;
};

} // namespace progpu::native
