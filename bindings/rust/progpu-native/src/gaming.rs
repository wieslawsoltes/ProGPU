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
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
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
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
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
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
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
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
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
        return Err(progpu::PROGPU_NATIVE_STATUS_INVALID_ARGUMENT);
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
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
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
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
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
    unsafe {
        gaming::progpu_native_dx12_should_skip_hudless_frame(engine, hud_layer_generation) != 0
    }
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

/// Outcome returned by deterministic frame-capture replay verification.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FrameCaptureReplayOutcome {
    /// Whether the replay gate passed.
    pub passed: bool,
    /// Bitmask of `PGFC` replay gate flags (`PROGPU_NATIVE_FRAME_CAPTURE_*`).
    pub gate_flags: u32,
    /// Bitmask of violated budget policies (`0` when all budgets passed).
    pub budget_violations: u32,
    /// Optional summary of the replayed frame when executed via [`replay_frame_capture`].
    pub replay_summary: Option<gaming::progpu_native_frame_capture_summary>,
}

/// Decoded RGBA8 overdraw heatmap image exported from the native engine.
#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct OverdrawRgba8Image {
    /// Image width in pixels.
    pub width: u32,
    /// Image height in pixels.
    pub height: u32,
    /// Row-major tightly packed RGBA8 pixels (`width * height * 4` bytes).
    pub pixels: Vec<u8>,
}

/// Configures deterministic frame capture, GPU timestamp profiling, overdraw heatmaps, and
/// memory/overdraw budgets on a live native engine.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn set_frame_capture_options(
    engine: *mut progpu::progpu_native_engine,
    mut options: gaming::progpu_native_frame_capture_options,
) -> progpu::progpu_native_status {
    options.struct_size =
        core::mem::size_of::<gaming::progpu_native_frame_capture_options>() as u32;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    unsafe { gaming::progpu_native_engine_set_frame_capture_options(engine, &options) }
}

/// Queries the summary telemetry of the most recently captured frame.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn get_frame_capture_summary(
    engine: *const progpu::progpu_native_engine,
) -> Result<gaming::progpu_native_frame_capture_summary, progpu::progpu_native_status> {
    let mut summary = gaming::progpu_native_frame_capture_summary {
        struct_size: core::mem::size_of::<gaming::progpu_native_frame_capture_summary>() as u32,
        ..Default::default()
    };
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    let status =
        unsafe { gaming::progpu_native_engine_get_frame_capture_summary(engine, &mut summary) };
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(summary)
    } else {
        Err(status)
    }
}

/// Exports the most recently captured frame as a canonical `PGFC` v1 binary archive.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn export_frame_capture(
    engine: *const progpu::progpu_native_engine,
) -> Result<Vec<u8>, progpu::progpu_native_status> {
    let mut required = 0usize;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    let status = unsafe {
        gaming::progpu_native_engine_export_frame_capture(
            engine,
            core::ptr::null_mut(),
            0,
            &mut required,
        )
    };
    if status != progpu::PROGPU_NATIVE_STATUS_SUCCESS {
        return Err(status);
    }
    if required == 0 {
        return Ok(Vec::new());
    }
    let mut out = vec![0u8; required];
    let mut written = 0usize;
    // SAFETY: `out` has capacity `required` and `engine` is valid.
    let status = unsafe {
        gaming::progpu_native_engine_export_frame_capture(
            engine,
            out.as_mut_ptr(),
            out.len(),
            &mut written,
        )
    };
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
        out.truncate(written);
        Ok(out)
    } else {
        Err(status)
    }
}

/// Verifies the most recently captured frame against a baseline `PGFC` v1 archive.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn verify_frame_capture_replay(
    engine: *const progpu::progpu_native_engine,
    baseline_pgfc: &[u8],
    require_formal_attestation: bool,
) -> Result<FrameCaptureReplayOutcome, progpu::progpu_native_status> {
    let mut gate_flags = 0u32;
    let mut budget_violations = 0u32;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    let status = unsafe {
        gaming::progpu_native_engine_verify_frame_capture_replay(
            engine,
            baseline_pgfc.as_ptr(),
            baseline_pgfc.len(),
            u32::from(require_formal_attestation),
            &mut gate_flags,
            &mut budget_violations,
        )
    };
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS
        || status == progpu::PROGPU_NATIVE_STATUS_INTERNAL_ERROR
    {
        Ok(FrameCaptureReplayOutcome {
            passed: status == progpu::PROGPU_NATIVE_STATUS_SUCCESS,
            gate_flags,
            budget_violations,
            replay_summary: None,
        })
    } else {
        Err(status)
    }
}

