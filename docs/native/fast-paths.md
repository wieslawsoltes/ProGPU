# Fast paths and strokes

Paths and strokes at the speed of the GPU: #462, FerroUI #1545.

A host measured the cost first. On an Apple M1, FerroUI on this engine:

- the dashboard cards of its gauntlet scene spend most of their GPU time on their sparklines: each
  card fills a gradient area under a polyline and strokes the polyline 1 px wide;
- the host widens a stroke into its outline on the CPU and fills the outline as a path, with the
  path coverage of `draw_paths` (a 4 x 4 sample grid);
- at its first tier the strokes cost about 117 ms of GPU per frame and the areas about 18 ms, out
  of 139 ms; a scene of 600 polylines of 32 points costs 304 ms of GPU per frame.

This document records where that time went in the engine, what changed, and what was left out.

## The benchmark

`samples/progpu_native_path_benchmark.cpp` (built with `PROGPU_NATIVE_BUILD_SAMPLE`) draws the same
shapes through the C ABI, on a 1600 x 1000 target, every path changed on every frame:

| Scene | Content |
| --- | --- |
| `spark large` | 4 cards of 760 x 200, 48 points each: the gradient area, the line's outline 1 or 2 px wide, or both |
| `spark small` | 96 cards of 170 x 52, 48 points each: the area and the outline |
| `lines 600 x 32` | 600 polylines of 32 points, 220 px across and up to 18 px up or down, outline 1.5 px |
| `long lines 60 x 128` | 60 polylines of 128 points across 1500 px and up to 120 px up or down, outline 1 px |
| `small shapes 1500` | 1,500 stars of ten lines and shapes of four cubics, 12 to 30 px, turned a little on every frame |

- `outline` scenes send a stroke as a host with its own stroker does: one closed contour (the left
  side forward, the right side back, miter joins), filled nonzero.
- `stroke` scenes send the same polylines as the engine's stroke command
  (`PROGPU_NATIVE_SCENE_COMMAND_DRAW_STROKE_BATCH`).

Per scene it reports medians of the submit call (wall clock, and the instructions and cycles of the
thread), of the wait for the GPU after it, the time per frame of the same frames sent back to back
(the GPU time when the GPU is the slower), and the coverage bytes the frame rasterized. The wait
polls the device without blocking: a blocking poll returns on a period of about 1.5 ms here.

`progpu_native_path_benchmark dump DIRECTORY` writes the first frame of every scene and five
quality sheets as raw RGBA, so two builds compare pixel by pixel:

- polyline strokes of 0.5 to 14 px with every join and cap, plain and dashed;
- stars under both fill rules (one drawn twice round, winding 2), shapes of cubics and quadratics
  that overlap themselves, tiny triangles at fractional places, a ring of 180 edges;
- widened curves (cubic and quadratic spines, dashed), rotated and scaled fills;
- figure eights (outlines that cross themselves), long polylines across the target;
- polygons on and off the 1/16 grid of the exact half-plane test, left and right of x = 1024, at
  raster scales 0.5 to 3 and sample grids 1, 4 and 8, and a comb of 300 teeth whose rows cross more
  segments than a tile row lists.

## Where the time went

The coverage pass of a path (`PathRasterizer.wgsl`) evaluated every texel of the path's bounding
box: for each of its sample rows, every segment of the path. A thin outline has a large box and many
segments, and almost none of them is near a given texel:

- a 1 px outline of a 48-point line has about 96 segments; the box of a large card is about
  760 x 200 texels, so 152,000 texels x 4 sample rows x 96 segments, for a line that covers about
  2,000 texels;
- each of the 600 polylines visits about 64 segments per sample row of every texel of its box.

The cost follows the box area times the segment count, which is why the host saw it follow the
pixel area of the paths and not their number. Uploads were not the cause: the coverage is computed
on the GPU into a staging buffer and copied into the atlas there, and a path whose content and
transform did not change keeps its tile in the atlas (the content-keyed path atlas): the `static`
mode of the benchmark rasterizes nothing.

## What changed: tiled coverage

The single-path entries (`cs_tiled_single_path`, `cs_tiled_linear_path`, `cs_tiled_cubic_path`)
replace `cs_main_single_path`, `cs_main_linear_path` and `cs_main_cubic_path` for the native engine,
in path fills and in clip paths. The dispatch is unchanged: a workgroup of 16 x 16 invocations owns a
tile of 64 x 16 texels.

1. The workgroup clears its counts and sums and computes the Y of the tile's sample rows once. The
   clear is the pass's own: WGSL zero-initializes workgroup memory, but a WebGPU implementation may
   compile compute pipelines without that initialization (wgpu-native does, and the engine runs on
   it when a host resolves its procedures), and a pass would then start from what an earlier
   workgroup left in the same memory.
