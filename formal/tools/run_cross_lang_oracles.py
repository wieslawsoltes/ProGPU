#!/usr/bin/env python3
"""ProGPU-Lean Cross-Language Live Oracle Runner (C++20 + Browser/JS + C# ABI).

Compiles and runs live C++20 probes against `src/ProGPU.Native/include/progpu_native.h`
and live Node.js ES module tests against `src/ProGPU.Native/browser/npm/scene.js`,
differential-checking every live output against `lake env lean --run Oracle.lean`.
"""

from __future__ import annotations

import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

TOOLS_DIR = Path(__file__).resolve().parent
FORMAL_DIR = TOOLS_DIR.parent
REPO_ROOT = FORMAL_DIR.parent

CPP_PROBE_SOURCE = r"""
#include <bit>
#include <cmath>
#include <cstdint>
#include <iostream>
#include "progpu_native.h"

static uint16_t cpp_pack_f16(float value) {
    if (!std::isfinite(value)) return 0U;
    const uint32_t bits = std::bit_cast<uint32_t>(value);
    const uint16_t sign = static_cast<uint16_t>((bits >> 16U) & 0x8000U);
    const uint32_t abs_bits = bits & 0x7FFFFFFFU;
    if (abs_bits >= 0x477FF000U) return static_cast<uint16_t>(sign | 0x7BFFU);
    if (abs_bits < 0x38800000U) {
        if (abs_bits < 0x33000000U) return sign;
        const uint32_t exp = abs_bits >> 23U;
        const uint32_t shift = 113U - exp;
        const uint32_t mant = (abs_bits & 0x007FFFFFU) | 0x00800000U;
        const uint32_t round_bit = 1U << (shift + 12U);
        const uint32_t rounded = mant + round_bit - 1U + ((mant >> (shift + 13U)) & 1U);
        return static_cast<uint16_t>(sign | static_cast<uint16_t>(rounded >> (shift + 13U)));
    }
    const uint32_t exp = ((abs_bits >> 23U) - 112U) << 10U;
    const uint32_t mant = abs_bits & 0x007FFFFFU;
    const uint32_t rounded = mant + 0x0FFFU + ((mant >> 13U) & 1U);
    return static_cast<uint16_t>(sign | static_cast<uint16_t>(exp + (rounded >> 13U)));
}

int main() {
    std::cout << "native_abi_const abi_version=" << PROGPU_NATIVE_ABI_VERSION << "\n";
    std::cout << "native_abi_const stream_magic=" << PROGPU_NATIVE_SCENE_STREAM_MAGIC << "\n";
    std::cout << "native_abi_const max_stack=" << PROGPU_NATIVE_SCENE_MAX_STACK_DEPTH << "\n";
    std::cout << "native_abi_const max_layers=" << PROGPU_NATIVE_SCENE_MAX_MATERIALIZED_LAYERS << "\n";
    std::cout << "native_abi_const text_scalar_size=" << sizeof(progpu_native_text_scalar) << "\n";
    std::cout << "native_abi_const text_feature_size=" << sizeof(progpu_native_text_feature) << "\n";
    std::cout << "native_abi_const text_glyph_size=" << sizeof(progpu_native_text_shaping_glyph) << "\n";

    const float floats[] = { 0.0f, -0.0f, 1.0f, 65504.0f, 65520.0f, -65520.0f, 6.103515625e-5f, 5.9604644775e-8f, NAN, INFINITY, -INFINITY };
    for (float f : floats) {
        const uint32_t bits = std::bit_cast<uint32_t>(f);
        std::cout << "ieee_pack_f16 " << bits << "=" << cpp_pack_f16(f) << "\n";
    }
    return 0;
}
"""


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


def run_cpp_oracle() -> int:
    compiler = shutil.which("clang++") or shutil.which("g++") or shutil.which("c++")
    if not compiler:
        raise RuntimeError("No C++20 compiler (clang++/g++/c++) found on PATH")
    include_dir = REPO_ROOT / "src/ProGPU.Native/include"
    with tempfile.TemporaryDirectory(prefix="progpu-cpp-oracle-") as td:
        src = Path(td) / "probe.cpp"
        exe = Path(td) / "probe"
        src.write_text(CPP_PROBE_SOURCE, encoding="utf-8")
        comp = subprocess.run(
            [compiler, "-std=c++20", "-Wall", "-Wextra", "-Werror", f"-I{include_dir}", str(src), "-o", str(exe)],
            capture_output=True,
            text=True,
        )
        if comp.returncode != 0:
            raise RuntimeError(f"C++20 probe compilation failed:\n{comp.stderr}")
        run = subprocess.run([str(exe)], capture_output=True, text=True, check=True)

    pairs: list[tuple[str, str]] = []
    for line in run.stdout.splitlines():
        if "=" in line:
            q, v = line.split("=", 1)
            pairs.append((q.strip(), v.strip()))
    oracle_vals = query_oracle([q for q, _ in pairs])
    for (q, cpp_val), lean_val in zip(pairs, oracle_vals):
        if cpp_val != lean_val:
            raise RuntimeError(f"C++ vs Lean mismatch for {q!r}: C++={cpp_val!r}, Lean={lean_val!r}")
    return len(pairs)


def run_js_oracle() -> None:
    node = shutil.which("node")
    if not node:
        raise RuntimeError("node executable not found on PATH for browser_oracle_test.mjs")
    res = subprocess.run(
        [node, "--test", str(TOOLS_DIR / "browser_oracle_test.mjs")],
        cwd=str(REPO_ROOT),
        capture_output=True,
        text=True,
    )
    if res.returncode != 0:
        raise RuntimeError(f"Browser/JS oracle test failed:\n{res.stdout}\n{res.stderr}")


def main() -> int:
    try:
        cpp_count = run_cpp_oracle()
        run_js_oracle()
    except RuntimeError as exc:
        print(f"[progpu-cross-lang] FAILED: {exc}", file=sys.stderr)
        return 1
    print(f"[progpu-cross-lang] PASS: C++20 ({cpp_count} live ABI/IEEE-754 vectors) + Browser/JS (`scene.js`) match ProGpuLean Oracle.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
