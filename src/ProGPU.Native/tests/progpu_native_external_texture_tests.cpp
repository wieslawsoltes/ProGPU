#include "progpu_native_dx12.h"
#include "progpu_native_external_texture.h"
#include "progpu_native_rhi_interop.h"

#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <limits>
#include <vector>

namespace {

void require(bool condition, const char* expr, int line) {
    if (!condition) {
        std::fprintf(stderr, "FAILED at line %d: %s\n", line, expr);
        std::abort();
    }
}

#define CHECK(expr) require((expr), #expr, __LINE__)

bool approx(float a, float b, float eps = 1e-4F) noexcept {
    return std::fabs(a - b) <= eps;
}

progpu_native_external_texture_desc make_base_desc(
    std::uint32_t handle_kind,
    std::uint32_t pixel_format,
    std::uint32_t color_space,
    std::uint32_t width,
    std::uint32_t height) noexcept {
    progpu_native_external_texture_desc desc{};
    desc.struct_size = sizeof(desc);
    desc.abi_version = PROGPU_NATIVE_EXTERNAL_TEXTURE_ABI_VERSION;
    desc.handle_kind = handle_kind;
    desc.pixel_format = pixel_format;
    desc.color_space = color_space;
    desc.width = width;
    desc.height = height;
    desc.resource_id = 1001U;
    desc.generation = 1U;
    desc.flags = PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_IS_INITIALIZED;
    return desc;
}

struct mock_platform_state final {
    std::uint32_t metal_imports = 0U;
    std::uint32_t dmabuf_imports = 0U;
    std::uint32_t ahb_imports = 0U;
    std::uint32_t dx12_imports = 0U;
    std::uint32_t dawn_imports = 0U;
    std::uint32_t browser_imports = 0U;
    std::uint32_t view_add_refs = 0U;
    std::uint32_t view_releases = 0U;
    std::uint32_t texture_releases = 0U;
    std::uint32_t begin_fences = 0U;
    std::uint32_t end_fences = 0U;
    std::uint32_t owner_releases = 0U;
    std::uint64_t completed_submission = 0U;
    std::uint32_t last_begin_fence_kind = 0U;
    std::uint64_t last_begin_fence_value = 0U;
    bool fail_next_import = false;
};

void mock_owner_release(void* ud) {
    auto* st = static_cast<mock_platform_state*>(ud);
    ++st->owner_releases;
}

progpu_native_status mock_import_views(
    mock_platform_state* st,
    std::uint32_t* counter,
    const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_imported_views* out_views,
    std::uintptr_t base_tag) {
    ++(*counter);
    if (st->fail_next_import) {
        st->fail_next_import = false;
        return PROGPU_NATIVE_STATUS_DEVICE_LOST;
    }
    const bool planar = desc->pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_NV12 ||
        desc->pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_P010;
    out_views->primary_texture = base_tag | 0x10U;
    out_views->primary_view = base_tag | 0x11U;
    out_views->owns_primary_texture = 1U;
    out_views->owns_primary_view = 1U;
    if (planar) {
        out_views->chroma_texture = base_tag | 0x20U;
        out_views->chroma_view = base_tag | 0x21U;
        out_views->chroma_width = desc->width / 2U;
        out_views->chroma_height = desc->height / 2U;
        out_views->owns_chroma_texture = 1U;
        out_views->owns_chroma_view = 1U;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status hook_import_metal(
    void* ud, progpu_native_engine*, const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_imported_views* out) {
    auto* st = static_cast<mock_platform_state*>(ud);
    return mock_import_views(st, &st->metal_imports, desc, out, 0x10000U);
}

progpu_native_status hook_import_dmabuf(
    void* ud, progpu_native_engine*, const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_imported_views* out) {
    auto* st = static_cast<mock_platform_state*>(ud);
    return mock_import_views(st, &st->dmabuf_imports, desc, out, 0x20000U);
}

progpu_native_status hook_import_ahb(
    void* ud, progpu_native_engine*, const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_imported_views* out) {
    auto* st = static_cast<mock_platform_state*>(ud);
    return mock_import_views(st, &st->ahb_imports, desc, out, 0x30000U);
}

progpu_native_status hook_import_dx12(
    void* ud, progpu_native_engine*, const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_imported_views* out) {
    auto* st = static_cast<mock_platform_state*>(ud);
    return mock_import_views(st, &st->dx12_imports, desc, out, 0x40000U);
}

progpu_native_status hook_import_dawn(
    void* ud, progpu_native_engine*, const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_imported_views* out) {
    auto* st = static_cast<mock_platform_state*>(ud);
    return mock_import_views(st, &st->dawn_imports, desc, out, 0x50000U);
}

progpu_native_status hook_import_browser(
    void* ud, progpu_native_engine*, const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_imported_views* out) {
    auto* st = static_cast<mock_platform_state*>(ud);
    return mock_import_views(st, &st->browser_imports, desc, out, 0x70000U);
}

void hook_view_add_ref(void* ud, uintptr_t) {
    ++static_cast<mock_platform_state*>(ud)->view_add_refs;
}

void hook_view_release(void* ud, uintptr_t) {
    ++static_cast<mock_platform_state*>(ud)->view_releases;
}

void hook_texture_release(void* ud, uintptr_t) {
    ++static_cast<mock_platform_state*>(ud)->texture_releases;
}

progpu_native_status hook_begin_fence(
    void* ud, uintptr_t, const progpu_native_external_fence* fence) {
    auto* st = static_cast<mock_platform_state*>(ud);
    ++st->begin_fences;
    st->last_begin_fence_kind = fence->kind;
    st->last_begin_fence_value = fence->signal_value;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status hook_end_fence(
    void* ud, uintptr_t primary, uint64_t submission_index,
    progpu_native_external_fence* out_fence) {
    auto* st = static_cast<mock_platform_state*>(ud);
    ++st->end_fences;
    out_fence->kind = PROGPU_NATIVE_EXTERNAL_FENCE_DAWN_SHARED_FENCE;
    out_fence->handle_or_fd = static_cast<std::uint64_t>(primary);
    out_fence->signal_value = submission_index;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status hook_poll_submission(
    void* ud, progpu_native_engine*, uint64_t submission_index,
    uint8_t wait, uint8_t* out_complete) {
    auto* st = static_cast<mock_platform_state*>(ud);
    if (wait != 0U && st->completed_submission < submission_index) {
        st->completed_submission = submission_index;
    }
    *out_complete = st->completed_submission >= submission_index ? 1U : 0U;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_external_texture_platform_hooks make_mock_hooks(mock_platform_state* st) noexcept {
    progpu_native_external_texture_platform_hooks h{};
    h.struct_size = sizeof(h);
    h.user_data = st;
    h.import_metal = hook_import_metal;
    h.import_vulkan_dmabuf = hook_import_dmabuf;
    h.import_ahardwarebuffer = hook_import_ahb;
    h.import_dx12_shared_handle = hook_import_dx12;
    h.import_dawn_shared_memory = hook_import_dawn;
    h.import_browser_video_frame = hook_import_browser;
    h.texture_view_add_ref = hook_view_add_ref;
    h.texture_view_release = hook_view_release;
    h.texture_release = hook_texture_release;
    h.begin_fence_access = hook_begin_fence;
    h.end_fence_access = hook_end_fence;
    h.poll_submission = hook_poll_submission;
    return h;
}

void test_all_seven_handle_kinds_and_refcounting() {
    mock_platform_state st{};
    const auto hooks = make_mock_hooks(&st);

    // 1. Apple IOSurface (BGRA8, 1 binding)
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_BGRA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            1920U, 1080U);
        desc.primary_handle = 0x1010U;
        desc.iosurface_plane_index = 0U;
        desc.owner_user_data = &st;
        desc.owner_release = mock_owner_release;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(lease != nullptr);
        CHECK(st.metal_imports == 1U);

        // Zero-copy retain / release refcount check.
        CHECK(progpu_native_external_texture_retain(lease) == PROGPU_NATIVE_STATUS_SUCCESS);
        progpu_native_external_texture_lease_info info{};
        info.struct_size = sizeof(info);
        CHECK(progpu_native_external_texture_get_info(lease, &info) == PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(info.ref_count == 2U);
        CHECK(info.binding_count == 1U);
        CHECK(info.is_planar == 0U);

        progpu_native_scene_external_image_binding bindings[2]{};
        std::size_t count = 0U;
        CHECK(progpu_native_external_texture_get_scene_bindings(lease, bindings, 2U, &count) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(count == 1U);
        CHECK(bindings[0].flags == PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY);
        CHECK(bindings[0].texture_view == 0x10011U);
        CHECK(bindings[0].width == 1920U && bindings[0].height == 1080U);

        progpu_native_external_texture_release(lease);
        CHECK(st.owner_releases == 0U);
        CHECK(st.view_releases == 0U);
        progpu_native_external_texture_release(lease);
        CHECK(st.owner_releases == 1U);
        CHECK(st.view_releases == 1U);
        CHECK(st.texture_releases == 1U);
    }

    // 2. Linux DMA-BUF (NV12 dual-plane, 2 bindings)
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF,
            PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED,
            1280U, 720U);
        desc.drm_fourcc = PROGPU_NATIVE_DRM_FORMAT_NV12;
        desc.drm_modifier = 0ULL;
        desc.plane_count = 2U;
        desc.planes[0] = {42, 0ULL, 1280U, 0U};
        desc.planes[1] = {42, 1280ULL * 720ULL, 1280U, 1U};

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(st.dmabuf_imports == 1U);

        // Query count with NULL destination first.
        std::size_t count = 0U;
        CHECK(progpu_native_external_texture_get_scene_bindings(lease, nullptr, 0U, &count) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(count == 2U);

        // Capacity too small must fail cleanly while still reporting count == 2.
        progpu_native_scene_external_image_binding single{};
        CHECK(progpu_native_external_texture_get_scene_bindings(lease, &single, 1U, &count) ==
            PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
        CHECK(count == 2U);

        progpu_native_scene_external_image_binding bindings[2]{};
        CHECK(progpu_native_external_texture_get_scene_bindings(lease, bindings, 2U, &count) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(count == 2U);
        CHECK(bindings[0].flags == PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY);
        CHECK(bindings[0].width == 1280U && bindings[0].height == 720U);
        CHECK(bindings[0].texture_view == 0x20011U);
        CHECK(bindings[1].flags == PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_CHROMA);
        CHECK(bindings[1].width == 640U && bindings[1].height == 360U);
        CHECK(bindings[1].texture_view == 0x20021U);
        CHECK(bindings[0].resource_id == bindings[1].resource_id);
        CHECK(bindings[0].flags < bindings[1].flags);

        progpu_native_external_texture_release(lease);
        CHECK(st.view_releases == 3U);
        CHECK(st.texture_releases == 3U);
    }

    // 3. Android AHardwareBuffer (RGBA8)
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_AHARDWAREBUFFER,
            PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            1080U, 2400U);
        desc.primary_handle = 0x3030U;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(st.ahb_imports == 1U);
        progpu_native_external_texture_release(lease);
    }

    // 4. Windows DXGI Shared Handle + Keyed Mutex (P010 HDR10)
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_P010,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED,
            3840U, 2160U);
        desc.primary_handle = 0x4040U;
        desc.uses_keyed_mutex = 1U;
        desc.acquire_key = 1ULL;
        desc.release_key = 2ULL;
        desc.hdr_max_luminance_nits = 1000.0F;
        desc.hdr_max_fall_nits = 400.0F;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(st.dx12_imports == 1U);
        progpu_native_external_texture_release(lease);
    }

    // 5. Dawn SharedTextureMemory (RGBA16F HDR)
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_DAWN_SHARED_MEMORY,
            PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA16F,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_FULL,
            2560U, 1440U);
        desc.primary_handle = 0x5050U;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(st.dawn_imports == 1U);
        progpu_native_external_texture_release(lease);
    }

    // 6. Same-device WGPUTextureView lease (planar NV12: calls AddRef on both views, Release on destroy)
    {
        const std::uint32_t add_before = st.view_add_refs;
        const std::uint32_t rel_before = st.view_releases;
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW,
            PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_FULL,
            640U, 360U);
        desc.primary_handle = 0x6061U;
        desc.secondary_handle = 0x6062U;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(st.view_add_refs == add_before + 2U);

        progpu_native_scene_external_image_binding bindings[2]{};
        std::size_t count = 0U;
        CHECK(progpu_native_external_texture_get_scene_bindings(lease, bindings, 2U, &count) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(count == 2U);
        CHECK(bindings[0].texture_view == 0x6061U);
        CHECK(bindings[1].texture_view == 0x6062U);

        progpu_native_external_texture_release(lease);
        CHECK(st.view_releases == rel_before + 2U);
    }

    // 7. Browser WebGPU VideoFrame lease
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_WEBGPU_VIDEO_FRAME,
            PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            1920U, 1080U);
        desc.primary_handle = 77U;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(st.browser_imports == 1U);
        progpu_native_external_texture_release(lease);
    }

    // Failed platform import must NOT invoke owner_release.
    {
        st.fail_next_import = true;
        const std::uint32_t owner_before = st.owner_releases;
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            256U, 256U);
        desc.primary_handle = 0x9999U;
        desc.owner_user_data = &st;
        desc.owner_release = mock_owner_release;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_DEVICE_LOST);
        CHECK(lease == nullptr);
        CHECK(st.owner_releases == owner_before);
    }
}