2. Its invocations visit the path's segments once, together, and sort each against the tile's
   sample bounds:
   - a segment above, below or left of every sample of the tile adds nothing to it;
   - a line right of every sample crosses each sample row it spans at every sample of the row: its
     direction goes into those rows' backdrop (a difference array, summed after the pass);
   - any other segment is listed in the rows of texels its Y range meets.
3. Each texel visits only the segments listed for its row, starting from the row's backdrop. A row
   that lists none takes the backdrop alone. For a line, the intersection and the terms of the exact
   half-plane test that do not depend on the texel are computed once per sample row.

The coverage is the one of the untiled entries, texel for texel:

- winding is an integer sum, so the order in which segments are visited does not matter;
- every visit keeps the arithmetic of the untiled code (`add_segment_winding`, extracted unchanged
  from `row_winding_classified`; for lines, the same exact half-plane test on the 1/16 grid and the
  same floating intersection otherwise);
- a left or right test keeps a margin above the rounding of an intersection's X;
- a sample row's Y is computed once and read by every texel of the row;
- curves are listed unless they are above, below or left of the tile (their control points bound
  them); arcs and rational curves are always listed;
- a row that lists more than 64 segments evaluates every segment, as untiled.

The untiled entries stay in the shader for the managed path atlas.

## Numbers

Apple M3 Pro, before (the base of this branch) and after, the same benchmark binary run against
each library, three interleaved rounds of 40 frames, medians: GPU time per frame from the frames sent
back to back (ms), the submit call (ms) and its instructions (M). Another process used the machine
at the same time; the instruction counts do not depend on it.

| Scene | GPU before | GPU after | Submit before | Submit after | Instructions before | Instructions after | Coverage, kB |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| spark large, area | 3.16 | 0.78 | 0.117 | 0.103 | 0.99 | 0.99 | 692 |
| spark large, outline 1 | 5.32 | 0.63 | 0.127 | 0.116 | 1.09 | 1.09 | 756 |
| spark large, outline 2 | 5.54 | 0.61 | 0.126 | 0.116 | 1.10 | 1.10 | 762 |
| spark large, area + outline 1 | 8.35 | 0.93 | 0.153 | 0.129 | 1.30 | 1.30 | 1,447 |
| spark small, area + outline 1 | 13.94 | 2.67 | 0.968 | 0.920 | 11.04 | 11.03 | 2,772 |
| spark small, area + outline 2 | 14.24 | 2.74 | 0.977 | 0.904 | 11.01 | 11.01 | 2,813 |
| lines 600 x 32, outline 1.5 | 39.00 | 7.83 | 2.629 | 2.545 | 32.35 | 32.36 | 6,361 |
| long lines 60 x 128, outline 1 | 580.42 | 18.00 | 1.096 | 0.971 | 9.64 | 9.64 | 21,304 |
| small shapes 1500 | 7.41 | 6.63 | 2.807 | 2.833 | 43.60 | 43.57 | 11,748 |
| spark large, stroke 1 | 0.14 | 0.14 | 0.088 | 0.087 | 0.85 | 0.85 | 0 |
| spark large, area + stroke 1 | 3.17 | 0.53 | 0.159 | 0.158 | 1.60 | 1.61 | 692 |
| spark small, area + stroke 1 | 5.21 | 1.67 | 1.567 | 1.508 | 19.00 | 19.04 | 1,390 |
| lines 600 x 32, stroke 1.5 | 4.82 | 4.96 | 4.406 | 4.772 | 52.03 | 52.05 | 0 |
| long lines 60 x 128, stroke 1 | 1.62 | 1.62 | 1.521 | 1.484 | 19.37 | 19.34 | 0 |

- `small shapes 1500` is the check that small paths do not pay for the tiling: 1,500 stars of ten
  lines and shapes of four cubics, 12 to 30 px, every frame turned.
- The CPU side is unchanged: the instructions of the submit are the same, and the walls are within
  noise. The rows of the stroke command change nothing in the engine; their GPU column is the CPU's
  time where the CPU is the slower (`lines 600 x 32, stroke`).
- Memory: the engine's census after 30 and after 300 frames is the same before and after (600
  polylines: 70.5 and 295.0 MB; small sparklines: 26.6 and 120.8 MB). The tiled entries use only
  workgroup memory (5 KB per tile). The growth with the frame count is the base's: every frame draws
  new paths, and the path cache keeps their tiles.
- The wait after a single frame depends on the GPU's clock: over 300 frames the 600 polylines wait
  14 ms per frame after the change, where the same frames back to back take 7.7 ms; the GPU lowers
  its clock while it waits for the CPU between short frames. The back-to-back column is the GPU's
  time.
