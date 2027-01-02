#include "progpu_native_external_texture.h"

#if defined(PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE)
#include "progpu_native_engine.hpp"
#include "progpu_webgpu_compat.hpp"
#endif

#include <array>
#include <atomic>
#include <cmath>
#include <cstddef>
#include <cstdint>
#include <cstring>
#include <limits>
#include <memory>
#include <mutex>
#include <new>

namespace {

constexpr std::uint32_t kKnownExternalTextureFlags =
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_PREMULTIPLIED_ALPHA |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_IS_INITIALIZED |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X |
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y;

constexpr bool is_planar_format(std::uint32_t format) noexcept {
    return format == PROGPU_NATIVE_EXTERNAL_FORMAT_NV12 ||
        format == PROGPU_NATIVE_EXTERNAL_FORMAT_P010;
}

constexpr bool is_hdr_pq_color_space(std::uint32_t color_space) noexcept {
    return color_space == PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED ||
        color_space == PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_FULL;
}

constexpr bool is_full_range_color_space(std::uint32_t color_space) noexcept {
    return color_space == PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB ||
        color_space == PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_FULL ||
        color_space == PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_FULL ||
        color_space == PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_FULL;
}

constexpr std::uint32_t min_plane_stride_bytes(
    std::uint32_t pixel_format,
    std::uint32_t width,
    std::uint32_t plane_index) noexcept {
    switch (pixel_format) {
        case PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8:
        case PROGPU_NATIVE_EXTERNAL_FORMAT_BGRA8:
            return plane_index == 0U ? width * 4U : 0U;
        case PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA16F:
            return plane_index == 0U ? width * 8U : 0U;
        case PROGPU_NATIVE_EXTERNAL_FORMAT_NV12:
            return plane_index <= 1U ? width : 0U;
        case PROGPU_NATIVE_EXTERNAL_FORMAT_P010:
            return plane_index <= 1U ? width * 2U : 0U;
        default:
            return 0U;
    }
}

bool drm_fourcc_compatible_with_format(
    std::uint32_t drm_fourcc,
    std::uint32_t pixel_format) noexcept {
    switch (drm_fourcc) {
        case PROGPU_NATIVE_DRM_FORMAT_XRGB8888:
        case PROGPU_NATIVE_DRM_FORMAT_ARGB8888:
        case PROGPU_NATIVE_DRM_FORMAT_XBGR8888:
        case PROGPU_NATIVE_DRM_FORMAT_ABGR8888:
            return pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8 ||
                pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_BGRA8;
        case PROGPU_NATIVE_DRM_FORMAT_NV12:
            return pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_NV12;
        case PROGPU_NATIVE_DRM_FORMAT_P010:
            return pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_P010;
        case PROGPU_NATIVE_DRM_FORMAT_ABGR16161616F:
            return pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA16F;
        default:
            return drm_fourcc != 0U;
    }
}

bool validate_fence_impl(
    const progpu_native_external_fence* fence,
    bool allow_zero_initialized_none,
    bool allow_implicit_keyed_mutex_handle) noexcept {
    if (fence == nullptr) {
        return true;
    }
    if (fence->kind == PROGPU_NATIVE_EXTERNAL_FENCE_NONE) {
        return allow_zero_initialized_none
            ? (fence->struct_size == 0U || fence->struct_size >= sizeof(progpu_native_external_fence))
            : (fence->struct_size >= sizeof(progpu_native_external_fence));
    }
    if (fence->struct_size < sizeof(progpu_native_external_fence) ||
        fence->kind > PROGPU_NATIVE_EXTERNAL_FENCE_DAWN_SHARED_FENCE) {
        return false;
    }
    if (fence->kind == PROGPU_NATIVE_EXTERNAL_FENCE_SYNC_FD) {
        const auto fd = static_cast<std::int64_t>(fence->handle_or_fd);
        return fd >= 0 && fd <= static_cast<std::int64_t>(std::numeric_limits<std::int32_t>::max());
    }
    if (fence->kind == PROGPU_NATIVE_EXTERNAL_FENCE_DXGI_KEYED_MUTEX) {
        return allow_implicit_keyed_mutex_handle || fence->handle_or_fd != 0U;
    }
    return fence->handle_or_fd != 0U;
}

progpu_native_status validate_desc_impl(
    const progpu_native_external_texture_desc* desc) noexcept {
    if (desc == nullptr ||
        desc->struct_size < sizeof(progpu_native_external_texture_desc) ||
        desc->abi_version != PROGPU_NATIVE_EXTERNAL_TEXTURE_ABI_VERSION ||
        desc->handle_kind < PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE ||
        desc->handle_kind > PROGPU_NATIVE_EXTERNAL_TEXTURE_WEBGPU_VIDEO_FRAME ||
        desc->pixel_format < PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8 ||
        desc->pixel_format > PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA16F ||
        desc->color_space > PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_FULL ||
        desc->resource_id == 0U ||
        desc->generation == 0U ||
        desc->width == 0U ||
        desc->height == 0U ||
        desc->width > PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_DIMENSION ||
        desc->height > PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_DIMENSION ||
        desc->plane_count > PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES ||
        (desc->flags & ~kKnownExternalTextureFlags) != 0U ||
        desc->uses_keyed_mutex > 1U ||
        desc->origin_bottom_left > 1U ||
        desc->rotation_quarter_turns > 3U ||
        desc->flip_x > 1U ||
        desc->flip_y > 1U ||
        desc->reserved_pad[0] != 0U ||
        desc->reserved_pad[1] != 0U ||
        desc->reserved_pad[2] != 0U ||
        !std::isfinite(desc->hdr_max_luminance_nits) ||
        !std::isfinite(desc->hdr_max_fall_nits) ||
        desc->hdr_max_luminance_nits < 0.0F ||
        desc->hdr_max_luminance_nits > 10000.0F ||
        desc->hdr_max_fall_nits < 0.0F ||
        desc->hdr_max_fall_nits > 10000.0F ||
        (desc->hdr_max_luminance_nits > 0.0F &&
         desc->hdr_max_fall_nits > desc->hdr_max_luminance_nits)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const bool planar = is_planar_format(desc->pixel_format);
    if (planar) {
        if (desc->width < 2U || desc->height < 2U ||
            (desc->width & 1U) != 0U || (desc->height & 1U) != 0U ||
            desc->color_space == PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }
    } else if ((desc->flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR) != 0U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const bool keyed_mutex_flag =
        desc->uses_keyed_mutex != 0U ||
        (desc->flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX) != 0U;
    if (keyed_mutex_flag &&
        desc->handle_kind != PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE &&
        desc->handle_kind != PROGPU_NATIVE_EXTERNAL_TEXTURE_DAWN_SHARED_MEMORY) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    if (!validate_fence_impl(&desc->acquire_fence, true, keyed_mutex_flag)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    switch (desc->handle_kind) {
        case PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE:
            if (desc->primary_handle == 0U ||
                desc->iosurface_plane_index >= PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            break;

        case PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF: {
            if (desc->drm_fourcc == 0U ||
                !drm_fourcc_compatible_with_format(desc->drm_fourcc, desc->pixel_format) ||
                desc->plane_count == 0U ||
                (planar && desc->plane_count < 2U)) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            for (std::uint32_t i = 0U; i < desc->plane_count; ++i) {
                const auto& plane = desc->planes[i];
                if (plane.fd_or_handle < 0 ||
                    plane.fd_or_handle > static_cast<std::int64_t>(std::numeric_limits<std::int32_t>::max()) ||
                    plane.plane_index >= PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES ||
                    plane.stride_bytes == 0U) {
                    return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
                }
                const std::uint32_t min_stride =
                    min_plane_stride_bytes(desc->pixel_format, desc->width, plane.plane_index);
                if (min_stride != 0U && plane.stride_bytes < min_stride) {
                    return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
                }
            }
            break;
        }

        case PROGPU_NATIVE_EXTERNAL_TEXTURE_AHARDWAREBUFFER:
        case PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE:
        case PROGPU_NATIVE_EXTERNAL_TEXTURE_DAWN_SHARED_MEMORY:
        case PROGPU_NATIVE_EXTERNAL_TEXTURE_WEBGPU_VIDEO_FRAME:
            if (desc->primary_handle == 0U) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            break;

        case PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW:
            if (desc->primary_handle == 0U || (planar && desc->secondary_handle == 0U)) {
                return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
            }
            break;

        default:
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_scene_image_effect compute_image_effect_impl(
    const progpu_native_external_texture_desc& desc) noexcept {
    progpu_native_scene_image_effect effect{};
    effect.struct_size = sizeof(progpu_native_scene_image_effect);

    // Identity RGBA color matrix (inactive unless flags0[2] == 1.0F).
    effect.color_matrix_red[0] = 1.0F;
    effect.color_matrix_green[1] = 1.0F;
    effect.color_matrix_blue[2] = 1.0F;
    effect.color_matrix_alpha[3] = 1.0F;

    // Neutral pass-through brightness=0, contrast=1, saturation=1, grayscale=0.
    effect.effects0[0] = 0.0F;
    effect.effects0[1] = 1.0F;
    effect.effects0[2] = 1.0F;
    effect.effects0[3] = 0.0F;

    // Texture dimensions (> 0 required by is_valid_semantic_image_effect); [2..3] = 0.
    effect.texture0[0] = static_cast<float>(desc.width);
    effect.texture0[1] = static_cast<float>(desc.height);
    effect.texture0[2] = 0.0F;
    effect.texture0[3] = 0.0F;

    const bool planar = is_planar_format(desc.pixel_format);
    const bool pq = is_hdr_pq_color_space(desc.color_space);
    const bool full_range = is_full_range_color_space(desc.color_space);
    const bool p010 = desc.pixel_format == PROGPU_NATIVE_EXTERNAL_FORMAT_P010;

    effect.flags0[0] = planar ? 1.0F : 0.0F;
    // flags0[1] is strictly reserved for requires_effect_mask (NativeImageRole::Mask).
    // HDR10 ST.2084 PQ and premultiplied alpha travel in yuv_blue[3] instead.
    effect.flags0[1] = 0.0F;
    effect.flags0[2] = 0.0F;
    effect.flags0[3] = 0.0F;

    if (planar && (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR) != 0U) {
        effect.flags |= PROGPU_NATIVE_SCENE_IMAGE_EFFECT_UNFILTERABLE_PLANAR;
    }

    if (planar) {
        if (p010) {
            constexpr float kDenom = 65535.0F;
            if (full_range) {
                effect.yuv_range[0] = 0.0F;
                effect.yuv_range[1] = kDenom / (1023.0F * 64.0F);
                effect.yuv_range[2] = (512.0F * 64.0F) / kDenom;
                effect.yuv_range[3] = kDenom / (1023.0F * 64.0F);
            } else {
                effect.yuv_range[0] = (64.0F * 64.0F) / kDenom;
                effect.yuv_range[1] = kDenom / (876.0F * 64.0F);
                effect.yuv_range[2] = (512.0F * 64.0F) / kDenom;
                effect.yuv_range[3] = kDenom / (896.0F * 64.0F);
            }
        } else if (full_range) {
            effect.yuv_range[0] = 0.0F;
            effect.yuv_range[1] = 1.0F;
            effect.yuv_range[2] = 128.0F / 255.0F;
            effect.yuv_range[3] = 1.0F;
        } else {
            effect.yuv_range[0] = 16.0F / 255.0F;
            effect.yuv_range[1] = 255.0F / 219.0F;
            effect.yuv_range[2] = 128.0F / 255.0F;
            effect.yuv_range[3] = 255.0F / 224.0F;
        }

        switch (desc.color_space) {
            case PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_LIMITED:
            case PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_FULL:
                effect.yuv_red[0] = 1.0F;
                effect.yuv_red[1] = 0.0F;
                effect.yuv_red[2] = 1.402F;
                effect.yuv_green[0] = 1.0F;
                effect.yuv_green[1] = -0.344136F;
                effect.yuv_green[2] = -0.714136F;
                effect.yuv_blue[0] = 1.0F;
                effect.yuv_blue[1] = 1.772F;
                effect.yuv_blue[2] = 0.0F;
                break;

            case PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED:
            case PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_FULL:
                effect.yuv_red[0] = 1.0F;
                effect.yuv_red[1] = 0.0F;
                effect.yuv_red[2] = 1.4746F;
                effect.yuv_green[0] = 1.0F;
                effect.yuv_green[1] = -0.164553F;
                effect.yuv_green[2] = -0.571353F;
                effect.yuv_blue[0] = 1.0F;
                effect.yuv_blue[1] = 1.8814F;
                effect.yuv_blue[2] = 0.0F;
                break;

            case PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED:
            case PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_FULL:
            default:
                effect.yuv_red[0] = 1.0F;
                effect.yuv_red[1] = 0.0F;
                effect.yuv_red[2] = 1.5748F;
                effect.yuv_green[0] = 1.0F;
                effect.yuv_green[1] = -0.187324F;
                effect.yuv_green[2] = -0.468124F;
                effect.yuv_blue[0] = 1.0F;
                effect.yuv_blue[1] = 1.8556F;
                effect.yuv_blue[2] = 0.0F;
                break;
        }
    } else {
        effect.yuv_range[0] = 0.0F;
        effect.yuv_range[1] = 1.0F;
        effect.yuv_range[2] = 0.0F;
        effect.yuv_range[3] = 1.0F;
        effect.yuv_red[0] = 1.0F;
        effect.yuv_green[1] = 1.0F;
        effect.yuv_blue[2] = 1.0F;
    }

    // Carry mastering HDR nits and packed orientation/PQ/alpha flags in the unused .w lanes
    // (ImageEffect.wgsl uses .xyz for YUV; is_valid_semantic_image_effect checks finiteness).
    const float effective_max_cll = desc.hdr_max_luminance_nits > 0.0F
        ? desc.hdr_max_luminance_nits
        : (pq ? 1000.0F : 0.0F);
    const float effective_max_fall = desc.hdr_max_fall_nits > 0.0F
        ? desc.hdr_max_fall_nits
        : (pq ? 400.0F : 0.0F);
    const bool origin_bl = desc.origin_bottom_left != 0U ||
        (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT) != 0U;
    const bool flip_x = desc.flip_x != 0U ||
        (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X) != 0U;
    const bool flip_y = desc.flip_y != 0U ||
        (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y) != 0U;
    const bool premultiplied = !planar &&
        (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_PREMULTIPLIED_ALPHA) != 0U;
    std::uint32_t ext_flags =
        (static_cast<std::uint32_t>(desc.rotation_quarter_turns) & 3U)
            << static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_ROTATION_SHIFT);
    if (origin_bl) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_ORIGIN_BOTTOM_LEFT);
    }
    if (flip_x) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_FLIP_X);
    }
    if (flip_y) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_FLIP_Y);
    }
    if (pq) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_HDR_PQ);
    }
    if (premultiplied) {
        ext_flags |= static_cast<std::uint32_t>(PROGPU_NATIVE_IMAGE_EFFECT_EXT_PREMULTIPLIED);
    }

    effect.yuv_red[3] = effective_max_cll;
    effect.yuv_green[3] = effective_max_fall;
    effect.yuv_blue[3] = static_cast<float>(ext_flags);
    return effect;
}

