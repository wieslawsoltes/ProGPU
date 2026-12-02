# Native JPEG, GIF and BMP readers

The native image module's format detection, header-only size query and
straight-RGBA8 decode are available in `image::native_codec`. The admitted
generation retains the input or its borrowed header views. Exact byte capacity
is checked before output allocation and decoding. The caller-owned decode
stages output until success and leaves trailing bytes intact. The direct owned
decode avoids a second pixel copy into a caller buffer. Conversion to the
renderer-owned `Image` separately applies its existing 16384-axis limit.

| Format | Ported producer rules |
| --- | --- |
| JPEG | Baseline, extended sequential and progressive 8-bit Huffman. Ordered marker/table admission, canonical 9-bit and longer Huffman lookup, restart predictor resets, progressive DC/AC first and refinement scans, coefficient retention on early entropy stop, 13-bit inverse DCT, original centered upsampling and grayscale/RGB/YCbCr/CMYK/YCCK conversion. No Exif orientation. |
| GIF | GIF87a/GIF89a first frame on its logical screen. Original block, palette and transparent-index selection, interlace pass order, bounded LZW dictionary and original short-stream/unset-index policy. Decoded indices stream into the clipped canvas with no frame-sized index allocation. |
| BMP | Windows and OS/2 core headers, rounded channel masks, padded rows in original top-down or bottom-up order, indexed 1/4/8 and 16/24/32-bit direct pixels, RLE4/RLE8 deltas, literal padding and tolerant end policy. |

The original native size/decode dispatcher identifies PNG and refers callers to
the dedicated PNG scratch contract. `NativeRasterCodec` selects those four
native readers through the existing explicit `EncodedRasterDecoder` adapter.
`NativeRasterEncoder` connects the native PNG/JPEG writers to the existing
prepared-pixel provider interface. The independent managed-equivalent default
remains selected by existing callers, including the original font bitmap path.
TIFF remains a caller-provided capability.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/include/progpu_native_image.hpp` | `68b412993d583effa1cfb37866732ae01f3e93c853f6918b7859baf646db83d4` |
| `src/ProGPU.Native/src/Image/progpu_native_raster.cpp` | `7aefffa034cde4b8bd70becbf04a69edb2ee2067037d503defa2998314cb1e26` |
| `src/ProGPU.Native/src/Image/progpu_native_bmp.cpp` | `e3179fe1951f6e0f78f00d53a3e17600aa8dd4c0a6bd6a040783e283c43a930b` |
| `src/ProGPU.Native/src/Image/progpu_native_gif.cpp` | `597e08a7aa7990d0fdcd2372b3abaad50ca5e1b238090154e25ce0480f9d3f4f` |
| `src/ProGPU.Native/src/Image/progpu_native_jpeg.cpp` | `a070da7b2ce8769cc23eda02547134f81391332d36ae85e6f4baa44fa194531a` |

Implementation and formatting only. Exact pixels, accepted malformed streams,
allocation/error behavior, browser execution and release qualification are
pending.
