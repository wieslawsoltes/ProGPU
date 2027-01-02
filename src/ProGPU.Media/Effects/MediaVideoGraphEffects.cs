namespace ProGPU.Media.Effects;

using System.Numerics;
using ProGPU.Backend;

/// <summary>
/// An affine straight-RGB transform. Each row stores three channel
/// coefficients and one additive offset. Alpha is preserved by contract.
/// </summary>
public readonly record struct MediaVideoColorTransform
{
    public MediaVideoColorTransform(
        Vector4 red,
        Vector4 green,
        Vector4 blue)
    {
        if (!IsFinite(red) ||
            !IsFinite(green) ||
            !IsFinite(blue))
        {
            throw new ArgumentOutOfRangeException(
                nameof(red),
                "Video color-transform values must be finite.");
        }

        Red = red;
        Green = green;
        Blue = blue;
    }

    public static MediaVideoColorTransform Identity =>
        new(
            new Vector4(1f, 0f, 0f, 0f),
            new Vector4(0f, 1f, 0f, 0f),
            new Vector4(0f, 0f, 1f, 0f));

    public Vector4 Red { get; }

    public Vector4 Green { get; }

    public Vector4 Blue { get; }

    public bool IsIdentity =>
        this == Identity;

    /// <summary>
    /// Returns a transform that applies this transform first and
    /// <paramref name="next"/> second. Work and storage are fixed O(1).
    /// </summary>
    public MediaVideoColorTransform Then(
        in MediaVideoColorTransform next) =>
        new(
            ComposeRow(next.Red),
            ComposeRow(next.Green),
            ComposeRow(next.Blue));

    public Vector3 Transform(Vector3 color) =>
        new(
            Dot(Red, color),
            Dot(Green, color),
            Dot(Blue, color));

    private Vector4 ComposeRow(Vector4 next) =>
        new(
            next.X * Red.X +
                next.Y * Green.X +
                next.Z * Blue.X,
            next.X * Red.Y +
                next.Y * Green.Y +
                next.Z * Blue.Y,
            next.X * Red.Z +
                next.Y * Green.Z +
                next.Z * Blue.Z,
            next.X * Red.W +
                next.Y * Green.W +
                next.Z * Blue.W +
                next.W);

    private static float Dot(
        Vector4 row,
        Vector3 color) =>
        row.X * color.X +
        row.Y * color.Y +
        row.Z * color.Z +
        row.W;

    private static bool IsFinite(Vector4 value) =>
        float.IsFinite(value.X) &&
        float.IsFinite(value.Y) &&
        float.IsFinite(value.Z) &&
        float.IsFinite(value.W);
}

public enum MediaVideoGraphEffectKind
{
    ColorTransform = 1,
    GaussianBlur = 2,
    ColorManagement = 3,
    ToneMapping = 4,
    IccProfile = 5
}

/// <summary>
/// Portable color-space conversion node for linear-light and wide-gamut/HDR video pipelines.
/// </summary>
public readonly record struct MediaVideoColorManagementNode(
    ProGpuColorSpace? SourceColorSpace,
    ProGpuColorSpace? TargetColorSpace,
    bool LinearLightEffects = true,
    HdrDisplayMetadata? DisplayMetadata = null);

/// <summary>
/// Portable HDR/SDR shader tone-mapping node.
/// </summary>
public readonly record struct MediaVideoToneMappingNode(
    ToneMappingOptions ToneMapping,
    HdrDisplayMetadata? DisplayMetadata = null);

/// <summary>
/// Portable ICC v2/v4 profile conversion node.
/// </summary>
public readonly record struct MediaVideoIccProfileNode(
    IccColorProfile? SourceIccProfile,
    IccColorProfile? TargetIccProfile = null,
    IccRenderingIntent Intent = IccRenderingIntent.RelativeColorimetric,
    bool BlackPointCompensation = false);

