//! Deterministic Frame Capture, GPU Profiler & Replay Suite (`PGFC` v1).
//!
//! Operates directly over ProGPU's batched `PGS1` command stream and WebGPU passes,
//! capturing hardware pass durations via WebGPU timestamp queries (`TIMESTAMP_QUERY`),
//! per-pixel overdraw heatmaps (`FrameOverdrawAccumulate.wgsl` + `OverdrawColorFilter.wgsl`),
//! GPU memory budgets, and bit-exact serializable `PGFC` v1 frame replays shared across
//! C#, Rust, and C++ and mathematically attested against Lean 4 (`ProGpuLean`).

use crate::native_scene::{NativeSceneCommandKind, NativeSceneEnvelope, NativeSceneResourceKind};
use bytemuck::{Pod, Zeroable};
use std::fmt::Write as _;

/// Magic word (`"PGFC"`, little-endian) identifying a ProGPU Frame Capture v1 archive.
pub const PGFC_MAGIC: u32 = 0x4346_4750;
/// Canonical ProGPU Frame Capture binary format version.
pub const PGFC_VERSION: u32 = 1;
/// Little-endian marker matching `PGS1` native scene streams.
pub const PGFC_ENDIAN_MARKER: u32 = 0x0102_0304;
/// Byte alignment of all variable-length sections in a `PGFC` archive.
pub const PGFC_ALIGNMENT: usize = 8;
/// Fixed header size in bytes.
pub const PGFC_HEADER_SIZE: usize = 64;
/// Fixed pass record size in bytes.
pub const PGFC_PASS_RECORD_SIZE: usize = 64;
/// Fixed memory budget snapshot record size in bytes.
pub const PGFC_MEMORY_RECORD_SIZE: usize = 80;
/// Fixed deterministic replay & formal attestation trailer size in bytes.
pub const PGFC_TRAILER_SIZE: usize = 64;
/// Maximum number of passes admitted in one `PGFC` archive.
pub const PGFC_MAX_PASSES: u32 = 4096;
/// Maximum number of passes with hardware WebGPU timestamp pairs in a single `QuerySet`
/// (WebGPU spec §11.1 caps `QUERY_SET_MAX_QUERIES` at `4096` queries = `2048` pairs).
pub const PGFC_MAX_TIMESTAMPED_PASSES: u32 = 2048;
/// Maximum hardware WebGPU timestamp query slots (`2 * PGFC_MAX_TIMESTAMPED_PASSES = 4096`).
pub const PGFC_MAX_TIMESTAMP_QUERIES: u32 = PGFC_MAX_TIMESTAMPED_PASSES * 2;
/// Maximum UTF-8 pass label table byte size.
pub const PGFC_MAX_LABEL_BYTES: u32 = 1024 * 1024;
/// Maximum embedded batched command stream byte size.
pub const PGFC_MAX_COMMAND_STREAM_BYTES: u32 = 512 * 1024 * 1024;
/// Maximum overdraw heatmap pixel count (`width * height`).
pub const PGFC_MAX_OVERDRAW_PIXELS: u32 = 64 * 1024 * 1024;
/// Sentinel indicating a root pass with no parent pass.
pub const PGFC_NO_PARENT_PASS: u32 = u32::MAX;
/// Sentinel indicating a pass without hardware timestamp query slots.
pub const PGFC_NO_TIMESTAMP_SLOT: u32 = u32::MAX;
/// Overdraw box flag bit (`1 << 1`): skips accumulating the box when set.
pub const OVERDRAW_BOX_FLAG_DISABLED: u32 = 2;

/// FNV-1a 64-bit offset basis shared across C#, Rust, C++, and Python CI gates.
pub const FNV1A_OFFSET_BASIS: u64 = 0xcbf2_9ce4_8422_2325;
/// FNV-1a 64-bit prime multiplier shared across C#, Rust, C++, and Python CI gates.
pub const FNV1A_PRIME: u64 = 0x0000_0100_0000_01b3;

/// Capture flag: hardware WebGPU timestamp durations were resolved.
pub const FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS: u32 = 1 << 0;
/// Capture flag: per-pixel overdraw heatmap grid is attached.
pub const FRAME_CAPTURE_FLAG_HAS_OVERDRAW: u32 = 1 << 1;
/// Capture flag: immutable batched command stream payload is attached.
pub const FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM: u32 = 1 << 2;
/// Capture flag: framebuffer pixel hash was captured.
pub const FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH: u32 = 1 << 3;
/// Capture flag: Lean 4 text and geometry proof digests are bound in the trailer.
pub const FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION: u32 = 1 << 4;

/// Memory budget violation flag: resident owned GPU bytes exceeded `max_gpu_bytes`.
pub const MEMORY_BUDGET_FLAG_GPU_EXCEEDED: u32 = 1 << 0;
/// Memory budget violation flag: per-frame staging upload bytes exceeded `max_staging_bytes`.
pub const MEMORY_BUDGET_FLAG_STAGING_EXCEEDED: u32 = 1 << 1;
/// Memory budget violation flag: total GPU frame pass duration exceeded budget.
pub const MEMORY_BUDGET_FLAG_PASS_TIME_EXCEEDED: u32 = 1 << 2;
/// Memory budget violation flag: overdraw depth or mean ratio exceeded budget.
pub const MEMORY_BUDGET_FLAG_OVERDRAW_EXCEEDED: u32 = 1 << 3;

/// Replay gate flag: batched command stream hash matched baseline.
pub const REPLAY_GATE_FLAG_COMMAND_STREAM_MATCHED: u32 = 1 << 0;
/// Replay gate flag: deterministic pass graph topology hash matched baseline.
pub const REPLAY_GATE_FLAG_PASS_GRAPH_MATCHED: u32 = 1 << 1;
/// Replay gate flag: overdraw heatmap grid hash matched baseline.
pub const REPLAY_GATE_FLAG_OVERDRAW_MATCHED: u32 = 1 << 2;
/// Replay gate flag: memory, timing, and overdraw budgets all passed.
pub const REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED: u32 = 1 << 3;
/// Replay gate flag: Lean 4 text-stack proof digest attested and unchanged.
pub const REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED: u32 = 1 << 4;
/// Replay gate flag: Lean 4 geometry-stack proof digest attested and unchanged.
pub const REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED: u32 = 1 << 5;
/// Replay gate flag: framebuffer pixel hash matched (or absent on baseline).
pub const REPLAY_GATE_FLAG_FRAMEBUFFER_MATCHED: u32 = 1 << 6;

/// Canonical six-tier overdraw heatmap palette matching `OverdrawColorFilter.wgsl`
/// and `FrameOverdrawAccumulate.wgsl` (`[r, g, b, a]` straight RGBA).
pub const DEFAULT_OVERDRAW_PALETTE: [[f32; 4]; 6] = [
    [0.16, 0.50, 0.96, 0.55],
    [0.12, 0.78, 0.68, 0.65],
    [0.32, 0.85, 0.28, 0.75],
    [0.96, 0.80, 0.14, 0.82],
    [0.96, 0.42, 0.12, 0.90],
    [0.92, 0.10, 0.28, 0.96],
];

/// Pass node category inside a captured ProGPU frame graph.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
#[repr(u32)]
pub enum FramePassKind {
    /// Primary or offscreen WebGPU render pass.
    Render = 1,
    /// WebGPU compute pass (path/glyph rasterization, effects, shaping).
    Compute = 2,
    /// Buffer or texture copy command.
    Copy = 3,
    /// Layer or clip coverage mask render pass.
    Mask = 4,
    /// Overdraw heatmap accumulation / colorization compute pass.
    Overdraw = 5,
    /// Surface presentation or final blit pass.
    Present = 6,
}

impl TryFrom<u32> for FramePassKind {
    type Error = FrameCaptureError;

    fn try_from(value: u32) -> Result<Self, Self::Error> {
        Ok(match value {
            1 => Self::Render,
            2 => Self::Compute,
            3 => Self::Copy,
            4 => Self::Mask,
            5 => Self::Overdraw,
            6 => Self::Present,
            _ => return Err(FrameCaptureError::InvalidPassKind(value)),
        })
    }
}

impl FramePassKind {
    /// Human-readable category name used in Chrome Trace JSON exports.
    #[must_use]
    pub const fn as_str(self) -> &'static str {
        match self {
            Self::Render => "Render",
            Self::Compute => "Compute",
            Self::Copy => "Copy",
            Self::Mask => "Mask",
            Self::Overdraw => "Overdraw",
            Self::Present => "Present",
        }
    }
}

/// Errors returned when validating, encoding, or decoding a `PGFC` v1 frame capture archive.
#[derive(Clone, Debug, PartialEq, Eq, thiserror::Error)]
pub enum FrameCaptureError {
    /// The archive buffer is shorter than required for its header or declared sections.
    #[error("PGFC archive is truncated")]
    Truncated,
    /// Magic word did not equal `PGFC_MAGIC` (`0x43464750`).
    #[error("invalid PGFC magic: 0x{0:08X}")]
    InvalidMagic(u32),
    /// Archive version is unsupported.
    #[error("unsupported PGFC version: {0}")]
    UnsupportedVersion(u32),
    /// Endianness marker did not match `0x01020304`.
    #[error("invalid PGFC endian marker: 0x{0:08X}")]
    InvalidEndian(u32),
    /// A section count or size exceeds admitted `PGFC` capacity limits.
    #[error("PGFC archive exceeds admitted bounds")]
    CapacityExceeded,
    /// Declared archive byte length disagrees with computed aligned layout or input slice.
    #[error("PGFC archive length mismatch")]
    LengthMismatch,
    /// Whole-archive FNV-1a 64-bit checksum verification failed.
    #[error("PGFC archive checksum mismatch")]
    ChecksumMismatch,
    /// A pass kind value is outside `[1, 6]`.
    #[error("invalid PGFC pass kind: {0}")]
    InvalidPassKind(u32),
    /// Pass label table UTF-8 framing or length is malformed.
    #[error("malformed PGFC pass label table")]
    InvalidLabelTable,
    /// An internal section determinism hash (command stream, pass graph, or overdraw) drifted.
    #[error("PGFC internal determinism hash mismatch")]
    HashMismatch,
    /// Budget policy failed validation (`suspend_target_bytes > max_gpu_bytes`).
    #[error("invalid memory budget policy")]
    InvalidBudgetPolicy,
    /// Header or memory budget floating-point metadata (`dpi_scale` or `timestamp_period_ns`) is non-finite or non-positive.
    #[error("invalid PGFC float metadata")]
    InvalidMetadata,
    /// Alignment padding or reserved bytes are non-zero (non-canonical wire encoding).
    #[error("PGFC alignment padding or reserved field is non-zero")]
    NonCanonicalPadding,
    /// Pass index sequence or parent pass DAG links are invalid or cyclic.
    #[error("invalid PGFC pass index or parent DAG link")]
    InvalidPassTopology,
    /// Input `PGS1` native scene command stream failed envelope validation.
    #[error("malformed PGS1 scene command stream")]
    InvalidCommandStream,
}

/// One profiled pass record stored inside a `PGFC` v1 frame graph (64-byte wire record + UTF-8 label).
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct FramePassRecord {
    /// Zero-based sequential pass index within the frame.
    pub pass_index: u32,
    /// Pass category.
    pub kind: FramePassKind,
    /// Parent pass index, or `PGFC_NO_PARENT_PASS` (`u32::MAX`) for root passes.
    pub parent_pass_index: u32,
    /// Draw calls recorded in this pass.
    pub draw_calls: u32,
    /// Compute dispatches recorded in this pass.
    pub dispatch_calls: u32,
    /// Vertices, indices, instances, or workgroups submitted in this pass.
    pub primitive_count: u32,
    /// WebGPU timestamp query begin slot (`2 * p`), or `PGFC_NO_TIMESTAMP_SLOT`.
    pub begin_timestamp_slot: u32,
    /// WebGPU timestamp query end slot (`2 * p + 1`), or `PGFC_NO_TIMESTAMP_SLOT`.
    pub end_timestamp_slot: u32,
    /// Raw hardware GPU begin timestamp tick.
    pub gpu_begin_ticks: u64,
    /// Raw hardware GPU end timestamp tick.
    pub gpu_end_ticks: u64,
    /// Resolved hardware GPU pass duration in nanoseconds.
    pub gpu_duration_ns: u64,
    /// Owner-thread CPU pass encoding duration in nanoseconds.
    pub cpu_encode_ns: u64,
    /// Human-readable UTF-8 pass label (e.g. `"ProGPU::MainRenderPass"`).
    pub label: String,
}

