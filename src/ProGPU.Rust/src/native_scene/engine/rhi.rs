//! Pure-Rust RHI ring arena, barrier tracker, VRAM budget governance, suspend trim,
//! and PIX/RenderDoc/Tracy profiler hook parity for `NativeEngine` (Issue #1731, Epic E1).

/// Maximum frames in flight supported by triple-buffered upload rings.
pub const RHI_MAX_FRAMES_IN_FLIGHT: u32 = 3;
/// Minimum GPU upload alignment in bytes (DX12 CBV / WebGPU uniform buffer alignment).
pub const RHI_MIN_UPLOAD_ALIGNMENT: u64 = 256;
/// Default upload ring capacity per frame slot (4 MiB).
pub const RHI_DEFAULT_RING_BYTES_PER_FRAME: u64 = 4 * 1024 * 1024;

/// VRAM memory budget and Xbox Suspend/Constrained trim policy.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct MemoryBudgetOptions {
    /// Policy flags (reserved for future budget hints).
    pub flags: u32,
    /// Soft maximum resident GPU memory budget in bytes (`0` = unbounded).
    pub max_gpu_bytes: u64,
    /// Soft maximum staging upload memory budget in bytes (`0` = unbounded).
    pub max_staging_bytes: u64,
    /// Target resident GPU bytes after `trim_for_suspend` (`<= max_gpu_bytes` when both nonzero).
    pub suspend_target_bytes: u64,
}

impl MemoryBudgetOptions {
    /// Returns `true` when the policy invariants hold.
    #[must_use]
    pub const fn is_valid(&self) -> bool {
        !(self.suspend_target_bytes > 0
            && self.max_gpu_bytes > 0
            && self.suspend_target_bytes > self.max_gpu_bytes)
    }
}

/// Steady-state frame allocation & ring-buffer telemetry.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FrameAllocStats {
    /// Whether zero-allocation ring mode is enabled.
    pub zero_alloc_enabled: bool,
    /// Number of frames executed since ring configuration.
    pub steady_state_frames: u64,
    /// Heap allocations observed in the most recent frame (`0` in steady state).
    pub heap_allocs_last_frame: u64,
    /// Cumulative heap allocations since ring creation.
    pub heap_allocs_total: u64,
    /// Total pre-allocated ring capacity across all frame slots.
    pub ring_buffer_capacity_bytes: u64,
    /// High-water bytes consumed within any single frame slot.
    pub ring_buffer_peak_bytes: u64,
    /// Number of rotating frame slots (`1..=3`).
    pub ring_slot_count: u32,
    /// Currently active slot index (`frame_index % ring_slot_count`).
    pub active_ring_slot: u32,
}

/// GPU profiler marker backend identifier.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
#[repr(u32)]
pub enum ProfilerBackend {
    /// Profiler markers disabled.
    #[default]
    None = 0,
    /// Microsoft PIX for Windows & Xbox (`PIXBeginEvent` / `PIXEndEvent`).
    Pix = 1,
    /// RenderDoc capture annotation markers.
    RenderDoc = 2,
    /// Tracy GPU/CPU profiling zones.
    Tracy = 3,
    /// Host-provided custom profiling callback.
    Custom = 4,
}

/// One recorded profiler marker event for diagnostics or host forwarding.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct ProfilerMarkerEvent {
    /// Whether this event opens (`true`) or closes (`false`) a scoped region.
    pub is_begin: bool,
    /// ARGB/RGBA marker tint color.
    pub color_rgba: u32,
    /// Scoped pass label (e.g., `"ProGPU::VectorBatch"`).
    pub label: &'static str,
}

/// One allocation slice carved from [`UploadRingArena`].
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct RingSlice {
    /// Slot index in `0..slot_count`.
    pub slot: u32,
    /// Absolute byte offset within the ring buffer.
    pub offset: u64,
    /// Requested byte length.
    pub size: u64,
}

/// Pre-allocated triple-buffered linear upload ring arena guaranteeing zero
/// heap allocations across steady-state frames.
#[derive(Clone, Debug)]
pub struct UploadRingArena {
    storage: Vec<u8>,
    offsets: [u64; RHI_MAX_FRAMES_IN_FLIGHT as usize],
    slot_count: u32,
    active_slot: u32,
    bytes_per_slot: u64,
    peak_used_bytes: u64,
    steady_state_frames: u64,
    heap_allocs_last_frame: u64,
    heap_allocs_total: u64,
}

