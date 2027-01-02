#include "progpu_native_browser_bridge.h"

#include "progpu_native.h"

#include <webgpu.h>

#include <algorithm>
#include <cstddef>
#include <cstdint>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <vector>

#if defined(__EMSCRIPTEN__) && !defined(PROGPU_NATIVE_BROWSER_BRIDGE_EXTERNAL_JS)
#include <emscripten/em_js.h>
EM_JS(int, progpu_browser_submit_packet, (uint32_t target_id, const uint8_t* data, size_t length), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (!bridge || typeof bridge.submitPacket !== 'function') {
        return 0;
    }
    return bridge.submitPacket(target_id >>> 0, data >>> 0, length >>> 0, HEAPU8) ? 1 : 0;
});
EM_JS(int, progpu_browser_write_buffer, (uint32_t handle, uint32_t offset_lo, uint32_t offset_hi, const uint8_t* data, size_t size), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (!bridge || typeof bridge.writeBuffer !== 'function') {
        return 0;
    }
    var offset = (offset_lo >>> 0) + (offset_hi >>> 0) * 0x100000000;
    return bridge.writeBuffer(handle >>> 0, offset, data >>> 0, size >>> 0, HEAPU8) ? 1 : 0;
});
EM_JS(int, progpu_browser_js_is_ready, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.isReady === 'function' && bridge.isReady()) ? 1 : 0;
});
EM_JS(uint32_t, progpu_browser_js_preferred_format, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    if (bridge && typeof bridge.preferredFormat === 'function') {
        return bridge.preferredFormat() >>> 0;
    }
    return 2; // PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM
});
EM_JS(uint32_t, progpu_browser_js_max_texture_dim_2d, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxTextureDimension2D === 'function')
        ? (bridge.maxTextureDimension2D() >>> 0) : 8192;
});
EM_JS(uint32_t, progpu_browser_js_max_buffer_mb, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxBufferSizeMB === 'function')
        ? (bridge.maxBufferSizeMB() >>> 0) : 256;
});
EM_JS(uint32_t, progpu_browser_js_max_storage_mb, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxStorageBindingMB === 'function')
        ? (bridge.maxStorageBindingMB() >>> 0) : 128;
});
EM_JS(uint32_t, progpu_browser_js_max_bind_groups, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.maxBindGroups === 'function')
        ? (bridge.maxBindGroups() >>> 0) : 4;
});
EM_JS(int, progpu_browser_js_supports_compute, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.supportsCompute === 'function')
        ? (bridge.supportsCompute() ? 1 : 0) : 1;
});
EM_JS(int, progpu_browser_js_supports_external_texture, (), {
    var bridge = globalThis.__ferrouiProGpuBridge;
    return (bridge && typeof bridge.supportsExternalTexture === 'function')
        ? (bridge.supportsExternalTexture() ? 1 : 0) : 0;
});
#elif defined(__EMSCRIPTEN__)
extern "C" {
int progpu_browser_submit_packet(uint32_t target_id, const uint8_t* data, size_t length);
int progpu_browser_write_buffer(
    uint32_t handle,
    uint32_t offset_lo,
    uint32_t offset_hi,
    const uint8_t* data,
    size_t size);
int progpu_browser_js_is_ready(void);
uint32_t progpu_browser_js_preferred_format(void);
uint32_t progpu_browser_js_max_texture_dim_2d(void);
uint32_t progpu_browser_js_max_buffer_mb(void);
uint32_t progpu_browser_js_max_storage_mb(void);
uint32_t progpu_browser_js_max_bind_groups(void);
int progpu_browser_js_supports_compute(void);
int progpu_browser_js_supports_external_texture(void);
}
#else
static int progpu_browser_submit_packet(
    uint32_t /*target_id*/,
    const uint8_t* /*data*/,
    size_t /*length*/) {
    return 1;
}
static int progpu_browser_write_buffer(
    uint32_t /*handle*/,
    uint32_t /*offset_lo*/,
    uint32_t /*offset_hi*/,
    const uint8_t* /*data*/,
    size_t /*size*/) {
    return 0;
}
static int progpu_browser_js_is_ready(void) { return 0; }
static uint32_t progpu_browser_js_preferred_format(void) {
    return PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
}
static uint32_t progpu_browser_js_max_texture_dim_2d(void) { return 8192U; }
static uint32_t progpu_browser_js_max_buffer_mb(void) { return 256U; }
static uint32_t progpu_browser_js_max_storage_mb(void) { return 128U; }
static uint32_t progpu_browser_js_max_bind_groups(void) { return 4U; }
static int progpu_browser_js_supports_compute(void) { return 1; }
static int progpu_browser_js_supports_external_texture(void) { return 0; }
#endif

namespace {

constexpr uint32_t kPgpuMagic = 0x55504750U; // "PGPU"
constexpr uint16_t kPgpuVersion = 1U;
constexpr uint16_t kPgpuFlagAsyncPipelines = 1U;
constexpr size_t kPacketHeaderSize = 16U;
constexpr size_t kCommandHeaderSize = 8U;
constexpr uint32_t kRenderPipelineFullMagic = 0x4C4C5546U; // "FULL"
constexpr size_t kPacketInitialCapacity = 262144U;
constexpr size_t kPacketShrinkThreshold = 1048576U;
constexpr uint32_t kPacketShrinkIdleFrames = 60U;

constexpr uint32_t kInstanceHandle = 1U;
constexpr uint32_t kDeviceHandle = 2U;
constexpr uint32_t kQueueHandle = 3U;
constexpr uint32_t kFirstDynamicHandle = 16U;

struct BufferMeta {
    uint64_t size = 0U;
    WGPUBufferUsage usage = 0U;
};

struct TextureMeta {
    uint32_t width = 0U;
    uint32_t height = 0U;
    uint32_t depth_or_array_layers = 1U;
    uint32_t mip_level_count = 1U;
    uint32_t sample_count = 1U;
    WGPUTextureDimension dimension = WGPUTextureDimension_2D;
    WGPUTextureFormat format = WGPUTextureFormat_Undefined;
};

struct HandleSlot {
    uint32_t ref_count = 0U;
    uint32_t queued_write_seq = 0U;
    uint8_t kind = 0U; // 0=generic, 1=buffer, 2=texture
    bool alive = false;
    bool committed_to_js = false;
    BufferMeta buffer{};
    TextureMeta texture{};
};

struct PacketBuffer {
    std::vector<uint8_t> storage;
    size_t len = 0U;

    void reserve_initial(size_t cap) {
        if (storage.size() < cap) {
            storage.resize(cap);
        }
    }

    inline void ensure(size_t extra) {
        if (extra > std::numeric_limits<size_t>::max() - len) {
            std::abort();
        }
        const size_t needed = len + extra;
        if (needed > storage.size()) {
            size_t next = storage.empty() ? 262144U : (storage.size() <= std::numeric_limits<size_t>::max() / 2U ? storage.size() * 2U : needed);
            while (next < needed) {
                if (next < (16U * 1024U * 1024U)) {
                    next *= 2U;
                } else if (needed <= std::numeric_limits<size_t>::max() - 1048576U) {
                    next = needed + 1048576U;
                } else {
                    next = needed;
                }
            }
            storage.resize(next);
        }
    }

    inline uint8_t* data() noexcept { return storage.data(); }
    inline const uint8_t* data() const noexcept { return storage.data(); }
    inline size_t size() const noexcept { return len; }
    inline void set_size(size_t new_len) {
        if (new_len > storage.size()) {
            ensure(new_len - len);
        }
        len = new_len;
    }
    inline void append_zeroes(size_t count) {
        if (count == 0U) {
            return;
        }
        ensure(count);
        std::memset(storage.data() + len, 0, count);
        len += count;
    }
};

struct RenderShadowState {
    uint32_t handle = 0U;
    uint32_t pipeline = 0U;
    uint32_t ibuf = 0U;
    uint32_t ifmt = 0U;
    uint64_t ioff = 0U;
    uint64_t isize = 0U;
    bool has_scissor = false;
    uint32_t sx = 0U, sy = 0U, sw = 0U, sh = 0U;
    bool has_viewport = false;
    float vx = 0.0F, vy = 0.0F, vw = 0.0F, vh = 0.0F, vmin = 0.0F, vmax = 0.0F;
    uint32_t vbuf[8U] = {};
    uint64_t voff[8U] = {};
    uint64_t vsize[8U] = {};
    uint32_t bg[4U] = {};
    uint32_t bg_dyn_count[4U] = {};
    uint32_t bg_dyn[4U][4U] = {};

    void reset(uint32_t new_handle = 0U) noexcept {
        handle = new_handle;
        pipeline = 0U;
        ibuf = 0U;
        ifmt = 0U;
        ioff = 0U;
        isize = 0U;
        has_scissor = false;
        has_viewport = false;
        std::memset(vbuf, 0, sizeof(vbuf));
        std::memset(bg, 0, sizeof(bg));
        std::memset(bg_dyn_count, 0, sizeof(bg_dyn_count));
    }

    bool dedup_pipeline(uint32_t pass_h, uint32_t pipe_h) noexcept {
        if (pass_h != handle || pass_h == 0U) {
            return false;
        }
        if (pipeline == pipe_h && pipe_h != 0U) {
            return true;
        }
        pipeline = pipe_h;
        return false;
    }

    bool dedup_bind_group(
        uint32_t pass_h,
        uint32_t group_index,
        uint32_t group_h,
        size_t dyn_count,
        uint32_t const* dyn_offsets) noexcept {
        if (pass_h != handle || pass_h == 0U || group_index >= 4U) {
            return false;
        }
        if (dyn_count > 4U) {
            bg[group_index] = 0U;
            return false;
        }
        if (bg[group_index] == group_h &&
            group_h != 0U &&
            bg_dyn_count[group_index] == dyn_count &&
            (dyn_count == 0U ||
             std::memcmp(bg_dyn[group_index], dyn_offsets, dyn_count * sizeof(uint32_t)) == 0)) {
            return true;
        }
        bg[group_index] = group_h;
        bg_dyn_count[group_index] = static_cast<uint32_t>(dyn_count);
        if (dyn_count != 0U) {
            std::memcpy(bg_dyn[group_index], dyn_offsets, dyn_count * sizeof(uint32_t));
        }
        return false;
    }

    bool dedup_vbuf(uint32_t pass_h, uint32_t slot, uint32_t buf_h, uint64_t off, uint64_t sz) noexcept {
        if (pass_h != handle || pass_h == 0U || slot >= 8U) {
            return false;
        }
        if (vbuf[slot] == buf_h && buf_h != 0U && voff[slot] == off && vsize[slot] == sz) {
            return true;
        }
        vbuf[slot] = buf_h;
        voff[slot] = off;
        vsize[slot] = sz;
        return false;
    }

