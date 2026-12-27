#pragma once

#include "progpu_native.h"
#include "progpu_native_rhi_interop.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <vector>

namespace progpu::rhi {

// Zero-virtual-overhead internal RHI primitives shared across WebGPU, Native DX12
// (PC Agility SDK + Xbox d3d12_x), Vulkan, Metal, and Custom Console Partner SPI.

inline constexpr std::uint32_t kMaxFramesInFlight = 3U;
inline constexpr std::uint64_t kMinUploadAlignment = 256U;
inline constexpr std::uint64_t kDefaultRingBytesPerFrame = 4ULL * 1024ULL * 1024ULL;
inline constexpr std::uint32_t kDefaultDescriptorRingCapacity = 4096U;

struct upload_allocation final {
    std::uint32_t slot = 0U;
    std::uint64_t offset = 0U;
    std::uint64_t size = 0U;
    std::byte* cpu_ptr = nullptr;
    bool valid = false;
};

// Pre-allocated N-buffered (default triple-buffered) linear ring arena.
// Zero heap allocations occur during steady-state begin_frame / allocate cycles.
class upload_ring_arena final {
public:
    bool configure(std::uint32_t slot_count, std::uint64_t bytes_per_slot) noexcept;
    void begin_frame(std::uint64_t frame_index) noexcept;
    upload_allocation allocate(std::uint64_t size, std::uint64_t alignment = kMinUploadAlignment) noexcept;
    std::uint64_t trim_keep_slots() noexcept;

    std::uint32_t slot_count() const noexcept { return slot_count_; }
    std::uint32_t active_slot() const noexcept { return active_slot_; }
    std::uint64_t bytes_per_slot() const noexcept { return bytes_per_slot_; }
    std::uint64_t total_capacity_bytes() const noexcept {
        return static_cast<std::uint64_t>(slot_count_) * bytes_per_slot_;
    }
    std::uint64_t current_used_bytes() const noexcept { return offsets_[active_slot_]; }
    std::uint64_t peak_used_bytes() const noexcept { return peak_used_bytes_; }
    std::uint64_t steady_state_frames() const noexcept { return steady_state_frames_; }
    std::uint64_t heap_allocs_last_frame() const noexcept { return heap_allocs_last_frame_; }
    std::uint64_t heap_allocs_total() const noexcept { return heap_allocs_total_; }

    static std::uint64_t align_up(std::uint64_t value, std::uint64_t alignment) noexcept;

private:
    std::vector<std::byte> storage_;
    std::array<std::uint64_t, kMaxFramesInFlight> offsets_{};
    std::uint32_t slot_count_ = kMaxFramesInFlight;
    std::uint32_t active_slot_ = 0U;
    std::uint64_t bytes_per_slot_ = 0U;
    std::uint64_t peak_used_bytes_ = 0U;
    std::uint64_t steady_state_frames_ = 0U;
    std::uint64_t heap_allocs_last_frame_ = 0U;
    std::uint64_t heap_allocs_total_ = 0U;
};

// Bounded descriptor-heap ring allocator (CBV/SRV/UAV slices for DX12 / VK / custom RHI).
class descriptor_ring_allocator final {
public:
    void configure(std::uint32_t base_offset, std::uint32_t capacity, std::uint32_t frames_in_flight) noexcept;
    void begin_frame(std::uint64_t frame_index) noexcept;
    bool allocate(std::uint32_t count, std::uint32_t& out_index) noexcept;

    std::uint32_t watermark() const noexcept { return watermark_; }
    std::uint32_t capacity() const noexcept { return capacity_; }
    std::uint32_t base_offset() const noexcept { return base_offset_; }

private:
    std::uint32_t base_offset_ = 0U;
    std::uint32_t capacity_ = 0U;
    std::uint32_t slot_count_ = kMaxFramesInFlight;
    std::uint32_t per_slot_capacity_ = 0U;
    std::uint32_t active_slot_ = 0U;
    std::array<std::uint32_t, kMaxFramesInFlight> cursors_{};
    std::uint32_t watermark_ = 0U;
};

struct tracked_barrier final {
    std::uintptr_t resource = 0U;
    std::uint32_t before_state = 0U;
    std::uint32_t after_state = 0U;
    std::uint32_t subresource = 0xFFFFFFFFU;
};

// Coalesces redundant resource state transitions (Enhanced Barriers / legacy D3D12 / Vulkan layouts).
class resource_barrier_tracker final {
public:
    void clear() noexcept;
    void reserve(std::size_t capacity);
    void transition(
        std::uintptr_t resource,
        std::uint32_t before_state,
        std::uint32_t after_state,
        std::uint32_t subresource = 0xFFFFFFFFU);

    const std::vector<tracked_barrier>& pending() const noexcept { return barriers_; }
    std::uint64_t total_emitted() const noexcept { return total_emitted_; }

private:
    std::vector<tracked_barrier> barriers_;
    std::uint64_t total_emitted_ = 0U;
};

// Scoped GPU profiler annotation emitting PIX / RenderDoc / Tracy / custom markers.
class profiler_scope final {
public:
    profiler_scope(
        const progpu_native_profiler_hooks* hooks,
        std::uint32_t color_rgba,
        const char* label) noexcept;
    ~profiler_scope() noexcept;

    profiler_scope(const profiler_scope&) = delete;
    profiler_scope& operator=(const profiler_scope&) = delete;

    static void marker(
        const progpu_native_profiler_hooks* hooks,
        std::uint32_t color_rgba,
        const char* label) noexcept;

private:
    const progpu_native_profiler_hooks* hooks_ = nullptr;
};

struct parsed_scene_summary final {
    std::uint64_t scene_id = 0U;
    std::uint64_t generation = 0U;
    std::uint32_t command_count = 0U;
    std::uint32_t resource_count = 0U;
    std::uint32_t draw_packets = 0U;
    std::uint64_t upload_bytes = 0U;
    progpu_native_status status = PROGPU_NATIVE_STATUS_SUCCESS;
};

// Validates a PGS1 binary scene stream header/tables and stages draw packets into the
// zero-alloc upload ring without dynamic heap allocations in steady state.
parsed_scene_summary stage_scene_stream_for_rhi(
    const void* stream,
    std::size_t stream_size,
    upload_ring_arena& ring,
    std::vector<progpu_rhi_custom_draw_packet>& out_packets,
    std::uint32_t viewport_width,
    std::uint32_t viewport_height) noexcept;

bool is_valid_rhi_texture_format(std::uint32_t format) noexcept;
bool is_valid_profiler_hooks(const progpu_native_profiler_hooks* hooks) noexcept;
bool is_valid_memory_budget(const progpu_native_memory_budget_options* options) noexcept;

} // namespace progpu::rhi
