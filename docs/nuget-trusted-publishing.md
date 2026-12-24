# NuGet.org Trusted Publishing Setup Guide

GitHub Actions workflows, `nuget-org` GitHub Environments (with branch/tag deployment protection policies), and `NUGET_USER` variables are **already configured** across all three repositories (`wieslawsoltes/ProGPU`, `wieslawsoltes/LibreWPF`, and `wieslawsoltes/LibreWinForms`).

You only need to register the **three Trusted Publishing policies** in the NuGet.org web UI below. Until you add them (and remove the legacy `NUGET_API_KEY` secret), the release workflows automatically attempt OIDC login first and fall back to `secrets.NUGET_API_KEY`.

---

## Step 1: Add the 3 Trusted Publishing Policies on NuGet.org

1. Sign in to [https://www.nuget.org](https://www.nuget.org) as **`wieslawsoltes`**.
2. Click your username (top right) -> **Trusted Publishing** (direct link: [https://www.nuget.org/account/trustedpublishing](https://www.nuget.org/account/trustedpublishing)).
3. Click **Create** and add each of the three policies below verbatim:

| Field | Policy 1: ProGPU | Policy 2: LibreWPF | Policy 3: LibreWinForms |
|---|---|---|---|
| **Policy Name** | `ProGPU GitHub Actions Release` | `LibreWPF GitHub Actions Release` | `LibreWinForms GitHub Actions Release` |
| **Package Owner** | `wieslawsoltes` | `wieslawsoltes` | `wieslawsoltes` |
| **Repository Owner** | `wieslawsoltes` | `wieslawsoltes` | `wieslawsoltes` |
| **Repository** | `ProGPU` | `LibreWPF` | `LibreWinForms` |
| **Workflow File** | `release.yml` | `progpu-wpf-release.yml` | `librewinforms-release.yml` |
| **Environment** | `nuget-org` | `nuget-org` | `nuget-org` |

> **Important:** Match the exact casing of Repository (`ProGPU`, `LibreWPF`, `LibreWinForms`), Workflow File (filename only, without `.github/workflows/`), and Environment (`nuget-org`).

---

## Step 2: Verify & Retire the Legacy `NUGET_API_KEY` Secrets

On your next release tag push (`v*`, `librewpf-v*`, or `librewinforms-v*`), check the **Resolve NuGet publish API key** step in the `publish` job logs — it will print:

```text
Using short-lived NuGet.org Trusted Publishing (OIDC) API key.
```

Once verified, delete the legacy static `NUGET_API_KEY` secrets so publishing is 100% passwordless OIDC (failing closed if OIDC is ever unavailable):

```bash
gh secret delete NUGET_API_KEY -R wieslawsoltes/ProGPU
gh secret delete NUGET_API_KEY -R wieslawsoltes/LibreWPF
gh secret delete NUGET_API_KEY -R wieslawsoltes/LibreWinForms
```

You can also revoke the old long-lived API key on [https://www.nuget.org/account/apikeys](https://www.nuget.org/account/apikeys).

---

## What Was Already Configured Automatically (GitHub Side)

- **GitHub Environments (`nuget-org`)** created with custom deployment branch/tag protection policies:
  - `wieslawsoltes/ProGPU`: `branch: main`, `tag: v*`
  - `wieslawsoltes/LibreWPF`: `branch: progpu-rendering-port`, `tag: librewpf-v*`
  - `wieslawsoltes/LibreWinForms`: `branch: librewinforms-progpu-port`, `tag: librewinforms-v*`
- **GitHub Variables**: `NUGET_USER=wieslawsoltes` configured at both repository and `nuget-org` environment level on all three repos.
- **Release Workflows** updated with isolated `publish` jobs (`environment: nuget-org`, `permissions: { contents: write, id-token: write }`) using `NuGet/login@v1`:
  - `wieslawsoltes/ProGPU`: `.github/workflows/release.yml`
  - `wieslawsoltes/LibreWPF`: `.github/workflows/progpu-wpf-release.yml`
  - `wieslawsoltes/LibreWinForms`: `.github/workflows/librewinforms-release.yml`
- **GitHub CLI (`gh`)**: Default repositories configured locally (`gh repo set-default`) across all three checkouts.
