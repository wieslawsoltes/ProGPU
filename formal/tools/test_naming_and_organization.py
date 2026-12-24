#!/usr/bin/env python3
"""Unit tests for the Formal Proof Naming & Organization Gate (`check_naming_and_organization.py`).

Verifies every positive and negative rule against isolated synthetic repositories so
the naming/organization gate itself is non-gameable and regression-tested in CI.
"""

from __future__ import annotations

import json
import pathlib
import sys
import tempfile
import unittest

TOOLS_DIR = pathlib.Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

import check_naming_and_organization as gate  # noqa: E402


def write_text(path: pathlib.Path, content: str) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(content, encoding="utf-8")


def build_valid_fixture(root: pathlib.Path, suite: str = "DemoLean") -> None:
    """Create a minimal, 100%-compliant synthetic formal suite."""
    formal = root / "formal"
    sd = formal / suite

    write_text(root / "src" / "Demo.Core" / "alpha.rs", "pub fn alpha() -> u32 { 1 }\n")
    write_text(formal / ".gitignore", ".lake/\nbuild/\n")
    write_text(formal / "lean-toolchain", "leanprover/lean4:v4.14.0\n")
    write_text(formal / "lakefile.toml", f'name = "{suite}"\n')
    write_text(formal / "lake-manifest.json", "{}\n")
    write_text(formal / "Audit.lean", "-- audit\n")
    write_text(formal / "Oracle.lean", "-- oracle\n")
    write_text(formal / "README.md", "# Formal\n")
    write_text(formal / "PROOF_GATE.md", "# Proof Gate\n")
    write_text(formal / "tools" / "verify.py", "#!/usr/bin/env python3\n")
    write_text(formal / "tools" / "check_naming_and_organization.py", "#!/usr/bin/env python3\n")

    # Root entrypoint imports ONLY top-level category barrels
    write_text(
        formal / f"{suite}.lean",
        "\n".join(
            [
                f"import {suite}.Core",
                f"import {suite}.Catalogs",
                f"import {suite}.Src",
                f"import {suite}.Registry",
            ]
        )
        + "\n",
    )

    # Core
    write_text(sd / "Core.lean", f"import {suite}.Core.LawEntry\nimport {suite}.Core.Models.Math\n")
    write_text(
        sd / "Core" / "LawEntry.lean",
        f"namespace {suite}.Core.LawEntry\nstructure LawEntry where\n  theoremName : String\nend {suite}.Core.LawEntry\n",
    )
    write_text(
        sd / "Core" / "Models" / "Math.lean",
        f"namespace {suite}.Core.Models.Math\ndef idNat (n : Nat) : Nat := n\nend {suite}.Core.Models.Math\n",
    )

    # Catalogs
    write_text(
        sd / "Catalogs.lean",
        "\n".join(
            [
                f"import {suite}.Catalogs.CodebaseCatalog",
                f"import {suite}.Catalogs.ShaderCatalog",
                f"import {suite}.Catalogs.TextStackCatalog",
            ]
        )
        + "\n",
    )
    for cat in ("CodebaseCatalog", "ShaderCatalog", "TextStackCatalog"):
        write_text(
            sd / "Catalogs" / f"{cat}.lean",
            f"namespace {suite}.Catalogs.{cat}\ntheorem catalog_nonempty : 1 = 1 := rfl\nend {suite}.Catalogs.{cat}\n",
        )

    # Src (canonical unit dir for `src/Demo.Core` is `Src/DemoCore`)
    write_text(sd / "Src.lean", f"import {suite}.Src.DemoCore\n")
    write_text(sd / "Src" / "DemoCore.lean", f"import {suite}.Src.DemoCore.Alpha\n")
    write_text(
        sd / "Src" / "DemoCore" / "Alpha.lean",
        f"namespace {suite}.Src.DemoCore.Alpha\n"
        "theorem alpha_facade_nonneg (n : Nat) : 0 ≤ n := Nat.zero_le n\n"
        f"end {suite}.Src.DemoCore.Alpha\n",
    )

    # Registry
    write_text(
        sd / "Registry.lean",
        f"import {suite}.Core.LawEntry\n"
        f"import {suite}.Registry.CoreFramework\n"
        f"import {suite}.Registry.Catalogs\n"
        f"namespace {suite}.Registry\n"
        "def allLaws : List LawEntry := List.flatten [\n"
        "  CoreFramework.laws,\n"
        "  Catalogs.laws\n"
        "]\n"
        f"end {suite}.Registry\n",
    )
    write_text(
        sd / "Registry" / "CoreFramework.lean",
        f"import {suite}.Core.LawEntry\n"
        f"namespace {suite}.Registry.CoreFramework\n"
        f"open {suite}.Core.LawEntry\n"
        "def laws : List LawEntry := [\n"
        f'  LawEntry.mk "{suite}.Src.DemoCore.Alpha.alpha_facade_nonneg" "core" "src/Demo.Core/alpha.rs" "L1-L1" "nonneg"\n'
        "]\n"
        f"end {suite}.Registry.CoreFramework\n",
    )
    write_text(
        sd / "Registry" / "Catalogs.lean",
        f"import {suite}.Core.LawEntry\n"
        f"namespace {suite}.Registry.Catalogs\n"
        f"open {suite}.Core.LawEntry\n"
        "def laws : List LawEntry := [\n"
        f'  LawEntry.mk "{suite}.Catalogs.CodebaseCatalog.catalog_nonempty" "catalogs" "formal/{suite}/Catalogs/CodebaseCatalog.lean" "L1-L1" "cat"\n'
        "]\n"
        f"end {suite}.Registry.Catalogs\n",
    )

    # Manifests
    write_text(
        formal / "codebase_manifest.json",
        json.dumps(
            {
                "units": [
                    {
                        "path": "src/Demo.Core",
                        "domain": "coreFramework",
                        "fileCount": 1,
                        "primaryLaw": f"{suite}.Src.DemoCore.Alpha.alpha_facade_nonneg",
                    }
                ]
            }
        ),
    )
    write_text(formal / "shader_manifest.json", json.dumps({"shaders": []}))
    write_text(formal / "text_stack_manifest.json", json.dumps({"units": []}))
    write_text(formal / "proof_attestations.json", json.dumps({"attestations": []}))
    write_text(
        formal / "contracts.json",
        json.dumps(
            {
                "contracts": [
                    {
                        "id": "src.demo_core.alpha_nonneg",
                        "file": "src/Demo.Core/alpha.rs",
                        "law": f"{suite}.Src.DemoCore.Alpha.alpha_facade_nonneg",
                    }
                ]
            }
        ),
    )
    write_text(
        formal / "build" / "laws-manifest.json",
        json.dumps(
            {
                "laws": [
                    {
                        "theorem": f"{suite}.Src.DemoCore.Alpha.alpha_facade_nonneg",
                        "leanModule": f"{suite}.Src.DemoCore.Alpha",
                        "leanFile": f"formal/{suite}/Src/DemoCore/Alpha.lean",
                        "sourceFile": "src/Demo.Core/alpha.rs",
                    },
                    {
                        "theorem": f"{suite}.Catalogs.CodebaseCatalog.catalog_nonempty",
                        "leanModule": f"{suite}.Catalogs.CodebaseCatalog",
                        "leanFile": f"formal/{suite}/Catalogs/CodebaseCatalog.lean",
                        "sourceFile": f"formal/{suite}/Catalogs/CodebaseCatalog.lean",
                    },
                ]
            }
        ),
    )


