# Native LCD filtering, gray transfer, and registered outlines

This checkpoint follows the merged `main` at `8ba5a217d`, including
`3cfb835b7`, `69a7309ab`, and the corresponding gray transfer and glyph key
changes from `d1c995703` and `4d4a1cdc2`.

The RGB descriptor keeps its 40-byte transport and uses the formerly reserved
word at byte 32 for the direct exponent encoding 14 through 78. Zero keeps the
original behavior. The two filter values use the same physical-frame admission
for the widest grid. Both compute and fragment routes consume the original
raster policy. The 32-byte composite frame carries the transfer word to all
three channels, before the original opacity and primary/chain coverage. A
styled gray glyph admits the same direct exponent range as the native table.
Explicit GDI+ contrast and the 0 through 13 painted glyph policy retain their
independent admission. The canonical WGSL is embedded from the shared files.

`NativeSceneBuilder::add_glyph_keys` preserves the 24-byte key table, including
exact quarter phases and the sign-bit gate for zero. Scene admission validates
the whole table independently of renderer inventory. Ordinary positioned glyph
commands resolve every selected table entry at frame preflight. Unknown or
released keys fail at render time. Painted and RGB runs still require inline
outlines. Preflight deduplicates by registry serial, scale bits, and phase bits,
keeps first-visit order, and budgets each distinct raster once. The compiled
page retains exact source owners and packs only selected raster work segments
for a keyed or mixed page.

Registration validates complete vector segments and bounds and either publishes
all new entries or none. Exact duplicate keys keep their serial. A released face
is permanently retired, while already selected bytes survive through submitted
rendering. The owner thread may register or release during device loss. Owned
picture children and the replacement device inherit the same CPU registry
domain. A previously compiled plan verifies that domain and current liveness
before it can render again.

The connected atlas residency and its DPI and growth rules are described in
[Native retained glyph atlas across payloads](native-retained-glyph-atlas-port.md).
This checkpoint was source formatted only. Build, shader, browser, original
output, performance, and package qualification remain deferred.

| Source | SHA-256 |
| --- | --- |
| `GlyphCoverageTransfer.wgsl` | `3754c5523b501abf24588cd8ce64b4b917c781d6125d608624f66b3755938a22` |
| `GlyphRgbRasterizer.wgsl` | `c9eb091578a3c3e942dafe4a51cb562f0db7371023867dbe3dca9aeb03f240d4` |
| `GlyphRgbComposite.wgsl` | `f14b15a9d9e76b89563d025bc69b15cd9d338b2750eb013c84acbfc6692c93a1` |
| `progpu_native_glyph_outline_registry.hpp` | `dad0f10e98bf5bf7f8e0b38008e8edfcf3b1e38eae4dbec6325ea396ee3889e9` |
| `progpu_native_semantic_glyph_keys.hpp` | `a8140c4952b2217d4dbf7617db841b31b47bf9d6a23d8c70cff40a55e8ef2dbc` |
| `progpu_native_glyph_execution.cpp` | `331efceeada8f47d8c94668fc703b894d0c041cb7d491c245404da182743da54` |
| `progpu_native_semantic_render_execution.cpp` | `515727ca5e1722697370abede43b8f2f5e0d64bb827ceedec9dd45ad451f69c3` |
