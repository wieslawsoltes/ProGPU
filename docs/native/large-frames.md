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
progpu_native_frame_benchmark [frames] [steady] [static] [submit] [capture] [images] [plain] [lag] [cards N]
progpu_native_frame_benchmark dump DIRECTORY
```

- per stage (write, update, render, GPU wait): wall clock and the instructions and cycles of the
  thread (`thread_selfcounts`), medians over the frames;
- `plain` leaves out the rounded clips and the opacity layers (every card in one span);
- `capture` sets `PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES`;
- `images` gives every image new pixels on every frame;
- `lag` waits for the frame before instead of this one, as a host that keeps one frame in flight;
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
raster work in flight (`PROGPU_NATIVE_MEMORY_GPU_RASTER_STAGING`) varied between 80 and 320 MB over
hundreds of frames in the base and after these steps; step 10 below bounds it.

## Levels across spans, and the raster staging

Two more steps, measured the same way against the top of the steps above.

- **Step 9: levels reach across the spans of a mask.** A span ended at every change of scissor or
   mask, and levels batched within a span: the rounded clip of one image in eight cards broke the
   run of cards into three spans, each drawing every level of every family again. The consecutive
   spans of one target whose draws may be reordered, that differ only in their scissor or mask,
   are now one run; each span is a state of the run, and a draw's state is part of its batch key.
   Draws of one state at one level join one batch even when spans of other states came between
   them, and the level grid keeps the draws of different states that touch a common pixel in their
   order. A level writes its batches by state, so the run is written as one span for each change of
   state. A state without a mask is found again by its scissor (the root after a clipped image); a
   mask is bound for each span that names it, and the first span written for a state owns its mask
   resources. The first state is kept without an allocation, so the compiles that keep the drawing
   order (retained groups, late-translated scenes) cost what they did. A run ends at a layer, a
   clear, a direct pass, a span that uses depth, or after 64 states. Spans of a mask draw by levels
   too: the mask only clips what a draw's geometry covers.
- **Step 10: the raster staging retires by submission, and its buffers are kept.** Why it
   swung: the engine polled for completion every eighth submission, right after a submission, and
   a poll on wgpu-native says only whether the queue is empty. A host that waits for its frames
   does so between a submission and the next frame's raster work, and a host that keeps a frame in
   flight never has an empty queue, so the poll almost never succeeded and the work of up to 64
   frames (about 5.6 MB of staging each here) waited for the forced drain at 64 submissions. The
   staging was also made anew for every frame. Now each submission made while raster work is in
   flight is watched on its own (a work-done callback on wgpu-native, the submission's own future
   on Dawn), and before new raster work the work of the completed submissions retires. The
   records, segments and scatter rasters of the path rasters come from a pool: a frame takes a free
   buffer of its usage that holds what it writes (the smallest no larger than twice that), or makes
   one rounded up to an eighth of its power of two; the pool keeps at most 32 free buffers and
   releases one no frame took for 30 submissions. Every binding names the bytes its frame wrote, so
   a larger buffer reads the same. The coverage staging is still made per frame: the raster passes
   rely on its zeroed bytes where they write none. The memory census retires the completed work
   before it counts, so it counts what the GPU may still read.

| Frame benchmark | Before | Step 9 | Step 10 |
| --- | ---: | ---: | ---: |
| draw calls | 1,787 | 1,210 | 1,210 |
| render | 106.3 M / 31.5 M (8.42 ms) | 101.1 M / 30.4 M (8.13 ms) | 100.7 M / 31.1 M (8.59 ms) * |
| GPU wait | 7.39 ms | 7.10 ms | 7.34 ms * |
| `plain`: draw calls | 227 | 227 | 227 |
| `plain`: render | 78.6 M / 21.9 M | 78.4 M / 21.8 M | 78.4 M / 22.3 M * |

\* Step 10 was measured against step 9 in its own rounds, with another process using the GPU:
render 101.2 M / 31.6 M to 100.7 M / 31.1 M, GPU wait 7.66 to 7.34 ms, `plain` 78.6 M / 22.6 M to
78.4 M / 22.3 M.

| Raster staging in flight (census) | Before | After |
| --- | ---: | ---: |
| frame benchmark, 50 to 600 frames | 107 to 360 MB (144 to 484 buffers) | 6.0 MB (8 buffers), every count |
| the same, `lag` (one frame in flight) | 161 to 360 MB | 6.9 MB, every count |
| engine memory, 50 to 401 frames | 143 to 396 MB | 37 to 42 MB |
| path benchmark after back-to-back frames: long lines, outline | 669 MB | 160 MB |
| path benchmark: small shapes 1500 | 508 MB | 175 MB |
| path benchmark: lines 600 x 32, outline | 204 MB | 65 MB |

The first two rows are the staging the engine held at the end of the frames, before the census
retired anything (a build without that retirement); with it the frame benchmark counts 0.95 MB.
The other rows are counted by the census as it is now, after the host waited for its last frame.
While a host queues frames without waiting, as the back-to-back frames of the path benchmark do,
the engine holds the staging of every frame the GPU has not finished, as it must.

The default frame's draws fell from 1,787 to 1,210; `plain` has 227. What is left of the
difference is the opacity layers: without the engine's groups-before-root flag each of the 51
layers ends the root pass to draw into its slot, so the root target is drawn in 52 passes and each
pass draws its levels again (about 20 draws for four cards).

Both steps kept the pixels: the dumped frames (default and `plain`), the 19 images of the path
benchmark and every image of the text gate are identical. The native suite passed 47 of 48 (the
known RGB transport check) and the internal tests passed without that check. The group benchmark:
every frame the same or fewer instructions (step 10 takes about 13 K from each); the frames where
many groups change are within the spread of two copies of one build (up to 0.5 % of instructions
and 2 % of cycles apart). The path benchmark: the same or fewer instructions in every scene (step
10 takes up to 0.05 M from a scene with path rasters).

## What is left

- **Layers end the root pass.** Levels reach across masks and scissors (step 9), but a layer
  without the groups-before-root flag draws into its slot between two root passes, and every layer
  of a frame shares that slot: 1,210 draws where `plain` has 227. With the flag the layers draw on
  pages before the root pass, and their composites are draws of the root pass; a run would then
  have to take a composite as a draw of its own (bounded by the layer, a batch of one) instead of
  ending at it.
- **The coverage staging is made per frame** (step 10 pools the records, segments and scatter
  rasters): the raster passes leave bytes they do not cover to the zeroing of a new buffer. Taking it
  from the pool needs a clear of its bytes, which the WebGPU dispatch of the engine does not have yet,
  or the passes proven to write every byte they read.
- **Gathered glyph instances are uploaded twice.** A batch whose instances are apart in the page is
  copied into the batched buffer (2.2 MB more per frame here); the glyph page still writes all of
  its instances. Writing the glyph page in level order would need the levels before the glyph page.
- **The preflight walks** (two walks over every command, 3.8 M cycles) and the family compiles
  (4.5 M cycles) run on the thread of the frame. The compiles of the families are independent and
  could run on the engine's worker pool for large frames; they share the engine's error, budget
  and atlas state, which the change would have to split first. Not done in this round.
- **The family hashes** (2.4 M cycles) still append thousands of four- and eight-byte fields per
  frame; packing a record's fields into one append would change nothing they key.
- **The glyph keys** of a frame are found in a node-based map cleared on every frame (about 1 M
  cycles).
- **The encoding of the passes** is the WebGPU layer's work per draw and state change (9 M cycles at
  1,787 draws); it falls with the draws.