progpu_native_affine_2d compute_uv_transform_impl(
    const progpu_native_external_texture_desc& desc) noexcept {
    // Start with identity on normalized [0, 1]^2 UV coordinates:
    //   u' = m11 * u + m21 * v + m31
    //   v' = m12 * u + m22 * v + m32
    const auto compose = [](
        const progpu_native_affine_2d& a,
        const progpu_native_affine_2d& b) noexcept -> progpu_native_affine_2d {
        return progpu_native_affine_2d{
            a.m11 * b.m11 + a.m21 * b.m12,
            a.m12 * b.m11 + a.m22 * b.m12,
            a.m11 * b.m21 + a.m21 * b.m22,
            a.m12 * b.m21 + a.m22 * b.m22,
            a.m11 * b.m31 + a.m21 * b.m32 + a.m31,
            a.m12 * b.m31 + a.m22 * b.m32 + a.m32
        };
    };

    progpu_native_affine_2d uv{1.0F, 0.0F, 0.0F, 1.0F, 0.0F, 0.0F};

    // Apply clockwise quarter-turn rotation around UV center (0.5, 0.5).
    switch (desc.rotation_quarter_turns & 3U) {
        case 1U: // 90 deg CW: (u, v) -> (v, 1 - u)
            uv = progpu_native_affine_2d{0.0F, -1.0F, 1.0F, 0.0F, 0.0F, 1.0F};
            break;
        case 2U: // 180 deg: (u, v) -> (1 - u, 1 - v)
            uv = progpu_native_affine_2d{-1.0F, 0.0F, 0.0F, -1.0F, 1.0F, 1.0F};
            break;
        case 3U: // 270 deg CW: (u, v) -> (1 - v, u)
            uv = progpu_native_affine_2d{0.0F, 1.0F, -1.0F, 0.0F, 1.0F, 0.0F};
            break;
        default:
            break;
    }

    const bool flip_x = desc.flip_x != 0U ||
        (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X) != 0U;
    const bool flip_y = desc.flip_y != 0U ||
        (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y) != 0U;
    const bool origin_bl = desc.origin_bottom_left != 0U ||
        (desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT) != 0U;

    if (flip_x) {
        uv = compose(progpu_native_affine_2d{-1.0F, 0.0F, 0.0F, 1.0F, 1.0F, 0.0F}, uv);
    }
    if (flip_y != origin_bl) {
        uv = compose(progpu_native_affine_2d{1.0F, 0.0F, 0.0F, -1.0F, 0.0F, 1.0F}, uv);
    }
    return uv;
}

