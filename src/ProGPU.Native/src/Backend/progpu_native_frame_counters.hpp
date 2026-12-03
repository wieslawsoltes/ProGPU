#pragma once

#include <chrono>
#include <cstdint>

// What the engine did in a frame and what it cost, for a host's own gate
// (progpu_native_engine_read_frame_counters). The WebGPU calls that create,
// upload, encode and submit count themselves through the calls of
// progpu_webgpu_compat.hpp, into the counters of the engine whose dispatch
// scope is open on the thread. Counting is an increment; a pipeline or shader
// module creation also reads the clock twice.
namespace progpu::native {

struct frame_counter_values final {
    std::uint64_t render_pipelines_created = 0U;
    std::uint64_t compute_pipelines_created = 0U;
    std::uint64_t pipeline_create_nanoseconds = 0U;
    std::uint64_t shader_modules_created = 0U;
    std::uint64_t shader_module_create_nanoseconds = 0U;
    std::uint64_t buffer_upload_bytes = 0U;
    std::uint64_t buffer_write_count = 0U;
    std::uint64_t texture_upload_bytes = 0U;
    std::uint64_t texture_write_count = 0U;
    std::uint64_t render_pass_count = 0U;
    std::uint64_t compute_pass_count = 0U;
    std::uint64_t draw_call_count = 0U;
    std::uint64_t dispatch_count = 0U;
    std::uint64_t render_bundles_replayed = 0U;
    std::uint64_t render_bundles_encoded = 0U;
    std::uint64_t submit_count = 0U;
    std::uint64_t encode_nanoseconds = 0U;
    std::uint64_t glyphs_rasterized = 0U;
    std::uint64_t glyph_atlas_evictions = 0U;
    std::uint64_t glyph_atlas_growths = 0U;
    std::uint64_t prewarm_waits = 0U;
    std::uint64_t prewarm_wait_nanoseconds = 0U;
};

struct frame_counters final {
    // Since the last frame was published: the work of the next frame, including
    // the updates and registrations a host makes before it renders.
    frame_counter_values current{};
    // The frame published last, which a host reads.
    frame_counter_values last{};
    std::uint64_t frames = 0U;
    std::uint64_t render_pipelines_total = 0U;
    std::uint64_t compute_pipelines_total = 0U;
    std::uint64_t shader_modules_total = 0U;
    // Entry points of the C ABI nest (a scene renders its glyph runs through
    // progpu_native_engine_render_glyphs); only the outermost publishes.
    std::uint32_t render_depth = 0U;
    // Set while progpu_native_engine_create makes the engine's resources.
    bool creating_engine = false;
    bool encoding = false;
    std::chrono::steady_clock::time_point encode_start{};

    void publish() noexcept {
        last = current;
        current = {};
        encoding = false;
        ++frames;
    }
};

inline thread_local frame_counters* active_frame_counters = nullptr;

inline std::uint64_t elapsed_nanoseconds(
    std::chrono::steady_clock::time_point start) noexcept {
    return static_cast<std::uint64_t>(
        std::chrono::duration_cast<std::chrono::nanoseconds>(
            std::chrono::steady_clock::now() - start).count());
}

// Adds to a counter of the frame being counted on this thread, if any.
inline void count(
    std::uint64_t frame_counter_values::*counter,
    std::uint64_t amount = 1U) noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        counters->current.*counter += amount;
    }
}

// The encoding of a frame runs from its first command encoder to the submit
// that ends it.
inline void note_command_encoder() noexcept {
    if (auto* counters = active_frame_counters;
        counters != nullptr && !counters->encoding) {
        counters->encoding = true;
        counters->encode_start = std::chrono::steady_clock::now();
    }
}

inline void note_submit() noexcept {
    if (auto* counters = active_frame_counters; counters != nullptr) {
        ++counters->current.submit_count;
        if (counters->encoding) {
            counters->current.encode_nanoseconds +=
                elapsed_nanoseconds(counters->encode_start);
            counters->encoding = false;
        }
    }
}

// One frame of the C ABI: the outermost render call of an engine publishes
// what was counted when it returns.
class frame_counter_frame final {
public:
    explicit frame_counter_frame(frame_counters& counters) noexcept
        : counters_(counters) {
        ++counters_.render_depth;
    }

    ~frame_counter_frame() {
        if (--counters_.render_depth == 0U) {
            counters_.publish();
        }
    }

    frame_counter_frame(const frame_counter_frame&) = delete;
    frame_counter_frame& operator=(const frame_counter_frame&) = delete;

private:
    frame_counters& counters_;
};

} // namespace progpu::native
