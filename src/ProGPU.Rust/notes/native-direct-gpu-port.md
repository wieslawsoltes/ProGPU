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

Remaining implementation work: original geometric-capacity buffer growth and
queue-write reuse for cold/mutable direct geometry, complete lazy empty-family
frame initialization, unchanged direct mask binding reuse, and exact separate
single-effect versus chain intermediate pool residency. This increment retains
safe immutable resources and reports its actual allocations; it does not claim
those allocation/performance policies are already identical. Direct device-loss
admission is present; the separate retained renderer owns the previously ported
CPU recovery/recreation route. No compiler, test, browser, pixel or performance
qualification was run for this implementation increment.

Original source SHA-256 (all paths under `src/ProGPU.Native/src/Backend/`):

| Source | SHA-256 |
| --- | --- |
| `progpu_native_vector_execution.cpp` | `4791311651a56247eeef4af85ee15fd2a9227e000bccf6aed9092b2c2ab1a797` |
| `progpu_native_layer_composite_execution.cpp` | `c3605dd11b5551e827f8689c6579bfc584d7219e61fe9c1fcb71f96b82a09f57` |
| `progpu_native_layer_resource_execution.cpp` | `7ba451a122e78d4c60b02bd5f984091485067683ddcf8883522fc558d729a6d3` |
| `progpu_native_clip_execution.cpp` | `19eac821712a3c166eae34ae27508027ae00e2a6511be728b353711fd9263f63` |
| `progpu_native_effect_execution.cpp` | `a2e42e6680497a0477c4bd8a94615b08766f91a3f6fdf57ff6c5de709489ee9f` |
| `progpu_native_image_layer_resources.cpp` | `8d8fb8816f1db86563b5ab1551446f928bf4915021f095cfc1b8737d2c16d523` |
| `progpu_native_pipeline.cpp` | `064c54ee475982af9dc6d6191ca5769582b6e82be7b0edb8f4dcbdacd48eecb4` |
| `progpu_native_gpu_records.hpp` | `5f1eda15324be086c0b8880ee432e1244f2797f32f0137dd1d8a636149586311` |
