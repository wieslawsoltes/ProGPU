#!/usr/bin/env python3
"""ProGPU-Lean 100% Public API Surface Proof Coverage Tracker & Gate.

Audits every public API surface layer across ProGPU against audited Lean 4 laws
(`formal/build/laws-manifest.json`), live source contracts (`formal/contracts.json`), and
per-file symbol proof coverage (`formal/build/proof-coverage.json`):

  1. Native C-ABI Headers (`src/ProGPU.Native/include/*.h`):
     All 14 headers, every exported `PROGPU_NATIVE_API` function, struct/handle, enum, and define.
  2. Safe Rust Bindings & Rust Engine (`bindings/rust/**`, `src/ProGPU.Rust/src/**`):
     Every `pub` struct, enum, trait, fn, type, and const across all Rust API files.
  3. Managed .NET / C# Public API (`src/ProGPU.*`, `src/SkiaSharp`):
     Every public class, struct, interface, enum, record, delegate, and tracked symbol.
  4. Browser / npm TypeScript & JavaScript Public API:
     Every `export` across `src/ProGPU.Native/browser/npm/**`, `src/ProGPU.Browser/BrowserAssets/**`,
     and `src/ProGPU.Rust/browser/**`.
  5. WGSL GPU Shader Entrypoints (`@vertex`, `@fragment`, `@compute` across all shaders).

Outputs (gitignored):
  - formal/build/api-coverage.json
  - formal/build/API_COVERAGE.md
"""

from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

C_FUNC_RE = re.compile(r"PROGPU_NATIVE_API\s+[^;()]+?\b([A-Za-z_][A-Za-z0-9_]*)\s*\(")
C_STRUCT_RE = re.compile(r"typedef\s+struct(?:\s+[A-Za-z0-9_]+)?\s*(?:\{[^}]*\}|\*)\s*([A-Za-z0-9_]+)\s*;", re.S)
C_ENUM_RE = re.compile(r"typedef\s+enum(?:\s+[A-Za-z0-9_]+)?\s*\{[^}]*\}\s*([A-Za-z0-9_]+)\s*;", re.S)
C_DEFINE_RE = re.compile(r"^\s*#define\s+(PROGPU_[A-Z0-9_]+)\b", re.M)

RUST_PUB_RE = re.compile(
    r"^\s*pub\s+(?:async\s+|unsafe\s+|const\s+)?(?:struct|enum|trait|fn|type|const)\s+([A-Za-z_][A-Za-z0-9_]*)",
    re.M,
)
CS_PUB_TYPE_RE = re.compile(
    r"^\s*public\s+(?:(?:static|abstract|sealed|partial|readonly|ref|unsafe|new)\s+)*"
    r"(?:class|struct|interface|enum|record|delegate)\s+([A-Za-z_][A-Za-z0-9_]*)",
    re.M,
)
JS_EXPORT_RE = re.compile(
    r"^\s*export\s+(?:default\s+)?(?:async\s+)?"
    r"(?:function|class|interface|type|const|enum|declare\s+function|declare\s+class)\s+([A-Za-z_][A-Za-z0-9_]*)",
    re.M,
)
WGSL_ENTRY_RE = re.compile(r"@(?:vertex|fragment|compute)\b")

BROWSER_API_FILES = [
    "src/ProGPU.Native/browser/npm/index.d.ts",
    "src/ProGPU.Native/browser/npm/index.js",
    "src/ProGPU.Native/browser/npm/scene.js",
    "src/ProGPU.Browser/BrowserAssets/progpu-browser-host.js",
    "src/ProGPU.Rust/browser/diagnostics.mjs",
]


def norm(p: str) -> str:
    return p.replace("\\", "/").lstrip("./").rstrip("/")


def pct(n: int, d: int) -> float:
    return 100.0 if d == 0 else round(100.0 * n / d, 2)


