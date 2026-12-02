# Native outline weight, shadows, and contextual substitution

Baseline `8ba5a217d` includes the native outline-weight producer, analytic
shadows and the updated contextual GSUB matching rule.

`font::embolden_outline` accepts one glyph's original Y-up line, quadratic
and cubic records. It uses the signed control-polygon area of the complete
outline, double derivative roots and subdivision, bounded insertion ordering,
and the original two-pass resolution of axis-aligned starts and ends. It moves
pieces by the selected corners of the growth box, emits the ordered joint
segments, and restores each closed contour's initial position bits at its end.
The original no-result cases leave the source available to the caller. The
owned candidate uses fallible reservations and preserves untouched input.

Direct and retained analytic shadows accept wire kind 3 and write shader kind
28 using the common native quad producer and the canonical Vector shader.
Gaussian deviation remains a local field, with the original three-deviation
padding plus antialias padding. Retained paints admit solid brushes alone.
Recorded hit capture skips this paint-only primitive.

Native GSUB distinguishes a matching contextual exception from a miss. The
first matching rule terminates subtable search, and the forward walk consumes
the matched input boundary without publishing a substitution. A nested target
removed by earlier records is skipped and the remaining records still run.
Malformed and capacity results retain the original mutation ordering.

Native direct and retained renderers also expose explicit owner adoption.
Retained adoption walks actual nested executors under exclusive access. Browser
queue retirement uses a local future for producer leases and a thread-safe
completion signal for the wgpu callback.

| Original source | Revision |
| --- | --- |
| `Text/Font/progpu_native_outline_weight.cpp` | `cc0b3e81fb5f63693efe3d272234d5554c3eda98366455ebec8aaacc022e57eb` (SHA-256) |
| `Backend/progpu_native_geometry_analytic.hpp` and `Vector.wgsl` | `d85376a48` |
| `Text/Shaping/progpu_native_open_type_gsub.cpp` | `9ed6738f3` |
| `Backend/progpu_native.cpp` | `21b213437` |

Implementation and source formatting only. Original numerical and GPU gates
remain for the validation phase.