/// Replays the `PGS1` stream embedded inside `baseline_pgfc` on `engine` and verifies deterministic
/// visual, pass-graph, overdraw, budget, and formal-proof equivalence against the baseline.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer and `frame` must reference a
/// valid target texture view.
pub unsafe fn replay_frame_capture(
    engine: *mut progpu::progpu_native_engine,
    frame: &progpu::progpu_native_scene_frame,
    baseline_pgfc: &[u8],
    require_formal_attestation: bool,
) -> Result<FrameCaptureReplayOutcome, progpu::progpu_native_status> {
    let mut gate_flags = 0u32;
    let mut budget_violations = 0u32;
    let mut summary = gaming::progpu_native_frame_capture_summary {
        struct_size: core::mem::size_of::<gaming::progpu_native_frame_capture_summary>() as u32,
        ..Default::default()
    };
    // SAFETY: Caller guarantees `engine` and `frame` are valid and owner-thread affine.
    let status = unsafe {
        gaming::progpu_native_engine_replay_frame_capture(
            engine,
            frame,
            baseline_pgfc.as_ptr(),
            baseline_pgfc.len(),
            u32::from(require_formal_attestation),
            &mut gate_flags,
            &mut budget_violations,
            &mut summary,
        )
    };
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS
        || status == progpu::PROGPU_NATIVE_STATUS_INTERNAL_ERROR
    {
        Ok(FrameCaptureReplayOutcome {
            passed: status == progpu::PROGPU_NATIVE_STATUS_SUCCESS,
            gate_flags,
            budget_violations,
            replay_summary: Some(summary),
        })
    } else {
        Err(status)
    }
}

/// Exports the most recently captured frame as Chrome Trace Event JSON (UTF-8).
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn export_frame_capture_chrome_trace(
    engine: *const progpu::progpu_native_engine,
) -> Result<String, progpu::progpu_native_status> {
    let mut required = 0usize;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    let status = unsafe {
        gaming::progpu_native_engine_export_frame_capture_chrome_trace(
            engine,
            core::ptr::null_mut(),
            0,
            &mut required,
        )
    };
    if status != progpu::PROGPU_NATIVE_STATUS_SUCCESS {
        return Err(status);
    }
    if required == 0 {
        return Ok(String::new());
    }
    let mut out = vec![0u8; required];
    let mut written = 0usize;
    // SAFETY: `out` has capacity `required` and `engine` is valid.
    let status = unsafe {
        gaming::progpu_native_engine_export_frame_capture_chrome_trace(
            engine,
            out.as_mut_ptr(),
            out.len(),
            &mut written,
        )
    };
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
        out.truncate(written);
        String::from_utf8(out).map_err(|_| progpu::PROGPU_NATIVE_STATUS_INTERNAL_ERROR)
    } else {
        Err(status)
    }
}

/// Exports the colorized RGBA8 overdraw heatmap for the most recently captured frame.
///
/// # Safety
/// `engine` must be a live owner-thread `progpu_native_engine` pointer.
pub unsafe fn export_frame_capture_overdraw_rgba8(
    engine: *const progpu::progpu_native_engine,
) -> Result<OverdrawRgba8Image, progpu::progpu_native_status> {
    let mut width = 0u32;
    let mut height = 0u32;
    let mut required = 0usize;
    // SAFETY: Caller guarantees `engine` is valid and owner-thread affine.
    let status = unsafe {
        gaming::progpu_native_engine_export_frame_capture_overdraw_rgba8(
            engine,
            core::ptr::null_mut(),
            0,
            &mut width,
            &mut height,
            &mut required,
        )
    };
    if status != progpu::PROGPU_NATIVE_STATUS_SUCCESS {
        return Err(status);
    }
    if required == 0 {
        return Ok(OverdrawRgba8Image::default());
    }
    let mut pixels = vec![0u8; required];
    let mut written = 0usize;
    // SAFETY: `pixels` has capacity `required` and `engine` is valid.
    let status = unsafe {
        gaming::progpu_native_engine_export_frame_capture_overdraw_rgba8(
            engine,
            pixels.as_mut_ptr(),
            pixels.len(),
            &mut width,
            &mut height,
            &mut written,
        )
    };
    if status == progpu::PROGPU_NATIVE_STATUS_SUCCESS {
        pixels.truncate(written);
        Ok(OverdrawRgba8Image {
            width,
            height,
            pixels,
        })
    } else {
        Err(status)
    }
}