/// Configurable memory, GPU latency, and overdraw regression budgets (`0` disables a limit).
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FrameMemoryBudgetPolicy {
    /// Maximum resident owned GPU buffer + texture bytes.
    pub max_gpu_bytes: u64,
    /// Maximum per-frame staging upload bytes.
    pub max_staging_bytes: u64,
    /// Target resident GPU bytes after suspend trim (`<= max_gpu_bytes` when both nonzero).
    pub suspend_target_bytes: u64,
    /// Maximum total GPU frame pass duration in nanoseconds.
    pub max_frame_gpu_duration_ns: u64,
    /// Maximum allowed per-pixel overdraw depth.
    pub max_overdraw_depth: u32,
    /// Maximum allowed mean overdraw across covered pixels in milli-units (e.g. `2500` = `2.5x`).
    pub max_mean_overdraw_milli: u32,
}

impl FrameMemoryBudgetPolicy {
    /// Returns `true` when `suspend_target_bytes <= max_gpu_bytes` (whenever both are non-zero).
    #[must_use]
    pub const fn is_valid(&self) -> bool {
        !(self.suspend_target_bytes > 0
            && self.max_gpu_bytes > 0
            && self.suspend_target_bytes > self.max_gpu_bytes)
    }
}

/// Fixed 80-byte memory budget & utilization snapshot stored in a `PGFC` v1 archive.
#[derive(Clone, Copy, Debug, PartialEq)]
pub struct FrameMemoryBudgetRecord {
    /// Configured maximum resident GPU bytes (`0` = unbounded).
    pub max_gpu_bytes: u64,
    /// Configured maximum staging upload bytes (`0` = unbounded).
    pub max_staging_bytes: u64,
    /// Configured suspend target bytes.
    pub suspend_target_bytes: u64,
    /// Live owned GPU buffer bytes at frame end.
    pub owned_buffer_bytes: u64,
    /// Live owned GPU texture logical bytes at frame end.
    pub owned_texture_bytes: u64,
    /// Total staging bytes uploaded during this frame.
    pub staging_upload_bytes: u64,
    /// High-water owned GPU bytes observed across the session.
    pub peak_gpu_bytes: u64,
    /// Count of live owned GPU buffers.
    pub owned_buffer_count: u32,
    /// Count of live owned GPU textures.
    pub owned_texture_count: u32,
    /// Bitmask of `MEMORY_BUDGET_FLAG_*` violations.
    pub budget_flags: u32,
    /// GPU budget utilization in basis points (`10000` = `100.00%`).
    pub utilization_bps: u32,
    /// WebGPU queue timestamp period in nanoseconds per tick.
    pub timestamp_period_ns: f32,
}

impl FrameMemoryBudgetRecord {
    /// Total resident owned GPU bytes (`owned_buffer_bytes + owned_texture_bytes`, saturating).
    #[must_use]
    pub const fn total_owned_gpu_bytes(&self) -> u64 {
        self.owned_buffer_bytes
            .saturating_add(self.owned_texture_bytes)
    }

    /// Returns `true` when zero budget violation flags are set.
    #[must_use]
    pub const fn is_within_budget(&self) -> bool {
        self.budget_flags == 0
    }
}

/// 32-byte GPU draw bounding box matching `FrameOverdrawAccumulate.wgsl::FrameOverdrawBox`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
pub struct FrameOverdrawBox {
    /// Inclusive left physical pixel coordinate.
    pub min_x: u32,
    /// Inclusive top physical pixel coordinate.
    pub min_y: u32,
    /// Exclusive right physical pixel coordinate.
    pub max_x: u32,
    /// Exclusive bottom physical pixel coordinate.
    pub max_y: u32,
    /// Overlap weight (`1` for a standard draw; `0` skipped).
    pub weight: u32,
    /// Owning frame-graph pass index.
    pub pass_index: u32,
    /// Active/diagnostic flags (`0` or `1` = active; bit 1 (`OVERDRAW_BOX_FLAG_DISABLED = 2`) skips the box).
    pub flags: u32,
    /// Reserved alignment padding (`0`).
    pub reserved: u32,
}
const _: () = assert!(size_of::<FrameOverdrawBox>() == 32);

/// 112-byte uniform block matching `FrameOverdrawAccumulate.wgsl::FrameOverdrawParams`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Pod, Zeroable)]
pub struct FrameOverdrawParams {
    /// Target width in physical pixels.
    pub target_width: u32,
    /// Target height in physical pixels.
    pub target_height: u32,
    /// Number of active boxes in the storage buffer.
    pub box_count: u32,
    /// `0` = raw normalized overdraw alpha count; `1` = premultiplied 6-tier heatmap.
    pub colorize_mode: u32,
    /// Six-tier heatmap palette colors (`color0..color5`).
    pub colors: [[f32; 4]; 6],
}
const _: () = assert!(size_of::<FrameOverdrawParams>() == 112);

/// 48-byte atomic summary matching `FrameOverdrawAccumulate.wgsl::FrameOverdrawSummary`.
#[repr(C)]
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Pod, Zeroable)]
pub struct FrameOverdrawSummaryRaw {
    /// Number of pixels with overlap depth `>= 1`.
    pub covered_pixels: u32,
    /// Low 32 bits of the sum of saturated overlap depths across covered pixels.
    pub total_overdraw: u32,
    /// Peak per-pixel overdraw depth (`0..=255`).
    pub max_overdraw: u32,
    /// High 32 bits carry accumulator for `total_overdraw` (exact 64-bit GPU sum).
    pub total_overdraw_hi: u32,
    /// Histogram pixel counts for depths `[0, 1, 2, 3, 4, 5, 6+]`.
    pub buckets: [u32; 7],
    /// Trailing alignment padding to 48 bytes.
    pub tail_pad: u32,
}
const _: () = assert!(size_of::<FrameOverdrawSummaryRaw>() == 48);

impl FrameOverdrawSummaryRaw {
    /// Reconstructs the exact 64-bit sum of saturated overdraw counts from `(total_overdraw_hi, total_overdraw)`.
    #[must_use]
    pub const fn total_overdraw_u64(self) -> u64 {
        ((self.total_overdraw_hi as u64) << 32) | (self.total_overdraw as u64)
    }

    /// Converts the raw GPU atomic summary into [`OverdrawHeatmapStats`] for `(width, height)`.
    #[must_use]
    pub fn into_stats(self, width: u32, height: u32) -> OverdrawHeatmapStats {
        let total = self.total_overdraw_u64();
        let mean_overdraw_milli = if self.covered_pixels == 0 {
            0
        } else {
            ((total.saturating_mul(1000)) / u64::from(self.covered_pixels)).min(u64::from(u32::MAX))
                as u32
        };
        OverdrawHeatmapStats {
            width,
            height,
            covered_pixels: self.covered_pixels,
            total_overdraw: total,
            max_overdraw: self.max_overdraw,
            mean_overdraw_milli,
            buckets: self.buckets,
        }
    }
}

/// Summarized overdraw heatmap metrics for diagnostics and CI gating.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct OverdrawHeatmapStats {
    /// Grid width in pixels.
    pub width: u32,
    /// Grid height in pixels.
    pub height: u32,
    /// Number of pixels covered at least once (`depth >= 1`).
    pub covered_pixels: u32,
    /// Sum of saturated overlap counts across all covered pixels.
    pub total_overdraw: u64,
    /// Maximum overlap depth observed at any pixel (`0..=255`).
    pub max_overdraw: u32,
    /// Mean overdraw across covered pixels in milli-units (`(total * 1000) / covered`).
    pub mean_overdraw_milli: u32,
    /// Pixel counts per overdraw depth bucket `[0, 1, 2, 3, 4, 5, 6+]`.
    pub buckets: [u32; 7],
}

/// Fixed 64-byte determinism fingerprint and Lean 4 formal-proof attestation trailer.
#[derive(Clone, Copy, Debug, Default, PartialEq, Eq)]
pub struct FrameDeterminismTrailer {
    /// FNV-1a 64-bit hash of the immutable batched command stream.
    pub command_stream_hash: u64,
    /// FNV-1a 64-bit hash of deterministic pass-graph topology (excluding timing jitter).
    pub pass_graph_hash: u64,
    /// FNV-1a 64-bit hash of `(overdraw_width, overdraw_height, overdraw_grid)`.
    pub overdraw_hash: u64,
    /// FNV-1a 64-bit hash of rendered framebuffer pixels (`0` if not read back).
    pub framebuffer_hash: u64,
    /// Digest of verified Lean 4 text-stack theorems active for this capture.
    pub text_proof_digest: u64,
    /// Digest of verified Lean 4 geometry-stack theorems active for this capture.
    pub geometry_proof_digest: u64,
    /// Bitmask of `REPLAY_GATE_FLAG_*` bits.
    pub gate_flags: u32,
    /// Whole-archive FNV-1a 64-bit integrity checksum over all preceding bytes.
    pub archive_checksum: u64,
}

/// Complete cross-platform serializable frame capture (`PGFC` v1).
#[derive(Clone, Debug, PartialEq)]
pub struct FrameGraphCapture {
    /// Monotonic frame index.
    pub frame_index: u64,
    /// Physical viewport width in pixels.
    pub viewport_width: u32,
    /// Physical viewport height in pixels.
    pub viewport_height: u32,
    /// Logical-to-physical DPI scale factor.
    pub dpi_scale: f32,
    /// Target pixel format enum code.
    pub target_format: u32,
    /// Bitmask of `FRAME_CAPTURE_FLAG_*`.
    pub flags: u32,
    /// Ordered frame-graph pass records.
    pub passes: Vec<FramePassRecord>,
    /// Memory budget snapshot and violation flags.
    pub memory_budget: FrameMemoryBudgetRecord,
    /// Immutable batched command stream bytes (`PGS1` or `PGPU`).
    pub command_stream: Vec<u8>,
    /// Overdraw grid width in pixels.
    pub overdraw_width: u32,
    /// Overdraw grid height in pixels.
    pub overdraw_height: u32,
    /// Row-major `u8` saturated overlap depth grid (`overdraw_width * overdraw_height` bytes).
    pub overdraw_grid: Vec<u8>,
    /// Determinism hashes, Lean 4 proof digests, and whole-archive checksum.
    pub trailer: FrameDeterminismTrailer,
}

impl FrameGraphCapture {
    /// Saturating sum of hardware GPU durations across all passes in nanoseconds.
    #[must_use]
    pub fn total_gpu_duration_ns(&self) -> u64 {
        self.passes
            .iter()
            .fold(0u64, |acc, p| acc.saturating_add(p.gpu_duration_ns))
    }

    /// Saturating sum of CPU encode durations across all passes in nanoseconds.
    #[must_use]
    pub fn total_cpu_encode_ns(&self) -> u64 {
        self.passes
            .iter()
            .fold(0u64, |acc, p| acc.saturating_add(p.cpu_encode_ns))
    }

    /// Computes overdraw heatmap statistics from the attached overdraw grid.
    #[must_use]
    pub fn overdraw_stats(&self) -> OverdrawHeatmapStats {
        summarize_overdraw_grid(
            self.overdraw_width,
            self.overdraw_height,
            &self.overdraw_grid,
        )
    }
}