/// <summary>
/// Allocation-free snapshot of a portable GPU video-effect node.
/// </summary>
public readonly record struct MediaVideoGraphEffectState
{
    public MediaVideoGraphEffectState(
        MediaVideoGraphEffectKind kind,
        MediaVideoColorTransform colorTransform)
    {
        if (kind !=
            MediaVideoGraphEffectKind.ColorTransform)
        {
            throw new ArgumentOutOfRangeException(
                nameof(kind));
        }

        Kind = kind;
        ColorTransform = colorTransform;
        BlurStandardDeviation = 0f;
    }

    public MediaVideoGraphEffectState(
        MediaVideoGraphEffectKind kind,
        float blurStandardDeviation)
    {
        if (kind !=
            MediaVideoGraphEffectKind.GaussianBlur ||
            !float.IsFinite(blurStandardDeviation) ||
            blurStandardDeviation < 0f ||
            blurStandardDeviation >
                MediaVideoGaussianBlurEffectFactory
                    .MaximumStandardDeviation)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blurStandardDeviation));
        }

        Kind = kind;
        ColorTransform =
            MediaVideoColorTransform.Identity;
        BlurStandardDeviation =
            blurStandardDeviation;
    }

    public MediaVideoGraphEffectState(
        MediaVideoGraphEffectKind kind,
        MediaVideoColorManagementNode colorManagement)
    {
        if (kind != MediaVideoGraphEffectKind.ColorManagement)
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        Kind = kind;
        ColorTransform = MediaVideoColorTransform.Identity;
        BlurStandardDeviation = 0f;
        ColorManagement = colorManagement;
    }

    public MediaVideoGraphEffectState(
        MediaVideoGraphEffectKind kind,
        MediaVideoToneMappingNode toneMapping)
    {
        if (kind != MediaVideoGraphEffectKind.ToneMapping)
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        Kind = kind;
        ColorTransform = MediaVideoColorTransform.Identity;
        BlurStandardDeviation = 0f;
        ToneMapping = toneMapping;
    }

    public MediaVideoGraphEffectState(
        MediaVideoGraphEffectKind kind,
        MediaVideoIccProfileNode iccProfile)
    {
        if (kind != MediaVideoGraphEffectKind.IccProfile)
        {
            throw new ArgumentOutOfRangeException(nameof(kind));
        }

        Kind = kind;
        ColorTransform = MediaVideoColorTransform.Identity;
        BlurStandardDeviation = 0f;
        IccProfile = iccProfile;
    }

    public MediaVideoGraphEffectKind Kind { get; }

    public MediaVideoColorTransform ColorTransform { get; }

    public float BlurStandardDeviation { get; }

    public MediaVideoColorManagementNode? ColorManagement { get; }

    public MediaVideoToneMappingNode? ToneMapping { get; }

    public MediaVideoIccProfileNode? IccProfile { get; }
}

/// <summary>
/// A typed video effect that can be snapshotted into a provider-neutral GPU
/// node without reflection, assembly scanning, or managed pixel callbacks.
/// </summary>
public interface IMediaVideoGraphEffect :
    IMediaEffect
{
    MediaVideoGraphEffectState CaptureState();
}

