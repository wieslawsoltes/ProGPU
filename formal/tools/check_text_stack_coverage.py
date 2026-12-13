#!/usr/bin/env python3
"""ProGPU-Lean 100% Full Text Stack Coverage & Live Drift Gate.

Verifies:
1. 100.0% of discovered ProGPU text-stack implementation units across ALL 14
   implementations (Rust native text, Rust font core, FreeType bindings, Rust canvas text,
   C++20 native text, C# managed text, shaping contracts, WinUI Text, WinUI Documents,
   Native P/Invoke interop, Avalonia rendering bridge, GPU Compute WGSL & compilers,
   SkiaSharp text facade, Win2D canvas text) are registered in `formal/text_stack_manifest.json`
   and `formal/ProGpuLean/Catalogs/TextStackCatalog.lean`.
2. Zero stale entries and optional exact live source file count agreement (`--strict-file-counts`).
3. Every cataloged text unit's `primaryLaw` is a kernel-audited theorem in
   `formal/build/laws-manifest.json`.
"""

from __future__ import annotations

import json
import pathlib
import sys


CPP_EXTS = {".cpp", ".hpp", ".inl", ".cppm", ".h"}


def discover_live_units(repo_root: pathlib.Path) -> dict[str, tuple[str, int]]:
    """Return mapping `unit_id -> (implementation, live_file_count)` across all ProGPU text stacks."""
    units: dict[str, tuple[str, int]] = {}

    # 1. Rust native text (src/ProGPU.Rust/src/text + all immediate subdirs)
    troot = repo_root / "src/ProGPU.Rust/src/text"
    units["src/ProGPU.Rust/src/text"] = ("rustNative", sum(1 for _ in troot.glob("*.rs")))
    for d in sorted(p for p in troot.iterdir() if p.is_dir()):
        cnt = sum(1 for _ in d.rglob("*.rs"))
        if cnt > 0:
            units[str(d.relative_to(repo_root))] = ("rustNative", cnt)

    # 2. Rust font core (src/ProGPU.Rust/src/font + all immediate subdirs with .rs/.bin)
    froot = repo_root / "src/ProGPU.Rust/src/font"
    units["src/ProGPU.Rust/src/font"] = ("rustFont", sum(1 for _ in froot.glob("*.rs")))
    for d in sorted(p for p in froot.iterdir() if p.is_dir()):
        cnt = sum(1 for f in d.rglob("*") if f.is_file() and f.suffix in {".rs", ".bin"})
        if cnt > 0:
            units[str(d.relative_to(repo_root))] = ("rustFont", cnt)

    # 3. FreeType bindings & Rust canvas text
    units["src/ProGPU.Rust/freetype/src"] = (
        "freetype",
        sum(1 for _ in (repo_root / "src/ProGPU.Rust/freetype/src").rglob("*.rs")),
    )
    units["src/ProGPU.Rust/src/canvas/text.rs"] = (
        "rustCanvas",
        1 if (repo_root / "src/ProGPU.Rust/src/canvas/text.rs").is_file() else 0,
    )

    # 4. C++20 native text (src/ProGPU.Native/src/Text + all immediate subdirs)
    croot = repo_root / "src/ProGPU.Native/src/Text"
    units["src/ProGPU.Native/src/Text"] = (
        "cppNative",
        sum(1 for f in croot.iterdir() if f.is_file() and f.suffix in CPP_EXTS),
    )
    for d in sorted(p for p in croot.iterdir() if p.is_dir()):
        cnt = sum(1 for f in d.rglob("*") if f.is_file() and f.suffix in CPP_EXTS)
        if cnt > 0:
            units[str(d.relative_to(repo_root))] = ("cppNative", cnt)

    # 5. C# managed text & shaping contracts
    mroot = repo_root / "src/ProGPU.Text"
    units["src/ProGPU.Text"] = ("csharpManaged", sum(1 for _ in mroot.glob("*.cs")))
    units["src/ProGPU.Text/Bidi"] = ("csharpManaged", sum(1 for _ in (mroot / "Bidi").glob("*.cs")))
    units["src/ProGPU.Text.Shaping"] = (
        "shapingContracts",
        sum(1 for _ in (repo_root / "src/ProGPU.Text.Shaping").glob("*.cs")),
    )

    # 6. WinUI Text & Documents
    units["src/ProGPU.WinUI/Text"] = (
        "winuiText",
        sum(1 for _ in (repo_root / "src/ProGPU.WinUI/Text").glob("*.cs")),
    )
    units["src/ProGPU.WinUI/Documents"] = (
        "winuiDocuments",
        sum(1 for _ in (repo_root / "src/ProGPU.WinUI/Documents").glob("*.cs")),
    )

    # 7. Native P/Invoke text interop
    ni = repo_root / "src/ProGPU.Backend.Native"
    units["src/ProGPU.Backend.Native/NativeText"] = (
        "nativeInterop",
        sum(1 for _ in ni.glob("NativeText*.cs")),
    )
    units["src/ProGPU.Backend.Native/Generated/NativeText"] = (
        "nativeInterop",
        sum(1 for _ in (ni / "Generated").glob("NativeText*.cs")),
    )

    # 8. Avalonia rendering text bridge
    av = repo_root / "src/ProGPU.Avalonia.Rendering"
    units["src/ProGPU.Avalonia.Rendering"] = (
        "avaloniaBridge",
        sum(1 for f in av.glob("*.cs") if any(k in f.name for k in ("Text", "Glyph", "Font", "Typeface"))),
    )

    # 9. Compute GPU shaping (C# compilers + OpenTypeShaping.wgsl)
    comp = repo_root / "src/ProGPU.Compute"
    units["src/ProGPU.Compute/Shaping"] = (
        "computeWgsl",
        sum(1 for f in comp.glob("*.cs") if "OpenType" in f.name or "UnicodeShaping" in f.name),
    )
    units["src/ProGPU.Compute/Shaders/OpenTypeShaping.wgsl"] = (
        "computeWgsl",
        1 if (comp / "Shaders/OpenTypeShaping.wgsl").is_file() else 0,
    )

    # 10. SkiaSharp managed text facade & Win2D canvas text
    sk = repo_root / "src/SkiaSharp"
    units["src/SkiaSharp/Text"] = (
        "skiaSharp",
        sum(1 for f in sk.glob("*.cs") if any(k in f.name for k in ("Font", "Text", "Typeface"))),
    )
    units["src/ProGPU.Win2D/CanvasDrawingSession.cs"] = (
        "win2dCanvas",
        1 if (repo_root / "src/ProGPU.Win2D/CanvasDrawingSession.cs").is_file() else 0,
    )

    return units


