#pragma once

#include "progpu_native_pipeline_key.hpp"
#include "progpu_webgpu_compat.hpp"
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
#include "progpu_native_browser_bridge.h"
#endif

#include <algorithm>
#include <atomic>
#include <chrono>
#include <condition_variable>
#include <functional>
#include <memory>
#include <mutex>
#include <new>
#include <thread>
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
// A thread with a stack of its own size: pipeline creation validates shaders
// recursively, deeper than the default stack of a secondary thread allows on
// some platforms. Defined in progpu_native_pipeline_record.cpp.
class large_stack_thread final {
public:
    large_stack_thread() = default;
    large_stack_thread(const large_stack_thread&) = delete;
    large_stack_thread& operator=(const large_stack_thread&) = delete;
    ~large_stack_thread() { join(); }

    // Runs entry(context) on the thread. False when the platform has no
    // threads or the thread could not start. A plain function pointer, not a
    // type-erased callable: the library exports no standard-library types.
    bool start(void (*entry)(void*) noexcept, void* context, std::size_t stack_bytes) noexcept;
    void join() noexcept;
    bool joinable() const noexcept { return state_ != nullptr; }

private:
    void* state_ = nullptr;
};

// The pipelines and shader modules of one device, shared by the engines on it,
// and the prewarm that makes pipelines on a worker thread before their first
// draw (#466). Engines of one device get each pipeline of a fixed family and
// each module of the engine's own sources once: the first request makes it,
// the others get it with a reference of their own. A request of a key that
// another thread is making waits for it instead of making it again.
//
// A pipeline made for one engine is used with the bind groups of another:
// their bind group layouts come from the same descriptors, which WebGPU
// implementations deduplicate on a device, and the fingerprint (with the
// shared modules) must match.
class device_pipeline_store;

// The work of one prewarm, run on the store's worker thread.
class prewarm_job {
public:
    virtual ~prewarm_job() = default;
    virtual void run(device_pipeline_store& store) noexcept = 0;
};

template<class Body>
class prewarm_job_of final : public prewarm_job {
public:
    explicit prewarm_job_of(Body&& body) : body_(std::move(body)) {}
    void run(device_pipeline_store& store) noexcept override { body_(store); }

private:
    Body body_;
};

class device_pipeline_store final {
public:
    struct statistics final {
        std::uint64_t reused = 0U;
        std::uint64_t mismatches = 0U;
    };

    // The prewarm of one host: keys to make, made by job on the worker.
    struct prewarm_status final {
        bool running = false;
        std::uint64_t queued = 0U;
        std::uint64_t made = 0U;
        std::uint64_t skipped = 0U;
        std::uint64_t nanoseconds = 0U;
    };

    device_pipeline_store(WGPUDevice device, const webgpu::dispatch& dispatch) noexcept
        : device_(device), dispatch_(dispatch) {
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
        bridge_generation_ = progpu_native_browser_bridge_generation();
#endif
        dispatch_.counters = nullptr;
        dispatch_.store = nullptr;
        const webgpu::dispatch_scope scope(&dispatch_);
        webgpu::device_add_ref(device_);
    }

    device_pipeline_store(const device_pipeline_store&) = delete;
    device_pipeline_store& operator=(const device_pipeline_store&) = delete;

    ~device_pipeline_store() {
        stop_prewarm();
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
        // After a browser bridge reset, handle IDs restart at kFirstDynamicHandle; releasing
        // handles cached from a superseded generation would alias and destroy fresh resources.
        if (bridge_generation_ != progpu_native_browser_bridge_generation()) {
            return;
        }
#endif
        const webgpu::dispatch_scope scope(&dispatch_);
        for (auto& entry : render_) {
            wgpuRenderPipelineRelease(entry.pipeline);
        }
        for (auto& entry : compute_) {
            wgpuComputePipelineRelease(entry.pipeline);
        }
        for (auto& entry : modules_) {
            wgpuShaderModuleRelease(entry.module);
        }
        for (auto& entry : stage_modules_) {
            wgpuShaderModuleRelease(entry.module);
        }
        for (auto& entry : shader_effects_) {
            wgpuRenderPipelineRelease(entry.pipeline);
            wgpuShaderModuleRelease(entry.module);
        }
        wgpuDeviceRelease(device_);
    }