/// Deterministic replay verification verdict produced for visual regression CI gating.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct FrameReplayVerificationReport {
    /// `true` iff every required determinism, budget, and formal-attestation check passed.
    pub passed: bool,
    /// Bitmask of `REPLAY_GATE_FLAG_*` checks that passed.
    pub gate_flags: u32,
    /// Bitmask of `MEMORY_BUDGET_FLAG_*` checks that failed.
    pub budget_violations: u32,
    /// Whether the batched command stream hash matched identically.
    pub command_stream_matched: bool,
    /// Whether the deterministic pass-graph topology hash matched identically.
    pub pass_graph_matched: bool,
    /// Whether the overdraw heatmap grid hash matched identically.
    pub overdraw_matched: bool,
    /// Whether framebuffer hashes matched (or were absent in topology-only mode).
    pub framebuffer_matched: bool,
    /// Whether the Lean 4 text-stack proof digest was non-zero and matched baseline.
    pub text_proof_attested: bool,
    /// Whether the Lean 4 geometry-stack proof digest was non-zero and matched baseline.
    pub geometry_proof_attested: bool,
    /// Baseline total GPU duration in nanoseconds.
    pub baseline_gpu_duration_ns: u64,
    /// Replay total GPU duration in nanoseconds.
    pub replay_gpu_duration_ns: u64,
    /// Replay owned GPU bytes.
    pub replay_owned_gpu_bytes: u64,
    /// Replay peak per-pixel overdraw depth.
    pub replay_max_overdraw: u32,
    /// Replay mean overdraw in milli-units.
    pub replay_mean_overdraw_milli: u32,
    /// Comma-separated list of failure codes, or empty when `passed == true`.
    pub failure_summary: String,
}

/// Rounds `value` up to the next 8-byte boundary, returning `None` on overflow.
#[must_use]
pub const fn align_up_8(value: u64) -> Option<u64> {
    match value.checked_add(7) {
        Some(v) => Some(v & !7),
        None => None,
    }
}

/// Computes the deterministic FNV-1a 64-bit hash over `data` starting from `seed`.
#[must_use]
pub fn compute_fnv1a64(data: &[u8], seed: u64) -> u64 {
    let mut hash = seed;
    for &b in data {
        hash ^= u64::from(b);
        hash = hash.wrapping_mul(FNV1A_PRIME);
    }
    hash
}

/// Computes the deterministic topology hash of the pass graph (deliberately excluding
/// wall-clock and GPU timestamp durations so deterministic replays match bit-for-bit).
#[must_use]
pub fn compute_pass_graph_hash(passes: &[FramePassRecord]) -> u64 {
    let mut hash = FNV1A_OFFSET_BASIS;
    hash = compute_fnv1a64(&(passes.len() as u32).to_le_bytes(), hash);
    for p in passes {
        hash = compute_fnv1a64(&p.pass_index.to_le_bytes(), hash);
        hash = compute_fnv1a64(&(p.kind as u32).to_le_bytes(), hash);
        hash = compute_fnv1a64(&p.parent_pass_index.to_le_bytes(), hash);
        hash = compute_fnv1a64(&p.draw_calls.to_le_bytes(), hash);
        hash = compute_fnv1a64(&p.dispatch_calls.to_le_bytes(), hash);
        hash = compute_fnv1a64(&p.primitive_count.to_le_bytes(), hash);
        let label_bytes = p.label.as_bytes();
        hash = compute_fnv1a64(&(label_bytes.len() as u32).to_le_bytes(), hash);
        hash = compute_fnv1a64(label_bytes, hash);
    }
    hash
}

/// Computes the deterministic FNV-1a 64-bit hash over `(width, height, grid)`.
#[must_use]
pub fn compute_overdraw_hash(width: u32, height: u32, grid: &[u8]) -> u64 {
    let mut hash = FNV1A_OFFSET_BASIS;
    hash = compute_fnv1a64(&width.to_le_bytes(), hash);
    hash = compute_fnv1a64(&height.to_le_bytes(), hash);
    compute_fnv1a64(grid, hash)
}

/// Allocates a disjoint WebGPU timestamp query slot pair `(2 * pass_index, 2 * pass_index + 1)`
/// strictly below `2 * max_passes <= 4096` (WebGPU `QUERY_SET_MAX_QUERIES`).
#[must_use]
pub const fn try_allocate_timestamp_pair(pass_index: u32, max_passes: u32) -> Option<(u32, u32)> {
    if pass_index >= max_passes || max_passes > PGFC_MAX_TIMESTAMPED_PASSES {
        return None;
    }
    let begin = pass_index * 2;
    Some((begin, begin + 1))
}

/// Converts a pair of WebGPU hardware timestamp ticks into nanoseconds using monotone
/// saturating floor arithmetic matching C#, C++, and the Lean 4 formal model.
#[must_use]
pub fn compute_timestamp_duration_ns(
    begin_ticks: u64,
    end_ticks: u64,
    timestamp_period_ns: f32,
) -> u64 {
    if end_ticks <= begin_ticks || !timestamp_period_ns.is_finite() || timestamp_period_ns <= 0.0 {
        return 0;
    }
    let delta = end_ticks - begin_ticks;
    if timestamp_period_ns == 1.0 {
        return delta;
    }
    let scaled = (delta as f64) * f64::from(timestamp_period_ns);
    if !scaled.is_finite() || scaled <= 0.0 {
        return 0;
    }
    // 2^64 is exact in IEEE-754 f64; clamp strictly below 2^64 before u64 cast.
    const TWO_POW_64: f64 = 18_446_744_073_709_551_616.0;
    if scaled >= TWO_POW_64 {
        u64::MAX
    } else {
        scaled.floor() as u64
    }
}

/// Computes exact logical texture byte storage across mip levels matching ProGPU's C++/Lean model.
#[must_use]
pub fn compute_logical_texture_bytes(
    mut width: u32,
    mut height: u32,
    mut depth_or_layers: u32,
    mip_levels: u32,
    sample_count: u32,
    texel_bytes: u32,
    is_volume_3d: bool,
) -> Option<u64> {
    if width == 0
        || height == 0
        || depth_or_layers == 0
        || mip_levels == 0
        || mip_levels > 32
        || sample_count == 0
        || texel_bytes == 0
    {
        return None;
    }
    let mut total = 0u64;
    for _ in 0..mip_levels {
        let level_bytes = u64::from(width)
            .checked_mul(u64::from(height))?
            .checked_mul(u64::from(depth_or_layers))?
            .checked_mul(u64::from(sample_count))?
            .checked_mul(u64::from(texel_bytes))?;
        total = total.checked_add(level_bytes)?;
        width = (width / 2).max(1);
        height = (height / 2).max(1);
        if is_volume_3d {
            depth_or_layers = (depth_or_layers / 2).max(1);
        }
    }
    Some(total)
}

/// Evaluates memory, GPU duration, and overdraw budgets into a deterministic record.
#[allow(clippy::too_many_arguments)]
pub fn evaluate_memory_budget(
    policy: FrameMemoryBudgetPolicy,
    owned_buffer_bytes: u64,
    owned_texture_bytes: u64,
    staging_upload_bytes: u64,
    peak_gpu_bytes: u64,
    owned_buffer_count: u32,
    owned_texture_count: u32,
    total_gpu_duration_ns: u64,
    overdraw_stats: OverdrawHeatmapStats,
    timestamp_period_ns: f32,
) -> Result<FrameMemoryBudgetRecord, FrameCaptureError> {
    if !policy.is_valid() {
        return Err(FrameCaptureError::InvalidBudgetPolicy);
    }
    let total_owned = owned_buffer_bytes.saturating_add(owned_texture_bytes);
    let effective_peak = peak_gpu_bytes.max(total_owned);
    let mut budget_flags = 0u32;
    if policy.max_gpu_bytes > 0 && total_owned > policy.max_gpu_bytes {
        budget_flags |= MEMORY_BUDGET_FLAG_GPU_EXCEEDED;
    }
    if policy.max_staging_bytes > 0 && staging_upload_bytes > policy.max_staging_bytes {
        budget_flags |= MEMORY_BUDGET_FLAG_STAGING_EXCEEDED;
    }
    if policy.max_frame_gpu_duration_ns > 0
        && total_gpu_duration_ns > policy.max_frame_gpu_duration_ns
    {
        budget_flags |= MEMORY_BUDGET_FLAG_PASS_TIME_EXCEEDED;
    }
    if (policy.max_overdraw_depth > 0 && overdraw_stats.max_overdraw > policy.max_overdraw_depth)
        || (policy.max_mean_overdraw_milli > 0
            && overdraw_stats.mean_overdraw_milli > policy.max_mean_overdraw_milli)
    {
        budget_flags |= MEMORY_BUDGET_FLAG_OVERDRAW_EXCEEDED;
    }
    let utilization_bps = if policy.max_gpu_bytes > 0 {
        let scaled = (u128::from(total_owned) * 10_000u128) / u128::from(policy.max_gpu_bytes);
        scaled.min(u128::from(u32::MAX)) as u32
    } else {
        0
    };
    let clean_period = if timestamp_period_ns.is_finite() && timestamp_period_ns > 0.0 {
        timestamp_period_ns
    } else {
        1.0
    };
    Ok(FrameMemoryBudgetRecord {
        max_gpu_bytes: policy.max_gpu_bytes,
        max_staging_bytes: policy.max_staging_bytes,
        suspend_target_bytes: policy.suspend_target_bytes,
        owned_buffer_bytes,
        owned_texture_bytes,
        staging_upload_bytes,
        peak_gpu_bytes: effective_peak,
        owned_buffer_count,
        owned_texture_count,
        budget_flags,
        utilization_bps,
        timestamp_period_ns: clean_period,
    })
}

/// Maps an 8-bit overdraw depth into the six-tier palette index `0..=5` (`None` for `0`),
/// matching `OverdrawColorFilter.wgsl` and `ProGpuLean.Src.ProGPUCompute.ShadersPart02.overdrawBucket`.
#[must_use]
pub const fn classify_overdraw_bucket(count: u8) -> Option<usize> {
    if count == 0 {
        None
    } else {
        let shifted = (count - 1) as usize;
        Some(if shifted > 5 { 5 } else { shifted })
    }
}

/// Deterministic CPU reference matching `FrameOverdrawAccumulate.wgsl` pixel-for-pixel.
pub fn rasterize_overdraw_grid(
    width: u32,
    height: u32,
    boxes: &[FrameOverdrawBox],
) -> Result<Vec<u8>, FrameCaptureError> {
    if width == 0 || height == 0 {
        return Ok(Vec::new());
    }
    let pixel_count = u64::from(width)
        .checked_mul(u64::from(height))
        .ok_or(FrameCaptureError::CapacityExceeded)?;
    if pixel_count > u64::from(PGFC_MAX_OVERDRAW_PIXELS) {
        return Err(FrameCaptureError::CapacityExceeded);
    }
    let mut grid = vec![0u8; pixel_count as usize];
    for item in boxes {
        if (item.flags & OVERDRAW_BOX_FLAG_DISABLED) != 0
            || item.weight == 0
            || item.min_x >= item.max_x
            || item.min_y >= item.max_y
        {
            continue;
        }
        let x0 = item.min_x.min(width);
        let x1 = item.max_x.min(width);
        let y0 = item.min_y.min(height);
        let y1 = item.max_y.min(height);
        if x0 >= x1 || y0 >= y1 {
            continue;
        }
        let w = item.weight.min(255) as u8;
        for y in y0..y1 {
            let row = (y as usize) * (width as usize);
            for x in x0..x1 {
                let idx = row + (x as usize);
                grid[idx] = grid[idx].saturating_add(w);
            }
        }
    }
    Ok(grid)
}

/// Summarizes an accumulated row-major overdraw grid into histogram buckets and mean depth.
#[must_use]
pub fn summarize_overdraw_grid(width: u32, height: u32, grid: &[u8]) -> OverdrawHeatmapStats {
    if width == 0 || height == 0 || grid.is_empty() {
        return OverdrawHeatmapStats {
            width,
            height,
            ..Default::default()
        };
    }
    let expected = (u64::from(width) * u64::from(height)).min(grid.len() as u64) as usize;
    let mut covered = 0u32;
    let mut total = 0u64;
    let mut max_depth = 0u32;
    let mut buckets = [0u32; 7];
    for &c in &grid[..expected] {
        let b = (c as usize).min(6);
        buckets[b] = buckets[b].saturating_add(1);
        if c > 0 {
            covered = covered.saturating_add(1);
            total = total.saturating_add(u64::from(c));
            max_depth = max_depth.max(u32::from(c));
        }
    }
    let mean_overdraw_milli = if covered == 0 {
        0
    } else {
        (total.saturating_mul(1000) / u64::from(covered)).min(u64::from(u32::MAX)) as u32
    };
    OverdrawHeatmapStats {
        width,
        height,
        covered_pixels: covered,
        total_overdraw: total,
        max_overdraw: max_depth,
        mean_overdraw_milli,
        buckets,
    }
}

