# Direct2D-compatible recorded path operations

`NativeRecordedPath` retains the source path and fill mode while exposing the
portable Direct2D path operations over owned Rust geometry. Its stream emits the
original arc, quadratic, cubic and line calls. Simplification shares the neutral
transformed curve visitor and preserves the original flag transitions, figure
kinds and closure. Outline, combine and widen keep their original sink-call
boundaries and support independent owned recordings.

The legacy widened-bounds route retains the source analytic support points,
stroke centerline admission, dashes, cap bases and signed join order. Neutral
stroke bounds retain the actual widened contour route. Direct2D widening
preserves absent-style closed rings and null-world transform behavior. Path
length and point-at-length use the original flattened traversal across figures.
Whole-fill comparison preserves the portable path policy for empty coverage.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Geometry/progpu_native_path_core.cpp` | `3a295ca88eb27043303be61820760c503f4503e9d92f07926182dc75b4e9d535` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_path.cpp` | `0a48736187ec23966a7a11f3f7d0e4b693d0bf3f1748d1453963b8591aad02f8` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_stroke_style.cpp` | `a17d398f5601bb7053c11c526cb2e98b121c6ae9340fb6d83dd0e5c1e441409d` |

Implementation and source formatting only. Sink transcripts, cross-provider
pixels and performance qualification remain pending.
