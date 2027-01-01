#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
package_root="${1:-${PROGPU_AVALONIA_REPLACEMENT_OUTPUT:-${repo_root}/artifacts/avalonia-replacement}}"
integration_version="${PROGPU_INTEGRATION_PACKAGE_VERSION:-12.1.1-preview.74}"
renderer_package="${package_root}/ProGPU.A.Rendering.${integration_version}.nupkg"
windowing_package="${package_root}/ProGPU.A.SilkNet.${integration_version}.nupkg"

for package in "${renderer_package}" "${windowing_package}"; do
  if [[ ! -f "${package}" ]]; then
    echo "Exact-source ProGPU package was not found: ${package}" >&2
    exit 2
  fi
done

temporary_root="$(mktemp -d "${TMPDIR:-/tmp}/progpu-avalonia-reflection.XXXXXX")"
trap 'rm -rf "${temporary_root}"' EXIT

renderer_assembly="${temporary_root}/ProGPU.A.Rendering.dll"
windowing_assembly="${temporary_root}/ProGPU.A.SilkNet.dll"
unzip -p \
  "${renderer_package}" \
  "lib/net10.0/ProGPU.A.Rendering.dll" \
  > "${renderer_assembly}"
unzip -p \
  "${windowing_package}" \
  "lib/net10.0/ProGPU.A.SilkNet.dll" \
  > "${windowing_assembly}"

dotnet run \
  --project "${repo_root}/tools/ProGPU.AssemblyContractInspector/ProGPU.AssemblyContractInspector.csproj" \
  --configuration Release \
  -- \
  "${renderer_assembly}" \
  "${windowing_assembly}"
