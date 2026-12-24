#!/usr/bin/env python3
"""Formal Proof Naming & Organization Gate (`check_naming_and_organization.py`).

Shared machine-checked standard enforced identically across ProGPU (`ProGpuLean`)
and FerroUI (`FerroLean`). Verifies:

  1. Top-level `formal/` layout & lowercase `snake_case` `formal/tools/` filenames.
  2. Canonical top-level `<Suite>/` directory organization (`Core/`, `Catalogs/`,
     `Registry/`, `Api/`, `Interconnected/`, `Performance/`, and exact codebase-root
     mirrors such as `Src/`, `Bindings/`, `Components/`, `External/`, `Native/`,
     `Eng/`, `Tools/`), with zero stray root `.lean` files.
  3. Strict `PascalCase` filenames, zero historical phase/wave/chronological/ad-hoc
     naming (`Phase*`, `P8`/`P9Files`/`P10Files`/`P12`..`P18`, `Wave*`, `*Fixes`,
     `*Deep`, `*Chunks*`, `Batch*`, `CoverageP*`), and uniform contiguous 2-digit
     sharding (`Part01`..`PartNN`, `NN >= 2`).
  4. Organization-as-files: deterministic 1-to-1 `canonical_unit_dir(unit_path)`
     alignment (zero duplicate directory spellings, single-unit purity per proof
     file, strict line budgets: proofs <= 300L, registry <= 350L, catalogs <= 600L).
  5. Domain-aligned `Registry/` organization (`Registry/<Domain>[PartNN].lean`,
     exact `namespace <Suite>.Registry.<Module>`, `def laws : List LawEntry`,
     domain-bucket purity, full aggregation in `Registry.lean`).
  6. Clean barrel hierarchy & zero orphaned `.lean` files (every file transitively
     imported from `<Suite>.lean`, exact POSIX case parity, root imports only
     top-level category barrels).
  7. Exact namespace-to-module-path alignment (`namespace <Suite>.<ModulePath>`),
     lowercase `snake_case` theorem/lemma names with zero phase/wave tags and zero
     cryptic 6-hex-char hash truncation infixes, and `laws-manifest.json` FQN parity.
  8. Canonical dotted lowercase `snake_case` contract IDs in `formal/contracts.json`
     with zero `p8`/`p9`/`phase*`/`wave*` prefixes or hex hash suffixes.

Usage:
  python3 formal/tools/check_naming_and_organization.py [--repo-root PATH] [--summary]
"""

from __future__ import annotations

import argparse
import json
import os
import pathlib
import re
import subprocess
import sys
from collections import defaultdict

KNOWN_TOKENS: dict[str, str] = {
    "progpu": "ProGPU",
    "ferroui": "FerroUI",
    "ferrodock": "FerroDock",
    "ferroboard": "FerroBoard",
    "ferroribbon": "FerroRibbon",
    "ios": "IOS",
    "capi": "CApi",
    "winui": "WinUI",
    "win32": "Win32",
    "win2d": "Win2D",
    "winrt": "WinRT",
    "direct2d": "Direct2D",
    "directx": "DirectX",
    "opengl": "OpenGL",
    "webgl": "WebGL",
    "dxf": "Dxf",
    "svg": "Svg",
    "pdf": "Pdf",
    "qr": "Qr",
    "mcp": "Mcp",
    "vnc": "Vnc",
    "x11": "X11",
    "dx12": "Dx12",
    "v11": "V11",
    "rsx": "Rsx",
    "xaml": "Xaml",
    "xamlx": "XamlX",
    "di": "Di",
    "macos": "MacOS",
    "osx": "OSX",
    "wpe": "Wpe",
    "ui": "UI",
    "media3d": "Media3D",
    "mesh3d": "Mesh3D",
    "rendering3d": "Rendering3D",
    "reactiveui": "ReactiveUI",
    "treedatagrid": "TreeDataGrid",
    "textmate": "TextMate",
    "harfbuzz": "HarfBuzz",
    "skia": "Skia",
    "skiasharp": "SkiaSharp",
    "microcom": "MicroCom",
    "pdfium": "Pdfium",
    "protranslate": "ProTranslate",
    "freetype": "FreeType",
    "raytracing": "RayTracing",
    "npm": "Npm",
    "llvm": "Llvm",
    "silknet": "SilkNet",
    "uno": "Uno",
    "vello": "Vello",
    "quartz": "Quartz",
    "wayland": "Wayland",
    "headless": "Headless",
    "browser": "Browser",
    "vulkan": "Vulkan",
    "android": "Android",
    "linux": "Linux",
    "windows": "Windows",
    "apple": "Apple",
    "interop": "Interop",
    "osprey": "Osprey",
}

UNIVERSAL_TOP_DIRS = {
    "Core",
    "Catalogs",
    "Registry",
    "Api",
    "Interconnected",
    "Performance",
}
ALLOWED_CODEBASE_TOP_DIRS = {
    "Src",
    "Bindings",
    "Components",
    "External",
    "Native",
    "Eng",
    "Tools",
}
CROSS_CUTTING_REGISTRY_DOMAINS = {
    "Api",
    "Catalogs",
    "Interconnected",
    "Performance",
    "Tooling",
}
REQUIRED_CATALOG_FILES = {
    "CodebaseCatalog.lean",
    "ShaderCatalog.lean",
    "TextStackCatalog.lean",
}

