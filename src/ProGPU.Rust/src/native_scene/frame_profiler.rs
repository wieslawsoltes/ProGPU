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
/// Replay gate flag: framebuffer pixel hash matched (or absent on topology-only replay).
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
    /// Active/diagnostic flags (`1` = active).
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
    /// Sum of saturated overlap depths across covered pixels.
    pub total_overdraw: u32,
    /// Peak per-pixel overdraw depth (`0..=255`).
    pub max_overdraw: u32,
    /// Reserved alignment field.
    pub reserved: u32,
    /// Histogram pixel counts for depths `[0, 1, 2, 3, 4, 5, 6+]`.
    pub buckets: [u32; 7],
    /// Trailing alignment padding to 48 bytes.
    pub tail_pad: u32,
}
const _: () = assert!(size_of::<FrameOverdrawSummaryRaw>() == 48);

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
/// strictly below `2 * max_passes`.
#[must_use]
pub const fn try_allocate_timestamp_pair(pass_index: u32, max_passes: u32) -> Option<(u32, u32)> {
    if pass_index >= max_passes || max_passes > PGFC_MAX_PASSES {
        return None;
    }
    let begin = pass_index * 2;
    Some((begin, begin + 1))
}

/// Converts a pair of WebGPU hardware timestamp ticks into nanoseconds using saturating arithmetic.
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
    let scaled = (delta as f64) * f64::from(timestamp_period_ns);
    if !scaled.is_finite() || scaled <= 0.0 {
        return 0;
    }
    if scaled >= u64::MAX as f64 {
        u64::MAX
    } else {
        scaled.round() as u64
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
        timestamp_period_ns,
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
        if item.weight == 0 || item.min_x >= item.max_x || item.min_y >= item.max_y {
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
        buckets[b] += 1;
        if c > 0 {
            covered += 1;
            total += u64::from(c);
            max_depth = max_depth.max(u32::from(c));
        }
    }
    let mean_overdraw_milli = if covered == 0 {
        0
    } else {
        ((total * 1000) / u64::from(covered)).min(u64::from(u32::MAX)) as u32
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

/// Colorizes an overdraw grid into premultiplied RGBA8 pixels matching `OverdrawColorFilter.wgsl`.
#[must_use]
pub fn colorize_overdraw_grid_rgba8(
    width: u32,
    height: u32,
    grid: &[u8],
    palette: Option<&[[f32; 4]; 6]>,
) -> Vec<u8> {
    let colors = palette.unwrap_or(&DEFAULT_OVERDRAW_PALETTE);
    let total_pixels = (u64::from(width) * u64::from(height)) as usize;
    let mut rgba = vec![0u8; total_pixels * 4];
    for (i, &count) in grid.iter().take(total_pixels).enumerate() {
        let Some(bucket) = classify_overdraw_bucket(count) else {
            continue;
        };
        let c = colors[bucket];
        let a = c[3].clamp(0.0, 1.0);
        rgba[i * 4] = ((c[0] * a).clamp(0.0, 1.0) * 255.0).round() as u8;
        rgba[i * 4 + 1] = ((c[1] * a).clamp(0.0, 1.0) * 255.0).round() as u8;
        rgba[i * 4 + 2] = ((c[2] * a).clamp(0.0, 1.0) * 255.0).round() as u8;
        rgba[i * 4 + 3] = (a * 255.0).round() as u8;
    }
    rgba
}

/// Serializes a [`FrameGraphCapture`] into the canonical 8-byte aligned little-endian
/// `PGFC` v1 binary archive (byte-for-byte identical to C# and C++).
pub fn encode_pgfc(capture: &FrameGraphCapture) -> Result<Vec<u8>, FrameCaptureError> {
    if capture.passes.len() > PGFC_MAX_PASSES as usize
        || capture.command_stream.len() > PGFC_MAX_COMMAND_STREAM_BYTES as usize
    {
        return Err(FrameCaptureError::CapacityExceeded);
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
    for p in &capture.passes {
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
        let kind = FramePassKind::try_from(r32(base + 4))?;
        passes.push(FramePassRecord {
            pass_index: r32(base),
            kind,
            parent_pass_index: r32(base + 8),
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
        timestamp_period_ns: f32::from_bits(r32(mem_start + 72)),
    };

    let command_stream = data[stream_start..stream_start + command_stream_bytes as usize].to_vec();
    let overdraw_grid = data[overdraw_start..overdraw_start + overdraw_bytes as usize].to_vec();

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

    if compute_fnv1a64(&command_stream, FNV1A_OFFSET_BASIS) != trailer.command_stream_hash
        || compute_pass_graph_hash(&passes) != trailer.pass_graph_hash
        || compute_overdraw_hash(overdraw_width, overdraw_height, &overdraw_grid)
            != trailer.overdraw_hash
    {
        return Err(FrameCaptureError::HashMismatch);
    }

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

/// Compares a deterministic replay capture against a baseline capture and enforces
/// topology, overdraw, memory/timing budgets, and Lean 4 text/geometry proof attestations.
#[must_use]
pub fn verify_deterministic_replay(
    baseline: &FrameGraphCapture,
    replay: &FrameGraphCapture,
    budget_policy: FrameMemoryBudgetPolicy,
    require_formal_attestation: bool,
) -> FrameReplayVerificationReport {
    let stream_eq = baseline.trailer.command_stream_hash == replay.trailer.command_stream_hash;
    let graph_eq = baseline.trailer.pass_graph_hash == replay.trailer.pass_graph_hash;
    let overdraw_eq = baseline.trailer.overdraw_hash == replay.trailer.overdraw_hash;
    let fb_eq = baseline.trailer.framebuffer_hash == 0
        || replay.trailer.framebuffer_hash == 0
        || baseline.trailer.framebuffer_hash == replay.trailer.framebuffer_hash;

    let od_stats = replay.overdraw_stats();
    let eval_mem = evaluate_memory_budget(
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
    );
    let (budget_violations, replay_owned_gpu_bytes) = match eval_mem {
        Ok(m) => (m.budget_flags, m.total_owned_gpu_bytes()),
        Err(_) => (
            MEMORY_BUDGET_FLAG_GPU_EXCEEDED,
            replay.memory_budget.total_owned_gpu_bytes(),
        ),
    };
    let mem_ok = budget_violations == 0;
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
    if !mem_ok {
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

/// Deterministically inspects a `PGS1` batched native scene stream without requiring a GPU,
/// extracting its exact pass graph (glyph compute, path compute, layer masks, main render pass),
/// overdraw heatmap from batched draw bounds, and memory budget record.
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
    let envelope = NativeSceneEnvelope::new(stream.to_vec())
        .map_err(|_| FrameCaptureError::InvalidLabelTable)?;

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
            Ok(NativeSceneCommandKind::PushLayer) => layer_pushes += 1,
            Ok(NativeSceneCommandKind::DrawGlyphRun)
            | Ok(NativeSceneCommandKind::DrawPaintedGlyphRun)
            | Ok(NativeSceneCommandKind::DrawRgbGlyphRun) => {
                glyph_runs += 1;
                total_draws += 1;
                total_primitives = total_primitives.saturating_add(1);
            }
            Ok(NativeSceneCommandKind::DrawPath) | Ok(NativeSceneCommandKind::DrawSourcePath) => {
                path_draws += 1;
                total_draws += 1;
                total_primitives = total_primitives.saturating_add(1);
            }
            Ok(kind) if kind.is_draw() => {
                total_draws += 1;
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
    passes.push(FramePassRecord {
        pass_index: next_idx,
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

    let (od_w, od_h, od_grid) =
        if !overdraw_boxes.is_empty() && viewport_width > 0 && viewport_height > 0 {
            (
                viewport_width,
                viewport_height,
                rasterize_overdraw_grid(viewport_width, viewport_height, overdraw_boxes)?,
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

    let draft = FrameGraphCapture {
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
    let encoded = encode_pgfc(&draft)?;
    decode_pgfc(&encoded)
}

/// Exports a Chrome Trace Event (`chrome://tracing` / Perfetto) JSON document for `capture`.
#[must_use]
pub fn export_chrome_trace_json(capture: &FrameGraphCapture) -> String {
    let stats = capture.overdraw_stats();
    let mut out = String::with_capacity(1024);
    out.push_str("{\"traceEvents\":[");
    let mut cursor_us = 0u64;
    for (i, p) in capture.passes.iter().enumerate() {
        if i > 0 {
            out.push(',');
        }
        let dur_us = if p.gpu_duration_ns > 0 {
            p.gpu_duration_ns.saturating_add(500) / 1000
        } else {
            p.cpu_encode_ns.saturating_add(500) / 1000
        }
        .max(1);
        let tid = match p.kind {
            FramePassKind::Compute | FramePassKind::Overdraw => 2u32,
            _ => 1u32,
        };
        out.push_str("{\"name\":\"");
        push_json_escaped(&mut out, &p.label);
        let _ = write!(
            out,
            "\",\"cat\":\"{}\",\"ph\":\"X\",\"pid\":1,\"tid\":{},\"ts\":{},\"dur\":{},\"args\":{{\"passIndex\":{},\"drawCalls\":{},\"dispatchCalls\":{},\"primitives\":{},\"gpuDurationNs\":{},\"cpuEncodeNs\":{}}}}}",
            p.kind.as_str(),
            tid,
            cursor_us,
            dur_us,
            p.pass_index,
            p.draw_calls,
            p.dispatch_calls,
            p.primitive_count,
            p.gpu_duration_ns,
            p.cpu_encode_ns
        );
        cursor_us = cursor_us.saturating_add(dur_us);
    }
    let _ = write!(
        out,
        "],\"progpuFrameSummary\":{{\"frameIndex\":{},\"viewport\":[{},{}],\"totalGpuDurationNs\":{},\"ownedGpuBytes\":{},\"maxGpuBytes\":{},\"utilizationBps\":{},\"maxOverdraw\":{},\"meanOverdrawMilli\":{},\"commandStreamHash\":\"0x{:016x}\",\"passGraphHash\":\"0x{:016x}\",\"overdrawHash\":\"0x{:016x}\"}}}}",
        capture.frame_index,
        capture.viewport_width,
        capture.viewport_height,
        capture.total_gpu_duration_ns(),
        capture.memory_budget.total_owned_gpu_bytes(),
        capture.memory_budget.max_gpu_bytes,
        capture.memory_budget.utilization_bps,
        stats.max_overdraw,
        stats.mean_overdraw_milli,
        capture.trailer.command_stream_hash,
        capture.trailer.pass_graph_hash,
        capture.trailer.overdraw_hash
    );
    out
}

fn push_json_escaped(out: &mut String, s: &str) {
    for ch in s.chars() {
        match ch {
            '\\' => out.push_str("\\\\"),
            '"' => out.push_str("\\\""),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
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
    max_passes: u32,
    allocated_passes: u32,
}

#[cfg(feature = "gpu")]
impl GpuTimestampProfiler {
    /// Creates a hardware timestamp profiler when `device` supports `TIMESTAMP_QUERY`,
    /// or a zero-allocation inert profiler when hardware timestamp queries are unavailable.
    #[must_use]
    pub fn new(device: &wgpu::Device, max_passes: u32) -> Self {
        let clamped = max_passes.clamp(1, PGFC_MAX_PASSES);
        if !device.features().contains(wgpu::Features::TIMESTAMP_QUERY) {
            return Self {
                query_set: None,
                resolve_buffer: None,
                readback_buffer: None,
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
            max_passes: clamped,
            allocated_passes: 0,
        }
    }

    /// Returns `true` when hardware WebGPU timestamp queries are active on this device.
    #[must_use]
    pub fn is_supported(&self) -> bool {
        self.query_set.is_some()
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
        let _ = device.poll(wgpu::PollType::Wait {
            submission_index: None,
            timeout: None,
        });
        if !matches!(rx.recv(), Ok(Ok(()))) {
            return false;
        }
        let Ok(mapped) = slice.get_mapped_range() else {
            return false;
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
}

/// GPU compute executor for the canonical `FrameOverdrawAccumulate.wgsl` shader.
#[cfg(feature = "gpu")]
pub struct GpuOverdrawHeatmapPipeline {
    pipeline: wgpu::ComputePipeline,
    bind_group_layout: wgpu::BindGroupLayout,
}

#[cfg(feature = "gpu")]
impl GpuOverdrawHeatmapPipeline {
    /// Compiles the canonical `FrameOverdrawAccumulate.wgsl` compute pipeline on `device`.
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
        Self {
            pipeline,
            bind_group_layout,
        }
    }

    /// Encodes the canonical overdraw heatmap compute pass into `encoder`.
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
        let params = FrameOverdrawParams {
            target_width: width,
            target_height: height,
            box_count: boxes.len() as u32,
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

        let box_slice: &[FrameOverdrawBox] = if boxes.is_empty() {
            &[FrameOverdrawBox::default()]
        } else {
            boxes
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
}
