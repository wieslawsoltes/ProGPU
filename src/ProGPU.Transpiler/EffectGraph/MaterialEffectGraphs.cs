using System;
using System.Collections.Generic;
using System.Numerics;

namespace ProGPU.Transpiler.EffectGraph;

public sealed record WinUiAcrylicOptions
{
    public Vector4 TintColor { get; init; } = new(0.96f, 0.96f, 0.96f, 0.58f);
    public Vector4 LuminosityColor { get; init; } = new(0.94f, 0.94f, 0.94f, 0.74f);
    public Vector4 FallbackColor { get; init; } = new(0.96f, 0.96f, 0.96f, 1f);
    public Vector4 NoiseColor { get; init; } = Vector4.One;
    public float TintOpacity { get; init; } = 1f;
    public float LuminosityOpacity { get; init; } = 1f;
    public float MaterialOpacity { get; init; } = 1f;
    public float NoiseOpacity { get; init; } = 0.0225f;
    public float BlurRadius { get; init; } = 30f;
    public int BlurIterations { get; init; } = 2;
    public bool UseDualKawaseBlur { get; init; } = true;
    public float Saturation { get; init; } = 1.25f;
    public Vector4 CornerRadii { get; init; } = new(8f, 8f, 8f, 8f);
    public Vector2 NoiseOrigin { get; init; } = Vector2.Zero;
    public bool UseFallback { get; init; }
    public EffectPixelFormat OutputFormat { get; init; } = EffectPixelFormat.Rgba8Unorm;
}

public sealed record WinUiMicaOptions
{
    public bool DarkTheme { get; init; }
    public bool IsAlt { get; init; }
    public Vector4? TintColorOverride { get; init; }
    public Vector4? LuminosityColorOverride { get; init; }
    public Vector4? FallbackColorOverride { get; init; }
    public float TintOpacity { get; init; } = 1f;
    public float LuminosityOpacity { get; init; } = 1f;
    public float Saturation { get; init; } = 0.85f;
    public float BlurRadius { get; init; } = 24f;
    public int BlurIterations { get; init; } = 1;
    public bool UseFallback { get; init; }
    public EffectPixelFormat OutputFormat { get; init; } = EffectPixelFormat.Rgba8Unorm;
}

public sealed record LiquidGlassOptions
{
    public Vector4 TintColor { get; init; } = new(0.95f, 0.97f, 1.0f, 0.16f);
    public Vector4 FallbackColor { get; init; } = new(0.92f, 0.94f, 0.97f, 1.0f);
    public Vector4 CornerRadii { get; init; } = new(22f, 22f, 22f, 22f);
    public float BlurRadius { get; init; } = 14f;
    public int BlurIterations { get; init; } = 2;
    public float RefractionStrength { get; init; } = 0.65f;
    public float ChromaticDispersion { get; init; } = 0.22f;
    public float FresnelIntensity { get; init; } = 0.85f;
    public float SpecularIntensity { get; init; } = 0.90f;
    public float SpecularAngleRadians { get; init; } = -1.1f;
    public float Vibrancy { get; init; } = 1.28f;
    public float MergeSmoothness { get; init; } = 18f;
    public EffectGlassShapeKind ShapeKind { get; init; } = EffectGlassShapeKind.RoundedRect;
    public Vector4[]? SecondaryGlassRects { get; init; }
    public float SecondaryCornerRadius { get; init; } = 14f;
    public float RimThickness { get; init; } = 18f;
    public float IndexOfRefraction { get; init; } = 1.45f;
    public float Opacity { get; init; } = 1f;
    public bool DarkMode { get; init; }
    public bool ReduceTransparency { get; init; }
    public bool IncreaseContrast { get; init; }
    public EffectPixelFormat OutputFormat { get; init; } = EffectPixelFormat.Rgba8Unorm;
}

public sealed record TransitionOptions
{
    public EffectTransitionKind Kind { get; init; } = EffectTransitionKind.Dissolve;
    public float Progress { get; init; } = 0.5f;
    public float Smoothness { get; init; } = 0.08f;
    public float WipeAngleRadians { get; init; }
    public float BlurStrength { get; init; } = 12f;
    public bool HasMaskImage { get; init; }
    public bool StochasticDissolve { get; init; }
    public string? CustomWgsl { get; init; }
    public EffectPixelFormat OutputFormat { get; init; } = EffectPixelFormat.Rgba8Unorm;
}

