#!/usr/bin/env bash
set -euo pipefail

# Hermetic Linux x64/ARM64 Google VROOOM Vulkan 1.4 ICD builder and verifier.
# Consumes google/vrooom strictly across the Khronos Vulkan Loader ICD v7 ABI
# boundary (libvulkan_vrooom.so + vrooom_icd.json); never links vrooom-* crates
# into ProGPU.Rust or redistributes Cranelift in shipped ProGPU packages.

usage() {
  cat <<'EOF'
Usage: ./eng/build-vrooom-linux.sh [options]

Options:
  --rid <linux-x64|linux-arm64>     Target Linux RID (default: auto-detect host)
  --variant <release|hardened|all>  Driver variant(s) to build (default: all)
  --output <dir>                    Root staging directory (default: artifacts/vrooom-linux)
  --verify <rid-dir>                Verify SHA256SUMS, BUILD-MANIFEST.txt, ELF arch, ICD JSON, and notices
  --stage-sdk-receipt <pkg-root>    Stage Apache-2.0 LICENSE/NOTICE and dependency receipt for ProGPU.Native.Sdk
  -h, --help                        Show this help text

Environment overrides:
  VROOOM_SOURCE                     External google/vrooom git clone path
  VROOOM_TARGET_DIR                 Cargo target cache directory
  VROOOM_OUTPUT_ROOT                Staging root directory (same as --output)
EOF
}

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
expected_commit="cf2c4ab843e73f35e0e6b9fbb77a34255262ed87"
upstream_url="https://github.com/google/vrooom.git"
api_version="1.4.369"
conformance_version="0.0.0.0"

detect_host_rid() {
  case "$(uname -s)-$(uname -m)" in
    Linux-x86_64)  printf '%s\n' "linux-x64" ;;
    Linux-aarch64|Linux-arm64) printf '%s\n' "linux-arm64" ;;
    *)
      echo "Unsupported host for Linux VROOOM ICD build: $(uname -s)-$(uname -m)" >&2
      exit 1
      ;;
  esac
}

rid_to_triple() {
  case "$1" in
    linux-x64)   printf '%s\n' "x86_64-unknown-linux-gnu" ;;
    linux-arm64) printf '%s\n' "aarch64-unknown-linux-gnu" ;;
    *)
      echo "Unsupported RID '$1'. Expected linux-x64 or linux-arm64." >&2
      exit 2
      ;;
  esac
}

rid_to_elf_machine() {
  case "$1" in
    linux-x64)   printf '%s\n' "62" ;;
    linux-arm64) printf '%s\n' "183" ;;
    *)
      echo "Unsupported RID '$1'." >&2
      exit 2
      ;;
  esac
}

rid=""
variant="all"
output_root="${VROOOM_OUTPUT_ROOT:-${repo_root}/artifacts/vrooom-linux}"
verify_dir=""
stage_sdk_receipt=""