ALLOWED_FORMAL_ROOT_FILES_BASE = {
    ".gitignore",
    "lean-toolchain",
    "lakefile.toml",
    "lake-manifest.json",
    "Audit.lean",
    "ExportConformance.lean",
    "Oracle.lean",
    "README.md",
    "PROOF_GATE.md",
    "codebase_manifest.json",
    "conformance_vectors.json",
    "contracts.json",
    "proof_attestations.json",
    "shader_manifest.json",
    "text_stack_manifest.json",
}
ALLOWED_FORMAL_ROOT_DIRS_EXTRA = {"tools", "build", ".lake"}

TOOL_FILE_RE = re.compile(r"^[a-z][a-z0-9_]*\.(py|mjs)$")
PASCAL_SEGMENT_RE = re.compile(r"^[A-Z][A-Za-z0-9]*$")
SNAKE_THEOREM_RE = re.compile(r"^[a-z][a-z0-9_]*$")
CONTRACT_ID_RE = re.compile(r"^[a-z][a-z0-9_]*(\.[a-z][a-z0-9_]*){1,3}$")

FORBIDDEN_PATH_PATTERNS: list[tuple[re.Pattern[str], str]] = [
    (re.compile(r"Phase\d+"), "chronological Phase<N> tag"),
    (re.compile(r"P(?:[89]|[1-9]\d+)(?:Files|Part|[A-Z0-9]|$)"), "chronological P<N> phase tag"),
    (re.compile(r"Wave\d+"), "chronological Wave<N> tag"),
    (re.compile(r"(?<=[a-z0-9])Fixes$"), "ad-hoc 'Fixes' suffix"),
    (re.compile(r"(?<=[a-z0-9])Deep$"), "ad-hoc 'Deep' suffix"),
    (re.compile(r"Chunks\d*$"), "legacy 'Chunks' suffix (use Part01..PartNN)"),
    (re.compile(r"^Batch\d+$"), "legacy 'Batch<N>' barrel name"),
    (re.compile(r"^CoverageP\d+$"), "legacy 'CoverageP<N>' barrel name"),
    (re.compile(r"^Part\d+$"), "bare 'Part<N>' stem without topic name"),
    (re.compile(r"(?:^|[a-z])(?:Tmp|Temp|Misc|Draft|Old|Legacy)(?:[A-Z0-9]|$)"), "temporary/legacy token"),
]
UNPADDED_SHARD_PATTERNS: list[tuple[re.Pattern[str], str]] = [
    (re.compile(r"Part[1-9]$"), "unpadded single-digit PartN (use 2-digit Part01..PartNN)"),
    (re.compile(r"Files\d+$"), "numeric FilesN shard (use FilesPart01..FilesPartNN)"),
]
PART_SHARD_RE = re.compile(r"^(.+)Part(\d{2})$")

FORBIDDEN_THEOREM_TOKEN_RE = re.compile(
    r"(?:^|_)(?:phase\d+|p(?:[89]|[1-9]\d+)|wave\d+|w2|pr\d+|issue\d+)(?:_|$)"
)
FORBIDDEN_CONTRACT_SEG_RE = re.compile(
    r"^(?:p(?:[89]|[1-9]\d+)[a-z]?|phase\d+|wave\d+|w2)$"
)
HEX6_ENGLISH_WHITELIST = {
    "facade",
    "decade",
    "accede",
    "beaded",
    "dabbed",
    "efface",
    "faded",
    "seeded",
    "bedded",
    "cabbed",
    "deface",
}

LEAN_IMPORT_RE = re.compile(r"^\s*import\s+([A-Za-z0-9_.]+)", re.M)
LEAN_NS_OPEN_RE = re.compile(r"^(\s*)namespace\s+([A-Za-z0-9_.]+)\s*$")
LEAN_NS_END_RE = re.compile(r"^(\s*)end\s+([A-Za-z0-9_.]+)\s*$")
LEAN_THEOREM_RE = re.compile(r"^\s*(?:private\s+|protected\s+)?(?:theorem|lemma)\s+([^\s(:{\[]+)", re.M)
LEAN_DECL_RE = re.compile(
    r"^\s*(?:private\s+|protected\s+|noncomputable\s+|partial\s+)?(?:theorem|lemma|def|abbrev|structure|inductive|class|instance|axiom|opaque)\b",
    re.M,
)


def norm(path: str) -> str:
    return path.replace("\\", "/").lstrip("./").rstrip("/")


def segment_to_pascal(seg: str) -> str:
    """Convert one repository filesystem directory/file segment into a single PascalCase Lean identifier."""
    tokens = [t for t in re.split(r"[.\-_]+", seg) if t]
    parts: list[str] = []
    for tok in tokens:
        low = tok.lower()
        if low in KNOWN_TOKENS:
            parts.append(KNOWN_TOKENS[low])
        elif tok[0].isupper():
            parts.append(tok)
        else:
            parts.append(tok[0].upper() + tok[1:])
    return "".join(parts)


def domain_to_pascal(domain: str) -> str:
    """Convert a camelCase `codebase_manifest.json` domain into canonical PascalCase."""
    if not domain:
        return ""
    if domain.lower() == "winuiframework":
        return "WinUIFramework"
    s = domain[0].upper() + domain[1:]
    s = re.sub(r"Winui", "WinUI", s)
    s = re.sub(r"Progpu", "ProGPU", s)
    s = re.sub(r"Ferroui", "FerroUI", s)
    return s


