#!/usr/bin/env python3
"""Text quality gate for the native engine.

Subcommands:
  build    Build the corpus renderer out of tree against one engine build
           (its headers decide which optional features the corpus uses).
  render   Run a built renderer: PNG images and manifest.json in a directory.
  compare  Compare two output directories: per image the count of differing
           pixels, the largest channel delta and a diff image. Exits nonzero
           on any difference the allow-list does not name.

See docs/native/text-quality-gate.md.
"""

import argparse
import fnmatch
import json
import os
import re
import struct
import subprocess
import sys
import zlib
from pathlib import Path

REPOSITORY = Path(__file__).resolve().parent.parent
TOOL_SOURCE = REPOSITORY / "src/ProGPU.Native/samples/TextQuality/progpu_native_text_quality.cpp"

# Optional engine features, found by name in the headers of the engine built.
FEATURES = {
    "TQ_HAS_GROUPS": ("progpu_native.h", "progpu_native_engine_apply_group_delta"),
    "TQ_HAS_GROUPS_BEFORE_ROOT": ("progpu_native.h", "PROGPU_NATIVE_ENGINE_GROUPS_BEFORE_ROOT_PASS"),
    "TQ_HAS_GLYPH_KEYS": ("progpu_native_scene_builder.hpp", "add_glyph_keys"),
    "TQ_HAS_RGB_FIR5": ("progpu_native.h", "PROGPU_NATIVE_RGB_GLYPH_FIR5_8X8"),
    "TQ_HAS_TRANSFER_EXPONENT": ("progpu_native.h", "14..78"),
}

LIBRARIES = [
    "libprogpu_native_scene_builder.a",
    "libprogpu_native_text.a",
    "libprogpu_native_hit_testing.a",
    "libprogpu_native_compression.a",
]


def cmake_cache(build_dir):
    values = {}
    for line in (Path(build_dir) / "CMakeCache.txt").read_text().splitlines():
        match = re.match(r"^([A-Za-z0-9_]+):[A-Z]+=(.*)$", line)
        if match:
            values[match.group(1)] = match.group(2)
    return values


def command_build(args):
    build_dir = Path(args.engine_build).resolve()
    cache = cmake_cache(build_dir)
    source = Path(cache["CMAKE_HOME_DIRECTORY"])
    include = source / "include"
    defines = []
    for name, (header, needle) in FEATURES.items():
        enabled = needle in (include / header).read_text(errors="replace")
        defines.append(f"-D{name}={1 if enabled else 0}")
    webgpu_include = cache["PROGPU_NATIVE_WEBGPU_INCLUDE_DIR"]
    webgpu_library = cache["PROGPU_NATIVE_WEBGPU_LIBRARY"]
    shared = build_dir / ("libprogpu_native.dylib" if sys.platform == "darwin" else "libprogpu_native.so")
    output = Path(args.out).resolve() if args.out else build_dir / "progpu_native_text_quality"
    command = [
        os.environ.get("CXX", "clang++"), "-std=c++20", "-O2", "-DNDEBUG",
        f"-I{include}", "-isystem", webgpu_include, *defines,
        str(TOOL_SOURCE), "-o", str(output),
        str(shared), *[str(build_dir / name) for name in LIBRARIES if (build_dir / name).exists()],
        webgpu_library, "-lz", "-lpthread",
        f"-Wl,-rpath,{build_dir}", f"-Wl,-rpath,{Path(webgpu_library).parent}",
    ]
    if sys.platform != "darwin":
        command.insert(command.index(str(shared)), "-Wl,--start-group")
        command.insert(command.index(webgpu_library), "-Wl,--end-group")
    print(" ".join(defines))
    subprocess.run(command, check=True)
    print(f"built {output}")


def command_render(args):
    command = [args.binary, "--fonts", str(Path(args.fonts or REPOSITORY).resolve()), "--out", args.out]
    if args.filter:
        command += ["--filter", args.filter]
    if args.no_shared:
        command.append("--no-shared")
    sys.exit(subprocess.run(command).returncode)


# --- PNG ---------------------------------------------------------------------

