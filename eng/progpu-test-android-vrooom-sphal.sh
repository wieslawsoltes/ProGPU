#!/usr/bin/env bash
set -euo pipefail

# Android 64-bit AOSP/Cuttlefish SP-HAL qualification runner for Google VROOOM
# (vulkan.vrooom.so) + ProGPU.Samples.Android (ProGpuRequireZeroCopyMedia=true).
#
# Modes:
#   --emit-aosp-config <dir>  Generate AOSP userdebug/Cuttlefish vendor config & SELinux file_contexts
#   --verify-sphal-elf <so>   Verify 64-bit ELF, 16 KB PT_LOAD alignment, and Bionic/LL-NDK-only DT_NEEDED
#   --run-adb                 Execute bringup properties, vrooom_android_smoke, and ProGPU.Samples.Android over ADB

usage() {
  cat <<'EOF'
Usage: ./eng/progpu-test-android-vrooom-sphal.sh [options]

Options:
  --emit-aosp-config <dir>   Emit AOSP Cuttlefish vendor makefile & SELinux file_contexts
  --verify-sphal-elf <path>  Verify 64-bit ELF, 16 KB page alignment, and Bionic/LL-NDK DT_NEEDED
  --abi|--arch <abi>         Target Android 64-bit ABI/arch (arm64|arm64-v8a|x64|x86_64; default: x86_64)
  --apk <path>               Optional APK path to verify against retail VROOOM bundling (PROGPUANDROID004)
  --serial <adb-serial>      Optional ADB device/emulator serial
  --run-adb                  Configure runtime bringup properties and run smoke + ProGPU.Samples.Android
  -h, --help                 Show this help text
EOF
}

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
expected_commit="cf2c4ab843e73f35e0e6b9fbb77a34255262ed87"
emit_dir=""
verify_elf=""
abi="x86_64"
apk_path=""
adb_serial=""
run_adb=0

require_arg() {
  if (($# < 2)) || [[ -z "$2" ]]; then
    echo "Option $1 requires a value." >&2
    usage >&2
    exit 2
  fi
}

while (($# > 0)); do
  case "$1" in
    --emit-aosp-config) require_arg "$@"; emit_dir="$2"; shift 2 ;;
    --verify-sphal-elf) require_arg "$@"; verify_elf="$2"; shift 2 ;;
    --abi|--arch)
      require_arg "$@"
      case "$2" in
        arm64|arm64-v8a|aarch64) abi="arm64-v8a" ;;
        x64|x86_64|amd64) abi="x86_64" ;;
        *) echo "Unsupported 64-bit Android ABI/arch: $2" >&2; exit 2 ;;
      esac
      shift 2
      ;;
    --apk) require_arg "$@"; apk_path="$2"; shift 2 ;;
    --serial) require_arg "$@"; adb_serial="$2"; shift 2 ;;
    --run-adb) run_adb=1; shift ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown argument: $1" >&2; usage >&2; exit 2 ;;
  esac
done

if [[ -n "${emit_dir}" ]]; then
  mkdir -p "${emit_dir}"
  cat > "${emit_dir}/vrooom_cuttlefish_vendor.mk" <<EOF
# ProGPU Android 18 SP-HAL VROOOM Qualification Overlay (pinned commit ${expected_commit})
# Target: 64-bit AOSP userdebug / Cuttlefish (TARGET_BOOTS_16K := true)
PRODUCT_PACKAGES += vulkan.vrooom vrooom_android_smoke
PRODUCT_VENDOR_PROPERTIES += ro.hardware.vulkan=vrooom
PRODUCT_REQUIRES_INSECURE_EXECMEM_FOR_SW_RASTERIZER := true
TARGET_BOOTS_16K := true
EOF
  cat > "${emit_dir}/file_contexts" <<'EOF'
/vendor/lib(64)?/hw/vulkan\.vrooom\.so  u:object_r:same_process_hal_file:s0
EOF
  cat > "${emit_dir}/bringup.sh" <<'EOF'
#!/usr/bin/env sh
set -eu
settings put global disable_window_blurs 1
setprop persist.sys.sf.disable_blurs 1
setprop ro.hw_timeout_multiplier 100
EOF
  chmod 0755 "${emit_dir}/bringup.sh"
  echo "Emitted AOSP Cuttlefish VROOOM SP-HAL configuration into ${emit_dir}"
fi

if [[ -n "${verify_elf}" ]]; then
  python3 - "${verify_elf}" "${abi}" <<'PY'
import re
import shutil
import struct
import subprocess
import sys
from pathlib import Path

