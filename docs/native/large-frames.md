# Large changed frames: the CPU of a whole scene that changes on every frame

Part of #462, for FerroUI #1545. A host without retained groups sends its whole scene on every
frame. In a dense UI (cards of text, rounded rectangles, small paths, images) most of the values
change on every frame: things scroll, numbers tick, sparklines move. Every draw then pays the
engine's CPU on every frame: the stream written by the scene builder, the update (validation and
hashes), the compiles of the draw families, the uploads, the recording of the spans and the
encoding of the passes. This document records where that CPU went, what was changed and what is
left.

## The benchmark

`progpu_native_frame_benchmark` (samples/) writes such a frame: 204 cards, 8,263 commands. Each card
has rounded rectangles with solid and gradient brushes, 14 glyph runs of registered outlines (a key
table per run, the glyphs at device pixels), four small star paths, a sparkline (a gradient area and
the outline of its line, filled as paths), an image, and a tilted badge. One card in eight clips its
image to a rounded rectangle and one in four draws the badge in an opacity layer. The card is drawn
in the order a tree of controls draws it (a background, then its content), so the families
alternate. Every card scrolls; its numbers, bars, sparkline and colors change on every frame.

```
progpu_native_frame_benchmark [frames] [steady] [static] [submit] [capture] [images] [plain] [cards N]
progpu_native_frame_benchmark dump DIRECTORY
```

- per stage (write, update, render, GPU wait): wall clock and the instructions and cycles of the
  thread (`thread_selfcounts`), medians over the frames;
- `plain` leaves out the rounded clips and the opacity layers (every card in one span);
- `capture` sets `PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES`;
- `images` gives every image new pixels on every frame;
- `dump` writes frames 0, 1 and 7 (default and `plain`) and their streams, for a byte comparison.

The parts of the update and the render were measured with laps of the thread's counters inserted
at the stage boundaries of `commit_scene` and `render_scene` for measurement builds only (not part
of the engine). All numbers are from an Apple M3 Pro; builds were compared in interleaved rounds,
by instructions first (they do not depend on the clock or on other work on the machine).

## The stage capture inflates what it measures

`PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES` also makes every upload search its bytes for content
that only moved (`count_shifted_bytes`). On this frame the render takes 108 M cycles with it and
54 M without it (before these changes; 85 M against 31 M after). A host whose performance mode
sets the flag measures about twice the render CPU it has.

## Before and after

Medians of interleaved rounds, instructions / cycles per frame. The write of the base is the
measurement of step 0 (the builder of the base).

| Stage | Before | After |
| --- | ---: | ---: |
| write (scene builder) | 52.9 M / 14.1 M (3.75 ms) | 29.9 M / 6.45 M (1.70 ms) |
| update | 25.0 M / 9.12 M (2.42 ms) | 15.2 M / 5.06 M (1.35 ms) |
| render | 199.5 M / 53.5 M (14.3 ms) | 106.2 M / 31.4 M (8.36 ms) |
| total CPU | 277.4 M / 76.7 M | 151.3 M / 42.9 M |
| GPU wait after the render | 11.8 ms | 6.4 ms |
| draw calls | 6,370 | 1,787 |
| `plain`: render | 186.8 M / 46.0 M (12.2 ms) | 78.5 M / 21.3 M (5.69 ms) |
| `plain`: draw calls | 6,325 | 227 |
| `capture`: render | 250.9 M / 108.4 M | 157.5 M / 85.4 M |

