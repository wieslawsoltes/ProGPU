#pragma once

// Uploads of a retained page that send only what changed.
//
// A family page is compiled again whenever one of its records changes, and most
// of its bytes are then what the buffer already holds. A mirror keeps those bytes
// on the CPU, compares the new page with them block by block and writes only the
// runs that differ, so the buffer ends up holding exactly the new page.
//
// The comparison knows nothing of the graphics interface: the writer is a callable,
// which keeps the rules testable without a device.

#include <algorithm>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <new>
#include <span>
#include <unordered_map>
#include <vector>

namespace progpu::native {

// The unit of comparison. A multiple of four, as offsets and sizes of buffer
// writes must be.
inline constexpr std::size_t range_upload_block = 256U;

// Hands every run of `current` that differs from `previous` to
// write(offset, bytes, size), and everything past the end of `previous`. Runs
// separated by less than one clean block are joined: a separate write costs more
// than the block. Returns the bytes handed out.
template<typename Write>
std::uint64_t write_changed_ranges(
    std::span<const std::byte> previous,
    std::span<const std::byte> current,
    Write&& write) {
    const std::size_t common = std::min(previous.size(), current.size());
    std::uint64_t written = 0U;
    bool open = false;
    std::size_t run_start = 0U;
    std::size_t run_end = 0U;
    const auto flush = [&]() {
        if (open) {
            write(run_start, current.data() + run_start, run_end - run_start);
            written += run_end - run_start;
            open = false;
        }
    };
    for (std::size_t block = 0U; block < common; block += range_upload_block) {
        const std::size_t size = std::min(range_upload_block, common - block);
        if (std::memcmp(previous.data() + block, current.data() + block, size) != 0) {
            if (!open) {
                open = true;
                run_start = block;
            }
            run_end = block + size;
        } else if (open && block >= run_end + range_upload_block) {
            flush();
        }
    }
    if (current.size() > common) {
        if (!open || common >= run_end + range_upload_block) {
            flush();
            open = true;
            run_start = common;
        }
        run_end = current.size();
    }
    flush();
    return written;
}

// What the uploads of some frames cost, and how much of that is content that only
// moved: an insertion or removal earlier in a page shifts everything after it, and
// a page in chunks would not have written those bytes again.
//
// The time of the writes of one upload is shared out by bytes, so the shifted time
// is an estimate. The time spent finding the shifted bytes is kept apart, so that a
// measurement can take it out of the stage it ran in.
struct range_upload_counters {
    std::uint64_t uploaded_bytes = 0U;
    std::uint64_t shifted_bytes = 0U;
    std::uint64_t upload_nanoseconds = 0U;
    std::uint64_t shifted_nanoseconds = 0U;
    std::uint64_t counting_nanoseconds = 0U;
    // The part of it inside the encode stage, where the path and glyph pages upload.
    std::uint64_t counting_in_encode_nanoseconds = 0U;
};

// What the words of a page mean to the comparison. Indices of a page move by the
// vertices inserted before them, so they count as moved when their differences match.
enum class range_upload_content : std::uint8_t {
    records,
    indices,
};

// The bytes of the runs `current` writes over `previous` that hold content found
// at another offset of `previous`, in windows of one block. Runs shorter than a
// block are not searched, so the count errs low.
inline std::uint64_t count_shifted_bytes(
    std::span<const std::byte> previous,
    std::span<const std::byte> current,
    range_upload_content content) {
    constexpr std::size_t window = range_upload_block / sizeof(std::uint32_t);
    constexpr std::uint64_t base = 0x100000001B3ULL;
    if (previous.size() < range_upload_block || current.size() < range_upload_block) {
        return 0U;
    }
    const auto words_of = [content](std::span<const std::byte> bytes) {
        std::vector<std::uint32_t> words(bytes.size() / sizeof(std::uint32_t));
        std::memcpy(words.data(), bytes.data(), words.size() * sizeof(std::uint32_t));
        if (content == range_upload_content::indices) {
            for (std::size_t word = words.size() - 1U; word > 0U; --word) {
                words[word] -= words[word - 1U];
            }
            words[0] = 0U;
        }
        return words;
    };
    const std::vector<std::uint32_t> before = words_of(previous);
    const std::vector<std::uint32_t> after = words_of(current);
    const auto hash_of = [](const std::uint32_t* words) {
        std::uint64_t hash = 0U;
        for (std::size_t word = 0U; word < window; ++word) {
            hash = hash * base + words[word];
        }
        return hash;
    };
    std::uint64_t base_of_window = 1U;
    for (std::size_t word = 0U; word < window; ++word) {
        base_of_window *= base;
    }
    std::unordered_map<std::uint64_t, std::size_t> blocks;
    blocks.reserve(before.size() / window);
    for (std::size_t word = 0U; word + window <= before.size(); word += window) {
        blocks.try_emplace(hash_of(before.data() + word), word);
    }
    std::uint64_t shifted = 0U;
    write_changed_ranges(previous, current, [&](std::size_t offset, const std::byte*, std::size_t size) {
        const std::size_t end = (offset + size) / sizeof(std::uint32_t);
        std::size_t word = offset / sizeof(std::uint32_t);
        while (word + window <= end) {
            std::uint64_t hash = hash_of(after.data() + word);
            bool found = false;
            while (true) {
                const auto block = blocks.find(hash);
                if (block != blocks.end() && block->second != word &&
                    std::equal(after.data() + word, after.data() + word + window,
                        before.data() + block->second)) {
                    std::size_t length = window;
                    while (word + length < end && block->second + length < before.size() &&
                        after[word + length] == before[block->second + length]) {
                        ++length;
                    }
                    shifted += length * sizeof(std::uint32_t);
                    word += length;
                    found = true;
                    break;
                }
                if (word + window >= end) {
                    break;
                }
                hash = hash * base + after[word + window] - after[word] * base_of_window;
                ++word;
            }
            if (!found) {
                break;
            }
        }
    });
    return shifted;
}

// What a GPU buffer holds from offset zero.
// For small buffers (<= 64 KB) or when upload shift counters are active, keeps an exact
// byte copy for byte-granular diffing. For large uncounted buffers (> 64 KB), switches to
// 2 KB page hashes (256x lower CPU RAM and zero shadow memcpy) while preserving exact
// unchanged-page elision and coalesced dirty-page uploads.
class range_upload_mirror final {
public:
    static constexpr std::size_t exact_mirror_limit_bytes = 65536U;
    static constexpr std::size_t page_hash_chunk_bytes = 2048U;

