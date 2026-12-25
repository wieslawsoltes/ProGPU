#!/usr/bin/env python3
"""Dual-oracle VROOOM software Vulkan 1.4.369 profile runner for ProGPU Linux CI.

Validates commit-pinned Google VROOOM ICD artifacts (release and hardened) against
eng/progpu-native-vrooom.version.json and SHA256SUMS, enforces zero weakened
tolerances (#364) and honest software-driver telemetry (conformanceVersion = 0.0.0.0),
and executes ProGPU's Linux Vulkan verification suites under the unified 72.25 MiB
4-worker ci-fast / ci-hardened memory profile.
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import platform
import re
import shutil
import struct
import subprocess
import sys
import time
from pathlib import Path
from typing import Any

ROOT = Path(__file__).resolve().parent
REPO_ROOT = ROOT.parents[2]
PIN_FILE = REPO_ROOT / "eng" / "progpu-native-vrooom.version.json"

ELF_MACHINES = {
    "linux-x64": 62,     # EM_X86_64
    "linux-arm64": 183,  # EM_AARCH64
}

HOST_ARCH_TO_RID = {
    "x86_64": "linux-x64",
    "amd64": "linux-x64",
    "aarch64": "linux-arm64",
    "arm64": "linux-arm64",
}

CI_FAST_ENV = {
    "PROGPU_WGPU_BACKEND": "vulkan",
    "PROGPU_AVALONIA_SHARE_WGPU_DEVICE": "1",
    "PROGPU_SOFTWARE_DRIVER": "vrooom",
    "VROOOM_THREADS": "4",
    "VROOOM_WAVE_WIDTH": "64",
    "VROOOM_SUPER_TILE": "32",
    "VROOOM_SCREEN_TILE_CACHE_MB": "16",
    "VROOOM_SHARED_CACHE_MB": "16",
    "VROOOM_SHARED_CACHE_DISCARD_ON_END": "1",
}

SUPPORTED_SUITES = (
    "vulkaninfo",
    "msaa",
    "rust",
    "shaping",
    "skcanvas",
    "headless",
    "dawn-xlib",
    "direct2d",
    "win2d",
    "mil",
)


def require(condition: bool, message: str) -> None:
    if not condition:
        raise ValueError(message)


def sha256_file(path: Path) -> str:
    digest = hashlib.sha256()
    with path.open("rb") as handle:
        for chunk in iter(lambda: handle.read(65536), b""):
            digest.update(chunk)
    return digest.hexdigest()


def verify_elf_machine(path: Path, rid: str) -> None:
    require(rid in ELF_MACHINES, f"Unsupported RID: {rid}")
    header = path.read_bytes()[:64]
    require(len(header) >= 20 and header[:4] == b"\x7fELF", f"Not an ELF binary: {path}")
    require(header[4] == 2 and header[5] == 1, f"Expected 64-bit little-endian ELF: {path}")
    machine = struct.unpack_from("<H", header, 18)[0]
    expected = ELF_MACHINES[rid]
    require(
        machine == expected,
        f"ELF machine mismatch for {path}: got {machine}, expected {expected} ({rid})",
    )


def load_pin(pin_path: Path = PIN_FILE) -> dict[str, Any]:
    return json.loads(pin_path.read_text(encoding="utf-8"))


def parse_sha256sums(sums_path: Path) -> dict[str, str]:
    entries: dict[str, str] = {}
    for raw_line in sums_path.read_text(encoding="utf-8").splitlines():
        line = raw_line.strip()
        if not line:
            continue
        match = re.match(r"^([0-9a-fA-F]{64})\s+\*?(.+)$", line)
        require(match is not None, f"Malformed SHA256SUMS line: {raw_line}")
        entries[match.group(2)] = match.group(1).lower()
    return entries


def parse_manifest(manifest_path: Path) -> dict[str, str]:
    values: dict[str, str] = {}
    for line in manifest_path.read_text(encoding="utf-8").splitlines():
        if "=" in line:
            key, val = line.split("=", 1)
            values[key.strip()] = val.strip()
    return values


def validate_vrooom_payload(
    artifact_root: Path,
    rid: str,
    variant: str,
    pin: dict[str, Any] | None = None,
) -> dict[str, Any]:
    """Fail-closed validation of staged VROOOM ICD directory and SHA256SUMS."""
    pin = pin or load_pin()
    require(rid in ELF_MACHINES, f"Unsupported Linux RID '{rid}'")
    require(variant in ("release", "hardened"), f"Unsupported VROOOM variant '{variant}'")
    require(artifact_root.is_dir() and not artifact_root.is_symlink(), f"Invalid artifact root: {artifact_root}")

    for child in artifact_root.rglob("*"):
        require(not child.is_symlink(), f"Symlinks are forbidden in verified ICD payload: {child}")

    manifest_path = artifact_root / "BUILD-MANIFEST.txt"
    sums_path = artifact_root / "SHA256SUMS"
    require(manifest_path.is_file(), f"Missing BUILD-MANIFEST.txt in {artifact_root}")
    require(sums_path.is_file(), f"Missing SHA256SUMS in {artifact_root}")

    manifest = parse_manifest(manifest_path)
    expected_commit = pin.get("revision") or pin.get("commit")
    expected_api = pin["apiVersion"]
    require(bool(expected_commit) and len(expected_commit) == 40, "Invalid pinned commit SHA in version pin")
    require(
        manifest.get("commit") == expected_commit,
        f"Pinned VROOOM commit mismatch: manifest={manifest.get('commit')!r} expected={expected_commit!r}",
    )
    require(
        manifest.get("rid") == rid,
        f"RID mismatch: manifest={manifest.get('rid')!r} expected={rid!r}",
    )
    require(
        manifest.get("api_version") == expected_api,
        f"Vulkan API version mismatch: manifest={manifest.get('api_version')!r} expected={expected_api!r}",
    )

    sums = parse_sha256sums(sums_path)
    so_rel = f"{variant}/libvulkan_vrooom.so"
    icd_rel = f"{variant}/vrooom_icd.json"
    require(so_rel in sums and icd_rel in sums, f"SHA256SUMS missing {so_rel} or {icd_rel}")

    artifact_root_resolved = artifact_root.resolve()
    for rel_path, expected_hash in sums.items():
        target = (artifact_root / rel_path).resolve()
        require(
            artifact_root_resolved in target.parents,
            f"SHA256SUMS path escapes artifact root: {rel_path}",
        )
        require(target.is_file(), f"SHA256SUMS target missing: {rel_path}")
        actual_hash = sha256_file(target)
        require(
            actual_hash == expected_hash,
            f"SHA-256 digest mismatch for {rel_path}: actual={actual_hash} expected={expected_hash}",
        )

    so_path = artifact_root / so_rel
    icd_path = artifact_root / icd_rel
    verify_elf_machine(so_path, rid)

    icd_json = json.loads(icd_path.read_text(encoding="utf-8"))
    icd = icd_json.get("ICD", {})
    require(icd.get("api_version") == expected_api, f"ICD api_version mismatch: {icd.get('api_version')!r}")
    lib_path_raw = icd.get("library_path", "")
    lib_path = Path(lib_path_raw)
    resolved_lib = lib_path.resolve() if lib_path.is_absolute() else (icd_path.parent / lib_path).resolve()
    require(
        lib_path.name == "libvulkan_vrooom.so" and resolved_lib == so_path.resolve(),
        f"Unexpected ICD library_path: {lib_path_raw!r} (expected {so_path.resolve()})",
    )

    return {
        "rid": rid,
        "variant": variant,
        "commit": expected_commit,
        "apiVersion": expected_api,
        "conformanceVersion": pin.get("conformanceVersion", "0.0.0.0"),
        "hardwareQualified": False,
        "softwareTelemetryTag": f"[Software: Google VROOOM CPU {pin.get('conformanceVersion', '0.0.0.0')}]",
        "icdPath": str(icd_path.resolve()),
        "libraryPath": str(so_path.resolve()),
        "librarySha256": sums[so_rel],
        "icdSha256": sums[icd_rel],
    }


def build_vrooom_env(
    icd_path: Path,
    variant: str,
    base_env: dict[str, str] | None = None,
    wave_width: int = 64,
    trace_file: Path | None = None,
) -> dict[str, str]:
    require(variant in ("release", "hardened"), f"Unsupported variant: {variant}")
    require(wave_width in (4, 16, 64), f"Unsupported VROOOM wave width: {wave_width}")
    env = dict(os.environ if base_env is None else base_env)
    env.update(CI_FAST_ENV)
    env["VK_DRIVER_FILES"] = str(icd_path)
    env["VROOOM_WAVE_WIDTH"] = str(wave_width)
    env.pop("VK_ADD_DRIVER_FILES", None)
    if variant == "hardened":
        env["VROOOM_VERIFY_IR"] = "1"
    else:
        env.pop("VROOOM_VERIFY_IR", None)
    if trace_file is not None:
        env["VROOOM_TRACE_FILE"] = str(trace_file)
        env.setdefault("VROOOM_TRACE_LEVEL", "default")
    return env


def parse_vulkaninfo_summary(text: str, expected_api: str = "1.4.369") -> dict[str, Any]:
    require("VROOOM" in text, "vulkaninfo output did not enumerate Google VROOOM")
    require(f"apiVersion         = {expected_api}" in text or expected_api in text, f"Expected Vulkan API {expected_api}")
    require("PHYSICAL_DEVICE_TYPE_CPU" in text, "Expected VK_PHYSICAL_DEVICE_TYPE_CPU device type")
    require("0.0.0.0" in text, "Expected honest conformanceVersion = 0.0.0.0 in VROOOM 0.1.0")
    return {
        "driver": "VROOOM",
        "apiVersion": expected_api,
        "conformanceVersion": "0.0.0.0",
        "deviceType": "PHYSICAL_DEVICE_TYPE_CPU",
        "hardwareQualified": False,
    }


def parse_msaa_resolve_output(text: str, exit_code: int) -> None:
    require(exit_code == 0, f"MSAA resolve probe failed with exit code {exit_code}")
    cases = [
        list(map(int, pair))
        for pair in re.findall(r"case(\d) samples=4 pixels=192 mismatches=(\d+) draw=", text)
    ]
    require(cases == [[0, 0], [1, 0], [2, 0]], f"All original 576 MSAA4 pixels must match with 0 mismatches; got {cases}")
    require(
        "PASS: three authored MSAA4 passes, complete576pixel comparison" in text,
        "Original resolve completion marker required",
    )


def build_suite_commands(
    rid: str,
    configuration: str = "Release",
    msaa_probe: Path | None = None,
    wgpu_native_lib: Path | None = None,
) -> dict[str, list[str]]:
    """Canonical Linux VROOOM verification suite command table."""
    commands: dict[str, list[str]] = {
        "vulkaninfo": ["vulkaninfo", "--summary"],
        "rust": [
            "cargo",
            "test",
            "--locked",
            "--test",
            "gpu_rendering",
            "--",
            "--ignored",
            "--nocapture",
            "--test-threads=1",
        ],
        "shaping": [
            "dotnet",
            "test",
            "src/ProGPU.Tests/ProGPU.Tests.csproj",
            "--configuration",
            configuration,
            "--runtime",
            rid,
            "--filter",
            "FullyQualifiedName~ShapingContractsTests",
            "--verbosity",
            "normal",
        ],
        "skcanvas": [
            "dotnet",
            "test",
            "src/ProGPU.Tests/ProGPU.Tests.csproj",
            "--configuration",
            configuration,
            "--runtime",
            rid,
            "--filter",
            "FullyQualifiedName~SkCanvasStateTests",
            "--verbosity",
            "normal",
        ],
        "headless": [
            "dotnet",
            "test",
            "src/ProGPU.Tests.Headless/ProGPU.Tests.Headless.csproj",
            "--configuration",
            configuration,
            "--runtime",
            rid,
            "--verbosity",
            "normal",
        ],
        "dawn-xlib": [
            "xvfb-run",
            "-a",
            "dotnet",
            "test",
            "src/ProGPU.Tests/ProGPU.Tests.csproj",
            "--configuration",
            configuration,
            "--runtime",
            rid,
            "--filter",
            "FullyQualifiedName~DawnNativePresentation|FullyQualifiedName~DawnGpuContext",
            "--verbosity",
            "normal",
        ],
        "direct2d": [
            "dotnet",
            "test",
            "src/ProGPU.Tests/ProGPU.Tests.csproj",
            "--configuration",
            configuration,
            "--runtime",
            rid,
            "--filter",
            "FullyQualifiedName~Direct2D",
            "--verbosity",
            "normal",
        ],
        "win2d": [
            "dotnet",
            "test",
            "src/ProGPU.Tests/ProGPU.Tests.csproj",
            "--configuration",
            configuration,
            "--runtime",
            rid,
            "--filter",
            "FullyQualifiedName~Win2D",
            "--verbosity",
            "normal",
        ],
        "mil": [
            "dotnet",
            "test",
            "src/ProGPU.Tests/ProGPU.Tests.csproj",
            "--configuration",
            configuration,
            "--runtime",
            rid,
            "--filter",
            "FullyQualifiedName~ImageBrush|FullyQualifiedName~NativeMil",
            "--verbosity",
            "normal",
        ],
    }
    if msaa_probe is not None and wgpu_native_lib is not None:
        commands["msaa"] = ["xvfb-run", "-a", str(msaa_probe), str(wgpu_native_lib)]
    return commands


def run_step(
    name: str,
    cmd: list[str],
    env: dict[str, str],
    log_path: Path,
    timeout_s: int,
    cwd: Path = REPO_ROOT,
) -> dict[str, Any]:
    start = time.monotonic()
    with log_path.open("w", encoding="utf-8") as log_file:
        proc = subprocess.run(
            cmd,
            cwd=str(cwd),
            env=env,
            stdout=log_file,
            stderr=subprocess.STDOUT,
            timeout=timeout_s,
            check=False,
        )
    elapsed = round(time.monotonic() - start, 3)
    return {
        "suite": name,
        "command": cmd,
        "exitCode": proc.returncode,
        "elapsedSeconds": elapsed,
        "log": str(log_path),
    }


def detect_rid() -> str:
    machine = platform.machine().lower()
    if machine not in HOST_ARCH_TO_RID:
        raise ValueError(f"Unsupported host architecture for Linux VROOOM profile: {machine}")
    return HOST_ARCH_TO_RID[machine]


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Run ProGPU dual-oracle VROOOM Vulkan 1.4 verification suite.")
    parser.add_argument("--rid", default=os.environ.get("RID") or detect_rid())
    parser.add_argument("--variant", choices=("release", "hardened"), default=os.environ.get("VROOOM_VARIANT", "release"))
    parser.add_argument("--wave-width", type=int, choices=(4, 16, 64), default=int(os.environ.get("VROOOM_WAVE_WIDTH", "64")))
    parser.add_argument("--configuration", default=os.environ.get("PROGPU_CONFIGURATION", "Release"))
    parser.add_argument(
        "--artifact-root",
        default=os.environ.get("VROOOM_ARTIFACT_ROOT"),
        help="Path to artifacts/vrooom-linux/<rid>",
    )
    parser.add_argument(
        "--evidence-dir",
        default=os.environ.get("PROFILE_EVIDENCE"),
        help="Directory for structured JSON evidence and logs",
    )
    parser.add_argument(
        "--suites",
        default=os.environ.get("VROOOM_PROFILE_SUITES", "vulkaninfo,rust,shaping,skcanvas"),
        help="Comma-separated subset of suites to run (or 'all')",
    )
    parser.add_argument("--trace-file", default=os.environ.get("VROOOM_TRACE_FILE"))
    parser.add_argument("--timeout", type=int, default=600)
    args = parser.parse_args(argv)

    artifact_root = (
        Path(args.artifact_root)
        if args.artifact_root
        else REPO_ROOT / "artifacts" / "vrooom-linux" / args.rid
    )
    evidence_dir = (
        Path(args.evidence_dir)
        if args.evidence_dir
        else REPO_ROOT / "artifacts" / f"vrooom-profile-evidence-{args.rid}-{args.variant}"
    )
    evidence_dir.mkdir(parents=True, exist_ok=True)

    payload_info = validate_vrooom_payload(artifact_root, args.rid, args.variant)
    trace_path = Path(args.trace_file) if args.trace_file else None
    env = build_vrooom_env(
        Path(payload_info["icdPath"]),
        args.variant,
        wave_width=args.wave_width,
        trace_file=trace_path,
    )
    env.setdefault("RUST_MIN_STACK", "16777216")

    msaa_probe = None
    wgpu_native_lib = None
    build_payload = os.environ.get("BUILD_PAYLOAD")
    if build_payload:
        bp = Path(build_payload)
        candidate_probe = bp / "native-resolve-scissor-probe"
        candidate_lib = bp / "native" / "libwgpu_native.so"
        if candidate_probe.is_file() and candidate_lib.is_file():
            msaa_probe = candidate_probe
            wgpu_native_lib = candidate_lib

    all_commands = build_suite_commands(
        rid=args.rid,
        configuration=args.configuration,
        msaa_probe=msaa_probe,
        wgpu_native_lib=wgpu_native_lib,
    )
    requested = list(SUPPORTED_SUITES) if args.suites.strip().lower() == "all" else [
        s.strip().lower() for s in args.suites.split(",") if s.strip()
    ]
    for suite in requested:
        require(suite in SUPPORTED_SUITES, f"Unknown VROOOM profile suite: {suite}")

    results: list[dict[str, Any]] = []
    record: dict[str, Any] = {
        "profile": "vrooom-profile",
        "oracleRole": "primary-software-vulkan-with-lavapipe-cts-co-oracle",
        "hardwareQualified": False,
        "payload": payload_info,
        "waveWidth": args.wave_width,
        "ciFastMemoryProfile": {
            "threads": int(env["VROOOM_THREADS"]),
            "screenTileCacheMb": int(env["VROOOM_SCREEN_TILE_CACHE_MB"]),
            "sharedCacheMb": int(env["VROOOM_SHARED_CACHE_MB"]),
            "discardOnEnd": env["VROOOM_SHARED_CACHE_DISCARD_ON_END"] == "1",
            "estimatedPoolMemoryMiB": 72.25,
        },
        "suites": results,
        "passed": False,
    }

    try:
        for suite in requested:
            if suite == "msaa" and "msaa" not in all_commands:
                results.append({"suite": "msaa", "skipped": True, "reason": "BUILD_PAYLOAD MSAA probe not staged"})
                continue
            cmd = all_commands[suite]
            if suite == "dawn-xlib" and shutil.which("xvfb-run") is None:
                raise RuntimeError("xvfb-run is required for DawnVulkanXlib verification")
            log_path = evidence_dir / f"{suite}.log"
            step = run_step(suite, cmd, env, log_path, args.timeout)
            text = log_path.read_text(encoding="utf-8", errors="replace")
            if suite == "vulkaninfo":
                require(step["exitCode"] == 0, f"vulkaninfo failed with exit code {step['exitCode']}")
                step["vulkaninfo"] = parse_vulkaninfo_summary(text, payload_info["apiVersion"])
            elif suite == "msaa":
                parse_msaa_resolve_output(text, step["exitCode"])
            else:
                require(step["exitCode"] == 0, f"Suite '{suite}' failed with exit code {step['exitCode']} (see {log_path})")
            results.append(step)
        record["passed"] = True
    except BaseException as exc:
        record["error"] = repr(exc)
        raise
    finally:
        (evidence_dir / "result.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")

    return 0


if __name__ == "__main__":
    sys.exit(main())
