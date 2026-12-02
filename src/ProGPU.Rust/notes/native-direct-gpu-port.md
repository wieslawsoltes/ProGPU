# Native direct GPU execution

The direct renderer now consumes the original owned solid, analytic, geometry,
path, glyph and image packets without manufacturing a retained `NativeScene`.
`NativeDirectRenderer` prepares actual target/frame resources, encodes coverage
before content, submits in source order and retains every resource and external
producer through queue completion. Its public entry points are `render_vector`,
`render_paths`, `render_glyphs` and `render_image`.

The common group route preserves transparent content capture, primitive versus
group opacity, receiving binary scissor, original family/revision/DPI content
cache identity and after-submission cache publication. The source-selected
effect chain uses canonical horizontal/vertical blur and shadow kernels, scalar
physical parameter arithmetic, original intermediate slot order and RGBA8 effect
outputs. Shadow pipeline creation is lazy. Texture masks retain the exact supplied
view; rounded masks preserve the double inverse calculation; direct vector masks
own the raw clip arrays and canonical raster/compose passes, independently of
semantic-scene target localization. Their revision shortcut precedes deep clip
inventory admission exactly as in the original direct entry point.

Advanced direct blends resolve the masked/attenuated group into an owned source
texture, then use canonical `GroupBlend.wgsl` against the original quantized clear
backdrop. They do not sample a retained-scene destination texture. Source cache
comparison retains every original signature field and actual texture-view
identity, using full byte/view equality rather than relying on a native pointer
hash collision. Zero-alpha/empty-clip groups still clear the real target and do
not construct an unsupported fixed advanced pipeline.

Solid/analytic calls invalidate retained geometry in the original order after
draw-state admission; geometry invalidates path draw bindings independently of
completed coverage. Analytic draws keep the actual previous shared brush page,
including geometry/path writes; the initial unit-opacity sentinel is created
only when required. Empty analytic/geometry packets avoid content pipeline and
material creation. Root glyph frames receive the original coverage certificate
before their single frame-buffer allocation; group glyph frames keep the default
frame. Actual GPU allocations/uploads, coverage submissions, compute passes and
render passes remain distinct from original source `FrameMetrics` bookkeeping.

Direct vectors, paths, glyphs and images now retain physical draw capacity and
publish writes in queue order. Frame uniforms follow the separate solid,
analytic/path, glyph, image and group slots. Empty analytic, geometry, path and
glyph draws avoid content uniforms and pipelines. See
[direct buffer residency](native-direct-buffer-residency-port.md).

Group effects have separate two-texture and three-texture pools. A single
Gaussian or box blur selects the vertical slot. A single shadow composes into
the completed horizontal slot. Effect chains retain eight independent node
parameter slots. Texture allocation, selected program and content receipts
follow their actual owners. Parameters and group vertices are written before
the command that consumes them. Resident pool generations and work counters
are available as the original 200-byte `LayerMetrics` record.

The rounded and sampled group mask bindings share the original uniform buffer.
Sampled masks cache both bind groups for the same external view. The vector
clip path keeps its actual atlas, three R8 planes and three geometric buffers
across cold revisions, then publishes the selected accumulation plane after
its own submission. The advanced blend source has a separate allocation and
content receipt. The GPU memory inventory can visit the group and mask
engines, their prepared submissions and the mask engine's actual clip, paint,
composition, picture targets and uniform pages.

Direct device-loss admission is present. The retained renderer owns CPU
recovery and recreation. Compiler, browser, pixel and performance qualification
remain open.

Original source SHA-256 (all paths under `src/ProGPU.Native/src/Backend/`):

| Source | SHA-256 |
| --- | --- |
| `progpu_native_vector_execution.cpp` | `4791311651a56247eeef4af85ee15fd2a9227e000bccf6aed9092b2c2ab1a797` |
| `progpu_native_layer_composite_execution.cpp` | `69026fc851c9736e6e4d955a8bf6057eee18e0197f09da5a20abd576212a0cfc` |
| `progpu_native_layer_resource_execution.cpp` | `6df51d0ae32fb30243319e6be8df1e3986833ff36e8c2921cd19fea62db896e7` |
| `progpu_native_clip_execution.cpp` | `19eac821712a3c166eae34ae27508027ae00e2a6511be728b353711fd9263f63` |
| `progpu_native_clip_resources.cpp` | `dd36e3a5141f9cfd2f201c4e6afa699d537d67642cd26c02585e9fb902b2827f` |
| `progpu_native_effect_execution.cpp` | `a2e42e6680497a0477c4bd8a94615b08766f91a3f6fdf57ff6c5de709489ee9f` |
| `progpu_native_effect_plan.cpp` | `fb737c514ac7e4979f2b07bc223d80dc1141ee97869b1d0fe5d1780f2e27b23b` |
| `progpu_native_image_layer_resources.cpp` | `8d8fb8816f1db86563b5ab1551446f928bf4915021f095cfc1b8737d2c16d523` |
| `progpu_native_pipeline.cpp` | `064c54ee475982af9dc6d6191ca5769582b6e82be7b0edb8f4dcbdacd48eecb4` |
| `progpu_native_gpu_records.hpp` | `5f1eda15324be086c0b8880ee432e1244f2797f32f0137dd1d8a636149586311` |
