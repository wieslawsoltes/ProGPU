//! Owner-thread native hit-test tokens and retained original index resources.
use super::*;
use crate::hit_query::{GpuHitIndex, HitQueryError, HitQueryMetrics, HitQueryWork, HitResult};

/// Metadata of the installed scene and the matching actual GPU index state.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeHitTestIndexStatus {
    /// Original index descriptor in the installed scene, if uniquely present.
    pub index: Option<wire::HitTestIndex>,
    /// Whether that exact retained index is uploaded on this device.
    pub uploaded: bool,
}

/// Original summary plus the number of ordered list entries written.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct NativeHitQueryResult {
    /// Original traversal counters and query-specific summary. Best-hit mode
    /// returns the winning primitive when present. List mode reports the total
    /// precise hits in `hit` and leaves the summary owner ID at `-1`.
    pub summary: HitResult,
    /// Number of ordered hits written to the caller's result slots.
    pub result_count: u32,
}

/// Owner-thread retained GPU query admission or execution failure.
#[derive(Debug, thiserror::Error)]
pub enum NativeHitQueryError {
    /// The underlying renderer rejected the owner or device lifecycle.
    #[error(transparent)]
    Lifecycle(#[from] NativeSceneRecoveryError),
    /// Request framing, query root, token or output capacity was invalid.
    #[error("invalid native hit-test request, token or output capacity")]
    InvalidRequest,
    /// The installed source or target cannot execute this query mode.
    #[error("the installed scene or target cannot execute this hit-test operation")]
    Unsupported,
    /// GPU query preparation, dispatch or readback failed.
    #[error(transparent)]
    Query(#[from] HitQueryError),
}
impl NativeHitQueryError {
    /// Return the original native hit-test status code.
    pub fn status(&self) -> u32 {
        match self {
            Self::Lifecycle(error) => error.status(),
            Self::InvalidRequest => STATUS_INVALID_ARGUMENT,
            Self::Unsupported => STATUS_UNSUPPORTED,
            Self::Query(_) => STATUS_INTERNAL_ERROR,
        }
    }
}

struct UploadedIndex {
    source: Arc<NativeScene>,
    resource_index: u32,
    hash: u64,
    gpu: GpuHitIndex,
}
impl UploadedIndex {
    fn matches(&self, source: &Arc<NativeScene>, resource_index: u32, hash: u64) -> bool {
        if self.hash != hash {
            return false;
        }
        if Arc::ptr_eq(&self.source, source) {
            return self.resource_index == resource_index;
        }
        let previous = self.source.envelope().resource(self.resource_index);
        let current = source.envelope().resource(resource_index);
        matches!((previous, current), (Some(a), Some(b))
            if a.payload == b.payload && a.auxiliary == b.auxiliary)
    }
}

struct Pending {
    token: u64,
    requested: usize,
    work: HitQueryWork,
}

#[derive(Default)]
pub(super) struct RetainedHitQueries {
    index: Option<UploadedIndex>,
    pending: Option<Pending>,
    next_token: u64,
}
impl RetainedHitQueries {
    fn admit_output(
        &mut self,
        token: u64,
        capacity: usize,
    ) -> Result<&mut Pending, NativeHitQueryError> {
        self.pending
            .as_mut()
            .filter(|value| token == value.token && (capacity == 0 || capacity >= value.requested))
            .ok_or(NativeHitQueryError::InvalidRequest)
    }
}
impl GpuMemoryOwner for RetainedHitQueries {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        if let Some(index) = &self.index {
            index.gpu.visit_gpu_memory(inventory)?;
        }
        if let Some(pending) = &self.pending {
            pending.work.visit_gpu_memory(inventory)?;
        }
        Ok(())
    }
}

impl NativeSceneRenderer {
    /// Read installed hit-index metadata without uploading or polling.
    pub fn hit_test_index_status(&self) -> Result<NativeHitTestIndexStatus, NativeHitQueryError> {
        self.require_live_device()?;
        let Some(source) = self.retained_cpu_state() else {
            return Ok(NativeHitTestIndexStatus::default());
        };
        let Some((resource, index)) = source.scene().retained_hit_test_index() else {
            return Ok(NativeHitTestIndexStatus::default());
        };
        Ok(NativeHitTestIndexStatus {
            index: Some(index),
            uploaded: self.hit_tests.index.as_ref().is_some_and(|entry| {
                entry.matches(source.scene(), resource, source.content_hashes().hit_test)
            }),
        })
    }

    /// Physical index, query, pass and copy work for the current GPU index.
    pub fn hit_test_metrics(&self) -> Result<Option<HitQueryMetrics>, NativeHitQueryError> {
        if !self.hit_test_index_status()?.uploaded {
            return Ok(None);
        }
        Ok(self
            .hit_tests
            .index
            .as_ref()
            .map(|entry| entry.gpu.metrics()))
    }

