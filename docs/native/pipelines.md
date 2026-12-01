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
  it tells apart, for example, the 30 blend modes, masked or not, and the write channels of the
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