def read_png(path):
    data = Path(path).read_bytes()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError(f"{path}: not a PNG")
    offset = 8
    width = height = 0
    idat = bytearray()
    while offset < len(data):
        length, kind = struct.unpack(">I4s", data[offset:offset + 8])
        body = data[offset + 8:offset + 8 + length]
        offset += 12 + length
        if kind == b"IHDR":
            width, height, depth, color = struct.unpack(">IIBB", body[:10])
            if depth != 8 or color != 6:
                raise ValueError(f"{path}: only RGBA8 images are read")
        elif kind == b"IDAT":
            idat += body
        elif kind == b"IEND":
            break
    raw = zlib.decompress(bytes(idat))
    stride = width * 4
    rows = []
    previous = bytearray(stride)
    position = 0
    for _ in range(height):
        kind = raw[position]
        row = bytearray(raw[position + 1:position + 1 + stride])
        position += 1 + stride
        if kind == 1:
            for i in range(4, stride):
                row[i] = (row[i] + row[i - 4]) & 255
        elif kind == 2:
            for i in range(stride):
                row[i] = (row[i] + previous[i]) & 255
        elif kind == 3:
            for i in range(stride):
                left = row[i - 4] if i >= 4 else 0
                row[i] = (row[i] + ((left + previous[i]) >> 1)) & 255
        elif kind == 4:
            for i in range(stride):
                a = row[i - 4] if i >= 4 else 0
                b = previous[i]
                c = previous[i - 4] if i >= 4 else 0
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                row[i] = (row[i] + (a if pa <= pb and pa <= pc else b if pb <= pc else c)) & 255
        rows.append(bytes(row))
        previous = row
    return width, height, rows


def write_png(path, width, height, rows):
    def chunk(kind, body):
        return struct.pack(">I", len(body)) + kind + body + struct.pack(">I", zlib.crc32(kind + body) & 0xFFFFFFFF)

    raw = b"".join(b"\x00" + bytes(row) for row in rows)
    Path(path).parent.mkdir(parents=True, exist_ok=True)
    Path(path).write_bytes(b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 6, 0, 0, 0)) +
                           chunk(b"IDAT", zlib.compress(raw, 6)) + chunk(b"IEND", b""))


# --- compare -------------------------------------------------------------------

def load_allow_list(path):
    entries = []
    if not path:
        return entries
    for number, line in enumerate(Path(path).read_text().splitlines(), 1):
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        parts = line.split(None, 1)
        if len(parts) != 2 or not re.search(r"(#\d+|\b[0-9a-f]{7,40}\b)", parts[1]):
            raise SystemExit(f"{path}:{number}: an entry is '<image pattern> <reason naming the commit or issue>'")
        entries.append((parts[0], parts[1]))
    return entries


def allowed_by(name, entries):
    for pattern, reason in entries:
        if fnmatch.fnmatch(name, pattern):
            return reason
    return None


def compare_image(path_a, path_b, diff_path):
    width_a, height_a, rows_a = read_png(path_a)
    width_b, height_b, rows_b = read_png(path_b)
    if (width_a, height_a) != (width_b, height_b):
        return {"differing": width_a * height_a, "max_delta": 255, "size": f"{width_a}x{height_a} vs {width_b}x{height_b}"}
    differing = 0
    max_delta = 0
    diff_rows = []
    for row_a, row_b in zip(rows_a, rows_b):
        if row_a == row_b:
            diff_rows.append(bytes(_dim(row_a)))
            continue
        out = bytearray(_dim(row_a))
        for x in range(0, len(row_a), 4):
            if row_a[x:x + 4] == row_b[x:x + 4]:
                continue
            delta = max(abs(row_a[x + c] - row_b[x + c]) for c in range(4))
            differing += 1
            max_delta = max(max_delta, delta)
            out[x:x + 4] = bytes((255, max(0, 160 - delta * 4), 0, 255)) if delta else out[x:x + 4]
        diff_rows.append(bytes(out))
    if differing and diff_path:
        write_png(diff_path, width_a, height_a, diff_rows)
    return {"differing": differing, "max_delta": max_delta, "size": f"{width_a}x{height_a}"}


def _dim(row):
    # Unchanged pixels: a faint grey copy of the reference, so the text stays
    # readable under the red differing pixels.
    out = bytearray(len(row))
    for x in range(0, len(row), 4):
        grey = (row[x] * 3 + row[x + 1] * 6 + row[x + 2]) // 10
        value = 200 + grey * 55 // 255
        out[x] = out[x + 1] = out[x + 2] = value
        out[x + 3] = 255
    return out


