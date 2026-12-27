"""Controls and fail-closed regression tests for eng/wgpu-xlib/vrooom-profile."""

from __future__ import annotations

import hashlib
import json
import struct
import tempfile
import unittest
from pathlib import Path

import run


def make_elf(rid: str) -> bytes:
    elf = bytearray(64)
    elf[:6] = b"\x7fELF\x02\x01"
    struct.pack_into("<H", elf, 18, 183 if rid == "linux-arm64" else 62)
    return bytes(elf)


def write_fixture(root: Path, rid: str = "linux-x64", commit: str = "a" * 40) -> dict:
    pin = {
        "commit": commit,
        "apiVersion": "1.4.369",
        "conformanceVersion": "0.0.0.0",
    }
    root.mkdir(parents=True, exist_ok=True)
    sums_lines = []
    for variant in ("release", "hardened"):
        vdir = root / variant
        vdir.mkdir(parents=True, exist_ok=True)
        so_path = vdir / "libvulkan_vrooom.so"
        so_path.write_bytes(make_elf(rid))
        icd_path = vdir / "vrooom_icd.json"
        icd_path.write_text(
            json.dumps(
                {
                    "file_format_version": "1.0.1",
                    "ICD": {
                        "library_path": str(so_path),
                        "api_version": "1.4.369",
                    },
                },
                indent=2,
            ),
            encoding="utf-8",
        )
        for rel in (f"{variant}/libvulkan_vrooom.so", f"{variant}/vrooom_icd.json"):
            digest = hashlib.sha256((root / rel).read_bytes()).hexdigest()
            sums_lines.append(f"{digest}  {rel}")
    (root / "BUILD-MANIFEST.txt").write_text(
        f"commit={commit}\nrid={rid}\napi_version=1.4.369\n",
        encoding="utf-8",
    )
    (root / "SHA256SUMS").write_text("\n".join(sums_lines) + "\n", encoding="utf-8")
    return pin


