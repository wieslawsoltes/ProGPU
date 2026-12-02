# Native direct path GPU consumer

Implementation increment only; source formatting, without builds, tests, fixtures,
shader execution, browser runs or performance qualification.

`NativeDirectRenderer::render_paths` consumes the actual owned
`NativeDirectPathInput` and `NativeDirectPathCache` directly. Descriptor-prefix
admission and group-cache lookup precede raw source compilation; older prefixes
ignore the supplied draw state. Empty frames still retain their clear/group work
and actual path atlas. No retained-scene owner or substitute path draw is created.

Cold coverage uses the existing original native raster-plan engine: canonical
ordinary, single-path, line/cubic, Boolean and signed-winding phases; exact aligned
storage ranges; original split command-buffer ordering; and buffer-to-R8-atlas
copies. The final canonical Vector pipeline receives the actual atlas sampler,
original indexed quads, full 256-byte brush records and frame uniforms. Its white
sentinel remains an independent owned texture for the shared analytic material
state, rather than occupying or rewriting a path atlas pixel.

Warm reuse requires the CPU source revision/DPI contract, actual raster owner,
completed atlas receipt and live atlas generation. Geometry-family interference
forces the separate vertex/index upload while preserving completed coverage.
Opacity changes publish new immutable brush storage. The shared analytic material
owner is updated for subsequent direct draws. A new path draw invalidates only the
ordinary geometry GPU payload, preserving its independent retained CPU source.
All coverage, material, frame and texture owners survive queue completion. Cache
receipts are committed only after the combined coverage/content/group submission.

Public `NativeDirectPathRenderMetrics` separates actual raster count, atlas size
and generation, path uploads, compute passes and CPU payload hits from common
frame/group counters. Actual cold atlas allocations are reported: immutable Rust
candidates may allocate a new generation where the original mutable native atlas
reuses storage. The shared direct frame preparer controls frame uniform uploads.
No pixel/provider/application parity or warm performance claim follows this port.

Original ProGPU-owned source SHA-256:

| Source (relative to `src/ProGPU.Native/src/Backend/`) | SHA-256 |
| --- | --- |
| `progpu_native_path_execution.cpp` | `98ea51e80ad1e816396dad9e6c7baf0bd57cb62a086801f7676633c95168d6b5` |
| `progpu_native_path_text_resources.cpp` | `85dd78f7fa95fdca3f52ea01029e98a43a1845aba45eb35bfe493873f9d87989` |
| `progpu_native_path_dispatch.hpp` | `174f60c2fe445d42e8ffda38a8a11ed5d20c2c3577bee448041ff00fa3cceb6d` |
| `progpu_native_path_boolean_gpu.hpp` | `c1a35d79fc18b1a7391aadb3120409f6464ed5b8425ac850a2542659e7453652` |