def command_compare(args):
    dir_a, dir_b = Path(args.a), Path(args.b)
    manifest_a = json.loads((dir_a / "manifest.json").read_text())
    manifest_b = json.loads((dir_b / "manifest.json").read_text())
    images_a = {image["name"]: image for image in manifest_a["images"]}
    images_b = {image["name"]: image for image in manifest_b["images"]}
    allow = load_allow_list(args.allow)
    diff_dir = Path(args.diff_dir) if args.diff_dir else None
    rows = []
    failures = 0
    for name in sorted(images_a):
        if name not in images_b:
            rows.append((name, "missing in B", "", "", ""))
            failures += 1
            continue
        a, b = images_a[name], images_b[name]
        if a["fnv1a"] == b["fnv1a"] and (dir_a / a["file"]).read_bytes() == (dir_b / b["file"]).read_bytes():
            continue
        result = compare_image(dir_a / a["file"], dir_b / b["file"], diff_dir / a["file"] if diff_dir else None)
        if result["differing"] == 0:
            continue
        reason = allowed_by(name, allow)
        status = "allowed" if reason else "DIFFERENT"
        failures += 0 if reason else 1
        rows.append((name, status, str(result["differing"]), str(result["max_delta"]), reason or result["size"]))
    only_b = sorted(set(images_b) - set(images_a))
    # An invariant of B that does not hold fails the gate unless it also fails
    # in A with the same count of differing pixels (a known, unchanged defect).
    known_a = {value["name"]: value for value in manifest_a.get("invariants", []) if not value["equal"]}
    broken = [value for value in manifest_b.get("invariants", []) if not value["equal"]]
    new_broken = [value for value in broken if known_a.get(value["name"], {}).get("differing_pixels") !=
                  value["differing_pixels"]]
    failures += len(new_broken)
    if diff_dir:
        for value in broken:
            stem = value["name"].replace("#", ".")
            actual = dir_b / "invariants" / (stem + ".png")
            reference = dir_b / "invariants" / (stem + ".reference.png")
            if not reference.exists() and value["reference"] in images_b:
                reference = dir_b / images_b[value["reference"]]["file"]
            if reference.exists() and actual.exists():
                compare_image(reference, actual, diff_dir / "invariants" / (stem + ".png"))

    lines = [f"A: {dir_a} ({len(images_a)} images)", f"B: {dir_b} ({len(images_b)} images)", ""]
    if rows:
        lines += ["| Image | Status | Differing pixels | Max channel delta | Note |", "| --- | --- | ---: | ---: | --- |"]
        lines += [f"| {r[0]} | {r[1]} | {r[2]} | {r[3]} | {r[4]} |" for r in rows]
    else:
        lines.append("Every image of A is identical in B.")
    if only_b:
        lines += ["", f"{len(only_b)} images only in B (not compared): " + ", ".join(only_b[:12]) +
                  (" ..." if len(only_b) > 12 else "")]
    checked = len(manifest_b.get("invariants", []))
    lines += ["", f"Invariants of B: {checked - len(broken)} of {checked} hold."]
    for value in broken:
        known = "" if value in new_broken else " (fails the same way in A)"
        lines.append(f"  FAILED {value['name']} vs {value['reference']}: {value['differing_pixels']} pixels{known}")
    report = "\n".join(lines)
    print(report)
    if args.report:
        Path(args.report).write_text(report + "\n")
    sys.exit(1 if failures else 0)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    commands = parser.add_subparsers(dest="command", required=True)
    build = commands.add_parser("build", help="build the renderer against an engine build directory")
    build.add_argument("--engine-build", required=True, help="a configured and built ProGPU.Native build directory")
    build.add_argument("--out", help="output binary (default: inside the engine build directory)")
    build.set_defaults(handler=command_build)
    render = commands.add_parser("render", help="render the corpus")
    render.add_argument("--binary", required=True)
    render.add_argument("--out", required=True)
    render.add_argument("--fonts", help="repository root that holds the fonts (default: this repository)")
    render.add_argument("--filter", help="only images whose name contains this text")
    render.add_argument("--no-shared", action="store_true", help="skip the pass on one shared engine")
    render.set_defaults(handler=command_render)
    compare = commands.add_parser("compare", help="compare two output directories")
    compare.add_argument("a", help="reference output directory")
    compare.add_argument("b", help="candidate output directory")
    compare.add_argument("--allow", help="allow-list of intended changes")
    compare.add_argument("--diff-dir", help="where diff images are written")
    compare.add_argument("--report", help="also write the report to this file")
    compare.set_defaults(handler=command_compare)
    args = parser.parse_args()
    args.handler(args)


if __name__ == "__main__":
    main()
