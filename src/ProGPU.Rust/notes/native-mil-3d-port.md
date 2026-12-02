# Native MIL 3D source port

The owned Rust MIL channel accepts the original Viewport3D, Visual3D, camera, rotation, transform, model, light, mesh and material resource commands. The generated command headers in `ProGPU.Native/include/progpu_native_mil_commands.generated.hpp` define the wire offsets. `ProGPU.Native/src/Mil/progpu_native_mil.cpp` defines resource validation, dependency ownership, canonical traversal and the resolved-scene sideband.

The sideband takes an owned snapshot of the original scene records, including unreferenced input slots. Identical little-endian wire bits retain the previous generation. A canonical child binding takes precedence over the sideband, while viewport and camera bindings apply independently. Both routes emit the original native camera-framed mesh batch through `NativeSceneBuilder`, carrying opacity and the actual target clip. The canonical route walks lights first and draws front and back material passes in source order. It retains the original index-prefix rule, position and UV precision, supplied normal overrides and inverse-transpose normal transform.

The shared MIL gradient resolver carries original point, radius, opacity and transform handles through both relative and absolute brush frames. It preserves stable source stop order, the original relative epsilon and the separate pad extension colors.

The implementation phase used source formatting only. Native and browser GPU output, producer transport, original application pixels, and performance remain validation gates.
