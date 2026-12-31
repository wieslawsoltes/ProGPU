#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
source "${repo_root}/eng/progpu-package-list.sh"

"${repo_root}/eng/progpu-verify-package-list.sh"

require_text() {
  local file="$1"
  local text="$2"
  if ! grep -Fq "${text}" "${repo_root}/${file}"; then
    echo "Missing '${text}' in ${file}." >&2
    exit 1
  fi
}

require_text ".github/workflows/build.yml" "./eng/progpu-pack.sh"
require_text ".github/workflows/release.yml" "NuGet/login@v1"
require_text ".github/workflows/release.yml" "environment: nuget-org"
require_text ".github/workflows/release.yml" "NUGET_API_KEY"
require_text ".github/workflows/crates-release.yml" "rust-lang/crates-io-auth-action@v1"
require_text ".github/workflows/crates-release.yml" "environment: crates-io"
require_text "docs/release.md" "NuGet"

for package_id in "${progpu_package_ids[@]}"; do
  require_text "README.md" "| \`${package_id}\` |"
  require_text "docs/release.md" "\`${package_id}\`"
done

python3 "${repo_root}/eng/progpu-verify-mt-invariants.py"
python3 -m unittest "${repo_root}/eng/tests/test_mt_invariants.py"

echo "ProGPU documentation/package table verification succeeded."
