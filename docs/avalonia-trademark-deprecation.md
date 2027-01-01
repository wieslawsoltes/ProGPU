# ProGPU.A Migration and Deprecation Notice (Trademark Compliance)

In compliance with the **AvaloniaUI OÜ Trademark Guidelines (v1.1)**, ProGPU
has renamed its integration packages, assemblies, and namespaces so that no
shipped NuGet package ID, `.dll` filename, assembly name, or C# namespace
contains the `Avalonia` mark.

> *Avalonia is a registered trademark of AvaloniaUI OÜ. ProGPU is an independent open-source project and is not affiliated with, sponsored by, or endorsed by AvaloniaUI OÜ.*

## Package, Assembly, and Namespace Mapping

| Deprecated Package ID | Replacement Package ID | Old Assembly / DLL | New Assembly / DLL | Old Namespaces | New Namespace |
| --- | --- | --- | --- | --- | --- |
| `ProGPU.Avalonia` | **`ProGPU.A`** | `ProGPU.Avalonia.dll` | **`ProGPU.A.dll`** | `ProGPU.Avalonia` | **`ProGPU.A`** |
| `ProGPU.Avalonia.Rendering` | **`ProGPU.A.Rendering`** | `Avalonia.ProGpu.dll` | **`ProGPU.A.Rendering.dll`** | `Avalonia.ProGpu`, `Avalonia`, `Avalonia.Skia` | **`ProGPU.A.Rendering`** |
| `ProGPU.Avalonia.SilkNet` | **`ProGPU.A.SilkNet`** | `Avalonia.SilkNet.dll` | **`ProGPU.A.SilkNet.dll`** | `Avalonia.SilkNet`, `Avalonia` | **`ProGPU.A.SilkNet`** |
| `ProGPU.BinaryCompatibility` (`<= 0.1.0-preview.79`) | **`ProGPU.BinaryCompatibility` (`>= 0.1.0-preview.80`)** | `tools/net10.0/Avalonia.Skia.dll` (removed) | `tools/net10.0/SkiaSharp.dll` only | — | — |

## Public Type Renames (`ProGPU.A`)

| Old Type Name (`ProGPU.Avalonia`) | New Type Name (`ProGPU.A`) |
| --- | --- |
| `ProGPU.Avalonia.AvaloniaInputBridge` | `ProGPU.A.ProGpuAInputBridge` |
| `ProGPU.Avalonia.ProGpuAvaloniaPresentationMode` | `ProGPU.A.ProGpuAPresentationMode` |
| `ProGPU.Avalonia.ProGpuAvaloniaHostFrameState` | `ProGPU.A.ProGpuAHostFrameState` |
| `ProGPU.Avalonia.ProGpuHostControl` | `ProGPU.A.ProGpuHostControl` |
| `ProGPU.Avalonia.GpuSharingInterop` | `ProGPU.A.GpuSharingInterop` |

## Migrating Consuming Applications

1. Replace NuGet package references:

```xml
<ItemGroup>
  <!-- Before -->
  <!-- <PackageReference Include="ProGPU.Avalonia.Rendering" Version="12.1.1-preview.74" /> -->
  <!-- <PackageReference Include="ProGPU.Avalonia.SilkNet" Version="12.1.1-preview.74" /> -->

  <!-- After -->
  <PackageReference Include="ProGPU.A.Rendering" Version="12.1.1-preview.80" />
  <PackageReference Include="ProGPU.A.SilkNet" Version="12.1.1-preview.80" />
</ItemGroup>
```

2. Update C# `using` directives (and XAML `clr-namespace` for `ProGPU.A`):

```csharp
using Avalonia;
using ProGPU.A;
using ProGPU.A.Rendering;
using ProGPU.A.SilkNet;

public static AppBuilder BuildAvaloniaApp() =>
    AppBuilder.Configure<App>()
        .UseSilkNet()
        .UseProGpu()
        .UseProGpuTextShaping()
        .WithInterFont();
```

In XAML (when hosting `ProGpuHostControl`):

```xml
xmlns:progpu="clr-namespace:ProGPU.A;assembly=ProGPU.A"
```

## NuGet.org Deprecation Checklist (Package Owner)

Once `ProGPU.A`, `ProGPU.A.Rendering`, `ProGPU.A.SilkNet`, and the updated
`ProGPU.BinaryCompatibility` are live on NuGet.org, mark the legacy packages as
deprecated (and unlist prior versions where required) from
`https://www.nuget.org/account/Packages` → **Manage Package** → **Deprecation**:

1. **`ProGPU.Avalonia`** (all versions `<= 0.1.0-preview.79`):
   - Reason: **Legacy / Other**
   - Alternate package: **`ProGPU.A`**
   - Message: `Deprecated for trademark compliance. Migrate to ProGPU.A (ProGPU.A.dll, namespace ProGPU.A).`
   - Also unlist all versions under **Listing** if required.
2. **`ProGPU.Avalonia.Rendering`** (all versions `<= 12.1.1-preview.74` and `11.3.20-preview.74`):
   - Reason: **Legacy / Other**
   - Alternate package: **`ProGPU.A.Rendering`**
   - Message: `Deprecated for trademark compliance (replaced Avalonia.ProGpu.dll). Migrate to ProGPU.A.Rendering (ProGPU.A.Rendering.dll, namespace ProGPU.A.Rendering).`
   - Also unlist all versions under **Listing** if required.
3. **`ProGPU.Avalonia.SilkNet`** (all versions `<= 12.1.1-preview.74` and `11.3.20-preview.74`):
   - Reason: **Legacy / Other**
   - Alternate package: **`ProGPU.A.SilkNet`**
   - Message: `Deprecated for trademark compliance (replaced Avalonia.SilkNet.dll). Migrate to ProGPU.A.SilkNet (ProGPU.A.SilkNet.dll, namespace ProGPU.A.SilkNet).`
   - Also unlist all versions under **Listing** if required.
4. **`ProGPU.BinaryCompatibility`** (only legacy versions `<= 0.1.0-preview.79` that bundled `Avalonia.Skia.dll`):
   - Reason: **Legacy / Other** (select versions `<= 0.1.0-preview.79`)
   - Alternate package: **`ProGPU.BinaryCompatibility`** (`>= 0.1.0-preview.80`)
   - Message: `Versions <= 0.1.0-preview.79 bundled Avalonia.Skia.dll and are deprecated for trademark compliance. Upgrade to >= 0.1.0-preview.80 (SkiaSharp.dll compatibility only).`
   - Also unlist versions `<= 0.1.0-preview.79` under **Listing**.