    bool dedup_ibuf(uint32_t pass_h, uint32_t buf_h, uint32_t fmt, uint64_t off, uint64_t sz) noexcept {
        if (pass_h != handle || pass_h == 0U) {
            return false;
        }
        if (ibuf == buf_h && buf_h != 0U && ifmt == fmt && ioff == off && isize == sz) {
            return true;
        }
        ibuf = buf_h;
        ifmt = fmt;
        ioff = off;
        isize = sz;
        return false;
    }

    bool dedup_scissor(uint32_t pass_h, uint32_t x, uint32_t y, uint32_t w, uint32_t h) noexcept {
        if (pass_h != handle || pass_h == 0U) {
            return false;
        }
        if (has_scissor && sx == x && sy == y && sw == w && sh == h) {
            return true;
        }
        has_scissor = true;
        sx = x;
        sy = y;
        sw = w;
        sh = h;
        return false;
    }

    bool dedup_viewport(
        uint32_t pass_h,
        float x, float y, float w, float h, float min_d, float max_d) noexcept {
        if (pass_h != handle || pass_h == 0U) {
            return false;
        }
        if (has_viewport && vx == x && vy == y && vw == w && vh == h && vmin == min_d && vmax == max_d) {
            return true;
        }
        has_viewport = true;
        vx = x;
        vy = y;
        vw = w;
        vh = h;
        vmin = min_d;
        vmax = max_d;
        return false;
    }
};

struct BridgeState {
    uint32_t active_target_id = 0U;
    uint32_t command_count = 0U;
    uint32_t packet_seq = 1U;
    uint64_t reset_generation = 0U;
    uint32_t oversized_packet_frames = 0U;
    bool async_pipelines = false;
    bool in_frame = false;
    bool packet_has_submit = false;
    progpu_browser_submit_packet_fn custom_sink = nullptr;
    PacketBuffer packet;
    std::vector<HandleSlot> slots;
    std::vector<uint32_t> free_handles;
    std::vector<uint32_t> pending_commit_handles;
    RenderShadowState render_pass_shadow;
    RenderShadowState bundle_shadow;
    RenderShadowState compute_pass_shadow;

    uint32_t max_texture_dimension_2d = 8192U;
    uint64_t max_buffer_size = 256ULL * 1024ULL * 1024ULL;
    uint64_t max_storage_buffer_binding_size = 128ULL * 1024ULL * 1024ULL;
    uint32_t max_bind_groups = 4U;
    int supports_compute_override = -1;
    int supports_external_texture_override = -1;

    BridgeState() {
        packet.reserve_initial(kPacketInitialCapacity);
        slots.resize(kFirstDynamicHandle);
        free_handles.reserve(256U);
        pending_commit_handles.reserve(256U);
        reset_packet();
    }

    void reset_packet() {
        const size_t prev_len = packet.size();
        if (packet.storage.size() > kPacketShrinkThreshold) {
            if (prev_len <= kPacketInitialCapacity) {
                if (++oversized_packet_frames >= kPacketShrinkIdleFrames) {
                    std::vector<uint8_t>(kPacketInitialCapacity).swap(packet.storage);
                    oversized_packet_frames = 0U;
                }
            } else {
                oversized_packet_frames = 0U;
            }
        } else {
            oversized_packet_frames = 0U;
        }
        packet.set_size(kPacketHeaderSize);
        std::memset(packet.data(), 0, kPacketHeaderSize);
        command_count = 0U;
        packet_has_submit = false;
        render_pass_shadow.reset();
        bundle_shadow.reset();
        compute_pass_shadow.reset();
        ++packet_seq;
        if (packet_seq == 0U) {
            packet_seq = 1U;
            for (auto& slot : slots) {
                slot.queued_write_seq = 0U;
            }
        }
    }
};

BridgeState& bridge() {
#if defined(__EMSCRIPTEN_PTHREADS__) || !defined(__EMSCRIPTEN__)
    thread_local BridgeState state;
#else
    static BridgeState state;
#endif
    return state;
}

template<typename T>
inline T to_handle_ptr(uint32_t h) noexcept {
    return reinterpret_cast<T>(static_cast<uintptr_t>(h));
}

template<typename T>
inline uint32_t from_handle_ptr(T p) noexcept {
    return static_cast<uint32_t>(reinterpret_cast<uintptr_t>(p));
}

inline size_t align8(size_t n) noexcept {
    return (n + 7U) & ~size_t{7U};
}

inline size_t align4(size_t n) noexcept {
    return (n + 3U) & ~size_t{3U};
}

inline size_t string_view_len(WGPUStringView sv) noexcept {
    if (sv.data == nullptr) {
        return 0U;
    }
    if (sv.length == WGPU_STRLEN) {
        return std::strlen(sv.data);
    }
    return sv.length;
}

inline void write_u16_at(PacketBuffer& buf, size_t off, uint16_t v) noexcept {
    std::memcpy(buf.data() + off, &v, sizeof(v));
}

inline void write_u32_at(PacketBuffer& buf, size_t off, uint32_t v) noexcept {
    std::memcpy(buf.data() + off, &v, sizeof(v));
}

inline void append_u32(PacketBuffer& buf, uint32_t v) {
    buf.ensure(sizeof(v));
    std::memcpy(buf.data() + buf.len, &v, sizeof(v));
    buf.len += sizeof(v);
}

inline void append_i32(PacketBuffer& buf, int32_t v) {
    buf.ensure(sizeof(v));
    std::memcpy(buf.data() + buf.len, &v, sizeof(v));
    buf.len += sizeof(v);
}

inline void append_u64(PacketBuffer& buf, uint64_t v) {
    buf.ensure(sizeof(v));
    std::memcpy(buf.data() + buf.len, &v, sizeof(v));
    buf.len += sizeof(v);
}

inline void append_f32(PacketBuffer& buf, float v) {
    buf.ensure(sizeof(v));
    std::memcpy(buf.data() + buf.len, &v, sizeof(v));
    buf.len += sizeof(v);
}

inline void append_f64(PacketBuffer& buf, double v) {
    buf.ensure(sizeof(v));
    std::memcpy(buf.data() + buf.len, &v, sizeof(v));
    buf.len += sizeof(v);
}

inline void append_bytes(PacketBuffer& buf, const void* data, size_t len) {
    if (len == 0U || data == nullptr) {
        return;
    }
    buf.ensure(len);
    std::memcpy(buf.data() + buf.len, data, len);
    buf.len += len;
}

inline void append_string_padded4(PacketBuffer& buf, WGPUStringView sv) {
    const size_t len = string_view_len(sv);
    append_u32(buf, static_cast<uint32_t>(len));
    if (len != 0U) {
        append_bytes(buf, sv.data, len);
        const size_t padded = align4(len);
        if (padded > len) {
            buf.append_zeroes(padded - len);
        }
    }
}

class CommandWriter final {
public:
    explicit CommandWriter(uint16_t opcode, uint16_t flags = 0U)
        : buf_(bridge().packet), start_(buf_.size()) {
        buf_.ensure(kCommandHeaderSize);
        std::memset(buf_.data() + start_, 0, kCommandHeaderSize);
        buf_.len += kCommandHeaderSize;
        write_u16_at(buf_, start_, opcode);
        write_u16_at(buf_, start_ + 2U, flags);
    }

    ~CommandWriter() {
        const size_t cmd_len = buf_.size() - start_;
        write_u32_at(buf_, start_ + 4U, static_cast<uint32_t>(cmd_len));
        const size_t aligned = align8(buf_.size());
        if (aligned > buf_.size()) {
            buf_.append_zeroes(aligned - buf_.size());
        }
        ++bridge().command_count;
    }

    PacketBuffer& buf() noexcept { return buf_; }

private:
    PacketBuffer& buf_;
    size_t start_;
};

inline HandleSlot* find_slot(BridgeState& st, uint32_t h) noexcept {
    if (h < kFirstDynamicHandle || h >= st.slots.size()) {
        return nullptr;
    }
    HandleSlot& slot = st.slots[h];
    return slot.alive ? &slot : nullptr;
}

uint32_t alloc_handle(uint8_t kind = 0U) {
    auto& st = bridge();
    uint32_t h = 0U;
    if (!st.free_handles.empty()) {
        h = st.free_handles.back();
        st.free_handles.pop_back();
    } else {
        h = static_cast<uint32_t>(st.slots.size());
        st.slots.emplace_back();
    }
    HandleSlot& slot = st.slots[h];
    slot.ref_count = 1U;
    slot.queued_write_seq = 0U;
    slot.kind = kind;
    slot.alive = true;
    slot.committed_to_js = false;
    slot.buffer = BufferMeta{};
    slot.texture = TextureMeta{};
    st.pending_commit_handles.push_back(h);
    return h;
}

void add_ref_handle(uint32_t h) {
    if (HandleSlot* slot = find_slot(bridge(), h)) {
        if (slot->ref_count < std::numeric_limits<uint32_t>::max()) {
            ++slot->ref_count;
        }
    }
}

void release_handle(uint32_t h) {
    auto& st = bridge();
    HandleSlot* slot = find_slot(st, h);
    if (slot == nullptr) {
        return;
    }
    if (slot->ref_count == std::numeric_limits<uint32_t>::max()) {
        return;
    }
    if (slot->ref_count > 1U) {
        --slot->ref_count;
        return;
    }
    slot->ref_count = 0U;
    slot->alive = false;
    slot->committed_to_js = false;
    slot->kind = 0U;
    st.free_handles.push_back(h);
    CommandWriter cmd(20U); // ReleaseResource
    append_u32(cmd.buf(), h);
}

void append_texel_copy_texture(PacketBuffer& buf, const WGPUTexelCopyTextureInfo& info) {
    append_u32(buf, from_handle_ptr(info.texture));
    append_u32(buf, info.mipLevel);
    append_u32(buf, info.origin.x);
    append_u32(buf, info.origin.y);
    append_u32(buf, info.origin.z);
    append_u32(buf, static_cast<uint32_t>(info.aspect));
}

void append_texel_copy_buffer(PacketBuffer& buf, const WGPUTexelCopyBufferInfo& info) {
    append_u32(buf, from_handle_ptr(info.buffer));
    append_u32(buf, 0U);
    append_u64(buf, info.layout.offset);
    append_u32(buf, info.layout.bytesPerRow);
    append_u32(buf, info.layout.rowsPerImage);
}

void append_extent3d(PacketBuffer& buf, const WGPUExtent3D& e) {
    append_u32(buf, e.width);
    append_u32(buf, e.height);
    append_u32(buf, e.depthOrArrayLayers);
}

int flush_packet(uint32_t target_id) {
    auto& st = bridge();
    if (st.command_count == 0U) {
        return 1;
    }
    const uint32_t total_len = static_cast<uint32_t>(st.packet.size());
    write_u32_at(st.packet, 0U, kPgpuMagic);
    write_u16_at(st.packet, 4U, kPgpuVersion);
    write_u16_at(st.packet, 6U, st.async_pipelines ? kPgpuFlagAsyncPipelines : 0U);
    write_u32_at(st.packet, 8U, total_len);
    write_u32_at(st.packet, 12U, st.command_count);
    const uint32_t effective_target = target_id != 0U ? target_id : st.active_target_id;
    const int ok = st.custom_sink != nullptr
        ? st.custom_sink(effective_target, st.packet.data(), st.packet.size())
        : progpu_browser_submit_packet(effective_target, st.packet.data(), st.packet.size());
    if (ok != 0) {
        for (const uint32_t h : st.pending_commit_handles) {
            if (h < st.slots.size() && st.slots[h].alive) {
                st.slots[h].committed_to_js = true;
            }
        }
    }
    st.pending_commit_handles.clear();
    st.reset_packet();
    return ok;
}

} // namespace

