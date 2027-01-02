# End-to-End Linear Color Management & HDR Swapchains

This document specifies ProGPU's end-to-end linear-light color management, wide-gamut & HDR swapchain negotiation, ICC v2/v4 color transforms, and shader-based tone mapping architecture across `ProGPU.Backend`, `ProGPU.Scene`, `ProGPU.Media`, `ProGPU.Media.Editing`, `ProGPU.Media.Scene`, `SkiaSharp`, and `ProGPU.Win2D`.

---

## 1. Motivation & Design Goals

Traditional 2D/UI compositors blend directly in gamma-encoded 8-bit sRGB buffers, producing:
- Dark seams along anti-aliased edges and alpha-blended shapes (for example, 50% sRGB red over sRGB green yields sRGB `(0.5, 0.5, 0)` instead of physically linear `(0.735, 0.735, 0)`).
- Muddy dark midpoints on gradients and Gaussian blurs.
- Banding and gamut clipping on wide-gamut OLED and Apple Liquid Retina XDR / Pro Display XDR displays.
- Hard white clipping when compositing HDR video (PQ/HLG) or creative specular highlights (> 1.0 paper white).

ProGPU addresses this end-to-end while keeping **opt-in backward compatibility**:
- **`LegacySrgb` remains the default** on both `WgpuContext` and `Compositor`, preserving existing 8-bit sRGB pixel output bit-for-bit.
- Enabling linear color management switches the entire compositor to an **`Rgba16float` (IEEE 754 binary16) linear-light working pipeline**, converts all brushes, gradients, text, vertex meshes, layers, blurs, backdrop materials, and tagged textures into the configured working gamut (`LinearSrgb`, `LinearDisplayP3`, or `LinearRec2020`), and finishes with a single-pass GPU **color-management resolve** (`ColorManagementResolve.wgsl`) supporting ICC 3D LUTs, gamut compression, 7 tone-mapping operators, and HDR/SDR display output encoding.

---

## 2. Core Color Management Engine (`ProGPU.Backend`)

### 2.1 Color Spaces & Chromatic Adaptation (`ProGpuColorSpace.cs`)
- **Gamuts & D50 PCS Matrices (`ColorMatrix3x3`)**: Built-in Bradford-adapted RGB ↔ CIE XYZ (D50) matrices for sRGB / BT.709, Display-P3, ITU-R BT.2020, Adobe RGB (1998), and ProPhoto RGB, plus dynamic `CreateRgbToXyzD50(...)` and `CreateBradfordAdaptation(...)`.
- **Signed Extended Transfer Functions (`ColorTransferParameters`)**:
  - `Linear`, `Srgb` (IEC 61966-2-1), `Bt709`, `Gamma22`, `Gamma24`, `Gamma26`, `Parametric` (ICC `para` 7-parameter piecewise curve), `Pq` (SMPTE ST.2084), and `Hlg` (ITU-R BT.2100 with coupled luminance OOTF).
  - Piecewise / gamma transfers evaluate symmetrically (`sign(x) * f(|x|)`) so extended-range scRGB / Apple EDR values (< 0 or > 1) survive round-trips without clipping.
- **Display Luminance Metadata (`HdrDisplayMetadata`)**: Carries `PaperWhiteNits` (default 203 nits per ITU-R BT.2408), `MaxLuminanceNits`, `MinLuminanceNits`, `MaxContentLightLevelNits` (MaxCLL), `MaxFrameAverageLightLevelNits` (MaxFALL), and `OutputReferenceWhiteNits` (80 nits for Windows DXGI scRGB vs. 203 nits for Apple EDR).
  - `EdrHeadroom = MaxLuminanceNits / PaperWhiteNits`
  - `LinearOutputScale = PaperWhiteNits / OutputReferenceWhiteNits` (`203/80 = 2.5375` on Windows scRGB, `1.0` on Apple EDR).

### 2.2 ICC v2/v4 Profile Parser, Serializer & Transform Engine (`IccColorProfile.cs`, `IccColorTransform.cs`)
- **Zero-dependency, bounds-checked binary ICC v2/v4 parser**:
  - Tags: `desc`/`mluc`, `wtpt`, `chad`, `rXYZ`/`gXYZ`/`bXYZ`, `rTRC`/`gTRC`/`bTRC`/`kTRC`, `cICP`, `A2B0`–`A2B2`, `B2A0`–`B2A2`.
  - Curve encodings: `curv` (identity, u8Fixed8 gamma, sampled 1D LUT with linear interpolation) and `para` Types 0–4.
  - Multi-dimensional LUTs: `mft1` (8-bit), `mft2` (16-bit), `mAB `, and `mBA ` with trilinear/quadrilinear CLUT interpolation and both CIE XYZ D50 (`u1Fixed15`) and CIE Lab D50 (v2/v4) PCS conversion.
