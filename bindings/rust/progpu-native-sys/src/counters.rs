use crate::progpu::{
    progpu_native_engine, progpu_native_engine_read_frame_counters, progpu_native_frame_counters,
    progpu_native_status, PROGPU_NATIVE_STATUS_SUCCESS,
};

/// What the engine did in its last frame and what it cost: pipelines and shader modules created
/// and the time spent creating them, uploads, passes, draws, bundles, submissions, the encoding
/// time and the glyph atlas. Every field is documented at `progpu_native_frame_counters` in
/// `progpu_native.h`.
pub type FrameCounters = progpu_native_frame_counters;

/// The counters of the frame the engine published last: its last outermost render call, with the
/// updates and registrations made since the frame before. Reading resets nothing.
///
/// Returns the status of the engine when it refuses the read (another thread than the owner).
///
/// # Safety
/// `engine` is a live engine, used from the thread that owns it.
pub unsafe fn frame_counters(engine: *mut progpu_native_engine) -> Result<FrameCounters, progpu_native_status> {
    // SAFETY: a plain structure of integers; zero is a valid value of each.
    let mut counters: FrameCounters = unsafe { core::mem::zeroed() };
    counters.struct_size = core::mem::size_of::<FrameCounters>() as u32;
    // SAFETY: the caller guarantees the engine; the structure is complete.
    let status = unsafe { progpu_native_engine_read_frame_counters(engine, &mut counters) };
    if status == PROGPU_NATIVE_STATUS_SUCCESS {
        Ok(counters)
    } else {
        Err(status)
    }
}