std::mutex& default_hooks_mutex() {
    static std::mutex mutex;
    return mutex;
}

progpu_native_external_texture_platform_hooks& default_hooks_storage() {
    static progpu_native_external_texture_platform_hooks hooks{};
    return hooks;
}

bool copy_default_hooks(progpu_native_external_texture_platform_hooks& out) noexcept {
    std::lock_guard<std::mutex> lock(default_hooks_mutex());
    const auto& stored = default_hooks_storage();
    if (stored.struct_size == 0U) {
        out = {};
        return false;
    }
    out = stored;
    return true;
}

} // namespace

struct progpu_native_external_texture_lease final {
    std::atomic<std::uint32_t> ref_count{1U};
    mutable std::mutex state_mutex;

    progpu_native_external_texture_desc desc{};
    progpu_native_external_texture_platform_hooks hooks{};
    bool has_hooks = false;
    progpu_native_engine* bound_engine = nullptr;

    progpu_native_external_texture_imported_views imported{};
    std::array<progpu_native_scene_external_image_binding, 2U> bindings{};
    std::size_t binding_count = 0U;
    progpu_native_scene_image_effect image_effect{};
    progpu_native_affine_2d uv_transform{};

    bool access_active = false;
    bool retired = true;
    std::uint64_t last_submission_index = 0U;
    progpu_native_external_fence last_acquire_fence{};

