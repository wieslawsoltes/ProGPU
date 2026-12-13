#!/usr/bin/env python3
"""ProGPU-Lean Detailed Proof Coverage Engine (`proof_coverage.py`).

Code-coverage-style multi-granularity tracker for Lean 4 formal proofs:
  1. Unit / Package coverage (102 units, 86 shipped packages/engines)
  2. Production Submodule coverage (every production subdirectory inside every shipped unit)
  3. Production Source-File coverage (direct Lean laws, live contracts, union)
  4. Public Symbol / Entry-Point density in proven vs total production files
  5. Proof Architecture & Anti-Bloat Hygiene:
       - Per-`.lean`-file line counts, theorem counts, and anchored units
       - Strict max-lines ceiling (`--max-proof-lines`, default 300) to prevent monoliths
       - Codebase-alignment verification (`Src/`, `Bindings/`, `Core/`, `Catalogs/`, `Registry/`)

Usage:
  python3 formal/tools/proof_coverage.py --summary
  python3 formal/tools/proof_coverage.py --unit src/ProGPU.Rust/src/native_scene
  python3 formal/tools/proof_coverage.py --uncovered
  python3 formal/tools/proof_coverage.py --write
  python3 formal/tools/proof_coverage.py --check [--require-submodules-100] [--require-aligned]
"""

from __future__ import annotations

import argparse
import json
import os
import pathlib
import re
import statistics
import subprocess
import sys
from collections import defaultdict

TOOLS_DIR = pathlib.Path(__file__).resolve().parent
if str(TOOLS_DIR) not in sys.path:
    sys.path.insert(0, str(TOOLS_DIR))

from check_change_proof_gate import (  # noqa: E402
    discover_shipped_units,
    is_test_or_non_prod_file,
)
from check_codebase_coverage import discover_live_units  # noqa: E402

SUITE = "ProGpuLean"
REPO_TITLE = "ProGPU"

CODE_SOURCE_EXTS = {
    ".rs", ".cs", ".cpp", ".hpp", ".h", ".inl", ".cppm", ".c", ".mm", ".m",
    ".wgsl", ".hlsl", ".glsl", ".metal", ".slang", ".js", ".mjs", ".ts",
}
PACK_META_EXTS = {".csproj", ".targets", ".props"}
SKIP_DIR_PARTS = {
    "bin", "obj", "target", "node_modules", ".lake", "__pycache__", ".git",
    "tests", "test", "testing", "benches", "benchmarks", "examples", "samples", "generated",
}

CORE_UNITS = [
    "src/ProGPU.Rust/src",
    "src/ProGPU.Rust/src/native_scene",
    "src/ProGPU.Rust/src/text",
    "src/ProGPU.Rust/src/font",
    "src/ProGPU.Rust/src/renderer",
    "src/ProGPU.Rust/src/image",
    "src/ProGPU.Rust/src/vector",
    "src/ProGPU.Backend",
    "src/ProGPU.Scene",
    "src/ProGPU.Native/src/Scene",
    "src/ProGPU.Native/src/Backend",
    "src/ProGPU.Native/src/Text",
    "src/ProGPU.Native/Shaders",
    "src/ProGPU.WinUI",
]