extern "C" {

uintptr_t progpu_native_browser_bridge_instance(void) {
    return static_cast<uintptr_t>(kInstanceHandle);
}

uintptr_t progpu_native_browser_bridge_device(void) {
    return static_cast<uintptr_t>(kDeviceHandle);
}

uintptr_t progpu_native_browser_bridge_queue(void) {
    return static_cast<uintptr_t>(kQueueHandle);
}

void progpu_native_browser_bridge_set_limits(
    uint32_t max_texture_dimension_2d,
    uint64_t max_buffer_size,
    uint64_t max_storage_buffer_binding_size,
    uint32_t max_bind_groups) {
    auto& st = bridge();
    if (max_texture_dimension_2d != 0U) {
        st.max_texture_dimension_2d = max_texture_dimension_2d;
    }
    if (max_buffer_size != 0U) {
        st.max_buffer_size = max_buffer_size;
    }
    if (max_storage_buffer_binding_size != 0U) {
        st.max_storage_buffer_binding_size = max_storage_buffer_binding_size;
    }
    if (max_bind_groups != 0U) {
        st.max_bind_groups = max_bind_groups;
    }
}

void progpu_native_browser_bridge_set_target(uint32_t target_id) {
    bridge().active_target_id = target_id;
}

void progpu_native_browser_bridge_set_submit_sink(progpu_browser_submit_packet_fn sink) {
    bridge().custom_sink = sink;
}

int progpu_native_browser_bridge_begin_frame(
    uint32_t target_id,
    uint32_t width,
    uint32_t height,
    uint32_t native_format,
    uintptr_t* out_texture,
    uintptr_t* out_view) {
    if (out_texture == nullptr || out_view == nullptr || width == 0U || height == 0U) {
        return 0;
    }
    auto& st = bridge();
    st.active_target_id = target_id;
    st.in_frame = true;
    const WGPUTextureFormat fmt = native_format == PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM
        ? WGPUTextureFormat_BGRA8Unorm
        : WGPUTextureFormat_RGBA8Unorm;
    const uint32_t tex_h = alloc_handle(2U);
    st.slots[tex_h].texture = TextureMeta{width, height, 1U, 1U, 1U, WGPUTextureDimension_2D, fmt};
    {
        CommandWriter cmd(26U); // CreateSurfaceTexture
        append_u32(cmd.buf(), tex_h);
        append_u32(cmd.buf(), target_id);
        append_u32(cmd.buf(), width);
        append_u32(cmd.buf(), height);
    }
    const uint32_t view_h = alloc_handle(0U);
    {
        CommandWriter cmd(12U); // CreateTextureView
        append_u32(cmd.buf(), view_h);
        append_u32(cmd.buf(), tex_h);
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUTextureFormat_Undefined));
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUTextureViewDimension_Undefined));
        append_u32(cmd.buf(), 0U);
        append_u32(cmd.buf(), WGPU_MIP_LEVEL_COUNT_UNDEFINED);
        append_u32(cmd.buf(), 0U);
        append_u32(cmd.buf(), WGPU_ARRAY_LAYER_COUNT_UNDEFINED);
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUTextureAspect_All));
    }
    *out_texture = static_cast<uintptr_t>(tex_h);
    *out_view = static_cast<uintptr_t>(view_h);
    return 1;
}

void progpu_native_browser_bridge_end_frame(
    uint32_t target_id,
    uintptr_t texture,
    uintptr_t view) {
    if (view != 0U) {
        release_handle(static_cast<uint32_t>(view));
    }
    if (texture != 0U) {
        release_handle(static_cast<uint32_t>(texture));
    }
    bridge().in_frame = false;
    (void)flush_packet(target_id);
}

int progpu_native_browser_bridge_flush(uint32_t target_id) {
    return flush_packet(target_id);
}

void progpu_native_browser_bridge_set_async_pipelines(int enabled) {
    auto& st = bridge();
    const bool next = enabled != 0;
    if (st.async_pipelines == next) {
        return;
    }
    if (st.command_count != 0U) {
        (void)flush_packet(st.active_target_id);
    }
    st.async_pipelines = next;
}

void progpu_native_browser_bridge_reset(void) {
    auto& st = bridge();
    ++st.reset_generation;
    st.async_pipelines = false;
    st.in_frame = false;
    st.slots.clear();
    st.slots.resize(kFirstDynamicHandle);
    st.free_handles.clear();
    st.pending_commit_handles.clear();
    st.reset_packet();
    st.supports_compute_override = -1;
    st.supports_external_texture_override = -1;
}

uint64_t progpu_native_browser_bridge_generation(void) {
    return bridge().reset_generation;
}

int progpu_native_browser_bridge_is_ready(void) {
    return progpu_browser_js_is_ready();
}

uint32_t progpu_native_browser_bridge_preferred_format(void) {
    return progpu_browser_js_preferred_format();
}

void progpu_native_browser_bridge_sync_limits(void) {
    const uint32_t max_dim = progpu_browser_js_max_texture_dim_2d();
    const uint64_t max_buf = static_cast<uint64_t>(progpu_browser_js_max_buffer_mb()) * 1024ULL * 1024ULL;
    const uint64_t max_storage = static_cast<uint64_t>(progpu_browser_js_max_storage_mb()) * 1024ULL * 1024ULL;
    const uint32_t max_bg = progpu_browser_js_max_bind_groups();
    progpu_native_browser_bridge_set_limits(max_dim, max_buf, max_storage, max_bg);
}

void progpu_native_browser_bridge_set_supports_compute(int supported) {
    bridge().supports_compute_override = supported != 0 ? 1 : 0;
}

int progpu_native_browser_bridge_supports_compute(void) {
    const int override_val = bridge().supports_compute_override;
    if (override_val >= 0) {
        return override_val;
    }
    return progpu_browser_js_supports_compute();
}

int progpu_native_browser_bridge_copy_external_video_frame(
    uint32_t target_id,
    uintptr_t dst_texture,
    uint32_t frame_id,
    uint32_t width,
    uint32_t height,
    uint32_t flip_y) {
    if (dst_texture == 0U || frame_id == 0U || width == 0U || height == 0U) {
        return 0;
    }
    auto& st = bridge();
    st.active_target_id = target_id;
    {
        CommandWriter cmd(74U); // CopyExternalVideoFrame
        append_u32(cmd.buf(), static_cast<uint32_t>(dst_texture));
        append_u32(cmd.buf(), frame_id);
        append_u32(cmd.buf(), width);
        append_u32(cmd.buf(), height);
        append_u32(cmd.buf(), flip_y != 0U ? 1U : 0U);
    }
    return flush_packet(target_id);
}

void progpu_native_browser_bridge_set_supports_external_texture(int supported) {
    bridge().supports_external_texture_override = supported != 0 ? 1 : 0;
}

int progpu_native_browser_bridge_supports_external_texture(void) {
    const int override_val = bridge().supports_external_texture_override;
    if (override_val >= 0) {
        return override_val;
    }
    return progpu_browser_js_supports_external_texture();
}

int progpu_native_browser_bridge_import_external_video_frame(
    uintptr_t device,
    uint32_t frame_id,
    uint32_t external_texture_id,
    uint32_t color_space_flags) {
    if (device == 0U || frame_id == 0U || external_texture_id == 0U) {
        return 0;
    }
    const uint32_t color_space = color_space_flags & 0xFFU;
    if (color_space > PROGPU_BROWSER_EXTERNAL_VIDEO_COLOR_DISPLAY_P3) {
        return 0;
    }
    auto& st = bridge();
    uint32_t fallback_texture_handle = 0U;
    if (HandleSlot* existing = find_slot(st, external_texture_id)) {
        if (existing->kind == 2U) {
            fallback_texture_handle = external_texture_id;
        }
    } else if (external_texture_id >= kFirstDynamicHandle && external_texture_id < (1U << 20U)) {
        if (external_texture_id >= st.slots.size()) {
            st.slots.resize(static_cast<size_t>(external_texture_id) + 1U);
        }
        auto free_it = std::find(st.free_handles.begin(), st.free_handles.end(), external_texture_id);
        if (free_it != st.free_handles.end()) {
            st.free_handles.erase(free_it);
        }
        HandleSlot& slot = st.slots[external_texture_id];
        slot.ref_count = 1U;
        slot.queued_write_seq = 0U;
        slot.kind = 2U; // texture
        slot.alive = true;
        slot.committed_to_js = false;
        slot.buffer = BufferMeta{};
        slot.texture = TextureMeta{};
        slot.texture.dimension = WGPUTextureDimension_2D;
        slot.texture.format = WGPUTextureFormat_RGBA8Unorm;
        st.pending_commit_handles.push_back(external_texture_id);
    }
    {
        CommandWriter cmd(75U); // ImportExternalTexture (opcode 75)
        append_u32(cmd.buf(), frame_id);
        append_u32(cmd.buf(), external_texture_id);
        append_u32(cmd.buf(), color_space_flags);
        append_u32(cmd.buf(), fallback_texture_handle);
    }
    if (!st.in_frame) {
        return flush_packet(st.active_target_id);
    }
    return 1;
}

/* --- WebGPU C ABI implementations backed by the PGPU packet stream --- */

WGPUInstance wgpuCreateInstance(WGPUInstanceDescriptor const* /*descriptor*/) {
    return to_handle_ptr<WGPUInstance>(kInstanceHandle);
}

void wgpuInstanceAddRef(WGPUInstance /*instance*/) {}
void wgpuInstanceRelease(WGPUInstance /*instance*/) {}
void wgpuInstanceProcessEvents(WGPUInstance /*instance*/) {}

