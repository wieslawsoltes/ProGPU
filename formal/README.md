# ProGPU-Lean: Lean 4 Formal Verification Suite for ProGPU

Machine-checked **Lean 4 (`v4.14.0`)** formal verification suite connected directly to ProGPU's Rust, WGSL, C++, C#, and JS/TS codebase via live source-contract drift detection, kernel axiom auditing, coverage & shipped-code proof gates, and executable Lean-to-Rust differential testing.

## Quickstart

Requires [Lean 4 / elan](https://github.com/leanprover/elan) (auto-selects `leanprover/lean4:v4.14.0` from `formal/lean-toolchain`) and Python 3.

```bash
# Run full formal verification pipeline (build, axiom audit, contracts, coverage, change-proof gate, oracle tests)
python3 formal/tools/verify.py --all --base-ref origin/main

# Run Rust differential tests against the live Lean 4 oracle
PROGPU_REQUIRE_LEAN_ORACLE=1 cargo test --locked --features gpu --lib lean_formal_tests

# Clean local Lean and generated report build artifacts
python3 formal/tools/verify.py --clean
```

Generated reports (`laws-manifest.json`, `LAWS.md`, `proof-coverage.json`, `PROOF_COVERAGE.md`, `api-coverage.json`, `API_COVERAGE.md`) are written into the gitignored `formal/build/` directory on every run.

## Architecture & Verification Loop

1. **Kernel-Checked Lean 4 Proofs (`formal/ProGpuLean/`)**: Pure `lean4:v4.14.0` core + stdlib (zero external Mathlib dependencies), compiled with `lake build --wfail`.
2. **Kernel Axiom Auditor (`formal/Audit.lean`)**: Runs via `lake env lean --run Audit.lean write`, rejecting `sorryAx`, `Lean.trustCompiler`, custom axioms, duplicate registrations, and non-theorems across every registered law and every theorem in `ProGpuLean.*`.
3. **Live Source Contracts (`formal/contracts.json`, `formal/tools/check_contracts.py`)**: Verifies comment-stripped and `#[cfg(test)]`-stripped Rust, WGSL, C++, C#, and JS/TS code tokens, constants, and struct/layout anchors against audited Lean theorems.
4. **100% Coverage & Hygiene Gates (`formal/tools/`)**:
   - `check_shader_coverage.py` — 100% WGSL/GLSL/HLSL/Metal shader & inline generator coverage against `shader_manifest.json` and `Catalogs/ShaderCatalog*.lean`.
   - `check_text_stack_coverage.py` — 100% text-stack unit coverage with strict file counts across all 14 implementations (`text_stack_manifest.json` & `Catalogs/TextStackCatalog.lean`).
   - `check_codebase_coverage.py` — 100% codebase unit coverage with self-anchored laws and strict file counts (`codebase_manifest.json` & `Catalogs/CodebaseCatalog.lean`).
   - `proof_coverage.py` — 100% submodule/file/symbol proof coverage and `<= 300`-line aligned module hygiene.
   - `api_coverage.py` — 100% public API coverage across C-ABI headers, Rust, C#, Browser JS/TS, and WGSL entrypoints, plus C-ABI ↔ C# parity.
   - `check_change_proof_gate.py` (+ `test_change_proof_gate.py`) — shipped-code diff gate enforcing proof/contract/attestation updates on every PR (see [PROOF_GATE.md](PROOF_GATE.md)).
   - `check_naming_and_organization.py` (+ `test_naming_and_organization.py`) — strict file/directory organization, canonical unit-dir alignment, exact module-path namespaces, `snake_case` theorem names, domain-aligned `Registry/`, and canonical dotted `contracts.json` IDs (see [PROOF_GATE.md](PROOF_GATE.md)).
   - `check_ast_constants.py` — deterministic AST/header/WGSL constant & sequential struct-layout parity gate across C/C++, C#, Rust, and WGSL against `Oracle.lean`.
5. **Executable Cross-Language Lean Oracle (`formal/Oracle.lean`)**: Runs via `lake env lean --run Oracle.lean` for `verify.py --oracle-test`, live C++20 + Browser/JS (`scene.js`) differential tests (`run_cross_lang_oracles.py`, `browser_oracle_test.mjs`), and live Rust differential tests in `src/ProGPU.Rust/src/lean_formal_tests.rs` (executed with `PROGPU_REQUIRE_LEAN_ORACLE=1` in CI).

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
3. Add or update executable source contract(s) in `formal/contracts.json` using dotted lowercase `snake_case` IDs (`<area>.<unit>.<invariant>`), plus oracle commands in `formal/Oracle.lean` + `formal/tools/verify.py` where applicable.
4. Run `python3 formal/tools/verify.py --all --base-ref origin/main`.

See [PROOF_GATE.md](PROOF_GATE.md) for the full shipped-code proof gate specification and pure-refactor attestation schema.