    /// Start one query against the installed scene. The supplied record owns
    /// query coordinates, root and flags. Array counts come from the scene.
    #[cfg_attr(
        target_arch = "wasm32",
        expect(
            clippy::arc_with_non_send_sync,
            reason = "The native hit index owns the exact scene generation expected by the shared GPU query API"
        )
    )]
    pub async fn begin_hit_test(
        &mut self,
        request: wire::HitTestQuery,
    ) -> Result<u64, NativeHitQueryError> {
        self.require_live_device()?;
        let requested = request.flags & HIT_TEST_RESULT_CAPACITY_MASK;
        let allowed =
            HIT_TEST_RESULT_CAPACITY_MASK | HIT_TEST_ELLIPSE_REGION | HIT_TEST_BOUNDS_REGION;
        if self.hit_tests.pending.is_some()
            || request.flags & !allowed != 0
            || requested > HIT_TEST_MAX_RESULT_COUNT
            || (request.flags & HIT_TEST_ELLIPSE_REGION != 0
                && request.flags & HIT_TEST_BOUNDS_REGION == 0)
            || ![
                request.point.x,
                request.point.y,
                request.region_max.x,
                request.region_max.y,
            ]
            .into_iter()
            .all(f32::is_finite)
        {
            return Err(NativeHitQueryError::InvalidRequest);
        }
        let retained = self
            .retained_cpu_state()
            .ok_or(NativeHitQueryError::Unsupported)?;
        let source = retained.scene().clone();
        let hash = retained.content_hashes().hit_test;
        let (resource_index, page) = match source.retained_hit_test_index() {
            Some(value) => value,
            None => {
                self.hit_tests.index = None;
                return Err(NativeHitQueryError::Unsupported);
            }
        };
        if let Some(entry) = self
            .hit_tests
            .index
            .as_mut()
            .filter(|entry| entry.matches(&source, resource_index, hash))
        {
            if !Arc::ptr_eq(&entry.source, &source) {
                entry.gpu.rebind_native_source(&source);
                entry.source = source;
                entry.resource_index = resource_index;
            }
        } else {
            let index = Arc::new(
                source
                    .hit_index(resource_index)
                    .map_err(|_| NativeHitQueryError::Unsupported)?,
            );
            let ordered = self.core.options.engine_flags & ENGINE_ORDERED_HIT_QUERIES != 0;
            let scope = self
                .core
                .device
                .push_error_scope(wgpu::ErrorFilter::Validation);
            let candidate = GpuHitIndex::new_native(
                &self.core.device,
                &self.core.queue,
                index,
                ordered,
                self.hit_tests.index.as_ref().map(|entry| &entry.gpu),
            );
            let validation = scope.pop().await;
            self.require_live_device()?;
            if let Some(error) = validation {
                return Err(NativeHitQueryError::Query(Error::from(error).into()));
            }
            let gpu = candidate.map_err(|_| NativeHitQueryError::Unsupported)?;
            self.hit_tests.index = Some(UploadedIndex {
                source,
                resource_index,
                hash,
                gpu,
            });
        }
        if request.root_node_index >= page.node_count {
            return Err(NativeHitQueryError::InvalidRequest);
        }
        let entry = self
            .hit_tests
            .index
            .as_mut()
            .ok_or(NativeHitQueryError::Unsupported)?;
        let previous_count = entry.gpu.metrics().submissions;
        let work = entry.gpu.begin_native(request).await;
        let submitted = entry.gpu.metrics().submissions.wrapping_sub(previous_count);
        self.require_live_device()?;
        let work = work?;
        if submitted == 0 && work.submission().is_none() {
            return Err(NativeHitQueryError::Unsupported);
        }
        let receipt = work.submission().cloned();
        self.core
            .submissions
            .observe(&self.core.queue, receipt, submitted);
        let token = self.hit_tests.next_token.wrapping_add(1).max(1);
        self.hit_tests.next_token = token;
        self.hit_tests.pending = Some(Pending {
            token,
            requested: requested as usize,
            work,
        });
        self.core.submissions.finish_batch(&self.core.device);
        Ok(token)
    }

    /// Poll the original map callback. An empty destination discards the list.
    /// Pending work and errors leave the supplied destination untouched.
    pub fn poll_hit_test(
        &mut self,
        token: u64,
        results: &mut [HitResult],
    ) -> Result<Option<NativeHitQueryResult>, NativeHitQueryError> {
        self.require_live_device()?;
        let pending = self.hit_tests.admit_output(token, results.len())?;
        #[cfg(not(target_arch = "wasm32"))]
        self.core
            .device
            .poll(wgpu::PollType::Poll)
            .map_err(|e| HitQueryError::Readback(e.to_string()))?;
        let Some(output) = pending.work.try_take_completed() else {
            return Ok(None);
        };
        let requested = pending.requested;
        self.hit_tests.pending = None;
        let output = output?;
        let copied = if requested != 0 && !results.is_empty() {
            output.copy_hits(results)
        } else {
            0
        };
        Ok(Some(NativeHitQueryResult {
            summary: output.summary(),
            result_count: copied as u32,
        }))
    }

    /// Desktop map completion drives only the device callback queue. Browser
    /// hosts keep the pending token and poll from subsequent event-loop turns.
    pub fn wait_hit_test(
        &mut self,
        token: u64,
        results: &mut [HitResult],
    ) -> Result<NativeHitQueryResult, NativeHitQueryError> {
        self.require_live_device()?;
        self.hit_tests.admit_output(token, results.len())?;
        #[cfg(target_arch = "wasm32")]
        return Err(NativeHitQueryError::Unsupported);
        #[cfg(not(target_arch = "wasm32"))]
        loop {
            if let Some(result) = self.poll_hit_test(token, results)? {
                return Ok(result);
            }
            std::thread::sleep(std::time::Duration::from_millis(1));
        }
    }
}
