use progpu_native_sys::progpu::{
    progpu_native_engine, progpu_native_engine_submit_scene_stream, progpu_native_scene_frame,
    progpu_native_scene_frame_metrics, progpu_native_status, PROGPU_NATIVE_STATUS_SUCCESS,
};

/// Installs and renders a scene stream written by [`crate::SceneWriter`] (or any writer of the
/// format) in one call across the C ABI: one call per frame, with no call per draw. The stream
/// names its scene and generation; `frame` gives the target, its size, scale and clear colour. A
/// stream equal to the one installed is not validated again.
///
/// Returns the frame's metrics, or the status of the engine.
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it, and `frame.target_view` is a live
/// texture view of its device.
pub unsafe fn submit_scene_stream(
    engine: *mut progpu_native_engine,
    frame: &progpu_native_scene_frame,
    stream: &[u8],
) -> Result<progpu_native_scene_frame_metrics, progpu_native_status> {
    // SAFETY: a plain structure of integers; zero is a valid value of each.
    let mut metrics: progpu_native_scene_frame_metrics = unsafe { core::mem::zeroed() };
    metrics.struct_size = core::mem::size_of::<progpu_native_scene_frame_metrics>() as u32;
    // SAFETY: the caller guarantees the engine and the view; the slices are borrowed for the call.
    let status = unsafe {
        progpu_native_engine_submit_scene_stream(
            engine,
            frame,
            stream.as_ptr().cast(),
            stream.len(),
            core::ptr::null_mut(),
            &mut metrics,
        )
    };
    if status == PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(metrics)
    } else {
        Err(status)
    }
}
