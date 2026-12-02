# Native MIL glyph runs

The Rust channel ports `GlyphRunCreate`, `GlyphRunDrawing`, `DrawGlyphRun`,
`channel::set_glyph_run_font_sfnt`, the hinted glyph binding and the native
scene glyph producer from `src/ProGPU.Native/src/Mil/progpu_native_mil.cpp`.
Packet offsets and fixed headers follow
`src/ProGPU.Native/include/progpu_native_mil_commands.generated.hpp`.

| Source contract | Rust implementation |
| --- | --- |
| Positioned run | Original glyph IDs, advances, optional offsets, bounds, baseline, direction, measuring method and framed payload admission |
| SFNT binding | Exact selected face, channel-owned complete immutable bytes, sharing for equal source bytes, retained style flags and generation changes |
| Explicit hinted source | Exact retained paragraph font, DPI, basis, positions, every selected source slot and typed source ink bounds |
| Native glyph scene | Original raster-size cache, quarter-pixel horizontal phases, baseline guideline policy, style simulations and source-ink hit bounds |
| Spatial materials | A nested white glyph scene provides the original alpha-coverage mask for the resolved paint |

The ordinary design route uses the original TrueType records. It retains the
source sideways and unsupported-outline decisions. The fitted route consumes
the existing immutable hinted outlines and no-ink placement slots. The frame
retains source positions and applies the renderer's transform once.

Builds, browser rendering, pixel and performance checks are pending the full
source port.
