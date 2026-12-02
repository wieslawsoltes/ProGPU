# Native semantic clip-span commands

The owned renderer now records ordinary 2D clip spans with the six compact
instructions from `3254f1ad6`. The two- and three-word records preserve bind
group slots, whole vertex/index bindings, unsigned first/count fields and
signed base vertices. Indexed draws use the original single instance. Decoding
checks opcode lengths and slot ranges, resolves typed handles, and checks
range ends before emitting commands.

Each compilation interns a single actual GPU handle for each named pipeline,
bind group or buffer. Lists keep references only to the handles they use,
along with actual image producers and pooled mask reservations. Span-local
IDs follow first use so recording unrelated spans does not change a list.
Cache lookup compares every word and actual handle under the render format.
The source hash mixing selects a candidate bucket. Its hash alone can trigger
second-use creation, and exact comparison controls reuse.

The first frame replays every ordinary list directly when it has no kept
bundle. The pass records the last pipeline, bind groups and buffer ranges
and omits redundant sets. A new target/depth pass, another kind of drawing or
executing a bundle clears this state. Scissors remain per occurrence and
the existing RGB, storage Clear, effects and layer order is preserved. Depth
spans continue to use immediate bundles and their original mesh draw counts.

A list with at least eight draws becomes eligible after the preceding
compilation saw it or the same submitted scene repeats. Compiled candidates
start from the last submitted cache and publish requested entries after their
actual submission. A new compile retires entries it did not request. A
state-only frame takes the original root clear path and retains the prior
compile history. A warm promotion that cannot finish a bundle keeps direct
replay. Existing frame bindings, same-device handles and independently
admitted source pages are required even when a bundle is reused. Scissors,
target selection and the new source generation remain current. A replacement
buffer, layout, sampled view or slot binding changes the key, even when its
logical descriptor looks the same.

Vector range admission now uses actual admitted source geometry and backing
sizes. Upload counters may be zero on a submitted rebound vector page with
its full resource allocation still present. Replay metrics report direct
spans separately from spans executed as bundles.

Source formatting only. Build, compiler, native/browser pixel, memory and
performance qualification remain pending.

| Original source | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/src/Scene/progpu_native_semantic_span_commands.hpp` | `eca9dcb0dab691f60e3bd7a17604677813bb86de86b15975ece235dd3327e2f4` |
| `src/ProGPU.Native/src/Scene/progpu_native_semantic_draw_execution.cpp` | `4bc2241d46decb9dbffbfe85c5374933f3921d25afb5afb2dab065209a5eb5a9` |
| `src/ProGPU.Native/src/Scene/progpu_native_semantic_render_execution.cpp` | `515727ca5e1722697370abede43b8f2f5e0d64bb827ceedec9dd45ad451f69c3` |
| `src/ProGPU.Native/src/Scene/progpu_native_semantic_replay.hpp` | `3bc7bd8bc4a426566520aba64e1a35b1630df94d9fbf29c75ff55f35c2dc66e8` |
