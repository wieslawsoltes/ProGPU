#pragma once

#include "progpu_native.h"

#ifdef __cplusplus
extern "C" {
#endif

/*
 * Unified Zero-Copy External Texture & Synchronization Fence C ABI (Pillar 4).
 *
 * Bridges platform-native GPU allocations (Apple IOSurface, Linux DMA-BUF,
 * Android AHardwareBuffer, Windows DXGI Shared Handle + Keyed Mutex, Dawn
 * SharedTextureMemory, same-device WebGPU texture views, and Browser WebGPU
 * GPUExternalTexture / VideoFrame leases) directly into ProGPU's retained
 * scene external-image binding table and single-pass ImageEffect.wgsl YUV/PQ
 * sampling path with zero CPU readback and zero intermediate conversion pass.
 *
 * Lifetime contract:
 *  - On successful import, the returned lease starts with refcount 1 and owns
 *    any imported GPU texture/view references plus the optional owner_release
 *    callback. On failed import, owner_release is never invoked.
 *  - progpu_native_external_texture_retain / _release manage shared zero-copy
 *    ownership atomically across scene frames and producer pools.
 *  - Producers must query progpu_native_external_texture_poll_retired before
 *    recycling a frame buffer so the GPU never reads recycled memory.
 */

enum {
    PROGPU_NATIVE_EXTERNAL_TEXTURE_ABI_VERSION = 1U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES = 4U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_DIMENSION = 16384U
};

typedef enum progpu_native_external_texture_handle_kind {
    PROGPU_NATIVE_EXTERNAL_TEXTURE_NONE = 0U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE = 1U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF = 2U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_AHARDWAREBUFFER = 3U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE = 4U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_DAWN_SHARED_MEMORY = 5U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW = 6U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_WEBGPU_VIDEO_FRAME = 7U
} progpu_native_external_texture_handle_kind;

typedef enum progpu_native_external_fence_kind {
    PROGPU_NATIVE_EXTERNAL_FENCE_NONE = 0U,
    PROGPU_NATIVE_EXTERNAL_FENCE_MTL_SHARED_EVENT = 1U,
    PROGPU_NATIVE_EXTERNAL_FENCE_SYNC_FD = 2U,
    PROGPU_NATIVE_EXTERNAL_FENCE_DXGI_KEYED_MUTEX = 3U,
    PROGPU_NATIVE_EXTERNAL_FENCE_D3D12_FENCE_NT_HANDLE = 4U,
    PROGPU_NATIVE_EXTERNAL_FENCE_DAWN_SHARED_FENCE = 5U
} progpu_native_external_fence_kind;

typedef enum progpu_native_external_pixel_format {
    PROGPU_NATIVE_EXTERNAL_FORMAT_UNKNOWN = 0U,
    PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8 = 1U,
    PROGPU_NATIVE_EXTERNAL_FORMAT_BGRA8 = 2U,
    PROGPU_NATIVE_EXTERNAL_FORMAT_NV12 = 3U,
    PROGPU_NATIVE_EXTERNAL_FORMAT_P010 = 4U,
    PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA16F = 5U
} progpu_native_external_pixel_format;

typedef enum progpu_native_external_color_space {
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB = 0U,
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_LIMITED = 1U,
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_FULL = 2U,
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED = 3U,
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_FULL = 4U,
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED = 5U,
    PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_FULL = 6U
} progpu_native_external_color_space;

typedef enum progpu_native_external_texture_flags {
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_NONE = 0U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_PREMULTIPLIED_ALPHA = 1U << 0U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_IS_INITIALIZED = 1U << 1U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX = 1U << 2U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR = 1U << 3U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT = 1U << 4U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X = 1U << 5U,
    PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y = 1U << 6U
} progpu_native_external_texture_flags;

/*
 * Packed unsigned integer bit flags carried in
 * `progpu_native_scene_image_effect.yuv_blue[3]` (exact in IEEE-754 float32)
 * and consumed by `ImageEffect.wgsl`. `flags0[1]` is strictly reserved for
 * `requires_effect_mask` (`NativeImageRole::Mask`) and is never set for PQ/HDR.
 */
enum {
    PROGPU_NATIVE_IMAGE_EFFECT_EXT_ORIGIN_BOTTOM_LEFT = 1U << 0U,
    PROGPU_NATIVE_IMAGE_EFFECT_EXT_FLIP_X             = 1U << 1U,
    PROGPU_NATIVE_IMAGE_EFFECT_EXT_FLIP_Y             = 1U << 2U,
    PROGPU_NATIVE_IMAGE_EFFECT_EXT_ROTATION_SHIFT     = 3U,
    PROGPU_NATIVE_IMAGE_EFFECT_EXT_ROTATION_MASK      = 3U << 3U,
    PROGPU_NATIVE_IMAGE_EFFECT_EXT_HDR_PQ             = 1U << 5U,
    PROGPU_NATIVE_IMAGE_EFFECT_EXT_PREMULTIPLIED      = 1U << 6U
};

/*
 * Standard DRM fourcc helper values for Linux DMA-BUF external texture import.
 */
enum {
    PROGPU_NATIVE_DRM_FORMAT_XRGB8888 = 0x34325258U, /* 'XR24' */
    PROGPU_NATIVE_DRM_FORMAT_ARGB8888 = 0x34325241U, /* 'AR24' */
    PROGPU_NATIVE_DRM_FORMAT_XBGR8888 = 0x34324258U, /* 'XB24' */
    PROGPU_NATIVE_DRM_FORMAT_ABGR8888 = 0x34324241U, /* 'AB24' */
    PROGPU_NATIVE_DRM_FORMAT_NV12     = 0x3231564EU, /* 'NV12' */
    PROGPU_NATIVE_DRM_FORMAT_P010     = 0x30313050U, /* 'P010' */
    PROGPU_NATIVE_DRM_FORMAT_ABGR16161616F = 0x48344241U /* 'AB4H' */
};

typedef struct progpu_native_external_texture_lease progpu_native_external_texture_lease;

typedef void (*progpu_native_external_texture_owner_release_fn)(void* user_data);

typedef struct progpu_native_external_plane_desc {
    int64_t fd_or_handle;
    uint64_t offset_bytes;
    uint32_t stride_bytes;
    uint32_t plane_index;
} progpu_native_external_plane_desc;

typedef struct progpu_native_external_fence {
    uint32_t struct_size;
    uint32_t kind;         /* progpu_native_external_fence_kind */
    uint64_t handle_or_fd; /* MTLSharedEvent*, sync_fd, IDXGIKeyedMutex*, HANDLE, WGPUSharedFence */
    uint64_t signal_value; /* Event/fence value or keyed-mutex acquire/release key */
    uint64_t timeout_ns;   /* Optional timeout in nanoseconds */
} progpu_native_external_fence;

typedef struct progpu_native_external_texture_desc {
    uint32_t struct_size;
    uint32_t abi_version;            /* Must equal PROGPU_NATIVE_EXTERNAL_TEXTURE_ABI_VERSION */
    uint32_t handle_kind;            /* progpu_native_external_texture_handle_kind */
    uint32_t pixel_format;           /* progpu_native_external_pixel_format */
    uint32_t color_space;            /* progpu_native_external_color_space */
    uint32_t width;
    uint32_t height;
    uint32_t plane_count;            /* 0..4 */
    uint32_t flags;                  /* progpu_native_external_texture_flags */
    uint32_t drm_fourcc;             /* DRM fourcc (required for DMA_BUF) */
    uint64_t drm_modifier;           /* DRM modifier (0 = linear) */
    uint64_t resource_id;            /* Scene external image resource_id (must be non-zero) */
    uint64_t generation;             /* Monotonic frame generation (must be non-zero) */
    uintptr_t primary_handle;        /* IOSurfaceRef / AHardwareBuffer* / HANDLE / SharedTextureMemory / WGPUTextureView / videoFrameId */
    uintptr_t secondary_handle;      /* Optional secondary/chroma WGPUTextureView or plane handle */
    uint32_t iosurface_plane_index;  /* Primary plane index for IOSurface (0..3) */
    uint8_t uses_keyed_mutex;        /* DXGI keyed mutex active flag (0 or 1) */
    uint8_t origin_bottom_left;      /* 1 if native allocation has bottom-left origin */
    uint8_t rotation_quarter_turns;  /* 0 = 0 deg, 1 = 90 CW, 2 = 180, 3 = 270 CW */
    uint8_t flip_x;                  /* 0 or 1 */
    uint8_t flip_y;                  /* 0 or 1 */
    uint8_t reserved_pad[3];         /* Must be zero */
    uint64_t acquire_key;            /* DXGI keyed mutex acquire key */
    uint64_t release_key;            /* DXGI keyed mutex release key */
    float hdr_max_luminance_nits;    /* Mastering MaxCLL in nits (0 uses color-space default) */
    float hdr_max_fall_nits;         /* Mastering MaxFALL in nits (0 uses color-space default) */
    progpu_native_external_plane_desc planes[PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES];
    progpu_native_external_fence acquire_fence;
    void* owner_user_data;
    progpu_native_external_texture_owner_release_fn owner_release;
} progpu_native_external_texture_desc;

typedef struct progpu_native_external_texture_imported_views {
    uintptr_t primary_texture;
    uintptr_t primary_view;
    uintptr_t chroma_texture;
    uintptr_t chroma_view;
    uint32_t chroma_width;
    uint32_t chroma_height;
    uint8_t owns_primary_texture;
    uint8_t owns_primary_view;
    uint8_t owns_chroma_texture;
    uint8_t owns_chroma_view;
} progpu_native_external_texture_imported_views;

/*
 * Platform-specific WebGPU / Dawn / wgpu-native / Metal / Vulkan / DX12 / AHB
 * import & synchronization hooks. Hosts may register default hooks once at
 * device initialization or pass explicit hooks per import call.
 */
typedef struct progpu_native_external_texture_platform_hooks {
    uint32_t struct_size;
    void* user_data;
    progpu_native_status (*import_metal)(
        void* user_data,
        progpu_native_engine* engine,
        const progpu_native_external_texture_desc* desc,
        progpu_native_external_texture_imported_views* out_views);
    progpu_native_status (*import_vulkan_dmabuf)(
        void* user_data,
        progpu_native_engine* engine,
        const progpu_native_external_texture_desc* desc,
        progpu_native_external_texture_imported_views* out_views);
    progpu_native_status (*import_ahardwarebuffer)(
        void* user_data,
        progpu_native_engine* engine,
        const progpu_native_external_texture_desc* desc,
        progpu_native_external_texture_imported_views* out_views);
    progpu_native_status (*import_dx12_shared_handle)(
        void* user_data,
        progpu_native_engine* engine,
        const progpu_native_external_texture_desc* desc,
        progpu_native_external_texture_imported_views* out_views);
    progpu_native_status (*import_dawn_shared_memory)(
        void* user_data,
        progpu_native_engine* engine,
        const progpu_native_external_texture_desc* desc,
        progpu_native_external_texture_imported_views* out_views);
    progpu_native_status (*import_browser_video_frame)(
        void* user_data,
        progpu_native_engine* engine,
        const progpu_native_external_texture_desc* desc,
        progpu_native_external_texture_imported_views* out_views);
    void (*texture_view_add_ref)(void* user_data, uintptr_t texture_view);
    void (*texture_view_release)(void* user_data, uintptr_t texture_view);
    void (*texture_release)(void* user_data, uintptr_t texture);
    progpu_native_status (*begin_fence_access)(
        void* user_data,
        uintptr_t primary_handle,
        const progpu_native_external_fence* fence);
    progpu_native_status (*end_fence_access)(
        void* user_data,
        uintptr_t primary_handle,
        uint64_t submission_index,
        progpu_native_external_fence* out_fence);
    progpu_native_status (*poll_submission)(
        void* user_data,
        progpu_native_engine* engine,
        uint64_t submission_index,
        uint8_t wait,
        uint8_t* out_complete);
} progpu_native_external_texture_platform_hooks;

typedef struct progpu_native_external_texture_lease_info {
    uint32_t struct_size;
    uint32_t handle_kind;
    uint32_t pixel_format;
    uint32_t color_space;
    uint32_t width;
    uint32_t height;
    uint32_t chroma_width;
    uint32_t chroma_height;
    uint64_t resource_id;
    uint64_t generation;
    uint32_t binding_count;
    uint32_t ref_count;
    uint8_t access_active;
    uint8_t retired;
    uint8_t origin_bottom_left;
    uint8_t rotation_quarter_turns;
    uint8_t flip_x;
    uint8_t flip_y;
    uint8_t is_planar;
    uint8_t is_hdr_pq;
    uint64_t last_submission_index;
    float hdr_max_luminance_nits;
    float hdr_max_fall_nits;
} progpu_native_external_texture_lease_info;

/* Validates a descriptor without allocating or importing any GPU resources. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_validate_desc(
    const progpu_native_external_texture_desc* desc);

/* Installs or clears (when hooks == NULL) optional default platform import/sync hooks. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_set_default_hooks(
    const progpu_native_external_texture_platform_hooks* hooks);

/* Imports a native external texture allocation as a zero-copy ref-counted lease. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_import(
    progpu_native_engine* engine,
    const progpu_native_external_texture_desc* desc,
    progpu_native_external_texture_lease** out_lease);

/* Imports a native external texture allocation with explicit per-call platform hooks. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_import_with_hooks(
    progpu_native_engine* engine,
    const progpu_native_external_texture_desc* desc,
    const progpu_native_external_texture_platform_hooks* hooks,
    progpu_native_external_texture_lease** out_lease);

/* Increments the atomic reference count of an external texture lease. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_retain(
    progpu_native_external_texture_lease* lease);

/* Decrements the atomic reference count; destroys GPU views and invokes owner_release at zero. */
PROGPU_NATIVE_API void progpu_native_external_texture_release(
    progpu_native_external_texture_lease* lease);

/*
 * Exports the exact scene external-image bindings ready for
 * progpu_native_engine_bind_scene_external_images:
 *  - Packed RGB (RGBA8/BGRA8/RGBA16F): 1 binding (PRIMARY).
 *  - Planar YUV (NV12/P010): 2 bindings (PRIMARY at full res, CHROMA at half res).
 * Pass out_bindings == NULL and capacity == 0 to query required *out_count.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_get_scene_bindings(
    const progpu_native_external_texture_lease* lease,
    progpu_native_scene_external_image_binding* out_bindings,
    size_t capacity,
    size_t* out_count);

/*
 * Fills a validated progpu_native_scene_image_effect matching ImageEffect.wgsl
 * (BT.601/BT.709/BT.2020 YCbCr matrix, limited/full range, 8-bit NV12 vs 10-bit
 * P010 scaling, ST.2084 PQ HDR signaling, planar flags, and orientation metadata)
 * for single-pass zero-copy sampling.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_fill_image_effect(
    const progpu_native_external_texture_lease* lease,
    progpu_native_scene_image_effect* out_effect);

/*
 * Computes the normalized [0, 1]^2 UV affine transform encoding origin_bottom_left,
 * flip_x, flip_y, and rotation_quarter_turns (0, 90, 180, 270 CW) without any copy pass.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_fill_uv_transform(
    const progpu_native_external_texture_lease* lease,
    progpu_native_affine_2d* out_transform);

/* Begins GPU read access on the lease, validating and acquiring any external sync fence. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_begin_access(
    progpu_native_external_texture_lease* lease,
    const progpu_native_external_fence* fence);

/* Ends GPU read access, recording submission_index and populating an optional release fence. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_end_access(
    progpu_native_external_texture_lease* lease,
    uint64_t submission_index,
    progpu_native_external_fence* out_fence);

/*
 * Polls or waits for GPU retirement of the lease's recorded submission_index via
 * progpu_native_engine_poll_submission (or registered hook). Producers must observe
 * *out_retired == 1 before recycling backing frame memory.
 */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_poll_retired(
    progpu_native_external_texture_lease* lease,
    progpu_native_engine* engine,
    uint8_t wait,
    uint8_t* out_retired);

/* Queries immutable + live lifecycle metadata for diagnostics and tests. */
PROGPU_NATIVE_API progpu_native_status progpu_native_external_texture_get_info(
    const progpu_native_external_texture_lease* lease,
    progpu_native_external_texture_lease_info* out_info);

#ifdef __cplusplus
}
#endif
