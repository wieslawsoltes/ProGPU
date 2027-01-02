//! Safe Rust wrapper over `progpu_native_external_texture.h` (Zero-Copy External Texture Compositing).

use progpu_native_sys::external_texture::{
    self, progpu_native_external_fence, progpu_native_external_texture_desc,
    progpu_native_external_texture_lease, progpu_native_external_texture_lease_info,
    progpu_native_external_texture_platform_hooks,
};
use progpu_native_sys::progpu::{
    PROGPU_NATIVE_STATUS_SUCCESS, progpu_native_affine_2d, progpu_native_engine,
    progpu_native_scene_external_image_binding, progpu_native_scene_image_effect,
    progpu_native_status,
};

/// Ref-counted zero-copy external texture lease backed by `progpu_native_external_texture_lease`.
pub struct NativeExternalTextureLease {
    raw: *mut progpu_native_external_texture_lease,
}

impl Clone for NativeExternalTextureLease {
    fn clone(&self) -> Self {
        let status = unsafe { external_texture::progpu_native_external_texture_retain(self.raw) };
        debug_assert_eq!(status, PROGPU_NATIVE_STATUS_SUCCESS);
        Self { raw: self.raw }
    }
}

impl Drop for NativeExternalTextureLease {
    fn drop(&mut self) {
        if !self.raw.is_null() {
            unsafe { external_texture::progpu_native_external_texture_release(self.raw) };
            self.raw = core::ptr::null_mut();
        }
    }
}

impl NativeExternalTextureLease {
    /// Validates an external texture descriptor without importing GPU resources.
    pub fn validate_desc(
        desc: &progpu_native_external_texture_desc,
    ) -> Result<(), progpu_native_status> {
        let status = unsafe { external_texture::progpu_native_external_texture_validate_desc(desc) };
        if status == PROGPU_NATIVE_STATUS_SUCCESS { Ok(()) } else { Err(status) }
    }

    /// Imports an external platform texture allocation as a zero-copy ref-counted lease.
    ///
    /// # Safety
    /// Any native OS handle or `WGPUTextureView` in `desc` must be valid for the import call.
    pub unsafe fn import(
        engine: *mut progpu_native_engine,
        desc: &progpu_native_external_texture_desc,
        hooks: Option<&progpu_native_external_texture_platform_hooks>,
    ) -> Result<Self, progpu_native_status> {
        let mut raw = core::ptr::null_mut();
        let status = match hooks {
            Some(h) => unsafe {
                external_texture::progpu_native_external_texture_import_with_hooks(
                    engine, desc, h, &mut raw,
                )
            },
            None => unsafe {
                external_texture::progpu_native_external_texture_import(engine, desc, &mut raw)
            },
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS && !raw.is_null() {
            Ok(Self { raw })
        } else {
            Err(status)
        }
    }

    /// Exports the exact `PRIMARY` (and `CHROMA` for planar NV12/P010) bindings for
    /// `progpu_native_engine_bind_scene_external_images`.
    pub fn scene_bindings(
        &self,
    ) -> Result<Vec<progpu_native_scene_external_image_binding>, progpu_native_status> {
        let mut count = 0usize;
        let status = unsafe {
            external_texture::progpu_native_external_texture_get_scene_bindings(
                self.raw,
                core::ptr::null_mut(),
                0,
                &mut count,
            )
        };
        if status != PROGPU_NATIVE_STATUS_SUCCESS {
            return Err(status);
        }
        // SAFETY: `progpu_native_scene_external_image_binding` is a plain C POD struct.
        let mut out = vec![unsafe { core::mem::zeroed::<progpu_native_scene_external_image_binding>() }; count];
        let mut written = 0usize;
        let status = unsafe {
            external_texture::progpu_native_external_texture_get_scene_bindings(
                self.raw,
                out.as_mut_ptr(),
                out.len(),
                &mut written,
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS {
            out.truncate(written);
            Ok(out)
        } else {
            Err(status)
        }
    }

    /// Populates `progpu_native_scene_image_effect` for single-pass YUV/PQ/orientation sampling.
    pub fn image_effect(&self) -> Result<progpu_native_scene_image_effect, progpu_native_status> {
        // SAFETY: `progpu_native_scene_image_effect` is a plain C POD struct.
        let mut effect: progpu_native_scene_image_effect = unsafe { core::mem::zeroed() };
        let status = unsafe {
            external_texture::progpu_native_external_texture_fill_image_effect(self.raw, &mut effect)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS { Ok(effect) } else { Err(status) }
    }

    /// Computes normalized UV affine transform for orientation/flip metadata without a copy pass.
    pub fn uv_transform(&self) -> Result<progpu_native_affine_2d, progpu_native_status> {
        // SAFETY: `progpu_native_affine_2d` is a plain C POD struct.
        let mut xform: progpu_native_affine_2d = unsafe { core::mem::zeroed() };
        let status = unsafe {
            external_texture::progpu_native_external_texture_fill_uv_transform(self.raw, &mut xform)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS { Ok(xform) } else { Err(status) }
    }

    /// Begins GPU read access and acquires any external synchronization fence.
    pub fn begin_access(
        &mut self,
        fence: Option<&progpu_native_external_fence>,
    ) -> Result<(), progpu_native_status> {
        let status = unsafe {
            external_texture::progpu_native_external_texture_begin_access(
                self.raw,
                fence.map_or(core::ptr::null(), |f| f as *const _),
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS { Ok(()) } else { Err(status) }
    }

    /// Ends GPU read access, recording the engine `submission_index` and optional release fence.
    pub fn end_access(
        &mut self,
        submission_index: u64,
    ) -> Result<progpu_native_external_fence, progpu_native_status> {
        let mut fence = progpu_native_external_fence {
            struct_size: core::mem::size_of::<progpu_native_external_fence>() as u32,
            ..Default::default()
        };
        let status = unsafe {
            external_texture::progpu_native_external_texture_end_access(
                self.raw,
                submission_index,
                &mut fence,
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS { Ok(fence) } else { Err(status) }
    }

    /// Polls or waits on GPU retirement via `progpu_native_engine_poll_submission`.
    ///
    /// # Safety
    /// If `engine` is non-null, it must be a valid `progpu_native_engine`.
    pub unsafe fn poll_retired(
        &mut self,
        engine: *mut progpu_native_engine,
        wait: bool,
    ) -> Result<bool, progpu_native_status> {
        let mut retired = 0u8;
        let status = unsafe {
            external_texture::progpu_native_external_texture_poll_retired(
                self.raw,
                engine,
                u8::from(wait),
                &mut retired,
            )
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS { Ok(retired != 0) } else { Err(status) }
    }

    /// Queries live lease lifecycle and plane metadata.
    pub fn info(&self) -> Result<progpu_native_external_texture_lease_info, progpu_native_status> {
        let mut info = progpu_native_external_texture_lease_info {
            struct_size: core::mem::size_of::<progpu_native_external_texture_lease_info>() as u32,
            ..Default::default()
        };
        let status = unsafe {
            external_texture::progpu_native_external_texture_get_info(self.raw, &mut info)
        };
        if status == PROGPU_NATIVE_STATUS_SUCCESS { Ok(info) } else { Err(status) }
    }
}