fn sanitize_unit_channel(v: f32) -> f32 {
    if v.is_finite() {
        v.clamp(0.0, 1.0)
    } else {
        0.0
    }
}

fn quantize_unit_channel(v: f32) -> u8 {
    (f64::from(sanitize_unit_channel(v)) * 255.0 + 0.5).floor() as u8
}

/// Colorizes an overdraw grid into premultiplied RGBA8 pixels matching `OverdrawColorFilter.wgsl`.
/// Returns an empty `Vec` if `width == 0`, `height == 0`, or `width * height` exceeds
/// `PGFC_MAX_OVERDRAW_PIXELS` / addressable byte capacity.
#[must_use]
pub fn colorize_overdraw_grid_rgba8(
    width: u32,
    height: u32,
    grid: &[u8],
    palette: Option<&[[f32; 4]; 6]>,
) -> Vec<u8> {
    if width == 0 || height == 0 {
        return Vec::new();
    }
    let Some(total_pixels_u64) = u64::from(width).checked_mul(u64::from(height)) else {
        return Vec::new();
    };
    if total_pixels_u64 > u64::from(PGFC_MAX_OVERDRAW_PIXELS) {
        return Vec::new();
    }
    let Ok(total_pixels) = usize::try_from(total_pixels_u64) else {
        return Vec::new();
    };
    let Some(byte_len) = total_pixels.checked_mul(4) else {
        return Vec::new();
    };
    let colors = palette.unwrap_or(&DEFAULT_OVERDRAW_PALETTE);
    let mut rgba = vec![0u8; byte_len];
    for (i, &count) in grid.iter().take(total_pixels).enumerate() {
        let Some(bucket) = classify_overdraw_bucket(count) else {
            continue;
        };
        let c = colors[bucket];
        let a = sanitize_unit_channel(c[3]);
        let r = sanitize_unit_channel(c[0]);
        let g = sanitize_unit_channel(c[1]);
        let b = sanitize_unit_channel(c[2]);
        rgba[i * 4] = quantize_unit_channel(r * a);
        rgba[i * 4 + 1] = quantize_unit_channel(g * a);
        rgba[i * 4 + 2] = quantize_unit_channel(b * a);
        rgba[i * 4 + 3] = quantize_unit_channel(a);
    }
    rgba
}

/// Computes canonical section hashes directly on an in-memory [`FrameGraphCapture`]
/// without encoding and decoding a full binary copy.
pub fn finalize_capture_trailer(capture: &mut FrameGraphCapture) {
    capture.trailer.command_stream_hash =
        compute_fnv1a64(&capture.command_stream, FNV1A_OFFSET_BASIS);
    capture.trailer.pass_graph_hash = compute_pass_graph_hash(&capture.passes);
    capture.trailer.overdraw_hash = compute_overdraw_hash(
        capture.overdraw_width,
        capture.overdraw_height,
        &capture.overdraw_grid,
    );
}

/// Serializes a [`FrameGraphCapture`] into the canonical 8-byte aligned little-endian
/// `PGFC` v1 binary archive (byte-for-byte identical to C# and C++).
pub fn encode_pgfc(capture: &FrameGraphCapture) -> Result<Vec<u8>, FrameCaptureError> {
    if !capture.dpi_scale.is_finite()
        || capture.dpi_scale <= 0.0
        || !capture.memory_budget.timestamp_period_ns.is_finite()
        || capture.memory_budget.timestamp_period_ns <= 0.0
    {
        return Err(FrameCaptureError::InvalidMetadata);
    }
    if capture.passes.len() > PGFC_MAX_PASSES as usize
        || capture.command_stream.len() > PGFC_MAX_COMMAND_STREAM_BYTES as usize
    {
        return Err(FrameCaptureError::CapacityExceeded);
    }
    if (capture.overdraw_width == 0) != (capture.overdraw_height == 0) {
        return Err(FrameCaptureError::LengthMismatch);
    }
    let expected_od = u64::from(capture.overdraw_width)
        .checked_mul(u64::from(capture.overdraw_height))
        .ok_or(FrameCaptureError::CapacityExceeded)?;
    if expected_od > u64::from(PGFC_MAX_OVERDRAW_PIXELS)
        || capture.overdraw_grid.len() as u64 != expected_od
    {
        return Err(FrameCaptureError::LengthMismatch);
    }

    let mut label_table = Vec::new();
    for (i, p) in capture.passes.iter().enumerate() {
        if p.pass_index != i as u32
            || (p.parent_pass_index != PGFC_NO_PARENT_PASS && p.parent_pass_index >= p.pass_index)
        {
            return Err(FrameCaptureError::InvalidPassTopology);
        }
        let bytes = p.label.as_bytes();
        if bytes.len() > u16::MAX as usize {
            return Err(FrameCaptureError::InvalidLabelTable);
        }
        label_table.extend_from_slice(&(bytes.len() as u16).to_le_bytes());
        label_table.extend_from_slice(bytes);
    }
    if label_table.len() > PGFC_MAX_LABEL_BYTES as usize {
        return Err(FrameCaptureError::CapacityExceeded);
    }

    let passes_bytes = (capture.passes.len() as u64)
        .checked_mul(PGFC_PASS_RECORD_SIZE as u64)
        .ok_or(FrameCaptureError::CapacityExceeded)?;
    let labels_aligned =
        align_up_8(label_table.len() as u64).ok_or(FrameCaptureError::CapacityExceeded)?;
    let stream_aligned = align_up_8(capture.command_stream.len() as u64)
        .ok_or(FrameCaptureError::CapacityExceeded)?;
    let overdraw_aligned = align_up_8(capture.overdraw_grid.len() as u64)
        .ok_or(FrameCaptureError::CapacityExceeded)?;

    let total_bytes = (PGFC_HEADER_SIZE as u64)
        .checked_add(passes_bytes)
        .and_then(|v| v.checked_add(PGFC_MEMORY_RECORD_SIZE as u64))
        .and_then(|v| v.checked_add(labels_aligned))
        .and_then(|v| v.checked_add(stream_aligned))
        .and_then(|v| v.checked_add(overdraw_aligned))
        .and_then(|v| v.checked_add(PGFC_TRAILER_SIZE as u64))
        .ok_or(FrameCaptureError::CapacityExceeded)?;
    let total_u32 = u32::try_from(total_bytes).map_err(|_| FrameCaptureError::CapacityExceeded)?;

    let mut out = Vec::with_capacity(total_bytes as usize);

    // 1. Header (64 bytes)
    out.extend_from_slice(&PGFC_MAGIC.to_le_bytes());
    out.extend_from_slice(&PGFC_VERSION.to_le_bytes());
    out.extend_from_slice(&PGFC_ENDIAN_MARKER.to_le_bytes());
    out.extend_from_slice(&capture.flags.to_le_bytes());
    out.extend_from_slice(&capture.frame_index.to_le_bytes());
    out.extend_from_slice(&capture.viewport_width.to_le_bytes());
    out.extend_from_slice(&capture.viewport_height.to_le_bytes());
    out.extend_from_slice(&capture.dpi_scale.to_bits().to_le_bytes());
    out.extend_from_slice(&capture.target_format.to_le_bytes());
    out.extend_from_slice(&(capture.passes.len() as u32).to_le_bytes());
    out.extend_from_slice(&(label_table.len() as u32).to_le_bytes());
    out.extend_from_slice(&(capture.command_stream.len() as u32).to_le_bytes());
    out.extend_from_slice(&capture.overdraw_width.to_le_bytes());
    out.extend_from_slice(&capture.overdraw_height.to_le_bytes());
    out.extend_from_slice(&total_u32.to_le_bytes());

    // 2. Pass records (64 bytes each)
    for p in &capture.passes {
        out.extend_from_slice(&p.pass_index.to_le_bytes());
        out.extend_from_slice(&(p.kind as u32).to_le_bytes());
        out.extend_from_slice(&p.parent_pass_index.to_le_bytes());
        out.extend_from_slice(&p.draw_calls.to_le_bytes());
        out.extend_from_slice(&p.dispatch_calls.to_le_bytes());
        out.extend_from_slice(&p.primitive_count.to_le_bytes());
        out.extend_from_slice(&p.begin_timestamp_slot.to_le_bytes());
        out.extend_from_slice(&p.end_timestamp_slot.to_le_bytes());
        out.extend_from_slice(&p.gpu_begin_ticks.to_le_bytes());
        out.extend_from_slice(&p.gpu_end_ticks.to_le_bytes());
        out.extend_from_slice(&p.gpu_duration_ns.to_le_bytes());
        out.extend_from_slice(&p.cpu_encode_ns.to_le_bytes());
    }

    // 3. Memory budget record (80 bytes)
    let m = capture.memory_budget;
    out.extend_from_slice(&m.max_gpu_bytes.to_le_bytes());
    out.extend_from_slice(&m.max_staging_bytes.to_le_bytes());
    out.extend_from_slice(&m.suspend_target_bytes.to_le_bytes());
    out.extend_from_slice(&m.owned_buffer_bytes.to_le_bytes());
    out.extend_from_slice(&m.owned_texture_bytes.to_le_bytes());
    out.extend_from_slice(&m.staging_upload_bytes.to_le_bytes());
    out.extend_from_slice(&m.peak_gpu_bytes.to_le_bytes());
    out.extend_from_slice(&m.owned_buffer_count.to_le_bytes());
    out.extend_from_slice(&m.owned_texture_count.to_le_bytes());
    out.extend_from_slice(&m.budget_flags.to_le_bytes());
    out.extend_from_slice(&m.utilization_bps.to_le_bytes());
    out.extend_from_slice(&m.timestamp_period_ns.to_bits().to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes());

    // 4. Pass labels (8-byte aligned)
    out.extend_from_slice(&label_table);
    out.resize(out.len() + (labels_aligned as usize - label_table.len()), 0);

    // 5. Batched command stream (8-byte aligned)
    out.extend_from_slice(&capture.command_stream);
    out.resize(
        out.len() + (stream_aligned as usize - capture.command_stream.len()),
        0,
    );

    // 6. Overdraw grid (8-byte aligned)
    out.extend_from_slice(&capture.overdraw_grid);
    out.resize(
        out.len() + (overdraw_aligned as usize - capture.overdraw_grid.len()),
        0,
    );

    // 7. Determinism & Formal Attestation Trailer (64 bytes)
    let stream_hash = compute_fnv1a64(&capture.command_stream, FNV1A_OFFSET_BASIS);
    let pass_hash = compute_pass_graph_hash(&capture.passes);
    let od_hash = compute_overdraw_hash(
        capture.overdraw_width,
        capture.overdraw_height,
        &capture.overdraw_grid,
    );
    out.extend_from_slice(&stream_hash.to_le_bytes());
    out.extend_from_slice(&pass_hash.to_le_bytes());
    out.extend_from_slice(&od_hash.to_le_bytes());
    out.extend_from_slice(&capture.trailer.framebuffer_hash.to_le_bytes());
    out.extend_from_slice(&capture.trailer.text_proof_digest.to_le_bytes());
    out.extend_from_slice(&capture.trailer.geometry_proof_digest.to_le_bytes());
    out.extend_from_slice(&capture.trailer.gate_flags.to_le_bytes());
    out.extend_from_slice(&0u32.to_le_bytes());

    let checksum = compute_fnv1a64(&out, FNV1A_OFFSET_BASIS);
    out.extend_from_slice(&checksum.to_le_bytes());
    debug_assert_eq!(out.len(), total_bytes as usize);
    Ok(out)
}

