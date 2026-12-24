# ProGPU Shipped-Code Formal Proof Gate

Every change that **adds, modifies, or refactors shipped ProGPU code** (NuGet packages, Rust crates, native C++ engine & WGSL shaders, Rust bindings under `bindings/rust/`, and browser/npm packages under `src/ProGPU.Native/browser/`) is machine-checked by **`formal/tools/check_change_proof_gate.py`** and enforced automatically on every PR and push to `main` via `.github/workflows/lean-formal-verification.yml`.

## What Counts as Shipped Code

- **Included (Gated)**:
  - All owned packable NuGet `.csproj` / `.targets` / `.props` packages under `src/` (including `eng/progpu-package-list.sh` portable, Avalonia, Drawing, mobile, and SDK packages).
  - All `src/ProGPU.Rust/{src, freetype/src, browser, windows-path}` library code.
  - All `src/ProGPU.Native/{src, Shaders, include, browser, browser/npm}` native engine, WGSL shader, C header, and `@progpu/native` npm runtime code.
  - All `bindings/rust/*` crates (`progpu-native`, `progpu-native-sys`).
- **Excluded (Not Gated)**:
  - Documentation (`docs/`, `*.md`), CI scripts (`eng/`, `.github/`), tests (`tests/`, `*_tests.rs`, `*_test.rs`, `lean_formal_tests.rs`, `src/ProGPU.Tests*`, `src/ProGPU.Backend.Tests`), samples (`src/ProGPU.Samples*`, `samples/`), and benchmarks (`src/ProGPU.Native.Benchmarks`).

## Three Enforced Gates

1. **100% Direct Shipped Package Inventory Audit** (always runs):
   Every owned shipped package/crate/unit must be registered in `formal/codebase_manifest.json` and `formal/ProGpuLean/Catalogs/CodebaseCatalog.lean`, linked to a **self-anchored** kernel-audited Lean 4 `primaryLaw` in `formal/build/laws-manifest.json` (`sourceFile` inside that exact unit — zero proxy/borrowed laws, `0 sorry`, `0` custom axioms), AND covered by ≥ 1 direct live source contract in `formal/contracts.json`.
2. **Zero-Stale Proof Pointer Audit** (always runs):
   Every `sourceFile` in `formal/build/laws-manifest.json`, `file` in `formal/contracts.json`, and `files` entry in `formal/proof_attestations.json` must exist on disk. Renaming or deleting a proven file without updating its proof anchor fails immediately.
3. **Added / Changed / Refactored Shipped-Code Diff Gate** (`--base-ref <ref>`):
   For every shipped unit modified in the diff, the PR must include **at least one unit-linked formal verification update**:
   - **Substantive Lean 4 proof update** (preferred for new logic, bug fixes, or semantic changes): add or update a theorem/proof in a `.lean` module under `formal/ProGpuLean/` that defines an audited law anchored to that unit (comment-only or unrelated-module edits are rejected).
   - **Live source contract update**: add or update a regex/value contract in `formal/contracts.json` anchored to a file in that unit (verified live by `check_contracts.py`).
   - **Audited refactor attestation** (for pure non-semantic refactors/renames/formatting): add a new/updated entry in `formal/proof_attestations.json` covering the refactored files and citing existing kernel-audited theorems for that exact unit.
4. **Naming & Organization Gate** (`formal/tools/check_naming_and_organization.py --require-laws-manifest`, tested by `test_naming_and_organization.py`):
   - **Layout & Barrels**: Root `formal/ProGpuLean.lean` imports only top-level category barrels (`Core`, `Catalogs`, `Api`, `Interconnected`, `Performance`, `Bindings`, `Eng`, `Src`, `Registry`); every `.lean` file is transitively reachable (0 orphans) with exact POSIX case parity; all catalogs reside under `Catalogs/`; all scripts in `formal/tools/` are lowercase `snake_case`.
   - **File Naming & Sharding**: Strict `PascalCase` directory/file segments; zero chronological or ad-hoc tags (`Phase*`, `P8`..`P99`, `Wave*`, `*Fixes`, `*Deep`, `*Chunks*`, `Batch*`, `CoverageP*`); contiguous 2-digit zero-padded sharding (`Part01`..`PartNN`, `NN >= 2`); line budgets (`<= 300L` proofs, `<= 350L` registry, `<= 600L` catalogs).
   - **Organization-as-Files**: Every codebase proof file anchors at most 1 unit and lives inside that unit's deterministic `canonical_unit_dir(unit_path)`; every `Registry/<Domain>[PartNN].lean` file matches a canonical domain and defines `def laws : List LawEntry` inside `namespace ProGpuLean.Registry.<Module>` with domain-bucket purity.
   - **Proof, Namespace & Contract Names**: Every non-barrel module declares exact single `namespace ProGpuLean.<ModulePath>` matching its file path; every `theorem`/`lemma` is lowercase `snake_case` (`^[a-z][a-z0-9_]*$`) with zero phase/wave tags or 6-hex hash infixes; every contract ID in `formal/contracts.json` is dotted lowercase `snake_case` (`<area>.<unit>.<invariant>`).

## Adding a Brand-New Shipped Package or Crate

1. Add Lean 4 proofs for its core invariants under the unit's canonical path in `formal/ProGpuLean/` (`<= 300` lines per proof file, exact module namespace, `snake_case` theorems) and register the theorems in `formal/ProGpuLean/Registry/<Domain>[PartNN].lean` (aggregated by `formal/ProGpuLean/Registry.lean`).
2. Add the unit to `formal/codebase_manifest.json` and `formal/ProGpuLean/Catalogs/CodebaseCatalog.lean` (maintaining strict alphabetical order).
3. Add live source contract(s) in `formal/contracts.json` and oracle vector(s) in `formal/Oracle.lean` + `formal/tools/verify.py`.
4. Run full verification locally:
   ```bash
   python3 formal/tools/verify.py --all --base-ref origin/main
   ```

## Pure Refactor Attestation Schema (`formal/proof_attestations.json`)

```json
{
  "schemaVersion": 1,
  "attestations": [
    {
      "unit": "src/ProGPU.Rust/src/native_scene",
      "files": ["src/ProGPU.Rust/src/native_scene/wire.rs"],
      "laws": ["ProGpuLean.Src.ProGPURust.NativeScene.Root.wire_record_read_bounds_safe"],
      "reason": "Extracted helper function with identical WIRE_SIZE prefix check; no semantic change."
    }
  ]
}
```

Attestations are diff-scoped (an attestation from an earlier PR does not exempt future changes to the same file) and strictly checked against `formal/build/laws-manifest.json` and live paths on disk.
