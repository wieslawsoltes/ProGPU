use super::*;
/// Immutable source packet and independent content identities retained by the cache.
#[derive(Clone, Debug)]
pub struct NativeSceneSnapshot {
    scene: Arc<NativeScene>,
    raw_hash: u64,
    hashes: NativeSceneContentHashes,
    scope: u64,
}
impl NativeSceneSnapshot {
    /// Borrow the admitted native scene from this snapshot.
    pub fn scene(&self) -> &Arc<NativeScene> {
        &self.scene
    }
    /// Return the original complete scene packet content hash.
    pub fn raw_hash(&self) -> u64 {
        self.raw_hash
    }
    /// Return the independent original resource family hashes.
    pub fn content_hashes(&self) -> NativeSceneContentHashes {
        self.hashes
    }
    /// Return the scope selected for external resource resolution.
    pub fn resource_scope(&self) -> u64 {
        self.scope
    }
}
#[derive(Clone, Copy, Debug, PartialEq, thiserror::Error)]
#[error(
    "native scene update status {status}, validation {validation_error} at byte {error_offset}"
)]
/// Original native scene update diagnostic with admission metrics.
pub struct NativeSceneUpdateError {
    /// Original native status code.
    pub status: u32,
    /// Source validation category reported by the original scene loader.
    pub validation_error: u32,
    /// Byte offset of the source validation or generation failure.
    pub error_offset: u32,
    metrics: wire::Metrics,
}
impl NativeSceneUpdateError {
    /// Return the original admitted metrics available at the time of failure.
    pub fn metrics(&self) -> wire::Metrics {
        self.metrics
    }
    /// Publish these error diagnostics into a size-admitted metrics record.
    pub fn write_metrics(&self, destination: &mut wire::Metrics) {
        publish(destination, self.metrics);
    }
    fn admission(error: NativeSceneAdmissionError) -> Self {
        let metrics = error.metrics();
        Self {
            status: error.status(),
            validation_error: metrics.validation_error,
            error_offset: metrics.error_offset,
            metrics,
        }
    }
    fn generation(scene: &NativeScene, offset: u32) -> Self {
        // Original update first writes complete successful scene metrics, then
        // changes only the generation diagnostic fields on a rejected update.
        let mut metrics = scene.metrics();
        metrics.validation_error = NativeSceneValidationError::Generation as u32;
        metrics.error_offset = offset;
        Self {
            status: STATUS_INVALID_ARGUMENT,
            validation_error: metrics.validation_error,
            error_offset: offset,
            metrics,
        }
    }
}
/// Prepared before replacing the selected immutable CPU source generation.
pub struct NativeSceneUpdateCandidate {
    owner: Arc<()>,
    epoch: u64,
    snapshot: Arc<NativeSceneSnapshot>,
    reused: bool,
    metrics: wire::Metrics,
}
impl NativeSceneUpdateCandidate {
    /// Borrow the admitted CPU snapshot selected by this candidate.
    pub fn snapshot(&self) -> &Arc<NativeSceneSnapshot> {
        &self.snapshot
    }
    /// Report whether exact source bytes reused the current immutable owner.
    pub fn snapshot_reused(&self) -> bool {
        self.reused
    }
    /// Return source validation metrics for the candidate.
    pub fn metrics(&self) -> wire::Metrics {
        self.metrics
    }
    /// Publish the candidate's source metrics into a size-admitted wire record.
    pub fn write_metrics(&self, destination: &mut wire::Metrics) {
        publish(destination, self.metrics);
    }
}
/// Exact source-owned table candidate. No callback runs under cache mutation.
pub struct NativeExternalUpdateCandidate {
    owner: Arc<()>,
    epoch: u64,
    external: NativeExternalImages,
    identical: bool,
}
impl NativeExternalUpdateCandidate {
    /// Borrow the exact external views retained by the candidate.
    pub fn external_images(&self) -> &NativeExternalImages {
        &self.external
    }
    /// Report whether candidate views and source descriptors match the live table.
    pub fn identical(&self) -> bool {
        self.identical
    }
}
impl NativeSceneCache {
    /// Exact-byte equality precedes parsing and generation admission, as in the
    /// original update entry point. The caller supplies immutable owned bytes.
    pub fn prepare_scene(
        &self,
        bytes: Arc<[u8]>,
    ) -> Result<NativeSceneUpdateCandidate, NativeSceneUpdateError> {
        if let Some(prior) = &self.snapshot {
            if scene_bytes_equal(prior.scene.envelope().bytes(), &bytes) {
                return Ok(self.reused(prior.clone()));
            }
        }
        let scene = Arc::new(NativeScene::new(bytes).map_err(NativeSceneUpdateError::admission)?);
        self.prepare_admitted_scene(scene)
    }
    /// Same contract when the caller already owns full native semantic admission.
    pub fn prepare_admitted_scene(
        &self,
        scene: Arc<NativeScene>,
    ) -> Result<NativeSceneUpdateCandidate, NativeSceneUpdateError> {
        if let Some(prior) = &self.snapshot {
            if scene_bytes_equal(prior.scene.envelope().bytes(), scene.envelope().bytes()) {
                return Ok(self.reused(prior.clone()));
            }
            let incoming = scene.envelope().header();
            let previous = prior.scene.envelope().header();
            if incoming.scene_id == previous.scene_id {
                if incoming.generation <= previous.generation {
                    return Err(NativeSceneUpdateError::generation(&scene, 0));
                }
                scene
                    .admit_resource_generations_after(&prior.scene)
                    .map_err(|error| NativeSceneUpdateError::generation(&scene, error.offset))?;
            }
        }
        let metrics = scene.metrics();
        let snapshot = Arc::new(NativeSceneSnapshot {
            raw_hash: scene.raw_content_hash(),
            hashes: scene.content_hashes(self.resource_scope),
            scope: self.resource_scope,
            scene,
        });
        Ok(NativeSceneUpdateCandidate {
            owner: self.owner.clone(),
            epoch: self.epoch,
            snapshot,
            reused: false,
            metrics,
        })
    }
    fn reused(&self, snapshot: Arc<NativeSceneSnapshot>) -> NativeSceneUpdateCandidate {
        let mut metrics = snapshot.scene.metrics();
        metrics.flags |= SCENE_METRICS_SNAPSHOT_REUSED;
        NativeSceneUpdateCandidate {
            owner: self.owner.clone(),
            epoch: self.epoch,
            snapshot,
            reused: true,
            metrics,
        }
    }
    /// Commit a scene candidate from this cache's current owner epoch.
    pub fn commit_scene(
        &mut self,
        candidate: NativeSceneUpdateCandidate,
    ) -> Result<NativeCacheInvalidation, Error> {
        self.admit_candidate(&candidate.owner, candidate.epoch)?;
        if candidate.reused {
            return Ok(NativeCacheInvalidation::default());
        }
        let epoch = self.next_epoch()?;
        self.snapshot = Some(candidate.snapshot);
        self.epoch = epoch;
        // Retain the last actual prepared generation; exact source-owner lookup
        // no longer selects it. This matches family caches surviving a CPU update.
        Ok(NativeCacheInvalidation {
            render_bundles: !self.lost,
            ..Default::default()
        })
    }
    /// Validate an ordered external binding candidate for this device and epoch.
    pub fn prepare_external(
        &self,
        external: NativeExternalImages,
    ) -> Result<NativeExternalUpdateCandidate, Error> {
        if self.lost || external.device() != &self.device {
            return Err(Error::ResourceDomain);
        }
        // NativeExternalImages already validates the complete ordered role/ID,
        // dimensions and generation inventory and retains every actual view.
        let identical = self.external.same_bindings(&external);
        Ok(NativeExternalUpdateCandidate {
            owner: self.owner.clone(),
            epoch: self.epoch,
            external,
            identical,
        })
    }
    /// Commit a valid current external candidate and return original invalidation categories.
    pub fn commit_external(
        &mut self,
        candidate: NativeExternalUpdateCandidate,
    ) -> Result<NativeCacheInvalidation, Error> {
        self.admit_candidate(&candidate.owner, candidate.epoch)?;
        if self.lost {
            return Err(Error::ResourceDomain);
        }
        if candidate.identical {
            return Ok(NativeCacheInvalidation::default());
        }
        let epoch = self.next_epoch()?;
        self.prepared = None;
        self.external = candidate.external;
        self.epoch = epoch;
        Ok(NativeCacheInvalidation {
            render_bundles: true,
            glyph_paints: true,
            images: true,
            three_d: true,
        })
    }
}
fn publish(destination: &mut wire::Metrics, mut metrics: wire::Metrics) {
    if destination.struct_size >= wire::Metrics::WIRE_SIZE as u32 {
        metrics.struct_size = destination.struct_size;
        *destination = metrics;
    }
}