class VrooomProfileControls(unittest.TestCase):
    def test_validates_both_linux_x64_and_linux_arm64_variants(self) -> None:
        for rid in ("linux-x64", "linux-arm64"):
            for variant in ("release", "hardened"):
                with tempfile.TemporaryDirectory() as tmp:
                    root = Path(tmp) / rid
                    pin = write_fixture(root, rid=rid)
                    info = run.validate_vrooom_payload(root, rid, variant, pin=pin)
                    self.assertEqual(info["rid"], rid)
                    self.assertEqual(info["variant"], variant)
                    self.assertFalse(info["hardwareQualified"])
                    self.assertEqual(
                        info["softwareTelemetryTag"],
                        "[Software: Google VROOOM CPU 0.0.0.0]",
                    )

    def test_rejects_tampered_icd_binary_bytes(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "linux-x64"
            pin = write_fixture(root, rid="linux-x64")
            (root / "release" / "libvulkan_vrooom.so").write_bytes(make_elf("linux-x64") + b"tamper")
            with self.assertRaises(ValueError):
                run.validate_vrooom_payload(root, "linux-x64", "release", pin=pin)

    def test_rejects_wrong_elf_architecture(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "linux-x64"
            pin = write_fixture(root, rid="linux-arm64")
            (root / "BUILD-MANIFEST.txt").write_text(
                f"commit={pin['commit']}\nrid=linux-x64\napi_version=1.4.369\n",
                encoding="utf-8",
            )
            with self.assertRaises(ValueError):
                run.validate_vrooom_payload(root, "linux-x64", "release", pin=pin)

    def test_rejects_commit_pin_mismatch(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "linux-x64"
            pin = write_fixture(root, rid="linux-x64", commit="a" * 40)
            pin["commit"] = "b" * 40
            with self.assertRaises(ValueError):
                run.validate_vrooom_payload(root, "linux-x64", "release", pin=pin)

    def test_rejects_symlinks_in_payload(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp) / "linux-x64"
            pin = write_fixture(root, rid="linux-x64")
            (root / "release" / "alias.so").symlink_to(root / "release" / "libvulkan_vrooom.so")
            with self.assertRaises(ValueError):
                run.validate_vrooom_payload(root, "linux-x64", "release", pin=pin)

    def test_ci_fast_and_hardened_env_enforces_72_mib_profile(self) -> None:
        icd = Path("/tmp/vrooom_icd.json")
        rel_env = run.build_vrooom_env(icd, "release", base_env={"VK_ADD_DRIVER_FILES": "/bad"})
        self.assertEqual(rel_env["PROGPU_WGPU_BACKEND"], "vulkan")
        self.assertEqual(rel_env["PROGPU_AVALONIA_SHARE_WGPU_DEVICE"], "1")
        self.assertEqual(rel_env["VROOOM_THREADS"], "4")
        self.assertEqual(rel_env["VROOOM_SCREEN_TILE_CACHE_MB"], "16")
        self.assertEqual(rel_env["VROOOM_SHARED_CACHE_MB"], "16")
        self.assertEqual(rel_env["VROOOM_SHARED_CACHE_DISCARD_ON_END"], "1")
        self.assertNotIn("VK_ADD_DRIVER_FILES", rel_env)
        self.assertNotIn("VROOOM_VERIFY_IR", rel_env)

        hard_env = run.build_vrooom_env(icd, "hardened", base_env={}, wave_width=16, trace_file=Path("/tmp/out.pftrace"))
        self.assertEqual(hard_env["VROOOM_VERIFY_IR"], "1")
        self.assertEqual(hard_env["VROOOM_WAVE_WIDTH"], "16")
        self.assertEqual(hard_env["VROOOM_TRACE_FILE"], "/tmp/out.pftrace")

    def test_vulkaninfo_parser_requires_honest_cpu_conformance_zero(self) -> None:
        good = """
        GPU0:
            apiVersion         = 1.4.369
            deviceType         = PHYSICAL_DEVICE_TYPE_CPU
            deviceName         = VROOOM (Vulkan Rust Out-of-Order Machine, W=64)
            conformanceVersion = 0.0.0.0
        """
        parsed = run.parse_vulkaninfo_summary(good)
        self.assertFalse(parsed["hardwareQualified"])
        self.assertEqual(parsed["conformanceVersion"], "0.0.0.0")

        with self.assertRaises(ValueError):
            run.parse_vulkaninfo_summary(good.replace("PHYSICAL_DEVICE_TYPE_CPU", "PHYSICAL_DEVICE_TYPE_DISCRETE_GPU"))
        with self.assertRaises(ValueError):
            run.parse_vulkaninfo_summary(good.replace("0.0.0.0", "1.4.0.0"))

    def test_msaa_parser_rejects_any_pixel_mismatch(self) -> None:
        good = (
            "\n".join(f"case{i} samples=4 pixels=192 mismatches=0 draw=1" for i in range(3))
            + "\nPASS: three authored MSAA4 passes, complete576pixel comparison\n"
        )
        run.parse_msaa_resolve_output(good, 0)
        with self.assertRaises(ValueError):
            run.parse_msaa_resolve_output(good.replace("case2 samples=4 pixels=192 mismatches=0", "case2 samples=4 pixels=192 mismatches=1"), 0)
        with self.assertRaises(ValueError):
            run.parse_msaa_resolve_output(good, 1)

    def test_suite_matrix_covers_all_required_parity_and_render_gates(self) -> None:
        cmds = run.build_suite_commands(
            "linux-x64",
            msaa_probe=Path("/tmp/probe"),
            wgpu_native_lib=Path("/tmp/libwgpu_native.so"),
        )
        for key in ("vulkaninfo", "msaa", "rust", "shaping", "skcanvas", "headless", "dawn-xlib", "direct2d", "win2d", "mil"):
            self.assertIn(key, cmds)
        self.assertIn("xvfb-run", cmds["dawn-xlib"])
        self.assertIn("FullyQualifiedName~ShapingContractsTests", cmds["shaping"])
        self.assertIn("FullyQualifiedName~SkCanvasStateTests", cmds["skcanvas"])


if __name__ == "__main__":
    unittest.main()
