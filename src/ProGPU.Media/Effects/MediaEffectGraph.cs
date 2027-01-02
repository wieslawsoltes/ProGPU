using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Numerics;

namespace ProGPU.Media.Effects;

public enum MediaVideoSamplingMode
{
    Linear = 0,
    Nearest = 1
}

public enum MediaVideoEffectNodeKind
{
    ColorTransform = 0,
    Tint = 1,
    Saturation = 2,
    Sepia = 3,
    BrightnessContrast = 4,
    Invert = 5,
    LuminanceToAlpha = 6,
    Opacity = 7,
    GaussianBlur = 8,
    DualKawaseBlur = 9,
    BoxBlur = 10,
    CustomWgslExpr = 11,
    CustomWgslPass = 12
}

/// <summary>
/// Immutable media-layer video effect graph stage that bridges existing
/// <see cref="IMediaVideoGraphEffect"/> pipelines and custom WGSL video filters
/// into ProGPU's unified WGSL Effect Graph compiler.
/// </summary>
public sealed class MediaVideoEffectNode
{
    private readonly float[] _parameters;

    public MediaVideoEffectNode(
        MediaVideoEffectNodeKind kind,
        string? name = null,
        MediaVideoColorTransform? colorTransform = null,
        float blurStandardDeviation = 0f,
        int blurIterations = 2,
        Vector4 color = default,
        Vector4 secondaryColor = default,
        float[]? parameters = null,
        string? customWgsl = null,
        bool isCompleteWgslModule = false,
        MediaVideoSamplingMode samplingMode = MediaVideoSamplingMode.Linear)
    {
        if (!float.IsFinite(blurStandardDeviation) || blurStandardDeviation < 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(blurStandardDeviation));
        }

        if (blurIterations < 1 || blurIterations > 5)
        {
            throw new ArgumentOutOfRangeException(nameof(blurIterations));
        }

        if (!IsFinite(color) || !IsFinite(secondaryColor))
        {
            throw new ArgumentOutOfRangeException(nameof(color), "Color values must be finite.");
        }