/// Decodes and strictly validates a canonical `PGFC` v1 binary archive.
pub fn decode_pgfc(data: &[u8]) -> Result<FrameGraphCapture, FrameCaptureError> {
    if data.len() < PGFC_HEADER_SIZE + PGFC_MEMORY_RECORD_SIZE + PGFC_TRAILER_SIZE {
        return Err(FrameCaptureError::Truncated);
    }

    let r32 = |off: usize| -> u32 { u32::from_le_bytes(data[off..off + 4].try_into().unwrap()) };
    let r64 = |off: usize| -> u64 { u64::from_le_bytes(data[off..off + 8].try_into().unwrap()) };

    let magic = r32(0);
    if magic != PGFC_MAGIC {
        return Err(FrameCaptureError::InvalidMagic(magic));
    }
    let version = r32(4);
    if version != PGFC_VERSION {
        return Err(FrameCaptureError::UnsupportedVersion(version));
    }
    let endian = r32(8);
    if endian != PGFC_ENDIAN_MARKER {
        return Err(FrameCaptureError::InvalidEndian(endian));
    }

    let flags = r32(12);
    let frame_index = r64(16);
    let viewport_width = r32(24);
    let viewport_height = r32(28);
    let dpi_scale = f32::from_bits(r32(32));
    if !dpi_scale.is_finite() || dpi_scale <= 0.0 {
        return Err(FrameCaptureError::InvalidMetadata);
    }
    let target_format = r32(36);
    let pass_count = r32(40);
    let label_table_bytes = r32(44);
    let command_stream_bytes = r32(48);
    let overdraw_width = r32(52);
    let overdraw_height = r32(56);
    let declared_total = r32(60);

    if pass_count > PGFC_MAX_PASSES
        || label_table_bytes > PGFC_MAX_LABEL_BYTES
        || command_stream_bytes > PGFC_MAX_COMMAND_STREAM_BYTES
    {
        return Err(FrameCaptureError::CapacityExceeded);
    }
    if (overdraw_width == 0) != (overdraw_height == 0) {
        return Err(FrameCaptureError::LengthMismatch);
    }
    let overdraw_bytes = u64::from(overdraw_width)
        .checked_mul(u64::from(overdraw_height))
        .ok_or(FrameCaptureError::CapacityExceeded)?;
    if overdraw_bytes > u64::from(PGFC_MAX_OVERDRAW_PIXELS) {
        return Err(FrameCaptureError::CapacityExceeded);
    }

    let passes_bytes = u64::from(pass_count) * (PGFC_PASS_RECORD_SIZE as u64);
    let labels_aligned =
        align_up_8(u64::from(label_table_bytes)).ok_or(FrameCaptureError::CapacityExceeded)?;
    let stream_aligned =
        align_up_8(u64::from(command_stream_bytes)).ok_or(FrameCaptureError::CapacityExceeded)?;
    let overdraw_aligned = align_up_8(overdraw_bytes).ok_or(FrameCaptureError::CapacityExceeded)?;

    let expected_total = (PGFC_HEADER_SIZE as u64)
        .checked_add(passes_bytes)
        .and_then(|v| v.checked_add(PGFC_MEMORY_RECORD_SIZE as u64))
        .and_then(|v| v.checked_add(labels_aligned))
        .and_then(|v| v.checked_add(stream_aligned))
        .and_then(|v| v.checked_add(overdraw_aligned))
        .and_then(|v| v.checked_add(PGFC_TRAILER_SIZE as u64))
        .ok_or(FrameCaptureError::CapacityExceeded)?;
    if u64::from(declared_total) != expected_total || data.len() as u64 != expected_total {
        return Err(FrameCaptureError::LengthMismatch);
    }

    let stored_checksum = r64(data.len() - 8);
    let computed_checksum = compute_fnv1a64(&data[..data.len() - 8], FNV1A_OFFSET_BASIS);
    if stored_checksum != computed_checksum {
        return Err(FrameCaptureError::ChecksumMismatch);
    }

    let pass_start = PGFC_HEADER_SIZE;
    let mem_start = pass_start + passes_bytes as usize;
    let label_start = mem_start + PGFC_MEMORY_RECORD_SIZE;
    let stream_start = label_start + labels_aligned as usize;
    let overdraw_start = stream_start + stream_aligned as usize;
    let trailer_start = overdraw_start + overdraw_aligned as usize;

    // Strictly verify zero alignment padding and zero reserved fields for canonical uniqueness.
    if data[label_start + label_table_bytes as usize..stream_start]
        .iter()
        .any(|&b| b != 0)
        || data[stream_start + command_stream_bytes as usize..overdraw_start]
            .iter()
            .any(|&b| b != 0)
        || data[overdraw_start + overdraw_bytes as usize..trailer_start]
            .iter()
            .any(|&b| b != 0)
        || r32(mem_start + 76) != 0
        || r32(trailer_start + 52) != 0
    {
        return Err(FrameCaptureError::NonCanonicalPadding);
    }

    let timestamp_period_ns = f32::from_bits(r32(mem_start + 72));
    if !timestamp_period_ns.is_finite() || timestamp_period_ns <= 0.0 {
        return Err(FrameCaptureError::InvalidMetadata);
    }

    let trailer = FrameDeterminismTrailer {
        command_stream_hash: r64(trailer_start),
        pass_graph_hash: r64(trailer_start + 8),
        overdraw_hash: r64(trailer_start + 16),
        framebuffer_hash: r64(trailer_start + 24),
        text_proof_digest: r64(trailer_start + 32),
        geometry_proof_digest: r64(trailer_start + 40),
        gate_flags: r32(trailer_start + 48),
        archive_checksum: stored_checksum,
    };

    // Validate command stream and overdraw slice hashes BEFORE allocating payload copies.
    let stream_slice = &data[stream_start..stream_start + command_stream_bytes as usize];
    let overdraw_slice = &data[overdraw_start..overdraw_start + overdraw_bytes as usize];
    if compute_fnv1a64(stream_slice, FNV1A_OFFSET_BASIS) != trailer.command_stream_hash
        || compute_overdraw_hash(overdraw_width, overdraw_height, overdraw_slice)
            != trailer.overdraw_hash
    {
        return Err(FrameCaptureError::HashMismatch);
    }

    let label_slice = &data[label_start..label_start + label_table_bytes as usize];
    let mut labels = Vec::with_capacity(pass_count as usize);
    let mut cursor = 0usize;
    for _ in 0..pass_count {
        if cursor + 2 > label_slice.len() {
            return Err(FrameCaptureError::InvalidLabelTable);
        }
        let len = u16::from_le_bytes([label_slice[cursor], label_slice[cursor + 1]]) as usize;
        cursor += 2;
        if cursor + len > label_slice.len() {
            return Err(FrameCaptureError::InvalidLabelTable);
        }
        let s = std::str::from_utf8(&label_slice[cursor..cursor + len])
            .map_err(|_| FrameCaptureError::InvalidLabelTable)?;
        labels.push(s.to_string());
        cursor += len;
    }
    if cursor != label_slice.len() {
        return Err(FrameCaptureError::InvalidLabelTable);
    }

    let mut passes = Vec::with_capacity(pass_count as usize);
    for (i, label) in labels.into_iter().enumerate() {
        let base = pass_start + i * PGFC_PASS_RECORD_SIZE;
        let pass_index = r32(base);
        let kind = FramePassKind::try_from(r32(base + 4))?;
        let parent_pass_index = r32(base + 8);
        if pass_index != i as u32
            || (parent_pass_index != PGFC_NO_PARENT_PASS && parent_pass_index >= pass_index)
        {
            return Err(FrameCaptureError::InvalidPassTopology);
        }
        passes.push(FramePassRecord {
            pass_index,
            kind,
            parent_pass_index,
            draw_calls: r32(base + 12),
            dispatch_calls: r32(base + 16),
            primitive_count: r32(base + 20),
            begin_timestamp_slot: r32(base + 24),
            end_timestamp_slot: r32(base + 28),
            gpu_begin_ticks: r64(base + 32),
            gpu_end_ticks: r64(base + 40),
            gpu_duration_ns: r64(base + 48),
            cpu_encode_ns: r64(base + 56),
            label,
        });
    }

    if compute_pass_graph_hash(&passes) != trailer.pass_graph_hash {
        return Err(FrameCaptureError::HashMismatch);
    }

    let memory_budget = FrameMemoryBudgetRecord {
        max_gpu_bytes: r64(mem_start),
        max_staging_bytes: r64(mem_start + 8),
        suspend_target_bytes: r64(mem_start + 16),
        owned_buffer_bytes: r64(mem_start + 24),
        owned_texture_bytes: r64(mem_start + 32),
        staging_upload_bytes: r64(mem_start + 40),
        peak_gpu_bytes: r64(mem_start + 48),
        owned_buffer_count: r32(mem_start + 56),
        owned_texture_count: r32(mem_start + 60),
        budget_flags: r32(mem_start + 64),
        utilization_bps: r32(mem_start + 68),
        timestamp_period_ns,
    };

    let command_stream = stream_slice.to_vec();
    let overdraw_grid = overdraw_slice.to_vec();

    Ok(FrameGraphCapture {
        frame_index,
        viewport_width,
        viewport_height,
        dpi_scale,
        target_format,
        flags,
        passes,
        memory_budget,
        command_stream,
        overdraw_width,
        overdraw_height,
        overdraw_grid,
        trailer,
    })
}

