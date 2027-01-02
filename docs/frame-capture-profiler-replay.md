# Deterministic Frame Capture, GPU Profiler & Replay Suite (`PGFC` v1)

ProGPU ships a lightweight, cross-platform frame-graph debugger and deterministic replay suite built directly over ProGPU's batched command stream (`PGS1`) and WebGPU pass encoders across **C#**, **Rust**, and **C++20**—backed by **Lean 4** formal proofs (`ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate`) and a mathematically grounded CI visual regression gate.

---

## Architecture Overview

| Layer | C# (`ProGPU.Backend` / `ProGPU.Scene` / `ProGPU.Compute`) | Rust (`progpu::native_scene`) | C++20 (`ProGPU.Native`) |
|---|---|---|---|
| **Canonical WGSL Overdraw Shader** | `src/ProGPU.Compute/Shaders/FrameOverdrawAccumulate.wgsl` + `ComputeAccelerator.AccumulateFrameOverdraw` | `crate::shaders::FRAME_OVERDRAW_ACCUMULATE` + `GpuOverdrawHeatmapPipeline` | `EmbedShader.cmake` (`FrameOverdrawAccumulateWgsl.generated.hpp`) |
| **WebGPU Timestamp Queries** | `IWebGpuTimestampQueryApi`, `WgpuContext.SupportsTimestampQuery`, `FrameGraphProfiler`, `FrameCaptureWebGpuApi` | `GpuTimestampProfiler` (`wgpu::Features::TIMESTAMP_QUERY`) wired in `NativeEngine` | Optional `wgpuDeviceCreateQuerySet` / `wgpuCommandEncoderResolveQuerySet` + `counted::active_frame_capture_sink` |
| **Overdraw Heatmap & Stats** | `Compositor.FrameProfiler.cs` (`CaptureOverdrawHeatmap`, `RenderOverdrawHeatmapGpu`) | `rasterize_overdraw_grid`, `summarize_overdraw_grid`, `colorize_overdraw_grid_rgba8`, `NativeEngine::render_overdraw_heatmap_gpu` | `progpu::profiler::rasterize_overdraw_grid`, `summarize_overdraw_grid`, `colorize_overdraw_grid_rgba8` |
| **Memory & Latency Budgets** | `FrameMemoryBudgetPolicy`, `FrameCaptureArchive.EvaluateMemoryBudget`, live owned buffer/texture tracking | `FrameMemoryBudgetPolicy`, `evaluate_memory_budget`, `NativeEngine::owned_gpu_memory_snapshot` | `progpu::profiler::evaluate_memory_budget` + `progpu_native_engine_get_gpu_memory_snapshot` + `progpu_native_engine_memory.hpp` |
| **Serializable `PGFC` v1 Replay** | `FrameCaptureArchive.Encode` / `Decode` / `VerifyDeterministicReplay` / `ExportChromeTraceJson` | `encode_pgfc` / `decode_pgfc` / `verify_deterministic_replay` / `export_chrome_trace_json` + `examples/frame_replay_gate.rs` | `encode_pgfc` / `decode_pgfc` / `verify_deterministic_replay` / `export_chrome_trace_json` + 4 additive C ABI exports |
| **Formal Verification** | `formal/ProGpuLean/Interconnected/FrameCaptureProfilerReplayGate.lean` + `Oracle.lean` + `eng/progpu-frame-replay-ci-gate.py` | Live `PROGPU_REQUIRE_LEAN_ORACLE=1` differential test in `lean_formal_tests.rs` | Verified 72B `FrameCaptureOptions` & 136B `FrameCaptureSummary` ABI contracts |

---

## Canonical `PGFC` v1 Wire Format

All three stacks encode and decode **byte-for-byte identical** little-endian, 8-byte aligned binary archives (`magic = 0x43464750` `"PGFC"`, `version = 1`, `endian_marker = 0x01020304`):