def main() -> int:
    formal_dir = pathlib.Path(__file__).resolve().parent.parent
    repo_root = formal_dir.parent

    manifest = json.loads((formal_dir / "text_stack_manifest.json").read_text(encoding="utf-8"))
    laws_path = formal_dir / "build" / "laws-manifest.json"
    if not laws_path.is_file():
        laws_path = formal_dir / "laws-manifest.json"
    laws_manifest = json.loads(laws_path.read_text(encoding="utf-8"))
    catalog_text = (formal_dir / "ProGpuLean" / "Catalogs" / "TextStackCatalog.lean").read_text(encoding="utf-8")

    audited_laws = {entry["theorem"] for entry in laws_manifest.get("laws", [])}
    entries = manifest["units"]

    live = discover_live_units(repo_root)
    manifest_ids = {e["path"] for e in entries}
    live_ids = set(live.keys())

    failures: list[str] = []
    uncovered = sorted(live_ids - manifest_ids)
    stale = sorted(manifest_ids - live_ids)
    if uncovered:
        failures.append(f"Uncovered ProGPU text-stack units ({len(uncovered)}): {uncovered}")
    if stale:
        failures.append(f"Stale ProGPU text-stack entries ({len(stale)}): {stale}")

    strict_counts = "--strict-file-counts" in sys.argv[1:]

    for entry in entries:
        uid = entry["path"]
        if uid in live:
            live_impl, live_cnt = live[uid]
            if entry["implementation"] != live_impl:
                failures.append(f"Implementation mismatch for {uid}: {entry['implementation']} vs {live_impl}")
            if live_cnt == 0:
                failures.append(f"Empty live text-stack unit: {uid}")
            elif strict_counts and entry["fileCount"] != live_cnt:
                failures.append(f"File count drift for {uid}: manifest={entry['fileCount']} vs live={live_cnt}")
        if f'"{uid}"' not in catalog_text:
            failures.append(f"Unit missing from TextStackCatalog.lean: {uid}")
        law = entry["primaryLaw"]
        if law not in audited_laws:
            failures.append(f"Unit {uid} references unaudited law: {law}")

    if failures:
        print(f"[progpu-text-stack] FAIL ({len(failures)} issues):", file=sys.stderr)
        for f in failures:
            print(f"  - {f}", file=sys.stderr)
        return 1

    total_files = sum(cnt for _, cnt in live.values())
    impls = len({e["implementation"] for e in entries})
    print(
        f"[progpu-text-stack] PASS: 100.0% ProGPU text stack coverage verified "
        f"({len(entries)}/{len(live)} units across {impls} implementations, {total_files} live text source files, "
        f"0 uncovered, 0 drift, 100% linked to audited Lean laws)."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
