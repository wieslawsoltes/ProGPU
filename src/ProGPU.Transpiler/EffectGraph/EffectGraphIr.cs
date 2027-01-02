using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Numerics;

namespace ProGPU.Transpiler.EffectGraph;

public static class EffectGraphLimits
{
    public const int MaxNodes = 256;
    public const int MaxDepth = 32;
    public const int MaxExtraInputs = 8;
    public const int MaxPassInputs = 1 + MaxExtraInputs;
    public const int MaxDualKawaseIterations = 5;
    public const int MaxConvolveElements = 25;
}

public enum EffectSourceKind
{
    Content = 0,
    Backdrop = 1,
    Image = 2,
    PlanarYuv = 3,
    ColorSource = 4,
    ShaderToyGlsl = 5
}

public enum EffectSamplerMode
{
    LinearClamp = 0,
    LinearRepeat = 1,
    LinearMirror = 2,
    NearestClamp = 3,
    NearestRepeat = 4
}

public enum EffectPixelFormat
{
    Rgba8Unorm = 0,
    Bgra8Unorm = 1,
    Rgba16Float = 2
}

public enum EffectBlendMode
{
    Normal = 0,
    Multiply = 1,
    Screen = 2,
    Overlay = 3,
    Darken = 4,
    Lighten = 5,
    ColorDodge = 6,
    ColorBurn = 7,
    HardLight = 8,
    SoftLight = 9,
    Difference = 10,
    Exclusion = 11,
    Hue = 12,
    Saturation = 13,
    Color = 14,
    Luminosity = 15,
    LinearBurn = 16,
    VividLight = 17,
    LinearLight = 18,
    PinLight = 19,
    HardMix = 20,
    DarkerColor = 21,
    LighterColor = 22,
    Subtract = 23,
    Division = 24,
    Dissolve = 25,
    LinearDodge = 26
}

public enum EffectYuvColorSpace
{
    Bt601 = 0,
    Bt709 = 1,
    Bt2020 = 2
}

public enum EffectTransferFunction
{
    Srgb = 0,
    Bt709 = 1,
    Pq = 2,
    Hlg = 3,
    Linear = 4
}

public enum EffectTransitionKind
{
    Dissolve = 0,
    Mask = 1,
    Wipe = 2,
    BlurCrossFade = 3,
    CustomWgsl = 4
}

public enum EffectGlassShapeKind
{
    RoundedRect = 0,
    Capsule = 1,
    MergedSdf = 2
}

public enum EffectNodeKind
{
    // Sources
    Content = 0,
    Backdrop = 1,
    Image = 2,
    PlanarYuv = 3,
    ColorSource = 4,
    ShaderToyGlsl = 5,

    // Fusable Pointwise Ops
    ColorMatrix = 100,
    Tint = 101,
    Saturation = 102,
    Sepia = 103,
    BrightnessContrast = 104,
    Invert = 105,
    LinearTransfer = 106,
    LuminanceToAlpha = 107,
    Opacity = 108,
    CrossFade = 109,
    Blend = 110,
    ArithmeticComposite = 111,
    AlphaMask = 112,
    MaterialNoise = 113,
    SceneLighting = 114,
    YuvToRgb = 115,
    PqTonemap = 116,
    CustomWgslExpr = 117,

    // Spatial Barrier Ops
    GaussianBlur = 200,
    DualKawaseBlur = 201,
    BoxBlur = 202,
    DropShadow = 203,
    ConvolveMatrix = 204,
    DisplacementMap = 205,
    LiquidGlassRefraction = 206,
    ShaderTransition = 207,
    CustomWgslPass = 208
}

public static class EffectNodeKindExtensions
{
    public static bool IsSource(this EffectNodeKind kind) =>
        (int)kind >= 0 && (int)kind < 100;

    public static bool IsPointwise(this EffectNodeKind kind) =>
        (int)kind >= 100 && (int)kind < 200;

    public static bool IsSpatialBarrier(this EffectNodeKind kind) =>
        (int)kind >= 200;
}

public sealed record EffectUniformBinding(
    string Name,
    int NodeId,
    int PassIndex,
    int Vec4Offset,
    int Vec4Count,
    int FloatOffset,
    int FloatCount);

