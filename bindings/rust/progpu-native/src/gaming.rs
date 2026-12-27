//! Safe Rust wrappers for ProGPU Gaming / RHI / Memory Budget / Suspend Trim APIs (Issue #1731).

use progpu_native_sys::{gaming, progpu};

/// VRAM memory budget configuration for console/gaming hosts.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct MemoryBudget {
    /// Policy flags.
    pub flags: u32,
    /// Soft cap on resident GPU memory bytes (`0` = unbounded).
    pub max_gpu_bytes: u64,
    /// Soft cap on staging bytes (`0` = unbounded).
    pub max_staging_bytes: u64,
    /// Target memory ceiling when trimmed for Xbox/console Suspend mode.
    pub suspend_target_bytes: u64,
}

impl MemoryBudget {
    /// Validates that `suspend_target_bytes <= max_gpu_bytes` when both are nonzero.
    #[must_use]
    pub const fn is_valid(&self) -> bool {
        !(self.suspend_target_bytes > 0
            && self.max_gpu_bytes > 0
            && self.suspend_target_bytes > self.max_gpu_bytes)
    }

    /// Converts into the raw C ABI struct with initialized `struct_size`.
    #[must_use]
    pub const fn to_raw(&self) -> gaming::progpu_native_memory_budget_options {
        gaming::progpu_native_memory_budget_options {
            struct_size: core::mem::size_of::<gaming::progpu_native_memory_budget_options>() as u32,
            flags: self.flags,
            max_gpu_bytes: self.max_gpu_bytes,
            max_staging_bytes: self.max_staging_bytes,
            suspend_target_bytes: self.suspend_target_bytes,
        }
    }
}

/// Applies a VRAM budget policy to a live native engine.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn set_memory_budget(
    engine: *mut progpu::progpu_native_engine,
    budget: MemoryBudget,
) -> progpu::progpu_native_status {
    let raw = budget.to_raw();
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    unsafe { gaming::progpu_native_engine_set_memory_budget(engine, &raw) }
}

/// Trims transient caches and upload rings for console Suspend/Constrained mode.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn trim_for_suspend(
    engine: *mut progpu::progpu_native_engine,
) -> Result<u64, progpu::progpu_native_status> {
    let mut freed = 0u64;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    let status = unsafe { gaming::progpu_native_engine_trim_for_suspend(engine, &mut freed) };
    if status == progpu::progpu_native_status_PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(freed)
    } else {
        Err(status)
    }
}

/// Enables or disables zero-allocation steady-state frame mode.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn set_zero_alloc_mode(
    engine: *mut progpu::progpu_native_engine,
    enabled: bool,
    ring_capacity_bytes: u64,
) -> progpu::progpu_native_status {
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    unsafe {
        gaming::progpu_native_engine_set_zero_alloc_mode(
            engine,
            u8::from(enabled),
            ring_capacity_bytes,
        )
    }
}

/// Queries steady-state frame allocation statistics.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn get_frame_alloc_stats(
    engine: *const progpu::progpu_native_engine,
) -> Result<gaming::progpu_native_frame_alloc_stats, progpu::progpu_native_status> {
    let mut stats = gaming::progpu_native_frame_alloc_stats {
        struct_size: core::mem::size_of::<gaming::progpu_native_frame_alloc_stats>() as u32,
        ..Default::default()
    };
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    let status = unsafe { gaming::progpu_native_engine_get_frame_alloc_stats(engine, &mut stats) };
    if status == progpu::progpu_native_status_PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(stats)
    } else {
        Err(status)
    }
}