WGPUWaitStatus wgpuInstanceWaitAny(
    WGPUInstance /*instance*/,
    size_t /*futureCount*/,
    WGPUFutureWaitInfo* /*futures*/,
    uint64_t /*timeoutNS*/) {
    return WGPUWaitStatus_TimedOut;
}

void wgpuAdapterAddRef(WGPUAdapter /*adapter*/) {}
void wgpuAdapterRelease(WGPUAdapter /*adapter*/) {}
void wgpuDeviceAddRef(WGPUDevice /*device*/) {}
void wgpuDeviceRelease(WGPUDevice /*device*/) {}
void wgpuDevicePushErrorScope(WGPUDevice /*device*/, WGPUErrorFilter /*filter*/) {}
WGPUFuture wgpuDevicePopErrorScope(WGPUDevice /*device*/, WGPUPopErrorScopeCallbackInfo callbackInfo) {
    if (callbackInfo.callback != nullptr) {
        const WGPUStringView empty{nullptr, 0U};
        callbackInfo.callback(
            WGPUPopErrorScopeStatus_Success,
            WGPUErrorType_NoError,
            empty,
            callbackInfo.userdata1,
            callbackInfo.userdata2);
    }
    return WGPUFuture{0U};
}

WGPUQueue wgpuDeviceGetQueue(WGPUDevice /*device*/) {
    return to_handle_ptr<WGPUQueue>(kQueueHandle);
}

WGPUStatus wgpuDeviceGetLimits(WGPUDevice /*device*/, WGPULimits* limits) {
    if (limits == nullptr) {
        return WGPUStatus_Error;
    }
    const auto& st = bridge();
    const bool supports_compute = progpu_native_browser_bridge_supports_compute() != 0;
    std::memset(limits, 0, sizeof(*limits));
    limits->maxTextureDimension1D = st.max_texture_dimension_2d;
    limits->maxTextureDimension2D = st.max_texture_dimension_2d;
    limits->maxTextureDimension3D = supports_compute ? 2048U : 256U;
    limits->maxTextureArrayLayers = 256U;
    limits->maxBindGroups = st.max_bind_groups;
    limits->maxBindGroupsPlusVertexBuffers = 24U;
    limits->maxBindingsPerBindGroup = supports_compute ? 1000U : 64U;
    limits->maxDynamicUniformBuffersPerPipelineLayout = 8U;
    limits->maxDynamicStorageBuffersPerPipelineLayout = 4U;
    limits->maxSampledTexturesPerShaderStage = 16U;
    limits->maxSamplersPerShaderStage = 16U;
    limits->maxStorageBuffersPerShaderStage = 8U;
    limits->maxStorageTexturesPerShaderStage = supports_compute ? 4U : 0U;
    limits->maxUniformBuffersPerShaderStage = 12U;
    limits->maxUniformBufferBindingSize = supports_compute ? 65536U : 16384U;
    limits->maxStorageBufferBindingSize = st.max_storage_buffer_binding_size;
    limits->minUniformBufferOffsetAlignment = 256U;
    limits->minStorageBufferOffsetAlignment = 256U;
    limits->maxVertexBuffers = 8U;
    limits->maxBufferSize = st.max_buffer_size;
    limits->maxVertexAttributes = 16U;
    limits->maxVertexBufferArrayStride = 2048U;
    limits->maxInterStageShaderVariables = supports_compute ? 16U : 15U;
    limits->maxColorAttachments = supports_compute ? 8U : 4U;
    limits->maxColorAttachmentBytesPerSample = 32U;
    limits->maxComputeWorkgroupStorageSize = supports_compute ? 16384U : 0U;
    limits->maxComputeInvocationsPerWorkgroup = supports_compute ? 256U : 0U;
    limits->maxComputeWorkgroupSizeX = supports_compute ? 256U : 0U;
    limits->maxComputeWorkgroupSizeY = supports_compute ? 256U : 0U;
    limits->maxComputeWorkgroupSizeZ = supports_compute ? 64U : 0U;
    limits->maxComputeWorkgroupsPerDimension = supports_compute ? 65535U : 0U;
    return WGPUStatus_Success;
}

void wgpuQueueAddRef(WGPUQueue /*queue*/) {}
void wgpuQueueRelease(WGPUQueue /*queue*/) {}

WGPUFuture wgpuQueueOnSubmittedWorkDone(
    WGPUQueue /*queue*/,
    WGPUQueueWorkDoneCallbackInfo callbackInfo) {
    if (callbackInfo.callback != nullptr) {
        callbackInfo.callback(
            WGPUQueueWorkDoneStatus_Success,
            WGPUStringView{nullptr, 0U},
            callbackInfo.userdata1,
            callbackInfo.userdata2);
    }
    return WGPUFuture{1U};
}

void wgpuQueueWriteBuffer(
    WGPUQueue /*queue*/,
    WGPUBuffer buffer,
    uint64_t bufferOffset,
    void const* data,
    size_t size) {
    if (buffer == nullptr || size == 0U || data == nullptr) {
        return;
    }
    const uint32_t h = from_handle_ptr(buffer);
    auto& st = bridge();
    HandleSlot* slot = find_slot(st, h);
    if (st.custom_sink == nullptr &&
        !st.packet_has_submit &&
        slot != nullptr &&
        slot->committed_to_js &&
        slot->queued_write_seq != st.packet_seq) {
        const uint32_t off_lo = static_cast<uint32_t>(bufferOffset & 0xFFFFFFFFULL);
        const uint32_t off_hi = static_cast<uint32_t>(bufferOffset >> 32U);
        if (progpu_browser_write_buffer(
                h, off_lo, off_hi, static_cast<const uint8_t*>(data), size) != 0) {
            return;
        }
    }
    if (slot != nullptr) {
        slot->queued_write_seq = st.packet_seq;
    }
    CommandWriter cmd(71U); // QueueWriteBuffer
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), 0U);
    append_u64(cmd.buf(), bufferOffset);
    append_u32(cmd.buf(), static_cast<uint32_t>(size));
    append_u32(cmd.buf(), 0U);
    append_bytes(cmd.buf(), data, size);
}

void wgpuQueueWriteTexture(
    WGPUQueue /*queue*/,
    WGPUTexelCopyTextureInfo const* destination,
    void const* data,
    size_t dataSize,
    WGPUTexelCopyBufferLayout const* dataLayout,
    WGPUExtent3D const* writeSize) {
    if (destination == nullptr || data == nullptr || dataSize == 0U ||
        dataLayout == nullptr || writeSize == nullptr) {
        return;
    }
    CommandWriter cmd(72U); // QueueWriteTexture
    append_texel_copy_texture(cmd.buf(), *destination);
    append_u64(cmd.buf(), dataLayout->offset);
    append_u32(cmd.buf(), dataLayout->bytesPerRow);
    append_u32(cmd.buf(), dataLayout->rowsPerImage);
    append_extent3d(cmd.buf(), *writeSize);
    append_u32(cmd.buf(), static_cast<uint32_t>(dataSize));
    append_bytes(cmd.buf(), data, dataSize);
}

void wgpuQueueSubmit(
    WGPUQueue /*queue*/,
    size_t commandCount,
    WGPUCommandBuffer const* commands) {
    {
        CommandWriter cmd(70U); // Submit
        append_u32(cmd.buf(), static_cast<uint32_t>(commandCount));
        for (size_t i = 0U; i < commandCount; ++i) {
            append_u32(cmd.buf(), from_handle_ptr(commands[i]));
        }
    }
    auto& st = bridge();
    st.packet_has_submit = true;
    if (!st.in_frame) {
        (void)flush_packet(0U);
    }
}

WGPUBuffer wgpuDeviceCreateBuffer(
    WGPUDevice /*device*/,
    WGPUBufferDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(1U);
    bridge().slots[h].buffer = BufferMeta{descriptor->size, descriptor->usage};
    CommandWriter cmd(10U); // CreateBuffer
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), 0U);
    append_u64(cmd.buf(), descriptor->size);
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->usage));
    append_u32(cmd.buf(), descriptor->mappedAtCreation ? 1U : 0U);
    return to_handle_ptr<WGPUBuffer>(h);
}

void wgpuBufferAddRef(WGPUBuffer buffer) { add_ref_handle(from_handle_ptr(buffer)); }
void wgpuBufferRelease(WGPUBuffer buffer) { release_handle(from_handle_ptr(buffer)); }

void wgpuBufferDestroy(WGPUBuffer buffer) {
    const uint32_t h = from_handle_ptr(buffer);
    if (h < kFirstDynamicHandle) {
        return;
    }
    CommandWriter cmd(21U); // DestroyBuffer
    append_u32(cmd.buf(), h);
}

uint64_t wgpuBufferGetSize(WGPUBuffer buffer) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(buffer));
    return (slot != nullptr && slot->kind == 1U) ? slot->buffer.size : 0U;
}

WGPUBufferMapState wgpuBufferGetMapState(WGPUBuffer /*buffer*/) {
    return WGPUBufferMapState_Unmapped;
}

void const* wgpuBufferGetConstMappedRange(
    WGPUBuffer /*buffer*/,
    size_t /*offset*/,
    size_t /*size*/) {
    return nullptr;
}

WGPUFuture wgpuBufferMapAsync(
    WGPUBuffer /*buffer*/,
    WGPUMapMode /*mode*/,
    size_t /*offset*/,
    size_t /*size*/,
    WGPUBufferMapCallbackInfo callbackInfo) {
    if (callbackInfo.callback != nullptr) {
        callbackInfo.callback(
            WGPUMapAsyncStatus_Error,
            WGPUStringView{"Async buffer readback is not supported on the packet bridge", 58U},
            callbackInfo.userdata1,
            callbackInfo.userdata2);
    }
    return WGPUFuture{0U};
}

void wgpuBufferUnmap(WGPUBuffer buffer) {
    const uint32_t h = from_handle_ptr(buffer);
    if (h < kFirstDynamicHandle) {
        return;
    }
    CommandWriter cmd(73U); // BufferUnmap
    append_u32(cmd.buf(), h);
}

