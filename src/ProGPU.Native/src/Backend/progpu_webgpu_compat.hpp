#pragma once

#include "progpu_native.h"
#include "progpu_native_webgpu_synchronization.hpp"
#include "progpu_native_frame_counters.hpp"
#include "progpu_native_pipeline_trace.hpp"

#include <webgpu.h>
#if !defined(PROGPU_NATIVE_DAWN_ABI)
#include <wgpu.h>
#ifndef wgpuRenderPipelineAddRef
#define wgpuRenderPipelineAddRef wgpuRenderPipelineReference
#endif
#ifndef wgpuBindGroupAddRef
#define wgpuBindGroupAddRef wgpuBindGroupReference
#endif
#ifndef wgpuBufferAddRef
#define wgpuBufferAddRef wgpuBufferReference
#endif
#ifndef wgpuRenderBundleAddRef
#define wgpuRenderBundleAddRef wgpuRenderBundleReference
#endif
#endif

#include <atomic>
#include <chrono>
#if defined(PROGPU_NATIVE_DAWN_ABI) && !defined(PROGPU_NATIVE_BROWSER)
#include <condition_variable>
#include <mutex>
#endif
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <memory>
#include <new>
#include <string_view>
#include <thread>
#include <type_traits>

namespace progpu::native {

// The store of pipelines and shader modules of one device, shared by the
// engines on it (progpu_native_device_pipelines.hpp).
class device_pipeline_store;
inline thread_local device_pipeline_store* active_pipeline_store = nullptr;

// Shader modules shared by source: a module made from the same WGSL on the
// same device is given again (with a reference of its own). Host programs
// are not shared.
WGPUShaderModule find_shared_shader_module(
    device_pipeline_store& store, std::uint64_t source, std::string_view label) noexcept;
void keep_shared_shader_module(
    device_pipeline_store& store, std::uint64_t source, std::string_view label, WGPUShaderModule module) noexcept;

} // namespace progpu::native

namespace progpu::native::webgpu {

struct buffer_map_read_state final {
    std::atomic<std::uint32_t> references{1U};
    std::atomic<std::uint8_t> completion{0U};
};

inline constexpr std::uint8_t buffer_map_pending = 0U;
inline constexpr std::uint8_t buffer_map_succeeded = 1U;
inline constexpr std::uint8_t buffer_map_failed = 2U;

inline buffer_map_read_state* create_buffer_map_read_state() noexcept {
    return new (std::nothrow) buffer_map_read_state{};
}

inline void retain_buffer_map_read_state(
    buffer_map_read_state* state) noexcept {
    if (state != nullptr) {
        state->references.fetch_add(1U, std::memory_order_relaxed);
    }
}

inline void release_buffer_map_read_state(
    buffer_map_read_state* state) noexcept {
    if (state != nullptr &&
        state->references.fetch_sub(1U, std::memory_order_acq_rel) == 1U) {
        delete state;
    }
}

inline void initialize_color_attachment(
    WGPURenderPassColorAttachment& attachment) noexcept {
    // Both supported headers expose depthSlice, but only the modern Dawn ABI
    // validates its sentinel for a non-3D target. Zero names depth slice zero
    // and is therefore invalid for ordinary 2D render attachments.
    attachment.depthSlice = WGPU_DEPTH_SLICE_UNDEFINED;
}

#if defined(PROGPU_NATIVE_DAWN_ABI)

using proc_resolver = void* (*)(void* context, const char* name);

#define PROGPU_NATIVE_DAWN_PROC_LIST(X) \
    X(BindGroupAddRef) \
    X(BindGroupLayoutRelease) \
    X(BindGroupRelease) \
    X(BufferAddRef) \
    X(BufferDestroy) \
    X(BufferGetConstMappedRange) \
    X(BufferGetMapState) \
    X(BufferGetSize) \
    X(BufferMapAsync) \
    X(BufferRelease) \
    X(BufferUnmap) \
    X(CommandBufferRelease) \
    X(CommandEncoderBeginComputePass) \
    X(CommandEncoderBeginRenderPass) \
    X(CommandEncoderClearBuffer) \
    X(CommandEncoderCopyBufferToBuffer) \
    X(CommandEncoderCopyBufferToTexture) \
    X(CommandEncoderCopyTextureToBuffer) \
    X(CommandEncoderCopyTextureToTexture) \
    X(CommandEncoderFinish) \
    X(CommandEncoderRelease) \
    X(ComputePassEncoderDispatchWorkgroups) \
    X(ComputePassEncoderDispatchWorkgroupsIndirect) \
    X(ComputePassEncoderEnd) \
    X(ComputePassEncoderRelease) \
    X(ComputePassEncoderSetBindGroup) \
    X(ComputePassEncoderSetPipeline) \
    X(ComputePipelineAddRef) \
    X(ComputePipelineRelease) \
    X(DeviceAddRef) \
    X(DeviceGetLimits) \
    X(DeviceCreateBindGroup) \
    X(DeviceCreateBindGroupLayout) \
    X(DeviceCreateBuffer) \
    X(DeviceCreateCommandEncoder) \
    X(DeviceCreateComputePipeline) \
    X(DeviceCreatePipelineLayout) \
    X(DeviceCreateRenderBundleEncoder) \
    X(DeviceCreateRenderPipeline) \
    X(DeviceCreateSampler) \
    X(DeviceCreateShaderModule) \
    X(DeviceCreateTexture) \
    X(DeviceRelease) \
    X(InstanceAddRef) \
    X(InstanceRelease) \
    X(InstanceWaitAny) \
    X(PipelineLayoutRelease) \
    X(QueueAddRef) \
    X(QueueOnSubmittedWorkDone) \
    X(QueueRelease) \
    X(QueueSubmit) \
    X(QueueWriteBuffer) \
    X(QueueWriteTexture) \
    X(RenderPassEncoderDraw) \
    X(RenderPassEncoderDrawIndexed) \
    X(RenderPassEncoderEnd) \
    X(RenderPassEncoderExecuteBundles) \
    X(RenderPassEncoderRelease) \
    X(RenderPassEncoderSetBindGroup) \
    X(RenderPassEncoderSetIndexBuffer) \
    X(RenderPassEncoderSetPipeline) \
    X(RenderPassEncoderSetScissorRect) \
    X(RenderPassEncoderSetViewport) \
    X(RenderPassEncoderSetVertexBuffer) \
    X(RenderBundleEncoderDraw) \
    X(RenderBundleEncoderDrawIndexed) \
    X(RenderBundleEncoderFinish) \
    X(RenderBundleEncoderRelease) \
    X(RenderBundleEncoderSetBindGroup) \
    X(RenderBundleEncoderSetIndexBuffer) \
    X(RenderBundleEncoderSetPipeline) \
    X(RenderBundleEncoderSetVertexBuffer) \
    X(RenderBundleAddRef) \
    X(RenderBundleRelease) \
    X(RenderPipelineGetBindGroupLayout) \
    X(RenderPipelineAddRef) \
    X(RenderPipelineRelease) \
    X(SamplerRelease) \
    X(ShaderModuleAddRef) \
    X(ShaderModuleRelease) \
    X(TextureCreateView) \
    X(TextureDestroy) \
    X(TextureGetDepthOrArrayLayers) \
    X(TextureGetDimension) \
    X(TextureGetFormat) \
    X(TextureGetHeight) \
    X(TextureGetMipLevelCount) \
    X(TextureGetSampleCount) \
    X(TextureGetWidth) \
    X(TextureRelease) \
    X(TextureViewAddRef) \
    X(TextureViewRelease)

struct dispatch final {
#define PROGPU_NATIVE_DECLARE_DAWN_PROC(Name) \
    WGPUProc##Name wgpu##Name = nullptr;
    PROGPU_NATIVE_DAWN_PROC_LIST(PROGPU_NATIVE_DECLARE_DAWN_PROC)
#undef PROGPU_NATIVE_DECLARE_DAWN_PROC
#if !defined(PROGPU_NATIVE_BROWSER)
    WGPUProcDeviceCreateRenderPipelineAsync wgpuDeviceCreateRenderPipelineAsync = nullptr;
    WGPUProcDeviceCreateComputePipelineAsync wgpuDeviceCreateComputePipelineAsync = nullptr;
#endif
    WGPUProcDeviceHasFeature wgpuDeviceHasFeature = nullptr;
    WGPUProcDeviceCreateQuerySet wgpuDeviceCreateQuerySet = nullptr;
    WGPUProcCommandEncoderResolveQuerySet wgpuCommandEncoderResolveQuerySet = nullptr;
    WGPUProcQuerySetDestroy wgpuQuerySetDestroy = nullptr;
    WGPUProcQuerySetRelease wgpuQuerySetRelease = nullptr;
    // The counters of the engine that owns this table; a scope of it counts there.
    frame_counters* counters = nullptr;
    // The pipeline store of the device, which shares shader modules by source.
    device_pipeline_store* store = nullptr;

