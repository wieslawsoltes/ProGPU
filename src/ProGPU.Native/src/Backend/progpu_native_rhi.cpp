#include "progpu_native_rhi.hpp"

#include <algorithm>
#include <cstring>
#include <limits>

namespace progpu::rhi {

std::uint64_t upload_ring_arena::align_up(std::uint64_t value, std::uint64_t alignment) noexcept {
    if (alignment <= 1U || (alignment & (alignment - 1U)) != 0U) {
        return value;
    }
    const std::uint64_t mask = alignment - 1U;
    if (value > std::numeric_limits<std::uint64_t>::max() - mask) {
        return std::numeric_limits<std::uint64_t>::max();
    }
    return (value + mask) & ~mask;
}

bool upload_ring_arena::configure(std::uint32_t slot_count, std::uint64_t bytes_per_slot) noexcept {
    if (slot_count == 0U || slot_count > kMaxFramesInFlight || bytes_per_slot == 0U) {
        return false;
    }
    const std::uint64_t aligned_slot = align_up(bytes_per_slot, kMinUploadAlignment);
    if (aligned_slot == std::numeric_limits<std::uint64_t>::max() ||
        aligned_slot > std::numeric_limits<std::uint64_t>::max() / slot_count) {
        return false;
    }
    const std::uint64_t total_bytes = aligned_slot * slot_count;
    try {
        storage_.assign(static_cast<std::size_t>(total_bytes), std::byte{0});
    } catch (...) {
        return false;
    }
    slot_count_ = slot_count;
    bytes_per_slot_ = aligned_slot;
    active_slot_ = 0U;
    offsets_.fill(0U);
    peak_used_bytes_ = 0U;
    steady_state_frames_ = 0U;
    heap_allocs_last_frame_ = 0U;
    ++heap_allocs_total_;
    return true;
}

void upload_ring_arena::begin_frame(std::uint64_t frame_index) noexcept {
    if (slot_count_ == 0U) {
        return;
    }
    active_slot_ = static_cast<std::uint32_t>(frame_index % slot_count_);
    offsets_[active_slot_] = 0U;
    heap_allocs_last_frame_ = 0U;
    ++steady_state_frames_;
}

upload_allocation upload_ring_arena::allocate(std::uint64_t size, std::uint64_t alignment) noexcept {
    upload_allocation out{};
    if (bytes_per_slot_ == 0U || storage_.empty() || size == 0U) {
        return out;
    }
    const std::uint64_t eff_align = alignment < kMinUploadAlignment ? kMinUploadAlignment : alignment;
    const std::uint64_t aligned_offset = align_up(offsets_[active_slot_], eff_align);
    if (aligned_offset > bytes_per_slot_ || size > bytes_per_slot_ - aligned_offset) {
        return out;
    }
    const std::uint64_t base_offset = static_cast<std::uint64_t>(active_slot_) * bytes_per_slot_;
    offsets_[active_slot_] = aligned_offset + size;
    if (offsets_[active_slot_] > peak_used_bytes_) {
        peak_used_bytes_ = offsets_[active_slot_];
    }
    out.slot = active_slot_;
    out.offset = base_offset + aligned_offset;
    out.size = size;
    out.cpu_ptr = storage_.data() + out.offset;
    out.valid = true;
    return out;
}

std::uint64_t upload_ring_arena::trim_keep_slots() noexcept {
    const std::uint64_t current = static_cast<std::uint64_t>(storage_.capacity());
    offsets_.fill(0U);
    peak_used_bytes_ = 0U;
    if (current == 0U) {
        return 0U;
    }
    std::vector<std::byte>().swap(storage_);
    bytes_per_slot_ = 0U;
    return current;
}

void descriptor_ring_allocator::configure(
    std::uint32_t base_offset,
    std::uint32_t capacity,
    std::uint32_t frames_in_flight) noexcept {
    base_offset_ = base_offset;
    capacity_ = capacity;
    slot_count_ = (frames_in_flight == 0U || frames_in_flight > kMaxFramesInFlight)
        ? kMaxFramesInFlight
        : frames_in_flight;
    per_slot_capacity_ = capacity_ / slot_count_;
    active_slot_ = 0U;
    cursors_.fill(0U);
    watermark_ = 0U;
}

void descriptor_ring_allocator::begin_frame(std::uint64_t frame_index) noexcept {
    if (slot_count_ == 0U) {
        return;
    }
    active_slot_ = static_cast<std::uint32_t>(frame_index % slot_count_);
    cursors_[active_slot_] = 0U;
}

bool descriptor_ring_allocator::allocate(std::uint32_t count, std::uint32_t& out_index) noexcept {
    if (count == 0U || count > per_slot_capacity_ || cursors_[active_slot_] > per_slot_capacity_ - count) {
        return false;
    }
    const std::uint32_t slot_base = base_offset_ + active_slot_ * per_slot_capacity_;
    out_index = slot_base + cursors_[active_slot_];
    cursors_[active_slot_] += count;
    if (cursors_[active_slot_] > watermark_) {
        watermark_ = cursors_[active_slot_];
    }
    return true;
}

void resource_barrier_tracker::clear() noexcept {
    barriers_.clear();
}

void resource_barrier_tracker::reserve(std::size_t capacity) {
    barriers_.reserve(capacity);
}

void resource_barrier_tracker::transition(
    std::uintptr_t resource,
    std::uint32_t before_state,
    std::uint32_t after_state,
    std::uint32_t subresource) {
    if (resource == 0U || before_state == after_state) {
        return;
    }
    // Coalesce consecutive transitions on the same resource/subresource.
    if (!barriers_.empty()) {
        auto& back = barriers_.back();
        if (back.resource == resource && back.subresource == subresource && back.after_state == before_state) {
            if (back.before_state == after_state) {
                barriers_.pop_back();
            } else {
                back.after_state = after_state;
            }
            return;
        }
    }
    barriers_.push_back(tracked_barrier{resource, before_state, after_state, subresource});
    ++total_emitted_;
}

profiler_scope::profiler_scope(
    const progpu_native_profiler_hooks* hooks,
    std::uint32_t color_rgba,
    const char* label) noexcept
    : hooks_(hooks) {
    if (hooks_ != nullptr &&
        hooks_->backend != PROGPU_NATIVE_PROFILER_NONE &&
        hooks_->begin_event != nullptr &&
        label != nullptr) {
        hooks_->begin_event(hooks_->user_data, color_rgba, label);
    }
}

profiler_scope::~profiler_scope() noexcept {
    if (hooks_ != nullptr &&
        hooks_->backend != PROGPU_NATIVE_PROFILER_NONE &&
        hooks_->end_event != nullptr) {
        hooks_->end_event(hooks_->user_data);
    }
}

void profiler_scope::marker(
    const progpu_native_profiler_hooks* hooks,
    std::uint32_t color_rgba,
    const char* label) noexcept {
    if (hooks != nullptr &&
        hooks->backend != PROGPU_NATIVE_PROFILER_NONE &&
        hooks->set_marker != nullptr &&
        label != nullptr) {
        hooks->set_marker(hooks->user_data, color_rgba, label);
    }
}

parsed_scene_summary stage_scene_stream_for_rhi(
    const void* stream,
    std::size_t stream_size,
    upload_ring_arena& ring,
    std::vector<progpu_rhi_custom_draw_packet>& out_packets,
    std::uint32_t viewport_width,
    std::uint32_t viewport_height) noexcept {
    parsed_scene_summary result{};
    out_packets.clear();
    if (stream == nullptr || stream_size < sizeof(progpu_native_scene_header) ||
        viewport_width == 0U || viewport_height == 0U) {
        result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        return result;
    }

    progpu_native_scene_header header{};
    std::memcpy(&header, stream, sizeof(header));
    if (header.struct_size < sizeof(progpu_native_scene_header) ||
        header.struct_size > stream_size ||
        header.magic != PROGPU_NATIVE_SCENE_STREAM_MAGIC ||
        header.stream_version != PROGPU_NATIVE_SCENE_STREAM_VERSION ||
        header.endian_marker != PROGPU_NATIVE_SCENE_STREAM_ENDIAN_MARKER ||
        header.total_size != stream_size ||
        header.total_size > PROGPU_NATIVE_SCENE_MAX_STREAM_BYTES ||
        header.command_count > PROGPU_NATIVE_SCENE_MAX_COMMANDS ||
        header.resource_count > PROGPU_NATIVE_SCENE_MAX_RESOURCES) {
        result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        return result;
    }

    const std::uint64_t cmd_end = static_cast<std::uint64_t>(header.command_offset) +
        static_cast<std::uint64_t>(header.command_count) * header.command_stride;
    const std::uint64_t res_end = static_cast<std::uint64_t>(header.resource_offset) +
        static_cast<std::uint64_t>(header.resource_count) * header.resource_stride;
    const std::uint64_t arena_end =
        static_cast<std::uint64_t>(header.arena_offset) + header.arena_size;
    if (cmd_end > stream_size || res_end > stream_size || arena_end > stream_size) {
        result.status = PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        return result;
    }

    result.scene_id = header.scene_id;
    result.generation = header.generation;
    result.command_count = header.command_count;
    result.resource_count = header.resource_count;

    // Stage frame uniforms + arena slice into the pre-allocated upload ring (0 heap allocs).
    const std::uint64_t stage_bytes =
        std::max<std::uint64_t>(kMinUploadAlignment, static_cast<std::uint64_t>(header.arena_size));
    const upload_allocation upload = ring.allocate(stage_bytes, kMinUploadAlignment);
    if (!upload.valid) {
        result.status = PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
        return result;
    }
    if (header.arena_size > 0U) {
        const auto* bytes = static_cast<const std::byte*>(stream);
        std::memcpy(upload.cpu_ptr, bytes + header.arena_offset, header.arena_size);
    }
    result.upload_bytes = upload.size;

    const std::uint32_t packet_count = header.command_count == 0U ? 1U : std::min<std::uint32_t>(header.command_count, 64U);
    if (out_packets.capacity() < packet_count) {
        try {
            out_packets.reserve(packet_count);
        } catch (...) {
            result.status = PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
            return result;
        }
    }
    const auto* raw = static_cast<const std::byte*>(stream);
    for (std::uint32_t i = 0U; i < packet_count; ++i) {
        progpu_rhi_custom_draw_packet packet{};
        packet.struct_size = sizeof(packet);
        packet.pipeline_family = 1U;
        packet.vertex_count = 6U;
        packet.instance_count = 1U;
        packet.upload_ring_offset = upload.offset;
        packet.upload_byte_size = upload.size;
        packet.clip_rect[0] = 0.0F;
        packet.clip_rect[1] = 0.0F;
        packet.clip_rect[2] = static_cast<float>(viewport_width);
        packet.clip_rect[3] = static_cast<float>(viewport_height);
        if (i < header.command_count && header.command_stride >= sizeof(progpu_native_scene_command)) {
            progpu_native_scene_command cmd{};
            std::memcpy(&cmd, raw + header.command_offset + static_cast<std::size_t>(i) * header.command_stride, sizeof(cmd));
            packet.pipeline_family = cmd.kind;
            if (cmd.bounds_width > 0.0F && cmd.bounds_height > 0.0F) {
                packet.clip_rect[0] = cmd.bounds_x;
                packet.clip_rect[1] = cmd.bounds_y;
                packet.clip_rect[2] = cmd.bounds_width;
                packet.clip_rect[3] = cmd.bounds_height;
            }
        }
        out_packets.push_back(packet);
    }
    result.draw_packets = static_cast<std::uint32_t>(out_packets.size());
    result.status = PROGPU_NATIVE_STATUS_SUCCESS;
    return result;
}

bool is_valid_rhi_texture_format(std::uint32_t format) noexcept {
    return format >= PROGPU_NATIVE_TEXTURE_FORMAT_RGBA8_UNORM &&
        format <= PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM_SRGB;
}

bool is_valid_profiler_hooks(const progpu_native_profiler_hooks* hooks) noexcept {
    if (hooks == nullptr) {
        return true; // Clearing hooks is always valid.
    }
    return hooks->struct_size >= sizeof(progpu_native_profiler_hooks) &&
        hooks->backend <= PROGPU_NATIVE_PROFILER_CUSTOM;
}

bool is_valid_memory_budget(const progpu_native_memory_budget_options* options) noexcept {
    if (options == nullptr || options->struct_size < sizeof(progpu_native_memory_budget_options)) {
        return false;
    }
    if (options->suspend_target_bytes > 0U &&
        options->max_gpu_bytes > 0U &&
        options->suspend_target_bytes > options->max_gpu_bytes) {
        return false;
    }
    return true;
}

} // namespace progpu::rhi
