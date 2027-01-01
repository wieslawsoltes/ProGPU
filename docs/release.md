# ProGPU Release Workflow

ProGPU packages are built from the explicit package list in `eng/progpu-package-list.sh`.
The release workflow does not pack samples, tests, diagnostic tools, or framework shim projects.
It also builds the separately versioned Avalonia 11 and 12 integration packages
from `scripts/progpu-package-list.sh`.

## Maintained GitHub Actions workflows

The normal workflow inventory is limited to build, regression testing,
documentation and publication:

| Purpose | Workflow files |
| --- | --- |
| Build, platform rendering and native contracts | `build.yml`, `android-rendering.yml`, `native-contract-generation.yml`, `dawn-system-warp.yml` (called by Build) |
| API and image regression tests | `skiasharp-api-parity.yml`, `winui-api-parity.yml`, `svg-skia-parity.yml`, `svg-system-drawing-parity.yml` |
| Documentation and browser sample deployment | `docs.yml`, `browser-pages.yml` |
| Package publication | `release.yml`, `npm-release.yml` |

One-off diagnostic, reference-capture and scheduled benchmark workflows are
retired. Their command-line tools remain available for explicit investigations;
retiring their automation does not remove normal Build or release gates, change
pixel expectations, or qualify unresolved issues. Retain the original evidence
needed by an open investigation before deleting its workflow run history.

## Preview.70 preparation