- **ICC v4 Serializer**: `IccColorProfile.CreateFromColorSpace(ProGpuColorSpace)` generates spec-compliant ICC v4.3 profiles (including `cICP` tags for HDR/PQ/HLG spaces) suitable for embedding in PNG `iCCP` chunks or exporting to external tools.
- **Rendering Intents & GPU 3D LUT Baking (`IccColorTransform`)**:
  - Fast analytical path (`EOTF → 3×3 matrix → OETF`) whenever both profiles are uniform parametric RGB matrix-shapers.
  - Full PCS pipeline (`Source → D50 XYZ/Lab → Absolute Colorimetric white-point scaling if requested → Destination`) for CLUT, sampled-curve, grayscale, or CMYK profiles.
  - `Bake3DLut(gridSize: 33, usePqShaperDomain: ...)` packs an `Rgba16float` 33³ 3D texture (with optional PQ shaper domain for HDR > 1.0 inputs) uploaded once per transform hash to `GpuColorManagementProcessor` for O(1) hardware trilinear lookup in WGSL.

### 2.3 Shader-Based Tone Mapping (`ToneMapping.cs`, `ColorManagementResolve.wgsl`)
Seven operators implemented with CPU ↔ WGSL parity (all operating in linear light normalized to `1.0 = PaperWhiteNits`, with display peak headroom scaling `H = MaxLuminanceNits / PaperWhiteNits`):

| Operator | Reference / Use Case | Key Property |
|---|---|---|
| `Reinhard` | Reinhard et al. (2002) luminance-preserving | Simple smooth shoulder, preserves chromaticity ratio |
| `ExtendedReinhard` | Reinhard white-point luminance curve | Configurable `WhitePoint` mapping to peak headroom |
| `AcesFilmic` | Stephen Hill / Krzysztof Narkowicz ACES RRT+ODT fit | High-contrast cinematic highlight desaturation |
| `AgX` | Troy Sobotka / Blender 4.0 inset/outset sigmoid | Hue-stable bright highlights without channel skew |
| `KhronosPbrNeutral` | Khronos Group PBR Neutral (2024) | 1:1 color accuracy below 0.8× headroom, gentle highlight roll-off (ideal for UI + imaging) |
| `HableFilmic` | John Hable (Uncharted 2) filmic toe/shoulder curve | Configurable white point with shadow toe |
| `Bt2390Eetf` | ITU-R BT.2390-10 PQ-domain Hermite spline EETF | Broadcast/HDR10 standard mapping `SourcePeak → DisplayPeak` |

Out-of-gamut handling (`GamutMappingMode`):
- `None`: preserves negative/extended channels (required for scRGB & Apple EDR FP16).
- `Clip`: clamps negative channels to 0.
- `SoftDesaturate`: luminance-preserving pull toward the neutral gray axis until `min(r, g, b) >= 0`.

Integer 8-bit/10-bit targets optionally apply deterministic Interleaved Gradient Noise (IGN) triangular dithering (`±0.5 LSB`) to eliminate gradient banding.

---

## 3. Canonical WGSL Pipeline & Validation

All shaders are Naga-validated by `cargo test --test shader_validation` (zero inline WGSL in `.cs`):
- **`src/ProGPU.Backend/Shaders/ColorManagementResolve.wgsl`**: Fullscreen resolve pass executing: unpremultiply → source EOTF (linear/sRGB/BT.709/gamma/PQ/HLG/parametric) → optional ICC 33³ 3D LUT → linear gamut 3×3 matrix → exposure/contrast/saturation → gamut compression → 7-operator tone mapping → destination OETF (or linear scRGB/EDR scale) → IGN dithering → premultiply.
- **`src/ProGPU.Scene/Shaders/ColorManagedImageEffect.wgsl`**: Extended 432-byte color-managed image effect shader (preserving the exact 288-byte C++/Rust ABI of `ImageEffect.wgsl` untouched). Supports planar NV12/P010 YUV matrices (BT.601, BT.709, BT.2020) + full EOTF/gamut/tone-mapping/OETF + image effects in linear light.
- **`src/ProGPU.Scene/Shaders/AdvancedBlend.wgsl`** & **`TextureLayerCompositor.wgsl`**: Honor an FP16/linear flag (`bit 4` in `AdvancedBlend`, `parameters.layer.y > 0.5` in `TextureLayerCompositor`) to skip `[0, 1]` clamping so HDR values > 1.0 survive layer composition and blend modes intact.

