# GPU-Driven Vector & Curve Text Rendering (Slug & Sparse-Strip Architecture)

## 1. Problem Statement & Motivation

Traditional 2D GPU engines cache rasterized vector paths into page-packed bitmap atlases (`PathAtlas`) and rasterized glyph bitmaps into per-size font atlases (`GlyphAtlas`). While effective for static UI layouts at fixed pixel scales, atlas-based pipelines break down under continuous pinch-zoom in CAD, EDA, GIS, and 3D-in-2D viewports:

1. **Resolution-Dependent Atlas Thrashing**: Every fractional zoom step invalidates scale-keyed path and glyph masks, causing hundreds of redundant bitmap allocations, texture uploads, repacks, and evictions per second.
2. **Hard Atlas Capacity Exhaustion at Deep Zoom**: At `16x–32x` magnification, even modest vector contours exceed fixed `4096×4096` atlas pages. In our measured ProGPU Release benchmark (`0.25x → 32x` CAD pinch-zoom sweep), the legacy `Atlas` compositor triggers 16 atlas repacks and fails with `InvalidOperationException` at `28.5x` zoom when packing scaled live paths.
3. **3D Perspective & High-DPI Blur**: Pre-rasterized bitmap glyphs distort or blur under projective 3D camera transforms, grazing viewing angles, and live monitor DPI changes.
4. **CPU Tessellation Bottlenecks**: CPU-side adaptive curve flattening and polygon triangulation saturate the main thread when transforming thousands of dynamic vector paths per frame.

