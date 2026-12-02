# Native MIL guideline collections and sets

The guidelines modules port `GuidelineSet`, compact `PushGuidelineY1` and
`PushGuidelineY2`, dynamic phase advancement, and static projection from
`src/ProGPU.Native/src/Mil/progpu_native_mil.cpp`. The existing visual
guideline collection retains its independent ordered float coordinates.

| Source contract | Rust implementation |
| --- | --- |
| Static and dynamic records | Exact framed count, extent, finite-range and pair admission. Static axes are sorted and dynamic leading/shift order is retained. |
| Runtime ownership | Each source set or compact render-data slot retains its original owner. Candidate copies preserve animation state only across successful builds. |
| Dynamic frames | Actual per-axis physical DPI and wrapping milliseconds drive quiet, animation, landing and flight. Visual-brush frames suppress animation. |
| Guideline output | Original float projection, descending-axis reversal, explicit physical offsets, composite and per-point selection. |
| Glyph and tile selection | A glyph run keeps its source baseline and receives one resolved physical offset. An admitted tile translates both paint and coverage through the uniform float origin calculation. |

Dynamic requests retain the 50 ms source rescheduling interval. Legacy frames
keep their original dynamic-guideline rejection. Build, browser and pixel
validation are pending behind full source implementation.
