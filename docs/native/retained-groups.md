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
- The engine applies a delta on its owner thread, as today. Compiling the changed groups can later
  run on worker threads:
  - each group's compile reads only its own fragment;
  - render bundles can be encoded on any thread of the device.

  That is a step after #470, measured on its own.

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

## What is left out

- **Caching a group's pixels** (a bitmap cache) is not part of a group. A host that wants it uses a
  layer with a cache, as today.
- **Hit testing over groups** stays with the existing GPU hit testing of a scene: a group tree
  flattens to the same primitives. Doing it per group is a later step.
- **The C++ builder** gains a group writer only if a C++ host asks for one; FerroUI writes from Rust.
