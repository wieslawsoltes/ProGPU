#!/usr/bin/env python3
"""ProGPU-Lean Source-Contract Drift Checker (Rust + WGSL + C++).

Parses production Rust, WGSL, and C++ files in ProGPU to ensure that every GPU
struct size, alignment constant, shader filter coefficient, and engine sentinel
matches the Lean 4 specifications in `formal/ProGpuLean`.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path


def main() -> int:
    formal_dir = Path(__file__).resolve().parent.parent
    repo_root = formal_dir.parent
    contracts_path = formal_dir / "contracts.json"
    laws_path = formal_dir / "laws-manifest.json"
    data = json.loads(contracts_path.read_text(encoding="utf-8"))
    laws_data = json.loads(laws_path.read_text(encoding="utf-8"))
    audited_laws = {l["theorem"] for l in laws_data.get("laws", []) if l.get("theorem")}

    failures: list[str] = []
    checked = 0
    file_cache: dict[str, str] = {}

    def _is_comment_pattern(pat: str) -> bool:
        s = pat.lstrip()
        if s.startswith("^"):
            s = s[1:].lstrip()
        if s.startswith(r"\s*"):
            s = s[3:].lstrip()
        return s.startswith(("//", r"\/\/", "/*", r"\/\*", "* ", r"\*\ ", "*\t", r"\*\t"))

    def _has_non_comment_code(src: str) -> bool:
        for ln in src.splitlines():
            t = ln.strip()
            if not t or t.startswith(("//", "/*", "*/", "#!")) or t == "*" or t.startswith(("* ", "*\t")):
                continue
            return True
        return False

    for item in data["contracts"]:
        cid = item["id"]
        rel_file = item["file"]
        law = (item.get("law") or "").strip()
        if not law:
            failures.append(f"[{cid}] Missing required 'law' link to an audited Lean theorem in {rel_file}")
        elif law not in audited_laws:
            failures.append(f"[{cid}] Dangling 'law' reference not in laws-manifest.json: {law}")
        text = file_cache.get(rel_file)
        if text is None:
            src_path = repo_root / rel_file
            if not src_path.is_file():
                failures.append(f"[{cid}] Missing source file: {rel_file}")
                continue
            text = src_path.read_text(encoding="utf-8", errors="ignore")
            file_cache[rel_file] = text
        pattern = item["pattern"]
        if _is_comment_pattern(pattern) and _has_non_comment_code(text):
            failures.append(
                f"[{cid}] Comment-anchored contract forbidden in code file {rel_file}: {pattern!r}"
            )
        flags = re.MULTILINE | (re.DOTALL if item.get("dotall") else 0)
        m = re.search(pattern, text, flags)
        checked += 1
        if not m:
            failures.append(f"[{cid}] Drift detected in {rel_file}: pattern not matched: {pattern}")
            continue
        if "expected" in item:
            actual = m.group(1).strip()
            expected = str(item["expected"]).strip()
            if actual != expected:
                failures.append(
                    f"[{cid}] Value drift in {rel_file}: expected {expected!r}, found {actual!r}"
                )

    if failures:
        print(f"[progpu-contracts] FAILED ({len(failures)} drift error(s) out of {checked} checks):", file=sys.stderr)
        for err in failures:
            print(f"  - {err}", file=sys.stderr)
        return 1

    print(f"[progpu-contracts] PASS: {checked}/{checked} Rust/WGSL contracts match ProGpuLean specifications.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
