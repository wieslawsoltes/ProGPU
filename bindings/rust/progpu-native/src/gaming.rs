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