/// Compares a deterministic replay capture against a baseline capture, recomputing payload hashes
/// directly from live stream/pass/overdraw payloads, checking viewport/DPI/format parity,
/// enforcing fail-closed framebuffer attestation, memory/timing budgets, and Lean 4 proof digests.
#[must_use]
pub fn verify_deterministic_replay(
    baseline: &FrameGraphCapture,
    replay: &FrameGraphCapture,
    budget_policy: FrameMemoryBudgetPolicy,
    require_formal_attestation: bool,
) -> FrameReplayVerificationReport {
    let base_stream_hash = compute_fnv1a64(&baseline.command_stream, FNV1A_OFFSET_BASIS);
    let rep_stream_hash = compute_fnv1a64(&replay.command_stream, FNV1A_OFFSET_BASIS);
    let base_graph_hash = compute_pass_graph_hash(&baseline.passes);
    let rep_graph_hash = compute_pass_graph_hash(&replay.passes);
    let base_od_hash = compute_overdraw_hash(
        baseline.overdraw_width,
        baseline.overdraw_height,
        &baseline.overdraw_grid,
    );
    let rep_od_hash = compute_overdraw_hash(
        replay.overdraw_width,
        replay.overdraw_height,
        &replay.overdraw_grid,
    );

    let metadata_eq = baseline.viewport_width == replay.viewport_width
        && baseline.viewport_height == replay.viewport_height
        && baseline.target_format == replay.target_format
        && baseline.dpi_scale.to_bits() == replay.dpi_scale.to_bits();

    let stream_eq = base_stream_hash == rep_stream_hash
        && (baseline.trailer.command_stream_hash == 0
            || baseline.trailer.command_stream_hash == base_stream_hash)
        && (replay.trailer.command_stream_hash == 0
            || replay.trailer.command_stream_hash == rep_stream_hash);
    let graph_eq = metadata_eq
        && base_graph_hash == rep_graph_hash
        && (baseline.trailer.pass_graph_hash == 0
            || baseline.trailer.pass_graph_hash == base_graph_hash)
        && (replay.trailer.pass_graph_hash == 0
            || replay.trailer.pass_graph_hash == rep_graph_hash);
    let overdraw_eq = base_od_hash == rep_od_hash
        && (baseline.trailer.overdraw_hash == 0 || baseline.trailer.overdraw_hash == base_od_hash)
        && (replay.trailer.overdraw_hash == 0 || replay.trailer.overdraw_hash == rep_od_hash);

    // Fail-closed: if the golden baseline carries a non-zero framebuffer hash, replay MUST match it.
    let fb_eq = baseline.trailer.framebuffer_hash == 0
        || baseline.trailer.framebuffer_hash == replay.trailer.framebuffer_hash;

    let od_stats = replay.overdraw_stats();
    let policy_valid = budget_policy.is_valid();
    let eval_mem = if policy_valid {
        evaluate_memory_budget(
            budget_policy,
            replay.memory_budget.owned_buffer_bytes,
            replay.memory_budget.owned_texture_bytes,
            replay.memory_budget.staging_upload_bytes,
            replay.memory_budget.peak_gpu_bytes,
            replay.memory_budget.owned_buffer_count,
            replay.memory_budget.owned_texture_count,
            replay.total_gpu_duration_ns(),
            od_stats,
            replay.memory_budget.timestamp_period_ns,
        )
    } else {
        Err(FrameCaptureError::InvalidBudgetPolicy)
    };
    let (budget_violations, replay_owned_gpu_bytes) = match eval_mem {
        Ok(m) => (m.budget_flags, m.total_owned_gpu_bytes()),
        Err(_) => (
            MEMORY_BUDGET_FLAG_GPU_EXCEEDED,
            replay.memory_budget.total_owned_gpu_bytes(),
        ),
    };
    let mem_ok = policy_valid && budget_violations == 0;
    let text_ok = replay.trailer.text_proof_digest != 0
        && (baseline.trailer.text_proof_digest == 0
            || baseline.trailer.text_proof_digest == replay.trailer.text_proof_digest);
    let geom_ok = replay.trailer.geometry_proof_digest != 0
        && (baseline.trailer.geometry_proof_digest == 0
            || baseline.trailer.geometry_proof_digest == replay.trailer.geometry_proof_digest);

    let mut gate_flags = 0u32;
    if stream_eq {
        gate_flags |= REPLAY_GATE_FLAG_COMMAND_STREAM_MATCHED;
    }
    if graph_eq {
        gate_flags |= REPLAY_GATE_FLAG_PASS_GRAPH_MATCHED;
    }
    if overdraw_eq {
        gate_flags |= REPLAY_GATE_FLAG_OVERDRAW_MATCHED;
    }
    if mem_ok {
        gate_flags |= REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED;
    }
    if text_ok {
        gate_flags |= REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED;
    }
    if geom_ok {
        gate_flags |= REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED;
    }
    if fb_eq {
        gate_flags |= REPLAY_GATE_FLAG_FRAMEBUFFER_MATCHED;
    }

    let mut failures = Vec::new();
    if !metadata_eq {
        failures.push("viewport_or_format_mismatch");
    }
    if !stream_eq {
        failures.push("command_stream_hash_mismatch");
    }
    if !graph_eq {
        failures.push("pass_graph_hash_mismatch");
    }
    if !overdraw_eq {
        failures.push("overdraw_hash_mismatch");
    }
    if !fb_eq {
        failures.push("framebuffer_hash_mismatch");
    }
    if !policy_valid {
        failures.push("invalid_budget_policy");
    } else if !mem_ok {
        failures.push("budget_violation");
    }
    if require_formal_attestation && !text_ok {
        failures.push("missing_or_drifted_text_proof_digest");
    }
    if require_formal_attestation && !geom_ok {
        failures.push("missing_or_drifted_geometry_proof_digest");
    }

    let passed = failures.is_empty();
    FrameReplayVerificationReport {
        passed,
        gate_flags,
        budget_violations,
        command_stream_matched: stream_eq,
        pass_graph_matched: graph_eq,
        overdraw_matched: overdraw_eq,
        framebuffer_matched: fb_eq,
        text_proof_attested: text_ok,
        geometry_proof_attested: geom_ok,
        baseline_gpu_duration_ns: baseline.total_gpu_duration_ns(),
        replay_gpu_duration_ns: replay.total_gpu_duration_ns(),
        replay_owned_gpu_bytes,
        replay_max_overdraw: od_stats.max_overdraw,
        replay_mean_overdraw_milli: od_stats.mean_overdraw_milli,
        failure_summary: failures.join(", "),
    }
}

/// Extracts physical-pixel [`FrameOverdrawBox`] records deterministically from a `PGS1` stream's
/// draw commands and state clip bounds without requiring a GPU device.
pub fn extract_pgs1_overdraw_boxes(
    envelope: &NativeSceneEnvelope,
    viewport_width: u32,
    viewport_height: u32,
    dpi_scale: f32,
    pass_index: u32,
) -> Vec<FrameOverdrawBox> {
    if viewport_width == 0 || viewport_height == 0 {
        return Vec::new();
    }
    let scale = if dpi_scale.is_finite() && dpi_scale > 0.0 {
        dpi_scale
    } else {
        1.0
    };
    let vw = viewport_width as f32;
    let vh = viewport_height as f32;
    let mut boxes = Vec::new();
    for cmd in envelope.commands() {
        let Ok(kind) = NativeSceneCommandKind::try_from(cmd.record.kind) else {
            continue;
        };
        if !kind.is_draw() {
            continue;
        }
        let bx = cmd.record.bounds_x;
        let by = cmd.record.bounds_y;
        let bw = cmd.record.bounds_width;
        let bh = cmd.record.bounds_height;
        if !bx.is_finite() || !by.is_finite() || !bw.is_finite() || !bh.is_finite() {
            continue;
        }
        if bw <= 0.0 || bh <= 0.0 {
            continue;
        }
        let x0 = (bx * scale).floor().clamp(0.0, vw) as u32;
        let y0 = (by * scale).floor().clamp(0.0, vh) as u32;
        let x1 = ((bx + bw) * scale).ceil().clamp(0.0, vw) as u32;
        let y1 = ((by + bh) * scale).ceil().clamp(0.0, vh) as u32;
        if x1 > x0 && y1 > y0 {
            boxes.push(FrameOverdrawBox {
                min_x: x0,
                min_y: y0,
                max_x: x1,
                max_y: y1,
                weight: 1,
                pass_index,
                flags: 1,
                reserved: 0,
            });
        }
    }
    boxes
}

/// Deterministically inspects a `PGS1` batched native scene stream without requiring a GPU,
/// extracting its exact pass graph (glyph compute, path compute, layer masks, main render pass),
/// overdraw heatmap from batched draw bounds (auto-extracted when `overdraw_boxes` is empty),
/// and memory budget record.
#[allow(clippy::too_many_arguments)]
pub fn capture_pgs1_stream_deterministic(
    stream: &[u8],
    frame_index: u64,
    viewport_width: u32,
    viewport_height: u32,
    dpi_scale: f32,
    target_format: u32,
    budget_policy: FrameMemoryBudgetPolicy,
    overdraw_boxes: &[FrameOverdrawBox],
    framebuffer_hash: u64,
    text_proof_digest: u64,
    geometry_proof_digest: u64,
) -> Result<FrameGraphCapture, FrameCaptureError> {
    if !dpi_scale.is_finite() || dpi_scale <= 0.0 {
        return Err(FrameCaptureError::InvalidMetadata);
    }
    let envelope = NativeSceneEnvelope::new(stream.to_vec())
        .map_err(|_| FrameCaptureError::InvalidCommandStream)?;

    let mut glyph_runs = 0u32;
    let mut path_draws = 0u32;
    let mut layer_pushes = 0u32;
    let mut total_draws = 0u32;
    let mut total_primitives = 0u32;
    let mut owned_buffer_bytes = 0u64;
    let mut owned_texture_bytes = 0u64;
    let mut owned_buffer_count = 0u32;
    let mut owned_texture_count = 0u32;

    for res in envelope.resources() {
        let sz =
            u64::from(res.record.payload_size).saturating_add(u64::from(res.record.auxiliary_size));
        match NativeSceneResourceKind::try_from(res.record.kind) {
            Ok(NativeSceneResourceKind::Image) | Ok(NativeSceneResourceKind::LayerMask) => {
                owned_texture_bytes = owned_texture_bytes.saturating_add(sz);
                owned_texture_count = owned_texture_count.saturating_add(1);
            }
            _ => {
                owned_buffer_bytes = owned_buffer_bytes.saturating_add(sz);
                owned_buffer_count = owned_buffer_count.saturating_add(1);
            }
        }
    }

    for cmd in envelope.commands() {
        match NativeSceneCommandKind::try_from(cmd.record.kind) {
            Ok(NativeSceneCommandKind::PushLayer) => layer_pushes = layer_pushes.saturating_add(1),
            Ok(NativeSceneCommandKind::DrawGlyphRun)
            | Ok(NativeSceneCommandKind::DrawPaintedGlyphRun)
            | Ok(NativeSceneCommandKind::DrawRgbGlyphRun) => {
                glyph_runs = glyph_runs.saturating_add(1);
                total_draws = total_draws.saturating_add(1);
                total_primitives = total_primitives.saturating_add(1);
            }
            Ok(NativeSceneCommandKind::DrawPath) | Ok(NativeSceneCommandKind::DrawSourcePath) => {
                path_draws = path_draws.saturating_add(1);
                total_draws = total_draws.saturating_add(1);
                total_primitives = total_primitives.saturating_add(1);
            }
            Ok(kind) if kind.is_draw() => {
                total_draws = total_draws.saturating_add(1);
                total_primitives = total_primitives.saturating_add(1);
            }
            _ => {}
        }
    }

    let mut passes = Vec::new();
    let mut next_idx = 0u32;
    if glyph_runs > 0 {
        passes.push(FramePassRecord {
            pass_index: next_idx,
            kind: FramePassKind::Compute,
            parent_pass_index: PGFC_NO_PARENT_PASS,
            draw_calls: 0,
            dispatch_calls: glyph_runs,
            primitive_count: glyph_runs,
            begin_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
            end_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
            gpu_begin_ticks: 0,
            gpu_end_ticks: 0,
            gpu_duration_ns: 0,
            cpu_encode_ns: 0,
            label: "ProGPU::GlyphRasterCompute".to_string(),
        });
        next_idx += 1;
    }
    if path_draws > 0 {
        passes.push(FramePassRecord {
            pass_index: next_idx,
            kind: FramePassKind::Compute,
            parent_pass_index: PGFC_NO_PARENT_PASS,
            draw_calls: 0,
            dispatch_calls: path_draws,
            primitive_count: path_draws,
            begin_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
            end_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
            gpu_begin_ticks: 0,
            gpu_end_ticks: 0,
            gpu_duration_ns: 0,
            cpu_encode_ns: 0,
            label: "ProGPU::PathRasterCompute".to_string(),
        });
        next_idx += 1;
    }
    if layer_pushes > 0 {
        passes.push(FramePassRecord {
            pass_index: next_idx,
            kind: FramePassKind::Mask,
            parent_pass_index: PGFC_NO_PARENT_PASS,
            draw_calls: layer_pushes,
            dispatch_calls: 0,
            primitive_count: layer_pushes,
            begin_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
            end_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
            gpu_begin_ticks: 0,
            gpu_end_ticks: 0,
            gpu_duration_ns: 0,
            cpu_encode_ns: 0,
            label: "ProGPU::LayerMaskPasses".to_string(),
        });
        next_idx += 1;
    }
    let main_pass_index = next_idx;
    passes.push(FramePassRecord {
        pass_index: main_pass_index,
        kind: FramePassKind::Render,
        parent_pass_index: PGFC_NO_PARENT_PASS,
        draw_calls: total_draws,
        dispatch_calls: 0,
        primitive_count: total_primitives,
        begin_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
        end_timestamp_slot: PGFC_NO_TIMESTAMP_SLOT,
        gpu_begin_ticks: 0,
        gpu_end_ticks: 0,
        gpu_duration_ns: 0,
        cpu_encode_ns: 0,
        label: "ProGPU::MainRenderPass".to_string(),
    });

    let extracted_boxes = if overdraw_boxes.is_empty() {
        extract_pgs1_overdraw_boxes(
            &envelope,
            viewport_width,
            viewport_height,
            dpi_scale,
            main_pass_index,
        )
    } else {
        Vec::new()
    };
    let effective_boxes = if overdraw_boxes.is_empty() {
        extracted_boxes.as_slice()
    } else {
        overdraw_boxes
    };

    let (od_w, od_h, od_grid) =
        if !effective_boxes.is_empty() && viewport_width > 0 && viewport_height > 0 {
            (
                viewport_width,
                viewport_height,
                rasterize_overdraw_grid(viewport_width, viewport_height, effective_boxes)?,
            )
        } else {
            (0, 0, Vec::new())
        };
    let od_stats = summarize_overdraw_grid(od_w, od_h, &od_grid);
    let mem = evaluate_memory_budget(
        budget_policy,
        owned_buffer_bytes,
        owned_texture_bytes,
        stream.len() as u64,
        owned_buffer_bytes.saturating_add(owned_texture_bytes),
        owned_buffer_count,
        owned_texture_count,
        0,
        od_stats,
        1.0,
    )?;

    let mut flags = FRAME_CAPTURE_FLAG_HAS_COMMAND_STREAM;
    if !od_grid.is_empty() {
        flags |= FRAME_CAPTURE_FLAG_HAS_OVERDRAW;
    }
    if framebuffer_hash != 0 {
        flags |= FRAME_CAPTURE_FLAG_HAS_FRAMEBUFFER_HASH;
    }
    if text_proof_digest != 0 && geometry_proof_digest != 0 {
        flags |= FRAME_CAPTURE_FLAG_HAS_FORMAL_ATTESTATION;
    }

    let mut gate_flags = 0u32;
    if mem.is_within_budget() {
        gate_flags |= REPLAY_GATE_FLAG_MEMORY_BUDGET_PASSED;
    }
    if text_proof_digest != 0 {
        gate_flags |= REPLAY_GATE_FLAG_TEXT_PROOF_ATTESTED;
    }
    if geometry_proof_digest != 0 {
        gate_flags |= REPLAY_GATE_FLAG_GEOMETRY_PROOF_ATTESTED;
    }

    let mut capture = FrameGraphCapture {
        frame_index,
        viewport_width,
        viewport_height,
        dpi_scale,
        target_format,
        flags,
        passes,
        memory_budget: mem,
        command_stream: stream.to_vec(),
        overdraw_width: od_w,
        overdraw_height: od_h,
        overdraw_grid: od_grid,
        trailer: FrameDeterminismTrailer {
            command_stream_hash: 0,
            pass_graph_hash: 0,
            overdraw_hash: 0,
            framebuffer_hash,
            text_proof_digest,
            geometry_proof_digest,
            gate_flags,
            archive_checksum: 0,
        },
    };
    finalize_capture_trailer(&mut capture);
    Ok(capture)
}