WGPUTexture wgpuDeviceCreateTexture(
    WGPUDevice /*device*/,
    WGPUTextureDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(2U);
    const WGPUTextureDimension dim = descriptor->dimension == WGPUTextureDimension_Undefined
        ? WGPUTextureDimension_2D
        : descriptor->dimension;
    const uint32_t mips = descriptor->mipLevelCount == 0U ? 1U : descriptor->mipLevelCount;
    const uint32_t samples = descriptor->sampleCount == 0U ? 1U : descriptor->sampleCount;
    const uint32_t depth = descriptor->size.depthOrArrayLayers == 0U ? 1U : descriptor->size.depthOrArrayLayers;
    bridge().slots[h].texture = TextureMeta{
        descriptor->size.width,
        descriptor->size.height,
        depth,
        mips,
        samples,
        dim,
        descriptor->format};
    CommandWriter cmd(11U); // CreateTexture
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->usage));
    append_u32(cmd.buf(), static_cast<uint32_t>(dim));
    append_u32(cmd.buf(), descriptor->size.width);
    append_u32(cmd.buf(), descriptor->size.height);
    append_u32(cmd.buf(), depth);
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->format));
    append_u32(cmd.buf(), mips);
    append_u32(cmd.buf(), samples);
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->viewFormatCount));
    append_u32(cmd.buf(), 0U);
    for (size_t i = 0U; i < descriptor->viewFormatCount; ++i) {
        append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->viewFormats[i]));
    }
    return to_handle_ptr<WGPUTexture>(h);
}

void wgpuTextureAddRef(WGPUTexture texture) { add_ref_handle(from_handle_ptr(texture)); }
void wgpuTextureRelease(WGPUTexture texture) { release_handle(from_handle_ptr(texture)); }

void wgpuTextureDestroy(WGPUTexture texture) {
    const uint32_t h = from_handle_ptr(texture);
    if (h < kFirstDynamicHandle) {
        return;
    }
    CommandWriter cmd(22U); // DestroyTexture
    append_u32(cmd.buf(), h);
}

uint32_t wgpuTextureGetWidth(WGPUTexture texture) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(texture));
    return (slot != nullptr && slot->kind == 2U) ? slot->texture.width : 0U;
}

uint32_t wgpuTextureGetHeight(WGPUTexture texture) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(texture));
    return (slot != nullptr && slot->kind == 2U) ? slot->texture.height : 0U;
}

uint32_t wgpuTextureGetDepthOrArrayLayers(WGPUTexture texture) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(texture));
    return (slot != nullptr && slot->kind == 2U) ? slot->texture.depth_or_array_layers : 1U;
}

uint32_t wgpuTextureGetMipLevelCount(WGPUTexture texture) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(texture));
    return (slot != nullptr && slot->kind == 2U) ? slot->texture.mip_level_count : 1U;
}

uint32_t wgpuTextureGetSampleCount(WGPUTexture texture) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(texture));
    return (slot != nullptr && slot->kind == 2U) ? slot->texture.sample_count : 1U;
}

WGPUTextureDimension wgpuTextureGetDimension(WGPUTexture texture) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(texture));
    return (slot != nullptr && slot->kind == 2U) ? slot->texture.dimension : WGPUTextureDimension_2D;
}

WGPUTextureFormat wgpuTextureGetFormat(WGPUTexture texture) {
    const HandleSlot* slot = find_slot(bridge(), from_handle_ptr(texture));
    return (slot != nullptr && slot->kind == 2U) ? slot->texture.format : WGPUTextureFormat_Undefined;
}

WGPUTextureView wgpuTextureCreateView(
    WGPUTexture texture,
    WGPUTextureViewDescriptor const* descriptor) {
    if (texture == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(12U); // CreateTextureView
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), from_handle_ptr(texture));
    if (descriptor != nullptr) {
        append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->format));
        append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->dimension));
        append_u32(cmd.buf(), descriptor->baseMipLevel);
        append_u32(cmd.buf(), descriptor->mipLevelCount);
        append_u32(cmd.buf(), descriptor->baseArrayLayer);
        append_u32(cmd.buf(), descriptor->arrayLayerCount);
        append_u32(cmd.buf(), static_cast<uint32_t>(
            descriptor->aspect == WGPUTextureAspect_Undefined ? WGPUTextureAspect_All : descriptor->aspect));
    } else {
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUTextureFormat_Undefined));
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUTextureViewDimension_Undefined));
        append_u32(cmd.buf(), 0U);
        append_u32(cmd.buf(), WGPU_MIP_LEVEL_COUNT_UNDEFINED);
        append_u32(cmd.buf(), 0U);
        append_u32(cmd.buf(), WGPU_ARRAY_LAYER_COUNT_UNDEFINED);
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUTextureAspect_All));
    }
    return to_handle_ptr<WGPUTextureView>(h);
}

void wgpuTextureViewAddRef(WGPUTextureView view) { add_ref_handle(from_handle_ptr(view)); }
void wgpuTextureViewRelease(WGPUTextureView view) { release_handle(from_handle_ptr(view)); }

WGPUSampler wgpuDeviceCreateSampler(
    WGPUDevice /*device*/,
    WGPUSamplerDescriptor const* descriptor) {
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(13U); // CreateSampler
    append_u32(cmd.buf(), h);
    if (descriptor != nullptr) {
        append_u32(cmd.buf(), static_cast<uint32_t>(
            descriptor->addressModeU == WGPUAddressMode_Undefined ? WGPUAddressMode_ClampToEdge : descriptor->addressModeU));
        append_u32(cmd.buf(), static_cast<uint32_t>(
            descriptor->addressModeV == WGPUAddressMode_Undefined ? WGPUAddressMode_ClampToEdge : descriptor->addressModeV));
        append_u32(cmd.buf(), static_cast<uint32_t>(
            descriptor->addressModeW == WGPUAddressMode_Undefined ? WGPUAddressMode_ClampToEdge : descriptor->addressModeW));
        append_u32(cmd.buf(), static_cast<uint32_t>(
            descriptor->magFilter == WGPUFilterMode_Undefined ? WGPUFilterMode_Nearest : descriptor->magFilter));
        append_u32(cmd.buf(), static_cast<uint32_t>(
            descriptor->minFilter == WGPUFilterMode_Undefined ? WGPUFilterMode_Nearest : descriptor->minFilter));
        append_u32(cmd.buf(), static_cast<uint32_t>(
            descriptor->mipmapFilter == WGPUMipmapFilterMode_Undefined ? WGPUMipmapFilterMode_Nearest : descriptor->mipmapFilter));
        append_f32(cmd.buf(), descriptor->lodMinClamp);
        append_f32(cmd.buf(), descriptor->lodMaxClamp);
        append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->compare));
        append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->maxAnisotropy));
    } else {
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUAddressMode_ClampToEdge));
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUAddressMode_ClampToEdge));
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUAddressMode_ClampToEdge));
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUFilterMode_Nearest));
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUFilterMode_Nearest));
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUMipmapFilterMode_Nearest));
        append_f32(cmd.buf(), 0.0F);
        append_f32(cmd.buf(), 32.0F);
        append_u32(cmd.buf(), static_cast<uint32_t>(WGPUCompareFunction_Undefined));
        append_u32(cmd.buf(), 1U);
    }
    return to_handle_ptr<WGPUSampler>(h);
}

void wgpuSamplerAddRef(WGPUSampler sampler) { add_ref_handle(from_handle_ptr(sampler)); }
void wgpuSamplerRelease(WGPUSampler sampler) { release_handle(from_handle_ptr(sampler)); }

WGPUShaderModule wgpuDeviceCreateShaderModule(
    WGPUDevice /*device*/,
    WGPUShaderModuleDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    WGPUStringView code{nullptr, 0U};
    for (const WGPUChainedStruct* next = descriptor->nextInChain; next != nullptr; next = next->next) {
        if (next->sType == WGPUSType_ShaderSourceWGSL) {
            const auto* wgsl = reinterpret_cast<const WGPUShaderSourceWGSL*>(next);
            code = wgsl->code;
            break;
        }
    }
    const size_t len = string_view_len(code);
    if (len == 0U) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(14U); // CreateShaderModule
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), static_cast<uint32_t>(len));
    append_bytes(cmd.buf(), code.data, len);
    return to_handle_ptr<WGPUShaderModule>(h);
}

void wgpuShaderModuleAddRef(WGPUShaderModule module) { add_ref_handle(from_handle_ptr(module)); }
void wgpuShaderModuleRelease(WGPUShaderModule module) { release_handle(from_handle_ptr(module)); }

WGPUBindGroupLayout wgpuDeviceCreateBindGroupLayout(
    WGPUDevice /*device*/,
    WGPUBindGroupLayoutDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(15U); // CreateBindGroupLayout
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->entryCount));
    for (size_t i = 0U; i < descriptor->entryCount; ++i) {
        const auto& e = descriptor->entries[i];
        append_u32(cmd.buf(), e.binding);
        append_u32(cmd.buf(), static_cast<uint32_t>(e.visibility));
        const uint32_t buf_type =
            (e.buffer.type == WGPUBufferBindingType_BindingNotUsed || e.buffer.type == WGPUBufferBindingType_Undefined)
                ? 0U
                : static_cast<uint32_t>(e.buffer.type);
        const uint32_t samp_type =
            (e.sampler.type == WGPUSamplerBindingType_BindingNotUsed || e.sampler.type == WGPUSamplerBindingType_Undefined)
                ? 0U
                : static_cast<uint32_t>(e.sampler.type);
        const uint32_t tex_type =
            (e.texture.sampleType == WGPUTextureSampleType_BindingNotUsed || e.texture.sampleType == WGPUTextureSampleType_Undefined)
                ? 0U
                : static_cast<uint32_t>(e.texture.sampleType);
        const uint32_t storage_access =
            (e.storageTexture.access == WGPUStorageTextureAccess_BindingNotUsed || e.storageTexture.access == WGPUStorageTextureAccess_Undefined)
                ? 0U
                : static_cast<uint32_t>(e.storageTexture.access);
        append_u32(cmd.buf(), buf_type);
        append_u32(cmd.buf(), e.buffer.hasDynamicOffset ? 1U : 0U);
        append_u64(cmd.buf(), e.buffer.minBindingSize);
        append_u32(cmd.buf(), samp_type);
        append_u32(cmd.buf(), tex_type);
        append_u32(cmd.buf(), static_cast<uint32_t>(
            e.texture.viewDimension == WGPUTextureViewDimension_Undefined ? WGPUTextureViewDimension_2D : e.texture.viewDimension));
        append_u32(cmd.buf(), e.texture.multisampled ? 1U : 0U);
        append_u32(cmd.buf(), storage_access);
        append_u32(cmd.buf(), static_cast<uint32_t>(e.storageTexture.format));
        append_u32(cmd.buf(), static_cast<uint32_t>(
            e.storageTexture.viewDimension == WGPUTextureViewDimension_Undefined ? WGPUTextureViewDimension_2D : e.storageTexture.viewDimension));
    }
    return to_handle_ptr<WGPUBindGroupLayout>(h);
}

void wgpuBindGroupLayoutAddRef(WGPUBindGroupLayout layout) { add_ref_handle(from_handle_ptr(layout)); }
void wgpuBindGroupLayoutRelease(WGPUBindGroupLayout layout) { release_handle(from_handle_ptr(layout)); }

