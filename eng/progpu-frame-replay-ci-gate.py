#!/usr/bin/env python3
"""Mathematically Grounded Deterministic Frame Capture & Replay CI Gate.

Pairs ProGPU's cross-platform PGFC v1 deterministic frame capture / replay suite
(C#, Rust, C++) with ProGPU's kernel-verified Lean 4 formal proofs for the text
and geometry stacks:

1. Reads Lean 4's audited `laws-manifest.json` (0 sorry, 0 custom axioms) and
   computes canonical FNV-1a 64-bit attestation digests over verified text-stack
   theorems and geometry/scene-replay theorems.
2. Optionally cross-checks Lean 4's live executable `Oracle.lean` against PGFC
   wire layout, timestamp slot allocation, overdraw saturation, and budget math.
3. Generates canonical PGFC v1 archives stamped with those verified Lean 4 proof
   digests from ALL THREE stacks (Rust, C++20, and C#) and asserts bit-for-bit
   binary parity across all three implementations.
4. Verifies deterministic replay passes across timing jitter with formal
   attestation enforced, and verifies fail-closed rejection on proof-digest drift.
5. Emits a Chrome Trace JSON artifact and Markdown summary for CI reporting.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

FNV1A_OFFSET_BASIS = 0xCBF29CE484222325
FNV1A_PRIME = 0x00000100000001B3
MASK64 = 0xFFFFFFFFFFFFFFFF


def fnv1a64(data: bytes, seed: int = FNV1A_OFFSET_BASIS) -> int:
    h = seed
    for b in data:
        h ^= b
        h = (h * FNV1A_PRIME) & MASK64
    return h


def compute_formal_proof_digests(repo_root: Path, run_lean_audit: bool) -> dict:
    formal_dir = repo_root / "formal"
    manifest_candidates = [
        formal_dir / "build" / "laws-manifest.json",
        formal_dir / "laws-manifest.json",
    ]
    manifest_path = next((p for p in manifest_candidates if p.is_file()), None)

    if run_lean_audit or manifest_path is None:
        lake = shutil.which("lake")
        if lake is None:
            raise RuntimeError(
                "laws-manifest.json not found and `lake` is not on PATH; "
                "run `cd formal && lake env lean --run Audit.lean write` first."
            )
        subprocess.run(
            [lake, "env", "lean", "--run", "Audit.lean", "write"],
            cwd=str(formal_dir),
            check=True,
        )
        manifest_path = next((p for p in manifest_candidates if p.is_file()), None)
        if manifest_path is None:
            raise RuntimeError("Audit.lean write succeeded but laws-manifest.json was not produced.")

    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    if manifest.get("sorryCount", 0) != 0:
        raise RuntimeError(f"Lean formal audit reported sorryCount={manifest.get('sorryCount')}")
    if manifest.get("forbiddenAxiomCount", 0) != 0:
        raise RuntimeError(
            f"Lean formal audit reported forbiddenAxiomCount={manifest.get('forbiddenAxiomCount')}"
        )

    laws = manifest.get("laws", [])
    if not isinstance(laws, list) or not laws:
        raise RuntimeError(f"Lean formal audit manifest {manifest_path} contains no audited laws.")
    expected_count = manifest.get("lawCount")
    if expected_count is not None and len(laws) != expected_count:
        raise RuntimeError(
            f"Lean formal audit lawCount mismatch: header={expected_count}, entries={len(laws)}"
        )

    allowed_axioms = {"propext", "Classical.choice", "Quot.sound"}
    text_laws: list[str] = []
    geom_laws: list[str] = []
    interconnected_laws: list[str] = []

    for entry in laws:
        name = str(entry.get("theorem", entry.get("law", entry.get("name", ""))))
        src = str(entry.get("sourceFile", entry.get("file", "")))
        subsystem = str(entry.get("subsystem", entry.get("area", entry.get("category", ""))))
        axioms = entry.get("axioms", [])
        forbidden = [a for a in axioms if a not in allowed_axioms]
        if forbidden:
            raise RuntimeError(f"Forbidden Lean axioms in {name}: {forbidden}")
        if not name:
            continue
        if (
            "TextShapingAtlasRenderPipeline" in name
            or "ProGPUText" in name
            or "ProGPURust.Text" in name
            or "ProGPUNative.Text" in name
            or "text" in subsystem.lower()
            or "text" in src.lower()
        ):
            text_laws.append(f"{name}|{src}")
        if (
            "SceneReplayMaskHitPipeline" in name
            or "ProGPUVector" in name
            or "ProGPUCompute" in name
            or "Geometry" in name
            or "FrameOverdrawAccumulate" in src
            or "geometry" in subsystem.lower()
            or "scene" in subsystem.lower()
        ):
            geom_laws.append(f"{name}|{src}")
        if "FrameCaptureProfilerReplayGate" in name:
            interconnected_laws.append(f"{name}|{src}")

    text_laws.sort()
    geom_laws.sort()
    interconnected_laws.sort()

    if not text_laws or not geom_laws or not interconnected_laws:
        raise RuntimeError(
            f"Expected audited Lean theorems in text ({len(text_laws)}), "
            f"geometry ({len(geom_laws)}), and frame-capture interconnected ({len(interconnected_laws)})."
        )

    text_digest = fnv1a64("\n".join(text_laws + interconnected_laws).encode("utf-8"))
    geom_digest = fnv1a64("\n".join(geom_laws + interconnected_laws).encode("utf-8"))
    # Ensure digests are always non-zero.
    if text_digest == 0:
        text_digest = 1
    if geom_digest == 0:
        geom_digest = 1

    return {
        "manifestPath": str(manifest_path.relative_to(repo_root)),
        "totalAuditedLaws": len(laws),
        "textLawCount": len(text_laws),
        "geometryLawCount": len(geom_laws),
        "interconnectedFrameGateLaws": len(interconnected_laws),
        "textProofDigest": text_digest,
        "geometryProofDigest": geom_digest,
    }


def verify_lean_oracle(repo_root: Path, require_lean: bool) -> bool:
    lake = shutil.which("lake")
    if lake is None:
        if require_lean:
            raise RuntimeError("Lean 4 `lake` binary not found on PATH (--require-lean).")
        return False

    vectors = [
        ("pgfc_total_bytes 2 52 16 256", "664"),
        ("timestamp_pair 0 16", "0 1"),
        ("timestamp_pair 1 16", "2 3"),
        ("timestamp_dur_ns 1000 1150 10 1", "1500"),
        ("overdraw_accum 1 2", "3 2"),
        ("overdraw_accum 200 200", "255 5"),
        ("budget_util_bps 86016 16777216", "51"),
    ]
    payload = "\n".join(q for q, _ in vectors) + "\n"
    proc = subprocess.run(
        [lake, "env", "lean", "--run", "Oracle.lean"],
        input=payload,
        text=True,
        capture_output=True,
        cwd=str(repo_root / "formal"),
        check=True,
    )
    actual = [ln.strip() for ln in proc.stdout.splitlines() if ln.strip()]
    if len(actual) != len(vectors):
        raise RuntimeError(f"Lean Oracle returned {len(actual)} lines, expected {len(vectors)}")
    for (q, exp), got in zip(vectors, actual):
        if got != exp:
            raise RuntimeError(f"Lean Oracle mismatch for {q!r}: expected {exp!r}, got {got!r}")
    return True


def run_gate(args: argparse.Namespace) -> int:
    repo_root = Path(__file__).resolve().parents[1]
    formal_info = compute_formal_proof_digests(repo_root, args.run_lean_audit)
    text_hex = f"0x{formal_info['textProofDigest']:016x}"
    geom_hex = f"0x{formal_info['geometryProofDigest']:016x}"
    oracle_verified = verify_lean_oracle(repo_root, args.require_lean)

    with tempfile.TemporaryDirectory(prefix="progpu_pgfc_gate_") as tmp_dir:
        tmp = Path(tmp_dir)
        rust_pgfc = tmp / "rust.pgfc"
        rust_fast_pgfc = tmp / "rust_fast_replay.pgfc"
        rust_drifted_pgfc = tmp / "rust_drifted_proof.pgfc"
        cpp_pgfc = tmp / "cpp.pgfc"
        csharp_pgfc = tmp / "csharp.pgfc"
        trace_path = Path(args.trace_out) if args.trace_out else (tmp / "trace.json")

        # 1. Rust canonical capture + timing-jittered replay + proof-drifted negative fixture
        subprocess.run(
            [
                "cargo", "run", "--locked", "--quiet", "--example", "frame_replay_gate", "--",
                "emit-canonical", str(rust_pgfc),
                "--text-digest", text_hex,
                "--geom-digest", geom_hex,
                "--trace", str(trace_path),
            ],
            cwd=str(repo_root),
            check=True,
        )
        subprocess.run(
            [
                "cargo", "run", "--locked", "--quiet", "--example", "frame_replay_gate", "--",
                "emit-canonical", str(rust_fast_pgfc),
                "--text-digest", text_hex,
                "--geom-digest", geom_hex,
                "--gpu0-ns", "900",
                "--gpu1-ns", "2800",
            ],
            cwd=str(repo_root),
            check=True,
        )
        drifted_hex = f"0x{(formal_info['textProofDigest'] ^ 0x1):016x}"
        subprocess.run(
            [
                "cargo", "run", "--locked", "--quiet", "--example", "frame_replay_gate", "--",
                "emit-canonical", str(rust_drifted_pgfc),
                "--text-digest", drifted_hex,
                "--geom-digest", geom_hex,
            ],
            cwd=str(repo_root),
            check=True,
        )

        # 2. C++20 canonical capture & unit tests
        cpp_bin = tmp / "progpu_native_frame_profiler_tests"
        cxx = os.environ.get("CXX", "g++")
        subprocess.run(
            [
                cxx, "-std=c++20", "-Wall", "-Wextra", "-Wpedantic", "-Werror",
                "-Isrc/ProGPU.Native/include",
                "-Isrc/ProGPU.Native/src/Backend",
                "src/ProGPU.Native/tests/progpu_native_frame_profiler_tests.cpp",
                "src/ProGPU.Native/src/Backend/progpu_native_frame_profiler.cpp",
                "-o", str(cpp_bin),
            ],
            cwd=str(repo_root),
            check=True,
        )
        subprocess.run([str(cpp_bin)], cwd=str(repo_root), check=True)
        subprocess.run(
            [
                str(cpp_bin), "--emit-canonical", str(cpp_pgfc),
                "--text-digest", text_hex,
                "--geom-digest", geom_hex,
            ],
            cwd=str(repo_root),
            check=True,
        )

        # 3. C# canonical capture & xUnit suite (optional skip only if explicitly requested)
        csharp_checked = False
        if not args.skip_csharp:
            env = os.environ.copy()
            env["PROGPU_PGFC_EMIT_CANONICAL_PATH"] = str(csharp_pgfc)
            env["PROGPU_PGFC_TEXT_DIGEST"] = text_hex
            env["PROGPU_PGFC_GEOM_DIGEST"] = geom_hex
            subprocess.run(
                [
                    "dotnet", "test",
                    "src/ProGPU.Backend.Tests/ProGPU.Backend.Tests.csproj",
                    "-c", "Release",
                    "--filter", "FullyQualifiedName~FrameCaptureProfilerTests",
                ],
                cwd=str(repo_root),
                env=env,
                check=True,
            )
            csharp_checked = True

        # 4. Assert BIT-FOR-BIT THREE-WAY PGFC v1 PARITY (Rust == C++ == C#)
        rust_bytes = rust_pgfc.read_bytes()
        cpp_bytes = cpp_pgfc.read_bytes()
        if rust_bytes != cpp_bytes:
            raise RuntimeError(
                f"PGFC binary drift between Rust ({len(rust_bytes)}B) and C++ ({len(cpp_bytes)}B)!"
            )
        if csharp_checked:
            cs_bytes = csharp_pgfc.read_bytes()
            if rust_bytes != cs_bytes:
                raise RuntimeError(
                    f"PGFC binary drift between Rust ({len(rust_bytes)}B) and C# ({len(cs_bytes)}B)!"
                )

        # 5. Deterministic replay gate: PASS on timing-jittered replay (Rust & C++ verifiers)
        subprocess.run(
            [
                "cargo", "run", "--locked", "--quiet", "--example", "frame_replay_gate", "--",
                "verify-replay", str(cpp_pgfc), str(rust_fast_pgfc), "--require-formal",
            ],
            cwd=str(repo_root),
            check=True,
        )
        subprocess.run(
            [str(cpp_bin), "--verify", str(rust_pgfc), str(rust_fast_pgfc), "--require-formal"],
            cwd=str(repo_root),
            check=True,
        )

        # 6. Fail-closed check: drifted Lean 4 proof digest MUST fail with non-zero exit code!
        neg_rust = subprocess.run(
            [
                "cargo", "run", "--locked", "--quiet", "--example", "frame_replay_gate", "--",
                "verify-replay", str(rust_pgfc), str(rust_drifted_pgfc), "--require-formal",
            ],
            cwd=str(repo_root),
            capture_output=True,
            text=True,
        )
        if neg_rust.returncode == 0:
            raise RuntimeError("Replay gate failed to reject drifted Lean 4 text proof digest (Rust)!")
        neg_cpp = subprocess.run(
            [str(cpp_bin), "--verify", str(rust_pgfc), str(rust_drifted_pgfc), "--require-formal"],
            cwd=str(repo_root),
            capture_output=True,
            text=True,
        )
        if neg_cpp.returncode == 0:
            raise RuntimeError("Replay gate failed to reject drifted Lean 4 text proof digest (C++)!")

        sha256_hex = hashlib.sha256(rust_bytes).hexdigest()
        summary = {
            "status": "PASS",
            "pgfcBytes": len(rust_bytes),
            "pgfcSha256": sha256_hex,
            "threeWayByteExactParity": csharp_checked,
            "cppRustByteExactParity": True,
            "leanOracleVerified": oracle_verified,
            "formalAttestation": {
                "totalAuditedLaws": formal_info["totalAuditedLaws"],
                "textLawCount": formal_info["textLawCount"],
                "geometryLawCount": formal_info["geometryLawCount"],
                "interconnectedFrameGateLaws": formal_info["interconnectedFrameGateLaws"],
                "textProofDigest": text_hex,
                "geometryProofDigest": geom_hex,
            },
            "failClosedProofDriftRejected": True,
        }

        if args.summary_out:
            md = (
                "## ProGPU Deterministic Frame Capture & Formal Replay Gate\n\n"
                f"- **Status**: `PASS`\n"
                f"- **PGFC v1 Canonical Archive**: `{len(rust_bytes)} bytes` (`sha256:{sha256_hex[:16]}...`)\n"
                f"- **Three-Way Parity (C# == C++20 == Rust)**: `{'BIT-EXACT' if csharp_checked else 'C++/Rust BIT-EXACT'}`\n"
                f"- **Lean 4 Audited Laws**: `{formal_info['totalAuditedLaws']}` total "
                f"(`{formal_info['textLawCount']}` text, `{formal_info['geometryLawCount']}` geometry, "
                f"`{formal_info['interconnectedFrameGateLaws']}` interconnected replay gate; `0 sorry`, `0 custom axioms`)\n"
                f"- **Text Proof Digest**: `{text_hex}`\n"
                f"- **Geometry Proof Digest**: `{geom_hex}`\n"
                f"- **Live Lean 4 Oracle Checked**: `{oracle_verified}`\n"
                f"- **Fail-Closed Drift Rejection**: `VERIFIED` (Rust & C++ rejected proof-digest drift)\n"
            )
            Path(args.summary_out).write_text(md, encoding="utf-8")

        print(json.dumps(summary, indent=2))
        return 0


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Run ProGPU's mathematically grounded PGFC v1 frame capture & replay CI gate."
    )
    parser.add_argument(
        "--run-lean-audit",
        action="store_true",
        help="Re-run `lake env lean --run Audit.lean write` before computing digests.",
    )
    parser.add_argument(
        "--require-lean",
        action="store_true",
        help="Fail if Lean 4 `lake` is unavailable for live Oracle verification.",
    )
    parser.add_argument(
        "--skip-csharp",
        action="store_true",
        help="Skip .NET C# archive emission (verify C++ and Rust only).",
    )
    parser.add_argument("--trace-out", help="Optional path to write Chrome Trace JSON.")
    parser.add_argument("--summary-out", help="Optional path to write Markdown CI summary.")
    return run_gate(parser.parse_args())


if __name__ == "__main__":
    sys.exit(main())
