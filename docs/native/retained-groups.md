# Retained groups: groups and deltas

This is the design of proposal 3 of #462: **retained groups that cost nothing when unchanged**. It
is issue #469. It answers the questions of the issue with a decision and its reason each.

- #470 implements it in the engine.
- #471 implements uploads per group.
- #472 implements the Rust API.
- FerroUI #1543 maps FerroUI's composition onto it.

It builds on:

- the scene stream and its Rust writer (#457);
- the one-call submit (#468);
- the bundles kept by content (#439);
- the retained pages that upload only what changed (R4, #445 to #448);
- the frame counters (#463).

## Where the time goes today

- A host sends a whole scene, and the engine compiles it whole: it validates it, resolves the
  states, applies each draw's transform on the CPU (`apply_semantic_transform`), and builds the
  pages and the span command lists.
- Retained pages (R4) and kept bundles (#439) make the GPU side of an unchanged part cheap. The CPU
  side is still paid for every command, every frame.
- #468 measured it: a frame of 10,000 commands in 1,000 layers costs 42 ms of engine work, against
  0.2 ms to write the stream.
- On FerroUI's Skia backend the same structure shows up two ways:
  - the band threads replay unchanged pictures (81 to 83 % busy);
  - the UI thread pays for the commit of the frame.

Groups make the unit of work the part that changed.

## What a group is

**Decision:** a group is a node of a tree that the host owns and names, with its own commands.

| Field | Meaning |
| --- | --- |
| `id` | A `u64` the host chooses, unique within a scene. The engine never reuses or invents ids. |
| `parent`, `index` | Its place: the parent's id (0 for the root) and its order among its siblings. |
| `transform` | An affine 2D transform from the group's coordinates to its parent's. |
| `clip` | None, a rectangle, a rounded rectangle or a geometry, in the group's coordinates. |
| `opacity` | Applied to the group as a whole, as a layer composite. |
| `effect` | Optional: a layer effect of #458, or the effects of #475 later. |
| `content` | The group's own commands, drawn before its children: a scene stream fragment. |

The content of a group is a **complete scene stream of its own**: a header, the group's own brushes,
states and resources, and its commands, in the group's coordinates.

- Reason: a fragment with its own tables needs no remapping. #449 found that splicing spans into one
  stream needs the brush, state and resource indices of every payload remapped per kind of command.
  A group's stream is validated by the same validator, written by the same writer (#457), and cached
  by its content hash.
- Resources that many groups draw are named by **shared ids** instead of being copied into each
  group:
  - images and glyph faces already have their identity;
  - paths get one in the same way. A frame record registers a path resource by id, and a group
    draws it as #453 draws a path resource again.

How groups relate to what exists:

- **Groups rendered before the root pass (#455).**
  - #455 finds plain groups in a whole scene and draws them on pages. With retained groups the
    engine knows the groups without searching, and a group's page placement can be kept between
    frames.
  - The plainness rule of #455 decides which groups can go on pages. A group with a backdrop, an
    effect, a mask or another blend keeps its own pass, as there.
- **Scenes kept per target (#454).**
  - A group tree belongs to a scene id, so each target keeps its own tree.
  - The scene store keeps the trees of the scenes it is not rendering, within its byte budget, and a
    target finds its tree as it left it.
  - Ids are per scene.
- **Path resources drawn again (#453).** That reuse is within a stream. Shared path ids extend it
  across groups.

## What a delta is

**Decision:** a frame of a host that uses groups is a **delta stream**: a scene stream whose header
says it is a delta, with records instead of draw commands.

- It is submitted with the one call of #468 (`progpu_native_engine_submit_scene_stream`), which
  takes either kind of stream.
- The records apply in order. A delta with no records is a frame where nothing changed.

| Record | Fields | What it does |
| --- | --- | --- |
| `GROUP_ADD` | id, parent, index, transform, clip, opacity, effect | Creates a group with no content, at its place. |
| `GROUP_REMOVE` | id | Removes the group and its subtree. |
| `GROUP_CONTENT` | id, fragment | Replaces the group's commands with a scene stream fragment (an offset and size in the delta's arena). |
| `GROUP_PROPERTIES` | id, mask, transform, clip, opacity, effect | Changes the properties the mask names. |
| `GROUP_MOVE` | id, parent, index | Moves a group (with its subtree) to another parent or position. |
| `RESOURCE_SHARED` | id, kind, payload | Registers or replaces a shared resource: a path, or a brush table that many groups use. |
| `RESOURCE_RELEASE` | id | Releases a shared resource. |

- A group's content that did not change is not in the delta at all: neither written by the host,
  nor sent, nor validated, nor compiled.
- The validator checks a delta as a whole before anything applies: every id it names, the tree
  staying a tree, the fragments validating. A delta that fails leaves the tree as it was, as #449
  does for byte deltas.
- Byte-range deltas (#449) remain for hosts that send whole scenes; a host with groups has no use
  for them.

### What changes without encoding the group again

**Decision:**

- **Any transform: no re-encoding.** The content of a group is compiled in the group's own
  coordinates.
  - The group's full transform, the product of its ancestors', lives in a per-group slot of a
    uniform buffer.
  - The vertex stage of every family (analytic, path, glyph, image) reads that slot by a dynamic
    offset.
  - A transform delta writes 24 bytes into the slot. The group's command lists and bundles are
    replayed as they were.
  - This moves the transform of a group from the CPU (today's `apply_semantic_transform` per draw) to
    the GPU. A draw's own state transform stays where it is, inside the group's content.
- **Opacity: no re-encoding.**
  - A group with an opacity below one is drawn into a layer, and the opacity is a uniform of its
    composite.
  - Going from one to below one, or back, adds or removes that layer: the composite is encoded once,
    and the content's lists are not.
- **Clip.**
  - A rectangle clip is a scissor of the pass. A bundle cannot carry a scissor, so it is set before
    the group's bundles run. Changing it, or translating it with the transform, re-encodes nothing.
  - A rounded rectangle clip is an analytic mask in a pooled uniform slot (#440). Changing it writes
    the slot.
  - A geometry clip is rasterized into a mask again when it changes. The content is not re-encoded.
- **Effect parameters:** the uniforms of the effect pass change. A different kind of effect makes its
  pass again, not the content.
- **Move and order:** the parent's replay list changes, the moved group's lists do not.

So the issue's minimum (a transform, an opacity and a translation-only clip) changes without
re-encoding, and so does every other property but the content.

## What the engine keeps per group

**Decision:**

- **The compiled content:** the span command lists of #439, with bundles kept by the content of
  their lists. A group's lists are its own, so a list is made again only when the group's content
  changes.
- **The GPU data:** vertices, instances, brushes and glyph quads, in R4 pages that the group owns or
  shares by content (#471). An unchanged group writes none of its bytes; a changed group writes its
  own pages.
- **The transform slot, and the scissor, mask slot and composite** that its clip and opacity need.
- **Bounds:** the bounds of its own content in its coordinates, and of its subtree in its parent's.
  - They are used to cull groups outside the target or the dirty region.
  - They are what damage regions (#476) are made of: a group whose content or properties changed
    marks its old and new bounds dirty.
- **The content hash** of its fragment: a `GROUP_CONTENT` whose fragment has the hash the group
  already has is a hit, not a compile. This is the snapshot hit of `update_scene`, per group.

## What is encoded again when a group's commands change

**Decision:** only that group.

- A parent's replay list refers to a child by its id, not by its bundles: it reads "draw group 42"
  at the child's place.
- WebGPU bundles cannot call other bundles, so a parent's list is cut at each child. The parts
  between children are its own spans, kept as bundles as #439 keeps them, and the child's spans run
  in between.
- A child that changes makes its own lists again, and the parent's parts and their bundles stay as
  they were.
- The root pass is that same walk from the root: it replays parts and children in order, and has no
  encoding of its own to rebuild.

## Lifetime and memory

**Decision:**

- **When a removed group's resources are freed.** A removed group leaves the tree at once. Its
  pages, slots, lists and bundles are released when the last submission that used them has
  completed, through the existing retirement of temporary resources by submission index.
- **Shared resources** are counted by the groups that name them. A `RESOURCE_RELEASE` drops the
  host's reference; the resource goes when no group names it.
- **Budget (#477).**
  - Each group's GPU memory (pages, bundles, layers, masks) counts against the engine's resource
    budget.
  - Over budget, the engine drops the **compiled form** of the groups drawn longest ago: their
    bundles, lists and pages. It keeps their fragments, which are small and on the CPU.
  - A dropped group is compiled again from its fragment the next time it is drawn. That costs one
    compile, and the counters show it as a group re-encoded.
  - The host's tree is never changed by the budget: a group the host added stays until the host
    removes it.
- **Device loss:** the tree and the fragments survive in CPU memory, and every group is compiled
  again on the new device. The kept scenes of #454 do not survive device recovery today; the group
  tree does, because the host would otherwise have to send every fragment again.

## Threading

**Decision:** a host writes the deltas of different subtrees on several threads, and submits once.

- A delta's records are independent of each other's arenas: a group fragment carries its own tables,
  and shared resources have ids, not indices. So each thread writes its records into a `FrameWriter`
  of its own (#472).
- The submit takes the parts in the host's order: the records of a part apply after those of the
  parts before it. The host keeps parent-before-child order across parts, as FerroUI's band threads
  already keep their bands in order.
- The engine applies a delta on its owner thread, as today. The part of a changed group's work
  that reads only the group runs on worker threads when a frame has enough of it (step 18 of
  stage 2): the check and hash of each fragment of a delta, and the stream each changed group is
  compiled from. Render bundles could be encoded on any thread of the device; the compiles still
  write their GPU data on the owner thread (see Left to do).

## The mapping for FerroUI (FerroUI #1543)

- **One group per server composition visual that FerroUI keeps:**
  - container visuals: children only;
  - draw-list visuals: content, the render data of `ServerCompositionDrawListVisual`.
- The group's properties come from the visual: its own transform (offset and render transform), its
  own clip rectangle, its opacity and its effect.
- **Fragments become groups.** `IDrawingContextImplWithFragments` already lets FerroUI keep the
  content of a visual and draw it again while it does not change.
  - On the ProGPU backend, `end_fragment` returns the group's id.
  - `draw_fragment` becomes "this group's content is unchanged": no `GROUP_CONTENT` record.
  - A visual whose render data changed sends `GROUP_CONTENT` with its new fragment, written with the
    writer of #457.
- **A frame where only a scroll offset changed:**
  1. FerroUI's render thread sends one `GROUP_PROPERTIES` record for the scrolled content's visual:
     its new transform.
  2. If virtualization realized items that came into view, it sends their `GROUP_ADD` and
     `GROUP_CONTENT`, and `GROUP_REMOVE` for the items it recycled away.
  3. The engine writes one transform slot, culls by the stored bounds, and replays the root pass.
  4. The counters show zero groups re-encoded and zero content bytes uploaded for the visible items
     that were already there.

## Counters

The frame counters of #463 already reserve `groups_reencoded`, `groups_reused` and
`groups_removed`. #470 fills them and adds the bytes uploaded for groups. The tests of #470 and #471
are written against them:

- a frame with no delta encodes nothing and uploads nothing;
- a transform-only delta re-encodes nothing and uploads the slot;
- a replaced group re-encodes itself only;
- 1,000 groups with one changed per frame show one group re-encoded.

## Memory

`progpu_native_engine_get_memory_census` reports an engine's memory by owner, for measurement and
diagnostics (a debug call: it walks every group, so it is not for frames; the frame counters of
#463 are not on this stack).

- **GPU owners** count the bytes of the buffers and textures the engine holds, as the GPU memory
  snapshot does, each resource under the first owner that names it: the glyph, colour glyph and
  path atlases; the clip textures; the shared pages of the group trees; each group's own buffers
  (the analytic page, brushes, stops, text styles, glyph instances and path vertices and indices
  of its compiled scene); the groups' transform slots; the engine's own compiled scene; layers,
  effects and pictures; the raster work still in flight; and everything else (`other`). The census
  and the snapshot name the same resources (`verify_group_compile_threads` checks it).
- **CPU owners** count the heap bytes the capacity of the engine's containers reserves: the group
  trees with their fragments; the streams each group is compiled from (with the prepared ones);
  each group's compiled scene (its record, family pages, command lists and arrays); the mirrors of
  its buffers (`range_upload_mirror`); the shared pages; the engine's own compiled scene and
  snapshot; the glyph caches (atlas tiles, registered outlines, raster records); the path atlas
  cache; and the parked scenes. A hash container counts its buckets and one node per element.
- **The glyph atlas:** its edge, the tiles it keeps, the texels the tiles cover with their gutters,
  the texels of the rows its shelf packing opened, its epoch, growths and clears, and since the
  engine was made the tiles rasterized, the bytes uploaded for that work, the calls with raster
  work and the outlines a rebuild found in the atlas.
- **Counts** of the bind groups and render bundles the compiled scenes and pages own.

The census of the group benchmark (three trees of 1,000 groups: analytic, glyph and path; then the
frames of the benchmark, which add the whole scene to the engine) after step 18, in MB, with the
buffers, textures or entries of each owner:

| Owner | Trees built | After the frames | After the many-changed frames |
| --- | ---: | ---: | ---: |
| GPU glyph atlas | 1.0 (1) | 1.0 (1) | 1.0 (1) |
| GPU path atlas | 1.0 (1) | 1.0 (1) | 1.0 (1) |
| GPU group pages | 7.1 (14) | 7.1 (14) | 7.1 (14) |
| GPU group own buffers | 200.1 (16,000) | 200.1 (16,000) | 200.1 (16,000) |
| GPU group transform slots | 0.7 (3,000) | 0.7 (3,000) | 0.7 (3,000) |
| GPU engine scene | 0.1 (1) | 2.4 (5) | 0.1 (1) |
| GPU raster staging, other | 0.03 (13) | 0.0 (3) | 0.0 (3) |
| **GPU total** | **210.1** | **212.5** | **210.1** |
| CPU group trees | 7.0 (3,000) | 7.0 | 7.0 |
| CPU group streams | 7.0 | 7.0 | 7.2 |
| CPU group compiled scenes | 82.2 (3,000) | 82.2 | 82.2 |
| CPU group mirrors | 3.5 | 3.5 | 3.5 |
| CPU group pages | 7.2 (3) | 7.2 | 7.2 |
| CPU engine scene | 0 | 7.4 | 0 |
| CPU glyph and path caches | 0.004 | 0.004 | 0.004 |
| **CPU total** | **106.9** | **114.3** | **107.2** |
| Process heap in use (all of it) | 156.2 | 155.9 | 149.0 |

What the census shows:

- **The groups' own buffers are 95 % of the GPU memory**, about 67 KB per group, and almost all of it
  is the floor of a buffer's first size, made for a whole scene: 16 KB of brushes per group, 64 KB
  of glyph instances per glyph group, 64 KB of path vertices and 16 KB of path indices per path
  group. The groups use a few hundred bytes of each. The root pass over the shared page does not
  draw from them at all. Step 20 sizes them to what they hold (7.8 MB) and writes them only when
  they are drawn: the GPU total of the benchmark is 17.8 MB.
- **A group's compiled scene is 27 KB of CPU memory**, of which 3.4 KB is its record and about
  18 KB the first reserve of its brush page (64 brushes and 64 stops); a group uses one or two.
  Step 20 reserves by the commands: 9.5 KB per group, the CPU total 49.8 MB.
- The glyph atlas of the benchmark holds 4 tiles (676 texels of its 1,048,576); its first size of
  1,024 by 1,024 texels is a floor. The transforms of the text gate sample the atlas with
  filtering, and their pixels depend on the atlas size (the `#shared-engine` defects of
  docs/native/text-quality-gate.md), so the floor stays.

## What is left out

- **Caching a group's pixels** (a bitmap cache) is not part of a group. A host that wants it uses a
  layer with a cache, as today.
- **Hit testing over groups** stays with the existing GPU hit testing of a scene: a group tree
  flattens to the same primitives. Doing it per group is a later step.
- **The C++ builder** gains a group writer only if a C++ host asks for one; FerroUI writes from Rust.

## Implementation status

This section records how far #470 has come, so that the work can be picked up where it stopped.

### Stage 1: flattened groups (done)

- `src/Scene/progpu_native_group_tree.hpp` holds:
  - the tree of one scene (`groups::tree`), with a delta checked as a whole before any record
    applies;
  - a C++ delta writer (`groups::delta_writer`);
  - the flattener (`groups::flatten`).
- In the C ABI (`progpu_native.h`):
  - the delta records `PROGPU_NATIVE_SCENE_COMMAND_GROUP_ADD` to `GROUP_MOVE`, with the
    `progpu_native_scene_group_record` and `progpu_native_scene_group_properties` records;
  - `progpu_native_engine_apply_group_delta` and `progpu_native_engine_get_group`;
  - `progpu_native_engine_submit_scene_stream`, which takes a delta: it applies the delta, flattens
    the tree when it changed, and renders the flattened scene.
- Flattening:
  - It copies each fragment's arena as one block and moves its resource indices past those before
    it: the command `state_index` and `resource_index`, the state's `mask_resource_index`, the
    layer's mask and effect indices, the draw's `brush_resource_index`, and the glyph run's
    `style_resource_index`.
  - It composes the group's full transform into states and masks, and maps rectangles (state clips,
    layer bounds, command bounds).
  - A group with a transform is wrapped in a `SAVE` of a state of that transform. A clip or an
    opacity below one becomes a layer; a rounded clip adds a rounded mask.
  - Resource ids are renumbered in drawing order. A resource keeps its generation while its content
    hash is unchanged and takes the scene generation when it changes
    (`groups::resource_identity`, kept per scene in the engine). The engine requires this.
- Limits of stage 1:
  - Group transforms must be axis-aligned.
  - Fragments may hold only the kinds `groups::fragment_supported` lists.
  - Anything else is refused as `PROGPU_NATIVE_SCENE_VALIDATION_UNSUPPORTED`.
- Tests:
  - `group_deltas_build_the_tree_and_refuse_as_a_whole` in the internal tests;
  - `verify_group_pixels` in `progpu_native_direct2d_webgpu_tests`: groups against the same scene
    written whole, byte for byte in pixels, a frame with no delta as a snapshot hit, a second frame
    with a moved group and a replaced content, and a refused delta.
- Numbers: `samples/progpu_native_group_benchmark.cpp` (built with `PROGPU_NATIVE_BUILD_SAMPLE`),
  1,000 groups of six shapes, medians on an Apple M3 Pro:

  | Frame | Whole scene | Groups, flattened |
  | --- | ---: | ---: |
  | Nothing changed | 3.6 to 3.8 ms | 0.33 ms |
  | One group changed | 3.8 to 4.0 ms | 4.1 to 4.3 ms |

### Stage 2: compiled per group (route A, steps 1 to 21 done)

Each step is committed on its own. After every step the full native suite and the group benchmark
must give identical pixels, and the same time for steps that change no behaviour.

How a step is measured:

- The full native suite (`ctest` in the native build): 47 of 48 pass on this base. The one failure
  is `progpu_native_internal_tests`, which stops at
  `semantic_scene_builder_rgb_transport_is_owned_and_atomic` (the RGB glyph test that #456 fixes),
  so the internal tests after it do not run. `verify_group_pixels` runs in
  `progpu_native_direct2d_webgpu_tests` and passes.
- The group benchmark, in A/B: keep a copy of `libprogpu_native.dylib` of the base and of each
  step, run one build of the benchmark against each library in turn (found through
  `DYLD_LIBRARY_PATH`), interleaved over several rounds, and compare the means of the medians. One
  run of one build varies by about 2 %; the order of the builds within a round does not matter.
  The benchmark only uses the C ABI, so its newest build runs against every library.
- The layout of `progpu_native_engine` alone moves a frame by about 1 %: with the compiled scene
  placed among the engine's fields, a frame cost 1 to 1.5 % more for code that did not change.
  The compiled scene therefore comes after the other fields, and what stage 2 adds to the engine
  comes after it. Check a step that adds or removes engine fields against this before looking for
  a cause in the code.
- The group benchmark has a `steady` mode, which keeps the CPU busy for 6 ms after each round of
  frames. The CPU lowers its clock while it waits for the GPU between frames, and the shorter the
  group frames are, the lower it goes: from step 7 on, the group frames are so short that the
  whole-scene frames of the same run look 10 % slower in the default mode, with no change to their
  code. In `steady` mode they are the same as on the base. Builds are compared in both modes.

Numbers, means of interleaved runs (five rounds each) on an Apple M3 Pro, in ms. The first table
is from the benchmark before step 5 (four frames), the others from the benchmark of step 5, which
adds the frame where one group only moves:

| Build | Whole, one changed | Whole, unchanged | Groups, one changed | Groups, no delta |
| --- | ---: | ---: | ---: | ---: |
| Base (stage 1) | 3.87 to 3.90 | 3.67 to 3.71 | 4.16 to 4.20 | 0.335 to 0.341 |
| Step 1 | 3.90 to 3.92 | 3.71 to 3.73 | 4.21 to 4.22 | 0.336 to 0.338 |
| Step 2 | 3.85 to 3.86 | 3.67 | 4.15 to 4.16 | 0.336 to 0.339 |
| Step 2 with the release | 3.88 | 3.68 | 4.16 | 0.336 |

| Build | Whole, one changed | Whole, unchanged | Groups, one changed | Groups, no delta | Groups, one moved |
| --- | ---: | ---: | ---: | ---: | ---: |
| Base (stage 1) | 3.83 | 3.66 | 4.09 | 0.337 | 3.63 |
| Step 3 | 3.82 | 3.64 | 4.04 | 0.334 | 3.64 |
| Step 4 | 4.00 | 3.92 | 1.36 | 1.02 | 1.13 |
| Step 5 | 3.70 | 3.65 | 1.22 | 0.98 | 1.08 |

Steps 6 to 8, default mode (left) and `steady` mode (right), one run of each:

| Build | Whole, one changed | Whole, unchanged | Groups, one changed | Groups, no delta | Groups, one moved |
| --- | ---: | ---: | ---: | ---: | ---: |
| Base (stage 1) | 3.90 / 3.79 | 3.68 / 3.55 | 4.12 / 4.09 | 0.337 / 0.333 | 3.65 / 3.64 |
| Step 5 | 3.70 / 3.66 | 3.65 / 3.58 | 1.25 / 1.23 | 1.01 / 1.01 | 1.13 / 1.05 |
| Step 6 | 3.78 / 3.66 | 3.72 / 3.55 | 0.93 / 0.90 | 0.74 / 0.73 | 0.81 / 0.76 |
| Step 7 | 4.20 / 3.65 | 4.12 / 3.61 | 0.39 / 0.30 | 0.049 / 0.043 | 0.20 / 0.14 |
| Step 8 | 4.11 / 3.62 | 4.04 / 3.57 | 0.42 / 0.34 | 0.049 / 0.043 | 0.15 / 0.11 |

What the numbers say:

- Step 4 made a frame with no delta cost 0.98 ms instead of 0.34 ms. Its root pass replayed the
  1,000 groups as 1,000 draws, each with its own bind group and buffers: a profile put the time in
  `wgpuRenderPassEncoderEnd`, where wgpu records the pass into Metal (`drawIndexedPrimitives`,
  `setVertexBuffer`, `setFragmentBuffer` per group), and in the submit, which tracks every buffer
  the pass names.
- Step 6 (the root pass as render bundles) saves wgpu's checks but not the Metal calls or the
  tracking: 0.72 ms with no delta, still twice stage 1. Bundles alone are not enough.
- Step 7 (shared pages, #471) draws the tree in one call per run of groups under one scissor:
  1,000 groups are one draw. Every group frame is now below stage 1: about 0.05 ms with no delta,
  0.3 to 0.4 ms with one group changed (of which the compile of the group is under a tenth), and
  0.1 to 0.2 ms with one group moved.
- What a changed or moved frame still pays, by a profile of step 8: the submit and the start of
  the pass in wgpu and Metal (about half), the walk of the tree and `check_tree` (both visit every
  group on a frame with records), the compile of the group.
- The whole-scene frames of steps 7 and 8 look 10 % slower in the default mode only: in `steady`
  mode they are those of the base. Their code did not change; the group frames around them got
  short enough for the CPU clock to drop (see above).
- Step 8 against step 7: a moved group no longer makes the page look into every group (0.14 to
  0.11 ms in `steady` mode). Its one changed frame does less work and still measures about
  0.03 ms slower in both modes. The same clock effect works within a frame: adding back the scan
  of every group that step 8 removed (an experiment, not committed) makes that frame 0.035 ms
  faster again, and the benchmark mode that draws only changed frames gives 0.76 ms for step 7
  and 0.53 ms for step 8. Work taken out of a frame this short is not yet worth its time on this
  machine; it is kept because it scales with the groups that changed, not with the tree.

Steps 9 and 10, glyph groups. The benchmark of step 9 adds a second tree of 1,000 groups, each
a rectangle and a styled run of eight glyphs of four outlines, with the three group frames. On
the base (step 8) that tree takes the flattened path. Means of interleaved runs, default mode
(left) and `steady` mode (right), in ms:

| Build | Glyph groups, one changed | Glyph groups, no delta | Glyph groups, one moved |
| --- | ---: | ---: | ---: |
| Step 8 (flattened) | 5.72 to 6.11 / 5.65 to 5.80 | 1.51 to 1.61 / 1.49 to 1.54 | 5.18 to 5.43 / 5.09 to 5.27 |
| Step 9 | 2.87 / 2.38 | 1.98 / 1.65 | 2.51 / 2.10 |
| Step 10 | 2.06 to 2.07 / 1.59 to 1.64 | 1.33 to 1.41 / 1.09 to 1.15 | 1.50 to 1.58 / 1.21 to 1.28 |

- Step 9 compiles one group instead of the tree: a changed or moved glyph group costs half of
  the flattened frame. Its frame with no delta is slower than the flattened one: each group's
  glyph draw binds its own instance buffer and text bind group.
- Step 10 draws the glyphs from the page and moves a glyph group by writing its instances: about
  3.5 and 4 times faster than the flattened path for a changed and a moved group. A frame with
  no delta is 25 % faster than the flattened one, not more: rectangle and glyph run alternate in
  every group, so the root pass sets two pipelines and draws twice per group (see Left to do).
- The analytic group frames, measured with the benchmark of step 8 (no glyph tree), are those of
  step 8 in both modes (0.328 / 0.037 / 0.108 ms against 0.329 / 0.037 / 0.113 ms by default,
  0.361 / 0.047 / 0.129 against 0.363 / 0.043 / 0.130 in `steady` mode, one changed / no delta
  / one moved). In the benchmark of step 9 they look slower by default and in `steady` mode
  next to the faster glyph frames, and so do the whole-scene frames, whose code did not change:
  the clock effect described above.

Step 11, draws batched across groups, against step 10 with the benchmark of step 9. Means of
five interleaved rounds, default mode (left) and `steady` mode (right), in ms. This machine was
busier than for the tables above (the whole-scene frames measure 4.0 to 4.8 ms), so only the
rows of one table compare:

| Build | Glyph groups, one changed | Glyph groups, no delta | Glyph groups, one moved |
| --- | ---: | ---: | ---: |
| Step 10 | 1.92 / 1.73 | 1.32 / 1.19 | 1.47 / 1.32 |
| Step 11 | 0.97 / 0.91 | 0.21 / 0.19 | 0.56 / 0.52 |

The analytic group frames, with the benchmark of step 8 (no glyph tree):

| Build | Groups, one changed | Groups, no delta | Groups, one moved |
| --- | ---: | ---: | ---: |
| Step 10 | 0.454 / 0.375 | 0.058 / 0.050 | 0.152 / 0.152 |
| Step 11 | 0.441 / 0.356 | 0.056 / 0.051 | 0.153 / 0.149 |

- The glyph groups of the benchmark overlap: each run of eight glyphs reaches past its 18-unit
  rectangle into the next group, 20 units on, and the glyph quads reach 1 unit into the next row.
  Every group's rectangle must follow the glyphs of its left neighbour, so no order draws each
  family in one draw: the levels give 206 draws for the 2,000 of step 10 (the longest chain of
  overlapping draws across the 25 by 40 grid). A frame with no delta is 6 times faster, and
  well below the flattened path's 1.51 ms.
- A changed or moved glyph group makes the levels again (its bounds changed). A move keeps the
  draws read from the groups (`source_draws`) and makes only the levels, the order and the
  commands: about 0.2 ms of the moved frame for 2,000 draws. A changed group also reads every
  group's command list again, as step 10 did.
- The analytic tree has one key, looks at no bounds and measures the same or faster.

1. **The compiled scene as a structure** (pure refactor, done).
   - `semantic_compiled_scene` (`src/Backend/progpu_native_engine.hpp`) holds what `render_scene`
     compiles: the content hashes, the group page plan, the family pages (brush, text style,
     analytic, path, glyph, glyph keys, image, 3D, picture), the spans of the root pass with their
     command lists and kept bundles, the effect dispatches, the bundle key (valid, scene hash, size,
     DPI scale, counts) and the draw ranges of the path and glyph pages.
   - The engine reaches it through `compiled`, which points at its own `compiled_root`.
     `render_scene` takes `auto& compiled = *engine->compiled` once at its start; other code reads
     `engine->compiled->...`.
   - Left on the engine on purpose: the layer, root, advanced-blend and coverage slots, the layer
     vertex buffer and the cached layer identities. They are targets of the root pass, sized by the
     target; groups with layers keep the flattened path (step 4).
   - The engine cannot be copied any more: `compiled` points into it.
2. **Family data per compiled scene** (done).
   - Moved into `semantic_compiled_scene`, with what the CPU keeps of them:
     - the analytic materials (`analytic_brush_buffer`, `analytic_gradient_buffer`, their sizes,
       `analytic_material_owner_hash`) and `analytic_uniform_bind_group`, which names them;
     - the text styles (`text_style_buffer`, its size and owner hash) and `text_uniform_bind_group`;
     - the vector family (`vertex_buffer`, `index_buffer`, `vertices`, `indices`, the brush index
       lists, `brush_bytes`, the `geometry_*` keys);
     - the path family (`path_vertex_buffer`, `path_index_buffer`, their mirrors, `path_vertices`,
       `path_indices`, `path_brush_bytes`, the `path_*` keys);
     - the glyph instances (`text_vertex_buffer`, its mirror, `glyph_instances`,
       `glyph_source_alphas`, the `glyph_*` keys).
   - Stay with the engine: the frame uniform buffers and their bind groups, the pipelines, the glyph
     atlas with `glyph_rasters` and the atlas cache, and **the path atlas with `path_rasters`**.
     The path vertices hold coordinates in the path atlas, so a group whose content has paths could
     not be compiled on its own until the path atlas kept the placements of more than one compiled
     scene: done by step 12.
   - The image page (`image_cache`) moved with step 1. The engine's `image_vertex_buffer` and
     `image_index_buffer` belong to the direct image API, which the scene path does not use.
   - `release_compiled_scene()` releases what the structure `compiled` points at owns, and
     `release_compiled_scene(scene)` one it does not point at (a retained group's). The engine's
     destructor uses it for its own.
3. **A group compiled on its own** (done).
   - `groups::group_stream` (`src/Scene/progpu_native_group_tree.hpp`) writes the stream of one
     group's content with a transform composed into it, as `flatten` writes it within the tree: a
     `SAVE` of a state of that transform around the copied fragment, resources numbered in drawing
     order, generations kept while a resource's content is unchanged.
   - `compile_group` (`src/Scene/progpu_native_group_execution.cpp`) installs that stream as the
     scene `render_scene` reads by exchanging the engine's scene fields (snapshot, id, generation,
     hash, header, metrics) with the group's, and points `compiled` at the group's compiled scene;
     both go back when it returns. Nothing is parked, so the scenes kept per target (#454) never
     take the group's stream, and `select_retained_scene` sees the group's id as the active one.
   - With `semantic_compile_only` set, `render_scene` returns after the compile phase, before the
     replay pass: its spans stay in the group's compiled scene and the encoder stays open with the
     compute work of the compile.
   - The engine keeps a `semantic_group_compiled` per group with content, in a
     `semantic_group_tree_compiled` per scene id (`group_compiled`), and releases them with
     `release_group_compiled`.
4. **The groups replayed in one root pass** (done).
   - `render_group_tree` decides per tree: every group must have no clip and an opacity of one
     (`groups::drawn_without_layer`) and content that `groups::compiled_alone` accepts (analytic
     shapes in states without a mask). Any other tree keeps the flattened path of stage 1, and so
     do frames with damage, a mapped presentation or captured CPU stages. The check runs when a
     delta has records; its answer is kept with the tree.
   - It walks the tree in drawing order (a group's content, then its children), compiles the
     groups whose content, composed transform or target changed, and passes their compiled scenes
     in order to `replay_compiled_scenes`, which replays the spans of each in one pass and submits
     the encoder. A frame with no records replays the kept order without a walk.
   - The flattened stream of the tree is made again after frames drawn this way; a tree that goes
     to the flattened path releases the compiled scenes of its groups; removed groups release
     theirs.
   - Limits, each a reason a tree takes the flattened path:
     - **Paths:** done by step 12 (source paths still wait).
     - **Glyph runs:** done by step 9 (color glyphs, painted glyph runs and RGB glyph runs
       still wait: their atlas and paint bindings are per scene).
     - **Images, strokes, layers and masks in content:** not yet validated alone.
     - **Group clips and opacity:** wait for layers per group (a rectangle clip as a scissor, a
       rounded clip as a pooled mask slot, opacity as a composite).
5. **The transform slot** (done for the analytic family).
   - Each compiled scene of a group has `transform_uniform_buffer`: the frame uniforms with the
     group's translation as the late transform the vertex stage reads (`mvp`, as for static
     buffers). The analytic family's bind group names it in place of the frame uniforms.
   - A group whose content has no clip in its states (`groups::translates_late`) is compiled with
     the linear part of its full transform only, and its analytic vertices are marked static (shape
     type plus 200). A delta that changes only its translation, or an ancestor's, writes the 8 bytes
     of the translation into the slot and encodes nothing. A change of the linear part compiles the
     group again, since the antialiasing padding is computed for the scale.
   - Pixels: identical to the scene written whole for translations (the vertex stage adds the
     translation to the position the CPU computed with the linear part, which is the CPU's own sum
     when the linear part is the identity). `verify_group_pixels` moves a group with a child this
     way.
   - The path, glyph and image families read the slot when their content can be compiled alone.

6. **The root pass as render bundles** (done; now the fallback of step 7).
   - The root pass is cut into chunks of 64 consecutive groups (`semantic_group_root_chunk`). A
     chunk whose groups kept their compiles is replayed as render bundles, one per run of spans
     under one scissor. Each compile of a group has a serial of its own (`compile_serial`), and a
     chunk is keyed by the serials of its groups.
   - A chunk met with a new compile is replayed from the command lists and recorded the next frame
     that meets it unchanged (as the kept bundles of #439 are made the second time). A slot write
     changes what a draw reads, not the commands, so a move keeps the bundles.
   - 32 to 128 groups per chunk measure the same; 64 bounds both the groups a change sends back
     to the lists and the bundle executions of a frame.
   - Since step 7 the chunks draw only a tree the shared page cannot hold.
7. **Shared pages (#471)** (done for the analytic family).
   - `semantic_group_page` (one per tree, in `semantic_group_tree_compiled`) holds the analytic
     data of every group in drawing order: vertices, indices, brushes and gradient stops. Each
     group's place is its `semantic_group_placement`. Its indices are moved past the vertices of
     the groups before it, its vertices' brush indices past their brushes, its brushes' stop
     offsets past their stops.
   - A group that takes its translation late has it added to its vertices on the CPU, which is
     the sum the vertex stage makes with the slot (the late transform is otherwise the identity
     for these vertices), so the pixels stay those of the scene written whole. One bind group
     names the page's brushes and stops with the frame uniforms.
   - The root pass over the page is written once into a command store: each group's command lists
     with its analytic bind group and buffers replaced by the page's and its first indices moved;
     what sets the state already set is left out; an indexed draw that continues the one before
     with the same state joins it. Consecutive groups under one scissor become one draw. A group
     whose content has a clip in its states draws under its own scissor and keeps its translation
     in its vertices.
   - Writes: a frame with no delta writes nothing; a moved group writes its vertices (and the 8
     bytes of its slot, kept for the fallback); a group compiled again with the same sizes writes
     its own ranges; a change of the structure or of a group's sizes lays the page out again and
     writes it whole. The buffers grow by doubling and the layout is always compact, so adding and
     removing groups leaves no holes.
   - A tree the page cannot hold keeps the chunks of step 6: spans that are not plain command
     lists, more than 2^24 brushes (brush indices are vertex floats), or a buffer that cannot be
     made.
   - `verify_group_pixels` checks the one draw and the writes of a frame with no delta and of a
     move, and a tree with a group whose content has a clip in its states against the same tree on
     the flattened path (a frame that captures CPU stages takes it), through a move of that group
     with a child and a change that lays the page out again.
8. **The page looks only into groups compiled since they were placed** (done).
   - A placed compile was eligible and keeps its sizes and commands, so a frame reads for each
     group only whether its compile and translation are those placed.
   - A group compiled again gets a signature of what it adds to the root pass
     (`command_signature`: its spans' clips and command lists with its own analytic bind group and
     buffers taken out). The commands over the page are written again only when a signature
     changes, the page is laid out again or its buffers or bind group are made again. Step 15
     replaces the signature with the group's draws themselves.

   - Memory: `progpu_native_engine_get_gpu_memory_snapshot` counts the buffers of every compiled
     scene, the groups' included, and of each tree's page. `verify_group_pixels` adds and removes
     a group each frame for 10,000 frames, each drawn from the page in one call, and checks that
     the buffers and their bytes after the last frame are those after the hundredth.

9. **Glyph runs compiled per group** (done).
   - The problem: the glyph instances of a compiled scene name tiles of the engine's glyph atlas
     by their texel coordinates, and the commands of its spans name the atlas bind group. A full
     atlas is cleared and packed again from the origin with the payload of the compile that
     filled it, and a grown atlas is a new texture with a new bind group. The groups compiled
     before would then sample other tiles, or bind an old texture.
   - The options weighed:
     - *Pages of the atlas with a generation, and a group that names an evicted page compiled
       again:* the right unit of invalidation, but a page array changes the text shaders (a layer
       index per instance) and the bind group layout of every text pipeline.
     - *Growing the atlas instead of clearing it:* it already grows from 1,024 to 4,096 texels and
       keeps its tiles while it grows; at 4,096 it is 16 MB of R8 and cannot grow further, so a
       full atlas still has to drop tiles. Growth alone moves the problem, it does not solve it.
     - *Placements held by groups and kept while held:* needs a reference count per tile and an
       allocator that frees and reuses holes; the shelf packer cannot reuse a hole, and a tile
       no group holds is still worth keeping for the next compile that names the glyph.
   - The decision: **epochs of the atlas cache, with a second walk.** It is the first option at
     the granularity the packer has: the whole atlas is one page.
     - `glyph_atlas_cache` counts epochs: every `clear()` starts a new one. Within an epoch tiles
       are only added, never moved or overwritten, so instances built in an epoch stay valid while
       it lasts.
     - Each compiled scene records the epoch its instances were built in and the atlas bind group
       of that time (`glyph_atlas_epoch`, `glyph_atlas_bind_group`). A scene whose epoch or atlas
       bind group is not current prepares its glyph family again (the instances are built from
       the new tiles) and records its commands again; this holds for whole scenes too (a scene
       kept for another target, #454, after a group filled the atlas).
     - Each group records the same (`semantic_group_compiled::glyph_atlas_epoch`,
       `text_atlas_bind_group`). The walk of `render_group_tree` compiles again a group whose
       atlas changed. When a compile in the walk starts a new epoch (the atlas was full) or
       replaces the atlas texture (it grew), the groups compiled before it in the same walk name
       the old one: the tree is walked a second time, which compiles them again; their glyphs are
       then placed in the new epoch, after the glyphs of the group that filled the atlas. The
       second walk is a compaction: only the glyphs the tree draws are placed again.
     - If the second walk starts yet another epoch, the glyphs of the tree do not fit the atlas
       together, and the tree takes the flattened path until it changes (the flattened scene then
       fails the same way the whole scene would).
     - The atlas grows inside an open scene encoder: the copy of the old atlas is encoded after
       the raster work of the groups compiled before in the frame (not submitted yet) and before
       the work for the new atlas, and the old texture is released, not destroyed, so it lives
       until that encoder is done.
     - An abandoned scene encoder (a failed compile or replay) clears the atlas cache, since the
       raster work it held never runs.
     - Cost: a clear compiles every glyph group of the tree once; it comes after the atlas filled
       at its largest size, so after many frames of new glyphs. Growth compiles them once per
       doubling (twice in an engine's life).
   - What may be compiled alone (`groups::compiled_alone`): glyph runs (`DRAW_GLYPH_RUN`) of
     outlines carried or registered with the engine, styled or not, and text style tables.
   - Each compiled scene creates its own text style sentinel and text bind group
     (`create_compiled_text_bindings`); the text pipeline and the atlas stay with the engine.
   - `verify_group_pixels` compares a tree of glyph groups with the same tree on the flattened
     path through a move, a changed run and frames with no delta; then glyphs large enough that
     nine fill the atlas at its largest size, so that the atlas grows while the raster work of a
     group compiled before in the frame is pending, and later fills (each a second walk), over
     twelve frames of new glyphs.
10. **Glyph instances in the shared page** (done).
   - The page of a tree holds the glyph instances and text styles of its groups, each group's
     style indices moved past the styles before it (`fill_group_glyphs`). One instance buffer and
     one text bind group (the frame uniforms and the page's styles) serve the tree. The commands
     over the page replace a group's own text bind group and instance buffer with the page's,
     move its first instance to its place, and join a glyph draw with the one before when it
     continues it with the same state.
   - A group whose content draws glyph runs takes its translation late: it is compiled with the
     linear part of its transform, and the page adds the translation to its instance positions.
     That is the sum the CPU makes when it applies the whole transform (`transform_point` adds
     the translation last), so the pixels stay those of the flattened tree. A move writes the
     group's instances (and analytic vertices) in the page and compiles nothing.
   - The text vertex stage reads no transform slot: its late transform (`mvp`) would take the
     glyphs out of the certified coverage frame and change their pixels. A tree with a late
     glyph group therefore takes the flattened path when its page cannot be made.
   - `verify_group_pixels` checks that a moved glyph group writes its instances and compiles
     nothing, and replaces a glyph group by another for 2,000 frames with the memory flat.
11. **Draws batched across groups** (done).
   - The problem: the root pass over the page draws the groups in drawing order, so a tree whose
     groups each draw a rectangle and a glyph run alternates two pipelines: two draws per group.
   - Levels (`build_page_commands`): each draw of the root pass gets the lowest level above
     every earlier draw of another key it touches a pixel of, and not below an earlier draw of
     its key it touches. A key is the state, the scissor and the fixed parameters of a draw (base
     vertex; vertex count and first vertex of instanced draws). Draws of one key and level are
     one batch, drawn in drawing order, and the batches are drawn by level. Two draws that touch a
     common pixel are then drawn in drawing order; draws that touch none commute. Groups that do
     not overlap draw each family in one draw; groups that do draw as many as the longest chain
     of overlapping draws of alternating families.
   - Bounds (`page_bounds`) are taken from the vertex stages as the root pass runs them, with
     the frame uniforms of `create_uniforms` (`mvp` and `view` the identity):
     - analytic draws (`Vector.wgsl` `vs_main`): the vertex positions, for every shape kind but
       those the vertex stage moves itself (strokes and hairline lines 3, 5, 6, 19, 20, arcs 12,
       hairline caps and joins 22, 23, 3D 8, source coverage 26, 27); the late-transform padding
       of hairline and polygon SDF shapes is zero for the identity;
     - glyph draws (`TextGlyphGeometryCommon.wgsl` `text_glyph_vertex`): the four corners of each
       instance's quad, from its bearing and size over the DPI scale, scale ratio, bold offset and
       italic skew, along its basis.
     A draw's pixels are `[floor(min), ceil(max))` of its device coordinates, a sixteenth of a
     pixel wider on each side. Any other draw (another pipeline, its own buffers, a shape kind left
     out) has no bounds and is ordered after everything before it.
   - The page keeps the analytic indices and glyph instances in group order. A batch draws the
     ranges of its draws together, so the GPU buffers of those two hold the ranges in the order
     of the batches (`draw_map`, `permuted`, `batched_indices`, `batched_glyphs`); vertices,
     brushes, stops and styles keep the page's order. A write copies each draw's range to its place
     when the place is new or its group was touched, and writes the merged places.
   - The bounds are looked at only once a draw of a second key comes, so a tree of one key (the
     analytic benchmark) costs what it did. A tree whose draws do not read disjoint ranges in
     drawing order keeps drawing order.
   - A move changes bounds: when the order relies on them (`reordered`), the levels and the
     root pass are made again on a move, from the draws kept with the page (`source_draws`: a
     move changes no handle or range); the moved group's ranges are written at their places.
   - `verify_group_pixels` checks 16 glyph groups in a grid that do not overlap (two draws, pixels
     of the flattened tree), groups moved over earlier and later ones and back (two draws again),
     glyph runs that reach into the next group, a group without glyphs among them, a removed group
     and an added child, and 600 frames of moves and changes over each other, with the pixels
     compared every 50 frames and the memory flat.

12. **Paths compiled per group** (done).
   - The problem: the path vertices of a compiled scene name tiles of the engine's path atlas,
     and `render_paths` packed every compile from (2, 2), sharing a tile between paths of one
     compile only (by their offsets into the frame). A compile of one group overwrote the tiles
     of the others.
   - The path atlas cache (`progpu::native::path_atlas_cache`,
     `src/Backend/progpu_native_path_atlas_cache.hpp`) keeps the tiles across compiles. A tile
     is found by the content of its path: the segments and, for a boolean program, each node
     with its segments, checked against a copy the cache owns, with the bounds, raster scale,
     subpixel phases, fill rule, sample grid and the staging of signed winding compared bit for
     bit. The same path in another compiled scene (another group's, or the next compile of a
     whole scene) keeps its tile; only the paths the cache does not hold go into
     `path_rasters`, and so into the raster dispatches and the copies into the atlas. A compile
     whose paths are all in the cache creates no raster resources.
   - Epochs, as for the glyph atlas (step 9): every clear starts one, and within it tiles are
     only added. Each compiled scene records the epoch and the atlas bind group of its path
     vertices (`path_atlas_epoch`, `path_atlas_bind_group`); `compiled_payload_hit` requires the
     epoch, and `render_scene` prepares the path family again and records its commands again
     when either changed. Each group records them too (`uses_path_atlas`), and the walk of
     `render_group_tree` compiles a group whose path atlas changed, and walks a second time
     when a compile of the walk started a new epoch or replaced the atlas texture.
   - The atlas grows by copying its tiles into the larger texture (`resize_path_atlas` with
     `preserve_content`): into the open scene encoder, after the raster work of the groups
     compiled before in the frame, with the old texture released, not destroyed; without an
     open encoder, as a submission of its own. The texture is made with `CopySrc` for it.
   - When a new epoch starts: a tile that does not fit the atlas at its largest size (8,192
     texels), or a tile that would grow the atlas while its epoch placed more than twice the
     texels the compiled scenes of the epoch use. The cache counts both: `placed` grows with
     each tile, `live` is the sum over the compiled scenes of the tiles their last compile in
     the epoch used (`path_atlas_area`, kept with the compiled scene and released with it).
     The compile then places its paths again from the origin, once; the other compiled scenes
     place theirs when they are next drawn. Tiles of paths no scene draws any more (a path
     that changes every frame, a removed group) so go without growing the atlas, and a tree
     whose paths need a larger atlas grows it. A compile whose paths do not fit even after a
     new epoch fails as before, and a tree whose second walk starts yet another epoch takes
     the flattened path.
   - Direct path frames (`progpu_native_engine_render_paths` outside the scene path) start a
     new epoch and pack from the origin, as they always did. Their pixels and atlas places are
     those of before.
   - An abandoned scene encoder, and a compile that fails after it placed tiles, clear the
     cache: the raster work for those tiles never runs.
   - The group side: `groups::compiled_alone` accepts path fills (`DRAW_PATH` with path
     batches; source paths wait). A group that draws paths takes no late translation
     (`groups::translates_late`): the subpixel phases of its coverage and the exact pixel
     mapping of its quads are made from its full transform. A move compiles it again; for a
     move by whole pixels its paths keep their tiles and nothing is rasterized.
   - The shared page holds the path vertices and indices of each group after its analytic
     ones (`path_vertex_count`, `path_index_count` in its placement), with their brush indices
     moved past the brushes of the groups before it, as `fill_group` moves the analytic ones:
     a path's brush is one of the group's brushes. The root pass over the page replaces the
     group's path buffers and analytic bind group with the page's, so path draws are draws of
     the indices family with bounds from their quads (`page_bounds`, shape kind 4); bind group
     1 (the path atlas) gives them a key of their own, and they are batched across groups as
     the other families are.
   - The trap named before this step: with the page's bind group, the brush indices of the
     path vertices in the groups' own buffers would name the page's first brushes. Two ways
     were measured on the benchmark's path tree (1,000 groups, each a rectangle, two stars and
     a shape of cubics):
     - path draws keeping the group's own analytic bind group and path buffers: each path
       draw is a draw of its own without bounds, which orders every draw after it behind it;
     - path vertices and indices in the page (taken): the path draws are batched.
     Means of five interleaved rounds with the benchmark of this step, default mode (left) and
     `steady` mode (right), in ms (on the base the path tree takes the flattened path):

     | Build | Path groups, one changed | Path groups, no delta | Path groups, one moved |
     | --- | ---: | ---: | ---: |
     | Step 11 (flattened) | 9.66 / 10.21 | 1.09 / 1.16 | 8.80 / 9.12 |
     | Own bind group and buffers | 2.75 / 2.68 | 1.80 / 1.78 | 2.47 / 2.39 |
     | Path vertices in the page | 1.08 / 1.04 | 0.12 / 0.13 | 0.54 / 0.52 |

     With their own buffers, a frame with no delta is slower than the flattened path (one draw
     and a state change per path draw, and the draws after it cannot join a batch before it);
     in the page it is 9 times faster than the flattened path and 15 times faster than with
     their own buffers, and the changed and moved frames are 2.5 to 4.5 times faster than with
     their own buffers. The page is taken. The path draws of the benchmark's tree make 206
     draws with the rectangles, the chain of overlaps of step 11 (the quads of a path reach
     four texels of padding past its bounds, into the next group).
   - The analytic and glyph trees, measured with the benchmark of step 9 (no path tree), in
     `steady` mode, eight or ten interleaved rounds: frames with no delta and moved frames are
     those of step 11; a frame with one changed group measures 0.02 to 0.05 ms slower (0.344
     to 0.377 ms on step 11 against 0.371 to 0.430 ms, analytic; 0.79 to 0.85 against 0.81 to
     0.89, glyph), about 8 %. Ruled out by variants measured the same way: the walk's look at
     the atlases (each group's check now runs only when the atlases are not those the tree
     recorded at its last walk), the place of the new fields of the compiled scene, and the
     size of the engine (the cache behind a pointer). Profiles of frames with only changed
     groups show the same share in each function. Found and fixed by step 14. In the
     benchmark of this step the analytic and glyph frames look 15 to 35 % slower and so do the
     whole-scene frames, whose code did not change: the clock effect described above, now that
     the path frames are 9 to 17 times shorter.
   - `verify_group_pixels` compares path groups (stars of lines, a boolean difference, an
     analytic group among them) with the same tree on the flattened path: a frame with no delta
     (nothing compiled, the path draws batched), a move by whole pixels (compiled, nothing
     rasterized), a changed path, a move by a fraction of a pixel; then paths with tiles of
     1,300 to 1,800 texels, so that the atlas grows from 1,024 to 8,192 texels while the raster
     work of a group compiled before in the frame is pending, and fills at its largest size (a
     new epoch and a second walk), over 24 frames; then, on new engines, a path group replaced
     for 2,000 frames by paths never drawn before, with the pixels compared every 250 frames,
     the atlas at its first size and the buffers flat (several new epochs on the way).
13. **Levels kept on a move** (done).
   - The problem: a move of a group in a tree whose order relies on bounds (`reordered`) made
     the levels of every draw again, and the root pass with them (step 11): about 0.2 ms for
     the 2,000 draws of the glyph tree, for a move that mostly changes no level.
   - A draw's level depends only on the earlier draws it touches. The page keeps the level and
     the pixel bounds of each draw from the last time the levels were made (`draw_levels`,
     `draw_bounds`, `draw_bounded`). On a frame where groups only moved, `levels_hold` makes
     again the levels of the moved groups' draws, with their new bounds, and of the other draws
     that touch the old or the new bounds of a moved draw before them, from the kept levels
     (a linear scan of the earlier draws for each). When each is the level kept, every level is
     the one `batch_page_draws` would make, by induction over the draws in drawing order, and so
     are the batches, the places of the ranges in the batched buffers and the root pass: only
     the moved groups' ranges are written, at their places, and the new bounds are kept.
   - Otherwise (a level changes, a draw has no bounds, or a group was compiled), the root pass
     is made again as before, so a move that lets a draw drop a level still gets the fewer
     batches.
   - `verify_group_pixels` covers it with the moves of step 11: glyph groups moved over others
     and back (the draws fall back to two, which needs the levels made again), and 600 frames of
     moves and changes over each other compared with the flattened tree.
   - Numbers, means of five interleaved rounds against step 12, benchmark of step 9, default mode
     (left) and `steady` mode (right), in ms: the glyph tree's moved frame 0.52 / 0.52 on step
     12 against 0.35 / 0.34 (a third less); the analytic tree has one key and is not reordered,
     so its moved frame does not take this path (0.18 / 0.14 against 0.17 / 0.15). The other
     frames move within the spread of these runs (the whole-scene frames, whose code did not
     change, by up to 2 % by default and 2 % in `steady` mode); the glyph tree's changed frame
     measured 0.11 ms slower in `steady` mode in one run of five rounds and 0.10 ms slower by
     default, with the whole-scene frames slower in the same runs. A changed frame makes the
     levels again as before and only also keeps the bounds it computes (two arrays of the
     draws); this needs a longer run to separate from the clock effect.

14. **What every group's visit reads, first in its record** (done).
   - The problem: after step 12 the frame with one changed group measured about 8 % slower on
     the analytic and glyph trees, which draw no paths. The time sits in the visits of every
     group that a frame with records makes (`check_tree`, the walk of `render_group_tree`,
     `update_group_page`, `walk_page_draws`): each group record holds its compiled scene and is
     about 3 KB from the next, so such a visit costs about one cache miss per group for each
     line of a record it reads, and the frame's time follows the lines read, not the
     instructions.
   - How it was found: wall-clock means of the benchmark did not separate a 5 % shift on this
     machine, so the frames were measured by the thread's own counters (instructions and
     cycles of the submit call, medians of 300 frames, interleaved runs), then with a build
     that counts each of the visits above. Bisected file by file and hunk by hunk against
     step 11:
     - Step 12's fields moved the tail of the group record by 24 bytes, so that `last_frame`,
       which `check_tree` writes for every group, went onto a cache line of its own. The same
       24 bytes of padding alone, with no other change, cost the same: `check_tree` 197,000 to
       216,000 cycles on the analytic tree (211,000 to 234,000 on the glyph tree), with the
       same instructions.
     - `walk_page_draws` compared each command with the group's path buffers, read from its
       compiled scene on lines nothing else in the visit reads: about 25,000 to 45,000 cycles
       and 13,000 instructions more for the 1,000 groups.
     - The walk asked for every group whether the atlases are those of the tree's last walk
       (each a few loads and compares): 18,000 instructions.
   - The record (`semantic_group_compiled`) now starts with the fields those visits read, in
     the order they read them, and is aligned to a cache line: `check_tree` reads one line, the
     walk two, `update_group_page` two. `walk_page_draws` reads the group's own handles from a
     copy taken when the group is compiled (`semantic_group_own_handles`), next to its place
     in the page, instead of its compiled scene, which a frame reads only for the groups it
     compiles (and for the command lists of the spans). The walk looks at the atlases before
     it starts and after each compile. A field such a visit reads belongs in that first part.
   - Counters, medians of the visits of a frame with one changed analytic group (six
     interleaved runs; step 11 / step 13 / this step): `check_tree` 201,000 / 215,000 /
     187,000 cycles; `walk_page_draws` 468,000 / 491,000 / 451,000; `update_group_page`
     594,000 / 610,000 / 572,000; instructions of the frame 1.609 / 1.652 / 1.636 million.
     The glyph tree's visits move the same way (`check_tree` 205,000 / 222,000 / 194,000).
   - Wall-clock means against step 11, benchmark of step 9, ten interleaved rounds, `steady`
     mode (left) and default mode (right), in ms (this machine was busy; the whole-scene
     frames, whose code did not change, moved by up to 2 % between builds):

     | Build | Groups, one changed | Groups, no delta | Groups, one moved | Glyph groups, one changed | Glyph groups, no delta | Glyph groups, one moved |
     | --- | ---: | ---: | ---: | ---: | ---: | ---: |
     | Step 11 | 0.390 / 0.417 | 0.068 / 0.064 | 0.182 / 0.170 | 0.931 / 0.952 | 0.190 / 0.194 | 0.515 / 0.486 |
     | This step | 0.393 / 0.433 | 0.071 / 0.065 | 0.182 / 0.172 | 0.931 / 0.927 | 0.184 / 0.181 | 0.304 / 0.306 |

     The changed frames are those of step 11 within the spread of these runs (one run of the
     same builds had the analytic one 4 % slower by default, another the glyph one 3 % faster);
     the glyph tree's moved frame keeps the gain of step 13. With the benchmark of step 12,
     five rounds, the path tree measures 0.90 / 1.04 ms with one changed group, 0.12 / 0.17 ms
     with no delta and 0.57 / 0.70 ms with one moved (step 11, flattened: 11.8 / 11.4, 1.15 /
     1.24 and 9.6 / 9.6 ms); the other trees there show the clock effect of the short path
     frames described above.
   - What a changed frame still pays over step 11 is about 27,000 instructions (1.7 %): the
     page draws' path ranges and the kept bounds of step 13. Its time is now set by the cache
     lines the visits read; the next step for it is to visit fewer groups (see Left to do).

15. **The page reads only the draws of the groups compiled again** (done).
   - The problem: a frame that compiled a group read the draws of every group from its command
     lists (`walk_page_draws`), gave them their keys and made the levels and the root pass again
     (`batch_page_draws`), whatever the compile changed. After step 14 these were about 40 % of
     the cycles of a frame with one changed analytic group and 55 to 65 % of one with a changed
     glyph or path group; a path group's move, which compiles it again (step 12), paid the same.
   - A group compiled again in a page that keeps its layout and handles adds its draws at the
     same places: its ranges and bases are those placed. `update_group_page` now reads the draws
     of those groups only (`rewalk_page_draws`, the walk of one group, `walk_group_draws`) and
     compares them with the draws kept with the page for the group, field by field
     (`same_draw`); the kept draws of a group are found by its place in drawing order, as the
     draws are kept in that order.
     - Every group adds the draws it added before: the batches and the root pass depend on the
       new content only through the bounds of its draws, as after a move. A page whose order
       does not rely on bounds keeps its root pass; one that does (`reordered`) checks its
       levels with `levels_hold` of step 13, with the compiled groups among the moved ones, and
       makes the levels again only when one changes. The compiled groups' ranges are written as
       before.
     - A group adds other draws (another scissor, state or count): its draws replace its kept
       ones in place, the keys are made again over the kept draws, and the batches and the root
       pass are made again as before, still without reading the other groups' command lists.
   - The comparison of the draws replaces the signature of step 8 (`command_signature` and the
     placement's `signature`), which hashed the same command lists: the root pass is made from
     the draws alone, so equal draws are the exact condition, and a frame reads a compiled
     group's commands once.
   - `verify_group_pixels` covers both: compiles that add the same draws in pages that keep and
     that rely on bounds (the glyph and path groups, the 600 frames of moves and changes over
     each other), and compiles that add other draws with the same sizes (the clipped group moved,
     whose scissor follows it), compared with the flattened tree.
   - Counters, medians of the submit call (instructions and cycles of the thread) over 200
     frames, the median of five interleaved runs in `steady` mode, against step 14:

     | Frame | Step 14 instructions | This step | Step 14 cycles | This step |
     | --- | ---: | ---: | ---: | ---: |
     | Whole scene, one changed | 46.58 M | 46.61 M | 11.32 M | 11.27 M |
     | Whole scene, unchanged | 46.60 M | 46.58 M | 11.11 M | 10.88 M |
     | Groups, one changed | 1.747 M | 1.235 M | 1.528 M | 0.793 M |
     | Groups, no delta | 0.463 M | 0.462 M | 0.195 M | 0.164 M |
     | Groups, one moved | 0.945 M | 0.944 M | 0.508 M | 0.427 M |
     | Glyph groups, one changed | 7.637 M | 3.686 M | 3.054 M | 1.376 M |
     | Glyph groups, no delta | 2.570 M | 2.569 M | 0.676 M | 0.585 M |
     | Glyph groups, one moved | 3.364 M | 3.364 M | 1.080 M | 0.994 M |
     | Path groups, one changed | 6.467 M | 2.269 M | 3.333 M | 1.402 M |
     | Path groups, no delta | 1.157 M | 1.155 M | 0.358 M | 0.319 M |
     | Path groups, one moved | 6.438 M | 2.190 M | 1.698 M | 0.760 M |

   - Per loop, cycles of the changed frames (a build that counts each loop, medians of four
     interleaved runs; step 14 / this step): analytic `walk_page_draws` 412,000 / 6,000,
     `batch_page_draws` 41,000 / 0, `update_group_page` (with both) 530,000 / 82,000; glyph
     `walk_page_draws` 662,000 / 7,000, `batch_page_draws` 879,000 / 0, `update_group_page`
     1,655,000 / 179,000; path `update_group_page` 1,857,000 / 154,000 changed and 1,027,000 /
     108,000 moved. `check_tree` (about 190,000) and the walk's own visits are unchanged and are
     now the largest part of a changed analytic frame (see Left to do).
   - Wall-clock means of six interleaved rounds of the group benchmark, `steady` mode (left) and
     default mode (right), in ms:

     | Build | Groups, one changed | Groups, no delta | Groups, one moved | Glyph groups, one changed | Glyph groups, no delta | Glyph groups, one moved | Path groups, one changed | Path groups, no delta | Path groups, one moved |
     | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
     | Step 14 | 0.468 / 0.492 | 0.061 / 0.069 | 0.165 / 0.173 | 0.997 / 1.086 | 0.200 / 0.215 | 0.331 / 0.368 | 1.064 / 1.171 | 0.113 / 0.130 | 0.519 / 0.543 |
     | This step | 0.265 / 0.290 | 0.061 / 0.066 | 0.160 / 0.164 | 0.467 / 0.478 | 0.191 / 0.202 | 0.318 / 0.335 | 0.478 / 0.404 | 0.100 / 0.107 | 0.257 / 0.269 |

     The whole-scene frames measure 4.45 / 4.71 ms (one changed) and 4.29 / 4.76 ms (unchanged)
     on step 14 against 4.36 / 4.70 and 4.22 / 4.63 ms. No frame is slower.
   - Memory: the peak resident size of the benchmark is the same after 200 and 2,000 frames
     (224 MB), and the GPU buffer checks of `verify_group_pixels` hold.

16. **A delta of contents and transforms visits the groups it names** (done).
   - The problem: after step 15 a frame with records still visited every group twice before the
     page: `check_tree` (about 190,000 cycles for 1,000 groups, a quarter of a changed analytic
     frame) and the walk of `render_group_tree`, which composes every transform and looks into
     every record; `update_group_page` then looked at every group's placement. A frame that only
     replaces contents or sets transforms changes none of what those visits find for the other
     groups: their order, their composed transforms, whether they can be compiled alone.
   - The tree notes what its deltas change (`groups::tree_changes`, kept by `groups::tree` and
     read by `tree::changes`): the groups whose content was replaced and those whose transform was
     set. Anything else is a change of the structure: a group added, removed or moved, content
     given to a group without it or taken from one, a clip or opacity of a group drawn with a
     layer before or after, or more noted groups than the tree holds (which also bounds the
     notes). A record that changes nothing (the same content, the same transform) notes nothing.
     The notes add up over the deltas until a frame draws the tree from its groups and takes
     them; a frame drawn flattened (damage, captured stages) leaves them for the next, so a delta
     applied in such a frame, or on its own with `progpu_native_engine_apply_group_delta`, is
     drawn by the next frame even when that frame's delta is empty.
   - A frame whose tree is current (its target size, scale and atlases those of the last walk)
     and whose notes hold no structure change visits only the groups they name:
     - each replaced content is checked as `check_tree` would (`compiled_alone`,
       `translates_late`); one that cannot be compiled alone sends the frame to the whole check;
     - each subtree of a changed transform is walked from the full transform of its parent
       (composed from the root along its ancestors), and each replaced group outside those
       subtrees is visited alone; a group inside two of them is visited once;
     - a group is compiled again or has its slot written exactly as in the whole walk (the same
       code, `visit_group`), and its compile serial is written at its place in drawing order,
       which each record keeps from the last whole walk (`order_index`);
     - `update_group_page` looks only at the visited groups when the page keeps its layout (the
       others keep their compile, translation, place and draws); a page laid out again looks at
       every group, as before.
   - The tree is marked not current before the walk, so a frame that stops before it (an invalid
     frame, a failed compile) leaves the next frame the whole walk. A compile in the walk that
     starts a new epoch of an atlas or replaces its texture hands the frame to the whole walk,
     which compiles again the groups that name the old one (steps 9 and 12).
   - `verify_group_pixels` covers it with the frames of the earlier steps, compared with the
     flattened tree: moves of single groups and of a group with a child (a subtree), replaced
     glyph runs and paths, both in one delta, and replaced runs whose compile grows or fills an
     atlas (the hand-over to the whole walk); frames that add or remove groups take the whole
     check.
   - Counters, medians of the submit call over 200 frames, the median of five interleaved runs in
     `steady` mode (step 14 / step 15 / this step; the machine was busier than in the runs of
     step 15, so the cycles of every build are higher and spread more, the instructions are not
     affected):

     | Frame | Instructions | Cycles |
     | --- | ---: | ---: |
     | Whole scene, one changed | 46.65 / 46.59 / 46.67 M | 12.44 / 12.05 / 11.70 M |
     | Whole scene, unchanged | 46.69 / 46.68 / 46.59 M | 12.29 / 11.53 / 11.32 M |
     | Groups, one changed | 1.798 / 1.259 / 0.906 M | 2.005 / 1.189 / 0.729 M |
     | Groups, no delta | 0.468 / 0.465 / 0.464 M | 0.449 / 0.399 / 0.255 M |
     | Groups, one moved | 0.948 / 0.946 / 0.598 M | 0.956 / 0.893 / 0.386 M |
     | Glyph groups, one changed | 7.738 / 3.739 / 3.370 M | 3.994 / 1.992 / 1.291 M |
     | Glyph groups, no delta | 2.581 / 2.574 / 2.573 M | 0.953 / 0.873 / 0.753 M |
     | Glyph groups, one moved | 3.370 / 3.367 / 3.021 M | 1.529 / 1.354 / 0.960 M |
     | Path groups, one changed | 6.602 / 2.322 / 1.966 M | 3.936 / 1.959 / 1.301 M |
     | Path groups, no delta | 1.166 / 1.158 / 1.156 M | 0.813 / 0.656 / 0.471 M |
     | Path groups, one moved | 6.448 / 2.217 / 1.848 M | 2.292 / 1.273 / 0.820 M |

   - Per loop, the analytic tree (a build that counts each loop, medians of four interleaved runs;
     step 14 / step 15 / this step): one changed group, `check_tree` 193,000 / 204,000 / 0
     cycles, the walk without its compile and the page 75,000 / 66,000 / 7,000, the page 534,000 /
     82,000 / 67,000, the frame 1.325 / 0.873 / 0.616 million; one moved group, `check_tree`
     182,000 / 186,000 / 0, the walk with the page 190,000 / 192,000 / 108,000 (with its slot
     write), the frame 0.572 / 0.608 / 0.357 million. Glyph and path trees: the walk with its
     compile and without the page 0.442 / 0.472 / 0.390 million (glyph, changed) and 0.489 /
     0.495 / 0.412 (path, changed); the frames with no delta are not affected (the same
     instructions; their cycles moved by up to 10 % between runs in both directions with the
     machine's load).
   - Wall-clock means of six interleaved rounds of the group benchmark, `steady` mode (left) and
     default mode (right), in ms:

     | Build | Groups, one changed | Groups, no delta | Groups, one moved | Glyph groups, one changed | Glyph groups, no delta | Glyph groups, one moved | Path groups, one changed | Path groups, no delta | Path groups, one moved |
     | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
     | Step 14 | 0.428 / 0.452 | 0.078 / 0.078 | 0.190 / 0.178 | 0.930 / 0.910 | 0.220 / 0.206 | 0.334 / 0.335 | 0.893 / 0.989 | 0.118 / 0.155 | 0.540 / 0.568 |
     | Step 15 | 0.259 / 0.318 | 0.069 / 0.090 | 0.165 / 0.206 | 0.459 / 0.487 | 0.210 / 0.227 | 0.349 / 0.372 | 0.456 / 0.462 | 0.118 / 0.160 | 0.270 / 0.348 |
     | This step | 0.193 / 0.212 | 0.072 / 0.083 | 0.107 / 0.118 | 0.366 / 0.382 | 0.201 / 0.209 | 0.254 / 0.269 | 0.363 / 0.324 | 0.117 / 0.121 | 0.198 / 0.214 |

     The whole-scene frames measure 4.08 / 4.23 ms (one changed) and 3.89 / 4.27 ms (unchanged)
     on step 14, 4.32 / 4.33 and 3.92 / 4.41 on step 15, and 4.31 / 4.28 and 3.92 / 4.26 on this
     step. Against step 15, the changed frames are 20 to 33 % faster, the moved frames 27 to 43 %;
     the frames with no delta, whose path does not change, are within the spread of the runs.
   - Memory: the peak resident size of the benchmark is the same after 200 and 2,000 frames
     (226 to 230 MB, as step 15), the notes of a tree are bounded by its size and kept with their
     capacity, and the GPU buffer checks of `verify_group_pixels` hold.

17. **The writes and level checks of a frame where many groups change** (done).
   - The problem: the group benchmark gained a mode with frames where many groups change
     (`many`: a tenth, half and every content of each tree of 1,000 groups replaced, the submit
     alone timed). Per loop (the thread's cycles, medians of three interleaved runs in `steady`
     mode), a frame that replaces every analytic content took 71.8 million cycles: 11.5 million
     applying the delta, 36.7 million compiling the groups and 21.7 million in the page. A
     profile put 60 % of the submit in `wgpuQueueWriteBuffer`: each queue write stages its bytes
     in a buffer of its own, so the page's one write per group and buffer (vertices, brushes,
     stops, styles, indices or glyph instances) and the compile's write of every transform slot
     cost about 5,000 cycles each, whatever their size. On the glyph and path trees,
     `levels_hold` added 9 million cycles: it checks each moved or compiled draw against every
     draw before it (step 13), so its cost grows with the square of the changed draws.
   - The page writes the ranges of the groups a frame touched together where they lie within
     16 KB of each other (`write_ranges`): one queue write per run instead of one per group and
     buffer. The page's arrays hold what its buffers hold, so the bytes between two ranges are
     written with what they already are. A frame of one changed group writes what it wrote.
   - A compile writes the group's transform slot only when the target size, scale or the
     translation it holds changed (`transform_slot_key`, kept in the compiled scene; the write
     of a move keeps it current). A group compiled again for a new content keeps both.
   - `levels_hold` gives up when more than a sixteenth of the draws moved: the levels are then
     made again in the grid of `batch_page_draws`, whose cost follows the draws.
   - Per loop, millions of cycles (step 16 / this step), every content replaced:

     | Tree | Apply | Compile | Of it, slot writes | Page | Of it, `levels_hold` | Submit |
     | --- | ---: | ---: | ---: | ---: | ---: | ---: |
     | Analytic | 11.5 / 11.5 | 36.7 / 30.6 | 6.3 / 0.2 | 21.7 / 1.8 | 0 / 0 | 71.8 / 44.9 |
     | Glyph | 14.8 / 14.8 | 42.0 / 34.9 | 7.2 / 0.2 | 42.0 / 2.9 | 9.0 / 0.2 | 101.0 / 54.1 |
     | Path | 14.8 / 14.7 | 52.5 / 47.0 | 6.3 / 0.2 | 37.0 / 2.9 | 9.0 / 0.1 | 105.7 / 65.9 |

18. **Changed groups prepared on worker threads** (done).
   - The problem: after step 17 the CPU work of a frame of many changed groups that reads only the
     groups is the check and hash of each fragment of the delta (in `apply`, about 11 million
     cycles for 1,000 analytic contents) and the stream each group is compiled from:
     `groups::group_stream`, its validation and its hashes (about 6.5 million). Each reads one
     group and writes its own record; nothing of the engine.
   - The pool (`progpu::native::worker_pool`, `src/Backend/progpu_native_worker_pool.hpp`): a few
     persistent threads that work with the thread that calls `run`. A run splits its items into
     two parts per thread of about equal estimated cost (the content bytes); the caller and the
     workers take parts by a compare and exchange of one word that holds the run's epoch, its
     parts and the parts taken, so a late worker never takes a part of a later run. Workers spin
     for some thousand pauses after a run, then sleep on an atomic wait. A run allocates nothing
     once the part bounds have their largest count. On Apple systems the workers take the
     quality of service of the engine's thread. Browser builds without threads run every job on
     the caller.
   - The number of threads, the engine's included: the performance cores where the system tells
     them apart, else half the hardware threads, at most four;
     `PROGPU_NATIVE_GROUP_COMPILE_THREADS`, read when an engine is made, sets it (1: no worker).
     The pool starts its workers the first time a frame has enough work and joins them when the
     engine is destroyed.
   - Below 32 KB of content (`group_parallel_bytes`, about 50 analytic groups of the benchmark) a
     frame does everything on the engine's thread, as before: a frame with a few changed groups
     wakes no thread, and a frame with one named group does not even plan.
   - The delta: `groups::tree::apply` with a runner reads the records and checks their own fields
     first, then checks and hashes the content records' fragments on the threads, each into its
     own record (`check_fragment`). The record refused is the first in the delta's order, as
     before: a refusal of the first pass stands only after the fragments of the records before it
     (and of the refused record itself, when its fragment comes before the check it failed) are
     found valid. `apply_record` takes the hash of the record.
   - The compile: before the walk, a plan visits the groups the walk will visit (those a delta
     names, or the whole tree when `check_tree` found enough changed contents or the target
     changed) and lists those whose content, transform or target changed, with the transform the
     walk will compose (`plan_group`). `prepare_ahead` makes their streams on the threads
     (`prepare_group`), each from a copy of the group's resource identities, into the group's
     `semantic_group_prepared`. The walk then runs on the engine's thread as before, and
     `compile_group` takes a prepared stream only when it was made from the same content,
     transform (bit for bit), scene, generation and resource scope; no compile of the group can
     come between, so its identities are those it was made from. A group the plan did not foresee
     (one an atlas change sends back, the second walk of step 9) makes its stream in the walk. The
     compiles, the atlas inserts, the page and every call on the device and queue stay on the
     engine's thread, in the walk's order: the pixels do not depend on the threads.
   - `verify_group_compile_threads` (in `progpu_native_direct2d_webgpu_tests`) draws the same
     deltas with one and with four threads on two engines (192 groups of analytic, glyph and path
     contents: the tree, half and all contents replaced, every group moved by a fraction of a
     pixel, groups removed and added with contents replaced, a frame with no delta, and a delta
     refused for two broken fragments): the pixels, draws, commands and uploads are the same, and
     the refused delta names the same first record.
   - Many changed groups, wall-clock means of five interleaved rounds in `steady` mode on an Apple
     M3 Pro (five performance cores), in ms, by threads:

     | Build | Analytic 10 % | 50 % | 100 % | Glyph 10 % | 50 % | 100 % | Path 10 % | 50 % | 100 % |
     | --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
     | Step 16 | 4.39 | 16.62 | 22.63 | 6.58 | 24.36 | 31.07 | 6.78 | 25.26 | 33.38 |
     | Step 17 | 2.76 | 9.25 | 13.05 | 3.51 | 11.70 | 16.01 | 4.03 | 14.27 | 19.06 |
     | This step, 1 thread | 2.89 | 10.29 | 13.92 | 3.45 | 11.97 | 16.56 | 4.22 | 15.00 | 20.46 |
     | 2 threads | 2.68 | 8.96 | 11.63 | 3.21 | 10.42 | 13.90 | 3.79 | 13.60 | 17.19 |
     | 4 threads (the default here) | 2.33 | 7.98 | 10.29 | 2.86 | 9.22 | 12.01 | 3.44 | 11.74 | 14.84 |
     | 5 threads | 2.30 | 7.59 | 9.63 | 2.75 | 8.90 | 11.51 | 3.39 | 11.62 | 14.67 |
     | 11 threads | 2.38 | 7.51 | 9.52 | 2.80 | 8.65 | 11.07 | 3.37 | 11.39 | 14.13 |

     With four threads a frame that replaces every content is 21 to 25 % faster than step 17 and
     55 to 61 % faster than step 16. More threads than the performance cores add little: what is
     left is on the engine's thread. One thread measures 1 to 7 % slower than step 17 in this run
     and 1 to 5 % in another (four rounds): the fragments are read in a pass of their own.
   - Per loop with four threads, millions of cycles of the engine's thread (step 17 / this step),
     every content replaced: apply 11.5 / 3.9, the compiles 30.6 / 24.4 (their streams 6.6 / 0.6,
     and 1.8 waiting for the threads), the submit 44.9 / 33.1 (analytic); 54.1 / 39.7 (glyph);
     65.9 / 50.0 (path). `render_scene` within the compiles is unchanged (22.6 million cycles for
     1,000 analytic groups): it writes each group's own buffers (see Left to do).
   - The frames of the earlier benchmark (one changed, no delta, one moved on the three trees,
     and the whole scene), against step 16, the cost runner rotating the order of the builds over
     twelve rounds, medians: the instructions of every frame are the same or fewer (the changed
     frames 0.5 to 2 % fewer); the cycles and the wall clock of each frame are within 3 % of
     step 16, the whole-scene frames (whose code did not change) included. The worker threads
     start during the benchmark's setup (1,000 contents per tree) and sleep through these
     frames.
   - Memory: the peak resident size of the many-changed benchmark is 221 MB after 30 and after 300
     rounds, with one thread and with four; that of the earlier benchmark is 225, 229 and 225 MB
     after 200, 2,000 and 4,000 frames (step 16: 194, 225 and 227 MB). The threads exit when the
     engine is destroyed: every engine of the tests and benchmarks is.

19. **A memory census** (done).
   - `progpu_native_engine_get_memory_census`, with the owners, counts and glyph atlas figures of
     the section Memory above, and the census of the group benchmark there. The GPU memory
     snapshot now also counts the glyph instances and text styles of the shared pages.
   - The census costs nothing in a frame: the glyph atlas counters are four additions in a call
     with raster work.

20. **A group's own buffers: written only when they are drawn, and sized to what they hold**
    (done).
   - The problem: a group's compile wrote every buffer of its compiled scene (the analytic page,
     the brushes and stops, the text styles, the glyph instances, the path vertices and indices),
     and the frame uniforms of the engine again for each family, about 1,960 of every 2,600
     samples of `render_scene` in a profile of the many-changed frames. The root pass over the
     shared page reads none of it: it draws the CPU copies the page is filled from. And each of
     those buffers started at the first size of a whole scene's (16 KB of brushes, 64 KB of
     glyph instances or path vertices, 16 KB of path indices): 200 MB for the 3,000 groups of
     the benchmark (section Memory).
   - A group's compile (`semantic_compile_only`) fills the CPU side only. Each family it leaves
     out of the group's buffers is marked in its compiled scene (`own_brushes_pending` to
     `own_paths_pending`), and the root pass of a tree drawn from its groups' own buffers (when
     the page cannot hold the tree) writes them first from the CPU copies
     (`write_own_buffers`), through the same mirrors, so a buffer receives the same bytes it
     received before. The engine's frame uniforms are not written by a compile: the root pass
     writes them before it draws.
   - A group's buffers start at 256 bytes and grow as before (`first_buffer_size`); the
     engine's own compiled scene keeps its first sizes. A brush or text style page reserves
     no more entries than its commands (it reserved 64 brushes, 64 stops and 32 styles, 18 KB
     per group).
   - `PROGPU_NATIVE_GROUP_SHARED_PAGE=0`, read when an engine is made, draws every tree from
     its groups' own buffers. `verify_group_compile_threads` draws its deltas (with the glyph
     groups' contents replaced by analytic ones, as a tree whose glyph runs take a late
     translation is flattened without the page) that way and from the page: the pixels are
     the same. Without the writes of the root pass it fails.
   - Memory, the census of the benchmark (step 19 / this step), MB:

     | Owner | Trees built | After the frames | After the many-changed frames |
     | --- | ---: | ---: | ---: |
     | GPU group own buffers | 200.1 / 7.8 | 200.1 / 7.8 | 200.1 / 7.8 |
     | GPU total | 210.1 / 17.8 | 212.5 / 20.2 | 210.1 / 17.8 |
     | CPU group compiled scenes | 82.2 / 28.6 | 82.2 / 28.6 | 82.2 / 28.6 |
     | CPU group mirrors | 3.5 / 0 | 3.5 / 0 | 3.5 / 0 |
     | CPU total | 106.9 / 49.8 | 114.3 / 57.3 | 107.2 / 50.1 |
     | Process heap in use | 156.2 / 88.9 | 155.9 / 95.7 | 149.0 / 88.4 |

     The mirrors are empty: a group drawn from the page never writes its buffers.
   - Many changed groups, medians over six interleaved rounds (the order of the builds rotated)
     of the medians of 30 frames in `steady` mode, four threads, on an Apple M3 Pro: wall clock
     in ms, and millions of cycles and instructions of the engine's thread (step 19 / this
     step):

     | Frame | Wall clock | Cycles | Instructions |
     | --- | ---: | ---: | ---: |
     | Analytic, 10 % | 2.16 / 1.08 | 7.83 / 3.84 | 17.1 / 8.3 |
     | Analytic, 50 % | 7.16 / 2.81 | 25.90 / 10.14 | 63.5 / 27.5 |
     | Analytic, 100 % | 9.21 / 3.84 | 33.31 / 13.84 | 85.6 / 40.8 |
     | Glyph, 10 % | 2.63 / 1.62 | 9.51 / 5.85 | 24.5 / 14.8 |
     | Glyph, 50 % | 8.48 / 3.93 | 30.34 / 14.11 | 81.1 / 38.5 |
     | Glyph, 100 % | 11.03 / 5.29 | 39.83 / 19.01 | 109.8 / 54.8 |
     | Path, 10 % | 3.22 / 1.59 | 11.64 / 5.67 | 29.4 / 14.5 |
     | Path, 50 % | 10.77 / 3.93 | 38.85 / 14.21 | 102.4 / 40.1 |
     | Path, 100 % | 13.76 / 5.35 | 50.12 / 19.35 | 135.3 / 57.6 |

     A frame that replaces every content is 2.1 to 2.6 times faster.
   - The frames of the earlier benchmark, medians over eight rounds, the order rotated, `steady`
     mode (step 19 / this step):

     | Frame | Wall clock, ms | Cycles, M | Instructions, M |
     | --- | ---: | ---: | ---: |
     | Whole, one changed | 4.018 / 4.037 | 11.24 / 11.24 | 46.36 / 46.40 |
     | Whole, unchanged | 3.886 / 3.821 | 11.04 / 10.92 | 46.34 / 46.38 |
     | Groups, one changed | 0.195 / 0.159 | 0.66 / 0.54 | 0.879 / 0.774 |
     | Groups, no delta | 0.068 / 0.063 | 0.23 / 0.21 | 0.464 / 0.464 |
     | Groups, one moved | 0.097 / 0.091 | 0.33 / 0.30 | 0.599 / 0.596 |
     | Glyph groups, one changed | 0.363 / 0.316 | 1.28 / 1.09 | 3.337 / 3.232 |
     | Glyph groups, no delta | 0.196 / 0.179 | 0.68 / 0.63 | 2.571 / 2.570 |
     | Glyph groups, one moved | 0.252 / 0.230 | 0.88 / 0.80 | 3.008 / 2.999 |
     | Path groups, one changed | 0.316 / 0.256 | 1.11 / 0.88 | 1.902 / 1.746 |
     | Path groups, no delta | 0.112 / 0.101 | 0.38 / 0.35 | 1.158 / 1.157 |
     | Path groups, one moved | 0.188 / 0.154 | 0.64 / 0.54 | 1.818 / 1.653 |

     Every frame is the same or faster; the whole-scene frames, whose code did not change, are
     within 2 %.

21. **The glyph atlas: measured, and the raster work uploads only what it rasterizes** (done).
   - Measured with the census over the corpus of the text gate (162 sheets, each on an engine of
     its own and all of them on one shared engine; docs/native/text-quality-gate.md):
     - The atlas is one `R8Unorm` texture per engine, 1,024 texels square at first (1 MB) and
       doubled when full (26 sheets need 2,048 and 6 need 4,096); a full atlas at its largest
       size is cleared. One byte per texel is already the smallest format for coverage.
     - Occupancy: the tiles with their gutters cover a median of 35 % of the atlas (at most
       88 %); the shelf rows the packing opened, 51 % (at most 98 %); so the tiles fill a median
       of 67 % of the rows they opened (31 % at worst).
     - The tiles are rasterized on the GPU (a compute pass into a staging buffer, copied into the
       atlas); a frame uploads the outlines' uniforms, records and segments, never coverage.
       Every tile was rasterized once per engine (62,038 tiles, each sheet's count of tiles
       rasterized equal to the tiles its atlas keeps; the 32 sheets that outgrew the first size
       cleared the cache once more, before any tile was written): the cache keeps tiles by their
       exact raster identity
       (outline bytes or registered key, raster scale, subpixel phase), so two groups or two
       targets of one engine share a tile.
     - Engines do not share: each holds its own atlas and rasterizes its own tiles (the shared
       engine of the corpus 197 tiles in 4 MB; every sheet's own engine 1 MB or more).
     - The shared engine cleared its atlas 115 times in 162 sheets: a frame at another DPI scale
       than the last drops every tile, and the sheets alternate scales 1, 1.5 and 2.
     - Upload per rasterized tile: 354 bytes, of which 256 are the uniform slot of its outline.
       But a raster rebuild uploaded the uniforms, records and segments of every outline of the
       frame, not of those it rasterized: a frame of 1,000 outlines in the atlas and one new
       one uploaded 528,528 bytes for one tile.
   - The change: the raster work uploads the uniforms, records and segments of the outlines it
     rasterizes only, in work order (a uniform names its record by its place in that order). The
     coverage is the same: the shader reads the same uniform and record values.
   - A scene of N outlines in the atlas and one new outline per frame (a whole scene, one engine,
     `steady`), medians over six interleaved rounds of 60 frames (step 20 / this step):

     | Outlines | Wall clock, ms | Cycles, M | Instructions, M | Upload, bytes |
     | ---: | ---: | ---: | ---: | ---: |
     | 100 | 0.341 / 0.309 | 1.19 / 1.11 | 1.27 / 1.18 | 53,328 / 528 |
     | 1,000 | 0.802 / 0.736 | 2.86 / 2.62 | 5.94 / 5.47 | 528,528 / 528 |

   - The frames of the group benchmark, medians over six rounds, the order rotated: every frame
     the same or faster (the glyph groups do not rasterize in them; within 1 to 5 %).
   - Text gate: every image identical to the stack before (594 images), to `main` (138) and to
     `v0.1.0-preview.70` (132), no new invariant failure against the stack before.
   - Left out, with the numbers:
     - **Keeping the tiles across a DPI change.** A tile's identity holds its raster scale, so
       the clear on a scale change is not needed for correctness: a scene drawn at scales 1 and
       2 in turn (1,000 outlines) took 2.1 to 2.9 ms a frame with every tile rasterized again,
       and 0.6 to 0.9 ms with the tiles kept. Every image of the gate stayed identical, but the
       `#shared-engine` invariants of the 12 `transforms` sheets changed (241 to 638 pixels for
       grayscale, 1 to 2 for aliased): rotated and stretched glyphs sample the atlas with
       filtering, and their pixels depend on where the tiles sit (the defect recorded in
       docs/native/text-quality-gate.md). It waits for that sampling to stop depending on the
       placement.
     - **Tighter packing**, **a smaller first atlas** and **an atlas per device shared by the
       engines**: each moves tiles, or changes the atlas size, so the same filtered samples
       change; the last also needs the engines' owner threads to share a cache and its epochs.
     - **A budget with LRU eviction (#477):** an evicted tile changes the epoch that the glyph
       instances of every compiled group name, so each glyph group compiles again; the atlas
       already clears when full at its largest size. The census reports its occupancy.
     - **Glyph runs as handles (#473):** a run drawn again in an unchanged group costs nothing
       (the group is not compiled), and runs of registered outlines are found by key without
       reading their bytes; a whole scene still checks its runs each frame.

Left to do:

- **Levels on a move that changes them:** a move that changes a level makes the levels of every
  draw again (step 13 keeps them only when none changes). The levels from the moved group's
  first draw on could be made again from the kept ones, with a grid of the kept bounds.
- **Paths with a late translation:** a path group is compiled again on every move. For moves by
  whole pixels at the frame's scale the subpixel phases and the exact pixel mapping do not
  change; such a move could add the translation to the group's path vertices in the page, as
  for analytic vertices, if the sums stay those the CPU makes with the full transform.
- **Path indices in drawing order within a group:** the page places a group's path indices after
  its analytic indices. A group that draws a path before an analytic shape, or between two,
  reads its ranges out of order, so the tree keeps drawing order (no batches across groups).
  Placing each draw's range in drawing order would lift it.
- **Counters (#463).** The frame counters of #463 are not on this stack. Each tree's
  `semantic_group_tree_compiled` already counts, per frame, `groups_reencoded`, `groups_reused`,
  `groups_moved` (reused with only their translation written: the slot, and their vertices in
  the shared page), `groups_removed` and `group_upload_bytes`;
  they are copied into the frame counters once the stacks merge, and the tests listed under
  Counters are then written against them.
- **Shared pages, what is left of #471:**
  - the budget of #477 (drop the compiled form and the page place of the groups drawn longest
    ago);
  - the transform slot of a group drawn from the page is still written on a compile or a move
    (one write of 224 bytes; the page path does not read it);
  - the counters of #463 for the page writes (the tests use the frame metrics for now).
- **The compile on the worker threads:** a compile now fills the CPU side of a group only (step 20).
  What it does (the family data, vertices and glyph and path lookups) could move to the worker
  threads as a whole, with the atlas inserts and the buffers made in a serial step after.
- **More on the worker threads:** a frame that changes the structure (adds, removes or moves a
  group) plans only when `check_tree` counts enough changed contents; the check of each changed
  content (`groups::compiled_alone`) in the walk of the named groups and in `check_tree` stays on
  the engine's thread.
- **Frames that change the structure still visit every group:** a delta that adds, removes or
  moves a group walks the whole tree in `check_tree`, the walk of `render_group_tree` and
  `update_group_page` (step 16 visits only the named groups for contents and transforms). An
  added or removed group changes the order and the page layout, so the walk and the layout
  would need an order kept by subtree to visit less.
- **More content compiled alone:** color glyphs and painted glyph runs, source paths, images,
  strokes; then clips and opacity per group; the slot in every family. Each family compiled alone
  also needs its place in the shared page; until it has one, its draws keep their own buffers
  within the root pass over the page, one draw per group.
- **Device loss:** the tree is not yet cloned to a replacement engine (as in stage 1); the compiled
  groups are GPU data and are compiled again there.
