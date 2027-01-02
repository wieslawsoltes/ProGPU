using System.Numerics;
using ProGPU.Backend;
using ProGPU.Media.Effects;
using ProGPU.Media.Playback;
using ProGPU.Scene;
using ProGPU.Transpiler.EffectGraph;
using Silk.NET.WebGPU;

namespace ProGPU.Media.Rendering;

public enum MediaVideoStretch
{
    None,
    Fill,
    Uniform,
    UniformToFill
}

public enum MediaVideoRotation
{
    None,
    Clockwise90Degrees,
    Clockwise180Degrees,
    Clockwise270Degrees
}

public enum MediaSphericalVideoFrameFormat
{
    None,
    Equirectangular
}

public readonly struct MediaSphericalProjectionOptions
{
    public MediaSphericalProjectionOptions(
        bool isEnabled,
        MediaSphericalVideoFrameFormat frameFormat,
        float horizontalFieldOfViewInDegrees = 120f,
        Quaternion viewOrientation = default)
    {
        if (!float.IsFinite(horizontalFieldOfViewInDegrees) ||
            horizontalFieldOfViewInDegrees <= 0f ||
            horizontalFieldOfViewInDegrees >= 180f)
        {
            throw new ArgumentOutOfRangeException(
                nameof(horizontalFieldOfViewInDegrees));
        }
        if (!Enum.IsDefined(frameFormat))
        {
            throw new ArgumentOutOfRangeException(
                nameof(frameFormat));
        }

        IsEnabled = isEnabled;
        FrameFormat = frameFormat;
        HorizontalFieldOfViewInDegrees =
            horizontalFieldOfViewInDegrees;
        Quaternion orientation = viewOrientation == default
            ? Quaternion.Identity
            : viewOrientation;
        float orientationLengthSquared =
            orientation.LengthSquared();
        if (!float.IsFinite(orientation.X) ||
            !float.IsFinite(orientation.Y) ||
            !float.IsFinite(orientation.Z) ||
            !float.IsFinite(orientation.W) ||
            !float.IsFinite(orientationLengthSquared) ||
            orientationLengthSquared <= float.Epsilon)
        {
            throw new ArgumentOutOfRangeException(
                nameof(viewOrientation));
        }

        ViewOrientation = Quaternion.Normalize(orientation);
    }

    public bool IsEnabled { get; }
    public MediaSphericalVideoFrameFormat FrameFormat { get; }
    public float HorizontalFieldOfViewInDegrees { get; }
    public Quaternion ViewOrientation { get; }
    public bool IsActive =>
        IsEnabled &&
        FrameFormat ==
            MediaSphericalVideoFrameFormat.Equirectangular;
}

/// <summary>
/// Immutable GPU post-processing parameters. Identity is a single texture
/// sample; enabled effects use ProGPU.Scene's combined image-effect shader.
/// </summary>
public readonly struct MediaVideoEffectOptions
{
    public MediaVideoEffectOptions()
        : this(
            brightness: 0f,
            contrast: 1f,
            saturation: 1f,
            grayscale: 0f,
            sepia: 0f,
            invert: 0f,
            blurSigma: 0f,
            colorMatrix: null,
            luminanceToAlpha: false,
            samplingMode: TextureSamplingMode.Linear)
    {
    }

    public MediaVideoEffectOptions(
        float brightness = 0f,
        float contrast = 1f,
        float saturation = 1f,
        float grayscale = 0f,
        float sepia = 0f,
        float invert = 0f,
        float blurSigma = 0f,
        ImageEffectColorMatrix? colorMatrix = null,
        bool luminanceToAlpha = false,
        TextureSamplingMode samplingMode = TextureSamplingMode.Linear)
    {
        Brightness = brightness;
        Contrast = contrast;
        Saturation = saturation;
        Grayscale = grayscale;
        Sepia = sepia;
        Invert = invert;
        BlurSigma = blurSigma;
        ColorMatrix = colorMatrix;
        LuminanceToAlpha = luminanceToAlpha;
        SamplingMode = samplingMode;
    }

    public static MediaVideoEffectOptions Identity => new();

    public float Brightness { get; }
    public float Contrast { get; }
    public float Saturation { get; }
    public float Grayscale { get; }
    public float Sepia { get; }
    public float Invert { get; }
    public float BlurSigma { get; }
    public ImageEffectColorMatrix? ColorMatrix { get; }
    public bool LuminanceToAlpha { get; }
    public TextureSamplingMode SamplingMode { get; }

    public bool IsIdentity =>
        Brightness == 0f &&
        Contrast == 1f &&
        Saturation == 1f &&
        Grayscale == 0f &&
        Sepia == 0f &&
        Invert == 0f &&
        BlurSigma == 0f &&
        ColorMatrix is null &&
        !LuminanceToAlpha;
}

/// <summary>
/// Framework-neutral video presentation state. The source rectangle is
/// normalized to [0,1] so it remains stable across adaptive-resolution frames.
/// </summary>
public readonly struct MediaVideoPresentationOptions
{
    public MediaVideoPresentationOptions(
        MediaVideoStretch stretch = MediaVideoStretch.Uniform,
        Vector4 normalizedSourceRect = default,
        MediaVideoRotation rotation = MediaVideoRotation.None,
        bool isMirrored = false,
        MediaVideoEffectOptions effects = default,
        MediaSphericalProjectionOptions
            sphericalProjection = default)
    {
        Stretch = stretch;
        NormalizedSourceRect = normalizedSourceRect == default
            ? new Vector4(0f, 0f, 1f, 1f)
            : normalizedSourceRect;
        Rotation = rotation;
        IsMirrored = isMirrored;
        Effects = effects.Equals(default(MediaVideoEffectOptions))
            ? MediaVideoEffectOptions.Identity
            : effects;
        SphericalProjection = sphericalProjection;
    }

    public MediaVideoStretch Stretch { get; }
    public Vector4 NormalizedSourceRect { get; }
    public MediaVideoRotation Rotation { get; }
    public bool IsMirrored { get; }
    public MediaVideoEffectOptions Effects { get; }
    public MediaSphericalProjectionOptions
        SphericalProjection { get; }
}

/// <summary>
/// Records the latest decoded frame as retained GPU work. The decoded frame is
/// leased until the drawing context releases its commands; no readback or CPU
/// pixel conversion occurs in this layer.
/// </summary>
public static class MediaGpuSurfaceDrawingExtensions
{
    public static bool DrawLatestFrame(
        this DrawingContext context,
        MediaGpuSurface surface,
        WgpuContext requiredContext,
        Rect bounds,
        in MediaVideoPresentationOptions options)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(requiredContext);