path = Path(sys.argv[1]).resolve()
abi = sys.argv[2]
expected_machine = {"x86_64": 62, "arm64-v8a": 183}.get(abi)
if expected_machine is None:
    raise SystemExit(f"Unsupported 64-bit Android ABI: {abi}")

data = path.read_bytes()
if len(data) < 64 or data[:6] != b"\x7fELF\x02\x01":
    raise SystemExit(f"{path} is not a 64-bit little-endian ELF shared object")
e_type, e_machine = struct.unpack_from("<HH", data, 16)
if e_type != 3 or e_machine != expected_machine:
    raise SystemExit(f"{path} ELF type/machine mismatch: {e_type}/{e_machine}, expected 3/{expected_machine}")

phoff = struct.unpack_from("<Q", data, 32)[0]
phentsize, phnum = struct.unpack_from("<HH", data, 54)
if phentsize < 56:
    raise SystemExit(f"{path} invalid ELF64 program header entry size: {phentsize} (expected >= 56)")
pt_loads = 0
for i in range(phnum):
    off = phoff + i * phentsize
    if off + 56 > len(data):
        raise SystemExit(f"{path} truncated ELF64 program header table at entry {i}")
    p_type = struct.unpack_from("<I", data, off)[0]
    if p_type == 1:  # PT_LOAD
        pt_loads += 1
        p_align = struct.unpack_from("<Q", data, off + 48)[0]
        if p_align < 16384 or (p_align % 16384) != 0:
            raise SystemExit(f"PT_LOAD segment {pt_loads} alignment {p_align} violates 16 KB (TARGET_BOOTS_16K) requirement")
if pt_loads == 0:
    raise SystemExit(f"{path} has no PT_LOAD segments")

allowed_needed = {"libc.so", "libm.so", "libdl.so", "liblog.so", "libnativewindow.so"}
readelf_bin = shutil.which("readelf") or shutil.which("llvm-readelf")
if readelf_bin is None:
    raise SystemExit("readelf / llvm-readelf is required to verify Bionic/LL-NDK-only DT_NEEDED entries")
readelf = subprocess.run([readelf_bin, "-d", str(path)], capture_output=True, text=True)
if readelf.returncode != 0:
    raise SystemExit(f"{readelf_bin} -d failed (rc={readelf.returncode}): {readelf.stderr.strip()}")
needed = set(re.findall(r"\(NEEDED\)\s+Shared library:\s+\[([^\]]+)\]", readelf.stdout))
disallowed = sorted(needed - allowed_needed)
if disallowed:
    raise SystemExit(f"Disallowed non-Bionic/LL-NDK DT_NEEDED entries for Android SP-HAL: {disallowed}")

print(f"Verified 64-bit Android SP-HAL ELF ({abi}, 16 KB aligned, {pt_loads} PT_LOAD segments): {path}")
PY
fi

if [[ -n "${apk_path}" ]]; then
  python3 - "${apk_path}" <<'PY'
import sys, zipfile
from pathlib import Path

apk = Path(sys.argv[1])
if not apk.is_file():
    raise SystemExit(f"APK not found: {apk}")
with zipfile.ZipFile(apk, "r") as zf:
    forbidden = [n for n in zf.namelist() if Path(n).name.lower() in {"vulkan.vrooom.so", "libvulkan_vrooom.so"}]
    if forbidden:
        raise SystemExit(f"PROGPUANDROID004: retail APK must not bundle Google VROOOM ({forbidden})")
print(f"Verified APK does not bundle forbidden VROOOM libraries: {apk}")
PY
fi

if [[ "${run_adb}" -eq 1 ]]; then
  adb_cmd=(adb)
  if [[ -n "${adb_serial}" ]]; then
    adb_cmd+=(-s "${adb_serial}")
  fi
  command -v adb >/dev/null 2>&1 || { echo "adb is not installed on PATH." >&2; exit 1; }
  "${adb_cmd[@]}" wait-for-device
  "${adb_cmd[@]}" shell "settings put global disable_window_blurs 1"
  "${adb_cmd[@]}" shell "setprop persist.sys.sf.disable_blurs 1"
  "${adb_cmd[@]}" shell "setprop ro.hw_timeout_multiplier 100"
  vulkan_prop="$("${adb_cmd[@]}" shell getprop ro.hardware.vulkan | tr -d '\r\n')"
  if [[ "${vulkan_prop}" != "vrooom" ]]; then
    echo "Expected ro.hardware.vulkan=vrooom on Cuttlefish target, found '${vulkan_prop}'." >&2
    exit 1
  fi
  "${adb_cmd[@]}" shell "/vendor/bin/vrooom_android_smoke || /data/local/tmp/vrooom_android_smoke"
  "${repo_root}/eng/progpu-test-android-emulator.sh"
fi