def canonical_unit_dir(unit_path: str) -> str:
    """Deterministic 1-to-1 bijection mapping a `codebase_manifest.json` unit path to its canonical Lean directory."""
    raw = norm(unit_path).split("/")
    out = [segment_to_pascal(raw[0])]
    for i, seg in enumerate(raw[1:], start=1):
        if seg == "src":
            if i == len(raw) - 1:
                out.append("Root")
            continue
        out.append(segment_to_pascal(seg))
    return "/".join(out)


def detect_suite(formal_dir: pathlib.Path) -> str:
    for cand in ("ProGpuLean", "FerroLean"):
        if (formal_dir / f"{cand}.lean").is_file() or (formal_dir / cand).is_dir():
            return cand
    for lf in sorted(formal_dir.glob("*.lean")):
        if lf.stem not in {"Audit", "ExportConformance", "Oracle"} and (formal_dir / lf.stem).is_dir():
            return lf.stem
    raise RuntimeError(f"Unable to detect Lean suite root under {formal_dir}")


def strip_lean_comments_and_strings(text: str) -> str:
    """Strip `--` line comments and nested `/- ... -/` block comments while preserving line structure."""
    out: list[str] = []
    i = 0
    n = len(text)
    block_depth = 0
    in_str = False
    while i < n:
        ch = text[i]
        nxt = text[i + 1] if i + 1 < n else ""
        if block_depth > 0:
            if ch == "/" and nxt == "-":
                block_depth += 1
                out.append("  ")
                i += 2
            elif ch == "-" and nxt == "/":
                block_depth -= 1
                out.append("  ")
                i += 2
            elif ch == "\n":
                out.append("\n")
                i += 1
            else:
                out.append(" ")
                i += 1
            continue
        if in_str:
            if ch == "\\" and i + 1 < n:
                out.append("  ")
                i += 2
            elif ch == '"':
                in_str = False
                out.append('"')
                i += 1
            elif ch == "\n":
                out.append("\n")
                i += 1
            else:
                out.append(" ")
                i += 1
            continue
        if ch == "/" and nxt == "-":
            block_depth = 1
            out.append("  ")
            i += 2
        elif ch == "-" and nxt == "-":
            while i < n and text[i] != "\n":
                out.append(" ")
                i += 1
        elif ch == "'" and not (i > 0 and (text[i - 1].isalnum() or text[i - 1] in "_'")):
            if nxt == "\\" and i + 3 < n and text[i + 3] == "'":
                out.append("    ")
                i += 4
            elif i + 2 < n and nxt not in ("'", "\n", "\r") and text[i + 2] == "'":
                out.append("   ")
                i += 3
            else:
                out.append(ch)
                i += 1
        elif ch == '"':
            in_str = True
            out.append('"')
            i += 1
        else:
            out.append(ch)
            i += 1
    return "".join(out)


def has_hex6_hash_token(ident: str) -> str | None:
    for tok in ident.split("_"):
        if len(tok) == 6 and all(c in "0123456789abcdef" for c in tok):
            if tok not in HEX6_ENGLISH_WHITELIST:
                return tok
    return None


def is_pure_barrel(clean_text: str) -> bool:
    for ln in clean_text.splitlines():
        s = ln.strip()
        if not s:
            continue
        if s.startswith("import "):
            continue
        return False
    return True


def expected_registry_domain(
    law: dict,
    unit_domain_pascal: dict[str, str],
    units_desc: list[str],
) -> str:
    lean_file = norm(law.get("leanFile", ""))
    parts = lean_file.split("/")
    # formal/<Suite>/<TopDir>/...
    top_dir = parts[2] if len(parts) >= 3 else ""
    if top_dir == "Api":
        return "Api"
    if top_dir == "Interconnected":
        return "Interconnected"
    if top_dir == "Performance":
        return "Performance"
    if top_dir == "Catalogs":
        return "Catalogs"
    sf = norm(law.get("sourceFile", ""))
    for u in units_desc:
        if sf == u or sf.startswith(u + "/"):
            return unit_domain_pascal[u]
    return "Tooling"


