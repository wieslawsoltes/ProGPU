# Native SVG layer producer

Implementation only: no build, test, shader, runtime, browser or benchmark validation was run. New production files are `text/native_font_provider/svg.rs` and `svg/{xml,number,values,path,layers,render}.rs`. Provider root supplies `mod svg; pub use svg::*;`.

The original native implementation owns XML-to-layer execution, not merely gzip extraction. Its exported text-module APIs emit canonical layers, 48-byte path segments, 256-byte brushes and 32-byte gradient stops. Native scene-builder consumption retains layer-local path coordinates, separate affine placement and the emitted brush records. Rust reuses those existing segment/material layouts and records the same inventory through retained Scene paths.

Implemented: bounded 16 MiB raw-byte XML, entity decoding without whole-document UTF-8 admission, first duplicate ID selection, qualified close-name matching, local-name attributes, inherited transforms/fill/opacity, bounded and cycle-checked references, original ignored/unsupported element rules, path/rectangle/circle/ellipse/polygon geometry, auto-closed M/L/H/V/Q/T/C/S/A/Z/F paths, control-point bounds and native arc extrema, original gradient defaults/spread/stable stop ordering, inline and full gradient records, atomic four-buffer caller publication, selected-face/gzip connection and immutable retained rendering. Scalar parsing preserves dependent cursor/reference/append order; canonical record copying uses safe contiguous slice copies. Existing native endpoint-arc implementation is shared.

Public APIs: `native_svg_path_requirements`, `native_decode_svg_path`, `native_svg_glyph_requirements`, `native_decode_svg_glyph`; `NativeSvgGlyph::{decode,requirements,copy_into,layers,segments,brushes,gradient_stops}`; `SfntFace::native_svg_glyph_layers`; `NativeSvgGlyphDraw::{new,scene,record}`. Requirements are populated before short-buffer rejection; every caller array remains untouched on capacity failure. Retained draws keep the original decoded generation and actual selected SfntFace owner alive. Text shaping, baseline/italic placement and coverage remain explicit caller policies.

The source scanner retains 19 significant decimal digits and uses its original cursor rollback, exponent saturation and signed zero. The selected `NativeSvgNumberArithmetic` now follows the hosted target's intermediate precision. Windows MSVC x64/ARM64 and macOS ARM64 use host binary64. Intel macOS and Linux x64 use 64-bit significands. Linux ARM64 uses 113-bit significands, as do the 64-bit Android and WebAssembly selections.

The owned extended modes round exact decimal powers to the selected precision at compile time. They then round the exact integer product at that precision before rounding to the destination float, including its subnormal and overflow thresholds. A nonzero 19-digit significand can produce a finite nonzero float only with effective decimal exponents from −64 through 38. The bounded inventory covers every power that can influence that result. The public path and glyph layer producers share this allocation-free scalar conversion. The authored controls exercise a binary64 midpoint, distinct binary80 and binary128 intermediate rounding, float range boundaries, lexical rollback and atomic path output.

The original extended source calls each platform's `powl`. Cross-platform source qualification still requires inspecting the 103 original power values on Intel macOS and both Linux architectures, including raw float records near the rounding boundaries. Browser selection uses the owned binary128 arithmetic. Original runtime transcendental results, locale-altered C classification and full provider and pixel comparisons remain separate gates. The original XML traversal ignores general SVG/CSS, stroke, text and filter elements.

Original SHA256 (paths relative to `src/ProGPU.Native/src/`):

| Source | SHA256 |
|---|---|
| Text/progpu_native_svg_document_internal.hpp | fb8aa473da2b478e93a6e9748707ab2d7231b3969da54255589ea55acac0c81f |
| Text/progpu_native_svg_xml.cpp | acd86a6827daf37527dcae600ddeb1566c319bf83fa806df46daf0427c45841e |
| Text/progpu_native_svg_number.hpp | 8ea62c1def6bb6164f89b9bd29d546464e3ef7111107c406656e61206276fc4e |
| Text/progpu_native_svg_values.cpp | 67f7f6df6478ac20bd0d302d1737bfe6c31c3e4db98bd3c8d76c689162a036fd |
| Text/progpu_native_svg_path.cpp | b3dc9cfa4c804013d9cfe1b56de21419393c6e02064338462992a72734e0ce3d |
| Text/progpu_native_svg_path_internal.hpp | 625d89d0b5b244bd4221cd26f533eb9e54ba6f11da479c714d8c9190fe96776e |
| Text/progpu_native_svg_glyph_layers.cpp | 6ce7387ad7977d56ce86948d2acb49b9ad27203f1c4577f2454d1186f2c9fea1 |
| Text/progpu_native_svg_glyph_decode.cpp | 0bab9d4cfeccbc9820f630055376c1e0b12949ceeb5d8247ac6f79779aeb99fa |
| Geometry/progpu_native_arc.hpp | 350eede28a9c1966407a8e7c5f5530d3c82d0362ac2de9bab31e7b18895ce619 |
