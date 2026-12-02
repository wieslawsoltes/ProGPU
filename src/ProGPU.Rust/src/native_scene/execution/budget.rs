//! Original retained-allocation ownership and bounded compilation/cache budgets.
use super::*;
use std::sync::atomic::{AtomicU64, Ordering};
/// Maximum number of original bounded draw passes.
pub const MAX_DRAW_PASSES: u32 = 16 * 1024;
/// Maximum aggregate effect passes admitted in one scene.
pub const MAX_EFFECT_PASSES: u32 = 16 * 1024;
/// Maximum number of independently retained layer cache identities.
pub const MAX_CACHED_LAYERS: usize = SCENE_MAX_MATERIALIZED_LAYERS as usize;
/// First target-pool slot reserved for retained layer caches.
pub const CACHED_LAYER_SLOT_BASE: u32 = SCENE_MAX_MATERIALIZED_LAYERS;
/// Total depth-indexed and retained cache layer slots.
pub const LAYER_SLOT_COUNT: u32 = SCENE_MAX_MATERIALIZED_LAYERS * 2;
/// Byte alignment of original dynamic effect uniform records.
pub const EFFECT_UNIFORM_ALIGNMENT: u32 = 256;
/// Aggregate compiled vertex storage limit in bytes.
pub const MAX_VERTEX_BYTES: u64 = 256 * 1024 * 1024;
/// Aggregate compiled index storage limit in bytes.
pub const MAX_INDEX_BYTES: u64 = 64 * 1024 * 1024;
/// Aggregate image texture payload limit in bytes.
pub const MAX_TEXTURE_BYTES: u64 = 256 * 1024 * 1024;
/// Aggregate path or glyph coverage staging limit in bytes.
pub const MAX_COVERAGE_BYTES: u64 = 256 * 1024 * 1024;
/// Combined scene compilation allocation limit in bytes.
pub const MAX_TOTAL_COMPILED_BYTES: u64 = 512 * 1024 * 1024;

/// Charges belong to actual live allocation owners; cache eviction alone never
/// releases bytes still retained by a prepared draw or a queue submission.
#[derive(Debug)]
pub struct NativeResidencyBudget {
    limit: u64,
    bytes: AtomicU64,
}
impl NativeResidencyBudget {
    /// Start a shared residency budget with the supplied byte ceiling.
    pub fn new(limit: u64) -> Self {
        Self {
            limit,
            bytes: AtomicU64::new(0),
        }
    }
    /// Read the number of bytes charged to live allocation owners.
    pub fn bytes(&self) -> u64 {
        self.bytes.load(Ordering::Relaxed)
    }
    /// Return the configured residency ceiling in bytes.
    pub fn limit(&self) -> u64 {
        self.limit
    }
    /// Reserve bytes for a live allocation or return `None` if it would exceed the limit.
    pub fn try_acquire(self: &Arc<Self>, count: u64) -> Option<NativeResidencyReservation> {
        let mut current = self.bytes.load(Ordering::Relaxed);
        loop {
            if count > self.limit || current > self.limit - count {
                return None;
            }
            match self.bytes.compare_exchange_weak(
                current,
                current + count,
                Ordering::Relaxed,
                Ordering::Relaxed,
            ) {
                Ok(_) => {
                    return Some(NativeResidencyReservation {
                        owner: Some(self.clone()),
                        bytes: count,
                    });
                }
                Err(actual) => current = actual,
            }
        }
    }
}
/// Charge held by one actual GPU allocation owner.
#[derive(Debug, Default)]
pub struct NativeResidencyReservation {
    owner: Option<Arc<NativeResidencyBudget>>,
    bytes: u64,
}
impl NativeResidencyReservation {
    /// Return whether this reservation still owns its byte charge.
    pub fn is_acquired(&self) -> bool {
        self.owner.is_some()
    }
    /// Count the number of bytes held by this reservation.
    pub fn bytes(&self) -> u64 {
        self.bytes
    }
    /// Release this reservation's charge immediately and retire its ownership.
    pub fn reset(&mut self) {
        if let Some(owner) = self.owner.take() {
            owner.bytes.fetch_sub(self.bytes, Ordering::Relaxed);
        }
        self.bytes = 0;
    }
}
impl Drop for NativeResidencyReservation {
    fn drop(&mut self) {
        self.reset();
    }
}

