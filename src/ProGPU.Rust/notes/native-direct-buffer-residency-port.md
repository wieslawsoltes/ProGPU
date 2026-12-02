# Native direct buffer residency

Direct solid, analytic and geometry calls share submitted vertex and index
storage. Paths and glyphs retain independent draw storage. Vertex and instance
buffers start at 64 KiB, index buffers at 16 KiB, and both use the original
bounded doubling rule with the actual device limit and 256 MiB native ceiling.
Brush storage grows from 16 KiB with independent doubling and the actual
storage-binding limit. Draws bind the used byte ranges. Analytic and path calls
retain the actual shared material buffers and binding, with the original
invalidation and opacity rules.

Image vertices, mask parameters and frame uniforms keep fixed-size storage.
The engine keeps independent uniform keys for solid, analytic/path, glyph,
image and group use. An empty analytic, geometry, path or glyph draw keeps its
original clear and coverage behavior while omitting its content frame binding.

Buffer candidates borrow only submitted storage. Final writes execute after
encoding succeeds, before the first consuming queue submission. Existing
commands are already ordered before those writes. New capacities replace the
engine's previous references after submission, with completion leases keeping
actual prior consumers alive. Direct paths preserve the same-size R8 atlas for
new coverage. Explicit CPU glyph coverage on a reused atlas stages copies in
the frame encoder to keep candidate failure from changing its contents.

| Original source under `src/ProGPU.Native/src/Backend` | SHA-256 |
| --- | --- |
| `progpu_native_buffer_capacity.hpp` | `9edcc2151b7c2fff7fd54f7c517aade131cec79d6021a3d0aaaaa3ebaadc9562` |
| `progpu_native_engine.hpp` | `cc1fa827fb3945d5c1395578a01b1bb57298fffb5b86602f99b19c9cd48f7031` |
| `progpu_native_pipeline.cpp` | `064c54ee475982af9dc6d6191ca5769582b6e82be7b0edb8f4dcbdacd48eecb4` |

Source formatting only. Native, browser, GPU lifetime and sustained allocation
qualification remain for the validation phase.