---

## 4. Wide-Gamut & HDR Swapchains

### 4.1 Unified Negotiation (`SwapChainColorConfiguration.cs`)
`SwapChainColorConfiguration` provides presets (`LegacySrgb`, `SdrLinearSrgb`, `DisplayP3`, `Rec2020`, `HdrExtendedLinearDisplayP3`, `HdrScRgb`, `Hdr10Pq`, `HdrHlg`) negotiated by `SwapChainColorNegotiator` into an immutable `SwapChainColorState`.

When an HDR preset is requested on an SDR-only surface (only 8-bit formats advertised or display headroom ≤ 1.0), `SwapChainColorNegotiator.ResolveState`:
1. Marks `FellBackToSdr = true` and `IsHdrActive = false`.
2. Preserves Display-P3 primaries if requested (otherwise sRGB).
3. Automatically enables tone mapping (defaulting to `Bt2390Eetf` if `None` was set), `SoftDesaturate` gamut mapping, and 8-bit IGN dithering so HDR content degrades gracefully instead of clipping.

### 4.2 Platform Integration Matrix
- **macOS / iOS (`AppleMetalLayerColorManagement.cs`, `ProGPU.iOS/MetalRenderView.cs`)**: AOT-safe Objective-C runtime configuration of `CAMetalLayer`: sets `pixelFormat` (`MTLPixelFormatRGBA16Float = 115`, `RGB10A2Unorm = 90`, `BGRA8Unorm[_sRGB]`), `wantsExtendedDynamicRangeContent = YES` (macOS 10.11+ / iOS 16+), and `CGColorSpace` (`kCGColorSpaceExtendedLinearDisplayP3`, `kCGColorSpaceITUR_2100_PQ`, `kCGColorSpaceITUR_2100_HLG`, `kCGColorSpaceDisplayP3`, etc.), plus live `NSScreen.maximumExtendedDynamicRangeColorComponentValue` probing for Apple XDR EDR headroom.
- **SilkNative / wgpu-native (`WgpuContext.ColorManagement.cs`)**: `ConfigureSwapChainColor(...)`, `RefreshDisplayColorCapabilities()`, `PresentTexture(...)` (routes through `GpuColorManagementProcessor` when `RequiresColorManagedResolve` is true), and `GpuTextureSurfacePresenter` automatic color-managed presentation.
- **Google Dawn (`DawnNativePresentation.cs`, `DawnWebGpuApi.cs`)**: Maps `Rgba16float`, `Rgb10A2Unorm`, and `*UnormSrgb` formats and queries `SwapChainColorNegotiator` during surface configuration.
- **Browser WebGPU (`BrowserGpuContext.cs`, `progpu-browser.js`)**: Configures `GPUCanvasContext` with `format: "rgba16float" | "bgra8unorm"`, `colorSpace: "display-p3" | "srgb"`, and W3C WebGPU `toneMapping: { mode: "extended" | "standard" }`, reporting `SupportsHdr` and `SupportsDisplayP3` in `BrowserGpuCapabilities`.

---

## 5. End-to-End Linear Compositor (`ProGPU.Scene`)

When `CompositorOptions.ColorManagement` has `EnableLinearBlending = true` (or `compositor.ConfigureColorManagement(...)` / `SyncColorManagementWithSwapChain()` is called):
1. **`RenderFormat` becomes `TextureFormat.Rgba16float`** while `PresentationFormat` tracks the swapchain format.
2. **All inputs linearize into `WorkingColorSpace`**:
   - `SolidColorBrush` (honoring optional `Brush.ColorSpace` for Display-P3 / Rec.2020 / HDR linear > 1.0 colors), `LinearGradientBrush`, `RadialGradientBrush`, `ConicGradientBrush`, `PathGradientBrush`, text runs, glyph runs, vertex meshes, and analytic drop shadows.
   - Sampled `GpuTexture`s tagged with a differing `ColorSpace` or `IccColorProfile` are automatically converted into `WorkingColorSpace` via a bounded per-compositor GPU cache keyed by `(TextureId, Generation, WorkingSpace, ColorManagementVersion)`.
3. **All offscreen layers, `BlurEffect` (via `GpuTextureGaussianBlur`), `DropShadowEffect`, `BackdropMaterial`, and `AdvancedBlend` execute in `Rgba16float` linear light** without `[0, 1]` clamping.
4. **Final resolve**: `Compositor` resolves the linear FP16 working target onto the presentation swapchain (or offscreen target) via `GpuColorManagementProcessor.Resolve(...)`, applying the configured gamut matrix, optional output ICC 3D LUT, tone mapping, display OETF, and dithering.
5. **Cache invalidation**: `ConfigureColorManagement(...)` bumps `ColorManagementVersion` and cleanly invalidates pipelines, layer caches, effect textures, linearized texture cache, and compiled scenes.