void test_image_effect_yuv_pq_and_orientation_math() {
    mock_platform_state st{};
    const auto hooks = make_mock_hooks(&st);

    const auto eval_effect_rgb = [](const progpu_native_scene_image_effect& e, float y_raw, float cb_raw, float cr_raw) {
        const float y = (y_raw - e.yuv_range[0]) * e.yuv_range[1];
        const float cb = (cb_raw - e.yuv_range[2]) * e.yuv_range[3];
        const float cr = (cr_raw - e.yuv_range[2]) * e.yuv_range[3];
        struct rgb { float r, g, b; };
        return rgb{
            y * e.yuv_red[0] + cb * e.yuv_red[1] + cr * e.yuv_red[2],
            y * e.yuv_green[0] + cb * e.yuv_green[1] + cr * e.yuv_green[2],
            y * e.yuv_blue[0] + cb * e.yuv_blue[1] + cr * e.yuv_blue[2]
        };
    };

    // BT.601 limited NV12
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_LIMITED,
            720U, 480U);
        desc.primary_handle = 0xA1U;
        desc.flags |= PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);

        progpu_native_scene_image_effect eff{};
        CHECK(progpu_native_external_texture_fill_image_effect(lease, &eff) == PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(eff.struct_size == sizeof(progpu_native_scene_image_effect));
        CHECK(eff.flags == PROGPU_NATIVE_SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR);
        CHECK(eff.flags0[0] == 1.0F && eff.flags0[1] == 0.0F);
        CHECK(eff.texture0[2] == 0.0F && eff.texture0[3] == 0.0F);
        CHECK(static_cast<std::uint32_t>(eff.yuv_blue[3] + 0.5F) == 0U);
        CHECK(approx(eff.yuv_red[2], 1.402F));
        CHECK(approx(eff.yuv_blue[1], 1.772F));

        // Studio limited white (Y=235, Cb=128, Cr=128) -> (1, 1, 1)
        const auto white = eval_effect_rgb(eff, 235.0F / 255.0F, 128.0F / 255.0F, 128.0F / 255.0F);
        CHECK(approx(white.r, 1.0F, 1e-3F) && approx(white.g, 1.0F, 1e-3F) && approx(white.b, 1.0F, 1e-3F));
        // Studio limited black (Y=16, Cb=128, Cr=128) -> (0, 0, 0)
        const auto black = eval_effect_rgb(eff, 16.0F / 255.0F, 128.0F / 255.0F, 128.0F / 255.0F);
        CHECK(approx(black.r, 0.0F, 1e-3F) && approx(black.g, 0.0F, 1e-3F) && approx(black.b, 0.0F, 1e-3F));

        progpu_native_external_texture_release(lease);
    }

    // BT.709 full NV12
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_FULL,
            1920U, 1080U);
        desc.primary_handle = 0xA2U;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);

        progpu_native_scene_image_effect eff{};
        CHECK(progpu_native_external_texture_fill_image_effect(lease, &eff) == PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(eff.flags0[0] == 1.0F && eff.flags0[1] == 0.0F);
        CHECK(approx(eff.yuv_range[0], 0.0F) && approx(eff.yuv_range[1], 1.0F));
        CHECK(approx(eff.yuv_red[2], 1.5748F));
        CHECK(approx(eff.yuv_blue[1], 1.8556F));
        const auto white = eval_effect_rgb(eff, 1.0F, 128.0F / 255.0F, 128.0F / 255.0F);
        CHECK(approx(white.r, 1.0F, 1e-3F) && approx(white.g, 1.0F, 1e-3F) && approx(white.b, 1.0F, 1e-3F));

        progpu_native_external_texture_release(lease);
    }

    // BT.2020 PQ limited P010 (10-bit in high bits of 16-bit UNORM)
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_P010,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED,
            3840U, 2160U);
        desc.primary_handle = 0xA3U;
        desc.hdr_max_luminance_nits = 0.0F; // defaults to 1000 nits for PQ
        desc.origin_bottom_left = 1U;
        desc.rotation_quarter_turns = 1U; // 90 CW
        desc.flip_x = 1U;

        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
            PROGPU_NATIVE_STATUS_SUCCESS);

        progpu_native_scene_image_effect eff{};
        CHECK(progpu_native_external_texture_fill_image_effect(lease, &eff) == PROGPU_NATIVE_STATUS_SUCCESS);
        // flags0[1] MUST remain 0.0F (reserved strictly for requires_effect_mask / NativeImageRole::Mask).
        CHECK(eff.flags0[0] == 1.0F && eff.flags0[1] == 0.0F);
        CHECK(eff.texture0[2] == 0.0F && eff.texture0[3] == 0.0F);
        CHECK(approx(eff.yuv_red[2], 1.4746F));
        CHECK(approx(eff.yuv_blue[1], 1.8814F));
        CHECK(approx(eff.yuv_red[3], 1000.0F));
        CHECK(approx(eff.yuv_green[3], 400.0F));
        const std::uint32_t expected_ext_flags =
            PROGPU_NATIVE_IMAGE_EFFECT_EXT_ORIGIN_BOTTOM_LEFT |
            PROGPU_NATIVE_IMAGE_EFFECT_EXT_FLIP_X |
            (1U << PROGPU_NATIVE_IMAGE_EFFECT_EXT_ROTATION_SHIFT) |
            PROGPU_NATIVE_IMAGE_EFFECT_EXT_HDR_PQ;
        CHECK(static_cast<std::uint32_t>(eff.yuv_blue[3] + 0.5F) == expected_ext_flags);

        // P010 studio white: 10-bit Y = 940 shifted left 6 = 60160 / 65535; Cb/Cr = 512 << 6 = 32768 / 65535.
        const auto white = eval_effect_rgb(eff, (940.0F * 64.0F) / 65535.0F, (512.0F * 64.0F) / 65535.0F, (512.0F * 64.0F) / 65535.0F);
        CHECK(approx(white.r, 1.0F, 1e-3F) && approx(white.g, 1.0F, 1e-3F) && approx(white.b, 1.0F, 1e-3F));
        const auto black = eval_effect_rgb(eff, (64.0F * 64.0F) / 65535.0F, (512.0F * 64.0F) / 65535.0F, (512.0F * 64.0F) / 65535.0F);
        CHECK(approx(black.r, 0.0F, 1e-3F) && approx(black.g, 0.0F, 1e-3F) && approx(black.b, 0.0F, 1e-3F));

        // Verify UV affine transform stays inside [0, 1]^2 for all 4 unit corners.
        progpu_native_affine_2d uv{};
        CHECK(progpu_native_external_texture_fill_uv_transform(lease, &uv) == PROGPU_NATIVE_STATUS_SUCCESS);
        for (float u : {0.0F, 1.0F}) {
            for (float v : {0.0F, 1.0F}) {
                const float tu = uv.m11 * u + uv.m21 * v + uv.m31;
                const float tv = uv.m12 * u + uv.m22 * v + uv.m32;
                CHECK(tu >= -1e-4F && tu <= 1.0F + 1e-4F);
                CHECK(tv >= -1e-4F && tv <= 1.0F + 1e-4F);
            }
        }

        progpu_native_external_texture_release(lease);
    }

    // Packed RGBA8 premultiplied vs straight alpha carries bit 6 in yuv_blue[3] while keeping texture0[2..3] == 0.
    for (bool premul : {false, true}) {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW,
            PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            256U, 256U);
        desc.primary_handle = 0xA4U;
        if (premul) {
            desc.flags |= PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_PREMULTIPLIED_ALPHA;
        }
        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import(nullptr, &desc, &lease) == PROGPU_NATIVE_STATUS_SUCCESS);
        progpu_native_scene_image_effect eff{};
        CHECK(progpu_native_external_texture_fill_image_effect(lease, &eff) == PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(eff.flags0[0] == 0.0F && eff.flags0[1] == 0.0F);
        CHECK(eff.texture0[2] == 0.0F && eff.texture0[3] == 0.0F);
        const std::uint32_t expected = premul
            ? static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_PREMULTIPLIED)
            : 0U;
        CHECK(static_cast<std::uint32_t>(eff.yuv_blue[3] + 0.5F) == expected);
        progpu_native_external_texture_release(lease);
    }
}