public sealed record VideoFilterGraphOptions
{
    public bool IsPlanarYuv { get; init; }
    public bool IsP010 { get; init; }
    public EffectYuvColorSpace YuvColorSpace { get; init; } = EffectYuvColorSpace.Bt709;
    public EffectTransferFunction TransferFunction { get; init; } = EffectTransferFunction.Bt709;
    public bool FullRange { get; init; }
    public float PaperWhiteNits { get; init; } = 200f;
    public float HdrMaxNits { get; init; } = 1000f;
    public bool ApplyPqTonemap { get; init; }
    public bool OutputScRgb { get; init; }
    public EffectSamplerMode SamplerMode { get; init; } = EffectSamplerMode.LinearClamp;
    public EffectPixelFormat OutputFormat { get; init; } = EffectPixelFormat.Rgba8Unorm;
    public IReadOnlyList<Func<int, int, EffectNode>>? FilterStages { get; init; }
}

/// <summary>
/// Canonical Effect Graph builders for WinUI Acrylic, WinUI Mica/MicaAlt,
/// macOS 26 Liquid Glass, animated shader transitions, and planar/RGB video filter chains.
/// </summary>
public static class MaterialEffectGraphs
{
    public static EffectGraphDefinition CreateWinUiAcrylic(WinUiAcrylicOptions? options = null)
    {
        var opts = options ?? new WinUiAcrylicOptions();
        var builder = new EffectGraphBuilder("WinUiAcrylic", opts.OutputFormat);

        int backdrop = builder.Add(id => EffectNode.Backdrop(id, EffectSamplerMode.LinearClamp, "backdrop"));
        int blurred = opts.UseDualKawaseBlur
            ? builder.Add(id => EffectNode.DualKawaseBlur(
                id,
                backdrop,
                MathF.Max(opts.BlurRadius * 0.1f, 0.5f),
                Math.Clamp(opts.BlurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations),
                EffectSamplerMode.LinearClamp,
                "acrylic_blur"))
            : builder.Add(id => EffectNode.GaussianBlur(
                id,
                backdrop,
                MathF.Max(opts.BlurRadius * 0.35f, 0f),
                EffectSamplerMode.LinearClamp,
                "acrylic_blur"));

        // All post-blur stages are pointwise and fuse into ONE single WGSL fragment pass!
        int saturated = builder.Add(id => EffectNode.Saturation(id, blurred, opts.Saturation, "acrylic_saturation"));
        float lumAlpha = Math.Clamp(opts.LuminosityColor.W * opts.LuminosityOpacity, 0f, 1f);
        int lumColor = builder.Add(id => EffectNode.ColorSource(
            id,
            new Vector4(opts.LuminosityColor.X * lumAlpha, opts.LuminosityColor.Y * lumAlpha, opts.LuminosityColor.Z * lumAlpha, lumAlpha),
            "acrylic_luminosity_color"));
        int lumBlend = builder.Add(id => EffectNode.Blend(id, saturated, lumColor, EffectBlendMode.Luminosity, 1f, "acrylic_luminosity_blend"));

        float tintAlpha = Math.Clamp(opts.TintColor.W * opts.TintOpacity, 0f, 1f);
        int tintColor = builder.Add(id => EffectNode.ColorSource(
            id,
            new Vector4(opts.TintColor.X * tintAlpha, opts.TintColor.Y * tintAlpha, opts.TintColor.Z * tintAlpha, tintAlpha),
            "acrylic_tint_color"));
        int tintBlend = builder.Add(id => EffectNode.Blend(id, lumBlend, tintColor, EffectBlendMode.Color, 1f, "acrylic_tint_blend"));

        int noisy = builder.Add(id => EffectNode.MaterialNoise(id, tintBlend, opts.NoiseColor, opts.NoiseOpacity, opts.NoiseOrigin, "acrylic_noise"));
        int fallbackSrc = builder.Add(id => EffectNode.ColorSource(
            id,
            new Vector4(opts.FallbackColor.X * opts.FallbackColor.W, opts.FallbackColor.Y * opts.FallbackColor.W, opts.FallbackColor.Z * opts.FallbackColor.W, opts.FallbackColor.W),
            "acrylic_fallback_color"));
        int fallbackMixed = builder.Add(id => EffectNode.CrossFade(id, noisy, fallbackSrc, opts.UseFallback ? 1f : 0f, "acrylic_fallback_crossfade"));

        int rounded = builder.Add(id => EffectNode.CustomWgslExpr(
            id,
            fallbackMixed,
            "src * (eg_rounded_rect_coverage(uv, dims, p0) * clamp(p1.x, 0.0, 1.0))",
            param0: opts.CornerRadii,
            param1: new Vector4(opts.MaterialOpacity, 0f, 0f, 0f),
            name: "acrylic_rounded_coverage"));

        return builder.Build(rounded);
    }

