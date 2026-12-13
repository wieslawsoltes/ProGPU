# ProGPU-Lean Architecture & Trust Boundaries

## 1. Tri-Language Code-Connected Verification Loop

1. **Kernel-Checked Proofs (`formal/ProGpuLean/**`)**: Pure `leanprover/lean4:v4.14.0` (zero Mathlib bloat, `--wfail`), checking all ABI, shader, text, atlas, and batching laws inside Lean's trusted kernel.
2. **Kernel Axiom Auditor (`formal/Audit.lean` → `progpu-audit`)**: Audits EVERY theorem in `ProGpuLean.*` via `Lean.collectAxioms`, rejecting `sorryAx`, `Lean.trustCompiler`, `Lean.ofReduceBool`, and custom axioms; generates `laws-manifest.json` and `LAWS.md`.
3. **Source-Contract Drift Guard (`formal/contracts.json` + `check_contracts.py`)**: Scans actual `.rs` and `.wgsl` files for all 19 `size_of::<...>()` assertions, atlas constants, `MIXED_KEY`, `16383.0` half-plane bounds, `glyph_rgb_fir5` coefficients, and `unpremultiply` clamp contracts.
4. **Executable Native Oracle (`formal/Oracle.lean` → `progpu-oracle`)**: Native binary evaluating exact proven Lean algorithms against live Rust tests (`src/ProGPU.Rust/tests/lean_formal_differential.rs`) without requiring a GPU device (`--no-default-features`).

## 2. Hardening Fixes Driven by Formal Verification

1. **`unpremultiply` Clamping in `AdvancedBlend.wgsl` & `GroupBlend.wgsl`**:
   - Unlike `ImageBlend.wgsl:20`, both shaders returned unclamped `color / alpha`. Proved (`unpremultiplyUnclamped_exceeds_unit_on_overbright`) that overbright premultiplied inputs (`c > a`) violate `[0, 1]^3`, breaking W3C `clip_color`'s branch mutual exclusion. Hardened both shaders with `clamp(color / alpha, vec3<f32>(0.0), vec3<f32>(1.0))` and proved exact equivalence on all valid premultiplied pixels (`unpremultiply_agree_when_valid`).
2. **`placement::flags` Collision Guard (`src/ProGPU.Rust/src/text/paint/placement.rs`)**:
   - Proved (`flags_codec_aliased_transfer_collision`) that unguarded `Aliased` (`-1.0 / -2.0`) + `transfer >= 1` encodes into `15.0`, which `TextGlyphGeometryCommon.wgsl` misdecodes as `colorGlyph = true`, `ClearType`, `useMvp = true`. Hardened `placement::flags` so non-grayscale modes emit `transfer = 0`, proven universally safe by `flags_codec_guarded_always_safe`.