---

## 6. Media, Editing, SkiaSharp & Win2D Integration

- **`ProGPU.Media`**:
  - `MediaGpuSurface.cs`: Added `Rgba16Float` / `Rgb10a2` formats, `MediaHdrMetadata`, `MediaColorInfo.HdrMetadata` / `IccProfile` / `ToProGpuColorSpace()`.
  - `IsoBmffDemuxer.cs` & `MediaFileMetadata.cs`: Parses MP4/MOV `colr` (`nclx`, `nclc`, `rICC`, `prof`), `mdcv` (SMPTE ST.2086 mastering display), and `clli` (CTA-861.3 MaxCLL/MaxFALL) boxes.
  - `MediaVideoGraphEffects.cs`: Added `ColorManagement`, `ToneMapping`, and `IccProfile` graph effect nodes and factories.
- **`ProGPU.Media.Editing`**:
  - `MediaCompositionColorPipeline`: Presets (`SdrSrgb`, `LinearSrgb`, `LinearDisplayP3`, `HdrAppleXdr`, `HdrScRgb`, `Hdr10PqRec2020`, `HdrHlgRec2020`), `MediaClip.CreateFromHdrColor(...)`, `MediaCompositionColorEffects` typed builders, backward-compatible JSON project persistence, and `MediaCompositionVideoEffectResolver` resolution.
  - `MediaPngEncoder`: PNG 3rd Edition `cICP`, `iCCP`, `sRGB`, `mDCv`, `cLLi` metadata chunks plus 16-bit RGBA (`EncodeRgba16`) export.
- **`ProGPU.Media.Scene`**:
  - `MediaVideoPresentation`: Propagates frame `MediaColorInfo` + HDR metadata + tone-mapping overrides into `ImageEffectColorManagement` for both planar (NV12 / 10-bit P010) and packed video frames.
- **`SkiaSharp`**:
  - Preserves 100% of `SkColorSpaceCompatibilityTests` parity while bridging via `SKColorSpaceBridge` for `SKSurface` (`RgbaF16` / `Rgba1010102`), GPU `SKCanvas` color-space conversion, `SKPaint.SetColor` / `SKShader.CreateColor`, PNG `cICP`/`iCCP` & JPEG APP2 ICC decoding, and float-preserving `SKPixmap.ReadPixels`/`Erase`.
- **`ProGPU.Win2D`**:
  - `ColorManagementEffect` executes real `IccColorProfile` + `IccColorTransform` pipelines (including custom ICC byte profiles, rendering intents, extended scRGB, and `SourceAlphaMode`); `HighlightsAndShadowsEffect` honors `SourceIsLinearGamma`.

---

## 7. Primary References & Standards

1. **ICC.1:2022 (Profile Version 4.4.0.0)** — International Color Consortium Specification (`para`, `curv`, `mft1`/`mft2`, `mAB `/`mBA `, `cICP`, D50 PCS, Bradford chromatic adaptation).
2. **IEC 61966-2-1** (sRGB) & **IEC 61966-2-2** (scRGB extended linear RGB, 80 nit reference white).
3. **SMPTE ST 2084:2014** (PQ EOTF) & **SMPTE ST 2086** (Mastering Display Color Volume metadata).
4. **ITU-R BT.2100-2** (PQ & HLG HDR television systems) & **ITU-R BT.2408-7** (203 nits HDR reference white).
5. **ITU-R BT.2390-10** — High dynamic range television for production and international programme exchange (Section 5.4.1 Hermite spline EETF tone mapping).
6. **W3C PNG Third Edition (2025)** — `cICP`, `mDCv`, `cLLi`, and `iCCP` chunks.
7. **W3C WebGPU Canvas Color Management** — `GPUCanvasConfiguration.colorSpace` (`"srgb"` / `"display-p3"`) and `toneMapping.mode` (`"standard"` / `"extended"`).
8. **Apple CoreAnimation / QuartzCore EDR** — `CAMetalLayer.wantsExtendedDynamicRangeContent`, `kCGColorSpaceExtendedLinearDisplayP3`, `NSScreen.maximumExtendedDynamicRangeColorComponentValue`.
9. **Khronos PBR Neutral Tone Mapper (2024)**, **Troy Sobotka / Blender 4.0 AgX**, **Stephen Hill ACES RRT+ODT fit**, and **Jorge Jimenez Interleaved Gradient Noise (2014)**.
