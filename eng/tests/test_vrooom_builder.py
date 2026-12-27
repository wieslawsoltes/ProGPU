"""Unit tests for eng/build-vrooom-linux.sh verification and version pinning."""

from __future__ import annotations

import hashlib
import json
import struct
import subprocess
import tempfile
import unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
SCRIPT = ROOT / "eng" / "build-vrooom-linux.sh"
VERSION_JSON = ROOT / "eng" / "progpu-native-vrooom.version.json"


class VrooomBuilderTests(unittest.TestCase):
    def test_version_pin_matches_builder_script(self) -> None:
        pin = json.loads(VERSION_JSON.read_text(encoding="utf-8"))
        script_text = SCRIPT.read_text(encoding="utf-8")
        self.assertEqual(len(pin["revision"]), 40)
        self.assertIn(f'expected_commit="{pin["revision"]}"', script_text)
        self.assertIn(f'api_version="{pin["apiVersion"]}"', script_text)
        self.assertEqual(pin["license"], "Apache-2.0")

    def _create_fixture(self, root: Path, rid: str) -> Path:
        pin = json.loads(VERSION_JSON.read_text(encoding="utf-8"))
        rid_dir = root / rid
        (rid_dir / "release").mkdir(parents=True)
        (rid_dir / "hardened").mkdir(parents=True)
        (rid_dir / "licenses").mkdir(parents=True)

        elf = bytearray(64)
        elf[:6] = b"\x7fELF\x02\x01"
        machine = 62 if rid == "linux-x64" else 183
        struct.pack_into("<HH", elf, 16, 3, machine)

        for variant in ("release", "hardened"):
            so_path = rid_dir / variant / "libvulkan_vrooom.so"
            so_path.write_bytes(elf)
            icd = {
                "file_format_version": "1.0.1",
                "ICD": {
                    "library_path": str(so_path.resolve()),
                    "api_version": pin["apiVersion"],
                    "library_arch": "64",
                },
            }
            (rid_dir / variant / "vrooom_icd.json").write_text(
                json.dumps(icd, indent=2) + "\n", encoding="utf-8"
            )

        (rid_dir / "licenses" / "LICENSE").write_text("Apache-2.0\n", encoding="utf-8")
        (rid_dir / "licenses" / "NOTICE.VROOOM.txt").write_text(
            "Copyright 2026 Google LLC\n", encoding="utf-8"
        )
        (rid_dir / "BUILD-MANIFEST.txt").write_text(
            f"commit={pin['revision']}\nrid={rid}\napi_version={pin['apiVersion']}\n",
            encoding="utf-8",
        )

        files = {}
        for p in sorted(rid_dir.rglob("*")):
            if p.is_file():
                rel = p.relative_to(rid_dir).as_posix()
                files[rel] = hashlib.sha256(p.read_bytes()).hexdigest()

        receipt = {
            "schemaVersion": 1,
            "revision": pin["revision"],
            "rid": rid,
            "apiVersion": pin["apiVersion"],
            "license": "Apache-2.0",
            "files": files,
        }
        receipt_path = rid_dir / "progpu-native-vrooom-dependency.json"
        receipt_path.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
        files["progpu-native-vrooom-dependency.json"] = hashlib.sha256(
            receipt_path.read_bytes()
        ).hexdigest()

        (rid_dir / "SHA256SUMS").write_text(
            "\n".join(f"{digest}  {rel}" for rel, digest in sorted(files.items())) + "\n",
            encoding="utf-8",
        )
        return rid_dir

    def test_verify_accepts_x64_and_arm64_payloads(self) -> None:
        for rid in ("linux-x64", "linux-arm64"):
            with tempfile.TemporaryDirectory() as tmp:
                rid_dir = self._create_fixture(Path(tmp), rid)
                res = subprocess.run(
                    ["bash", str(SCRIPT), "--rid", rid, "--verify", str(rid_dir)],
                    capture_output=True,
                    text=True,
                )
                self.assertEqual(res.returncode, 0, res.stderr + res.stdout)

    def test_verify_rejects_sha_mismatch(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            rid_dir = self._create_fixture(Path(tmp), "linux-x64")
            (rid_dir / "release" / "libvulkan_vrooom.so").write_bytes(b"corrupted" * 10)
            res = subprocess.run(
                ["bash", str(SCRIPT), "--rid", "linux-x64", "--verify", str(rid_dir)],
                capture_output=True,
                text=True,
            )
            self.assertNotEqual(res.returncode, 0)
            self.assertIn("SHA-256 mismatch", res.stderr + res.stdout)

    def test_verify_rejects_wrong_elf_architecture(self) -> None:
        with tempfile.TemporaryDirectory() as tmp:
            rid_dir = self._create_fixture(Path(tmp), "linux-arm64")
            res = subprocess.run(
                ["bash", str(SCRIPT), "--rid", "linux-x64", "--verify", str(rid_dir)],
                capture_output=True,
                text=True,
            )
            self.assertNotEqual(res.returncode, 0)

    def test_android_sphal_script_emits_aosp_config_and_checks_selinux(self) -> None:
        sphal_script = ROOT / "eng" / "progpu-test-android-vrooom-sphal.sh"
        with tempfile.TemporaryDirectory() as tmp:
            out_dir = Path(tmp) / "aosp"
            res = subprocess.run(
                ["bash", str(sphal_script), "--emit-aosp-config", str(out_dir)],
                capture_output=True,
                text=True,
            )
            self.assertEqual(res.returncode, 0, res.stderr + res.stdout)
            mk = (out_dir / "vrooom_cuttlefish_vendor.mk").read_text(encoding="utf-8")
            fc = (out_dir / "file_contexts").read_text(encoding="utf-8")
            bringup = (out_dir / "bringup.sh").read_text(encoding="utf-8")
            self.assertIn("PRODUCT_PACKAGES += vulkan.vrooom", mk)
            self.assertIn("ro.hardware.vulkan=vrooom", mk)
            self.assertIn("PRODUCT_REQUIRES_INSECURE_EXECMEM_FOR_SW_RASTERIZER := true", mk)
            self.assertIn("same_process_hal_file", fc)
            self.assertIn("disable_window_blurs 1", bringup)
            self.assertIn("persist.sys.sf.disable_blurs 1", bringup)
            self.assertIn("ro.hw_timeout_multiplier 100", bringup)


if __name__ == "__main__":
    unittest.main()
