# Third-Party Notices

ProGPU is licensed under the [MIT License](LICENSE). This file records third-party tools and components referenced by the repository.

## Lean 4 Formal Verification (`formal/`)

- Project: [Lean 4](https://github.com/leanprover/lean4) (toolchain pinned in `formal/lean-toolchain` to `leanprover/lean4:v4.36.0`), verified in CI with [lean-action](https://github.com/leanprover/lean-action), the bundled `leanchecker` kernel verifier, and [axiom-audit](https://github.com/leanprover-community/axiom-audit).
- License: Apache-2.0, Copyright (c) Lean FRO, LLC and contributors.
- Used for: the `formal/` machine-checked formal verification suite (`ProGpuLean`), built solely on the Lean 4 core and standard library with zero external Lake packages (`"packages": []` in `formal/lake-manifest.json`). No Lean 4 runtime code is linked into shipped Rust, C/C++, C#, or browser packages.
