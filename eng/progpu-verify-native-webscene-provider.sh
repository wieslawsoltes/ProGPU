#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version_manifest="${repo_root}/eng/progpu-native-dawn.version.json"
provider_source="${PROGPU_NATIVE_WEBSCENE_SOURCE:-${repo_root}/artifacts/webscene-provider-src}"
provider_output="${PROGPU_NATIVE_WEBSCENE_OUTPUT:-${repo_root}/artifacts/webscene-provider-packages}"
dawn_workspace="${PROGPU_NATIVE_WEBSCENE_DAWN_WORKSPACE:-${repo_root}/artifacts/webscene-dawn/osx-arm64}"
build_dir="${PROGPU_NATIVE_BUILD_DIR:-${repo_root}/artifacts/progpu-native/build}"
sample_dir="${PROGPU_NATIVE_SAMPLE_DIR:-${repo_root}/artifacts/progpu-native/sample}"

if [[ "$(uname -s)" != "Darwin" || "$(uname -m)" != "arm64" ]]; then
  echo "The WebScene provider hardware gate requires Darwin/arm64." >&2
  exit 1
fi

provider_repository="$(awk -F'"' '/"providerRepository"/ { print $4; exit }' "${version_manifest}")"
provider_revision="$(awk -F'"' '/"providerRevision"/ { print $4; exit }' "${version_manifest}")"
dawn_revision="$(awk -F'"' '/"dawnRevision"/ { print $4; exit }' "${version_manifest}")"
jinja_repository="$(awk -F'"' '/"jinjaRepository"/ { print $4; exit }' "${version_manifest}")"
jinja_revision="$(awk -F'"' '/"jinjaRevision"/ { print $4; exit }' "${version_manifest}")"
markup_safe_repository="$(awk -F'"' '/"markupSafeRepository"/ { print $4; exit }' "${version_manifest}")"
markup_safe_revision="$(awk -F'"' '/"markupSafeRevision"/ { print $4; exit }' "${version_manifest}")"
if [[ -z "${provider_repository}" ||
      ! "${provider_revision}" =~ ^[0-9a-f]{40}$ ||
      ! "${dawn_revision}" =~ ^[0-9a-f]{40}$ ||
      -z "${jinja_repository}" ||
      ! "${jinja_revision}" =~ ^[0-9a-f]{40}$ ||
      -z "${markup_safe_repository}" ||
      ! "${markup_safe_revision}" =~ ^[0-9a-f]{40}$ ]]; then
  echo "Invalid WebScene provider version manifest: ${version_manifest}" >&2
  exit 1
fi
if [[ ! -f "${build_dir}/CMakeCache.txt" ]]; then
  echo "Configure the native renderer first with ./eng/build-progpu-native.sh." >&2
  echo "Missing CMake cache: ${build_dir}/CMakeCache.txt" >&2
  exit 1
fi

if [[ -e "${provider_source}" && ! -d "${provider_source}/.git" ]]; then
  echo "WebScene provider source is not a Git checkout: ${provider_source}" >&2
  exit 1
fi
if [[ ! -d "${provider_source}/.git" ]]; then
  git clone --filter=blob:none "${provider_repository}" "${provider_source}"
fi
if [[ "$(git -C "${provider_source}" remote get-url origin)" != "${provider_repository}" ]]; then
  echo "WebScene provider checkout has an unexpected origin." >&2
  exit 1
fi
if [[ -n "$(git -C "${provider_source}" status --porcelain --untracked-files=no)" ]]; then
  echo "Refusing to change a modified WebScene provider checkout." >&2
  exit 1
fi
if ! git -C "${provider_source}" cat-file -e \
    "${provider_revision}^{commit}" 2>/dev/null; then
  git -C "${provider_source}" fetch --depth 1 origin "${provider_revision}"
fi
git -C "${provider_source}" checkout --detach --force "${provider_revision}"
if [[ "$(git -C "${provider_source}" rev-parse HEAD)" != "${provider_revision}" ]]; then
  echo "WebScene provider checkout did not resolve to the pinned revision." >&2
  exit 1
fi