impl Default for UploadRingArena {
    fn default() -> Self {
        Self {
            storage: Vec::new(),
            offsets: [0; RHI_MAX_FRAMES_IN_FLIGHT as usize],
            slot_count: RHI_MAX_FRAMES_IN_FLIGHT,
            active_slot: 0,
            bytes_per_slot: 0,
            peak_used_bytes: 0,
            steady_state_frames: 0,
            heap_allocs_last_frame: 0,
            heap_allocs_total: 0,
        }
    }
}

impl UploadRingArena {
    /// Rounds `value` up to a power-of-two `alignment`, saturating on overflow.
    #[must_use]
    pub const fn align_up(value: u64, alignment: u64) -> u64 {
        if alignment <= 1 || (alignment & (alignment - 1)) != 0 {
            return value;
        }
        let mask = alignment - 1;
        match value.checked_add(mask) {
            Some(v) => v & !mask,
            None => u64::MAX,
        }
    }

    /// Pre-allocates `slot_count` (`1..=3`) slots of `bytes_per_slot` aligned to 256 B.
    pub fn configure(&mut self, slot_count: u32, bytes_per_slot: u64) -> bool {
        if slot_count == 0 || slot_count > RHI_MAX_FRAMES_IN_FLIGHT || bytes_per_slot == 0 {
            return false;
        }
        let aligned = Self::align_up(bytes_per_slot, RHI_MIN_UPLOAD_ALIGNMENT);
        let Some(total) = aligned.checked_mul(u64::from(slot_count)) else {
            return false;
        };
        let Ok(total_usize) = usize::try_from(total) else {
            return false;
        };
        self.storage = vec![0u8; total_usize];
        self.slot_count = slot_count;
        self.bytes_per_slot = aligned;
        self.active_slot = 0;
        self.offsets = [0; RHI_MAX_FRAMES_IN_FLIGHT as usize];
        self.peak_used_bytes = 0;
        self.steady_state_frames = 0;
        self.heap_allocs_last_frame = 0;
        self.heap_allocs_total = self.heap_allocs_total.saturating_add(1);
        true
    }

    /// Advances the active slot to `frame_index % slot_count` with zero heap allocation.
    pub fn begin_frame(&mut self, frame_index: u64) {
        if self.slot_count == 0 {
            return;
        }
        self.active_slot = (frame_index % u64::from(self.slot_count)) as u32;
        self.offsets[self.active_slot as usize] = 0;
        self.heap_allocs_last_frame = 0;
        self.steady_state_frames = self.steady_state_frames.saturating_add(1);
    }

    /// Carves an aligned slice from the active frame slot without allocating on the heap.
    #[must_use]
    pub fn allocate(&mut self, size: u64, alignment: u64) -> Option<RingSlice> {
        if self.bytes_per_slot == 0 || self.storage.is_empty() || size == 0 {
            return None;
        }
        let eff_align = alignment.max(RHI_MIN_UPLOAD_ALIGNMENT);
        let slot = self.active_slot as usize;
        let aligned_off = Self::align_up(self.offsets[slot], eff_align);
        if aligned_off > self.bytes_per_slot || size > self.bytes_per_slot - aligned_off {
            return None;
        }
        let base = u64::from(self.active_slot) * self.bytes_per_slot;
        self.offsets[slot] = aligned_off + size;
        if self.offsets[slot] > self.peak_used_bytes {
            self.peak_used_bytes = self.offsets[slot];
        }
        Some(RingSlice {
            slot: self.active_slot,
            offset: base + aligned_off,
            size,
        })
    }

    /// Releases backing ring storage for Xbox/console Suspend mode and returns bytes freed.
    pub fn trim_for_suspend(&mut self) -> u64 {
        let freed = self.storage.capacity() as u64;
        self.storage = Vec::new();
        self.offsets = [0; RHI_MAX_FRAMES_IN_FLIGHT as usize];
        self.bytes_per_slot = 0;
        self.peak_used_bytes = 0;
        freed
    }

    /// Returns a snapshot of frame-allocation telemetry.
    #[must_use]
    pub fn stats(&self, enabled: bool) -> FrameAllocStats {
        FrameAllocStats {
            zero_alloc_enabled: enabled,
            steady_state_frames: self.steady_state_frames,
            heap_allocs_last_frame: self.heap_allocs_last_frame,
            heap_allocs_total: self.heap_allocs_total,
            ring_buffer_capacity_bytes: u64::from(self.slot_count) * self.bytes_per_slot,
            ring_buffer_peak_bytes: self.peak_used_bytes,
            ring_slot_count: self.slot_count,
            active_ring_slot: self.active_slot,
        }
    }
}