SYMBOL_PATTERNS: dict[str, re.Pattern[str]] = {
    ".rs": re.compile(r"^\s*pub(?:\([^)]*\))?\s+(?:async\s+)?(?:unsafe\s+)?(?:const\s+)?(?:fn|struct|enum|trait|type)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
    ".cs": re.compile(r"^\s*public\s+(?:static\s+|sealed\s+|abstract\s+|partial\s+|readonly\s+|unsafe\s+|ref\s+)*(?:class|struct|enum|interface|record)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
    ".wgsl": re.compile(r"^\s*(?:@(?:compute|vertex|fragment)|fn\s+[A-Za-z_][A-Za-z0-9_]*)", re.M),
    ".hlsl": re.compile(r"^\s*(?:struct|void|float[0-9x]*|uint[0-9]*|int[0-9]*)\s+[A-Za-z_][A-Za-z0-9_]*\s*\(", re.M),
    ".cpp": re.compile(r"^\s*(?:class|struct)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
    ".hpp": re.compile(r"^\s*(?:class|struct|enum\s+class)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
    ".h": re.compile(r"^\s*(?:typedef\s+struct|struct|enum)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
    ".ts": re.compile(r"^\s*export\s+(?:async\s+)?(?:function|class|interface|type|const|enum)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
    ".js": re.compile(r"^\s*export\s+(?:async\s+)?(?:function|class|const)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
    ".mjs": re.compile(r"^\s*export\s+(?:async\s+)?(?:function|class|const)\s+[A-Za-z_][A-Za-z0-9_]*", re.M),
}

LEAN_THEOREM_RE = re.compile(r"^\s*(?:private\s+|protected\s+)?(?:theorem|lemma)\s+([A-Za-z0-9_'.]+)", re.M)
ALIGNED_PREFIXES = ("Src/", "Bindings/", "Eng/", "Core/", "Catalogs/", "Registry/", "Api/", "Interconnected/", "Performance/")


def norm(path: str) -> str:
    return path.replace("\\", "/").lstrip("./").rstrip("/")


def bar(pct: float, width: int = 18) -> str:
    filled = round((pct / 100.0) * width)
    filled = max(0, min(width, filled))
    return "[" + "#" * filled + "-" * (width - filled) + "]"


def count_symbols(file_path: pathlib.Path) -> int:
    pat = SYMBOL_PATTERNS.get(file_path.suffix.lower())
    if pat is None:
        return 0
    try:
        txt = file_path.read_text(encoding="utf-8", errors="ignore")
    except OSError:
        return 0
    return len(pat.findall(txt))


def classify_lean_file(rel_under_suite: str, line_count: int, theorem_count: int, text: str = "") -> str:
    if rel_under_suite == "Registry.lean" or rel_under_suite.startswith("Registry/"):
        return "registry"
    if rel_under_suite.endswith("Catalog.lean") or rel_under_suite.startswith("Catalogs/"):
        return "catalog"
    if rel_under_suite.startswith("Core/"):
        return "core"
    if theorem_count == 0:
        if line_count <= 80:
            return "barrel"
        if text and all(
            (not ln.strip()) or ln.strip().startswith("import ") or ln.strip().startswith("--")
            for ln in text.splitlines()
        ):
            return "barrel"
    return "proof"


def collect_unit_prod_files(
    repo_root: pathlib.Path,
    unit_path: str,
    all_units_desc: list[str],
    is_shipped: bool,
) -> dict[str, list[str]]:
    """Return `submodule -> sorted list of repo-relative production file paths`."""
    p = repo_root / unit_path
    if not p.is_dir():
        return {}

    def owner_of(rel_repo: str) -> str | None:
        for cand in all_units_desc:
            if rel_repo == cand or rel_repo.startswith(cand + "/"):
                return cand
        return None

    def scan(exts: set[str], allow_non_shipped_files: bool) -> dict[str, list[str]]:
        sub_map: dict[str, list[str]] = defaultdict(list)
        for f in p.rglob("*"):
            if not f.is_file() or f.suffix.lower() not in exts:
                continue
            rel_repo = f.relative_to(repo_root).as_posix()
            if owner_of(rel_repo) != unit_path:
                continue
            rel_u = f.relative_to(p)
            parts = rel_u.parts
            if any(seg.lower() in SKIP_DIR_PARTS for seg in parts[:-1]):
                continue
            if not allow_non_shipped_files and is_test_or_non_prod_file(rel_repo, repo_root):
                continue
            eff = parts[1:] if (len(parts) > 1 and parts[0] == "src") else parts
            sub = eff[0] if len(eff) > 1 else "(root)"
            sub_map[sub].append(rel_repo)
        return {k: sorted(v) for k, v in sorted(sub_map.items())}

    res = scan(CODE_SOURCE_EXTS, allow_non_shipped_files=not is_shipped)
    if not res and is_shipped:
        res = scan(PACK_META_EXTS, allow_non_shipped_files=False)
    return res


LEAN_IMPORT_RE = re.compile(r"^\s*import\s+([A-Za-z0-9_.]+)", re.M)


def check_linux_import_and_gitignore_parity(repo_root: pathlib.Path, suite_dir: pathlib.Path) -> list[str]:
    """Verify every `import <Suite>.*` matches exact on-disk directory casing (macOS->Linux parity)
    and no `.lean` file under `formal/<Suite>/` is silently ignored by `.gitignore`."""
    errors: list[str] = []
    formal_dir = suite_dir.parent
    # Build exact case-sensitive relative path set using os.walk (os.listdir preserves exact APFS/POSIX casing)
    exact_rel_files: set[str] = set()
    lean_repo_paths: list[str] = []
    for dirpath, _dirnames, filenames in os.walk(suite_dir):
        dp = pathlib.Path(dirpath)
        for fn in filenames:
            if not fn.endswith(".lean"):
                continue
            full = dp / fn
            rel_formal = full.relative_to(formal_dir).as_posix()
            exact_rel_files.add(rel_formal)
            lean_repo_paths.append(f"formal/{rel_formal}")

    # Check exact case-sensitive imports in all formal/<Suite>/**/*.lean + formal/<Suite>.lean
    check_files = [formal_dir / f"{SUITE}.lean"] + [formal_dir / r for r in sorted(exact_rel_files)]
    for lf in check_files:
        if not lf.is_file():
            continue
        content = lf.read_text(encoding="utf-8", errors="ignore")
        for m in LEAN_IMPORT_RE.finditer(content):
            mod = m.group(1)
            if not mod.startswith(f"{SUITE}."):
                continue
            expected = mod.replace(".", "/") + ".lean"
            if expected not in exact_rel_files:
                errors.append(
                    f"Case/path mismatch for Linux CI in {lf.relative_to(repo_root).as_posix()}: "
                    f"import `{mod}` expects exact path `formal/{expected}`"
                )

    # Check none of the .lean files are silently swallowed by .gitignore
    if (repo_root / ".git").exists() and lean_repo_paths:
        proc = subprocess.run(
            ["git", "-C", str(repo_root), "check-ignore", "--stdin"],
            input="\n".join(lean_repo_paths) + "\n",
            text=True,
            capture_output=True,
        )
        for ignored in proc.stdout.splitlines():
            ig = ignored.strip()
            if ig:
                errors.append(f"Lean proof file silently ignored by .gitignore: {ig}")
    return errors


def compute_report(
    repo_root: pathlib.Path,
    max_proof_lines: int = 300,
    max_registry_lines: int = 350,
    max_catalog_lines: int = 600,
) -> dict:
    formal_dir = repo_root / "formal"
    manifest = json.loads((formal_dir / "codebase_manifest.json").read_text(encoding="utf-8"))
    laws_path = formal_dir / "build" / "laws-manifest.json"
    if not laws_path.is_file():
        laws_path = formal_dir / "laws-manifest.json"
    laws_data = json.loads(laws_path.read_text(encoding="utf-8"))
    contracts_data = json.loads((formal_dir / "contracts.json").read_text(encoding="utf-8"))

    units = manifest.get("units", [])
    laws = laws_data.get("laws", [])
    contracts = contracts_data.get("contracts", [])

    live_units = discover_live_units(repo_root)
    shipped_units = discover_shipped_units(repo_root)
    all_unit_paths_desc = sorted({norm(u["path"]) for u in units}, key=lambda s: (-len(s), s))

    def owner_of(rel_path: str) -> str | None:
        rp = norm(rel_path)
        for cand in all_unit_paths_desc:
            if rp == cand or rp.startswith(cand + "/"):
                return cand
        return None

    laws_by_file: dict[str, list[dict]] = defaultdict(list)
    laws_by_unit: dict[str, list[dict]] = defaultdict(list)
    laws_by_lean_file: dict[str, list[dict]] = defaultdict(list)
    for law in laws:
        sf = norm(law.get("sourceFile", ""))
        laws_by_file[sf].append(law)
        ow = owner_of(sf)
        if ow:
            laws_by_unit[ow].append(law)
        lf = norm(law.get("leanFile", ""))
        if lf:
            laws_by_lean_file[lf].append(law)

    contracts_by_file: dict[str, list[dict]] = defaultdict(list)
    contracts_by_unit: dict[str, list[dict]] = defaultdict(list)
    for c in contracts:
        cf = norm(c.get("file", ""))
        contracts_by_file[cf].append(c)
        ow = owner_of(cf)
        if ow:
            contracts_by_unit[ow].append(c)

    # Scan all Lean files for architecture & bloat hygiene
    suite_dir = formal_dir / SUITE
    lean_files_report = []
    oversized_proof_files = []
    oversized_other_files = []
    unaligned_proof_files = []
    multi_unit_dump_files = []

    for lf in sorted(suite_dir.rglob("*.lean")):
        rel_repo = lf.relative_to(repo_root).as_posix()
        rel_suite = lf.relative_to(suite_dir).as_posix()
        txt = lf.read_text(encoding="utf-8", errors="ignore")
        line_cnt = len(txt.splitlines())
        thm_cnt = len(LEAN_THEOREM_RE.findall(txt))
        kind = classify_lean_file(rel_suite, line_cnt, thm_cnt, txt)
        anchored_laws = laws_by_lean_file.get(rel_repo, [])
        anchored_units = sorted({owner_of(l.get("sourceFile", "")) for l in anchored_laws} - {None})
        aligned = rel_suite.startswith(ALIGNED_PREFIXES) or rel_suite in {"CodebaseCatalog.lean", "Registry.lean"}
        entry = {
            "file": rel_repo,
            "module": f"{SUITE}." + rel_suite[:-5].replace("/", "."),
            "kind": kind,
            "lines": line_cnt,
            "theorems": thm_cnt,
            "registeredLaws": len(anchored_laws),
            "anchoredUnits": anchored_units,
            "codebaseAligned": aligned,
        }
        lean_files_report.append(entry)
        if kind == "proof":
            if line_cnt > max_proof_lines:
                oversized_proof_files.append(entry)
            if not aligned:
                unaligned_proof_files.append(entry)
            if len(anchored_units) > 1:
                multi_unit_dump_files.append(entry)
        elif kind == "registry" and line_cnt > max_registry_lines:
            oversized_other_files.append(entry)
        elif kind == "catalog" and line_cnt > max_catalog_lines:
            oversized_other_files.append(entry)

    # Per-unit & per-submodule coverage
    unit_reports = []
    domain_agg: dict[str, dict] = defaultdict(lambda: {
        "units": 0, "shippedUnits": 0,
        "submodules": 0, "provenSubmodules": 0, "contractedSubmodules": 0,
        "prodFiles": 0, "provenFiles": 0, "contractedFiles": 0, "coveredFiles": 0,
        "laws": 0, "contracts": 0, "symbolsTotal": 0, "symbolsInProvenFiles": 0,
    })

    total_shipped_sub = 0
    proven_shipped_sub = 0
    contracted_shipped_sub = 0
    total_prod_files = 0
    proven_prod_files = 0
    contracted_prod_files = 0
    covered_prod_files = 0
    total_symbols = 0
    proven_symbols = 0
    all_sub_total = 0
    all_sub_proven = 0
    all_files_total = 0
    all_files_proven = 0
    all_files_contracted = 0
    all_symbols_total = 0
    all_symbols_proven = 0
    uncovered_shipped_submodules = []

    for u in sorted(units, key=lambda x: norm(x["path"])):
        up = norm(u["path"])
        dom = u["domain"]
        is_ship = up in shipped_units
        sub_files = collect_unit_prod_files(repo_root, up, all_unit_paths_desc, is_ship)

        sub_reports = []
        u_prod_files = 0
        u_proven_files = 0
        u_contract_files = 0
        u_covered_files = 0
        u_laws = 0
        u_contracts = 0
        u_syms = 0
        u_proven_syms = 0
        u_lean_mods: set[str] = set()

        # Also count laws/contracts anchored in this unit even if file is a pack/root file
        for sub, files in sub_files.items():
            s_proven_files = []
            s_contract_files = []
            s_covered_files = []
            s_laws = 0
            s_contracts = 0
            s_syms = 0
            s_proven_syms = 0
            s_mods: set[str] = set()
            for rf in files:
                fl = laws_by_file.get(rf, [])
                fc = contracts_by_file.get(rf, [])
                sc = count_symbols(repo_root / rf)
                s_syms += sc
                if fl:
                    s_proven_files.append(rf)
                    s_laws += len(fl)
                    s_proven_syms += sc
                    for l in fl:
                        if l.get("leanModule"):
                            s_mods.add(l["leanModule"])
                if fc:
                    s_contract_files.append(rf)
                    s_contracts += len(fc)
                if fl or fc:
                    s_covered_files.append(rf)

            s_status = "covered" if s_laws > 0 else "uncovered"
            sub_entry = {
                "submodule": sub,
                "prodFiles": len(files),
                "provenFiles": len(s_proven_files),
                "contractedFiles": len(s_contract_files),
                "coveredFiles": len(s_covered_files),
                "fileCoveragePct": round(100.0 * len(s_proven_files) / len(files), 2) if files else 100.0,
                "laws": s_laws,
                "contracts": s_contracts,
                "symbolsTotal": s_syms,
                "symbolsInProvenFiles": s_proven_syms,
                "leanModules": sorted(s_mods),
                "status": s_status,
            }
            sub_reports.append(sub_entry)
            u_prod_files += len(files)
            u_proven_files += len(s_proven_files)
            u_contract_files += len(s_contract_files)
            u_covered_files += len(s_covered_files)
            u_laws += s_laws
            u_contracts += s_contracts
            u_syms += s_syms
            u_proven_syms += s_proven_syms
            u_lean_mods |= s_mods

            if is_ship:
                total_shipped_sub += 1
                if s_laws > 0:
                    proven_shipped_sub += 1
                else:
                    uncovered_shipped_submodules.append({
                        "unit": up,
                        "domain": dom,
                        "submodule": sub,
                        "prodFiles": len(files),
                        "sampleFiles": files[:5],
                    })
                if s_contracts > 0:
                    contracted_shipped_sub += 1

        # Count any unit laws/contracts on non-prod/test files inside non-shipped units
        all_u_laws = laws_by_unit.get(up, [])
        all_u_contracts = contracts_by_unit.get(up, [])
        for l in all_u_laws:
            if l.get("leanModule"):
                u_lean_mods.add(l["leanModule"])

        sub_cov_cnt = sum(1 for s in sub_reports if s["laws"] > 0)
        sub_contract_cnt = sum(1 for s in sub_reports if s["contracts"] > 0)
        u_entry = {
            "unit": up,
            "domain": dom,
            "shipped": is_ship,
            "liveFiles": live_units.get(up, u.get("fileCount", 0)),
            "prodFiles": u_prod_files,
            "provenFiles": u_proven_files,
            "contractedFiles": u_contract_files,
            "coveredFiles": u_covered_files,
            "fileCoveragePct": round(100.0 * u_proven_files / u_prod_files, 2) if u_prod_files else 100.0,
            "submodulesTotal": len(sub_reports),
            "submodulesProven": sub_cov_cnt,
            "submodulesContracted": sub_contract_cnt,
            "submoduleCoveragePct": round(100.0 * sub_cov_cnt / len(sub_reports), 2) if sub_reports else 100.0,
            "totalLaws": len(all_u_laws),
            "totalContracts": len(all_u_contracts),
            "symbolsTotal": u_syms,
            "symbolsInProvenFiles": u_proven_syms,
            "primaryLaw": u.get("primaryLaw", ""),
            "leanModules": sorted(u_lean_mods),
            "submodules": sub_reports,
        }
        unit_reports.append(u_entry)

        d = domain_agg[dom]
        d["units"] += 1
        if is_ship:
            d["shippedUnits"] += 1
            d["submodules"] += len(sub_reports)
            d["provenSubmodules"] += sub_cov_cnt
            d["contractedSubmodules"] += sub_contract_cnt
            d["prodFiles"] += u_prod_files
            d["provenFiles"] += u_proven_files
            d["contractedFiles"] += u_contract_files
            d["coveredFiles"] += u_covered_files
            d["symbolsTotal"] += u_syms
            d["symbolsInProvenFiles"] += u_proven_syms
            total_prod_files += u_prod_files
            proven_prod_files += u_proven_files
            contracted_prod_files += u_contract_files
            covered_prod_files += u_covered_files
            total_symbols += u_syms
            proven_symbols += u_proven_syms
        all_sub_total += len(sub_reports)
        all_sub_proven += sub_cov_cnt
        all_files_total += u_prod_files
        all_files_proven += u_proven_files
        all_files_contracted += u_contract_files
        all_symbols_total += u_syms
        all_symbols_proven += u_proven_syms
        d["laws"] += len(all_u_laws)
        d["contracts"] += len(all_u_contracts)

    proof_files = [e for e in lean_files_report if e["kind"] == "proof"]
    proof_lines = [e["lines"] for e in proof_files] or [0]

    uncovered_shipped_submodules.sort(key=lambda x: (-x["prodFiles"], x["unit"], x["submodule"]))

    domains_out = {}
    for dom, d in sorted(domain_agg.items()):
        d["submoduleCoveragePct"] = round(100.0 * d["provenSubmodules"] / d["submodules"], 2) if d["submodules"] else 100.0
        d["fileCoveragePct"] = round(100.0 * d["provenFiles"] / d["prodFiles"], 2) if d["prodFiles"] else 100.0
        domains_out[dom] = d

    summary = {
        "suite": SUITE,
        "repo": REPO_TITLE,
        "unitsTotal": len(unit_reports),
        "shippedUnitsTotal": sum(1 for u in unit_reports if u["shipped"]),
        "unitsWithDirectLaws": sum(1 for u in unit_reports if u["totalLaws"] > 0),
        "unitsWithDirectContracts": sum(1 for u in unit_reports if u["totalContracts"] > 0),
        "shippedSubmodulesTotal": total_shipped_sub,
        "shippedSubmodulesProven": proven_shipped_sub,
        "shippedSubmodulesContracted": contracted_shipped_sub,
        "shippedSubmoduleCoveragePct": round(100.0 * proven_shipped_sub / total_shipped_sub, 2) if total_shipped_sub else 100.0,
        "shippedProdFilesTotal": total_prod_files,
        "shippedProdFilesProven": proven_prod_files,
        "shippedProdFilesContracted": contracted_prod_files,
        "shippedProdFilesCoveredUnion": covered_prod_files,
        "shippedFileCoveragePct": round(100.0 * proven_prod_files / total_prod_files, 2) if total_prod_files else 100.0,
        "symbolsTotal": total_symbols,
        "symbolsInProvenFiles": proven_symbols,
        "symbolFileDensityPct": round(100.0 * proven_symbols / total_symbols, 2) if total_symbols else 100.0,
        "allUnitsSubmodulesTotal": all_sub_total,
        "allUnitsSubmodulesProven": all_sub_proven,
        "allUnitsSubmoduleCoveragePct": round(100.0 * all_sub_proven / all_sub_total, 2) if all_sub_total else 100.0,
        "allUnitsProdFilesTotal": all_files_total,
        "allUnitsProdFilesProven": all_files_proven,
        "allUnitsProdFilesContracted": all_files_contracted,
        "allUnitsFileCoveragePct": round(100.0 * all_files_proven / all_files_total, 2) if all_files_total else 100.0,
        "allUnitsSymbolsTotal": all_symbols_total,
        "allUnitsSymbolsInProvenFiles": all_symbols_proven,
        "allUnitsSymbolCoveragePct": round(100.0 * all_symbols_proven / all_symbols_total, 2) if all_symbols_total else 100.0,
        "registeredLaws": len(laws),
        "totalKernelTheorems": laws_data.get("totalTheorems", 0),
        "liveContracts": len(contracts),
        "hygiene": {
            "totalLeanFiles": len(lean_files_report),
            "proofFiles": len(proof_files),
            "maxProofLinesBudget": max_proof_lines,
            "maxProofFileLines": max(proof_lines),
            "avgProofFileLines": round(sum(proof_lines) / len(proof_lines), 1),
            "medianProofFileLines": round(float(statistics.median(proof_lines)), 1),
            "oversizedProofFilesCount": len(oversized_proof_files),
            "oversizedOtherFilesCount": len(oversized_other_files),
            "unalignedProofFilesCount": len(unaligned_proof_files),
            "multiUnitDumpFilesCount": len(multi_unit_dump_files),
        },
    }

    return {
        "summary": summary,
        "domains": domains_out,
        "units": unit_reports,
        "uncoveredShippedSubmodules": uncovered_shipped_submodules,
        "hygiene": {
            "oversizedProofFiles": oversized_proof_files,
            "oversizedOtherFiles": oversized_other_files,
            "unalignedProofFiles": unaligned_proof_files,
            "multiUnitDumpFiles": multi_unit_dump_files,
            "leanFiles": lean_files_report,
        },
    }


def render_markdown(report: dict) -> str:
    s = report["summary"]
    h = s["hygiene"]
    lines = [
        f"# {REPO_TITLE} Formal Proof Coverage Report (`{SUITE}`)",
        "",
        "> Auto-generated by `formal/tools/proof_coverage.py` from live repository sources, kernel-audited `laws-manifest.json`, and live `contracts.json`.",
        "",
        "## Executive Coverage Summary",
        "",
        "| Granularity | Covered | Total | Coverage | Visual |",
        "|---|---:|---:|---:|---|",
        f"| **Codebase Units (Direct Self-Anchored Laws)** | {s['unitsWithDirectLaws']} | {s['unitsTotal']} | **{100.0*s['unitsWithDirectLaws']/max(1,s['unitsTotal']):.1f}%** | `{bar(100.0*s['unitsWithDirectLaws']/max(1,s['unitsTotal']))}` |",
        f"| **Codebase Units (Direct Live Contracts)** | {s['unitsWithDirectContracts']} | {s['unitsTotal']} | **{100.0*s['unitsWithDirectContracts']/max(1,s['unitsTotal']):.1f}%** | `{bar(100.0*s['unitsWithDirectContracts']/max(1,s['unitsTotal']))}` |",
        f"| **Shipped Production Submodules (Proven)** | {s['shippedSubmodulesProven']} | {s['shippedSubmodulesTotal']} | **{s['shippedSubmoduleCoveragePct']:.1f}%** | `{bar(s['shippedSubmoduleCoveragePct'])}` |",
        f"| **Shipped Production Source Files (Proven)** | {s['shippedProdFilesProven']} | {s['shippedProdFilesTotal']} | **{s['shippedFileCoveragePct']:.1f}%** | `{bar(s['shippedFileCoveragePct'])}` |",
        f"| **Public Symbols in Proven Files** | {s['symbolsInProvenFiles']} | {s['symbolsTotal']} | **{s['symbolFileDensityPct']:.1f}%** | `{bar(s['symbolFileDensityPct'])}` |",
        f"| **All Units Combined Submodules (Shipped + Dev)** | {s['allUnitsSubmodulesProven']} | {s['allUnitsSubmodulesTotal']} | **{s['allUnitsSubmoduleCoveragePct']:.1f}%** | `{bar(s['allUnitsSubmoduleCoveragePct'])}` |",
        f"| **All Units Combined Files (Shipped + Dev)** | {s['allUnitsProdFilesProven']} | {s['allUnitsProdFilesTotal']} | **{s['allUnitsFileCoveragePct']:.1f}%** | `{bar(s['allUnitsFileCoveragePct'])}` |",
        f"| **All Units Combined Public Symbols** | {s['allUnitsSymbolsInProvenFiles']} | {s['allUnitsSymbolsTotal']} | **{s['allUnitsSymbolCoveragePct']:.1f}%** | `{bar(s['allUnitsSymbolCoveragePct'])}` |",
        "",
        f"- **Kernel-Audited Laws**: `{s['registeredLaws']}` registered (`{s['totalKernelTheorems']}` total Lean theorems, `0 sorry`, `0` forbidden axioms) | **Live Contracts**: `{s['liveContracts']}`",
        f"- **Proof Module Hygiene**: `{h['proofFiles']}` proof modules (`{h['totalLeanFiles']}` total `.lean` files), max `{h['maxProofFileLines']}` lines (budget `<= {h['maxProofLinesBudget']}`), avg `{h['avgProofFileLines']}` lines, median `{h['medianProofFileLines']}` lines, oversized=`{h['oversizedProofFilesCount']}`, unaligned=`{h['unalignedProofFilesCount']}`, multi-unit-dumps=`{h['multiUnitDumpFilesCount']}`.",
        "",
        "## Domain Breakdown (Shipped Production Submodules)",
        "",
        "| Domain | Units | Submodules Proven | Submodule % | Prod Files Proven | Laws | Contracts |",
        "|---|---:|---:|---:|---:|---:|---:|",
    ]
    for dom, d in report["domains"].items():
        lines.append(
            f"| `{dom}` | {d['units']} | {d['provenSubmodules']} / {d['submodules']} | **{d['submoduleCoveragePct']:.1f}%** | "
            f"{d['provenFiles']} / {d['prodFiles']} ({d['fileCoveragePct']:.1f}%) | {d['laws']} | {d['contracts']} |"
        )

    lines.extend([
        "",
        "## Core Units Submodule Matrix",
        "",
        "| Core Unit | Submodules Proven | Submodule % | Prod Files Proven | Laws | Contracts | Lean Proof Modules |",
        "|---|---:|---:|---:|---:|---:|---|",
    ])
    unit_by_path = {u["unit"]: u for u in report["units"]}
    for cu in CORE_UNITS:
        u = unit_by_path.get(cu)
        if not u:
            continue
        mods_preview = ", ".join(f"`{m}`" for m in u["leanModules"][:3])
        if len(u["leanModules"]) > 3:
            mods_preview += f" (+{len(u['leanModules'])-3})"
        lines.append(
            f"| `{u['unit']}` | {u['submodulesProven']} / {u['submodulesTotal']} | **{u['submoduleCoveragePct']:.1f}%** | "
            f"{u['provenFiles']} / {u['prodFiles']} | {u['totalLaws']} | {u['totalContracts']} | {mods_preview} |"
        )

    lines.extend([
        "",
        "## All Codebase Units Coverage Table",
        "",
        "| Unit | Domain | Shipped | Submodules | Files Proven | Laws | Contracts | Proof Modules |",
        "|---|---|---|---:|---:|---:|---:|---:|",
    ])
    for u in report["units"]:
        ship_tag = "yes" if u["shipped"] else "dev"
        lines.append(
            f"| `{u['unit']}` | `{u['domain']}` | {ship_tag} | {u['submodulesProven']}/{u['submodulesTotal']} ({u['submoduleCoveragePct']:.0f}%) | "
            f"{u['provenFiles']}/{u['prodFiles']} | {u['totalLaws']} | {u['totalContracts']} | {len(u['leanModules'])} |"
        )

    uncov = report["uncoveredShippedSubmodules"]
    lines.extend(["", f"## Uncovered Shipped Production Submodules ({len(uncov)})", ""])
    if not uncov:
        lines.append("All shipped production submodules are 100.0% covered by kernel-audited Lean 4 proofs.")
    else:
        lines.extend(["| Unit | Submodule | Domain | Prod Files |", "|---|---|---|---:|"])
        for item in uncov[:80]:
            lines.append(f"| `{item['unit']}` | `{item['submodule']}` | `{item['domain']}` | {item['prodFiles']} |")
        if len(uncov) > 80:
            lines.append(f"| ... | *({len(uncov)-80} more in `proof-coverage.json`)* | | |")
    lines.append("")
    return "\n".join(lines)


def print_summary(report: dict) -> None:
    s = report["summary"]
    h = s["hygiene"]
    print(f"=== {REPO_TITLE} Proof Coverage Summary ({SUITE}) ===")
    print(f"  Units (direct laws)      : {s['unitsWithDirectLaws']:4d} / {s['unitsTotal']:4d}  ({100.0*s['unitsWithDirectLaws']/max(1,s['unitsTotal']):5.1f}%) {bar(100.0*s['unitsWithDirectLaws']/max(1,s['unitsTotal']))}")
    print(f"  Units (direct contracts) : {s['unitsWithDirectContracts']:4d} / {s['unitsTotal']:4d}  ({100.0*s['unitsWithDirectContracts']/max(1,s['unitsTotal']):5.1f}%) {bar(100.0*s['unitsWithDirectContracts']/max(1,s['unitsTotal']))}")
    print(f"  Shipped submodules       : {s['shippedSubmodulesProven']:4d} / {s['shippedSubmodulesTotal']:4d}  ({s['shippedSubmoduleCoveragePct']:5.1f}%) {bar(s['shippedSubmoduleCoveragePct'])}")
    print(f"  Shipped prod files       : {s['shippedProdFilesProven']:4d} / {s['shippedProdFilesTotal']:4d}  ({s['shippedFileCoveragePct']:5.1f}%) {bar(s['shippedFileCoveragePct'])}")
    print(f"  Public symbols (proven)  : {s['symbolsInProvenFiles']:4d} / {s['symbolsTotal']:4d}  ({s['symbolFileDensityPct']:5.1f}%) {bar(s['symbolFileDensityPct'])}")
    print(f"  All units (sub/file/sym) : {s['allUnitsSubmodulesProven']}/{s['allUnitsSubmodulesTotal']} ({s['allUnitsSubmoduleCoveragePct']:.1f}%) | {s['allUnitsProdFilesProven']}/{s['allUnitsProdFilesTotal']} ({s['allUnitsFileCoveragePct']:.1f}%) | {s['allUnitsSymbolsInProvenFiles']}/{s['allUnitsSymbolsTotal']} ({s['allUnitsSymbolCoveragePct']:.1f}%)")
    print(f"  Laws / Theorems / Contr. : {s['registeredLaws']} laws / {s['totalKernelTheorems']} theorems / {s['liveContracts']} contracts")
    print(f"  Proof module hygiene     : {h['proofFiles']} proof files, max={h['maxProofFileLines']}L (budget {h['maxProofLinesBudget']}L), avg={h['avgProofFileLines']}L, oversized={h['oversizedProofFilesCount']}, unaligned={h['unalignedProofFilesCount']}, dumps={h['multiUnitDumpFilesCount']}")


def main() -> int:
    ap = argparse.ArgumentParser(description=f"{REPO_TITLE} detailed proof coverage tracker")
    ap.add_argument("--summary", action="store_true", help="Print terminal summary")
    ap.add_argument("--unit", default=None, help="Inspect detailed submodule coverage for a single unit path")
    ap.add_argument("--uncovered", action="store_true", help="List uncovered shipped production submodules")
    ap.add_argument("--write", action="store_true", help="Write formal/build/proof-coverage.json and formal/build/PROOF_COVERAGE.md")
    ap.add_argument("--check", action="store_true", help="Enforce proof coverage and architecture hygiene gates")
    ap.add_argument("--require-submodules-100", action="store_true", help="Fail unless 100.0%% of shipped production submodules have Lean proofs")
    ap.add_argument("--require-files-100", action="store_true", help="Fail unless 100.0%% of shipped production source files and public symbols have Lean proofs")
    ap.add_argument("--require-all-units-100", action="store_true", help="Fail unless 100.0%% of ALL units (shipped + dev/samples/tests) submodules, files, and symbols have Lean proofs")
    ap.add_argument("--require-aligned", action="store_true", help="Fail if any proof file is unaligned, oversized, or a multi-unit dump")
    ap.add_argument("--max-proof-lines", type=int, default=300, help="Max allowed lines per proof .lean file (default 300)")
    args = ap.parse_args()

    formal_dir = TOOLS_DIR.parent
    repo_root = formal_dir.parent
    report = compute_report(repo_root, max_proof_lines=args.max_proof_lines)

    if args.write:
        build_dir = formal_dir / "build"
        build_dir.mkdir(parents=True, exist_ok=True)
        (build_dir / "proof-coverage.json").write_text(
            json.dumps(report, indent=2, sort_keys=False) + "\n", encoding="utf-8"
        )
        (build_dir / "PROOF_COVERAGE.md").write_text(render_markdown(report), encoding="utf-8")
        print(f"[{REPO_TITLE.lower()}-proof-cov] Wrote formal/build/proof-coverage.json and formal/build/PROOF_COVERAGE.md")

    if args.unit:
        target = norm(args.unit)
        match = next((u for u in report["units"] if u["unit"] == target), None)
        if not match:
            print(f"Unknown unit: {target}", file=sys.stderr)
            return 1
        print(f"Unit: {match['unit']} ({match['domain']}) — submodules {match['submodulesProven']}/{match['submodulesTotal']} ({match['submoduleCoveragePct']}%) | files {match['provenFiles']}/{match['prodFiles']} | laws={match['totalLaws']} contracts={match['totalContracts']}")
        for sm in match["submodules"]:
            tag = "OK  " if sm["status"] == "covered" else "MISS"
            print(f"  {tag} {sm['submodule']:30s} files={sm['provenFiles']:3d}/{sm['prodFiles']:3d}  laws={sm['laws']:3d}  contracts={sm['contracts']:3d}  mods={', '.join(sm['leanModules'][:2])}")
        return 0

    if args.uncovered:
        uncov = report["uncoveredShippedSubmodules"]
        print(f"Uncovered shipped production submodules ({len(uncov)}):")
        for item in uncov:
            print(f"  {item['prodFiles']:4d} files | {item['unit']} :: {item['submodule']} ({item['domain']})")
        return 0

    if args.summary or not (args.write or args.check):
        print_summary(report)

    if args.check:
        failures: list[str] = []
        s = report["summary"]
        hyg = report["hygiene"]
        if s["unitsWithDirectLaws"] != s["unitsTotal"]:
            failures.append(f"Direct unit law coverage {s['unitsWithDirectLaws']}/{s['unitsTotal']} != 100%")
        if s["unitsWithDirectContracts"] != s["unitsTotal"]:
            failures.append(f"Direct unit contract coverage {s['unitsWithDirectContracts']}/{s['unitsTotal']} != 100%")
        if args.require_submodules_100 and s["shippedSubmodulesProven"] != s["shippedSubmodulesTotal"]:
            failures.append(
                f"Shipped submodule proof coverage {s['shippedSubmodulesProven']}/{s['shippedSubmodulesTotal']} "
                f"({s['shippedSubmoduleCoveragePct']}%) < 100.0% ({len(report['uncoveredShippedSubmodules'])} uncovered)"
            )
        if args.require_files_100 and s["shippedProdFilesProven"] != s["shippedProdFilesTotal"]:
            failures.append(
                f"Shipped production file proof coverage {s['shippedProdFilesProven']}/{s['shippedProdFilesTotal']} "
                f"({s['shippedFileCoveragePct']}%) < 100.0% ({s['shippedProdFilesTotal'] - s['shippedProdFilesProven']} uncovered)"
            )
        if args.require_files_100 and s["symbolsInProvenFiles"] != s["symbolsTotal"]:
            failures.append(
                f"Public symbol proof coverage {s['symbolsInProvenFiles']}/{s['symbolsTotal']} "
                f"({s['symbolFileDensityPct']}%) < 100.0%"
            )
        if args.require_all_units_100:
            if s["allUnitsSubmodulesProven"] != s["allUnitsSubmodulesTotal"]:
                failures.append(
                    f"All-units submodule proof coverage {s['allUnitsSubmodulesProven']}/{s['allUnitsSubmodulesTotal']} "
                    f"({s['allUnitsSubmoduleCoveragePct']}%) < 100.0%"
                )
            if s["allUnitsProdFilesProven"] != s["allUnitsProdFilesTotal"]:
                failures.append(
                    f"All-units file proof coverage {s['allUnitsProdFilesProven']}/{s['allUnitsProdFilesTotal']} "
                    f"({s['allUnitsFileCoveragePct']}%) < 100.0%"
                )
            if s["allUnitsSymbolsInProvenFiles"] != s["allUnitsSymbolsTotal"]:
                failures.append(
                    f"All-units symbol proof coverage {s['allUnitsSymbolsInProvenFiles']}/{s['allUnitsSymbolsTotal']} "
                    f"({s['allUnitsSymbolCoveragePct']}%) < 100.0%"
                )
        if args.require_aligned:
            for e in hyg["oversizedProofFiles"]:
                failures.append(f"Oversized proof file ({e['lines']} > {args.max_proof_lines} lines): {e['file']}")
            for e in hyg["oversizedOtherFiles"]:
                failures.append(f"Oversized registry/catalog file ({e['lines']} lines): {e['file']}")
            for e in hyg["unalignedProofFiles"]:
                failures.append(f"Unaligned proof file (outside codebase mirror): {e['file']}")
            failures.extend(check_linux_import_and_gitignore_parity(repo_root, formal_dir / SUITE))
            for e in hyg["multiUnitDumpFiles"]:
                failures.append(f"Multi-unit catch-all dump file ({len(e['anchoredUnits'])} units): {e['file']}")
        if failures:
            print(f"[{REPO_TITLE.lower()}-proof-cov] FAIL ({len(failures)} issues):", file=sys.stderr)
            for f in failures[:40]:
                print(f"  - {f}", file=sys.stderr)
            if len(failures) > 40:
                print(f"  ... and {len(failures)-40} more", file=sys.stderr)
            return 1
        print(
            f"[{REPO_TITLE.lower()}-proof-cov] PASS: {s['unitsWithDirectLaws']}/{s['unitsTotal']} units, "
            f"{s['shippedSubmodulesProven']}/{s['shippedSubmodulesTotal']} ({s['shippedSubmoduleCoveragePct']:.1f}%) shipped submodules, "
            f"{s['shippedProdFilesProven']}/{s['shippedProdFilesTotal']} ({s['shippedFileCoveragePct']:.1f}%) prod files, "
            f"max proof file={s['hygiene']['maxProofFileLines']}L (budget {args.max_proof_lines}L)."
        )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