    ~progpu_native_external_texture_lease() noexcept {
        release_gpu_resources();
        if (desc.owner_release != nullptr) {
            desc.owner_release(desc.owner_user_data);
        }
    }

    void release_gpu_resources() noexcept {
        const auto release_view = [this](std::uintptr_t view, std::uint8_t owned) noexcept {
            if (view == 0U || owned == 0U) {
                return;
            }
            if (has_hooks && hooks.texture_view_release != nullptr) {
                hooks.texture_view_release(hooks.user_data, view);
                return;
            }
#if defined(PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE)
            if (bound_engine != nullptr) {
                const progpu::native::webgpu::dispatch_scope scope(
                    &bound_engine->webgpu_dispatch);
                wgpuTextureViewRelease(reinterpret_cast<WGPUTextureView>(view));
            }
#endif
        };

        const auto release_texture = [this](std::uintptr_t texture, std::uint8_t owned) noexcept {
            if (texture == 0U || owned == 0U) {
                return;
            }
            if (has_hooks && hooks.texture_release != nullptr) {
                hooks.texture_release(hooks.user_data, texture);
                return;
            }
#if defined(PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE)
            if (bound_engine != nullptr) {
                const progpu::native::webgpu::dispatch_scope scope(
                    &bound_engine->webgpu_dispatch);
                wgpuTextureRelease(reinterpret_cast<WGPUTexture>(texture));
            }
#endif
        };

        release_view(imported.chroma_view, imported.owns_chroma_view);
        release_view(imported.primary_view, imported.owns_primary_view);
        release_texture(imported.chroma_texture, imported.owns_chroma_texture);
        release_texture(imported.primary_texture, imported.owns_primary_texture);
        imported = {};
    }
};

