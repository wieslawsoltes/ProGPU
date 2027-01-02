using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Numerics;
using ProGPU.Transpiler.EffectGraph;
using ProGPU.Vector;

namespace Microsoft.UI.Xaml.Media;

public enum LiquidGlassShape
{
    RoundedRect = 0,
    Capsule = 1,
    MergedSdf = 2
}

/// <summary>
/// macOS 26-inspired Liquid Glass backdrop material brush featuring Dual-Kawase backdrop blur,
/// rounded-rect / capsule / merged-SDF smooth-min union normal fields, Snell lens refraction,
/// RGB chromatic dispersion, Schlick Fresnel and top-edge specular rim highlights, vibrancy/tint,
/// and ReduceTransparency / IncreaseContrast accessibility fallbacks.
/// </summary>
public class LiquidGlassBrush : BackdropMaterialBrush
{
    private Vector4[] _secondaryGlassRects = Array.Empty<Vector4>();

    public LiquidGlassBrush()
    {
        Kind = BackdropMaterialKind.Acrylic;
        Source = BackdropMaterialSource.HostBackdrop;
        TintColor = new Vector4(0.95f, 0.97f, 1.0f, 0.16f);
        FallbackColor = new Vector4(0.92f, 0.94f, 0.97f, 1.0f);
        BlurRadius = 14f;
        Saturation = 1.28f;
        NoiseOpacity = 0f;
    }

    public float RefractionStrength { get; set; } = 0.65f;
    public float ChromaticDispersion { get; set; } = 0.22f;
    public Vector4 CornerRadius { get; set; } = new(22f, 22f, 22f, 22f);
    public float SpecularIntensity { get; set; } = 0.90f;
    public float SpecularAngleRadians { get; set; } = -1.1f;
    public float FresnelIntensity { get; set; } = 0.85f;
    public float Vibrancy { get; set; } = 1.28f;
    public float MergedSdfSmoothness { get; set; } = 18f;
    public float SecondaryCornerRadius { get; set; } = 14f;
    public float RimThickness { get; set; } = 18f;
    public float IndexOfRefraction { get; set; } = 1.45f;
    public int BlurIterations { get; set; } = 2;
    public LiquidGlassShape Shape { get; set; } = LiquidGlassShape.RoundedRect;
    public bool DarkMode { get; set; }
    public bool ReduceTransparency { get; set; }
    public bool IncreaseContrast { get; set; }

    public IReadOnlyList<Vector4> SecondaryGlassRects
    {
        get => Array.AsReadOnly(_secondaryGlassRects);
        set
        {
            if (value is null || value.Count == 0)
            {
                _secondaryGlassRects = Array.Empty<Vector4>();
                return;
            }

            int count = Math.Min(value.Count, 3);
            var copy = new Vector4[count];
            for (int i = 0; i < count; i++)
            {
                copy[i] = value[i];
            }

            _secondaryGlassRects = copy;
        }
    }

    public void SetUniformCornerRadius(float radius)
    {
        float r = MathF.Max(radius, 0f);
        CornerRadius = new Vector4(r, r, r, r);
    }

    public LiquidGlassOptions ToLiquidGlassOptions(
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm) =>
        CreateLiquidGlassOptions(this, outputFormat);

    public EffectGraphDefinition BuildMaterialEffectGraph(
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm) =>
        BuildLiquidGlassEffectGraph(this, outputFormat);

    public string GetStructuralCacheKey(
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm) =>
        EffectGraphCompiler.ComputeStructuralCacheKey(BuildMaterialEffectGraph(outputFormat));

    public CompiledEffectGraph CompileMaterialEffectGraph(
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm) =>
        EffectGraphCompiler.Compile(BuildMaterialEffectGraph(outputFormat));

    /// <summary>
    /// Builds the canonical unified WGSL Effect Graph for a <see cref="LiquidGlassBrush"/>.
    /// </summary>
    public static EffectGraphDefinition BuildLiquidGlassEffectGraph(
        LiquidGlassBrush brush,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm) =>
        MaterialEffectGraphs.CreateMacOs26LiquidGlass(CreateLiquidGlassOptions(brush, outputFormat));

