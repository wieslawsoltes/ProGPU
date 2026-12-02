//! Native materialized target allocation and replay state. Whole-command
//! admission belongs to the execution preflight; these plans consume its budgets.
use super::*;
use crate::native_scene::execution::{
    NativeSceneFrame, NativeScissor,
    budget::{
        CACHED_LAYER_SLOT_BASE, LAYER_SLOT_COUNT, MAX_CACHED_LAYERS, NativeCacheBudget,
        NativeLayerBudget,
    },
};
mod cache;
#[cfg(feature = "gpu")]
mod composite;
#[cfg(feature = "gpu")]
pub use composite::{
    NativeLayerCompositeEngine, NativeLayerCompositeMetrics, PreparedNativeLayerComposite,
};
mod quad;
mod replay;
pub use cache::{NativeLayerOutputCache, NativeLayerOutputKey};
pub use quad::{
    NativeLayerQuadPath, native_layer_quad, native_transformed_layer_quad,
    native_transformed_layer_quad_with_preference,
};
pub use replay::{NativeDepthLoad, NativeLayerPassState, NativeTargetLoad, NativeTargetPass};
#[cfg(feature = "gpu")]
mod gpu;
#[cfg(feature = "gpu")]
pub use gpu::{
    NativeLayerDepthTarget, NativeLayerEffects, NativeLayerOutputUpdates, NativeLayerTarget,
    NativeLayerTargetPool, NativeLayerTexture, PreparedNativeLayerTargets,
};
/// Original presentation root or isolated texture slot identity.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum NativeLayerTargetId {
    /// The actual frame root attachment.
    Root,
    /// One assigned depth-indexed or retained cache target slot.
    Slot(u32),
}
impl NativeLayerTargetId {
    /// Admit an original native target index or the root sentinel.
    pub fn from_wire(value: u32) -> Result<Self, Error> {
        if value == SCENE_NO_INDEX {
            Ok(Self::Root)
        } else if value < LAYER_SLOT_COUNT {
            Ok(Self::Slot(value))
        } else {
            Err(Error::InvalidInput)
        }
    }
    /// Encode this target in the original native target index domain.
    pub fn wire(self) -> u32 {
        match self {
            Self::Root => SCENE_NO_INDEX,
            Self::Slot(i) => i,
        }
    }
}
/// Select additional actual root color or depth storage for this frame.
#[derive(Clone, Copy, Debug, Default)]
pub struct NativeLayerPoolOptions {
    /// Whether destination sampling requires private root color storage.
    pub root_color: bool,
    /// Whether native 3D draws require the original per-target depth attachments.
    pub depth: bool,
}
/// Requested physical allocation and original slot ownership for one target.
#[derive(Clone, Copy, Debug)]
pub struct NativeLayerTargetRequest {
    /// Original root or materialized slot identity.
    pub target: NativeLayerTargetId,
    /// Width and height of the actual requested allocation in pixels.
    pub size: [u32; 2],
    /// Whether this request needs an owned color texture.
    pub color: bool,
    /// Whether this request needs the original three effect textures.
    pub effects: bool,
    /// Whether this request needs depth storage.
    pub depth: bool,
    /// Original stable cache owner identity, or zero for transient storage.
    pub cache_identity: u64,
}
/// Exact stable cache-slot assignment. Previous owners remain reserved when
/// their identity occurs later in the incoming inventory.
#[derive(Clone, Debug)]
pub struct NativeLayerTargetPlan {
    frame: NativeSceneFrame,
    requests: Arc<[NativeLayerTargetRequest]>,
    cache_budget: NativeCacheBudget,
    identities: [u64; MAX_CACHED_LAYERS],
    source_texture_bytes: u64,
    depth_bytes: u64,
}
impl NativeLayerTargetPlan {
    /// Assign stable physical target slots from the complete native layer budget.
    pub fn new(
        frame: NativeSceneFrame,
        layers: &NativeLayerBudget,
        caches: &NativeCacheBudget,
        previous_identities: [u64; MAX_CACHED_LAYERS],
        options: NativeLayerPoolOptions,
    ) -> Result<Self, Error> {
        frame.resolve_presentation().ok_or(Error::InvalidInput)?;
        if layers.peak_materialized_depth > SCENE_MAX_MATERIALIZED_LAYERS
            || caches.count as usize > MAX_CACHED_LAYERS
        {
            return Err(Error::InvalidInput);
        }
        let mut source_texture_bytes = 0u64;
        for bytes in [
            layers.pooled_bytes(),
            caches.pooled_bytes(),
            layers.pooled_effect_bytes(),
            caches.pooled_effect_bytes(),
        ] {
            source_texture_bytes = source_texture_bytes
                .checked_add(bytes)
                .ok_or(Error::Capacity)?;
        }
        if options.root_color {
            source_texture_bytes = source_texture_bytes
                .checked_add(texture_bytes([frame.width, frame.height], 1)?)
                .ok_or(Error::Capacity)?;
        }
        if source_texture_bytes > u64::from(SCENE_MAX_LAYER_BYTES) {
            return Err(Error::Capacity);
        }
        let mut requests =
            allocate(1 + layers.peak_materialized_depth as usize + caches.count as usize)?;
        let mut depth_bytes = 0;
        if options.root_color || options.depth {
            requests.push(NativeLayerTargetRequest {
                target: NativeLayerTargetId::Root,
                size: [frame.width, frame.height],
                color: options.root_color,
                effects: false,
                depth: options.depth,
                cache_identity: 0,
            });
            if options.depth {
                depth_bytes = texture_bytes([frame.width, frame.height], 1)?;
            }
        }
        for index in 0..layers.peak_materialized_depth as usize {
            let size = [layers.slot_widths[index], layers.slot_heights[index]];
            if size.contains(&0) {
                return Err(Error::InvalidInput);
            }
            requests.push(NativeLayerTargetRequest {
                target: NativeLayerTargetId::Slot(index as u32),
                size,
                color: true,
                effects: layers.slot_effected[index],
                depth: options.depth,
                cache_identity: 0,
            });
            if options.depth {
                depth_bytes = depth_bytes
                    .checked_add(texture_bytes(size, 1)?)
                    .ok_or(Error::Capacity)?;
            }
        }
        let mut cache_budget = caches.clone();
        let mut identities = previous_identities;
        let mut retained = [false; MAX_CACHED_LAYERS];
        for cache in 0..caches.count as usize {
            let identity = caches.identities[cache];
            if identity == 0 || caches.identities[..cache].contains(&identity) {
                return Err(Error::InvalidInput);
            }
            let existing = identities.iter().position(|&i| i == identity);
            let index = existing
                .or_else(|| {
                    (0..MAX_CACHED_LAYERS).find(|&i| {
                        !retained[i]
                            && !caches.identities[..caches.count as usize].contains(&identities[i])
                    })
                })
                .ok_or(Error::Capacity)?;
            identities[index] = identity;
            retained[index] = true;
            let slot = CACHED_LAYER_SLOT_BASE + index as u32;
            cache_budget.slots[cache] = slot;
            let size = [caches.widths[cache], caches.heights[cache]];
            if size.contains(&0) {
                return Err(Error::InvalidInput);
            }
            requests.push(NativeLayerTargetRequest {
                target: NativeLayerTargetId::Slot(slot),
                size,
                color: true,
                effects: caches.effected[cache],
                depth: options.depth,
                cache_identity: identity,
            });
            if options.depth {
                depth_bytes = depth_bytes
                    .checked_add(texture_bytes(size, 1)?)
                    .ok_or(Error::Capacity)?;
            }
        }
        for i in 0..MAX_CACHED_LAYERS {
            if !retained[i] {
                identities[i] = 0;
            }
        }
        Ok(Self {
            frame,
            requests: requests.into(),
            cache_budget,
            identities,
            source_texture_bytes,
            depth_bytes,
        })
    }
    /// Return the actual frame selected by this allocation plan.
    pub fn frame(&self) -> NativeSceneFrame {
        self.frame
    }
    /// Borrow the complete original physical target allocation requests.
    pub fn requests(&self) -> &[NativeLayerTargetRequest] {
        &self.requests
    }
    /// Borrow the original cache budgets with actual slot assignments.
    pub fn cache_budget(&self) -> &NativeCacheBudget {
        &self.cache_budget
    }
    /// Borrow the stable retained cache ownership inventory by slot.
    pub fn cache_identities(&self) -> &[u64; MAX_CACHED_LAYERS] {
        &self.identities
    }
    /// Return the original pooled color and effect storage estimate in bytes.
    pub fn source_texture_bytes(&self) -> u64 {
        self.source_texture_bytes
    }
    /// Return physical depth texture storage in bytes.
    pub fn depth_budget_bytes(&self) -> u64 {
        self.depth_bytes
    }
}
fn texture_bytes(size: [u32; 2], count: u64) -> Result<u64, Error> {
    u64::from(size[0])
        .checked_mul(u64::from(size[1]))
        .and_then(|v| v.checked_mul(4))
        .and_then(|v| v.checked_mul(count))
        .ok_or(Error::Capacity)
}
/// Actual native layer texture and frame binding preparation work.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeLayerResourceMetrics {
    /// Number of new actual color textures.
    pub color_allocations: u64,
    /// Number of new actual depth textures.
    pub depth_allocations: u64,
    /// Number of new actual effect textures.
    pub effect_allocations: u64,
    /// Color texture allocation bytes.
    pub color_bytes: u64,
    /// Depth texture allocation bytes.
    pub depth_bytes: u64,
    /// Effect texture allocation bytes.
    pub effect_bytes: u64,
    /// Actual layer frame uniform uploads in bytes.
    pub uniform_upload_bytes: u64,
    /// Number of actual layer frame uniform allocations.
    pub uniform_allocations: u64,
    /// Number of actual layer frame or texture bindings created.
    pub bind_groups: u64,
}