    // The buffer was replaced or destroyed: the next upload writes everything.
    void invalidate() noexcept {
        valid_ = false;
        hash_mode_ = false;
    }

    // Releases CPU heap memory held by the mirror and invalidates its state.
    void trim() noexcept {
        valid_ = false;
        hash_mode_ = false;
        hashed_byte_size_ = 0U;
        std::vector<std::byte>().swap(bytes_);
        std::vector<std::uint64_t>().swap(page_hashes_);
    }

    bool valid() const noexcept {
        return valid_;
    }

    // The heap bytes of the copy/hashes the mirror keeps.
    std::uint64_t memory_bytes() const noexcept {
        return static_cast<std::uint64_t>(
            bytes_.capacity() + page_hashes_.capacity() * sizeof(std::uint64_t));
    }

    // Makes the buffer hold `bytes` from offset zero through
    // write(offset, data, size). Returns the bytes written. With counters it also
    // finds what of those bytes only moved, which costs more than the upload.
    template<typename Write>
    std::uint64_t upload(
        std::span<const std::byte> bytes,
        Write&& write,
        range_upload_counters* counters = nullptr,
        range_upload_content content = range_upload_content::records) {
        if (counters == nullptr) {
            if (bytes.size() > exact_mirror_limit_bytes) {
                return write_page_hashed(bytes, write);
            }
            return write_page(bytes, write);
        }
        using clock = std::chrono::steady_clock;
        const auto nanoseconds = [](clock::duration time) {
            return static_cast<std::uint64_t>(
                std::chrono::duration_cast<std::chrono::nanoseconds>(time).count());
        };
        const auto counting = clock::now();
        const std::uint64_t moved = (valid_ && !hash_mode_)
            ? count_shifted_bytes(std::span<const std::byte>(bytes_), bytes, content)
            : 0U;
        const auto writing = clock::now();
        const std::uint64_t written = write_page(bytes, write);
        const std::uint64_t write_time = nanoseconds(clock::now() - writing);
        counters->counting_nanoseconds += nanoseconds(writing - counting);
        counters->uploaded_bytes += written;
        counters->upload_nanoseconds += write_time;
        if (written != 0U) {
            const std::uint64_t shifted = std::min(moved, written);
            counters->shifted_bytes += shifted;
            counters->shifted_nanoseconds += static_cast<std::uint64_t>(
                static_cast<double>(write_time) * static_cast<double>(shifted) /
                static_cast<double>(written));
        }
        return written;
    }

