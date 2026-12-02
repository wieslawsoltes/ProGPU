#pragma once

#include <algorithm>
#include <atomic>
#include <cstddef>
#include <cstdint>
#include <thread>
#include <utility>
#include <vector>

#if defined(__APPLE__)
#include <pthread.h>
#include <sys/qos.h>
#include <sys/sysctl.h>
#endif
#if defined(_MSC_VER)
#include <intrin.h>
#endif

// Browser builds without threads run every job on the calling thread.
#if defined(__EMSCRIPTEN__) && !defined(__EMSCRIPTEN_PTHREADS__)
#define PROGPU_NATIVE_WORKER_THREADS 0
#else
#define PROGPU_NATIVE_WORKER_THREADS 1
#endif

namespace progpu::native {

// A small pool of persistent threads that work with the thread that calls `run`
// (docs/native/retained-groups.md, step 18). A run splits its items into parts of
// about equal estimated cost; the caller and the workers take parts until none is
// left, and the run returns when every part is done. Workers spin for a short
// while after a run (some thousand pauses), then sleep until the next one. A run
// allocates nothing once the part bounds have grown to their largest count.
//
// The pool is not reentrant: one thread calls `run`, one run at a time. A job
// must not throw.
#if defined(_MSC_VER)
#pragma warning(push)
#pragma warning(disable : 4324)
#endif
class worker_pool final {
public:
    // `threads` counts the caller: 1 runs everything on it.
    explicit worker_pool(std::uint32_t threads) : threads_(std::max<std::uint32_t>(threads, 1U)) {
#if !PROGPU_NATIVE_WORKER_THREADS
        threads_ = 1U;
#endif
    }

#if !PROGPU_NATIVE_WORKER_THREADS
    ~worker_pool() = default;
#else
    ~worker_pool() {
        if (workers_.empty()) {
            return;
        }
        stop_.store(true, std::memory_order_relaxed);
        wake_.fetch_add(1U, std::memory_order_release);
        wake_.notify_all();
        for (auto& worker : workers_) {
            worker.join();
        }
    }
#endif

    worker_pool(const worker_pool&) = delete;
    worker_pool& operator=(const worker_pool&) = delete;

    std::uint32_t threads() const noexcept {
        return threads_;
    }

    // The threads a pool takes when the host does not say: the performance cores
    // where the system tells them apart, else half the hardware threads, at most
    // `limit`.
    static std::uint32_t default_threads(std::uint32_t limit) noexcept {
        std::uint32_t cores = 0U;
#if defined(__APPLE__)
        int value = 0;
        std::size_t size = sizeof(value);
        if (sysctlbyname("hw.perflevel0.physicalcpu", &value, &size, nullptr, 0) == 0 && value > 0) {
            cores = static_cast<std::uint32_t>(value);
        }
#endif
        if (cores == 0U) {
            cores = std::max<std::uint32_t>(std::thread::hardware_concurrency() / 2U, 1U);
        }
        return std::clamp<std::uint32_t>(cores, 1U, std::max<std::uint32_t>(limit, 1U));
    }

    // Runs `job(begin, end)` over [0, count) in parts of about equal cost, by
    // `cost(index)`, and returns when every part is done. Runs on the caller
    // alone when the pool has one thread, there is one item, or the workers
    // could not be started. The caller decides whether the work is worth the
    // threads: waking a sleeping worker takes some microseconds.
    template<class Cost, class Job>
    void run(std::size_t count, Cost&& cost, Job&& job) {
        if (count == 0U) {
            return;
        }
#if !PROGPU_NATIVE_WORKER_THREADS
        (void)cost;
        job(std::size_t{0U}, count);
#else
        if (threads_ == 1U || count < 2U || (workers_.empty() && !start())) {
            job(std::size_t{0U}, count);
            return;
        }
        std::uint64_t total = 0U;
        for (std::size_t index = 0U; index < count; ++index) {
            total += cost(index);
        }
        // Two parts per thread, so that a slow part is made up by the others.
        const std::size_t parts = std::min<std::size_t>({count, static_cast<std::size_t>(threads_) * 2U, part_mask});
        bounds_.resize(parts + 1U);
        bounds_[0] = 0U;
        std::size_t part = 1U;
        std::uint64_t sum = 0U;
        for (std::size_t index = 0U; index < count && part < parts; ++index) {
            sum += cost(index);
            // Part `part` starts after the items that make `part / parts` of the cost.
            while (part < parts && sum * parts >= total * part) {
                bounds_[part++] = index + 1U;
            }
        }
        while (part <= parts) {
            bounds_[part++] = count;
        }
        using job_type = std::remove_reference_t<Job>;
        context_ = const_cast<void*>(static_cast<const void*>(&job));
        invoke_ = [](void* context, std::size_t begin, std::size_t end) {
            (*static_cast<job_type*>(context))(begin, end);
        };
        done_.store(0U, std::memory_order_relaxed);
        // A new run: its epoch and parts, with no part taken yet.
        const std::uint64_t epoch = ((state_.load(std::memory_order_relaxed) >> 32U) + 1U) & 0xFFFFFFFFULL;
        state_.store((epoch << 32U) | (static_cast<std::uint64_t>(parts) << 16U), std::memory_order_release);
        wake_.fetch_add(1U, std::memory_order_release);
        wake_.notify_all();
        take_parts(epoch);
        while (done_.load(std::memory_order_acquire) != parts) {
            pause();
        }
#endif
    }

private:
    std::uint32_t threads_ = 1U;
#if PROGPU_NATIVE_WORKER_THREADS
    static void pause() noexcept {
#if defined(_MSC_VER) && defined(_M_ARM64)
        __yield();
#elif defined(_MSC_VER) && (defined(_M_X64) || defined(_M_IX86))
        _mm_pause();
#elif defined(__aarch64__)
        __asm__ __volatile__("yield");
#elif defined(__x86_64__) || defined(__i386__)
        __builtin_ia32_pause();
#else
        std::this_thread::yield();
#endif
    }

