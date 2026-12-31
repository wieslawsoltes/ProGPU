"""Unit tests for eng/progpu-verify-mt-invariants.py."""

import importlib.util
import shutil
import tempfile
import unittest
from pathlib import Path

REPO_ROOT = Path(__file__).resolve().parent.parent.parent
SCRIPT_PATH = REPO_ROOT / "eng/progpu-verify-mt-invariants.py"

SPEC = importlib.util.spec_from_file_location("progpu_verify_mt_invariants", SCRIPT_PATH)
assert SPEC is not None and SPEC.loader is not None
MT_GATE = importlib.util.module_from_spec(SPEC)
SPEC.loader.exec_module(MT_GATE)

FIXTURE_FILES = (
    "src/ProGPU.Native/src/Backend/progpu_native_pipeline_cache.hpp",
    "src/ProGPU.Native/tests/progpu_native_browser_pipeline_store_tests.cpp",
    "src/ProGPU.Native/CMakeLists.txt",
    "docs/native/pipelines.md",
)


def _copy_fixture(tmp: Path) -> Path:
    for rel in FIXTURE_FILES:
        dst = tmp / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(REPO_ROOT / rel, dst)
    return tmp


class ProGpuMtInvariantsTests(unittest.TestCase):
    def test_live_repository_passes(self):
        self.assertEqual(MT_GATE.run_checks(REPO_ROOT), [])

    def test_catches_removal_of_thread_local_store(self):
        with tempfile.TemporaryDirectory() as d:
            root = _copy_fixture(Path(d))
            hdr = root / "src/ProGPU.Native/src/Backend/progpu_native_pipeline_cache.hpp"
            hdr.write_text(
                hdr.read_text(encoding="utf-8").replace("thread_local", "static"),
                encoding="utf-8",
            )
            errors = MT_GATE.run_checks(root)
            self.assertTrue(any("thread_local" in e for e in errors), errors)

    def test_catches_missing_ctest_registration(self):
        with tempfile.TemporaryDirectory() as d:
            root = _copy_fixture(Path(d))
            cmake = root / "src/ProGPU.Native/CMakeLists.txt"
            cmake.write_text(
                cmake.read_text(encoding="utf-8").replace(
                    "add_test(NAME progpu_native_browser_pipeline_store_tests",
                    "# removed",
                ),
                encoding="utf-8",
            )
            errors = MT_GATE.run_checks(root)
            self.assertTrue(any("CTest" in e for e in errors), errors)

    def test_catches_outdated_pipelines_doc(self):
        with tempfile.TemporaryDirectory() as d:
            root = _copy_fixture(Path(d))
            doc = root / "docs/native/pipelines.md"
            doc.write_text(
                doc.read_text(encoding="utf-8").replace("progpu_native_browser_bridge_generation", "removed"),
                encoding="utf-8",
            )
            errors = MT_GATE.run_checks(root)
            self.assertTrue(any("progpu_native_browser_bridge_generation" in e for e in errors), errors)


if __name__ == "__main__":
    unittest.main()
