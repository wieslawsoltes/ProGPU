# Original Direct2D font and prepared glyphs

The Rust Direct2D text module ports the source-face and axis capture from
`progpu_native_direct2d_font_capture.cpp` (`bd7286b13`), the selected-font
cache and outline placement from `progpu_native_direct2d_prepared_glyphs.cpp`
(`fbed15065`), the CFF source dictionary and matrix policy from
`progpu_native_direct2d_cff_source.hpp`, the retained vertical queries from
`progpu_native_direct2d_vertical_metrics.cpp` (`e3182e193`), and the physical
mesh/path preparation from `progpu_native_direct2d_glyph_coverage.cpp`
(`49d63d3b5`).

The original provider boundary retains the same selected face and its complete
files, in source order. The Face5 interface decision, repeated axis snapshots,
raw axis bits, file fragment extent, and distinct face identity survive capture.
The typed request retains original glyph IDs, optional positioned inputs,
direction, rendering parameters and the actual target frame.

Prepared runs reuse the owned SFNT, CFF and gvar decoders. They stage all new
glyph and vertical cache entries before publication and retain duplicate and
no-ink occurrences. Original CFF matrices, compact HVAR advance selection,
vertical phantoms, VORG and the separate vertical control-point origin remain
source-specific. Explicit advances and offsets use the original float
placement arithmetic.

The original convex coverage producer emits physical triangle meshes with
separate target-DIP paint coordinates. The grayscale whole-path producer
classifies the original closed cubics and lines into a bounded physical line
path. Other admitted outlines retain the original winding geometry for draw
replay.

The typed provider requires an adapter to supply the original Windows
DirectWrite interfaces. Native builds, provider and pixel comparison, browser
execution, and package qualification are pending.