    private static LiquidGlassOptions CreateLiquidGlassOptions(
        LiquidGlassBrush brush,
        EffectPixelFormat outputFormat)
    {
        ArgumentNullException.ThrowIfNull(brush);
        var shapeKind = brush.Shape switch
        {
            LiquidGlassShape.Capsule => EffectGlassShapeKind.Capsule,
            LiquidGlassShape.MergedSdf => EffectGlassShapeKind.MergedSdf,
            _ => EffectGlassShapeKind.RoundedRect
        };

        var tint = new Vector4(
            brush.TintColor.X,
            brush.TintColor.Y,
            brush.TintColor.Z,
            Math.Clamp(brush.TintColor.W * brush.TintOpacity, 0f, 1f));

        return new LiquidGlassOptions
        {
            TintColor = tint,
            FallbackColor = brush.FallbackColor,
            CornerRadii = brush.CornerRadius,
            BlurRadius = MathF.Max(brush.BlurRadius, 0f),
            BlurIterations = Math.Clamp(brush.BlurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations),
            RefractionStrength = brush.RefractionStrength,
            ChromaticDispersion = brush.ChromaticDispersion,
            FresnelIntensity = brush.FresnelIntensity,
            SpecularIntensity = brush.SpecularIntensity,
            SpecularAngleRadians = brush.SpecularAngleRadians,
            Vibrancy = brush.Vibrancy,
            MergeSmoothness = brush.MergedSdfSmoothness,
            ShapeKind = shapeKind,
            SecondaryGlassRects = brush._secondaryGlassRects.Length > 0 ? brush._secondaryGlassRects : null,
            SecondaryCornerRadius = brush.SecondaryCornerRadius,
            RimThickness = brush.RimThickness,
            IndexOfRefraction = brush.IndexOfRefraction,
            Opacity = Math.Clamp(brush.MaterialOpacity * brush.Opacity, 0f, 1f),
            DarkMode = brush.DarkMode,
            ReduceTransparency = brush.ReduceTransparency || brush.UseFallback,
            IncreaseContrast = brush.IncreaseContrast,
            OutputFormat = outputFormat
        };
    }

    /// <summary>
    /// Builds the canonical unified WGSL Effect Graph for a WinUI <see cref="AcrylicBrush"/>.
    /// </summary>
    public static EffectGraphDefinition BuildWinUiAcrylicEffectGraph(
        AcrylicBrush brush,
        Vector4 cornerRadii = default,
        int blurIterations = 2,
        bool useDualKawase = true,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm)
    {
        ArgumentNullException.ThrowIfNull(brush);
        return MaterialEffectGraphs.CreateWinUiAcrylic(new WinUiAcrylicOptions
        {
            TintColor = brush.TintColor,
            LuminosityColor = brush.LuminosityColor,
            FallbackColor = brush.FallbackColor,
            NoiseColor = brush.NoiseColor,
            TintOpacity = brush.TintOpacity,
            LuminosityOpacity = brush.LuminosityOpacity,
            MaterialOpacity = Math.Clamp(brush.MaterialOpacity * brush.Opacity, 0f, 1f),
            NoiseOpacity = brush.NoiseOpacity,
            BlurRadius = MathF.Max(brush.BlurRadius, 0f),
            BlurIterations = Math.Clamp(blurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations),
            UseDualKawaseBlur = useDualKawase,
            Saturation = brush.Saturation,
            CornerRadii = cornerRadii,
            UseFallback = brush.UseFallback,
            OutputFormat = outputFormat
        });
    }

    /// <summary>
    /// Builds the canonical unified WGSL Effect Graph for a WinUI <see cref="MicaBackdrop"/>.
    /// </summary>
    public static EffectGraphDefinition BuildWinUiMicaEffectGraph(
        MicaBackdrop backdrop,
        bool useFallback = false,
        int blurIterations = 1,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm)
    {
        ArgumentNullException.ThrowIfNull(backdrop);
        var fb = backdrop.FallbackBrush;
        var opts = new WinUiMicaOptions
        {
            DarkTheme = backdrop.DarkTheme,
            IsAlt = backdrop.Kind == MicaKind.BaseAlt,
            TintColorOverride = fb.TintColor,
            LuminosityColorOverride = fb.LuminosityColor,
            FallbackColorOverride = backdrop.FallbackColor,
            TintOpacity = fb.TintOpacity,
            LuminosityOpacity = fb.LuminosityOpacity,
            Saturation = fb.Saturation,
            BlurRadius = MathF.Max(fb.BlurRadius, 0f),
            BlurIterations = Math.Clamp(blurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations),
            UseFallback = useFallback || fb.UseFallback,
            OutputFormat = outputFormat
        };

        return backdrop.Kind == MicaKind.BaseAlt
            ? MaterialEffectGraphs.CreateWinUiMicaAlt(opts)
            : MaterialEffectGraphs.CreateWinUiMica(opts);
    }

    /// <summary>
    /// Builds the canonical unified WGSL Effect Graph for WinUI Mica / MicaAlt from theme flags.
    /// </summary>
    public static EffectGraphDefinition BuildWinUiMicaEffectGraph(
        bool darkTheme,
        bool isAlt = false,
        bool useFallback = false,
        int blurIterations = 1,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm)
    {
        var opts = new WinUiMicaOptions
        {
            DarkTheme = darkTheme,
            IsAlt = isAlt,
            BlurIterations = Math.Clamp(blurIterations, 1, EffectGraphLimits.MaxDualKawaseIterations),
            UseFallback = useFallback,
            OutputFormat = outputFormat
        };

        return isAlt
            ? MaterialEffectGraphs.CreateWinUiMicaAlt(opts)
            : MaterialEffectGraphs.CreateWinUiMica(opts);
    }
}
