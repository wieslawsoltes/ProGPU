# Native direct-frame state and images

Implementation only. No build, test, compiler/lint, shader, browser, benchmark,
fixture or package execution was performed. The direct API is separate from
retained-scene commands and never manufactures a scene owner.

`native_scene::direct` owns the original append-only draw-state, group-mask and
effect descriptors. Typed prefix enums select the original available fields
without relying on pointer width. Unselected later fields stay ignored. The
complete resolution is private until successful publication; content opacity,
group opacity, group revision and blend remain independent. Source effects keep
the 32-byte Gaussian/box prefix, full shadow admission, original physical limits,
ordered chain/revision, partial trailing bytes and zero-filled resolved storage.

Scissors retain original logical far-edge addition before DPI multiplication,
physical clamping, strict near-integer snap, floor/ceil and the distinct selected
empty-clip state. Rounded masks retain the original double determinant and
ordered four radius constraints. Texture masks retain actual selected owners;
clip chains retain immutable raw arrays. Initial header/count admission does not
replace the full direct clip raster producer's geometry and device gates.

`NativeDirectFrame` carries only the actual common physical extent, DPI and clear
color. Family retention flags/revisions remain family inputs. Its frame uniforms
use the original independent float expressions and negative physical coverage
words; no repaired projection or extra intermediate-finite policy is introduced.

Direct image inputs preserve the original legacy/full-sampler split, all raw
source flags/reserved values, selected views, nullable owned pixels, independent
mask descriptor, caller image/content revisions, source/destination rectangles,
transform and opacity. Header admission precedes group lookup. Pixel capacity is
checked only after a group miss and only when the actual texture needs uploading;
a warm image revision can legitimately omit pixels. No scene resource or font
metadata is fabricated to represent these inputs.

The four canonical vertices preserve corner order, transform/addition order,
straight source alpha, negative cubic alpha, explicit nearest/linear/Fant tags,
UV division, clamp addressing and all original zero fields. The CPU cache uses
the original caller content revision, sampling/cubic values, content opacity and
image dimensions. Payload hashes append the original image revision, sampling,
16-bit canonical anisotropy, selected cubic values and mask revision.

`NativeDirectRenderer::render_image` connects actual RGBA uploads or selected
external textures, full samplers, immutable vertex/index/frame bindings, exact
96-byte physical mask mappings and canonical Texture shaders. Masked straight
images use the original straight-output pipeline; unmasked images use the
retained premultiplied-output entry. Completed source owners remain retained
through submission. Texture revisions update the actual upload texture in queue
order; external producers stay borrowed and owned views are never reconstructed.
Private image-mask resources survive intervening unmasked calls. GPU cache
publication follows the actual frame submission, and metrics report actual
uploads/allocations separately from the caller's payload hash and texture
generation. Native direct group, vector, path and glyph implementations have
their own source ledgers and independent qualification.

The original native public target-format exclusion remains. Device loss,
original bytes/float/callback/cache/ownership and pixels, browser execution,
performance and provider/package/source-application gates remain unqualified.

| Original source | SHA-256 |
| --- | --- |
| `Backend/progpu_native_draw_state.cpp` | `2c59e9107eb66374a7d939f95a7d03c78f7e78ad25e3a84ecf06281227021816` |
| `Backend/progpu_native_texture_execution.cpp` | `38359d898c75bb6e8c8e225ee384bd3ee93f6263679c03b69d7a1e5b715da1cf` |
| `Backend/progpu_native_image_execution.cpp` | `09135c8ead728a45d4e2a65ab9196b2a2a3fbff535b65d8f01816ef37c6b547e` |
| `Backend/progpu_native_image_layer_resources.cpp` | `8d8fb8816f1db86563b5ab1551446f928bf4915021f095cfc1b8737d2c16d523` |
| `Backend/progpu_native_pipeline.cpp` | `064c54ee475982af9dc6d6191ca5769582b6e82be7b0edb8f4dcbdacd48eecb4` |
| `Scene/progpu_native_semantic_validation.cpp` | `3b49e72ee4a6d3d6d413f3e5f6eb3772d3894e730a0ec4f1926e6b0642449c32` |
