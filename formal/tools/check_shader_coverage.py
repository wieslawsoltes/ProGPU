#!/usr/bin/env python3
"""ProGPU-Lean 100% Shader Coverage & Live Source Drift Gate.

Verifies:
1. 100.0% of shader files in the repository (.wgsl, .glsl, .hlsl, .metal, .frag, .vert, .comp, .sksl)
   are registered in `formal/shader_manifest.json` and `formal/ProGpuLean/Catalogs/ShaderCatalog*.lean`.
2. Zero drift between live shader files and `shader_manifest.json` for:
   - `@group(g) @binding(b)` slot pairs
   - max `@workgroup_size(...)` invocation counts
   - `@vertex` / `@fragment` / `@compute` (or GLSL `void main`) entry point counts
3. Every inline shader generator listed in `shader_manifest.json` exists on disk.
4. Every shader's `primaryLaw` is a kernel-audited theorem present in `formal/build/laws-manifest.json`.
"""

from __future__ import annotations

import json
import pathlib
import re
import sys


SHADER_EXTS = {".wgsl", ".glsl", ".hlsl", ".metal", ".frag", ".vert", ".comp", ".sksl"}
EXCLUDED_DIRS = {".git", "target", "external", "formal", "bin", "obj", "artifacts", "node_modules"}


def parse_wg_invocations(txt: str) -> int:
    best = 0
    for args in re.findall(r"@workgroup_size\(([^)]+)\)", txt):
        nums = [int(x.strip().rstrip("u")) for x in args.split(",") if x.strip().rstrip("u").isdigit()]
        if nums:
            prod = 1
            for n in nums:
                prod *= n
            best = max(best, prod)
    return best


def parse_entries(path: pathlib.Path, txt: str) -> int:
    if path.suffix == ".glsl":
        return 1 if re.search(r"\bvoid\s+main\s*\(", txt) else 0
    return len(re.findall(r"@(?:vertex|fragment|compute)\b", txt))


def main() -> int:
    formal_dir = pathlib.Path(__file__).resolve().parent.parent
    repo_root = formal_dir.parent

    manifest_path = formal_dir / "shader_manifest.json"
    laws_path = formal_dir / "build" / "laws-manifest.json"
    if not laws_path.is_file():
        laws_path = formal_dir / "laws-manifest.json"
    catalog_dir = formal_dir / "ProGpuLean" / "Catalogs"

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    laws_manifest = json.loads(laws_path.read_text(encoding="utf-8"))
    catalog_text = "\n".join(
        p.read_text(encoding="utf-8")
        for p in sorted(catalog_dir.glob("ShaderCatalog*.lean"))
    )

    audited_laws = {entry["theorem"] for entry in laws_manifest.get("laws", [])}
    shaders = manifest["shaders"]

    # 1. Discover ALL shader files on disk
    disk_files = {
        str(p.relative_to(repo_root))
        for p in repo_root.rglob("*")
        if p.is_file()
        and p.suffix in SHADER_EXTS
        and not any(part in EXCLUDED_DIRS for part in p.relative_to(repo_root).parts)
    }
    manifest_files = {e["path"] for e in shaders if e["kind"] == "file"}

    failures: list[str] = []

    uncovered = sorted(disk_files - manifest_files)
    stale = sorted(manifest_files - disk_files)
    if uncovered:
        failures.append(f"Uncovered shader files not in shader_manifest.json ({len(uncovered)}): {uncovered[:10]}")
    if stale:
        failures.append(f"Stale shader entries missing from disk ({len(stale)}): {stale[:10]}")

    # 2. Verify live metadata, inline presence, catalog membership, and audited theorem linkage
    for entry in shaders:
        rel = entry["path"]
        full = repo_root / rel
        if not full.is_file():
            failures.append(f"Missing shader source on disk: {rel}")
            continue
        if f'"{rel}"' not in catalog_text:
            failures.append(f"Shader missing from ShaderCatalog.lean: {rel}")
        law = entry["primaryLaw"]
        if law not in audited_laws:
            failures.append(f"Shader {rel} references unaudited law: {law}")

        if entry["kind"] == "file":
            txt = full.read_text(encoding="utf-8", errors="replace")
            live_groups = [
                [g, b]
                for g, b in sorted(
                    set((int(g), int(b)) for g, b in re.findall(r"@group\((\d+)\)\s*@binding\((\d+)\)", txt))
                )
            ]
            if live_groups != entry["bindGroups"]:
                failures.append(
                    f"Bind-group drift in {rel}: manifest={entry['bindGroups']} vs live={live_groups}"
                )
            live_wg = parse_wg_invocations(txt)
            if live_wg != entry["maxWorkgroupInvocations"]:
                failures.append(
                    f"Workgroup size drift in {rel}: manifest={entry['maxWorkgroupInvocations']} vs live={live_wg}"
                )
            live_eps = parse_entries(full, txt)
            if live_eps != entry["entryPoints"]:
                failures.append(
                    f"Entry-point count drift in {rel}: manifest={entry['entryPoints']} vs live={live_eps}"
                )

    if failures:
        print(f"[progpu-shaders] FAIL ({len(failures)} issues):", file=sys.stderr)
        for f in failures:
            print(f"  - {f}", file=sys.stderr)
        return 1

    n_files = len(manifest_files)
    n_inline = sum(1 for e in shaders if e["kind"] == "inline")
    print(
        f"[progpu-shaders] PASS: 100.0% shader coverage verified "
        f"({n_files}/{len(disk_files)} shader files + {n_inline} inline generators = {len(shaders)} shaders, "
        f"0 uncovered, 0 binding/workgroup/entry-point drift, 100% linked to audited Lean laws)."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
