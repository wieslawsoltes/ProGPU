use crate::progpu::{
    progpu_native_engine, progpu_native_engine_get_pipeline_record_info,
    progpu_native_engine_read_pipeline_record, progpu_native_engine_write_pipeline_record,
    progpu_native_pipeline_record_info, progpu_native_status, PROGPU_NATIVE_STATUS_SUCCESS,
};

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
