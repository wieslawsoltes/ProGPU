#include "progpu_native_browser_bridge.h"
#include "progpu_native_pipeline_cache.hpp"

#include <atomic>
#include <cstdint>
#include <cstring>
#include <memory>
#include <mutex>
#include <string_view>
#include <thread>
#include <vector>

namespace progpu::native {

WGPUShaderModule find_shared_shader_module(
    device_pipeline_store& store,
    std::uint64_t source,
    std::string_view) noexcept {
    return store.find_module(source);
}

void keep_shared_shader_module(
    device_pipeline_store& store,
    std::uint64_t source,
    std::string_view,
    WGPUShaderModule module) noexcept {
    store.keep_module(source, module);
}

// Browser builds never spawn secondary prewarm worker threads; match
// progpu_native_pipeline_record.cpp's PROGPU_NATIVE_BROWSER implementation so
// this test links without embedding the full WGSL shader table.
bool large_stack_thread::start(
    void (*entry)(void*) noexcept,
    void* context,
    std::size_t stack_bytes) noexcept {
    (void)entry;
    (void)context;
    (void)stack_bytes;
    return false;
}

void large_stack_thread::join() noexcept {}

} // namespace progpu::native

namespace {

constexpr uint16_t kOpcodeReleaseResource = 20U;
constexpr size_t kPacketHeaderSize = 16U;
constexpr size_t kCommandHeaderSize = 8U;

struct RecordedRelease final {
    uint32_t handle = 0U;
};

thread_local std::vector<RecordedRelease>* g_thread_releases = nullptr;

uint16_t read_u16(const uint8_t* ptr) noexcept {
    uint16_t v = 0U;
    std::memcpy(&v, ptr, sizeof(v));
    return v;
}

uint32_t read_u32(const uint8_t* ptr) noexcept {
    uint32_t v = 0U;
    std::memcpy(&v, ptr, sizeof(v));
    return v;
}

size_t align8(size_t n) noexcept {
    return (n + 7U) & ~size_t{7U};
}

int record_releases_sink(uint32_t /*target_id*/, const uint8_t* data, size_t length) {
    if (g_thread_releases == nullptr || data == nullptr || length < kPacketHeaderSize) {
        return 1;
    }
    const uint32_t command_count = read_u32(data + 12U);
    size_t offset = kPacketHeaderSize;
    for (uint32_t i = 0U; i < command_count && offset + kCommandHeaderSize <= length; ++i) {
        const uint16_t opcode = read_u16(data + offset);
        const uint32_t cmd_len = read_u32(data + offset + 4U);
        if (cmd_len < kCommandHeaderSize || offset + cmd_len > length) {
            break;
        }
        if (opcode == kOpcodeReleaseResource && cmd_len >= kCommandHeaderSize + sizeof(uint32_t)) {
            g_thread_releases->push_back(RecordedRelease{read_u32(data + offset + kCommandHeaderSize)});
        }
        offset = align8(offset + cmd_len);
    }
    return 1;
}

WGPUShaderModule create_dummy_shader_module(WGPUDevice device, std::string_view code) noexcept {
    WGPUShaderSourceWGSL wgsl{};
    wgsl.chain.next = nullptr;
    wgsl.chain.sType = WGPUSType_ShaderSourceWGSL;
    wgsl.code = WGPUStringView{code.data(), code.size()};

    WGPUShaderModuleDescriptor desc{};
    desc.nextInChain = &wgsl.chain;
    desc.label = WGPUStringView{"test_shader", 11U};
    return wgpuDeviceCreateShaderModule(device, &desc);
}

bool contains_release(const std::vector<RecordedRelease>& releases, uint32_t handle) noexcept {
    for (const auto& entry : releases) {
        if (entry.handle == handle) {
            return true;
        }
    }
    return false;
}

progpu::native::webgpu::dispatch make_browser_dispatch() noexcept {
    progpu::native::webgpu::dispatch dispatch{};
    (void)dispatch.load(nullptr, nullptr);
    return dispatch;
}

int test_same_thread_sharing() {
    progpu_native_browser_bridge_reset();
    auto* device = reinterpret_cast<WGPUDevice>(progpu_native_browser_bridge_device());
    const auto dispatch = make_browser_dispatch();
    const progpu::native::webgpu::dispatch_scope scope(&dispatch);

    auto store_a = progpu::native::device_pipeline_store::acquire(device, dispatch);
    auto store_b = progpu::native::device_pipeline_store::acquire(device, dispatch);
    if (!store_a || !store_b || store_a.get() != store_b.get()) {
        return 10;
    }
    return 0;
}

int test_cross_thread_isolation() {
    auto* device = reinterpret_cast<WGPUDevice>(progpu_native_browser_bridge_device());
    const auto dispatch = make_browser_dispatch();

    std::atomic<int> failures{0};
    std::atomic<int> ready{0};
    std::atomic<bool> go_release{false};
    std::mutex ptr_mutex;
    std::vector<const progpu::native::device_pipeline_store*> observed_stores;
    std::vector<uint64_t> observed_generations;

    auto worker = [&](uint64_t extra_resets, uint64_t shader_key) {
        const progpu::native::webgpu::dispatch_scope scope(&dispatch);
        const uint64_t start_gen = progpu_native_browser_bridge_generation();
        if (start_gen != 0U) {
            failures.fetch_add(1, std::memory_order_relaxed);
        }
        for (uint64_t r = 0U; r < extra_resets; ++r) {
            progpu_native_browser_bridge_reset();
        }
        const uint64_t post_gen = progpu_native_browser_bridge_generation();
        if (post_gen != extra_resets) {
            failures.fetch_add(1, std::memory_order_relaxed);
        }

        auto store = progpu::native::device_pipeline_store::acquire(device, dispatch);
        if (!store) {
            failures.fetch_add(1, std::memory_order_relaxed);
            ready.fetch_add(1, std::memory_order_release);
            return;
        }
        WGPUShaderModule mod = create_dummy_shader_module(device, "@vertex fn main() {}");
        if (mod == nullptr) {
            failures.fetch_add(1, std::memory_order_relaxed);
        } else {
            store->keep_module(shader_key, mod);
            wgpuShaderModuleRelease(mod);
        }

        {
            const std::lock_guard lock(ptr_mutex);
            observed_stores.push_back(store.get());
            observed_generations.push_back(post_gen);
        }
        ready.fetch_add(1, std::memory_order_release);
        while (!go_release.load(std::memory_order_acquire)) {
            std::this_thread::yield();
        }

        // Verify the sibling thread's shader key did NOT leak into this thread's store.
        const uint64_t other_key = shader_key == 101U ? 202U : 101U;
        if (store->find_module(other_key) != nullptr) {
            failures.fetch_add(1, std::memory_order_relaxed);
        }
        if (WGPUShaderModule own = store->find_module(shader_key); own == nullptr) {
            failures.fetch_add(1, std::memory_order_relaxed);
        } else {
            wgpuShaderModuleRelease(own);
        }
        // Resetting on another thread must not perturb this thread's generation.
        if (progpu_native_browser_bridge_generation() != extra_resets) {
            failures.fetch_add(1, std::memory_order_relaxed);
        }
    };

    std::thread t1(worker, 1U, 101U);
    std::thread t2(worker, 3U, 202U);
    while (ready.load(std::memory_order_acquire) < 2) {
        std::this_thread::yield();
    }
    go_release.store(true, std::memory_order_release);
    t1.join();
    t2.join();

    if (failures.load(std::memory_order_relaxed) != 0) {
        return 20;
    }
    if (observed_stores.size() != 2U || observed_stores[0] == observed_stores[1]) {
        return 21;
    }
    if (observed_generations.size() != 2U || observed_generations[0] == observed_generations[1]) {
        return 22;
    }
    return 0;
}

int test_reset_generation_prevents_stale_handle_release() {
    int result = 0;
    std::thread t([&] {
        std::vector<RecordedRelease> releases;
        g_thread_releases = &releases;
        progpu_native_browser_bridge_set_submit_sink(record_releases_sink);

        auto* device = reinterpret_cast<WGPUDevice>(progpu_native_browser_bridge_device());
        const auto dispatch = make_browser_dispatch();
        const progpu::native::webgpu::dispatch_scope scope(&dispatch);

        const uint64_t gen0 = progpu_native_browser_bridge_generation();
        auto store0 = progpu::native::device_pipeline_store::acquire(device, dispatch);
        if (!store0) {
            result = 30;
            return;
        }
        WGPUShaderModule mod0 = create_dummy_shader_module(device, "@vertex fn gen0() {}");
        const uint32_t handle0 = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(mod0));
        if (handle0 < 16U) {
            result = 31;
            return;
        }
        store0->keep_module(0xA001U, mod0);
        wgpuShaderModuleRelease(mod0);
        (void)progpu_native_browser_bridge_flush(0U);

        // Simulate WebGPU device loss + bridge reset: generation advances and handle IDs restart.
        progpu_native_browser_bridge_reset();
        const uint64_t gen1 = progpu_native_browser_bridge_generation();
        if (gen1 != gen0 + 1U) {
            result = 32;
            return;
        }

        auto store1 = progpu::native::device_pipeline_store::acquire(device, dispatch);
        if (!store1 || store1.get() == store0.get()) {
            result = 33;
            return;
        }
        if (store1->find_module(0xA001U) != nullptr) {
            result = 34;
            return;
        }

        // Allocate a fresh post-reset shader module: it recycles the exact same handle ID!
        WGPUShaderModule mod1 = create_dummy_shader_module(device, "@vertex fn gen1() {}");
        const uint32_t handle1 = static_cast<uint32_t>(reinterpret_cast<uintptr_t>(mod1));
        if (handle1 != handle0) {
            result = 35;
            return;
        }
        store1->keep_module(0xB002U, mod1);
        wgpuShaderModuleRelease(mod1);
        (void)progpu_native_browser_bridge_flush(0U);
        releases.clear();

        // Dropping the superseded gen0 store MUST NOT emit ReleaseResource for the recycled handle.
        store0.reset();
        (void)progpu_native_browser_bridge_flush(0U);
        if (contains_release(releases, handle1)) {
            result = 36;
            return;
        }

        // Dropping the live gen1 store MUST release its handle normally.
        store1.reset();
        (void)progpu_native_browser_bridge_flush(0U);
        if (!contains_release(releases, handle1)) {
            result = 37;
            return;
        }

        progpu_native_browser_bridge_set_submit_sink(nullptr);
        g_thread_releases = nullptr;
    });
    t.join();
    return result;
}

} // namespace

int main() {
    if (const int rc = test_same_thread_sharing(); rc != 0) {
        return rc;
    }
    if (const int rc = test_cross_thread_isolation(); rc != 0) {
        return rc;
    }
    if (const int rc = test_reset_generation_prevents_stale_handle_release(); rc != 0) {
        return rc;
    }
    return 0;
}
