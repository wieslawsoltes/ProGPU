# Native analytic mask slots

Retained scene execution stages single rounded and axis-area mask uniforms in
256-slot pages. Each 96-byte record has a 256-byte zero-padded slot and one
binding at its exact offset. The slot keeps the original dummy view, sampler,
and mask shader layout. Analytic chains and other mask kinds retain their own
bindings. Direct and standalone mask callers keep immediate preparation.

A slot stays leased by the prepared mask and its submitted replay owners. Its
return uses a pre-reserved queue, and the next frame recycles returned slots
in lowest-index order. This adds an explicit completion-owned lifetime to the
original frame-boundary rule. Encoding failure leaves an unused slot eligible
for retirement without changing an active slot. The renderer writes one dirty
range per page after encoding and before the first consuming submission.

Source metrics still account for 96 bytes per analytic record. Separate mask
counters report allocated pages, new offset bindings, bytes written including
padding, and physical queue writes. The shared WGSL receives the same projected
edges, radii, coordinates and options as before.

| Source under `src/ProGPU.Native/src/Backend` | SHA-256 |
| --- | --- |
| `progpu_native_mask_uniform_slots.hpp` | `0b5fe36d2446f1d09b9cac15ea74c8f73badf7acd701967ae6b5ed41fce8aa30` |
| `progpu_native_image_layer_resources.cpp` | `02b4006cf0e74238467b353fcfa7680841bfad9364c36b2fb2117cc5d3e3f493` |
| `progpu_native_layer_resource_execution.cpp` | `6df51d0ae32fb30243319e6be8df1e3986833ff36e8c2921cd19fea62db896e7` |

Compiler, native and browser pixel, lifetime, and performance runs remain
deferred until the implementation port is complete.