    bool load(void* context, proc_resolver resolver) noexcept {
#if defined(PROGPU_NATIVE_BROWSER)
        (void)context;
        (void)resolver;
#define PROGPU_NATIVE_LOAD_BROWSER_PROC(Name) \
        wgpu##Name = &::wgpu##Name;
        PROGPU_NATIVE_DAWN_PROC_LIST(PROGPU_NATIVE_LOAD_BROWSER_PROC)
#undef PROGPU_NATIVE_LOAD_BROWSER_PROC
#if !defined(PROGPU_NATIVE_BROWSER_BRIDGE)
        wgpuDeviceHasFeature = &::wgpuDeviceHasFeature;
        wgpuDeviceCreateQuerySet = &::wgpuDeviceCreateQuerySet;
        wgpuCommandEncoderResolveQuerySet = &::wgpuCommandEncoderResolveQuerySet;
        wgpuQuerySetDestroy = &::wgpuQuerySetDestroy;
        wgpuQuerySetRelease = &::wgpuQuerySetRelease;
#endif
        return true;
#else
        if (resolver == nullptr) {
            return false;
        }
        bool complete = true;
#define PROGPU_NATIVE_LOAD_DAWN_PROC(Name) \
        wgpu##Name = reinterpret_cast<WGPUProc##Name>( \
            resolver(context, "wgpu" #Name)); \
        complete = complete && wgpu##Name != nullptr;
        PROGPU_NATIVE_DAWN_PROC_LIST(PROGPU_NATIVE_LOAD_DAWN_PROC)
#undef PROGPU_NATIVE_LOAD_DAWN_PROC
        wgpuDeviceCreateRenderPipelineAsync =
            reinterpret_cast<WGPUProcDeviceCreateRenderPipelineAsync>(
                resolver(context, "wgpuDeviceCreateRenderPipelineAsync"));
        wgpuDeviceCreateComputePipelineAsync =
            reinterpret_cast<WGPUProcDeviceCreateComputePipelineAsync>(
                resolver(context, "wgpuDeviceCreateComputePipelineAsync"));
        wgpuDeviceHasFeature =
            reinterpret_cast<WGPUProcDeviceHasFeature>(
                resolver(context, "wgpuDeviceHasFeature"));
        wgpuDeviceCreateQuerySet =
            reinterpret_cast<WGPUProcDeviceCreateQuerySet>(
                resolver(context, "wgpuDeviceCreateQuerySet"));
        wgpuCommandEncoderResolveQuerySet =
            reinterpret_cast<WGPUProcCommandEncoderResolveQuerySet>(
                resolver(context, "wgpuCommandEncoderResolveQuerySet"));
        wgpuQuerySetDestroy =
            reinterpret_cast<WGPUProcQuerySetDestroy>(
                resolver(context, "wgpuQuerySetDestroy"));
        wgpuQuerySetRelease =
            reinterpret_cast<WGPUProcQuerySetRelease>(
                resolver(context, "wgpuQuerySetRelease"));
        return complete;
#endif
    }
};

#if !defined(PROGPU_NATIVE_BROWSER)
inline thread_local bool dawn_prewarm_thread = false;
#endif

inline thread_local const dispatch* current_dispatch = nullptr;

class dispatch_scope final {
public:
    explicit dispatch_scope(const dispatch* value) noexcept
        : previous_(current_dispatch),
          previous_counters_(active_frame_counters),
          previous_store_(active_pipeline_store) {
        current_dispatch = value;
        if (value != nullptr && value->counters != nullptr) {
            active_frame_counters = value->counters;
        }
        if (value != nullptr && value->store != nullptr) {
            active_pipeline_store = value->store;
        }
    }

    ~dispatch_scope() {
        current_dispatch = previous_;
        active_frame_counters = previous_counters_;
        active_pipeline_store = previous_store_;
    }

    dispatch_scope(const dispatch_scope&) = delete;
    dispatch_scope& operator=(const dispatch_scope&) = delete;

private:
    const dispatch* previous_;
    frame_counters* previous_counters_;
    device_pipeline_store* previous_store_;
};

inline const dispatch& active_dispatch() noexcept {
    if (current_dispatch == nullptr) {
        std::abort();
    }
    return *current_dispatch;
}

template<std::size_t Size>
constexpr WGPUStringView string_view(
    const char (&value)[Size]) noexcept {
    return WGPUStringView{value, Size - 1U};
}

inline WGPUStringView string_view(const char* value) noexcept {
    return WGPUStringView{value, WGPU_STRLEN};
}

inline WGPUStringView string_view(
    const std::uint8_t* value,
    std::size_t size) noexcept {
    return WGPUStringView{
        reinterpret_cast<const char*>(value),
        size
    };
}

inline WGPUStringView make_string_view(
    const char* value,
    std::size_t size) noexcept {
    return WGPUStringView{value, size};
}

inline std::string_view label_text(WGPUStringView label) noexcept {
    if (label.data == nullptr) {
        return {};
    }
    return label.length == WGPU_STRLEN
        ? std::string_view(label.data)
        : std::string_view(label.data, label.length);
}

inline std::string_view wgsl_code(const WGPUShaderModuleDescriptor* descriptor) noexcept {
    for (const WGPUChainedStruct* chain = descriptor != nullptr ? descriptor->nextInChain : nullptr;
         chain != nullptr; chain = chain->next) {
        if (chain->sType == WGPUSType_ShaderSourceWGSL) {
            return label_text(reinterpret_cast<const WGPUShaderSourceWGSL*>(chain)->code);
        }
    }
    return {};
}

struct wgsl_source final {
    WGPUShaderSourceWGSL value{};

    wgsl_source(
        const std::uint8_t* code,
        std::size_t size) noexcept {
        value.chain.sType = WGPUSType_ShaderSourceWGSL;
        value.code = string_view(code, size);
    }

    WGPUChainedStruct* chain() noexcept {
        return &value.chain;
    }
};

using image_copy_texture = WGPUTexelCopyTextureInfo;
using texture_data_layout = WGPUTexelCopyBufferLayout;
using image_copy_buffer = WGPUTexelCopyBufferInfo;
using buffer_usage_flags = WGPUBufferUsage;
using texture_usage_flags = WGPUTextureUsage;

inline void instance_add_ref(WGPUInstance instance) noexcept {
    active_dispatch().wgpuInstanceAddRef(instance);
}

inline void instance_release(WGPUInstance instance) noexcept {
    active_dispatch().wgpuInstanceRelease(instance);
}

inline void device_add_ref(WGPUDevice device) noexcept {
    active_dispatch().wgpuDeviceAddRef(device);
}

inline void queue_add_ref(WGPUQueue queue) noexcept {
    active_dispatch().wgpuQueueAddRef(queue);
}

inline void texture_view_add_ref(WGPUTextureView view) noexcept {
    active_dispatch().wgpuTextureViewAddRef(view);
}

inline void queue_work_done(
    WGPUQueueWorkDoneStatus,
    WGPUStringView,
    void*,
    void*) noexcept {
}

inline std::uint64_t submit(
    WGPUQueue queue,
    std::size_t command_count,
    WGPUCommandBuffer const* commands) noexcept {
#if defined(PROGPU_NATIVE_BROWSER)
    static thread_local std::uint64_t submission_count = 0U;
    note_submit();
    active_dispatch().wgpuQueueSubmit(queue, command_count, commands);
    return ++submission_count;
#else
    note_submit();
    active_dispatch().wgpuQueueSubmit(queue, command_count, commands);
    WGPUQueueWorkDoneCallbackInfo callback{};
    callback.mode = WGPUCallbackMode_WaitAnyOnly;
    callback.callback = queue_work_done;
    return active_dispatch()
        .wgpuQueueOnSubmittedWorkDone(queue, callback)
        .id;
#endif
}

inline bool poll_submission(
    WGPUInstance instance,
    WGPUDevice,
    WGPUQueue,
    std::uint64_t submission_index,
    bool wait) noexcept {
#if defined(PROGPU_NATIVE_BROWSER)
    (void)instance;
    (void)submission_index;
    (void)wait;
    return false;
#else
    WGPUFutureWaitInfo future{};
    future.future.id = submission_index;
    const WGPUWaitStatus status = active_dispatch().wgpuInstanceWaitAny(
        instance,
        1U,
        &future,
        wait ? UINT64_MAX : 0U);
    return status == WGPUWaitStatus_Success && future.completed != 0U;
#endif
}

// Whether the work of one earlier submission has completed, without waiting
// and without the work submitted after it. Each submission has a future of its
// own here: the token `submit` returned.
struct submission_watch final {
    bool watch(WGPUQueue, std::uint64_t) noexcept {
        return true;
    }
    bool done(
        WGPUInstance instance,
        WGPUDevice device,
        WGPUQueue queue,
        std::uint64_t submission_index,
        std::uint64_t) const noexcept {
        return poll_submission(instance, device, queue, submission_index, false);
    }
};

inline WGPUBufferMapState poll_buffer_map(
    WGPUDevice,
    WGPUBuffer buffer,
    const buffer_map_read_state& state) noexcept {
    // Buffer state alone does not prove that the callback has published its
    // completion. Do not recycle callback storage while it can still write it.
    (void)buffer;
    const auto completion = state.completion.load(std::memory_order_acquire);
    if (completion == buffer_map_pending) {
        return WGPUBufferMapState_Pending;
    }
    return completion == buffer_map_succeeded
        ? WGPUBufferMapState_Mapped
        : WGPUBufferMapState_Unmapped;
}

inline std::uint64_t buffer_map_async(
    WGPUBuffer buffer,
    WGPUMapMode mode,
    std::uint64_t offset,
    std::uint64_t size,
    WGPUBufferMapCallbackInfo callback) noexcept {
#if defined(PROGPU_NATIVE_BROWSER)
    ::wgpuBufferMapAsync(buffer, mode, offset, size, callback);
    return 0U;
#else
    return active_dispatch().wgpuBufferMapAsync(
        buffer,
        mode,
        offset,
        size,
        callback).id;
#endif
}

inline const void* buffer_get_const_mapped_range(
    WGPUBuffer buffer,
    std::uint64_t size) noexcept {
    return active_dispatch().wgpuBufferGetConstMappedRange(
        buffer,
        0U,
        size);
}

inline void buffer_unmap(WGPUBuffer buffer) noexcept {
    active_dispatch().wgpuBufferUnmap(buffer);
}

#else

struct dispatch final {
    // The counters of the engine that owns this table; a scope of it counts there.
    frame_counters* counters = nullptr;
    // The pipeline store of the device, which shares shader modules by source.
    device_pipeline_store* store = nullptr;
};

class dispatch_scope final {
public:
    explicit dispatch_scope(const dispatch* value) noexcept
        : previous_counters_(active_frame_counters),
          previous_store_(active_pipeline_store) {
        if (value != nullptr && value->counters != nullptr) {
            active_frame_counters = value->counters;
        }
        if (value != nullptr && value->store != nullptr) {
            active_pipeline_store = value->store;
        }
    }