WGPUPipelineLayout wgpuDeviceCreatePipelineLayout(
    WGPUDevice /*device*/,
    WGPUPipelineLayoutDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(16U); // CreatePipelineLayout
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->bindGroupLayoutCount));
    for (size_t i = 0U; i < descriptor->bindGroupLayoutCount; ++i) {
        append_u32(cmd.buf(), from_handle_ptr(descriptor->bindGroupLayouts[i]));
    }
    return to_handle_ptr<WGPUPipelineLayout>(h);
}

void wgpuPipelineLayoutAddRef(WGPUPipelineLayout layout) { add_ref_handle(from_handle_ptr(layout)); }
void wgpuPipelineLayoutRelease(WGPUPipelineLayout layout) { release_handle(from_handle_ptr(layout)); }

WGPUBindGroup wgpuDeviceCreateBindGroup(
    WGPUDevice /*device*/,
    WGPUBindGroupDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(17U); // CreateBindGroup
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), from_handle_ptr(descriptor->layout));
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->entryCount));
    for (size_t i = 0U; i < descriptor->entryCount; ++i) {
        const auto& e = descriptor->entries[i];
        append_u32(cmd.buf(), e.binding);
        if (e.buffer != nullptr) {
            append_u32(cmd.buf(), 1U);
            append_u32(cmd.buf(), from_handle_ptr(e.buffer));
            append_u32(cmd.buf(), 0U);
            append_u64(cmd.buf(), e.offset);
            append_u64(cmd.buf(), e.size);
        } else if (e.sampler != nullptr) {
            append_u32(cmd.buf(), 2U);
            append_u32(cmd.buf(), from_handle_ptr(e.sampler));
            append_u32(cmd.buf(), 0U);
            append_u64(cmd.buf(), 0U);
            append_u64(cmd.buf(), 0U);
        } else {
            append_u32(cmd.buf(), 3U);
            append_u32(cmd.buf(), from_handle_ptr(e.textureView));
            append_u32(cmd.buf(), 0U);
            append_u64(cmd.buf(), 0U);
            append_u64(cmd.buf(), 0U);
        }
    }
    return to_handle_ptr<WGPUBindGroup>(h);
}

void wgpuBindGroupAddRef(WGPUBindGroup group) { add_ref_handle(from_handle_ptr(group)); }
void wgpuBindGroupRelease(WGPUBindGroup group) { release_handle(from_handle_ptr(group)); }

WGPURenderPipeline wgpuDeviceCreateRenderPipeline(
    WGPUDevice /*device*/,
    WGPURenderPipelineDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(18U); // CreateRenderPipeline
    auto& b = cmd.buf();
    append_u32(b, h);
    append_u32(b, kRenderPipelineFullMagic);
    append_u32(b, from_handle_ptr(descriptor->layout));

    // Vertex state
    append_u32(b, from_handle_ptr(descriptor->vertex.module));
    append_string_padded4(b, descriptor->vertex.entryPoint);
    append_u32(b, static_cast<uint32_t>(descriptor->vertex.bufferCount));
    for (size_t i = 0U; i < descriptor->vertex.bufferCount; ++i) {
        const auto& vbuf = descriptor->vertex.buffers[i];
        append_u64(b, vbuf.arrayStride);
        append_u32(b, static_cast<uint32_t>(
            vbuf.stepMode == WGPUVertexStepMode_Undefined ? WGPUVertexStepMode_Vertex : vbuf.stepMode));
        append_u32(b, static_cast<uint32_t>(vbuf.attributeCount));
        for (size_t a = 0U; a < vbuf.attributeCount; ++a) {
            const auto& attr = vbuf.attributes[a];
            append_u32(b, static_cast<uint32_t>(attr.format));
            append_u32(b, attr.shaderLocation);
            append_u64(b, attr.offset);
        }
    }

    // Primitive state
    append_u32(b, static_cast<uint32_t>(
        descriptor->primitive.topology == WGPUPrimitiveTopology_Undefined
            ? WGPUPrimitiveTopology_TriangleList : descriptor->primitive.topology));
    append_u32(b, static_cast<uint32_t>(descriptor->primitive.stripIndexFormat));
    append_u32(b, static_cast<uint32_t>(
        descriptor->primitive.frontFace == WGPUFrontFace_Undefined
            ? WGPUFrontFace_CCW : descriptor->primitive.frontFace));
    append_u32(b, static_cast<uint32_t>(
        descriptor->primitive.cullMode == WGPUCullMode_Undefined
            ? WGPUCullMode_None : descriptor->primitive.cullMode));

    // DepthStencil state
    if (descriptor->depthStencil != nullptr) {
        const auto& ds = *descriptor->depthStencil;
        append_u32(b, 1U);
        append_u32(b, static_cast<uint32_t>(ds.format));
        append_u32(b, ds.depthWriteEnabled == WGPUOptionalBool_True ? 1U : 0U);
        append_u32(b, static_cast<uint32_t>(
            ds.depthCompare == WGPUCompareFunction_Undefined ? WGPUCompareFunction_Always : ds.depthCompare));
        auto write_face = [&](const WGPUStencilFaceState& f) {
            append_u32(b, static_cast<uint32_t>(f.compare == WGPUCompareFunction_Undefined ? WGPUCompareFunction_Always : f.compare));
            append_u32(b, static_cast<uint32_t>(f.failOp == WGPUStencilOperation_Undefined ? WGPUStencilOperation_Keep : f.failOp));
            append_u32(b, static_cast<uint32_t>(f.depthFailOp == WGPUStencilOperation_Undefined ? WGPUStencilOperation_Keep : f.depthFailOp));
            append_u32(b, static_cast<uint32_t>(f.passOp == WGPUStencilOperation_Undefined ? WGPUStencilOperation_Keep : f.passOp));
        };
        write_face(ds.stencilFront);
        write_face(ds.stencilBack);
        append_u32(b, ds.stencilReadMask);
        append_u32(b, ds.stencilWriteMask);
        append_i32(b, ds.depthBias);
        append_f32(b, ds.depthBiasSlopeScale);
        append_f32(b, ds.depthBiasClamp);
    } else {
        append_u32(b, 0U);
    }

    // Multisample state
    append_u32(b, descriptor->multisample.count == 0U ? 1U : descriptor->multisample.count);
    append_u32(b, descriptor->multisample.mask == 0U ? 0xFFFFFFFFU : descriptor->multisample.mask);
    append_u32(b, descriptor->multisample.alphaToCoverageEnabled ? 1U : 0U);

    // Fragment state
    if (descriptor->fragment != nullptr) {
        const auto& frag = *descriptor->fragment;
        append_u32(b, 1U);
        append_u32(b, from_handle_ptr(frag.module));
        append_string_padded4(b, frag.entryPoint);
        append_u32(b, static_cast<uint32_t>(frag.targetCount));
        for (size_t t = 0U; t < frag.targetCount; ++t) {
            const auto& tgt = frag.targets[t];
            append_u32(b, static_cast<uint32_t>(tgt.format));
            append_u32(b, static_cast<uint32_t>(tgt.writeMask));
            if (tgt.blend != nullptr) {
                append_u32(b, 1U);
                append_u32(b, static_cast<uint32_t>(tgt.blend->color.operation));
                append_u32(b, static_cast<uint32_t>(tgt.blend->color.srcFactor));
                append_u32(b, static_cast<uint32_t>(tgt.blend->color.dstFactor));
                append_u32(b, static_cast<uint32_t>(tgt.blend->alpha.operation));
                append_u32(b, static_cast<uint32_t>(tgt.blend->alpha.srcFactor));
                append_u32(b, static_cast<uint32_t>(tgt.blend->alpha.dstFactor));
            } else {
                append_u32(b, 0U);
            }
        }
    } else {
        append_u32(b, 0U);
    }
    return to_handle_ptr<WGPURenderPipeline>(h);
}

WGPUBindGroupLayout wgpuRenderPipelineGetBindGroupLayout(
    WGPURenderPipeline pipeline,
    uint32_t groupIndex) {
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(23U); // GetBindGroupLayout
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), from_handle_ptr(pipeline));
    append_u32(cmd.buf(), groupIndex);
    return to_handle_ptr<WGPUBindGroupLayout>(h);
}

void wgpuRenderPipelineAddRef(WGPURenderPipeline pipeline) { add_ref_handle(from_handle_ptr(pipeline)); }
void wgpuRenderPipelineRelease(WGPURenderPipeline pipeline) { release_handle(from_handle_ptr(pipeline)); }

WGPUComputePipeline wgpuDeviceCreateComputePipeline(
    WGPUDevice /*device*/,
    WGPUComputePipelineDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(19U); // CreateComputePipeline
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), from_handle_ptr(descriptor->layout));
    append_u32(cmd.buf(), from_handle_ptr(descriptor->compute.module));
    append_string_padded4(cmd.buf(), descriptor->compute.entryPoint);
    return to_handle_ptr<WGPUComputePipeline>(h);
}

void wgpuComputePipelineAddRef(WGPUComputePipeline pipeline) { add_ref_handle(from_handle_ptr(pipeline)); }
void wgpuComputePipelineRelease(WGPUComputePipeline pipeline) { release_handle(from_handle_ptr(pipeline)); }

WGPUCommandEncoder wgpuDeviceCreateCommandEncoder(
    WGPUDevice /*device*/,
    WGPUCommandEncoderDescriptor const* /*descriptor*/) {
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(24U); // CreateCommandEncoder
    append_u32(cmd.buf(), h);
    return to_handle_ptr<WGPUCommandEncoder>(h);
}

WGPUCommandBuffer wgpuCommandEncoderFinish(
    WGPUCommandEncoder encoder,
    WGPUCommandBufferDescriptor const* /*descriptor*/) {
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(25U); // FinishCommandEncoder
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    return to_handle_ptr<WGPUCommandBuffer>(h);
}

void wgpuCommandEncoderAddRef(WGPUCommandEncoder encoder) { add_ref_handle(from_handle_ptr(encoder)); }
void wgpuCommandEncoderRelease(WGPUCommandEncoder encoder) { release_handle(from_handle_ptr(encoder)); }
void wgpuCommandBufferAddRef(WGPUCommandBuffer commandBuffer) { add_ref_handle(from_handle_ptr(commandBuffer)); }
void wgpuCommandBufferRelease(WGPUCommandBuffer commandBuffer) { release_handle(from_handle_ptr(commandBuffer)); }

void wgpuCommandEncoderClearBuffer(
    WGPUCommandEncoder encoder,
    WGPUBuffer buffer,
    uint64_t offset,
    uint64_t size) {
    CommandWriter cmd(64U); // ClearBuffer
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    append_u32(cmd.buf(), from_handle_ptr(buffer));
    append_u64(cmd.buf(), offset);
    append_u64(cmd.buf(), size);
}