    // The CPU memory the mirror holds.
    std::size_t capacity_bytes() const noexcept {
        return bytes_.capacity() + page_hashes_.capacity() * sizeof(std::uint64_t);
    }

private:
    static std::uint64_t hash_chunk(const std::byte* data, std::size_t size) noexcept {
        std::uint64_t h0 = 0x9E3779B97F4A7C15ULL ^ static_cast<std::uint64_t>(size);
        std::uint64_t h1 = 0xBF58476D1CE4E5B9ULL;
        std::size_t i = 0U;
        while (i + 16U <= size) {
            std::uint64_t w0 = 0U;
            std::uint64_t w1 = 0U;
            std::memcpy(&w0, data + i, sizeof(w0));
            std::memcpy(&w1, data + i + 8U, sizeof(w1));
            h0 = (h0 ^ w0) * 0x94D049BB133111EBULL;
            h1 = (h1 ^ w1) * 0xBF58476D1CE4E5B9ULL;
            i += 16U;
        }
        while (i + 8U <= size) {
            std::uint64_t w = 0U;
            std::memcpy(&w, data + i, sizeof(w));
            h0 = (h0 ^ w) * 0x94D049BB133111EBULL;
            i += 8U;
        }
        if (i < size) {
            std::uint64_t tail = 0U;
            std::memcpy(&tail, data + i, size - i);
            h1 = (h1 ^ tail) * 0xBF58476D1CE4E5B9ULL;
        }
        std::uint64_t h = h0 ^ (h1 >> 31U) ^ (h1 << 33U);
        h ^= h >> 33U;
        h *= 0xFF51AFD7ED558CCDULL;
        h ^= h >> 33U;
        h *= 0xC4CEB9FE1A85EC53ULL;
        h ^= h >> 33U;
        return h;
    }

    template<typename Write>
    std::uint64_t write_page_hashed(std::span<const std::byte> bytes, Write& write) {
        if (!bytes_.empty() || bytes_.capacity() != 0U) {
            std::vector<std::byte>().swap(bytes_);
        }
        const std::size_t page_count =
            (bytes.size() + page_hash_chunk_bytes - 1U) / page_hash_chunk_bytes;
        const bool had_hashes = valid_ && hash_mode_;
        const std::size_t old_page_count = had_hashes ? page_hashes_.size() : 0U;
        const std::size_t old_size = had_hashes ? hashed_byte_size_ : 0U;
        try {
            if (page_hashes_.size() < page_count) {
                page_hashes_.resize(page_count, 0U);
            }
        } catch (const std::bad_alloc&) {
            valid_ = false;
            hash_mode_ = false;
            if (!bytes.empty()) {
                write(std::size_t{0U}, bytes.data(), bytes.size());
            }
            return bytes.size();
        }
        std::uint64_t uploaded = 0U;
        std::size_t dirty_begin = 0U;
        bool in_dirty = false;
        for (std::size_t page = 0U; page < page_count; ++page) {
            const std::size_t offset = page * page_hash_chunk_bytes;
            const std::size_t chunk_len = std::min(page_hash_chunk_bytes, bytes.size() - offset);
            const std::uint64_t h = hash_chunk(bytes.data() + offset, chunk_len);
            const bool old_full_match = had_hashes && page < old_page_count &&
                (offset + chunk_len <= old_size) &&
                (page + 1U < old_page_count || offset + chunk_len == old_size) &&
                page_hashes_[page] == h;
            page_hashes_[page] = h;
            if (!old_full_match) {
                if (!in_dirty) {
                    dirty_begin = offset;
                    in_dirty = true;
                }
            } else if (in_dirty) {
                const std::size_t span_bytes = offset - dirty_begin;
                write(dirty_begin, bytes.data() + dirty_begin, span_bytes);
                uploaded += span_bytes;
                in_dirty = false;
            }
        }
        if (in_dirty) {
            const std::size_t span_bytes = bytes.size() - dirty_begin;
            write(dirty_begin, bytes.data() + dirty_begin, span_bytes);
            uploaded += span_bytes;
        }
        page_hashes_.resize(page_count);
        hashed_byte_size_ = bytes.size();
        valid_ = true;
        hash_mode_ = true;
        return uploaded;
    }

    template<typename Write>
    std::uint64_t write_page(std::span<const std::byte> bytes, Write& write) {
        if (!page_hashes_.empty() || page_hashes_.capacity() != 0U) {
            std::vector<std::uint64_t>().swap(page_hashes_);
        }
        const std::size_t common = (valid_ && !hash_mode_) ? std::min(bytes_.size(), bytes.size()) : 0U;
        try {
            bytes_.resize(bytes.size());
        } catch (const std::bad_alloc&) {
            valid_ = false;
            hash_mode_ = false;
            if (!bytes.empty()) {
                write(std::size_t{0U}, bytes.data(), bytes.size());
            }
            return bytes.size();
        }
        valid_ = true;
        hash_mode_ = false;
        hashed_byte_size_ = 0U;
        return write_changed_ranges(
            std::span<const std::byte>(bytes_.data(), common),
            bytes,
            [&](std::size_t offset, const std::byte* data, std::size_t size) {
                write(offset, data, size);
                std::memcpy(bytes_.data() + offset, data, size);
            });
    }

    std::vector<std::byte> bytes_;
    std::vector<std::uint64_t> page_hashes_;
    std::size_t hashed_byte_size_ = 0U;
    bool valid_ = false;
    bool hash_mode_ = false;
};

} // namespace progpu::native
