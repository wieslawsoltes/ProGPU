#!/usr/bin/env bash

# shellcheck disable=SC2034 # This file is sourced by the pack and publish scripts.
progpu_integration_version_suffix="${PROGPU_INTEGRATION_VERSION_SUFFIX:-}"
if [[ -z "${progpu_integration_version_suffix}" &&
      -n "${PROGPU_PACKAGE_VERSION:-}" &&
      "${PROGPU_PACKAGE_VERSION}" == *-* ]]; then
  progpu_integration_version_suffix="${PROGPU_PACKAGE_VERSION#*-}"
fi
progpu_integration_version_suffix="${progpu_integration_version_suffix:-preview.74}"

progpu_avalonia_package_ids=(
  "ProGPU.A.Rendering"
  "ProGPU.A.SilkNet"
  "ProGPU.A.Rendering"
  "ProGPU.A.SilkNet"
)

progpu_avalonia_package_projects=(
  "src/ProGPU.A.Rendering/ProGPU.A.Rendering.csproj"
  "src/ProGPU.A.SilkNet/ProGPU.A.SilkNet.csproj"
  "src/ProGPU.A.Rendering.V11/ProGPU.A.Rendering.V11.csproj"
  "src/ProGPU.A.SilkNet.V11/ProGPU.A.SilkNet.V11.csproj"
)

progpu_avalonia_package_versions=(
  "12.1.1-${progpu_integration_version_suffix}"
  "12.1.1-${progpu_integration_version_suffix}"
  "11.3.20-${progpu_integration_version_suffix}"
  "11.3.20-${progpu_integration_version_suffix}"
)

if [[ "${#progpu_avalonia_package_ids[@]}" -ne "${#progpu_avalonia_package_projects[@]}" ||
      "${#progpu_avalonia_package_ids[@]}" -ne "${#progpu_avalonia_package_versions[@]}" ]]; then
  echo "ProGPU.A integration package list arrays must have the same length." >&2
  exit 1
fi
