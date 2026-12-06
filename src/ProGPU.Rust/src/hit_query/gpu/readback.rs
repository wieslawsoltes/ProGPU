use super::*;
use std::task::{Poll, Waker};

/// Original complete mapped output, including unused slots and summary counters.
/// Source owners remain live while callers resolve primitive indices to commands.
#[derive(Clone, Debug)]
pub struct HitQueryOutput {
    index: Arc<ArchiveHitIndex>,
    records: Vec<HitResult>,
    list: bool,
    execution: HitQueryExecution,
}
impl HitQueryOutput {
    /// Original source retained until the result and all its views are retired.
    pub fn index(&self) -> &Arc<ArchiveHitIndex> {
        &self.index
    }
    /// Original traversal counters and query-specific summary. Best-hit mode
    /// returns the winning primitive when present. A dispatched list reports
    /// the total hits in `hit` with summary owner ID `-1`. [`Self::hits`] supplies
    /// the distinct ordered owners within the requested capacity.
    pub fn summary(&self) -> HitResult {
        self.records[0]
    }
    /// Full original allocation, including unused capacity and the summary.
    pub fn raw_records(&self) -> &[HitResult] {
        &self.records
    }
    /// Compute execution path selected for the completed query.
    pub fn execution(&self) -> HitQueryExecution {
        self.execution
    }
    /// Ordered live entries within the requested capacity.
    pub fn hits(&self) -> &[HitResult] {
        let values = if self.list {
            &self.records[1..]
        } else {
            &self.records[..]
        };
        &values[..values.iter().take_while(|r| r.has_hit()).count()]
    }
    /// Copy only actual hits. The caller's unused tail is never overwritten.
    pub fn copy_hits(&self, destination: &mut [HitResult]) -> usize {
        let hits = self.hits();
        let count = destination.len().min(hits.len());
        destination[..count].copy_from_slice(&hits[..count]);
        count
    }
}
#[derive(Default)]
struct Signal {
    result: Option<std::result::Result<(), wgpu::BufferAsyncError>>,
    waker: Option<Waker>,
}
struct Pending {
    #[cfg_attr(target_arch = "wasm32", allow(dead_code))]
    device: wgpu::Device,
    staging: wgpu::Buffer,
    #[cfg_attr(target_arch = "wasm32", allow(dead_code))]
    submission: Option<wgpu::SubmissionIndex>,
    resources: Arc<Resources>,
    execution: HitQueryExecution,
    capacity: Option<usize>,
    mapped_bytes: u64,
    signal: Arc<Mutex<Signal>>,
}
/// Browser-safe map work. Abandonment drops only its actual resource owners;
/// there is no destructor polling, global context lookup or source callback.
pub struct HitQueryWork {
    ready: Option<HitQueryOutput>,
    pending: Option<Pending>,
}
impl HitQueryWork {
    pub(super) fn empty(index: Arc<ArchiveHitIndex>, execution: HitQueryExecution) -> Self {
        Self {
            ready: Some(HitQueryOutput {
                index,
                records: vec![HitResult::default()],
                list: true,
                execution,
            }),
            pending: None,
        }
    }
    pub(super) fn pending(
        device: wgpu::Device,
        staging: wgpu::Buffer,
        submission: Option<wgpu::SubmissionIndex>,
        resources: Arc<Resources>,
        execution: HitQueryExecution,
        capacity: Option<usize>,
        mapped_bytes: u64,
    ) -> Self {
        let signal = Arc::new(Mutex::new(Signal::default()));
        let callback = signal.clone();
        staging
            .slice(..mapped_bytes)
            .map_async(wgpu::MapMode::Read, move |result| {
                let wake = {
                    let mut state = callback.lock().unwrap_or_else(|e| e.into_inner());
                    state.result = Some(result);
                    state.waker.take()
                };
                if let Some(wake) = wake {
                    wake.wake();
                }
            });
        Self {
            ready: None,
            pending: Some(Pending {
                device,
                staging,
                submission,
                resources,
                execution,
                capacity,
                mapped_bytes,
                signal,
            }),
        }
    }
    pub(crate) fn submission(&self) -> Option<&wgpu::SubmissionIndex> {
        self.pending
            .as_ref()
            .and_then(|pending| pending.submission.as_ref())
    }