# Dawn's dependency helper captures Git output without checking exit codes.
# Prestage its two Python code-generator packages with checked fetches so a
# transient clone failure cannot masquerade as a Jinja API incompatibility.
prefetch_dawn_python_dependency() {
  local name="$1" repository="$2" revision="$3"
  local checkout="${dawn_workspace}/src/third_party/${name}"
  if [[ -e "${checkout}" && ! -d "${checkout}/.git" ]]; then
    echo "Dawn ${name} path is not a Git checkout: ${checkout}" >&2
    return 1
  fi
  if [[ ! -d "${checkout}/.git" ]]; then
    mkdir -p "${checkout}"
    git -C "${checkout}" init
    git -C "${checkout}" remote add origin "${repository}"
  fi
  if [[ "$(git -C "${checkout}" remote get-url origin)" != "${repository}" ||
        -n "$(git -C "${checkout}" status --porcelain --untracked-files=no)" ]]; then
    echo "Dawn ${name} checkout has an unexpected origin or local changes." >&2
    return 1
  fi
  if ! git -C "${checkout}" cat-file -e "${revision}^{commit}" 2>/dev/null; then
    local attempt
    for attempt in 1 2 3; do
      if git -C "${checkout}" fetch --depth 1 origin "${revision}"; then
        break
      fi
      if [[ "${attempt}" == 3 ]]; then
        echo "Unable to fetch pinned Dawn ${name} after three attempts." >&2
        return 1
      fi
      sleep "${attempt}"
    done
  fi
  git -C "${checkout}" checkout --detach --force "${revision}"
  if [[ "$(git -C "${checkout}" rev-parse HEAD)" != "${revision}" ||
        ! -f "${checkout}/__init__.py" ]]; then
    echo "Dawn ${name} did not resolve to its pinned Python package." >&2
    return 1
  fi
}

prefetch_dawn_python_dependency jinja2 "${jinja_repository}" "${jinja_revision}"
prefetch_dawn_python_dependency markupsafe "${markup_safe_repository}" "${markup_safe_revision}"
PYTHONDONTWRITEBYTECODE=1 python3 - "${dawn_workspace}/src/third_party" <<'PY'
import pathlib
import sys

root = pathlib.Path(sys.argv[1]).resolve()
sys.path.insert(1, str(root))
import jinja2
import markupsafe

if (pathlib.Path(jinja2.__file__).resolve().parent != root / "jinja2"
        or pathlib.Path(markupsafe.__file__).resolve().parent != root / "markupsafe"
        or not hasattr(jinja2, "BaseLoader")):
    raise SystemExit("Pinned Dawn Jinja/MarkupSafe import validation failed.")
PY

"${provider_source}/scripts/build-native-gpu-runtime.sh" \
  --rid osx-arm64 \
  --output "${provider_output}" \
  --package-version 0.0.0-provider-test \
  --workspace "${dawn_workspace}" \
  --dawn-revision "${dawn_revision}"

dawn_source="${dawn_workspace}/src"
dawn_include="${dawn_workspace}/install/include/dawn"
provider_include="${provider_source}/experiments/WebScene.NativeEngine.Probe/native"
provider_library="${provider_source}/artifacts/native-gpu-provider-build/osx-arm64/libwebscene_native_gpu.dylib"
if [[ "$(git -C "${dawn_source}" rev-parse HEAD)" != "${dawn_revision}" ]]; then
  echo "WebScene built an unexpected Dawn revision." >&2
  exit 1
fi
if [[ ! -f "${dawn_include}/webgpu.h" ||
      ! -f "${provider_include}/webscene_gpu_provider.h" ||
      ! -f "${provider_library}" ]]; then
  echo "WebScene did not produce the required provider inputs." >&2
  exit 1
fi
provider_library="$(cd "$(dirname "${provider_library}")" && pwd -P)/$(basename "${provider_library}")"

cmake -S "${repo_root}/src/ProGPU.Native" -B "${build_dir}" \
  -DPROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR="${dawn_include}" \
  -DPROGPU_NATIVE_WEBSCENE_PROVIDER_INCLUDE_DIR="${provider_include}" \
  -DPROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY="${provider_library}" \
  -DBUILD_TESTING=ON
cmake --build "${build_dir}" \
  --target progpu_native_webscene_provider_tests \
  --config Release \
  --parallel

mkdir -p "${sample_dir}"
evidence="${sample_dir}/progpu-native-webscene-provider.txt"
python3 "${repo_root}/eng/progpu-webscene-timeout-diagnostics.py" \
  --build-dir "${build_dir}" --sample-dir "${sample_dir}" \
  --provider "${provider_library}"
capture_source="${build_dir}/progpu-native-webscene-provider.ppm"
capture="${sample_dir}/progpu-native-webscene-provider.ppm"
if [[ ! -s "${capture_source}" ]]; then
  echo "The provider hardware gate did not produce its capture." >&2
  exit 1
fi
cmake -E copy_if_different "${capture_source}" "${capture}"
sips -s format png "${capture}" \
  --out "${sample_dir}/progpu-native-webscene-provider.png" >/dev/null

ctest --test-dir "${build_dir}" --build-config Release \
  --tests-regex '^progpu_native_3d_pipeline_demand_tests$' --output-on-failure \
  | tee -a "${evidence}"
cmake -E copy_if_different \
  "${build_dir}/progpu-native-3d-pipeline-demand.rgba" "${sample_dir}/"

