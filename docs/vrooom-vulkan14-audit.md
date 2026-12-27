# ProGPU 0.8.0 — Google VROOOM Vulkan 1.4.369 Audit & Dual-Oracle Evidence

- **Tracking Epic**: `wieslawsoltes/ProGPU#594` (`ProGPU-2` `#596`, `ProGPU-4` `#598`, `ProGPU-6` `#600`)
- **Pinned Upstream Revision**: `google/vrooom` commit `cf2c4ab843e73f35e0e6b9fbb77a34255262ed87` (`eng/progpu-native-vrooom.version.json`)
- **ICD Boundary**: Khronos Vulkan Loader ICD v7 (`libvulkan_vrooom.so`, `apiVersion = 1.4.369`, `vendorID = 0x1ae0`, `deviceID = 0x56520001`, `driverName = "VROOOM"`, `conformanceVersion = 0.0.0.0`, `VK_PHYSICAL_DEVICE_TYPE_CPU`)
- **Test Host**: 4-vCPU Linux x86_64 (Ubuntu 24.04), `ci-fast` profile (`VROOOM_THREADS=4`, `VROOOM_SUPER_TILE=32`, `VROOOM_SCREEN_TILE_CACHE_MB=16`, `VROOOM_SHARED_CACHE_MB=16`, `VROOOM_SHARED_CACHE_DISCARD_ON_END=1`, 72.25 MiB driver pool budget)

## 1. Vulkan 1.1–1.4 Promoted Feature Audit (`wgpu#11465`)

| Capability | Vulkan Core Version | VROOOM `cf2c4ab8` Extension String | `wgpu-hal` `87576b72` (`wgpu-native` 0.19) | `wgpu-hal` `31.0.1` (`ProGPU.Rust`) | Live Result on VROOOM (`wgpu` 31) |
|---|---|---|---|---|---|
| Timeline semaphores | Vulkan 1.2 | `VK_KHR_timeline_semaphore` | Extension string only (`wgpu#11465`) | Extension string + core | Active |
| 16-bit storage / `SHADER_F16` | Vulkan 1.1 / 1.2 | `VK_KHR_16bit_storage`, `VK_KHR_shader_float16_int8` | Extension string only (`wgpu#11465`) | Core + extension | `SHADER_F16=true` |
| Descriptor indexing | Vulkan 1.2 | `VK_EXT_descriptor_indexing` | Extension string only (`wgpu#11465`) | Core + extension | `TEXTURE/BUFFER/STORAGE_RESOURCE_BINDING_ARRAY=true` |
| Buffer device address | Vulkan 1.2 | `VK_KHR_buffer_device_address` | Extension string + core | Core + extension | Active |
| Draw indirect count | Vulkan 1.2 | `VK_KHR_draw_indirect_count` | Extension string + core | Core + extension | `MULTI_DRAW_INDIRECT_COUNT=true` |
| Image robustness | Vulkan 1.3 | `VK_EXT_image_robustness` | Extension string only (`wgpu#11465`) | Core + extension | Active |
| Storage write without format | Vulkan 1.0 feature | `shaderStorageImageWriteWithoutFormat` | Feature bit | Feature bit | `BGRA8UNORM_STORAGE=true` |
| Robustness2 (`nullDescriptor`) | Extension | **Not yet implemented in VROOOM 0.1.0** | `robust_image_access = false` | `robust_image_access = false` | Naga software bounds checks active |

The verified `wgpu#11465` patch for pinned `wgpu-hal` `87576b72` (`wgpu-native` `33133da4`) is maintained at [`eng/wgpu-xlib/vrooom-profile/wgpu-vulkan14-promoted-features.patch`](../eng/wgpu-xlib/vrooom-profile/wgpu-vulkan14-promoted-features.patch) (`git apply --check` verified).

### Noncompliant Adapter Gate & Limit Ceiling Findings

1. **`conformanceVersion = 0.0.0.0` Discovery Gate**: `wgpu-hal` hides any non-MoltenVK Vulkan physical device whose `conformanceVersion.major == 0` unless `InstanceFlags::ALLOW_UNDERLYING_NONCOMPLIANT_ADAPTER` is passed.
   - `ProGPU.Rust` (`src/ProGPU.Rust/src/renderer.rs`) sets `InstanceFlags::ALLOW_UNDERLYING_NONCOMPLIANT_ADAPTER` whenever software drivers are allowed while strictly ranking hardware GPUs (`DiscreteGpu > IntegratedGpu > VirtualGpu > Cpu`) above CPU ICDs.
   - `ProGPU.Native` C++ (`src/ProGPU.Native/samples/progpu_native_sample.cpp`) passes `WGPUInstanceFlag_AllowUnderlyingNoncompliantAdapter` in `WGPUInstanceExtras::flags`.
   - Stock Silk.NET `wgpu-native 0.19.4.1` (`33133da4`) predates `WGPUInstanceFlag_AllowUnderlyingNoncompliantAdapter` in `src/conv.rs::map_instance_flags`; Linux C# VROOOM runs therefore use either the Dawn backend (`ProGPU.Backend.Dawn`) or a patched `wgpu-native` runtime.
