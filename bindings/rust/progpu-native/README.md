# progpu-native

Safe Rust over the ProGPU native engine.

`SceneWriter` writes the retained scene stream of the engine directly into reused buffers: one call
per command with no call across the C ABI, and no allocation in a frame that fits the capacity of
the frames before it. For the calls it has, it writes the same bytes as the C++
`semantic_scene_builder`; `tests/differential.rs` builds scenes with both and compares them.

The writer checks what it needs to lay out a stream: indices, the balance of the stack and the
capacities of the format. The values of the records are checked by the validator of the engine
when it receives the stream.

## One call per frame

`submit_scene_stream` hands the stream of a frame to the engine in one call
(`progpu_native_engine_submit_scene_stream`). The engine installs the stream and renders it, so a
host crosses the C ABI once per frame instead of once per command:

- The stream is validated once, as `progpu_native_engine_update_scene` does. A stream equal to the
  one installed is not validated again.
- The stream names its scene and generation; the frame gives the target, its size, scale and clear
  colour.
- Resources the stream names by identity (external images, registered glyph outlines) are registered
  before, with their own calls.

`examples/frame_submit.rs` measures a frame of 10,000 mixed commands, written both ways on the same
engine:

- the commands are 1,000 groups of a layer, six rectangles and rounded rectangles, and two glyph
  runs;
- the GPU is idle at the start of each frame;
- 290 frames each, after the first 10, on an Apple M3 Pro;
- three runs gave the same numbers.

| | Writing the stream | The whole frame |
| --- | ---: | ---: |
| One C ABI call per command, then update and render | 0.78 to 0.80 ms | 42.1 to 42.7 ms |
| `SceneWriter`, then `submit_scene_stream` | 0.21 ms | 42.0 to 42.2 ms |

- Writing in Rust is 3.7 times as fast as calling the builder per command.
- The frame as a whole is the engine's own work on the 10,000 commands, which the one call does not
  change: per frame, the one call saves the 0.6 ms of the calls.
- Retained groups, where an unchanged group is not written again (#470), address the rest.
