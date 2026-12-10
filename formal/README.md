# ProGPU-Lean — Lean 4 Formal Verification Suite for ProGPU

`ProGPU-Lean` formally verifies core ProGPU subsystems — GPU struct ABI & bind-group contracts, core shaders (blending, color/unpremultiply, ROP3, Gaussian blur, RGB FIR5, HLSL zero-init), text rendering & atlas packing, and extensible vector/raster/batching engines — using **Lean 4.14.0**, connected directly to production Rust, WGSL, and C++ sources.

Inspired by Dashbit's [Formal verification of Elixir's set-theoretic types](https://dashbit.co/blog/formal-verification-of-elixir-set-theoretic-types) and [Lynx](https://github.com/josevalim/lynx).

## Quickstart

```bash
# Full verification pipeline (build with --wfail, kernel axiom audit, Rust/WGSL drift check, oracle tests)
python3 formal/tools/verify.py --all

# Regenerate LAWS.md and laws-manifest.json
python3 formal/tools/verify.py --write-laws

# Run GPU-free Rust differential tests against compiled Lean 4 oracle + Naga WGSL validation
CARGO_TARGET_DIR=/Volumes/1TB-macOS/.progpu-rust-target-qdk564g1 /Volumes/1TB-macOS/fcargo test --locked --no-default-features --test shader_validation --test lean_formal_differential

# Clean temporary Lean build artifacts
python3 formal/tools/verify.py --clean
```

## Covered Core Subsystems (Extensible)

| Subsystem | Lean Module | Production Targets |
|---|---|---|
| GPU ABI & Codecs | `ProGpuLean/Core/AbiLayout.lean` | `records.rs`, `geometry.rs`, `text/paint.rs`, `progpu_native_gpu_records.hpp`, `NativeSolidBox`/`NativeStroke`/`TextUpright` |
| Bind Groups & Dynamic Offsets | `ProGpuLean/Shaders/BindGroupsAndDynamicOffsets.lean` | `pipelines.rs`, `engine/mod.rs` (commit `bf6620750`), `eng/wgpu-hlsl/` |
| Core Blend & Color Shaders | `ProGpuLean/Shaders/BlendAndColor.lean` | `ImageBlend.wgsl`, `AdvancedBlend.wgsl`, `GroupBlend.wgsl`, `ArithmeticComposite.wgsl`, `GaussianBlurHorizontal.wgsl`, `GlyphRgbRasterizer.wgsl` |
| Text Placement & Coverage | `ProGpuLean/Text/PlacementAndCoverage.lean` | `placement.rs`, `TextGlyphGeometryCommon.wgsl`, `GlyphCoverageTransfer.wgsl`, `GlyphRgbComposite.wgsl` |
| Atlas Packing | `ProGpuLean/Text/AtlasPacking.lean` | `text/glyph/atlas/packing.rs`, `native_scene/engine/atlas.rs`, `path/managed_atlas/packing.rs` |
| Unicode & Shaping | `ProGpuLean/Text/UnicodeAndShaping.lean` | `script_properties.rs`, `indic_syllables.rs`, `normalization.rs`, `bidi/resolve.rs`, `horizontal.rs`, `text/layout.rs` |
| Vector, Raster & Batching | `ProGpuLean/Vector/RasterAndBatching.lean` | `PathRasterizerCommon.wgsl`, `PathRasterizer.wgsl`, `geometry.rs`, `scissor.rs`, `state.rs`, `draw_bounds.rs`, `range_upload.rs` |

See [`ARCHITECTURE.md`](ARCHITECTURE.md), [`LAWS.md`](LAWS.md), and [`EXTENDING.md`](EXTENDING.md).