    public static EffectGraphDefinition CreateWinUiMica(WinUiMicaOptions? options = null)
    {
        var opts = options ?? new WinUiMicaOptions();
        return BuildMicaGraph(opts, opts.IsAlt ? "WinUiMicaAlt" : "WinUiMica");
    }

    public static EffectGraphDefinition CreateWinUiMicaAlt(WinUiMicaOptions? options = null)
    {
        var baseOpts = options ?? new WinUiMicaOptions();
        var altOpts = baseOpts with { IsAlt = true };
        return BuildMicaGraph(altOpts, "WinUiMicaAlt");
    }

    private static EffectGraphDefinition BuildMicaGraph(WinUiMicaOptions opts, string label)
    {
        Vector4 defaultTint = opts.DarkTheme
            ? (opts.IsAlt ? new Vector4(0.04f, 0.04f, 0.04f, 0.52f) : new Vector4(0.08f, 0.08f, 0.08f, 0.62f))
            : (opts.IsAlt ? new Vector4(0.92f, 0.92f, 0.92f, 0.48f) : new Vector4(0.96f, 0.96f, 0.96f, 0.55f));
        Vector4 defaultLum = opts.DarkTheme
            ? (opts.IsAlt ? new Vector4(0.09f, 0.09f, 0.09f, 0.74f) : new Vector4(0.13f, 0.13f, 0.13f, 0.82f))
            : (opts.IsAlt ? new Vector4(0.90f, 0.90f, 0.90f, 0.68f) : new Vector4(0.94f, 0.94f, 0.94f, 0.76f));
        Vector4 defaultFallback = opts.DarkTheme
            ? (opts.IsAlt ? new Vector4(0.08f, 0.08f, 0.08f, 1f) : new Vector4(0.13f, 0.13f, 0.13f, 1f))
            : (opts.IsAlt ? new Vector4(0.91f, 0.91f, 0.91f, 1f) : new Vector4(0.94f, 0.94f, 0.94f, 1f));

        Vector4 tint = opts.TintColorOverride ?? defaultTint;
        Vector4 lum = opts.LuminosityColorOverride ?? defaultLum;
        Vector4 fallback = opts.FallbackColorOverride ?? defaultFallback;

        var builder = new EffectGraphBuilder(label, opts.OutputFormat);
        int backdrop = builder.Add(id => EffectNode.Backdrop(id, EffectSamplerMode.LinearClamp, "mica_backdrop"));
        int blurred = builder.Add(id => EffectNode.DualKawaseBlur(
            id,
            backdrop,
            MathF.Max(opts.BlurRadius * 0.125f, 0.5f),
            Math.Clamp(opts.BlurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations),
            EffectSamplerMode.LinearClamp,
            "mica_subtle_blur"));

        // Single fused Mica pointwise pass: Saturation + Luminosity + Tint + Inactive fallback.
        int sat = builder.Add(id => EffectNode.Saturation(id, blurred, opts.Saturation, "mica_saturation"));
        float lumAlpha = Math.Clamp(lum.W * opts.LuminosityOpacity, 0f, 1f);
        int lumColor = builder.Add(id => EffectNode.ColorSource(
            id,
            new Vector4(lum.X * lumAlpha, lum.Y * lumAlpha, lum.Z * lumAlpha, lumAlpha),
            "mica_luminosity_color"));
        int lumBlend = builder.Add(id => EffectNode.Blend(id, sat, lumColor, EffectBlendMode.Luminosity, 1f, "mica_luminosity_blend"));

        float tintAlpha = Math.Clamp(tint.W * opts.TintOpacity, 0f, 1f);
        int tintColor = builder.Add(id => EffectNode.ColorSource(
            id,
            new Vector4(tint.X * tintAlpha, tint.Y * tintAlpha, tint.Z * tintAlpha, tintAlpha),
            "mica_tint_color"));
        int tintBlend = builder.Add(id => EffectNode.Blend(id, lumBlend, tintColor, EffectBlendMode.Color, 1f, "mica_tint_blend"));

        int fbColor = builder.Add(id => EffectNode.ColorSource(
            id,
            new Vector4(fallback.X * fallback.W, fallback.Y * fallback.W, fallback.Z * fallback.W, fallback.W),
            "mica_fallback_color"));
        int finalNode = builder.Add(id => EffectNode.CrossFade(id, tintBlend, fbColor, opts.UseFallback ? 1f : 0f, "mica_inactive_fallback"));

        return builder.Build(finalNode);
    }

