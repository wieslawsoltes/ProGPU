# ProGPU Public API Proof Coverage Report (`ProGpuLean`)

| API Surface Layer | Covered / Total | Coverage | Progress |
|---|---:|---:|---|
| **Native C-ABI Headers (14 headers: funcs/structs/enums/defines)** | `226/226` funcs, `279/279` structs, `112/112` enums | **100.00%** | `[##################]` |
| **Rust Bindings & Engine Public API** | `10,933/10,933` items (`1007/1007` files) | **100.00%** | `[##################]` |
| **Managed .NET / C# Public API** | `3,014/3,014` types (`1257/1257` files) | **100.00%** | `[##################]` |
| **Browser / npm JS & TS Public API** | `28/28` exports (`5/5` files) | **100.00%** | `[##################]` |
| **WGSL GPU Shader Entrypoints** | `322/322` entrypoints (`136` shaders) | **100.00%** | `[##################]` |
| **All Tracked Public Symbols (102 units)** | `18,928/18,928` | **100.00%** | `[##################]` |
| **OVERALL PUBLIC API SURFACE** | `14,977/14,977` | **100.00%** | `[##################]` |

## Native C-ABI Header Breakdown (`src/ProGPU.Native/include/*.h`)

| Header | Functions | Structs | Enums | Defines | Law | Contract | Status |
|---|---:|---:|---:|---:|:---:|:---:|:---:|
| `src/ProGPU.Native/include/progpu_native.h` | 85 | 152 | 51 | 56 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_browser.h` | 3 | 1 | 0 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_dawn.h` | 3 | 1 | 0 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_direct2d.h` | 0 | 33 | 43 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_document_flow.h` | 10 | 16 | 0 | 1 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_layer_effects.h` | 11 | 8 | 6 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_mil.h` | 36 | 7 | 4 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_ray_tracing.h` | 3 | 1 | 1 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_text_flow.h` | 13 | 10 | 1 | 1 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_text_hinting.h` | 32 | 24 | 2 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_text_interaction.h` | 13 | 8 | 0 | 1 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_text_source.h` | 12 | 12 | 4 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_text_source_resource.h` | 2 | 5 | 0 | 0 | yes | yes | PASS |
| `src/ProGPU.Native/include/progpu_native_text_styles.h` | 3 | 1 | 0 | 4 | yes | yes | PASS |