        if (parameters is not null)
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                if (!float.IsFinite(parameters[i]))
                {
                    throw new ArgumentOutOfRangeException(nameof(parameters), $"Parameter[{i}] must be finite.");
                }
            }
        }

        if (kind is MediaVideoEffectNodeKind.CustomWgslExpr or MediaVideoEffectNodeKind.CustomWgslPass &&
            string.IsNullOrWhiteSpace(customWgsl))
        {
            throw new ArgumentException("Custom WGSL video effect node requires non-empty WGSL code.", nameof(customWgsl));
        }

        Kind = kind;
        Name = string.IsNullOrWhiteSpace(name) ? kind.ToString() : name;
        ColorTransform = colorTransform ?? MediaVideoColorTransform.Identity;
        BlurStandardDeviation = blurStandardDeviation;
        BlurIterations = blurIterations;
        Color = color;
        SecondaryColor = secondaryColor;
        _parameters = parameters is { Length: > 0 } ? (float[])parameters.Clone() : Array.Empty<float>();
        Parameters = Array.AsReadOnly(_parameters);
        CustomWgsl = customWgsl;
        IsCompleteWgslModule = isCompleteWgslModule;
        SamplingMode = samplingMode;
    }

    public MediaVideoEffectNodeKind Kind { get; }
    public string Name { get; }
    public MediaVideoColorTransform ColorTransform { get; }
    public float BlurStandardDeviation { get; }
    public int BlurIterations { get; }
    public Vector4 Color { get; }
    public Vector4 SecondaryColor { get; }
    public ReadOnlyCollection<float> Parameters { get; }
    public string? CustomWgsl { get; }
    public bool IsCompleteWgslModule { get; }
    public MediaVideoSamplingMode SamplingMode { get; }

    public static MediaVideoEffectNode FromColorTransform(MediaVideoColorTransform transform, string? name = null) =>
        new(MediaVideoEffectNodeKind.ColorTransform, name: name ?? "ColorTransform", colorTransform: transform);

    public static MediaVideoEffectNode FromGaussianBlur(float standardDeviation, string? name = null) =>
        new(MediaVideoEffectNodeKind.GaussianBlur, name: name ?? "GaussianBlur", blurStandardDeviation: standardDeviation);

    public static MediaVideoEffectNode FromDualKawaseBlur(float radius, int iterations = 2, string? name = null) =>
        new(MediaVideoEffectNodeKind.DualKawaseBlur, name: name ?? "DualKawaseBlur", blurStandardDeviation: radius, blurIterations: iterations);

    public static MediaVideoEffectNode FromBoxBlur(float radius, string? name = null) =>
        new(MediaVideoEffectNodeKind.BoxBlur, name: name ?? "BoxBlur", blurStandardDeviation: radius);

    public static MediaVideoEffectNode FromTint(Vector4 tintRgba, float amount = 1f, string? name = null) =>
        new(MediaVideoEffectNodeKind.Tint, name: name ?? "Tint", color: tintRgba, parameters: new[] { amount });

    public static MediaVideoEffectNode FromSaturation(float saturation, string? name = null) =>
        new(MediaVideoEffectNodeKind.Saturation, name: name ?? "Saturation", parameters: new[] { saturation });

    public static MediaVideoEffectNode FromSepia(float intensity, string? name = null) =>
        new(MediaVideoEffectNodeKind.Sepia, name: name ?? "Sepia", parameters: new[] { intensity });

    public static MediaVideoEffectNode FromBrightnessContrast(float brightness, float contrast, string? name = null) =>
        new(MediaVideoEffectNodeKind.BrightnessContrast, name: name ?? "BrightnessContrast", parameters: new[] { brightness, contrast });

    public static MediaVideoEffectNode FromInvert(float amount = 1f, string? name = null) =>
        new(MediaVideoEffectNodeKind.Invert, name: name ?? "Invert", parameters: new[] { amount });

    public static MediaVideoEffectNode FromLuminanceToAlpha(string? name = null) =>
        new(MediaVideoEffectNodeKind.LuminanceToAlpha, name: name ?? "LuminanceToAlpha");

    public static MediaVideoEffectNode FromOpacity(float opacity, string? name = null) =>
        new(MediaVideoEffectNodeKind.Opacity, name: name ?? "Opacity", parameters: new[] { opacity });

    public static MediaVideoEffectNode FromCustomWgslExpr(
        string wgslExpression,
        Vector4 param0 = default,
        Vector4 param1 = default,
        string? name = null) =>
        new(
            MediaVideoEffectNodeKind.CustomWgslExpr,
            name: name ?? "CustomWgslExpr",
            color: param0,
            secondaryColor: param1,
            customWgsl: wgslExpression);

    public static MediaVideoEffectNode FromCustomWgslPass(
        string wgslCode,
        float[]? uniformFloats = null,
        bool isCompleteModule = false,
        MediaVideoSamplingMode samplingMode = MediaVideoSamplingMode.Linear,
        string? name = null) =>
        new(
            MediaVideoEffectNodeKind.CustomWgslPass,
            name: name ?? "CustomWgslPass",
            parameters: uniformFloats,
            customWgsl: wgslCode,
            isCompleteWgslModule: isCompleteModule,
            samplingMode: samplingMode);

    public float[] CopyParameters() => (float[])_parameters.Clone();

    private static bool IsFinite(Vector4 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);
}

/// <summary>
/// Typed video effect contract that contributes one or more unified WGSL effect
/// graph nodes without reflection or CPU pixel callbacks.
/// </summary>
public interface IMediaVideoEffectGraphNodeEffect : IMediaEffect
{
    MediaVideoEffectNode CaptureGraphNode();
}

/// <summary>
/// Immutable, AOT-compatible descriptor for a unified WGSL video filter graph.
/// Bridges ordered <see cref="IMediaVideoGraphEffect"/> lists,
/// <see cref="MediaVideoEffectPlan"/> snapshots, and arbitrary WGSL video nodes.
/// </summary>
public sealed class MediaVideoEffectGraphDescriptor
{
    public static MediaVideoEffectGraphDescriptor Identity { get; } =
        new(Array.Empty<MediaVideoEffectNode>());