def audit_naming_and_organization(
    repo_root: pathlib.Path,
    max_proof_lines: int = 300,
    max_registry_lines: int = 350,
    max_catalog_lines: int = 600,
    require_laws_manifest: bool = False,
) -> dict:
    formal_dir = repo_root / "formal"
    suite = detect_suite(formal_dir)
    suite_dir = formal_dir / suite

    errors: list[str] = []
    stats: dict[str, int] = {
        "leanFiles": 0,
        "proofFiles": 0,
        "registryFiles": 0,
        "catalogFiles": 0,
        "coreFiles": 0,
        "barrelFiles": 0,
        "theorems": 0,
        "registeredLaws": 0,
        "contracts": 0,
        "units": 0,
    }

    # --- 1. Top-level formal/ layout & formal/tools/ naming ---
    allowed_root_files = ALLOWED_FORMAL_ROOT_FILES_BASE | {f"{suite}.lean"}
    allowed_root_dirs = ALLOWED_FORMAL_ROOT_DIRS_EXTRA | {suite}
    for entry in sorted(formal_dir.iterdir()):
        if entry.is_dir():
            if entry.name not in allowed_root_dirs:
                errors.append(f"[layout] Unexpected directory in formal/: formal/{entry.name}/")
        elif entry.is_file():
            if entry.name not in allowed_root_files:
                errors.append(f"[layout] Unexpected file in formal/: formal/{entry.name}")

    tools_dir = formal_dir / "tools"
    if tools_dir.is_dir():
        for entry in sorted(tools_dir.iterdir()):
            if entry.name == "__pycache__":
                continue
            if entry.is_dir():
                errors.append(f"[tools] Unexpected subdirectory in formal/tools/: {entry.name}/")
            elif not TOOL_FILE_RE.fullmatch(entry.name):
                errors.append(
                    f"[tools] Tool filename must be lowercase snake_case (.py/.mjs): formal/tools/{entry.name}"
                )

    # --- Load codebase_manifest.json ---
    cm_path = formal_dir / "codebase_manifest.json"
    if not cm_path.is_file():
        errors.append("[manifest] Missing formal/codebase_manifest.json")
        return {"suite": suite, "stats": stats, "errors": errors}
    cm = json.loads(cm_path.read_text(encoding="utf-8"))
    units = cm.get("units", [])
    stats["units"] = len(units)
    units_desc = sorted({norm(u["path"]) for u in units}, key=lambda s: (-len(s), s))
    unit_domain_pascal = {norm(u["path"]): domain_to_pascal(u["domain"]) for u in units}
    canonical_dir_by_unit = {norm(u["path"]): canonical_unit_dir(u["path"]) for u in units}
    units_by_canonical_dir: dict[str, list[str]] = defaultdict(list)
    for up, cd in canonical_dir_by_unit.items():
        units_by_canonical_dir[cd].append(up)
    for cd, ups in sorted(units_by_canonical_dir.items()):
        if len(ups) > 1:
            errors.append(f"[org] Canonical unit dir collision '{cd}' for units: {ups}")
    canonical_dirs_desc = sorted(canonical_dir_by_unit.values(), key=lambda s: (-len(s), s))

    def owner_of_source(sf: str) -> str | None:
        rp = norm(sf)
        for u in units_desc:
            if rp == u or rp.startswith(u + "/"):
                return u
        return None

    # --- Load laws-manifest.json (built by Audit.lean) if available ---
    laws_path = formal_dir / "build" / "laws-manifest.json"
    if not laws_path.is_file():
        laws_path = formal_dir / "laws-manifest.json"
    laws: list[dict] = []
    if laws_path.is_file():
        laws = json.loads(laws_path.read_text(encoding="utf-8")).get("laws", [])
    elif require_laws_manifest:
        errors.append("[manifest] Missing audited formal/build/laws-manifest.json (run Audit.lean write first)")
    stats["registeredLaws"] = len(laws)
    laws_by_lean_file: dict[str, list[dict]] = defaultdict(list)
    registered_law_names: set[str] = set()
    for law in laws:
        lf = norm(law.get("leanFile", ""))
        if lf:
            laws_by_lean_file[lf].append(law)
        tn = law.get("theorem", "")
        if tn:
            registered_law_names.add(tn)

    # --- Collect exact case-sensitive .lean files under formal/<Suite>/ ---
    exact_suite_files: dict[str, pathlib.Path] = {}
    for dirpath, _dirnames, filenames in os.walk(suite_dir):
        dp = pathlib.Path(dirpath)
        for fn in sorted(filenames):
            if fn.endswith(".lean"):
                full = dp / fn
                rel_suite = full.relative_to(suite_dir).as_posix()
                exact_suite_files[rel_suite] = full
    stats["leanFiles"] = len(exact_suite_files)

    # --- 2. Canonical top-level <Suite>/ directory organization ---
    present_top_dirs: set[str] = set()
    for child in sorted(suite_dir.iterdir()):
        if child.is_dir():
            present_top_dirs.add(child.name)
            if child.name not in (UNIVERSAL_TOP_DIRS | ALLOWED_CODEBASE_TOP_DIRS):
                errors.append(
                    f"[org] Unrecognized top-level directory formal/{suite}/{child.name}/ "
                    f"(allowed: {sorted(UNIVERSAL_TOP_DIRS | ALLOWED_CODEBASE_TOP_DIRS)})"
                )
    for child in sorted(suite_dir.iterdir()):
        if child.is_file() and child.suffix == ".lean":
            if child.stem not in present_top_dirs:
                errors.append(
                    f"[org] Stray root Lean file formal/{suite}/{child.name}: "
                    f"only <Category>.lean barrels for existing top-level directories are permitted"
                )

    catalogs_dir = suite_dir / "Catalogs"
    if catalogs_dir.is_dir():
        present_catalogs = {p.name for p in catalogs_dir.glob("*.lean")}
        for req in sorted(REQUIRED_CATALOG_FILES):
            if req not in present_catalogs:
                errors.append(f"[org] Missing required catalog file: formal/{suite}/Catalogs/{req}")
    else:
        errors.append(f"[org] Missing required directory: formal/{suite}/Catalogs/")

    core_dir = suite_dir / "Core"
    if core_dir.is_dir():
        if not (core_dir / "LawEntry.lean").is_file():
            errors.append(f"[org] Missing required file: formal/{suite}/Core/LawEntry.lean")
        for child in sorted(core_dir.iterdir()):
            if child.is_file() and child.name not in {"LawEntry.lean", "Models.lean"}:
                errors.append(
                    f"[org] Unexpected file directly under Core/: formal/{suite}/Core/{child.name} "
                    "(shared models belong in Core/Models/)"
                )
            elif child.is_dir() and child.name != "Models":
                errors.append(f"[org] Unexpected subdirectory under Core/: formal/{suite}/Core/{child.name}/")
    else:
        errors.append(f"[org] Missing required directory: formal/{suite}/Core/")

    # --- 3, 4, 5, 7. Per-file naming, sharding, organization, namespace & theorem audit ---
    allowed_registry_domains = set(unit_domain_pascal.values()) | CROSS_CUTTING_REGISTRY_DOMAINS
    shards_by_dir_and_base: dict[tuple[str, str], list[int]] = defaultdict(list)
    non_barrel_stems_by_dir: dict[str, set[str]] = defaultdict(set)
    imports_by_module: dict[str, list[str]] = {}
    registry_modules_found: set[str] = set()

    for rel_suite, full_path in sorted(exact_suite_files.items()):
        rel_repo = f"formal/{suite}/{rel_suite}"
        parts = rel_suite[:-5].split("/")
        top = parts[0]
        stem = parts[-1]
        parent_rel = "/".join(parts[:-1])
        module_name = f"{suite}." + ".".join(parts)

        # 3a. Strict PascalCase & forbidden path patterns on every segment
        for seg in parts:
            if not PASCAL_SEGMENT_RE.fullmatch(seg):
                errors.append(f"[filename] Segment '{seg}' in {rel_repo} must be strict PascalCase")
            for pat, reason in FORBIDDEN_PATH_PATTERNS:
                if pat.search(seg):
                    errors.append(f"[filename] Forbidden {reason} in '{seg}' ({rel_repo})")
            for pat, reason in UNPADDED_SHARD_PATTERNS:
                if pat.search(seg):
                    errors.append(f"[filename] {reason} in '{seg}' ({rel_repo})")

        raw_text = full_path.read_text(encoding="utf-8", errors="ignore")
        line_count = len(raw_text.splitlines())
        clean_text = strip_lean_comments_and_strings(raw_text)
        imports = [m.group(1) for m in LEAN_IMPORT_RE.finditer(clean_text)]
        imports_by_module[module_name] = imports

        # Case-sensitive import check
        for imp in imports:
            if imp.startswith(f"{suite}."):
                imp_rel = imp[len(suite) + 1 :].replace(".", "/") + ".lean"
                if imp_rel not in exact_suite_files:
                    errors.append(f"[imports] Broken or wrong-case import `{imp}` in {rel_repo}")

        is_dir_barrel = (full_path.parent / stem).is_dir() and rel_suite != "Registry.lean"
        pure_barrel = is_pure_barrel(clean_text)

        if is_dir_barrel:
            stats["barrelFiles"] += 1
            if not pure_barrel:
                errors.append(
                    f"[barrel] Directory barrel {rel_repo} must contain only imports and comments (no declarations)"
                )
            continue

        if pure_barrel and rel_suite != "Registry.lean":
            # A pure barrel file without a matching directory is suspicious unless it is a root/group barrel
            stats["barrelFiles"] += 1
            if not (full_path.parent / stem).is_dir():
                errors.append(
                    f"[barrel] Pure import barrel {rel_repo} has no matching subdirectory {parent_rel}/{stem}/"
                )
            continue

        # Track non-barrel stems & PartNN shards
        non_barrel_stems_by_dir[parent_rel].add(stem)
        sm = PART_SHARD_RE.fullmatch(stem)
        if sm:
            shards_by_dir_and_base[(parent_rel, sm.group(1))].append(int(sm.group(2)))

        # Classify non-barrel file
        if rel_suite == "Registry.lean":
            stats["registryFiles"] += 1
            # Validate Registry.lean namespace & imports
            ns_opens = [m.group(2) for ln in clean_text.splitlines() if (m := LEAN_NS_OPEN_RE.match(ln))]
            if ns_opens != [f"{suite}.Registry"]:
                errors.append(f"[namespace] {rel_repo} must declare single namespace `{suite}.Registry`, got {ns_opens}")
            continue

        if top == "Registry":
            stats["registryFiles"] += 1
            registry_modules_found.add(module_name)
            if len(parts) != 2:
                errors.append(f"[registry] Registry file must live directly under Registry/: {rel_repo}")
            if line_count > max_registry_lines:
                errors.append(f"[budget] Registry file {rel_repo} has {line_count} lines (max {max_registry_lines})")
            dom_base = sm.group(1) if sm else stem
            if dom_base not in allowed_registry_domains:
                errors.append(
                    f"[registry] Registry file {rel_repo} domain '{dom_base}' not in canonical domains: "
                    f"{sorted(allowed_registry_domains)}"
                )
            ns_opens = [m.group(2) for ln in clean_text.splitlines() if (m := LEAN_NS_OPEN_RE.match(ln))]
            ns_ends = [m.group(2) for ln in clean_text.splitlines() if (m := LEAN_NS_END_RE.match(ln))]
            if ns_opens != [module_name] or ns_ends != [module_name]:
                errors.append(
                    f"[namespace] {rel_repo} must declare exact single `namespace {module_name}` / `end {module_name}` "
                    f"(got opens={ns_opens}, ends={ns_ends})"
                )
            if not re.search(r"^\s*def\s+laws\s*:\s*List\s+LawEntry\s*:=", clean_text, re.M):
                errors.append(f"[registry] {rel_repo} must define `def laws : List LawEntry := ...`")
            # Check domain-bucket purity for every registered theorem in this registry file
            if laws_by_lean_file:
                law_by_thm = {l["theorem"]: l for l in laws}
                reg_thms = re.findall(r'theoremName\s*:=\s*"([^"]+)"', raw_text) + re.findall(
                    r'LawEntry\.mk\s+"([^"]+)"', raw_text
                )
                for rtn in reg_thms:
                    linfo = law_by_thm.get(rtn)
                    if linfo:
                        exp_dom = expected_registry_domain(linfo, unit_domain_pascal, units_desc)
                        if exp_dom != dom_base:
                            errors.append(
                                f"[registry] Law '{rtn}' in {rel_repo} belongs to domain '{exp_dom}', not '{dom_base}'"
                            )
            continue

        if top == "Catalogs":
            stats["catalogFiles"] += 1
            if line_count > max_catalog_lines:
                errors.append(f"[budget] Catalog file {rel_repo} has {line_count} lines (max {max_catalog_lines})")
        elif top == "Core":
            stats["coreFiles"] += 1
        else:
            stats["proofFiles"] += 1
            if line_count > max_proof_lines:
                errors.append(f"[budget] Proof file {rel_repo} has {line_count} lines (max {max_proof_lines})")

        # 7a. Exact namespace-to-path alignment
        ns_stack: list[str] = []
        top_level_opens: list[str] = []
        nested_opens: list[str] = []
        unmatched_end = False
        for ln in clean_text.splitlines():
            mo = LEAN_NS_OPEN_RE.match(ln)
            if mo:
                ns = mo.group(2)
                if not ns_stack:
                    top_level_opens.append(ns)
                else:
                    nested_opens.append(ns)
                ns_stack.append(ns)
                continue
            me = LEAN_NS_END_RE.match(ln)
            if me:
                ns = me.group(2)
                if ns_stack and ns_stack[-1] == ns:
                    ns_stack.pop()
                else:
                    unmatched_end = True
        if top_level_opens != [module_name] or ns_stack or unmatched_end:
            errors.append(
                f"[namespace] {rel_repo} must have exact single outer `namespace {module_name}` / `end {module_name}` "
                f"(got outer={top_level_opens}, unclosed={ns_stack}, unmatched_end={unmatched_end})"
            )
        if nested_opens and not rel_suite.startswith("Core/Models/"):
            errors.append(
                f"[namespace] Nested namespaces {nested_opens} are permitted only inside Core/Models/ (found in {rel_repo})"
            )

        # 7b. Theorem / lemma naming rules
        file_thms = [m.group(1) for m in LEAN_THEOREM_RE.finditer(clean_text)]
        stats["theorems"] += len(file_thms)
        if top not in {"Core", "Catalogs"} and len(file_thms) == 0:
            errors.append(f"[proof] Proof file {rel_repo} declares 0 theorems/lemmas")
        for tname in file_thms:
            if not SNAKE_THEOREM_RE.fullmatch(tname):
                errors.append(
                    f"[proof-name] Theorem `{tname}` in {rel_repo} must be lowercase snake_case (`^[a-z][a-z0-9_]*$`)"
                )
            if FORBIDDEN_THEOREM_TOKEN_RE.search(tname):
                errors.append(
                    f"[proof-name] Theorem `{tname}` in {rel_repo} contains forbidden phase/wave/ticket token"
                )
            hx = has_hex6_hash_token(tname)
            if hx:
                errors.append(
                    f"[proof-name] Theorem `{tname}` in {rel_repo} contains cryptic 6-hex hash token `_{hx}_`"
                )

        # 4. Organization-as-files check for codebase-mirrored proof trees
        if top in ALLOWED_CODEBASE_TOP_DIRS and laws_by_lean_file:
            anchored_laws = laws_by_lean_file.get(rel_repo, [])
            anchored_units = sorted({owner_of_source(l.get("sourceFile", "")) for l in anchored_laws} - {None})
            if len(anchored_units) > 1:
                errors.append(
                    f"[org] Proof file {rel_repo} anchors multiple units {anchored_units} (must anchor at most 1 unit)"
                )
            elif len(anchored_units) == 1:
                u = anchored_units[0]
                exp_dir = canonical_dir_by_unit[u]
                if not (parent_rel == exp_dir or parent_rel.startswith(exp_dir + "/")):
                    errors.append(
                        f"[org] Proof file {rel_repo} anchors unit '{u}' and must live under "
                        f"formal/{suite}/{exp_dir}/ (currently under formal/{suite}/{parent_rel}/)"
                    )
                else:
                    # Ensure it does not accidentally reside inside a MORE SPECIFIC unit's canonical dir
                    for cand_dir in canonical_dirs_desc:
                        if parent_rel == cand_dir or parent_rel.startswith(cand_dir + "/"):
                            if cand_dir != exp_dir:
                                errors.append(
                                    f"[org] Proof file {rel_repo} anchors '{u}' (expected '{exp_dir}') "
                                    f"but sits inside more-specific unit dir '{cand_dir}'"
                                )
                            break
            elif anchored_laws:
                # Anchors non-unit repo root (e.g., eng/, tools/, bindings/)
                for l in anchored_laws:
                    sf_root = segment_to_pascal(norm(l.get("sourceFile", "")).split("/")[0])
                    if sf_root != top:
                        errors.append(
                            f"[org] Proof file {rel_repo} anchors '{l.get('sourceFile')}' "
                            f"and must live under formal/{suite}/{sf_root}/"
                        )
                        break

    # --- 3b. Contiguous shard checks (`Part01..PartNN`, NN >= 2, no unsharded duplicate) ---
    for (parent_rel, base), nums in sorted(shards_by_dir_and_base.items()):
        s_nums = sorted(nums)
        expected_nums = list(range(1, len(s_nums) + 1))
        if len(s_nums) < 2:
            errors.append(
                f"[sharding] Lone shard formal/{suite}/{parent_rel}/{base}Part{s_nums[0]:02d}.lean "
                f"(drop Part01 suffix when there is only 1 file)"
            )
        elif s_nums != expected_nums:
            errors.append(
                f"[sharding] Non-contiguous shards for formal/{suite}/{parent_rel}/{base}PartNN.lean: "
                f"found {[f'{n:02d}' for n in s_nums]}, expected {[f'{n:02d}' for n in expected_nums]}"
            )
        if base in non_barrel_stems_by_dir.get(parent_rel, set()):
            errors.append(
                f"[sharding] Unsharded proof file formal/{suite}/{parent_rel}/{base}.lean coexists with "
                f"{base}Part01.lean (either shard all or keep unsharded)"
            )

    # --- 5b. Registry.lean imports & aggregates every Registry/*.lean ---
    reg_root_path = suite_dir / "Registry.lean"
    if reg_root_path.is_file():
        reg_text = strip_lean_comments_and_strings(reg_root_path.read_text(encoding="utf-8", errors="ignore"))
        reg_imports = set(LEAN_IMPORT_RE.findall(reg_text))
        for rm in sorted(registry_modules_found):
            if rm not in reg_imports:
                errors.append(f"[registry] Registry.lean does not import {rm}")
            short = rm.rsplit(".", 1)[-1]
            if f"{short}.laws" not in reg_text:
                errors.append(f"[registry] Registry.lean does not include `{short}.laws` in `allLaws`")
    else:
        errors.append(f"[registry] Missing formal/{suite}/Registry.lean")

    # --- 6. Root <Suite>.lean cleanliness & zero orphaned .lean files ---
    root_lean = formal_dir / f"{suite}.lean"
    if root_lean.is_file():
        root_clean = strip_lean_comments_and_strings(root_lean.read_text(encoding="utf-8", errors="ignore"))
        if not is_pure_barrel(root_clean):
            errors.append(f"[barrel] Root file formal/{suite}.lean must contain only imports and comments")
        root_imports = [m.group(1) for m in LEAN_IMPORT_RE.finditer(root_clean)]
        expected_root_barrels = {f"{suite}.{d}" for d in present_top_dirs}
        for imp in root_imports:
            if imp not in expected_root_barrels:
                errors.append(
                    f"[barrel] Root formal/{suite}.lean must import only top-level category barrels "
                    f"({sorted(expected_root_barrels)}), found `{imp}`"
                )
        for exp in sorted(expected_root_barrels):
            if exp not in root_imports:
                errors.append(f"[barrel] Root formal/{suite}.lean is missing top-level category barrel `{exp}`")

        # Transitive reachability BFS from root <Suite>.lean
        visited: set[str] = set()
        queue = list(root_imports)
        while queue:
            cur = queue.pop()
            if cur in visited:
                continue
            visited.add(cur)
            for nxt in imports_by_module.get(cur, []):
                if nxt.startswith(f"{suite}.") and nxt not in visited:
                    queue.append(nxt)
        all_modules = {f"{suite}." + rel[:-5].replace("/", ".") for rel in exact_suite_files}
        orphans = sorted(all_modules - visited)
        for orph in orphans:
            errors.append(f"[orphan] Unimported Lean module not reachable from formal/{suite}.lean: {orph}")
    else:
        errors.append(f"[layout] Missing root entrypoint formal/{suite}.lean")

    # --- 7c. Audited laws-manifest.json FQN == leanModule.leaf check ---
    for law in laws:
        tn = law.get("theorem", "")
        lmod = law.get("leanModule", "")
        if not tn or not lmod:
            continue
        if not tn.startswith(lmod + ".") or "." in tn[len(lmod) + 1 :]:
            errors.append(
                f"[law-name] Registered law `{tn}` does not match defining module `{lmod}` "
                f"(expected `{lmod}.<theorem_name>`)"
            )
            continue
        leaf = tn[len(lmod) + 1 :]
        if not SNAKE_THEOREM_RE.fullmatch(leaf):
            errors.append(f"[law-name] Registered law leaf `{leaf}` in `{tn}` must be lowercase snake_case")
        if FORBIDDEN_THEOREM_TOKEN_RE.search(leaf):
            errors.append(f"[law-name] Registered law `{tn}` contains forbidden phase/wave/ticket token")
        hx = has_hex6_hash_token(leaf)
        if hx:
            errors.append(f"[law-name] Registered law `{tn}` contains cryptic 6-hex hash token `_{hx}_`")

    # --- 8. contracts.json canonical ID & law_ref conventions ---
    contracts_path = formal_dir / "contracts.json"
    if contracts_path.is_file():
        cdata = json.loads(contracts_path.read_text(encoding="utf-8"))
        clist = cdata.get("contracts", cdata) if isinstance(cdata, dict) else cdata
        stats["contracts"] = len(clist)
        seen_cids: set[str] = set()
        for c in clist:
            cid = c.get("id", "")
            if cid in seen_cids:
                errors.append(f"[contract-id] Duplicate contract id: `{cid}`")
            seen_cids.add(cid)
            if not CONTRACT_ID_RE.fullmatch(cid):
                errors.append(
                    f"[contract-id] Contract id `{cid}` must match dotted lowercase snake_case "
                    f"`^[a-z][a-z0-9_]*(\\.[a-z][a-z0-9_]*){{1,3}}$`"
                )
            else:
                for seg in cid.split("."):
                    if FORBIDDEN_CONTRACT_SEG_RE.fullmatch(seg):
                        errors.append(f"[contract-id] Contract id `{cid}` contains forbidden phase/wave segment `{seg}`")
                    hx = has_hex6_hash_token(seg)
                    if hx:
                        errors.append(f"[contract-id] Contract id `{cid}` contains cryptic 6-hex hash token `_{hx}_`")
            lref = c.get("law") or c.get("law_ref", "")
            if lref:
                if registered_law_names and lref not in registered_law_names:
                    errors.append(f"[contract-ref] Contract `{cid}` references unknown/unregistered law `{lref}`")
                leaf = lref.rsplit(".", 1)[-1]
                if not SNAKE_THEOREM_RE.fullmatch(leaf):
                    errors.append(f"[contract-ref] Contract `{cid}` law `{lref}` leaf is not snake_case")
            elif registered_law_names:
                errors.append(f"[contract-ref] Contract `{cid}` is missing `law` reference")

    # --- 9. Manifest law references (`codebase_manifest.json`, `shader_manifest.json`, `text_stack_manifest.json`) ---
    def check_manifest_law_ref(manifest_name: str, lref: str) -> None:
        if not lref:
            return
        if registered_law_names and lref not in registered_law_names:
            errors.append(f"[manifest-ref] {manifest_name} references unknown/unregistered law `{lref}`")
        segs = lref.split(".")
        if len(segs) < 3 or segs[0] != suite:
            errors.append(f"[manifest-ref] {manifest_name} law `{lref}` must start with `{suite}.<Module>.<law>`")
            return
        for seg in segs[1:-1]:
            for pat, reason in FORBIDDEN_PATH_PATTERNS:
                if pat.search(seg):
                    errors.append(f"[manifest-ref] {manifest_name} law `{lref}` contains forbidden {reason} `{seg}`")
        leaf = segs[-1]
        if not SNAKE_THEOREM_RE.fullmatch(leaf):
            errors.append(f"[manifest-ref] {manifest_name} law `{lref}` leaf `{leaf}` must be snake_case")

    for u in units:
        check_manifest_law_ref("codebase_manifest.json", u.get("primaryLaw", ""))
        for lr in u.get("lawRefs", []):
            check_manifest_law_ref("codebase_manifest.json", lr)
    for mf_name, list_key in (("shader_manifest.json", "shaders"), ("text_stack_manifest.json", "units")):
        mp = formal_dir / mf_name
        if mp.is_file():
            md = json.loads(mp.read_text(encoding="utf-8"))
            for item in md.get(list_key, []):
                for lr in item.get("lawRefs", []) or item.get("law_refs", []) or item.get("laws", []):
                    if isinstance(lr, str):
                        check_manifest_law_ref(mf_name, lr)

    # --- 10. Git index POSIX case parity (catches macOS core.ignorecase drift before Linux CI) ---
    if (repo_root / ".git").exists():
        try:
            tracked = subprocess.check_output(
                ["git", "-C", str(repo_root), "ls-files", f"formal/{suite}"],
                text=True,
                stderr=subprocess.DEVNULL,
            ).splitlines()
        except Exception:
            tracked = []
        disk_rel_by_low = {f"formal/{suite}/{rel}".lower(): f"formal/{suite}/{rel}" for rel in exact_suite_files}
        for t in tracked:
            t_norm = norm(t)
            actual = disk_rel_by_low.get(t_norm.lower())
            if actual and actual != t_norm:
                errors.append(
                    f"[git-case] Git index path `{t_norm}` differs in case from filesystem `{actual}` "
                    f"(run `git rm -r --cached formal/{suite} && git add formal/{suite}`)"
                )

    return {"suite": suite, "stats": stats, "errors": errors}


