# ProGPU-Lean: Lean 4 Formal Verification Suite for ProGPU

Machine-checked **Lean 4 (`v4.36.0`)** formal verification suite connected directly to ProGPU's Rust, WGSL, C++, C#, and JS/TS codebase via strict compiler flags, independent kernel replay, live source-contract drift detection, kernel axiom auditing, coverage & shipped-code proof gates, deterministic conformance fixtures, and executable Lean-to-Rust differential testing.

## Quickstart

Requires [Lean 4 / elan](https://github.com/leanprover/elan) (auto-selects `leanprover/lean4:v4.36.0` from `formal/lean-toolchain`, zero external Lake packages) and Python 3.

```bash
# Run full formal verification pipeline (build --wfail, axiom audit, conformance zero-drift,
# contracts, 100% coverage, naming/organization, change-proof gate, AST parity, oracle tests)
python3 formal/tools/verify.py --all --kernel-check --base-ref origin/main

# Run independent kernel verification directly
cd formal && lake build --wfail && lake env leanchecker --fresh ProGpuLean

# Regenerate deterministic conformance fixtures from verified executable Lean specs
cd formal && lake exe export_conformance --write conformance_vectors.json

# Run live Rust <-> Lean 4 differential & conformance replay tests
PROGPU_REQUIRE_LEAN_ORACLE=1 cargo test --locked --features gpu --lib lean_formal_tests

# Clean local Lean and generated report build artifacts
python3 formal/tools/verify.py --clean
```

Generated reports (`laws-manifest.json`, `LAWS.md`, `proof-coverage.json`, `PROOF_COVERAGE.md`, `api-coverage.json`, `API_COVERAGE.md`) are written into the gitignored `formal/build/` directory on every run.

## Trust Boundary & 5-Layer Defense in Depth

Formal proofs verify mathematical specifications of ProGPU subsystems; **end-to-end assurance** rests on five enforced layers:

1. **Strict Lean 4.36.0 Compiler & Zero External Dependencies (`formal/lakefile.toml`, `formal/lake-manifest.json`)**:
   - Compiled with `autoImplicit = false`, `relaxedAutoImplicit = false`, `warningAsError = true`, `warn.sorry = true`, and `--wfail`.
   - Zero external Lake packages (`"packages": []`), restricting the proof TCB to the pinned Lean 4 core + stdlib.
2. **Independent Kernel Replay & Full-Environment Axiom Audit (`formal/Audit.lean`, `leanchecker`, `axiom-audit`)**:
   - `Audit.lean` dynamically prints `Lean.versionString`, checks every registered law in `ProGpuLean.Registry.allLaws`, and sweeps **every** `.thmInfo`, `.defnInfo`, and `.opaqueInfo` declaration in `ProGpuLean.*` via `Lean.collectAxioms` while rejecting any custom `.axiomInfo`, `sorryAx`, `Lean.trustCompiler`, or `Lean.ofReduceBool`.
   - CI additionally replays the compiled `.olean` environment through the independent bundled `leanchecker` binary and `axiom-audit` (`--allow propext,Classical.choice,Quot.sound`).
3. **Executable Conformance Fixtures (`formal/ExportConformance.lean` -> `formal/conformance_vectors.json`)**:
   - Evaluates the kernel-verified executable Lean specifications directly to deterministic JSON fixtures checked for zero drift by `verify.py --conformance` and replayed against live `progpu` Rust code in `cargo test`.
4. **Live Rust/C++/JS Differential Oracle (`formal/Oracle.lean`)**:
   - Executes live differential suites across Rust (`src/ProGPU.Rust/src/lean_formal_tests.rs`), C++20, and Browser JS (`scene.js`).
5. **Executable Source Contracts, AST Parity & 100% Coverage/Change-Proof Gates (`formal/contracts.json`, `formal/tools/`)**:
   - `check_contracts.py` anchors comment-stripped and `#[cfg(test)]`-stripped executable Rust, WGSL, C++, C#, and JS/TS tokens and safety guards directly to audited Lean theorems.
   - `check_shader_coverage.py`, `check_text_stack_coverage.py`, `check_codebase_coverage.py`, `proof_coverage.py`, `api_coverage.py`, `check_ast_constants.py`, `check_naming_and_organization.py`, and `check_change_proof_gate.py` enforce 100% shader/text/codebase/API coverage and proof updates on every shipped change.

**Explicit Non-Goals / Boundary**: Lean proofs do not verify `rustc`/LLVM/WGSL driver compilation, hardware GPU scheduling, or `unsafe` FFI pointers beyond the verified ABI layout contracts and live differential tests.

## High-Risk Subsystem Traceability Matrix

| Audited Subsystem | Rust Source(s) | Lean 4 Proof Module (`formal/ProGpuLean/`) | Key Verified Theorems | Conformance / Live Rust Test |
|---|---|---|---|---|
| **1. Damage Collapse, Partial Chunk Upload & NaN Scissor** | `src/ProGPU.Rust/src/native_scene/execution/scissor.rs`, `engine/range_upload.rs` | `Src/ProGPURust/NativeScene/DamageChunkCullingAndNan.lean` | `progpu_damage_collapse_over_approximates_all_rects`, `progpu_range_upload_partial_tail_chunk_sound`, `progpu_nan_scissor_wraparound_counterexample_and_fix`, `progpu_outward_scissor_snap_encloses_all_intervals` | `damageChunkCullingAndNan` -> `progpu::lean_formal_tests::replay_lean_conformance_vectors_progpu` |
| **2. Nested Layer LIFO, GroupTree Reset & LayerSlot Grow-Only** | `src/ProGPU.Rust/src/native_scene/builder/scopes.rs`, `engine/compiler.rs`, `engine/mod.rs` | `Src/ProGPURust/NativeScene/NestedLayerReentrancy.lean` | `progpu_nested_layer_lifo_isolation_and_bounds`, `progpu_group_tree_cache_reset_prevents_cross_node_misrender`, `progpu_layer_slot_grow_only_prevents_scissor_oob` | `nestedLayerReentrancy` -> `progpu::lean_formal_tests::replay_lean_conformance_vectors_progpu` |
| **3. Glyph Atlas 8px Shelf Packing & Idle Abandon Drain** | `src/ProGPU.Rust/src/text/glyph/atlas/packing.rs`, `atlas.rs` | `Src/ProGPURust/Text/GlyphAtlasIdleDrain.lean` | `progpu_atlas_shelf_packing_8px_class_and_gutter_sound`, `progpu_atlas_eviction_and_abandon_drain_sound` | `glyphAtlasIdleDrain` -> `progpu::lean_formal_tests::replay_lean_conformance_vectors_progpu` |
| **4. Async Fence Monotonicity, Device-Lost & Pipeline Unwind Safety** | `src/ProGPU.Rust/src/native_scene/engine_gpu/recovery.rs`, `engine/pipelines.rs` | `Src/ProGPURust/NativeScene/AsyncFrameGenerationImmunity.lean` | `progpu_async_fence_and_device_lost_stale_immune`, `progpu_pipeline_cache_unwind_guard_deadlock_free` | `asyncFrameGenerationImmunity` -> `progpu::lean_formal_tests::replay_lean_conformance_vectors_progpu` |
| **5. Text CRLF Monoid & UTF-16 Surrogate Cluster Extents** | `src/ProGPU.Rust/src/text/layout/shaping.rs`, `writer.rs` | `Src/ProGPURust/Text/CrlfMonoidAndClusterAnchors.lean` | `progpu_text_crlf_monoid_homomorphism_exact`, `progpu_utf16_surrogate_cluster_end_never_splits_pair` | `crlfMonoidAndClusterAnchors` -> `progpu::lean_formal_tests::replay_lean_conformance_vectors_progpu` |

## Directory Layout & Adding Proofs

Proof modules must follow the canonical naming & organization conventions enforced by `check_naming_and_organization.py` and `proof_coverage.py --require-aligned` and stay within the **300-line** per-file budget:

| Prefix | Purpose |
|---|---|
| `formal/ProGpuLean/Core/Models/` | Shared foundational models (`LawEntry`, ABI layout, shaders, text, vector, IEEE-754, file invariants) |
| `formal/ProGpuLean/Src/` | Unit-aligned proofs mirroring `src/` via 1-to-1 `canonical_unit_dir(unit_path)` (e.g., `Src/ProGPUBackend/`, `Src/ProGPUBackendNative/`, `Src/ProGPURust/NativeScene/`) |
| `formal/ProGpuLean/Bindings/`, `Eng/` | Proofs mirroring `bindings/` and `eng/` |
| `formal/ProGpuLean/Api/`, `Interconnected/`, `Performance/` | Cross-boundary API, soundness, and complexity/memory proofs |
| `formal/ProGpuLean/Catalogs/` | Machine-checked `CodebaseCatalog.lean`, `ShaderCatalog*.lean`, and `TextStackCatalog.lean` |
| `formal/ProGpuLean/Registry/` | Domain-aligned law registries (`Registry/<Domain>[Part01..NN].lean`) aggregated by `formal/ProGpuLean/Registry.lean` |

To add a proof for new or changed code:
1. Place the PascalCase `.lean` module under the unit's canonical directory (e.g., `formal/ProGpuLean/Src/<Unit>/<Topic>.lean`, `<= 300` lines, exact single `namespace ProGpuLean.<ModulePath>`, lowercase `snake_case` theorem names, no `Phase*`/`P*`/`Wave*`/`Deep`/`Fixes` tags) and import it from its directory barrel `<Unit>.lean`.
2. Register each theorem in the matching domain registry under `formal/ProGpuLean/Registry/<Domain>[PartNN].lean` (aggregated by `Registry.lean`).
3. Add or update executable source contract(s) in `formal/contracts.json` using dotted lowercase `snake_case` IDs (`<area>.<unit>.<invariant>`), plus conformance vectors in `formal/ExportConformance.lean` or oracle commands in `formal/Oracle.lean` where applicable.
4. Run `python3 formal/tools/verify.py --all --kernel-check --base-ref origin/main`.

See [PROOF_GATE.md](PROOF_GATE.md) for the full shipped-code proof gate specification and pure-refactor attestation schema.
