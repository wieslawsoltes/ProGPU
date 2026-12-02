# Shared native direct gallery

Authored sample implementation only. No builds, tests, fixtures, browser/native
runs, image comparisons or performance measurements were executed for this batch.

Both hosts select the same production `NativeDirectGallery`:

- Native winit selector: `--native-direct`; optional `--text FONT_PATH` supplies an
  actual owned font for the positioned glyph panel.
- Browser selector: `?scene=native-direct`; the existing font upload control keeps
  this selection after loading an owned face.

Six independent retained direct engines draw to six actual RGBA8 attachments at
host DPI. The host renderer only samples their completed output for presentation;
it performs no substitute source rendering. The panels call all six direct
families: solid rectangles, analytic primitives, geometry/strokes, filled paths,
positioned glyphs and RGBA images. Group opacity, a rounded mask, drop shadow,
retained CPU/atlas content and Screen compositing are connected to real direct
state and actual GPU resources. Each independent engine retains its own original
family cache, allowing unchanged frames to exercise that public ownership path.

With a supplied font, the glyph panel copies that selected face's actual contours
and nominal Latin advances. Without one, it uses explicitly authored raw closed
outline/position records. Neither route fabricates shaping, hinting, system-font
identity or source-provider qualification. The font owner remains retained by the
gallery; immutable direct records retain their own source bytes.

Native resize and browser asynchronous preparation publish completed gallery and
presentation generations together. Browser animation, resize and capture callbacks
share the existing serialized queue; direct work is awaited before presentation.
The pause/capture path also awaits the final direct frame before signaling queue
completion. No source callback runs during the ordinary presentation draw.

Cold and latest per-family counters expose source content draws, per-invocation
submission deltas, actual uploads/allocations, rasters and reported cache hits.
`directPathComputePasses` is explicitly the path engine count, not an invented
whole-gallery compute total. Native output names each family; browser metrics add
`directFamilyMetrics`, aggregate `direct*` fields and separate `directCold*` values.
A cache receipt is observable state, not a claimed speedup or pixel result.

Production source provenance resides in `native-direct-vector-port.md`,
`native-direct-path-gpu-port.md` and the direct state/image/glyph implementation
notes. These authored sample shapes are not an original platform application.
Original provider, package, browser, native pixel and performance qualification
remain deferred to the user-requested validation phase.