    ~dispatch_scope() {
        active_frame_counters = previous_counters_;
        active_pipeline_store = previous_store_;
    }

    dispatch_scope(const dispatch_scope&) = delete;
    dispatch_scope& operator=(const dispatch_scope&) = delete;

private:
    process_render_scope synchronization_scope_;
    frame_counters* previous_counters_;
    device_pipeline_store* previous_store_;
};

template<std::size_t Size>
constexpr const char* string_view(
    const char (&value)[Size]) noexcept {
    return value;
}

inline const char* string_view(const char* value) noexcept {
    return value;
}

inline const char* string_view(
    const std::uint8_t* value,
    std::size_t) noexcept {
    return reinterpret_cast<const char*>(value);
}

inline const char* make_string_view(
    const char* value,
    std::size_t size) noexcept {
    return size != 0U ? value : nullptr;
}

inline std::string_view label_text(const char* label) noexcept {
    return label != nullptr ? std::string_view(label) : std::string_view{};
}

inline std::string_view wgsl_code(const WGPUShaderModuleDescriptor* descriptor) noexcept {
    for (const WGPUChainedStruct* chain = descriptor != nullptr ? descriptor->nextInChain : nullptr;
         chain != nullptr; chain = chain->next) {
        if (chain->sType == WGPUSType_ShaderModuleWGSLDescriptor) {
            return label_text(reinterpret_cast<const WGPUShaderModuleWGSLDescriptor*>(chain)->code);
        }
    }
    return {};
}

struct wgsl_source final {
    WGPUShaderModuleWGSLDescriptor value{};

    wgsl_source(
        const std::uint8_t* code,
        std::size_t size) noexcept {
        value.chain.sType = WGPUSType_ShaderModuleWGSLDescriptor;
        value.code = string_view(code, size);
    }

    WGPUChainedStruct* chain() noexcept {
        return &value.chain;
    }
};

using image_copy_texture = WGPUImageCopyTexture;
using texture_data_layout = WGPUTextureDataLayout;
using image_copy_buffer = WGPUImageCopyBuffer;
using buffer_usage_flags = WGPUBufferUsageFlags;
using texture_usage_flags = WGPUTextureUsageFlags;

inline void instance_add_ref(WGPUInstance instance) noexcept {
    wgpuInstanceReference(instance);
}

inline void instance_release(WGPUInstance instance) noexcept {
    wgpuInstanceRelease(instance);
}

inline void device_add_ref(WGPUDevice device) noexcept {
    wgpuDeviceReference(device);
}

inline void queue_add_ref(WGPUQueue queue) noexcept {
    wgpuQueueReference(queue);
}

inline void texture_view_add_ref(WGPUTextureView view) noexcept {
    wgpuTextureViewReference(view);
}

inline std::uint64_t submit(
    WGPUQueue queue,
    std::size_t command_count,
    WGPUCommandBuffer const* commands) noexcept {
    note_submit();
    return wgpuQueueSubmitForIndex(queue, command_count, commands);
}

inline bool poll_submission(
    WGPUInstance,
    WGPUDevice device,
    WGPUQueue queue,
    std::uint64_t submission_index,
    bool wait) noexcept {
    const WGPUWrappedSubmissionIndex wrapped{
        queue,
        submission_index
    };
    // Do not enter the pinned runtime's timed blocking wait: it can mistake
    // its five-second timeout for fence completion (wgpu issue 4589).
    // Queue-empty is conservative for the validated token and all prior work.
    return poll_queue_completion(wait,
        [&]() noexcept { return wgpuDevicePoll(device, false, &wrapped) != 0U; },
        []() noexcept {
            std::this_thread::sleep_for(std::chrono::milliseconds(1));
        });
}

// Whether the work of one earlier submission has completed, without waiting
// and without the work submitted after it. A poll here says only whether the
// queue is empty, so a submission that is watched has a work-done callback,
// which records its count when the device is polled after the work; the
// counter outlives the engine for a callback that comes after it.
// Uses an intrusive ref-counted counter (no std::shared_ptr) so libc++ never
// emits exported __shared_ptr_emplace RTTI symbols into the shared library.
struct submission_watch final {
    struct counter final {
        std::atomic<std::uint64_t> value{0U};
        std::atomic<std::uint32_t> refs{1U};

        void retain() noexcept {
            refs.fetch_add(1U, std::memory_order_relaxed);
        }
        void release() noexcept {
            if (refs.fetch_sub(1U, std::memory_order_acq_rel) == 1U) {
                delete this;
            }
        }
    };

    counter* completed = nullptr;

    submission_watch() = default;
    submission_watch(const submission_watch&) = delete;
    submission_watch& operator=(const submission_watch&) = delete;
    ~submission_watch() noexcept {
        if (completed != nullptr) {
            completed->release();
        }
    }

    bool watch(WGPUQueue queue, std::uint64_t count) noexcept {
        struct token final {
            counter* completed = nullptr;
            std::uint64_t count = 0U;
        };
        try {
            if (completed == nullptr) {
                completed = new counter{};
            }
            completed->retain();
            auto* value = new token{completed, count};
            wgpuQueueOnSubmittedWorkDone(queue,
                [](WGPUQueueWorkDoneStatus status, void* user) {
                    auto* done = static_cast<token*>(user);
                    if (status == WGPUQueueWorkDoneStatus_Success) {
                        auto seen = done->completed->value.load(std::memory_order_relaxed);
                        while (seen < done->count &&
                            !done->completed->value.compare_exchange_weak(seen, done->count,
                                std::memory_order_release, std::memory_order_relaxed)) {
                        }
                    }
                    done->completed->release();
                    delete done;
                },
                value);
            return true;
        } catch (const std::bad_alloc&) {
            if (completed != nullptr) {
                completed->release();
            }
            return false;
        }
    }

    bool done(
        WGPUInstance,
        WGPUDevice device,
        WGPUQueue,
        std::uint64_t,
        std::uint64_t count) const noexcept {
        if (completed == nullptr) {
            return false;
        }
        if (completed->value.load(std::memory_order_acquire) >= count) {
            return true;
        }
        (void)wgpuDevicePoll(device, false, nullptr);
        return completed->value.load(std::memory_order_acquire) >= count;
    }
};

inline WGPUBufferMapState poll_buffer_map(
    WGPUDevice device,
    WGPUBuffer,
    const buffer_map_read_state& state) noexcept {
    (void)wgpuDevicePoll(device, false, nullptr);
    const auto completion = state.completion.load(std::memory_order_acquire);
    if (completion == buffer_map_pending) {
        return WGPUBufferMapState_Pending;
    }
    return completion == buffer_map_succeeded
        ? WGPUBufferMapState_Mapped
        : WGPUBufferMapState_Unmapped;
}

inline const void* buffer_get_const_mapped_range(
    WGPUBuffer buffer,
    std::uint64_t size) noexcept {
    return wgpuBufferGetConstMappedRange(buffer, 0U, size);
}

inline void buffer_unmap(WGPUBuffer buffer) noexcept {
    wgpuBufferUnmap(buffer);
}

#endif

inline WGPUVertexAttribute vertex_attribute(
    WGPUVertexFormat format,
    std::uint64_t offset,
    std::uint32_t shader_location) noexcept {
    WGPUVertexAttribute result{};
    result.format = format;
    result.offset = offset;
    result.shaderLocation = shader_location;
    return result;
}

inline std::uint32_t classify_bind_group_entry(
    const WGPUBindGroupLayoutEntry& entry) noexcept {
    if (entry.buffer.type == WGPUBufferBindingType_Uniform) {
        return entry.buffer.hasDynamicOffset != 0U
            ? static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_UNIFORM_BUFFER_DYNAMIC)
            : static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_UNIFORM_BUFFER);
    }
    if (entry.buffer.type == WGPUBufferBindingType_ReadOnlyStorage) {
        return entry.buffer.hasDynamicOffset != 0U
            ? static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_ONLY_DYNAMIC)
            : static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_ONLY);
    }
    if (entry.buffer.type == WGPUBufferBindingType_Storage) {
        return entry.buffer.hasDynamicOffset != 0U
            ? static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_WRITE_DYNAMIC)
            : static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_STORAGE_BUFFER_READ_WRITE);
    }
    if (entry.sampler.type == WGPUSamplerBindingType_Filtering ||
        entry.sampler.type == WGPUSamplerBindingType_NonFiltering ||
        entry.sampler.type == WGPUSamplerBindingType_Comparison) {
        return static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_SAMPLER);
    }
    if (entry.texture.sampleType == WGPUTextureSampleType_Float ||
        entry.texture.sampleType == WGPUTextureSampleType_UnfilterableFloat ||
        entry.texture.sampleType == WGPUTextureSampleType_Depth ||
        entry.texture.sampleType == WGPUTextureSampleType_Sint ||
        entry.texture.sampleType == WGPUTextureSampleType_Uint) {
        return static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_SAMPLED_TEXTURE);
    }