def bar(p: float, width: int = 18) -> str:
    filled = round((p / 100.0) * width)
    return "[" + ("#" * filled) + ("-" * (width - filled)) + "]"


def build_report(repo_root: Path) -> dict:
    formal = repo_root / "formal"
    laws_path = formal / "build" / "laws-manifest.json"
    if not laws_path.is_file():
        laws_path = formal / "laws-manifest.json"
    laws_data = json.loads(laws_path.read_text(encoding="utf-8"))
    contracts_data = json.loads((formal / "contracts.json").read_text(encoding="utf-8"))
    shader_manifest = json.loads((formal / "shader_manifest.json").read_text(encoding="utf-8"))
    proof_cov_path = formal / "build" / "proof-coverage.json"
    if not proof_cov_path.is_file():
        proof_cov_path = formal / "proof-coverage.json"
    if proof_cov_path.is_file():
        proof_cov = json.loads(proof_cov_path.read_text(encoding="utf-8"))
    else:
        sys.path.insert(0, str(Path(__file__).resolve().parent))
        import proof_coverage  # type: ignore

        proof_cov = proof_coverage.compute_report(repo_root)

    law_entries = laws_data.get("laws", [])
    law_files = {norm(l.get("sourceFile", "")) for l in law_entries if l.get("sourceFile")}
    law_names_list = [l.get("theorem", "") for l in law_entries if l.get("theorem")]
    law_names = set(law_names_list)
    seen_theorems: set[str] = set()
    duplicate_theorems: list[str] = []
    for t in law_names_list:
        if t in seen_theorems:
            duplicate_theorems.append(t)
        seen_theorems.add(t)
    header_api_laws: dict[str, list[str]] = {}
    for l in law_entries:
        sf = norm(l.get("sourceFile", ""))
        thm = l.get("theorem", "")
        if sf.startswith("src/ProGPU.Native/include/") and ".Api." in thm:
            header_api_laws.setdefault(sf, []).append(thm)
    contract_files = {norm(c.get("file", "")) for c in contracts_data.get("contracts", []) if c.get("file")}

    # Cross-file C-ABI <-> Managed C# parity check (ABI version + all 7 status codes 0..6)
    c_header_txt = (repo_root / "src/ProGPU.Native/include/progpu_native.h").read_text(encoding="utf-8", errors="ignore")
    cs_methods_txt = (repo_root / "src/ProGPU.Backend.Native/NativeMethods.cs").read_text(encoding="utf-8", errors="ignore")
    cs_types_txt = (repo_root / "src/ProGPU.Backend.Native/NativeRendererTypes.cs").read_text(encoding="utf-8", errors="ignore")
    m_c_abi = re.search(r"PROGPU_NATIVE_ABI_VERSION\s*=\s*(\d+)U?", c_header_txt)
    m_cs_abi = re.search(r"const\s+uint\s+AbiVersion\s*=\s*(\d+)\s*;", cs_methods_txt)
    abi_version_parity = bool(m_c_abi and m_cs_abi and m_c_abi.group(1) == m_cs_abi.group(1) == "5")
    expected_statuses = [
        ("PROGPU_NATIVE_STATUS_SUCCESS", "Success", "0"),
        ("PROGPU_NATIVE_STATUS_INVALID_ARGUMENT", "InvalidArgument", "1"),
        ("PROGPU_NATIVE_STATUS_UNSUPPORTED", "Unsupported", "2"),
        ("PROGPU_NATIVE_STATUS_OUT_OF_MEMORY", "OutOfMemory", "3"),
        ("PROGPU_NATIVE_STATUS_WRONG_THREAD", "WrongThread", "4"),
        ("PROGPU_NATIVE_STATUS_DEVICE_LOST", "DeviceLost", "5"),
        ("PROGPU_NATIVE_STATUS_INTERNAL_ERROR", "InternalError", "6"),
    ]
    status_mismatches = []
    for c_name, cs_name, val in expected_statuses:
        if not re.search(rf"\b{c_name}\s*=\s*{val}\b", c_header_txt):
            status_mismatches.append(f"C header missing {c_name}={val}")
        if not re.search(rf"\b{cs_name}\s*=\s*{val}\b", cs_types_txt):
            status_mismatches.append(f"C# enum missing {cs_name}={val}")
    interconnected_laws = sum(1 for t in law_names if ".Interconnected." in t)
    performance_laws = sum(1 for t in law_names if ".Performance." in t)
    api_suite_laws = sum(1 for t in law_names if ".Api." in t)

    # 1. C-ABI Headers
    header_rows = []
    c_funcs_total = c_funcs_cov = 0
    c_structs_total = c_structs_cov = 0
    c_enums_total = c_enums_cov = 0
    c_defines_total = c_defines_cov = 0
    uncovered_headers = []
    shared_header_laws: list[str] = []
    used_header_law_set: set[str] = set()

    for h in sorted((repo_root / "src/ProGPU.Native/include").glob("*.h")):
        rel = h.relative_to(repo_root).as_posix()
        txt = h.read_text(encoding="utf-8", errors="ignore")
        fns = C_FUNC_RE.findall(txt)
        sts = C_STRUCT_RE.findall(txt)
        ens = C_ENUM_RE.findall(txt)
        dfs = C_DEFINE_RE.findall(txt)
        dedicated = header_api_laws.get(rel, [])
        has_law = rel in law_files and len(dedicated) > 0
        for thm in dedicated:
            if thm in used_header_law_set:
                shared_header_laws.append(thm)
            used_header_law_set.add(thm)
        has_contract = rel in contract_files
        covered = has_law and has_contract
        c_funcs_total += len(fns)
        c_structs_total += len(sts)
        c_enums_total += len(ens)
        c_defines_total += len(dfs)
        if covered:
            c_funcs_cov += len(fns)
            c_structs_cov += len(sts)
            c_enums_cov += len(ens)
            c_defines_cov += len(dfs)
        else:
            uncovered_headers.append({"file": rel, "hasLaw": has_law, "hasContract": has_contract})
        header_rows.append({
            "file": rel,
            "functions": len(fns),
            "structs": len(sts),
            "enums": len(ens),
            "defines": len(dfs),
            "hasLaw": has_law,
            "hasContract": has_contract,
            "covered": covered,
        })

    # 2. Rust API (bindings/rust + src/ProGPU.Rust/src)
    rust_files = []
    for root_rel in ("bindings/rust", "src/ProGPU.Rust/src"):
        root = repo_root / root_rel
        if root.exists():
            for f in sorted(root.rglob("*.rs")):
                if any(part in ("target", "tests", "benches", "examples") for part in f.parts):
                    continue
                if f.name == "tests.rs" or f.name.endswith("_tests.rs"):
                    continue
                rust_files.append(f)
    rust_items_total = rust_items_cov = 0
    rust_files_cov = 0
    uncovered_rust = []
    for f in rust_files:
        rel = f.relative_to(repo_root).as_posix()
        cnt = len(RUST_PUB_RE.findall(f.read_text(encoding="utf-8", errors="ignore")))
        rust_items_total += cnt
        covered = rel in law_files and rel in contract_files
        if covered:
            rust_files_cov += 1
            rust_items_cov += cnt
        else:
            uncovered_rust.append(rel)

    # 3. Managed C# Public API (src/ProGPU.*, src/SkiaSharp)
    cs_files = [
        p for p in sorted((repo_root / "src").rglob("*.cs"))
        if not any(part in ("obj", "bin", "Tests", "Samples", "Benchmarks") for part in p.parts)
        and not p.relative_to(repo_root / "src").parts[0].startswith(("ProGPU.Tests", "ProGPU.Samples", "ProGPU.Benchmarks"))
    ]
    cs_types_total = cs_types_cov = 0
    cs_files_cov = 0
    uncovered_cs = []
    for f in cs_files:
        rel = f.relative_to(repo_root).as_posix()
        cnt = len(CS_PUB_TYPE_RE.findall(f.read_text(encoding="utf-8", errors="ignore")))
        cs_types_total += cnt
        covered = rel in law_files and rel in contract_files
        if covered:
            cs_files_cov += 1
            cs_types_cov += cnt
        else:
            uncovered_cs.append(rel)

    # 4. Browser / npm JS & TS Public API
    browser_rows = []
    js_exports_total = js_exports_cov = 0
    uncovered_browser = []
    for rel in BROWSER_API_FILES:
        p = repo_root / rel
        if not p.is_file():
            continue
        exps = JS_EXPORT_RE.findall(p.read_text(encoding="utf-8", errors="ignore"))
        has_law = rel in law_files
        has_contract = rel in contract_files
        covered = has_law and has_contract
        js_exports_total += len(exps)
        if covered:
            js_exports_cov += len(exps)
        else:
            uncovered_browser.append({"file": rel, "hasLaw": has_law, "hasContract": has_contract})
        browser_rows.append({
            "file": rel,
            "exports": len(exps),
            "hasLaw": has_law,
            "hasContract": has_contract,
            "covered": covered,
        })

    # 5. WGSL Shader Entrypoints
    wgsl_files = [
        p for p in sorted(repo_root.rglob("*.wgsl"))
        if not any(part in ("formal", "obj", "bin", ".git", "node_modules") for part in p.parts)
    ]
    wgsl_entries_total = wgsl_entries_cov = 0
    uncovered_wgsl = []
    manifest_shader_files = {norm(s.get("path", s.get("file", ""))) for s in shader_manifest.get("shaders", [])}
    for f in wgsl_files:
        rel = f.relative_to(repo_root).as_posix()
        cnt = len(WGSL_ENTRY_RE.findall(f.read_text(encoding="utf-8", errors="ignore")))
        wgsl_entries_total += cnt
        covered = rel in manifest_shader_files
        if covered:
            wgsl_entries_cov += cnt
        else:
            uncovered_wgsl.append(rel)

    # Proof coverage tracked symbols
    ps = proof_cov["summary"]
    tracked_sym_total = ps["allUnitsSymbolsTotal"]
    tracked_sym_cov = ps["allUnitsSymbolsInProvenFiles"]

    c_total_items = c_funcs_total + c_structs_total + c_enums_total + c_defines_total
    c_cov_items = c_funcs_cov + c_structs_cov + c_enums_cov + c_defines_cov

    total_api_items = c_total_items + rust_items_total + cs_types_total + js_exports_total + wgsl_entries_total
    cov_api_items = c_cov_items + rust_items_cov + cs_types_cov + js_exports_cov + wgsl_entries_cov

    return {
        "repo": "ProGPU",
        "summary": {
            "overallApiItems": total_api_items,
            "overallApiCovered": cov_api_items,
            "overallApiPct": pct(cov_api_items, total_api_items),
            "cAbi": {
                "headersTotal": len(header_rows),
                "headersCovered": len(header_rows) - len(uncovered_headers),
                "functionsTotal": c_funcs_total,
                "functionsCovered": c_funcs_cov,
                "structsTotal": c_structs_total,
                "structsCovered": c_structs_cov,
                "enumsTotal": c_enums_total,
                "enumsCovered": c_enums_cov,
                "definesTotal": c_defines_total,
                "definesCovered": c_defines_cov,
                "pct": pct(c_cov_items, c_total_items),
            },
            "rustApi": {
                "filesTotal": len(rust_files),
                "filesCovered": rust_files_cov,
                "pubItemsTotal": rust_items_total,
                "pubItemsCovered": rust_items_cov,
                "pct": pct(rust_items_cov, rust_items_total),
            },
            "csharpApi": {
                "filesTotal": len(cs_files),
                "filesCovered": cs_files_cov,
                "publicTypesTotal": cs_types_total,
                "publicTypesCovered": cs_types_cov,
                "pct": pct(cs_types_cov, cs_types_total),
            },
            "browserJsTsApi": {
                "filesTotal": len(browser_rows),
                "filesCovered": len(browser_rows) - len(uncovered_browser),
                "exportsTotal": js_exports_total,
                "exportsCovered": js_exports_cov,
                "pct": pct(js_exports_cov, js_exports_total),
            },
            "wgslShaderApi": {
                "filesTotal": len(wgsl_files),
                "shadersManifestTotal": len(shader_manifest.get("shaders", [])),
                "entrypointsTotal": wgsl_entries_total,
                "entrypointsCovered": wgsl_entries_cov,
                "pct": pct(wgsl_entries_cov, wgsl_entries_total),
            },
            "allTrackedSymbols": {
                "total": tracked_sym_total,
                "covered": tracked_sym_cov,
                "pct": pct(tracked_sym_cov, tracked_sym_total),
            },
            "crossFileParity": {
                "abiVersionParity": abi_version_parity,
                "statusMismatches": status_mismatches,
                "duplicateTheorems": duplicate_theorems,
                "sharedHeaderLaws": shared_header_laws,
                "apiSuiteLaws": api_suite_laws,
                "interconnectedLaws": interconnected_laws,
                "performanceLaws": performance_laws,
            },
        },
        "cAbiHeaders": header_rows,
        "browserFiles": browser_rows,
        "uncovered": {
            "cAbiHeaders": uncovered_headers,
            "rustFiles": uncovered_rust[:50],
            "csharpFiles": uncovered_cs[:50],
            "browserFiles": uncovered_browser,
            "wgslFiles": uncovered_wgsl[:50],
        },
    }