    public static EffectGraphDefinition CreateMacOs26LiquidGlass(LiquidGlassOptions? options = null)
    {
        var opts = options ?? new LiquidGlassOptions();
        var builder = new EffectGraphBuilder("MacOs26LiquidGlass", opts.OutputFormat);

        int backdrop = builder.Add(id => EffectNode.Backdrop(id, EffectSamplerMode.LinearClamp, "glass_backdrop"));
        int blurred = builder.Add(id => EffectNode.DualKawaseBlur(
            id,
            backdrop,
            MathF.Max(opts.BlurRadius * 0.14f, 0.5f),
            Math.Clamp(opts.BlurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations),
            EffectSamplerMode.LinearClamp,
            "glass_dual_kawase"));

        int glass = builder.Add(id => EffectNode.LiquidGlassRefraction(
            id,
            blurred,
            tintColor: opts.TintColor,
            fallbackColor: opts.FallbackColor,
            cornerRadii: opts.CornerRadii,
            refractionStrength: opts.RefractionStrength,
            chromaticDispersion: opts.ChromaticDispersion,
            fresnelIntensity: opts.FresnelIntensity,
            specularIntensity: opts.SpecularIntensity,
            specularAngleRad: opts.SpecularAngleRadians,
            vibrancy: opts.Vibrancy,
            mergeSmoothness: opts.MergeSmoothness,
            shapeKind: opts.ShapeKind,
            reduceTransparency: opts.ReduceTransparency,
            increaseContrast: opts.IncreaseContrast,
            darkMode: opts.DarkMode,
            rimThickness: opts.RimThickness,
            ior: opts.IndexOfRefraction,
            opacity: opts.Opacity,
            secondaryRects: opts.SecondaryGlassRects,
            secondaryCornerRadius: opts.SecondaryCornerRadius,
            sampler: EffectSamplerMode.LinearClamp,
            name: "liquid_glass_refraction"));

        return builder.Build(glass);
    }

    public static EffectGraphDefinition CreateTransition(TransitionOptions? options = null)
    {
        var opts = options ?? new TransitionOptions();
        var builder = new EffectGraphBuilder($"Transition_{opts.Kind}", opts.OutputFormat);

        int fromNode = builder.Add(id => EffectNode.Content(id, EffectSamplerMode.LinearClamp, "transition_from"));
        int toNode = builder.Add(id => EffectNode.Image(id, 0, EffectSamplerMode.LinearClamp, "transition_to"));
        int? maskNode = opts.HasMaskImage || opts.Kind == EffectTransitionKind.Mask
            ? builder.Add(id => EffectNode.Image(id, 1, EffectSamplerMode.LinearClamp, "transition_mask"))
            : null;

        int transition = builder.Add(id => EffectNode.ShaderTransition(
            id,
            fromNode,
            toNode,
            opts.Kind,
            opts.Progress,
            opts.Smoothness,
            opts.WipeAngleRadians,
            opts.BlurStrength,
            maskNode,
            opts.CustomWgsl,
            opts.StochasticDissolve,
            EffectSamplerMode.LinearClamp,
            "transition_pass"));

        return builder.Build(transition);
    }

    public static EffectGraphDefinition CreateVideoFilterGraph(VideoFilterGraphOptions? options = null)
    {
        var opts = options ?? new VideoFilterGraphOptions();
        var builder = new EffectGraphBuilder("VideoFilterGraph", opts.OutputFormat);

        int current;
        if (opts.IsPlanarYuv)
        {
            int yuv = builder.Add(id => EffectNode.PlanarYuv(
                id,
                opts.YuvColorSpace,
                opts.TransferFunction,
                opts.FullRange,
                opts.HdrMaxNits,
                opts.PaperWhiteNits,
                opts.IsP010,
                opts.SamplerMode,
                "video_planar_yuv"));

            current = builder.Add(id => EffectNode.YuvToRgb(
                id,
                yuv,
                opts.YuvColorSpace,
                opts.FullRange,
                "video_yuv_to_rgb"));

            if (opts.ApplyPqTonemap || opts.TransferFunction == EffectTransferFunction.Pq)
            {
                int prev = current;
                current = builder.Add(id => EffectNode.PqTonemap(
                    id,
                    prev,
                    opts.PaperWhiteNits,
                    opts.HdrMaxNits,
                    opts.OutputScRgb,
                    "video_pq_tonemap"));
            }
        }
        else
        {
            current = builder.Add(id => EffectNode.Content(id, opts.SamplerMode, "video_rgb_content"));
        }

        if (opts.FilterStages is not null)
        {
            for (int i = 0; i < opts.FilterStages.Count; i++)
            {
                var stage = opts.FilterStages[i];
                if (stage is null)
                {
                    continue;
                }

                int prev = current;
                current = builder.Add(id => stage(id, prev));
            }
        }

        return builder.Build(current);
    }
}