#if defined(PROGPU_NATIVE_DAWN_ABI)
    if (entry.storageTexture.access == WGPUStorageTextureAccess_ReadOnly) {
        return static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_STORAGE_TEXTURE_READ_ONLY);
    }
    if (entry.storageTexture.access == WGPUStorageTextureAccess_WriteOnly ||
        entry.storageTexture.access == WGPUStorageTextureAccess_ReadWrite) {
        return static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_STORAGE_TEXTURE_READ_WRITE);
    }
#else
    if (entry.storageTexture.access == WGPUStorageTextureAccess_WriteOnly) {
        return static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_STORAGE_TEXTURE_READ_WRITE);
    }
#endif
    return static_cast<std::uint32_t>(PROGPU_NATIVE_BINDING_INVALID);
}

namespace stage_hook {

using materialize_module_fn = WGPUShaderModule (*)(
    void* device,
    const char* label,
    std::size_t label_size,
    const char* wgsl,
    std::size_t wgsl_size) noexcept;

#if defined(PROGPU_NATIVE_BROWSER)
inline bool any_factory_registered() noexcept { return false; }
inline bool has_factory(void*) noexcept { return false; }
inline void register_bind_group_layout(
    void*,
    void*,
    const progpu_native_bind_group_entry_desc*,
    std::size_t,
    bool) noexcept {}
inline void unregister_bind_group_layout(void*) noexcept {}
inline void register_pipeline_layout(
    void*,
    void*,
    void* const*,
    std::size_t) noexcept {}
inline void unregister_pipeline_layout(void*) noexcept {}
inline void* create_lazy_shader_module(
    void*,
    std::string_view,
    std::string_view) noexcept {
    return nullptr;
}
inline bool retain_lazy_shader_module(void*) noexcept { return false; }
inline bool release_lazy_shader_module(void*, void**) noexcept { return false; }
inline void* resolve_stage_module(
    void*,
    void*,
    void* module_handle,
    progpu_native_shader_stage,
    std::string_view,
    std::string_view,
    std::uint32_t,
    device_pipeline_store*,
    bool& out_caller_owns_ref,
    materialize_module_fn) noexcept {
    out_caller_owns_ref = false;
    return module_handle;
}
#else
bool any_factory_registered() noexcept;
bool has_factory(void* device) noexcept;
void register_bind_group_layout(
    void* device,
    void* layout,
    const progpu_native_bind_group_entry_desc* entries,
    std::size_t entry_count,
    bool valid) noexcept;
void unregister_bind_group_layout(void* layout) noexcept;
void register_pipeline_layout(
    void* device,
    void* pipeline_layout,
    void* const* group_layouts,
    std::size_t group_count) noexcept;
void unregister_pipeline_layout(void* pipeline_layout) noexcept;
void* create_lazy_shader_module(
    void* device,
    std::string_view label,
    std::string_view wgsl) noexcept;
bool retain_lazy_shader_module(void* module) noexcept;
bool release_lazy_shader_module(
    void* module,
    void** out_materialized_to_release) noexcept;
void* resolve_stage_module(
    void* device,
    void* pipeline_layout,
    void* module_handle,
    progpu_native_shader_stage stage,
    std::string_view entry_point,
    std::string_view fragment_entry_point,
    std::uint32_t zero_initialize_workgroup_memory,
    device_pipeline_store* store,
    bool& out_caller_owns_ref,
    materialize_module_fn materialize) noexcept;
#endif

} // namespace stage_hook

} // namespace progpu::native::webgpu

#if defined(PROGPU_NATIVE_DAWN_ABI)
#define wgpuBindGroupAddRef \
    (::progpu::native::webgpu::active_dispatch().wgpuBindGroupAddRef)
#define wgpuBindGroupLayoutRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuBindGroupLayoutRelease)
#define wgpuBindGroupRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuBindGroupRelease)
#define wgpuBufferAddRef \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferAddRef)
#define wgpuBufferDestroy \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferDestroy)
#define wgpuBufferGetConstMappedRange \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferGetConstMappedRange)
#define wgpuBufferGetMapState \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferGetMapState)
#define wgpuBufferGetSize \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferGetSize)
#define wgpuBufferMapAsync \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferMapAsync)
#define wgpuBufferRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferRelease)
#define wgpuBufferUnmap \
    (::progpu::native::webgpu::active_dispatch().wgpuBufferUnmap)
#define wgpuCommandBufferRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandBufferRelease)
#define wgpuCommandEncoderBeginComputePass \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderBeginComputePass)
#define wgpuCommandEncoderBeginRenderPass \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderBeginRenderPass)
#define wgpuCommandEncoderClearBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderClearBuffer)
#define wgpuCommandEncoderCopyBufferToBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderCopyBufferToBuffer)
#define wgpuCommandEncoderCopyBufferToTexture \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderCopyBufferToTexture)
#define wgpuCommandEncoderCopyTextureToBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderCopyTextureToBuffer)
#define wgpuCommandEncoderCopyTextureToTexture \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderCopyTextureToTexture)
#define wgpuCommandEncoderFinish \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderFinish)
#define wgpuCommandEncoderRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuCommandEncoderRelease)
#define wgpuComputePassEncoderDispatchWorkgroups \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePassEncoderDispatchWorkgroups)
#define wgpuComputePassEncoderDispatchWorkgroupsIndirect \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePassEncoderDispatchWorkgroupsIndirect)
#define wgpuComputePassEncoderEnd \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePassEncoderEnd)
#define wgpuComputePassEncoderRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePassEncoderRelease)
#define wgpuComputePassEncoderSetBindGroup \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePassEncoderSetBindGroup)
#define wgpuComputePassEncoderSetPipeline \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePassEncoderSetPipeline)
#define wgpuComputePipelineRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePipelineRelease)
#define wgpuDeviceCreateBindGroup \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateBindGroup)
#define wgpuDeviceGetLimits \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceGetLimits)
#define wgpuDeviceCreateBindGroupLayout \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateBindGroupLayout)
#define wgpuDeviceCreateBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateBuffer)
#define wgpuDeviceCreateCommandEncoder \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateCommandEncoder)
#define wgpuDeviceCreateComputePipeline \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateComputePipeline)
#define wgpuDeviceCreatePipelineLayout \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreatePipelineLayout)
#define wgpuDeviceCreateRenderBundleEncoder \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateRenderBundleEncoder)
#define wgpuDeviceCreateRenderPipeline \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateRenderPipeline)
#define wgpuDeviceCreateSampler \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateSampler)
#define wgpuDeviceCreateShaderModule \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateShaderModule)
#define wgpuDeviceCreateTexture \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceCreateTexture)
#define wgpuDeviceRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuDeviceRelease)
#define wgpuPipelineLayoutRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuPipelineLayoutRelease)
#define wgpuQueueRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuQueueRelease)
#define wgpuQueueWriteBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuQueueWriteBuffer)
#define wgpuQueueWriteTexture \
    (::progpu::native::webgpu::active_dispatch().wgpuQueueWriteTexture)
#define wgpuRenderPassEncoderDraw \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderDraw)
#define wgpuRenderPassEncoderDrawIndexed \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderDrawIndexed)
#define wgpuRenderPassEncoderEnd \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderEnd)
#define wgpuRenderPassEncoderExecuteBundles \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderExecuteBundles)
#define wgpuRenderPassEncoderRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderRelease)
#define wgpuRenderPassEncoderSetBindGroup \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderSetBindGroup)
#define wgpuRenderPassEncoderSetIndexBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderSetIndexBuffer)
#define wgpuRenderPassEncoderSetPipeline \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderSetPipeline)
#define wgpuRenderPassEncoderSetScissorRect \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderSetScissorRect)
#define wgpuRenderPassEncoderSetViewport \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderSetViewport)
#define wgpuRenderPassEncoderSetVertexBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPassEncoderSetVertexBuffer)
#define wgpuRenderBundleEncoderDraw \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderDraw)
#define wgpuRenderBundleEncoderDrawIndexed \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderDrawIndexed)
#define wgpuRenderBundleEncoderFinish \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderFinish)
#define wgpuRenderBundleEncoderRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderRelease)
#define wgpuRenderBundleEncoderSetBindGroup \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderSetBindGroup)
#define wgpuRenderBundleEncoderSetIndexBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderSetIndexBuffer)
#define wgpuRenderBundleEncoderSetPipeline \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderSetPipeline)
#define wgpuRenderBundleEncoderSetVertexBuffer \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleEncoderSetVertexBuffer)
#define wgpuRenderBundleAddRef \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleAddRef)
#define wgpuRenderBundleRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderBundleRelease)
#define wgpuRenderPipelineGetBindGroupLayout \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPipelineGetBindGroupLayout)
#define wgpuRenderPipelineAddRef \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPipelineAddRef)
#define wgpuRenderPipelineRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuRenderPipelineRelease)
#define wgpuSamplerRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuSamplerRelease)
#define wgpuShaderModuleRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuShaderModuleRelease)
#define wgpuShaderModuleAddRef \
    (::progpu::native::webgpu::active_dispatch().wgpuShaderModuleAddRef)
