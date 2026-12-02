# Native PNG and JPEG writers

The `image::native_codec` APIs encode top-down, tightly packed straight-alpha
RGBA8. They return a complete owned candidate or the original numeric error.
Admission retains the signed 32-bit RGBA byte bound and JPEG's 16-bit axes.
Trailing input is ignored. Allocation failure cannot replace caller output.
The existing managed-compatible encoder options and explicit provider selection
remain independent.

PNG writes IHDR, one IDAT and IEND with the shared original CRC and Adler
recurrences. It keeps first-minimum row filters, the original match-chain
effort and lazy selection, the fixed block symbol limit, and the original
stored/fixed/dynamic cost ties and code construction order. Compression None
uses stored blocks and unfiltered rows.

JPEG writes the original JFIF marker order, quantization and Annex K tables,
scalar two-pass transform and quantization rounding. Quality clamps to 1–100.
Quality below 90 uses 4:2:0 and other values use 4:4:4. It ignores alpha, repeats
edge samples and preserves the ordered chroma average. Color samples live in a
bounded MCU, avoiding three image-sized temporary planes.

| Source at main 8ba5a217d | SHA-256 |
| --- | --- |
| `src/ProGPU.Native/include/progpu_native_image.hpp` | `68b412993d583effa1cfb37866732ae01f3e93c853f6918b7859baf646db83d4` |
| `src/ProGPU.Native/src/Image/progpu_native_png_encode.cpp` | `cc7aefecfb4e79ea1160ad2df7ea80b489465662fe674b5016aa48ad97bdbe82` |
| `src/ProGPU.Native/src/Image/progpu_native_jpeg_encode.cpp` | `e1fd939189f08e600d40d07b960eed57adfc171916601766334943caaa1672c8` |

Implementation and source formatting only. Exact bytes, malformed inputs,
round trips, default compiler arithmetic, browser and release qualification
remain unverified.