    // The store of a device: the one its engines already share, or a new one.
    static std::shared_ptr<device_pipeline_store> acquire(
        WGPUDevice device, const webgpu::dispatch& dispatch) noexcept {
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
        // The browser binary bridge keeps per-thread handle tables behind a constant synthetic
        // WGPUDevice handle and resets handle IDs on device loss. Isolate stores per thread and
        // per bridge reset generation so engines never share cross-thread or stale handle IDs.
        struct browser_registry_entry final {
            WGPUDevice device = nullptr;
            std::uint64_t generation = 0U;
            std::weak_ptr<device_pipeline_store> store;
        };
#if defined(__EMSCRIPTEN_PTHREADS__) || !defined(__EMSCRIPTEN__)
        thread_local std::vector<browser_registry_entry> registry;
#else
        static std::vector<browser_registry_entry> registry;
#endif
        const std::uint64_t generation = progpu_native_browser_bridge_generation();
        try {
            for (auto entry = registry.begin(); entry != registry.end();) {
                if (entry->store.expired()) {
                    entry = registry.erase(entry);
                } else if (entry->device == device && entry->generation == generation) {
                    return entry->store.lock();
                } else {
                    ++entry;
                }
            }
            auto created = std::make_shared<device_pipeline_store>(device, dispatch);
            registry.push_back(browser_registry_entry{device, generation, created});
            return created;
        } catch (...) {
            return {};
        }
#else
        static std::mutex registry_mutex;
        static std::vector<std::pair<WGPUDevice, std::weak_ptr<device_pipeline_store>>> registry;
        const std::lock_guard lock(registry_mutex);
        try {
            for (auto entry = registry.begin(); entry != registry.end();) {
                if (entry->second.expired()) {
                    entry = registry.erase(entry);
                } else if (entry->first == device) {
                    return entry->second.lock();
                } else {
                    ++entry;
                }
            }
            auto created = std::make_shared<device_pipeline_store>(device, dispatch);
            registry.emplace_back(device, created);
            return created;
        } catch (...) {
            return {};
        }
#endif
    }

    WGPURenderPipeline render(
        WGPUDevice device,
        const pipeline_key& key,
        std::uint64_t fingerprint,
        const WGPURenderPipelineDescriptor& descriptor,
        statistics& statistics) noexcept {
        return make<WGPURenderPipeline>(render_, key, fingerprint, statistics,
            [&] { return wgpuDeviceCreateRenderPipeline(device, &descriptor); },
            [](WGPURenderPipeline pipeline) { wgpuRenderPipelineAddRef(pipeline); });
    }

    WGPUComputePipeline compute(
        WGPUDevice device,
        const pipeline_key& key,
        std::uint64_t fingerprint,
        const WGPUComputePipelineDescriptor& descriptor,
        statistics& statistics) noexcept {
        return make<WGPUComputePipeline>(compute_, key, fingerprint, statistics,
            [&] { return wgpuDeviceCreateComputePipeline(device, &descriptor); },
            [](WGPUComputePipeline pipeline) { wgpuComputePipelineAddRef(pipeline); });
    }

    bool contains(const pipeline_key& key) noexcept {
        const std::lock_guard lock(mutex_);
        return std::any_of(render_.begin(), render_.end(), [&](const auto& entry) { return entry.key == key; }) ||
            std::any_of(compute_.begin(), compute_.end(), [&](const auto& entry) { return entry.key == key; });
    }

    WGPUShaderModule find_module(std::uint64_t source) noexcept {
        const std::lock_guard lock(mutex_);
        for (const auto& entry : modules_) {
            if (entry.source == source) {
                wgpuShaderModuleAddRef(entry.module);
                return entry.module;
            }
        }
        return nullptr;
    }

    void keep_module(std::uint64_t source, WGPUShaderModule module) noexcept {
        const std::lock_guard lock(mutex_);
        for (const auto& entry : modules_) {
            if (entry.source == source) {
                return;
            }
        }
        try {
            modules_.push_back({source, module});
            wgpuShaderModuleAddRef(module);
        } catch (...) {
        }
    }

    WGPUShaderModule find_stage_module(std::uint64_t key_lo, std::uint64_t key_hi) noexcept {
        const std::lock_guard lock(mutex_);
        for (const auto& entry : stage_modules_) {
            if (entry.key_lo == key_lo && entry.key_hi == key_hi) {
                wgpuShaderModuleAddRef(entry.module);
                return entry.module;
            }
        }
        return nullptr;
    }

