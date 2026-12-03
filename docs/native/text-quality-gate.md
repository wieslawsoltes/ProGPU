# Text quality gate

Text as the native engine draws it must not change by accident. The reference is the release
`v0.1.0-preview.70`. An optimisation of the glyph atlas or of the text path lands only when this gate
shows no difference, or when every difference is an intended fix that is named, listed in the
allow-list and shown with images in its pull request.

The gate has two parts:

- `src/ProGPU.Native/samples/TextQuality/progpu_native_text_quality.cpp` renders a fixed corpus
  through the public scene path (shaping, outline decoding, `semantic_scene_builder`, engine render)
  to PNG images and a `manifest.json`.
- `eng/native-text-quality.py` builds that program against an engine build, runs it, and compares two
  output directories.

## What the corpus covers

Only fonts of the repository are used, so the output depends on the engine alone:
`Inter-Regular.ttf`, `InterVariable.ttf`, `NotoSansCJKjp-Regular.otf` and
`NotoSansSymbols2-Regular.ttf`.

| Group | Images | Content |
| --- | ---: | --- |
| `matrix/` | 96 (120 with the five-tap RGB filter) | Latin (kerning pairs AV, To, Wa, Yo; ligatures fi, fl, ffi, ffl; Il1\|) and CJK (Han, kana, hangul). Sizes 8, 9, 10, 11, 12, 13, 14, 16, 18, 20 (`small`) and 24, 32, 48, 72 px (`large`), every size at the subpixel origins 0, 0.25, 0.5 and 0.75 px. Modes grayscale, aliased, cleartype (text style) and the RGB glyph run (box filter; the five-tap filter where the engine has it). Dark on light and light on dark. Scales 1, 1.5 and 2. |
| `scripts/` | 6 | Greek, Cyrillic, Vietnamese with stacked marks, and symbols, at 10 to 28 px. |
| `variable/` | 6 | `InterVariable` at weights 100, 300, 400, 500, 700 and 900, at 9 to 40 px. |
| `transforms/` | 12 | Runs rotated by 15 and 90 degrees through the glyph basis and through a scene state; runs scaled by 1.75 through the basis (bitmap stretch), with a raster at the scaled size (crisp) and through a scene state; a run minified to 0.6. Grayscale and aliased. |
| `color/` | 6 | Colour bitmap glyphs of 24, 64 and 136 px drawn between words at 12 to 72 px (minified and magnified). |
| `transfer/` | 6 | Grayscale coverage transfers 0 (legacy) and contrast 0, 4 and 12. |
| `transfer-exponent/` | 6 | Transfers 14, 30, 46 and 78 (exponents), where the engine has them. |
| `groups/` | 4 cases per sheet | Where the engine has retained groups: every sheet at scales 1 and 2 drawn as the content of a group, of a translated group, of a nested group, and of a nested group with groups rendered before the root pass. |

The repository has no Arabic, Hebrew, Devanagari, Thai or colour emoji face, so those scripts are not
covered; the colour glyph path is covered by synthetic bitmaps. Hinted text needs the optional FreeType
build and is not covered.

Glyph placement follows a text host: the pen advances in physical pixels, each glyph is placed at the
whole pixel below its pen position with the remaining fraction rounded to a quarter pixel as the
outline's subpixel phase, and the baseline is a whole physical pixel.

### Invariants

Each image is also checked against other ways of drawing the same scene, and the manifest records
the result. A failed invariant keeps its image under `invariants/`.

| Invariant | What must be equal |
| --- | --- |
| `#warm` | The scene rendered again on the same engine, as a new generation (the kept atlas serves it). |
| `#shared-engine` | The scene rendered on one engine that drew every earlier sheet of the run. |
| `#glyph-keys` | The scene with outlines registered by key instead of carried inline (where the engine has keys). |
| `#state-translation` | The scene under a SAVE with an integral translation of 16 x 8 px: the same pixels, moved. |
| `groups/...#flattened` | A group's pixels equal the flattened path: the scene itself for an identity group, the scene under the same SAVE translation for a translated or nested group. |

## How to run

Build the engine (any revision) with CMake as usual, then:

```sh
python3 eng/native-text-quality.py build --engine-build <engine build directory>
python3 eng/native-text-quality.py render --binary <engine build directory>/progpu_native_text_quality --out <output A>
python3 eng/native-text-quality.py compare <output A> <output B> --allow eng/native-text-quality.allow --diff-dir <diff directory>
```

- `build` compiles this revision's corpus against the headers and libraries of the engine build,
  out of tree, so the same corpus builds against older releases. Optional features are switched on
  by what the engine's headers declare.