/// Loads an offline-cooked DXIL/HLSL shader pack (`SCPK`) into a DX12 engine so runtime
/// WGSL translation is completely bypassed.
///
/// # Safety
/// `engine` must be a live `progpu_native_dx12_engine` pointer.
pub unsafe fn dx12_load_cooked_shader_pack(
    engine: *mut gaming::progpu_native_dx12_engine,
    pack_bytes: &[u8],
) -> Result<u32, progpu::progpu_native_status> {
    let mut loaded = 0u32;
    // SAFETY: Caller guarantees `engine` is valid and `pack_bytes` stays alive during the call.
    let status = unsafe {
        gaming::progpu_native_dx12_load_cooked_shader_pack(
            engine,
            pack_bytes.as_ptr().cast(),
            pack_bytes.len(),
            &mut loaded,
        )
    };
    if status == progpu::progpu_native_status_PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(loaded)
    } else {
        Err(status)
    }
}

/// Queries ASD/SODB and pipeline-library warm-cache diagnostics on a DX12 engine.
///
/// # Safety
/// `engine` must be a live `progpu_native_dx12_engine` pointer.
pub unsafe fn dx12_get_asd_stats(
    engine: *const gaming::progpu_native_dx12_engine,
) -> Result<gaming::progpu_native_asd_stats, progpu::progpu_native_status> {
    let mut stats = gaming::progpu_native_asd_stats {
        struct_size: core::mem::size_of::<gaming::progpu_native_asd_stats>() as u32,
        ..Default::default()
    };
    // SAFETY: Caller guarantees `engine` is valid.
    let status = unsafe { gaming::progpu_native_dx12_get_asd_stats(engine, &mut stats) };
    if status == progpu::progpu_native_status_PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(stats)
    } else {
        Err(status)
    }
}

/// Exports the deterministic closed PSO SODB archive and summary for Microsoft ASD.
///
/// # Safety
/// `engine` must be a live `progpu_native_dx12_engine` pointer.
pub unsafe fn dx12_export_sodb(
    engine: *const gaming::progpu_native_dx12_engine,
    target_format: u32,
) -> Result<(Vec<u8>, gaming::progpu_native_sodb_summary), progpu::progpu_native_status> {
    let mut required = 0usize;
    let mut summary = gaming::progpu_native_sodb_summary {
        struct_size: core::mem::size_of::<gaming::progpu_native_sodb_summary>() as u32,
        ..Default::default()
    };
    // SAFETY: Size query with null output buffer.
    let _ = unsafe {
        gaming::progpu_native_dx12_export_sodb(
            engine,
            target_format,
            core::ptr::null_mut(),
            0,
            &mut required,
            &mut summary,
        )
    };
    if required == 0 {
        return Err(progpu::progpu_native_status_PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
    }
    let mut buf = vec![0u8; required];
    let mut written = 0usize;
    // SAFETY: `buf` has length `required`.
    let status = unsafe {
        gaming::progpu_native_dx12_export_sodb(
            engine,
            target_format,
            buf.as_mut_ptr().cast(),
            buf.len(),
            &mut written,
            &mut summary,
        )
    };
    if status == progpu::progpu_native_status_PROGPU_NATIVE_STATUS_SUCCESS {
        buf.truncate(written);
        Ok((buf, summary))
    } else {
        Err(status)
    }
}

/// Imports a serialized `ID3D12PipelineLibrary1` (`DPLB`) cache blob into a DX12 engine.
///
/// # Safety
/// `engine` must be a live `progpu_native_dx12_engine` pointer.
pub unsafe fn dx12_import_pipeline_library(
    engine: *mut gaming::progpu_native_dx12_engine,
    bytes: &[u8],
) -> Result<u32, progpu::progpu_native_status> {
    let mut imported = 0u32;
    // SAFETY: Caller guarantees `engine` is valid.
    let status = unsafe {
        gaming::progpu_native_dx12_import_pipeline_library(
            engine,
            bytes.as_ptr().cast(),
            bytes.len(),
            &mut imported,
        )
    };
    if status == progpu::progpu_native_status_PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(imported)
    } else {
        Err(status)
    }
}