fn ns_to_rounded_micros(ns: u64) -> u64 {
    let q = ns / 1000;
    let r = ns % 1000;
    if r >= 500 { q.saturating_add(1) } else { q }
}

/// Exports a valid RFC 8259 Chrome Trace Event (`chrome://tracing` / Perfetto) JSON document
/// visualizing GPU passes, parent hierarchy, memory counter tracks, and determinism hashes.
#[must_use]
pub fn export_chrome_trace_json(capture: &FrameGraphCapture) -> String {
    let stats = capture.overdraw_stats();
    let mut out = String::with_capacity(1024);
    out.push_str("{\"traceEvents\":[");

    let mut use_hw_ticks = (capture.flags & FRAME_CAPTURE_FLAG_HAS_TIMESTAMPS) != 0
        && capture.memory_budget.timestamp_period_ns.is_finite()
        && capture.memory_budget.timestamp_period_ns > 0.0;
    let mut min_begin_tick = u64::MAX;
    if use_hw_ticks {
        for p in &capture.passes {
            if p.gpu_end_ticks > p.gpu_begin_ticks && p.gpu_begin_ticks < min_begin_tick {
                min_begin_tick = p.gpu_begin_ticks;
            }
        }
        if min_begin_tick == u64::MAX {
            use_hw_ticks = false;
        }
    }

    let mut cursor_us = 0u64;
    let mut wrote_event = false;
    for p in &capture.passes {
        if wrote_event {
            out.push(',');
        }
        wrote_event = true;
        let raw_ns = if p.gpu_duration_ns > 0 {
            p.gpu_duration_ns
        } else {
            p.cpu_encode_ns
        };
        let dur_us = ns_to_rounded_micros(raw_ns).max(1);
        let ts_us = if use_hw_ticks
            && p.gpu_end_ticks > p.gpu_begin_ticks
            && p.gpu_begin_ticks >= min_begin_tick
        {
            ns_to_rounded_micros(compute_timestamp_duration_ns(
                min_begin_tick,
                p.gpu_begin_ticks,
                capture.memory_budget.timestamp_period_ns,
            ))
        } else {
            cursor_us
        };
        let tid = match p.kind {
            FramePassKind::Compute | FramePassKind::Overdraw => 2u32,
            _ => 1u32,
        };
        out.push_str("{\"name\":\"");
        push_json_escaped(&mut out, &p.label);
        let _ = write!(
            out,
            "\",\"cat\":\"{}\",\"ph\":\"X\",\"pid\":1,\"tid\":{},\"ts\":{},\"dur\":{},\"args\":{{\"passIndex\":{},\"parentPassIndex\":{},\"drawCalls\":{},\"dispatchCalls\":{},\"primitives\":{},\"gpuDurationNs\":{},\"cpuEncodeNs\":{}}}}}",
            p.kind.as_str(),
            tid,
            ts_us,
            dur_us,
            p.pass_index,
            p.parent_pass_index,
            p.draw_calls,
            p.dispatch_calls,
            p.primitive_count,
            p.gpu_duration_ns,
            p.cpu_encode_ns
        );
        cursor_us = cursor_us.saturating_add(dur_us);
    }

    if wrote_event {
        out.push(',');
    }
    let _ = write!(
        out,
        "{{\"name\":\"ProGPU Memory\",\"cat\":\"Memory\",\"ph\":\"C\",\"pid\":1,\"tid\":3,\"ts\":0,\"args\":{{\"ownedGpuBytes\":{},\"stagingUploadBytes\":{},\"peakGpuBytes\":{},\"utilizationBps\":{}}}}}",
        capture.memory_budget.total_owned_gpu_bytes(),
        capture.memory_budget.staging_upload_bytes,
        capture.memory_budget.peak_gpu_bytes,
        capture.memory_budget.utilization_bps
    );

    let _ = write!(
        out,
        "],\"progpuFrameSummary\":{{\"frameIndex\":{},\"viewport\":[{},{}],\"totalGpuDurationNs\":{},\"ownedGpuBytes\":{},\"stagingUploadBytes\":{},\"peakGpuBytes\":{},\"maxGpuBytes\":{},\"utilizationBps\":{},\"budgetFlags\":{},\"maxOverdraw\":{},\"meanOverdrawMilli\":{},\"commandStreamHash\":\"0x{:016x}\",\"passGraphHash\":\"0x{:016x}\",\"overdrawHash\":\"0x{:016x}\",\"framebufferHash\":\"0x{:016x}\",\"textProofDigest\":\"0x{:016x}\",\"geometryProofDigest\":\"0x{:016x}\"}}}}",
        capture.frame_index,
        capture.viewport_width,
        capture.viewport_height,
        capture.total_gpu_duration_ns(),
        capture.memory_budget.total_owned_gpu_bytes(),
        capture.memory_budget.staging_upload_bytes,
        capture.memory_budget.peak_gpu_bytes,
        capture.memory_budget.max_gpu_bytes,
        capture.memory_budget.utilization_bps,
        capture.memory_budget.budget_flags,
        stats.max_overdraw,
        stats.mean_overdraw_milli,
        capture.trailer.command_stream_hash,
        capture.trailer.pass_graph_hash,
        capture.trailer.overdraw_hash,
        capture.trailer.framebuffer_hash,
        capture.trailer.text_proof_digest,
        capture.trailer.geometry_proof_digest
    );
    out
}