1. **Header (`64 bytes`)**: magic, version, endian marker, `flags`, `frame_index`, viewport `(width, height)`, `dpi_scale`, `target_format`, `pass_count`, `label_table_bytes`, `command_stream_bytes`, `overdraw_width`, `overdraw_height`, `total_bytes`.
2. **Pass Records (`pass_count × 64 bytes`)**: `pass_index`, `kind` (`1=Render`, `2=Compute`, `3=Copy`, `4=Mask`, `5=Overdraw`, `6=Present`), `parent_pass_index`, `draw_calls`, `dispatch_calls`, `primitive_count`, `(begin_timestamp_slot, end_timestamp_slot)`, `(gpu_begin_ticks, gpu_end_ticks)`, `gpu_duration_ns`, `cpu_encode_ns`.
3. **Memory Budget Record (`80 bytes`)**: configured limits (`max_gpu_bytes`, `max_staging_bytes`, `suspend_target_bytes`), observed residency (`owned_buffer_bytes`, `owned_texture_bytes`, `staging_upload_bytes`, `peak_gpu_bytes`, `owned_buffer_count`, `owned_texture_count`), `budget_flags`, `utilization_bps`, `timestamp_period_ns`.
4. **Pass Label Table (`align8(label_table_bytes)`)**: packed `[len: u16 LE][utf8 bytes]` per pass, zero-padded to an 8-byte boundary.
5. **Batched Command Stream (`align8(command_stream_bytes)`)**: immutable `PGS1` / `PGPU` command stream bytes for bit-exact replay.
6. **Overdraw Grid (`align8(overdraw_width × overdraw_height)`)**: row-major saturated `u8` overlap depth per pixel matching `FrameOverdrawAccumulate.wgsl` and `OverdrawColorFilter.wgsl`.
7. **Determinism & Formal Attestation Trailer (`64 bytes`)**: FNV-1a 64-bit hashes over `command_stream`, `pass_graph` (topology only—deliberately excluding wall-clock and hardware GPU ticks), `overdraw_grid`, optional `framebuffer`, Lean 4 `text_proof_digest`, Lean 4 `geometry_proof_digest`, `gate_flags`, and whole-archive `archive_checksum` over `[0 .. total_bytes - 8)`.

---

## Additive C ABI Surface (ABI v5)

Defined in `src/ProGPU.Native/include/progpu_native.h` and mirrored into `src/ProGPU.Backend.Native/Generated/NativeContract.g.cs`:

- `progpu_native_frame_capture_options` (72 bytes, `PROGPU_CSHARP_STRUCT: NativeMethods.FrameCaptureOptions`)
- `progpu_native_frame_capture_summary` (136 bytes, `PROGPU_CSHARP_STRUCT: NativeMethods.FrameCaptureSummary`)
- `progpu_native_engine_set_frame_capture_options`
- `progpu_native_engine_get_frame_capture_summary`
- `progpu_native_engine_export_frame_capture`
- `progpu_native_engine_verify_frame_capture_replay`

---

## Lean 4 Formal Proofs & Mathematically Grounded CI Gate

`formal/ProGpuLean/Interconnected/FrameCaptureProfilerReplayGate.lean` proves (with `0 sorry` and `0 custom axioms`):

- `pgfc_archive_six_section_non_overlapping` — zero cross-section aliasing and strict 8-byte alignment.
- `timestamp_query_slot_pairs_disjoint_and_in_bounds` — disjoint `(2*p, 2*p+1)` slots strictly below `2 * maxPasses ≤ 8192`.
- `timestamp_duration_monotone_and_zero_on_inversion` — non-negative monotone nanosecond conversion, zero on tick inversion or zero period.
- `overdraw_accumulate_saturation_and_palette_sound` — saturating `u8` depth `≤ 255` composing into `OverdrawColorFilter.wgsl`'s 6-tier palette (`< 6`).
- `memory_budget_utilization_and_enforcement_sound` — `suspendTarget ≤ maxGpu`, `owned ≤ maxGpu`, and `utilizationBps ≤ 10000`.
- `deterministic_replay_gate_composes_text_and_geometry_proofs` — composes `PGFC` replay verification with ProGPU's Lean 4 text-stack proofs (`TextShapingAtlasRenderPipeline`) and geometry/scene-replay proofs (`SceneReplayMaskHitPipeline`).

### Running the CI Gate Locally

```bash
# 1. Verify Lean 4 proofs & executable Oracle
python3 formal/tools/verify.py --all --base-ref origin/main

# 2. Run Rust <-> Lean 4 live Oracle differential tests
PROGPU_REQUIRE_LEAN_ORACLE=1 cargo test --locked --features gpu --lib lean_oracle_frame_capture_profiler_parity

# 3. Run the three-way C# / C++20 / Rust PGFC replay CI gate & export Chrome Trace JSON
python3 eng/progpu-frame-replay-ci-gate.py --require-lean --trace-out trace.json
```
