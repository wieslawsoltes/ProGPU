// Raw FFI bindings for `progpu_native_external_texture.h` (Pillar 4: Zero-Copy External Texture Compositing).

use crate::progpu::{
    progpu_native_affine_2d, progpu_native_engine, progpu_native_scene_external_image_binding,
    progpu_native_scene_image_effect, progpu_native_status,
};

#[repr(C)]
pub struct progpu_native_external_texture_lease {
    _unused: [u8; 0],
}

pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_ABI_VERSION: u32 = 1;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES: usize = 4;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_DIMENSION: u32 = 16384;

pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_NONE: u32 = 0;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_IOSURFACE: u32 = 1;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_DMA_BUF: u32 = 2;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_AHARDWAREBUFFER: u32 = 3;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_DXGI_SHARED_HANDLE: u32 = 4;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_DAWN_SHARED_MEMORY: u32 = 5;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_SAME_DEVICE_VIEW: u32 = 6;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_WEBGPU_VIDEO_FRAME: u32 = 7;

pub const PROGPU_NATIVE_EXTERNAL_FENCE_NONE: u32 = 0;
pub const PROGPU_NATIVE_EXTERNAL_FENCE_MTL_SHARED_EVENT: u32 = 1;
pub const PROGPU_NATIVE_EXTERNAL_FENCE_SYNC_FD: u32 = 2;
pub const PROGPU_NATIVE_EXTERNAL_FENCE_DXGI_KEYED_MUTEX: u32 = 3;
pub const PROGPU_NATIVE_EXTERNAL_FENCE_D3D12_FENCE_NT_HANDLE: u32 = 4;
pub const PROGPU_NATIVE_EXTERNAL_FENCE_DAWN_SHARED_FENCE: u32 = 5;

pub const PROGPU_NATIVE_EXTERNAL_FORMAT_UNKNOWN: u32 = 0;
pub const PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA8: u32 = 1;
pub const PROGPU_NATIVE_EXTERNAL_FORMAT_BGRA8: u32 = 2;
pub const PROGPU_NATIVE_EXTERNAL_FORMAT_NV12: u32 = 3;
pub const PROGPU_NATIVE_EXTERNAL_FORMAT_P010: u32 = 4;
pub const PROGPU_NATIVE_EXTERNAL_FORMAT_RGBA16F: u32 = 5;

pub const PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_SRGB: u32 = 0;
pub const PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_LIMITED: u32 = 1;
pub const PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT601_FULL: u32 = 2;
pub const PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_LIMITED: u32 = 3;
pub const PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT709_FULL: u32 = 4;
pub const PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_LIMITED: u32 = 5;
pub const PROGPU_NATIVE_EXTERNAL_COLOR_SPACE_BT2020_PQ_FULL: u32 = 6;

pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_NONE: u32 = 0;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_PREMULTIPLIED_ALPHA: u32 = 1 << 0;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_IS_INITIALIZED: u32 = 1 << 1;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_USES_KEYED_MUTEX: u32 = 1 << 2;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_UNFILTERABLE_PLANAR: u32 = 1 << 3;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_ORIGIN_BOTTOM_LEFT: u32 = 1 << 4;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_X: u32 = 1 << 5;
pub const PROGPU_NATIVE_EXTERNAL_TEXTURE_FLAG_FLIP_Y: u32 = 1 << 6;

pub const PROGPU_NATIVE_DRM_FORMAT_XRGB8888: u32 = 0x3432_5258;
pub const PROGPU_NATIVE_DRM_FORMAT_ARGB8888: u32 = 0x3432_5241;
pub const PROGPU_NATIVE_DRM_FORMAT_XBGR8888: u32 = 0x3432_4258;
pub const PROGPU_NATIVE_DRM_FORMAT_ABGR8888: u32 = 0x3432_4241;
pub const PROGPU_NATIVE_DRM_FORMAT_NV12: u32 = 0x3231_564E;
pub const PROGPU_NATIVE_DRM_FORMAT_P010: u32 = 0x3031_3050;
pub const PROGPU_NATIVE_DRM_FORMAT_ABGR16161616F: u32 = 0x4834_4241;