Builds require SDK 10.0.403 or a later compatible .NET 10 SDK through
`global.json`. This services the implicit NativeAOT compiler/runtime selected by
the earlier SDK 10.0.201: Microsoft identifies versions before 10.0.14 as affected
by [CVE-2026-111497](https://github.com/dotnet/runtime/security/advisories/GHSA-p3jp-9v83-76w9),
and [the official release inventory](https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json)
associates SDK 10.0.403 with runtime 10.0.14. Existing workflows already consume
`global.json`; the target framework remains .NET 10. Preserve original older
runtime evidence separately: this servicing update does not attribute the
collector/allocation failures or qualify the ARM64 shader candidate.

Preview.70 prepares the merged source soft-wrap-space corrections and the
Avalonia snapshot, WinUI Image, wavefront, chart-series and pipeline-cache
retirement fixes. Their original ownership and five-second lifetime controls
remain intact. The version change aligns all runtime and both Avalonia lanes;
publication still requires the complete final producer Build, companion gates,
coordinated consumer Builds and release/public-package verification.

LibreWPF's portable dispatcher context repair and LibreWinForms' typed portable
paint/pointer-lifetime repair belong to their corresponding source releases.
The tracking epics retain independent Display, native desktop, Linux collector,
allocation-counter and WebScene performance work; advancing a preview version
does not qualify those contracts or replace the original failed evidence.

## Preview.67 integration scope

Preview.66 publication stopped when its native package exceeded NuGet's 250 MiB
request limit. Its immutable tag and nine already-published package versions
remain preserved; it is not a complete coordinated release. Preview.67 separates
static SDK archives into `ProGPU.Native.Sdk`, keeps original runtime/SDK bytes,
receipts and notices, and checks every package and symbol size before upload.
See [publication recovery](https://github.com/wieslawsoltes/ProGPU/issues/369).
The [native SDK package contract](native-sdk-packages.md) describes restoration,
manual CMake extraction and the unchanged qualification requirements.

The coordinated release uses ProGPU `0.1.0-preview.74`, Avalonia integration
versions `12.1.1-preview.74` and `11.3.20-preview.74`, and matching LibreWPF and
LibreWinForms previews. The package manifests, project defaults and consumer
examples advance together so newly built integration packages do not reuse an
already published version or depend on an older ProGPU package set.

The browser npm package has its own version sequence. This release prepares
`progpu-renderer` `0.1.0-preview.2`; `0.1.0-preview.1` is already published and
must not be reused for rebuilt renderer bytes. Publish the exact verified npm
archive from the whole-successful, merged Build through `npm release`, using the
`next` distribution tag. NuGet and npm publication retain their separate package
inventories and verification gates.

The integration retains the original pending PR commits and includes repairs to
physical glyph/source-path coverage, retained rendering and shader ownership,
text source generations, Direct2D state, and desktop window/input lifetimes.
The legacy RaymarchingPrimitives and StarNest sample presets are removed from
the current tree. Published history is preserved under the owner's explicit
exception; [historical provenance cleanup](https://github.com/wieslawsoltes/ProGPU/issues/362)
is tracked separately.

[Release tracking](https://github.com/wieslawsoltes/ProGPU/issues/361) records the
exact successful producer and consumer runs, release commits and remaining work.
Local software-adapter glyph results do not qualify every hardware driver,
Display text policy, popup interaction, or complete source application. Existing
unsupported rendering/input families retain their explicit admission gates;
the companion LibreWPF and LibreWinForms packages require the same qualified
ProGPU source and native runtime closure.

### Software Vulkan Qualification Honesty & VROOOM Promotion Gate (0.8.0)

ProGPU 0.8.0 integrates Google VROOOM (`libvulkan_vrooom.so`, Vulkan `1.4.369`,
`VK_PHYSICAL_DEVICE_TYPE_CPU`, `conformanceVersion = 0.0.0.0`) strictly across the
Khronos Vulkan Loader ICD v7 / Android 18 SP-HAL ABI boundary alongside Mesa Lavapipe
as a dual software-Vulkan CI oracle (`eng/build-vrooom-linux.sh`,
`eng/wgpu-xlib/vrooom-profile/`). Software runs always emit explicit telemetry
(`[Software: Google VROOOM CPU 0.0.0.0]` or `[Software: Mesa Lavapipe CPU]`) and
are automatically rejected by hardware-only qualification gates (`#364`).

VROOOM must **not** be shipped as an optional redistributable desktop fallback
package until all three upstream `google/vrooom` criteria are satisfied and verified:

1. **`VK_EXT_robustness2` (`nullDescriptor`)**: eliminates Naga software image
   bounds-checking workarounds and unlocks null-descriptor WebGPU parity.
2. **Persistent on-disk shader code cache**: pairs with `VK_KHR_pipeline_binary`
   and ProGPU's `*.pgpr` pipeline records so Frame-1 cold Cranelift JIT compilation
   cost is amortized across process launches.
3. **Formal Khronos Vulkan 1.4 CTS certification (`conformanceVersion > 0.0.0.0`)**:
   required before any redistributable fallback can drop the dual-oracle Lavapipe
   co-verification requirement.

Preview.62 advances the successfully published preview.61 boundary with a
second measured optimization round for the ProGPU-backed SkiaSharp compatibility
layer. Avalonia's common bounded SaveLayer containing one analytic rounded
rectangle now retains the exact `PushClip`, `DrawRoundedRect`, `PopClip` stream
in typed fields instead of allocating a general picture-command collection,
transform table, and per-layer typed arrays. A single cleared canvas-local
transient context can be reused by sequential layers; nested layers cannot
borrow an active context and the slot cannot grow into an unbounded pool.

The optimized path preserves geometry, clip and draw transforms, presentation
dependencies, antialiasing, pen semantics, effect ownership, and command order.
All other layer shapes continue through the existing exact compact picture
path. This is a SkiaSharp front-end storage change: the managed and native scene
compilers receive the same expanded commands, so no one-sided renderer change
is required.

## Preview.62 retained SaveLayer optimization closure

The alternating three-process Release comparison uses official SkiaSharp
4.151.0 with 32 warmups and 24 samples in each process. All 62 semantic
checksums match. The `avalonia-layer-recording` median improves from 3,847.625
to 2,673.188 ns/op (-30.5%), p95 from 14,958.313 to 4,333.313 ns/op (-71.0%),
and managed allocation from 8,189 to 6,131 B/op (-25.1%). The ProGPU-to-official
median ratio improves from 6.808 to 4.512; official allocation counters exclude
native Skia command storage, so they are not treated as equal total-memory
accounting.

Matched 50,000-operation Xcode Allocations/VM Tracker, Time Profiler, and Metal
System Trace captures preserve the checksum. Managed allocation falls from
3,309 to 1,205 B/op (-63.6%); persistent heap plus anonymous VM changes by
+0.16%, with zero target Metal resources, submissions, waits, spills, potential
hangs, hang risks, or command-buffer errors. The Release validation includes
the 110-test `SkCanvasStateTests` suite, 3,809 core tests, 240 headless tests,
Avalonia and Silk.NET contract lanes, and the official
SkiaSharp metadata gate at 4,222/4,222 with zero missing declarations. Detailed
research, complexity, rejected experiments, and profiler evidence are recorded
in `docs/AVALONIA_SKIA_RETAINED_COMMAND_STREAM_RESEARCH.md`.

## Compatibility and continuation

WinUI remains at 4,952 exact of 16,579 official declarations with 11,627
remaining. SkiaSharp's official metadata
ledger remains closed at 4,222/4,222 with zero missing. The compatibility profile continues to accept stable SkiaSharp 2.x through
4.151.1 without rewriting consumer assemblies. Its limits and clean-room
provenance remain recorded in `docs/PROGPU_BINARY_ASSEMBLY_COMPATIBILITY.md`; detailed continuation work is
pinned in `docs/WINUI_API_PARITY.md` and `docs/SKIASHARP_API_PARITY.md`.

## NuGet Packages

- `ProGPU.Backend`
- `ProGPU.Windowing.Abstractions`
- `ProGPU.Rendering.Abstractions`
- `ProGPU.FerroUI.Interop`
- `ProGPU.Windowing.FerroUI`
- `ProGPU.Rendering.FerroUI`
- `ProGPU.Backend.Dx12`
- `ProGPU.Backend.Native`
- `ProGPU.Native.Sdk`
- `ProGPU.Backend.Dawn`
- `ProGPU.Media`
- `ProGPU.Media.Editing`
- `ProGPU.Media.Scene`
- `ProGPU.WinRT`
- `ProGPU.Windows.Media`
- `ProGPU.Linux.Media`
- `ProGPU.Text.Shaping`
- `ProGPU.Browser`
- `ProGPU.DirectX`
- `ProGPU.Direct2D`
- `ProGPU.Transpiler`
- `ProGPU.Compute`
- `ProGPU.Vector`
- `ProGPU.Text`
- `ProGPU.Fonts.Inter`
- `ProGPU.Fonts.Noto`
- `ProGPU.Scene`
- `ProGPU.Scene.Native`
- `ProGPU.Layout`
- `ProGPU.Virtualization`
- `ProGPU.Win2D`
- `ProGPU.RichText`
- `ProGPU.WinUI`
- `ProGPU.WinUI.Themes.Fluent`
- `ProGPU.WinUI.Charts`
- `ProGPU.A`
- `ProGPU.Uno`
- `ProGPU.Dxf`
- `ProGPU.SkiaSharp`
- `ProGPU.BinaryCompatibility`
- `ProGPU.System.Drawing.Common`
- `LibreWPF.Interop`
- `ProGPU.Android`
- `ProGPU.iOS`
- `ProGPU.Android.Media`
- `ProGPU.Apple.Media`

## ProGPU.A Integration Packages (for Avalonia®)

- `ProGPU.A.Rendering` `12.1.1-preview.74`
- `ProGPU.A.SilkNet` `12.1.1-preview.74`
- `ProGPU.A.Rendering` `11.3.20-preview.74`
- `ProGPU.A.SilkNet` `11.3.20-preview.74`

These packages replace the deprecated `ProGPU.Avalonia.Rendering` and
`ProGPU.Avalonia.SilkNet` packages (see
[`docs/avalonia-trademark-deprecation.md`](avalonia-trademark-deprecation.md)).
They are packed on the portable runner and published after the matching ProGPU
runtime package set so their exact ProGPU dependencies are available first.

*Avalonia is a registered trademark of AvaloniaUI OÜ.*

## Local Package Build

```bash
PROGPU_PACKAGE_VERSION=0.1.0-preview.74 ./eng/progpu-pack.sh
PROGPU_PACKAGE_OUTPUT=artifacts/packages-avalonia/Release ./scripts/progpu-pack.sh
```

The script writes packages and symbol packages to `artifacts/packages/Release` by default.
Set `PROGPU_PACKAGE_OUTPUT` to use a different folder.
The default `all` group requires macOS with the Android and iOS workloads. Linux
can validate the portable set with `PROGPU_PACKAGE_GROUP=portable`; use
`PROGPU_PACKAGE_GROUP=mobile` on macOS for the two mobile host packages. The
release workflow combines and re-verifies both outputs before publishing.

## Local Package Publishing

`eng/progpu-publish.sh` packs the explicit shipping package set and pushes each package with `--skip-duplicate`; `dotnet nuget push` discovers and uploads the matching symbol package automatically. It requires the API key in the environment and never writes the key to the repository:

```bash
read -rsp "NuGet API key: " NUGET_API_KEY
export NUGET_API_KEY
PROGPU_PACKAGE_VERSION=0.1.0-preview.74 ./eng/progpu-publish.sh
./scripts/progpu-publish.sh
unset NUGET_API_KEY
```

The runtime publisher completes before the Avalonia integration publisher so
the latter's exact ProGPU dependencies are available first. Both targets
default to NuGet.org. Set `NUGET_SOURCE` to publish to another v3-compatible
feed.

## GitHub Actions

- `Build` restores, builds, and runs the main ProGPU test project on Linux, macOS, and Windows, packs portable packages on Linux, and packs mobile packages on macOS.
- `Docs` verifies that README/package documentation stays in sync with the release package list.
- `Browser Pages` publishes the shared browser gallery with WebAssembly AOT and deploys it to GitHub Pages after changes reach `main`.
- `Release` validates and packs portable packages and the Avalonia integration lanes on Linux, packs mobile packages on macOS, verifies the combined runtime dependency closure, publishes runtime packages followed by Avalonia packages, and creates a tag-driven GitHub Release.

Manual releases use `workflow_dispatch` with a package version. Tag releases use tags named `v*`,
for example `v0.1.0-preview.74`.

## NuGet Publishing

Publishing to NuGet.org is intentionally gated:

- Manual workflow runs push only when the `publish` input is true.
- Tag runs that match `v*` push after validation.
- The `publish` job uses GitHub Environment `nuget-org` with `id-token: write` and `NuGet/login@v1` (NuGet.org Trusted Publishing OIDC, using `vars.NUGET_USER`), falling back to `secrets.NUGET_API_KEY` only while transitioning to Trusted Publishing. Rust crates use `.github/workflows/crates-release.yml` with GitHub Environment `crates-io` and `rust-lang/crates-io-auth-action@v1`. See [docs/trusted-publishing.md](trusted-publishing.md).

The publish step uses `dotnet nuget push --skip-duplicate` against `https://api.nuget.org/v3/index.json`.
Tag runs create the matching GitHub Release with `gh release create --generate-notes` and attach the built `.nupkg` and `.snupkg` assets.
