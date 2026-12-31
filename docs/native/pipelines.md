# Pipelines of the native engine: a census

This is the census of issue #464, part (a) of proposal 1 of #462 ("pipelines made ahead of their
first draw"). It lists the shader modules and pipelines the engine creates, when it creates them,
what they cost on Metal through wgpu-native, and which of them sample a texture. The rest of
proposal 1 (#465 keys and the record, #466 the prewarm, #467 the driver's cache) is designed from it.

## How it was measured

- The engine counts what it creates in the frame counters of #463, and with
  `PROGPU_NATIVE_PIPELINE_TRACE` set to a file name it also appends one line per shader module and
  pipeline to that file: kind, label, creating thread, frames published so far, phase, time in
  nanoseconds, and whether the WGSL samples or loads a texture. The phase is `engine_create` (made by
  `progpu_native_engine_create`), `frame` (made inside a render call, on first use) or `between`
  (made by another call). Without the variable nothing is written.
- Each scenario ran as its own application bundle, so that it had a Metal shader cache of its own.
  Cold: that cache deleted before the run. Warm: the run after it. Three cold and three warm runs;
  the numbers are medians. macOS 26.6, Apple M3 Pro, Metal through the pinned wgpu-native.
- Scenarios:
  - `progpu_native_engine_create` alone.
  - The first 120 frames of a scene of 1,600 rounded rectangles.
  - The native GPU test suite (`progpu_native_direct2d_webgpu_tests`): every family of draw the
    tests reach, on 36 engines in one process. It stands in for an application until the FerroUI
    rows below are measured.
  - FerroUI's control catalog and hello world on the ProGPU backend (FerroUI PR 564): to be
    measured with the FerroUI side (FerroUI #1544) and added here.

## What `progpu_native_engine_create` makes

| What | Phase | Cold | Warm |
| --- | --- | ---: | ---: |
| `progpu_native_engine_create`, the whole call | | 463 ms | 8.3 ms |
| Shader module `Vector.wgsl` | engine_create | 6.5 ms | 6.0 ms |
| Render pipeline "solid rectangle" | engine_create | 472 ms | 2.7 ms |

The engine makes one pipeline eagerly. Every other pipeline is made on first use, inside the frame
that first draws with it.

## The first frame

The scene of rounded rectangles draws with the analytic primitive pipeline, which the first frame
creates:

| | Cold | Warm |
| --- | ---: | ---: |
| First frame | 484 ms | 3.5 ms |
| of it, creating the analytic primitive pipeline | 483 ms (99.7 %) | 2.2 ms (62 %) |
| Frames 2 to 120 creating a pipeline | none | none |

## Every pipeline the test suite reached

Times are of the first creation in a process ("first"), cold and warm, and of the later creations of
the same pipeline by other engines of the same process ("again"). Count is the creations in one run.
"Samples" and "loads" are whether the WGSL of the pipeline's modules samples or loads a texture.
All are made on first use (phase `frame`), except the solid rectangle pipeline.

| Kind | Pipeline | Samples | Loads | Count | First, cold | First, warm | Again |
| --- | --- | :---: | :---: | ---: | ---: | ---: | ---: |
| render | analytic primitive | yes | yes | 32 | 492 ms | 2.2 ms | 2.3 ms |
| render | solid rectangle (eager) | yes | yes | 36 | 453 ms | 2.7 ms | 2.4 ms |
| render | retained brush opacity-mask | yes | yes | 7 | 324 ms | 5.9 ms | 2.5 ms |
| render | per-draw masked vector | yes | yes | 4 | 296 ms | 2.3 ms | 2.8 ms |
| render | retained image | yes | yes | 26 | 221 ms | 1.1 ms | 0.7 ms |
| render | retained masked image | yes | yes | 3 | 163 ms | 1.5 ms | 0.7 ms |
| render | fixed group-blend | yes | yes | 21 | 151 ms | 1.3 ms | 1.0 ms |
| render | masked premultiplied group composite | yes | yes | 7 | 146 ms | 0.9 ms | 0.8 ms |
| render | retained 3D mesh | yes | no | 1 | 145 ms | 1.5 ms | |
| render | retained masked color-matrix image | yes | yes | 3 | 140 ms | 1.0 ms | 0.4 ms |
| render | retained image color-matrix | yes | yes | 3 | 133 ms | 0.9 ms | 0.5 ms |
| compute | cubic path raster | no | no | 2 | 122 ms | 2.4 ms | 0.6 ms |
| render | positioned glyph | yes | no | 2 | 121 ms | 0.9 ms | 0.5 ms |
| compute | ordinary path raster | no | no | 2 | 108 ms | 0.7 ms | 0.5 ms |
| render | RGB glyph fragment raster | no | no | 1 | 104 ms | 0.8 ms | |
| compute | single path raster | no | no | 2 | 103 ms | 1.3 ms | 0.5 ms |
| compute | RGB glyph compute raster | no | no | 1 | 98 ms | 0.6 ms | |
| render | straight-alpha masked image | yes | yes | 3 | 98 ms | 0.8 ms | 0.5 ms |
| render | destination-aware blend | no | yes | 1 | 97 ms | 1.4 ms | |
| render | premultiplied group composite | yes | yes | 29 | 88 ms | 1.1 ms | 0.7 ms |
| compute | linear path raster | no | no | 6 | 77 ms | 0.6 ms | 0.6 ms |
| render | RGB glyph composite, 9 variants (3 channels by plain, masked, mask chain) | yes | yes | 18 | 35 to 70 ms each | 0.3 to 1.3 ms | 0.2 to 0.4 ms |
| compute | horizontal Gaussian group effect | no | yes | 1 | 65 ms | 0.8 ms | |
| compute | glyph raster | no | no | 2 | 62 ms | 0.5 ms | 0.3 ms |
| render | WPF bytecode effect (one per effect program) | yes | no | 133 | 56 ms | 0.4 ms | 0.2 ms |
| compute | vertical Gaussian group effect | no | yes | 1 | 42 ms | 0.3 ms | |
| render | retained clip path | yes | yes | 6 | 41 ms | 0.2 ms | 0.3 ms |
| render | shared sampled-mask composition | yes | yes | 3 | 40 ms | 0.9 ms | 0.4 ms |
| compute | drop-shadow group effect | no | yes | 1 | 33 ms | 0.4 ms | |
| render | retained clip composition | yes | yes | 6 | 26 ms | 0.1 ms | 0.1 ms |
| render | target-storage clear replace | no | no | 3 | 24 ms | 0.3 ms | 0.1 ms |

Shader modules (the WGSL translated to the backend's language by wgpu, on the CPU; Metal's cache does
not cover this step, so cold and warm are alike):

| Module | Count | First | Again |
| --- | ---: | ---: | ---: |
| `Vector.wgsl` | 36 | 5.7 ms | 7.5 ms |
| `PathRasterizer.wgsl` | 7 | 2.0 ms | 3.3 ms |
| `Native3D.wgsl` | 1 | 1.7 ms | |
| `Texture.wgsl` | 52 | 1.5 ms | 1.7 ms |
| `Text.wgsl`, `GlyphRasterizer.wgsl`, RGB glyph raster and composite, `AdvancedBlend.wgsl` | 2 each | 0.7 to 1.1 ms | 0.5 to 0.9 ms |
| `GaussianBlurHorizontal.wgsl`, `GaussianBlurVertical.wgsl`, `ClipCompose.wgsl`, `GroupDropShadowCompose.wgsl`, the clear shader | 1 to 6 | 0.1 to 0.6 ms | 0.1 to 0.5 ms |
| WPF `ps_2_0` effect programs | 133 | 0.25 ms | 0.17 ms |

In the cold run of the suite the creations took 7.8 s in all, and 1.0 s warm.

Creation sites the suite did not reach, which a census of an application will add: the mask chain
of `progpu_native_semantic_mask_chain_pipeline.cpp`, the glyph paint of
`progpu_native_semantic_glyph_paint.cpp`, the image blur and image effect of the semantic image
resources, the layer effects of #458 (`progpu_native_layer_effects.cpp`) and the three pipelines of
GPU hit testing.

## The five most costly

Cold, first creation in a process: analytic primitive (492 ms), solid rectangle (453 ms), retained
brush opacity-mask (324 ms), per-draw masked vector (296 ms), retained image (221 ms). Warm, none of
them takes more than 6 ms.

## What this says for proposal 1

- **Cold is the cost.** With Metal's cache warm, a pipeline takes 0.1 to 6 ms; cold it takes 24 to
  492 ms, and a first frame that draws one new kind of content waits that long. The first start of an
  application, or its first start after an update of the engine or the driver, is the cold case.
- **Almost everything is made on first use.** One pipeline is made by `progpu_native_engine_create`;
  the 30 others that the suite reached are made inside the frame that first needs them. A record of
  what a host used (#465) and their creation on a worker thread before the first frame (#466) moves
  all of them off the frame.
- **Engines do not share pipelines.** Each engine of a process makes its own copy of every pipeline
  and shader module (36 solid rectangle pipelines, 52 `Texture.wgsl` modules in the suite). Warm,
  each copy still costs 0.1 to 3 ms of pipeline and 1.5 to 7.5 ms of WGSL translation for
  `Vector.wgsl`. A cache of the device, shared by the engines on it, would remove the copies.
- **The WGSL translation is not cached by the driver.** It runs on every creation, cold or warm.
  It is a CPU cost that a prewarm on a worker thread also takes off the first frame, and that shaders
  compiled when the host is built (#467) would remove.

## Pipelines that sample a texture

Graphite could not make these from a key, because their pipeline depended on the texture. In this
engine, none of them depends on a texture that a draw brings:

- The bind group layouts are fixed per pipeline family: a filtering sampler with a `Float` texture
  for images, groups, clips, masks, text and 3D; `UnfilterableFloat` textures where the shader loads
  texels (layer effects, the RGB glyph composite, the destination-aware blend, the image blur, which
  also takes a non-filtering sampler).
- The colour target format is the engine's target format, or a format fixed by the family (`R8Unorm`
  for clip and path coverage, `R32Float` for floating coverage, `RGBA8Unorm` for the RGB glyph
  raster).
- No pipeline uses multisampling.

So a key of the family, the target format and the few state variants (blend, write channels, mask
kind, effect kind) identifies every pipeline that samples a texture, and the engine can make it
before any texture exists. The one exception is the WPF bytecode effect pipeline, which is made from
the effect's own program: its key is the program, and a record can name it only by the program's
hash, which the host must supply again.

## Keys and the record (#465)

Every pipeline the engine creates is now named by a key before it is made
(`src/Backend/progpu_native_pipeline_key.hpp`, `progpu_native_pipeline_cache.hpp`):

- **The key** is 24 bytes: the family (one of 31, one per kind of pipeline the engine makes), the
  variant within the family, the colour format the pipeline writes, and for the two families whose
  pipelines come from a program the host supplies (WPF shader effects and layer effect programs) the
  hash of that program.
- **The variant** is a stable 32-bit hash of what the descriptor selects: its label, entry points,
  vertex layout, primitive state, depth state, and its targets with their formats, blend and write
  channels. It holds no handle, so it is the same in every run of the same build. Within one family
  it tells apart, for example, the blend modes, masked or not, and the write channels of the
  fixed group blends, the 9 pipelines of retained 3D, and the 9 RGB glyph composites.
- **The cache.** Each request goes through the engine's cache. It notes the key the first time it
  is used, and it keeps the pipelines of the fixed families. A second request of the same key gets
  the kept pipeline (`reused_pipelines`).
  - Each kept pipeline also has a fingerprint, the same hash with its shader modules included. A
    request whose key matches but whose fingerprint does not counts as a key mismatch: the pipeline
    is made again and not reused. The native GPU suite runs with no mismatch: 92 keys on its main
    engine, and its test requires zero.
  - Pipelines of the program families are noted in the record but not kept by the cache: their
    owners already keep them within a budget of their own.
  - Compute pipelines are noted and made; their owners keep them.
- **Unchanged creation.** With the keys in place the suite creates the same pipelines and shader
  modules as before, the same number of each, in the same frames. The one extra solid rectangle
  pipeline and `Vector.wgsl` module in the suite come from the second engine that the test of the
  record creates. Engine creation and the first frame take the same time as before:

  | | Cold | Warm |
  | --- | ---: | ---: |
  | `progpu_native_engine_create` | 473 to 579 ms | 8.5 to 8.9 ms |
  | First frame of the rounded rectangles | 481 to 503 ms | 3.4 to 4.0 ms |

- **The record** (`progpu_native_engine_write_pipeline_record` and `_read_pipeline_record` in C;
  `pipelines::pipeline_record` and `pipelines::set_pipeline_record` in Rust):
  - It is the keys in their order of first use, after a 32-byte header.
  - The header names:
    - the format version and the key layout version;
    - the build, a hash of every shader source of the engine and of `PROGPU_NATIVE_ABI_VERSION`;
    - the adapter, a hash of the device's limits (the pinned wgpu-native cannot name the adapter of
      a device);
    - the target format.
  - A record whose header does not match, or that is truncated or malformed, is ignored without an
    error. Keys of families the build does not have are skipped.
  - The engine stores the keys it reads; #466 makes them.
  - The engine does no file I/O.
- **Pipelines that sample a texture** have keys like any other. Their layouts depend only on the
  family and the target format, so the key names each of them before any texture exists.

## Sharing across the engines of one device

Engines do not share pipelines or shader modules today. The numbers above give what sharing would
save:

- **Warm, a second engine pays its own creation:** 8.5 ms at `progpu_native_engine_create`
  (`Vector.wgsl` 6 ms, the solid rectangle pipeline 2.7 ms). After that it pays 0.1 to 3 ms for each
  pipeline it first uses, and 0.2 to 7.5 ms for each shader module.
- **Cold, sharing saves nothing more:** the driver's cache is per process. A second engine in the
  same process gets warm-cost creations even when the first engine's were cold, because the first
  engine filled the driver's cache (the "again" column).
- **In a host such as FerroUI**, one engine serves a window, and nested pictures already borrow
  their parent's pipelines. So sharing pays only for a host with several windows or targets on one
  device: about 10 to 30 ms of each further window's first frames, most of it WGSL translation.

Decision: sharing goes into #466, not #465.

- The prewarm of #466 needs a store at the level of the device: it holds its own reference to the
  device and makes pipelines on a worker thread while engines are created and render. Shared
  pipelines and shader modules for the engines of one device are that same store. It is keyed by the
  keys of #465 and holds the shader modules by source.
- #465 stays per engine: the keys and the record are the same in either place.
- The kept pipelines hold handles of the engine's own layouts and modules. The fingerprint check
  makes sure no engine is given a pipeline made for another layout.

## Made before the first draw (#466)

- **A store per device.** The engines of one device share a store of pipelines and shader modules
  (`device_pipeline_store` in `progpu_native_pipeline_cache.hpp`):
  - A pipeline of a fixed family, or a module of the engine's own WGSL, is made once per device.
    Every other engine gets it with a reference of its own.
  - A request of a key that another thread is making at that moment waits for that one
    (`prewarm_waits`, `prewarm_wait_nanoseconds` in the frame counters) instead of making it again.
  - Host programs (labels that name a program) are not shared.
  - The pipelines made for one engine work with the bind groups of another, because their bind
    group layouts come from the same descriptors. The native suite renders on 36 engines of one
    device with sharing on and no validation error.
  - In the suite the warm creations fell from 349 render pipelines, 18 compute pipelines and
    251 modules (1,019 ms) to 171, 9 and 148 (296 ms).
- **No pipeline at engine creation.** `progpu_native_engine_create` makes the vector shader module,
  the frame uniform layout and its binding; it no longer makes the solid rectangle pipeline. That
  pipeline is made by its first use or by the prewarm.
- **The prewarm** (`progpu_native_engine_prewarm`, `_get_prewarm_status`, `_wait_prewarm`; Rust
  `pipelines::prewarm`, `prewarm_status`, `wait_prewarm`):
  - What it makes:
    - with a record read: each family and recipe of the record once;
    - without one: the common set (analytic shapes, images, group composites and the source-over
      blends, text, glyph rasters, image masks, the linear and ordinary path rasters, clips, brush
      masks, masked shapes).
  - How:
    - It runs on a worker thread with a stack of 16 MiB: shader validation recurses deeper than
      the default stack of a secondary thread.
    - The worker has an engine of its own, which calls each family's own creation, so a prewarmed
      pipeline is the same one a draw would make.
    - The recipe in the key carries the parameters of the parametric families: blend mode and
      switches of the fixed group blends, the requirement of a path raster, the RGB glyph variants.
  - What it skips: families it cannot make from a key (host programs, mask chains, image blurs and
    effects, glyph paint, hit testing, layer effects); their first draw makes them.
  - Threads:
    - Destroying the engines while it runs stops the worker after the pipeline in hand.
    - On the pinned wgpu-native, renderer calls share one process lock. The worker takes it per
      family, and only while no host thread waits for it, so a frame waits behind at most one
      family.
    - The browser build has no native C++ prewarm worker: `progpu_native_engine_prewarm` returns
      `UNSUPPORTED` there (browser hosts drive incremental async prewarming with
      `progpu_native_engine_prewarm_step` from the active rendering thread's JS event loop).
- **Browser multithreading and reset-generation isolation (`PROGPU_NATIVE_BROWSER_BRIDGE`).**
  - Under the browser JS-WebGPU bridge, each worker/thread maintains its own JS handle table and
    every `progpu_native_browser_bridge_reset()` invalidates prior bridge handles and bumps
    `progpu_native_browser_bridge_generation()`.
  - Therefore `device_pipeline_store::acquire` in
    `src/ProGPU.Native/src/Backend/progpu_native_pipeline_cache.hpp` uses `thread_local` storage
    keyed by `(WGPUDevice, generation)` when `PROGPU_NATIVE_BROWSER_BRIDGE` is defined instead of
    a process-global map.
  - `~device_pipeline_store()` compares the store's recorded generation against the current
    `progpu_native_browser_bridge_generation()` and skips `wgpu*Release` calls for superseded
    generations so tearing down an old engine cannot emit stale `ReleaseResource` commands into a
    reinitialized bridge.
  - Enforced by CTest `progpu_native_browser_pipeline_store_tests`
    (`src/ProGPU.Native/tests/progpu_native_browser_pipeline_store_tests.cpp`), Lean 4 theorem
    `browser_pipeline_store_generation_release_guard`, and the fast documentation/invariant gate
    `eng/progpu-verify-mt-invariants.py`.
- **Measured** on the scene of 1,600 rounded rectangles, as a first start of an application with
  its own Metal cache: cold (the cache deleted) and warm.
  - The time is from the device's creation to the end of the first frame. "Gap" is the host's own
    start-up work between creating the engine and drawing, such as opening its window.
  - Medians of 5 runs; the baseline is the build of #465, where the engine made its pipeline at
    creation and nothing was prewarmed.

  | Build | Gap | Mode | Cold | Warm |
  | --- | ---: | --- | ---: | ---: |
  | through `progpu-native-sys` (wgpu-native 30, as FerroUI) | 0 ms | baseline | 624 ms | 27.0 ms |
  | | | no prewarm, lazy creation | 560 ms | 26.1 ms |
  | | | record | 539 ms | 26.5 ms |
  | | | common set | 557 ms | 23.5 ms |
  | | 100 ms | baseline | 717 ms | 141.8 ms |
  | | | no prewarm, lazy creation | 663 ms | 140.4 ms |
  | | | record | 533 ms | 136.0 ms |
  | | | common set | 528 ms | 131.6 ms |
  | pinned wgpu-native, C++ | 0 ms | baseline | 954 ms | 13.0 ms |
  | | | no prewarm, lazy creation | 697 ms | 10.9 ms |
  | | | record | 698 ms | 11.5 ms |
  | | 100 ms | baseline | 1,081 ms | 124.2 ms |
  | | | no prewarm, lazy creation | 812 ms | 124.2 ms |
  | | | record | 690 ms | 119.2 ms |

  - With a record, the first frame creates no pipeline (`render_pipelines_created` is 0). It finds
    its pipeline made, or waits for the one the worker has in hand. No frame after it creates one.
  - Where the gain comes from:
    - The lazy solid rectangle pipeline takes the cold compile out of engine creation for content
      that does not draw solid rectangles: 10 % of the cold first start through `progpu-native-sys`
      and 27 % on the pinned build.
    - The prewarm then moves the remaining compiles onto the worker, overlapped with the host's own
      start: up to 26 % of a cold first start through `progpu-native-sys`, and 36 % on the pinned
      build, with 100 ms of other start-up work.
  - Without such work (gap 0), a first frame that needs a pipeline the worker is still compiling
    waits for it, so the prewarm gains little there.
  - Warm, the gains are a few milliseconds.
  - These scenes need one lazy pipeline. An application's first frames need many; the catalog and
    hello world through FerroUI are measured with the FerroUI side (FerroUI #1544).

## The driver's cache and shaders compiled when the host is built (#467)

What the WebGPU implementations under the engine allow, read from their sources at the pinned
revisions:

| Platform | Pipeline cache of the driver | Shaders compiled ahead |
| --- | --- | --- |
| Metal, wgpu-native 30 fork (`progpu-native-sys`, FerroUI) | wgpu-hal's Metal `create_pipeline_cache` makes an empty object: no cache, no binary archive. The fork's C API passes `cache: None` to every pipeline. | wgpu-hal 30 takes a `metallib` or MSL source through `create_shader_module_passthrough` (feature `PASSTHROUGH_SHADERS`). The fork exposes only SPIR-V passthrough (`wgpuDeviceCreateShaderModuleSpirV`). |
| Vulkan, the same fork | wgpu-hal makes a real `VkPipelineCache`, but the fork's C API has no `wgpuDeviceCreatePipelineCache` and passes no cache. | SPIR-V passthrough exists in the fork. |
| Direct3D 12, the same fork | wgpu-hal's D3D12 pipeline cache is empty, as on Metal. | wgpu-hal 30 takes DXIL or HLSL through passthrough; the fork does not expose it. |
| Pinned wgpu-native for C++ (wgpu 0.19) | None. | SPIR-V passthrough only, behind a feature flag. |
| Browser WebGPU | None; only asynchronous creation. | None. |
| Dawn through the engine's Dawn ABI | Dawn caches through a caching interface the host gives when it creates the device: a host matter, not the engine's. | Dawn takes WGSL or SPIR-V only. |

What this means for the engine:

- **The OS cache already does most of the work.** On Metal the system keeps compiled pipelines on
  disk, per application. That is why a second start is warm: 0.1 to 6 ms per pipeline against 24
  to 492 ms cold (the census). Nothing in the pinned stacks lets the engine fill that cache ahead
  of a first start.
- **Shaders compiled ahead would need four pieces.** Each one is a change to a pinned dependency or
  to a host:
  1. An entry point in the wgpu-native fork for generic passthrough: `metallib` and MSL on Metal,
     DXIL on Direct3D 12, beside the existing SPIR-V one. This is the same kind of small extension
     the fork already carries for native-object interop.
  2. A build step that runs naga with the options wgpu-hal uses at pipeline creation. wgpu
     generates MSL per pipeline from the pipeline layout's resource map and the vertex-buffer
     mapping (`naga::back::msl::Options`, `PipelineOptions`), so a precompiled library must follow
     the same binding map for each family and layout. The step then compiles with `xcrun metal` to
     a `metallib` per family.
  3. The host to request `PASSTHROUGH_SHADERS` when it creates its device; the engine does not
     create devices.
  4. Even then, Metal still makes the GPU binary from the library at pipeline creation. Skipping
     that too would take a binary archive (`MTLBinaryArchive`), which wgpu-hal does not expose.
- **A Vulkan pipeline cache would need two pieces:** a C API for `PipelineCache` in the fork (create
  from bytes, get its data), and the cache passed to every pipeline. The engine would then store the
  cache's bytes next to its record of #465. This is the one platform where the driver's cache
  exists below wgpu.

Decision: no code in #467 at these pins. The prewarm of #466 (the worker, the store per device,
creation without pipelines) is what the engine can do itself, and it works on every platform.

- The passthrough route is the next step if the measurements of the catalog through FerroUI show the
  cold first start is still too slow. It needs the fork extension and a build step per family.
- The Vulkan pipeline cache goes with the Linux and Android backends, when their first starts are
  measured.