ctest --test-dir "${build_dir}" --build-config Release \
  --tests-regex '^progpu_native_mask_pipeline_demand_tests$' --output-on-failure \
  | tee -a "${evidence}"
cmake -E copy_if_different \
  "${build_dir}/progpu-native-mask-pipeline-demand.rgba" "${sample_dir}/"

ctest --test-dir "${build_dir}" --build-config Release \
  --tests-regex '^progpu_native_layer_pipeline_demand_tests$' --no-tests=error \
  --output-on-failure | tee -a "${evidence}"
cmake -E copy_if_different \
  "${build_dir}/progpu-native-layer-pipeline-demand.rgba" "${sample_dir}/"

ctest --test-dir "${build_dir}" --build-config Release \
  --tests-regex '^progpu_native_picture_pipeline_reuse_tests$' --output-on-failure \
  | tee -a "${evidence}"
cmake -E copy_if_different \
  "${build_dir}/progpu-native-picture-pipeline-reuse.rgba" "${sample_dir}/"

managed_runtime="$(mktemp -d /tmp/progpu-native-dawn-managed.XXXXXX)"
managed_packages="$(mktemp -d /tmp/progpu-native-dawn-packages.XXXXXX)"
managed_package_cache="$(mktemp -d /tmp/progpu-native-dawn-cache.XXXXXX)"
cleanup_managed_runtime() {
  rm -rf "${managed_runtime}"
  rm -rf "${managed_packages}"
  rm -rf "${managed_package_cache}"
}
trap cleanup_managed_runtime EXIT
ln -s "${build_dir}/libprogpu_native_dawn.dylib" \
  "${managed_runtime}/libprogpu_native_dawn.dylib"
managed_capture="${sample_dir}/progpu-native-managed-dawn.ppm"
managed_package_version="0.0.0-provider-test.g$(
  git -C "${repo_root}" rev-parse --short=12 HEAD)"
managed_package_projects=(
  ProGPU.Windowing.Abstractions
  ProGPU.Backend
  ProGPU.Backend.Dawn
  ProGPU.WinRT
  ProGPU.Transpiler
  ProGPU.Text.Shaping
  ProGPU.Vector
  ProGPU.Text
  ProGPU.Compute
  ProGPU.Scene
  ProGPU.Fonts.Inter
  ProGPU.Scene.Native
)
for project in "${managed_package_projects[@]}"; do
  dotnet pack "${repo_root}/src/${project}/${project}.csproj" \
    --configuration Release --output "${managed_packages}" \
    -p:Version="${managed_package_version}" \
    -p:PackageVersion="${managed_package_version}"
done
for project in ProGPU.Native.Sdk ProGPU.Backend.Native; do
  dotnet pack "${repo_root}/src/${project}/${project}.csproj" \
    --configuration Release --output "${managed_packages}" \
    -p:Version="${managed_package_version}" \
    -p:PackageVersion="${managed_package_version}" \
    -p:ProGpuNativeSkipRuntimeValidation=true
done
NUGET_PACKAGES="${managed_package_cache}" dotnet restore \
  "${repo_root}/src/ProGPU.Native.ManagedSample/ProGPU.Native.ManagedSample.csproj" \
  --no-cache \
  -p:ProGpuNativeUseProjectReference=false \
  -p:ProGpuNativePackageSource="${managed_packages}" \
  -p:ProGpuNativePackageVersion="${managed_package_version}"
DYLD_LIBRARY_PATH="${managed_runtime}${DYLD_LIBRARY_PATH:+:${DYLD_LIBRARY_PATH}}" \
  NUGET_PACKAGES="${managed_package_cache}" \
  dotnet run \
    --project "${repo_root}/src/ProGPU.Native.ManagedSample/ProGPU.Native.ManagedSample.csproj" \
    --configuration Release --no-restore \
    -p:ProGpuNativeUseProjectReference=false \
    -p:ProGpuNativePackageSource="${managed_packages}" \
    -p:ProGpuNativePackageVersion="${managed_package_version}" -- \
    --dawn --device-loss "--dawn-provider-library=${provider_library}" \
    "${managed_capture}" | tee -a "${evidence}"
if [[ ! -s "${managed_capture}" ]]; then
  echo "The managed Dawn/C++ integration did not produce its capture." >&2
  exit 1
fi
sips -s format png "${managed_capture}" \
  --out "${sample_dir}/progpu-native-managed-dawn.png" >/dev/null

{
  echo "WebScene provider revision: ${provider_revision}"
  echo "Dawn revision: ${dawn_revision}"
  shasum -a 256 "${provider_library}"
  shasum -a 256 "${capture}"
  shasum -a 256 "${managed_capture}"
} | tee -a "${evidence}"

echo "Verified native and managed-hosted ProGPU C++ rendering through WebScene's exact Metal provider."
