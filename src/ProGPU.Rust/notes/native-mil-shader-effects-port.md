# Native MIL shader effects

The shader resource producer follows the original `PixelShader`,
`ImplicitInputBrush` and `ShaderEffect` packets in
`src/ProGPU.Native/src/Mil/progpu_native_mil.cpp` and their generated packet
layout. It retains bytecode, the declared register inventory, four original
padding doubles, derivative metadata and the selected current sampler owner.

The scene producer emits the original v1 through v6 resource descriptors using
the shared original bytecode and source-frame code. The sampled paths retain
separate scale-space allocation, final-device placement and source clip.
Explicit image, visual and bitmap-cache samplers keep their source bindings.
The raw BitmapCacheBrush route uses its own selected cache and raster policy.

The shared source graph walk hashes original handles and generations in
dependency order and checks mixed-resource cycles. It visits detached
render-data handles through the same framed visitor as deletion checks.
Bitmap-cache shader ownership and ordinary cache revision retain their
independent traversal rules.

The source transform witness composes each original local group, visual
offset and parent push in float order. The source rectangle clip has its own
proof and physical edges. Matrix, translation and scale retain their original
admission. Named rotation and skew remain in ordinary transform evaluation
until their original trigonometric construction is witnessed. Shader input
opacity and masks are realized before bytecode, while its geometry clip
continues to constrain the output.

Builds, browser rendering, original pixel comparisons and performance
validation are pending behind full source implementation.
