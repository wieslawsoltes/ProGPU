#!/usr/bin/env python3
"""Fast multithreading invariants and documentation gate for ProGPU native browser bridge.

    python3 eng/progpu-verify-mt-invariants.py [--root <repo>]

Guards against cross-thread / cross-generation handle corruption in `device_pipeline_store`
under `PROGPU_NATIVE_BROWSER` (where each Web Worker has its own JS WebGPU handle table and
`progpu_native_browser_bridge_reset()` invalidates prior generations), verifies CTest wiring
for `progpu_native_browser_pipeline_store_tests`, and ensures `docs/native/pipelines.md` stays
in sync.
"""

from __future__ import annotations

import argparse
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def _strip_cpp_comments(code: str) -> str:
    code = re.sub(r"/\*.*?\*/", "", code, flags=re.S)
    code = re.sub(r"//[^\n]*", "", code)
    return code


def run_checks(root: Path) -> list[str]:
    errors: list[str] = []

    hdr_rel = "src/ProGPU.Native/src/Backend/progpu_native_pipeline_cache.hpp"
    hdr_path = root / hdr_rel
    if not hdr_path.is_file():
        errors.append(f"[PROGPU-MT] missing {hdr_rel}")
    else:
        code = _strip_cpp_comments(hdr_path.read_text(encoding="utf-8"))
        if not re.search(r"#\s*(?:ifdef\s+PROGPU_NATIVE_BROWSER_BRIDGE|if\s+defined\s*\(\s*PROGPU_NATIVE_BROWSER_BRIDGE\s*\))", code):
            errors.append(f"[PROGPU-MT] {hdr_rel} must guard browser device_pipeline_store with PROGPU_NATIVE_BROWSER_BRIDGE")
        if "thread_local" not in code:
            errors.append(f"[PROGPU-MT] {hdr_rel} must isolate browser device_pipeline_store with thread_local storage")
        if "progpu_native_browser_bridge_generation()" not in code:
            errors.append(f"[PROGPU-MT] {hdr_rel} must key and guard browser device_pipeline_store by progpu_native_browser_bridge_generation()")
        if "bridge_generation_ != progpu_native_browser_bridge_generation()" not in code:
            errors.append(f"[PROGPU-MT] {hdr_rel} must guard ~device_pipeline_store() against superseded bridge_generation_")

    test_rel = "src/ProGPU.Native/tests/progpu_native_browser_pipeline_store_tests.cpp"
    if not (root / test_rel).is_file():
        errors.append(f"[PROGPU-MT] missing {test_rel}")

    cmake_rel = "src/ProGPU.Native/CMakeLists.txt"
    cmake_path = root / cmake_rel
    if not cmake_path.is_file():
        errors.append(f"[PROGPU-MT] missing {cmake_rel}")
    else:
        cmake = cmake_path.read_text(encoding="utf-8")
        if "add_executable(progpu_native_browser_pipeline_store_tests" not in cmake:
            errors.append(f"[PROGPU-MT] {cmake_rel} must build progpu_native_browser_pipeline_store_tests")
        if "add_test(NAME progpu_native_browser_pipeline_store_tests" not in cmake:
            errors.append(f"[PROGPU-MT] {cmake_rel} must register progpu_native_browser_pipeline_store_tests with CTest")

    doc_rel = "docs/native/pipelines.md"
    doc_path = root / doc_rel
    if not doc_path.is_file():
        errors.append(f"[PROGPU-MT] missing {doc_rel}")
    else:
        doc = doc_path.read_text(encoding="utf-8")
        for token in (
            "PROGPU_NATIVE_BROWSER_BRIDGE",
            "thread_local",
            "progpu_native_browser_bridge_generation",
            "progpu_native_browser_pipeline_store_tests",
        ):
            if token not in doc:
                errors.append(f"[PROGPU-MT] {doc_rel} must document `{token}`")

    return errors


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Verify ProGPU browser multithreading invariants and docs.")
    parser.add_argument("--root", type=Path, default=ROOT)
    args = parser.parse_args(argv)
    errors = run_checks(args.root.resolve())
    if errors:
        for err in errors:
            print(f"::error::{err}", file=sys.stderr)
        print(f"[progpu-mt-gate] FAILED ({len(errors)} violation(s))", file=sys.stderr)
        return 1
    print("[progpu-mt-gate] OK: browser device_pipeline_store MT invariants, CTest wiring, and docs verified.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