/// Configures HDR compositing (`scRGB` FP16 / `HDR10` ST.2084 PQ BT.2020) on a live native engine.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn set_hdr_options(
    engine: *mut progpu::progpu_native_engine,
    mut options: gaming::progpu_native_hdr_options,
) -> progpu::progpu_native_status {
    options.struct_size = core::mem::size_of::<gaming::progpu_native_hdr_options>() as u32;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    unsafe { gaming::progpu_native_engine_set_hdr_options(engine, &options) }
}

/// Configures AMD FSR 4.1.2 / Lite & Frame-Gen HUD-less overlay coordination on a live native engine.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn set_upscale_options(
    engine: *mut progpu::progpu_native_engine,
    mut options: gaming::progpu_native_upscale_options,
) -> progpu::progpu_native_status {
    options.struct_size = core::mem::size_of::<gaming::progpu_native_upscale_options>() as u32;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    unsafe { gaming::progpu_native_engine_set_upscale_options(engine, &options) }
}

/// Configures accessibility color-vision Daltonization or Simulation on a live native engine.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn set_color_vision_options(
    engine: *mut progpu::progpu_native_engine,
    mut options: gaming::progpu_native_color_vision_options,
) -> progpu::progpu_native_status {
    options.struct_size = core::mem::size_of::<gaming::progpu_native_color_vision_options>() as u32;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    unsafe { gaming::progpu_native_engine_set_color_vision_options(engine, &options) }
}

/// Returns true when a Frame-Gen HUD-less DX12 frame can reuse the last HUD surface without re-drawing.
///
/// # Safety
/// `engine` must be a live `progpu_native_dx12_engine` pointer.
pub unsafe fn dx12_should_skip_hudless_frame(
    engine: *const gaming::progpu_native_dx12_engine,
    hud_layer_generation: u64,
) -> bool {
    // SAFETY: Caller guarantees `engine` is valid.
    unsafe { gaming::progpu_native_dx12_should_skip_hudless_frame(engine, hud_layer_generation) != 0 }
}

/// Imports a zero-copy NV12 or P010 HDR10 shared video surface into a DX12 engine.
///
/// # Safety
/// `engine` must be a live `progpu_native_dx12_engine` pointer.
pub unsafe fn dx12_import_shared_video_surface(
    engine: *mut gaming::progpu_native_dx12_engine,
    mut desc: gaming::progpu_native_video_surface_desc,
) -> progpu::progpu_native_status {
    desc.struct_size = core::mem::size_of::<gaming::progpu_native_video_surface_desc>() as u32;
    // SAFETY: Caller guarantees `engine` is valid.
    unsafe { gaming::progpu_native_dx12_import_shared_video_surface(engine, &desc) }
}

/// Imports a zero-copy NV12 or P010 DMA-BUF/VkImage video surface into a Vulkan external engine.
///
/// # Safety
/// `engine` must be a live `progpu_native_vk_engine` pointer.
pub unsafe fn vk_import_external_video_surface(
    engine: *mut gaming::progpu_native_vk_engine,
    mut desc: gaming::progpu_native_video_surface_desc,
) -> progpu::progpu_native_status {
    desc.struct_size = core::mem::size_of::<gaming::progpu_native_video_surface_desc>() as u32;
    // SAFETY: Caller guarantees `engine` is valid.
    unsafe { gaming::progpu_native_vk_import_external_video_surface(engine, &desc) }
}

/// Imports a zero-copy NV12 or P010 IOSurface video into a Metal external engine.
///
/// # Safety
/// `engine` must be a live `progpu_native_mtl_engine` pointer.
pub unsafe fn mtl_import_iosurface_video(
    engine: *mut gaming::progpu_native_mtl_engine,
    mut desc: gaming::progpu_native_video_surface_desc,
) -> progpu::progpu_native_status {
    desc.struct_size = core::mem::size_of::<gaming::progpu_native_video_surface_desc>() as u32;
    // SAFETY: Caller guarantees `engine` is valid.
    unsafe { gaming::progpu_native_mtl_import_iosurface_video(engine, &desc) }
}
