#!/usr/bin/env python3
"""ProGPU-Lean Source-Contract Drift Checker (Rust + WGSL + C++ + C#).

Parses production Rust, WGSL, C++, and C# files in ProGPU to ensure that every GPU
struct size, alignment constant, shader filter coefficient, and engine sentinel
matches the Lean 4 specifications in `formal/ProGpuLean`.
Strips comments (all C-style code files) AND `#[cfg(test)] mod` blocks (Rust files
containing non-test production code) before matching so comment-only or test-only
contracts can never silently pass.
"""

from __future__ import annotations

import json
import re
import sys
from pathlib import Path

C_STYLE_EXTS = {
    ".rs", ".c", ".h", ".cc", ".cpp", ".cxx", ".hpp", ".hh", ".hxx",
    ".cs", ".wgsl", ".glsl", ".hlsl", ".metal", ".js", ".mjs", ".cjs",
    ".ts", ".tsx", ".java", ".swift", ".dart", ".go", ".zig",
}

CFG_TEST_MOD_RE = re.compile(r"#\s*\[\s*cfg\s*\(\s*test\s*\)\s*\]\s*(?:pub\s+)?mod\s+[A-Za-z_][A-Za-z0-9_]*\s*\{")


def strip_c_style_comments(src: str) -> str:
    """Replace // and /* ... */ comments with spaces (preserving newlines, string literals, and Rust raw strings)."""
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
        # Rust raw string literal: r"...", r#"..."#, br#"..."#
        if (ch == "r" or (ch == "b" and i + 1 < n and src[i + 1] == "r")) and (
            i == 0 or not (src[i - 1].isalnum() or src[i - 1] == "_")
        ):
            j = i + (2 if ch == "b" else 1)
            hashes = 0
            while j < n and src[j] == "#":
                hashes += 1
                j += 1
            if j < n and src[j] == '"':
                out.append(src[i:j + 1])
                i = j + 1
                end_seq = '"' + ("#" * hashes)
                end_idx = src.find(end_seq, i)
                if end_idx == -1:
                    out.append(src[i:])
                    i = n
                else:
                    out.append(src[i:end_idx + len(end_seq)])
                    i = end_idx + len(end_seq)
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


def strip_rust_cfg_test_blocks(code_without_comments: str) -> str:
    """Replace inline `#[cfg(test)] mod <name> { ... }` blocks with spaces (preserving newlines)."""
    out = list(code_without_comments)
    n = len(out)
    pos = 0
    while True:
        m = CFG_TEST_MOD_RE.search(code_without_comments, pos)
        if not m:
            break
        start = m.start()
        brace_idx = m.end() - 1
        depth = 0
        i = brace_idx
        in_str = False
        while i < n:
            ch = code_without_comments[i]
            if in_str:
                if ch == "\\" and i + 1 < n:
                    i += 2
                    continue
                if ch == '"':
                    in_str = False
                i += 1
                continue
            if ch == '"':
                in_str = True
            elif ch == "{":
                depth += 1
            elif ch == "}":
                depth -= 1
                if depth == 0:
                    i += 1
                    break
            i += 1
        for k in range(start, i):
            if out[k] != "\n":
                out[k] = " "
        pos = i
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
    file_cache: dict[str, tuple[str, str, str, bool, bool]] = {}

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
            ext = src_path.suffix.lower()
            if ext in C_STYLE_EXTS:
                code_text = strip_c_style_comments(raw_text)
                has_code = bool(code_text.strip())
                if ext == ".rs" and has_code:
                    prod_text = strip_rust_cfg_test_blocks(code_text)
                    has_prod_code = bool(prod_text.strip())
                else:
                    prod_text = code_text
                    has_prod_code = has_code
            else:
                code_text = raw_text
                prod_text = raw_text
                has_code = True
                has_prod_code = True
            cached = (raw_text, code_text, prod_text, has_code, has_prod_code)
            file_cache[rel_file] = cached
        raw_text, code_text, prod_text, has_code, has_prod_code = cached
        pattern = item["pattern"]
        if _is_comment_pattern(pattern) and has_code:
            failures.append(
                f"[{cid}] Comment-anchored contract forbidden in code file {rel_file}: {pattern!r}"
            )
        flags = re.MULTILINE | (re.DOTALL if item.get("dotall") else 0)
        # Match against comment-stripped non-test production code whenever production code exists.
        search_target = prod_text if has_prod_code else (code_text if has_code else raw_text)
        m = re.search(pattern, search_target, flags)
        checked += 1
        if not m:
            if has_prod_code and re.search(pattern, code_text, flags):
                failures.append(
                    f"[{cid}] Test-block-only match (#[cfg(test)] mod) forbidden in {rel_file}: {pattern!r}"
                )
            elif has_code and re.search(pattern, raw_text, flags):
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
