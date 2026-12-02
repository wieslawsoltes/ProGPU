# Native layer effect passes

The owned Rust renderer now exposes the six native pixel passes and host WGSL
programs introduced at `6710762df`. They accept actual GPU attachments and
sampled views. A retained layer target can supply those same views through
`NativeRenderAttachment::from_layer` and `NativeLayerTexture::as_image`, including
the original pool lease.

The built-in path packs the original 88 vectors into one 1,408-byte uniform
buffer. It preserves the complete finite convolution kernel check, the selected
light prefix and the exact affine row order. The parameter records retain raw
flags and composite mode values. The native source ignores unselected flag bits
and lets the shader apply its default branch for unrecognized blend values.
Dissolve alone requires a positive grid extent and cell counts. Lighting Fill
and material noise can run without a source image.

One transparent empty input and one parameter buffer are shared by the six
lazy fragment pipelines. Each pass clears the actual RGBA8Unorm attachment and
draws the original three vertices. The shader handles the designated top-left
area. Host programs use the original `vs_main` and `fs_main` entry points and
fragment bindings for the exact uniform bytes, 16-byte pass block, content, and
up to eight additional views. Their caller-supplied block controls the program's
coverage. All shaders use default compiler options.

Each call submits the pass on the supplied device queue. This orders reused
parameters after previously submitted readers and before the next consumer.
Texture views and their producers remain retained through queue completion.
Validation scopes admit the actual binding and command candidate before writes.
Owner-thread adoption requires exclusive access and loss notification remains
terminal for that renderer. Host program handles are bound to their creating
renderer identity.

Source formatting was performed. Compilation, shader execution, browser and
native pixel comparisons, performance, and package qualification remain deferred.

| Source | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/include/progpu_native_layer_effects.h` | `34e6d057dd4e6a1ee79395b37b4273810989c8adc5c93f3f9362286fc249ec63` |
| `src/ProGPU.Native/src/Backend/progpu_native_layer_effects.cpp` | `5cd4cec054f0c72d900a18ede898eed16aedfb7a90400a6530e7bc01f584e393` |
| `src/ProGPU.Backend/Shaders/LayerEffects.wgsl` | `4167ec0fcd11ee72af2e076adec5355baaa6920417066bda338344a0c0ea257d` |
