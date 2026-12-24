# Trusted Publishing Setup Guide (NuGet.org & crates.io)

All GitHub-side configuration — GitHub Environments (`nuget-org` and `crates-io`) with custom branch/tag deployment protection policies, `NUGET_USER` variables, `id-token: write` OIDC permissions, and release workflows — is **already configured** across `wieslawsoltes/ProGPU`, `wieslawsoltes/LibreWPF`, and `wieslawsoltes/LibreWinForms`.

You only need to register the policies in the **NuGet.org** and **crates.io** web UIs below.

---

## Part 1: NuGet.org Trusted Publishing (All 3 Repositories)

1. Sign in to [https://www.nuget.org](https://www.nuget.org) as **`wieslawsoltes`**.
2. Open **Account -> Trusted Publishing**: [https://www.nuget.org/account/trustedpublishing](https://www.nuget.org/account/trustedpublishing).
3. Click **Create** and add each of the three policies below verbatim:

| Field | Policy 1: ProGPU | Policy 2: LibreWPF | Policy 3: LibreWinForms |
|---|---|---|---|
| **Policy Name** | `ProGPU GitHub Actions Release` | `LibreWPF GitHub Actions Release` | `LibreWinForms GitHub Actions Release` |
| **Package Owner** | `wieslawsoltes` | `wieslawsoltes` | `wieslawsoltes` |
| **Repository Owner** | `wieslawsoltes` | `wieslawsoltes` | `wieslawsoltes` |
| **Repository** | `ProGPU` | `LibreWPF` | `LibreWinForms` |
| **Workflow File** | `release.yml` | `progpu-wpf-release.yml` | `librewinforms-release.yml` |
| **Environment** | `nuget-org` | `nuget-org` | `nuget-org` |

> **Status:** `ProGPU` NuGet.org Trusted Publishing (OIDC) is **already active and verified live** (confirmed via `Using short-lived NuGet.org Trusted Publishing (OIDC) API key.` during `ProGPU v0.1.0-preview.71`). Ensure Policies 2 (`LibreWPF`) and 3 (`LibreWinForms`) are also registered in the NuGet.org UI below.

> **Important:** Use the workflow filename only (without `.github/workflows/`) and exact repository casing (`ProGPU`, `LibreWPF`, `LibreWinForms`).

### Verify & Retire Legacy `NUGET_API_KEY` Secrets

On the next tag release (`v*`, `librewpf-v*`, `librewinforms-v*`), check the **Resolve NuGet publish API key** step log for:

```text
Using short-lived NuGet.org Trusted Publishing (OIDC) API key.
```

Once confirmed, delete the static `NUGET_API_KEY` secrets so workflows fail closed on OIDC-only authentication:

```bash
gh secret delete NUGET_API_KEY -R wieslawsoltes/ProGPU
gh secret delete NUGET_API_KEY -R wieslawsoltes/LibreWPF
gh secret delete NUGET_API_KEY -R wieslawsoltes/LibreWinForms
```

Then revoke the old API key at [https://www.nuget.org/account/apikeys](https://www.nuget.org/account/apikeys).

---

## Part 2: crates.io Trusted Publishing (`wieslawsoltes/ProGPU`)

The ProGPU Rust workspace publishes five crates in strict dependency order via `.github/workflows/crates-release.yml`:
1. `progpu-core` — foundational analytic geometry, 56-byte `VectorVertex` ABI, and `CoreError` (zero GPU/text/image deps)
2. `progpu-raytracing` — multi-tier WebGPU 31 ray tracing engine (RT pipelines, inline ray queries, compute SAH-BVH, and CPU reference; zero dep on `progpu`)
3. `progpu-freetype` — exclusive safe binding to ProGPU's verified signed FreeType build (`PROGPU_FREETYPE_MANIFEST`)
4. `progpu-windows-path` — zero-dependency Windows desktop code-page path adapter
5. `progpu` — complete pure-Rust ProGPU rendering engine & facade re-exporting `progpu-core` and `progpu-raytracing`

> **Note on C++ FFI binding crates (`progpu-native-sys`, `progpu-native`):** These live under `bindings/rust/` and currently depend on a git pin (`FerroUI/wgpu-native`) for static WebGPU linking, so they are consumed via git/path until `wgpu-native` publishes a crates.io release.

> **Important (first-time crate creation on crates.io):** crates.io Trusted Publishing attaches to existing crates — brand-new crates must be published once manually before their Trusted Publishing settings page appears (or using a temporary scoped `publish-new` token).

### Step 2A: Initial Publish of New Crates (Already Completed!)

All five crates have **already been published at `0.1.0`** and verified live (HTTP 200) on crates.io:
- `https://crates.io/crates/progpu-core` (`0.1.0`)
- `https://crates.io/crates/progpu-raytracing` (`0.1.0`)
- `https://crates.io/crates/progpu-freetype` (`0.1.0`)
- `https://crates.io/crates/progpu-windows-path` (`0.1.0`)
- `https://crates.io/crates/progpu` (`0.1.0`)

You can jump straight to **Step 2B** below to attach the GitHub Actions Trusted Publishing policy to each crate.

### Step 2B: Add Trusted Publishing Policy on crates.io

For **each** of the five crates (`progpu-core`, `progpu-raytracing`, `progpu-freetype`, `progpu-windows-path`, `progpu`):

1. Open `https://crates.io/crates/<crate-name>/settings` (signed in as crate owner).
2. Under **Trusted Publishing**, click **Add** -> **GitHub Actions**.
3. Fill in these exact values:

| Field | Value |
|---|---|
| **Repository owner** | `wieslawsoltes` |
| **Repository name** | `ProGPU` |
| **Workflow filename** | `crates-release.yml` |
| **Environment name** | `crates-io` |

4. Save. Subsequent releases triggered via tag `rust-v*` (or `workflow_dispatch` on `main` with `dry_run: false`) will authenticate automatically via `rust-lang/crates-io-auth-action@v1` with **zero static secrets**.

### Optional: Clean Up Any Temporary `CARGO_REGISTRY_TOKEN`

If you added a temporary `CARGO_REGISTRY_TOKEN` secret for initial bootstrap, remove it once Trusted Publishing is active:

```bash
gh secret delete CARGO_REGISTRY_TOKEN -R wieslawsoltes/ProGPU
```

---

## Summary of What Was Already Configured Automatically

- **GitHub Environments & Branch/Tag Protection Policies** (created via `gh api`):
  - `wieslawsoltes/ProGPU` -> `nuget-org` (`branch: main`, `tag: v*`)
  - `wieslawsoltes/ProGPU` -> `crates-io` (`branch: main`, `tag: rust-v*`, `tag: v*`)
  - `wieslawsoltes/LibreWPF` -> `nuget-org` (`branch: progpu-rendering-port`, `tag: librewpf-v*`)
  - `wieslawsoltes/LibreWinForms` -> `nuget-org` (`branch: librewinforms-progpu-port`, `tag: librewinforms-v*`)
- **GitHub Variables**: `NUGET_USER=wieslawsoltes` set at repo and `nuget-org` environment level on all three repos.
- **Workflows**:
  - `wieslawsoltes/ProGPU/.github/workflows/release.yml` (`NuGet/login@v1` + `nuget-org` + `id-token: write`)
  - `wieslawsoltes/ProGPU/.github/workflows/crates-release.yml` (`rust-lang/crates-io-auth-action@v1` + `crates-io` + `id-token: write`)
  - `wieslawsoltes/LibreWPF/.github/workflows/progpu-wpf-release.yml` (`NuGet/login@v1` + `nuget-org` + `id-token: write`)
  - `wieslawsoltes/LibreWinForms/.github/workflows/librewinforms-release.yml` (`NuGet/login@v1` + `nuget-org` + `id-token: write`)
- **GitHub CLI (`gh`)**: Default repositories configured locally across all three checkouts (`gh repo set-default`).
