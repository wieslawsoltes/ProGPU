# Native retained glyph atlas across payloads

This checkpoint follows the merged `d1c995703`, `4d4a1cdc2`, and `6ecfe7ed3`
renderer changes. It adds a submitted atlas history to each owned retained
renderer. Direct glyph frames still use their independent payload atlas.

The glyph page keeps source-indexed records, aliases, and positioned glyphs.
Inline outlines match all six original float bit patterns and their complete
segment bytes. The word-wise hash only selects candidates for exact equality.
Registered outlines use the stable serial, raster-scale bits, and phase bits.
Their cached raster identity needs no segment reads. A dirty keyed or mixed
page gathers only the original segment ranges used by the selected raster work.

The shelf starts two pixels from each edge, keeps the two-pixel gaps and the
original width-growth, row-wrap, and height-growth order. Glyph content already
in the atlas retains its original tile and does not run coverage again. At the
4096 limit, a frame that cannot coexist with the kept tiles replans one time
against an empty atlas. A change to the last submitted glyph frame's scalar DPI
also starts with an empty shelf. A frame without glyphs does not change that DPI
or evict the glyph shelf.

Same-size additions write to unoccupied tiles of the actual submitted owner.
When growth must keep old tiles, the old extent is copied in its own submitted
command buffer ahead of new coverage and consumers. The copy keeps the actual
old texture through queue completion. The explicit CPU route stages new tiles
behind this copy so a queued write cannot run before it. It keeps the original
scalar or intrinsic coverage producer and padded offsets. DPI resets and full
restarts allocate a fresh texture to isolate previously issued owners. Color
bitmap allocation and coverage remain independent.

The placement candidate owns a receipt for its starting atlas generation.
Publication reserves memory before encoding and commits only after submission.
Complete glyph family reuse also verifies the actual atlas owner and that the
new plan needs no raster work. Metrics expose distinct kept tiles, migrated
bytes, DPI resets, full restarts, actual uploads, and texture allocation counts.

Only source formatting ran. Runtime, numerical, pixel, performance, browser,
and package validation remain open. The scene and direct payload callers are
described in [Native content hashes](native-content-hashes-port.md).

| Source | SHA-256 |
| --- | --- |
| `progpu_native_draw_state.cpp` | `d7eddfdaf37f4049e95520b247a39e57c28c20286cf4737719ec3454af6e3d7e` |
| `progpu_native_glyph_raster_identity.hpp` | `256de2195c4df9dd4fa229ef00b0bf819cf34b5babce9f4c0ef47b8f2184bd89` |
| `progpu_native_glyph_execution.cpp` | `331efceeada8f47d8c94668fc703b894d0c041cb7d491c245404da182743da54` |
| `progpu_native_path_text_resources.cpp` | `47ec002f15b0b2f81e624bc5f3ec04ad9230b72a49cd8b739888e5ed868a338f` |
