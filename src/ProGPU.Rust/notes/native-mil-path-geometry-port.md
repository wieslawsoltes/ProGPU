# Native MIL PathGeometry source port

The Rust MIL channel reads the original PathGeometry packet prefix, blob and figure headers, backward byte links, segment extents and expanded poly-segment points. Filled figures retain their implicit closing edge. Stroke contours preserve the distinct explicit close, unstroked gaps, cap selection and outgoing smooth-join flags. Endpoint arcs retain their resolved analytic frame and the separate WPF cubic transcript used with per-point guidelines.

The retained stroke producer applies intrinsic transforms before the pen. It keeps two exact double-transform spine entries per path generation within the shared channel budget. Prepared geometry retains the budget reservation throughout each lease. Normal line contours reach the typed retained polyline executor. Curves, smooth joins and tile-pen masks share the ordered native stroke primitive compiler and its original double dash data. Per-point guidelines widen the actual contours first, then pass the outline controls to retained path snapping.

Material bounds measure the widened bodies and caps before unioning the actual admitted WPF join triangles from the shared vector producer. The four join endpoints remain independent through that union. Tile masks and source hit records can use the same ordered lowered stroke primitives. The original conservative command cull remains separate from the painted material extent.

Fixed rectangles, rounded rectangles and ellipses retain their original immediate analytic and typed contour routes. Degenerate geometry rotates its pen through the original rigid frame. Solid fixed-shape DrawingImage support uses the source transformed cubic and join bounds. Sampled pens preserve the actual collapsed outline or the ordered body/cap/join inventory for both mask storage and source hits.

| Original source | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Mil/progpu_native_mil.cpp` | `904db81b61d4cd3e9618d6377c4aa3ad593ecfab07e978df5efe0f41f09e6460` |
| `src/ProGPU.Native/src/Geometry/progpu_native_arc.hpp` | `350eede28a9c1966407a8e7c5f5530d3c82d0362ac2de9bab31e7b18895ce619` |
| `src/ProGPU.Native/src/Backend/progpu_native_geometry_stroke.hpp` | `3dbf20d4d9d9fbd9e37e7449cf4ab837c39c8dff8e0704190e49de5dc2a21da4` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_path.cpp` | `0a48736187ec23966a7a11f3f7d0e4b693d0bf3f1748d1453963b8591aad02f8` |

Native and browser GPU execution, source-provider pixels and performance still require validation after the implementation phase.