    public MediaVideoEffectGraphDescriptor(
        IReadOnlyList<MediaVideoEffectNode> nodes,
        MediaVideoSamplingMode samplingMode = MediaVideoSamplingMode.Linear,
        float paperWhiteNits = 200f,
        float hdrMaxNits = 1000f,
        bool applyPqTonemap = false,
        bool outputScRgb = false)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        if (!float.IsFinite(paperWhiteNits) || paperWhiteNits <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(paperWhiteNits));
        }

        if (!float.IsFinite(hdrMaxNits) || hdrMaxNits <= 0f)
        {
            throw new ArgumentOutOfRangeException(nameof(hdrMaxNits));
        }

        var copy = new MediaVideoEffectNode[nodes.Count];
        for (int i = 0; i < nodes.Count; i++)
        {
            copy[i] = nodes[i] ?? throw new ArgumentNullException(nameof(nodes), $"Node at index {i} is null.");
        }

        Nodes = Array.AsReadOnly(copy);
        SamplingMode = samplingMode;
        PaperWhiteNits = paperWhiteNits;
        HdrMaxNits = hdrMaxNits;
        ApplyPqTonemap = applyPqTonemap;
        OutputScRgb = outputScRgb;
        StructuralHash = ComputeStructuralHash(copy, samplingMode, applyPqTonemap, outputScRgb);
    }

    public ReadOnlyCollection<MediaVideoEffectNode> Nodes { get; }
    public MediaVideoSamplingMode SamplingMode { get; }
    public float PaperWhiteNits { get; }
    public float HdrMaxNits { get; }
    public bool ApplyPqTonemap { get; }
    public bool OutputScRgb { get; }
    public ulong StructuralHash { get; }
    public bool IsIdentity => Nodes.Count == 0 && !ApplyPqTonemap;

    public static MediaVideoEffectGraphDescriptor FromVideoEffects(
        IEnumerable<IMediaEffect> effects,
        MediaVideoSamplingMode samplingMode = MediaVideoSamplingMode.Linear,
        float paperWhiteNits = 200f,
        float hdrMaxNits = 1000f,
        bool applyPqTonemap = false,
        bool outputScRgb = false)
    {
        ArgumentNullException.ThrowIfNull(effects);
        var nodes = new List<MediaVideoEffectNode>();

        foreach (var effect in effects)
        {
            if (effect is null)
            {
                continue;
            }

            if (effect is IMediaVideoEffectGraphNodeEffect graphNodeEffect)
            {
                nodes.Add(graphNodeEffect.CaptureGraphNode());
            }
            else if (effect is IMediaVideoGraphEffect legacyVideoEffect)
            {
                MediaVideoGraphEffectState state = legacyVideoEffect.CaptureState();
                switch (state.Kind)
                {
                    case MediaVideoGraphEffectKind.ColorTransform:
                        if (!state.ColorTransform.IsIdentity)
                        {
                            nodes.Add(MediaVideoEffectNode.FromColorTransform(state.ColorTransform, legacyVideoEffect.Id));
                        }

                        break;

                    case MediaVideoGraphEffectKind.GaussianBlur:
                        if (state.BlurStandardDeviation > 0f)
                        {
                            nodes.Add(MediaVideoEffectNode.FromGaussianBlur(state.BlurStandardDeviation, legacyVideoEffect.Id));
                        }

                        break;
                }
            }
        }

        return new MediaVideoEffectGraphDescriptor(
            nodes,
            samplingMode,
            paperWhiteNits,
            hdrMaxNits,
            applyPqTonemap,
            outputScRgb);
    }

    public static MediaVideoEffectGraphDescriptor FromEffectPlan(
        in MediaVideoEffectPlan plan,
        MediaVideoSamplingMode samplingMode = MediaVideoSamplingMode.Linear)
    {
        if (plan.IsIdentity)
        {
            return new MediaVideoEffectGraphDescriptor(Array.Empty<MediaVideoEffectNode>(), samplingMode);
        }

        var nodes = new List<MediaVideoEffectNode>(2);
        if (!plan.ColorTransform.IsIdentity)
        {
            nodes.Add(MediaVideoEffectNode.FromColorTransform(plan.ColorTransform));
        }

        if (plan.HasSpatialEffect)
        {
            nodes.Add(MediaVideoEffectNode.FromGaussianBlur(plan.BlurStandardDeviation));
        }

        return new MediaVideoEffectGraphDescriptor(nodes, samplingMode);
    }

    public MediaVideoEffectGraphDescriptor WithNode(MediaVideoEffectNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var next = new MediaVideoEffectNode[Nodes.Count + 1];
        for (int i = 0; i < Nodes.Count; i++)
        {
            next[i] = Nodes[i];
        }

        next[Nodes.Count] = node;
        return new MediaVideoEffectGraphDescriptor(
            next,
            SamplingMode,
            PaperWhiteNits,
            HdrMaxNits,
            ApplyPqTonemap,
            OutputScRgb);
    }

    public MediaVideoEffectGraphDescriptor WithCustomWgslExpr(
        string wgslExpression,
        Vector4 param0 = default,
        Vector4 param1 = default,
        string? name = null) =>
        WithNode(MediaVideoEffectNode.FromCustomWgslExpr(wgslExpression, param0, param1, name));

    public MediaVideoEffectGraphDescriptor WithCustomWgslPass(
        string wgslCode,
        float[]? uniformFloats = null,
        bool isCompleteModule = false,
        string? name = null) =>
        WithNode(MediaVideoEffectNode.FromCustomWgslPass(wgslCode, uniformFloats, isCompleteModule, SamplingMode, name));

    private static ulong ComputeStructuralHash(
        MediaVideoEffectNode[] nodes,
        MediaVideoSamplingMode samplingMode,
        bool applyPqTonemap,
        bool outputScRgb)
    {
        ulong hash = 14695981039346656037UL;
        void Mix(ulong v)
        {
            hash ^= v;
            hash *= 1099511628211UL;
        }

        Mix((ulong)samplingMode);
        Mix(applyPqTonemap ? 1UL : 0UL);
        Mix(outputScRgb ? 1UL : 0UL);
        Mix((ulong)nodes.Length);
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes[i];
            Mix((ulong)n.Kind);
            Mix((ulong)n.BlurIterations);
            Mix((ulong)n.SamplingMode);
            Mix(n.IsCompleteWgslModule ? 1UL : 0UL);
            if (n.Kind == MediaVideoEffectNodeKind.CustomWgslPass)
            {
                Mix((ulong)Math.Max(1, (n.Parameters.Count + 3) / 4));
            }

            if (!string.IsNullOrEmpty(n.CustomWgsl))
            {
                Mix((ulong)n.CustomWgsl.Length);
                for (int c = 0; c < n.CustomWgsl.Length; c++)
                {
                    Mix(n.CustomWgsl[c]);
                }
            }
        }

        return hash;
    }
}