        if (bounds.Width <= 0f ||
            bounds.Height <= 0f)
        {
            return false;
        }

        MediaGpuFrameDescriptor descriptor =
            surface.CurrentDescriptor;
        GpuTexture? chromaTexture = null;
        bool isPlanar = false;
        GpuTexture texture;
        if (descriptor.PixelFormat is
                MediaVideoPixelFormat.Nv12 or
                MediaVideoPixelFormat.P010 &&
            surface.TryAcquireGpuPlaneTextureLeases(
                requiredContext,
                out IProGpuTextureLease lumaLease,
                out IProGpuTextureLease chromaLease))
        {
            try
            {
                if (!context.TryRetainTextureLease(
                        lumaLease,
                        requiredContext,
                        out texture))
                {
                    chromaLease.Dispose();
                    return false;
                }
            }
            catch
            {
                chromaLease.Dispose();
                throw;
            }
            if (!context.TryRetainTextureLease(
                    chromaLease,
                    requiredContext,
                    out chromaTexture))
            {
                return false;
            }
            isPlanar = true;
        }
        else if (!context.TryRetainTexture(
                     surface,
                     requiredContext,
                     out texture))
        {
            return false;
        }

        Vector4 normalized = ClampNormalizedRect(
            options.NormalizedSourceRect);
        Rect source = new(
            normalized.X * texture.Width,
            normalized.Y * texture.Height,
            normalized.Z * texture.Width,
            normalized.W * texture.Height);
        Vector2 naturalSize = new(source.Width, source.Height);
        if (options.Rotation is
            MediaVideoRotation.Clockwise90Degrees or
            MediaVideoRotation.Clockwise270Degrees)
        {
            naturalSize = new Vector2(
                naturalSize.Y,
                naturalSize.X);
        }

        Rect destination = CalculateDestination(
            bounds,
            naturalSize,
            options.Stretch);
        bool clip =
            options.Stretch == MediaVideoStretch.UniformToFill;
        if (clip)
        {
            context.PushClip(bounds);
        }

        Matrix4x4 transform = CreatePresentationTransform(
            destination,
            options.Rotation,
            options.IsMirrored,
            out Rect unrotatedDestination);
        MediaVideoEffectOptions effects = options.Effects;
        ImageEffectSphericalProjection? sphericalProjection =
            options.SphericalProjection.IsActive
                ? new ImageEffectSphericalProjection(
                    normalized,
                    options.SphericalProjection.ViewOrientation,
                    options.SphericalProjection
                        .HorizontalFieldOfViewInDegrees *
                        (MathF.PI / 180f),
                    MathF.Max(
                        unrotatedDestination.Width /
                        MathF.Max(
                            unrotatedDestination.Height,
                            float.Epsilon),
                        float.Epsilon))
                : null;
        if (isPlanar)
        {
            ImageEffectYuvConversion conversion =
                GetYuvConversion(descriptor);
            context.DrawPlanarImageWithEffect(
                texture,
                chromaTexture!,
                unrotatedDestination,
                in conversion,
                effects.Brightness,
                effects.Contrast,
                effects.Saturation,
                effects.Grayscale,
                effects.Sepia,
                effects.Invert,
                effects.BlurSigma,
                sourceRect: source,
                samplingMode: effects.SamplingMode,
                colorMatrix: effects.ColorMatrix,
                luminanceToAlpha:
                    effects.LuminanceToAlpha,
                transform: transform,
                sphericalProjection:
                    sphericalProjection);
        }
        else if (effects.IsIdentity &&
                 !sphericalProjection.HasValue)
        {
            context.DrawTexture(
                texture,
                unrotatedDestination,
                source,
                transform);
        }
        else
        {
            context.DrawImageWithEffect(
                texture,
                unrotatedDestination,
                effects.Brightness,
                effects.Contrast,
                effects.Saturation,
                effects.Grayscale,
                effects.Sepia,
                effects.Invert,
                effects.BlurSigma,
                sourceRect: source,
                samplingMode: effects.SamplingMode,
                colorMatrix: effects.ColorMatrix,
                luminanceToAlpha: effects.LuminanceToAlpha,
                transform: transform,
                sphericalProjection:
                    sphericalProjection);
        }