/// <summary>
/// Allocation-free provider snapshot of the currently portable video-effect
/// graph. Affine nodes are composed in declared order. For opaque encoded
/// video, normalized clamped Gaussian convolution commutes with the affine RGB
/// transform, so Gaussian nodes combine by adding their variances and
/// providers execute at most one spatial blur boundary for the plan.
/// </summary>
public readonly record struct MediaVideoEffectPlan
{
    private readonly MediaVideoColorTransform
        _colorTransform;
    private readonly float _blurStandardDeviation;
    private readonly bool _isInitialized;

    public MediaVideoEffectPlan(
        MediaVideoColorTransform colorTransform,
        float blurStandardDeviation)
        : this(colorTransform, blurStandardDeviation, null, null, null)
    {
    }

    public MediaVideoEffectPlan(
        MediaVideoColorTransform colorTransform,
        float blurStandardDeviation,
        MediaVideoColorManagementNode? colorManagement,
        MediaVideoToneMappingNode? toneMapping,
        MediaVideoIccProfileNode? iccProfile)
    {
        if (!float.IsFinite(blurStandardDeviation) ||
            blurStandardDeviation < 0f ||
            blurStandardDeviation >
                MediaVideoGaussianBlurEffectFactory
                    .MaximumStandardDeviation)
        {
            throw new ArgumentOutOfRangeException(
                nameof(blurStandardDeviation));
        }

        _colorTransform = colorTransform;
        _blurStandardDeviation =
            blurStandardDeviation;
        ColorManagement = colorManagement;
        ToneMapping = toneMapping;
        IccProfile = iccProfile;
        _isInitialized = true;
    }

    public static MediaVideoEffectPlan Identity =>
        new(
            MediaVideoColorTransform.Identity,
            0f);

    public MediaVideoColorTransform ColorTransform =>
        _isInitialized
            ? _colorTransform
            : MediaVideoColorTransform.Identity;

    public float BlurStandardDeviation =>
        _isInitialized
            ? _blurStandardDeviation
            : 0f;

    public MediaVideoColorManagementNode? ColorManagement { get; }

    public MediaVideoToneMappingNode? ToneMapping { get; }

    public MediaVideoIccProfileNode? IccProfile { get; }

    public bool HasColorManagement =>
        ColorManagement.HasValue || ToneMapping.HasValue || IccProfile.HasValue;

    public bool HasSpatialEffect =>
        BlurStandardDeviation > 0f;

    public bool IsIdentity =>
        ColorTransform.IsIdentity &&
        !HasSpatialEffect &&
        !HasColorManagement;
}