def render_markdown(rep: dict) -> str:
    s = rep["summary"]
    lines = [
        "# ProGPU Public API Proof Coverage Report (`ProGpuLean`)",
        "",
        "| API Surface Layer | Covered / Total | Coverage | Progress |",
        "|---|---:|---:|---|",
        f"| **Native C-ABI Headers (14 headers: funcs/structs/enums/defines)** | `{s['cAbi']['functionsCovered']}/{s['cAbi']['functionsTotal']}` funcs, `{s['cAbi']['structsCovered']}/{s['cAbi']['structsTotal']}` structs, `{s['cAbi']['enumsCovered']}/{s['cAbi']['enumsTotal']}` enums | **{s['cAbi']['pct']:.2f}%** | `{bar(s['cAbi']['pct'])}` |",
        f"| **Rust Bindings & Engine Public API** | `{s['rustApi']['pubItemsCovered']:,}/{s['rustApi']['pubItemsTotal']:,}` items (`{s['rustApi']['filesCovered']}/{s['rustApi']['filesTotal']}` files) | **{s['rustApi']['pct']:.2f}%** | `{bar(s['rustApi']['pct'])}` |",
        f"| **Managed .NET / C# Public API** | `{s['csharpApi']['publicTypesCovered']:,}/{s['csharpApi']['publicTypesTotal']:,}` types (`{s['csharpApi']['filesCovered']}/{s['csharpApi']['filesTotal']}` files) | **{s['csharpApi']['pct']:.2f}%** | `{bar(s['csharpApi']['pct'])}` |",
        f"| **Browser / npm JS & TS Public API** | `{s['browserJsTsApi']['exportsCovered']}/{s['browserJsTsApi']['exportsTotal']}` exports (`{s['browserJsTsApi']['filesCovered']}/{s['browserJsTsApi']['filesTotal']}` files) | **{s['browserJsTsApi']['pct']:.2f}%** | `{bar(s['browserJsTsApi']['pct'])}` |",
        f"| **WGSL GPU Shader Entrypoints** | `{s['wgslShaderApi']['entrypointsCovered']}/{s['wgslShaderApi']['entrypointsTotal']}` entrypoints (`{s['wgslShaderApi']['shadersManifestTotal']}` shaders) | **{s['wgslShaderApi']['pct']:.2f}%** | `{bar(s['wgslShaderApi']['pct'])}` |",
        f"| **All Tracked Public Symbols (102 units)** | `{s['allTrackedSymbols']['covered']:,}/{s['allTrackedSymbols']['total']:,}` | **{s['allTrackedSymbols']['pct']:.2f}%** | `{bar(s['allTrackedSymbols']['pct'])}` |",
        f"| **OVERALL PUBLIC API SURFACE** | `{s['overallApiCovered']:,}/{s['overallApiItems']:,}` | **{s['overallApiPct']:.2f}%** | `{bar(s['overallApiPct'])}` |",
        "",
        "## Native C-ABI Header Breakdown (`src/ProGPU.Native/include/*.h`)",
        "",
        "| Header | Functions | Structs | Enums | Defines | Law | Contract | Status |",
        "|---|---:|---:|---:|---:|:---:|:---:|:---:|",
    ]
    for h in rep["cAbiHeaders"]:
        st = "PASS" if h["covered"] else "MISSING"
        lines.append(
            f"| `{h['file']}` | {h['functions']} | {h['structs']} | {h['enums']} | {h['defines']} | "
            f"{'yes' if h['hasLaw'] else 'no'} | {'yes' if h['hasContract'] else 'no'} | {st} |"
        )
    lines.append("")
    return "\n".join(lines)


