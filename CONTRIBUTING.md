# Contributing to ProGPU

Thank you for contributing to ProGPU.

## 1. Mandatory Three-Way Parity Policy (C++ / Rust / C#)

ProGPU maintains **three first-class implementations** of one shared rendering, scene, shader, and text contract:

| Implementation | Primary Source Trees | Runtime Stack |
|---|---|---|
| **C++** (`ProGPU.Native`) | `src/ProGPU.Native/` | C++20 + `wgpu-native` / Dawn / WebGPU |
| **Rust** (`ProGPU.Rust`) | `src/ProGPU.Rust/`, `Cargo.toml` | `#![forbid(unsafe_code)]` Rust + `wgpu` |
| **.NET / C#** | `src/ProGPU.Backend/`, `src/ProGPU.Scene/`, `src/ProGPU.Vector/`, `src/ProGPU.Text/`, `src/ProGPU.Compute/`, `src/ProGPU.Backend.Native/`, `src/ProGPU.Scene.Native/` | .NET 10 + Silk.NET WebGPU / Dawn |

**All three implementations (C++, Rust, and C#) MUST be kept on par whenever you:**

1. **Implement a new feature or rendering capability** (primitives, brushes, clips, layer effects, text/shaping/layout, hit testing, color spaces, codecs, wire commands/flags).
2. **Refactor architecture, pipelines, resource pooling, batching, or scene/text data flow.**
3. **Add, split, or optimize WGSL shaders or GPU algorithms.**
4. **Land any performance optimization** (CPU or GPU hot paths, compact streams, instanced fast paths, spatial batching, zero-allocation text shaping, pipeline prewarming, memory reductions).
5. **Fix a rendering, text, correctness, or lifetime bug** whose algorithm exists in more than one implementation.

### Rules for Every Change

- **Single Canonical WGSL Shaders**: Never fork or duplicate `.wgsl` files per language. Every production shader module in `src/ProGPU.Backend/Shaders/`, `src/ProGPU.Native/Shaders/`, `src/ProGPU.Scene/Shaders/`, and `src/ProGPU.Vector/Shaders/` is shared verbatim by C++, Rust, and C#, must begin with `// Algorithm:`, `// Time complexity:`, and `// Space complexity:` comments, and must avoid GLSL-reserved identifiers (such as `packed`).
- **Synchronized Wire & Contract Definitions**: When changing `src/ProGPU.Native/include/progpu_native*.h`, update the Rust wire bindings (`src/ProGPU.Rust/src/native_scene/wire/`), regenerate the C# contract (`./eng/progpu-generate-native-contract.sh`), and update `ProGPU.Backend.Native` / `ProGPU.Scene.Native` in the same change.
- **No Unexplained One-Sided Changes**: Prefer updating all three implementations in one reviewable PR. If scope or platform packaging requires linked follow-up PRs, link them explicitly and do not treat the work as complete until all three sides are merged and green. If a change is genuinely specific to a single host runtime (e.g., an MSBuild/NuGet target, a CMake flag, or a Cargo feature), state the concrete reason the other two implementations do not apply in the PR description.
- **Matched Tests & Benchmarks**: Add regression tests across the affected stacks (xUnit in `src/ProGPU.Tests/`, C++ tests in `src/ProGPU.Native/tests/`, and Rust unit/GPU/oracle tests in `src/ProGPU.Rust/tests/`). Performance optimizations must verify comparable improvements and zero regressions.

## 2. Verification Before Opening a Pull Request

Run the relevant gates for every touched stack:

- **.NET / C#**:
  - `dotnet test src/ProGPU.Tests/ProGPU.Tests.csproj -c Release --filter "FullyQualifiedName~ShaderResourceTests|FullyQualifiedName~ShaderIdentifierCompatibilityTests"`
  - Targeted unit/GPU test suites in `src/ProGPU.Tests/` and `src/ProGPU.Backend.Tests/`
  - `./eng/progpu-verify-native-contract.sh` (whenever native headers or contracts change)
- **Rust**:
  - `cargo fmt --all --check`
  - `cargo clippy --locked --workspace --all-features --all-targets -- -D warnings`
  - `cargo test --locked --workspace --test shader_validation` (and relevant unit/GPU/differential oracle tests from `.github/workflows/rust.yml`)
- **C++**:
  - Build and test `src/ProGPU.Native` (and run `python3 eng/progpu-generate-mil-coverage.py` if `progpu_native_mil.cpp` changed)

## 3. Repository Hygiene

- Keep temporary build directories, benchmark captures, and test dumps out of the repository working tree.
- See [`agents.md`](agents.md) for the complete engineering, shader, text, and performance regression handbook.