    void keep_stage_module(std::uint64_t key_lo, std::uint64_t key_hi, WGPUShaderModule module) noexcept {
        if (module == nullptr) {
            return;
        }
        const std::lock_guard lock(mutex_);
        for (const auto& entry : stage_modules_) {
            if (entry.key_lo == key_lo && entry.key_hi == key_hi) {
                return;
            }
        }
        try {
            stage_modules_.push_back({key_lo, key_hi, module});
            wgpuShaderModuleAddRef(module);
        } catch (...) {
        }
    }

    bool find_shader_effect(
        std::span<const std::byte> bytecode,
        std::uint32_t source_sampler,
        WGPUTextureFormat target_format,
        std::uint8_t flags,
        WGPUShaderModule& module,
        WGPURenderPipeline& pipeline,
        statistics& stats) noexcept {
        module = nullptr;
        pipeline = nullptr;
        const std::lock_guard lock(mutex_);
        WGPUShaderModule shared_module = nullptr;
        for (const auto& entry : shader_effects_) {
            if (entry.source_sampler == source_sampler &&
                (entry.flags & 3U) == (flags & 3U) &&
                entry.bytecode.size() == bytecode.size() &&
                std::equal(entry.bytecode.begin(), entry.bytecode.end(), bytecode.begin())) {
                if (shared_module == nullptr) {
                    shared_module = entry.module;
                }
                if (entry.target_format == target_format && entry.flags == flags) {
                    wgpuShaderModuleAddRef(entry.module);
                    wgpuRenderPipelineAddRef(entry.pipeline);
                    module = entry.module;
                    pipeline = entry.pipeline;
                    ++stats.reused;
                    return true;
                }
            }
        }
        if (shared_module != nullptr) {
            wgpuShaderModuleAddRef(shared_module);
            module = shared_module;
        }
        return false;
    }

    void keep_shader_effect(
        std::span<const std::byte> bytecode,
        std::uint32_t source_sampler,
        WGPUTextureFormat target_format,
        std::uint8_t flags,
        WGPUShaderModule module,
        WGPURenderPipeline pipeline) noexcept {
        if (module == nullptr || pipeline == nullptr) {
            return;
        }
        WGPUShaderModule evicted_module = nullptr;
        WGPURenderPipeline evicted_pipeline = nullptr;
        {
            const std::lock_guard lock(mutex_);
            for (const auto& entry : shader_effects_) {
                if (entry.source_sampler == source_sampler &&
                    entry.target_format == target_format &&
                    entry.flags == flags &&
                    entry.bytecode.size() == bytecode.size() &&
                    std::equal(entry.bytecode.begin(), entry.bytecode.end(), bytecode.begin())) {
                    return;
                }
            }
            try {
                shader_effect_entry added{};
                added.bytecode.assign(bytecode.begin(), bytecode.end());
                added.source_sampler = source_sampler;
                added.target_format = target_format;
                added.flags = flags;
                added.module = module;
                added.pipeline = pipeline;
                if (shader_effects_.size() >= max_shader_effect_entries) {
                    evicted_module = shader_effects_.front().module;
                    evicted_pipeline = shader_effects_.front().pipeline;
                    shader_effects_.erase(shader_effects_.begin());
                }
                shader_effects_.push_back(std::move(added));
                wgpuShaderModuleAddRef(module);
                wgpuRenderPipelineAddRef(pipeline);
            } catch (...) {
            }
        }
        if (evicted_pipeline != nullptr) {
            wgpuRenderPipelineRelease(evicted_pipeline);
        }
        if (evicted_module != nullptr) {
            wgpuShaderModuleRelease(evicted_module);
        }
    }

    // Starts job on the worker thread unless a prewarm is running. job makes
    // the keys given; it calls note_prewarm for each and stops early when
    // stopping() is true.
    template<class Body>
    bool start_prewarm(std::uint64_t queued, Body body) noexcept {
        std::unique_ptr<prewarm_job> job(
            new (std::nothrow) prewarm_job_of<Body>(std::move(body)));
        if (job == nullptr) {
            return false;
        }
        const std::lock_guard lock(mutex_);
        if (prewarm_.running) {
            return false;
        }
        // A finished worker no longer takes the lock: joining it here is safe.
        worker_.join();
        prewarm_ = {};
        prewarm_.running = true;
        prewarm_.queued = queued;
        stop_.store(false);
        job_ = std::move(job);
        const bool started = worker_.start(&device_pipeline_store::run_prewarm, this, prewarm_stack_bytes);
        if (!started) {
            prewarm_.running = false;
            job_.reset();
        }
        return started;
    }

    void note_prewarm(bool made) noexcept {
        const std::lock_guard lock(mutex_);
        if (made) {
            ++prewarm_.made;
        } else {
            ++prewarm_.skipped;
        }
    }