void wgpuCommandEncoderCopyBufferToBuffer(
    WGPUCommandEncoder encoder,
    WGPUBuffer source,
    uint64_t sourceOffset,
    WGPUBuffer destination,
    uint64_t destinationOffset,
    uint64_t size) {
    CommandWriter cmd(60U); // CopyBufferToBuffer
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    append_u32(cmd.buf(), from_handle_ptr(source));
    append_u64(cmd.buf(), sourceOffset);
    append_u32(cmd.buf(), from_handle_ptr(destination));
    append_u32(cmd.buf(), 0U);
    append_u64(cmd.buf(), destinationOffset);
    append_u64(cmd.buf(), size);
}

void wgpuCommandEncoderCopyBufferToTexture(
    WGPUCommandEncoder encoder,
    WGPUTexelCopyBufferInfo const* source,
    WGPUTexelCopyTextureInfo const* destination,
    WGPUExtent3D const* copySize) {
    if (source == nullptr || destination == nullptr || copySize == nullptr) {
        return;
    }
    CommandWriter cmd(61U); // CopyBufferToTexture
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    append_u32(cmd.buf(), 0U);
    append_texel_copy_buffer(cmd.buf(), *source);
    append_texel_copy_texture(cmd.buf(), *destination);
    append_extent3d(cmd.buf(), *copySize);
}

void wgpuCommandEncoderCopyTextureToBuffer(
    WGPUCommandEncoder encoder,
    WGPUTexelCopyTextureInfo const* source,
    WGPUTexelCopyBufferInfo const* destination,
    WGPUExtent3D const* copySize) {
    if (source == nullptr || destination == nullptr || copySize == nullptr) {
        return;
    }
    CommandWriter cmd(62U); // CopyTextureToBuffer
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    append_u32(cmd.buf(), 0U);
    append_texel_copy_texture(cmd.buf(), *source);
    append_texel_copy_buffer(cmd.buf(), *destination);
    append_extent3d(cmd.buf(), *copySize);
}

void wgpuCommandEncoderCopyTextureToTexture(
    WGPUCommandEncoder encoder,
    WGPUTexelCopyTextureInfo const* source,
    WGPUTexelCopyTextureInfo const* destination,
    WGPUExtent3D const* copySize) {
    if (source == nullptr || destination == nullptr || copySize == nullptr) {
        return;
    }
    CommandWriter cmd(63U); // CopyTextureToTexture
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    append_u32(cmd.buf(), 0U);
    append_texel_copy_texture(cmd.buf(), *source);
    append_texel_copy_texture(cmd.buf(), *destination);
    append_extent3d(cmd.buf(), *copySize);
}

WGPURenderPassEncoder wgpuCommandEncoderBeginRenderPass(
    WGPUCommandEncoder encoder,
    WGPURenderPassDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(30U); // BeginRenderPass
    auto& b = cmd.buf();
    append_u32(b, h);
    append_u32(b, from_handle_ptr(encoder));
    append_u32(b, static_cast<uint32_t>(descriptor->colorAttachmentCount));
    append_u32(b, descriptor->depthStencilAttachment != nullptr ? 1U : 0U);
    for (size_t i = 0U; i < descriptor->colorAttachmentCount; ++i) {
        const auto& att = descriptor->colorAttachments[i];
        append_u32(b, from_handle_ptr(att.view));
        append_u32(b, from_handle_ptr(att.resolveTarget));
        append_u32(b, att.depthSlice);
        append_u32(b, static_cast<uint32_t>(att.loadOp));
        append_u32(b, static_cast<uint32_t>(att.storeOp));
        append_u32(b, 0U);
        append_f64(b, att.clearValue.r);
        append_f64(b, att.clearValue.g);
        append_f64(b, att.clearValue.b);
        append_f64(b, att.clearValue.a);
    }
    if (descriptor->depthStencilAttachment != nullptr) {
        const auto& ds = *descriptor->depthStencilAttachment;
        append_u32(b, from_handle_ptr(ds.view));
        append_u32(b, static_cast<uint32_t>(ds.depthLoadOp));
        append_u32(b, static_cast<uint32_t>(ds.depthStoreOp));
        append_f32(b, ds.depthClearValue);
        append_u32(b, ds.depthReadOnly ? 1U : 0U);
        append_u32(b, static_cast<uint32_t>(ds.stencilLoadOp));
        append_u32(b, static_cast<uint32_t>(ds.stencilStoreOp));
        append_u32(b, ds.stencilClearValue);
        append_u32(b, ds.stencilReadOnly ? 1U : 0U);
    }
    bridge().render_pass_shadow.reset(h);
    return to_handle_ptr<WGPURenderPassEncoder>(h);
}

void wgpuRenderPassEncoderEnd(WGPURenderPassEncoder pass) {
    const uint32_t h = from_handle_ptr(pass);
    auto& shadow = bridge().render_pass_shadow;
    if (shadow.handle == h) {
        shadow.reset();
    }
    CommandWriter cmd(31U); // EndRenderPass
    append_u32(cmd.buf(), h);
}

void wgpuRenderPassEncoderRelease(WGPURenderPassEncoder pass) { release_handle(from_handle_ptr(pass)); }

void wgpuRenderPassEncoderSetPipeline(WGPURenderPassEncoder pass, WGPURenderPipeline pipeline) {
    const uint32_t pass_h = from_handle_ptr(pass);
    const uint32_t pipe_h = from_handle_ptr(pipeline);
    if (bridge().render_pass_shadow.dedup_pipeline(pass_h, pipe_h)) {
        return;
    }
    CommandWriter cmd(32U); // SetRenderPipeline
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), pipe_h);
}

void wgpuRenderPassEncoderSetBindGroup(
    WGPURenderPassEncoder pass,
    uint32_t groupIndex,
    WGPUBindGroup group,
    size_t dynamicOffsetCount,
    uint32_t const* dynamicOffsets) {
    const uint32_t pass_h = from_handle_ptr(pass);
    const uint32_t group_h = from_handle_ptr(group);
    if (bridge().render_pass_shadow.dedup_bind_group(
            pass_h, groupIndex, group_h, dynamicOffsetCount, dynamicOffsets)) {
        return;
    }
    CommandWriter cmd(33U); // SetBindGroup
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), groupIndex);
    append_u32(cmd.buf(), group_h);
    append_u32(cmd.buf(), static_cast<uint32_t>(dynamicOffsetCount));
    for (size_t i = 0U; i < dynamicOffsetCount; ++i) {
        append_u32(cmd.buf(), dynamicOffsets[i]);
    }
}

void wgpuRenderPassEncoderSetVertexBuffer(
    WGPURenderPassEncoder pass,
    uint32_t slot,
    WGPUBuffer buffer,
    uint64_t offset,
    uint64_t size) {
    const uint32_t pass_h = from_handle_ptr(pass);
    const uint32_t buf_h = from_handle_ptr(buffer);
    if (bridge().render_pass_shadow.dedup_vbuf(pass_h, slot, buf_h, offset, size)) {
        return;
    }
    CommandWriter cmd(34U); // SetVertexBuffer
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), slot);
    append_u32(cmd.buf(), buf_h);
    append_u32(cmd.buf(), 0U);
    append_u64(cmd.buf(), offset);
    append_u64(cmd.buf(), size);
}

void wgpuRenderPassEncoderSetIndexBuffer(
    WGPURenderPassEncoder pass,
    WGPUBuffer buffer,
    WGPUIndexFormat format,
    uint64_t offset,
    uint64_t size) {
    const uint32_t pass_h = from_handle_ptr(pass);
    const uint32_t buf_h = from_handle_ptr(buffer);
    const uint32_t fmt = static_cast<uint32_t>(format);
    if (bridge().render_pass_shadow.dedup_ibuf(pass_h, buf_h, fmt, offset, size)) {
        return;
    }
    CommandWriter cmd(35U); // SetIndexBuffer
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), buf_h);
    append_u32(cmd.buf(), fmt);
    append_u32(cmd.buf(), 0U);
    append_u64(cmd.buf(), offset);
    append_u64(cmd.buf(), size);
}

void wgpuRenderPassEncoderSetViewport(
    WGPURenderPassEncoder pass,
    float x, float y, float width, float height, float minDepth, float maxDepth) {
    const uint32_t pass_h = from_handle_ptr(pass);
    if (bridge().render_pass_shadow.dedup_viewport(pass_h, x, y, width, height, minDepth, maxDepth)) {
        return;
    }
    CommandWriter cmd(36U); // SetViewport
    append_u32(cmd.buf(), pass_h);
    append_f32(cmd.buf(), x);
    append_f32(cmd.buf(), y);
    append_f32(cmd.buf(), width);
    append_f32(cmd.buf(), height);
    append_f32(cmd.buf(), minDepth);
    append_f32(cmd.buf(), maxDepth);
}

void wgpuRenderPassEncoderSetScissorRect(
    WGPURenderPassEncoder pass,
    uint32_t x, uint32_t y, uint32_t width, uint32_t height) {
    const uint32_t pass_h = from_handle_ptr(pass);
    if (bridge().render_pass_shadow.dedup_scissor(pass_h, x, y, width, height)) {
        return;
    }
    CommandWriter cmd(37U); // SetScissorRect
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), x);
    append_u32(cmd.buf(), y);
    append_u32(cmd.buf(), width);
    append_u32(cmd.buf(), height);
}

void wgpuRenderPassEncoderDraw(
    WGPURenderPassEncoder pass,
    uint32_t vertexCount, uint32_t instanceCount, uint32_t firstVertex, uint32_t firstInstance) {
    CommandWriter cmd(40U); // Draw
    append_u32(cmd.buf(), from_handle_ptr(pass));
    append_u32(cmd.buf(), vertexCount);
    append_u32(cmd.buf(), instanceCount);
    append_u32(cmd.buf(), firstVertex);
    append_u32(cmd.buf(), firstInstance);
}

void wgpuRenderPassEncoderDrawIndexed(
    WGPURenderPassEncoder pass,
    uint32_t indexCount, uint32_t instanceCount, uint32_t firstIndex, int32_t baseVertex, uint32_t firstInstance) {
    CommandWriter cmd(41U); // DrawIndexed
    append_u32(cmd.buf(), from_handle_ptr(pass));
    append_u32(cmd.buf(), indexCount);
    append_u32(cmd.buf(), instanceCount);
    append_u32(cmd.buf(), firstIndex);
    append_i32(cmd.buf(), baseVertex);
    append_u32(cmd.buf(), firstInstance);
}

