#pragma once

#include <cstddef>
#include <cstdint>
#include <span>
#include <vector>

namespace progpu::native::text {

// One original immutable memory-font owner, shared by native text contexts,
// selected hint configurations and snapshots. Collection index is source state,
// not a table offset or the context's fallback-palette index.
// Supports either an owned byte copy or a zero-copy caller-owned byte span
// paired with a once-only release callback invoked on destruction.
struct owned_font_source final {
    using release_callback_t = void (*)(void*);

private:
    const std::vector<std::byte> owned_bytes_{};
    void* release_owner_ = nullptr;
    release_callback_t release_callback_ = nullptr;

public:
    const std::span<const std::byte> bytes;
    const std::uint32_t face_index;

    owned_font_source(std::span<const std::byte> original, std::uint32_t index)
        : owned_bytes_(original.begin(), original.end()),
          bytes(owned_bytes_),
          face_index(index) {}

    owned_font_source(
        std::span<const std::byte> shared_view,
        std::uint32_t index,
        void* font_owner,
        release_callback_t release) noexcept
        : release_owner_(font_owner),
          release_callback_(release),
          bytes(shared_view),
          face_index(index) {}

    owned_font_source(const owned_font_source&) = delete;
    owned_font_source& operator=(const owned_font_source&) = delete;
    owned_font_source(owned_font_source&&) = delete;
    owned_font_source& operator=(owned_font_source&&) = delete;

    ~owned_font_source() noexcept {
        if (release_callback_ != nullptr) {
            release_callback_(release_owner_);
        }
    }

    std::size_t storage_capacity() const noexcept {
        return owned_bytes_.empty() ? bytes.size() : owned_bytes_.capacity();
    }
};

} // namespace progpu::native::text