- `render` takes the fonts from this repository, so every engine draws the same font bytes.
- `compare` prints, per image, the count of differing pixels and the largest channel delta, and
  writes a diff image (differing pixels in red over a faint copy of A). It exits nonzero when an
  image differs and the allow-list does not name it, when an image of A is missing in B, or when an
  invariant fails in B that does not fail the same way in A.

A full run takes about 80 seconds on an Apple M-series GPU (about 3 minutes with groups).

### The allow-list

`eng/native-text-quality.allow` names the intended changes: one line per entry, an image name
pattern and the reason, which must name the commit or the issue (`#123` or a commit hash). An entry
is added in the pull request that makes the change, with before and after images of it.

## Results

Recorded on Apple Metal through wgpu-native, one pass, for the reference release and the stacks open
at the time of writing.

| A | B | Images compared | Differing | Only in B | Invariants of B | New invariant failures |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| `v0.1.0-preview.70` | `main` | 132 | 0 | 6 | 456 of 482 | 0 |
| `main` | `main` (second run) | 138 | 0 | 0 | 456 of 482 | 0 |
| `main` | `native/pipeline-prewarm` | 138 | 0 | 0 | 456 of 482 | 0 |
| `main` | `native/rgb-glyph-lcd-filter` | 138 | 0 | 24 | 504 of 546 | 16 |
| `main` | `native/retained-groups` | 138 | 0 | 456 | 840 of 978 | 112 |
| `native/retained-groups` | the same, steps 19 to 21 (memory census, own buffers, glyph uploads) | 594 | 0 | 0 | 840 of 978 | 0 |
| `main` | the same, steps 19 to 21 | 138 | 0 | 456 | 840 of 978 | 112 |
| `v0.1.0-preview.70` | the same, steps 19 to 21 | 132 | 0 | 462 | 840 of 978 | 113 |

No text pixel of the reference release changed on `main` or on any of the three stacks.

- Steps 19 to 21 of `native/retained-groups` (docs/native/retained-groups.md): every image is the
  same as before them, the 456 group images included, and against `main` and the reference release
  the invariant failures are those of the stack. The one more against the reference release is the
  translated RGB frame of `matrix/cjk-large/rgb-light-on-dark-x2`, which fails there with another
  pixel count (the run of the reference release that drew it without any glyph, below). One run of
  step 20 drew `groups/identity/matrix/cjk-large/rgb-dark-on-light-x2` without any glyph (841,778
  pixels); two runs of that sheet and the full run of step 21 drew it as before.

- `preview.70` to `main`: the six new images are the transfer exponents 14 to 78, which `main` adds;
  the transfers 0 to 13 draw as before.
- `native/rgb-glyph-lcd-filter`: the box filter draws as before; the 24 new images are the five-tap
  filter, which differs from the box by at most 16 levels per channel (98,210 pixels of the
  `latin-small` sheet at scale 1), its intended change. The 16 new invariant failures are the
  translation defect below, on the new images.
- `native/retained-groups`: every group that is not translated draws exactly the flattened stream,
  with and without groups rendered before the root pass. The 96 new failures are translated and
  nested groups of RGB sheets: the groups draw the scene correctly, moved, and the flattened stream
  does not (the translation defect below). The other 16 are the five-tap images, as above.

### Defects the invariants found

All of them are in `v0.1.0-preview.70` already, with the same pixel counts; they are not fixed here.

| Invariant | Pixels | Largest delta | What happens |
| --- | ---: | ---: | --- |
| `#state-translation` of the 16 RGB sheets at scales 1 and 2 | 16,649 to 125,158 | 250 | An RGB glyph run inside its opaque layer, under a SAVE that translates by 16 x 8 px: the layer is composited at its untranslated bounds. The strip the moved content leaves is black instead of the background, and the glyphs past the untranslated bounds are cut off. Retained groups draw the same content correctly. |
| `#state-translation` of the 4 grayscale `transforms` sheets at scales 1 and 2 | 3 to 10 | 1 | Rotated runs under a translating SAVE differ by one level from the same runs moved. |
| `#shared-engine` of the 6 grayscale `transforms` sheets | 23 to 109 | 2 | Rotated and stretched glyphs, which sample the atlas with filtering, depend by one or two levels on what the engine drew before (the atlas size and the tile places). |

One run of the reference release also drew the translated RGB frame of
`matrix/cjk-large/rgb-light-on-dark-x2` without any glyph (841,778 pixels); two runs of that sheet
alone and a second full run did not repeat it.