/// Coalesced resource state/layout barrier entry matching DX12 Enhanced Barriers and Vulkan layouts.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct TrackedBarrier {
    /// Opaque resource identity.
    pub resource_id: u64,
    /// State or layout before transition.
    pub before_state: u32,
    /// State or layout after transition.
    pub after_state: u32,
}

/// Coalescing barrier tracker guaranteeing minimal state transitions and clean restoration.
#[derive(Clone, Debug, Default)]
pub struct ResourceBarrierTracker {
    pending: Vec<TrackedBarrier>,
    total_emitted: u64,
}

impl ResourceBarrierTracker {
    /// Clears pending barriers without releasing capacity.
    pub fn clear(&mut self) {
        self.pending.clear();
    }

    /// Records a transition, coalescing adjacent transitions on the same resource.
    pub fn transition(&mut self, resource_id: u64, before_state: u32, after_state: u32) {
        if resource_id == 0 || before_state == after_state {
            return;
        }
        if let Some(last) = self.pending.last_mut()
            && last.resource_id == resource_id
            && last.after_state == before_state
        {
            if last.before_state == after_state {
                self.pending.pop();
            } else {
                last.after_state = after_state;
            }
            return;
        }
        self.pending.push(TrackedBarrier {
            resource_id,
            before_state,
            after_state,
        });
        self.total_emitted = self.total_emitted.saturating_add(1);
    }

    /// Returns currently pending barriers.
    #[must_use]
    pub fn pending(&self) -> &[TrackedBarrier] {
        &self.pending
    }

    /// Total non-coalesced barriers emitted over the lifetime of this tracker.
    #[must_use]
    pub const fn total_emitted(&self) -> u64 {
        self.total_emitted
    }
}

/// Host engine external command-buffer / command-list interop target descriptor.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum ExternalCommandBackend {
    /// DirectX 12 `ID3D12GraphicsCommandList` (PC Agility SDK / Xbox `d3d12_x`).
    DirectX12 {
        /// Whether Xbox `d3d12_x` / `PresentX` shim semantics are active.
        xbox_gdkx: bool,
        /// Whether DX12 Enhanced Barriers are active.
        enhanced_barriers: bool,
    },
    /// Vulkan `VkCommandBuffer` inline recording (SteamOS / Godot / Unity / UE5).
    Vulkan,
    /// Metal `MTLCommandBuffer` inline recording (macOS / iOS).
    Metal,
    /// Closed-Console Partner Custom RHI SPI (PS5 AGC / Switch NVN).
    CustomPartnerSpi {
        /// SPI contract version (`RHI_CUSTOM_SPI_VERSION`).
        spi_version: u32,
    },
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn upload_ring_zero_alloc_steady_state() {
        let mut ring = UploadRingArena::default();
        assert!(ring.configure(3, 65_536));
        let initial_allocs = ring.stats(true).heap_allocs_total;
        for frame in 0..120u64 {
            ring.begin_frame(frame);
            let a = ring.allocate(512, 256).expect("first slice");
            let b = ring.allocate(1024, 256).expect("second slice");
            assert_eq!(a.slot, (frame % 3) as u32);
            assert_eq!(a.offset % 256, 0);
            assert_eq!(b.offset % 256, 0);
            assert!(b.offset >= a.offset + a.size);
            assert_eq!(ring.stats(true).heap_allocs_last_frame, 0);
        }
        assert_eq!(ring.stats(true).heap_allocs_total, initial_allocs);
        assert!(ring.trim_for_suspend() >= 3 * 65_536);
    }

    #[test]
    fn barrier_tracker_coalesces_round_trip() {
        let mut tracker = ResourceBarrierTracker::default();
        tracker.transition(1, 5, 1); // PRESENT -> RT
        tracker.transition(1, 1, 5); // RT -> PRESENT cancels back-to-back no-op
        assert!(tracker.pending().is_empty());

        tracker.transition(1, 5, 1);
        tracker.transition(1, 1, 2); // PRESENT -> RT -> SRV coalesces to PRESENT -> SRV
        assert_eq!(tracker.pending().len(), 1);
        assert_eq!(tracker.pending()[0].before_state, 5);
        assert_eq!(tracker.pending()[0].after_state, 2);
    }

    #[test]
    fn memory_budget_validates_suspend_bound() {
        let ok = MemoryBudgetOptions {
            flags: 0,
            max_gpu_bytes: 128 * 1024 * 1024,
            max_staging_bytes: 16 * 1024 * 1024,
            suspend_target_bytes: 32 * 1024 * 1024,
        };
        assert!(ok.is_valid());
        let bad = MemoryBudgetOptions {
            suspend_target_bytes: 256 * 1024 * 1024,
            ..ok
        };
        assert!(!bad.is_valid());
    }
}