#define wgpuComputePipelineAddRef \
    (::progpu::native::webgpu::active_dispatch().wgpuComputePipelineAddRef)
#define wgpuTextureCreateView \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureCreateView)
#define wgpuTextureDestroy \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureDestroy)
#define wgpuTextureGetDepthOrArrayLayers \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureGetDepthOrArrayLayers)
#define wgpuTextureGetDimension \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureGetDimension)
#define wgpuTextureGetFormat \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureGetFormat)
#define wgpuTextureGetHeight \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureGetHeight)
#define wgpuTextureGetMipLevelCount \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureGetMipLevelCount)
#define wgpuTextureGetSampleCount \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureGetSampleCount)
#define wgpuTextureGetWidth \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureGetWidth)
#define wgpuTextureRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureRelease)
#define wgpuTextureViewRelease \
    (::progpu::native::webgpu::active_dispatch().wgpuTextureViewRelease)
#else
// The pinned header has the older names of the calls that take a reference.
#define wgpuBindGroupAddRef wgpuBindGroupReference
#define wgpuBufferAddRef wgpuBufferReference
#define wgpuRenderBundleAddRef wgpuRenderBundleReference
#define wgpuRenderPipelineAddRef wgpuRenderPipelineReference
#define wgpuComputePipelineAddRef wgpuComputePipelineReference
#define wgpuShaderModuleAddRef wgpuShaderModuleReference
#endif

