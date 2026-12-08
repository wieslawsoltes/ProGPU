use crate::progpu::{
    progpu_native_engine, progpu_native_engine_get_pipeline_record_info, progpu_native_engine_get_prewarm_status,
    progpu_native_engine_prewarm, progpu_native_engine_prewarm_step, progpu_native_engine_read_pipeline_record,
    progpu_native_engine_wait_prewarm, progpu_native_engine_write_pipeline_record, progpu_native_pipeline_record_info,
    progpu_native_prewarm_status, progpu_native_status, PROGPU_NATIVE_STATUS_SUCCESS,
};

/// The last prewarm of the engine's device: running, the keys queued, made and skipped, and its
/// duration. Documented at `progpu_native_prewarm_status` in `progpu_native.h`.
pub type PrewarmStatus = progpu_native_prewarm_status;

fn status(status: progpu_native_status) -> Result<(), progpu_native_status> {
    if status == PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(())
    } else {
        Err(status)
    }
}

/// Starts making, on a worker thread, the pipelines of the record given to [`set_pipeline_record`]
/// (or, without one, the common set), so that the first draws find them made. Returns at once;
/// the engine renders while it runs.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn prewarm(engine: *mut progpu_native_engine) -> Result<(), progpu_native_status> {
    // SAFETY: the caller guarantees the engine.
    status(unsafe { progpu_native_engine_prewarm(engine) })
}

/// Prewarms up to `max_families` queued pipeline families synchronously on the owner thread and
/// returns the number of queued families remaining. Intended for incremental idle prewarming on
/// single-threaded hosts such as browser WebAssembly.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn prewarm_step(engine: *mut progpu_native_engine, max_families: u32) -> Result<u32, progpu_native_status> {
    let mut remaining = 0u32;
    // SAFETY: the caller guarantees the engine and `remaining` is a valid out-pointer.
    status(unsafe { progpu_native_engine_prewarm_step(engine, max_families, &mut remaining) })?;
    Ok(remaining)
}

/// The status of the last prewarm of the engine's device.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn prewarm_status(engine: *mut progpu_native_engine) -> Result<PrewarmStatus, progpu_native_status> {
    // SAFETY: a plain structure of integers; zero is a valid value of each.
    let mut value: PrewarmStatus = unsafe { core::mem::zeroed() };
    value.struct_size = core::mem::size_of::<PrewarmStatus>() as u32;
    // SAFETY: the caller guarantees the engine; the structure is complete.
    status(unsafe { progpu_native_engine_get_prewarm_status(engine, &mut value) })?;
    Ok(value)
}

/// Returns when no prewarm of the engine's device runs.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn wait_prewarm(engine: *mut progpu_native_engine) -> Result<(), progpu_native_status> {
    // SAFETY: the caller guarantees the engine.
    status(unsafe { progpu_native_engine_wait_prewarm(engine) })
}

/// How many pipeline keys the engine noted and stored, how many requests reused a kept pipeline,
/// and how many keys named a pipeline other than the one asked for (zero unless the engine has a
/// defect). Documented at `progpu_native_pipeline_record_info` in `progpu_native.h`.
pub type PipelineRecordInfo = progpu_native_pipeline_record_info;

/// The record of the pipelines the engine has used, in the order of their first use, for the host
/// to store and give back on its next start with [`set_pipeline_record`]. The engine does no file
/// I/O.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn pipeline_record(engine: *mut progpu_native_engine) -> Result<Vec<u8>, progpu_native_status> {
    let mut size = 0usize;
    // SAFETY: the caller guarantees the engine; a null buffer asks for the size.
    let _ = unsafe { progpu_native_engine_write_pipeline_record(engine, core::ptr::null_mut(), 0, &mut size) };
    if size == 0 {
        // SAFETY: as above; the status names why there is no size.
        return Err(unsafe { progpu_native_engine_write_pipeline_record(engine, core::ptr::null_mut(), 0, &mut size) });
    }
    let mut record = vec![0u8; size];
    // SAFETY: the buffer holds `size` bytes.
    let status = unsafe {
        progpu_native_engine_write_pipeline_record(engine, record.as_mut_ptr().cast(), record.len(), &mut size)
    };
    if status == PROGPU_NATIVE_STATUS_SUCCESS {
        record.truncate(size);
        Ok(record)
    } else {
        Err(status)
    }
}

/// Gives the engine a record written by [`pipeline_record`], for the prewarm of its pipelines. A
/// record of another build, adapter or target format, or a truncated one, is ignored: that is not
/// an error.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn set_pipeline_record(engine: *mut progpu_native_engine, record: &[u8]) -> Result<(), progpu_native_status> {
    // SAFETY: the caller guarantees the engine; the slice is borrowed for the call.
    let status = unsafe { progpu_native_engine_read_pipeline_record(engine, record.as_ptr().cast(), record.len()) };
    if status == PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(())
    } else {
        Err(status)
    }
}

/// The counts of the pipeline keys of the engine.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn pipeline_record_info(engine: *mut progpu_native_engine) -> Result<PipelineRecordInfo, progpu_native_status> {
    // SAFETY: a plain structure of integers; zero is a valid value of each.
    let mut info: PipelineRecordInfo = unsafe { core::mem::zeroed() };
    info.struct_size = core::mem::size_of::<PipelineRecordInfo>() as u32;
    // SAFETY: the caller guarantees the engine; the structure is complete.
    let status = unsafe { progpu_native_engine_get_pipeline_record_info(engine, &mut info) };
    if status == PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(info)
    } else {
        Err(status)
    }
}