void wgpuRenderPassEncoderExecuteBundles(
    WGPURenderPassEncoder pass,
    size_t bundleCount,
    WGPURenderBundle const* bundles) {
    const uint32_t pass_h = from_handle_ptr(pass);
    // WebGPU executeBundles resets pipeline, bind groups, vertex & index buffers;
    // keep scissor/viewport intact (they persist across executeBundles per spec).
    auto& shadow = bridge().render_pass_shadow;
    if (shadow.handle == pass_h) {
        shadow.pipeline = 0U;
        shadow.ibuf = 0U;
        std::memset(shadow.vbuf, 0, sizeof(shadow.vbuf));
        std::memset(shadow.bg, 0, sizeof(shadow.bg));
        std::memset(shadow.bg_dyn_count, 0, sizeof(shadow.bg_dyn_count));
    }
    CommandWriter cmd(42U); // ExecuteBundles
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), static_cast<uint32_t>(bundleCount));
    for (size_t i = 0U; i < bundleCount; ++i) {
        append_u32(cmd.buf(), from_handle_ptr(bundles[i]));
    }
}

/* --- Render Bundle Encoder --- */

WGPURenderBundleEncoder wgpuDeviceCreateRenderBundleEncoder(
    WGPUDevice /*device*/,
    WGPURenderBundleEncoderDescriptor const* descriptor) {
    if (descriptor == nullptr) {
        return nullptr;
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(27U); // CreateRenderBundleEncoder
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->colorFormatCount));
    append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->depthStencilFormat));
    append_u32(cmd.buf(), descriptor->sampleCount == 0U ? 1U : descriptor->sampleCount);
    append_u32(cmd.buf(), descriptor->depthReadOnly ? 1U : 0U);
    append_u32(cmd.buf(), descriptor->stencilReadOnly ? 1U : 0U);
    for (size_t i = 0U; i < descriptor->colorFormatCount; ++i) {
        append_u32(cmd.buf(), static_cast<uint32_t>(descriptor->colorFormats[i]));
    }
    bridge().bundle_shadow.reset(h);
    return to_handle_ptr<WGPURenderBundleEncoder>(h);
}

WGPURenderBundle wgpuRenderBundleEncoderFinish(
    WGPURenderBundleEncoder encoder,
    WGPURenderBundleDescriptor const* /*descriptor*/) {
    const uint32_t enc_h = from_handle_ptr(encoder);
    if (bridge().bundle_shadow.handle == enc_h) {
        bridge().bundle_shadow.reset();
    }
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(28U); // FinishRenderBundleEncoder
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), enc_h);
    return to_handle_ptr<WGPURenderBundle>(h);
}

void wgpuRenderBundleEncoderRelease(WGPURenderBundleEncoder encoder) { release_handle(from_handle_ptr(encoder)); }
void wgpuRenderBundleAddRef(WGPURenderBundle bundle) { add_ref_handle(from_handle_ptr(bundle)); }
void wgpuRenderBundleRelease(WGPURenderBundle bundle) { release_handle(from_handle_ptr(bundle)); }

void wgpuRenderBundleEncoderSetPipeline(WGPURenderBundleEncoder encoder, WGPURenderPipeline pipeline) {
    const uint32_t enc_h = from_handle_ptr(encoder);
    const uint32_t pipe_h = from_handle_ptr(pipeline);
    if (bridge().bundle_shadow.dedup_pipeline(enc_h, pipe_h)) {
        return;
    }
    CommandWriter cmd(32U);
    append_u32(cmd.buf(), enc_h);
    append_u32(cmd.buf(), pipe_h);
}

void wgpuRenderBundleEncoderSetBindGroup(
    WGPURenderBundleEncoder encoder,
    uint32_t groupIndex,
    WGPUBindGroup group,
    size_t dynamicOffsetCount,
    uint32_t const* dynamicOffsets) {
    const uint32_t enc_h = from_handle_ptr(encoder);
    const uint32_t group_h = from_handle_ptr(group);
    if (bridge().bundle_shadow.dedup_bind_group(
            enc_h, groupIndex, group_h, dynamicOffsetCount, dynamicOffsets)) {
        return;
    }
    CommandWriter cmd(33U);
    append_u32(cmd.buf(), enc_h);
    append_u32(cmd.buf(), groupIndex);
    append_u32(cmd.buf(), group_h);
    append_u32(cmd.buf(), static_cast<uint32_t>(dynamicOffsetCount));
    for (size_t i = 0U; i < dynamicOffsetCount; ++i) {
        append_u32(cmd.buf(), dynamicOffsets[i]);
    }
}

void wgpuRenderBundleEncoderSetVertexBuffer(
    WGPURenderBundleEncoder encoder,
    uint32_t slot,
    WGPUBuffer buffer,
    uint64_t offset,
    uint64_t size) {
    const uint32_t enc_h = from_handle_ptr(encoder);
    const uint32_t buf_h = from_handle_ptr(buffer);
    if (bridge().bundle_shadow.dedup_vbuf(enc_h, slot, buf_h, offset, size)) {
        return;
    }
    CommandWriter cmd(34U);
    append_u32(cmd.buf(), enc_h);
    append_u32(cmd.buf(), slot);
    append_u32(cmd.buf(), buf_h);
    append_u32(cmd.buf(), 0U);
    append_u64(cmd.buf(), offset);
    append_u64(cmd.buf(), size);
}

void wgpuRenderBundleEncoderSetIndexBuffer(
    WGPURenderBundleEncoder encoder,
    WGPUBuffer buffer,
    WGPUIndexFormat format,
    uint64_t offset,
    uint64_t size) {
    const uint32_t enc_h = from_handle_ptr(encoder);
    const uint32_t buf_h = from_handle_ptr(buffer);
    const uint32_t fmt = static_cast<uint32_t>(format);
    if (bridge().bundle_shadow.dedup_ibuf(enc_h, buf_h, fmt, offset, size)) {
        return;
    }
    CommandWriter cmd(35U);
    append_u32(cmd.buf(), enc_h);
    append_u32(cmd.buf(), buf_h);
    append_u32(cmd.buf(), fmt);
    append_u32(cmd.buf(), 0U);
    append_u64(cmd.buf(), offset);
    append_u64(cmd.buf(), size);
}

void wgpuRenderBundleEncoderDraw(
    WGPURenderBundleEncoder encoder,
    uint32_t vertexCount, uint32_t instanceCount, uint32_t firstVertex, uint32_t firstInstance) {
    CommandWriter cmd(40U);
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    append_u32(cmd.buf(), vertexCount);
    append_u32(cmd.buf(), instanceCount);
    append_u32(cmd.buf(), firstVertex);
    append_u32(cmd.buf(), firstInstance);
}

void wgpuRenderBundleEncoderDrawIndexed(
    WGPURenderBundleEncoder encoder,
    uint32_t indexCount, uint32_t instanceCount, uint32_t firstIndex, int32_t baseVertex, uint32_t firstInstance) {
    CommandWriter cmd(41U);
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    append_u32(cmd.buf(), indexCount);
    append_u32(cmd.buf(), instanceCount);
    append_u32(cmd.buf(), firstIndex);
    append_i32(cmd.buf(), baseVertex);
    append_u32(cmd.buf(), firstInstance);
}

/* --- Compute Pass Encoder --- */

WGPUComputePassEncoder wgpuCommandEncoderBeginComputePass(
    WGPUCommandEncoder encoder,
    WGPUComputePassDescriptor const* /*descriptor*/) {
    const uint32_t h = alloc_handle(0U);
    CommandWriter cmd(50U); // BeginComputePass
    append_u32(cmd.buf(), h);
    append_u32(cmd.buf(), from_handle_ptr(encoder));
    bridge().compute_pass_shadow.reset(h);
    return to_handle_ptr<WGPUComputePassEncoder>(h);
}

void wgpuComputePassEncoderEnd(WGPUComputePassEncoder pass) {
    const uint32_t h = from_handle_ptr(pass);
    if (bridge().compute_pass_shadow.handle == h) {
        bridge().compute_pass_shadow.reset();
    }
    CommandWriter cmd(51U); // EndComputePass
    append_u32(cmd.buf(), h);
}

void wgpuComputePassEncoderRelease(WGPUComputePassEncoder pass) { release_handle(from_handle_ptr(pass)); }

void wgpuComputePassEncoderSetPipeline(WGPUComputePassEncoder pass, WGPUComputePipeline pipeline) {
    const uint32_t pass_h = from_handle_ptr(pass);
    const uint32_t pipe_h = from_handle_ptr(pipeline);
    if (bridge().compute_pass_shadow.dedup_pipeline(pass_h, pipe_h)) {
        return;
    }
    CommandWriter cmd(52U); // SetComputePipeline
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), pipe_h);
}

void wgpuComputePassEncoderSetBindGroup(
    WGPUComputePassEncoder pass,
    uint32_t groupIndex,
    WGPUBindGroup group,
    size_t dynamicOffsetCount,
    uint32_t const* dynamicOffsets) {
    const uint32_t pass_h = from_handle_ptr(pass);
    const uint32_t group_h = from_handle_ptr(group);
    if (bridge().compute_pass_shadow.dedup_bind_group(
            pass_h, groupIndex, group_h, dynamicOffsetCount, dynamicOffsets)) {
        return;
    }
    CommandWriter cmd(33U); // SetBindGroup (polymorphic on compute/render pass)
    append_u32(cmd.buf(), pass_h);
    append_u32(cmd.buf(), groupIndex);
    append_u32(cmd.buf(), group_h);
    append_u32(cmd.buf(), static_cast<uint32_t>(dynamicOffsetCount));
    for (size_t i = 0U; i < dynamicOffsetCount; ++i) {
        append_u32(cmd.buf(), dynamicOffsets[i]);
    }
}

void wgpuComputePassEncoderDispatchWorkgroups(
    WGPUComputePassEncoder pass,
    uint32_t workgroupCountX, uint32_t workgroupCountY, uint32_t workgroupCountZ) {
    CommandWriter cmd(53U); // DispatchWorkgroups
    append_u32(cmd.buf(), from_handle_ptr(pass));
    append_u32(cmd.buf(), workgroupCountX);
    append_u32(cmd.buf(), workgroupCountY);
    append_u32(cmd.buf(), workgroupCountZ);
}

void wgpuComputePassEncoderDispatchWorkgroupsIndirect(
    WGPUComputePassEncoder pass,
    WGPUBuffer indirectBuffer,
    uint64_t indirectOffset) {
    CommandWriter cmd(54U); // DispatchWorkgroupsIndirect
    append_u32(cmd.buf(), from_handle_ptr(pass));
    append_u32(cmd.buf(), from_handle_ptr(indirectBuffer));
    append_u64(cmd.buf(), indirectOffset);
}

} // extern "C"