// The calls that create, upload, encode and submit count themselves into the
// frame counters of the engine whose dispatch scope is open on this thread
// (progpu_native_frame_counters.hpp). Each wrapper calls the call as it was
// named above: the export of wgpu-native, or the Dawn table entry. Outside a
// scope of an engine nothing is counted.
namespace progpu::native::webgpu::counted {

inline WGPUShaderModule materialize_raw_wgsl_module(
    void* device,
    const char* label,
    std::size_t label_size,
    const char* wgsl,
    std::size_t wgsl_size) noexcept {
    if (device == nullptr || wgsl == nullptr || wgsl_size == 0U) {
        return nullptr;
    }
    wgsl_source source(reinterpret_cast<const std::uint8_t*>(wgsl), wgsl_size);
    WGPUShaderModuleDescriptor desc{};
    desc.nextInChain = source.chain();
    desc.label = make_string_view(label, label_size);
    return wgpuDeviceCreateShaderModule(static_cast<WGPUDevice>(device), &desc);
}

template<class Device, class Descriptor>
inline auto device_create_bind_group_layout(Device device, Descriptor descriptor) noexcept {
    auto layout = wgpuDeviceCreateBindGroupLayout(device, descriptor);
    if (layout != nullptr && descriptor != nullptr && stage_hook::has_factory(device)) {
        constexpr std::size_t stack_limit = 32U;
        progpu_native_bind_group_entry_desc stack_entries[stack_limit]{};
        bool valid = descriptor->entryCount <= stack_limit;
        std::size_t count = valid ? descriptor->entryCount : 0U;
        for (std::size_t i = 0U; i < count; ++i) {
            const auto kind = classify_bind_group_entry(descriptor->entries[i]);
            if (kind == PROGPU_NATIVE_BINDING_INVALID) {
                valid = false;
                break;
            }
            stack_entries[i].group_index = 0U;
            stack_entries[i].binding = descriptor->entries[i].binding;
            stack_entries[i].kind = kind;
            stack_entries[i].count = 0U;
        }
        stage_hook::register_bind_group_layout(device, layout, stack_entries, count, valid);
    }
    return layout;
}

template<class Layout>
inline void bind_group_layout_release(Layout layout) noexcept {
    if (layout != nullptr) {
        stage_hook::unregister_bind_group_layout(layout);
    }
    wgpuBindGroupLayoutRelease(layout);
}

template<class Device, class Descriptor>
inline auto device_create_pipeline_layout(Device device, Descriptor descriptor) noexcept {
    auto layout = wgpuDeviceCreatePipelineLayout(device, descriptor);
    if (layout != nullptr && descriptor != nullptr && stage_hook::has_factory(device)) {
        constexpr std::size_t max_groups = 16U;
        void* groups[max_groups]{};
        const std::size_t group_count = descriptor->bindGroupLayoutCount;
        if (group_count <= max_groups) {
            for (std::size_t i = 0U; i < group_count; ++i) {
                groups[i] = descriptor->bindGroupLayouts[i];
            }
            stage_hook::register_pipeline_layout(device, layout, groups, group_count);
        }
    }
    return layout;
}

template<class Layout>
inline void pipeline_layout_release(Layout layout) noexcept {
    if (layout != nullptr) {
        stage_hook::unregister_pipeline_layout(layout);
    }
    wgpuPipelineLayoutRelease(layout);
}

template<class Module>
inline void shader_module_add_ref(Module module) noexcept {
    if (module == nullptr) {
        return;
    }
    if (stage_hook::retain_lazy_shader_module(module)) {
        return;
    }
    wgpuShaderModuleAddRef(module);
}

template<class Module>
inline void shader_module_release(Module module) noexcept {
    if (module == nullptr) {
        return;
    }
    void* materialized = nullptr;
    if (stage_hook::release_lazy_shader_module(module, &materialized)) {
        if (materialized != nullptr) {
            wgpuShaderModuleRelease(static_cast<WGPUShaderModule>(materialized));
        }
        return;
    }
    wgpuShaderModuleRelease(module);
}

template<class Device, class Descriptor>
inline auto device_create_render_pipeline(Device device, Descriptor descriptor) noexcept {
    auto* counters = active_frame_counters;
    auto* trace = pipeline_trace::active();
    const bool timed = counters != nullptr || trace != nullptr;
    const auto start = timed ? std::chrono::steady_clock::now() : std::chrono::steady_clock::time_point{};
    WGPURenderPipelineDescriptor local_descriptor{};
    WGPUFragmentState local_fragment{};
    const WGPURenderPipelineDescriptor* effective_descriptor = descriptor;
    WGPUShaderModule owned_vs = nullptr;
    WGPUShaderModule owned_fs = nullptr;
    if (descriptor != nullptr && stage_hook::any_factory_registered()) {
        bool vs_owns = false;
        bool fs_owns = false;
        const std::string_view vs_entry = label_text(descriptor->vertex.entryPoint);
        const std::string_view fs_entry = descriptor->fragment != nullptr
            ? label_text(descriptor->fragment->entryPoint)
            : std::string_view{};
        auto* resolved_vs = static_cast<WGPUShaderModule>(stage_hook::resolve_stage_module(
            device,
            descriptor->layout,
            descriptor->vertex.module,
            PROGPU_NATIVE_SHADER_STAGE_VERTEX,
            vs_entry,
            fs_entry,
            1U,
            active_pipeline_store,
            vs_owns,
            &materialize_raw_wgsl_module));
        WGPUShaderModule resolved_fs = descriptor->fragment != nullptr ? descriptor->fragment->module : nullptr;
        if (descriptor->fragment != nullptr) {
            resolved_fs = static_cast<WGPUShaderModule>(stage_hook::resolve_stage_module(
                device,
                descriptor->layout,
                descriptor->fragment->module,
                PROGPU_NATIVE_SHADER_STAGE_FRAGMENT,
                fs_entry,
                {},
                1U,
                active_pipeline_store,
                fs_owns,
                &materialize_raw_wgsl_module));
        }
        if (vs_owns) {
            owned_vs = resolved_vs;
        }
        if (fs_owns) {
            owned_fs = resolved_fs;
        }
        if (resolved_vs != descriptor->vertex.module ||
            (descriptor->fragment != nullptr && resolved_fs != descriptor->fragment->module)) {
            local_descriptor = *descriptor;
            local_descriptor.vertex.module = resolved_vs;
            if (descriptor->fragment != nullptr) {
                local_fragment = *descriptor->fragment;
                local_fragment.module = resolved_fs;
                local_descriptor.fragment = &local_fragment;
            }
            effective_descriptor = &local_descriptor;
        }
    }
    WGPURenderPipeline pipeline = nullptr;
#if defined(PROGPU_NATIVE_DAWN_ABI) && !defined(PROGPU_NATIVE_BROWSER)
    if (dawn_prewarm_thread && active_dispatch().wgpuDeviceCreateRenderPipelineAsync != nullptr) {
        struct async_state final {
            std::mutex mutex;
            std::condition_variable ready;
            bool done = false;
            WGPURenderPipeline result = nullptr;
        } state;
        WGPUCreateRenderPipelineAsyncCallbackInfo callback =
            WGPU_CREATE_RENDER_PIPELINE_ASYNC_CALLBACK_INFO_INIT;
        callback.mode = WGPUCallbackMode_AllowSpontaneous;
        callback.userdata1 = &state;
        callback.callback = [](
            WGPUCreatePipelineAsyncStatus status,
            WGPURenderPipeline created,
            WGPUStringView,
            void* userdata1,
            void*) {
            auto* pending = static_cast<async_state*>(userdata1);
            {
                std::lock_guard lock(pending->mutex);
                pending->result = status == WGPUCreatePipelineAsyncStatus_Success ? created : nullptr;
                pending->done = true;
            }
            pending->ready.notify_one();
        };
        active_dispatch().wgpuDeviceCreateRenderPipelineAsync(device, effective_descriptor, callback);
        std::unique_lock lock(state.mutex);
        state.ready.wait(lock, [&state] { return state.done; });
        pipeline = state.result;
    } else
#endif
    {
        pipeline = wgpuDeviceCreateRenderPipeline(device, effective_descriptor);
    }
    if (owned_vs != nullptr) {
        wgpuShaderModuleRelease(owned_vs);
    }
    if (owned_fs != nullptr) {
        wgpuShaderModuleRelease(owned_fs);
    }
    const std::uint64_t nanoseconds = timed ? elapsed_nanoseconds(start) : 0U;
    if (counters != nullptr) {
        ++counters->current.render_pipelines_created;
        ++counters->render_pipelines_total;
        counters->current.pipeline_create_nanoseconds += nanoseconds;
    }
    if (trace != nullptr && descriptor != nullptr) {
        pipeline_trace::pipeline("render", label_text(descriptor->label), descriptor->vertex.module,
            descriptor->fragment != nullptr ? descriptor->fragment->module : nullptr, nanoseconds);
    }
    return pipeline;
}

template<class Device, class Descriptor>
inline auto device_create_compute_pipeline(Device device, Descriptor descriptor) noexcept {
    auto* counters = active_frame_counters;
    auto* trace = pipeline_trace::active();
    const bool timed = counters != nullptr || trace != nullptr;
    const auto start = timed ? std::chrono::steady_clock::now() : std::chrono::steady_clock::time_point{};
    WGPUComputePipelineDescriptor local_descriptor{};
    const WGPUComputePipelineDescriptor* effective_descriptor = descriptor;
    WGPUShaderModule owned_cs = nullptr;
    if (descriptor != nullptr && stage_hook::any_factory_registered()) {
        bool cs_owns = false;
        const std::string_view cs_entry = label_text(descriptor->compute.entryPoint);
        auto* resolved_cs = static_cast<WGPUShaderModule>(stage_hook::resolve_stage_module(
            device,
            descriptor->layout,
            descriptor->compute.module,
            PROGPU_NATIVE_SHADER_STAGE_COMPUTE,
            cs_entry,
            {},
            0U,
            active_pipeline_store,
            cs_owns,
            &materialize_raw_wgsl_module));
        if (cs_owns) {
            owned_cs = resolved_cs;
        }
        if (resolved_cs != descriptor->compute.module) {
            local_descriptor = *descriptor;
            local_descriptor.compute.module = resolved_cs;
            effective_descriptor = &local_descriptor;
        }
    }
    WGPUComputePipeline pipeline = nullptr;
#if defined(PROGPU_NATIVE_DAWN_ABI) && !defined(PROGPU_NATIVE_BROWSER)
    if (dawn_prewarm_thread && active_dispatch().wgpuDeviceCreateComputePipelineAsync != nullptr) {
        struct async_state final {
            std::mutex mutex;
            std::condition_variable ready;
            bool done = false;
            WGPUComputePipeline result = nullptr;
        } state;
        WGPUCreateComputePipelineAsyncCallbackInfo callback =
            WGPU_CREATE_COMPUTE_PIPELINE_ASYNC_CALLBACK_INFO_INIT;
        callback.mode = WGPUCallbackMode_AllowSpontaneous;
        callback.userdata1 = &state;
        callback.callback = [](
            WGPUCreatePipelineAsyncStatus status,
            WGPUComputePipeline created,
            WGPUStringView,
            void* userdata1,
            void*) {
            auto* pending = static_cast<async_state*>(userdata1);
            {
                std::lock_guard lock(pending->mutex);
                pending->result = status == WGPUCreatePipelineAsyncStatus_Success ? created : nullptr;
                pending->done = true;
            }
            pending->ready.notify_one();
        };
        active_dispatch().wgpuDeviceCreateComputePipelineAsync(device, effective_descriptor, callback);
        std::unique_lock lock(state.mutex);
        state.ready.wait(lock, [&state] { return state.done; });
        pipeline = state.result;
    } else
#endif
    {
        pipeline = wgpuDeviceCreateComputePipeline(device, effective_descriptor);
    }
    if (owned_cs != nullptr) {
        wgpuShaderModuleRelease(owned_cs);
    }
    const std::uint64_t nanoseconds = timed ? elapsed_nanoseconds(start) : 0U;
    if (counters != nullptr) {
        ++counters->current.compute_pipelines_created;
        ++counters->compute_pipelines_total;
        counters->current.pipeline_create_nanoseconds += nanoseconds;
    }
    if (trace != nullptr && descriptor != nullptr) {
        pipeline_trace::pipeline("compute", label_text(descriptor->label), descriptor->compute.module,
            nullptr, nanoseconds);
    }
    return pipeline;
}

template<class Device, class Descriptor>
inline auto device_create_shader_module(Device device, Descriptor descriptor) noexcept {
    auto* counters = active_frame_counters;
    auto* trace = pipeline_trace::active();
    const bool timed = counters != nullptr || trace != nullptr;
    const auto start = timed ? std::chrono::steady_clock::now() : std::chrono::steady_clock::time_point{};
    // Modules of the engine's own sources are shared by the engines of the
    // device; the label of a host program says "program".
    auto* store = active_pipeline_store;
    const std::string_view label = descriptor != nullptr ? label_text(descriptor->label) : std::string_view{};
    const std::string_view wgsl = wgsl_code(descriptor);
    const bool shared = store != nullptr && !wgsl.empty() && label.find("program") == std::string_view::npos;
    std::uint64_t source = 0U;
    if (shared) {
        source = 0xCBF29CE484222325ULL;
        for (const char character : wgsl) {
            source = (source ^ static_cast<unsigned char>(character)) * 0x100000001B3ULL;
        }
        if (auto found = find_shared_shader_module(*store, source, label); found != nullptr) {
            return found;
        }
    }
    WGPUShaderModule module = nullptr;
    if (!wgsl.empty() && stage_hook::has_factory(device)) {
        module = static_cast<WGPUShaderModule>(
            stage_hook::create_lazy_shader_module(device, label, wgsl));
    }
    if (module == nullptr) {
        module = wgpuDeviceCreateShaderModule(device, descriptor);
    }
    if (shared && module != nullptr) {
        keep_shared_shader_module(*store, source, label, module);
    }
    const std::uint64_t nanoseconds = timed ? elapsed_nanoseconds(start) : 0U;
    if (counters != nullptr) {
        ++counters->current.shader_modules_created;
        ++counters->shader_modules_total;
        counters->current.shader_module_create_nanoseconds += nanoseconds;
    }
    if (trace != nullptr && descriptor != nullptr) {
        pipeline_trace::shader_module(module, label_text(descriptor->label), wgsl_code(descriptor), nanoseconds);
    }
    return module;
}

template<class Queue, class Buffer>
inline void queue_write_buffer(
    Queue queue, Buffer buffer, std::uint64_t offset, const void* data, std::size_t size) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        counters->current.buffer_upload_bytes += size;
        ++counters->current.buffer_write_count;
    }
    wgpuQueueWriteBuffer(queue, buffer, offset, data, size);
}

template<class Queue, class Destination, class Layout, class Extent>
inline void queue_write_texture(
    Queue queue, Destination destination, const void* data, std::size_t size,
    Layout layout, Extent extent) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        counters->current.texture_upload_bytes += size;
        ++counters->current.texture_write_count;
    }
    wgpuQueueWriteTexture(queue, destination, data, size, layout, extent);
}

struct frame_capture_pass_sink final {
    void* user_data = nullptr;
    WGPUQuerySet query_set = nullptr;
    WGPUBuffer resolve_buffer = nullptr;
    WGPUBuffer readback_buffer = nullptr;
    std::uint32_t max_timestamp_slots = 0U;
    bool (*on_begin_pass)(
        void* user_data,
        void* encoder,
        bool is_compute,
        bool allow_timestamp,
        std::string_view label,
        std::uint32_t& begin_slot,
        std::uint32_t& end_slot) noexcept = nullptr;
    void (*on_end_pass)(void* user_data) noexcept = nullptr;
    void (*on_draw)(void* user_data, std::uint32_t primitives) noexcept = nullptr;
    void (*on_dispatch)(void* user_data, std::uint32_t workgroups) noexcept = nullptr;
    void (*on_finish_encoder)(
        void* user_data,
        void* encoder,
        std::uint32_t& out_first_slot,
        std::uint32_t& out_slot_count) noexcept = nullptr;
};

inline thread_local frame_capture_pass_sink* active_frame_capture_sink = nullptr;

inline std::uint32_t saturating_mul_u32(std::uint32_t a, std::uint32_t b) noexcept {
    const std::uint64_t p = static_cast<std::uint64_t>(a) * static_cast<std::uint64_t>(b);
    return p > 0xffffffffULL ? 0xffffffffU : static_cast<std::uint32_t>(p);
}