    bool stopping() const noexcept {
        return stop_.load(std::memory_order_relaxed);
    }

    prewarm_status prewarm() noexcept {
        const std::lock_guard lock(mutex_);
        return prewarm_;
    }

    void wait_prewarm() noexcept {
        std::unique_lock lock(mutex_);
        changed_.wait(lock, [&] { return !prewarm_.running; });
    }

    const webgpu::dispatch& dispatch() const noexcept {
        return dispatch_;
    }

private:
    // The worker's body: the job, then the prewarm's end under the lock.
    static void run_prewarm(void* context) noexcept {
        auto& store = *static_cast<device_pipeline_store*>(context);
        const auto start = std::chrono::steady_clock::now();
        store.job_->run(store);
        const std::lock_guard done(store.mutex_);
        store.job_.reset();
        store.prewarm_.running = false;
        store.prewarm_.nanoseconds = elapsed_nanoseconds(start);
        store.changed_.notify_all();
    }

    template<class Pipeline>
    struct entry final {
        pipeline_key key;
        std::uint64_t fingerprint = 0U;
        Pipeline pipeline = nullptr;
    };

    struct module_entry final {
        std::uint64_t source = 0U;
        WGPUShaderModule module = nullptr;
    };

    struct stage_module_entry final {
        std::uint64_t key_lo = 0U;
        std::uint64_t key_hi = 0U;
        WGPUShaderModule module = nullptr;
    };

    struct shader_effect_entry final {
        std::vector<std::byte> bytecode;
        std::uint32_t source_sampler = 0U;
        WGPUTextureFormat target_format = WGPUTextureFormat_Undefined;
        std::uint8_t flags = 0U;
        WGPUShaderModule module = nullptr;
        WGPURenderPipeline pipeline = nullptr;
    };

    static constexpr std::size_t max_shader_effect_entries = 256U;

    template<class Pipeline, class Create, class AddRef>
    Pipeline make(
        std::vector<entry<Pipeline>>& entries,
        const pipeline_key& key,
        std::uint64_t fingerprint,
        statistics& statistics,
        Create create,
        AddRef add_ref) noexcept {
        std::unique_lock lock(mutex_);
        for (;;) {
            const auto found = std::find_if(entries.begin(), entries.end(),
                [&](const auto& kept) { return kept.key == key; });
            if (found != entries.end()) {
                if (found->fingerprint == fingerprint) {
                    add_ref(found->pipeline);
                    ++statistics.reused;
                    return found->pipeline;
                }
                // The key does not name what the descriptor asks for: make
                // it and keep the first, so nothing wrong is reused.
                ++statistics.mismatches;
                lock.unlock();
                return create();
            }
            if (std::find_if(in_flight_.begin(), in_flight_.end(), [&](const pipeline_key& existing) noexcept {
                    return existing == key;
                }) == in_flight_.end()) {
                break;
            }
            // Another thread (the prewarm) is making it: wait for that one.
            const auto start = std::chrono::steady_clock::now();
            changed_.wait(lock);
            count(&frame_counter_values::prewarm_waits);
            count(&frame_counter_values::prewarm_wait_nanoseconds, elapsed_nanoseconds(start));
        }
        try {
            in_flight_.push_back(key);
        } catch (...) {
            lock.unlock();
            return create();
        }
        lock.unlock();
        Pipeline pipeline = create();
        lock.lock();
        in_flight_.erase(std::find_if(in_flight_.begin(), in_flight_.end(), [&](const pipeline_key& existing) noexcept {
            return existing == key;
        }));
        if (pipeline != nullptr) {
            try {
                entries.push_back({key, fingerprint, pipeline});
                add_ref(pipeline);
            } catch (...) {
            }
        }
        changed_.notify_all();
        return pipeline;
    }

    void stop_prewarm() noexcept {
        stop_.store(true);
        worker_.join();
    }

    // Shader validation recurses: debug builds need several megabytes.
    static constexpr std::size_t prewarm_stack_bytes = 16U * 1024U * 1024U;

