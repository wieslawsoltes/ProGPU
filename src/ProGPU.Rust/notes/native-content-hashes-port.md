# Native content hashes

This checkpoint follows `4d4a1cdc2` in the merged `main`. The content mixer uses
the original seed, the original multiply and fold for each 64-bit word, and
the original length-tagged final tail. Fixed GPU records are read as aligned
32-bit words. Transport records use the original little-endian wire bytes.

The raw scene hash identifies the entire admitted stream and is computed once
for its immutable owner. Cache installation, recovery, and frame metrics use
that value. Original exact byte comparison and resource generation admission
still decide snapshot reuse. Family hashes retain distinct seeds, normalized
command references, effective state, active layer dependencies, and material
and style dependencies. Presentation and damage append the complete original
arrays in one step. The partial damage boolean occupies its own append.

Direct geometry, path, glyph, and image hashes preserve the separate inputs
from their original entry points. Geometry and path preserve the separate
index tails. Retained glyphs include their original outline and segment records.
The public non-retained glyph capture continues to hash just the instances.
Image revisions, sampling, canonical 16-bit anisotropy, cubic coefficients,
and mask revisions retain independent appends. Layer quad reuse and glyph
resource sharing use the merged content mixer with their existing inventories.
Glyph resource and atlas lookups still compare exact bytes on equal hashes.

Native span command-word keys follow their distinct `3254f1ad6` digest. The
advanced direct layer source uses exact descriptor bytes and actual view
identity. Unrelated material, shaping, archive, and external resource keys
keep their own algorithms.

Only source formatting ran. Original renderer, browser, pixel, performance,
and release qualification remain open.

| Source | SHA-256 |
| --- | --- |
| `progpu_native_draw_state.cpp` | `d7eddfdaf37f4049e95520b247a39e57c28c20286cf4737719ec3454af6e3d7e` |
| `progpu_native_semantic_identity.cpp` | `a7e2bb094b1ada50dc0bdddda56de68af55d007c1bf7133432476e6f3b4fbced` |
| `progpu_native_semantic_update_execution.cpp` | `084bd00a0ecd3ed17ad1690f8395809c82309cc605e548f38760be1b1aa1fec6` |
| `progpu_native_semantic_glyph_identity.hpp` | `e975175c3234699eb89be568281ff28752e3e02dd1f7f3585b83f71688b8b90a` |
