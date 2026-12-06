## Summary

<!-- Describe what changed and why. -->

## Three-Way Parity Checklist (C++ / Rust / C#)

All new features, refactors, shader updates, wire/ABI changes, and performance optimizations must keep **C++ (`ProGPU.Native`)**, **Rust (`ProGPU.Rust`)**, and **.NET / C# (`ProGPU.Backend` / `Scene` / `Vector` / `Text` / `Backend.Native`)** on par (see `CONTRIBUTING.md` and `agents.md` §A-2.1).

- [ ] **C++ (`src/ProGPU.Native/`)**: Updated and tested (or explain below why not applicable)
- [ ] **Rust (`src/ProGPU.Rust/`)**: Updated and tested (or explain below why not applicable)
- [ ] **.NET / C# (`src/ProGPU.*`)**: Updated and tested (or explain below why not applicable)
- [ ] **Canonical Shaders**: All shared `.wgsl` modules remain single-source across C++/Rust/C# with `// Algorithm:`, `// Time complexity:`, `// Space complexity:` headers and pass `ShaderResourceTests` + Rust `shader_validation`
- [ ] **Contracts / Wire**: Regenerated via `./eng/progpu-generate-native-contract.sh` if native headers changed

<!-- If any implementation is marked N/A, record the concrete technical reason here: -->

## Verification

<!-- List exact tests, gates, or benchmarks run and their results. -->
