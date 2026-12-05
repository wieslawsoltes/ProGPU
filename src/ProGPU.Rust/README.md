# ProGPU Rust (`progpu`)

Pure-Rust implementation of ProGPU's GPU rendering engine, binary scene stream (`PGS1`) execution, analytic/path/stroke/glyph pipelines, OpenType/Unicode text shaping, font parsing, geometry, and image codecs built on `wgpu`.

## Features

- `gpu` *(default)*: Full WebGPU rendering engine (`wgpu` + `naga`), canonical WGSL shaders (including lean split UI shaders, tiled path rasterization, path scatter, and GPU layer effects).
- `window`: Desktop `winit` host example (`--example winit`).
- `browser`: WebAssembly / WebGPU browser host (`--example browser`).
- `native-freetype`: Optional signed FreeType outline provider on desktop targets.

## Modules

- `native_scene`: Native `PGS1` binary scene stream parser, semantic validator, builder, retained group-tree delta engine, GPU execution (`engine_gpu`), direct rendering (`direct`), GPU layer effects, and Direct2D/MIL adapters.
- `renderer` & `scene`: High-level retained scene and GPU renderer, including 3D meshes, ShaderToy, backdrop materials, image filters, and static DXF replay.
- `font` & `text`: SFNT/TrueType/CFF/CFF2/variable font parsing, system font catalog, Unicode BiDi/grapheme/line-break/normalization, and OpenType GSUB/GPOS shaping.
- `geometry`, `path`, `vector`: Analytic quad expansion, path fill/stroke/dash/boolean/widening/measure, and hit testing.
- `image`, `shaders`: Native PNG/JPEG/BMP/GIF/PSD codecs and compile-time embedded canonical WGSL shaders.

## Build & Test

```sh
# All-feature unit tests (CPU + shader validation)
cargo test --locked --all-features

# CPU-only build (no GPU dependencies)
cargo test --locked --no-default-features

# GPU rendering tests (requires a WebGPU adapter)
cargo test --locked --test gpu_rendering -- --ignored --nocapture

# Strict lints (native and WASM)
cargo clippy --locked --all-targets --all-features -- -D warnings
cargo clippy --locked --target wasm32-unknown-unknown --features browser --example browser -- -D warnings

# Desktop and browser examples
cargo run --locked --features window --example winit
bash eng/progpu-test-rust-browser.sh
```