public sealed record EffectValidationError(
    string Code,
    int? NodeId,
    string Message);

public sealed class EffectGraphValidationException : InvalidOperationException
{
    public EffectGraphValidationException(IReadOnlyList<EffectValidationError> errors)
        : base(BuildMessage(errors))
    {
        Errors = errors;
    }

    public IReadOnlyList<EffectValidationError> Errors { get; }

    private static string BuildMessage(IReadOnlyList<EffectValidationError> errors)
    {
        if (errors.Count == 0)
        {
            return "Effect graph validation failed.";
        }

        var parts = new string[errors.Count];
        for (int i = 0; i < errors.Count; i++)
        {
            var e = errors[i];
            parts[i] = e.NodeId.HasValue
                ? $"[{e.Code}] node {e.NodeId.Value}: {e.Message}"
                : $"[{e.Code}] {e.Message}";
        }

        return "Effect graph validation failed: " + string.Join("; ", parts);
    }
}

public sealed class EffectNode
{
    private readonly int[] _inputs;
    private readonly float[] _parameters;

    public EffectNode(
        int id,
        EffectNodeKind kind,
        IReadOnlyList<int>? inputs = null,
        string? name = null,
        int imageSlot = 0,
        EffectSamplerMode samplerMode = EffectSamplerMode.LinearClamp,
        EffectYuvColorSpace yuvColorSpace = EffectYuvColorSpace.Bt709,
        EffectTransferFunction transferFunction = EffectTransferFunction.Srgb,
        bool yuvFullRange = false,
        float hdrMaxNits = 1000f,
        float paperWhiteNits = 200f,
        Vector4 color = default,
        Vector4 secondaryColor = default,
        float[]? parameters = null,
        EffectBlendMode blendMode = EffectBlendMode.Normal,
        EffectTransitionKind transitionKind = EffectTransitionKind.Dissolve,
        EffectGlassShapeKind glassShapeKind = EffectGlassShapeKind.RoundedRect,
        int blurIterations = 2,
        bool flag0 = false,
        bool flag1 = false,
        string? customCode = null,
        int extraTextureCount = 0)
    {
        Id = id;
        Kind = kind;
        Name = name ?? $"{kind}_{id}";
        _inputs = inputs is { Count: > 0 } ? CopyInts(inputs) : Array.Empty<int>();
        Inputs = Array.AsReadOnly(_inputs);
        ImageSlot = imageSlot;
        SamplerMode = samplerMode;
        YuvColorSpace = yuvColorSpace;
        TransferFunction = transferFunction;
        YuvFullRange = yuvFullRange;
        HdrMaxNits = hdrMaxNits;
        PaperWhiteNits = paperWhiteNits;
        Color = color;
        SecondaryColor = secondaryColor;
        _parameters = parameters is { Length: > 0 } ? (float[])parameters.Clone() : Array.Empty<float>();
        Parameters = Array.AsReadOnly(_parameters);
        BlendMode = blendMode;
        TransitionKind = transitionKind;
        GlassShapeKind = glassShapeKind;
        BlurIterations = blurIterations;
        Flag0 = flag0;
        Flag1 = flag1;
        CustomCode = customCode;
        ExtraTextureCount = extraTextureCount;
    }

    public int Id { get; }
    public EffectNodeKind Kind { get; }
    public string Name { get; }
    public ReadOnlyCollection<int> Inputs { get; }
    public int ImageSlot { get; }
    public EffectSamplerMode SamplerMode { get; }
    public EffectYuvColorSpace YuvColorSpace { get; }
    public EffectTransferFunction TransferFunction { get; }
    public bool YuvFullRange { get; }
    public float HdrMaxNits { get; }
    public float PaperWhiteNits { get; }
    public Vector4 Color { get; }
    public Vector4 SecondaryColor { get; }
    public ReadOnlyCollection<float> Parameters { get; }
    public EffectBlendMode BlendMode { get; }
    public EffectTransitionKind TransitionKind { get; }
    public EffectGlassShapeKind GlassShapeKind { get; }
    public int BlurIterations { get; }
    public bool Flag0 { get; }
    public bool Flag1 { get; }
    public string? CustomCode { get; }
    public int ExtraTextureCount { get; }

