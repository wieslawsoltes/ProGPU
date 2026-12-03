#pragma once

#include <algorithm>

#include <cstddef>
#include <cstdint>
#include <atomic>
#include <mutex>
#include <thread>
#include <new>

namespace progpu::native::webgpu {

// The pinned wgpu-native blocking poll can retire work after its internal
// timeout even when the GPU fence has not reached that submission. Only its
// nonblocking poll reads actual fence progress. Sleep between pending polls;
// a caller requesting a drain must not publish completion from elapsed time.
template<typename Poll, typename Pause>
[[nodiscard]] bool poll_queue_completion(
    bool wait, Poll&& poll, Pause&& pause) noexcept {
    while (!poll()) {
        if (!wait) {
            return false;
        }
        pause();
    }
    return true;
}

enum class submission_retirement_action : std::uint8_t {
    none,
    poll,
    wait
};

// Keep native queue retirement aligned with the managed backend: poll exact
// submission tokens periodically, but force a bounded drain when the producer
// outruns the GPU. Exact-token completion retires every earlier queue item.
class submission_retirement_tracker final {
public:
    static constexpr std::uint64_t poll_interval = 8U;
    static constexpr std::uint64_t maximum_deferred_submissions = 64U;

    [[nodiscard]] submission_retirement_action on_submission(
        std::uint64_t submitted_count) noexcept {
        if (submitted_count - retired_count_ >=
            maximum_deferred_submissions) {
            polled_count_ = submitted_count;
            return submission_retirement_action::wait;
        }
        if (submitted_count - polled_count_ >= poll_interval) {
            polled_count_ = submitted_count;
            return submission_retirement_action::poll;
        }
        return submission_retirement_action::none;
    }

    void observe_latest_completion(
        std::uint64_t submitted_count) noexcept {
        retired_count_ = submitted_count;
        polled_count_ = submitted_count;
    }

    // The completion of an earlier submission and of all before it.
    void observe_completion(std::uint64_t completed_count) noexcept {
        retired_count_ = std::max(retired_count_, completed_count);
        polled_count_ = std::max(polled_count_, completed_count);
    }

    [[nodiscard]] std::uint64_t retired_count() const noexcept {
        return retired_count_;
    }

    [[nodiscard]] std::uint64_t polled_count() const noexcept {
        return polled_count_;
    }

private:
    std::uint64_t retired_count_ = 0U;
    std::uint64_t polled_count_ = 0U;
};

// wgpu-native devices share an internal process-wide resource lock graph.
// Keep complete native renderer operations in the same synchronization domain
// so submission, polling, and resource lifetime cannot form an inter-device
// lock cycle. Dawn and browser providers own independent synchronization.
#if !defined(PROGPU_NATIVE_DAWN_ABI)
inline std::recursive_mutex& process_render_mutex() noexcept {
    // Client cleanup may have been registered before the first renderer call,
    // so it can legitimately run after ordinary function-static destruction.
    // Keep only the synchronization primitive alive through process teardown.
    // Static byte storage avoids a heap allocation and has no destructor; the
    // guarded pointer initialization still provides thread-safe construction.
    // Engine/device/resource ownership is unaffected and must still be released.
    alignas(std::recursive_mutex) static std::byte storage[sizeof(std::recursive_mutex)];
    static auto* const mutex = new (storage) std::recursive_mutex;
    return *mutex;
}
#endif

#if !defined(PROGPU_NATIVE_DAWN_ABI)
// The prewarm's worker yields the process lock to the threads of hosts: it
// takes the lock only while no host thread waits for it, so a frame never
// waits behind more than the one pipeline the worker is making.
inline std::atomic<std::uint32_t>& process_render_host_waiters() noexcept {
    static std::atomic<std::uint32_t> waiters{0U};
    return waiters;
}
inline thread_local bool process_render_prewarm_thread = false;
#endif

class process_render_scope final {
public:
    process_render_scope() noexcept
#if !defined(PROGPU_NATIVE_DAWN_ABI)
        : lock_(process_render_mutex(), std::defer_lock)
#endif
    {
#if !defined(PROGPU_NATIVE_DAWN_ABI)
        if (process_render_prewarm_thread) {
            while (process_render_host_waiters().load(std::memory_order_acquire) != 0U) {
                std::this_thread::yield();
            }
            lock_.lock();
            return;
        }
        if (lock_.try_lock()) {
            return;
        }
        process_render_host_waiters().fetch_add(1U, std::memory_order_acq_rel);
        lock_.lock();
        process_render_host_waiters().fetch_sub(1U, std::memory_order_acq_rel);
#endif
    }

    process_render_scope(const process_render_scope&) = delete;
    process_render_scope& operator=(const process_render_scope&) = delete;

private:
#if !defined(PROGPU_NATIVE_DAWN_ABI)
    std::unique_lock<std::recursive_mutex> lock_;
#endif
};

} // namespace progpu::native::webgpu