fn push_json_escaped(out: &mut String, s: &str) {
    for ch in s.chars() {
        match ch {
            '\\' => out.push_str("\\\\"),
            '"' => out.push_str("\\\""),
            '\u{0008}' => out.push_str("\\b"),
            '\u{000C}' => out.push_str("\\f"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => {
                let _ = write!(out, "\\u{:04x}", c as u32);
            }
            c => out.push(c),
        }
    }
}

/// WebGPU hardware timestamp query manager for `wgpu::Device` (`Features::TIMESTAMP_QUERY`).
#[cfg(feature = "gpu")]
pub struct GpuTimestampProfiler {
    query_set: Option<wgpu::QuerySet>,
    resolve_buffer: Option<wgpu::Buffer>,
    readback_buffer: Option<wgpu::Buffer>,
    buffer_byte_size: u64,
    max_passes: u32,
    allocated_passes: u32,
}

#[cfg(feature = "gpu")]
impl GpuTimestampProfiler {
    /// Creates a hardware timestamp profiler when `device` supports `TIMESTAMP_QUERY`,
    /// clamping `max_passes` to `1..=PGFC_MAX_TIMESTAMPED_PASSES` (`<= 4096` WebGPU queries),
    /// or a zero-allocation inert profiler when hardware timestamp queries are unavailable.
    #[must_use]
    pub fn new(device: &wgpu::Device, max_passes: u32) -> Self {
        let clamped = max_passes.clamp(1, PGFC_MAX_TIMESTAMPED_PASSES);
        if !device.features().contains(wgpu::Features::TIMESTAMP_QUERY) {
            return Self {
                query_set: None,
                resolve_buffer: None,
                readback_buffer: None,
                buffer_byte_size: 0,
                max_passes: clamped,
                allocated_passes: 0,
            };
        }
        let slot_count = clamped * 2;
        let byte_size = u64::from(slot_count) * 8;
        let query_set = device.create_query_set(&wgpu::QuerySetDescriptor {
            label: Some("ProGPU FrameProfiler TimestampQuerySet"),
            ty: wgpu::QueryType::Timestamp,
            count: slot_count,
        });
        let resolve_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameProfiler TimestampResolve"),
            size: byte_size,
            usage: wgpu::BufferUsages::QUERY_RESOLVE | wgpu::BufferUsages::COPY_SRC,
            mapped_at_creation: false,
        });
        let readback_buffer = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameProfiler TimestampReadback"),
            size: byte_size,
            usage: wgpu::BufferUsages::COPY_DST | wgpu::BufferUsages::MAP_READ,
            mapped_at_creation: false,
        });
        Self {
            query_set: Some(query_set),
            resolve_buffer: Some(resolve_buffer),
            readback_buffer: Some(readback_buffer),
            buffer_byte_size: byte_size,
            max_passes: clamped,
            allocated_passes: 0,
        }
    }

    /// Returns `true` when hardware WebGPU timestamp queries are active on this device.
    #[must_use]
    pub fn is_supported(&self) -> bool {
        self.query_set.is_some()
    }

    /// Total GPU buffer bytes owned by this timestamp profiler (resolve + readback buffers).
    #[must_use]
    pub const fn owned_buffer_bytes(&self) -> u64 {
        self.buffer_byte_size.saturating_mul(2)
    }

    /// Number of GPU buffers owned by this timestamp profiler (`2` when active, `0` when inert).
    #[must_use]
    pub fn owned_buffer_count(&self) -> u32 {
        if self.resolve_buffer.is_some() && self.readback_buffer.is_some() {
            2
        } else {
            0
        }
    }

    /// Resets the per-frame pass slot allocation cursor.
    pub fn begin_frame(&mut self) {
        self.allocated_passes = 0;
    }

    /// Allocates the next disjoint `(begin, end)` timestamp slot pair for a render pass.
    pub fn render_pass_timestamp_writes(
        &mut self,
    ) -> Option<(u32, u32, wgpu::RenderPassTimestampWrites<'_>)> {
        let qs = self.query_set.as_ref()?;
        let (begin, end) = try_allocate_timestamp_pair(self.allocated_passes, self.max_passes)?;
        self.allocated_passes += 1;
        Some((
            begin,
            end,
            wgpu::RenderPassTimestampWrites {
                query_set: qs,
                beginning_of_pass_write_index: Some(begin),
                end_of_pass_write_index: Some(end),
            },
        ))
    }

    /// Allocates the next disjoint `(begin, end)` timestamp slot pair for a compute pass.
    pub fn compute_pass_timestamp_writes(
        &mut self,
    ) -> Option<(u32, u32, wgpu::ComputePassTimestampWrites<'_>)> {
        let qs = self.query_set.as_ref()?;
        let (begin, end) = try_allocate_timestamp_pair(self.allocated_passes, self.max_passes)?;
        self.allocated_passes += 1;
        Some((
            begin,
            end,
            wgpu::ComputePassTimestampWrites {
                query_set: qs,
                beginning_of_pass_write_index: Some(begin),
                end_of_pass_write_index: Some(end),
            },
        ))
    }

    /// Number of timestamp query slots written so far in the current frame (`2 * passes`).
    #[must_use]
    pub const fn slots_used(&self) -> u32 {
        self.allocated_passes * 2
    }

    /// Encodes `resolve_query_set` and copies resolved ticks into the host-mappable readback buffer.
    pub fn resolve_into_encoder(&self, encoder: &mut wgpu::CommandEncoder) {
        let slots = self.slots_used();
        if slots == 0 {
            return;
        }
        if let (Some(qs), Some(resolve), Some(readback)) = (
            self.query_set.as_ref(),
            self.resolve_buffer.as_ref(),
            self.readback_buffer.as_ref(),
        ) {
            encoder.resolve_query_set(qs, 0..slots, resolve, 0);
            encoder.copy_buffer_to_buffer(resolve, 0, readback, 0, u64::from(slots) * 8);
        }
    }

    /// Reads back resolved hardware timestamp ticks synchronously and applies durations in nanoseconds.
    /// Returns `false` on `wasm32` (where synchronous `map_async` waits cannot block the JS event loop),
    /// always unmapping the readback buffer on any post-map error path.
    #[cfg(not(target_arch = "wasm32"))]
    pub fn readback_into_passes(
        &self,
        device: &wgpu::Device,
        queue: &wgpu::Queue,
        passes: &mut [FramePassRecord],
    ) -> bool {
        let slots = self.slots_used();
        if slots == 0 {
            return false;
        }
        let Some(readback) = self.readback_buffer.as_ref() else {
            return false;
        };
        let byte_len = u64::from(slots) * 8;
        let slice = readback.slice(0..byte_len);
        let (tx, rx) = std::sync::mpsc::channel();
        slice.map_async(wgpu::MapMode::Read, move |res| {
            let _ = tx.send(res);
        });
        let poll_ok = device
            .poll(wgpu::PollType::Wait {
                submission_index: None,
                timeout: Some(std::time::Duration::from_secs(5)),
            })
            .is_ok();
        let map_ok = matches!(
            rx.recv_timeout(std::time::Duration::from_secs(5)),
            Ok(Ok(()))
        );
        if !poll_ok || !map_ok {
            if map_ok {
                readback.unmap();
            }
            return false;
        }
        let mapped = match slice.get_mapped_range() {
            Ok(view) => view,
            Err(_) => {
                readback.unmap();
                return false;
            }
        };
        let ticks: &[u64] = bytemuck::cast_slice(&mapped);
        let period_ns = queue.get_timestamp_period();
        for pass in passes.iter_mut() {
            if pass.begin_timestamp_slot != PGFC_NO_TIMESTAMP_SLOT
                && pass.end_timestamp_slot != PGFC_NO_TIMESTAMP_SLOT
                && (pass.begin_timestamp_slot as usize) < ticks.len()
                && (pass.end_timestamp_slot as usize) < ticks.len()
            {
                pass.gpu_begin_ticks = ticks[pass.begin_timestamp_slot as usize];
                pass.gpu_end_ticks = ticks[pass.end_timestamp_slot as usize];
                pass.gpu_duration_ns = compute_timestamp_duration_ns(
                    pass.gpu_begin_ticks,
                    pass.gpu_end_ticks,
                    period_ns,
                );
            }
        }
        drop(mapped);
        readback.unmap();
        true
    }

    /// On `wasm32`, synchronous `map_async` readback is unsupported on the browser main thread;
    /// returns `false` without blocking or panicking.
    #[cfg(target_arch = "wasm32")]
    pub fn readback_into_passes(
        &self,
        _device: &wgpu::Device,
        _queue: &wgpu::Queue,
        _passes: &mut [FramePassRecord],
    ) -> bool {
        false
    }
}

/// GPU compute executor for the canonical `FrameOverdrawAccumulate.wgsl` and
/// `OverdrawColorFilter.wgsl` shaders.
#[cfg(feature = "gpu")]
pub struct GpuOverdrawHeatmapPipeline {
    pipeline: wgpu::ComputePipeline,
    bind_group_layout: wgpu::BindGroupLayout,
    color_filter_pipeline: wgpu::ComputePipeline,
    color_filter_bind_group_layout: wgpu::BindGroupLayout,
}

#[cfg(feature = "gpu")]
impl GpuOverdrawHeatmapPipeline {
    /// Compiles both `FrameOverdrawAccumulate.wgsl` and `OverdrawColorFilter.wgsl` on `device`.
    #[must_use]
    pub fn new(device: &wgpu::Device) -> Self {
        let shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU FrameOverdrawAccumulate"),
            source: wgpu::ShaderSource::Wgsl(crate::shaders::FRAME_OVERDRAW_ACCUMULATE.into()),
        });
        let pipeline = device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
            label: Some("ProGPU FrameOverdrawAccumulate Pipeline"),
            layout: None,
            module: &shader,
            entry_point: Some("main"),
            compilation_options: Default::default(),
            cache: None,
        });
        let bind_group_layout = pipeline.get_bind_group_layout(0);

        let filter_shader = device.create_shader_module(wgpu::ShaderModuleDescriptor {
            label: Some("ProGPU OverdrawColorFilter"),
            source: wgpu::ShaderSource::Wgsl(crate::shaders::OVERDRAW_COLOR_FILTER.into()),
        });
        let color_filter_pipeline =
            device.create_compute_pipeline(&wgpu::ComputePipelineDescriptor {
                label: Some("ProGPU OverdrawColorFilter Pipeline"),
                layout: None,
                module: &filter_shader,
                entry_point: Some("main"),
                compilation_options: Default::default(),
                cache: None,
            });
        let color_filter_bind_group_layout = color_filter_pipeline.get_bind_group_layout(0);

        Self {
            pipeline,
            bind_group_layout,
            color_filter_pipeline,
            color_filter_bind_group_layout,
        }
    }

    /// Encodes `FrameOverdrawAccumulate.wgsl` into `encoder`, clearing `summary_buffer` first
    /// so reused buffers never accumulate stale atomic totals across frames.
    ///
    /// `target_view` MUST be an `Rgba8Unorm` texture view with `STORAGE_BINDING` usage.
    #[allow(clippy::too_many_arguments)]
    pub fn encode(
        &self,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        target_view: &wgpu::TextureView,
        width: u32,
        height: u32,
        boxes: &[FrameOverdrawBox],
        colorize: bool,
        palette: Option<&[[f32; 4]; 6]>,
        summary_buffer: &wgpu::Buffer,
        timestamp_writes: Option<wgpu::ComputePassTimestampWrites<'_>>,
    ) {
        if width == 0 || height == 0 {
            return;
        }
        // Clear the 48-byte atomic summary buffer before accumulation.
        encoder.clear_buffer(
            summary_buffer,
            0,
            Some(size_of::<FrameOverdrawSummaryRaw>() as u64),
        );

        // Clamp box count to device storage-buffer binding limit.
        let max_storage_bytes = device.limits().max_storage_buffer_binding_size as usize;
        let max_boxes = (max_storage_bytes / size_of::<FrameOverdrawBox>()).max(1);
        let admitted_boxes = &boxes[..boxes.len().min(max_boxes)];

        let params = FrameOverdrawParams {
            target_width: width,
            target_height: height,
            box_count: admitted_boxes.len() as u32,
            colorize_mode: u32::from(colorize),
            colors: *palette.unwrap_or(&DEFAULT_OVERDRAW_PALETTE),
        };
        let params_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameOverdraw Params"),
            size: size_of::<FrameOverdrawParams>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: true,
        });
        if let Ok(mut mapped) = params_buf.slice(..).get_mapped_range_mut() {
            mapped.copy_from_slice(bytemuck::bytes_of(&params));
        }
        params_buf.unmap();

        let box_slice: &[FrameOverdrawBox] = if admitted_boxes.is_empty() {
            &[FrameOverdrawBox::default()]
        } else {
            admitted_boxes
        };
        let boxes_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU FrameOverdraw Boxes"),
            size: size_of_val(box_slice) as u64,
            usage: wgpu::BufferUsages::STORAGE | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: true,
        });
        if let Ok(mut mapped) = boxes_buf.slice(..).get_mapped_range_mut() {
            mapped.copy_from_slice(bytemuck::cast_slice(box_slice));
        }
        boxes_buf.unmap();

        let bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU FrameOverdraw BG"),
            layout: &self.bind_group_layout,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: params_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: boxes_buf.as_entire_binding(),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: wgpu::BindingResource::TextureView(target_view),
                },
                wgpu::BindGroupEntry {
                    binding: 3,
                    resource: summary_buffer.as_entire_binding(),
                },
            ],
        });

        let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
            label: Some("ProGPU::OverdrawHeatmap"),
            timestamp_writes,
        });
        pass.set_pipeline(&self.pipeline);
        pass.set_bind_group(0, &bg, &[]);
        pass.dispatch_workgroups(width.div_ceil(16), height.div_ceil(16), 1);
    }

    /// Encodes the canonical `OverdrawColorFilter.wgsl` compute pass to colorize a Mode-0
    /// raw overdraw count texture (`input_view`: `Rgba8Unorm` with `TEXTURE_BINDING`) into
    /// `output_view` (`Rgba8Unorm` with `STORAGE_BINDING`).
    #[allow(clippy::too_many_arguments)]
    pub fn encode_colorize_from_raw(
        &self,
        device: &wgpu::Device,
        encoder: &mut wgpu::CommandEncoder,
        input_view: &wgpu::TextureView,
        output_view: &wgpu::TextureView,
        width: u32,
        height: u32,
        palette: Option<&[[f32; 4]; 6]>,
        timestamp_writes: Option<wgpu::ComputePassTimestampWrites<'_>>,
    ) {
        if width == 0 || height == 0 {
            return;
        }
        let colors = *palette.unwrap_or(&DEFAULT_OVERDRAW_PALETTE);
        let params_buf = device.create_buffer(&wgpu::BufferDescriptor {
            label: Some("ProGPU OverdrawColorFilter Params"),
            size: size_of::<[[f32; 4]; 6]>() as u64,
            usage: wgpu::BufferUsages::UNIFORM | wgpu::BufferUsages::COPY_DST,
            mapped_at_creation: true,
        });
        if let Ok(mut mapped) = params_buf.slice(..).get_mapped_range_mut() {
            mapped.copy_from_slice(bytemuck::bytes_of(&colors));
        }
        params_buf.unmap();

        let bg = device.create_bind_group(&wgpu::BindGroupDescriptor {
            label: Some("ProGPU OverdrawColorFilter BG"),
            layout: &self.color_filter_bind_group_layout,
            entries: &[
                wgpu::BindGroupEntry {
                    binding: 0,
                    resource: wgpu::BindingResource::TextureView(input_view),
                },
                wgpu::BindGroupEntry {
                    binding: 1,
                    resource: wgpu::BindingResource::TextureView(output_view),
                },
                wgpu::BindGroupEntry {
                    binding: 2,
                    resource: params_buf.as_entire_binding(),
                },
            ],
        });

        let mut pass = encoder.begin_compute_pass(&wgpu::ComputePassDescriptor {
            label: Some("ProGPU::OverdrawColorFilter"),
            timestamp_writes,
        });
        pass.set_pipeline(&self.color_filter_pipeline);
        pass.set_bind_group(0, &bg, &[]);
        pass.dispatch_workgroups(width.div_ceil(16), height.div_ceil(16), 1);
    }
}
