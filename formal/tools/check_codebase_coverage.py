#!/usr/bin/env python3
"""ProGPU-Lean 100.0% Full Codebase Coverage & Live Drift Gate.

Verifies:
1. 100.0% of ALL non-empty projects under `src/`, EVERY module directory under
   `src/ProGPU.Rust/src/` & `src/ProGPU.Native/src/`, plus `freetype/src`,
   `browser`, `Shaders`, `include`, and `tests` are registered in
   `formal/codebase_manifest.json` and `formal/ProGpuLean/Catalogs/CodebaseCatalog.lean`.
2. Zero uncovered codebase units, zero stale/phantom entries, and optional exact
   live source-file count agreement (`--strict-file-counts`).
3. Every cataloged unit's `primaryLaw` is a kernel-audited theorem in
   `formal/build/laws-manifest.json`.
"""

from __future__ import annotations

import json
import pathlib
import sys

CODE_EXTS = {
    ".rs", ".cs", ".cpp", ".hpp", ".h", ".inl", ".cppm", ".c", ".mm", ".m",
    ".wgsl", ".hlsl", ".glsl", ".metal", ".slang", ".js", ".mjs", ".ts",
    ".xaml", ".py", ".sh", ".ps1",
}
PACK_META_EXTS = {".csproj", ".targets", ".props"}
SKIP_PARTS = {"bin", "obj", "target", "node_modules", ".lake", "__pycache__"}


def count_code_files(directory: pathlib.Path, recursive: bool = True, exclude_subdirs: set[str] | None = None) -> int:
    if not directory.is_dir():
        return 0
    it = directory.rglob("*") if recursive else directory.iterdir()
    exclude = exclude_subdirs or set()
    total = 0
    for f in it:
        if not f.is_file() or f.suffix.lower() not in CODE_EXTS:
            continue
        if any(part in SKIP_PARTS for part in f.parts):
            continue
        rel_parts = f.relative_to(directory).parts
        if exclude and rel_parts and rel_parts[0] in exclude:
            continue
        total += 1
    return total


def is_packable_msbuild_project(directory: pathlib.Path) -> int:
    """Return count of .csproj/.targets/.props files if directory is a packable MSBuild-only NuGet project."""
    csprojs = sorted(directory.glob("*.csproj"))
    if not csprojs:
        return 0
    packable = False
    for cp in csprojs:
        txt = cp.read_text(encoding="utf-8", errors="ignore")
        if "<IsPackable>true</IsPackable>" in txt:
            packable = True
            break
    if not packable:
        return 0
    return sum(
        1
        for f in directory.rglob("*")
        if f.is_file()
        and f.suffix.lower() in PACK_META_EXTS
        and not any(part in SKIP_PARTS for part in f.parts)
    )


def discover_live_units(repo_root: pathlib.Path) -> dict[str, int]:
    """Return mapping `unit_path -> live_code_file_count` covering 100% of `src/` + `bindings/rust/`."""
    units: dict[str, int] = {}
    src_root = repo_root / "src"
    for p in sorted(src_root.iterdir()):
        if not p.is_dir():
            continue
        if p.name == "ProGPU.Rust":
            root_cnt = count_code_files(p / "src", recursive=False)
            if root_cnt > 0:
                units["src/ProGPU.Rust/src"] = root_cnt
            for sub in sorted((p / "src").iterdir()):
                if sub.is_dir():
                    c = count_code_files(sub)
                    if c > 0:
                        units[f"src/ProGPU.Rust/src/{sub.name}"] = c
            for extra in ("core", "freetype/src", "browser", "raytracing", "windows-path", "tests"):
                c = count_code_files(p / extra)
                if c > 0:
                    units[f"src/ProGPU.Rust/{extra}"] = c
        elif p.name == "ProGPU.Native":
            root_cnt = count_code_files(p / "src", recursive=False)
            if root_cnt > 0:
                units["src/ProGPU.Native/src"] = root_cnt
            for sub in sorted((p / "src").iterdir()):
                if sub.is_dir():
                    c = count_code_files(sub)
                    if c > 0:
                        units[f"src/ProGPU.Native/src/{sub.name}"] = c
            for extra in ("Shaders", "include", "tests"):
                c = count_code_files(p / extra)
                if c > 0:
                    units[f"src/ProGPU.Native/{extra}"] = c
            browser_dir = p / "browser"
            if browser_dir.is_dir():
                bc = count_code_files(browser_dir, exclude_subdirs={"npm"})
                if bc > 0:
                    units["src/ProGPU.Native/browser"] = bc
                npm_c = count_code_files(browser_dir / "npm")
                if npm_c > 0:
                    units["src/ProGPU.Native/browser/npm"] = npm_c
        else:
            c = count_code_files(p)
            if c > 0:
                units[f"src/{p.name}"] = c
            else:
                mc = is_packable_msbuild_project(p)
                if mc > 0:
                    units[f"src/{p.name}"] = mc

    bindings_rust = repo_root / "bindings" / "rust"
    if bindings_rust.is_dir():
        for sub in sorted(bindings_rust.iterdir()):
            if sub.is_dir() and (sub / "Cargo.toml").is_file():
                c = count_code_files(sub)
                if c > 0:
                    units[f"bindings/rust/{sub.name}"] = c
    return units