    /// Only a published map callback can complete this work. The native caller
    /// drives device progress before probing; browser callers yield normally.
    pub(crate) fn try_take_completed(&mut self) -> Option<Result<HitQueryOutput>> {
        if let Some(output) = self.ready.take() {
            return Some(Ok(output));
        }
        let terminal = self
            .pending
            .as_ref()?
            .signal
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .result
            .take()?;
        let pending = self.pending.take()?;
        Some(
            terminal
                .map_err(|e| HitQueryError::Readback(e.to_string()))
                .and_then(|()| pending.finish()),
        )
    }
    /// Native hosts drive Device::poll while awaiting; browsers yield normally.
    pub async fn complete(mut self) -> Result<HitQueryOutput> {
        if let Some(output) = self.ready.take() {
            return Ok(output);
        }
        let pending = self.pending.take().ok_or(Error::ResourceDomain)?;
        std::future::poll_fn(|cx| {
            let mut state = pending.signal.lock().unwrap_or_else(|e| e.into_inner());
            if let Some(result) = state.result.take() {
                Poll::Ready(result)
            } else {
                if state
                    .waker
                    .as_ref()
                    .is_none_or(|w| !w.will_wake(cx.waker()))
                {
                    state.waker = Some(cx.waker().clone());
                }
                Poll::Pending
            }
        })
        .await
        .map_err(|e| HitQueryError::Readback(e.to_string()))?;
        pending.finish()
    }
    /// Preserve the original GpuBuffer thirty-second native mapping bound.
    #[cfg(not(target_arch = "wasm32"))]
    pub fn complete_blocking(mut self) -> Result<HitQueryOutput> {
        if let Some(output) = self.ready.take() {
            return Ok(output);
        }
        let pending = self.pending.take().ok_or(Error::ResourceDomain)?;
        pending
            .device
            .poll(wgpu::PollType::Wait {
                submission_index: pending.submission.clone(),
                timeout: Some(std::time::Duration::from_secs(30)),
            })
            .map_err(|e| HitQueryError::Readback(e.to_string()))?;
        pending
            .signal
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .result
            .take()
            .ok_or_else(|| {
                HitQueryError::Readback("mapping exceeded the original native bound".into())
            })?
            .map_err(|e| HitQueryError::Readback(e.to_string()))?;
        pending.finish()
    }
}
impl Pending {
    fn finish(self) -> Result<HitQueryOutput> {
        let view = self.staging.slice(..self.mapped_bytes).get_mapped_range();
        let view = match view {
            Ok(view) => view,
            Err(error) => {
                self.staging.unmap();
                return Err(HitQueryError::Readback(error.to_string()));
            }
        };
        let result = (|| {
            let count = self.capacity.map_or(1, |n| n + 1);
            let bytes = view
                .get(..count * 32)
                .ok_or_else(|| HitQueryError::Readback("unexpected result extent".into()))?;
            let mut records = Vec::new();
            records
                .try_reserve_exact(count)
                .map_err(|_| Error::Capacity)?;
            for bytes in bytes.chunks_exact(32) {
                records.push(bytemuck::pod_read_unaligned::<HitResult>(bytes));
            }
            if self.execution == HitQueryExecution::OrderedStages && records[0].hit == u32::MAX {
                return Err(HitQueryError::CandidateOverflow);
            }
            Ok(HitQueryOutput {
                index: self.resources.index.clone(),
                records,
                list: self.capacity.is_some(),
                execution: self.execution,
            })
        })();
        drop(view);
        self.staging.unmap();
        result
    }
}
impl crate::native_scene::engine_gpu::GpuMemoryOwner for HitQueryWork {
    fn visit_gpu_memory(
        &self,
        inventory: &mut crate::native_scene::engine_gpu::NativeGpuMemoryInventory,
    ) -> std::result::Result<(), Error> {
        if let Some(pending) = &self.pending {
            inventory.buffer(&pending.staging)?;
            pending.resources.visit_gpu_memory(inventory)?;
        }
        Ok(())
    }
}