extern "C" {

progpu_native_status progpu_native_external_texture_validate_desc(
    const progpu_native_external_texture_desc* desc) {
    return validate_desc_impl(desc);
}

progpu_native_status progpu_native_external_texture_set_default_hooks(
    const progpu_native_external_texture_platform_hooks* hooks) {
    if (hooks != nullptr &&
        hooks->struct_size < sizeof(progpu_native_external_texture_platform_hooks)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    std::lock_guard<std::mutex> lock(default_hooks_mutex());
    if (hooks == nullptr) {
        default_hooks_storage() = {};
    } else {
        default_hooks_storage() = *hooks;
        default_hooks_storage().struct_size =
            sizeof(progpu_native_external_texture_platform_hooks);
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_import(
    progpu_native_engine* engine,
    const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_lease** out_lease) {
    return progpu_native_external_texture_import_with_hooks(
        engine, desc, nullptr, out_lease);
}

progpu_native_status progpu_native_external_texture_import_with_hooks(
    progpu_native_engine* engine,
    const progpu_native_external_texture_desc* desc,
    const progpu_native_external_texture_platform_hooks* hooks,
    progpu_native_external_texture_lease** out_lease) {
    if (out_lease == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_lease = nullptr;

    if (hooks != nullptr &&
        hooks->struct_size < sizeof(progpu_native_external_texture_platform_hooks)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    const progpu_native_status valid = validate_desc_impl(desc);
    if (valid != PROGPU_NATIVE_STATUS_SUCCESS) {
        return valid;
    }

    progpu_native_external_texture_platform_hooks active_hooks{};
    bool has_hooks = false;
    if (hooks != nullptr) {
        active_hooks = *hooks;
        has_hooks = true;
    } else {
        has_hooks = copy_default_hooks(active_hooks);
    }

    const bool planar = is_planar_format(desc->pixel_format);
    progpu_native_external_texture_imported_views imported{};
    imported.chroma_width = planar ? (desc->width / 2U) : 0U;
    imported.chroma_height = planar ? (desc->height / 2U) : 0U;

    const auto invoke_importer = [&](auto fn) noexcept -> progpu_native_status {
        const progpu_native_status status =
            fn(active_hooks.user_data, engine, desc, &imported);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return status;
        }
        if (imported.primary_view == 0U || (planar && imported.chroma_view == 0U)) {
            return PROGPU_NATIVE_STATUS_INTERNAL_ERROR;
        }
        if (planar) {
            if (imported.chroma_width == 0U) {
                imported.chroma_width = desc->width / 2U;
            }
            if (imported.chroma_height == 0U) {
                imported.chroma_height = desc->height / 2U;
            }
        }
        return PROGPU_NATIVE_STATUS_SUCCESS;
    };

    progpu_native_status import_status = PROGPU_NATIVE_STATUS_SUCCESS;
    bool handled_by_hook = false;

    if (has_hooks) {
        switch (desc->handle_kind) {
            case PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE:
                if (active_hooks.import_metal != nullptr) {
                    handled_by_hook = true;
                    import_status = invoke_importer(active_hooks.import_metal);
                }
                break;
            case PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF:
                if (active_hooks.import_vulkan_dmabuf != nullptr) {
                    handled_by_hook = true;
                    import_status = invoke_importer(active_hooks.import_vulkan_dmabuf);
                }
                break;
            case PROGPU_NATIVE_EXTERNAL_TEXTURE_AHARDWAREBUFFER:
                if (active_hooks.import_ahardwarebuffer != nullptr) {
                    handled_by_hook = true;
                    import_status = invoke_importer(active_hooks.import_ahardwarebuffer);
                }
                break;
            case PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE:
                if (active_hooks.import_dx12_shared_handle != nullptr) {
                    handled_by_hook = true;
                    import_status = invoke_importer(active_hooks.import_dx12_shared_handle);
                }
                break;
            case PROGPU_NATIVE_EXTERNAL_TEXTURE_DAWN_SHARED_MEMORY:
                if (active_hooks.import_dawn_shared_memory != nullptr) {
                    handled_by_hook = true;
                    import_status = invoke_importer(active_hooks.import_dawn_shared_memory);
                }
                break;
            case PROGPU_NATIVE_EXTERNAL_TEXTURE_WEBGPU_VIDEO_FRAME:
                if (active_hooks.import_browser_video_frame != nullptr) {
                    handled_by_hook = true;
                    import_status = invoke_importer(active_hooks.import_browser_video_frame);
                }
                break;
            case PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW:
            default:
                break;
        }
    }

    if (import_status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return import_status;
    }

    if (!handled_by_hook) {
        if (desc->handle_kind == PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW) {
            imported.primary_view = desc->primary_handle;
            imported.owns_primary_view = 1U;
            if (planar) {
                imported.chroma_view = desc->secondary_handle;
                imported.owns_chroma_view = 1U;
            }
            if (has_hooks && active_hooks.texture_view_add_ref != nullptr) {
                active_hooks.texture_view_add_ref(active_hooks.user_data, imported.primary_view);
                if (planar && imported.chroma_view != 0U) {
                    active_hooks.texture_view_add_ref(active_hooks.user_data, imported.chroma_view);
                }
            }
#if defined(PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE)
            else if (engine != nullptr) {
                const progpu::native::webgpu::dispatch_scope scope(&engine->webgpu_dispatch);
                progpu::native::webgpu::texture_view_add_ref(
                    reinterpret_cast<WGPUTextureView>(imported.primary_view));
                if (planar && imported.chroma_view != 0U) {
                    progpu::native::webgpu::texture_view_add_ref(
                        reinterpret_cast<WGPUTextureView>(imported.chroma_view));
                }
            }
#endif
        } else {
            // Never reinterpret raw OS handles (IOSurfaceRef, DMA-BUF fd,
            // AHardwareBuffer*, DXGI HANDLE, Dawn SharedTextureMemory, or
            // browser VideoFrame ID) as WGPUTextureView pointers when no
            // platform importer hook or native backend importer is installed.
            return PROGPU_NATIVE_STATUS_UNSUPPORTED;
        }
    }

    auto lease = std::unique_ptr<progpu_native_external_texture_lease>(
        new (std::nothrow) progpu_native_external_texture_lease{});
    if (!lease) {
        // Release any GPU views acquired above without calling owner_release (caller retains ownership).
        progpu_native_external_texture_lease cleanup{};
        cleanup.hooks = active_hooks;
        cleanup.has_hooks = has_hooks;
        cleanup.bound_engine = engine;
        cleanup.imported = imported;
        cleanup.release_gpu_resources();
        return PROGPU_NATIVE_STATUS_OUT_OF_MEMORY;
    }

    lease->desc = *desc;
    lease->desc.struct_size = sizeof(progpu_native_external_texture_desc);
    lease->hooks = active_hooks;
    lease->has_hooks = has_hooks;
    lease->bound_engine = engine;
    lease->imported = imported;
    lease->image_effect = compute_image_effect_impl(lease->desc);
    lease->uv_transform = compute_uv_transform_impl(lease->desc);

    // Build exact scene external-image bindings sorted by (resource_id, role):
    //   bindings[0] = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY (0)
    //   bindings[1] = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_CHROMA  (1) when planar
    progpu_native_scene_external_image_binding primary{};
    primary.struct_size = sizeof(progpu_native_scene_external_image_binding);
    primary.flags = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_PRIMARY;
    primary.resource_id = desc->resource_id;
    primary.generation = desc->generation;
    primary.texture_view = imported.primary_view;
    primary.width = desc->width;
    primary.height = desc->height;
    lease->bindings[0] = primary;
    lease->binding_count = 1U;

    if (planar) {
        progpu_native_scene_external_image_binding chroma{};
        chroma.struct_size = sizeof(progpu_native_scene_external_image_binding);
        chroma.flags = PROGPU_NATIVE_SCENE_EXTERNAL_IMAGE_CHROMA;
        chroma.resource_id = desc->resource_id;
        chroma.generation = desc->generation;
        chroma.texture_view = imported.chroma_view;
        chroma.width = imported.chroma_width;
        chroma.height = imported.chroma_height;
        lease->bindings[1] = chroma;
        lease->binding_count = 2U;
    }

    *out_lease = lease.release();
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_retain(
    progpu_native_external_texture_lease* lease) {
    if (lease == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    std::uint32_t current = lease->ref_count.load(std::memory_order_relaxed);
    while (current != 0U && current < std::numeric_limits<std::uint32_t>::max()) {
        if (lease->ref_count.compare_exchange_weak(
                current, current + 1U, std::memory_order_acq_rel, std::memory_order_relaxed)) {
            return PROGPU_NATIVE_STATUS_SUCCESS;
        }
    }
    return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
}

void progpu_native_external_texture_release(
    progpu_native_external_texture_lease* lease) {
    if (lease == nullptr) {
        return;
    }
    if (lease->ref_count.fetch_sub(1U, std::memory_order_acq_rel) == 1U) {
        delete lease;
    }
}

progpu_native_status progpu_native_external_texture_get_scene_bindings(
    const progpu_native_external_texture_lease* lease,
    progpu_native_scene_external_image_binding* out_bindings,
    size_t capacity,
    size_t* out_count) {
    if (lease == nullptr || out_count == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_count = lease->binding_count;
    if (out_bindings == nullptr) {
        return capacity == 0U
            ? PROGPU_NATIVE_STATUS_SUCCESS
            : PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (capacity < lease->binding_count) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    for (std::size_t i = 0U; i < lease->binding_count; ++i) {
        out_bindings[i] = lease->bindings[i];
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_fill_image_effect(
    const progpu_native_external_texture_lease* lease,
    progpu_native_scene_image_effect* out_effect) {
    if (lease == nullptr || out_effect == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_effect = lease->image_effect;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_fill_uv_transform(
    const progpu_native_external_texture_lease* lease,
    progpu_native_affine_2d* out_transform) {
    if (lease == nullptr || out_transform == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_transform = lease->uv_transform;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_begin_access(
    progpu_native_external_texture_lease* lease,
    const progpu_native_external_fence* fence) {
    if (lease == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    const bool keyed_mutex = lease->desc.uses_keyed_mutex != 0U ||
        (lease->desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX) != 0U;
    if (!validate_fence_impl(fence, false, keyed_mutex)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    std::lock_guard<std::mutex> lock(lease->state_mutex);
    if (lease->access_active) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    progpu_native_external_fence effective_fence{};
    if (fence != nullptr) {
        effective_fence = *fence;
        effective_fence.struct_size = sizeof(progpu_native_external_fence);
    } else if (lease->desc.acquire_fence.kind != PROGPU_NATIVE_EXTERNAL_FENCE_NONE) {
        effective_fence = lease->desc.acquire_fence;
        effective_fence.struct_size = sizeof(progpu_native_external_fence);
    } else if (keyed_mutex) {
        effective_fence.struct_size = sizeof(progpu_native_external_fence);
        effective_fence.kind = PROGPU_NATIVE_EXTERNAL_FENCE_DXGI_KEYED_MUTEX;
        effective_fence.handle_or_fd = static_cast<std::uint64_t>(lease->desc.primary_handle);
        effective_fence.signal_value = lease->desc.acquire_key;
    }

    if (lease->has_hooks && lease->hooks.begin_fence_access != nullptr) {
        const progpu_native_status status = lease->hooks.begin_fence_access(
            lease->hooks.user_data,
            lease->desc.primary_handle,
            &effective_fence);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return status;
        }
    }

    lease->last_acquire_fence = effective_fence;
    lease->access_active = true;
    lease->retired = false;
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_end_access(
    progpu_native_external_texture_lease* lease,
    uint64_t submission_index,
    progpu_native_external_fence* out_fence) {
    if (lease == nullptr) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    if (out_fence != nullptr &&
        out_fence->struct_size != 0U &&
        out_fence->struct_size < sizeof(progpu_native_external_fence)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    std::lock_guard<std::mutex> lock(lease->state_mutex);
    if (!lease->access_active) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    progpu_native_external_fence release_fence{};
    release_fence.struct_size = sizeof(progpu_native_external_fence);

    if (lease->has_hooks && lease->hooks.end_fence_access != nullptr) {
        const progpu_native_status status = lease->hooks.end_fence_access(
            lease->hooks.user_data,
            lease->desc.primary_handle,
            submission_index,
            &release_fence);
        if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
            return status;
        }
    } else if (lease->desc.uses_keyed_mutex != 0U ||
               (lease->desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX) != 0U) {
        release_fence.kind = PROGPU_NATIVE_EXTERNAL_FENCE_DXGI_KEYED_MUTEX;
        release_fence.handle_or_fd = static_cast<std::uint64_t>(lease->desc.primary_handle);
        release_fence.signal_value = lease->desc.release_key;
    } else if (lease->last_acquire_fence.kind != PROGPU_NATIVE_EXTERNAL_FENCE_NONE) {
        release_fence.kind = lease->last_acquire_fence.kind;
        release_fence.handle_or_fd = lease->last_acquire_fence.handle_or_fd;
        release_fence.signal_value = submission_index != 0U
            ? submission_index
            : lease->last_acquire_fence.signal_value;
    }

    lease->access_active = false;
    lease->last_submission_index = submission_index;
    lease->retired = (submission_index == 0U);

    if (out_fence != nullptr) {
        const std::uint32_t caller_size = out_fence->struct_size >= sizeof(progpu_native_external_fence)
            ? out_fence->struct_size
            : static_cast<std::uint32_t>(sizeof(progpu_native_external_fence));
        *out_fence = release_fence;
        out_fence->struct_size = caller_size;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_poll_retired(
    progpu_native_external_texture_lease* lease,
    progpu_native_engine* engine,
    uint8_t wait,
    uint8_t* out_retired) {
    if (lease == nullptr || out_retired == nullptr || wait > 1U) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }
    *out_retired = 0U;

    std::lock_guard<std::mutex> lock(lease->state_mutex);
    if (lease->access_active) {
        *out_retired = 0U;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }
    if (lease->retired || lease->last_submission_index == 0U) {
        lease->retired = true;
        *out_retired = 1U;
        return PROGPU_NATIVE_STATUS_SUCCESS;
    }

    progpu_native_engine* effective_engine =
        engine != nullptr ? engine : lease->bound_engine;
    std::uint8_t complete = 0U;
    progpu_native_status status = PROGPU_NATIVE_STATUS_UNSUPPORTED;

    if (lease->has_hooks && lease->hooks.poll_submission != nullptr) {
        status = lease->hooks.poll_submission(
            lease->hooks.user_data,
            effective_engine,
            lease->last_submission_index,
            wait,
            &complete);
    } else {
#if defined(PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE)
        if (effective_engine == nullptr) {
            return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
        }
        status = progpu_native_engine_poll_submission(
            effective_engine,
            lease->last_submission_index,
            wait,
            &complete);
#else
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
#endif
    }

    if (status != PROGPU_NATIVE_STATUS_SUCCESS) {
        return status;
    }
    if (complete != 0U) {
        lease->retired = true;
        *out_retired = 1U;
    }
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

progpu_native_status progpu_native_external_texture_get_info(
    const progpu_native_external_texture_lease* lease,
    progpu_native_external_texture_lease_info* out_info) {
    if (lease == nullptr || out_info == nullptr ||
        out_info->struct_size < sizeof(progpu_native_external_texture_lease_info)) {
        return PROGPU_NATIVE_STATUS_INVALID_ARGUMENT;
    }

    std::lock_guard<std::mutex> lock(lease->state_mutex);
    const std::uint32_t caller_size = out_info->struct_size;
    *out_info = {};
    out_info->struct_size = caller_size;
    out_info->handle_kind = lease->desc.handle_kind;
    out_info->pixel_format = lease->desc.pixel_format;
    out_info->color_space = lease->desc.color_space;
    out_info->width = lease->desc.width;
    out_info->height = lease->desc.height;
    out_info->chroma_width = lease->imported.chroma_width;
    out_info->chroma_height = lease->imported.chroma_height;
    out_info->resource_id = lease->desc.resource_id;
    out_info->generation = lease->desc.generation;
    out_info->binding_count = static_cast<std::uint32_t>(lease->binding_count);
    out_info->ref_count = lease->ref_count.load(std::memory_order_acquire);
    out_info->access_active = lease->access_active ? 1U : 0U;
    out_info->retired = lease->retired ? 1U : 0U;
    out_info->origin_bottom_left =
        (lease->desc.origin_bottom_left != 0U ||
         (lease->desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT) != 0U)
            ? 1U : 0U;
    out_info->rotation_quarter_turns = lease->desc.rotation_quarter_turns;
    out_info->flip_x =
        (lease->desc.flip_x != 0U ||
         (lease->desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X) != 0U)
            ? 1U : 0U;
    out_info->flip_y =
        (lease->desc.flip_y != 0U ||
         (lease->desc.flags & PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y) != 0U)
            ? 1U : 0U;
    out_info->is_planar = is_planar_format(lease->desc.pixel_format) ? 1U : 0U;
    out_info->is_hdr_pq = is_hdr_pq_color_space(lease->desc.color_space) ? 1U : 0U;
    out_info->last_submission_index = lease->last_submission_index;
    out_info->hdr_max_luminance_nits = lease->image_effect.yuv_red[3];
    out_info->hdr_max_fall_nits = lease->image_effect.yuv_green[3];
    return PROGPU_NATIVE_STATUS_SUCCESS;
}

} // extern "C"