/// <summary>
/// Built-in typed factory for one ordered color-adjustment node. The factory
/// consumes a WinUI-shaped effect property set and emits one affine transform
/// that executes in a provider's retained GPU pass.
/// </summary>
public sealed class MediaVideoColorEffectFactory :
    IMediaEffectFactory
{
    public const string BrightnessPropertyName =
        "Brightness";
    public const string ContrastPropertyName =
        "Contrast";
    public const string SaturationPropertyName =
        "Saturation";
    public const string GrayscalePropertyName =
        "Grayscale";
    public const string SepiaPropertyName =
        "Sepia";
    public const string InvertPropertyName =
        "Invert";

    public MediaVideoColorEffectFactory(
        string activatableClassId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(
        in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException(
                "The color effect can be activated only as a video effect.",
                nameof(descriptor));
        }

        float brightness = Read(
            descriptor.Properties,
            BrightnessPropertyName,
            0f,
            -1f,
            1f);
        float contrast = Read(
            descriptor.Properties,
            ContrastPropertyName,
            1f,
            0f,
            2f);
        float saturation = Read(
            descriptor.Properties,
            SaturationPropertyName,
            1f,
            0f,
            2f);
        float grayscale = Read(
            descriptor.Properties,
            GrayscalePropertyName,
            0f,
            0f,
            1f);
        float sepia = Read(
            descriptor.Properties,
            SepiaPropertyName,
            0f,
            0f,
            1f);
        float invert = Read(
            descriptor.Properties,
            InvertPropertyName,
            0f,
            0f,
            1f);

        MediaVideoColorTransform transform =
            CreateTransform(
                brightness,
                contrast,
                saturation,
                grayscale,
                sepia,
                invert);
        return new MediaVideoColorEffect(
            ActivatableClassId,
            transform);
    }

    public static MediaVideoColorTransform
        CreateTransform(
            float brightness = 0f,
            float contrast = 1f,
            float saturation = 1f,
            float grayscale = 0f,
            float sepia = 0f,
            float invert = 0f)
    {
        ValidateRange(
            brightness,
            nameof(brightness),
            -1f,
            1f);
        ValidateRange(
            contrast,
            nameof(contrast),
            0f,
            2f);
        ValidateRange(
            saturation,
            nameof(saturation),
            0f,
            2f);
        ValidateRange(
            grayscale,
            nameof(grayscale),
            0f,
            1f);
        ValidateRange(
            sepia,
            nameof(sepia),
            0f,
            1f);
        ValidateRange(
            invert,
            nameof(invert),
            0f,
            1f);

        MediaVideoColorTransform result =
            MediaVideoColorTransform.Identity;
        result = result.Then(
            Offset(brightness));
        result = result.Then(
            ScaleAroundHalf(contrast));
        result = result.Then(
            Saturation(saturation));
        result = result.Then(
            Grayscale(grayscale));
        result = result.Then(
            Sepia(sepia));
        result = result.Then(
            Invert(invert));
        return result;
    }

    private static MediaVideoColorTransform Offset(
        float value) =>
        new(
            new Vector4(1f, 0f, 0f, value),
            new Vector4(0f, 1f, 0f, value),
            new Vector4(0f, 0f, 1f, value));

    private static MediaVideoColorTransform
        ScaleAroundHalf(float value)
    {
        float offset = 0.5f * (1f - value);
        return new(
            new Vector4(value, 0f, 0f, offset),
            new Vector4(0f, value, 0f, offset),
            new Vector4(0f, 0f, value, offset));
    }

    private static MediaVideoColorTransform Saturation(
        float value)
    {
        const float red = 0.2126f;
        const float green = 0.7152f;
        const float blue = 0.0722f;
        float inverse = 1f - value;
        return new(
            new Vector4(
                red * inverse + value,
                green * inverse,
                blue * inverse,
                0f),
            new Vector4(
                red * inverse,
                green * inverse + value,
                blue * inverse,
                0f),
            new Vector4(
                red * inverse,
                green * inverse,
                blue * inverse + value,
                0f));
    }

    private static MediaVideoColorTransform Grayscale(
        float value)
    {
        const float red = 0.2126f;
        const float green = 0.7152f;
        const float blue = 0.0722f;
        float inverse = 1f - value;
        return new(
            new Vector4(
                inverse + red * value,
                green * value,
                blue * value,
                0f),
            new Vector4(
                red * value,
                inverse + green * value,
                blue * value,
                0f),
            new Vector4(
                red * value,
                green * value,
                inverse + blue * value,
                0f));
    }

    private static MediaVideoColorTransform Sepia(
        float value)
    {
        float inverse = 1f - value;
        return new(
            new Vector4(
                inverse + 0.393f * value,
                0.769f * value,
                0.189f * value,
                0f),
            new Vector4(
                0.349f * value,
                inverse + 0.686f * value,
                0.168f * value,
                0f),
            new Vector4(
                0.272f * value,
                0.534f * value,
                inverse + 0.131f * value,
                0f));
    }

    private static MediaVideoColorTransform Invert(
        float value)
    {
        float scale = 1f - 2f * value;
        return new(
            new Vector4(scale, 0f, 0f, value),
            new Vector4(0f, scale, 0f, value),
            new Vector4(0f, 0f, scale, value));
    }

    private static float Read(
        IReadOnlyDictionary<string, object?> properties,
        string name,
        float fallback,
        float minimum,
        float maximum)
    {
        if (!properties.TryGetValue(
                name,
                out object? value))
        {
            return fallback;
        }

        float number = value switch
        {
            byte typed => typed,
            sbyte typed => typed,
            short typed => typed,
            ushort typed => typed,
            int typed => typed,
            uint typed => typed,
            long typed => typed,
            ulong typed => typed,
            float typed => typed,
            double typed => checked((float)typed),
            decimal typed => checked((float)typed),
            _ => throw new ArgumentException(
                $"'{name}' must be a numeric value.")
        };
        ValidateRange(
            number,
            name,
            minimum,
            maximum);
        return number;
    }

    private static void ValidateRange(
        float value,
        string name,
        float minimum,
        float maximum)
    {
        if (!float.IsFinite(value) ||
            value < minimum ||
            value > maximum)
        {
            throw new ArgumentOutOfRangeException(name);
        }
    }

    private sealed class MediaVideoColorEffect :
        IMediaVideoGraphEffect
    {
        private readonly MediaVideoColorTransform
            _transform;

        public MediaVideoColorEffect(
            string id,
            MediaVideoColorTransform transform)
        {
            Id = id;
            _transform = transform;
        }

        public string Id { get; }

        public MediaEffectKind Kind =>
            MediaEffectKind.Video;

        public MediaVideoGraphEffectState CaptureState() =>
            new(
                MediaVideoGraphEffectKind.ColorTransform,
                _transform);

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Built-in typed factory for a clamped Gaussian video blur. The effect uses
/// standard deviation in output pixels and preserves the encoded frame
/// extent. Providers execute the spatial node on the GPU and never expose a
/// managed pixel callback.
/// </summary>
public sealed class MediaVideoGaussianBlurEffectFactory :
    IMediaEffectFactory
{
    public const string StandardDeviationPropertyName =
        "StandardDeviation";

    public const float DefaultStandardDeviation = 3f;

    public const float MaximumStandardDeviation = 32f;

    public MediaVideoGaussianBlurEffectFactory(
        string activatableClassId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(
        in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException(
                "The Gaussian blur effect can be activated only as a video effect.",
                nameof(descriptor));
        }

        float standardDeviation =
            ReadStandardDeviation(
                descriptor.Properties);
        return new MediaVideoGaussianBlurEffect(
            ActivatableClassId,
            standardDeviation);
    }

    private static float ReadStandardDeviation(
        IReadOnlyDictionary<string, object?> properties)
    {
        if (!properties.TryGetValue(
                StandardDeviationPropertyName,
                out object? value))
        {
            return DefaultStandardDeviation;
        }

        float number = value switch
        {
            byte typed => typed,
            sbyte typed => typed,
            short typed => typed,
            ushort typed => typed,
            int typed => typed,
            uint typed => typed,
            long typed => typed,
            ulong typed => typed,
            float typed => typed,
            double typed => checked((float)typed),
            decimal typed => checked((float)typed),
            _ => throw new ArgumentException(
                $"'{StandardDeviationPropertyName}' must be a numeric value.")
        };
        if (!float.IsFinite(number) ||
            number < 0f ||
            number > MaximumStandardDeviation)
        {
            throw new ArgumentOutOfRangeException(
                StandardDeviationPropertyName);
        }
        return number;
    }

    private sealed class MediaVideoGaussianBlurEffect :
        IMediaVideoGraphEffect
    {
        private readonly float _standardDeviation;

        public MediaVideoGaussianBlurEffect(
            string id,
            float standardDeviation)
        {
            Id = id;
            _standardDeviation = standardDeviation;
        }

        public string Id { get; }

        public MediaEffectKind Kind =>
            MediaEffectKind.Video;

        public MediaVideoGraphEffectState CaptureState() =>
            new(
                MediaVideoGraphEffectKind.GaussianBlur,
                _standardDeviation);

        public void Dispose()
        {
        }
    }
}

/// <summary>
/// Built-in typed factory for shader-based HDR/SDR tone mapping nodes
/// (Reinhard, ExtendedReinhard, ACES Filmic, AgX, Khronos PBR Neutral, Hable Filmic, ITU-R BT.2390 EETF).
/// </summary>
public sealed class MediaVideoToneMappingEffectFactory : IMediaEffectFactory
{
    public const string DefaultActivatableClassId = "ProGPU.Media.Effects.ToneMapping";
    public const string OperatorPropertyName = "Operator";
    public const string ExposureEvPropertyName = "ExposureEv";
    public const string WhitePointPropertyName = "WhitePoint";
    public const string ContrastPropertyName = "Contrast";
    public const string SaturationPropertyName = "Saturation";
    public const string GamutMappingPropertyName = "GamutMapping";
    public const string PaperWhiteNitsPropertyName = "PaperWhiteNits";
    public const string SourcePeakLuminanceNitsPropertyName = "SourcePeakLuminanceNits";
    public const string DisplayPeakLuminanceNitsPropertyName = "DisplayPeakLuminanceNits";
    public const string EnableDitheringPropertyName = "EnableDithering";

    public MediaVideoToneMappingEffectFactory(string activatableClassId = DefaultActivatableClassId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException("The tone mapping effect can be activated only as a video effect.", nameof(descriptor));
        }

        ToneMappingOperator op = ParseEnum(descriptor.Properties, OperatorPropertyName, ToneMappingOperator.AcesFilmic);
        GamutMappingMode gamut = ParseEnum(descriptor.Properties, GamutMappingPropertyName, GamutMappingMode.SoftDesaturate);
        float exposureEv = ReadFloat(descriptor.Properties, ExposureEvPropertyName, 0f, -12f, 12f);
        float whitePoint = ReadFloat(descriptor.Properties, WhitePointPropertyName, 4f, 1.001f, 100f);
        float contrast = ReadFloat(descriptor.Properties, ContrastPropertyName, 1f, 0.25f, 4f);
        float saturation = ReadFloat(descriptor.Properties, SaturationPropertyName, 1f, 0f, 3f);
        float paperWhite = ReadFloat(descriptor.Properties, PaperWhiteNitsPropertyName, HdrDisplayMetadata.DefaultPaperWhiteNits, 10f, 1000f);
        float sourcePeak = ReadFloat(descriptor.Properties, SourcePeakLuminanceNitsPropertyName, 1000f, 10f, 10000f);
        float displayPeak = ReadFloat(descriptor.Properties, DisplayPeakLuminanceNitsPropertyName, HdrDisplayMetadata.DefaultPaperWhiteNits, 10f, 10000f);
        bool dithering = ReadBool(descriptor.Properties, EnableDitheringPropertyName, true);

        var options = new ToneMappingOptions(
            Operator: op,
            GamutMapping: gamut,
            ExposureEv: exposureEv,
            WhitePoint: whitePoint,
            SourcePeakLuminanceNits: sourcePeak,
            DisplayPeakLuminanceNits: displayPeak,
            PaperWhiteNits: paperWhite,
            Contrast: contrast,
            Saturation: saturation,
            EnableDithering: dithering).Sanitize();

        var displayMeta = new HdrDisplayMetadata(
            MaxLuminanceNits: displayPeak,
            PaperWhiteNits: paperWhite);

        return new MediaVideoToneMappingEffect(
            ActivatableClassId,
            new MediaVideoToneMappingNode(options, displayMeta));
    }

    internal static TEnum ParseEnum<TEnum>(IReadOnlyDictionary<string, object?> props, string name, TEnum fallback)
        where TEnum : struct, Enum
    {
        if (!props.TryGetValue(name, out object? value) || value is null)
        {
            return fallback;
        }
        if (value is TEnum direct)
        {
            return direct;
        }
        if (value is string s && Enum.TryParse<TEnum>(s, ignoreCase: true, out var parsed))
        {
            return parsed;
        }
        if (value is int i)
        {
            return (TEnum)Enum.ToObject(typeof(TEnum), i);
        }
        if (value is long l)
        {
            return (TEnum)Enum.ToObject(typeof(TEnum), (int)l);
        }
        throw new ArgumentException($"'{name}' is not a valid {typeof(TEnum).Name}.");
    }

    internal static float ReadFloat(IReadOnlyDictionary<string, object?> props, string name, float fallback, float min, float max)
    {
        if (!props.TryGetValue(name, out object? value) || value is null)
        {
            return fallback;
        }
        float num = value switch
        {
            float f => f,
            double d => (float)d,
            int i => i,
            long l => l,
            uint u => u,
            decimal m => (float)m,
            _ => throw new ArgumentException($"'{name}' must be a numeric value.")
        };
        if (!float.IsFinite(num) || num < min || num > max)
        {
            throw new ArgumentOutOfRangeException(name);
        }
        return num;
    }

    internal static bool ReadBool(IReadOnlyDictionary<string, object?> props, string name, bool fallback)
    {
        if (!props.TryGetValue(name, out object? value) || value is null)
        {
            return fallback;
        }
        return value switch
        {
            bool b => b,
            string s when bool.TryParse(s, out bool parsed) => parsed,
            int i => i != 0,
            _ => throw new ArgumentException($"'{name}' must be a boolean value.")
        };
    }

    private sealed class MediaVideoToneMappingEffect(string id, MediaVideoToneMappingNode node)
        : IMediaVideoGraphEffect
    {
        public string Id { get; } = id;
        public MediaEffectKind Kind => MediaEffectKind.Video;
        public MediaVideoGraphEffectState CaptureState() =>
            new(MediaVideoGraphEffectKind.ToneMapping, node);
        public void Dispose() { }
    }
}

/// <summary>
/// Built-in typed factory for wide-gamut / HDR color-space conversion nodes
/// (sRGB, Linear sRGB, Display P3, Linear Display P3, Rec.2020, Linear Rec.2020, HDR10 PQ, HLG, scRGB).
/// </summary>
public sealed class MediaVideoColorSpaceEffectFactory : IMediaEffectFactory
{
    public const string DefaultActivatableClassId = "ProGPU.Media.Effects.ColorSpaceTransform";
    public const string SourceColorSpacePropertyName = "SourceColorSpace";
    public const string TargetColorSpacePropertyName = "TargetColorSpace";
    public const string LinearLightEffectsPropertyName = "LinearLightEffects";
    public const string PaperWhiteNitsPropertyName = "PaperWhiteNits";
    public const string DisplayPeakLuminanceNitsPropertyName = "DisplayPeakLuminanceNits";

    public MediaVideoColorSpaceEffectFactory(string activatableClassId = DefaultActivatableClassId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException("The color space effect can be activated only as a video effect.", nameof(descriptor));
        }

        ProGpuColorSpace? source = ParseColorSpace(descriptor.Properties, SourceColorSpacePropertyName);
        ProGpuColorSpace? target = ParseColorSpace(descriptor.Properties, TargetColorSpacePropertyName);
        bool linearEffects = MediaVideoToneMappingEffectFactory.ReadBool(
            descriptor.Properties,
            LinearLightEffectsPropertyName,
            true);
        HdrDisplayMetadata? meta = null;
        if (descriptor.Properties.ContainsKey(PaperWhiteNitsPropertyName) ||
            descriptor.Properties.ContainsKey(DisplayPeakLuminanceNitsPropertyName))
        {
            float pw = MediaVideoToneMappingEffectFactory.ReadFloat(
                descriptor.Properties, PaperWhiteNitsPropertyName, HdrDisplayMetadata.DefaultPaperWhiteNits, 10f, 1000f);
            float peak = MediaVideoToneMappingEffectFactory.ReadFloat(
                descriptor.Properties, DisplayPeakLuminanceNitsPropertyName, 1000f, 10f, 10000f);
            meta = new HdrDisplayMetadata(MaxLuminanceNits: peak, PaperWhiteNits: pw);
        }

        return new MediaVideoColorSpaceEffect(
            ActivatableClassId,
            new MediaVideoColorManagementNode(source, target, linearEffects, meta));
    }

    public static ProGpuColorSpace? ParseColorSpaceName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }
        return name.Trim().ToLowerInvariant() switch
        {
            "srgb" => ProGpuColorSpace.Srgb,
            "linearsrgb" or "linear-srgb" or "srgb-linear" => ProGpuColorSpace.LinearSrgb,
            "scrgb" or "scrgblinear" or "scrgb-linear" => ProGpuColorSpace.ScRgbLinear,
            "displayp3" or "display-p3" or "p3" => ProGpuColorSpace.DisplayP3,
            "lineardisplayp3" or "linear-display-p3" or "display-p3-linear" => ProGpuColorSpace.LinearDisplayP3,
            "rec2020" or "bt2020" or "rec.2020" => ProGpuColorSpace.Rec2020,
            "linearrec2020" or "linear-rec2020" or "rec2020-linear" => ProGpuColorSpace.LinearRec2020,
            "hdr10" or "hdr10pq" or "hdr10pqrec2020" or "pq" or "bt2100-pq" => ProGpuColorSpace.Hdr10PqRec2020,
            "hlg" or "hlgrec2020" or "bt2100-hlg" => ProGpuColorSpace.HlgRec2020,
            "bt709" or "rec709" => ProGpuColorSpace.Bt709,
            "adobergb" or "adobe-rgb" => ProGpuColorSpace.AdobeRgb,
            "linearadobergb" or "linear-adobe-rgb" => ProGpuColorSpace.LinearAdobeRgb,
            _ => throw new ArgumentException($"Unknown color space '{name}'.")
        };
    }

    private static ProGpuColorSpace? ParseColorSpace(IReadOnlyDictionary<string, object?> props, string key)
    {
        if (!props.TryGetValue(key, out object? val) || val is null)
        {
            return null;
        }
        if (val is ProGpuColorSpace cs)
        {
            return cs;
        }
        if (val is string s)
        {
            return ParseColorSpaceName(s);
        }
        throw new ArgumentException($"'{key}' must be a color space name or ProGpuColorSpace.");
    }

    private sealed class MediaVideoColorSpaceEffect(string id, MediaVideoColorManagementNode node)
        : IMediaVideoGraphEffect
    {
        public string Id { get; } = id;
        public MediaEffectKind Kind => MediaEffectKind.Video;
        public MediaVideoGraphEffectState CaptureState() =>
            new(MediaVideoGraphEffectKind.ColorManagement, node);
        public void Dispose() { }
    }
}

