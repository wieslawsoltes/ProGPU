//! Original immutable scene updates, independent family identities and actual
//! prepared-page leases. Retained pixels are committed by the layer pool only.
use super::*;
use crate::native_scene::{
    NativeScene, NativeSceneAdmissionError, NativeSceneContentHashes, NativeSceneValidationError,
    engine_resources::{
        NativeExternalImages,
        layers::{NativeLayerOutputKey, NativeLayerTarget, NativeLayerTargetId},
    },
    execution::{
        NativeReplayLayerPop, NativeReplayLayerPush, NativeSceneCompileOptions, NativeSceneFrame,
        NativeSceneResourcePlan,
    },
    identity::{
        append_content_hash64, append_content_u32s, presentation_content_hash, scene_bytes_equal,
    },
};
mod identity;
mod output;
mod prepared;
mod update;
pub use identity::{NativeBundleCacheIdentity, NativePageCacheIdentity, NativeReplayCacheIdentity};
pub use output::NativeLayerCacheSelection;
pub use update::{
    NativeExternalUpdateCandidate, NativeSceneSnapshot, NativeSceneUpdateCandidate,
    NativeSceneUpdateError,
};

/// Exact original release families. An update never destroys leased objects;
/// outer cache entries retire their own references at these boundaries.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeCacheInvalidation {
    /// Whether original render bundle lookup must retire its cached entry.
    pub render_bundles: bool,
    /// Whether original glyph paint lookup must retire its cached entry.
    pub glyph_paints: bool,
    /// Whether image resource lookup must retire its cached entry.
    pub images: bool,
    /// Whether native 3D resource lookup must retire its cached entry.
    pub three_d: bool,
}
/// One actual device/resource scope. CPU snapshots may still change after loss,
/// while all old GPU owners remain retained until terminal cache destruction.
pub struct NativeSceneCache {
    device: wgpu::Device,
    resource_scope: u64,
    owner: Arc<()>,
    epoch: u64,
    lost: bool,
    snapshot: Option<Arc<NativeSceneSnapshot>>,
    external: NativeExternalImages,
    prepared: Option<prepared::Entry>,
}
impl NativeSceneCache {
    /// Start a cache bound to the exact device, external images and resource scope.
    pub fn new(
        device: &wgpu::Device,
        resource_scope: u64,
        external: NativeExternalImages,
    ) -> Result<Self, Error> {
        if external.device() != device {
            return Err(Error::ResourceDomain);
        }
        Ok(Self {
            device: device.clone(),
            resource_scope,
            owner: Arc::new(()),
            epoch: 0,
            lost: false,
            snapshot: None,
            external,
            prepared: None,
        })
    }
    /// Borrow the device that owns this cache's GPU allocations.
    pub fn device(&self) -> &wgpu::Device {
        &self.device
    }
    /// Return the selected external-resource scope identity.
    pub fn resource_scope(&self) -> u64 {
        self.resource_scope
    }
    /// Borrow the current admitted immutable CPU scene, if installed.
    pub fn snapshot(&self) -> Option<&Arc<NativeSceneSnapshot>> {
        self.snapshot.as_ref()
    }
    /// Borrow the ordered external image binding table.
    pub fn external_images(&self) -> &NativeExternalImages {
        &self.external
    }
    /// Report whether the original device owner has been marked lost.
    pub fn is_device_lost(&self) -> bool {
        self.lost
    }
    /// Terminal loss does not release GPU owners from a later CPU scene update.
    pub fn mark_device_lost(&mut self) {
        self.lost = true;
    }
    fn next_epoch(&self) -> Result<u64, Error> {
        self.epoch.checked_add(1).ok_or(Error::Capacity)
    }
    fn admit_candidate(&self, owner: &Arc<()>, epoch: u64) -> Result<(), Error> {
        if !Arc::ptr_eq(&self.owner, owner) || epoch != self.epoch {
            Err(Error::ResourceDomain)
        } else {
            Ok(())
        }
    }
}

impl GpuMemoryOwner for NativeSceneCache {
    fn visit_gpu_memory(&self, inventory: &mut NativeGpuMemoryInventory) -> Result<(), Error> {
        self.external.visit_gpu_memory(inventory)?;
        self.prepared.visit_gpu_memory(inventory)
    }
}
