#!/usr/bin/env python3
"""ProGPU-Lean Source-Contract Drift Checker (Rust + WGSL + C++ + C#).

Parses production Rust, WGSL, C++, and C# files in ProGPU to ensure that every GPU
struct size, alignment constant, shader filter coefficient, and engine sentinel
matches the Lean 4 specifications in `formal/ProGpuLean`.
Strips comments from code files before matching so comment-anchored contracts
can never silently pass without matching live executable/declarative code.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

C_STYLE_EXTS = {
    ".rs", ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp", ".hh", ".hxx",
    ".cs", ".wgsl", ".glsl", ".hlsl", ".metal", ".js", ".mjs", ".cjs", ".ts", ".tsx",
}


def strip_c_style_comments(src: str) -> str:
    """Replace // and /* ... */ comments with spaces (preserving newlines and string literals)."""
    out: list[str] = []
    i = 0
    n = len(src)
    in_str: str | None = None
    while i < n:
        ch = src[i]
        if in_str is not None:
            out.append(ch)
            if ch == "\\" and i + 1 < n:
                out.append(src[i + 1])
                i += 2
                continue
            if ch == in_str:
                in_str = None
            i += 1
            continue
        if ch == '"':
            in_str = '"'
            out.append(ch)
            i += 1
            continue
        if ch == "/" and i + 1 < n and src[i + 1] == "/":
            while i < n and src[i] != "\n":
                out.append(" ")
                i += 1
            continue
        if ch == "/" and i + 1 < n and src[i + 1] == "*":
            out.append("  ")
            i += 2
            while i < n:
                if src[i] == "*" and i + 1 < n and src[i + 1] == "/":
                    out.append("  ")
                    i += 2
                    break
                out.append("\n" if src[i] == "\n" else " ")
                i += 1
            continue
        out.append(ch)
        i += 1
    return "".join(out)


def main() -> int:
    formal_dir = Path(__file__).resolve().parent.parent
    repo_root = formal_dir.parent
    contracts_path = formal_dir / "contracts.json"
    laws_path = formal_dir / "build" / "laws-manifest.json"
    if not laws_path.is_file():
        laws_path = formal_dir / "laws-manifest.json"
    data = json.loads(contracts_path.read_text(encoding="utf-8"))
    laws_data = json.loads(laws_path.read_text(encoding="utf-8"))
    audited_laws = {l["theorem"] for l in laws_data.get("laws", []) if l.get("theorem")}

    failures: list[str] = []
    checked = 0
    seen_ids: set[str] = set()
    file_cache: dict[str, tuple[str, str, bool]] = {}

    def _is_comment_pattern(pat: str) -> bool:
        s = pat.lstrip()
        if s.startswith("^"):
            s = s[1:].lstrip()
        if s.startswith(r"\s*"):
            s = s[3:].lstrip()
        return s.startswith(("//", r"\/\/", "/*", r"\/\*", "* ", r"\*\ ", "*\t", r"\*\t"))

    for item in data["contracts"]:
        cid = item["id"]
        if cid in seen_ids:
            failures.append(f"[{cid}] Duplicate contract id in formal/contracts.json")
        seen_ids.add(cid)
        rel_file = item["file"]
        law = (item.get("law") or "").strip()
        if not law:
            failures.append(f"[{cid}] Missing required 'law' link to an audited Lean theorem in {rel_file}")
        elif law not in audited_laws:
            failures.append(f"[{cid}] Dangling 'law' reference not in laws-manifest.json: {law}")
        cached = file_cache.get(rel_file)
        if cached is None:
            src_path = repo_root / rel_file
            if not src_path.is_file():
                failures.append(f"[{cid}] Missing source file: {rel_file}")
                continue
            raw_text = src_path.read_text(encoding="utf-8", errors="ignore")
            if src_path.suffix.lower() in C_STYLE_EXTS:
                code_text = strip_c_style_comments(raw_text)
                has_code = bool(code_text.strip())
            else:
                code_text = raw_text
                has_code = True
            cached = (raw_text, code_text, has_code)
            file_cache[rel_file] = cached
        raw_text, code_text, has_code = cached
        pattern = item["pattern"]
        if _is_comment_pattern(pattern) and has_code:
            failures.append(
                f"[{cid}] Comment-anchored contract forbidden in code file {rel_file}: {pattern!r}"
            )
        flags = re.MULTILINE | (re.DOTALL if item.get("dotall") else 0)
        # Match against comment-stripped code for any code file containing real code!
        search_target = code_text if has_code else raw_text
        m = re.search(pattern, search_target, flags)
        checked += 1
        if not m:
            if has_code and re.search(pattern, raw_text, flags):
                failures.append(
                    f"[{cid}] Comment-only match forbidden in code file {rel_file}: {pattern!r}"
                )
            else:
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

    print(f"[progpu-contracts] PASS: {checked}/{checked} source contracts match ProGpuLean specifications.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
