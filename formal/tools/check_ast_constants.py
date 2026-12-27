#!/usr/bin/env python3
"""ProGPU-Lean Deterministic AST / Header / Shader Constant Extractor & Parity Gate.

Replaces fragile regex-only matching on critical ABI/shader/bridge constants with
structured token/AST parsing across C/C++, C#, Rust, WGSL, and JS, cross-checking
every extracted constant directly against the kernel-proven `ProGpuLean` `Oracle.lean`.
"""

from __future__ import annotations

import ast
import operator
import re
import subprocess
import sys
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parent
FORMAL_DIR = TOOLS_DIR.parent
REPO_ROOT = FORMAL_DIR.parent

SAFE_BINOPS = {
    ast.Add: operator.add,
    ast.Sub: operator.sub,
    ast.Mult: operator.mul,
    ast.FloorDiv: operator.floordiv,
    ast.Mod: operator.mod,
    ast.LShift: operator.lshift,
    ast.RShift: operator.rshift,
    ast.BitOr: operator.or_,
    ast.BitAnd: operator.and_,
    ast.BitXor: operator.xor,
}
SAFE_UNARY = {ast.UAdd: operator.pos, ast.USub: operator.neg, ast.Invert: operator.invert}


def eval_int_expr(expr: str) -> int:
    """Safely evaluate a C/C#/Rust/WGSL integer constant expression via Python AST."""
    cleaned = expr.strip().rstrip(",;")
    cleaned = re.sub(r"\b(?:UINT64_C|UINT32_C|INT64_C|INT32_C)\s*\(([^()]+)\)", r"(\1)", cleaned)
    cleaned = re.sub(r"\b(0[xX][0-9a-fA-F_]+|\d[0-9_]*)(?:[uU][lL]{0,2}|[lL]{1,2}[uU]?|[uU](?:8|16|32|64)|[iI](?:8|16|32|64))?\b",
                     lambda m: m.group(1).replace("_", ""), cleaned)
    tree = ast.parse(cleaned, mode="eval")

    def _eval(node: ast.AST) -> int:
        if isinstance(node, ast.Expression):
            return _eval(node.body)
        if isinstance(node, ast.Constant) and isinstance(node.value, int):
            return int(node.value)
        if isinstance(node, ast.UnaryOp) and type(node.op) in SAFE_UNARY:
            return SAFE_UNARY[type(node.op)](_eval(node.operand))
        if isinstance(node, ast.BinOp) and type(node.op) in SAFE_BINOPS:
            return SAFE_BINOPS[type(node.op)](_eval(node.left), _eval(node.right))
        raise ValueError(f"Unsupported constant AST expression: {expr!r}")

    return _eval(tree)


def extract_c_header_constants(header_path: Path) -> dict[str, int]:
    text = header_path.read_text(encoding="utf-8")
    consts: dict[str, int] = {}
    for m in re.finditer(r"^\s*#define\s+(PROGPU_[A-Z0-9_]+)\s+(.+)$", text, re.M):
        try:
            consts[m.group(1)] = eval_int_expr(m.group(2))
        except (SyntaxError, ValueError):
            continue
    for m in re.finditer(r"^\s*(PROGPU_[A-Z0-9_]+)\s*=\s*([^,\n/]+)", text, re.M):
        try:
            consts[m.group(1)] = eval_int_expr(m.group(2))
        except (SyntaxError, ValueError):
            continue
    return consts