/// <summary>
/// Typed, reflection-free factory for activating custom WGSL video effect nodes
/// via <see cref="MediaEffectRegistry"/>.
/// </summary>
public sealed class MediaVideoWgslEffectFactory : IMediaEffectFactory
{
    public const string WgslExpressionPropertyName = "WgslExpression";
    public const string WgslPassPropertyName = "WgslPass";
    public const string Param0PropertyName = "Param0";
    public const string Param1PropertyName = "Param1";

    public MediaVideoWgslEffectFactory(string activatableClassId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException("WGSL video effect can only be activated as a video effect.", nameof(descriptor));
        }

        Vector4 p0 = ReadVector4(descriptor.Properties, Param0PropertyName);
        Vector4 p1 = ReadVector4(descriptor.Properties, Param1PropertyName);

        if (descriptor.Properties.TryGetValue(WgslPassPropertyName, out object? passObj) &&
            passObj is string passWgsl &&
            !string.IsNullOrWhiteSpace(passWgsl))
        {
            var node = MediaVideoEffectNode.FromCustomWgslPass(
                passWgsl,
                new[] { p0.X, p0.Y, p0.Z, p0.W, p1.X, p1.Y, p1.Z, p1.W },
                name: ActivatableClassId);
            return new MediaVideoWgslNodeEffect(ActivatableClassId, node);
        }

        if (descriptor.Properties.TryGetValue(WgslExpressionPropertyName, out object? exprObj) &&
            exprObj is string exprWgsl &&
            !string.IsNullOrWhiteSpace(exprWgsl))
        {
            var node = MediaVideoEffectNode.FromCustomWgslExpr(exprWgsl, p0, p1, ActivatableClassId);
            return new MediaVideoWgslNodeEffect(ActivatableClassId, node);
        }

        throw new ArgumentException(
            $"Descriptor must provide either '{WgslExpressionPropertyName}' or '{WgslPassPropertyName}'.",
            nameof(descriptor));
    }

    private static Vector4 ReadVector4(IReadOnlyDictionary<string, object?> properties, string key)
    {
        if (properties.TryGetValue(key, out object? value) && value is Vector4 vec)
        {
            return vec;
        }

        return Vector4.Zero;
    }

    private sealed class MediaVideoWgslNodeEffect : IMediaVideoEffectGraphNodeEffect
    {
        private readonly MediaVideoEffectNode _node;

        public MediaVideoWgslNodeEffect(string id, MediaVideoEffectNode node)
        {
            Id = id;
            _node = node;
        }

        public string Id { get; }
        public MediaEffectKind Kind => MediaEffectKind.Video;
        public MediaVideoEffectNode CaptureGraphNode() => _node;
        public void Dispose() { }
    }
}