The parts (instrumented builds; the base's stages were coarser, so some rows are sums):

| Part | Before | After |
| --- | ---: | ---: |
| update: validation | 5.80 M / 1.37 M | 5.80 M / 1.32 M |
| update: copy of the stream | 1.31 M / 0.37 M | 0.99 M / 0.27 M |
| update: stream hash | 4.59 M / 3.93 M | 2.95 M / 1.02 M |
| update: family hashes | 13.10 M / 3.43 M | 5.23 M / 2.39 M |
| render: brush and style pages, preflight walks | 34.0 M / 7.9 M | 20.5 M / 4.95 M |
| render: family compiles and their uploads | 37.8 M / 12.0 M | 18.9 M / 4.94 M |
| render: path and glyph preparation (rasters, atlas) | 43.0 M / 11.8 M | 18.2 M / 5.61 M |
| render: recording of the spans | 8.4 M / 1.9 M | 19.7 M / 5.49 M |
| render: encoding of the passes | 72.5 M / 17.6 M | 26.6 M / 9.12 M |
| render: submit | 5.4 M / 2.7 M | 2.7 M / 1.3 M |

## What was done

1. **The scene builder finds a brush or a text style again without visiting every earlier one.**
   `add_solid_brush` and `add_text_style` compared a new record with every record before it; an
   open-addressed table of positions finds the first equal record. The streams are the same to the
   byte. Write: 14.1 M to 6.5 M cycles.
2. **The update hashes a stream in four lanes; the content hash is inline.** `scene_stream_hash`
   (four interleaved lanes of the content hash) is the identity of whole streams;
   `append_content_hash64` is inline with the same values; the snapshot copy does not zero first.
   Update: 9.1 M to 5.1 M cycles.
3. **One texture for each distinct image, kept while frames use it.** The image family made a
   texture, a view and an upload for every image draw of every compile. The engine keeps the
   textures of the images the streams carry by their content, releases an entry no frame used for
   two frames, and counts them in the memory census. Render: 54.6 M to 46.0 M cycles.
4. **A draw joins the last batch of its family across draws it does not touch.** The pixels a draw
   can touch come from what the vertex stages do with its records: the rules the group pages used,
   now in `progpu_native_semantic_draw_bounds.hpp`. Draw calls: 6,370 to 3,260.
5. **The brush page keeps its containers; the payload hashes wait for a frame that asks.** The
   brush page compiled into new containers (256-byte records copied on every growth) with a map
   node per brush; the glyph and path payload hashes are diagnostics. Render: 41.0 M to 35.4 M.
6. **The path rasters of a frame go into the atlas with one draw.** Each raster was a
   buffer-to-texture copy of its own; eight or more now go with one instanced draw whose fragments
   read the bytes the copies read. Render: 35.6 M to 31.8 M; GPU wait 12.6 ms to 7.1 ms.
7. **A span draws by levels.** A draw's level is above that of every earlier draw of another batch
   it touches and not below one of its own batch; each level draws one batch per family, with the
   indices or glyph instances of a batch gathered in drawing order where its records are apart in
   the page. `plain`: 3,062 draws to 227, render 24.2 M to 21.0 M cycles.

Every step kept the pixels: the dumped frames of the frame benchmark (default and `plain`), the 19
images of the path benchmark and every image of the text gate are identical to the base. The native
suite passed 47 of 48 (the known RGB transport check, fixed by #456) after every step, and the
internal tests passed without that check.

Retained groups: the group benchmark's frames hold (the same or fewer instructions); its
whole-scene frames went from 59.6 M to 37.8 M instructions (13.3 M to 8.7 M cycles). With the whole
frames in the rounds, some small group frames count more cycles after the cheaper whole frames, the
clock effect the benchmark describes; without the whole frames, over six interleaved rounds, they
are the same. Paths: every scene of the path benchmark the same or fewer instructions; the scenes
with many rasters (small shapes 1500: 43.4 M to 14.1 M instructions) much fewer.

Memory: the census after 60 steady frames grows by 6 MB (65.7 to 71.8 MB): the batched indices and
glyph instances of step 7, on the CPU and the GPU, which are as large as what the spans gather. It
stays flat over frames, and with every image changed on every frame it is that of the base. The
raster work in flight (`PROGPU_NATIVE_MEMORY_GPU_RASTER_STAGING`) varies between 80 and 320 MB over
hundreds of frames in the base and after: it is retired periodically, not by every frame.

## What is left

- **Spans end at every mask and layer.** The default frame breaks its root span at the rounded clip
  of one card in eight and the opacity layer of one card in four; levels batch within a span only,
  so it keeps 1,787 draws where `plain` has 227. Levels across spans need the clip and the mask of a
  span as part of a batch's key.
- **Gathered glyph instances are uploaded twice.** A batch whose instances are apart in the page is
  copied into the batched buffer (2.2 MB more per frame here); the glyph page still writes all of
  its instances. Writing the glyph page in level order would need the levels before the glyph page.
- **The preflight walks** (two walks over every command, 3.8 M cycles) and the family compiles
  (4.5 M cycles) run on the thread of the frame. The compiles of the families are independent and
  could run on the engine's worker pool for large frames; they share the engine's error, budget
  and atlas state, which the change would have to split first.
- **The family hashes** (2.4 M cycles) still append thousands of four- and eight-byte fields per
  frame; packing a record's fields into one append would change nothing they key.
- **The glyph keys** of a frame are found in a node-based map cleared on every frame (about 1 M
  cycles).
- **The encoding of the passes** is the WebGPU layer's work per draw and state change (9 M cycles at
  1,787 draws); it falls with the draws.