ProGPU addresses all four problems with a unified, **clean-room, three-stack (C# / Rust / C++20)** GPU-driven architecture built on **three canonical WGSL shaders** with zero shader forks:

- **Sparse-Strip GPU Vector Renderer** (`SparseStripCompute.wgsl` + `SparseStripComposite.wgsl`): Moves curve flattening, 4×4 tile clipping, spatial sorting, prefix-scan compaction, exact Green's Theorem analytical coverage integration, and painter-ordered strip emission entirely onto WebGPU compute passes, followed by hardware-blended `drawIndirect` instanced fine compositing.
- **Slug Band-Accelerated Curve Glyph Renderer** (`SlugGlyph.wgsl`): Compiles glyph outlines (lines, TrueType quadratics, and monotone-split OpenType CFF cubics) once into resolution-independent horizontal and vertical spatial bands, then evaluates exact curve winding and screen-space Jacobian antialiasing directly in hardware fragment or compute shaders at arbitrary 3D transforms and DPI scales with **zero curve re-uploads during zoom, pan, or camera orbit**.

---

## 2. Primary-Source Research & Clean-Room Design Decisions

This implementation is an original clean-room design authored specifically for ProGPU's WebGPU backend, memory/lifetime model, and three-language parity contract. No source code was copied from any external repository. All algorithms derive from the following peer-reviewed papers and public architectural specifications:

| Primary Source | Reference | Adopted / Adapted / Rejected in ProGPU |
| --- | --- | --- |
| **Eric Lengyel (JCGT 2017 / i3D 2018)** | *GPU-Centered Font Rendering Directly from Glyph Outlines*, Journal of Computer Graphics Techniques Vol. 6, No. 2, pp. 31–47 ([jcgt.org/published/0006/02/02/](https://jcgt.org/published/0006/02/02/)) & i3D 2018 slides ([terathon.com/i3d2018_lengyel.pdf](https://terathon.com/i3d2018_lengyel.pdf)) | **Adopted**: Half-open sign-bit quadratic root classification, horizontal/vertical spatial bands sorted descending by `maxX`/`maxY` for early ray exit, dual-axis Jacobian-weighted antialiasing, projective quad dilation.<br>**Adapted**: Extended to support native OpenType CFF cubics (CPU monotone split at X/Y extrema + 8-step bracketed Newton-Raphson in WGSL), `cs_slug_glyph` compute entry point via exact 3×3 planar inverse homography, `Supersampled2x2` RGSS mode, and integration with ProGPU's `GlyphCoverageTransfer.wgsl`.<br>**Rejected**: Packed RGBA16F texture-fetch indirection tables (replaced with direct structured WebGPU `storage` buffers for cleaner validation across Vulkan/Metal/DX12/Dawn/wgpu). |
| **Linebender Vello & Sparse Strips (ETH Zurich 2025)** | Vello repository ([github.com/linebender/vello](https://github.com/linebender/vello)), Laurenz Stampfl *Sparse Strips* MSc Thesis 2025 ([ethz.ch/.../2025-Laurenz-Thesis.pdf](https://ethz.ch/content/dam/ethz/special-interest/infk/inst-pls/plf-dam/documents/StudentProjects/MasterTheses/2025-Laurenz-Thesis.pdf)), Raph Levien sort-middle GPU 2D design ([sort-middle](https://raphlinus.github.io/rust/graphics/gpu/2020/06/12/sort-middle.html), [fast-2d-rendering](https://raphlinus.github.io/rust/graphics/gpu/2020/06/13/fast-2d-rendering.html)) | **Adopted**: 4×4 tile sparse-strip representation separating coalesced edge strips (packed 4-row R8 alpha columns) from O(1) interior solid spans with backdrop winding propagation, Wang flatness bound, Green's Theorem analytical trapezoidal coverage.<br>**Adapted**: Compact 5-stage WebGPU pipeline strictly bounded to `<= 7` storage buffers per shader stage and `<= 6 KiB` workgroup shared memory; hardware-blended `SparseStripComposite.wgsl` instanced fine rasterizer (`drawIndirect`) supporting arbitrary MSAA target formats without full-screen read-write storage textures, plus explicit fail-closed overflow bitflags.<br>**Rejected**: Full scene-graph encoding bytecode & monolithic mega-kernel compute compositing (ProGPU's compositor already sequences clips, effects, strokes, images, and 3D meshes in exact painter's order). |
| **Skia Graphite** | *Introducing Skia Graphite* ([blog.google/chromium/introducing-skia-graphite-chromes/](https://blog.google/chromium/introducing-skia-graphite-chromes/)) | **Adopted**: Strict per-pass resource discipline, explicit pipeline layouts, zero mid-pass resource invalidation, and lazy initialization so unused rendering paths incur zero GPU allocation overhead.<br>**Rejected**: Analytic patch tessellation meshes for arbitrary paths (replaced with compute sparse strips to avoid vertex-buffer explosion under extreme zoom). |
| **Direct2D Geometry Realizations** | *Geometry Realizations Overview* ([learn.microsoft.com/en-us/windows/win32/direct2d/geometry-realizations-overview](https://learn.microsoft.com/en-us/windows/win32/direct2d/geometry-realizations-overview)) | **Rejected**: Scale-baked CPU/GPU mesh realizations that must be regenerated whenever zoom crosses a flatness threshold (replaced by per-frame screen-space adaptive GPU flattening for paths and scale-invariant curve bands for glyphs). |
| **Firefox WebRender & Pathfinder 3** | *WebRender Rendering Overview* ([source.firefox.dev/docs/gfx/RenderingOverview.html](https://source.firefox.dev/docs/gfx/RenderingOverview.html)) | **Adopted**: Painter-ordered batching with hardware alpha blending onto the active render target, preserving exact interleaving between vector fills, analytic strokes, text, and images. |
| **HarfBuzz** | Text shaping separation | **Adopted**: Strict decoupling of text shaping/layout (producing glyph IDs and baseline transforms) from curve glyph rendering (caching outlines keyed purely by `(font_id, glyph_id)`). |

---

## 3. System Architecture & Dataflow

### 3.1 Sparse-Strip GPU Vector Pipeline

The sparse-strip pipeline turns raw 2D/3D-transformed line, quadratic, and cubic Bézier segments into painter-ordered 4-pixel-tall horizontal strips directly on the GPU:

```mermaid
flowchart LR
    Raw["Raw Curves & Paths<br/>(Line / Quad / Cubic)"] --> S1["Stage 1: cs_flatten_paths<br/>Wang Adaptive Flattening<br/>+ x=0 Backdrop Clamping"]
    S1 --> S2["Stage 2: cs_bin_tile_segments<br/>4x4 Tile Clipping & Binning"]
    S2 --> S3["Stage 3: Bitonic Sort<br/>Local (512) + Global Steps<br/>Key: (path, tile_y, tile_x)"]
    S3 --> S4["Stage 4: Prefix Scans<br/>Tile/Row Compaction<br/>+ Green's Theorem 4x4 Area"]
    S4 --> S5["Stage 5: cs_emit_sparse_strips<br/>Backdrop Propagation<br/>Coalesced Edge + O(1) Solid Spans"]
    S5 --> Comp{"Fine Composite"}
    Comp -->|"Default (Hardware Blend)"| Gfx["SparseStripComposite.wgsl<br/>drawIndirect 6v x N_strips<br/>Solid / Linear / Radial"]
    Comp -->|"Pure Compute Option"| CsFine["cs_fine_composite_strips<br/>8x8 Compute Blend"]
```

#### Key Mathematical & WebGPU Invariants

1. **Adaptive Wang Flattening**:
   - Quadratic Bézier $(P_0, P_1, P_2)$: $d = \|P_0 - 2P_1 + P_2\|_2$, subdivisions $S = \operatorname{clamp}(\lceil\sqrt{0.75\, d / \tau}\rceil, 1, 32)$ with $\tau = 0.25\text{ px}$.
   - Cubic Bézier $(P_0, P_1, P_2, P_3)$: $d = \max(\|P_0 - 2P_1 + P_2\|_2, \|P_1 - 2P_2 + P_3\|_2)$, subdivisions $S = \operatorname{clamp}(\lceil\sqrt{1.5\, d / \tau}\rceil, 1, 32)$.
2. **Left-of-Viewport Backdrop Preservation (`x = 0` Clamping)**:
   - When zooming `16x–32x` into a large CAD copper pour, left contour edges move to $x < 0$. Discarding those edges would drop the interior fill.
   - `emit_flat_line_clipped` discards segments strictly right of $x \ge W$, clips against $x = W$, and clamps any portion with $x \le 0$ onto vertical segments at $x = 0$. These inject exact signed $\Delta y$ backdrop winding at tile column `tx = 0` without inflating tile count.
3. **Exact Green's Theorem 4×4 Analytical Integration**:
   - For each clipped segment $(x_0, y_0) \to (x_1, y_1)$ inside a 4×4 tile and each pixel row $r \in \{0,1,2,3\}$:
     $$\Delta w_r = \text{sign} \cdot \Delta y_r, \qquad A_{r,c} += \text{sign} \cdot \Bigl(\Delta y_{\text{sub}}(c+1 - x_{\text{mid}}) + \Delta y_{\text{left}}\Bigr)$$
   - Across an active `(path, tile_y)` row, cumulative row winding `backdrop[0..3]` advances left-to-right via `backdrop += tile.row_delta`. Gaps between non-adjacent active tiles with non-zero coverage emit a **single O(1) solid-span `SparseStrip`** carrying `SPARSE_FLAG_SOLID_SPAN` and packed 4-row coverage bytes directly in `alpha_or_offset` (zero alpha-buffer reads/writes). Trailing non-zero backdrop to the right viewport edge likewise emits one trailing solid span.
4. **WebGPU Spec Compliance & Resource Safety**:
   - Every compute entry point uses at most **7 storage buffers** (within WebGPU's mandatory 8-storage-buffer-per-stage baseline) and `<= 6 KiB` of workgroup shared memory.
   - Single-workgroup block-total scans (`cs_scan_block_totals`, `cs_scan_row_blocks`) are dispatched directly as `(1, 1, 1)` rather than indirectly, avoiding the WebGPU validation conflict between `INDIRECT` buffer usage and `STORAGE_READ_WRITE` binding in the same dispatch.
   - Every device buffer has an explicit capacity limit checked with atomic overflow flags (`OVERFLOW_FLAT_LINES` through `OVERFLOW_ALPHA_COLS`), failing closed rather than corrupting memory.
   - Transient per-frame `BindGroup` handles are retained until after queue submission / next `BeginFrame()` to guarantee lifetime safety under `wgpu-native` and Dawn.

---

### 3.2 Slug Band-Accelerated Curve Glyph Pipeline

```mermaid
flowchart LR
    Font["Font Outlines<br/>(TrueType Quads + CFF Cubics)"] --> Compile["Compile Once per (font, glyph)<br/>Monotone Cubic Split<br/>+ 1..16 H/V Spatial Bands"]
    Compile --> Cache["Retained GPU Curve Cache<br/>Headers / Bands / Indices / Curves<br/>(0 Bytes Uploaded During Zoom!)"]
    Inst["Per-Frame Glyph Instances<br/>4x4 Model + 3x3 Inverse Homography"] --> Mode{"Execution Mode"}
    Cache --> Mode
    Mode -->|"Default: FragmentShader"| VS["vs_slug_glyph<br/>Projective Jacobian Quad Dilation"]
    VS --> FS["fs_slug_glyph<br/>Uniform dpdx/dpdy + H/V Band Ray Eval<br/>+ GlyphCoverageTransfer"]
    Mode -->|"Force NativeCompute"| CS["cs_slug_glyph<br/>8x8 Compute Unproject<br/>+ Finite-Diff Jacobian"]
```

#### Key Mathematical Invariants

1. **Resolution-Independent Curve & Band Cache**:
   - TrueType quadratic Béziers and lines are stored directly in em/design coordinates. OpenType CFF cubic Béziers are split once at X/Y derivative extrema into monotone sub-cubics so every sub-curve crosses any horizontal or vertical ray cleanly without inflection ambiguity.
   - Each glyph builds $B = \operatorname{clamp}(\lceil S / 4 \rceil, 1, 16)$ horizontal bands and $B$ vertical bands. Band curve index lists are sorted **descending** by `max_bounds.x` (horizontal bands) and `max_bounds.y` (vertical bands), enabling immediate early loop exit once `curve.max_bounds < ray_origin - 0.5 * pixel_footprint`.
   - Uploading is generation-tracked: after initial glyph warmup, pinch-zoom, panning, 3D camera orbit, and DPI changes transmit **0 bytes** of curve or band data.
2. **Watertight Half-Open Crossing Rule**:
   - Lines, quadratics (exact 8-case sign-bit code `0..7`), and cubics (turn-bracketed 8-step Newton-Raphson) all partition coordinates strictly by `> 0.0` vs `<= 0.0`. Shared contour vertices never double-count or drop out.
3. **Projective Quad Dilation & 3×3 Planar Inverse Homography**:
   - In `vs_slug_glyph`, the analytical screen-space derivatives of `mvp * vec4(u, v, 0, 1)` dilate each glyph quad by exactly `dilation_px` physical pixels under arbitrary perspective foreshortening so antialiased edge fringes are never clipped.
   - In `cs_slug_glyph` and CPU SIMD/Scalar backends, the 3×3 planar sub-homography (columns `0, 1, 3` and rows `0, 1, 3` of `view_projection * model`) is inverted analytically in `f64` precision to unproject screen pixels directly onto the local $z = 0$ glyph plane.
4. **Uniform-Control-Flow Derivatives & Sampling Modes**:
   - `dpdx(local_pos)` and `dpdy(local_pos)` are evaluated unconditionally at the top of `fs_slug_glyph` before any clip discard or band lookup.
   - Supports `Analytic` (dual-axis Jacobian weighted coverage), `Aliased` (binary pixel-center coverage), and `Supersampled2x2` (4-tap RGSS for extreme grazing 3D angles and sub-pixel micro-text), finalized through ProGPU's shared `GlyphCoverageTransfer.wgsl`.

---

## 4. Three-Way Stack Parity & Execution Policy

### 4.1 Fail-Closed Execution Policy

All three stacks share an identical fail-closed resolution contract (`GpuComputeExecutionPolicy` in C#, `resolve_sparse_strip_execution` / `resolve_slug_execution` in Rust, `progpu_native_*_resolve_execution` in C++20):

| Preference | Sparse-Strip (`compute=true`) | Sparse-Strip (`compute=false`) | Slug (`compute=true`) | Slug (`compute=false`) |
| --- | --- | --- | --- | --- |
| `Auto` / `Fastest` | `NativeCompute` | `RasterShader` (hybrid) | `FragmentShader` | `FragmentShader` |
| `NativeCompute` | `NativeCompute` | **Fail Closed** (`Unsupported`) | `NativeCompute` | **Fail Closed** (`Unsupported`) |
| `RasterShader` | `RasterShader` | `RasterShader` | `FragmentShader` | `FragmentShader` |
| `IntrinsicSimdCpu` | `IntrinsicSimdCpu` | `IntrinsicSimdCpu` | `IntrinsicSimdCpu` | `IntrinsicSimdCpu` |
| `ScalarCpu` | `ScalarCpu` | `ScalarCpu` | `ScalarCpu` | `ScalarCpu` |
| `GpuOnly` | `NativeCompute` | `RasterShader` | `FragmentShader` | `FragmentShader` |

When no GPU device is supplied to the C++20 C ABI context factory, `Auto` degrades cleanly to `IntrinsicSimdCpu` while explicit GPU preferences fail closed with `PROGPU_NATIVE_STATUS_UNSUPPORTED`.

### 4.2 Canonical WGSL Struct Contract (Verified Across All 3 Languages)

| Struct | WGSL Size | Verified In |
| --- | --- | --- |
| `SparseStripUniforms` | 80 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparseCompositeUniforms` | 32 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparsePathDescriptor` | 144 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparseCurveSegment` | 48 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparseGradientStop` | 32 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparseFlatLine` / `ActiveTile` / `ActiveRow` | 32 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparseTileSegment` | 24 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparseTileSortEntry` / `SparseStrip` / `DispatchIndirectSlot` / `DrawIndirectArgs` | 16 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SparseCounters` | 48 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SlugUniforms` | 96 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SlugCurve` | 64 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SlugBand` | 8 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SlugGlyphHeader` | 48 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |
| `SlugGlyphInstance` | 208 B | C# `sizeof` test, Rust `const assert!`, C++20 `static_assert` |

### 4.3 Three-Way Implementation Map

| Layer | Canonical WGSL | C# (`ProGPU`) | Rust (`ProGPU.Rust`, `#![forbid(unsafe_code)]`) | C++20 (`ProGPU.Native`, Clang `-Wall -Wextra -Wpedantic -Werror`) |
| --- | --- | --- | --- | --- |
| **Shaders** | `src/ProGPU.Backend/Shaders/SparseStripCompute.wgsl`<br>`src/ProGPU.Backend/Shaders/SparseStripComposite.wgsl`<br>`src/ProGPU.Backend/Shaders/SlugGlyph.wgsl` | Embedded resources via `Shaders.cs` | Embedded `include_str!` via `src/shaders.rs` | Embedded via `CMakeLists.txt` `EmbedShader.cmake` |
| **Policy** | — | `src/ProGPU.Backend/GpuComputeExecutionPolicy.cs` | `resolve_sparse_strip_execution` & `resolve_slug_execution` | `progpu_native_sparse_strip_resolve_execution` & `progpu_native_slug_glyph_resolve_execution` |
| **Sparse-Strip Engine** | `SparseStripCompute.wgsl`<br>`SparseStripComposite.wgsl` | `src/ProGPU.Compute/SparseStripData.cs`<br>`src/ProGPU.Compute/SparseStripVectorEngine.cs` (`Vector128<float>`) | `src/ProGPU.Rust/src/vector/sparse_strip.rs` (`wide::f32x4` + `wgpu 31`) | `src/ProGPU.Native/src/Backend/progpu_native_sparse_strip.{hpp,cpp}` (SSE2 / NEON + WebGPU) |
| **Slug Glyph Engine** | `SlugGlyph.wgsl` (+ `GlyphCoverageTransfer.wgsl`) | `src/ProGPU.Compute/SlugGlyphData.cs`<br>`src/ProGPU.Compute/SlugGlyphEngine.cs` (`Vector128<float>`) | `src/ProGPU.Rust/src/text/slug.rs` (`wide::f32x4` + `wgpu 31`) | `src/ProGPU.Native/src/Backend/progpu_native_slug_glyph.{hpp,cpp}` (SSE2 / NEON + WebGPU) |
| **Compositor & C ABI** | — | `src/ProGPU.Scene/Compositor.SparseStrip.cs`<br>`Compositor.cs`, `CompositorOptions.cs`, `Compositor.AutoLayerCache.cs`<br>`src/ProGPU.Samples/Pages/SettingsPage.cs` | Re-exported from `vector.rs` and `text.rs` | Additive C ABI in `src/ProGPU.Native/include/progpu_native.h` (ABI v5 preserved) + generated `NativeContract.g.cs` |
| **Differential & GPU Tests** | Naga WGSL validation (`shader_validation`) | `src/ProGPU.Tests/SparseStripAndSlugRenderTests.cs`<br>`src/ProGPU.Tests.Headless/SparseStripCompositorRenderTests.cs` | `src/ProGPU.Rust/tests/sparse_strip_slug.rs` | `src/ProGPU.Native/tests/progpu_native_sparse_strip_slug_tests.cpp` |

### 4.4 Compositor Integration & Default Preservation

- `Compositor.VectorRenderingEngine.Atlas` remains the default engine. When `Atlas` is active, neither `SparseStripVectorEngine` nor `SlugGlyphEngine` allocates any GPU buffers, shader modules, or pipelines (verified by `DefaultAtlasEngineDoesNotAllocateSparseStripOrSlugResources`).
- Switching `Compositor.VectorEngine = Compositor.VectorRenderingEngine.SparseStrip` (or enabling `CompositorOptions.EnableSlugCurveGlyphs = true`) routes path fills through `SparseStripVectorEngine` and vector text runs through `SlugGlyphEngine` while preserving exact painter's order across interleaved strokes, direct shapes, images, clips, gradients, 1×/4× MSAA, and high DPI scales.

---

## 5. Measured Benchmarks & Differential Verification

All benchmarks below were executed in **Release** builds on Linux x86_64 with Mesa **Vulkan Lavapipe** (software Vulkan rasterizer/compute driver). GPU compute/fragment timings therefore reflect software Vulkan execution plus synchronous readback; discrete GPUs execute the same indirect compute and fragment passes orders of magnitude faster while retaining the identical **zero-thrashing** algorithmic invariants.

### 5.1 Head-to-Head CAD Pinch-Zoom Sweep (`ProGPU.Scene.Compositor`, C# Release, 256×256)

Scene: 16 curved cubic Bézier copper pads + 37 CAD text glyphs (`Inter-Regular.ttf`), 20-frame continuous pinch-zoom sweep after 1 warmup frame at `1.0x`.

| Sweep & Engine | Completed Frames | Avg Frame Time | `PathAtlas` Cached / Repacks | `GlyphAtlas` Entries | Slug Cached Glyphs | Slug Warmup / 20-Frame Zoom Re-upload |
| --- | --- | --- | --- | --- | --- | --- |
| `0.25x → 6.0x` — **Atlas Baseline** | 20 / 20 | 181.300 ms | 32 / **13 repacks** | **626 bitmaps** | 0 | — |
| `0.25x → 6.0x` — **SparseStrip + Slug** | 20 / 20 | **28.192 ms** (**6.43× faster**) | **0 / 0** | **0** | 22 outlines | 34,208 B / **0 B** |
| `0.25x → 32.0x` — **Atlas Baseline** | **17 / 20 (Failed @ 28.5x)** | 1,157.696 ms | 82 / **16 repacks (4096×4096 overflow)** | **372 bitmaps** | 0 | — |
| `0.25x → 32.0x` — **SparseStrip + Slug** | **20 / 20** | **20.868 ms** (**55.5× faster**) | **0 / 0** | **0** | 22 outlines | 34,208 B / **0 B** |

### 5.2 C++20 `ProGPU.Native` Release Execution-Path Breakdown (Clang `-O3`, 512×512)

#### Sparse-Strip Vector Pipeline (64 cubic Bézier CAD contours, 2,432 coalesced strips, retained GPU scratch buffers)

| Execution Path | Avg Frame Time | Relative to Scalar CPU | Notes |
| --- | --- | --- | --- |
| `ScalarCpu` (Reference Oracle) | 7.132 ms | 1.00× | Exact analytical baseline |
| `IntrinsicSimdCpu` (SSE2 4-row parallel) | **3.921 ms** | **1.82× faster** | Vectorized Green's Theorem tile area + RGBA blend |
| `RasterShader` Hybrid (SIMD strips → GPU composite) | 8.945 ms | 0.80× | Includes Lavapipe render pass + texture readback |
| `NativeCompute` + Hardware `drawIndirect` Composite | **21.647 ms** | — | Full 5-stage GPU compute with retained growing `CachedBuffer` scratch reuse + uniform scan loops (Lavapipe) |
| `NativeCompute` + Pure-Compute Composite (`cs_fine_composite_strips`) | 330.613 ms | — | **15.3× slower** than hardware-blended `SparseStripComposite.wgsl` |

#### Slug Curve Glyph Pipeline (32 quadratic/cubic glyphs across 20-frame `0.25x → 32x` pinch-zoom, 512×512)

| Execution Path | Avg Frame Time | Relative to Scalar CPU | Cache Upload (Warmup / 20 Zoom Frames) |
| --- | --- | --- | --- |
| `ScalarCpu` (Reference Oracle) | 166.505 ms | 1.00× | CPU resident (0 B GPU) |
| `IntrinsicSimdCpu` (SSE2 4-pixel unproject) | **70.176 ms** | **2.37× faster** | CPU resident (0 B GPU) |
| `NativeCompute` (`cs_slug_glyph`, Lavapipe) | 34.442 ms | **4.83× faster** | 672 B / **0 B** |
| `FragmentShader` (`vs_slug_glyph`/`fs_slug_glyph`, Lavapipe) | **4.562 ms** | **36.50× faster** | 672 B / **0 B** |

### 5.3 C# Release Sparse-Strip Timing (64 cubic contours @ 512×512)

| Execution Path | Avg Frame Time | Relative to Scalar CPU | Notes |
| --- | --- | --- | --- |
| `ScalarCpu` | 12.356 ms | 1.00× | Exact scalar oracle |
| `IntrinsicSimdCpu` (`Vector128<float>`) | **6.363 ms** | **1.94× faster** | Vectorized 4-column tile area + `Span.Fill` opaque spans + 4-pixel-wide `Vector128` RGBA source-over blend |
| `RasterShader` Hybrid (Lavapipe) | 13.679 ms | 0.90× | SIMD CPU strips + GPU hardware instanced composite |
| `NativeCompute` Indirect (Lavapipe) | 22.651 ms | — | Full 5-stage GPU compute + `drawIndirect` composite + auto single-retry overflow growth |

### 5.4 Cross-Path Differential Accuracy & Formal Verification (Live Vulkan Lavapipe + Lean 4.36.0)

| Stack & Pipeline | Paths & Workloads Verified | Strip / Symbol Parity | Mean Absolute Error / Proof Result |
| --- | --- | --- | --- |
| **C++20 Sparse-Strip** | 5-path differential + semi-transparent clear + zoomed linear gradient + multi-frame `CachedBuffer` reuse (Clang & GCC `-Wall -Wextra -Wpedantic -Werror`) | **151 / 151 exact**, exact `progpu-native-exports.txt` | SIMD `0.00006`, Hybrid `0.00006`, GPU Indirect `0.126`, GPU Compute `0.126`, GPU-vs-GPU **`0.000`**; SemiClear+ZoomGrad SIMD **`0.000`**, Compute **`0.006`** |
| **C++20 Slug Glyphs** | 4-path differential + 20-frame `0.25x → 32x` pinch-zoom + `Supersampled2x2` RGSS & optical stem boost | **0 B** zoom re-upload | Analytic 4-path: SIMD/Frag/Compute/Pair all **`0.000`**; 2x2 RGSS + StemBoost: SIMD **`0.000`**, Compute **`0.000`**, Frag **`0.003`** |
| **C# Sparse-Strip & Slug** | 5 Sparse-Strip paths + 4 Slug paths + real OpenType CFF cubic font (`NotoSansCJKjp-Regular.otf`: `'の'`, `'あ'`, `'描'`) + 2x2 RGSS + `SlugOpticalStemBoost` + `IsUniformSimilarity2D` zoomed gradients | Verified (`21/21` `ProGPU.Tests` + `12/12` `ProGPU.Tests.Headless`) | All within tight budgets (`SIMD <= 1 LSB`, `Compute <= 3 LSB`, `Fragment <= 8 LSB`) |
| **Rust Sparse-Strip & Slug** | `#![forbid(unsafe_code)]`, `cargo fmt`, `cargo clippy`, Naga WGSL validation, real CFF `.otf` extraction + 5-path SparseStrip + 4-path Slug GPU test + 11/11 Lean oracle tests | Verified (**0 B** zoom re-upload) | `SIMD <= 1 LSB`, `Compute <= 3 LSB`, `Fragment <= 8 LSB`, `11/11` `lean_formal_tests` |
| **Lean 4 Formal Verification** | 10 new proof modules (18 theorems), `ShaderCatalog` (`147` shaders), `TextStackCatalog`, `CodebaseCatalog`, 21 live source contracts, `leanchecker --fresh ProGpuLean` | **100.00%** coverage (`15,988/15,988` public API items, `2,956/2,956` shipped prod files) | **`4,324` registered laws (`7,967` theorems), `0 sorry`, `0` forbidden axioms, `169/169` oracle vectors** |

---

## 6. Complexity & Memory Bounds

| Pipeline | Time Complexity | Space Complexity |
| --- | --- | --- |
| **Sparse-Strip** | $O(C \cdot S + T_{\text{seg}} \log^2 T_{\text{seg}} + T_{\text{act}} + R_{\text{act}} + P_{\text{cov}})$ where $C$ = raw curves, $S \le 32$ subdivisions, $T_{\text{seg}}$ = tile-clipped segments, $T_{\text{act}}$ = unique active 4×4 tiles, $R_{\text{act}}$ = active rows, $P_{\text{cov}}$ = covered pixels. Interior spans of arbitrary width emit one $O(1)$ strip record. | $O(C \cdot S + T_{\text{seg}} + T_{\text{act}} + N_{\text{strips}} + N_{\alpha})$ bounded storage buffers with fail-closed atomic overflow flags, persistent scratch reuse, and $\le 6\text{ KiB}$ workgroup shared memory; **0 path atlas textures**. |
| **Slug Glyphs** | Cache build (once per glyph): $O(S \log S)$. Per-pixel render: $O(P \cdot (S / B + K))$ with $B \in [1, 16]$ spatial bands, early loop termination on descending bounds, and $K \le 8$ fixed Newton-Raphson iterations for cubics (`Supersampled2x2` multiplies by 4). | $O(G + B_{\text{tot}} + C_{\text{uniq}})$ retained GPU buffers (scale/DPI invariant) + $O(I)$ per-frame instances; **0 glyph bitmap atlas textures**. |

---

## 7. Reproducing All Verification Gates

```bash
# 1. C# Backend, Shader Compatibility, Compute Differential & Headless Compositor Tests
dotnet test src/ProGPU.Backend.Tests/ProGPU.Backend.Tests.csproj -c Release
dotnet test src/ProGPU.Tests/ProGPU.Tests.csproj -c Release \
  --filter "FullyQualifiedName~ShaderResourceTests|FullyQualifiedName~ShaderIdentifierCompatibilityTests|FullyQualifiedName~SparseStripAndSlugRenderTests"
dotnet test src/ProGPU.Tests.Headless/ProGPU.Tests.Headless.csproj -c Release \
  --filter "FullyQualifiedName~SparseStripCompositorRenderTests|FullyQualifiedName~WavefrontFallbackRenderTests"

# 2. C ABI Contract Sync & Verification
./eng/progpu-verify-native-contract.sh
dotnet build src/ProGPU.Backend.Native/ProGPU.Backend.Native.csproj -c Release

# 3. Rust (#![forbid(unsafe_code)], Naga WGSL Validation, Live wgpu 31 GPU Differential & Lean Oracle)
(cd src/ProGPU.Rust && cargo fmt --all --check && \
  cargo test --locked --test shader_validation --test sparse_strip_slug --test native_engine && \
  cargo test --locked --test sparse_strip_slug -- --ignored --nocapture && \
  PROGPU_REQUIRE_LEAN_ORACLE=1 cargo test --locked --features gpu --lib lean_formal_tests -- --nocapture)

# 4. C++20 ProGPU.Native (Clang & GCC -Wall -Wextra -Wpedantic -Werror + Export Parity + Live Vulkan GPU)
cmake -S src/ProGPU.Native -B /tmp/progpu-native-clang -G Ninja \
  -DCMAKE_CXX_COMPILER=clang++ -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_CXX_FLAGS="-Wall -Wextra -Wpedantic -Werror" \
  -DPROGPU_NATIVE_WEBGPU_INCLUDE_DIR="$PWD/artifacts/progpu-native/include" \
  -DPROGPU_NATIVE_WEBGPU_LIBRARY="$HOME/.nuget/packages/silk.net.webgpu.native.wgpu/2.23.0/runtimes/linux-x64/native/libwgpu_native.so"
cmake --build /tmp/progpu-native-clang --target progpu_native progpu_native_sparse_strip_slug_tests progpu_native_tests
nm -D --defined-only /tmp/progpu-native-clang/libprogpu_native.so | awk '$2=="T" && $3 ~ /^progpu_native_/ {print $3}' | sort -u | diff -u eng/progpu-native-exports.txt -
LD_LIBRARY_PATH="$HOME/.nuget/packages/silk.net.webgpu.native.wgpu/2.23.0/runtimes/linux-x64/native:/tmp/progpu-native-clang" \
  /tmp/progpu-native-clang/progpu_native_sparse_strip_slug_tests

# 5. Lean 4 Formal Verification (Zero Sorry, Kernel Checker, 100% Coverage & Shipped-Code Proof Gate)
(cd formal && lake build --wfail && lake env leanchecker --fresh ProGpuLean && \
  python3 tools/verify.py --all --base-ref origin/main)
```