def main() -> int:
    ap = argparse.ArgumentParser(description="Enforce formal proof naming & organization conventions.")
    ap.add_argument("--repo-root", type=pathlib.Path, default=None, help="Override repository root path")
    ap.add_argument("--max-proof-lines", type=int, default=300)
    ap.add_argument("--max-registry-lines", type=int, default=350)
    ap.add_argument("--max-catalog-lines", type=int, default=600)
    ap.add_argument("--require-laws-manifest", action="store_true", help="Fail if formal/build/laws-manifest.json is absent")
    ap.add_argument("--max-errors", type=int, default=40, help="Max errors to print before truncating")
    ap.add_argument("--json", action="store_true", help="Emit JSON report")
    args = ap.parse_args()

    repo_root = args.repo_root.resolve() if args.repo_root else pathlib.Path(__file__).resolve().parent.parent.parent
    result = audit_naming_and_organization(
        repo_root,
        max_proof_lines=args.max_proof_lines,
        max_registry_lines=args.max_registry_lines,
        max_catalog_lines=args.max_catalog_lines,
        require_laws_manifest=args.require_laws_manifest,
    )
    if args.json:
        print(json.dumps(result, indent=2))
        return 0 if not result["errors"] else 1

    st = result["stats"]
    errs = result["errors"]
    tag = f"[{result['suite'].lower()}-naming]"
    if errs:
        print(f"{tag} FAILED with {len(errs)} naming/organization violation(s):", file=sys.stderr)
        for e in errs[: args.max_errors]:
            print(f"  - {e}", file=sys.stderr)
        if len(errs) > args.max_errors:
            print(f"  ... ({len(errs) - args.max_errors} more violation(s) omitted)", file=sys.stderr)
        return 1

    print(
        f"{tag} PASS: {st['leanFiles']} Lean files ({st['proofFiles']} proofs, {st['registryFiles']} registry, "
        f"{st['catalogFiles']} catalogs, {st['coreFiles']} core, {st['barrelFiles']} barrels), "
        f"{st['theorems']} snake_case theorems, {st['registeredLaws']} module-aligned laws, "
        f"{st['contracts']} canonical contracts, {st['units']} aligned units — 0 naming/organization violations."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
