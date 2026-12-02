# Native direct vector packets

Implementation increment; source formatting only. No compilation, tests,
fixtures, shader execution, browser run or performance qualification was run.

`native_scene::direct::{NativeDirectVectorSource,NativeDirectVectorCompiler,
NativeDirectVectorPacket}` ports the original direct solid, analytic and geometry
CPU preparation independently of retained `NativeScene` owners. Raw immutable
rectangles, primitives, point/double arenas, packed connected strokes, dash styles
and rational splines remain owned by published packets.

The source inventory gate precedes retained group lookup; detailed compilation
must occur only after that lookup misses. `compiler.begin(family)` invalidates the
geometry CPU cache for solid/analytic calls, including group hits. Geometry retains
its original revision-only promise, ignores later raw geometry on a matching
revision, changes only brush opacity when the original float comparison differs,
and hashes vertices, indices and the complete brush inventory in source order.
The [merged native content hash](native-content-hashes-port.md) preserves those
separate inputs.
Failed cold compilation invalidates future revision lookup without retiring any
previous independently retained packet.

Solid emits six nonindexed vertices per rectangle with `1.5 / DPI` padding.
Analytic emits four vertices and six indices with `1.5 / minimum_scale` padding;
its aliased-fill exception, radius and source transform expressions remain separate.
Independent alpha lanes use four-wide SIMD when available, with an explicit scalar
reference selection. The graph-free geometry writer shares the original native
Bezier/arc/cap/join/dash routines, while bypassing the semantic collapsed-transform
shortcut. All dash styles and spline selected ranges precede emission; a reused
homogeneous work vector retains scalar de Boor order. Spline invalid-domain fallback
precedes the zero-segment shortcut, including the source absent-knot behavior.

Geometry brush records retain 256-byte stride, opacity at byte 4, color at byte 64,
zero slot and complete zeroed inactive fields. Analytic/solid packets return no
brush upload: the GPU owner must preserve the current shared analytic material
buffer, whose unit-opacity sentinel is initialized only on first creation. GPU
buffers, direct frame clear/load policy, group textures, effects, masks, cache
publication and submission lifetimes are supplied by the separate direct executor.
`same_geometry` and `same_materials` compare actual immutable generation owners.

The narrow shared-writer additions are `vector/direct_support.rs`, prevalidated
polyline emission and caller-owned spline work storage. Spline envelope min/max now
retains the first source operand on equality, including signed zero. This is source
implementation, not native/provider/application/pixel parity evidence. Existing
native geometry arithmetic qualification boundaries continue to apply. Direct
path/glyph/image entry points remain distinct work outside these three vector APIs.

Original ProGPU-owned source SHA-256:

| Source (relative to `src/ProGPU.Native/`) | SHA-256 |
| --- | --- |
| `src/Backend/progpu_native_vector_execution.cpp` | `4791311651a56247eeef4af85ee15fd2a9227e000bccf6aed9092b2c2ab1a797` |
| `src/Backend/progpu_native_geometry_analytic.hpp` | `894710d60ddddca102b3e5e4ff0c1ee49d166406c67b8550beeaf83796a43ab2` |
| `src/Backend/progpu_native_geometry_base.hpp` | `85f794649c452e40c177d06aedd341098f0c73cbb56bfe1aabed4b907128a672` |
| `src/Backend/progpu_native_geometry_stroke.hpp` | `3dbf20d4d9d9fbd9e37e7449cf4ab837c39c8dff8e0704190e49de5dc2a21da4` |
| `src/Backend/progpu_native_geometry_dash.hpp` | `5428174d631ee418b246c83c3e1d0210bc887a3379978a61b1e7ca998132b411` |
| `src/Backend/progpu_native_geometry_spline.hpp` | `71a92abcdcba7ea31dec9cd227eda17878e198738a9fac14f89a741f3d4556d5` |
| `src/Backend/progpu_native_frame_execution_common.hpp` | `1a289346f91fd85b3449786ab7793daeeb43d05d9c84a96d8782737066614efd` |
| `include/progpu_native.h` | `bf31eab3ad25f079e36391c4d3072bbd15eeab8a94f8cbd04bb9e2d15145e441` |
