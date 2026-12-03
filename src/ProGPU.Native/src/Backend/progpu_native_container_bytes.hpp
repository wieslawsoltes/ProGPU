#pragma once

#include <cstddef>
#include <cstdint>
#include <vector>

namespace progpu::native {

// The heap bytes a container holds, for the memory census of an engine
// (`progpu_native_engine_get_memory_census`): what its capacity reserves, not
// what it uses. A hash container is estimated as its buckets plus one node per
// element (the value and two words); the allocator's own overhead is not
// counted.
template<class T, class Alloc>
inline std::uint64_t vector_bytes(const std::vector<T, Alloc>& value) noexcept {
    return static_cast<std::uint64_t>(value.capacity()) * sizeof(T);
}

template<class Map>
inline std::uint64_t hash_bytes(const Map& value) noexcept {
    return static_cast<std::uint64_t>(value.bucket_count()) * sizeof(void*) +
        static_cast<std::uint64_t>(value.size()) *
            (sizeof(typename Map::value_type) + 2U * sizeof(void*));
}

} // namespace progpu::native