/// <summary>
/// Built-in typed factory for ICC v2/v4 color profile transform nodes.
/// </summary>
public sealed class MediaVideoIccProfileEffectFactory : IMediaEffectFactory
{
    public const string DefaultActivatableClassId = "ProGPU.Media.Effects.IccProfile";
    public const string SourceIccProfileBase64PropertyName = "SourceIccProfileBase64";
    public const string TargetIccProfileBase64PropertyName = "TargetIccProfileBase64";
    public const string RenderingIntentPropertyName = "RenderingIntent";
    public const string BlackPointCompensationPropertyName = "BlackPointCompensation";

    public MediaVideoIccProfileEffectFactory(string activatableClassId = DefaultActivatableClassId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(activatableClassId);
        ActivatableClassId = activatableClassId;
    }

    public string ActivatableClassId { get; }

    public IMediaEffect Create(in MediaEffectDescriptor descriptor)
    {
        if (descriptor.Kind != MediaEffectKind.Video)
        {
            throw new ArgumentException("The ICC profile effect can be activated only as a video effect.", nameof(descriptor));
        }

        IccColorProfile? source = ReadProfile(descriptor.Properties, SourceIccProfileBase64PropertyName);
        IccColorProfile? target = ReadProfile(descriptor.Properties, TargetIccProfileBase64PropertyName);
        if (source is null && target is null)
        {
            throw new ArgumentException("At least one of SourceIccProfileBase64 or TargetIccProfileBase64 must be specified.");
        }

        IccRenderingIntent intent = MediaVideoToneMappingEffectFactory.ParseEnum(
            descriptor.Properties,
            RenderingIntentPropertyName,
            IccRenderingIntent.RelativeColorimetric);
        bool bpc = MediaVideoToneMappingEffectFactory.ReadBool(
            descriptor.Properties,
            BlackPointCompensationPropertyName,
            false);

        return new MediaVideoIccProfileEffect(
            ActivatableClassId,
            new MediaVideoIccProfileNode(source, target, intent, bpc));
    }

    private static IccColorProfile? ReadProfile(IReadOnlyDictionary<string, object?> props, string key)
    {
        if (!props.TryGetValue(key, out object? val) || val is null)
        {
            return null;
        }
        if (val is IccColorProfile profile)
        {
            return profile;
        }
        if (val is byte[] bytes)
        {
            return IccColorProfile.Parse(bytes);
        }
        if (val is string base64 && !string.IsNullOrWhiteSpace(base64))
        {
            byte[] decoded = Convert.FromBase64String(base64);
            return IccColorProfile.Parse(decoded);
        }
        throw new ArgumentException($"'{key}' must be a Base64-encoded ICC profile.");
    }

    private sealed class MediaVideoIccProfileEffect(string id, MediaVideoIccProfileNode node)
        : IMediaVideoGraphEffect
    {
        public string Id { get; } = id;
        public MediaEffectKind Kind => MediaEffectKind.Video;
        public MediaVideoGraphEffectState CaptureState() =>
            new(MediaVideoGraphEffectKind.IccProfile, node);
        public void Dispose() { }
    }
}