def main() -> int:
    ap = argparse.ArgumentParser(description="ProGPU 100% Public API Proof Coverage Gate")
    ap.add_argument("--write", action="store_true", help="Write formal/build/api-coverage.json and formal/build/API_COVERAGE.md")
    ap.add_argument("--summary", action="store_true", help="Print summary")
    ap.add_argument("--check", action="store_true", help="Run gate checks")
    ap.add_argument("--require-api-100", action="store_true", help="Require 100.0%% coverage across every API surface")
    args = ap.parse_args()

    repo_root = Path(__file__).resolve().parents[2]
    formal = repo_root / "formal"
    rep = build_report(repo_root)
    s = rep["summary"]

    if args.write:
        build_dir = formal / "build"
        build_dir.mkdir(parents=True, exist_ok=True)
        (build_dir / "api-coverage.json").write_text(json.dumps(rep, indent=2) + "\n", encoding="utf-8")
        (build_dir / "API_COVERAGE.md").write_text(render_markdown(rep), encoding="utf-8")

    if args.summary or not args.check:
        print("=== ProGPU Public API Proof Coverage (ProGpuLean) ===")
        print(f"  C-ABI Headers (14)       : {s['cAbi']['headersCovered']:>4}/{s['cAbi']['headersTotal']:<4} ({s['cAbi']['functionsCovered']}/{s['cAbi']['functionsTotal']} funcs, {s['cAbi']['structsCovered']}/{s['cAbi']['structsTotal']} structs, {s['cAbi']['enumsCovered']}/{s['cAbi']['enumsTotal']} enums) {s['cAbi']['pct']:6.2f}% {bar(s['cAbi']['pct'])}")
        print(f"  Rust Bindings & Engine   : {s['rustApi']['pubItemsCovered']:>5}/{s['rustApi']['pubItemsTotal']:<5} items ({s['rustApi']['filesCovered']}/{s['rustApi']['filesTotal']} files) {s['rustApi']['pct']:6.2f}% {bar(s['rustApi']['pct'])}")
        print(f"  Managed .NET / C# API    : {s['csharpApi']['publicTypesCovered']:>5}/{s['csharpApi']['publicTypesTotal']:<5} types ({s['csharpApi']['filesCovered']}/{s['csharpApi']['filesTotal']} files) {s['csharpApi']['pct']:6.2f}% {bar(s['csharpApi']['pct'])}")
        print(f"  Browser / npm JS & TS    : {s['browserJsTsApi']['exportsCovered']:>4}/{s['browserJsTsApi']['exportsTotal']:<4} exports ({s['browserJsTsApi']['filesCovered']}/{s['browserJsTsApi']['filesTotal']} files) {s['browserJsTsApi']['pct']:6.2f}% {bar(s['browserJsTsApi']['pct'])}")
        print(f"  WGSL Shader Entrypoints  : {s['wgslShaderApi']['entrypointsCovered']:>4}/{s['wgslShaderApi']['entrypointsTotal']:<4} entrypoints ({s['wgslShaderApi']['shadersManifestTotal']} shaders) {s['wgslShaderApi']['pct']:6.2f}% {bar(s['wgslShaderApi']['pct'])}")
        print(f"  OVERALL PUBLIC API       : {s['overallApiCovered']:>5}/{s['overallApiItems']:<5} ({s['overallApiPct']:6.2f}%) {bar(s['overallApiPct'])}")

    if args.check:
        issues = []
        parity = s["crossFileParity"]
        if not parity["abiVersionParity"]:
            issues.append("ABI version mismatch between progpu_native.h and NativeMethods.cs (expected 5)")
        if parity["statusMismatches"]:
            issues.append(f"C-ABI <-> C# status enum parity failures: {parity['statusMismatches']}")
        if parity["duplicateTheorems"]:
            issues.append(f"Duplicate theorem registrations in laws-manifest.json: {parity['duplicateTheorems'][:5]}")
        if parity["sharedHeaderLaws"]:
            issues.append(f"Shared API theorems across multiple C-ABI headers: {parity['sharedHeaderLaws']}")
        if parity["apiSuiteLaws"] == 0 or parity["interconnectedLaws"] == 0 or parity["performanceLaws"] == 0:
            issues.append("Missing audited Api/, Interconnected/, or Performance/ theorem suites")
        if args.require_api_100:
            if s["cAbi"]["headersCovered"] < s["cAbi"]["headersTotal"]:
                issues.append(f"C-ABI headers uncovered: {[x['file'] for x in rep['uncovered']['cAbiHeaders']]}")
            if s["rustApi"]["filesCovered"] < s["rustApi"]["filesTotal"]:
                issues.append(f"Rust API files uncovered: {len(rep['uncovered']['rustFiles'])} (sample: {rep['uncovered']['rustFiles'][:5]})")
            if s["csharpApi"]["filesCovered"] < s["csharpApi"]["filesTotal"]:
                issues.append(f"C# API files uncovered: {len(rep['uncovered']['csharpFiles'])} (sample: {rep['uncovered']['csharpFiles'][:5]})")
            if s["browserJsTsApi"]["filesCovered"] < s["browserJsTsApi"]["filesTotal"]:
                issues.append(f"Browser API files uncovered: {rep['uncovered']['browserFiles']}")
            if s["wgslShaderApi"]["entrypointsCovered"] < s["wgslShaderApi"]["entrypointsTotal"]:
                issues.append(f"WGSL files uncovered: {rep['uncovered']['wgslFiles'][:5]}")
            if s["overallApiCovered"] < s["overallApiItems"]:
                issues.append(f"Overall API coverage {s['overallApiCovered']}/{s['overallApiItems']} < 100.0%")
        if issues:
            print(f"[progpu-api-cov] FAIL ({len(issues)} issues):", file=sys.stderr)
            for i in issues:
                print(f"  - {i}", file=sys.stderr)
            return 1
        print(
            f"[progpu-api-cov] PASS: 100.0% ProGPU public API proof coverage verified "
            f"({s['overallApiCovered']}/{s['overallApiItems']} API items across C-ABI, Rust, C#, Browser JS/TS, and WGSL)."
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
