#!/usr/bin/env python3
"""Comprehensive unit tests for ProGPU's Shipped-Code Change-Proof Gate."""

from __future__ import annotations

import json
import pathlib
import subprocess
import sys
import tempfile
import unittest

TOOLS_DIR = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(TOOLS_DIR))
import check_change_proof_gate as gate  # noqa: E402


def _git(cwd: pathlib.Path, *args: str) -> None:
    subprocess.run(
        ["git", *args],
        cwd=str(cwd),
        check=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        text=True,
    )


def _write(path: pathlib.Path, text: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def _commit_all(repo: pathlib.Path, msg: str) -> str:
    _git(repo, "add", "-A")
    _git(repo, "commit", "-m", msg)
    return subprocess.run(
        ["git", "rev-parse", "HEAD"], cwd=str(repo), check=True, text=True, capture_output=True
    ).stdout.strip()


def _make_fixture_repo(tmp: pathlib.Path) -> tuple[pathlib.Path, str]:
    repo = tmp / "progpu-fixture"
    repo.mkdir()
    _git(repo, "init", "-b", "main")
    _git(repo, "config", "user.name", "Test")
    _git(repo, "config", "user.email", "test@example.com")

    _write(
        repo / "eng" / "progpu-package-list.sh",
        "progpu_portable_package_projects=(\n  src/ProGPU.Alpha/ProGPU.Alpha.csproj\n  src/ProGPU.Beta/ProGPU.Beta.csproj\n)\n",
    )
    _write(repo / "src" / "ProGPU.Alpha" / "ProGPU.Alpha.csproj", "<Project><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>\n")
    _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 64; }\n")
    _write(repo / "src" / "ProGPU.Beta" / "ProGPU.Beta.csproj", "<Project><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>\n")
    _write(repo / "src" / "ProGPU.Beta" / "Widget.cs", "public static class Beta { public const int Cap = 16; }\n")
    _write(repo / "docs" / "README.md", "# Docs\n")

    _write(
        repo / "formal" / "ProGpuLean" / "AlphaProofs.lean",
        "namespace ProGpuLean.Alpha\ntheorem alpha_limit_pos : 0 < 64 := by decide\nend ProGpuLean.Alpha\n",
    )
    _write(
        repo / "formal" / "ProGpuLean" / "BetaProofs.lean",
        "namespace ProGpuLean.Beta\ntheorem beta_cap_pos : 0 < 16 := by decide\nend ProGpuLean.Beta\n",
    )
    _write(
        repo / "formal" / "ProGpuLean" / "Catalogs" / "CodebaseCatalog.lean",
        'def units := ["src/ProGPU.Alpha", "src/ProGPU.Beta"]\n',
    )
    _write(
        repo / "formal" / "codebase_manifest.json",
        json.dumps(
            {
                "unitCount": 2,
                "units": [
                    {
                        "path": "src/ProGPU.Alpha",
                        "domain": "backendsRuntime",
                        "fileCount": 1,
                        "primaryLaw": "ProGpuLean.Alpha.alpha_limit_pos",
                    },
                    {
                        "path": "src/ProGPU.Beta",
                        "domain": "backendsRuntime",
                        "fileCount": 1,
                        "primaryLaw": "ProGpuLean.Beta.beta_cap_pos",
                    },
                ],
            },
            indent=2,
        ),
    )
    _write(
        repo / "formal" / "laws-manifest.json",
        json.dumps(
            {
                "laws": [
                    {
                        "theorem": "ProGpuLean.Alpha.alpha_limit_pos",
                        "sourceFile": "src/ProGPU.Alpha/Core.cs",
                    },
                    {
                        "theorem": "ProGpuLean.Beta.beta_cap_pos",
                        "sourceFile": "src/ProGPU.Beta/Widget.cs",
                    },
                ]
            },
            indent=2,
        ),
    )
    _write(
        repo / "formal" / "contracts.json",
        json.dumps(
            {
                "contracts": [
                    {
                        "id": "alpha.limit",
                        "file": "src/ProGPU.Alpha/Core.cs",
                        "pattern": "Limit = (64);",
                        "expected": "64",
                    }
                ]
            },
            indent=2,
        ),
    )
    _write(
        repo / "formal" / "proof_attestations.json",
        json.dumps({"schemaVersion": 1, "attestations": []}, indent=2),
    )
    base = _commit_all(repo, "initial")
    return repo, base