pub type progpu_native_external_texture_owner_release_fn =
    Option<unsafe extern "C" fn(user_data: *mut ::core::ffi::c_void)>;

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_external_plane_desc {
    pub fd_or_handle: i64,
    pub offset_bytes: u64,
    pub stride_bytes: u32,
    pub plane_index: u32,
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_external_fence {
    pub struct_size: u32,
    pub kind: u32,
    pub handle_or_fd: u64,
    pub signal_value: u64,
    pub timeout_ns: u64,
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_external_texture_desc {
    pub struct_size: u32,
    pub abi_version: u32,
    pub handle_kind: u32,
    pub pixel_format: u32,
    pub color_space: u32,
    pub width: u32,
    pub height: u32,
    pub plane_count: u32,
    pub flags: u32,
    pub drm_fourcc: u32,
    pub drm_modifier: u64,
    pub resource_id: u64,
    pub generation: u64,
    pub primary_handle: usize,
    pub secondary_handle: usize,
    pub iosurface_plane_index: u32,
    pub uses_keyed_mutex: u8,
    pub origin_bottom_left: u8,
    pub rotation_quarter_turns: u8,
    pub flip_x: u8,
    pub flip_y: u8,
    pub reserved_pad: [u8; 3],
    pub acquire_key: u64,
    pub release_key: u64,
    pub hdr_max_luminance_nits: f32,
    pub hdr_max_fall_nits: f32,
    pub planes: [progpu_native_external_plane_desc; PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES],
    pub acquire_fence: progpu_native_external_fence,
    pub owner_user_data: *mut ::core::ffi::c_void,
    pub owner_release: progpu_native_external_texture_owner_release_fn,
}

impl Default for progpu_native_external_texture_desc {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            abi_version: PROGPU_NATIVE_EXTERNAL_TEXTURE_ABI_VERSION,
            handle_kind: 0,
            pixel_format: 0,
            color_space: 0,
            width: 0,
            height: 0,
            plane_count: 0,
            flags: 0,
            drm_fourcc: 0,
            drm_modifier: 0,
            resource_id: 0,
            generation: 0,
            primary_handle: 0,
            secondary_handle: 0,
            iosurface_plane_index: 0,
            uses_keyed_mutex: 0,
            origin_bottom_left: 0,
            rotation_quarter_turns: 0,
            flip_x: 0,
            flip_y: 0,
            reserved_pad: [0; 3],
            acquire_key: 0,
            release_key: 0,
            hdr_max_luminance_nits: 0.0,
            hdr_max_fall_nits: 0.0,
            planes: [progpu_native_external_plane_desc::default(); PROGPU_NATIVE_EXTERNAL_TEXTURE_MAX_PLANES],
            acquire_fence: progpu_native_external_fence::default(),
            owner_user_data: core::ptr::null_mut(),
            owner_release: None,
        }
    }
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_external_texture_imported_views {
    pub primary_texture: usize,
    pub primary_view: usize,
    pub chroma_texture: usize,
    pub chroma_view: usize,
    pub chroma_width: u32,
    pub chroma_height: u32,
    pub owns_primary_texture: u8,
    pub owns_primary_view: u8,
    pub owns_chroma_texture: u8,
    pub owns_chroma_view: u8,
}

#[repr(C)]
#[derive(Debug, Copy, Clone)]
pub struct progpu_native_external_texture_platform_hooks {
    pub struct_size: u32,
    pub user_data: *mut ::core::ffi::c_void,
    pub import_metal: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            engine: *mut progpu_native_engine,
            desc: *const progpu_native_external_texture_desc,
            out_views: *mut progpu_native_external_texture_imported_views,
        ) -> progpu_native_status,
    >,
    pub import_vulkan_dmabuf: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            engine: *mut progpu_native_engine,
            desc: *const progpu_native_external_texture_desc,
            out_views: *mut progpu_native_external_texture_imported_views,
        ) -> progpu_native_status,
    >,
    pub import_ahardwarebuffer: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            engine: *mut progpu_native_engine,
            desc: *const progpu_native_external_texture_desc,
            out_views: *mut progpu_native_external_texture_imported_views,
        ) -> progpu_native_status,
    >,
    pub import_dx12_shared_handle: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            engine: *mut progpu_native_engine,
            desc: *const progpu_native_external_texture_desc,
            out_views: *mut progpu_native_external_texture_imported_views,
        ) -> progpu_native_status,
    >,
    pub import_dawn_shared_memory: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            engine: *mut progpu_native_engine,
            desc: *const progpu_native_external_texture_desc,
            out_views: *mut progpu_native_external_texture_imported_views,
        ) -> progpu_native_status,
    >,
    pub import_browser_video_frame: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            engine: *mut progpu_native_engine,
            desc: *const progpu_native_external_texture_desc,
            out_views: *mut progpu_native_external_texture_imported_views,
        ) -> progpu_native_status,
    >,
    pub texture_view_add_ref: Option<unsafe extern "C" fn(user_data: *mut ::core::ffi::c_void, texture_view: usize)>,
    pub texture_view_release: Option<unsafe extern "C" fn(user_data: *mut ::core::ffi::c_void, texture_view: usize)>,
    pub texture_release: Option<unsafe extern "C" fn(user_data: *mut ::core::ffi::c_void, texture: usize)>,
    pub begin_fence_access: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            primary_handle: usize,
            fence: *const progpu_native_external_fence,
        ) -> progpu_native_status,
    >,
    pub end_fence_access: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            primary_handle: usize,
            submission_index: u64,
            out_fence: *mut progpu_native_external_fence,
        ) -> progpu_native_status,
    >,
    pub poll_submission: Option<
        unsafe extern "C" fn(
            user_data: *mut ::core::ffi::c_void,
            engine: *mut progpu_native_engine,
            submission_index: u64,
            wait: u8,
            out_complete: *mut u8,
        ) -> progpu_native_status,
    >,
}

