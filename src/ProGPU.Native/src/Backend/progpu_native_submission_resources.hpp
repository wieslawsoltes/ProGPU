#pragma once

#include <algorithm>
#include <cstdint>
#include <memory>
#include <vector>

namespace progpu::native {

// O(1) amortized publication, O(B) periodic retirement for B live batches.
// Active recording leases cannot retire, including across split submissions.
template<class Resource>
class submission_resource_retention final {
public:
    struct batch {
        Resource resources;
        std::uint64_t required_completion = 0U;
        bool recording = true;
    };

    batch& begin() {
        auto value = std::make_unique<batch>();
        auto& result = *value;
        batches_.push_back(std::move(value));
        return result;
    }

    void seal(batch& value, std::uint64_t required_completion) noexcept {
        value.required_completion = required_completion;
        value.recording = false;
    }

    void cancel(batch& value) noexcept {
        std::erase_if(batches_, [&value](const auto& item) {
            return item.get() == &value;
        });
    }

    void retire(std::uint64_t completed) noexcept {
        retire(completed, [](Resource&) noexcept {});
    }

    // Retires as above, handing each batch's resources to `recycle` first.
    template<class Recycler>
    void retire(std::uint64_t completed, Recycler&& recycle) noexcept {
        std::erase_if(batches_, [completed, &recycle](const auto& item) {
            if (item->recording || item->required_completion > completed) {
                return false;
            }
            recycle(item->resources);
            return true;
        });
    }

    // Whether a batch is recording or waits for a submission after `completed`.
    [[nodiscard]] bool pending_after(std::uint64_t completed) const noexcept {
        for (const auto& item : batches_) {
            if (item->recording || item->required_completion > completed) {
                return true;
            }
        }
        return false;
    }

    // Whether a sealed batch waits for a submission after `completed`.
    [[nodiscard]] bool waits_after(std::uint64_t completed) const noexcept {
        for (const auto& item : batches_) {
            if (!item->recording && item->required_completion > completed) {
                return true;
            }
        }
        return false;
    }

    void clear() noexcept { batches_.clear(); }
    [[nodiscard]] std::size_t size() const noexcept { return batches_.size(); }
    template<class Visitor>
    void visit_resources(Visitor&& visitor) const {
        for (const auto& value : batches_) visitor(value->resources);
    }

private:
    std::vector<std::unique_ptr<batch>> batches_;
};

} // namespace progpu::native
