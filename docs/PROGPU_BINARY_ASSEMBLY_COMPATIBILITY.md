# ProGPU binary assembly compatibility

## Scope

This design adds an explicitly opt-in modern .NET compatibility profile for
precompiled libraries whose metadata references the official strong-named
`SkiaSharp` assembly. It changes assembly identity and build/publish asset
selection only. Rendering, shaping, rasterization, scene compilation, shaders,
native interop, and managed/native renderer behavior are unchanged.

> **Note:** Beginning with the trademark-compliance rename (`ProGPU.A*`),
> `ProGPU.BinaryCompatibility` ships **only** `tools/net10.0/SkiaSharp.dll` and
> no longer ships an `Avalonia.Skia.dll` facade. See
> [`docs/avalonia-trademark-deprecation.md`](avalonia-trademark-deprecation.md).

The replacement assembly uses this ceiling identity:

| Contract | Assembly version | Public-key token | Runtime |
| --- | ---: | --- | --- |
| SkiaSharp 4.151.1 package | `4.151.0.0` | `0738eb9f132ed756` | `net10.0` |

CoreCLR can use an already selected assembly to satisfy a request for the
same simple name, culture, and public-key token when the selected version is
equal to or higher than the requested version. The profile therefore accepts
stable official SkiaSharp package releases in this bounded range without a
per-patch setting:

- SkiaSharp 2.80.0 through 4.151.1, covering the released stable 2.x, 3.x,
  and 4.x package bands.

This is a binary identity and shared-contract promise, not a claim that every
historical SkiaSharp API removed between major versions has been re-created.
An unchanged dependency still requires every API it calls to exist in the
current ProGPU SkiaSharp compatibility surface. Prereleases, future versions
above the ceiling, and .NET Framework are not covered.

## Architecture

`ProGPU.SkiaSharp` emits:

```text
SkiaSharp, Version=4.151.0.0, Culture=neutral,
PublicKeyToken=0738eb9f132ed756
```

The `ProGPU.BinaryCompatibility` package contains the identity-compatible
`SkiaSharp.dll` payload under `tools/net10.0`. When the consuming application
sets:

```xml
<PropertyGroup>
  <ProGpuBinaryCompatibility>true</ProGpuBinaryCompatibility>
</PropertyGroup>
```

its transitive target overwrites the final `SkiaSharp.dll` build output after
normal copy resolution and replaces the matching `ResolvedFileToPublish` item
before publish bundling. Compile-time references remain official package
reference assemblies, and third-party binaries remain byte-for-byte unchanged.

## Validation

`tests/ProGPU.BinaryCompatibility.Tests` and
`integration/ProGpuBinaryCompatibility/run.sh` verify:

1. `SkiaSharp.dll` carries the expected strong-name identity
   (`4.151.0.0`, `0738eb9f132ed756`).
2. `ProGPU.BinaryCompatibility` ships `tools/net10.0/SkiaSharp.dll` and does
   **not** contain `Avalonia.Skia.dll`.
3. Precompiled official SkiaSharp 2.x/3.x/4.x consumers execute without
   recompilation and retain identical SHA-256 hashes.