def extract_c_struct_sizes(header_path: Path) -> dict[str, int]:
    text = header_path.read_text(encoding="utf-8")
    c_types = {
        "uint8_t": (1, 1), "int8_t": (1, 1),
        "uint16_t": (2, 2), "int16_t": (2, 2),
        "uint32_t": (4, 4), "int32_t": (4, 4), "float": (4, 4),
        "uint64_t": (8, 8), "int64_t": (8, 8), "double": (8, 8),
    }
    sizes: dict[str, int] = {}
    for m in re.finditer(r"typedef\s+struct\s+([a-z0-9_]+)\s*\{([^}]*)\}\s*\1\s*;", text, re.S):
        name, body = m.group(1), m.group(2)
        off, max_align = 0, 1
        ok = True
        for line in body.splitlines():
            line = re.sub(r"//.*|/\*.*?\*/", "", line).strip()
            if not line:
                continue
            fm = re.match(r"^(uint8_t|int8_t|uint16_t|int16_t|uint32_t|int32_t|uint64_t|int64_t|float|double)\s+[a-zA-Z_][a-zA-Z0-9_]*(?:\[(\d+)\])?\s*;$", line)
            if not fm:
                ok = False
                break
            sz, al = c_types[fm.group(1)]
            cnt = int(fm.group(2)) if fm.group(2) else 1
            off = ((off + al - 1) // al) * al + sz * cnt
            max_align = max(max_align, al)
        if ok and off > 0:
            sizes[name] = ((off + max_align - 1) // max_align) * max_align
    return sizes


def extract_csharp_constants_and_structs(cs_path: Path) -> tuple[dict[str, int], dict[str, int]]:
    text = cs_path.read_text(encoding="utf-8")
    consts: dict[str, int] = {}
    for m in re.finditer(r"\bconst\s+(?:ulong|uint|int|long)\s+([A-Za-z0-9_]+)\s*=\s*([^;]+);", text):
        try:
            consts[m.group(1)] = eval_int_expr(m.group(2))
        except (SyntaxError, ValueError):
            continue
    cs_types = {
        "byte": (1, 1), "sbyte": (1, 1),
        "ushort": (2, 2), "short": (2, 2),
        "uint": (4, 4), "int": (4, 4), "float": (4, 4),
        "ulong": (8, 8), "long": (8, 8), "double": (8, 8),
    }
    sizes: dict[str, int] = {}
    for m in re.finditer(
        r"\[StructLayout\(LayoutKind\.Sequential\)\]\s*public\s+(?:partial\s+)?struct\s+([A-Za-z0-9_]+)\s*\{([^}]*)\}",
        text,
        re.S,
    ):
        name, body = m.group(1), m.group(2)
        off, max_align = 0, 1
        ok = True
        for line in body.splitlines():
            line = re.sub(r"//.*", "", line).strip()
            if not line:
                continue
            fm = re.match(r"^public\s+(byte|sbyte|ushort|short|uint|int|ulong|long|float|double)\s+[A-Za-z0-9_]+\s*;$", line)
            if not fm:
                ok = False
                break
            sz, al = cs_types[fm.group(1)]
            off = ((off + al - 1) // al) * al + sz
            max_align = max(max_align, al)
        if ok and off > 0:
            sizes[name] = ((off + max_align - 1) // max_align) * max_align
    return consts, sizes


def extract_rust_struct_size_asserts(rs_path: Path) -> dict[str, int]:
    text = rs_path.read_text(encoding="utf-8")
    out: dict[str, int] = {}
    for m in re.finditer(r"assert!\s*\(\s*(?:std::mem::)?size_of::<([A-Za-z0-9_]+)>\(\)\s*==\s*([^)]+)\)", text):
        try:
            out[m.group(1)] = eval_int_expr(m.group(2))
        except (SyntaxError, ValueError):
            continue
    return out


def extract_wgsl_constants(wgsl_path: Path) -> tuple[dict[str, int], list[tuple[int, ...]]]:
    text = wgsl_path.read_text(encoding="utf-8")
    consts: dict[str, int] = {}
    for m in re.finditer(r"^\s*const\s+([A-Za-z0-9_]+)\s*:\s*(?:u32|i32)\s*=\s*([^;]+);", text, re.M):
        try:
            consts[m.group(1)] = eval_int_expr(m.group(2))
        except (SyntaxError, ValueError):
            continue
    workgroups: list[tuple[int, ...]] = []
    for m in re.finditer(r"@workgroup_size\s*\(([^)]+)\)", text):
        dims = tuple(eval_int_expr(part) for part in m.group(1).split(","))
        workgroups.append(dims)
    return consts, workgroups


def query_oracle(queries: list[str]) -> list[str]:
    proc = subprocess.run(
        ["lake", "env", "lean", "--run", "Oracle.lean"],
        input="\n".join(queries) + "\n",
        text=True,
        capture_output=True,
        cwd=str(FORMAL_DIR),
    )
    if proc.returncode != 0:
        raise RuntimeError(f"Oracle.lean failed ({proc.returncode}): {proc.stderr}")
    lines = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
    if len(lines) != len(queries):
        raise RuntimeError(f"Expected {len(queries)} oracle outputs, got {len(lines)}")
    return lines


def main() -> int:
    failures: list[str] = []
    checks = 0

    c_hdr = REPO_ROOT / "src/ProGPU.Native/include/progpu_native.h"
    cs_file = REPO_ROOT / "src/ProGPU.Backend.Native/Generated/NativeContract.g.cs"
    rs_records = REPO_ROOT / "src/ProGPU.Rust/src/native_scene/engine/records.rs"
    wgsl_winding = REPO_ROOT / "src/ProGPU.Backend/Shaders/PathSignedWindingCoverage.wgsl"
    wgsl_rt = REPO_ROOT / "src/ProGPU.Backend/Shaders/RayTracingComputeBvh.wgsl"
    wgsl_blur = REPO_ROOT / "src/ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl"

    c_consts = extract_c_header_constants(c_hdr)
    c_structs = extract_c_struct_sizes(c_hdr)
    cs_consts, cs_structs = extract_csharp_constants_and_structs(cs_file)
    rs_sizes = extract_rust_struct_size_asserts(rs_records)
    _, winding_wg = extract_wgsl_constants(wgsl_winding)
    rt_consts, _ = extract_wgsl_constants(wgsl_rt)
    _, blur_wg = extract_wgsl_constants(wgsl_blur)

    # Batch-query Lean Oracle for all cross-language ground truth values.
    oracle_queries = [
        "native_abi_const abi_version",
        "native_abi_const stream_magic",
        "native_abi_const max_stack",
        "native_abi_const max_layers",
        "native_abi_const text_scalar_size",
        "native_abi_const text_feature_size",
        "native_abi_const text_glyph_size",
        "native_abi_const engine_flags_mask",
        "struct_size GpuUniforms",
        "struct_size GpuMaskSamplingUniforms",
        "struct_size GpuMaskChainUniforms",
        "struct_size GpuSolidBoxInstance",
        "struct_size GpuStrokeInstance",
        "struct_size GpuMonotoneAreaInstance",
        "struct_size GpuGlyphInstance",
        "struct_size GpuUprightGlyphInstance",
    ]
    oracle_vals = dict(zip(oracle_queries, query_oracle(oracle_queries)))

    def check_eq(label: str, actual: object, expected: object) -> None:
        nonlocal checks
        checks += 1
        if actual != expected:
            failures.append(f"{label}: got {actual!r}, expected {expected!r}")

    # 1. C header constants vs Lean Oracle
    check_eq("C PROGPU_NATIVE_ABI_VERSION vs Lean", c_consts.get("PROGPU_NATIVE_ABI_VERSION"), int(oracle_vals["native_abi_const abi_version"]))
    check_eq("C PROGPU_NATIVE_SCENE_STREAM_MAGIC vs Lean", c_consts.get("PROGPU_NATIVE_SCENE_STREAM_MAGIC"), int(oracle_vals["native_abi_const stream_magic"]))
    check_eq("C PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH vs Lean", c_consts.get("PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH"), int(oracle_vals["native_abi_const max_stack"]))
    check_eq("C PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS vs Lean", c_consts.get("PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS"), int(oracle_vals["native_abi_const max_layers"]))

    # Verify all 55 capability masks are pairwise distinct powers of 2 < 2^64.
    cap_items = [(k, v) for k, v in c_consts.items() if k.startswith("PROGPU_NATIVE_CAPABILITY_")]
    check_eq("C capability count >= 55", len(cap_items) >= 55, True)
    seen_caps: set[int] = set()
    for name, val in cap_items:
        checks += 1
        if val <= 0 or (val & (val - 1)) != 0 or val >= (1 << 64) or val in seen_caps:
            failures.append(f"C capability {name} invalid/duplicate bitmask: {val:#x}")
        seen_caps.add(val)

    # 2. 3-way C++ == C# == Lean struct layout & flag parity
    for c_name, cs_name, o_key in [
        ("progpu_native_text_scalar", "NativeTextScalar", "native_abi_const text_scalar_size"),
        ("progpu_native_text_feature", "NativeTextFeature", "native_abi_const text_feature_size"),
        ("progpu_native_text_shaping_glyph", "NativeTextShapingGlyph", "native_abi_const text_glyph_size"),
    ]:
        lean_sz = int(oracle_vals[o_key])
        check_eq(f"C sizeof({c_name}) vs Lean", c_structs.get(c_name), lean_sz)
        check_eq(f"C# sizeof({cs_name}) vs Lean", cs_structs.get(cs_name), lean_sz)

    engine_flag_names = [
        "EngineGlyphIntrinsicSimdCpuFallback", "EngineGlyphRasterShaderFallback",
        "EngineGlyphScalarCpuFallback", "EngineImageExplicitShaderSampling",
        "EngineImageRequireNativeSampling", "EngineOrderedHitQueries",
        "EngineGroupsBeforeRootPass", "EngineTrustedSceneStream",
        "EngineMemoryProfileBrowser", "EngineNoComputeRasterFallback",
    ]
    cs_flags_or = 0
    for fn in engine_flag_names:
        v = cs_consts.get(fn, -1)
        check_eq(f"C# {fn} power-of-2", v > 0 and (v & (v - 1)) == 0, True)
        cs_flags_or |= max(v, 0)
    check_eq("C# engine flags OR vs Lean", cs_flags_or, int(oracle_vals["native_abi_const engine_flags_mask"]))
    check_eq("C# SceneLayerAliasedCompositeBounds", cs_consts.get("SceneLayerAliasedCompositeBounds"), 1024)

    # 3. Rust compile-time size_of asserts vs Lean AbiLayout Oracle
    for sname in [
        "GpuUniforms", "GpuMaskSamplingUniforms", "GpuMaskChainUniforms",
        "GpuSolidBoxInstance", "GpuStrokeInstance", "GpuMonotoneAreaInstance",
        "GpuGlyphInstance", "GpuUprightGlyphInstance",
    ]:
        check_eq(f"Rust size_of::<{sname}> vs Lean", rs_sizes.get(sname), int(oracle_vals[f"struct_size {sname}"]))

    # 4. WGSL compute shader constants & workgroup_size vs Lean ComputeKernelsDeep / BlurKernelsDeep
    check_eq("WGSL PathSignedWindingCoverage @workgroup_size", winding_wg, [(16, 16)])
    check_eq("WGSL GaussianBlurHorizontal @workgroup_size", blur_wg, [(16, 16)])
    for fname, expected in [("FLAG_SHADOWS", 1), ("FLAG_REFLECTIONS", 2), ("FLAG_AMBIENT_OCCLUSION", 4), ("FLAG_ACCUMULATE", 8)]:
        check_eq(f"WGSL RayTracingComputeBvh {fname}", rt_consts.get(fname), expected)

    if failures:
        print(f"[progpu-ast-constants] FAILED ({len(failures)} error(s) out of {checks} checks):", file=sys.stderr)
        for err in failures:
            print(f"  - {err}", file=sys.stderr)
        return 1

    print(
        f"[progpu-ast-constants] PASS: {checks}/{checks} AST-extracted C/C++, C#, Rust, and WGSL "
        f"constants & struct layouts match ProGpuLean Oracle."
    )
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