    WGPUDevice device_ = nullptr;
#if defined(PROGPU_NATIVE_BROWSER_BRIDGE)
    std::uint64_t bridge_generation_ = 0U;
#endif
    webgpu::dispatch dispatch_{};
    std::mutex mutex_;
    std::condition_variable changed_;
    std::vector<entry<WGPURenderPipeline>> render_;
    std::vector<entry<WGPUComputePipeline>> compute_;
    std::vector<module_entry> modules_;
    std::vector<stage_module_entry> stage_modules_;
    std::vector<shader_effect_entry> shader_effects_;
    std::vector<pipeline_key> in_flight_;
    std::unique_ptr<prewarm_job> job_;
    large_stack_thread worker_;
    std::atomic<bool> stop_{false};
    prewarm_status prewarm_{};
};

// The keys an engine used, its record read back, and its requests of the
// device store.
class pipeline_cache final {
public:
    // At most this many keys are noted; a record names at most this many.
    static constexpr std::size_t used_capacity = pipeline_record_capacity;

    pipeline_cache() = default;
    pipeline_cache(const pipeline_cache&) = delete;
    pipeline_cache& operator=(const pipeline_cache&) = delete;

    void set_store(device_pipeline_store* store) noexcept {
        store_ = store;
    }

    device_pipeline_store* store() const noexcept {
        return store_;
    }

    // Returns a pipeline of the key that the caller owns (one reference), made
    // from the descriptor or the one the device store keeps for the key.
    WGPURenderPipeline render(
        WGPUDevice device,
        const pipeline_key& key,
        const WGPURenderPipelineDescriptor& descriptor) noexcept {
        note(key);
        if (store_ == nullptr || pipeline_family_is_programmed(key.family)) {
            return wgpuDeviceCreateRenderPipeline(device, &descriptor);
        }
        return store_->render(device, key, pipeline_fingerprint::of(descriptor, true), descriptor, statistics_);
    }

    WGPUComputePipeline compute(
        WGPUDevice device,
        const pipeline_key& key,
        const WGPUComputePipelineDescriptor& descriptor) noexcept {
        note(key);
        if (store_ == nullptr || pipeline_family_is_programmed(key.family)) {
            return wgpuDeviceCreateComputePipeline(device, &descriptor);
        }
        return store_->compute(device, key, pipeline_fingerprint::of(descriptor, true), descriptor, statistics_);
    }

    WGPURenderPipeline render(
        WGPUDevice device,
        pipeline_family family,
        const WGPURenderPipelineDescriptor& descriptor,
        std::uint64_t program = 0U,
        std::uint32_t recipe = 0U) noexcept {
        auto key = key_of(family, descriptor, program);
        key.recipe = recipe;
        return render(device, key, descriptor);
    }

    WGPUComputePipeline compute(
        WGPUDevice device,
        pipeline_family family,
        const WGPUComputePipelineDescriptor& descriptor,
        std::uint64_t program = 0U,
        std::uint32_t recipe = 0U) noexcept {
        auto key = key_of(family, descriptor, program);
        key.recipe = recipe;
        return compute(device, key, descriptor);
    }

    std::span<const pipeline_key> used() const noexcept {
        return used_;
    }

    std::span<const pipeline_key> requested() const noexcept {
        return requested_;
    }

    // The keys of a record read back, for the prewarm. Replaces the keys read
    // before.
    bool set_requested(std::span<const pipeline_key> keys) noexcept {
        try {
            requested_.assign(keys.begin(), keys.end());
            return true;
        } catch (...) {
            requested_.clear();
            return false;
        }
    }

    std::uint64_t reused() const noexcept { return statistics_.reused; }
    std::uint64_t mismatches() const noexcept { return statistics_.mismatches; }

    bool find_shader_effect(
        std::span<const std::byte> bytecode,
        std::uint32_t source_sampler,
        WGPUTextureFormat target_format,
        std::uint8_t flags,
        WGPUShaderModule& module,
        WGPURenderPipeline& pipeline) noexcept {
        if (store_ == nullptr) {
            module = nullptr;
            pipeline = nullptr;
            return false;
        }
        return store_->find_shader_effect(
            bytecode, source_sampler, target_format, flags, module, pipeline, statistics_);
    }

    void keep_shader_effect(
        std::span<const std::byte> bytecode,
        std::uint32_t source_sampler,
        WGPUTextureFormat target_format,
        std::uint8_t flags,
        WGPUShaderModule module,
        WGPURenderPipeline pipeline) noexcept {
        if (store_ != nullptr) {
            store_->keep_shader_effect(
                bytecode, source_sampler, target_format, flags, module, pipeline);
        }
    }

private:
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

    device_pipeline_store* store_ = nullptr;
    std::vector<pipeline_key> used_;
    std::vector<pipeline_key> requested_;
    device_pipeline_store::statistics statistics_{};
};

} // namespace progpu::native