- The group benchmark (`progpu_native_group_benchmark 200 steady`), eight interleaved rounds: every
  frame within 2 % (path groups, one changed: 0.160 to 0.166 ms before, 0.157 to 0.167 after). Two
  earlier rounds of the new build measured 0.26 ms for that frame while another process loaded the
  machine; the rounds after them did not repeat it.

## Quality

- Every image the benchmark dumps (the five quality sheets and the first frame of the 14 scenes) is
  identical, byte for byte, to the base: 0 differing pixels.
- The native suite: 47 of 48, as on the base (`progpu_native_internal_tests` stops at the RGB glyph
  test that #456 fixes). `verify_group_pixels` passes.
- The text gate (`eng/native-text-quality.py`, 594 images): every image identical to a render of
  the base, and the same 840 of 978 invariants hold, with no new failure. One image of the base is
  not stable from run to run: two renders of the base differ in
  `groups/nested/matrix/cjk-large/rgb-fir5-dark-on-light-x2` by 716,347 pixels, and the new build
  equals one of them. Text does not use the path coverage entries.

## Strokes: the engine's stroke command

The engine already has a stroke command, `DRAW_STROKE_BATCH` (`draw_strokes` in the scene writer):
a pen (thickness, joins, caps, miter limit, dashes) and the points of polylines or splines. Each
segment becomes a quad whose coverage the fragment shader computes analytically, and joins and caps
are pieces of their own; no coverage pass, no atlas. It is what a host should send for a stroke.

| Scene | Outline, tiled: GPU | Stroke command: GPU | Outline: instructions | Stroke command: instructions |
| --- | ---: | ---: | ---: | ---: |
| spark large, 1 px | 0.63 | 0.14 | 1.09 | 0.85 |
| spark small, area and 1 px | 2.67 | 1.67 | 11.03 | 19.04 |
| lines 600 x 32, 1.5 px | 7.83 | 1.6 (GPU wait) | 32.36 | 52.05 |
| long lines 60 x 128, 1 px | 18.00 | 0.8 (GPU wait) | 9.64 | 19.34 |

- The command tessellates on the CPU: 52 million instructions for 19,200 points (4.4 ms), against
  32 million for the same outlines filled as paths (2.5 ms). A host that sends the command does not
  widen its strokes any more, which its own CPU paid for before; the engine's CPU time per stroke is
  of the same order as the outline's.
- Its pixels are those of the engine's own stroker (analytic coverage per piece). Against the
  benchmark's outlines (4 x 4 samples, the benchmark's own miter rule), the frame of the large sparklines
  differs in 10,136 of its 1,600,000 pixels, 153 of them by more than 32 of 255 (at sharp joins).
- With `PROGPU_NATIVE_SCENE_FRAME_CAPTURE_CPU_STAGES` the engine also finds which uploaded bytes
  only moved, which costs more than the upload: the stroke frame of the 600 polylines takes 56 ms of
  CPU with it and 4.4 ms without. Frame times of a host should be taken without that flag.

## Left out

- **Sparse coverage.** What is left of an outline's cost is its box: every texel of the box is
  written to the staging buffer, copied into the atlas and composited. For the 60 long polylines
  that is 21 MB per frame and about 6 ms of the 18 ms; the 600 polylines, about 4 of 8 ms (measured
  with the texel loop and the sort removed). Keeping only the tiles a path touches, and compositing
  only those, needs an atlas of tiles instead of one rectangle per path, and a composite per tile.
- **Strokes expanded on the GPU.** The stroke command's tessellation runs on the CPU (above). Its
  segments as instances, with joins and caps in the shader, would remove that work; the command
  already draws at GPU speed, so the host's switch to it comes first.
- **Opacity folding.** A layer whose only reason is its opacity could draw its content with the
  opacity in the brush, where the content does not overlap itself. The host's badges are a rounded
  background with text on it: the text overlaps the background, and folding would show the
  background through the text. They keep their layers. Drawing such small layers together, in one
  pass before the root pass, would keep the pixels and save the passes; it is a change to the layer
  passes, not to paths.
- **Coverage kept across changes.** A path whose content and transform did not change already keeps
  its tile (the `static` mode rasterizes nothing). A path that only moves by whole pixels could keep
  it too, as the group pages keep translations; that is the "late translation" of
  docs/native/retained-groups.md.
- **Tried and not kept:**
  - the listed segments copied into the workgroup's memory (12 KB of segments per tile): the
    600 polylines took 29 ms instead of 11.5, the long polylines 80 ms instead of 23 (fewer
    workgroups in flight);
  - one list per tile instead of one per row of texels, and a test of each texel against a line's X
    range before the exact test: within noise of the version kept;
  - the version kept computes the intersection and the exact test's segment and row terms once per
    sample row: 11.9 to 8.6 ms for the 600 polylines, 27 to 17 ms for the long ones.