/// Bounded original source draw and compilation inventory.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct NativeCompilationBudget {
    /// Number of admitted source draw passes.
    pub draw_passes: u32,
    /// Aggregate vertex bytes charged by admitted draw families.
    pub vertex_bytes: u64,
    /// Aggregate index bytes charged by admitted draw families.
    pub index_bytes: u64,
    /// Aggregate texture bytes charged by admitted draw families.
    pub texture_bytes: u64,
    /// Aggregate coverage staging bytes charged by admitted draw families.
    pub coverage_bytes: u64,
}
impl NativeCompilationBudget {
    /// Charge a draw and its byte costs if the complete budget admits them.
    pub fn add(&mut self, vertices: u64, indices: u64, textures: u64, coverage: u64) -> bool {
        let add = |current: u64, value: u64, limit: u64| {
            if value > limit || current > limit - value {
                None
            } else {
                Some(current + value)
            }
        };
        if self.draw_passes == MAX_DRAW_PASSES {
            return false;
        }
        let Some(v) = add(self.vertex_bytes, vertices, MAX_VERTEX_BYTES) else {
            return false;
        };
        let Some(i) = add(self.index_bytes, indices, MAX_INDEX_BYTES) else {
            return false;
        };
        let Some(t) = add(self.texture_bytes, textures, MAX_TEXTURE_BYTES) else {
            return false;
        };
        let Some(c) = add(self.coverage_bytes, coverage, MAX_COVERAGE_BYTES) else {
            return false;
        };
        if v + i + t + c > MAX_TOTAL_COMPILED_BYTES {
            return false;
        }
        self.draw_passes = self.draw_passes.wrapping_add(1);
        self.vertex_bytes = v;
        self.index_bytes = i;
        self.texture_bytes = t;
        self.coverage_bytes = c;
        true
    }
    /// Sum the bytes charged across all compilation storage families.
    pub fn total_bytes(&self) -> u64 {
        self.vertex_bytes
            .wrapping_add(self.index_bytes)
            .wrapping_add(self.texture_bytes)
            .wrapping_add(self.coverage_bytes)
    }
}
/// Original ordered transient layer scope and pooled storage budget.
#[derive(Clone, Debug)]
pub struct NativeLayerBudget {
    /// Logical color storage charged by each active layer scope.
    pub live_bytes: [u64; SCENE_MAX_STACK_DEPTH as usize],
    /// Whether each active scope owns actual isolated target storage.
    pub live_materialized: [bool; SCENE_MAX_STACK_DEPTH as usize],
    /// Number of active source layer scopes.
    pub scope_depth: u32,
    /// Number of active materialized layer scopes.
    pub materialized_depth: u32,
    /// Largest materialized depth reached by the source traversal.
    pub peak_materialized_depth: u32,
    /// Color storage currently charged to active layer scopes.
    pub current_bytes: u64,
    /// Maximum simultaneous active color storage in bytes.
    pub peak_bytes: u64,
    /// Maximum required physical width for each materialized depth slot.
    pub slot_widths: [u32; SCENE_MAX_MATERIALIZED_LAYERS as usize],
    /// Maximum required physical height for each materialized depth slot.
    pub slot_heights: [u32; SCENE_MAX_MATERIALIZED_LAYERS as usize],
    /// Whether each materialized depth slot requires effect intermediates.
    pub slot_effected: [bool; SCENE_MAX_MATERIALIZED_LAYERS as usize],
}
impl Default for NativeLayerBudget {
    fn default() -> Self {
        Self {
            live_bytes: [0; SCENE_MAX_STACK_DEPTH as usize],
            live_materialized: [false; SCENE_MAX_STACK_DEPTH as usize],
            scope_depth: 0,
            materialized_depth: 0,
            peak_materialized_depth: 0,
            current_bytes: 0,
            peak_bytes: 0,
            slot_widths: [0; SCENE_MAX_MATERIALIZED_LAYERS as usize],
            slot_heights: [0; SCENE_MAX_MATERIALIZED_LAYERS as usize],
            slot_effected: [false; SCENE_MAX_MATERIALIZED_LAYERS as usize],
        }
    }
}
impl NativeLayerBudget {
    /// Like the source budget, a pooled-limit failure retains the candidate's
    /// accounting; the caller discards the complete failed preparation budget.
    pub fn push(&mut self, extent: NativeScissor, materialized: bool, effected: bool) -> bool {
        let width = if materialized {
            u64::from(extent.width.max(1))
        } else {
            0
        };
        let height = if materialized {
            u64::from(extent.height.max(1))
        } else {
            0
        };
        let Some(bytes) = width.checked_mul(height).and_then(|v| v.checked_mul(4)) else {
            return false;
        };
        if self.scope_depth >= SCENE_MAX_STACK_DEPTH
            || materialized && self.materialized_depth >= SCENE_MAX_MATERIALIZED_LAYERS
            || materialized
                && (bytes > u64::from(SCENE_MAX_LAYER_BYTES)
                    || self.current_bytes > u64::from(SCENE_MAX_LAYER_BYTES) - bytes)
        {
            return false;
        }
        if materialized {
            let slot = self.materialized_depth as usize;
            self.slot_widths[slot] = self.slot_widths[slot].max(width as u32);
            self.slot_heights[slot] = self.slot_heights[slot].max(height as u32);
            self.slot_effected[slot] |= effected;
        }
        let scope = self.scope_depth as usize;
        self.live_bytes[scope] = if materialized { bytes } else { 0 };
        self.live_materialized[scope] = materialized;
        self.scope_depth += 1;
        self.materialized_depth += u32::from(materialized);
        self.peak_materialized_depth = self.peak_materialized_depth.max(self.materialized_depth);
        self.current_bytes += if materialized { bytes } else { 0 };
        self.peak_bytes = self.peak_bytes.max(self.current_bytes);
        self.pooled_bytes() <= u64::from(SCENE_MAX_LAYER_BYTES)
    }
    /// Retire the latest layer scope while preserving its historical pooled maxima.
    pub fn pop(&mut self) -> bool {
        if self.scope_depth == 0 || self.scope_depth > SCENE_MAX_STACK_DEPTH {
            return false;
        }
        let scope = self.scope_depth as usize - 1;
        let materialized = u32::from(self.live_materialized[scope]);
        if self.current_bytes < self.live_bytes[scope] || self.materialized_depth < materialized {
            return false;
        }
        self.scope_depth -= 1;
        self.current_bytes -= self.live_bytes[scope];
        self.materialized_depth -= materialized;
        true
    }
    /// Calculate four-byte color storage across all assigned depth slots.
    pub fn pooled_bytes(&self) -> u64 {
        pooled(
            &self.slot_widths,
            &self.slot_heights,
            &self.slot_effected,
            self.peak_materialized_depth,
            4,
            false,
        )
    }
    /// Calculate the original three effect textures per effected depth slot.
    pub fn pooled_effect_bytes(&self) -> u64 {
        pooled(
            &self.slot_widths,
            &self.slot_heights,
            &self.slot_effected,
            self.peak_materialized_depth,
            12,
            true,
        )
    }
    /// Largest pooled color width across materialized slots.
    pub fn maximum_width(&self) -> u32 {
        self.slot_widths.into_iter().max().unwrap_or(0)
    }
    /// Largest pooled color height across materialized slots.
    pub fn maximum_height(&self) -> u32 {
        self.slot_heights.into_iter().max().unwrap_or(0)
    }
}
/// Original stable content-cache inventory and independent storage bounds.
#[derive(Clone, Debug, Default)]
pub struct NativeCacheBudget {
    /// Nonzero source identity of each retained cache entry.
    pub identities: [u64; MAX_CACHED_LAYERS],
    /// Source content revision selected for each cache identity.
    pub revisions: [u64; MAX_CACHED_LAYERS],
    /// Whether each cache entry admits original shared source output.
    pub shared: [bool; MAX_CACHED_LAYERS],
    /// Physical allocation width of each selected cache.
    pub widths: [u32; MAX_CACHED_LAYERS],
    /// Physical allocation height of each selected cache.
    pub heights: [u32; MAX_CACHED_LAYERS],
    /// Whether each cache entry requires effect intermediates.
    pub effected: [bool; MAX_CACHED_LAYERS],
    /// Actual pool slot assigned by the retained target planner.
    pub slots: [u32; MAX_CACHED_LAYERS],
    /// Number of active cache entries in the fixed arrays.
    pub count: u32,
}
impl NativeCacheBudget {
    /// Admit one cache placement or prove that it shares the exact existing entry.
    pub fn add(
        &mut self,
        identity: u64,
        extent: NativeScissor,
        has_effect: bool,
        allow_shared: bool,
        revision: u64,
    ) -> bool {
        if allow_shared && (revision == 0 || has_effect || extent.x != 0 || extent.y != 0) {
            return false;
        }
        if self.count as usize > MAX_CACHED_LAYERS {
            return false;
        }
        for i in 0..self.count as usize {
            if self.identities[i] == identity {
                return allow_shared
                    && self.shared[i]
                    && self.revisions[i] == revision
                    && self.widths[i] == extent.width.max(1)
                    && self.heights[i] == extent.height.max(1)
                    && !self.effected[i];
            }
        }
        if identity == 0 || self.count as usize == MAX_CACHED_LAYERS {
            return false;
        }
        let i = self.count as usize;
        self.identities[i] = identity;
        self.revisions[i] = revision;
        self.shared[i] = allow_shared;
        self.widths[i] = extent.width.max(1);
        self.heights[i] = extent.height.max(1);
        self.effected[i] = has_effect;
        self.count += 1;
        self.pooled_bytes() <= u64::from(SCENE_MAX_LAYER_BYTES)
    }
    /// Calculate four-byte color storage across selected retained caches.
    pub fn pooled_bytes(&self) -> u64 {
        pooled(
            &self.widths,
            &self.heights,
            &self.effected,
            self.count,
            4,
            false,
        )
    }
    /// Calculate the original three effect textures per effected cache.
    pub fn pooled_effect_bytes(&self) -> u64 {
        pooled(
            &self.widths,
            &self.heights,
            &self.effected,
            self.count,
            12,
            true,
        )
    }
    /// Largest pooled color width across selected caches.
    pub fn maximum_width(&self) -> u32 {
        self.widths.into_iter().max().unwrap_or(0)
    }
    /// Largest pooled color height across selected caches.
    pub fn maximum_height(&self) -> u32 {
        self.heights.into_iter().max().unwrap_or(0)
    }
}
fn pooled(
    widths: &[u32],
    heights: &[u32],
    effected: &[bool],
    count: u32,
    bpp: u64,
    only_effected: bool,
) -> u64 {
    let count = count as usize;
    if count > widths.len() || count > heights.len() || count > effected.len() {
        return u64::MAX;
    }
    let mut result = 0u64;
    for i in 0..count {
        if only_effected && !effected[i] {
            continue;
        }
        let Some(bytes) = u64::from(widths[i])
            .checked_mul(u64::from(heights[i]))
            .and_then(|v| v.checked_mul(bpp))
        else {
            return u64::MAX;
        };
        let Some(total) = result.checked_add(bytes) else {
            return u64::MAX;
        };
        result = total;
    }
    result
}