inline bool has_timestamp_query_support(WGPUDevice device) noexcept {
    if (device == nullptr) {
        return false;
    }
#if defined(PROGPU_NATIVE_DAWN_ABI)
    if (current_dispatch == nullptr ||
        current_dispatch->wgpuDeviceHasFeature == nullptr ||
        current_dispatch->wgpuDeviceCreateQuerySet == nullptr ||
        current_dispatch->wgpuCommandEncoderResolveQuerySet == nullptr ||
        current_dispatch->wgpuQuerySetDestroy == nullptr ||
        current_dispatch->wgpuQuerySetRelease == nullptr) {
        return false;
    }
    return current_dispatch->wgpuDeviceHasFeature(device, WGPUFeatureName_TimestampQuery) != 0U;
#else
    return wgpuDeviceHasFeature(device, WGPUFeatureName_TimestampQuery) != 0U;
#endif
}

inline WGPUQuerySet device_create_query_set_opt(
    WGPUDevice device,
    const WGPUQuerySetDescriptor* descriptor) noexcept {
#if defined(PROGPU_NATIVE_DAWN_ABI)
    if (current_dispatch != nullptr && current_dispatch->wgpuDeviceCreateQuerySet != nullptr) {
        return current_dispatch->wgpuDeviceCreateQuerySet(device, descriptor);
    }
    return nullptr;
#else
    return wgpuDeviceCreateQuerySet(device, descriptor);
#endif
}

inline void command_encoder_resolve_query_set_opt(
    WGPUCommandEncoder encoder,
    WGPUQuerySet query_set,
    std::uint32_t first_query,
    std::uint32_t query_count,
    WGPUBuffer destination,
    std::uint64_t destination_offset) noexcept {
#if defined(PROGPU_NATIVE_DAWN_ABI)
    if (current_dispatch != nullptr &&
        current_dispatch->wgpuCommandEncoderResolveQuerySet != nullptr) {
        current_dispatch->wgpuCommandEncoderResolveQuerySet(
            encoder, query_set, first_query, query_count, destination, destination_offset);
    }
#else
    wgpuCommandEncoderResolveQuerySet(
        encoder, query_set, first_query, query_count, destination, destination_offset);
#endif
}

inline void query_set_destroy_opt(WGPUQuerySet query_set) noexcept {
    if (query_set == nullptr) {
        return;
    }
#if defined(PROGPU_NATIVE_DAWN_ABI)
    if (current_dispatch != nullptr && current_dispatch->wgpuQuerySetDestroy != nullptr) {
        current_dispatch->wgpuQuerySetDestroy(query_set);
    }
#else
    wgpuQuerySetDestroy(query_set);
#endif
}

inline void query_set_release_opt(WGPUQuerySet query_set) noexcept {
    if (query_set == nullptr) {
        return;
    }
#if defined(PROGPU_NATIVE_DAWN_ABI)
    if (current_dispatch != nullptr && current_dispatch->wgpuQuerySetRelease != nullptr) {
        current_dispatch->wgpuQuerySetRelease(query_set);
    }
#else
    wgpuQuerySetRelease(query_set);
#endif
}

#if !defined(PROGPU_NATIVE_NOINLINE)
#if defined(_MSC_VER)
#define PROGPU_NATIVE_NOINLINE __declspec(noinline)
#elif defined(__GNUC__) || defined(__clang__)
#define PROGPU_NATIVE_NOINLINE __attribute__((noinline))
#else
#define PROGPU_NATIVE_NOINLINE
#endif
#endif

template<class Device, class Descriptor>
inline auto device_create_command_encoder(Device device, Descriptor descriptor) noexcept {
    note_command_encoder();
    return wgpuDeviceCreateCommandEncoder(device, descriptor);
}

template<class Encoder, class Descriptor>
PROGPU_NATIVE_NOINLINE inline auto command_encoder_begin_render_pass_captured(
    Encoder encoder, Descriptor descriptor, frame_capture_pass_sink* sink) noexcept {
    const bool allow_ts =
        sink->query_set != nullptr && descriptor->timestampWrites == nullptr;
    std::uint32_t begin_slot = 0xffffffffU;
    std::uint32_t end_slot = 0xffffffffU;
    const bool want_ts = sink->on_begin_pass(
        sink->user_data,
        static_cast<void*>(encoder),
        false,
        allow_ts,
        label_text(descriptor->label),
        begin_slot,
        end_slot);
    if (want_ts && allow_ts) {
        auto patched = *descriptor;
        using TsWrites = std::remove_const_t<
            std::remove_pointer_t<decltype(patched.timestampWrites)>>;
        TsWrites ts_writes{};
        ts_writes.querySet = sink->query_set;
        ts_writes.beginningOfPassWriteIndex = begin_slot;
        ts_writes.endOfPassWriteIndex = end_slot;
        patched.timestampWrites = &ts_writes;
        return wgpuCommandEncoderBeginRenderPass(encoder, &patched);
    }
    return wgpuCommandEncoderBeginRenderPass(encoder, descriptor);
}

template<class Encoder, class Descriptor>
inline auto command_encoder_begin_render_pass(Encoder encoder, Descriptor descriptor) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        ++counters->current.render_pass_count;
    }
    if constexpr (!std::is_same_v<std::decay_t<Descriptor>, std::nullptr_t>) {
        if (auto* sink = active_frame_capture_sink;
            sink != nullptr && sink->on_begin_pass != nullptr && descriptor != nullptr) {
            return command_encoder_begin_render_pass_captured(encoder, descriptor, sink);
        }
    }
    return wgpuCommandEncoderBeginRenderPass(encoder, descriptor);
}

template<class Encoder, class Descriptor>
PROGPU_NATIVE_NOINLINE inline auto command_encoder_begin_compute_pass_captured(
    Encoder encoder, Descriptor descriptor, frame_capture_pass_sink* sink) noexcept {
    if constexpr (std::is_same_v<std::decay_t<Descriptor>, std::nullptr_t>) {
        const bool allow_ts = sink->query_set != nullptr;
        std::uint32_t begin_slot = 0xffffffffU;
        std::uint32_t end_slot = 0xffffffffU;
        const bool want_ts = sink->on_begin_pass(
            sink->user_data,
            static_cast<void*>(encoder),
            true,
            allow_ts,
            std::string_view{},
            begin_slot,
            end_slot);
        if (want_ts && allow_ts) {
            WGPUComputePassDescriptor patched{};
            using TsWrites = std::remove_const_t<
                std::remove_pointer_t<decltype(patched.timestampWrites)>>;
            TsWrites ts_writes{};
            ts_writes.querySet = sink->query_set;
            ts_writes.beginningOfPassWriteIndex = begin_slot;
            ts_writes.endOfPassWriteIndex = end_slot;
            patched.timestampWrites = &ts_writes;
            return wgpuCommandEncoderBeginComputePass(encoder, &patched);
        }
    } else {
        const bool has_desc = descriptor != nullptr;
        const bool allow_ts = sink->query_set != nullptr &&
            (!has_desc || descriptor->timestampWrites == nullptr);
        std::uint32_t begin_slot = 0xffffffffU;
        std::uint32_t end_slot = 0xffffffffU;
        const bool want_ts = sink->on_begin_pass(
            sink->user_data,
            static_cast<void*>(encoder),
            true,
            allow_ts,
            has_desc ? label_text(descriptor->label) : std::string_view{},
            begin_slot,
            end_slot);
        if (want_ts && allow_ts) {
            WGPUComputePassDescriptor patched{};
            if (has_desc) {
                patched = *descriptor;
            }
            using TsWrites = std::remove_const_t<
                std::remove_pointer_t<decltype(patched.timestampWrites)>>;
            TsWrites ts_writes{};
            ts_writes.querySet = sink->query_set;
            ts_writes.beginningOfPassWriteIndex = begin_slot;
            ts_writes.endOfPassWriteIndex = end_slot;
            patched.timestampWrites = &ts_writes;
            return wgpuCommandEncoderBeginComputePass(encoder, &patched);
        }
    }
    return wgpuCommandEncoderBeginComputePass(encoder, descriptor);
}

template<class Encoder, class Descriptor>
inline auto command_encoder_begin_compute_pass(Encoder encoder, Descriptor descriptor) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        ++counters->current.compute_pass_count;
    }
    if (auto* sink = active_frame_capture_sink;
        sink != nullptr && sink->on_begin_pass != nullptr) {
        return command_encoder_begin_compute_pass_captured(encoder, descriptor, sink);
    }
    return wgpuCommandEncoderBeginComputePass(encoder, descriptor);
}

template<class Pass>
inline void render_pass_end(Pass pass) noexcept {
    wgpuRenderPassEncoderEnd(pass);
    if (auto* sink = active_frame_capture_sink;
        sink != nullptr && sink->on_end_pass != nullptr) {
        sink->on_end_pass(sink->user_data);
    }
}

template<class Pass>
inline void compute_pass_end(Pass pass) noexcept {
    wgpuComputePassEncoderEnd(pass);
    if (auto* sink = active_frame_capture_sink;
        sink != nullptr && sink->on_end_pass != nullptr) {
        sink->on_end_pass(sink->user_data);
    }
}

