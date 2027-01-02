# Deterministic Frame Capture, GPU Profiler & Replay Suite (`PGFC` v1)

ProGPU ships a lightweight, cross-platform frame-graph debugger and deterministic replay suite built directly over ProGPU's batched command stream (`PGS1`) and WebGPU pass encoders across **C#**, **Rust**, and **C++20**—backed by **Lean 4** formal proofs (`ProGpuLean.Interconnected.FrameCaptureProfilerReplayGate`) and a mathematically grounded CI visual regression gate.

---

## Architecture Overview

| Layer | C# (`ProGPU.Backend` / `ProGPU.Scene` / `ProGPU.Compute` / `ProGPU.Backend.Native`) | Rust (`progpu::native_scene` / `progpu-native`) | C++20 (`ProGPU.Native`) |
|---|---|---|---|
| **Canonical WGSL Overdraw Shader** | `src/ProGPU.Compute/Shaders/FrameOverdrawAccumulate.wgsl` + `ComputeAccelerator.AccumulateFrameOverdraw` / `AccumulateFrameOverdrawWithSummary` / `RenderOverdrawHeatmapViaColorFilter` | `crate::shaders::FRAME_OVERDRAW_ACCUMULATE` + `GpuOverdrawHeatmapPipeline` + `render_overdraw_heatmap_via_color_filter_gpu` | `EmbedShader.cmake` (`FrameOverdrawAccumulateWgsl.generated.hpp`) + lazy GPU compute pipeline in `progpu_native_engine` |
| **WebGPU Timestamp Queries** | `IWebGpuTimestampQueryApi`, `WgpuContext.SupportsTimestampQuery`, `FrameGraphProfiler`, capability-preserving `FrameCaptureWebGpuApi.Create`, automatic `Compositor` frame hooks | `GpuTimestampProfiler` (`wgpu::Features::TIMESTAMP_QUERY`) instrumented across render, compute, blur, shadow, and copy passes in `NativeEngine` | Optional `wgpuDeviceHasFeature` + `wgpuDeviceCreateQuerySet` / `wgpuCommandEncoderResolveQuerySet` (guarded for Desktop Dawn, Browser Bridge, and `emdawnwebgpu`), synchronous resolve/map/readback, `counted::active_frame_capture_sink` |
| **Overdraw Heatmap & Stats** | `Compositor.FrameProfiler.cs` (`CaptureOverdrawHeatmap`, `RenderOverdrawHeatmapGpu`, `ComputeTextureFramebufferHash`, `VerifyFrameCaptureReplay`) | `rasterize_overdraw_grid`, `summarize_overdraw_grid`, `colorize_overdraw_grid_rgba8`, 10-family `extract_pgs1_overdraw_boxes`, `NativeEngine::render_overdraw_heatmap_gpu`, `compute_texture_framebuffer_hash` | `progpu::profiler::rasterize_overdraw_grid`, `summarize_overdraw_grid`, `colorize_overdraw_grid_rgba8`, `progpu_native_engine_export_frame_capture_overdraw_rgba8` |
| **Memory & Latency Budgets** | `FrameMemoryBudgetPolicy`, `FrameCaptureArchive.EvaluateMemoryBudget`, live owned buffer/texture tracking + `Compositor` atlas/scratch accounting | `FrameMemoryBudgetPolicy`, `evaluate_memory_budget`, `NativeEngine::owned_gpu_memory_snapshot` (including atlases and scratch surfaces) | `progpu::profiler::evaluate_memory_budget` + `progpu_native_engine_get_gpu_memory_snapshot` + `progpu_native_engine_memory.hpp` (verified by `progpu-verify-native-memory-inventory.py`) |
| **Serializable `PGFC` v1 Replay & Chrome Trace** | `FrameCaptureArchive.Encode` / `Decode` / `VerifyDeterministicReplay` / `ExportChromeTraceJson`, plus `NativeCompositor` wrappers for all 7 native exports | `encode_pgfc` / `decode_pgfc` / `verify_deterministic_replay` / `export_chrome_trace_json`, `NativeEngine::replay_frame_capture_pgfc`, `examples/frame_replay_gate.rs` (`emit-canonical`, `capture-pgs1`, `verify-replay`, `inspect`), and safe `progpu-native` FFI crate | `encode_pgfc` / `decode_pgfc` / `verify_deterministic_replay` / `export_chrome_trace_json` + unified capture hooks across `render_scene`, `render_scene_borrowed`, and `submit_scene_stream` + 7 additive C ABI exports |
| **Formal Verification** | `formal/ProGpuLean/Interconnected/FrameCaptureProfilerReplayGate.lean` + `Oracle.lean` + `eng/progpu-frame-replay-ci-gate.py` | Live `PROGPU_REQUIRE_LEAN_ORACLE=1` differential tests in `lean_formal_tests.rs` | `AbiLayout.layoutStruct`-verified 72B `FrameCaptureOptions` & 136B `FrameCaptureSummary` ABI contracts (`NativeCoreCApi.lean`, `ManagedNativeContractApi.lean`) |