void test_os_handles_without_hooks_return_unsupported() {
    mock_platform_state st{};

    // Every OS-native external handle kind MUST return PROGPU_NATIVE_STATUS_UNSUPPORTED
    // when no platform importer hook is installed, and MUST NOT invoke owner_release.
    const std::uint32_t os_kinds[] = {
        PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
        PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF,
        PROGPU_NATIVE_EXTERNAL_TEXTURE_AHARDWAREBUFFER,
        PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE,
        PROGPU_NATIVE_EXTERNAL_TEXTURE_DAWN_SHARED_MEMORY,
        PROGPU_NATIVE_EXTERNAL_TEXTURE_WEBGPU_VIDEO_FRAME
    };

    for (std::uint32_t kind : os_kinds) {
        auto desc = make_base_desc(
            kind,
            PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            128U, 128U);
        desc.owner_user_data = &st;
        desc.owner_release = mock_owner_release;
        if (kind == PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF) {
            desc.drm_fourcc = PROGPU_NATIVE_DRM_FORMAT_ABGR8888;
            desc.plane_count = 1U;
            desc.planes[0] = {9, 0ULL, 128U * 4U, 0U};
        } else {
            desc.primary_handle = 0x5555U;
        }

        progpu_native_external_texture_lease* lease = reinterpret_cast<progpu_native_external_texture_lease*>(0x1U);
        CHECK(progpu_native_external_texture_import(nullptr, &desc, &lease) ==
            PROGPU_NATIVE_STATUS_UNSUPPORTED);
        CHECK(lease == nullptr);
    }
    CHECK(st.owner_releases == 0U);

    // SAME_DEVICE_VIEW without hooks continues to succeed directly (both packed and planar).
    {
        auto desc = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW,
            PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED,
            640U, 360U);
        desc.primary_handle = 0x7001U;
        desc.secondary_handle = 0x7002U;
        progpu_native_external_texture_lease* lease = nullptr;
        CHECK(progpu_native_external_texture_import(nullptr, &desc, &lease) == PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(lease != nullptr);
        progpu_native_scene_external_image_binding bindings[2]{};
        std::size_t count = 0U;
        CHECK(progpu_native_external_texture_get_scene_bindings(lease, bindings, 2U, &count) ==
            PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(count == 2U);
        CHECK(bindings[0].texture_view == 0x7001U);
        CHECK(bindings[1].texture_view == 0x7002U);
        progpu_native_external_texture_release(lease);
    }
}

void test_fence_lifecycle_and_retirement_polling() {
    mock_platform_state st{};
    const auto hooks = make_mock_hooks(&st);

    auto desc = make_base_desc(
        PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE,
        PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8,
        PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
        1920U, 1080U);
    desc.primary_handle = 0xDEAD0001U;
    desc.uses_keyed_mutex = 1U;
    desc.acquire_key = 7ULL;
    desc.release_key = 8ULL;

    progpu_native_external_texture_lease* lease = nullptr;
    CHECK(progpu_native_external_texture_import_with_hooks(nullptr, &desc, &hooks, &lease) ==
        PROGPU_NATIVE_STATUS_SUCCESS);

    // End access before begin must fail closed.
    CHECK(progpu_native_external_texture_end_access(lease, 10U, nullptr) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Begin access with explicit DXGI keyed mutex fence.
    progpu_native_external_fence acq{};
    acq.struct_size = sizeof(acq);
    acq.kind = PROGPU_NATIVE_EXTERNAL_FENCE_DXGI_KEYED_MUTEX;
    acq.handle_or_fd = 0xDEAD0001ULL;
    acq.signal_value = 7ULL;
    CHECK(progpu_native_external_texture_begin_access(lease, &acq) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(st.begin_fences == 1U);
    CHECK(st.last_begin_fence_kind == PROGPU_NATIVE_EXTERNAL_FENCE_DXGI_KEYED_MUTEX);
    CHECK(st.last_begin_fence_value == 7ULL);

    // Re-entrant begin access must fail closed.
    CHECK(progpu_native_external_texture_begin_access(lease, &acq) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // While access is active, poll_retired must report 0 (not retired).
    std::uint8_t retired = 1U;
    CHECK(progpu_native_external_texture_poll_retired(lease, nullptr, 0U, &retired) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(retired == 0U);

    // End access recording submission 42.
    progpu_native_external_fence rel{};
    rel.struct_size = sizeof(rel);
    CHECK(progpu_native_external_texture_end_access(lease, 42ULL, &rel) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(st.end_fences == 1U);
    CHECK(rel.signal_value == 42ULL);

    // Non-blocking poll while GPU is only at submission 41 -> still not retired.
    st.completed_submission = 41ULL;
    CHECK(progpu_native_external_texture_poll_retired(lease, nullptr, 0U, &retired) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(retired == 0U);

    // Blocking wait advances mock GPU completion to 42 -> retired == 1.
    CHECK(progpu_native_external_texture_poll_retired(lease, nullptr, 1U, &retired) ==
        PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(retired == 1U);

    // Test every other fence kind (MTL_SHARED_EVENT, SYNC_FD, D3D12_FENCE_NT_HANDLE, DAWN_SHARED_FENCE).
    const std::uint32_t fence_kinds[] = {
        PROGPU_NATIVE_EXTERNAL_FENCE_MTL_SHARED_EVENT,
        PROGPU_NATIVE_EXTERNAL_FENCE_SYNC_FD,
        PROGPU_NATIVE_EXTERNAL_FENCE_D3D12_FENCE_NT_HANDLE,
        PROGPU_NATIVE_EXTERNAL_FENCE_DAWN_SHARED_FENCE
    };
    for (std::uint32_t k : fence_kinds) {
        progpu_native_external_fence f{};
        f.struct_size = sizeof(f);
        f.kind = k;
        f.handle_or_fd = k == PROGPU_NATIVE_EXTERNAL_FENCE_SYNC_FD ? 5ULL : 0xBEEF0001ULL;
        f.signal_value = 99ULL;
        CHECK(progpu_native_external_texture_begin_access(lease, &f) == PROGPU_NATIVE_STATUS_SUCCESS);
        CHECK(progpu_native_external_texture_end_access(lease, 0ULL, nullptr) == PROGPU_NATIVE_STATUS_SUCCESS);
    }

    // Invalid fence kind / negative sync_fd must fail closed.
    progpu_native_external_fence bad_fence{};
    bad_fence.struct_size = sizeof(bad_fence);
    bad_fence.kind = PROGPU_NATIVE_EXTERNAL_FENCE_SYNC_FD;
    bad_fence.handle_or_fd = static_cast<std::uint64_t>(static_cast<std::int64_t>(-1));
    CHECK(progpu_native_external_texture_begin_access(lease, &bad_fence) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    progpu_native_external_texture_release(lease);
}

void test_invalid_descriptors_fail_closed() {
    CHECK(progpu_native_external_texture_validate_desc(nullptr) ==
        PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    // Odd dimensions on NV12 must reject.
    {
        auto d = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED,
            1921U, 1080U);
        d.primary_handle = 1U;
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    }

    // SRGB color space on planar NV12 must reject.
    {
        auto d = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_NV12,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            1920U, 1080U);
        d.primary_handle = 1U;
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    }

    // DMA-BUF with insufficient stride or incompatible fourcc must reject.
    {
        auto d = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF,
            PROGPU_NATIVE_EXTERNAL_FORMAT_BGRA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            100U, 100U);
        d.drm_fourcc = PROGPU_NATIVE_DRM_FORMAT_XRGB8888;
        d.plane_count = 1U;
        d.planes[0] = {10, 0ULL, 399U, 0U}; // needs >= 400
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

        d.planes[0].stride_bytes = 400U;
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_SUCCESS);

        d.drm_fourcc = PROGPU_NATIVE_DRM_FORMAT_NV12; // incompatible with BGRA8
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    }

    // Planar SAME_DEVICE_VIEW without secondary chroma handle must reject.
    {
        auto d = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW,
            PROGPU_NATIVE_EXTERNAL_FORMAT_P010,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED,
            1920U, 1080U);
        d.primary_handle = 0x10U;
        d.secondary_handle = 0U;
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    }

    // Keyed mutex on IOSurface must reject.
    {
        auto d = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_BGRA8,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB,
            64U, 64U);
        d.primary_handle = 0x10U;
        d.uses_keyed_mutex = 1U;
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    }

    // MaxFALL > MaxCLL or NaN nits must reject.
    {
        auto d = make_base_desc(
            PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE,
            PROGPU_NATIVE_EXTERNAL_FORMAT_P010,
            PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED,
            1920U, 1080U);
        d.primary_handle = 0x10U;
        d.hdr_max_luminance_nits = 500.0F;
        d.hdr_max_fall_nits = 800.0F;
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

        d.hdr_max_luminance_nits = std::numeric_limits<float>::quiet_NaN();
        d.hdr_max_fall_nits = 0.0F;
        CHECK(progpu_native_external_texture_validate_desc(&d) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    }
}

void test_upgraded_rhi_video_imports() {
    // DX12 shared video surface validation + diagnostics count.
    progpu_native_dx12_engine_options dx_opts{};
    dx_opts.struct_size = sizeof(dx_opts);
    dx_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    dx_opts.adapter_abi_version = PROGPU_NATIVE_DX12_ADAPTER_ABI_VERSION;
    dx_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA16_FLOAT;
    dx_opts.frames_in_flight = 3U;
    dx_opts.upload_ring_bytes_per_frame = 64U * 1024U;
    progpu_native_dx12_engine* dx_eng = nullptr;
    CHECK(progpu_native_dx12_engine_create(&dx_opts, nullptr, &dx_eng) == PROGPU_NATIVE_STATUS_SUCCESS);

    progpu_native_video_surface_desc v{};
    v.struct_size = sizeof(v);
    v.pixel_format = PROGPU_NATIVE_VIDEO_FORMAT_P010;
    v.color_matrix = PROGPU_NATIVE_VIDEO_MATRIX_BT2020;
    v.transfer_function = PROGPU_NATIVE_VIDEO_TRANSFER_ST2084_PQ;
    v.full_range = 0U;
    v.width = 3840U;
    v.height = 2160U;
    v.flags = PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX;
    v.max_cll_nits = 1000.0F;
    v.max_fall_nits = 400.0F;
    v.resource_id = 55U;
    v.generation = 1U;
    v.shared_handle_or_fd = 0xCAFE1000ULL;

    CHECK(progpu_native_dx12_import_shared_video_surface(dx_eng, &v) == PROGPU_NATIVE_STATUS_SUCCESS);
    progpu_native_dx12_rhi_diagnostics dx_diag{};
    dx_diag.struct_size = sizeof(dx_diag);
    CHECK(progpu_native_dx12_get_rhi_diagnostics(dx_eng, &dx_diag) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(dx_diag.bound_external_resources == 1U);

    // Reject zero generation, HDR PQ with BT.601, MaxFALL > MaxCLL, identical Y/UV plane handles.
    auto bad = v;
    bad.generation = 0U;
    CHECK(progpu_native_dx12_import_shared_video_surface(dx_eng, &bad) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    bad = v;
    bad.color_matrix = PROGPU_NATIVE_VIDEO_MATRIX_BT601;
    CHECK(progpu_native_dx12_import_shared_video_surface(dx_eng, &bad) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    bad = v;
    bad.max_fall_nits = 1500.0F;
    CHECK(progpu_native_dx12_import_shared_video_surface(dx_eng, &bad) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    bad = v;
    bad.shared_handle_or_fd = 0U;
    bad.y_plane_handle = 0x10U;
    bad.uv_plane_handle = 0x10U;
    CHECK(progpu_native_dx12_import_shared_video_surface(dx_eng, &bad) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);

    CHECK(progpu_native_dx12_unbind_video_surface(dx_eng, 55U) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(progpu_native_dx12_get_rhi_diagnostics(dx_eng, &dx_diag) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(dx_diag.bound_external_resources == 0U);
    progpu_native_dx12_engine_destroy(dx_eng);

    // Vulkan & Metal must reject DXGI keyed mutex flag and count valid imported surfaces.
    progpu_native_vk_external_options vk_opts{};
    vk_opts.struct_size = sizeof(vk_opts);
    vk_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    vk_opts.interop_abi_version = PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION;
    vk_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_BGRA8_UNORM;
    vk_opts.vk_device = 0x11U;
    vk_opts.vk_queue = 0x12U;
    progpu_native_vk_engine* vk_eng = nullptr;
    CHECK(progpu_native_vk_engine_create_external(&vk_opts, &vk_eng) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(progpu_native_vk_import_external_video_surface(vk_eng, &v) == PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    v.flags = PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_IS_INITIALIZED;
    CHECK(progpu_native_vk_import_external_video_surface(vk_eng, &v) == PROGPU_NATIVE_STATUS_SUCCESS);
    progpu_native_rhi_interop_stats vk_stats{};
    vk_stats.struct_size = sizeof(vk_stats);
    CHECK(progpu_native_vk_get_stats(vk_eng, &vk_stats) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(vk_stats.bound_external_images == 1U);
    progpu_native_vk_engine_destroy(vk_eng);

    progpu_native_mtl_external_options mtl_opts{};
    mtl_opts.struct_size = sizeof(mtl_opts);
    mtl_opts.native_abi_version = PROGPU_NATIVE_ABI_VERSION;
    mtl_opts.interop_abi_version = PROGPU_NATIVE_RHI_INTEROP_ABI_VERSION;
    mtl_opts.target_format = PROGPU_NATIVE_TEXTURE_FORMAT_RGBA16_FLOAT;
    mtl_opts.mtl_device = 0x21U;
    mtl_opts.mtl_command_queue = 0x22U;
    progpu_native_mtl_engine* mtl_eng = nullptr;
    CHECK(progpu_native_mtl_engine_create_external(&mtl_opts, &mtl_eng) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(progpu_native_mtl_import_iosurface_video(mtl_eng, &v) == PROGPU_NATIVE_STATUS_SUCCESS);
    progpu_native_rhi_interop_stats mtl_stats{};
    mtl_stats.struct_size = sizeof(mtl_stats);
    CHECK(progpu_native_mtl_get_stats(mtl_eng, &mtl_stats) == PROGPU_NATIVE_STATUS_SUCCESS);
    CHECK(mtl_stats.bound_external_images == 1U);
    progpu_native_mtl_engine_destroy(mtl_eng);
}

} // namespace

int main() {
    test_all_seven_handle_kinds_and_refcounting();
    test_image_effect_yuv_pq_and_orientation_math();
    test_os_handles_without_hooks_return_unsupported();
    test_fence_lifecycle_and_retirement_polling();
    test_invalid_descriptors_fail_closed();
    test_upgraded_rhi_video_imports();
    std::printf("progpu_native_external_texture_tests: ALL PASSED\n");
    return 0;
}
