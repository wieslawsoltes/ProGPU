# Direct2D point descriptions and retained geometry capture

`NativeRecordedPath::compute_point_and_segment_at_length` retains the public
segment and figure indices, reserved closing slots, original float midpoint
subdivision and the double length through the selected source segment. Its
flattening path preserves the separate PathGeometry1 arithmetic.

`NativeDirect2dGeometry` and `NativeRecordedPath` produce owned command-scene
fill and stroke records from their actual simplification sinks. Fill capture
excludes hollow geometry and adds the original explicit closing records.
Stroke capture retains all figures, source flags, open/closed state and actual
closing flags. The run arena preserves the original first-gap rotation, cap
selection and outgoing smooth-join order. Centerline bounds retain every
nonempty figure and original cubic extrema. Fill and stroke budgets carry a
distinct source capacity error.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d.cpp` | `87293c7c0894a6def4a6b6258346c1b34c84437f234046b670a615c79bc62bb9` |
| `src/ProGPU.Native/src/Direct2D/progpu_native_direct2d_command_stroke_bounds.hpp` | `920ec8ba94e83c4c30a37424d97a25ed8ee421f573c96febefb839b0f0a70db9` |

Implementation and source formatting only. Exact source records, retained pixels
and performance qualification remain pending.