        if (clip)
        {
            context.PopClip();
        }
        return true;
    }

    public static ImageEffectYuvConversion GetYuvConversion(
        MediaGpuFrameDescriptor descriptor)
    {
        bool p010 =
            descriptor.PixelFormat ==
            MediaVideoPixelFormat.P010;
        MediaColorInfo color = descriptor.ColorInfo;
        Vector4 range;
        if (p010)
        {
            const float denominator = 65535f;
            if (color.FullRange)
            {
                range = new Vector4(
                    0f,
                    denominator / (1023f * 64f),
                    (512f * 64f) / denominator,
                    denominator / (1023f * 64f));
            }
            else
            {
                range = new Vector4(
                    (64f * 64f) / denominator,
                    denominator / (876f * 64f),
                    (512f * 64f) / denominator,
                    denominator / (896f * 64f));
            }
        }
        else if (color.FullRange)
        {
            range = new Vector4(
                0f,
                1f,
                128f / 255f,
                1f);
        }
        else
        {
            range = new Vector4(
                16f / 255f,
                255f / 219f,
                128f / 255f,
                255f / 224f);
        }

        return color.Matrix switch
        {
            MediaMatrixCoefficients.Bt601 =>
                new ImageEffectYuvConversion(
                    range,
                    new Vector4(1f, 0f, 1.402f, 0f),
                    new Vector4(
                        1f,
                        -0.344136f,
                        -0.714136f,
                        0f),
                    new Vector4(1f, 1.772f, 0f, 0f)),
            MediaMatrixCoefficients
                .Bt2020NonConstantLuminance =>
                new ImageEffectYuvConversion(
                    range,
                    new Vector4(1f, 0f, 1.4746f, 0f),
                    new Vector4(
                        1f,
                        -0.164553f,
                        -0.571353f,
                        0f),
                    new Vector4(1f, 1.8814f, 0f, 0f)),
            _ => new ImageEffectYuvConversion(
                range,
                new Vector4(1f, 0f, 1.5748f, 0f),
                new Vector4(
                    1f,
                    -0.187324f,
                    -0.468124f,
                    0f),
                new Vector4(1f, 1.8556f, 0f, 0f))
        };
    }

    public static Vector2 GetNaturalSize(
        MediaGpuFrameDescriptor descriptor,
        in MediaVideoPresentationOptions options)
    {
        Vector4 normalized = ClampNormalizedRect(
            options.NormalizedSourceRect);
        float width = descriptor.Width * normalized.Z;
        float height = descriptor.Height * normalized.W;
        return options.Rotation is
            MediaVideoRotation.Clockwise90Degrees or
            MediaVideoRotation.Clockwise270Degrees
                ? new Vector2(height, width)
                : new Vector2(width, height);
    }

    private static Vector4 ClampNormalizedRect(Vector4 value)
    {
        float x = Math.Clamp(value.X, 0f, 1f);
        float y = Math.Clamp(value.Y, 0f, 1f);
        float width = Math.Clamp(value.Z, 0f, 1f - x);
        float height = Math.Clamp(value.W, 0f, 1f - y);
        if (width <= 0f || height <= 0f)
        {
            return new Vector4(0f, 0f, 1f, 1f);
        }
        return new Vector4(x, y, width, height);
    }

    private static Rect CalculateDestination(
        Rect bounds,
        Vector2 naturalSize,
        MediaVideoStretch stretch)
    {
        if (stretch == MediaVideoStretch.Fill)
        {
            return bounds;
        }
        if (stretch == MediaVideoStretch.None)
        {
            return new Rect(
                bounds.X + (bounds.Width - naturalSize.X) * 0.5f,
                bounds.Y + (bounds.Height - naturalSize.Y) * 0.5f,
                naturalSize.X,
                naturalSize.Y);
        }

        float scaleX = bounds.Width / naturalSize.X;
        float scaleY = bounds.Height / naturalSize.Y;
        float scale = stretch == MediaVideoStretch.UniformToFill
            ? Math.Max(scaleX, scaleY)
            : Math.Min(scaleX, scaleY);
        float width = naturalSize.X * scale;
        float height = naturalSize.Y * scale;
        return new Rect(
            bounds.X + (bounds.Width - width) * 0.5f,
            bounds.Y + (bounds.Height - height) * 0.5f,
            width,
            height);
    }

    private static Matrix4x4 CreatePresentationTransform(
        Rect destination,
        MediaVideoRotation rotation,
        bool mirror,
        out Rect unrotatedDestination)
    {
        float centerX =
            destination.X + destination.Width * 0.5f;
        float centerY =
            destination.Y + destination.Height * 0.5f;
        bool quarterTurn = rotation is
            MediaVideoRotation.Clockwise90Degrees or
            MediaVideoRotation.Clockwise270Degrees;
        unrotatedDestination = quarterTurn
            ? new Rect(
                centerX - destination.Height * 0.5f,
                centerY - destination.Width * 0.5f,
                destination.Height,
                destination.Width)
            : destination;

        float radians = rotation switch
        {
            MediaVideoRotation.Clockwise90Degrees =>
                MathF.PI * 0.5f,
            MediaVideoRotation.Clockwise180Degrees =>
                MathF.PI,
            MediaVideoRotation.Clockwise270Degrees =>
                MathF.PI * 1.5f,
            _ => 0f
        };
        Matrix4x4 result = Matrix4x4.Identity;
        if (radians != 0f)
        {
            result =
                Matrix4x4.CreateTranslation(
                    -centerX,
                    -centerY,
                    0f) *
                Matrix4x4.CreateRotationZ(radians) *
                Matrix4x4.CreateTranslation(
                    centerX,
                    centerY,
                    0f);
        }
        if (mirror)
        {
            result *=
                Matrix4x4.CreateTranslation(
                    -centerX,
                    -centerY,
                    0f) *
                Matrix4x4.CreateScale(-1f, 1f, 1f) *
                Matrix4x4.CreateTranslation(
                    centerX,
                    centerY,
                    0f);
        }
        return result;
    }

    /// <summary>
    /// Records the latest decoded video frame through ProGPU's unified WGSL Effect Graph compiler,
    /// caching compiled shader graphs by their structural hash and updating per-frame dynamic
    /// uniforms without pipeline recompilation. Preserves planar NV12/P010 zero-copy leases.
    /// </summary>
    public static bool DrawLatestFrameWithEffectGraph(
        this DrawingContext context,
        MediaGpuSurface surface,
        WgpuContext requiredContext,
        Rect bounds,
        in MediaVideoPresentationOptions options,
        in MediaVideoEffectGraphOptions effectGraphOptions,
        MediaVideoEffectGraphCache? cache = null) =>
        DrawLatestFrameWithEffectGraph(
            context,
            surface,
            requiredContext,
            bounds,
            in options,
            in effectGraphOptions,
            out _,
            cache);

    public static bool DrawLatestFrameWithEffectGraph(
        this DrawingContext context,
        MediaGpuSurface surface,
        WgpuContext requiredContext,
        Rect bounds,
        in MediaVideoPresentationOptions options,
        in MediaVideoEffectGraphOptions effectGraphOptions,
        out CompiledEffectGraph? compiledGraph,
        MediaVideoEffectGraphCache? cache = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(requiredContext);

        compiledGraph = null;
        if (bounds.Width <= 0f || bounds.Height <= 0f)
        {
            return false;
        }

        if (effectGraphOptions.IsEmpty)
        {
            return DrawLatestFrame(context, surface, requiredContext, bounds, in options);
        }

        MediaGpuFrameDescriptor descriptor = surface.CurrentDescriptor;
        EffectGraphDefinition graph = MediaVideoEffectGraphBridge.BuildEffectGraph(
            descriptor,
            in effectGraphOptions);
        MediaVideoEffectGraphCache activeCache = cache ?? MediaVideoEffectGraphCache.Default;
        CompiledEffectGraph compiled = activeCache.GetOrCompile(graph, out _);
        compiledGraph = compiled;

        // Populate current node parameters and per-frame dynamic overrides without recompiling WGSL.
        float[][] uniformBuffers = compiled.CreateMutableUniformBuffers();
        EffectGraphCompiler.PopulateUniformBuffers(graph, compiled, uniformBuffers);
        if (effectGraphOptions.DynamicNodeUniforms is not null)
        {
            foreach (var entry in effectGraphOptions.DynamicNodeUniforms)
            {
                if (entry.Value is { Length: > 0 })
                {
                    compiled.TryUpdateNodeUniforms(uniformBuffers, entry.Key, entry.Value);
                }
            }
        }

        // Fast-path bridge when the graph represents affine color/blur over planar or RGB video
        // without custom WGSL passes or dynamic node uniform overrides.
        if (MediaVideoEffectGraphBridge.TryExtractImageEffectFallback(
                in effectGraphOptions,
                out MediaVideoEffectOptions mappedEffects))
        {
            var mergedOptions = new MediaVideoPresentationOptions(
                options.Stretch,
                options.NormalizedSourceRect,
                options.Rotation,
                options.IsMirrored,
                mappedEffects,
                options.SphericalProjection);
            return DrawLatestFrame(context, surface, requiredContext, bounds, in mergedOptions);
        }

        // Unified WGSL effect graph execution path (single-pass or multi-pass, planar NV12/P010 or RGB).
        bool usesPlanar = GraphUsesPlanarInputs(compiled);
        if (!TryAcquireEffectGraphLeases(
                surface,
                requiredContext,
                descriptor,
                usesPlanar,
                out IProGpuTextureLease? primaryLease,
                out IProGpuTextureLease? chromaLease))
        {
            return false;
        }

        try
        {
            GpuTexture primaryTexture = primaryLease!.Texture;
            Vector4 normalized = ClampNormalizedRect(options.NormalizedSourceRect);
            Rect source = new(
                normalized.X * primaryTexture.Width,
                normalized.Y * primaryTexture.Height,
                normalized.Z * primaryTexture.Width,
                normalized.W * primaryTexture.Height);
            Vector2 naturalSize = new(source.Width, source.Height);
            if (options.Rotation is MediaVideoRotation.Clockwise90Degrees or MediaVideoRotation.Clockwise270Degrees)
            {
                naturalSize = new Vector2(naturalSize.Y, naturalSize.X);
            }

            Rect destination = CalculateDestination(bounds, naturalSize, options.Stretch);
            Matrix4x4 transform = CreatePresentationTransform(
                destination,
                options.Rotation,
                options.IsMirrored,
                out Rect unrotatedDestination);

            if (unrotatedDestination.Width <= 0f || unrotatedDestination.Height <= 0f)
            {
                return false;
            }

            Vector4 uvBounds = new(
                normalized.X,
                normalized.Y,
                normalized.X + normalized.Z,
                normalized.Y + normalized.W);

            if (compiled.Passes.Count == 1)
            {
                if (!context.TryRetainTextureLease(primaryLease, requiredContext, out GpuTexture retainedPrimary))
                {
                    return false;
                }

                primaryLease = null;

                GpuTexture? retainedChroma = null;
                if (chromaLease is not null)
                {
                    if (!context.TryRetainTextureLease(chromaLease, requiredContext, out retainedChroma))
                    {
                        return false;
                    }

                    chromaLease = null;
                }

                WpfShaderEffectParams effectParams = CreatePassWpfShaderEffectParams(
                    compiled,
                    compiled.Passes[0],
                    uniformBuffers[0],
                    retainedPrimary,
                    retainedChroma,
                    slotTextures: null,
                    unrotatedDestination,
                    uvBounds,
                    effectGraphOptions.SamplingMode);

                bool clip = options.Stretch == MediaVideoStretch.UniformToFill;
                if (clip)
                {
                    context.PushClip(bounds);
                }

                context.DrawExtension(
                    CompositorBuiltInExtensions.WpfShaderEffect,
                    dataParam: effectParams,
                    transform: transform);

                if (clip)
                {
                    context.PopClip();
                }

                return true;
            }

            uint baseWidth = Math.Max(1u, (uint)MathF.Round(source.Width));
            uint baseHeight = Math.Max(1u, (uint)MathF.Round(source.Height));
            var preparation = new MediaEffectGraphPreparation(
                compiled,
                uniformBuffers,
                primaryLease,
                chromaLease,
                uvBounds,
                effectGraphOptions.SamplingMode,
                baseWidth,
                baseHeight);
            // Ownership of primaryLease and chromaLease is now held by preparation.
            primaryLease = null;
            chromaLease = null;

            var capture = new ShaderEffectSourceCapture(
                unrotatedDestination.X,
                unrotatedDestination.Y,
                unrotatedDestination.Width,
                unrotatedDestination.Height,
                0,
                0,
                0,
                0);
            OwnedShaderEffectSource? ownedSource = null;
            GpuPicture? emptyPicture = null;
            try
            {
                ownedSource = new OwnedShaderEffectSource(capture, Vector2.Zero, preparation);
                preparation = null!;
                var recorder = new GpuPictureRecorder();
                recorder.BeginRecording(unrotatedDestination);
                emptyPicture = recorder.EndRecording();

                bool clip = options.Stretch == MediaVideoStretch.UniformToFill;
                if (clip)
                {
                    context.PushClip(bounds);
                }

                context.DrawOwnedShaderEffect(emptyPicture, ownedSource, transform);

                if (clip)
                {
                    context.PopClip();
                }

                return true;
            }
            finally
            {
                emptyPicture?.Dispose();
                ownedSource?.Dispose();
                preparation?.Dispose();
            }
        }
        finally
        {
            chromaLease?.Dispose();
            primaryLease?.Dispose();
        }
    }

    private static bool GraphUsesPlanarInputs(CompiledEffectGraph compiled)
    {
        for (int p = 0; p < compiled.Passes.Count; p++)
        {
            var inputs = compiled.Passes[p].Inputs;
            for (int i = 0; i < inputs.Count; i++)
            {
                if (inputs[i].SourceKind is CompiledInputSourceKind.PlanarLuma or CompiledInputSourceKind.PlanarChroma)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryAcquireEffectGraphLeases(
        MediaGpuSurface surface,
        WgpuContext requiredContext,
        MediaGpuFrameDescriptor descriptor,
        bool preferPlanar,
        out IProGpuTextureLease? primaryLease,
        out IProGpuTextureLease? chromaLease)
    {
        primaryLease = null;
        chromaLease = null;
        bool isPlanarFormat = descriptor.PixelFormat is MediaVideoPixelFormat.Nv12 or MediaVideoPixelFormat.P010;

        if (isPlanarFormat && preferPlanar &&
            surface.TryAcquireGpuPlaneTextureLeases(requiredContext, out IProGpuTextureLease luma, out IProGpuTextureLease chroma))
        {
            primaryLease = luma;
            chromaLease = chroma;
            return true;
        }

        if (surface.TryAcquireGpuTextureLease(requiredContext, out IProGpuTextureLease rgb))
        {
            primaryLease = rgb;
            return true;
        }

        if (isPlanarFormat && !preferPlanar &&
            surface.TryAcquireGpuPlaneTextureLeases(requiredContext, out IProGpuTextureLease fallbackLuma, out IProGpuTextureLease fallbackChroma))
        {
            primaryLease = fallbackLuma;
            chromaLease = fallbackChroma;
            return true;
        }

        return false;
    }

    private static WpfShaderEffectParams CreatePassWpfShaderEffectParams(
        CompiledEffectGraph compiled,
        CompiledEffectPass pass,
        float[] passUniforms,
        GpuTexture primaryTexture,
        GpuTexture? chromaTexture,
        GpuTexture?[]? slotTextures,
        Rect outputRect,
        Vector4 uvBounds,
        TextureSamplingMode defaultSamplingMode)
    {
        int constCount = Math.Min(Math.Max(passUniforms.Length, 4), WpfShaderEffectParams.ConstantFloatCount);
        var constants = new float[constCount];
        Array.Copy(passUniforms, constants, Math.Min(passUniforms.Length, constCount));

        float viewportW = MathF.Max(1f, outputRect.Width);
        float viewportH = MathF.Max(1f, outputRect.Height);
        constants[0] = viewportW;
        constants[1] = viewportH;
        constants[2] = 1f / viewportW;
        constants[3] = 1f / viewportH;

        TextureSamplingMode samplingMode = MapPassSamplingMode(pass.SamplerMode, defaultSamplingMode);
        WpfShaderEffectSampler[] samplers;
        if (pass.Inputs.Count > 0)
        {
            samplers = new WpfShaderEffectSampler[pass.Inputs.Count];
            for (int i = 0; i < pass.Inputs.Count; i++)
            {
                CompiledPassInput input = pass.Inputs[i];
                GpuTexture inputTexture = input.SourceKind switch
                {
                    CompiledInputSourceKind.PlanarLuma => primaryTexture,
                    CompiledInputSourceKind.PlanarChroma => chromaTexture ?? primaryTexture,
                    CompiledInputSourceKind.IntermediateSlot when slotTextures is not null &&
                        input.SlotIndex >= 0 &&
                        input.SlotIndex < slotTextures.Length &&
                        slotTextures[input.SlotIndex] is { } slotTex => slotTex,
                    _ => primaryTexture
                };
                samplers[i] = new WpfShaderEffectSampler(i, inputTexture, samplingMode);
            }
        }
        else
        {
            samplers = new[] { new WpfShaderEffectSampler(0, primaryTexture, samplingMode) };
        }

        return new WpfShaderEffectParams
        {
            Texture = samplers[0].Texture,
            Rect = outputRect,
            TextureUvBounds = uvBounds,
            ShaderSource = EffectGraphCompiler.BuildWpfShaderEffectSource(pass),
            ShaderKey = $"eg_video_{compiled.PipelineCacheKey[..16]}_p{pass.PassIndex}",
            Constants = constants,
            Samplers = samplers,
            SamplingMode = samplingMode
        };
    }

    private static TextureSamplingMode MapPassSamplingMode(
        EffectSamplerMode passSamplerMode,
        TextureSamplingMode defaultSamplingMode) =>
        passSamplerMode is EffectSamplerMode.NearestClamp or EffectSamplerMode.NearestRepeat
            ? TextureSamplingMode.Nearest
            : defaultSamplingMode;

    private sealed class MediaEffectGraphPreparation : IShaderEffectPreparation
    {
        private readonly CompiledEffectGraph _compiled;
        private readonly float[][] _uniformBuffers;
        private readonly Vector4 _sourceUvBounds;
        private readonly TextureSamplingMode _samplingMode;
        private readonly uint _baseWidth;
        private readonly uint _baseHeight;
        private IProGpuTextureLease? _primaryLease;
        private IProGpuTextureLease? _chromaLease;
        private int _disposed;

        public MediaEffectGraphPreparation(
            CompiledEffectGraph compiled,
            float[][] uniformBuffers,
            IProGpuTextureLease primaryLease,
            IProGpuTextureLease? chromaLease,
            Vector4 sourceUvBounds,
            TextureSamplingMode samplingMode,
            uint baseWidth,
            uint baseHeight)
        {
            _compiled = compiled;
            _uniformBuffers = CloneUniformBuffers(uniformBuffers);
            _primaryLease = primaryLease;
            _chromaLease = chromaLease;
            _sourceUvBounds = sourceUvBounds;
            _samplingMode = samplingMode;
            _baseWidth = baseWidth;
            _baseHeight = baseHeight;
        }

        public OwnedShaderEffectParameters Prepare(ShaderEffectPreparationContext context)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            IProGpuTextureLease primaryLease = _primaryLease ?? throw new ObjectDisposedException(nameof(MediaEffectGraphPreparation));
            GpuTexture primaryTexture = primaryLease.Texture;
            GpuTexture? chromaTexture = _chromaLease?.Texture;

            Compositor compositor = context.Compositor;
            WgpuContext gpuContext = compositor.Context;
            if (!primaryTexture.Context.SharesDeviceWith(gpuContext) ||
                (chromaTexture is not null && !chromaTexture.Context.SharesDeviceWith(gpuContext)))
            {
                throw new InvalidOperationException("Video effect graph input textures do not belong to the active compositor device.");
            }

            int slotCount = _compiled.IntermediateSlotCount;
            var slotShifts = new int[slotCount];
            for (int p = 0; p < _compiled.Passes.Count - 1; p++)
            {
                CompiledEffectPass pass = _compiled.Passes[p];
                if (pass.OutputSlot >= 0 && pass.OutputSlot < slotCount)
                {
                    slotShifts[pass.OutputSlot] = pass.DownsampleShift;
                }
            }

            var slotTextures = new GpuTexture?[slotCount];
            GpuTexture? finalTexture = null;
            bool finalOwned = false;
            try
            {
                for (int s = 0; s < slotCount; s++)
                {
                    int shift = Math.Clamp(slotShifts[s], 0, 12);
                    uint slotW = Math.Max(1u, _baseWidth >> shift);
                    uint slotH = Math.Max(1u, _baseHeight >> shift);
                    slotTextures[s] = new GpuTexture(
                        gpuContext,
                        slotW,
                        slotH,
                        compositor.RenderFormat,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                        $"EffectGraphVideoSlot{s}",
                        alphaMode: GpuTextureAlphaMode.Premultiplied);
                }

                finalTexture = new GpuTexture(
                    gpuContext,
                    _baseWidth,
                    _baseHeight,
                    compositor.RenderFormat,
                    TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
                    "EffectGraphVideoFinal",
                    alphaMode: GpuTextureAlphaMode.Premultiplied);

                for (int p = 0; p < _compiled.Passes.Count; p++)
                {
                    CompiledEffectPass pass = _compiled.Passes[p];
                    bool isFinal = p == _compiled.Passes.Count - 1;
                    GpuTexture targetTexture = isFinal
                        ? finalTexture
                        : slotTextures[pass.OutputSlot]!;
                    uint passW = targetTexture.Width;
                    uint passH = targetTexture.Height;

                    bool readsIntermediate = false;
                    for (int i = 0; i < pass.Inputs.Count; i++)
                    {
                        if (pass.Inputs[i].SourceKind == CompiledInputSourceKind.IntermediateSlot)
                        {
                            readsIntermediate = true;
                            break;
                        }
                    }

                    Vector4 passUvBounds = readsIntermediate ? new Vector4(0f, 0f, 1f, 1f) : _sourceUvBounds;
                    WpfShaderEffectParams passParams = CreatePassWpfShaderEffectParams(
                        _compiled,
                        pass,
                        _uniformBuffers[p],
                        primaryTexture,
                        chromaTexture,
                        slotTextures,
                        new Rect(0f, 0f, passW, passH),
                        passUvBounds,
                        _samplingMode);

                    var passVisual = new DrawingVisual { Size = new Vector2(passW, passH) };
                    try
                    {
                        passVisual.Context.DrawExtension(
                            CompositorBuiltInExtensions.WpfShaderEffect,
                            dataParam: passParams);
                        compositor.RenderOffscreen(
                            passVisual,
                            passW,
                            passH,
                            targetTexture,
                            padding: 0f,
                            dpiScale: 1f,
                            clearColor: Vector4.Zero,
                            includeRootTransform: false,
                            includeRootVisualState: false);
                    }
                    finally
                    {
                        passVisual.Context.Clear();
                    }
                }

                using var ownedFinal = new OwnedShaderEffectTexture(finalTexture);
                finalOwned = true;
                using var presentSampler = WpfShaderEffectSampler.FromOwnedTexture(1, ownedFinal, _samplingMode);
                return new OwnedShaderEffectParameters(new WpfShaderEffectParams
                {
                    ShaderSource = EffectGraphCompiler.BuildWpfRegisterSampleSource(1),
                    ShaderKey = "eg_video_present_reg1",
                    Samplers = new[] { presentSampler },
                    SamplingMode = _samplingMode
                });
            }
            catch
            {
                if (!finalOwned)
                {
                    finalTexture?.Dispose();
                }

                throw;
            }
            finally
            {
                for (int s = 0; s < slotTextures.Length; s++)
                {
                    slotTextures[s]?.Dispose();
                }
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            Interlocked.Exchange(ref _chromaLease, null)?.Dispose();
            Interlocked.Exchange(ref _primaryLease, null)?.Dispose();
        }

        private static float[][] CloneUniformBuffers(float[][] buffers)
        {
            var copy = new float[buffers.Length][];
            for (int i = 0; i < buffers.Length; i++)
            {
                copy[i] = (float[])buffers[i].Clone();
            }

            return copy;
        }
    }
}

/// <summary>
/// Options for executing a unified WGSL Effect Graph over decoded video frames
/// (accepting a direct <see cref="EffectGraphDefinition"/>, a <see cref="MediaVideoEffectGraphDescriptor"/>,
/// or an existing <see cref="IMediaVideoGraphEffect"/> list, plus dynamic per-frame uniform overrides).
/// </summary>
public readonly struct MediaVideoEffectGraphOptions
{
    public MediaVideoEffectGraphOptions(
        EffectGraphDefinition? customGraph = null,
        MediaVideoEffectGraphDescriptor? descriptor = null,
        IReadOnlyList<IMediaEffect>? videoEffects = null,
        IReadOnlyDictionary<int, float[]>? dynamicNodeUniforms = null,
        TextureSamplingMode samplingMode = TextureSamplingMode.Linear,
        float paperWhiteNits = 200f,
        float hdrMaxNits = 1000f,
        bool applyPqTonemap = false,
        bool outputScRgb = false,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm)
    {
        CustomGraph = customGraph;
        Descriptor = descriptor;
        VideoEffects = videoEffects;
        DynamicNodeUniforms = dynamicNodeUniforms;
        SamplingMode = samplingMode;
        PaperWhiteNits = paperWhiteNits;
        HdrMaxNits = hdrMaxNits;
        ApplyPqTonemap = applyPqTonemap;
        OutputScRgb = outputScRgb;
        OutputFormat = outputFormat;
    }

    public EffectGraphDefinition? CustomGraph { get; }
    public MediaVideoEffectGraphDescriptor? Descriptor { get; }
    public IReadOnlyList<IMediaEffect>? VideoEffects { get; }
    public IReadOnlyDictionary<int, float[]>? DynamicNodeUniforms { get; }
    public TextureSamplingMode SamplingMode { get; }
    public float PaperWhiteNits { get; }
    public float HdrMaxNits { get; }
    public bool ApplyPqTonemap { get; }
    public bool OutputScRgb { get; }
    public EffectPixelFormat OutputFormat { get; }

    public bool IsEmpty =>
        CustomGraph is null &&
        (Descriptor is null || Descriptor.IsIdentity) &&
        (VideoEffects is null || VideoEffects.Count == 0) &&
        !ApplyPqTonemap;
}

/// <summary>
/// Bounded, thread-safe structural cache for compiled video <see cref="CompiledEffectGraph"/> instances.
/// Graphs with identical topology and shader code reuse the compiled entry without invoking
/// <see cref="EffectGraphCompiler.Compile"/> even when dynamic uniforms change every frame.
/// </summary>
public sealed class MediaVideoEffectGraphCache
{
    private readonly object _gate = new();
    private readonly Dictionary<string, CompiledEffectGraph> _entries = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();
    private readonly int _maxEntries;
    private long _hits;
    private long _misses;
    private long _compilations;

    public static MediaVideoEffectGraphCache Default { get; } = new(64);

    public MediaVideoEffectGraphCache(int maxEntries = 64)
    {
        if (maxEntries <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxEntries));
        }

        _maxEntries = maxEntries;
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public long HitCount => Volatile.Read(ref _hits);
    public long MissCount => Volatile.Read(ref _misses);
    public long CompilationCount => Volatile.Read(ref _compilations);

    public CompiledEffectGraph GetOrCompile(EffectGraphDefinition graph, out bool cacheHit)
    {
        ArgumentNullException.ThrowIfNull(graph);
        string cacheKey = EffectGraphCompiler.ComputeStructuralCacheKey(graph);

        lock (_gate)
        {
            if (_entries.TryGetValue(cacheKey, out CompiledEffectGraph? cached))
            {
                Interlocked.Increment(ref _hits);
                cacheHit = true;
                return cached;
            }
        }

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(graph);
        Interlocked.Increment(ref _compilations);

        lock (_gate)
        {
            if (_entries.TryGetValue(cacheKey, out CompiledEffectGraph? existing))
            {
                Interlocked.Increment(ref _hits);
                cacheHit = true;
                return existing;
            }

            if (_entries.Count >= _maxEntries && _order.Count > 0)
            {
                string oldest = _order.Dequeue();
                _entries.Remove(oldest);
            }

            _entries[cacheKey] = compiled;
            _order.Enqueue(cacheKey);
            Interlocked.Increment(ref _misses);
            cacheHit = false;
            return compiled;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            _order.Clear();
        }
    }
}

/// <summary>
/// Bridges <see cref="MediaVideoEffectGraphDescriptor"/> and <see cref="IMediaVideoGraphEffect"/>
/// collections into unified <see cref="EffectGraphDefinition"/> graphs.
/// </summary>
public static class MediaVideoEffectGraphBridge
{
    public static EffectGraphDefinition ToEffectGraphDefinition(
        MediaVideoEffectGraphDescriptor descriptor,
        MediaGpuFrameDescriptor frameDescriptor,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var stages = new List<Func<int, int, EffectNode>>(descriptor.Nodes.Count);
        for (int i = 0; i < descriptor.Nodes.Count; i++)
        {
            MediaVideoEffectNode node = descriptor.Nodes[i];
            stages.Add((id, inputId) => ConvertNode(id, inputId, node));
        }

        bool isPlanar = frameDescriptor.PixelFormat is MediaVideoPixelFormat.Nv12 or MediaVideoPixelFormat.P010;
        return MaterialEffectGraphs.CreateVideoFilterGraph(new VideoFilterGraphOptions
        {
            IsPlanarYuv = isPlanar,
            IsP010 = frameDescriptor.PixelFormat == MediaVideoPixelFormat.P010,
            YuvColorSpace = MapColorSpace(frameDescriptor.ColorInfo.Matrix),
            TransferFunction = MapTransfer(frameDescriptor.ColorInfo.TransferFunction),
            FullRange = frameDescriptor.ColorInfo.FullRange,
            PaperWhiteNits = descriptor.PaperWhiteNits,
            HdrMaxNits = descriptor.HdrMaxNits,
            ApplyPqTonemap = descriptor.ApplyPqTonemap,
            OutputScRgb = descriptor.OutputScRgb,
            SamplerMode = MapSampler(descriptor.SamplingMode),
            OutputFormat = outputFormat,
            FilterStages = stages
        });
    }

    public static EffectGraphDefinition ToEffectGraphDefinition(
        IEnumerable<IMediaEffect> effects,
        MediaGpuFrameDescriptor frameDescriptor,
        TextureSamplingMode samplingMode = TextureSamplingMode.Linear,
        EffectPixelFormat outputFormat = EffectPixelFormat.Rgba8Unorm)
    {
        MediaVideoEffectGraphDescriptor descriptor = MediaVideoEffectGraphDescriptor.FromVideoEffects(
            effects,
            ToMediaSampling(samplingMode));
        return ToEffectGraphDefinition(descriptor, frameDescriptor, outputFormat);
    }

    public static EffectGraphDefinition BuildEffectGraph(
        MediaGpuFrameDescriptor frameDescriptor,
        in MediaVideoEffectGraphOptions options)
    {
        if (options.CustomGraph is not null)
        {
            return options.CustomGraph;
        }

        MediaVideoEffectGraphDescriptor descriptor;
        if (options.Descriptor is not null)
        {
            descriptor = options.Descriptor;
        }
        else if (options.VideoEffects is { Count: > 0 })
        {
            descriptor = MediaVideoEffectGraphDescriptor.FromVideoEffects(
                options.VideoEffects,
                ToMediaSampling(options.SamplingMode),
                options.PaperWhiteNits,
                options.HdrMaxNits,
                options.ApplyPqTonemap,
                options.OutputScRgb);
        }
        else
        {
            descriptor = new MediaVideoEffectGraphDescriptor(
                Array.Empty<MediaVideoEffectNode>(),
                ToMediaSampling(options.SamplingMode),
                options.PaperWhiteNits,
                options.HdrMaxNits,
                options.ApplyPqTonemap,
                options.OutputScRgb);
        }

        return ToEffectGraphDefinition(descriptor, frameDescriptor, options.OutputFormat);
    }

    internal static bool TryExtractImageEffectFallback(
        in MediaVideoEffectGraphOptions options,
        out MediaVideoEffectOptions mapped)
    {
        mapped = MediaVideoEffectOptions.Identity;
        if (options.CustomGraph is not null ||
            options.ApplyPqTonemap ||
            options.DynamicNodeUniforms is { Count: > 0 })
        {
            return false;
        }

        MediaVideoEffectGraphDescriptor? descriptor = options.Descriptor;
        if (descriptor is null && options.VideoEffects is { Count: > 0 })
        {
            descriptor = MediaVideoEffectGraphDescriptor.FromVideoEffects(
                options.VideoEffects,
                ToMediaSampling(options.SamplingMode));
        }

        if (descriptor is null)
        {
            return true;
        }

        MediaVideoColorTransform composed = MediaVideoColorTransform.Identity;
        float blurVariance = 0f;
        bool luminanceToAlpha = false;

        for (int i = 0; i < descriptor.Nodes.Count; i++)
        {
            var n = descriptor.Nodes[i];
            switch (n.Kind)
            {
                case MediaVideoEffectNodeKind.ColorTransform:
                    composed = composed.Then(n.ColorTransform);
                    break;
                case MediaVideoEffectNodeKind.GaussianBlur:
                    blurVariance += n.BlurStandardDeviation * n.BlurStandardDeviation;
                    break;
                case MediaVideoEffectNodeKind.LuminanceToAlpha:
                    luminanceToAlpha = true;
                    break;
                default:
                    return false;
            }
        }

        ImageEffectColorMatrix? colorMatrix = composed.IsIdentity
            ? null
            : new ImageEffectColorMatrix(
                new Vector4(composed.Red.X, composed.Red.Y, composed.Red.Z, 0f),
                new Vector4(composed.Green.X, composed.Green.Y, composed.Green.Z, 0f),
                new Vector4(composed.Blue.X, composed.Blue.Y, composed.Blue.Z, 0f),
                new Vector4(0f, 0f, 0f, 1f),
                new Vector4(composed.Red.W, composed.Green.W, composed.Blue.W, 0f));

        mapped = new MediaVideoEffectOptions(
            blurSigma: MathF.Sqrt(blurVariance),
            colorMatrix: colorMatrix,
            luminanceToAlpha: luminanceToAlpha,
            samplingMode: options.SamplingMode);
        return true;
    }

    private static EffectNode ConvertNode(int id, int inputId, MediaVideoEffectNode node)
    {
        switch (node.Kind)
        {
            case MediaVideoEffectNodeKind.ColorTransform:
            {
                var ct = node.ColorTransform;
                float[] m =
                {
                    ct.Red.X, ct.Green.X, ct.Blue.X, 0f,
                    ct.Red.Y, ct.Green.Y, ct.Blue.Y, 0f,
                    ct.Red.Z, ct.Green.Z, ct.Blue.Z, 0f,
                    0f, 0f, 0f, 1f,
                    ct.Red.W, ct.Green.W, ct.Blue.W, 0f
                };
                return EffectNode.ColorMatrix(id, inputId, m, premultipliedInput: false, name: node.Name);
            }

            case MediaVideoEffectNodeKind.Tint:
                return EffectNode.Tint(id, inputId, node.Color, node.Parameters.Count > 0 ? node.Parameters[0] : 1f, node.Name);

            case MediaVideoEffectNodeKind.Saturation:
                return EffectNode.Saturation(id, inputId, node.Parameters.Count > 0 ? node.Parameters[0] : 1f, node.Name);

            case MediaVideoEffectNodeKind.Sepia:
                return EffectNode.Sepia(id, inputId, node.Parameters.Count > 0 ? node.Parameters[0] : 1f, node.Name);

            case MediaVideoEffectNodeKind.BrightnessContrast:
                return EffectNode.BrightnessContrast(
                    id,
                    inputId,
                    node.Parameters.Count > 0 ? node.Parameters[0] : 0f,
                    node.Parameters.Count > 1 ? node.Parameters[1] : 1f,
                    node.Name);

            case MediaVideoEffectNodeKind.Invert:
                return EffectNode.Invert(id, inputId, node.Parameters.Count > 0 ? node.Parameters[0] : 1f, node.Name);

            case MediaVideoEffectNodeKind.LuminanceToAlpha:
                return EffectNode.LuminanceToAlpha(id, inputId, node.Name);

            case MediaVideoEffectNodeKind.Opacity:
                return EffectNode.Opacity(id, inputId, node.Parameters.Count > 0 ? node.Parameters[0] : 1f, node.Name);

            case MediaVideoEffectNodeKind.GaussianBlur:
                return EffectNode.GaussianBlur(id, inputId, node.BlurStandardDeviation, MapSampler(node.SamplingMode), node.Name);

            case MediaVideoEffectNodeKind.DualKawaseBlur:
                return EffectNode.DualKawaseBlur(id, inputId, node.BlurStandardDeviation, node.BlurIterations, MapSampler(node.SamplingMode), node.Name);

            case MediaVideoEffectNodeKind.BoxBlur:
                return EffectNode.BoxBlur(id, inputId, node.BlurStandardDeviation, MapSampler(node.SamplingMode), node.Name);

            case MediaVideoEffectNodeKind.CustomWgslExpr:
                return EffectNode.CustomWgslExpr(id, inputId, node.CustomWgsl!, node.Color, node.SecondaryColor, node.Name);

            case MediaVideoEffectNodeKind.CustomWgslPass:
                return EffectNode.CustomWgslPass(
                    id,
                    inputId,
                    node.CustomWgsl!,
                    extraInputs: null,
                    uniformFloats: node.CopyParameters(),
                    sampler: MapSampler(node.SamplingMode),
                    isCompleteModule: node.IsCompleteWgslModule,
                    name: node.Name);

            default:
                throw new NotSupportedException($"Unsupported MediaVideoEffectNodeKind '{node.Kind}'.");
        }
    }

    private static EffectYuvColorSpace MapColorSpace(MediaMatrixCoefficients matrix) =>
        matrix switch
        {
            MediaMatrixCoefficients.Bt601 => EffectYuvColorSpace.Bt601,
            MediaMatrixCoefficients.Bt2020NonConstantLuminance => EffectYuvColorSpace.Bt2020,
            _ => EffectYuvColorSpace.Bt709
        };

    private static EffectTransferFunction MapTransfer(MediaTransferFunction transfer) =>
        transfer switch
        {
            MediaTransferFunction.Pq => EffectTransferFunction.Pq,
            MediaTransferFunction.Hlg => EffectTransferFunction.Hlg,
            MediaTransferFunction.Linear => EffectTransferFunction.Linear,
            MediaTransferFunction.Bt709 => EffectTransferFunction.Bt709,
            _ => EffectTransferFunction.Srgb
        };

    private static MediaVideoSamplingMode ToMediaSampling(TextureSamplingMode mode) =>
        mode == TextureSamplingMode.Nearest
            ? MediaVideoSamplingMode.Nearest
            : MediaVideoSamplingMode.Linear;

    private static EffectSamplerMode MapSampler(MediaVideoSamplingMode mode) =>
        mode == MediaVideoSamplingMode.Nearest
            ? EffectSamplerMode.NearestClamp
            : EffectSamplerMode.LinearClamp;
}
