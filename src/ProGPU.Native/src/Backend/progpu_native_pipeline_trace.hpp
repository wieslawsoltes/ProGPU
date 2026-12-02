#pragma once

#include "progpu_native_frame_counters.hpp"

#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <functional>
#include <mutex>
#include <new>
#include <string_view>
#include <thread>
#include <unordered_map>

// The census of pipeline creation (#464): with PROGPU_NATIVE_PIPELINE_TRACE set
// to a file name, every shader module and pipeline the engine creates appends
// one line to that file. Without it nothing is written and the cost is one
// check of a static. The lines are comma-separated:
//   kind,label,thread,frame,phase,nanoseconds,samples,loads
// kind is module, render or compute. thread is a hash of the creating thread.
// frame is the number of frames the engine had published. phase is
// engine_create (made by progpu_native_engine_create), frame (made inside a
// render call, on first use) or between (made by another call, such as a scene
// update). samples and loads say whether the WGSL of the module, or of the
// pipeline's modules, samples or loads a texture.
namespace progpu::native::pipeline_trace {

struct module_use final {
    bool samples = false;
    bool loads = false;
};

struct state final {
    std::FILE* file = nullptr;
    std::mutex mutex;
    std::unordered_map<const void*, module_use> modules;
};

inline state* active() noexcept {
    static state* const instance = []() noexcept -> state* {
#if defined(_WIN32)
        // The Windows runtime deprecates getenv and fopen.
        char* path = nullptr;
        std::size_t length = 0U;
        if (_dupenv_s(&path, &length, "PROGPU_NATIVE_PIPELINE_TRACE") != 0) {
            return nullptr;
        }
#else
        const char* path = std::getenv("PROGPU_NATIVE_PIPELINE_TRACE");
#endif
        state* result = nullptr;
        if (path != nullptr && *path != '\0') {
            result = new (std::nothrow) state{};
        }
        if (result != nullptr) {
#if defined(_WIN32)
            if (fopen_s(&result->file, path, "a") != 0) {
                result->file = nullptr;
            }
#else
            result->file = std::fopen(path, "a");
#endif
            if (result->file == nullptr) {
                delete result;
                result = nullptr;
            }
        }
#if defined(_WIN32)
        std::free(path);
#endif
        return result;
    }();
    return instance;
}

inline const char* phase() noexcept {
    const auto* counters = active_frame_counters;
    if (counters == nullptr) {
        return "between";
    }
    if (counters->creating_engine) {
        return "engine_create";
    }
    return counters->render_depth != 0U ? "frame" : "between";
}

inline void write(
    state& trace,
    const char* kind,
    std::string_view label,
    std::uint64_t nanoseconds,
    module_use use) noexcept {
    const auto* counters = active_frame_counters;
    const auto thread = static_cast<unsigned long long>(
        std::hash<std::thread::id>{}(std::this_thread::get_id()) & 0xFFFFFFU);
    std::fprintf(trace.file, "%s,%.*s,%06llx,%llu,%s,%llu,%u,%u\n",
        kind,
        static_cast<int>(label.size()), label.data(),
        thread,
        static_cast<unsigned long long>(counters != nullptr ? counters->frames : 0U),
        phase(),
        static_cast<unsigned long long>(nanoseconds),
        use.samples ? 1U : 0U,
        use.loads ? 1U : 0U);
    std::fflush(trace.file);
}

inline void record_module(
    state& trace,
    const void* module,
    std::string_view label,
    std::string_view wgsl,
    std::uint64_t nanoseconds) noexcept {
    const module_use use{
        wgsl.find("textureSample") != std::string_view::npos,
        wgsl.find("textureLoad") != std::string_view::npos};
    const std::lock_guard lock(trace.mutex);
    try {
        trace.modules[module] = use;
    } catch (...) {
    }
    write(trace, "module", label, nanoseconds, use);
}

inline void record_pipeline(
    state& trace,
    const char* kind,
    std::string_view label,
    const void* first_module,
    const void* second_module,
    std::uint64_t nanoseconds) noexcept {
    const std::lock_guard lock(trace.mutex);
    module_use use{};
    for (const void* module : {first_module, second_module}) {
        if (module == nullptr) {
            continue;
        }
        const auto found = trace.modules.find(module);
        if (found != trace.modules.end()) {
            use.samples = use.samples || found->second.samples;
            use.loads = use.loads || found->second.loads;
        }
    }
    write(trace, kind, label, nanoseconds, use);
}

inline void shader_module(
    const void* module,
    std::string_view label,
    std::string_view wgsl,
    std::uint64_t nanoseconds) noexcept {
    if (auto* trace = active(); trace != nullptr) {
        record_module(*trace, module, label, wgsl, nanoseconds);
    }
}

inline void pipeline(
    const char* kind,
    std::string_view label,
    const void* first_module,
    const void* second_module,
    std::uint64_t nanoseconds) noexcept {
    if (auto* trace = active(); trace != nullptr) {
        record_pipeline(*trace, kind, label, first_module, second_module, nanoseconds);
    }
}

} // namespace progpu::native::pipeline_trace