---

## Canonical `PGFC` v1 Wire Format (7 Sections)

All three stacks encode and decode **byte-for-byte identical** little-endian, 8-byte aligned binary archives (`magic = 0x43464750` `"PGFC"`, `version = 1`, `endian_marker = 0x01020304`):

1. **Header (`64 bytes`)**: magic, version, endian marker, `flags`, `frame_index`, viewport `(width, height)`, `dpi_scale`, `target_format`, `pass_count`, `label_table_bytes`, `command_stream_bytes`, `overdraw_width`, `overdraw_height`, `total_bytes`.
2. **Pass Records (`pass_count × 64 bytes`)**: `pass_index`, `kind` (`1=Render`, `2=Compute`, `3=Copy`, `4=Mask`, `5=Overdraw`, `6=Present`), `parent_pass_index`, `draw_calls`, `dispatch_calls`, `primitive_count`, `(begin_timestamp_slot, end_timestamp_slot)`, `(gpu_begin_ticks, gpu_end_ticks)`, `gpu_duration_ns`, `cpu_encode_ns`. Up to `4096` logical passes; up to **`2048` hardware-timestamped passes (`4096` query slots)** per WebGPU §11.1 `GPUQuerySet` limits.
3. **Memory Budget Record (`80 bytes`)**: configured limits (`max_gpu_bytes`, `max_staging_bytes`, `suspend_target_bytes`), observed residency (`owned_buffer_bytes`, `owned_texture_bytes`, `staging_upload_bytes`, `peak_gpu_bytes`, `owned_buffer_count`, `owned_texture_count`), `budget_flags`, `utilization_bps` (exact overflow-free 128-bit basis points), `timestamp_period_ns`.
4. **Pass Label Table (`align8(label_table_bytes)`)**: packed `[len: u16 LE][strict UTF-8 bytes]` per pass, zero-padded to an 8-byte boundary (non-zero padding or invalid UTF-8 is rejected on decode).
5. **Batched Command Stream (`align8(command_stream_bytes)`)**: immutable `PGS1` / `PGPU` command stream bytes for bit-exact replay, zero-padded to an 8-byte boundary.
6. **Overdraw Grid (`align8(overdraw_width × overdraw_height)`)**: row-major saturated `u8` overlap depth per pixel matching `FrameOverdrawAccumulate.wgsl` and `OverdrawColorFilter.wgsl`, zero-padded to an 8-byte boundary.
7. **Determinism & Formal Attestation Trailer (`64 bytes`)**: FNV-1a 64-bit hashes over `command_stream`, `pass_graph` (topology only—deliberately excluding wall-clock and hardware GPU ticks), `overdraw_grid`, optional `framebuffer` (fail-closed if baseline is non-zero and replay drops to `0`), Lean 4 `text_proof_digest`, Lean 4 `geometry_proof_digest`, `gate_flags`, and whole-archive `archive_checksum` over `[0 .. total_bytes - 8)`. Replay verification recomputes live payload hashes directly rather than trusting unverified in-memory trailers.

### Chrome Trace JSON Export

`ExportChromeTraceJson` / `export_chrome_trace_json` emits RFC 8259-compliant JSON loadable in `chrome://tracing` and Perfetto UI:
- Duration events (`"ph": "X"`) for each pass on render (`tid: 1`) and compute/overdraw (`tid: 2`) tracks, aligned to hardware timestamp ticks when available.
- A `"ProGPU Memory"` counter track (`"ph": "C"`, `tid: 3`) recording `ownedGpuBytes`, `stagingUploadBytes`, `peakGpuBytes`, and `utilizationBps`.
- A `"progpuFrameSummary"` metadata block carrying viewport, GPU duration, memory budget utilization, overdraw stats, and deterministic/formal attestation hashes.

---

## Additive C ABI Surface (ABI v5), Managed Wrappers & Rust FFI

Defined in `src/ProGPU.Native/include/progpu_native.h`, exported from `eng/progpu-native{,-dawn}-exports.txt`, mirrored into `src/ProGPU.Backend.Native/Generated/NativeContract.g.cs`, wrapped by `NativeCompositor` (`ProGPU.Backend.Native`), and bound safely in `bindings/rust/progpu-native`:

