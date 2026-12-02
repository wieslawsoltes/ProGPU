# Portable Direct2D render targets

`native_scene::direct2d` records through the original typed native scene
builder and submits the completed generation through `NativeSceneRenderer`.
The frame retains the actual independent DPI axes and the original attachment
load policy. Leading Clear remains straight RGBA in the source summary and
premultiplies once at frame submission. Nested bitmap captures keep the
straight clear for their own raster boundary.

| Source contract | Rust implementation |
| --- | --- |
| Factory and drawing state | Counted factory identity, legacy and extended state blocks, immutable text parameter leases, latched HRESULT and tags, Begin/End/Flush |
| Geometry and drawing | Exact analytic fills and strokes, geometry capture, native normal/fixed/hairline stroke selection, aliased mesh publication, solid and gradient snapshots |
| Clips, layers and Clear | Pixel-center binary clips, independent AA area masks, geometric and brush masks, scoped layer leases, Options1 alpha/background, target-storage Clear |
| Compatible targets and bitmaps | Independent-axis sizing, retained drawing history, format and alpha admission, decoded bitmap sources, immutable raw and scene bitmap generations |
| Bitmap drawing and copies | Original pitch/alpha/channel mapping, source DIP rectangles, extended brush addressing, opacity mask pictures, scoped physical-pixel copies and full-copy recognition |
| Mutable bitmap lock | Shared physical backing and generation, no-conversion format rules, exact pitch reads, immutable draw capture and physical writes through both source and bitmap handles |
| Bitmap brush combinations | Primitive and styled stroke coverage, path and mesh masks, bitmap-on-bitmap opacity, nested layer opacity and native alpha-only image handling |
| Prepared glyph drawing | Exclusive, generation-checked source capture, proven physical mesh or path coverage, original geometry fallback and bitmap brush masks |
| Sharing and publication | HRESULT-controlled query and fallback, exact owner identity, captured source leases, immutable output arcs, generation-checked commit |

The mutable lock route takes ownership of an actual provider byte allocation
and exposes it through a shared Rust handle. Native source draw callbacks and
layout forwarding use independent source adapters. The Rust API uses owned
resources and typed provider calls.
Native Windows COM interoperability and original provider/application pixel
qualification remain separate gates.

Original source SHA-256:

| Source | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_drawing_state.cpp` | `379f7e01eea88f5efe73eeee2c4f8823ca2ffe1cbaf81d0ca631a83fc19f63f1` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_render_target.cpp` | `db431bf4161d8447debd9bcab6e4551e26927ca4722196f70dad94a4f69ea39a` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_compat.cpp` | `b3f10ce00cefb76e62ec468f0af9ad238a1e83034cf40689b508f7485f5ee8b8` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_core.cpp` | `de91318aaa4a261b03925e294643c29fc6da6fddbf0ee25145ca4d7780ee0ccd` |
| `src/ProGPU.Native/include/progpu_native_direct2d_compat.hpp` | `e0e79e15233095a97c278f8642a8b64ac0dbd7b61cb91c9394387844e042d401` |
| `src/ProGPU.Native/include/progpu_native_direct2d_scene_submission.hpp` | `9b32924396c63aa2b6001be2609a173750d0292d8009646e50ddd26f5ca85518` |

Only source formatting ran for this batch. Native and browser build,
pixel and performance verification remain queued behind the full source port.