    internal ReadOnlySpan<float> ParametersSpan => _parameters;

    private static int[] CopyInts(IReadOnlyList<int> source)
    {
        var copy = new int[source.Count];
        for (int i = 0; i < source.Count; i++)
        {
            copy[i] = source[i];
        }

        return copy;
    }

    // ---- Source Factories ----

    public static EffectNode Content(
        int id,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(id, EffectNodeKind.Content, samplerMode: sampler, name: name);

    public static EffectNode Backdrop(
        int id,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(id, EffectNodeKind.Backdrop, samplerMode: sampler, name: name);

    public static EffectNode Image(
        int id,
        int slot,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(id, EffectNodeKind.Image, imageSlot: slot, samplerMode: sampler, name: name);

    public static EffectNode PlanarYuv(
        int id,
        EffectYuvColorSpace colorSpace = EffectYuvColorSpace.Bt709,
        EffectTransferFunction transfer = EffectTransferFunction.Bt709,
        bool fullRange = false,
        float hdrMaxNits = 1000f,
        float paperWhiteNits = 200f,
        bool isP010 = false,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.PlanarYuv,
            samplerMode: sampler,
            yuvColorSpace: colorSpace,
            transferFunction: transfer,
            yuvFullRange: fullRange,
            hdrMaxNits: hdrMaxNits,
            paperWhiteNits: paperWhiteNits,
            flag0: isP010,
            name: name);

    public static EffectNode ColorSource(int id, Vector4 rgba, string? name = null) =>
        new(id, EffectNodeKind.ColorSource, color: rgba, name: name);

    public static EffectNode ShaderToyGlsl(
        int id,
        string glslSource,
        float time = 0f,
        float timeDelta = 1f / 60f,
        int frame = 0,
        Vector4 mouse = default,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.ShaderToyGlsl,
            customCode: glslSource,
            parameters: new[] { time, timeDelta, (float)frame, 60f, mouse.X, mouse.Y, mouse.Z, mouse.W },
            name: name);

    // ---- Pointwise Factories ----

    /// <summary>
    /// 5x4 color matrix (20 floats: row0[4], row1[4], row2[4], row3[4], offset[4]).
    /// </summary>
    public static EffectNode ColorMatrix(
        int id,
        int input,
        float[] matrix5x4,
        bool premultipliedInput = false,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.ColorMatrix,
            inputs: new[] { input },
            parameters: matrix5x4,
            flag0: premultipliedInput,
            name: name);

    public static EffectNode Tint(int id, int input, Vector4 tintRgba, float amount = 1f, string? name = null) =>
        new(
            id,
            EffectNodeKind.Tint,
            inputs: new[] { input },
            color: tintRgba,
            parameters: new[] { amount },
            name: name);

    public static EffectNode Saturation(int id, int input, float saturation, string? name = null) =>
        new(
            id,
            EffectNodeKind.Saturation,
            inputs: new[] { input },
            parameters: new[] { saturation },
            name: name);

    public static EffectNode Sepia(int id, int input, float intensity, string? name = null) =>
        new(
            id,
            EffectNodeKind.Sepia,
            inputs: new[] { input },
            parameters: new[] { intensity },
            name: name);

    public static EffectNode BrightnessContrast(
        int id,
        int input,
        float brightness,
        float contrast,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.BrightnessContrast,
            inputs: new[] { input },
            parameters: new[] { brightness, contrast },
            name: name);

    public static EffectNode Invert(int id, int input, float amount = 1f, string? name = null) =>
        new(
            id,
            EffectNodeKind.Invert,
            inputs: new[] { input },
            parameters: new[] { amount },
            name: name);

    public static EffectNode LinearTransfer(
        int id,
        int input,
        Vector4 slope,
        Vector4 intercept,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.LinearTransfer,
            inputs: new[] { input },
            color: slope,
            secondaryColor: intercept,
            name: name);

    public static EffectNode LuminanceToAlpha(int id, int input, string? name = null) =>
        new(id, EffectNodeKind.LuminanceToAlpha, inputs: new[] { input }, name: name);

    public static EffectNode Opacity(int id, int input, float opacity, string? name = null) =>
        new(
            id,
            EffectNodeKind.Opacity,
            inputs: new[] { input },
            parameters: new[] { opacity },
            name: name);

    public static EffectNode CrossFade(
        int id,
        int inputA,
        int inputB,
        float weight,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.CrossFade,
            inputs: new[] { inputA, inputB },
            parameters: new[] { weight },
            name: name);

    public static EffectNode Blend(
        int id,
        int destinationInput,
        int sourceInput,
        EffectBlendMode mode,
        float opacity = 1f,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.Blend,
            inputs: new[] { destinationInput, sourceInput },
            blendMode: mode,
            parameters: new[] { opacity },
            name: name);

    public static EffectNode ArithmeticComposite(
        int id,
        int inputA,
        int inputB,
        float k1,
        float k2,
        float k3,
        float k4,
        bool clampOutput = true,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.ArithmeticComposite,
            inputs: new[] { inputA, inputB },
            parameters: new[] { k1, k2, k3, k4 },
            flag0: clampOutput,
            name: name);

    public static EffectNode AlphaMask(
        int id,
        int input,
        int maskInput,
        bool invertMask = false,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.AlphaMask,
            inputs: new[] { input, maskInput },
            flag0: invertMask,
            name: name);

    public static EffectNode MaterialNoise(
        int id,
        int input,
        Vector4 noiseColor,
        float opacity,
        Vector2 origin = default,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.MaterialNoise,
            inputs: new[] { input },
            color: noiseColor,
            parameters: new[] { opacity, origin.X, origin.Y },
            name: name);

    public static EffectNode SceneLighting(
        int id,
        int input,
        Vector3 lightDirection,
        Vector4 lightColor,
        float ambient = 0.25f,
        float diffuse = 0.75f,
        float specular = 0.35f,
        float shininess = 24f,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.SceneLighting,
            inputs: new[] { input },
            color: lightColor,
            secondaryColor: new Vector4(lightDirection, 0f),
            parameters: new[] { ambient, diffuse, specular, shininess },
            name: name);

    public static EffectNode YuvToRgb(
        int id,
        int input,
        EffectYuvColorSpace colorSpace = EffectYuvColorSpace.Bt709,
        bool fullRange = false,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.YuvToRgb,
            inputs: new[] { input },
            yuvColorSpace: colorSpace,
            yuvFullRange: fullRange,
            name: name);

    public static EffectNode PqTonemap(
        int id,
        int input,
        float paperWhiteNits = 200f,
        float hdrMaxNits = 1000f,
        bool outputScRgb = false,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.PqTonemap,
            inputs: new[] { input },
            paperWhiteNits: paperWhiteNits,
            hdrMaxNits: hdrMaxNits,
            flag0: outputScRgb,
            parameters: new[] { paperWhiteNits, hdrMaxNits },
            name: name);

    /// <summary>
    /// Fusable pointwise WGSL expression. The expression can reference <c>src</c> (vec4&lt;f32&gt;),
    /// <c>uv</c> (vec2&lt;f32&gt;), <c>frag_pos</c> (vec2&lt;f32&gt;), and <c>p0</c>/<c>p1</c> (vec4&lt;f32&gt; uniforms).
    /// </summary>
    public static EffectNode CustomWgslExpr(
        int id,
        int input,
        string wgslExpression,
        Vector4 param0 = default,
        Vector4 param1 = default,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.CustomWgslExpr,
            inputs: new[] { input },
            customCode: wgslExpression,
            color: param0,
            secondaryColor: param1,
            name: name);

    // ---- Spatial Barrier Factories ----

    public static EffectNode GaussianBlur(
        int id,
        int input,
        float sigma,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.GaussianBlur,
            inputs: new[] { input },
            samplerMode: sampler,
            parameters: new[] { sigma },
            name: name);

    public static EffectNode DualKawaseBlur(
        int id,
        int input,
        float radius,
        int iterations = 2,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.DualKawaseBlur,
            inputs: new[] { input },
            samplerMode: sampler,
            blurIterations: iterations,
            parameters: new[] { radius },
            name: name);

    public static EffectNode BoxBlur(
        int id,
        int input,
        float radius,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.BoxBlur,
            inputs: new[] { input },
            samplerMode: sampler,
            parameters: new[] { radius },
            name: name);

    public static EffectNode DropShadow(
        int id,
        int input,
        float blurSigma,
        Vector2 offset,
        Vector4 shadowColor,
        bool shadowOnly = false,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.DropShadow,
            inputs: new[] { input },
            color: shadowColor,
            parameters: new[] { blurSigma, offset.X, offset.Y },
            flag0: shadowOnly,
            name: name);

    /// <summary>
    /// 5x5 convolution matrix (up to 25 kernel floats + gain + bias).
    /// </summary>
    public static EffectNode ConvolveMatrix(
        int id,
        int input,
        float[] kernel25,
        float gain = 1f,
        float bias = 0f,
        bool keepAlpha = true,
        string? name = null)
    {
        var packed = new float[27];
        int copyLen = Math.Min(kernel25.Length, 25);
        Array.Copy(kernel25, packed, copyLen);
        packed[25] = gain;
        packed[26] = bias;
        return new EffectNode(
            id,
            EffectNodeKind.ConvolveMatrix,
            inputs: new[] { input },
            parameters: packed,
            flag0: keepAlpha,
            name: name);
    }

    public static EffectNode DisplacementMap(
        int id,
        int contentInput,
        int mapInput,
        float scaleX,
        float scaleY,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null) =>
        new(
            id,
            EffectNodeKind.DisplacementMap,
            inputs: new[] { contentInput, mapInput },
            samplerMode: sampler,
            parameters: new[] { scaleX, scaleY },
            name: name);

    public static EffectNode LiquidGlassRefraction(
        int id,
        int backdropInput,
        Vector4 tintColor,
        Vector4 fallbackColor,
        Vector4 cornerRadii,
        float refractionStrength = 0.65f,
        float chromaticDispersion = 0.22f,
        float fresnelIntensity = 0.85f,
        float specularIntensity = 0.9f,
        float specularAngleRad = -1.1f,
        float vibrancy = 1.25f,
        float mergeSmoothness = 18f,
        EffectGlassShapeKind shapeKind = EffectGlassShapeKind.RoundedRect,
        bool reduceTransparency = false,
        bool increaseContrast = false,
        bool darkMode = false,
        float rimThickness = 18f,
        float ior = 1.45f,
        float opacity = 1f,
        Vector4[]? secondaryRects = null,
        float secondaryCornerRadius = 14f,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null)
    {
        var p = new float[28];
        p[0] = cornerRadii.X;
        p[1] = cornerRadii.Y;
        p[2] = cornerRadii.Z;
        p[3] = cornerRadii.W;
        p[4] = refractionStrength;
        p[5] = chromaticDispersion;
        p[6] = fresnelIntensity;
        p[7] = specularIntensity;
        p[8] = specularAngleRad;
        p[9] = vibrancy;
        p[10] = mergeSmoothness;
        p[11] = (float)(int)shapeKind;
        p[12] = reduceTransparency ? 1f : 0f;
        p[13] = increaseContrast ? 1f : 0f;
        p[14] = darkMode ? 1f : 0f;
        int secCount = secondaryRects is null ? 0 : Math.Min(secondaryRects.Length, 3);
        p[15] = secCount;
        for (int i = 0; i < secCount; i++)
        {
            var r = secondaryRects![i];
            p[16 + i * 4 + 0] = r.X;
            p[16 + i * 4 + 1] = r.Y;
            p[16 + i * 4 + 2] = r.Z;
            p[16 + i * 4 + 3] = r.W;
        }

        // Extra parameters packed into SecondaryColor? No, keep clean in parameters[28..31] -> expand array to 32 floats!
        var full = new float[32];
        Array.Copy(p, full, p.Length);
        full[28] = secondaryCornerRadius;
        full[29] = opacity;
        full[30] = rimThickness;
        full[31] = ior;

        return new EffectNode(
            id,
            EffectNodeKind.LiquidGlassRefraction,
            inputs: new[] { backdropInput },
            samplerMode: sampler,
            color: tintColor,
            secondaryColor: fallbackColor,
            parameters: full,
            glassShapeKind: shapeKind,
            flag0: reduceTransparency,
            flag1: increaseContrast,
            name: name);
    }

    public static EffectNode ShaderTransition(
        int id,
        int fromInput,
        int toInput,
        EffectTransitionKind transitionKind,
        float progress,
        float smoothness = 0.08f,
        float angleRad = 0f,
        float blurStrength = 12f,
        int? maskInput = null,
        string? customWgslBody = null,
        bool stochasticDissolve = false,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        string? name = null)
    {
        var inputs = maskInput.HasValue
            ? new[] { fromInput, toInput, maskInput.Value }
            : new[] { fromInput, toInput };
        return new EffectNode(
            id,
            EffectNodeKind.ShaderTransition,
            inputs: inputs,
            samplerMode: sampler,
            transitionKind: transitionKind,
            parameters: new[] { progress, smoothness, angleRad, blurStrength, stochasticDissolve ? 1f : 0f },
            customCode: customWgslBody,
            flag0: stochasticDissolve,
            name: name);
    }

    /// <summary>
    /// Full custom WGSL pass supporting primary content + up to 8 child image textures + filterable sampler.
    /// Supply a WGSL function <c>fn effect_main(uv: vec2&lt;f32&gt;) -> vec4&lt;f32&gt;</c> (or complete WGSL module
    /// containing <c>vs_main</c> and <c>fs_main</c>).
    /// </summary>
    public static EffectNode CustomWgslPass(
        int id,
        int primaryInput,
        string wgslCode,
        IReadOnlyList<int>? extraInputs = null,
        float[]? uniformFloats = null,
        EffectSamplerMode sampler = EffectSamplerMode.LinearClamp,
        bool isCompleteModule = false,
        string? name = null)
    {
        int extraCount = extraInputs?.Count ?? 0;
        var allInputs = new int[1 + extraCount];
        allInputs[0] = primaryInput;
        for (int i = 0; i < extraCount; i++)
        {
            allInputs[1 + i] = extraInputs![i];
        }

        return new EffectNode(
            id,
            EffectNodeKind.CustomWgslPass,
            inputs: allInputs,
            samplerMode: sampler,
            parameters: uniformFloats,
            customCode: wgslCode,
            extraTextureCount: extraCount,
            flag0: isCompleteModule,
            name: name);
    }
}

public sealed class EffectGraphDefinition
{
    public EffectGraphDefinition(
        IReadOnlyList<EffectNode> nodes,
        int outputNodeId,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm,
        string? label = null)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        var copy = new EffectNode[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            copy[i] = nodes[i] ?? throw new ArgumentNullException(nameof(nodes), $"Node at index {i} is null.");
        }

        Nodes = Array.AsReadOnly(copy);
        OutputNodeId = outputNodeId;
        OutputFormat = outputFormat;
        Label = string.IsNullOrWhiteSpace(label) ? "EffectGraph" : label;
    }

    public ReadOnlyCollection<EffectNode> Nodes { get; }
    public int OutputNodeId { get; }
    public EffectPixelFormat OutputFormat { get; }
    public string Label { get; }

    public IReadOnlyList<EffectValidationError> Validate() =>
        EffectGraphCompiler.Validate(this);
}

public sealed class EffectGraphBuilder
{
    private readonly List<EffectNode> _nodes = new();
    private int _nextId = 1;
    private readonly string _label;
    private readonly EffectPixelFormat _outputFormat;

    public EffectGraphBuilder(
        string? label = null,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm)
    {
        _label = string.IsNullOrWhiteSpace(label) ? "EffectGraph" : label;
        _outputFormat = outputFormat;
    }

    public int AllocateId() => _nextId++;

    public int Add(Func<int, EffectNode> factory)
    {
        ArgumentNullException.ThrowIfNull(factory);
        int id = AllocateId();
        var node = factory(id);
        if (node.Id != id)
        {
            throw new InvalidOperationException($"Node factory returned id {node.Id} instead of allocated id {id}.");
        }

        _nodes.Add(node);
        return id;
    }

    public int AddNode(EffectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        _nodes.Add(node);
        if (node.Id >= _nextId)
        {
            _nextId = node.Id + 1;
        }

        return node.Id;
    }

    public EffectGraphDefinition Build(int outputNodeId) =>
        new(_nodes, outputNodeId, _outputFormat, _label);
}