- `progpu_native_frame_capture_options` (72 bytes, 8-byte aligned, `PROGPU_CSHARP_STRUCT: NativeMethods.FrameCaptureOptions`)
- `progpu_native_frame_capture_summary` (136 bytes, 8-byte aligned, `PROGPU_CSHARP_STRUCT: NativeMethods.FrameCaptureSummary`)
- `progpu_native_engine_set_frame_capture_options` (`NativeCompositor.SetFrameCaptureOptions`, `NativeEngine::set_frame_capture_options`)
- `progpu_native_engine_get_frame_capture_summary` (`NativeCompositor.GetFrameCaptureSummary`, `NativeEngine::get_frame_capture_summary`)
- `progpu_native_engine_export_frame_capture` (`NativeCompositor.ExportFrameCapture`, `NativeEngine::export_frame_capture`)
- `progpu_native_engine_verify_frame_capture_replay` (`NativeCompositor.VerifyFrameCaptureReplay`, `NativeEngine::verify_frame_capture_replay`)
- `progpu_native_engine_replay_frame_capture` (`NativeCompositor.ReplayFrameCapture`, `NativeEngine::replay_frame_capture`)
- `progpu_native_engine_export_frame_capture_chrome_trace` (`NativeCompositor.ExportFrameCaptureChromeTrace`, `NativeEngine::export_frame_capture_chrome_trace`)
- `progpu_native_engine_export_frame_capture_overdraw_rgba8` (`NativeCompositor.ExportFrameCaptureOverdrawRgba8`, `NativeEngine::export_frame_capture_overdraw_rgba8`)

---

## Lean 4 Formal Proofs & Mathematically Grounded CI Gate

`formal/ProGpuLean/Interconnected/FrameCaptureProfilerReplayGate.lean` (plus `AbiLayout.layoutStruct` proofs in `NativeCoreCApi.lean` and `ManagedNativeContractApi.lean`) proves with `0 sorry` and `0 custom axioms`:

- `pgfc_archive_six_section_non_overlapping` — proves zero cross-section aliasing, exact `pgfcArchiveTotalBytes` layout, and strict 8-byte alignment across all 7 `PGFC` v1 sections.
- `timestamp_query_slot_pairs_disjoint_and_in_bounds` — proves disjoint `(2*p, 2*p+1)` slots strictly below `2 * maxPasses ≤ 4096` (`pgfcMaxTimestampedPasses = 2048`).
- `timestamp_duration_monotone_and_zero_on_inversion` — proves non-negative monotone rational nanosecond conversion (`periodNum / periodDen`), zero on tick inversion or zero period numerator/denominator.
- `overdraw_accumulate_saturation_and_palette_sound` — proves saturating `u8` depth `≤ 255`, closure into `OverdrawColorFilter.wgsl`'s 6-tier palette (`< 6`), safe `clipRange` bounds, and 64-bit `fnv1aStep` closure.
- `memory_budget_utilization_and_enforcement_sound` — proves `suspendTarget ≤ maxGpu`, `owned ≤ maxGpu`, and `utilizationBps ≤ 10000`.
- `replay_gate_reflexive_transitive_and_fail_closed` — proves reflexivity, transitivity, and fail-closed rejection when baseline non-zero `framebufferHash` drops to `0` or formal proof digests are missing (`0`).
- `deterministic_replay_gate_composes_text_and_geometry_proofs` — composes `PGFC` replay verification with ProGPU's Lean 4 text-stack proofs (`TextShapingAtlasRenderPipeline`) and geometry/scene-replay proofs (`SceneReplayMaskHitPipeline`).

### Running the CI Gate Locally

```bash
# 1. Verify Lean 4 proofs, ABI struct layouts, & executable Oracle
python3 formal/tools/verify.py --all --base-ref origin/main

# 2. Run Rust <-> Lean 4 live Oracle differential tests
PROGPU_REQUIRE_LEAN_ORACLE=1 cargo test --locked --features gpu --lib lean_oracle_frame_capture_profiler_parity

# 3. Verify native contracts & GPU memory inventory guard
./eng/progpu-verify-native-contract.sh
python3 eng/progpu-verify-native-memory-inventory.py

# 4. Run the three-way C# / C++20 / Rust PGFC replay CI gate & export Chrome Trace JSON
python3 eng/progpu-frame-replay-ci-gate.py --run-lean-audit --require-lean --trace-out trace.json
```