2. **`maxFragmentCombinedOutputResources = 16` Limit Partitioning**: Although VROOOM 0.1.0 advertises `maxPerStageDescriptorStorageBuffers = 64` and `maxColorAttachments = 8`, its `maxFragmentCombinedOutputResources = 16` causes `wgpu-hal` 31 to expose `max_color_attachments = 5` and `max_storage_buffers_in_fragment_stage = 6` (below `wgpu::Limits::default()`'s `8`/`8`). Callers must pass `progpu::renderer::recommended_device_limits(&adapter)` (`adapter.limits()`).

## 2. Canonical WGSL & Cranelift 0.136 Verification (`W ∈ {4, 16, 64}`)

Executed live via `cargo test --locked --test gpu_rendering vrooom_vulkan14_capabilities_and_canonical_wgsl_audit -- --ignored --exact --nocapture`:

| Configuration | Telemetry Tag | Rust Modules / EPs | Standalone `.wgsl` Compiled / EPs | Compute Pipelines Compiled / Optional Skipped | Cranelift IR Verify Errors | Naga Image-Robustness Cold (1st) | Naga Probe 5 Dispatches Total | Warm Avg / Dispatch | Texture Fetch Fast-Path (`workload-hist`) |
|---|---|---|---|---|---|---|---|---|---|
| VROOOM `release` (`W=64`) | `[Software: Google VROOOM CPU 0.0.0.0]` | 50 / 176 | 62 / 169 | 95 / 16 | N/A | **2.80 ms** | **5.69 ms** | **0.72 ms** | N/A |
| VROOOM `hardened` (`W=4`, `VROOOM_VERIFY_IR=1`) | `[Software: Google VROOOM CPU 0.0.0.0]` | 50 / 176 | 62 / 169 | 95 / 16 | **0** | 5.00 ms | 11.35 ms | 1.59 ms | 100.0% FAST (`94.8% INLINE_JIT`, `5.2% QUAD_FAST`) |
| VROOOM `hardened` (`W=16`, `VROOOM_VERIFY_IR=1`) | `[Software: Google VROOOM CPU 0.0.0.0]` | 50 / 176 | 62 / 169 | 95 / 16 | **0** | 3.36 ms | 6.46 ms | 0.78 ms | 100.0% FAST (`94.8% INLINE_JIT`, `5.2% QUAD_FAST`) |
| VROOOM `hardened` (`W=64`, `VROOOM_VERIFY_IR=1`) | `[Software: Google VROOOM CPU 0.0.0.0]` | 50 / 176 | 62 / 169 | 95 / 16 | **0** | 3.11 ms | 8.95 ms | 1.46 ms | 100.0% FAST (`94.8% INLINE_JIT`, `5.2% QUAD_FAST`) |
| Mesa Lavapipe (`LLVM 20.1.2`) | `[Software: Mesa Lavapipe CPU]` | 50 / 176 | 62 / 169 | 109 / 2 | N/A | 44.45 ms | 47.16 ms | 0.68 ms | N/A |

**Key Takeaways**:
- Zero Cranelift IR verification errors (`VROOOM_VERIFY_IR=1`) across all ProGPU canonical WGSL pipelines at `W=4`, `W=16`, and `W=64`.
- Cold JIT + first dispatch of the 5-tap `textureLoad` Naga image-robustness probe is **15.9× faster** on VROOOM `release` (`2.80 ms`) than Mesa Lavapipe (`44.45 ms`), while steady-state warm dispatches are on par (`0.72 ms` vs `0.68 ms`) with 100% fast-path texture fetches despite `VK_EXT_robustness2` software bounds checks.
- On Mesa Lavapipe, a single `ShapingContractsTests.GpuMyanmarStageReordersPrebaseVowel` test took **2m 15s (135 s)** on this 4-vCPU host due to LLVM compilation of `OpenTypeShaping.wgsl`.

## 3. Dual-Oracle Differential Finding & Zero Tolerance Weakening (`#364`)

Running the full `src/ProGPU.Rust/tests/gpu_rendering.rs` suite on both software Vulkan ICDs confirmed:
- **Exact pass on VROOOM 0.1.0**: `retained_analytic_pixels_and_lifetimes`, `static_dxf_acis_retains_independent_target_placements`, `static_dxf_line_3d_selects_the_receiving_vector_stream`, and `vrooom_vulkan14_capabilities_and_canonical_wgsl_audit`.
- **VROOOM 0.1.0 vs Lavapipe differential**: `batched_path_coverage_matches_independent_samples` and the four retained GPU path outline tests pass 100% on Mesa Lavapipe (`lvp_icd.json`) but report an edge coverage mismatch (`0` vs expected `32` at pixel `(5,2)`) on VROOOM `cf2c4ab8` across all wave widths (`W=4, 16, 64`) and `VROOOM_THREADS=1`.
- Per `#364`, pixel tolerances are **never** weakened; Mesa Lavapipe remains mandatory as the CTS co-oracle alongside VROOOM until upstream `google/vrooom` resolves `PathRasterizer.wgsl` coverage parity and achieves Khronos Vulkan 1.4 CTS certification (`conformanceVersion > 0.0.0.0`).

## 4. Perfetto `.pftrace` & `PGPR` / `VK_KHR_pipeline_binary` Readiness

- Live capture on `hardened/libvulkan_vrooom.so` (`VROOOM_TRACE_FILE`, `VROOOM_TRACE_LEVEL=default`, `VROOOM_STATS=1`) produced a valid Perfetto protobuf trace (`4,233` bytes, `0x0a` `TracePacket` framing) containing `vrooom.api`, `vrooom.cp`, `vrooom.worker`, `vrooom.gpu`, `vrooom.jit`, `CompileGraphicsPipeline`, `CompileComputePipeline`, and `CP::Draw` timelines.
- ProGPU's persistent `PGPR` pipeline records (magic `0x52504750`, 32-byte header keyed by build + adapter identity + target format followed by 16-byte pipeline keys) are structurally complementary to `VK_KHR_pipeline_binary`: `PGPR` drives deterministic startup pipeline prewarming, while `VK_KHR_pipeline_binary` (once VROOOM's persistent on-disk shader cache lands) backs each prewarmed pipeline key with cached Cranelift machine code.
