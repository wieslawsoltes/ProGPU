#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
dotnet="${repo_root}/.dotnet/dotnet"
if [[ ! -x "${dotnet}" ]]; then
  dotnet="dotnet"
fi

staging_root="${PROGPU_FERROUI_NATIVE_STAGING:-${repo_root}/artifacts/ferroui-host-capi}"
package_version="${PROGPU_PACKAGE_VERSION:-0.1.0-preview.75}"
package_output="${PROGPU_PACKAGE_OUTPUT:-${repo_root}/artifacts/packages/Release}"
requested_rids="${PROGPU_FERROUI_RIDS:-win-x64 win-arm64 linux-x64 linux-arm64 osx-arm64 osx-x64 android ios browser-wasm}"

mkdir -p "${package_output}"
package_output="$(cd "${package_output}" && pwd)"
if [[ -d "${staging_root}" ]]; then
  staging_root="$(cd "${staging_root}" && pwd)"
fi
packed=0

for rid in ${requested_rids}; do
  has_payload=0
  case "${rid}" in
    android)
      if [[ -f "${staging_root}/android-arm64/libferroui_host_capi.so" \
         || -f "${staging_root}/android-arm64/lib/arm64-v8a/libferroui_host_capi.so" \
         || -f "${staging_root}/android-arm64/runtimes/android-arm64/native/libferroui_host_capi.so" \
         || -f "${staging_root}/android-x64/libferroui_host_capi.so" \
         || -f "${staging_root}/android-x64/lib/x86_64/libferroui_host_capi.so" \
         || -f "${staging_root}/android-x64/runtimes/android-x64/native/libferroui_host_capi.so" ]]; then
        has_payload=1
      fi
      ;;
    ios)
      if [[ -d "${staging_root}/ios/ferroui_host_capi.xcframework" \
         || -f "${staging_root}/ios-arm64/libferroui_host_capi.a" \
         || -f "${staging_root}/ios-arm64/runtimes/ios-arm64/native/libferroui_host_capi.a" \
         || -f "${staging_root}/iossimulator-arm64/libferroui_host_capi.a" \
         || -f "${staging_root}/iossimulator-arm64/runtimes/iossimulator-arm64/native/libferroui_host_capi.a" ]]; then
        has_payload=1
      fi
      ;;
    browser-wasm)
      if [[ -f "${staging_root}/browser-wasm/libferroui_host_capi.a" \
         || -f "${staging_root}/browser-wasm/buildTransitive/browser-wasm/libferroui_host_capi.a" \
         || -f "${staging_root}/browser-wasm/runtimes/browser-wasm/native/libferroui_host_capi.a" ]]; then
        has_payload=1
      fi
      ;;
    *)
      if [[ -f "${staging_root}/${rid}/ferroui_host_capi.dll" \
         || -f "${staging_root}/${rid}/runtimes/${rid}/native/ferroui_host_capi.dll" \
         || -f "${staging_root}/${rid}/libferroui_host_capi.so" \
         || -f "${staging_root}/${rid}/runtimes/${rid}/native/libferroui_host_capi.so" \
         || -f "${staging_root}/${rid}/libferroui_host_capi.dylib" \
         || -f "${staging_root}/${rid}/runtimes/${rid}/native/libferroui_host_capi.dylib" ]]; then
        has_payload=1
      fi
      ;;
  esac

  if [[ "${has_payload}" -eq 0 ]]; then
    echo "Skipping ProGPU.FerroUI.Runtime.${rid} (no staged payload under ${staging_root})"
    continue
  fi

  echo "Packing ProGPU.FerroUI.Runtime.${rid} ${package_version}..."
  "${dotnet}" pack "${repo_root}/packaging/ProGPU.FerroUI.Runtime/ProGPU.FerroUI.Runtime.Rid.csproj" \
    --configuration Release \
    --output "${package_output}" \
    --verbosity minimal \
    -p:Version="${package_version}" \
    -p:PackageVersion="${package_version}" \
    -p:ProGpuFerroUiRuntimeRid="${rid}" \
    -p:ProGpuFerroUiNativeStagingRoot="${staging_root}"

  nupkg_path="${package_output}/ProGPU.FerroUI.Runtime.${rid}.${package_version}.nupkg"
  python3 - "${rid}" "${nupkg_path}" <<'PY'
import sys, zipfile
rid, nupkg = sys.argv[1], sys.argv[2]
with zipfile.ZipFile(nupkg, "r") as z:
    entries = {info.filename: info.file_size for info in z.infolist()}
if rid == "browser-wasm":
    matches = [k for k, sz in entries.items() if k.endswith("ferroui_host_capi.a") and sz > 0]
    js_libs = [k for k, sz in entries.items() if k.endswith("progpu-browser-bridge.lib.js") and sz > 0]
    if not js_libs:
        raise SystemExit(
            f"ERROR: {nupkg} is missing buildTransitive/progpu-browser-bridge.lib.js. "
            f"Archive entries: {sorted(entries.keys())}"
        )
    matches.extend(js_libs)
elif rid == "android":
    matches = [k for k, sz in entries.items() if k.startswith("runtimes/android-") and k.endswith("/native/libferroui_host_capi.so") and sz > 0]
elif rid == "ios":
    matches = [k for k, sz in entries.items() if k.startswith("runtimes/ios") and ("ferroui_host_capi" in k) and sz > 0]
else:
    matches = [k for k, sz in entries.items() if k.startswith(f"runtimes/{rid}/native/") and ("ferroui_host_capi" in k) and sz > 0]
if not matches:
    raise SystemExit(
        f"ERROR: {nupkg} contains NO native ferroui_host_capi payload for RID '{rid}'. "
        f"Archive entries: {sorted(entries.keys())}"
    )
for m in sorted(matches):
    print(f"  verified payload: {m} ({entries[m]:,} bytes)")
PY
  packed=$((packed + 1))
done

if [[ "${packed}" -eq 0 ]]; then
  echo "No ProGPU.FerroUI.Runtime.* packages were packed. Stage native payloads into ${staging_root} first." >&2
  exit 1
fi

echo "Packed ${packed} ProGPU.FerroUI.Runtime.* package(s) into ${package_output}."
