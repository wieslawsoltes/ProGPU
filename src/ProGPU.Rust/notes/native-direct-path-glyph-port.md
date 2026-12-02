# Native direct path and glyph frames

Original owned sources:

| Source | SHA-256 |
| --- | --- |
| `Backend/progpu_native_path_execution.cpp` | `98ea51e80ad1e816396dad9e6c7baf0bd57cb62a086801f7676633c95168d6b5` |
| `Backend/progpu_native_glyph_execution.cpp` | `9b131d1891faa278bb217a4ffb5558a426185dbc9ce2c48e15c5195d8dedd51b` |
| `Backend/progpu_native_glyph_coverage_frame.hpp` | `16c53cadea98a2f058aaadc8c24ce6483ffb7703b6eefc0a8765db74df2c4710` |
| `Backend/progpu_native_frame_execution_common.hpp` | `1a289346f91fd85b3449786ab7793daeeb43d05d9c84a96d8782737066614efd` |
| `include/progpu_native.h` | `bf31eab3ad25f079e36391c4d3072bbd15eeab8a94f8cbd04bb9e2d15145e441` |

Paths are relative to `src/ProGPU.Native/src` except the public header, which is
relative to `src/ProGPU.Native`. This slice uses original owned native algorithms;
it does not use a foreign renderer or manufacture a retained scene.

`NativeDirectPathInput` and `NativeDirectGlyphInput` retain original raw arrays
under immutable ownership. Explicit append-only prefix enums select draw-state
and Boolean suffixes; ignored fields remain ignored. Descriptor/count admission
precedes the existing group-cache shortcut. Full raw segment inventories, path
program ownership, glyph scan topology and positioned records are admitted only
when the original content path requires them.

Path production preserves the original singular-scale/phase arithmetic, local
and physical quad mapping, 64-step phase cache key, 4092-pixel tile bound, 8192
atlas growth bound, contiguous Boolean node arena, signed/staged phase program,
source coverage-transfer bits, per-path materials and complete source colors.
The CPU cache retains the original caller revision and DPI key. A cache hit owns
the actual earlier compiled geometry, separately from the current request; it
does not relabel newly supplied bytes as the source of retained geometry.

Glyph production retains all source-indexed record/uniform slots and shares only
exact six-float-bit/segment-byte raster keys. It preserves the 1024–4096 atlas,
2-pixel packing gaps, 4-pixel outline padding, 256-byte rows, 512-byte arena slots,
original bearing/UV/position/basis/alpha records and the distinct compiled/raster
cache keys. Raster reuse additionally requires the actual submitted atlas
generation and either the original compiled hit or full raw outline/segment
byte equality. Failed payload replacement invalidates the affected CPU cache
before scanning; publication of a reusable GPU receipt follows successful
submission. Immutable candidate ownership intentionally does not expose the
source implementation's partially rewritten scratch arrays after failure.

The sealed `NativeGlyphRasterPlan` shares the existing native compute, binary,
fragment, scalar and intrinsic-lane producers between actual retained owners and
actual direct packet owners. Existing retained API names remain type aliases.
Direct input has no semantic paint/style/color-bitmap source, and its shaders
receive the original absent-table sentinels. Explicit CPU flags use the original
scan implementation; binary coverage keeps its independent rejection gates.
No CPU fallback is selected implicitly.

`NativeDirectRenderer::render_glyphs` composes this packet with the shared direct
group/mask/effect/blend executor, actual text pipeline and original 96-byte
instances. It retains actual atlas/buffer/binding owners through submission,
reuses an unchanged submitted atlas for placement-only changes, and carries
physical atlas generation/growth and source upload/hash metrics. Root-only
glyph coverage certification uses the actual target and viewport. Non-retained
glyph capture hashes only instances; retained capture includes original outline
and segment bytes, including the source's opacity-change rehash behavior.

The sibling direct path GPU adapter is recorded in
`notes/native-direct-path-gpu-port.md`. Direct group-cache hit metrics remain
distinct from packet/raster cache hits. Font execution, shaping and source font
qualification are independent of this raw caller-provided entry point.

Only source formatting was run. Compiler, device/browser, pixel, performance,
provider and package validation remains deferred until implementation completes.
