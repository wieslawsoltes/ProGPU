# Neutral filled outline and Boolean geometry

`NativeGeometryPath::fill_outline` and `fill_area` use the neutral path core's
ordered flattening, source-figure admission, boundary contacts and signed
outline normalization. A single proper crossing splits into its original
two ordered lobes. Multiple proper crossings retain classified even-odd or
signed winding layers before interior edges are removed. Original collinear,
vertex, zero-area and unsupported contact cases retain their own paths.

`geometry_combine` normalizes each operand independently, then carries its
original parity through the union, intersect, xor or exclude arrangement.
`geometry_compare_fill` reuses that split inventory for both exclusions and
the remaining intersection. Exact boundary contact uses the original extent,
distance and projection admission. Point and contour-offset views are owned,
have a final checked `u32` count and retain the original even-odd output fill.

The pairwise intersections use four-lane edge extents and visit admitted lanes
in source order. The arithmetic keeps the original parameter, coordinate and
layer tolerances and the checked boundary budget. Directed tracing consumes
the original first unused boundary followed by the first least-positive turn.
Simple stroke-ring validation reuses the same neutral polygon predicates.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_core.cpp` | `3a295ca88eb27043303be61820760c503f4503e9d92f07926182dc75b4e9d535` |
| `src/ProGPU.Native/src/Geometry/progpu_native_geometry_utility.cpp` | `9aadb667b0c9221028f76b625b0af92d1e0dfbda5cc5631fd21de7e777592cc7` |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_builder.cpp` | `bf25452b5bbf984b9d54f15f0e462dab5cf575bde8620bfc8515f6ef8f4d5957` |

Implementation and source formatting only. Exact polygon transcripts, source
admission, cross-provider execution and performance qualification remain pending.