while (($# > 0)); do
  case "$1" in
    --rid)
      [[ $# -ge 2 ]] || { echo "--rid requires a value." >&2; exit 2; }
      rid="$2"
      shift 2
      ;;
    --variant)
      [[ $# -ge 2 ]] || { echo "--variant requires a value." >&2; exit 2; }
      variant="$2"
      shift 2
      ;;
    --output)
      [[ $# -ge 2 ]] || { echo "--output requires a value." >&2; exit 2; }
      output_root="$2"
      shift 2
      ;;
    --verify)
      [[ $# -ge 2 ]] || { echo "--verify requires a directory path." >&2; exit 2; }
      verify_dir="$2"
      shift 2
      ;;
    --stage-sdk-receipt)
      [[ $# -ge 2 ]] || { echo "--stage-sdk-receipt requires a package root path." >&2; exit 2; }
      stage_sdk_receipt="$2"
      shift 2
      ;;
    -h|--help)
      usage
      exit 0
      ;;
    *)
      echo "Unknown argument: $1" >&2
      usage >&2
      exit 2
      ;;
  esac
done

verify_staged_dir() {
  local dir="$1"
  local target_rid="$2"
  local expected_machine
  expected_machine="$(rid_to_elf_machine "${target_rid}")"

  python3 - "${dir}" "${target_rid}" "${expected_commit}" "${api_version}" "${expected_machine}" <<'PY'
import hashlib
import json
import struct
import sys
from pathlib import Path

root = Path(sys.argv[1]).resolve()
rid = sys.argv[2]
expected_commit = sys.argv[3]
api_version = sys.argv[4]
expected_machine = int(sys.argv[5])

manifest_path = root / "BUILD-MANIFEST.txt"
sums_path = root / "SHA256SUMS"
license_path = root / "licenses" / "LICENSE"
notice_path = root / "licenses" / "NOTICE.VROOOM.txt"
receipt_path = root / "progpu-native-vrooom-dependency.json"

for req in (manifest_path, sums_path, license_path, notice_path, receipt_path):
    if not req.is_file():
        raise SystemExit(f"Missing required staged artifact: {req}")

manifest_text = manifest_path.read_text(encoding="utf-8")
if f"commit={expected_commit}" not in manifest_text:
    raise SystemExit(f"BUILD-MANIFEST.txt commit mismatch; expected {expected_commit}")
if f"rid={rid}" not in manifest_text:
    raise SystemExit(f"BUILD-MANIFEST.txt rid mismatch; expected {rid}")
if f"api_version={api_version}" not in manifest_text:
    raise SystemExit(f"BUILD-MANIFEST.txt api_version mismatch; expected {api_version}")

receipt = json.loads(receipt_path.read_text(encoding="utf-8"))
if receipt.get("revision") != expected_commit or receipt.get("rid") != rid:
    raise SystemExit("Dependency receipt revision or RID mismatch")
if receipt.get("license") != "Apache-2.0":
    raise SystemExit("Dependency receipt must record Apache-2.0 license")

checked_files = {}
for raw_line in sums_path.read_text(encoding="utf-8").splitlines():
    line = raw_line.strip()
    if not line:
        continue
    parts = line.split("  ", 1)
    if len(parts) != 2:
        raise SystemExit(f"Malformed SHA256SUMS line: {line}")
    expected_sha, rel = parts
    target = (root / rel).resolve()
    if not target.is_file() or root not in target.parents:
        raise SystemExit(f"Invalid or missing file in SHA256SUMS: {rel}")
    actual_sha = hashlib.sha256(target.read_bytes()).hexdigest()
    if actual_sha != expected_sha:
        raise SystemExit(f"SHA-256 mismatch for {rel}: expected {expected_sha}, got {actual_sha}")
    checked_files[rel] = actual_sha

if not checked_files:
    raise SystemExit("SHA256SUMS is empty")

found_variants = 0
for var_name in ("release", "hardened"):
    so_rel = f"{var_name}/libvulkan_vrooom.so"
    icd_rel = f"{var_name}/vrooom_icd.json"
    so_path = root / so_rel
    icd_path = root / icd_rel
    if not so_path.exists() and not icd_path.exists():
        continue
    found_variants += 1
    if so_rel not in checked_files or icd_rel not in checked_files:
        raise SystemExit(f"Variant {var_name} missing from SHA256SUMS")
    hdr = so_path.read_bytes()[:64]
    if len(hdr) < 64 or hdr[:6] != b"\x7fELF\x02\x01":
        raise SystemExit(f"{so_rel} is not an ELF64 little-endian shared library")
    e_type, e_machine = struct.unpack_from("<HH", hdr, 16)
    if e_type != 3 or e_machine != expected_machine:
        raise SystemExit(f"{so_rel} ELF mismatch: type={e_type} machine={e_machine}, expected 3/{expected_machine}")
    icd = json.loads(icd_path.read_text(encoding="utf-8"))
    if icd.get("file_format_version") != "1.0.1":
        raise SystemExit(f"{icd_rel} unexpected file_format_version")
    entry = icd.get("ICD", {})
    if entry.get("api_version") != api_version or entry.get("library_arch") != "64":
        raise SystemExit(f"{icd_rel} ICD metadata mismatch: {entry}")
    if not entry.get("library_path", "").endswith("libvulkan_vrooom.so"):
        raise SystemExit(f"{icd_rel} library_path must point to libvulkan_vrooom.so")

if found_variants == 0:
    raise SystemExit("No release or hardened VROOOM variant found in staged directory")

print(f"Verified VROOOM Linux payload ({rid}, {found_variants} variant(s), {len(checked_files)} files): {root}")
PY
}

if [[ -n "${verify_dir}" ]]; then
  if [[ -z "${rid}" ]]; then
    base_name="$(basename "${verify_dir}")"
    if [[ "${base_name}" == "linux-x64" || "${base_name}" == "linux-arm64" ]]; then
      rid="${base_name}"
    else
      rid="$(detect_host_rid)"
    fi
  fi
  verify_staged_dir "${verify_dir}" "${rid}"
  exit 0
fi

if [[ -z "${rid}" ]]; then
  rid="$(detect_host_rid)"
fi
host_rid="$(detect_host_rid)"
target_triple="$(rid_to_triple "${rid}")"

if [[ "${rid}" != "${host_rid}" ]]; then
  echo "Cross-architecture Linux VROOOM build requested (host=${host_rid}, target=${rid})." >&2
  echo "Build on a matching native Linux host (${rid}) so host C WSI headers and Cranelift target match." >&2
  exit 1
fi

case "${variant}" in
  release|hardened|all) ;;
  *)
    echo "Unsupported --variant '${variant}'. Expected release, hardened, or all." >&2
    exit 2
    ;;
esac

# Verify version pin matches script constant
if [[ -f "${repo_root}/eng/progpu-native-vrooom.version.json" ]]; then
  json_commit="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["revision"])' "${repo_root}/eng/progpu-native-vrooom.version.json")"
  if [[ "${json_commit}" != "${expected_commit}" ]]; then
    echo "Version pin mismatch between eng/build-vrooom-linux.sh (${expected_commit}) and eng/progpu-native-vrooom.version.json (${json_commit})." >&2
    exit 1
  fi
fi

# Verify host build prerequisites
for required_tool in cargo rustc clang git wayland-scanner pkg-config sha256sum python3; do
  if ! command -v "${required_tool}" >/dev/null 2>&1; then
    echo "Required build prerequisite not found on PATH: ${required_tool}" >&2
    echo "Install: cargo rustc clang wayland-scanner wayland-protocols libwayland-dev libxcb1-dev libxcb-shm0-dev" >&2
    exit 1
  fi
done

for pkg in wayland-protocols wayland-client xcb xcb-shm; do
  if ! pkg-config --exists "${pkg}"; then
    echo "Required pkg-config development package not found: ${pkg}" >&2
    exit 1
  fi
done

source_dir="${VROOOM_SOURCE:-${repo_root}/artifacts/vrooom-src}"
target_dir="${VROOOM_TARGET_DIR:-${repo_root}/artifacts/vrooom-build/${rid}}"
rid_output="${output_root}/${rid}"

case "${rid_output}" in
  ""|/|"${repo_root}"|"${source_dir}"|"${target_dir}")
    echo "Unsafe output directory: ${rid_output}" >&2
    exit 2
    ;;
esac

if [[ ! -d "${source_dir}/.git" ]]; then
  mkdir -p "$(dirname "${source_dir}")"
  git clone --filter=blob:none "${upstream_url}" "${source_dir}"
fi

if [[ -n "$(git -C "${source_dir}" status --porcelain --untracked-files=no)" ]]; then
  echo "Refusing to modify dirty external VROOOM checkout: ${source_dir}" >&2
  exit 1
fi

if [[ "$(git -C "${source_dir}" rev-parse HEAD 2>/dev/null || true)" != "${expected_commit}" ]]; then
  git -C "${source_dir}" fetch --depth 1 origin "${expected_commit}"
  git -C "${source_dir}" checkout --detach "${expected_commit}"
fi

actual_commit="$(git -C "${source_dir}" rev-parse HEAD)"
if [[ "${actual_commit}" != "${expected_commit}" ]]; then
  echo "Expected google/vrooom ${expected_commit}, found ${actual_commit}." >&2
  exit 1
fi

mkdir -p "${rid_output}/licenses"
install -m 0644 "${source_dir}/LICENSE" "${rid_output}/licenses/LICENSE"
cat > "${rid_output}/licenses/NOTICE.VROOOM.txt" <<EOF
Google VROOOM — Vulkan Rust Out-of-Order Machine
Repository: ${upstream_url}
Pinned Commit: ${expected_commit}
License: Apache-2.0
Copyright 2026 Google LLC

Consumed strictly over the Khronos Vulkan Loader ICD v7 ABI boundary
(libvulkan_vrooom.so + vrooom_icd.json) for software Vulkan 1.4 CI and
diagnostics. VROOOM 0.1.0 currently reports conformanceVersion = ${conformance_version}.
EOF

export CARGO_INCREMENTAL=0
export CARGO_TARGET_DIR="${target_dir}"
export LC_ALL=C
source_date_epoch="$(git -C "${source_dir}" show -s --format=%ct "${expected_commit}")"
export SOURCE_DATE_EPOCH="${source_date_epoch}"

build_variant() {
  local name="$1"
  shift
  local variant_dir="${rid_output}/${name}"
  mkdir -p "${variant_dir}"
  echo "[build-vrooom-linux] Building ${rid}/${name} (${target_triple})..."
  (
    cd "${source_dir}"
    cargo build --locked "$@"
  )
  local built_so="${target_dir}/release/libvulkan_vrooom.so"
  if [[ ! -f "${built_so}" ]]; then
    echo "Expected built ICD library not found: ${built_so}" >&2
    exit 1
  fi
  install -m 0755 "${built_so}" "${variant_dir}/libvulkan_vrooom.so"
  python3 - "${variant_dir}/vrooom_icd.json" "${api_version}" <<'PY'
import json, sys
from pathlib import Path
Path(sys.argv[1]).write_text(
    json.dumps(
        {
            "file_format_version": "1.0.1",
            "ICD": {
                "library_path": "./libvulkan_vrooom.so",
                "api_version": sys.argv[2],
                "library_arch": "64",
            },
        },
        indent=2,
    )
    + "\n",
    encoding="utf-8",
)
PY
  chmod 0644 "${variant_dir}/vrooom_icd.json"
}

built_variants=()
if [[ "${variant}" == "release" || "${variant}" == "all" ]]; then
  build_variant "release" --workspace --release
  built_variants+=("release")
fi
if [[ "${variant}" == "hardened" || "${variant}" == "all" ]]; then
  build_variant "hardened" -p vrooom-icd --release --features hardened,perfetto,workload-hist
  built_variants+=("hardened")
fi

rustc_ver="$(rustc --version)"
cargo_ver="$(cargo --version)"
clang_ver="$(clang --version | head -n 1)"

{
  echo "project=Google VROOOM"
  echo "repository=${upstream_url}"
  echo "commit=${expected_commit}"
  echo "rid=${rid}"
  echo "target_triple=${target_triple}"
  echo "api_version=${api_version}"
  echo "conformance_version=${conformance_version}"
  echo "license=Apache-2.0"
  echo "copyright=Copyright 2026 Google LLC"
  echo "source_date_epoch=${source_date_epoch}"
  echo "rustc=${rustc_ver}"
  echo "cargo=${cargo_ver}"
  echo "clang=${clang_ver}"
  echo "variants=${built_variants[*]}"
  echo "release_features=default"
  echo "hardened_features=hardened,perfetto,workload-hist"
} > "${rid_output}/BUILD-MANIFEST.txt"

python3 - "${rid_output}" "${rid}" "${expected_commit}" "${api_version}" "${conformance_version}" "${rustc_ver}" "${clang_ver}" "${built_variants[@]}" <<'PY'
import hashlib
import json
import sys
from pathlib import Path

root = Path(sys.argv[1]).resolve()
rid = sys.argv[2]
commit = sys.argv[3]
api_version = sys.argv[4]
conformance_version = sys.argv[5]
rustc_ver = sys.argv[6]
clang_ver = sys.argv[7]
variants = sys.argv[8:]

files = {}
for p in sorted(root.rglob("*")):
    if p.is_file() and p.name not in ("SHA256SUMS", "progpu-native-vrooom-dependency.json"):
        rel = p.relative_to(root).as_posix()
        files[rel] = hashlib.sha256(p.read_bytes()).hexdigest()

receipt = {
    "schemaVersion": 1,
    "project": "Google VROOOM",
    "repository": "https://github.com/google/vrooom.git",
    "revision": commit,
    "rid": rid,
    "apiVersion": api_version,
    "conformanceVersion": conformance_version,
    "license": "Apache-2.0",
    "copyright": "Copyright 2026 Google LLC",
    "rustc": rustc_ver,
    "clang": clang_ver,
    "variants": variants,
    "files": files,
}
receipt_path = root / "progpu-native-vrooom-dependency.json"
receipt_path.write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
files["progpu-native-vrooom-dependency.json"] = hashlib.sha256(receipt_path.read_bytes()).hexdigest()

sums_lines = [f"{digest}  {rel}" for rel, digest in sorted(files.items())]
(root / "SHA256SUMS").write_text("\n".join(sums_lines) + "\n", encoding="utf-8")
PY

verify_staged_dir "${rid_output}" "${rid}"

if [[ -n "${stage_sdk_receipt}" ]]; then
  sdk_license_dir="${stage_sdk_receipt}/runtimes/${rid}/native/licenses/vrooom"
  sdk_meta_dir="${stage_sdk_receipt}/runtimes/${rid}/native/sdk"
  mkdir -p "${sdk_license_dir}" "${sdk_meta_dir}"
  install -m 0644 "${rid_output}/licenses/LICENSE" "${sdk_license_dir}/LICENSE"
  install -m 0644 "${rid_output}/licenses/NOTICE.VROOOM.txt" "${sdk_license_dir}/NOTICE.VROOOM.txt"
  install -m 0644 "${rid_output}/progpu-native-vrooom-dependency.json" "${sdk_meta_dir}/progpu-native-vrooom-dependency.json"
  echo "[build-vrooom-linux] Staged VROOOM Apache-2.0 notice & receipt into ${stage_sdk_receipt}"
fi