class TestNamingAndOrganizationGate(unittest.TestCase):
    def test_01_valid_fixture_passes_cleanly(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            res = gate.audit_naming_and_organization(root)
            self.assertEqual(res["errors"], [])

    def test_02_rejects_phase_and_p9files_filenames(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            bad = root / "formal" / "DemoLean" / "Src" / "DemoCore" / "RootP9Files.lean"
            write_text(
                bad,
                "namespace DemoLean.Src.DemoCore.RootP9Files\n"
                "theorem ok_law : 1 = 1 := rfl\n"
                "end DemoLean.Src.DemoCore.RootP9Files\n",
            )
            res = gate.audit_naming_and_organization(root)
            self.assertTrue(any("P<N>" in e for e in res["errors"]), res["errors"])

    def test_03_rejects_deep_and_fixes_and_wave_filenames(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            for name in ("KernelDeep.lean", "Wave2Fixes.lean", "Phase18Summary.lean"):
                write_text(
                    root / "formal" / "DemoLean" / "Src" / "DemoCore" / name,
                    f"namespace DemoLean.Src.DemoCore.{name[:-5]}\n"
                    "theorem ok_law : 1 = 1 := rfl\n"
                    f"end DemoLean.Src.DemoCore.{name[:-5]}\n",
                )
            res = gate.audit_naming_and_organization(root)
            joined = "\n".join(res["errors"])
            self.assertIn("Deep", joined)
            self.assertIn("Wave", joined)
            self.assertIn("Phase", joined)

    def test_04_rejects_unpadded_and_lone_and_gapped_shards(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            for name in ("BetaPart1.lean", "GammaPart01.lean", "DeltaPart01.lean", "DeltaPart03.lean"):
                write_text(
                    root / "formal" / "DemoLean" / "Src" / "DemoCore" / name,
                    f"namespace DemoLean.Src.DemoCore.{name[:-5]}\n"
                    "theorem ok_law : 1 = 1 := rfl\n"
                    f"end DemoLean.Src.DemoCore.{name[:-5]}\n",
                )
            res = gate.audit_naming_and_organization(root)
            joined = "\n".join(res["errors"])
            self.assertIn("unpadded", joined)
            self.assertIn("Lone shard", joined)
            self.assertIn("Non-contiguous", joined)

    def test_05_rejects_stray_root_catalog_and_unaligned_unit_dir(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            # Stray root file
            write_text(
                root / "formal" / "DemoLean" / "CodebaseCatalog.lean",
                "namespace DemoLean.CodebaseCatalog\ntheorem x : 1 = 1 := rfl\nend DemoLean.CodebaseCatalog\n",
            )
            # Wrong unit dir spelling (`Src/Demo/Core` instead of `Src/DemoCore`)
            wrong = root / "formal" / "DemoLean" / "Src" / "Demo" / "Core" / "Wrong.lean"
            write_text(
                wrong,
                "namespace DemoLean.Src.Demo.Core.Wrong\n"
                "theorem wrong_dir_law : 1 = 1 := rfl\n"
                "end DemoLean.Src.Demo.Core.Wrong\n",
            )
            lm_path = root / "formal" / "build" / "laws-manifest.json"
            lm = json.loads(lm_path.read_text(encoding="utf-8"))
            lm["laws"].append(
                {
                    "theorem": "DemoLean.Src.Demo.Core.Wrong.wrong_dir_law",
                    "leanModule": "DemoLean.Src.Demo.Core.Wrong",
                    "leanFile": "formal/DemoLean/Src/Demo/Core/Wrong.lean",
                    "sourceFile": "src/Demo.Core/alpha.rs",
                }
            )
            lm_path.write_text(json.dumps(lm), encoding="utf-8")
            res = gate.audit_naming_and_organization(root)
            joined = "\n".join(res["errors"])
            self.assertIn("Stray root Lean file", joined)
            self.assertIn("must live under formal/DemoLean/Src/DemoCore/", joined)

    def test_06_rejects_mismatched_and_multi_namespaces(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            alpha = root / "formal" / "DemoLean" / "Src" / "DemoCore" / "Alpha.lean"
            write_text(
                alpha,
                "namespace DemoLean.Legacy\n"
                "theorem alpha_facade_nonneg (n : Nat) : 0 ≤ n := Nat.zero_le n\n"
                "end DemoLean.Legacy\n",
            )
            res = gate.audit_naming_and_organization(root)
            self.assertTrue(any("[namespace]" in e for e in res["errors"]), res["errors"])

    def test_07_rejects_camel_case_phase_and_hex6_theorem_names(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            alpha = root / "formal" / "DemoLean" / "Src" / "DemoCore" / "Alpha.lean"
            write_text(
                alpha,
                "namespace DemoLean.Src.DemoCore.Alpha\n"
                "theorem alpha_facade_nonneg (n : Nat) : 0 ≤ n := Nat.zero_le n\n"
                "theorem badCamelTheorem : 1 = 1 := rfl\n"
                "theorem bad_p14_tag : 1 = 1 := rfl\n"
                "theorem bad_trunc_63ae51_name : 1 = 1 := rfl\n"
                "end DemoLean.Src.DemoCore.Alpha\n",
            )
            res = gate.audit_naming_and_organization(root)
            joined = "\n".join(res["errors"])
            self.assertIn("badCamelTheorem", joined)
            self.assertIn("bad_p14_tag", joined)
            self.assertIn("63ae51", joined)
            # English word `facade` must NOT be flagged
            self.assertNotIn("facade", joined)

    def test_08_rejects_phase_and_hash_contract_ids(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            cp = root / "formal" / "contracts.json"
            cp.write_text(
                json.dumps(
                    {
                        "contracts": [
                            {
                                "id": "p9-src_demo_core-a1b2c3",
                                "file": "src/Demo.Core/alpha.rs",
                                "law_ref": "DemoLean.Src.DemoCore.Alpha.alpha_facade_nonneg",
                            },
                            {
                                "id": "phase4.demo_core",
                                "file": "src/Demo.Core/alpha.rs",
                                "law_ref": "DemoLean.Src.DemoCore.Alpha.alpha_facade_nonneg",
                            },
                        ]
                    }
                ),
                encoding="utf-8",
            )
            res = gate.audit_naming_and_organization(root)
            joined = "\n".join(res["errors"])
            self.assertIn("p9-src_demo_core-a1b2c3", joined)
            self.assertIn("phase4.demo_core", joined)

    def test_09_rejects_wrong_registry_domain_and_orphaned_file(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            # Orphaned file not imported by Src/DemoCore.lean
            write_text(
                root / "formal" / "DemoLean" / "Src" / "DemoCore" / "Orphan.lean",
                "namespace DemoLean.Src.DemoCore.Orphan\ntheorem orphan_law : 1 = 1 := rfl\nend DemoLean.Src.DemoCore.Orphan\n",
            )
            # Wrong registry domain filename
            write_text(
                root / "formal" / "DemoLean" / "Registry" / "RandomBucket.lean",
                "import DemoLean.Core.LawEntry\n"
                "namespace DemoLean.Registry.RandomBucket\n"
                "open DemoLean.Core.LawEntry\n"
                "def laws : List LawEntry := []\n"
                "end DemoLean.Registry.RandomBucket\n",
            )
            res = gate.audit_naming_and_organization(root)
            joined = "\n".join(res["errors"])
            self.assertIn("[orphan]", joined)
            self.assertIn("RandomBucket", joined)

    def test_10_rejects_bad_tool_name_and_non_barrel_root_import(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            write_text(root / "formal" / "tools" / "BadToolName.py", "#!/usr/bin/env python3\n")
            write_text(
                root / "formal" / "DemoLean.lean",
                "import DemoLean.Core\nimport DemoLean.Catalogs\nimport DemoLean.Src\n"
                "import DemoLean.Src.DemoCore.Alpha\nimport DemoLean.Registry\n",
            )
            res = gate.audit_naming_and_organization(root)
            joined = "\n".join(res["errors"])
            self.assertIn("BadToolName.py", joined)
            self.assertIn("top-level category barrels", joined)

    def test_11_requires_laws_manifest_and_checks_manifest_refs(self) -> None:
        with tempfile.TemporaryDirectory() as td:
            root = pathlib.Path(td)
            build_valid_fixture(root)
            (root / "formal" / "build" / "laws-manifest.json").unlink()
            res = gate.audit_naming_and_organization(root, require_laws_manifest=True)
            self.assertTrue(any("Missing audited" in e for e in res["errors"]), res["errors"])

            # Legacy law reference inside codebase_manifest.json
            cm_path = root / "formal" / "codebase_manifest.json"
            cm = json.loads(cm_path.read_text(encoding="utf-8"))
            cm["units"][0]["primaryLaw"] = "DemoLean.Src.DemoCore.RootP9Files.badCamel"
            cm_path.write_text(json.dumps(cm), encoding="utf-8")
            res2 = gate.audit_naming_and_organization(root)
            joined = "\n".join(res2["errors"])
            self.assertIn("P<N>", joined)
            self.assertIn("snake_case", joined)


if __name__ == "__main__":
    unittest.main()