    // Starts the workers before the first run: each waits for the runs after the
    // count it is given.
    bool start() noexcept {
        try {
            workers_.reserve(threads_ - 1U);
            const std::uint32_t runs = wake_.load(std::memory_order_relaxed);
            for (std::uint32_t index = 1U; index < threads_; ++index) {
                workers_.emplace_back([this, runs] { work(runs); });
            }
        } catch (...) {
            stop_.store(true, std::memory_order_relaxed);
            wake_.fetch_add(1U, std::memory_order_release);
            wake_.notify_all();
            for (auto& worker : workers_) {
                worker.join();
            }
            workers_.clear();
            stop_.store(false, std::memory_order_relaxed);
            threads_ = 1U;
            return false;
        }
        return true;
    }

    // Takes the parts of the run of `epoch` until none is left. A part is taken
    // by a compare and exchange of the run's state, which holds its epoch, its
    // parts and the parts taken: a worker that comes late never takes a part of
    // a later run, and reads nothing of a run but through a part it took.
    void take_parts(std::uint64_t epoch) noexcept {
        std::uint64_t state = state_.load(std::memory_order_acquire);
        for (;;) {
            const std::uint64_t taken = state & part_mask;
            if ((state >> 32U) != epoch || taken >= ((state >> 16U) & part_mask)) {
                return;
            }
            if (!state_.compare_exchange_weak(state, state + 1U, std::memory_order_acq_rel, std::memory_order_acquire)) {
                continue;
            }
            const auto part = static_cast<std::size_t>(taken);
            invoke_(context_, bounds_[part], bounds_[part + 1U]);
            done_.fetch_add(1U, std::memory_order_acq_rel);
            state = state_.load(std::memory_order_acquire);
        }
    }

    void work(std::uint32_t seen) noexcept {
#if defined(__APPLE__)
        // The quality of service of the engine's thread, so that the workers run
        // on the same cores.
        pthread_set_qos_class_self_np(owner_qos_, 0);
#endif
        for (;;) {
            // Spin a while for the next run (the parts of one frame come close
            // together), then sleep.
            std::uint32_t now = wake_.load(std::memory_order_acquire);
            for (std::uint32_t spin = 0U; now == seen && spin < spin_limit; ++spin) {
                pause();
                now = wake_.load(std::memory_order_acquire);
            }
            while (now == seen) {
                wake_.wait(seen, std::memory_order_acquire);
                now = wake_.load(std::memory_order_acquire);
            }
            seen = now;
            if (stop_.load(std::memory_order_relaxed)) {
                return;
            }
            take_parts(state_.load(std::memory_order_acquire) >> 32U);
        }
    }

    // The pauses a worker spins for before it sleeps.
    static constexpr std::uint32_t spin_limit = 4096U;
    // The parts of a run and the parts taken each fill 16 bits of its state.
    static constexpr std::uint64_t part_mask = 0xFFFFU;

    std::vector<std::thread> workers_;
#if defined(__APPLE__)
    qos_class_t owner_qos_ = qos_class_self();
#endif
    // The run: its parts' bounds and the job.
    std::vector<std::size_t> bounds_;
    void* context_ = nullptr;
    void (*invoke_)(void*, std::size_t, std::size_t) = nullptr;
    // The epoch of the run (high word), its parts and the parts taken (16 bits each).
    alignas(64) std::atomic<std::uint64_t> state_{0U};
    alignas(64) std::atomic<std::uint32_t> done_{0U};
    // Counts the runs, for the workers to wait on.
    alignas(64) std::atomic<std::uint32_t> wake_{0U};
    std::atomic<bool> stop_{false};
#endif
};
#if defined(_MSC_VER)
#pragma warning(pop)
#endif

} // namespace progpu::native