class ProGpuChangeProofGateTests(unittest.TestCase):
    def test_1_non_shipped_docs_and_tests_only_pass(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "docs" / "README.md", "# Updated Docs\n")
            _write(repo / "src" / "ProGPU.Alpha" / "tests" / "AlphaTests.cs", "// test\n")
            _write(repo / "src" / "ProGPU.Samples" / "Demo.cs", "// sample\n")
            _commit_all(repo, "docs and tests only")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 0, report)
            self.assertEqual(report["diffGate"]["shippedFilesAffected"], 0)

    def test_2_shipped_change_without_formal_update_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 128; }\n")
            _commit_all(repo, "modify shipped file without proofs")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1)
            self.assertTrue(any("src/ProGPU.Alpha" in f for f in report["failures"]), report)

    def test_3_comment_only_lean_edit_fails_antigaming(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 128; }\n")
            _write(
                repo / "formal" / "ProGpuLean" / "AlphaProofs.lean",
                "-- fake comment\n/- multi\nline comment -/\nnamespace ProGpuLean.Alpha\ntheorem alpha_limit_pos : 0 < 64 := by decide\nend ProGpuLean.Alpha\n",
            )
            _commit_all(repo, "comment-only lean edit")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("src/ProGPU.Alpha" in f for f in report["failures"]), report)

    def test_4_unrelated_lean_module_edit_fails_antigaming(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 128; }\n")
            _write(
                repo / "formal" / "ProGpuLean" / "BetaProofs.lean",
                "namespace ProGpuLean.Beta\ntheorem beta_cap_pos : 0 < 16 := by decide\ntheorem beta_extra : 1 + 1 = 2 := rfl\nend ProGpuLean.Beta\n",
            )
            _commit_all(repo, "unrelated lean edit")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("src/ProGPU.Alpha" in f for f in report["failures"]), report)

    def test_5_matching_substantive_lean_edit_passes(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 128; }\n")
            _write(
                repo / "formal" / "ProGpuLean" / "AlphaProofs.lean",
                "namespace ProGpuLean.Alpha\ntheorem alpha_limit_pos : 0 < 128 := by decide\nend ProGpuLean.Alpha\n",
            )
            _commit_all(repo, "matching lean proof update")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 0, report)
            self.assertIn("lean_proof(", report["diffGate"]["unitVerdicts"]["src/ProGPU.Alpha"])

    def test_6_matching_contract_update_passes(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Beta" / "Widget.cs", "public static class Beta { public const int Cap = 32; }\n")
            contracts = json.loads((repo / "formal" / "contracts.json").read_text())
            contracts["contracts"].append(
                {"id": "beta.cap", "file": "src/ProGPU.Beta/Widget.cs", "pattern": "Cap = (32);", "expected": "32"}
            )
            _write(repo / "formal" / "contracts.json", json.dumps(contracts, indent=2))
            _commit_all(repo, "matching contract update")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 0, report)
            self.assertIn("contract(", report["diffGate"]["unitVerdicts"]["src/ProGPU.Beta"])

    def test_7_valid_refactor_attestation_passes_and_replay_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { /* rename */ public const int Limit = 64; }\n")
            _write(
                repo / "formal" / "proof_attestations.json",
                json.dumps(
                    {
                        "schemaVersion": 1,
                        "attestations": [
                            {
                                "unit": "src/ProGPU.Alpha",
                                "files": ["src/ProGPU.Alpha/Core.cs"],
                                "laws": ["ProGpuLean.Alpha.alpha_limit_pos"],
                                "reason": "Comment cleanup only; alpha_limit_pos invariant unchanged.",
                            }
                        ],
                    },
                    indent=2,
                ),
            )
            c1 = _commit_all(repo, "refactor with attestation")
            code1, report1 = gate.check_gate(repo, base_ref=base, head_ref=c1)
            self.assertEqual(code1, 0, report1)
            self.assertEqual(report1["diffGate"]["unitVerdicts"]["src/ProGPU.Alpha"], "refactor_attestation")

            # Subsequent change to same file WITHOUT updating attestation must FAIL (no replay loophole)
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 999; }\n")
            c2 = _commit_all(repo, "subsequent change without updating formal/")
            code2, report2 = gate.check_gate(repo, base_ref=c1, head_ref=c2)
            self.assertEqual(code2, 1, report2)

    def test_8_invalid_attestation_unaudited_or_cross_unit_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 65; }\n")
            _write(
                repo / "formal" / "proof_attestations.json",
                json.dumps(
                    {
                        "schemaVersion": 1,
                        "attestations": [
                            {
                                "unit": "src/ProGPU.Alpha",
                                "files": ["src/ProGPU.Alpha/Core.cs"],
                                "laws": ["ProGpuLean.Beta.beta_cap_pos"],
                                "reason": "Attempting to cite an unrelated unit's theorem.",
                            }
                        ],
                    },
                    indent=2,
                ),
            )
            _commit_all(repo, "cross-unit attestation")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("not linked to unit" in f for f in report["failures"]), report)

    def test_9_new_shipped_package_uncataloged_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Gamma" / "ProGPU.Gamma.csproj", "<Project><PropertyGroup><IsPackable>true</IsPackable></PropertyGroup></Project>\n")
            _write(repo / "src" / "ProGPU.Gamma" / "New.cs", "public static class Gamma {}\n")
            _commit_all(repo, "new uncataloged package")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("ProGPU.Gamma" in f for f in report["failures"]), report)

    def test_10_stale_source_pointer_after_rename_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            (repo / "src" / "ProGPU.Beta" / "Widget.cs").rename(repo / "src" / "ProGPU.Beta" / "WidgetRenamed.cs")
            _commit_all(repo, "rename without updating laws-manifest")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("Stale sourceFile pointers" in f for f in report["failures"]), report)

    def test_11_proxy_cross_unit_primary_law_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            mpath = repo / "formal" / "codebase_manifest.json"
            manifest = json.loads(mpath.read_text())
            manifest["units"][1]["primaryLaw"] = "ProGpuLean.Alpha.alpha_limit_pos"
            _write(mpath, json.dumps(manifest, indent=2))
            _commit_all(repo, "borrow proxy primaryLaw from another unit")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("proxy/cross-unit primaryLaw" in f for f in report["failures"]), report)

    def test_12_block_comment_addition_inside_existing_comment_fails(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, _ = _make_fixture_repo(pathlib.Path(td))
            _write(
                repo / "formal" / "ProGpuLean" / "AlphaProofs.lean",
                "/- Existing\n   block comment\n-/\nnamespace ProGpuLean.Alpha\ntheorem alpha_limit_pos : 0 < 64 := by decide\nend ProGpuLean.Alpha\n",
            )
            base2 = _commit_all(repo, "add existing block comment")
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 256; }\n")
            _write(
                repo / "formal" / "ProGpuLean" / "AlphaProofs.lean",
                "/- Existing\n   fake code line inside comment: theorem sneaky : True := trivial\n   block comment\n-/\nnamespace ProGpuLean.Alpha\ntheorem alpha_limit_pos : 0 < 64 := by decide\nend ProGpuLean.Alpha\n",
            )
            _commit_all(repo, "edit inside existing block comment")
            code, report = gate.check_gate(repo, base_ref=base2, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("src/ProGPU.Alpha" in f for f in report["failures"]), report)

    def test_13_hit_test_is_production_code_not_test_exempt(self) -> None:
        self.assertFalse(gate.is_test_or_non_prod_file("src/ProGPU.Rust/src/native_scene/hit_test.rs"))
        self.assertFalse(gate.is_test_or_non_prod_file("src/ProGPU.Native/src/hit_test.cpp"))
        self.assertTrue(gate.is_test_or_non_prod_file("src/ProGPU.Rust/src/foo_test.rs"))
        self.assertTrue(gate.is_test_or_non_prod_file("src/ProGPU.Rust/src/lean_formal_tests.rs"))

    def test_14_cargo_declared_test_target_is_not_shipped_but_bin_target_is(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, _ = _make_fixture_repo(pathlib.Path(td))
            crate = repo / "src" / "ProGPU.Alpha"
            _write(
                crate / "Cargo.toml",
                '[package]\nname = "progpu-alpha"\nversion = "0.1.0"\n\n'
                '[[test]]\nname = "scenarios"\npath = "scenario_runs/main.rs"\nharness = false\n\n'
                '[[bin]]\nname = "alpha-tool"\npath = "tool/main.rs"\n',
            )
            base2 = _commit_all(repo, "declare a test and a bin target")
            _write(crate / "scenario_runs" / "main.rs", "fn main() { assert_eq!(1, 1); }\n")
            _commit_all(repo, "test binary only")
            code, report = gate.check_gate(repo, base_ref=base2, head_ref="HEAD")
            self.assertEqual(code, 0, report)
            self.assertEqual(report["diffGate"]["shippedFilesAffected"], 0, report)
            self.assertTrue(gate.is_test_or_non_prod_file("src/ProGPU.Alpha/scenario_runs/main.rs", repo))
            _write(crate / "tool" / "main.rs", "fn main() { println!(\"tool\"); }\n")
            _commit_all(repo, "shipped bin change without proof")
            code, report = gate.check_gate(repo, base_ref=base2, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertFalse(gate.is_test_or_non_prod_file("src/ProGPU.Alpha/tool/main.rs", repo))

    def test_15_cosmetic_contract_note_edit_fails_antigaming(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            repo, base = _make_fixture_repo(pathlib.Path(td))
            _write(repo / "src" / "ProGPU.Alpha" / "Core.cs", "public static class Alpha { public const int Limit = 128; }\n")
            cpath = repo / "formal" / "contracts.json"
            contracts = json.loads(cpath.read_text())
            contracts["contracts"][0]["note"] = "cosmetic note edit only"
            _write(cpath, json.dumps(contracts, indent=2))
            _commit_all(repo, "cosmetic note edit on contract")
            code, report = gate.check_gate(repo, base_ref=base, head_ref="HEAD")
            self.assertEqual(code, 1, report)
            self.assertTrue(any("src/ProGPU.Alpha" in f for f in report["failures"]), report)

    def test_16_native_cmake_maps_to_cataloged_include_unit(self) -> None:
        known = {"src/ProGPU.Native/include", "src/ProGPU.Rust/src"}
        shipped = set(known)
        self.assertEqual(
            gate.infer_unit_for_file("src/ProGPU.Native/CMakeLists.txt", known, shipped),
            "src/ProGPU.Native/include",
        )
        self.assertEqual(
            gate.infer_unit_for_file("src/ProGPU.Rust/Cargo.toml", known, shipped),
            "src/ProGPU.Rust/src",
        )


if __name__ == "__main__":
    unittest.main()
