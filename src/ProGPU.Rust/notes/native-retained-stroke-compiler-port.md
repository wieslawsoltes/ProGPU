# Native retained semantic stroke compiler

`compile_semantic_stroke` retains the source segment kind, tangent selection,
join and cap rules, exact constant-segment compaction, and primitive emission
order. The dashed path samples length for parameter inversion and retains
analytic subsegments. Arc orientation, local versus device metric, phase,
closed seams and terminal visible points use the original curve-dash rules.
Candidate output rolls back on primitive or capacity failure.

`NativeDirect2dGeometry::compile_retained_stroke` owns each complete result for
the retained draw. It selects the native whole-inventory polyline path when
admitted, or preserves the actual primitive records. Normal, fixed and
hairline frames carry original cap/join, color, transform, dash and miter
fields. Hairline admission uses actual equal positive target DPI. The
normal/fixed widening fallback retains target-space contours and their
original bounds. WPF join flags remain a separate explicit semantic input.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Scene/progpu_native_semantic_path_stroke.hpp` | `c0d459d02a0bfcd8267a880a72d81c5861262c0c1a540ede721e7a01eaa4e551` |
| `src/ProGPU.Native/src/Geometry/progpu_native_curve_dash.hpp` | `14ba46c083872d9d331c5e340982babc33b40f1216cd2b134e3dc2161c7ecbfd` |
| `src/ProGPU.Native/src/Mil/progpu_native_mil_curve_dash.hpp` | `860e11a37401839385aa9bc4e440bf38ab611bdfbb753f44f3e95fc728832706` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d.cpp` | `87293c7c0894a6def4a6b6258346c1b34c84437f234046b670a615c79bc62bb9` |

Implementation and source formatting only. Exact stroke records, target pixels
and performance qualification remain pending.