template<class Encoder>
PROGPU_NATIVE_NOINLINE inline void command_encoder_finish_resolve_captured(
    Encoder encoder, frame_capture_pass_sink* sink) noexcept {
    std::uint32_t first_slot = 0U;
    std::uint32_t slot_count = 0U;
    sink->on_finish_encoder(
        sink->user_data, static_cast<void*>(encoder), first_slot, slot_count);
    if (slot_count > 0U &&
        first_slot <= sink->max_timestamp_slots &&
        slot_count <= sink->max_timestamp_slots - first_slot) {
        const std::uint64_t byte_offset = static_cast<std::uint64_t>(first_slot) * 8ULL;
        const std::uint64_t byte_size = static_cast<std::uint64_t>(slot_count) * 8ULL;
        command_encoder_resolve_query_set_opt(
            encoder,
            sink->query_set,
            first_slot,
            slot_count,
            sink->resolve_buffer,
            byte_offset);
        wgpuCommandEncoderCopyBufferToBuffer(
            encoder,
            sink->resolve_buffer,
            byte_offset,
            sink->readback_buffer,
            byte_offset,
            byte_size);
    }
}

template<class Encoder, class Descriptor>
inline auto command_encoder_finish(Encoder encoder, Descriptor descriptor) noexcept {
    if (auto* sink = active_frame_capture_sink;
        sink != nullptr &&
        sink->on_finish_encoder != nullptr &&
        sink->query_set != nullptr &&
        sink->resolve_buffer != nullptr &&
        sink->readback_buffer != nullptr) {
        command_encoder_finish_resolve_captured(encoder, sink);
    }
    return wgpuCommandEncoderFinish(encoder, descriptor);
}

inline void note_draw(std::uint32_t primitives = 1U) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        ++counters->current.draw_call_count;
    }
    if (auto* sink = active_frame_capture_sink; sink != nullptr && sink->on_draw != nullptr) {
        sink->on_draw(sink->user_data, primitives);
    }
}

inline void note_bundle_draw() noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        ++counters->current.draw_call_count;
    }
}

inline void note_dispatch(std::uint32_t workgroups = 1U) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        ++counters->current.dispatch_count;
    }
    if (auto* sink = active_frame_capture_sink; sink != nullptr && sink->on_dispatch != nullptr) {
        sink->on_dispatch(sink->user_data, workgroups);
    }
}

template<class Pass>
inline void render_pass_draw(
    Pass pass, std::uint32_t vertices, std::uint32_t instances,
    std::uint32_t first_vertex, std::uint32_t first_instance) noexcept {
    note_draw(saturating_mul_u32(vertices, instances));
    wgpuRenderPassEncoderDraw(pass, vertices, instances, first_vertex, first_instance);
}

template<class Pass>
inline void render_pass_draw_indexed(
    Pass pass, std::uint32_t indices, std::uint32_t instances, std::uint32_t first_index,
    std::int32_t base_vertex, std::uint32_t first_instance) noexcept {
    note_draw(saturating_mul_u32(indices, instances));
    wgpuRenderPassEncoderDrawIndexed(pass, indices, instances, first_index, base_vertex, first_instance);
}

template<class Encoder>
inline void render_bundle_draw(
    Encoder encoder, std::uint32_t vertices, std::uint32_t instances,
    std::uint32_t first_vertex, std::uint32_t first_instance) noexcept {
    note_bundle_draw();
    wgpuRenderBundleEncoderDraw(encoder, vertices, instances, first_vertex, first_instance);
}

template<class Encoder>
inline void render_bundle_draw_indexed(
    Encoder encoder, std::uint32_t indices, std::uint32_t instances, std::uint32_t first_index,
    std::int32_t base_vertex, std::uint32_t first_instance) noexcept {
    note_bundle_draw();
    wgpuRenderBundleEncoderDrawIndexed(encoder, indices, instances, first_index, base_vertex, first_instance);
}

template<class Pass, class Bundles>
inline void render_pass_execute_bundles(Pass pass, std::size_t count, Bundles bundles) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        counters->current.render_bundles_replayed += count;
    }
    if (count > 0U) {
        if (auto* sink = active_frame_capture_sink; sink != nullptr && sink->on_draw != nullptr) {
            const std::uint32_t bundle_draws =
                count > 0xffffffffULL ? 0xffffffffU : static_cast<std::uint32_t>(count);
            sink->on_draw(sink->user_data, bundle_draws);
        }
    }
    wgpuRenderPassEncoderExecuteBundles(pass, count, bundles);
}

template<class Encoder, class Descriptor>
inline auto render_bundle_encoder_finish(Encoder encoder, Descriptor descriptor) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        ++counters->current.render_bundles_encoded;
    }
    return wgpuRenderBundleEncoderFinish(encoder, descriptor);
}

template<class Pass>
inline void compute_pass_dispatch(
    Pass pass, std::uint32_t x, std::uint32_t y, std::uint32_t z) noexcept {
    note_dispatch(saturating_mul_u32(saturating_mul_u32(x, y), z));
    wgpuComputePassEncoderDispatchWorkgroups(pass, x, y, z);
}

template<class Pass, class Buffer>
inline void compute_pass_dispatch_indirect(Pass pass, Buffer buffer, std::uint64_t offset) noexcept {
    note_dispatch(1U);
    wgpuComputePassEncoderDispatchWorkgroupsIndirect(pass, buffer, offset);
}

} // namespace progpu::native::webgpu::counted

#undef wgpuDeviceCreateBindGroupLayout
#define wgpuDeviceCreateBindGroupLayout ::progpu::native::webgpu::counted::device_create_bind_group_layout
#undef wgpuBindGroupLayoutRelease
#define wgpuBindGroupLayoutRelease ::progpu::native::webgpu::counted::bind_group_layout_release
#undef wgpuDeviceCreatePipelineLayout
#define wgpuDeviceCreatePipelineLayout ::progpu::native::webgpu::counted::device_create_pipeline_layout
#undef wgpuPipelineLayoutRelease
#define wgpuPipelineLayoutRelease ::progpu::native::webgpu::counted::pipeline_layout_release
#undef wgpuShaderModuleAddRef
#define wgpuShaderModuleAddRef ::progpu::native::webgpu::counted::shader_module_add_ref
#undef wgpuShaderModuleRelease
#define wgpuShaderModuleRelease ::progpu::native::webgpu::counted::shader_module_release
#undef wgpuDeviceCreateRenderPipeline
#define wgpuDeviceCreateRenderPipeline ::progpu::native::webgpu::counted::device_create_render_pipeline
#undef wgpuDeviceCreateComputePipeline
#define wgpuDeviceCreateComputePipeline ::progpu::native::webgpu::counted::device_create_compute_pipeline
#undef wgpuDeviceCreateShaderModule
#define wgpuDeviceCreateShaderModule ::progpu::native::webgpu::counted::device_create_shader_module
#undef wgpuQueueWriteBuffer
#define wgpuQueueWriteBuffer ::progpu::native::webgpu::counted::queue_write_buffer
#undef wgpuQueueWriteTexture
#define wgpuQueueWriteTexture ::progpu::native::webgpu::counted::queue_write_texture
#undef wgpuDeviceCreateCommandEncoder
#define wgpuDeviceCreateCommandEncoder ::progpu::native::webgpu::counted::device_create_command_encoder
#undef wgpuCommandEncoderBeginRenderPass
#define wgpuCommandEncoderBeginRenderPass ::progpu::native::webgpu::counted::command_encoder_begin_render_pass
#undef wgpuCommandEncoderBeginComputePass
#define wgpuCommandEncoderBeginComputePass ::progpu::native::webgpu::counted::command_encoder_begin_compute_pass
#undef wgpuRenderPassEncoderEnd
#define wgpuRenderPassEncoderEnd ::progpu::native::webgpu::counted::render_pass_end
#undef wgpuComputePassEncoderEnd
#define wgpuComputePassEncoderEnd ::progpu::native::webgpu::counted::compute_pass_end
#undef wgpuCommandEncoderFinish
#define wgpuCommandEncoderFinish ::progpu::native::webgpu::counted::command_encoder_finish
#undef wgpuRenderPassEncoderDraw
#define wgpuRenderPassEncoderDraw ::progpu::native::webgpu::counted::render_pass_draw
#undef wgpuRenderPassEncoderDrawIndexed
#define wgpuRenderPassEncoderDrawIndexed ::progpu::native::webgpu::counted::render_pass_draw_indexed
#undef wgpuRenderBundleEncoderDraw
#define wgpuRenderBundleEncoderDraw ::progpu::native::webgpu::counted::render_bundle_draw
#undef wgpuRenderBundleEncoderDrawIndexed
#define wgpuRenderBundleEncoderDrawIndexed ::progpu::native::webgpu::counted::render_bundle_draw_indexed
#undef wgpuRenderPassEncoderExecuteBundles
#define wgpuRenderPassEncoderExecuteBundles ::progpu::native::webgpu::counted::render_pass_execute_bundles
#undef wgpuRenderBundleEncoderFinish
#define wgpuRenderBundleEncoderFinish ::progpu::native::webgpu::counted::render_bundle_encoder_finish
#undef wgpuComputePassEncoderDispatchWorkgroups
#define wgpuComputePassEncoderDispatchWorkgroups ::progpu::native::webgpu::counted::compute_pass_dispatch
#undef wgpuComputePassEncoderDispatchWorkgroupsIndirect
#define wgpuComputePassEncoderDispatchWorkgroupsIndirect ::progpu::native::webgpu::counted::compute_pass_dispatch_indirect