impl Default for progpu_native_external_texture_platform_hooks {
    fn default() -> Self {
        Self {
            struct_size: core::mem::size_of::<Self>() as u32,
            user_data: core::ptr::null_mut(),
            import_metal: None,
            import_vulkan_dmabuf: None,
            import_ahardwarebuffer: None,
            import_dx12_shared_handle: None,
            import_dawn_shared_memory: None,
            import_browser_video_frame: None,
            texture_view_add_ref: None,
            texture_view_release: None,
            texture_release: None,
            begin_fence_access: None,
            end_fence_access: None,
            poll_submission: None,
        }
    }
}

#[repr(C)]
#[derive(Debug, Default, Copy, Clone)]
pub struct progpu_native_external_texture_lease_info {
    pub struct_size: u32,
    pub handle_kind: u32,
    pub pixel_format: u32,
    pub color_space: u32,
    pub width: u32,
    pub height: u32,
    pub chroma_width: u32,
    pub chroma_height: u32,
    pub resource_id: u64,
    pub generation: u64,
    pub binding_count: u32,
    pub ref_count: u32,
    pub access_active: u8,
    pub retired: u8,
    pub origin_bottom_left: u8,
    pub rotation_quarter_turns: u8,
    pub flip_x: u8,
    pub flip_y: u8,
    pub is_planar: u8,
    pub is_hdr_pq: u8,
    pub last_submission_index: u64,
    pub hdr_max_luminance_nits: f32,
    pub hdr_max_fall_nits: f32,
}

unsafe extern "C" {
    pub fn progpu_native_external_texture_validate_desc(
        desc: *const progpu_native_external_texture_desc,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_set_default_hooks(
        hooks: *const progpu_native_external_texture_platform_hooks,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_import(
        engine: *mut progpu_native_engine,
        desc: *const progpu_native_external_texture_desc,
        out_lease: *mut *mut progpu_native_external_texture_lease,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_import_with_hooks(
        engine: *mut progpu_native_engine,
        desc: *const progpu_native_external_texture_desc,
        hooks: *const progpu_native_external_texture_platform_hooks,
        out_lease: *mut *mut progpu_native_external_texture_lease,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_retain(
        lease: *mut progpu_native_external_texture_lease,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_release(
        lease: *mut progpu_native_external_texture_lease,
    );
    pub fn progpu_native_external_texture_get_scene_bindings(
        lease: *const progpu_native_external_texture_lease,
        out_bindings: *mut progpu_native_scene_external_image_binding,
        capacity: usize,
        out_count: *mut usize,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_fill_image_effect(
        lease: *const progpu_native_external_texture_lease,
        out_effect: *mut progpu_native_scene_image_effect,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_fill_uv_transform(
        lease: *const progpu_native_external_texture_lease,
        out_transform: *mut progpu_native_affine_2d,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_begin_access(
        lease: *mut progpu_native_external_texture_lease,
        fence: *const progpu_native_external_fence,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_end_access(
        lease: *mut progpu_native_external_texture_lease,
        submission_index: u64,
        out_fence: *mut progpu_native_external_fence,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_poll_retired(
        lease: *mut progpu_native_external_texture_lease,
        engine: *mut progpu_native_engine,
        wait: u8,
        out_retired: *mut u8,
    ) -> progpu_native_status;
    pub fn progpu_native_external_texture_get_info(
        lease: *const progpu_native_external_texture_lease,
        out_info: *mut progpu_native_external_texture_lease_info,
    ) -> progpu_native_status;
}
