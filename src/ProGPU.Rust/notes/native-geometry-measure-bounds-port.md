# Native path measure and neutral geometry bounds

`native_geometry::NativePathMeasure` owns the native positive-length contour
inventory, its canonical source segments and its adaptive double chord samples.
It accepts the source's full figure partition and all six segment kinds, with
force-close, zero-length omission, clamped query distances and a distinct zero
tangent. Ordered subdivision uses the original curvature tests and minimum
parameter span. Analytic slicing retains original segment kind, arc parameters
and homogeneous endpoint normalization. Middle pieces return the actual whole
source records. Copy queries report the complete count before writing and leave
short destinations unchanged. This API has the independent native double
algorithm alongside the managed fixed-step measure.

`native_geometry::NativeGeometryPath` owns the source query figure, stroke
flags and recorded line/quadratic/cubic/endpoint-arc inventory. Its partition
and explicit closed-edge checks mirror the source path recorder. Canonical
arcs above a half turn split at the original float midpoint and carry the
internal forced-round flag. The bounds query uses the neutral endpoint arc
to cubic producer, local float quadratic conversion, transformed controls,
and double cubic derivative roots. Empty geometry, empty figures, hollow
figures, and failed transforms stay distinct. The path-measure API accepts
rational records independently of recorded geometry query admission.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_measure.cpp` | `18ec799739a9cdf02db4af502035b05e634d0b838140f17c0dbd82089d61ff55` |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_measure_abi.cpp` | `892ef2bfdf66c68fd992599bfaef2c626d03cc672fd4452387d0f7684009d3bf` |
| `src/ProGPU.Native/src/Geometry/progpu_native_geometry_utility.cpp` | `9aadb667b0c9221028f76b625b0af92d1e0dfbda5cc5631fd21de7e777592cc7` |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_builder.cpp` | `bf25452b5bbf984b9d54f15f0e462dab5cf575bde8620bfc8515f6ef8f4d5957` |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_core.cpp` | `3a295ca88eb27043303be61820760c503f4503e9d92f07926182dc75b4e9d535` |
| `src/ProGPU.Native/src/Geometry/progpu_native_geometry_primitives.cpp` | `1d80cac4db6a5d01b81a09d815c38ed1bce87a38693f31c181b5ed9afa752f96` |

Implementation and formatting only. Exact float, source transcript, runtime,
performance and release qualification are pending. Full neutral widening and
outline normalization are separate implementations in progress.
