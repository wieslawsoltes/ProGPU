# Neutral native geometry stroke and fill queries

`geometry_stroke_query` and `NativeGeometryPath` expose separate stroke bounds
and point membership queries. Both lower endpoint arcs, quadratics and cubics
through the neutral path subdivision and retain the original stroked edges,
incoming forced-round joins, closing seams and source endpoints. The dash walk
keeps its original thickness units, phase, paired odd pattern, visible runs and
terminal point caps. Membership retains the source segment-strip, cap and join
tests and applies the world inverse only to the point. Bounds use the actual
transformed widened contours and their cubic extrema.

`geometry_widen` returns an owned immutable canonical transcript. Closed offset
contours retain native topology admission and ring orientation, with independent
same-winding bodies, wedges and caps for the compound route. Round cap and join
pieces retain cubic controls, transform order and explicit closing edges. The
outline publishes its complete count and nonzero fill after successful export.
`geometry_fill_contains` accepts the same closure/discontinuity contour transport
and uses its original absolute boundary tolerance and winding rules. The source
polygon normalization used by neutral whole-fill comparison and Boolean combine
is a separate implementation.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_core.cpp` | `3a295ca88eb27043303be61820760c503f4503e9d92f07926182dc75b4e9d535` |
| `src/ProGPU.Native/src/Geometry/progpu_native_geometry_utility.cpp` | `9aadb667b0c9221028f76b625b0af92d1e0dfbda5cc5631fd21de7e777592cc7` |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_builder.cpp` | `bf25452b5bbf984b9d54f15f0e462dab5cf575bde8620bfc8515f6ef8f4d5957` |
| `src/ProGPU.Native/src/Geometry/progpu_native_geometry_primitives.cpp` | `1d80cac4db6a5d01b81a09d815c38ed1bce87a38693f31c181b5ed9afa752f96` |
| `src/ProGPU.Native/src/Geometry/progpu_native_curve_dash.hpp` | `14ba46c083872d9d331c5e340982babc33b40f1216cd2b134e3dc2161c7ecbfd` |

Implementation and source formatting only. Exact float, source transcript,
cross-provider and performance qualification remain pending.