def main() -> int:
    formal_dir = pathlib.Path(__file__).resolve().parent.parent
    repo_root = formal_dir.parent

    manifest = json.loads((formal_dir / "codebase_manifest.json").read_text(encoding="utf-8"))
    laws_path = formal_dir / "build" / "laws-manifest.json"
    if not laws_path.is_file():
        laws_path = formal_dir / "laws-manifest.json"
    laws_manifest = json.loads(laws_path.read_text(encoding="utf-8"))
    contracts_data = json.loads((formal_dir / "contracts.json").read_text(encoding="utf-8"))
    catalog_text = (formal_dir / "ProGpuLean" / "Catalogs" / "CodebaseCatalog.lean").read_text(encoding="utf-8")

    audited_laws = {entry["theorem"]: entry for entry in laws_manifest.get("laws", [])}
    entries = manifest["units"]

    live = discover_live_units(repo_root)
    manifest_ids = {e["path"] for e in entries}
    live_ids = set(live.keys())

    def owner_of(rel_path: str) -> str | None:
        norm = rel_path.replace("\\", "/").lstrip("./")
        matches = [u for u in manifest_ids if norm == u or norm.startswith(u + "/")]
        return max(matches, key=len) if matches else None

    contracted_units = {owner_of(c.get("file", "")) for c in contracts_data.get("contracts", [])} - {None}

    failures: list[str] = []
    uncovered = sorted(live_ids - manifest_ids)
    stale = sorted(manifest_ids - live_ids)
    if uncovered:
        failures.append(f"Uncovered ProGPU codebase units ({len(uncovered)}): {uncovered}")
    if stale:
        failures.append(f"Stale ProGPU codebase entries ({len(stale)}): {stale}")

    strict_counts = "--strict-file-counts" in sys.argv[1:]

    for entry in entries:
        uid = entry["path"]
        if uid in live:
            live_cnt = live[uid]
            if live_cnt == 0:
                failures.append(f"Empty live unit: {uid}")
            elif strict_counts and entry["fileCount"] != live_cnt:
                failures.append(f"File count drift for {uid}: manifest={entry['fileCount']} vs live={live_cnt}")
        if f'"{uid}"' not in catalog_text:
            failures.append(f"Unit missing from CodebaseCatalog.lean: {uid}")
        law = entry["primaryLaw"]
        if law not in audited_laws:
            failures.append(f"Unit {uid} references unaudited law: {law}")
        else:
            law_owner = owner_of(audited_laws[law].get("sourceFile", ""))
            if law_owner != uid:
                failures.append(
                    f"Unit {uid} uses proxy/cross-unit primaryLaw {law} "
                    f"(anchored in {audited_laws[law].get('sourceFile')} -> {law_owner})"
                )
        if uid not in contracted_units:
            failures.append(f"Unit {uid} has no direct live source contract in formal/contracts.json")

    if failures:
        print(f"[progpu-codebase] FAIL ({len(failures)} issues):", file=sys.stderr)
        for f in failures:
            print(f"  - {f}", file=sys.stderr)
        return 1

    total_files = sum(live.values())
    domains = len({e["domain"] for e in entries})
    print(
        f"[progpu-codebase] PASS: 100.0% ProGPU direct codebase coverage verified "
        f"({len(entries)}/{len(live)} units across {domains} domains, {total_files} live source files, "
        f"0 uncovered, 0 proxy laws, 100% self-anchored Lean laws & direct contracts)."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
