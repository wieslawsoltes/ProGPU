using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using GdiBitmap = System.Drawing.Bitmap;
using GdiGraphics = System.Drawing.Graphics;
using GdiInterpolationMode = System.Drawing.Drawing2D.InterpolationMode;
using GdiRectangle = System.Drawing.Rectangle;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Compute;
using ProGPU.Fonts.Inter;
using ProGPU.Media.Effects;
using ProGPU.Scene;
using ProGPU.Scene.Extensions;
using ProGPU.Tests.Headless;
using ProGPU.Text;
using ProGPU.Transpiler;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using SkiaSharp;
using WpfDrawingContext = System.Windows.Media.DrawingContext;
using WpfPixelFormats = System.Windows.Media.Imaging.PixelFormats;
using WpfRect = System.Windows.Rect;
using WpfWriteableBitmap = System.Windows.Media.Imaging.WriteableBitmap;
using Xunit;

namespace ProGPU.Tests;

public sealed class CompositorReviewRegressionTests
{
    private const string SolidShaderToySource = """
fn mainImage(fragCoord: vec2<f32>) -> vec4<f32> {
    return vec4<f32>(1.0, 0.0, 0.0, 1.0);
}
""";

    [Fact]
    public void OptionalVisualStatePreservesDefaultsAndInvalidation()
    {
        var visual = new ContainerVisual();
        long defaultVersion = visual.ChangeVersion;

        visual.Effect = null;
        visual.EffectContentBounds = null;
        visual.EffectRasterPadding = null;
        visual.CacheAsLayer = false;
        visual.LayerCacheRenderScale = 1f;
        visual.LayerCacheSnapsToDevicePixels = false;
        visual.OuterClipBounds = null;
        visual.SetOuterCompositeClips(Array.Empty<VisualCompositeClip>());
        visual.GeometryClip = null;
        visual.OpacityMask = null;
        visual.OpacityMaskPicture = null;
        visual.OpacityMaskBounds = null;

        Assert.Equal(defaultVersion, visual.ChangeVersion);
        Assert.False(visual.CacheAsLayer);
        Assert.Equal(1f, visual.LayerCacheRenderScale);
        Assert.False(visual.LayerCacheSnapsToDevicePixels);
        Assert.Equal(0, visual.OuterCompositeClips.Length);

        var effect = new BlurEffect(3f);
        var geometry =
            PrimitivePathGeometry.CreateRectangle(1f, 2f, 3f, 4f);
        var mask = new SolidColorBrush(Vector4.One);
        var outerClip = new Rect(2f, 3f, 4f, 5f);
        var opacityBounds = new Rect(6f, 7f, 8f, 9f);
        var clips = new[]
        {
            new VisualCompositeClip(
                new Rect(0f, 0f, 10f, 12f),
                Matrix4x4.Identity)
        };

        visual.Effect = effect;
        visual.EffectContentBounds = new Rect(1f, 1f, 20f, 20f);
        visual.EffectRasterPadding = 4f;
        visual.CacheAsLayer = true;
        visual.LayerCacheRenderScale = 2f;
        visual.LayerCacheSnapsToDevicePixels = true;
        visual.OuterClipBounds = outerClip;
        visual.SetOuterCompositeClips(clips);
        visual.GeometryClip = geometry;
        visual.OpacityMask = mask;
        visual.OpacityMaskBounds = opacityBounds;

        Assert.Same(effect, visual.Effect);
        Assert.Equal(4f, visual.EffectRasterPadding);
        Assert.True(visual.CacheAsLayer);
        Assert.Equal(2f, visual.LayerCacheRenderScale);
        Assert.True(visual.LayerCacheSnapsToDevicePixels);
        Assert.Equal(outerClip, visual.OuterClipBounds);
        Assert.Equal(clips, visual.OuterCompositeClips.ToArray());
        Assert.Same(geometry, visual.GeometryClip);
        Assert.Same(mask, visual.OpacityMask);
        Assert.Equal(opacityBounds, visual.OpacityMaskBounds);

        long populatedVersion = visual.ChangeVersion;
        visual.Effect = null;
        visual.EffectContentBounds = null;
        visual.EffectRasterPadding = null;
        visual.CacheAsLayer = false;
        visual.LayerCacheRenderScale = 1f;
        visual.LayerCacheSnapsToDevicePixels = false;
        visual.OuterClipBounds = null;
        visual.SetOuterCompositeClips(Array.Empty<VisualCompositeClip>());
        visual.GeometryClip = null;
        visual.OpacityMask = null;
        visual.OpacityMaskBounds = null;

        Assert.True(visual.ChangeVersion > populatedVersion);
        Assert.Null(visual.Effect);
        Assert.Null(visual.EffectContentBounds);
        Assert.Null(visual.EffectRasterPadding);
        Assert.False(visual.CacheAsLayer);
        Assert.Equal(1f, visual.LayerCacheRenderScale);
        Assert.False(visual.LayerCacheSnapsToDevicePixels);
        Assert.Null(visual.OuterClipBounds);
        Assert.Equal(0, visual.OuterCompositeClips.Length);
        Assert.Null(visual.GeometryClip);
        Assert.Null(visual.OpacityMask);
        Assert.Null(visual.OpacityMaskBounds);

        long detachedVersion = visual.ChangeVersion;
        effect.BlurRadius = 5f;
        Assert.Equal(detachedVersion, visual.ChangeVersion);
    }

    [Fact]
    public void RetainedCommandCapacityCompactsOnceAndReusesExactCount()
    {
        var context = new DrawingContext();
        context.EnsureCommandCapacity(64);
        context.Commands.Add(default);
        context.Commands.Add(default);
        context.Commands.Add(default);

        context.TrimRetainedCommandCapacity();

        Assert.Equal(3, context.Commands.Count);
        Assert.Equal(3, context.Commands.Capacity);

        context.Clear();
        context.Commands.Add(default);
        context.Commands.Add(default);
        context.Commands.Add(default);
        context.TrimRetainedCommandCapacity();

        Assert.Equal(3, context.Commands.Capacity);
    }

    [Fact]
    public void AppendReservesTheCommandsOnceAndAnEmptyTargetOwnsAnExactArray()
    {
        var source = new DrawingContext();
        for (int index = 0; index < 300; index++)
        {
            source.Commands.Add(new RenderCommand
            {
                Type = RenderCommandType.DrawRect,
                Rect = new Rect(index, 0, 1, 1)
            });
        }

        var target = new DrawingContext();
        target.Append(source, new Vector2(10, 0));

        Assert.Equal(300, target.Commands.Count);
        Assert.Equal(300, target.Commands.Capacity);
        Assert.Equal(10f, target.Commands[0].Rect.X);
        Assert.Equal(309f, target.Commands[^1].Rect.X);

        // Owned, not pooled: clearing keeps it, where a large pooled array is returned.
        target.Clear();
        Assert.Equal(300, target.Commands.Capacity);

        var partial = new DrawingContext();
        partial.Commands.Add(default);
        partial.Append(source);
        Assert.Equal(301, partial.Commands.Count);
        Assert.True(partial.Commands.Capacity >= 301);
        Assert.Equal(299f, partial.Commands[^1].Rect.X);
    }

    [Fact]
    public void LargeTransientCommandCapacityReturnsToPoolOnClear()
    {
        var context = new DrawingContext();
        context.Commands.EnsureCapacity(257);
        for (int index = 0; index < 257; index++)
        {
            context.Commands.Add(new RenderCommand
            {
                Type = RenderCommandType.DrawRect,
                Rect = new Rect(index, 0, 1, 1)
            });
        }

        Assert.True(context.Commands.Capacity >= 257);
        Assert.Equal(256f, context.Commands[^1].Rect.X);

        context.Clear();

        Assert.Empty(context.Commands);
        Assert.Equal(0, context.Commands.Capacity);
    }

    [Fact]
    public void ExplicitLargeRetainedCommandCapacitySurvivesClear()
    {
        var context = new DrawingContext();
        context.EnsureCommandCapacity(257);
        context.Commands.Add(default);

        int retainedCapacity = context.Commands.Capacity;
        context.Clear();

        Assert.True(retainedCapacity >= 257);
        Assert.Equal(retainedCapacity, context.Commands.Capacity);
    }

    [Fact]
    public void CommandRangeOperationsPreserveOrderAndClearRemovedSlots()
    {
        var source = new RenderCommandList();
        source.Add(new RenderCommand { Rect = new Rect(2, 0, 1, 1) });
        source.Add(new RenderCommand { Rect = new Rect(3, 0, 1, 1) });

        var commands = new RenderCommandList();
        commands.Add(new RenderCommand { Rect = new Rect(1, 0, 1, 1) });
        commands.AddRange(source);
        commands.InsertRange(0, source);
        commands.RemoveRange(1, 2);
        commands.Insert(1, new RenderCommand { Rect = new Rect(4, 0, 1, 1) });
        commands.RemoveAt(2);

        Assert.Equal(3, commands.Count);
        Assert.Equal([2f, 4f, 3f], commands.Select(command => command.Rect.X));
        Assert.Equal(1, commands.FindIndex(command => command.Rect.X == 4f));
        Assert.True(commands.Exists(command => command.Rect.X == 3f));
    }

    [Fact]
    public void RetainedPictureCommandSpecializationsRoundTripWithoutFullArray()
    {
        var brush = new SolidColorBrush(new Vector4(0.2f, 0.4f, 0.6f, 1f));
        var path = RenderCommandGeometryCache.CreateLinePath(
            new Vector2(1f, 2f),
            new Vector2(3f, 4f));
        ushort[] glyphIndices = [4, 9];
        Vector2[] glyphPositions = [new(5f, 6f), new(11f, 6f)];
        var marker = new object();
        var inlineEffect = new ImageEffectCommandData(
            0.1f,
            0.2f,
            0.3f,
            0.4f,
            0.5f,
            0.6f,
            0.7f,
            null,
            null,
            luminanceToAlpha: true);
        RenderCommand[] source =
        [
            new()
            {
                Type = RenderCommandType.DrawPath,
                HitTestId = 17,
                Brush = brush,
                Path = path,
                Transform = Matrix4x4.CreateTranslation(2f, 3f, 0f),
                IsPenThicknessLocal = true,
                PathSampleGrid = 8,
                PathCoverageGamma = 1.25f
            },
            new()
            {
                Type = RenderCommandType.DrawGlyphRun,
                Brush = brush,
                FontSize = 14f,
                Position = new Vector2(4f, 8f),
                FontTransform = new Vector2(1.2f, 0.1f),
                HasFontTransform = true,
                TextRenderingMode = TextRenderingMode.ClearType,
                TextHintingMode = TextHintingMode.Fixed,
                PreferGlyphAtlas = true,
                GlyphIndices = glyphIndices,
                GlyphPositions = glyphPositions,
                GlyphRangeStart = 1,
                GlyphRangeCount = 1
            },
            new()
            {
                Type = RenderCommandType.DrawTexture,
                Rect = new Rect(1f, 2f, 30f, 40f),
                SrcRect = new Rect(3f, 4f, 10f, 12f),
                TextureSamplingMode = TextureSamplingMode.Cubic,
                TextureMaxAnisotropy = 4,
                TextureCubicCoefficients = new Vector2(1f / 3f, 1f / 3f),
                HasTextureCubicCoefficients = true,
                SnapTextureToPixels = true,
                HasImageEffect = true,
                ImageEffect = inlineEffect
            },
            new()
            {
                Type = RenderCommandType.DrawExtension,
                Position2 = new Vector2(7f, 8f),
                CameraView = Matrix4x4.CreateRotationX(0.25f),
                ExtensionId = 41,
                IntParam = 42,
                FloatParam = 43f,
                DataParam = marker
            }
        ];

        using var picture = new GpuPicture(source, [], [], [], []);

        RenderCommand core = picture.RetainedCommands[0];
        Assert.Equal(17, core.HitTestId);
        Assert.Same(brush, core.Brush);
        Assert.Same(path, core.Path);
        Assert.True(core.IsPenThicknessLocal);
        Assert.Equal(8u, core.PathSampleGrid);
        Assert.Equal(1.25f, core.PathCoverageGamma);
        Assert.Equal(source[0].Transform, core.Transform);

        RenderCommand text = picture.RetainedCommands[1];
        Assert.Same(glyphIndices, text.GlyphIndices);
        Assert.Same(glyphPositions, text.GlyphPositions);
        Assert.Equal(14f, text.FontSize);
        Assert.Equal(TextRenderingMode.ClearType, text.TextRenderingMode);
        Assert.True(text.PreferGlyphAtlas);
        Assert.Equal(1, text.GlyphRangeStart);
        Assert.Equal(1, text.GlyphRangeCount);

        RenderCommand texture = picture.RetainedCommands[2];
        Assert.Equal(TextureSamplingMode.Cubic, texture.TextureSamplingMode);
        Assert.Equal((byte)4, texture.TextureMaxAnisotropy);
        Assert.True(texture.HasTextureCubicCoefficients);
        Assert.True(texture.SnapTextureToPixels);
        Assert.True(texture.HasImageEffect);
        Assert.Equal(0.6f, texture.ImageEffect.Invert);
        Assert.True(texture.ImageEffect.LuminanceToAlpha);

        RenderCommand auxiliary = picture.RetainedCommands[3];
        Assert.Equal(new Vector2(7f, 8f), auxiliary.Position2);
        Assert.Equal(41, auxiliary.ExtensionId);
        Assert.Equal(42, auxiliary.IntParam);
        Assert.Equal(43f, auxiliary.FloatParam);
        Assert.Same(marker, auxiliary.DataParam);
        Assert.Equal(source[3].CameraView, auxiliary.CameraView);

        Assert.True(
            picture.CommandStorageBytes <
            source.Length * Unsafe.SizeOf<RenderCommand>());
        Assert.Equal(source, picture.RetainedCommands.Clone());
    }

    [Fact]
    public void RetainedPictureAvaloniaCommandStreamUsesTypedPackedRecords()
    {
        var brush = new SolidColorBrush(new Vector4(0.1f, 0.3f, 0.7f, 1f));
        var path = RenderCommandGeometryCache.CreateLinePath(
            new Vector2(2f, 3f),
            new Vector2(9f, 11f));
        var transform = Matrix4x4.CreateTranslation(4f, 5f, 0f);
        var visual = new ContainerVisual();
        ushort[] glyphIndices = [7, 9];
        Vector2[] glyphPositions = [new(0f, 0f), new(8f, 0f)];
        RenderCommand[] source =
        [
            new()
            {
                Type = RenderCommandType.DrawTexture,
                Rect = new Rect(1f, 2f, 30f, 40f),
                SrcRect = new Rect(3f, 4f, 10f, 12f),
                Transform = transform,
                TextureSamplingMode = TextureSamplingMode.Nearest,
                TextureMaxAnisotropy = 4,
                SnapTextureToPixels = true,
                IsEdgeAliased = true
            },
            new()
            {
                Type = RenderCommandType.DrawRect,
                HitTestId = 7,
                Rect = new Rect(6f, 8f, 12f, 16f),
                Brush = brush,
                Transform = transform,
                IsPenThicknessLocal = true
            },
            new()
            {
                Type = RenderCommandType.DrawPath,
                HitTestId = 8,
                Brush = brush,
                Path = path,
                Transform = transform,
                IsEdgeAliased = true,
                PathSampleGrid = 8,
                PathCoverageGamma = 1.25f
            },
            new()
            {
                Type = RenderCommandType.DrawRoundedRect,
                HitTestId = 10,
                Rect = new Rect(5f, 7f, 20f, 22f),
                RadiusX = 4f,
                RadiusY = 6f,
                Brush = brush,
                Transform = transform,
                IsEdgeAliased = true,
                IsPenThicknessLocal = true
            },
            new()
            {
                Type = RenderCommandType.DrawVisual,
                Visual = visual,
                Transform = transform
            },
            new()
            {
                Type = RenderCommandType.PushClip,
                Rect = new Rect(0f, 0f, 64f, 64f),
                Transform = transform
            },
            new()
            {
                Type = RenderCommandType.PushGeometryClip,
                Path = path,
                Transform = transform
            },
            new()
            {
                Type = RenderCommandType.DrawGlyphRun,
                HitTestId = 9,
                Brush = brush,
                FontSize = 14f,
                Position = new Vector2(3f, 5f),
                FontTransform = new Vector2(1.25f, 0.125f),
                HasFontTransform = true,
                Transform = transform,
                PresentationDependencies =
                    RenderCommandPresentationDependencies.TextRendering |
                    RenderCommandPresentationDependencies.TextHinting,
                IsBold = true,
                TextRenderingMode = TextRenderingMode.ClearType,
                TextHintingMode = TextHintingMode.Fixed,
                UseVectorGlyphRendering = true,
                PreferGlyphAtlas = true,
                IsEdgeAliased = true,
                GlyphIndices = glyphIndices,
                GlyphPositions = glyphPositions,
                GlyphRangeStart = 1,
                GlyphRangeCount = 1
            },
            new()
            {
                Type = RenderCommandType.PushOpacity,
                FontSize = 0.625f
            },
            new()
            {
                Type = RenderCommandType.PushBlendMode,
                IntParam = (int)GpuBlendMode.Multiply
            },
            new() { Type = RenderCommandType.PopGeometryClip },
            new() { Type = RenderCommandType.PopClip },
            new() { Type = RenderCommandType.PopOpacity },
            new() { Type = RenderCommandType.PopOpacityMask },
            new() { Type = RenderCommandType.PopBlendMode }
        ];

        using var picture = new GpuPicture(source, [], [], [], []);

        Assert.Equal(source, picture.RetainedCommands.Clone());
        Assert.True(Unsafe.SizeOf<RetainedSimpleGlyphRunCommand>() <= 96);
        // The source opacity policy is retained independently of its float value.
        Assert.Equal(12, Unsafe.SizeOf<RetainedScalarStateCommand>());
        Assert.True(Unsafe.SizeOf<RetainedSimpleRoundedRectangleCommand>() <= 80);
        Assert.Equal(16, Unsafe.SizeOf<RetainedSimpleVisualCommand>());
        Assert.True(
            picture.CommandStorageBytes < source.Length * 96L,
            $"Expected packed Avalonia command storage, actual={picture.CommandStorageBytes} bytes.");
    }

    [Fact]
    public void RetainedPictureSimpleTextureStorageStaysBelowSixtyFourBytesPerDraw()
    {
        const int commandCount = 1_024;
        var commands = new RenderCommand[commandCount];
        var transform = Matrix4x4.CreateScale(1.25f);
        for (var index = 0; index < commands.Length; index++)
        {
            commands[index] = new RenderCommand
            {
                Type = RenderCommandType.DrawTexture,
                Rect = new Rect(index & 7, index & 3, 16f, 16f),
                SrcRect = new Rect(0f, 0f, 16f, 16f),
                Transform = transform,
                TextureSamplingMode =
                    TextureSamplingMode.MagNearestMinLinearMipLinear,
                TextureMaxAnisotropy = byte.MaxValue,
                TextureAddressModeU = TextureAddressMode.Repeat,
                TextureAddressModeV = TextureAddressMode.MirrorRepeat,
                TextureOpacity = 0.375f,
                HasTextureOpacity = true,
                AllowExtendedTextureSourceRect = true,
                SnapTextureToPixels = true,
                IsEdgeAliased = true,
                PresentationDependencies =
                    RenderCommandPresentationDependencies.TextureSampling |
                    RenderCommandPresentationDependencies.TextHinting
            };
        }

        using var picture = new GpuPicture(commands, [], [], [], []);

        Assert.True(
            picture.CommandStorageBytes <= commandCount * 64L +
                Unsafe.SizeOf<Matrix4x4>(),
            $"Expected at most 64 retained bytes per simple texture draw, actual={picture.CommandStorageBytes} bytes.");
        Assert.Equal(commands, picture.RetainedCommands.Clone());
    }

    [Fact]
    public void SkRectUnionIncludesEmptyOriginInCoordinateEnvelope()
    {
        var bounds = SKRect.Empty;

        bounds.Union(new SKRect(50f, 60f, 70f, 90f));

        Assert.Equal(0f, bounds.Left);
        Assert.Equal(0f, bounds.Top);
        Assert.Equal(70f, bounds.Right);
        Assert.Equal(90f, bounds.Bottom);

        bounds.Union(SKRect.Empty);

        Assert.Equal(0f, bounds.Left);
        Assert.Equal(0f, bounds.Top);
        Assert.Equal(70f, bounds.Right);
        Assert.Equal(90f, bounds.Bottom);
    }

    [Fact]
    public void CombinedPathAtlasBoundsUseGeometryCoordinatesBeforePadding()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 256);
        var combined = new PathGeometry
        {
            IsCombined = true,
            Op = 2,
            PathA = PrimitivePathGeometry.CreateRectangle(10f, 15f, 20f, 10f),
            PathB = PrimitivePathGeometry.CreateRectangle(40f, 35f, 20f, 5f)
        };

        var info = atlas.GetOrCreatePath(combined, scale: 2f);

        Assert.Equal(10f, info.UnscaledMinX, precision: 3);
        Assert.Equal(15f, info.UnscaledMinY, precision: 3);
        Assert.Equal(60f, info.UnscaledMaxX, precision: 3);
        Assert.Equal(40f, info.UnscaledMaxY, precision: 3);
        Assert.Equal(16f, info.MinX);
        Assert.Equal(26f, info.MinY);
        Assert.Equal(108u, info.Width);
        Assert.Equal(58u, info.Height);
    }

    [Fact]
    public void PathAtlasRejectsSingleRasterLargerThanMaximumBeforeUpload()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 64);
        var path = PrimitivePathGeometry.CreateRectangle(0f, 0f, 61f, 8f);

        PathAtlas.PathInfo info = atlas.GetOrCreatePath(path, scale: 1f);

        Assert.True(atlas.CapacityExceeded);
        Assert.Equal(0u, info.Width);
        Assert.Equal(0u, info.Height);
        Assert.Equal(Vector2.Zero, info.TexCoordMin);
        Assert.Equal(Vector2.Zero, info.TexCoordMax);

        atlas.RasterizePendingPaths();
    }

    [Fact]
    public unsafe void CoverageUploadRejectsOutOfRangeCopiesBeforeEncoding()
    {
        WgpuContext context = HeadlessWindow.Shared.Context;
        using var source = new GpuBuffer(
            context,
            256,
            BufferUsage.CopySrc,
            "Coverage Upload Range Test");
        using var destination = new GpuTexture(
            context,
            8,
            8,
            TextureFormat.R8Unorm,
            TextureUsage.CopyDst,
            "Coverage Upload Range Test");
        var descriptor = new CommandEncoderDescriptor();
        CommandEncoder* encoder = context.Api.DeviceCreateCommandEncoder(context.Device, &descriptor);
        Assert.NotEqual(IntPtr.Zero, (IntPtr)encoder);

        try
        {
            ArgumentOutOfRangeException? destinationException = null;
            try
            {
                GpuCoverageUpload.RecordCopy(
                    context,
                    encoder,
                    source,
                    sourceOffset: 0,
                    bytesPerRow: 256,
                    destination,
                    destinationX: 2,
                    destinationY: 0,
                    width: 7,
                    height: 1);
            }
            catch (ArgumentOutOfRangeException exception)
            {
                destinationException = exception;
            }

            Assert.NotNull(destinationException);
            Assert.Equal("width", destinationException.ParamName);

            ArgumentOutOfRangeException? sourceException = null;
            try
            {
                GpuCoverageUpload.RecordCopy(
                    context,
                    encoder,
                    source,
                    sourceOffset: 0,
                    bytesPerRow: 256,
                    destination,
                    destinationX: 0,
                    destinationY: 0,
                    width: 8,
                    height: 2);
            }
            catch (ArgumentOutOfRangeException exception)
            {
                sourceException = exception;
            }

            Assert.NotNull(sourceException);
            Assert.Equal("sourceOffset", sourceException.ParamName);
        }
        finally
        {
            context.Api.CommandEncoderRelease(encoder);
        }
    }

    [Fact]
    public void PathAtlasCachesAndSamplesSubpixelTranslationPhase()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 256);
        var path = PrimitivePathGeometry.CreateRectangle(0f, 0f, 8f, 8f);

        var first = atlas.GetOrCreatePath(path, scale: 1f, subpixelX: 0.2f, subpixelY: -0.6f);
        var samePhase = atlas.GetOrCreatePath(path, scale: 1f, subpixelX: 0.202f, subpixelY: 0.402f);
        var differentPhase = atlas.GetOrCreatePath(path, scale: 1f, subpixelX: 0.22f, subpixelY: 0.4f);

        Assert.Equal(13f / 64f, first.Key.SubpixelX);
        Assert.Equal(26f / 64f, first.Key.SubpixelY);
        Assert.Equal(first.X, samePhase.X);
        Assert.Equal(first.Y, samePhase.Y);
        Assert.NotEqual(first.X, differentPhase.X);
        Assert.Equal(2, atlas.CachedPathCount);
        Assert.Equal(first.Key.SubpixelX, first.TexCoordMin.X * 256f - first.X, precision: 5);
        Assert.Equal(first.Key.SubpixelY, first.TexCoordMin.Y * 256f - first.Y, precision: 5);
        Assert.Equal(first.Key.SubpixelX, first.TexCoordMax.X * 256f - first.X - first.Width, precision: 5);
        Assert.Equal(first.Key.SubpixelY, first.TexCoordMax.Y * 256f - first.Y - first.Height, precision: 5);
    }

    [Fact]
    public void PathAtlasCachesRequestedCoveragePrecision()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 256);
        var path = PrimitivePathGeometry.CreateRectangle(0f, 0f, 10.33f, 16f);

        var standard = atlas.GetOrCreatePath(
            path,
            scale: 1f,
            sampleGrid: PathAtlas.StandardCoverageSampleGrid);
        var precise = atlas.GetOrCreatePath(
            path,
            scale: 1f,
            sampleGrid: PathAtlas.HighPrecisionCoverageSampleGrid);
        atlas.RasterizePendingPaths();

        Assert.Equal(PathAtlas.StandardCoverageSampleGrid, standard.Key.SampleGrid);
        Assert.Equal(PathAtlas.HighPrecisionCoverageSampleGrid, precise.Key.SampleGrid);
        Assert.NotEqual(standard.X, precise.X);
        Assert.Equal(2, atlas.CachedPathCount);

        var pixels = atlas.AtlasTexture.ReadPixels();
        var standardOffset = GetPathAtlasPixelOffset(standard, 10, 8, 256);
        var preciseOffset = GetPathAtlasPixelOffset(precise, 10, 8, 256);
        Assert.InRange(pixels[standardOffset], (byte)60, (byte)68);
        Assert.InRange(pixels[preciseOffset], (byte)90, (byte)102);
    }

    [Fact]
    public void PathAtlasBatchesDistinctGeometryRecords()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 256);
        var narrow = atlas.GetOrCreatePath(
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 3f, 3f),
            scale: 1f);
        var wide = atlas.GetOrCreatePath(
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 9f, 3f),
            scale: 1f);

        atlas.RasterizePendingPaths();

        var pixels = atlas.AtlasTexture.ReadPixels();
        Assert.Equal((byte)255, pixels[GetPathAtlasPixelOffset(narrow, 1, 1, 256)]);
        Assert.Equal((byte)0, pixels[GetPathAtlasPixelOffset(narrow, 5, 1, 256)]);
        Assert.Equal((byte)255, pixels[GetPathAtlasPixelOffset(wide, 8, 1, 256)]);
    }

    [Fact]
    public void PathAtlasRasterizesAndRetainsPositiveWeightRationalQuadratic()
    {
        using var atlas = new PathAtlas(
            HeadlessWindow.Shared.Context,
            atlasSize: 256);
        var path = new PathGeometry();
        var figure = new PathFigure(Vector2.Zero, isClosed: true);
        figure.Segments.Add(new RationalQuadraticBezierSegment(
            new Vector2(5f, 10f),
            new Vector2(10f, 0f),
            0.5f));
        path.Figures.Add(figure);
        PathAtlas.PathInfo first = atlas.GetOrCreatePath(
            path,
            scale: 1f,
            sampleGrid: PathAtlas.HighPrecisionCoverageSampleGrid);

        atlas.RasterizePendingPaths();

        byte[] pixels = atlas.AtlasTexture.ReadPixels();
        Assert.InRange(
            pixels[GetPathAtlasPixelOffset(first, 5, 2, 256)],
            (byte)252,
            byte.MaxValue);
        Assert.InRange(
            pixels[GetPathAtlasPixelOffset(first, 5, 5, 256)],
            byte.MinValue,
            (byte)3);
        ulong generation = atlas.Generation;

        atlas.CleanupFrame(anticipatedWidth: 1920, anticipatedHeight: 1080);
        PathAtlas.PathInfo replayed = atlas.GetOrCreatePath(
            path,
            scale: 1f,
            sampleGrid: PathAtlas.HighPrecisionCoverageSampleGrid);

        Assert.Equal(generation, atlas.Generation);
        Assert.Equal(first.X, replayed.X);
        Assert.Equal(first.Y, replayed.Y);
        Assert.Equal(1, atlas.CachedPathCount);
    }

    [Fact]
    public void PathAtlasRasterizesAndRetainsPositiveWeightRationalCubic()
    {
        using var atlas = new PathAtlas(
            HeadlessWindow.Shared.Context,
            atlasSize: 256);
        var path = new PathGeometry();
        var figure = new PathFigure(Vector2.Zero, isClosed: true);
        figure.Segments.Add(new RationalCubicBezierSegment(
            new Vector2(0f, 10f),
            new Vector2(10f, 10f),
            new Vector2(10f, 0f),
            0.5f,
            1.5f));
        path.Figures.Add(figure);
        PathAtlas.PathInfo first = atlas.GetOrCreatePath(
            path,
            scale: 1f,
            sampleGrid: PathAtlas.HighPrecisionCoverageSampleGrid);

        atlas.RasterizePendingPaths();

        byte[] pixels = atlas.AtlasTexture.ReadPixels();
        Assert.InRange(
            pixels[GetPathAtlasPixelOffset(first, 6, 3, 256)],
            (byte)252,
            byte.MaxValue);
        Assert.InRange(
            pixels[GetPathAtlasPixelOffset(first, 6, 9, 256)],
            byte.MinValue,
            (byte)3);
        ulong generation = atlas.Generation;

        atlas.CleanupFrame(anticipatedWidth: 1920, anticipatedHeight: 1080);
        PathAtlas.PathInfo replayed = atlas.GetOrCreatePath(
            path,
            scale: 1f,
            sampleGrid: PathAtlas.HighPrecisionCoverageSampleGrid);

        Assert.Equal(generation, atlas.Generation);
        Assert.Equal(first.X, replayed.X);
        Assert.Equal(first.Y, replayed.Y);
        Assert.Equal(1, atlas.CachedPathCount);
    }

    [Theory]
    [InlineData(0, true, false, false)]
    [InlineData(1, false, true, false)]
    [InlineData(2, true, true, true)]
    [InlineData(3, true, false, true)]
    [InlineData(4, false, false, true)]
    public void PathAtlasCombinesBinaryPathMembershipDirectlyOnGpu(
        int pathOp,
        bool expectedAOnly,
        bool expectedOverlap,
        bool expectedBOnly)
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 256);
        var combined = new PathGeometry
        {
            IsCombined = true,
            Op = pathOp,
            PathA = PrimitivePathGeometry.CreateRectangle(4f, 4f, 16f, 16f),
            PathB = PrimitivePathGeometry.CreateRectangle(12f, 8f, 16f, 16f)
        };
        PathAtlas.PathInfo info = atlas.GetOrCreatePath(
            combined,
            scale: 1f,
            sampleGrid: PathAtlas.HighPrecisionCoverageSampleGrid);

        atlas.RasterizePendingPaths();

        byte[] pixels = atlas.AtlasTexture.ReadPixels();
        Assert.Equal(1, atlas.LastDirectBooleanRasterizationCount);
        AssertAtlasMembership(pixels, info, worldX: 8, worldY: 12, expectedAOnly);
        AssertAtlasMembership(pixels, info, worldX: 16, worldY: 12, expectedOverlap);
        AssertAtlasMembership(pixels, info, worldX: 24, worldY: 12, expectedBOnly);
    }

    [Fact]
    public void RepeatedVectorGlyphsReuseSinglePathAtlasEntry()
    {
        const int glyphCount = 96;
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(1024, 64);
        window.Content = new RepeatedVectorGlyphVisual(font, glyphCount);

        window.Render();

        var cachedPathCount = window.Compositor.PathAtlas.CachedPathCount;
        Assert.True(
            cachedPathCount <= 1,
            $"Expected one reusable vector-glyph path, found {cachedPathCount}.");
        Assert.Single(
            GetDrawCalls(window.Compositor),
            drawCall => drawCall.Type == Compositor.DrawCallType.Vector && drawCall.IndexCount > 0);

        var pixels = window.ReadPixels();
        for (var glyphIndex = 0; glyphIndex < glyphCount; glyphIndex += 16)
        {
            var redOffset = (33 * 1024 + glyphIndex * 10 + 6) * 4;
            Assert.True(pixels[redOffset] > 200, $"Glyph {glyphIndex} was not rendered at its expected position.");
        }
    }

    [Fact]
    public void RepeatedColorEmojiLayersReusePositionIndependentPathAtlasEntries()
    {
        const int glyphCount = 48;
        var font = new TtfFont(BuildColorLayerFont());
        using var window = new HeadlessWindow(1024, 64);
        window.Content = new RepeatedColorGlyphVisual(font, glyphCount);

        window.Render();

        Assert.InRange(window.Compositor.PathAtlas.CachedPathCount, 1, 2);
        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);

        byte[] pixels = window.ReadPixels();
        for (var glyphIndex = 0; glyphIndex < glyphCount; glyphIndex += 8)
        {
            var alphaOffset = (38 * 1024 + glyphIndex * 20 + 8) * 4 + 3;
            Assert.True(
                pixels[alphaOffset] > 0,
                $"Color glyph {glyphIndex} was not rendered at its translated position.");
        }
    }

    [Fact]
    public void RepeatedComplexColorEmojiReusesAtlasEntries()
    {
        const int glyphCount = 256;
        const int segmentCount = 128;
        var font = new TtfFont(BuildComplexColorLayerFont(segmentCount));
        using var window = new HeadlessWindow(
            1024,
            1024,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false,
                PathAtlasSize = 2048
            });
        window.Content = new RepeatedComplexColorGlyphVisual(font, glyphCount);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        long retainedBytesBefore = GC.GetTotalMemory(forceFullCollection: true);
        var stopwatch = Stopwatch.StartNew();

        window.Render();

        stopwatch.Stop();
        long retainedBytes = GC.GetTotalMemory(forceFullCollection: true) - retainedBytesBefore;
        int cachedPathCount = window.Compositor.PathAtlas.CachedPathCount;
        string metrics =
            $"cachedPaths={cachedPathCount}, retainedBytes={retainedBytes}, " +
            $"renderMilliseconds={stopwatch.Elapsed.TotalMilliseconds:F3}";
        Console.WriteLine($"[PathAtlasComparison] {metrics}");

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.True(cachedPathCount <= 2, metrics);
    }

    [Fact]
    public void CompiledPathCachesStayWithinSharedByteBudget()
    {
        const long cacheBudgetBytes = 1024;
        using var atlas = new PathAtlas(
            HeadlessWindow.Shared.Context,
            atlasSize: 256,
            compiledPathCacheBudgetBytes: cacheBudgetBytes);

        for (var index = 0; index < 24; index++)
        {
            PathGeometry path = PrimitivePathGeometry.CreateRectangle(
                index,
                index % 3,
                6f + index,
                7f + index);
            _ = atlas.GetOrCreatePath(path, scale: 1f);
            _ = atlas.TryGetCompiledHitTestPath(
                path,
                out _,
                out _,
                out _,
                out _,
                out _,
                out _);

            Assert.InRange(atlas.CompiledPathCacheBytes, 0, cacheBudgetBytes);
        }

        Assert.Equal(cacheBudgetBytes, atlas.CompiledPathCacheBudgetBytes);
        Assert.InRange(atlas.CachedFillPathCount + atlas.CachedHitTestPathCount, 1, 2);
    }

    [Fact]
    public void OffscreenVectorGlyphsAreCulledBeforePathAtlasCompilation()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(64, 48);
        window.Content = new ClippedGlyphRunVisual(font, useVectorGlyphRendering: true);

        window.Render();

        var compiledGlyphCount = GetDrawCalls(window.Compositor)
            .Where(static drawCall => drawCall.Type == Compositor.DrawCallType.Vector)
            .Sum(static drawCall => (long)drawCall.IndexCount) / 6;
        Assert.Equal(1, compiledGlyphCount);
        Assert.Equal(1, window.Compositor.PathAtlas.CachedPathCount);
        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
    }

    [Fact]
    public void TextLayoutCacheMemoryStaysBoundedAcrossDistinctVirtualizedRows()
    {
        const int visibleRows = 128;
        const int compilationCount = 20;
        using var window = new HeadlessWindow(640, 64);
        var rows = new DistinctTextRowsVisual(InterFontFamily.Regular, visibleRows);
        window.Content = rows;

        for (var compilation = 0; compilation < compilationCount; compilation++)
        {
            rows.FirstRow = compilation * visibleRows;
            window.Render();
        }

        Assert.Equal(visibleRows * 2, window.Compositor.CachedTextLayoutCount);
        Assert.InRange(window.Compositor.CachedTextLayoutGlyphCount, visibleRows * 2, 32_768);
    }

    [Theory]
    [InlineData(1f, 12f)]
    [InlineData(0.5f, 6f)]
    [InlineData(0.25f, 3f)]
    public void VisualTransformScalesStrokeThicknessWithItsGeometry(float scale, float expectedDeviceThickness)
    {
        // A visual-tree transform is composed into the compositor's active transform rather than
        // into the command's own transform, so the pen thickness that reaches CompileLineCommand is
        // still in local units. Leaving it there kept strokes at their unscaled width while the
        // geometry shrank, which made adjacent edges of a lopsided Border overlap into a solid block.
        using var window = new HeadlessWindow(64, 64);
        window.Content = new ScaledStrokeVisual(scale);

        window.Render();

        byte[] pixels = window.ReadPixels();
        int paintedRows = 0;
        for (var y = 0; y < 64; y++)
        {
            // The line is drawn across the middle of the window; sample a column inside its span.
            if (pixels[(y * 64 + 32) * 4 + 2] > 128)
            {
                paintedRows++;
            }
        }

        Assert.InRange(paintedRows, expectedDeviceThickness - 1.5f, expectedDeviceThickness + 1.5f);
    }

    [Fact]
    public void SolidRectangleFillAndStrokeUseSpecializedBatchAndComposeOpacity()
    {
        using var window = new HeadlessWindow(48, 32);
        window.Content = new SolidRectangleFastPathVisual();

        window.Render();

        var drawCall = Assert.Single(
            GetDrawCalls(window.Compositor),
            static candidate => candidate.Type == Compositor.DrawCallType.Vector);
        Assert.True(drawCall.IsSolidRect);
        Assert.Equal(12u, drawCall.IndexCount);

        byte[] pixels = window.ReadPixels();
        int center = (16 * 48 + 20) * 4;
        Assert.InRange(pixels[center], (byte)50, (byte)80);
        Assert.InRange(pixels[center + 1], (byte)0, (byte)25);
        int topStroke = (8 * 48 + 20) * 4;
        Assert.True(pixels[topStroke + 1] >= 40, "Expected the opacity-composed green rectangle stroke.");
    }

    [Fact]
    public void DenseSolidRoundedRectanglesSpecializeAfterObservationAndPreservePixels()
    {
        using var window = new HeadlessWindow(160, 96);
        window.Content = new DenseSolidRoundedRectangleVisual();

        window.Render();

        var generalDrawCall = Assert.Single(
            GetDrawCalls(window.Compositor),
            static candidate => candidate.Type == Compositor.DrawCallType.Vector);
        Assert.False(generalDrawCall.IsSolidRounded);
        byte[] generalPixels = window.ReadPixels();

        window.Render();

        var specializedDrawCall = Assert.Single(
            GetDrawCalls(window.Compositor),
            static candidate => candidate.Type == Compositor.DrawCallType.Vector);
        Assert.True(specializedDrawCall.IsSolidRounded);
        Assert.False(window.Compositor.Metrics.SceneCacheHit);
        Assert.Equal("Solid rounded specialization changed", window.Compositor.Metrics.SceneCacheMissReason);
        Assert.Equal(generalPixels, window.ReadPixels());

        window.Render();

        Assert.True(window.Compositor.Metrics.SceneCacheHit,
            window.Compositor.Metrics.SceneCacheMissReason);
        Assert.True(Assert.Single(
            GetDrawCalls(window.Compositor),
            static candidate => candidate.Type == Compositor.DrawCallType.Vector).IsSolidRounded);
    }

    [Fact]
    public void ForeignDeviceTextureDisposalPreservesCompiledScene()
    {
        using var window = new HeadlessWindow(160, 96);
        using var foreignContext = new WgpuContext();
        foreignContext.Initialize(null);
        Assert.False(window.Context.SharesDeviceWith(foreignContext));
        window.Content = new DenseSolidRoundedRectangleVisual();
        window.Render();
        window.Render();
        window.Render();
        Assert.True(window.Compositor.Metrics.SceneCacheHit);
        byte[] before = window.ReadPixels();

        using (var foreignTexture = new GpuTexture(
            foreignContext, 1, 1, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst))
        {
        }

        window.Render();

        Assert.True(window.Compositor.Metrics.SceneCacheHit,
            window.Compositor.Metrics.SceneCacheMissReason);
        Assert.True(Assert.Single(
            GetDrawCalls(window.Compositor),
            static candidate => candidate.Type == Compositor.DrawCallType.Vector).IsSolidRounded);
        Assert.Equal(before, window.ReadPixels());
    }

    [Fact]
    public void OwnDeviceTextureDisposalStillInvalidatesCompiledSceneAndPublishesIdentity()
    {
        using var window = new HeadlessWindow(160, 96);
        window.Content = new DenseSolidRoundedRectangleVisual();
        window.Render();
        window.Render();
        window.Render();
        Assert.True(window.Compositor.Metrics.SceneCacheHit);
        byte[] before = window.ReadPixels();
        using var texture = new GpuTexture(
            window.Context, 1, 1, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst);
        int legacyNotifications = 0;
        int contextNotifications = 0;
        void LegacyDisposed(ulong id)
        {
            if (id == texture.Id) legacyNotifications++;
        }
        void ContextDisposed(WgpuDeviceIdentity identity, ulong id)
        {
            if (id != texture.Id) return;
            Assert.Same(window.Context.DeviceIdentity, identity);
            contextNotifications++;
        }
        GpuTexture.OnDisposedWithId += LegacyDisposed;
        GpuTexture.OnDisposedWithDevice += ContextDisposed;
        try
        {
            texture.Dispose();
            texture.Dispose();
            Assert.Equal(1, legacyNotifications);
            Assert.Equal(1, contextNotifications);
            window.Render();
            Assert.False(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal("Texture disposed", window.Compositor.Metrics.SceneCacheMissReason);
            Assert.Equal(before, window.ReadPixels());
            window.Render();
            Assert.True(window.Compositor.Metrics.SceneCacheHit);
        }
        finally
        {
            GpuTexture.OnDisposedWithDevice -= ContextDisposed;
            GpuTexture.OnDisposedWithId -= LegacyDisposed;
        }
    }

    [Fact]
    public void TextureDisposalRetainsDeviceIdentityAfterContextDisposal()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        WgpuDeviceIdentity identity = context.DeviceIdentity;
        using var texture = new GpuTexture(
            context, 1, 1, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst);
        int notifications = 0;
        void Disposed(WgpuDeviceIdentity retiredIdentity, ulong id)
        {
            if (id != texture.Id) return;
            Assert.Same(identity, retiredIdentity);
            notifications++;
        }
        GpuTexture.OnDisposedWithDevice += Disposed;
        try
        {
            context.Dispose();
            Assert.Throws<InvalidOperationException>(() => context.DeviceIdentity);
            texture.Dispose();
            Assert.Equal(1, notifications);
        }
        finally
        {
            GpuTexture.OnDisposedWithDevice -= Disposed;
        }
    }

    [Fact]
    public void SparseSolidRoundedRectanglesRemainOnGeneralCachedPipeline()
    {
        using var window = new HeadlessWindow(48, 32);
        window.Content = new SparseSolidRoundedRectangleVisual();

        window.Render();
        window.Render();

        Assert.True(window.Compositor.Metrics.SceneCacheHit);
        Assert.False(Assert.Single(
            GetDrawCalls(window.Compositor),
            static candidate => candidate.Type == Compositor.DrawCallType.Vector).IsSolidRounded);
    }

    [Fact]
    public void GradientRectangleRemainsOnGeneralVectorPipeline()
    {
        using var window = new HeadlessWindow(48, 32);
        window.Content = new GradientRectangleVisual();

        window.Render();

        var drawCall = Assert.Single(
            GetDrawCalls(window.Compositor),
            static candidate => candidate.Type == Compositor.DrawCallType.Vector);
        Assert.False(drawCall.IsSolidRect);
    }

    [Fact]
    public void StaticRectangleCompilationRetainsGeneralVectorAbi()
    {
        using var window = new HeadlessWindow(48, 32);
        using var buffer = window.Compositor.CompileStaticDxf(
            [
                new RenderCommand
                {
                    Type = RenderCommandType.DrawRect,
                    Brush = new SolidColorBrush(Vector4.One),
                    Rect = new Rect(4f, 4f, 20f, 12f)
                }
            ]);

        Assert.DoesNotContain(buffer.DrawCalls, static drawCall => drawCall.IsSolidRect);
    }

    [Fact]
    public void FractionalTransformedVectorGlyphsUseBoundedAtlasPhases()
    {
        const int glyphCount = 512;
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(
            1024,
            384,
            CompositorOptions.Default with { PathAtlasSize = 512 });
        window.Content = new FractionalVectorGlyphVisual(font, glyphCount);

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.InRange(
            window.Compositor.PathAtlas.CachedPathCount,
            1,
            130);
        Assert.Equal(
            (uint)(glyphCount * 6),
            (uint)GetDrawCalls(window.Compositor)
                .Where(static drawCall => drawCall.Type == Compositor.DrawCallType.Vector)
                .Sum(static drawCall => (long)drawCall.IndexCount));

        var pixels = window.ReadPixels();
        Assert.True(
            pixels.Where((_, index) => index % 4 == 0).Count(static red => red > 200) >= glyphCount * 8,
            "Expected every bounded vector-glyph phase to retain visible coverage.");
    }

    [Fact]
    public void ParentTransformedVectorGlyphsUseQuarterPixelCoveragePhases()
    {
        const int phaseCount = 16;
        const int glyphCount = phaseCount * phaseCount;
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(
            640,
            576,
            CompositorOptions.Default with { PathAtlasSize = 256 });
        window.Content = new ParentPhaseVectorGlyphVisual(font, phaseCount);

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.InRange(window.Compositor.PathAtlas.CachedPathCount, 1, 16);
        Assert.Equal(
            (uint)(glyphCount * 6),
            (uint)GetDrawCalls(window.Compositor)
                .Where(static drawCall => drawCall.Type == Compositor.DrawCallType.Vector)
                .Sum(static drawCall => (long)drawCall.IndexCount));

        var pixels = window.ReadPixels();
        Assert.True(
            pixels.Where((_, index) => index % 4 == 0).Count(static red => red > 200) >= glyphCount * 8,
            "Expected every parent-transform phase to retain visible vector-glyph coverage.");
    }

    [Fact]
    public void VectorTextCoverageMatchesDeviceSizeAndTransformPolicy()
    {
        var method = typeof(Compositor).GetMethod(
            "GetTextPathCoverageGamma",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var rasterizationMethod = typeof(Compositor).GetMethod(
            "ResolveTextRasterization",
            BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(rasterizationMethod);

        float GetGamma(
            float fontSize,
            Matrix4x4 transform,
            float dpiScale = 1f,
            float staticZoom = 1f)
        {
            var rasterization = Assert.IsType<ValueTuple<float, float, float>>(rasterizationMethod.Invoke(
                null,
                [fontSize, transform, dpiScale, staticZoom]));
            return Assert.IsType<float>(method.Invoke(
                null,
                [fontSize, transform, TransformMetrics.GetStrokeScale(transform), rasterization.Item1]));
        }

        Assert.Equal(0.72f, GetGamma(18f, Matrix4x4.Identity));
        Assert.Equal(0.5f, GetGamma(32f, Matrix4x4.Identity));
        Assert.Equal(0.5f, GetGamma(18f, Matrix4x4.CreateScale(2f, 3f, 1f)));
        Assert.Equal(0.72f, GetGamma(12f, Matrix4x4.Identity, dpiScale: 1.999f));
        Assert.Equal(0.5f, GetGamma(12f, Matrix4x4.Identity, dpiScale: 2f));
        Assert.Equal(0.72f, GetGamma(12f, Matrix4x4.Identity, staticZoom: 1.999f));
        Assert.Equal(0.5f, GetGamma(12f, Matrix4x4.Identity, staticZoom: 2f));
        Assert.Equal(0.875f, GetGamma(32f, Matrix4x4.CreateRotationZ(MathF.PI / 4f), dpiScale: 2f));
        Assert.Equal(0.875f, GetGamma(32f, Matrix4x4.CreateScale(-1f, 1f, 1f), staticZoom: 2f));

        var shear = Matrix4x4.Identity;
        shear.M21 = 0.25f;
        Assert.Equal(0.875f, GetGamma(32f, shear));
    }

    private static int GetPathAtlasPixelOffset(
        PathAtlas.PathInfo info,
        int worldX,
        int worldY,
        uint atlasWidth)
    {
        var localX = checked((uint)(worldX - (int)info.MinX));
        var localY = checked((uint)(worldY - (int)info.MinY));
        return checked((int)((info.Y + localY) * atlasWidth + info.X + localX));
    }

    private static void AssertAtlasMembership(
        byte[] pixels,
        PathAtlas.PathInfo info,
        int worldX,
        int worldY,
        bool expectedInside)
    {
        byte coverage = pixels[GetPathAtlasPixelOffset(info, worldX, worldY, atlasWidth: 256)];
        if (expectedInside)
        {
            Assert.InRange(coverage, (byte)252, byte.MaxValue);
        }
        else
        {
            Assert.InRange(coverage, byte.MinValue, (byte)3);
        }
    }

    private static byte ReadGlyphAtlasCoverage(
        byte[] pixels,
        GlyphInfo info,
        uint atlasWidth,
        uint localX,
        uint localY)
    {
        int offset = checked((int)((info.Y + localY) * atlasWidth + info.X + localX));
        return pixels[offset];
    }

    [Fact]
    public void PathAtlasFrameAdvancePreservesValidCachedCoordinates()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 256);

        for (int i = 0; i < 4; i++)
        {
            atlas.GetOrCreatePath(
                PrimitivePathGeometry.CreateRectangle(i * 80f, 0f, 70f, 70f),
                scale: 1f);
        }

        Assert.Equal(4, atlas.CachedPathCount);
        var generation = atlas.Generation;

        atlas.CleanupFrame(anticipatedWidth: 1920, anticipatedHeight: 1080);

        Assert.Equal(4, atlas.CachedPathCount);
        Assert.Equal(generation, atlas.Generation);
    }

    [Fact]
    public void PathCacheKeyQuantizesScaleOnlyWhenExplicitlyRequested()
    {
        const float scale = 1.0003f;
        var ordinaryPath = new PathCacheKey(1, scale, scale, 0f, 0f);
        var vectorText = new PathCacheKey(
            1,
            scale,
            scale,
            0f,
            0f,
            sampleGrid: PathAtlas.StandardCoverageSampleGrid,
            subpixelPhaseGrid: PathAtlas.DefaultSubpixelPhaseGrid,
            quantizeScale: true);

        Assert.Equal(scale, ordinaryPath.ScaleX);
        Assert.Equal(scale, ordinaryPath.ScaleY);
        Assert.NotEqual(scale, vectorText.ScaleX);
        Assert.InRange(MathF.Abs(vectorText.ScaleX - scale) / scale, 0f, 1f / 2048f);

        var subnormal = new PathCacheKey(
            1,
            float.Epsilon,
            float.Epsilon,
            0f,
            0f,
            sampleGrid: PathAtlas.StandardCoverageSampleGrid,
            subpixelPhaseGrid: PathAtlas.DefaultSubpixelPhaseGrid,
            quantizeScale: true);
        Assert.Equal(float.Epsilon, subnormal.ScaleX);
        Assert.Equal(float.Epsilon, subnormal.ScaleY);
    }

    [Fact]
    public void PathAtlasCapacityFailureRecoversAtNextFrameBoundary()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 64);
        var first = atlas.GetOrCreatePath(
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 44f, 44f),
            scale: 1f);
        atlas.CleanupFrame();
        _ = atlas.GetOrCreatePath(first.Geometry, scale: 1f);
        var missing = atlas.GetOrCreatePath(
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 12f, 12f),
            scale: 1f);
        ulong generation = atlas.Generation;

        Assert.True(atlas.CapacityExceeded);
        Assert.Equal(0u, missing.Width);

        atlas.CleanupFrame();

        Assert.False(atlas.CapacityExceeded);
        Assert.Equal(0, atlas.CachedPathCount);
        Assert.True(atlas.Generation > generation);
    }

    [Fact]
    public void PathAtlasRetryDeterministicallyPacksGalleryShapedLiveSet()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 2048);
        PathGeometry[] paths =
        [
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 1018f, 756f),
            PrimitivePathGeometry.CreateRectangle(3f, 5f, 1018f, 756f),
            PrimitivePathGeometry.CreateRectangle(7f, 11f, 992f, 592f),
            PrimitivePathGeometry.CreateRectangle(13f, 17f, 992f, 592f)
        ];

        var first = atlas.GetOrCreatePath(paths[0], scale: 1f);
        var second = atlas.GetOrCreatePath(paths[1], scale: 1f);
        var third = atlas.GetOrCreatePath(paths[2], scale: 1f);
        var preservedCoordinates = new[]
        {
            (first.X, first.Y),
            (second.X, second.Y),
            (third.X, third.Y)
        };
        var missing = atlas.GetOrCreatePath(paths[3], scale: 1f);

        Assert.True(atlas.CapacityExceeded);
        Assert.Equal(0u, missing.Width);
        Assert.Equal(preservedCoordinates[0], (first.X, first.Y));
        Assert.Equal(preservedCoordinates[1], (second.X, second.Y));
        Assert.Equal(preservedCoordinates[2], (third.X, third.Y));

        ulong generation = atlas.Generation;
        atlas.ResetForRenderRetry();
        PathAtlas.PathInfo[] recovered = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();

        Assert.False(atlas.CapacityExceeded);
        Assert.True(atlas.Generation > generation);
        Assert.Equal(new uint[] { 1026, 1026, 1000, 1000 }, recovered.Select(static info => info.Width));
        Assert.Equal(new uint[] { 764, 764, 600, 600 }, recovered.Select(static info => info.Height));
        AssertAtlasRectanglesDoNotOverlap(recovered, atlas.AtlasSize);

        var firstPacking = recovered.Select(static info => (info.X, info.Y)).ToArray();
        atlas.ResetForRenderRetry();
        PathAtlas.PathInfo[] repeated = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();
        Assert.Equal(firstPacking, repeated.Select(static info => (info.X, info.Y)).ToArray());
    }

    [Fact]
    public void PathAtlasRetryUsesAlternativeDeterministicStrategyForFeasibleSet()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 122);
        PathGeometry[] paths =
        [
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 90f, 50f),
            PrimitivePathGeometry.CreateRectangle(3f, 5f, 110f, 30f),
            PrimitivePathGeometry.CreateRectangle(7f, 11f, 10f, 30f),
            PrimitivePathGeometry.CreateRectangle(13f, 17f, 10f, 30f)
        ];

        foreach (PathGeometry path in paths)
        {
            _ = atlas.GetOrCreatePath(path, scale: 1f);
        }

        Assert.True(atlas.CapacityExceeded);
        atlas.ResetForRenderRetry();
        PathAtlas.PathInfo[] recovered = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();

        Assert.False(atlas.CapacityExceeded);
        Assert.Equal(new uint[] { 98, 118, 18, 18 }, recovered.Select(static info => info.Width));
        Assert.Equal(new uint[] { 58, 38, 38, 38 }, recovered.Select(static info => info.Height));
        Assert.Equal((2u, 2u), (recovered[1].X, recovered[1].Y));
        AssertAtlasRectanglesDoNotOverlap(recovered, atlas.AtlasSize);

        var firstPacking = recovered.Select(static info => (info.X, info.Y)).ToArray();
        atlas.ResetForRenderRetry();
        PathAtlas.PathInfo[] repeated = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();
        Assert.Equal(firstPacking, repeated.Select(static info => (info.X, info.Y)).ToArray());
    }

    [Fact]
    public void RectangularPathAtlasRecoveryUsesIndependentExtents()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 2048);
        PathGeometry[] paths =
        [
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 24f, 900f),
            PrimitivePathGeometry.CreateRectangle(40f, 0f, 40f, 40f),
            PrimitivePathGeometry.CreateRectangle(90f, 0f, 36f, 42f),
            PrimitivePathGeometry.CreateRectangle(140f, 0f, 38f, 38f),
            PrimitivePathGeometry.CreateRectangle(190f, 0f, 34f, 44f)
        ];

        foreach (PathGeometry path in paths)
        {
            _ = atlas.GetOrCreatePath(path, scale: 1f);
        }

        Assert.Equal(512u, atlas.AtlasWidth);
        Assert.Equal(1024u, atlas.AtlasHeight);
        atlas.ResetForRenderRetry();
        PathAtlas.PathInfo[] recovered = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();

        Assert.False(atlas.CapacityExceeded);
        AssertAtlasRectanglesDoNotOverlap(
            recovered,
            atlas.AtlasWidth,
            atlas.AtlasHeight);
        Assert.All(recovered, static info =>
        {
            Assert.InRange(info.TexCoordMin.X, 0f, 1f);
            Assert.InRange(info.TexCoordMin.Y, 0f, 1f);
            Assert.InRange(info.TexCoordMax.X, 0f, 1f);
            Assert.InRange(info.TexCoordMax.Y, 0f, 1f);
        });

        atlas.RasterizePendingPaths();
        Assert.Contains(atlas.AtlasTexture.ReadPixels(), static value => value > 0);
    }

    [Fact]
    public void PathAtlasShrinksOnlyAfterStableDelayAndInvalidatesStaleCachedPaths()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 1024);
        PathGeometry[] paths =
        [
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 280f, 400f),
            PrimitivePathGeometry.CreateRectangle(300f, 0f, 190f, 50f),
            PrimitivePathGeometry.CreateRectangle(300f, 60f, 190f, 50f),
            PrimitivePathGeometry.CreateRectangle(300f, 120f, 190f, 50f),
            PrimitivePathGeometry.CreateRectangle(300f, 180f, 190f, 50f),
            PrimitivePathGeometry.CreateRectangle(300f, 240f, 190f, 50f)
        ];

        PathAtlas.PathInfo[] initial = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();
        atlas.RasterizePendingPaths();

        Assert.Equal(512u, atlas.AtlasWidth);
        Assert.Equal(1024u, atlas.AtlasHeight);
        Assert.Equal(1u, atlas.AtlasGrowthCount);
        Assert.Equal(0u, atlas.AtlasShrinkCount);

        for (uint frame = 1; frame < PathAtlas.DefaultAtlasShrinkDelayFrames; frame++)
        {
            atlas.CleanupFrame();
        }

        Assert.Equal(1024u, atlas.AtlasHeight);
        ulong generationBeforeShrink = atlas.Generation;
        atlas.CleanupFrame();

        Assert.Equal(512u, atlas.AtlasWidth);
        Assert.Equal(512u, atlas.AtlasHeight);
        Assert.Equal(1u, atlas.AtlasShrinkCount);
        Assert.True(atlas.Generation > generationBeforeShrink);
        Assert.Equal(0, atlas.CachedPathCount);
        Assert.InRange(atlas.CachedPathStorageCapacity, 0, 3);

        PathAtlas.PathInfo[] repacked = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();
        Assert.Equal(paths.Length, atlas.CachedPathCount);
        AssertAtlasRectanglesDoNotOverlap(
            repacked,
            atlas.AtlasWidth,
            atlas.AtlasHeight);
        Assert.All(repacked, static info =>
        {
            Assert.InRange(info.TexCoordMin.X, 0f, 1f);
            Assert.InRange(info.TexCoordMin.Y, 0f, 1f);
            Assert.InRange(info.TexCoordMax.X, 0f, 1f);
            Assert.InRange(info.TexCoordMax.Y, 0f, 1f);
        });

        atlas.RasterizePendingPaths();
        Assert.Contains(atlas.AtlasTexture.ReadPixels(), static value => value > 0);
        Assert.Contains(initial, oldInfo =>
            repacked.Any(newInfo =>
                newInfo.Key == oldInfo.Key &&
                (newInfo.X != oldInfo.X || newInfo.Y != oldInfo.Y)));
    }

    [Fact]
    public void PathAtlasRetainedReplayDoesNotShrinkBelowReplayedLiveSet()
    {
        using var atlas = new PathAtlas(
            HeadlessWindow.Shared.Context,
            atlasSize: 2048);
        PathGeometry tallPath =
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 45f, 1604f);

        PathAtlas.PathInfo initial =
            atlas.GetOrCreatePath(tallPath, scale: 1f);
        atlas.RasterizePendingPaths();

        Assert.True(initial.Height > 512);
        Assert.Equal(512u, atlas.AtlasWidth);
        Assert.Equal(2048u, atlas.AtlasHeight);
        Assert.Equal(1u, atlas.AtlasGrowthCount);

        for (uint frame = 0;
             frame <= PathAtlas.DefaultAtlasShrinkDelayFrames;
             frame++)
        {
            atlas.MarkRetainedPathReplay();
            atlas.CleanupFrame();
        }

        Assert.Equal(512u, atlas.AtlasWidth);
        Assert.Equal(2048u, atlas.AtlasHeight);
        Assert.Equal(1u, atlas.AtlasGrowthCount);
        Assert.Equal(0u, atlas.AtlasShrinkCount);
        Assert.Equal(1, atlas.CachedPathCount);

        // The first delayed probe established that this exact full live set
        // cannot satisfy the shrink policy. Stable retained replay must not
        // rebuild the same packing scratch every hysteresis interval.
        _ = GC.GetAllocatedBytesForCurrentThread();
        long allocationStart = GC.GetAllocatedBytesForCurrentThread();
        for (uint frame = 0;
             frame <= PathAtlas.DefaultAtlasShrinkDelayFrames;
             frame++)
        {
            atlas.MarkRetainedPathReplay();
            atlas.CleanupFrame();
        }
        long allocated =
            GC.GetAllocatedBytesForCurrentThread() - allocationStart;

        Assert.Equal(0L, allocated);
        Assert.Equal(0u, atlas.AtlasShrinkCount);
    }

    [Fact]
    public void PathAtlasShrinkTrimsRectangularResidencyBelowPowerOfTwoSteps()
    {
        using var atlas = new PathAtlas(
            HeadlessWindow.Shared.Context,
            atlasSize: 4096);
        PathGeometry widePath =
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 2400f, 64f);
        PathGeometry tallPath =
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 64f, 1600f);

        PathAtlas.PathInfo wide = atlas.GetOrCreatePath(widePath, scale: 1f);
        PathAtlas.PathInfo tall = atlas.GetOrCreatePath(tallPath, scale: 1f);
        atlas.RasterizePendingPaths();

        Assert.True(wide.Width > 2048);
        Assert.True(tall.Height > 1024);
        Assert.Equal(4096u, atlas.AtlasWidth);
        Assert.Equal(2048u, atlas.AtlasHeight);

        for (uint frame = 0;
             frame <= PathAtlas.DefaultAtlasShrinkDelayFrames;
             frame++)
        {
            atlas.MarkRetainedPathReplay();
            atlas.CleanupFrame();
        }

        Assert.Equal(2560u, atlas.AtlasWidth);
        Assert.Equal(1792u, atlas.AtlasHeight);
        Assert.Equal(4_587_520ul, atlas.PersistentTextureBytes);
        Assert.Equal(1u, atlas.AtlasShrinkCount);
        Assert.Equal(2, atlas.CachedPathCount);
        Assert.True(atlas.CachedCoverageBytes > 0);

        _ = GC.GetAllocatedBytesForCurrentThread();
        long allocationStart = GC.GetAllocatedBytesForCurrentThread();
        for (uint frame = 0;
             frame <= PathAtlas.DefaultAtlasShrinkDelayFrames;
             frame++)
        {
            atlas.MarkRetainedPathReplay();
            atlas.CleanupFrame();
        }
        long allocated =
            GC.GetAllocatedBytesForCurrentThread() - allocationStart;

        Assert.Equal(0L, allocated);
        Assert.Equal(1u, atlas.AtlasShrinkCount);
    }

    [Fact]
    public void PathAtlasRetryRejectsMathematicallyUnfitTypographyLiveSet()
    {
        using var atlas = new PathAtlas(HeadlessWindow.Shared.Context, atlasSize: 2048);
        PathGeometry[] paths =
        [
            PrimitivePathGeometry.CreateRectangle(0f, 0f, 1018f, 756f),
            PrimitivePathGeometry.CreateRectangle(3f, 5f, 1016f, 754f),
            PrimitivePathGeometry.CreateRectangle(7f, 11f, 1116f, 491f),
            PrimitivePathGeometry.CreateRectangle(13f, 17f, 1114f, 490f),
            PrimitivePathGeometry.CreateRectangle(19f, 23f, 250f, 1f),
            PrimitivePathGeometry.CreateRectangle(29f, 31f, 2f, 205f),
            PrimitivePathGeometry.CreateRectangle(37f, 41f, 4f, 24f),
            PrimitivePathGeometry.CreateRectangle(43f, 47f, 3f, 16f)
        ];

        PathAtlas.PathInfo[] initial = paths
            .Select(path => atlas.GetOrCreatePath(path, scale: 1f))
            .ToArray();

        Assert.True(atlas.CapacityExceeded);
        // The fourth and sixth insertions are the shelf misses. During retry
        // their geometry resolves the exact captured Gallery raster set:
        // 1026x764, 1024x762, 1124x499, 1122x498, 258x9, 10x213,
        // 12x32, and 11x24 (before each rectangle's 2px atlas gutter).
        Assert.Equal(1026u, initial[0].Width);
        Assert.Equal(1024u, initial[1].Width);
        Assert.Equal(1124u, initial[2].Width);
        Assert.Equal(0u, initial[3].Width);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(atlas.ResetForRenderRetry);
        Assert.Contains("8 live paths", exception.Message, StringComparison.Ordinal);
        Assert.Contains("2048x2048", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PartialRoundedRectangleBorderFillBypassesPathAtlas()
    {
        using var window = new HeadlessWindow(
            128,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new PartialRoundedBorderVisual();

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.True(
            window.Compositor.VectorVertices.Count(vertex => MathF.Abs(vertex.ShapeType - 13f) < 0.01f) > 0,
            "Expected direct triangle-SDF vertices for the partial rounded border.");

        byte[] pixels = window.ReadPixels();
        int redPixels = 0;
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            if (pixels[offset] > 140 && pixels[offset + 2] < 100)
            {
                redPixels++;
            }
        }

        Assert.True(redPixels > 100, $"Expected a visible red border, found {redPixels} red pixels.");
        int centerOffset = (48 * 128 + 64) * 4;
        Assert.True(pixels[centerOffset + 2] > 180, "The even-odd inner hole should preserve the blue background.");
    }

    [Fact]
    public void CombinedPartialRoundedRectangleBorderFillBypassesPathOperationAndAtlas()
    {
        using var window = new HeadlessWindow(
            128,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new CombinedPartialRoundedBorderVisual();

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.True(
            window.Compositor.VectorVertices.Count(vertex => MathF.Abs(vertex.ShapeType - 13f) < 0.01f) > 0,
            "Expected the contained rounded-rectangle difference to use direct triangle-SDF vertices.");

        byte[] pixels = window.ReadPixels();
        Assert.True(pixels[(8 * 128 + 64) * 4] > 140, "The top border should remain visible.");
        Assert.True(pixels[(48 * 128 + 8) * 4] > 140, "The left border should remain visible.");
        Assert.True(pixels[(48 * 128 + 64) * 4 + 2] > 180, "The inner hole should preserve the blue background.");
        Assert.True(pixels[(88 * 128 + 64) * 4 + 2] > 180, "The zero-width bottom border should remain transparent.");
    }

    [Fact]
    public void NonCanonicalRoundedBoundaryWalkUsesPathAtlas()
    {
        using var window = new HeadlessWindow(
            128,
            64,
            CompositorOptions.Default with { PathAtlasSize = 256 });
        window.Content = new NonCanonicalRoundedPathVisual();

        window.Render();

        Assert.Equal(1, window.Compositor.PathAtlas.CachedPathCount);
        Assert.DoesNotContain(
            window.Compositor.VectorVertices,
            vertex => MathF.Abs(vertex.ShapeType - 13f) < 0.01f);
    }

    [Fact]
    public void LargeScaledPartialRoundedFillUsesDeviceBoundedTessellation()
    {
        using var window = new HeadlessWindow(
            128,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new LargeScaledPartialRoundedPathVisual();

        window.Render();

        VectorVertex[] directVertices = window.Compositor.VectorVertices
            .Where(vertex => MathF.Abs(vertex.ShapeType - 13f) < 0.01f)
            .ToArray();
        int directTriangleVertexCount = directVertices.Length;
        Assert.True(
            directTriangleVertexCount > 300,
            $"Expected device-error-bounded tessellation beyond the fixed eight-segment contour, found {directTriangleVertexCount} vertices.");
        Assert.Equal(0, directTriangleVertexCount % 4);
        float triangleAabbArea = 0f;
        for (int vertexIndex = 0; vertexIndex < directVertices.Length; vertexIndex += 4)
        {
            VectorVertex vertex = directVertices[vertexIndex];
            Vector2 point0 = new(vertex.Color.X, vertex.Color.Y);
            Vector2 point1 = new(vertex.Color.Z, vertex.Color.W);
            Vector2 point2 = vertex.ShapeSize;
            Vector2 minimum = Vector2.Min(point0, Vector2.Min(point1, point2));
            Vector2 maximum = Vector2.Max(point0, Vector2.Max(point1, point2));
            triangleAabbArea += (maximum.X - minimum.X) * (maximum.Y - minimum.Y);
        }

        const float contourBoundsArea = 1_000f * 1_000f;
        Assert.True(
            triangleAabbArea < contourBoundsArea * 3.1f,
            $"Balanced triangulation should bound aggregate triangle AABB work; measured {triangleAabbArea / contourBoundsArea:F3}x contour area.");
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        byte[] pixels = window.ReadPixels();
        Assert.True(pixels[(64 * 128 + 64) * 4] > 180, "Balanced direct triangles should cover the rounded fill interior.");
    }

    [Fact]
    public void CrossingCanonicalRoundedRingFallsBackToPathAtlas()
    {
        using var window = new HeadlessWindow(
            112,
            112,
            CompositorOptions.Default with { PathAtlasSize = 256 });
        window.Content = new CrossingRoundedRingVisual();

        window.Render();

        Assert.Equal(1, window.Compositor.PathAtlas.CachedPathCount);
        Assert.DoesNotContain(
            window.Compositor.VectorVertices,
            vertex => MathF.Abs(vertex.ShapeType - 13f) < 0.01f);
        byte[] pixels = window.ReadPixels();
        Assert.True(pixels[(5 * 112 + 5) * 4 + 2] > 180, "The excluded rounded outer corner should remain blue.");
        Assert.True(pixels[(50 * 112 + 99) * 4] > 180, "The non-crossing right border should render red.");
        Assert.True(pixels[(50 * 112 + 50) * 4 + 2] > 180, "The even-odd inner hole should remain blue.");
    }

    [Fact]
    public void UniformRoundedRectanglePathFillUsesSingleRoundedRectQuad()
    {
        using var window = new HeadlessWindow(
            256,
            64,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new UniformRoundedRectPathVisual();

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.DoesNotContain(
            window.Compositor.VectorVertices,
            vertex => MathF.Abs(vertex.ShapeType - 13f) < 0.01f);
        Assert.Equal(
            4,
            window.Compositor.VectorVertices.Count(vertex => MathF.Abs(vertex.ShapeType - 2f) < 0.01f));

        byte[] pixels = window.ReadPixels();
        for (int y = 12; y <= 50; y++)
        {
            for (int x = 16; x <= 238; x++)
            {
                int offset = (y * 256 + x) * 4;
                Assert.True(
                    pixels[offset] > 200 && pixels[offset + 1] < 40 && pixels[offset + 2] < 40,
                    $"Expected solid red interior at ({x}, {y}), got RGBA=({pixels[offset]},{pixels[offset + 1]},{pixels[offset + 2]},{pixels[offset + 3]}).");
            }
        }
    }

    private sealed class UniformRoundedRectPathVisual : FrameworkElement
    {
        public override void OnRender(DrawingContext context)
        {
            const float left = 4f;
            const float top = 6f;
            const float right = 252f;
            const float bottom = 58f;
            const float r = 8f;
            var figure = new PathFigure(new Vector2(left + r, top), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(right - r, top)));
            figure.Segments.Add(new ArcSegment(new Vector2(right, top + r), new Vector2(r), 0f, false, SweepDirection.Clockwise));
            figure.Segments.Add(new LineSegment(new Vector2(right, bottom - r)));
            figure.Segments.Add(new ArcSegment(new Vector2(right - r, bottom), new Vector2(r), 0f, false, SweepDirection.Clockwise));
            figure.Segments.Add(new LineSegment(new Vector2(left + r, bottom)));
            figure.Segments.Add(new ArcSegment(new Vector2(left, bottom - r), new Vector2(r), 0f, false, SweepDirection.Clockwise));
            figure.Segments.Add(new LineSegment(new Vector2(left, top + r)));
            figure.Segments.Add(new ArcSegment(new Vector2(left + r, top), new Vector2(r), 0f, false, SweepDirection.Clockwise));
            var path = new PathGeometry();
            path.Figures.Add(figure);
            context.DrawRectangle(new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f)), null, new Rect(0, 0, 256, 64));
            context.DrawPath(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, path);
        }
    }

    private static void AssertAtlasRectanglesDoNotOverlap(
        IReadOnlyList<PathAtlas.PathInfo> paths,
        uint atlasSize) =>
        AssertAtlasRectanglesDoNotOverlap(paths, atlasSize, atlasSize);

    private static void AssertAtlasRectanglesDoNotOverlap(
        IReadOnlyList<PathAtlas.PathInfo> paths,
        uint atlasWidth,
        uint atlasHeight)
    {
        for (int index = 0; index < paths.Count; index++)
        {
            PathAtlas.PathInfo current = paths[index];
            Assert.True(current.X + current.Width + 2 <= atlasWidth);
            Assert.True(current.Y + current.Height + 2 <= atlasHeight);
            for (int otherIndex = index + 1; otherIndex < paths.Count; otherIndex++)
            {
                PathAtlas.PathInfo other = paths[otherIndex];
                Assert.True(
                    current.X + current.Width + 2 <= other.X ||
                    other.X + other.Width + 2 <= current.X ||
                    current.Y + current.Height + 2 <= other.Y ||
                    other.Y + other.Height + 2 <= current.Y,
                    $"Atlas rectangles {index} and {otherIndex} overlap.");
            }
        }
    }

    [Fact]
    public void CompositorRetriesFrameAfterRecoverablePathAtlasCapacityFailure()
    {
        const int pathCount = 24;
        using var window = new HeadlessWindow(
            640,
            64,
            CompositorOptions.Default with { PathAtlasSize = 128 });
        window.Content = new PathAtlasPressureVisual(pathCount, variant: 0);
        window.Render();
        var firstGeneration = window.Compositor.PathAtlas.Generation;

        window.Content = new PathAtlasPressureVisual(pathCount, variant: 1);
        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.True(window.Compositor.PathAtlas.Generation > firstGeneration);
        Assert.Equal(
            (uint)(pathCount * 6),
            (uint)GetDrawCalls(window.Compositor)
                .Where(static drawCall => drawCall.Type == Compositor.DrawCallType.Vector)
                .Sum(static drawCall => (long)drawCall.IndexCount));

        var pixels = window.ReadPixels();
        for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
        {
            var redOffset = (28 * 640 + pathIndex * 24 + 8) * 4;
            Assert.True(
                pixels[redOffset] > 200,
                $"Path {pathIndex} was missing after the atlas retry.");
        }
    }

    [Fact]
    public void OffscreenCompositorRetriesAfterRecoverablePathAtlasCapacityFailure()
    {
        const int pathCount = 24;
        using var window = new HeadlessWindow(
            640,
            64,
            CompositorOptions.Default with { PathAtlasSize = 128 });
        using var target = new GpuTexture(
            window.Context,
            640,
            64,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
            "PathAtlas retry offscreen target");
        window.Compositor.RenderOffscreen(
            CreatePathAtlasPressureDrawingVisual(pathCount, variant: 0),
            640,
            64,
            target,
            padding: 0f,
            dpiScale: 1f);
        var firstGeneration = window.Compositor.PathAtlas.Generation;

        window.Compositor.RenderOffscreen(
            CreatePathAtlasPressureDrawingVisual(pathCount, variant: 1),
            640,
            64,
            target,
            padding: 0f,
            dpiScale: 1f);

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.True(window.Compositor.PathAtlas.Generation > firstGeneration);
        var pixels = target.ReadPixels();
        for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
        {
            var redOffset = (28 * 640 + pathIndex * 24 + 8) * 4;
            Assert.True(
                pixels[redOffset] > 200,
                $"Offscreen path {pathIndex} was missing after the atlas retry.");
        }
    }

    [Fact]
    public void NestedCachedLayerRetriesItsOwnPathAtlasTransaction()
    {
        const int initialPathCount = 24;
        const int retainedPathCount = 8;
        const int cachedPathCount = 16;
        using var window = new HeadlessWindow(
            640,
            64,
            CompositorOptions.Default with { PathAtlasSize = 128 });
        var root = new StackPanel
        {
            Width = 640f,
            Height = 64f
        };
        var direct = CreatePathAtlasPressureDrawingVisual(
            initialPathCount,
            variant: 0);
        root.AddChild(direct);
        window.Content = root;
        window.Render();
        ulong firstGeneration = window.Compositor.PathAtlas.Generation;

        root.ClearChildren();
        direct = CreatePathAtlasPressureDrawingVisual(
            retainedPathCount,
            variant: 0);
        root.AddChild(direct);
        var cachedLayer = CreatePathAtlasPressureDrawingVisual(
            cachedPathCount,
            variant: 1);
        cachedLayer.CacheAsLayer = true;
        root.AddChild(cachedLayer);
        window.Render();

        Assert.NotNull(cachedLayer.LayerTexture);
        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.True(
            window.Compositor.PathAtlas.Generation > firstGeneration);
        byte[] pixels = window.ReadPixels();
        for (int pathIndex = 0; pathIndex < cachedPathCount; pathIndex++)
        {
            int alphaOffset = (28 * 640 + pathIndex * 24 + 8) * 4 + 3;
            Assert.True(
                pixels[alphaOffset] > 200,
                $"Nested cached path {pathIndex} was missing after retry.");
        }
    }

    [Fact]
    public void DeepRetainedVisualTreeCompilesWithoutCommandFrameStackGrowth()
    {
        using var window = new HeadlessWindow(32, 32);
        var root = new StackPanel { Width = 32f, Height = 32f };
        ContainerVisual parent = root;
        for (int depth = 0; depth < 128; depth++)
        {
            var child = new StackPanel
            {
                Width = 32f,
                Height = 32f
            };
            parent.AddChild(child);
            parent = child;
        }

        var leaf = new DrawingVisual { Size = new Vector2(32f, 32f) };
        leaf.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            new Rect(0f, 0f, 32f, 32f));
        parent.AddChild(leaf);
        window.Content = root;

        window.Render();

        byte[] pixels = window.ReadPixels();
        int center = (16 * 32 + 16) * 4;
        Assert.True(pixels[center] > 200);
        Assert.True(pixels[center + 3] > 200);
    }

    [Fact]
    public void CompositorRendersCanonicalRectangleLargerThanAtlasWithoutRasterizingIt()
    {
        using var window = new HeadlessWindow(
            96,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new CanonicalRectanglePathVisual(80f);

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        byte[] pixels = window.ReadPixels();
        Assert.True(pixels[(40 * 96 + 40) * 4] > 200);
    }

    [Fact]
    public void CompositorRendersRotatedSharpRectangleLargerThanAtlasWithoutRasterizingIt()
    {
        using var window = new HeadlessWindow(
            128,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new RotatedCanonicalRectanglePathVisual();

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        byte[] pixels = window.ReadPixels();
        Assert.True(pixels[(40 * 128 + 55) * 4] > 200);
    }

    [Fact]
    public void CompositorCompilesCanonicalRectangleAnalyticallyWhenItFits()
    {
        using var window = new HeadlessWindow(
            96,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new CanonicalRectanglePathVisual(32f);

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.Equal(64u, window.Compositor.PathAtlas.AtlasWidth);
        Assert.Equal(64u, window.Compositor.PathAtlas.AtlasHeight);
        byte[] pixels = window.ReadPixels();
        Assert.True(pixels[(16 * 96 + 16) * 4] > 200);
    }

    [Fact]
    public void CompositorDoesNotGrowAtlasForLongThinCanonicalRectangle()
    {
        using var window = new HeadlessWindow(640, 64);
        window.Content = new CanonicalRectanglePathVisual(
            width: 600f,
            height: 24f,
            visualWidth: 640f,
            visualHeight: 64f);

        window.Render();

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasWidth);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasHeight);
        byte[] pixels = window.ReadPixels();
        Assert.True(pixels[(12 * 640 + 300) * 4] > 200);
    }

    [Fact]
    public void CompositorFailsExplicitlyWhenSingleArbitraryPathExceedsAtlas()
    {
        using var window = new HeadlessWindow(
            96,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        window.Content = new OversizedArbitraryPathVisual();

        var exception = Assert.IsAssignableFrom<InvalidOperationException>(
            Record.Exception(() => window.Render()));

        Assert.Contains("PathAtlas", exception.Message, StringComparison.Ordinal);
        Assert.Contains("64x64", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public unsafe void CompositorCullsFarSeparatedFiguresBeforePathAtlasRasterization()
    {
        using var window = new HeadlessWindow(
            96,
            96,
            CompositorOptions.Default with { PathAtlasSize = 64 });
        var path = new PathGeometry();
        var visible = new PathFigure(new Vector2(12f, 12f), isClosed: true);
        visible.Segments.Add(new LineSegment(new Vector2(36f, 12f)));
        visible.Segments.Add(new LineSegment(new Vector2(24f, 36f)));
        path.Figures.Add(visible);
        var distant = new PathFigure(new Vector2(10_000f, 12f), isClosed: true);
        distant.Segments.Add(new LineSegment(new Vector2(10_024f, 12f)));
        distant.Segments.Add(new LineSegment(new Vector2(10_012f, 36f)));
        path.Figures.Add(distant);

        var visual = new DrawingVisual { Size = new Vector2(96f, 96f) };
        visual.Context.DrawPath(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            path);
        using var target = new GpuTexture(
            window.Context,
            96,
            96,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Far-separated path figure render target");

        window.Compositor.RenderScene(visual, 96, 96, target.ViewPtr);

        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        Assert.Equal(1, window.Compositor.PathAtlas.CachedPathCount);
        byte[] pixels = target.ReadPixels();
        Assert.True(pixels[(20 * 96 + 24) * 4] > 200);
    }

    [Fact]
    public unsafe void TallCanonicalRoundedPathBypassesAtlasAndRendersOnTheFirstFrame()
    {
        using var window = new HeadlessWindow(
            64,
            1024,
            CompositorOptions.Default with { PathAtlasSize = 2048 });
        var visual = new DrawingVisual
        {
            Size = new Vector2(64f, 1024f)
        };
        using var target = new GpuTexture(
            window.Context,
            64,
            1024,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Rectangular path-atlas render target");
        visual.Context.DrawPath(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            PrimitivePathGeometry.CreateRoundedRectangle(
                12f,
                40f,
                24f,
                900f,
                3f,
                3f));

        window.Compositor.RenderScene(visual, 64, 1024, target.ViewPtr);

        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasWidth);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasHeight);
        Assert.Equal(
            (ulong)PathAtlas.DefaultInitialAtlasSize *
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.PersistentTextureBytes);
        byte[] pixels = target.ReadPixels();
        int center = (512 * 64 + 24) * 4;
        Assert.True(pixels[center] > 200);
        Assert.True(pixels[center + 3] > 200);

        window.Compositor.RenderScene(visual, 64, 1024, target.ViewPtr);
        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasWidth);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasHeight);
    }

    [Fact]
    public unsafe void WideCanonicalRoundedPathBypassesAtlas()
    {
        using var window = new HeadlessWindow(
            3100,
            64,
            CompositorOptions.Default);
        var visual = new DrawingVisual
        {
            Size = new Vector2(3100f, 64f)
        };
        using var target = new GpuTexture(
            window.Context,
            3100,
            64,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Wide path-atlas render target");
        visual.Context.DrawPath(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            PrimitivePathGeometry.CreateRoundedRectangle(
                40f,
                16f,
                3000f,
                24f,
                3f,
                3f));

        window.Compositor.RenderScene(visual, 3100, 64, target.ViewPtr);

        Assert.Equal(0, window.Compositor.PathAtlas.CachedPathCount);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasWidth);
        Assert.Equal(
            PathAtlas.DefaultInitialAtlasSize,
            window.Compositor.PathAtlas.AtlasHeight);
        Assert.False(window.Compositor.PathAtlas.CapacityExceeded);
        byte[] pixels = target.ReadPixels();
        int center = (28 * 3100 + 1500) * 4;
        Assert.True(pixels[center] > 200);
        Assert.True(pixels[center + 3] > 200);
    }

    private static DrawingVisual CreatePathAtlasPressureDrawingVisual(int pathCount, int variant)
    {
        var visual = new DrawingVisual { Size = new Vector2(640f, 64f) };
        var brush = new SolidColorBrush(Vector4.One);
        for (var pathIndex = 0; pathIndex < pathCount; pathIndex++)
        {
            var variantOffset = variant * 0.25f;
            var path = CreatePathAtlasPressurePath(
                8f + pathIndex % 4 + variantOffset,
                8f + pathIndex / 4 + variantOffset);
            visual.Context.DrawPath(
                brush,
                null,
                path,
                Matrix4x4.CreateTranslation(pathIndex * 24f + 4f, 24f, 0f));
        }

        return visual;
    }

    private static PathGeometry CreatePathAtlasPressurePath(float width, float height)
    {
        var path = new PathGeometry();
        var figure = new PathFigure(Vector2.Zero, isClosed: true);
        figure.Segments.Add(new LineSegment(new Vector2(width, 0f)));
        figure.Segments.Add(new LineSegment(new Vector2(width, height - 2f)));
        figure.Segments.Add(new LineSegment(new Vector2(width * 0.5f, height)));
        figure.Segments.Add(new LineSegment(new Vector2(0f, height - 1f)));
        path.Figures.Add(figure);
        return path;
    }

    [Fact]
    public void AcisSolidPipelineUsesAlreadyComposedTransformOnce()
    {
        var compositor = CreateUninitializedCompositorForExtensionCompile();
        var pipeline = new AcisSolidExtensionPipeline();
        var modelTransform = Matrix4x4.CreateTranslation(10f, 0f, 0f);
        var parentTransform = Matrix4x4.CreateScale(2f, 3f, 1f);
        var composedTransform = modelTransform * parentTransform;
        var oldDoubleAppliedTransform = modelTransform * composedTransform;
        var brush = new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f));
        var cmd = new RenderCommand
        {
            Type = RenderCommandType.DrawExtension,
            ExtensionId = CompositorBuiltInExtensions.AcisSolid,
            Pen = new Pen(brush, 2f),
            Edges3D =
            [
                new Line3D(new Vector3(0f, 0f, 0f), new Vector3(5f, 0f, 0f))
            ],
            Transform = modelTransform
        };

        pipeline.Compile(compositor, provider: null, composedTransform, ref cmd);

        var records = GetPrivateField<List<GpuAcisRecord>>(pipeline, "_dynamicRecords");
        var record = Assert.Single(records);
        Assert.Equal(composedTransform, record.Transform);
        Assert.NotEqual(oldDoubleAppliedTransform, record.Transform);
    }

    [Fact]
    public void ResizeAfterExternalPathAtlasDisposeDoesNotSubmitDestroyedTexture()
    {
        using var window = new HeadlessWindow(1280, 800);
        using (var atlas = new PathAtlas(window.Context, atlasSize: 256))
        {
            var combined = new PathGeometry
            {
                IsCombined = true,
                Op = 2,
                PathA = PrimitivePathGeometry.CreateRectangle(10f, 15f, 20f, 10f),
                PathB = PrimitivePathGeometry.CreateRectangle(40f, 35f, 20f, 5f)
            };

            atlas.GetOrCreatePath(combined, scale: 2f);
        }

        window.Resize(96, 48);
        window.Content = new OpacityMaskUnderClearBlendVisual();

        try
        {
            window.Render();
        }
        finally
        {
            window.Content = null;
        }
    }

    [Theory]
    [InlineData(GdiInterpolationMode.NearestNeighbor, TextureSamplingMode.Nearest)]
    [InlineData(GdiInterpolationMode.Bicubic, TextureSamplingMode.Cubic)]
    [InlineData(GdiInterpolationMode.HighQualityBicubic, TextureSamplingMode.Cubic)]
    [InlineData(GdiInterpolationMode.Default, TextureSamplingMode.Linear)]
    [InlineData(GdiInterpolationMode.Low, TextureSamplingMode.Linear)]
    [InlineData(GdiInterpolationMode.High, TextureSamplingMode.Linear)]
    [InlineData(GdiInterpolationMode.Bilinear, TextureSamplingMode.Linear)]
    [InlineData(GdiInterpolationMode.HighQualityBilinear, TextureSamplingMode.Linear)]
    public void GdiDrawImageMapsInterpolationModeToTextureSampling(
        GdiInterpolationMode interpolationMode,
        TextureSamplingMode expectedSamplingMode)
    {
        var previous = WgpuContext.Current;
        var window = HeadlessWindow.Shared;

        try
        {
            WgpuContext.Current = window.Context;
            using var destination = new GdiBitmap(4, 4);
            using var source = new GdiBitmap(2, 2);
            using var graphics = GdiGraphics.FromImage(destination);

            graphics.InterpolationMode = interpolationMode;
            graphics.DrawImage(source, new GdiRectangle(0, 0, 4, 4));

            var command = Assert.Single(graphics.DrawingContext.Commands);
            Assert.Equal(RenderCommandType.DrawTexture, command.Type);
            Assert.Equal(expectedSamplingMode, command.TextureSamplingMode);
        }
        finally
        {
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void ShimGpuProvidersPreferCurrentContextOverFirstActiveContext()
    {
        var previous = WgpuContext.Current;
        using var firstActiveContext = new WgpuContext();
        firstActiveContext.Initialize(null);
        using var currentContext = new WgpuContext();
        currentContext.Initialize(null);
        WpfWriteableBitmap? wpfBitmap = null;

        try
        {
            WgpuContext.Current = currentContext;

            using var gdiBitmap = new GdiBitmap(1, 1);
            wpfBitmap = new WpfWriteableBitmap(
                1,
                1,
                96d,
                96d,
                WpfPixelFormats.Pbgra32,
                palette: null);

            Assert.Same(currentContext, gdiBitmap.GpuTexture.Context);
            Assert.Same(currentContext, wpfBitmap.GpuTexture.Context);
            Assert.NotSame(firstActiveContext, gdiBitmap.GpuTexture.Context);
            Assert.NotSame(firstActiveContext, wpfBitmap.GpuTexture.Context);
        }
        finally
        {
            wpfBitmap?.GpuTexture.Dispose();
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void SkShaderSingleStopGradientsUseFiniteZeroOffset()
    {
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0f, 0f),
            new SKPoint(10f, 0f),
            [new SKColor(255, 0, 0, 255)],
            colorPos: null,
            SKShaderTileMode.Clamp);

        var brush = Assert.IsType<LinearGradientBrush>(shader.ToBrush());
        var stop = Assert.Single(brush.Stops);

        Assert.Equal(0f, stop.Offset);
        Assert.True(float.IsFinite(stop.Offset));
    }

    [Fact]
    public void SkPaintShaderBrushesApplyPaintAlphaToFillAndStroke()
    {
        using var shader = SKShader.CreateLinearGradient(
            new SKPoint(0f, 0f),
            new SKPoint(10f, 0f),
            [SKColors.Red, SKColors.Blue],
            colorPos: null,
            SKShaderTileMode.Clamp);

        using var fillPaint = new SKPaint
        {
            Style = SKPaintStyle.Fill,
            Shader = shader,
            Color = new SKColor(255, 255, 255, 128)
        };

        var fillBrush = Assert.IsType<LinearGradientBrush>(fillPaint.ToBrush());
        Assert.Equal(128f / 255f, fillBrush.Opacity, precision: 6);

        using var strokePaint = new SKPaint
        {
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 3f,
            Shader = shader,
            Color = new SKColor(255, 255, 255, 64)
        };

        var pen = strokePaint.ToPen();
        Assert.NotNull(pen);
        var strokeBrush = Assert.IsType<LinearGradientBrush>(pen.Brush);
        Assert.Equal(64f / 255f, strokeBrush.Opacity, precision: 6);
    }

    [Fact]
    public void ShaderToyAcceptsConstIntegerArraySizes()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            const int KernelSize = 2 + 1;

            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                const int LocalSize = KernelSize;
                float weights[LocalSize];
                weights[0] = 0.25;
                weights[1] = 0.5;
                weights[2] = 0.25;
                fragColor = vec4(weights[0] + weights[1] + weights[2], 0.0, 0.0, 1.0);
            }
            """);

        Assert.Contains("var<private> KernelSize: i32;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("var LocalSize: i32 = KernelSize;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("var weights: array<f32, 3>;", wgsl, System.StringComparison.Ordinal);
        Assert.DoesNotContain("var weights: f32;", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyForLoopPreservesMultiDeclarationInitializers()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                int sum = 0;
                for (int i = 0, j = 1; i < 4; i++)
                {
                    sum += i + j;
                }
                fragColor = vec4(float(sum));
            }
            """);

        Assert.Contains("var i: i32 = 0;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("var j: i32 = 1;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("for (; (i < 4); i = i + 1) {", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyForLoopLowersCommaSeparatedUpdates()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                int sum = 0;
                for (int i = 0, j = 0; i < 4; i++, j++)
                {
                    if (i == 2)
                    {
                        continue;
                    }
                    sum += i + j;
                }
                fragColor = vec4(float(sum));
            }
            """);

        Assert.Contains("loop {", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("if (!((i < 4))) { break; }", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("continuing {", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("i = i + 1;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("j = j + 1;", wgsl, System.StringComparison.Ordinal);
        Assert.DoesNotContain("i++, j++", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyForLoopLowersCommaSeparatedInitializerExpressions()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                int sum = 0;
                int i = 0;
                int j = 0;
                for (i = 0, j = 1; i < 4; i++, j++)
                {
                    sum += i + j;
                }
                fragColor = vec4(float(sum));
            }
            """);

        Assert.Contains("i = 0;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("j = 1;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("loop {", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("if (!((i < 4))) { break; }", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("i = i + 1;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("j = j + 1;", wgsl, System.StringComparison.Ordinal);
        Assert.DoesNotContain("i = 0, j = 1", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyModBroadcastsScalarFirstVectorDivisor()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                vec2 wrapped = mod(1.0, fragCoord.xy);
                fragColor = vec4(wrapped, 0.0, 1.0);
            }
            """);

        Assert.Contains("fn wgsl_mod_fv2(x: f32, y: vec2<f32>) -> vec2<f32>", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("wgsl_mod_fv2(1.0", wgsl, System.StringComparison.Ordinal);
        Assert.DoesNotContain("wgsl_mod_ff(1.0", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyModVectorResultBroadcastsScalarAddition()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                vec2 wrapped = mod(fragCoord.xy, 1.0) + 1.0;
                fragColor = vec4(wrapped, 0.0, 1.0);
            }
            """);

        Assert.Contains("wgsl_mod_v2f(fragCoord.xy, 1.0)", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("wgsl_mod_v2f(fragCoord.xy, 1.0) + vec2<f32>(1.0)", wgsl, System.StringComparison.Ordinal);
        Assert.DoesNotContain("wgsl_mod_v2f(fragCoord.xy, 1.0) + 1.0", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void GpuPictureRecorderEndRecordingTransfersRetainedResourceLeases()
    {
        var recorder = new GpuPictureRecorder();
        var context = recorder.BeginRecording(new Rect(0f, 0f, 16f, 16f));
        var resource = new CountingDisposable();
        context.RetainResource(resource);

        using var picture = recorder.EndRecording();

        Assert.Equal(0, context.RetainedResourceCount);
        Assert.Equal(1, picture.RetainedResourceCount);
        Assert.Equal(0, resource.DisposeCount);

        picture.Dispose();

        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public void GpuPictureRecorderFlattensSingleIdentityPicture()
    {
        var childRecorder = new GpuPictureRecorder();
        DrawingContext childContext = childRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        childContext.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            null,
            new Rect(0f, 0f, 16f, 16f));
        using GpuPicture child = childRecorder.EndRecording();

        var parentRecorder = new GpuPictureRecorder();
        DrawingContext parentContext = parentRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        parentContext.DrawPicture(child);
        using GpuPicture parent = parentRecorder.EndRecording();

        Assert.Equal(child.CommandCount, parent.CommandCount);
        Assert.Equal(RenderCommandType.DrawRect, parent.GetCommand(0).Type);
        Assert.True(parent.SharesRetainedCommandStorageWith(child));
    }

    [Fact]
    public void FlattenedIdentityPicturePreservesRetainedResourceLifetime()
    {
        var resource = new CountingDisposable();
        var childRecorder = new GpuPictureRecorder();
        DrawingContext childContext = childRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        childContext.RetainResource(resource);
        childContext.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            null,
            new Rect(0f, 0f, 16f, 16f));
        GpuPicture child = childRecorder.EndRecording();

        var parentRecorder = new GpuPictureRecorder();
        DrawingContext parentContext = parentRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        parentContext.DrawPicture(child);
        GpuPicture parent = parentRecorder.EndRecording();

        Assert.Equal(1, parent.RetainedResourceCount);
        child.Dispose();
        Assert.True(parent.SharesRetainedCommandStorageWith(child));
        Assert.Equal(0, resource.DisposeCount);
        parent.Dispose();
        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public void GpuPictureRecorderPreservesAdditionalParentResource()
    {
        var childRecorder = new GpuPictureRecorder();
        DrawingContext childContext = childRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        childContext.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            null,
            new Rect(0f, 0f, 16f, 16f));
        using GpuPicture child = childRecorder.EndRecording();

        var resource = new CountingDisposable();
        var parentRecorder = new GpuPictureRecorder();
        DrawingContext parentContext = parentRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        parentContext.RetainResource(resource);
        parentContext.DrawPicture(child);
        GpuPicture parent = parentRecorder.EndRecording();

        Assert.Equal(1, parent.CommandCount);
        Assert.Equal(
            RenderCommandType.DrawPicture,
            parent.GetCommand(0).Type);
        Assert.False(parent.SharesRetainedCommandStorageWith(child));
        parent.Dispose();
        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public void GpuPictureRecorderPreservesTransformedPictureWrapper()
    {
        var resource = new CountingDisposable();
        var childRecorder = new GpuPictureRecorder();
        DrawingContext childContext = childRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        childContext.RetainResource(resource);
        childContext.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            null,
            new Rect(0f, 0f, 16f, 16f));
        GpuPicture child = childRecorder.EndRecording();

        Matrix4x4 transform = Matrix4x4.CreateTranslation(4f, 6f, 0f);
        var parentRecorder = new GpuPictureRecorder();
        DrawingContext parentContext = parentRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        parentContext.DrawPictureTransformed(child, transform);
        GpuPicture parent = parentRecorder.EndRecording();

        Assert.Equal(1, parent.CommandCount);
        RenderCommand command = parent.GetCommand(0);
        Assert.Equal(RenderCommandType.DrawPicture, command.Type);
        Assert.Equal(transform, command.Transform);
        Assert.False(parent.SharesRetainedCommandStorageWith(child));
        GpuPicture parentClone = parent.Clone();
        child.Dispose();
        Assert.Equal(0, resource.DisposeCount);
        Assert.Throws<ObjectDisposedException>(() => child.Clone());
        parent.Dispose();
        Assert.Equal(0, resource.DisposeCount);
        parentClone.Dispose();
        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public void PictureOpacityMaskRetainsNestedPictureResources()
    {
        var resource = new CountingDisposable();
        var maskRecorder = new GpuPictureRecorder();
        DrawingContext maskContext = maskRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        maskContext.RetainResource(resource);
        GpuPicture maskPicture = maskRecorder.EndRecording();

        var parentRecorder = new GpuPictureRecorder();
        DrawingContext parentContext = parentRecorder.BeginRecording(
            new Rect(0f, 0f, 16f, 16f));
        parentContext.PushOpacityMask(
            maskPicture,
            new Rect(0f, 0f, 16f, 16f));
        parentContext.PopOpacityMask();
        GpuPicture parentPicture = parentRecorder.EndRecording();

        Assert.Equal(1, maskPicture.RetainedResourceCount);
        Assert.Equal(2, parentPicture.RetainedResourceCount);
        maskPicture.Dispose();
        Assert.Equal(0, resource.DisposeCount);
        parentPicture.Dispose();
        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public void PooledDrawingContextMovesRetainedResourcesThroughFrameSubmission()
    {
        var context = new DrawingContext();
        var resource = new CountingDisposable();
        var frameResources =
            new List<RetainedResourceLease>();
        context.RetainResource(resource);

        context.MoveRetainedResourcesTo(frameResources);
        context.Clear();

        Assert.Equal(0, context.RetainedResourceCount);
        Assert.Single(frameResources);
        Assert.Equal(0, resource.DisposeCount);

        frameResources[0].Dispose();
        frameResources.Clear();

        Assert.Equal(1, resource.DisposeCount);
    }

    [Fact]
    public void ShaderToyAcceptsBitwiseCompoundAssignments()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                uint x = uint(fragCoord.x);
                uint mask = 0xffffffffu;
                x ^= x >> 16u;
                mask &= x;
                x |= mask << 1u;
                x %= 17u;
                fragColor = vec4(float(x & 255u));
            }
            """);

        Assert.Contains("x ^= (x >> 16u);", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("mask &= x;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("x |= (mask << 1u);", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("x %= 17u;", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyParsesOverflowingHexLiteralAsUnsigned()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                uint x = uint(fragCoord.x);
                uint mask = 0xffffffff;
                x &= mask;
                fragColor = vec4(float(x & 255u));
            }
            """);

        Assert.Contains("var mask: u32 = 4294967295u;", wgsl, System.StringComparison.Ordinal);
        Assert.Contains("x &= mask;", wgsl, System.StringComparison.Ordinal);
        Assert.DoesNotContain("var mask: u32 = -1", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyShiftOperatorsBindBeforeRelationalOperators()
    {
        var wgsl = ShaderToyTranspiler.Translate(
            """
            void mainImage(out vec4 fragColor, in vec2 fragCoord)
            {
                uint x = uint(fragCoord.x);
                bool folded = 1u < x >> 1u;
                fragColor = folded ? vec4(0.0, 1.0, 0.0, 1.0) : vec4(1.0, 0.0, 0.0, 1.0);
            }
            """);

        Assert.Contains("var folded: bool = (1u < (x >> 1u));", wgsl, System.StringComparison.Ordinal);
        Assert.DoesNotContain("((1u < x) >> 1u)", wgsl, System.StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderToyIFrameUniformUsesIntegerAbi()
    {
        var header = typeof(ShaderToyExtensionPipeline).GetField(
                "VertexAndHeaderShader",
                BindingFlags.Static | BindingFlags.NonPublic)
            ?.GetValue(null) as string
            ?? throw new System.InvalidOperationException("Expected ShaderToy WGSL header.");

        Assert.Contains("iFrame: i32", header, System.StringComparison.Ordinal);
        Assert.DoesNotContain("iFrame: f32", header, System.StringComparison.Ordinal);
        Assert.Equal(typeof(int), typeof(ShaderToyUniforms).GetField(nameof(ShaderToyUniforms.Frame))?.FieldType);
        Assert.Equal(20, Marshal.OffsetOf<ShaderToyUniforms>(nameof(ShaderToyUniforms.Frame)).ToInt32());
        Assert.Equal(64, Marshal.SizeOf<ShaderToyUniforms>());
    }

    [Fact]
    public void ShaderToyCacheKeysIncludeStableSourceHash()
    {
        var sourceKeyMethod = typeof(ShaderToyExtensionPipeline).GetMethod(
            "GetStableShaderSourceKey",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Expected ShaderToy source key helper.");
        var shaderKeyMethod = typeof(ShaderToyExtensionPipeline).GetMethod(
            "GetShaderKey",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Expected ShaderToy shader key helper.");
        var pipelineKeyMethod = typeof(ShaderToyExtensionPipeline).GetMethod(
            "GetPipelineKey",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException("Expected ShaderToy pipeline key helper.");

        var firstSourceKey = Assert.IsType<string>(sourceKeyMethod.Invoke(null, ["return vec4<f32>(1.0);"]));
        var secondSourceKey = Assert.IsType<string>(sourceKeyMethod.Invoke(null, ["return vec4<f32>(0.0);"]));
        var firstShaderKey = Assert.IsType<string>(shaderKeyMethod.Invoke(
            null,
            ["chart", firstSourceKey, GpuTextureAlphaMode.Straight]));
        var secondShaderKey = Assert.IsType<string>(shaderKeyMethod.Invoke(
            null,
            ["chart", secondSourceKey, GpuTextureAlphaMode.Straight]));
        var firstPipelineKey = Assert.IsType<string>(pipelineKeyMethod.Invoke(
            null,
            ["chart", firstSourceKey, false, GpuBlendMode.SrcOver, GpuTextureAlphaMode.Straight]));
        var secondPipelineKey = Assert.IsType<string>(pipelineKeyMethod.Invoke(
            null,
            ["chart", secondSourceKey, false, GpuBlendMode.SrcOver, GpuTextureAlphaMode.Straight]));

        Assert.NotEqual(firstSourceKey, secondSourceKey);
        Assert.NotEqual(firstShaderKey, secondShaderKey);
        Assert.NotEqual(firstPipelineKey, secondPipelineKey);
        Assert.Contains(firstSourceKey, firstShaderKey, StringComparison.Ordinal);
        Assert.Contains(firstSourceKey, firstPipelineKey, StringComparison.Ordinal);
    }

    [Fact]
    public void GdiBitmapDeferredFlushUsesConsumptionContextWhenAmbientContextChanges()
    {
        var previous = WgpuContext.Current;
        using var bitmapContext = new WgpuContext();
        bitmapContext.Initialize(null);
        using var ambientContext = new WgpuContext();
        ambientContext.Initialize(null);

        try
        {
            WgpuContext.Current = bitmapContext;
            using var bitmap = new GdiBitmap(4, 4);
            using (var graphics = GdiGraphics.FromImage(bitmap))
            {
                graphics.Clear(System.Drawing.Color.Red);
            }

            WgpuContext.Current = ambientContext;
            bitmap.Flush();

            Assert.Same(ambientContext, bitmap.GpuTexture.Context);
        }
        finally
        {
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void GdiDrawImageMigratesPortableCpuBitmapIntoTargetContext()
    {
        var previous = WgpuContext.Current;
        using var sourceContext = new WgpuContext();
        sourceContext.Initialize(null);
        using var targetContext = new WgpuContext();
        targetContext.Initialize(null);

        try
        {
            WgpuContext.Current = sourceContext;
            using var source = new GdiBitmap(1, 1);
            source.SetPixel(0, 0, System.Drawing.Color.Red);
            var originalSourceTexture = source.GpuTexture;
            Assert.Same(sourceContext, originalSourceTexture.Context);

            WgpuContext.Current = targetContext;
            using var target = new GdiBitmap(2, 2);
            using var graphics = GdiGraphics.FromImage(target);

            graphics.DrawImage(source, new GdiRectangle(0, 0, 1, 1));

            var command = Assert.Single(graphics.DrawingContext.Commands);
            Assert.Same(targetContext, command.Texture!.Context);
            Assert.NotSame(originalSourceTexture, command.Texture);
            Assert.True(originalSourceTexture.IsDisposed);
            Assert.Equal(System.Drawing.Color.Red.ToArgb(), target.GetPixel(0, 0).ToArgb());
        }
        finally
        {
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void GdiBitmapFlushClearsRecordedResourcesWhenRenderFails()
    {
        var previous = WgpuContext.Current;
        using var context = new WgpuContext();
        context.Initialize(null);

        try
        {
            WgpuContext.Current = context;
            using var source = new GdiBitmap(1, 1);
            using var target = new GdiBitmap(2, 2);
            using var graphics = GdiGraphics.FromImage(target);
            graphics.DrawImage(source, new GdiRectangle(0, 0, 1, 1));

            var retainedTexture = Assert.Single(
                target.RecordedContext.Commands,
                static command => command.Texture != null).Texture!;
            Assert.Same(source.GpuTexture, retainedTexture);
            Assert.Equal(1, target.RecordedContext.RetainedResourceCount);

            var compositor = GetGdiBitmapCompositor(target);
            compositor.RegisterExtension(9907, new ThrowingCompileExtension("Synthetic GDI bitmap flush failure."));
            target.RecordedContext.DrawExtension(9907);

            var retainedTextureDisposed = false;
            void OnTextureDisposed(ulong id)
            {
                if (id == retainedTexture.Id)
                {
                    retainedTextureDisposed = true;
                }
            }

            GpuTexture.OnDisposedWithId += OnTextureDisposed;
            try
            {
                var exception = Assert.Throws<System.InvalidOperationException>(() => target.Flush());
                Assert.Contains("Synthetic GDI bitmap flush failure", exception.Message, System.StringComparison.Ordinal);
            }
            finally
            {
                GpuTexture.OnDisposedWithId -= OnTextureDisposed;
            }

            Assert.Empty(target.RecordedContext.Commands);
            Assert.Equal(0, target.RecordedContext.RetainedResourceCount);
            Assert.False(retainedTextureDisposed);
            Assert.False(retainedTexture.IsDisposed);
        }
        finally
        {
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void GdiBitmapDisposeReleasesBackingTextureWhenFlushFails()
    {
        var previous = WgpuContext.Current;
        using var context = new WgpuContext();
        context.Initialize(null);
        GdiBitmap? target = null;

        try
        {
            WgpuContext.Current = context;
            using var source = new GdiBitmap(1, 1);
            target = new GdiBitmap(2, 2);
            using var graphics = GdiGraphics.FromImage(target);
            graphics.DrawImage(source, new GdiRectangle(0, 0, 1, 1));

            var backingTexture = target.GpuTexture;
            var compositor = GetGdiBitmapCompositor(target);
            compositor.RegisterExtension(9908, new ThrowingCompileExtension("Synthetic GDI bitmap dispose failure."));
            target.RecordedContext.DrawExtension(9908);

            var backingTextureDisposed = false;
            void OnTextureDisposed(ulong id)
            {
                if (id == backingTexture.Id)
                {
                    backingTextureDisposed = true;
                }
            }

            GpuTexture.OnDisposedWithId += OnTextureDisposed;
            try
            {
                var exception = Assert.Throws<System.InvalidOperationException>(() => target.Dispose());
                Assert.Contains("Synthetic GDI bitmap dispose failure", exception.Message, System.StringComparison.Ordinal);

                Assert.True(backingTextureDisposed);
                Assert.True(backingTexture.IsDisposed);
                Assert.Empty(target.RecordedContext.Commands);
                Assert.Equal(0, target.RecordedContext.RetainedResourceCount);
            }
            finally
            {
                GpuTexture.OnDisposedWithId -= OnTextureDisposed;
            }
        }
        finally
        {
            target?.Dispose();
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void GdiBitmapFinalizerPathDoesNotDisposeBackingTexture()
    {
        var previous = WgpuContext.Current;
        using var context = new WgpuContext();
        context.Initialize(null);

        try
        {
            WgpuContext.Current = context;
            var bitmap = new GdiBitmap(1, 1);
            var backingTexture = bitmap.GpuTexture;

            var backingTextureDisposed = false;
            void OnTextureDisposed(ulong id)
            {
                if (id == backingTexture.Id)
                {
                    backingTextureDisposed = true;
                }
            }

            GpuTexture.OnDisposedWithId += OnTextureDisposed;
            try
            {
                InvokeGdiBitmapDispose(bitmap, disposing: false);
                GC.SuppressFinalize(bitmap);

                Assert.False(backingTextureDisposed);
                Assert.False(backingTexture.IsDisposed);
            }
            finally
            {
                GpuTexture.OnDisposedWithId -= OnTextureDisposed;
                if (!backingTexture.IsDisposed)
                {
                    backingTexture.Dispose();
                }
            }
        }
        finally
        {
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void WpfDrawImageRejectsCrossContextBitmapSourcesBeforeRecording()
    {
        var previous = WgpuContext.Current;
        using var sourceContext = new WgpuContext();
        sourceContext.Initialize(null);
        using var targetContext = new WgpuContext();
        targetContext.Initialize(null);
        WpfWriteableBitmap? bitmap = null;

        try
        {
            WgpuContext.Current = sourceContext;
            bitmap = new WpfWriteableBitmap(
                1,
                1,
                96d,
                96d,
                WpfPixelFormats.Pbgra32,
                palette: null);

            WgpuContext.Current = targetContext;
            var nativeContext = new DrawingContext();
            using var drawingContext = new WpfDrawingContext(nativeContext);

            var exception = Assert.Throws<System.InvalidOperationException>(
                () => drawingContext.DrawImage(bitmap, new WpfRect(0, 0, 1, 1)));
            Assert.Contains("different WebGPU context", exception.Message, System.StringComparison.Ordinal);
            Assert.Empty(nativeContext.Commands);
        }
        finally
        {
            bitmap?.GpuTexture.Dispose();
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void WpfShaderEffectRejectsCrossContextSamplerTexturesBeforeBinding()
    {
        using var sourceContext = new WgpuContext();
        sourceContext.Initialize(null);
        using var window = new HeadlessWindow(16, 16);
        using var source = new GpuTexture(
            sourceContext,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Cross-context WPF Shader Effect Source");
        source.WritePixels(new byte[] { 255, 0, 0, 255 });

        var effect = new WpfShaderEffectParams
        {
            Texture = source,
            Rect = new Rect(0f, 0f, 16f, 16f),
            ShaderKey = $"review_wpf_shader_effect_cross_context_{System.Guid.NewGuid():N}"
        };
        window.Content = new WpfShaderEffectDisposalVisual(effect);

        try
        {
            window.Render();

            Assert.False(effect.IsFailed);
            Assert.StartsWith(
                "WPF shader effect sampler texture belongs to a different WebGPU context",
                effect.LastError,
                System.StringComparison.Ordinal);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void ImageEffectRejectsCrossContextTexturesBeforeBinding()
    {
        using var sourceContext = new WgpuContext();
        sourceContext.Initialize(null);
        using var window = new HeadlessWindow(16, 16);
        using var source = new GpuTexture(
            sourceContext,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Cross-context Image Effect Source");
        source.WritePixels(new byte[] { 255, 0, 0, 255 });

        var effect = new ImageEffectParams
        {
            Texture = source,
            Rect = new Rect(0f, 0f, 16f, 16f),
            BlurSigma = 1f
        };
        window.Content = new ImageEffectParamsVisual(effect);

        try
        {
            window.Render();

            Assert.StartsWith(
                "Image effect texture belongs to a different WebGPU context",
                effect.LastError,
                System.StringComparison.Ordinal);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RenderSceneSkipsTextureCommandsFromForeignContext()
    {
        using var sourceContext = new WgpuContext();
        sourceContext.Initialize(null);
        using var window = new HeadlessWindow(16, 16);
        using var source = new GpuTexture(
            sourceContext,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Foreign Context Texture Command Source");
        source.WritePixels(new byte[] { 255, 0, 0, 255 });
        window.Content = new TextureCacheVisual(source);

        try
        {
            window.Render();

            var textureBindGroups = GetPersistentTextureBindGroups(window.Compositor);
            Assert.DoesNotContain(textureBindGroups.Keys, key => key.TextureId == source.Id);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RenderOffscreenRestoresCompositorStateWhenCompilationFails()
    {
        using var window = new HeadlessWindow(32, 32);
        using var target = new GpuTexture(
            window.Context,
            16,
            16,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Failing Offscreen Restore Target");
        var beforeWidth = GetCompositorField<uint>(window.Compositor, "_currentWidth");
        var beforeHeight = GetCompositorField<uint>(window.Compositor, "_currentHeight");
        var beforeDpiScale = window.Compositor.CurrentDpiScale;
        var beforeProjection = GetCompositorField<Matrix4x4>(window.Compositor, "_currentProjection");

        var exception = Assert.Throws<System.InvalidOperationException>(
            () => window.Compositor.RenderOffscreen(
                new ThrowingRenderVisual(),
                width: 16,
                height: 16,
                targetTexture: target,
                padding: 0f,
                dpiScale: 2f));

        Assert.Equal("Synthetic offscreen render failure.", exception.Message);
        Assert.Equal(beforeWidth, GetCompositorField<uint>(window.Compositor, "_currentWidth"));
        Assert.Equal(beforeHeight, GetCompositorField<uint>(window.Compositor, "_currentHeight"));
        Assert.Equal(beforeDpiScale, window.Compositor.CurrentDpiScale);
        Assert.Equal(beforeProjection, GetCompositorField<Matrix4x4>(window.Compositor, "_currentProjection"));
    }

    // Draws color bitmap glyphs 20 pixels apart, eight to a row, and counts those whose own colour reached the target.
    private static unsafe int DrawnColorBitmapGlyphs(Compositor compositor, GpuTexture target, TtfFont font, params ushort[] glyphs)
    {
        const int cell = 20, columns = 8;
        const float fontSize = 16f;
        var positions = new Vector2[glyphs.Length];
        for (int index = 0; index < glyphs.Length; index++)
            positions[index] = new Vector2(index % columns * cell + 2f, index / columns * cell + cell - 2f);
        var visual = new DrawingVisual();
        visual.Context.DrawGlyphRun(glyphs, positions, font, fontSize, new SolidColorBrush(Vector4.One), Vector2.Zero);
        compositor.RenderScene(visual, target.Width, target.Height, target.ViewPtr);
        byte[] pixels = target.ReadPixels();
        int drawn = 0;
        for (int index = 0; index < glyphs.Length; index++)
        {
            SKColor expected = SfntFontFaceTests.ColorBitmapFontColor(glyphs[index]);
            int matching = 0;
            for (int y = index / columns * cell; y < (index / columns + 1) * cell; y++)
            for (int x = index % columns * cell; x < (index % columns + 1) * cell; x++)
            {
                int at = (int)((y * target.Width + x) * 4);
                if (Math.Abs(pixels[at] - expected.Red) <= 3 && Math.Abs(pixels[at + 1] - expected.Green) <= 3 &&
                    Math.Abs(pixels[at + 2] - expected.Blue) <= 3 && pixels[at + 3] == 255)
                    matching++;
            }
            if (matching >= 100) drawn++;
        }
        return drawn;
    }

    [Fact]
    public unsafe void CompositorDrawsEveryColorBitmapGlyphOfALine()
    {
        TtfFont font = SfntFontFaceTests.BuildColorBitmapFont(40);
        using var window = new HeadlessWindow(160, 100);
        using var target = new GpuTexture(window.Context, 160, 100, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Color Glyph Line Target");
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm);
        var glyphs = new ushort[40];
        for (int index = 0; index < glyphs.Length; index++) glyphs[index] = (ushort)(index + 1);

        Assert.Equal(40, DrawnColorBitmapGlyphs(compositor, target, font, glyphs));
        Assert.Equal(40, DrawnColorBitmapGlyphs(compositor, target, font, glyphs));
    }

    [Fact]
    public unsafe void CompositorDrawsAColorBitmapGlyphThatTakesTheRegionOfAnEarlierOne()
    {
        TtfFont font = SfntFontFaceTests.BuildColorBitmapFont(3);
        using var window = new HeadlessWindow(160, 100);
        using var target = new GpuTexture(window.Context, 160, 100, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "Color Glyph Reuse Target");
        // A color atlas with room for one bitmap.
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm,
            new CompositorOptions { ColorGlyphAtlasSize = 256 });

        Assert.Equal(1, DrawnColorBitmapGlyphs(compositor, target, font, 1));
        Assert.Equal(1, DrawnColorBitmapGlyphs(compositor, target, font, 2));
        Assert.Equal(1, DrawnColorBitmapGlyphs(compositor, target, font, 3));
        Assert.Equal(1, DrawnColorBitmapGlyphs(compositor, target, font, 1));
        // Two in one frame: one is drawn, and it is still drawn when the frame repeats.
        Assert.Equal(1, DrawnColorBitmapGlyphs(compositor, target, font, 1, 2));
        Assert.Equal(1, DrawnColorBitmapGlyphs(compositor, target, font, 1, 2));
        Assert.Equal(1, DrawnColorBitmapGlyphs(compositor, target, font, 3));
    }

    [Fact]
    public void DrawGlyphRunFlushesActualTextCountBeforeColorLayerPaths()
    {
        var font = new TtfFont(BuildColorLayerFont());
        Assert.True(font.HasColorGlyphs);
        Assert.False(font.HasBitmapGlyphs);
        var window = HeadlessWindow.Shared;
        window.Resize(96, 48);
        window.Content = new MixedColorGlyphRunVisual(font);

        try
        {
            window.Render();

            AssertMixedColorGlyphDrawCalls(window.Compositor);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void DrawTextFlushesActualTextCountBeforeColorLayerPaths()
    {
        var font = new TtfFont(BuildColorLayerFont());
        var window = HeadlessWindow.Shared;
        window.Resize(96, 48);
        window.Content = new MixedColorTextVisual(font);

        try
        {
            window.Render();

            AssertMixedColorGlyphDrawCalls(window.Compositor);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void GlyphAtlasDoesNotTreatMissingGlyphIdAsWhitespace()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        Assert.False(font.HasColorGlyphs);
        var layout = new TextLayout("A", font, 24f);
        Assert.Equal(font.GetGlyphIndex('A'), Assert.Single(layout.Glyphs).GlyphIndex);
        GlyphAtlas atlas = HeadlessWindow.Shared.Compositor.Atlas;

        GlyphInfo tab = atlas.GetOrCreateGlyph(font, '\t', 24f);
        GlyphInfo missing = atlas.GetOrCreateGlyph(font, 0x2603u, 24f);

        Assert.Equal(0u, tab.Width);
        Assert.Equal(0u, tab.Height);
        Assert.True(missing.Width > 0, "Expected missing-glyph ID 0 to keep its outline width.");
        Assert.True(missing.Height > 0, "Expected missing-glyph ID 0 to keep its outline height.");
    }

    [Fact]
    public void GlyphAtlasCapacityExhaustionPreservesExistingCoordinates()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var atlas = new GlyphAtlas(HeadlessWindow.Shared.Context, atlasSize: 64);
        GlyphInfo first = atlas.GetOrCreateGlyph(font, 'A', 8f, subpixelX: 0);
        ulong generation = atlas.Generation;

        for (int size = 9; size <= 40 && !atlas.CapacityExceeded; size++)
        {
            for (byte subpixel = 0; subpixel < 4; subpixel++)
            {
                atlas.GetOrCreateGlyph(font, 'A', size, subpixel);
            }
        }

        GlyphInfo cached = atlas.GetOrCreateGlyph(font, 'A', 8f, subpixelX: 0);

        Assert.True(atlas.CapacityExceeded);
        Assert.Equal(generation, atlas.Generation);
        Assert.Equal(first.X, cached.X);
        Assert.Equal(first.Y, cached.Y);
        Assert.Equal(first.TexCoordMin, cached.TexCoordMin);
        Assert.Equal(first.TexCoordMax, cached.TexCoordMax);
    }

    [Theory]
    [InlineData(GpuComputeExecutionPreference.NativeCompute, false)]
    [InlineData(GpuComputeExecutionPreference.NativeCompute, true)]
    [InlineData(GpuComputeExecutionPreference.RasterShader, false)]
    [InlineData(GpuComputeExecutionPreference.RasterShader, true)]
    public void AtlasPipelinesCompileOnlyForActualRasterRequests(
        GpuComputeExecutionPreference preference, bool batch)
    {
        using var context = new WgpuContext { ComputeExecutionPreference = preference };
        context.Initialize(null);
        using var glyphs = new GlyphAtlas(context, atlasSize: 64);
        using var paths = new PathAtlas(context, atlasSize: 64);
        // The atlas captures its typed policy at construction, before lazy
        // compilation; changing the context preference cannot switch its path.
        context.ComputeExecutionPreference = GpuComputeExecutionPreference.ScalarCpu;
        paths.RasterizePendingPaths();
        Assert.Equal(0, context.CachedDeviceShaderModuleCount);
        Assert.Equal(0, context.CachedDeviceComputePipelineCount);
        Assert.Equal(0, context.CachedDeviceRenderPipelineCount);

        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        GlyphInfo glyph;
        if (batch) glyphs.BeginBatch();
        try { glyph = glyphs.GetOrCreateGlyph(font, 'A', 8f); }
        finally { if (batch) glyphs.EndBatch(); }
        Assert.True(ReadGlyphAtlasCoverage(glyphs.AtlasTexture.ReadPixels(), glyph, 64, 6, 6) > 200);
        Assert.Equal(1, context.CachedDeviceShaderModuleCount);
        Assert.Equal(preference == GpuComputeExecutionPreference.NativeCompute ? 1 : 0,
            context.CachedDeviceComputePipelineCount);
        Assert.Equal(preference == GpuComputeExecutionPreference.RasterShader ? 1 : 0,
            context.CachedDeviceRenderPipelineCount);
        GlyphInfo cached = glyphs.GetOrCreateGlyph(font, 'A', 8f);
        Assert.Equal(glyph.TexCoordMin, cached.TexCoordMin);
        Assert.Equal(1, context.CachedDeviceShaderModuleCount);

        paths.GetOrCreatePath(PrimitivePathGeometry.CreateRectangle(0, 0, 8, 8), 1f);
        Assert.Equal(1, context.CachedDeviceShaderModuleCount);
        paths.RasterizePendingPaths();
        Assert.Contains(paths.AtlasTexture.ReadPixels(), value => value > 200);
        Assert.Equal(2, context.CachedDeviceShaderModuleCount);
        int pipelines = context.CachedDeviceComputePipelineCount;
        Assert.Equal(preference == GpuComputeExecutionPreference.NativeCompute ? 2 : 1, pipelines);
        paths.RasterizePendingPaths();
        Assert.Equal(pipelines, context.CachedDeviceComputePipelineCount);
        paths.Dispose();
        glyphs.Dispose();
        Assert.Equal(0, context.CachedDeviceShaderModuleCount);
        Assert.Equal(0, context.CachedDeviceComputePipelineCount);
        Assert.Equal(0, context.CachedDeviceRenderPipelineCount);
    }

    [Fact]
    public void GlyphAtlasBatchFlushesBeforeUniformRingWraps()
    {
        const int glyphCount = 12;
        const uint atlasSize = 256;
        const uint ringBufferSize = 8 * 256;
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        var constructor = typeof(GlyphAtlas).GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            [typeof(WgpuContext), typeof(uint), typeof(uint)],
            modifiers: null);
        Assert.NotNull(constructor);
        using var atlas = Assert.IsType<GlyphAtlas>(constructor.Invoke(
            [HeadlessWindow.Shared.Context, atlasSize, ringBufferSize]));
        GlyphInfo first = default;
        GlyphInfo last = default;

        atlas.BeginBatch();
        try
        {
            for (int index = 0; index < glyphCount; index++)
            {
                GlyphInfo info = atlas.GetOrCreateGlyph(font, 'A', 8f + index * 0.0001f);
                if (index == 0)
                {
                    first = info;
                }
                last = info;
            }
        }
        finally
        {
            atlas.EndBatch();
        }

        Assert.False(atlas.CapacityExceeded);
        var pixels = atlas.AtlasTexture.ReadPixels();
        Assert.True(ReadGlyphAtlasCoverage(pixels, first, atlasSize, 6, 6) > 200);
        Assert.True(ReadGlyphAtlasCoverage(pixels, last, atlasSize, 6, 6) > 200);
    }

    [Fact]
    public void GlyphAtlasCheckpointMakesPendingCoverageVisibleWithoutEndingBatch()
    {
        const uint atlasSize = 128;
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var atlas = new GlyphAtlas(HeadlessWindow.Shared.Context, atlasSize);

        atlas.BeginBatch();
        try
        {
            GlyphInfo first = atlas.GetOrCreateGlyph(font, 'A', 24f);

            atlas.FlushPendingBatchWork();

            var pixels = atlas.AtlasTexture.ReadPixels();
            Assert.True(ReadGlyphAtlasCoverage(pixels, first, atlasSize, 8, 8) > 200);

            GlyphInfo second = atlas.GetOrCreateGlyph(font, 'A', 25f);
            Assert.NotEqual((first.X, first.Y), (second.X, second.Y));
        }
        finally
        {
            atlas.EndBatch();
        }
    }

    [Fact]
    public void SmallFallbackFaceIsSharedAcrossGlyphs()
    {
        string path = Path.Combine(Path.GetTempPath(), $"progpu-fallback-{Guid.NewGuid():N}.ttf");
        File.WriteAllBytes(path, BuildMissingGlyphOutlineFont());
        try
        {
            TtfFont? first = TextLayout.GetOrLoadFallbackFont(path, faceIndex: 0, glyphIndex: 0);
            TtfFont? second = TextLayout.GetOrLoadFallbackFont(path, faceIndex: 0, glyphIndex: 1);

            Assert.NotNull(first);
            Assert.Same(first, second);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void ColdCachedLayerIncludesGlyphCoverageOnItsFirstFrame()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(48, 48);
        var visual = new CachedLayerGlyphVisual(font);
        window.Content = visual;

        window.Render();

        Assert.NotNull(visual.LayerTexture);
        var pixels = window.ReadPixels();
        int coveredPixel = (33 * 48 + 14) * 4;
        Assert.True(
            pixels[coveredPixel] > 200,
            "The first cached-layer frame must sample glyph coverage after rasterization is submitted.");

        int cachedGlyphCount = window.Compositor.Atlas.CachedGlyphCount;
        ulong atlasGeneration = window.Compositor.Atlas.Generation;
        ulong layerTextureId = visual.LayerTexture.Id;

        window.Render();

        Assert.Equal(cachedGlyphCount, window.Compositor.Atlas.CachedGlyphCount);
        Assert.Equal(atlasGeneration, window.Compositor.Atlas.Generation);
        Assert.Equal(layerTextureId, visual.LayerTexture.Id);
    }

    [Fact]
    public void ClippedGlyphDoesNotConsumeGlyphAtlasResidency()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(64, 48);
        window.Content = new ClippedGlyphRunVisual(font);

        window.Render();

        Assert.Equal(1, window.Compositor.Atlas.CachedGlyphCount);
    }

    [Fact]
    public void GlyphAtlasCapacityExhaustionFallsBackWithoutDroppingGlyphs()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(
            96,
            64,
            CompositorOptions.Default with
            {
                GlyphAtlasSize = 32,
                PathAtlasSize = 256
            });
        window.Content = new AtlasOverflowGlyphRunVisual(font);

        window.Render();

        Assert.True(window.Compositor.Atlas.CapacityExceeded);
        Assert.Contains(
            GetDrawCalls(window.Compositor),
            drawCall => drawCall.Type == Compositor.DrawCallType.Text && drawCall.IndexCount > 0);
        Assert.Contains(
            GetDrawCalls(window.Compositor),
            drawCall => drawCall.Type == Compositor.DrawCallType.Vector && drawCall.IndexCount > 0);

        var pixels = window.ReadPixels();
        for (int glyphIndex = 0; glyphIndex < 4; glyphIndex++)
        {
            int x = glyphIndex * 20 + 6;
            int redOffset = (33 * 96 + x) * 4;
            Assert.True(
                pixels[redOffset] > 200,
                $"Glyph {glyphIndex} was dropped after glyph-atlas capacity exhaustion.");
        }
    }

    [Fact]
    public void DrawTextRecoversGlyphAtlasResidencyAfterEarlierCapacityFallbacks()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(
            96,
            64,
            CompositorOptions.Default with
            {
                GlyphAtlasSize = 32,
                PathAtlasSize = 256
            });
        window.Content = new AtlasOverflowGlyphRunVisual(font);
        window.Render();
        Assert.True(window.Compositor.Atlas.CapacityExceeded);

        window.Content = new PreferredDrawTextVisual(font);
        window.Render();

        Assert.True(window.Compositor.Atlas.EvictionCount > 0);
        Assert.Contains(
            GetDrawCalls(window.Compositor),
            drawCall => drawCall.Type == Compositor.DrawCallType.Text && drawCall.IndexCount > 0);
        Assert.DoesNotContain(
            GetDrawCalls(window.Compositor),
            drawCall => drawCall.Type == Compositor.DrawCallType.Vector && drawCall.IndexCount > 0);
    }

    [Fact]
    public void GlyphRunBrushOpacityComposesWithVisualOpacity()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        using var window = new HeadlessWindow(64, 48);
        window.Content = new GlyphBrushOpacityVisual(font);

        window.Render();

        var pixels = window.ReadPixels();
        int opaqueRed = (33 * 64 + 6) * 4;
        int composedRed = (33 * 64 + 30) * 4;
        Assert.True(pixels[opaqueRed] > 200);
        Assert.InRange(pixels[composedRed], (byte)45, (byte)85);
    }

    [Fact]
    public void GpuSeriesDrawCallColorsIncludeBrushAndActiveOpacity()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(64, 64);
        window.Content = new GpuSeriesOpacityVisual();

        try
        {
            window.Render();

            Compositor.CompositorDrawCall[] drawCalls = GetDrawCalls(window.Compositor);
            Compositor.CompositorDrawCall line = Assert.Single(drawCalls, drawCall => drawCall.Type == Compositor.DrawCallType.ChartLine);
            Compositor.CompositorDrawCall scatter = Assert.Single(drawCalls, drawCall => drawCall.Type == Compositor.DrawCallType.ChartScatter);

            Assert.Equal(0.15f, line.Color.W, precision: 4);
            Assert.Equal(0.1f, scatter.Color.W, precision: 4);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void ChartPipelinesAreCreatedOnlyByChartCommandsAndThenReused()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new GpuSeriesOpacityVisual();

        window.Render();

        Assert.Equal(2, window.Compositor.Metrics.SceneShaderCount);
        Assert.Equal(4, window.Compositor.Metrics.SceneRenderPipelineCount);
        Assert.Contains(window.ReadPixels(), static value => value != 0);

        window.Render();

        Assert.Equal(2, window.Compositor.Metrics.SceneShaderCount);
        Assert.Equal(4, window.Compositor.Metrics.SceneRenderPipelineCount);
    }

    [Fact]
    public unsafe void BasePipelinesAreCreatedOnlyForTheRenderedTargetAndThenReused()
    {
        using var window = new HeadlessWindow(32, 32);
        using var compositor = new Compositor(
            window.Context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with { EnableGpuHitTesting = false });
        using var target = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Lazy target pipeline test");
        var visual = new DrawingVisual { Size = new Vector2(32f, 32f) };
        visual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            new Rect(0f, 0f, 32f, 32f));
        RenderPipelineCache pipelineCache =
            GetPrivateField<RenderPipelineCache>(compositor, "_pipelineCache");

        Assert.Equal(0, pipelineCache.ShaderCount);
        Assert.Equal(0, pipelineCache.RenderPipelineCount);

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);

        Assert.Equal(1, pipelineCache.ShaderCount);
        Assert.Equal(1, pipelineCache.RenderPipelineCount);
        Assert.True(target.ReadPixels()[3] > 200);

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        Assert.Equal(1, pipelineCache.RenderPipelineCount);

        compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 32,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);

        Assert.Equal(1, pipelineCache.ShaderCount);
        Assert.Equal(2, pipelineCache.RenderPipelineCount);
        Assert.True(target.ReadPixels()[3] > 200);

        compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 32,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);
        Assert.Equal(2, pipelineCache.RenderPipelineCount);
    }

    [Fact]
    public void ImmutableCompositorResourcesAreSharedUntilTheLastOwnerDisposes()
    {
        using var context = new WgpuContext();
        context.Initialize(null);
        var options = CompositorOptions.Default with
        {
            EnableGpuHitTesting = false,
            PrecompileBasePipelines = true
        };
        var first = new Compositor(
            context,
            TextureFormat.Rgba8Unorm,
            options);
        var second = new Compositor(
            context,
            TextureFormat.Rgba8Unorm,
            options);
        try
        {
            Assert.Equal(8, context.CachedDeviceBindGroupLayoutCount);
            Assert.Equal(6, context.CachedDevicePipelineLayoutCount);
            Assert.Equal(4, context.CachedDeviceShaderModuleCount);
            Assert.Equal(8, context.CachedDeviceRenderPipelineCount);
            Assert.Equal(0, context.CachedDeviceComputePipelineCount);

            first.Dispose();

            Assert.Equal(8, context.CachedDeviceBindGroupLayoutCount);
            Assert.Equal(6, context.CachedDevicePipelineLayoutCount);
            Assert.Equal(4, context.CachedDeviceShaderModuleCount);
            Assert.Equal(8, context.CachedDeviceRenderPipelineCount);
            Assert.Equal(0, context.CachedDeviceComputePipelineCount);

            second.Dispose();

            Assert.Equal(0, context.CachedDeviceBindGroupLayoutCount);
            Assert.Equal(0, context.CachedDevicePipelineLayoutCount);
            Assert.Equal(0, context.CachedDeviceShaderModuleCount);
            Assert.Equal(0, context.CachedDeviceRenderPipelineCount);
            Assert.Equal(0, context.CachedDeviceComputePipelineCount);
            context.CleanupPendingResources();
        }
        finally
        {
            second.Dispose();
            first.Dispose();
        }
    }

    [Fact]
    public unsafe void PrimaryAndOffscreenTargetsShareBindingObjectsAcrossRefreshes()
    {
        using var window = new HeadlessWindow(32, 32);
        using var compositor = new Compositor(
            window.Context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false,
                InitialBrushCount = 1
            });
        using var target = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Shared target bindings test");
        var visual = new DrawingVisual { Size = new Vector2(32f, 32f) };
        for (int i = 0; i < 128; i++)
        {
            visual.Context.DrawRectangle(
                new SolidColorBrush(
                    new Vector4(i / 127f, (127 - i) / 127f, (i % 17) / 16f, 1f)),
                pen: null,
                new Rect(i % 32, i / 32, 1f, 1f));
        }

        AssertSharedTargetBindingObjects(compositor);
        nint vectorBindGroupBefore =
            GetPrivatePointerField(compositor, "_vectorUniformBindGroup");
        List<GpuBrush> activeBrushes =
            GetPrivateField<List<GpuBrush>>(compositor, "_activeBrushes");
        for (int i = 0; i < 1024; i++)
        {
            activeBrushes.Add(default);
        }
        InvokePrivateMethod(compositor, "EnsureSceneStateBufferCapacity");

        Assert.NotEqual(
            vectorBindGroupBefore,
            GetPrivatePointerField(compositor, "_vectorUniformBindGroup"));
        AssertSharedTargetBindingObjects(compositor);

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);

        Assert.Equal(8, compositor.Metrics.BaseBindGroupLayoutCount);
        Assert.Equal(4, compositor.Metrics.BasePipelineLayoutCount);
        Assert.Equal(6, compositor.Metrics.BaseBindGroupCount);
        Assert.True(target.ReadPixels()[3] > 200);

        nint atlasBindGroupBefore = GetPrivatePointerField(compositor, "_atlasBindGroup");
        nint pathAtlasBindGroupBefore =
            GetPrivatePointerField(compositor, "_pathAtlasBindGroup");
        SetCompositorField(compositor, "_boundGlyphAtlasTextureRevision", ulong.MaxValue);
        SetCompositorField(compositor, "_boundPathAtlasTextureRevision", ulong.MaxValue);
        InvokePrivateMethod(compositor, "RefreshAtlasBindGroupsIfNeeded");

        Assert.NotEqual(
            atlasBindGroupBefore,
            GetPrivatePointerField(compositor, "_atlasBindGroup"));
        Assert.NotEqual(
            pathAtlasBindGroupBefore,
            GetPrivatePointerField(compositor, "_pathAtlasBindGroup"));
        AssertSharedTargetBindingObjects(compositor);

        compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 32,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);

        AssertSharedTargetBindingObjects(compositor);
        Assert.Equal(8, compositor.Metrics.BaseBindGroupLayoutCount);
        Assert.Equal(4, compositor.Metrics.BasePipelineLayoutCount);
        Assert.Equal(6, compositor.Metrics.BaseBindGroupCount);
        Assert.True(target.ReadPixels()[3] > 200);

        var maskTexture = new GpuTexture(
            window.Context,
            8,
            8,
            TextureFormat.R8Unorm,
            TextureUsage.TextureBinding | TextureUsage.RenderAttachment,
            "Shared target mask binding test");
        nint primaryMaskBindGroup = InvokePrivatePointerMethod(
            compositor,
            "GetMaskBindGroup",
            maskTexture,
            false);
        nint offscreenMaskBindGroup = InvokePrivatePointerMethod(
            compositor,
            "GetMaskBindGroup",
            maskTexture,
            true);
        Assert.Equal(primaryMaskBindGroup, offscreenMaskBindGroup);
        Assert.Equal(1, GetPrivateCollectionCount(compositor, "_maskBindGroups"));
        maskTexture.Dispose();
        Assert.Equal(0, GetPrivateCollectionCount(compositor, "_maskBindGroups"));
    }

    [Fact]
    public void CachedLayerRefreshesWhenPhysicalTextureSizeChanges()
    {
        using var window = new HeadlessWindow(64, 64);
        using var target1x = new GpuTexture(
            window.Context,
            32,
            16,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Layer Cache 1x Target");
        using var target2x = new GpuTexture(
            window.Context,
            64,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Layer Cache 2x Target");
        var visual = new CachedLayerResizeVisual();

        window.Compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 16,
            targetTexture: target1x,
            padding: 0f,
            dpiScale: 1f);

        Assert.NotNull(visual.LayerTexture);
        Assert.Equal(32u, visual.LayerTexture.Width);
        Assert.Equal(16u, visual.LayerTexture.Height);
        Assert.False(visual.IsDirty);

        window.Compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 16,
            targetTexture: target2x,
            padding: 0f,
            dpiScale: 2f);

        Assert.NotNull(visual.LayerTexture);
        Assert.Equal(64u, visual.LayerTexture.Width);
        Assert.Equal(32u, visual.LayerTexture.Height);
        Assert.False(visual.IsDirty);
    }

    [Fact]
    public void CachedLayerUsesCeilingForFractionalPhysicalTextureSize()
    {
        using var window = new HeadlessWindow(128, 64);
        using var target = new GpuTexture(
            window.Context,
            126,
            26,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Fractional Layer Cache Target");
        var visual = new CachedLayerResizeVisual(new Vector2(100.5f, 20.25f));

        window.Compositor.RenderOffscreen(
            visual,
            width: 101,
            height: 21,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1.25f);

        Assert.NotNull(visual.LayerTexture);
        Assert.Equal(126u, visual.LayerTexture.Width);
        Assert.Equal(26u, visual.LayerTexture.Height);
        Assert.False(visual.IsDirty);
    }

    [Fact]
    public unsafe void ExplicitPhysicalRenderTargetScalesLogicalSceneToFramebuffer()
    {
        using var window = new HeadlessWindow(20, 20);
        using var target = new GpuTexture(
            window.Context,
            20,
            20,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "HiDPI Explicit Render Target");
        var visual = new SolidLogicalSceneVisual();

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 10,
            logicalHeight: 10,
            renderTargetWidth: 20,
            renderTargetHeight: 20,
            dpiScale: 2f,
            target.ViewPtr);

        var pixels = target.ReadPixels();
        var lowerRight = ReadPixel(pixels, target.Width, x: 15, y: 15);

        Assert.True(lowerRight.R >= 220, $"Expected logical scene to fill the physical target width, found {lowerRight}.");
        Assert.True(lowerRight.G <= 35, $"Expected logical scene green channel to stay low, found {lowerRight}.");
        Assert.True(lowerRight.B <= 35, $"Expected logical scene blue channel to stay low, found {lowerRight}.");
        Assert.Equal(255, lowerRight.A);
    }

    [Fact]
    public unsafe void ExplicitPhysicalRenderTargetPinsViewportToPhysicalFramebuffer()
    {
        using var window = new HeadlessWindow(24, 24);
        using var target = new GpuTexture(
            window.Context,
            21,
            17,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "HiDPI Explicit Viewport Target");
        var visual = new SolidLogicalSceneVisual(new Vector2(10f, 8f));

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 10,
            logicalHeight: 8,
            renderTargetWidth: 21,
            renderTargetHeight: 17,
            dpiScale: 2f,
            target.ViewPtr);

        var pixels = target.ReadPixels();
        var lowerRight = ReadPixel(pixels, target.Width, x: 19, y: 15);

        Assert.True(lowerRight.R >= 220, $"Expected explicit physical viewport to fill target width, found {lowerRight}.");
        Assert.True(lowerRight.G <= 35, $"Expected explicit physical viewport green channel to stay low, found {lowerRight}.");
        Assert.True(lowerRight.B <= 35, $"Expected explicit physical viewport blue channel to stay low, found {lowerRight}.");
        Assert.Equal(255, lowerRight.A);
    }

    [Fact]
    public unsafe void ExplicitRenderTargetViewportOffsetsLogicalSceneWithinFramebuffer()
    {
        using var window = new HeadlessWindow(24, 24);
        using var target = new GpuTexture(
            window.Context,
            24,
            24,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Offset Explicit Viewport Target");
        var visual = new SolidLogicalSceneVisual(new Vector2(10f, 8f));

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 10,
            logicalHeight: 8,
            renderTargetWidth: 24,
            renderTargetHeight: 24,
            renderTargetViewport: new RenderTargetViewport(2f, 4f, 20f, 16f),
            dpiScale: 2f,
            target.ViewPtr);

        var pixels = target.ReadPixels();
        var outsideTopLeft = ReadPixel(pixels, target.Width, x: 1, y: 4);
        var insideTopLeft = ReadPixel(pixels, target.Width, x: 2, y: 4);
        var insideLowerRight = ReadPixel(pixels, target.Width, x: 21, y: 19);
        var outsideLowerRight = ReadPixel(pixels, target.Width, x: 22, y: 20);

        Assert.True(outsideTopLeft.R <= 35, $"Expected pixels before viewport X to stay clear, found {outsideTopLeft}.");
        Assert.True(insideTopLeft.R >= 220, $"Expected viewport origin to contain logical scene content, found {insideTopLeft}.");
        Assert.True(insideLowerRight.R >= 220, $"Expected logical scene to fill offset viewport, found {insideLowerRight}.");
        Assert.True(outsideLowerRight.R <= 35, $"Expected pixels after viewport to stay clear, found {outsideLowerRight}.");
    }

    [Fact]
    public unsafe void ExplicitRenderTargetViewportKeepsOpacityMaskSamplingAligned()
    {
        using var window = new HeadlessWindow(32, 24);
        using var target = new GpuTexture(
            window.Context,
            32,
            24,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Offset Explicit Viewport Mask Target");
        var visual = new OffsetViewportOpacityMaskVisual();

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 8,
            logicalHeight: 8,
            renderTargetWidth: 32,
            renderTargetHeight: 24,
            renderTargetViewport: new RenderTargetViewport(8f, 4f, 16f, 16f),
            dpiScale: 2f,
            target.ViewPtr);

        var pixels = target.ReadPixels();
        var visibleMaskedPixel = ReadPixel(pixels, target.Width, x: 10, y: 6);
        var clippedMaskedPixel = ReadPixel(pixels, target.Width, x: 14, y: 6);
        var maskTexturePool = GetMaskTexturePool(window.Compositor);
        CompositorMetrics metrics = window.Compositor.Metrics;

        Assert.True(visibleMaskedPixel.R >= 220, $"Expected opacity mask to align with viewport origin, found {visibleMaskedPixel}.");
        Assert.True(clippedMaskedPixel.R <= 35, $"Expected pixels outside the opacity mask bounds to stay clear, found {clippedMaskedPixel}.");
        Assert.Empty(maskTexturePool);
        Assert.True(metrics.AnalyticMaskBindGroupCount > 0);
        Assert.Equal(0, metrics.MaskRenderPassCount);
        Assert.Equal(
            metrics.IncrementalSceneUploadPageWrites,
            metrics.SceneUploadCopyCount);
    }

    [Fact]
    public unsafe void ExplicitRenderTargetViewportKeepsImageEffectMaskSamplingAligned()
    {
        using var window = new HeadlessWindow(32, 24);
        using var target = new GpuTexture(
            window.Context,
            32,
            24,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Offset Explicit Viewport Image Effect Mask Target");
        using var source = CreateSolidTexture(window.Context, new byte[] { 255, 0, 0, 255 }, "Offset Viewport Image Effect Source");
        var visual = new OffsetViewportImageEffectMaskVisual(source);

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 8,
            logicalHeight: 8,
            renderTargetWidth: 32,
            renderTargetHeight: 24,
            renderTargetViewport: new RenderTargetViewport(8f, 4f, 16f, 16f),
            dpiScale: 2f,
            target.ViewPtr);

        var pixels = target.ReadPixels();
        var visibleMaskedPixel = ReadPixel(pixels, target.Width, x: 10, y: 6);
        var clippedMaskedPixel = ReadPixel(pixels, target.Width, x: 14, y: 6);
        var maskTexturePool = GetMaskTexturePool(window.Compositor);

        Assert.True(visibleMaskedPixel.R >= 220, $"Expected image effect mask to align with viewport origin, found {visibleMaskedPixel}.");
        Assert.True(clippedMaskedPixel.R <= 35, $"Expected image effect pixels outside the opacity mask bounds to stay clear, found {clippedMaskedPixel}.");
        Assert.Empty(maskTexturePool);
        Assert.True(window.Compositor.Metrics.AnalyticMaskBindGroupCount > 0);
    }

    [Fact]
    public unsafe void ExplicitRenderTargetViewportKeepsWpfShaderEffectMaskSamplingAligned()
    {
        using var window = new HeadlessWindow(32, 24);
        using var target = new GpuTexture(
            window.Context,
            32,
            24,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Offset Explicit Viewport WPF Shader Effect Mask Target");
        using var source = CreateSolidTexture(window.Context, new byte[] { 255, 0, 0, 255 }, "Offset Viewport WPF Shader Effect Source");
        var visual = new OffsetViewportWpfShaderEffectMaskVisual(source);

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 8,
            logicalHeight: 8,
            renderTargetWidth: 32,
            renderTargetHeight: 24,
            renderTargetViewport: new RenderTargetViewport(8f, 4f, 16f, 16f),
            dpiScale: 2f,
            target.ViewPtr);

        var pixels = target.ReadPixels();
        var visibleMaskedPixel = ReadPixel(pixels, target.Width, x: 10, y: 6);
        var clippedMaskedPixel = ReadPixel(pixels, target.Width, x: 14, y: 6);
        var maskTexturePool = GetMaskTexturePool(window.Compositor);

        Assert.True(visibleMaskedPixel.R >= 220, $"Expected WPF shader-effect mask to align with viewport origin, found {visibleMaskedPixel}.");
        Assert.True(clippedMaskedPixel.R <= 35, $"Expected WPF shader-effect pixels outside the opacity mask bounds to stay clear, found {clippedMaskedPixel}.");
        Assert.Empty(maskTexturePool);
        Assert.True(window.Compositor.Metrics.AnalyticMaskBindGroupCount > 0);
    }

    [Fact]
    public unsafe void ExplicitPhysicalRenderTargetFeedsFramebufferSizeToCanvasPixelHelpers()
    {
        using var window = new HeadlessWindow(24, 24);
        using var target = new GpuTexture(
            window.Context,
            21,
            17,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "HiDPI Explicit Canvas Size Target");
        var extension = new CanvasSizeRecordingExtension();
        window.Compositor.RegisterExtension(9004, extension);

        var visual = new DrawingVisual
        {
            Size = new Vector2(10f, 8f)
        };
        visual.Context.DrawExtension(9004);

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 10,
            logicalHeight: 8,
            renderTargetWidth: 21,
            renderTargetHeight: 17,
            dpiScale: 2f,
            target.ViewPtr);

        Assert.Equal(1, extension.RenderCount);
        Assert.Equal(21f, extension.CanvasPixelWidth);
        Assert.Equal(17f, extension.CanvasPixelHeight);
    }

    [Fact]
    public unsafe void ExplicitRenderTargetViewportFeedsClientRectToCanvasPixelHelpers()
    {
        using var window = new HeadlessWindow(24, 24);
        using var target = new GpuTexture(
            window.Context,
            24,
            24,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Offset Explicit Canvas Size Target");
        var extension = new CanvasSizeRecordingExtension();
        window.Compositor.RegisterExtension(9006, extension);

        var visual = new DrawingVisual
        {
            Size = new Vector2(10f, 8f)
        };
        visual.Context.DrawExtension(9006);

        window.Compositor.RenderScene(
            visual,
            logicalWidth: 10,
            logicalHeight: 8,
            renderTargetWidth: 24,
            renderTargetHeight: 24,
            renderTargetViewport: new RenderTargetViewport(2f, 4f, 20f, 16f),
            dpiScale: 2f,
            target.ViewPtr);

        Assert.Equal(1, extension.RenderCount);
        Assert.Equal(2f, extension.CanvasPixelX);
        Assert.Equal(4f, extension.CanvasPixelY);
        Assert.Equal(20f, extension.CanvasPixelWidth);
        Assert.Equal(16f, extension.CanvasPixelHeight);
    }

    [Fact]
    public void RenderOffscreenUsesOffscreenTargetSizeWhenExplicitOuterTargetIsActive()
    {
        using var window = new HeadlessWindow(24, 24);
        using var target = new GpuTexture(
            window.Context,
            19,
            13,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Offscreen Explicit Outer Target Regression");
        var extension = new CanvasSizeRecordingExtension();
        window.Compositor.RegisterExtension(9005, extension);

        SetCompositorField(window.Compositor, "_explicitRenderTargetWidth", (uint?)211u);
        SetCompositorField(window.Compositor, "_explicitRenderTargetHeight", (uint?)113u);
        SetCompositorField(window.Compositor, "_explicitRenderTargetViewport", new RenderTargetViewport(7f, 11f, 211f, 113f));
        SetCompositorField(window.Compositor, "_explicitDpiScale", (float?)3f);

        var visual = new DrawingVisual
        {
            Size = new Vector2(10f, 8f)
        };
        visual.Context.DrawExtension(9005);

        window.Compositor.RenderOffscreen(
            visual,
            width: 10,
            height: 8,
            targetTexture: target,
            padding: 0f,
            dpiScale: 2f);

        Assert.Equal(1, extension.RenderCount);
        Assert.Equal(19f, extension.CanvasPixelWidth);
        Assert.Equal(13f, extension.CanvasPixelHeight);
        Assert.Equal(211u, Assert.IsType<uint>(GetRawCompositorField(window.Compositor, "_explicitRenderTargetWidth")));
        Assert.Equal(113u, Assert.IsType<uint>(GetRawCompositorField(window.Compositor, "_explicitRenderTargetHeight")));
        Assert.Equal(
            new RenderTargetViewport(7f, 11f, 211f, 113f),
            Assert.IsType<RenderTargetViewport>(GetRawCompositorField(window.Compositor, "_explicitRenderTargetViewport")));
        Assert.Equal(3f, Assert.IsType<float>(GetRawCompositorField(window.Compositor, "_explicitDpiScale")));
    }

    [Fact]
    public void CachedLayerRecreatesTextureForCurrentWebGpuContext()
    {
        using var firstWindow = new HeadlessWindow(64, 64);
        using var secondWindow = new HeadlessWindow(64, 64);
        using var firstTarget = new GpuTexture(
            firstWindow.Context,
            32,
            16,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "First Context Layer Target");
        using var secondTarget = new GpuTexture(
            secondWindow.Context,
            32,
            16,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Second Context Layer Target");
        var visual = new CachedLayerResizeVisual();

        firstWindow.Compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 16,
            targetTexture: firstTarget,
            padding: 0f,
            dpiScale: 1f);

        GpuTexture? firstLayer = visual.LayerTexture;
        Assert.NotNull(firstLayer);
        Assert.Same(firstWindow.Context, firstLayer.Context);
        Assert.False(firstLayer.IsDisposed);

        secondWindow.Compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 16,
            targetTexture: secondTarget,
            padding: 0f,
            dpiScale: 1f);

        GpuTexture? secondLayer = visual.LayerTexture;
        Assert.NotNull(secondLayer);
        Assert.NotSame(firstLayer, secondLayer);
        Assert.Same(secondWindow.Context, secondLayer.Context);
        Assert.True(firstLayer.IsDisposed);
        Assert.False(secondLayer.IsDisposed);
    }

    [Fact]
    public void CachedLayerTextureIsReleasedWhenVisualLeavesActiveTree()
    {
        using var window = new HeadlessWindow(64, 64);
        var root = new StackPanel
        {
            Width = 64f,
            Height = 64f
        };
        var visual = new CachedLayerResizeVisual();
        root.AddChild(visual);
        window.Content = root;

        window.Render();

        GpuTexture? layer = visual.LayerTexture;
        Assert.NotNull(layer);
        Assert.False(layer.IsDisposed);

        root.RemoveChild(visual);
        window.Render();

        Assert.True(layer.IsDisposed);
        Assert.Null(visual.LayerTexture);
    }

    [Fact]
    public void CachedLayerTextureIsReleasedWhenCacheAsLayerIsDisabled()
    {
        using var window = new HeadlessWindow(64, 64);
        var root = new StackPanel
        {
            Width = 64f,
            Height = 64f
        };
        var visual = new CachedLayerResizeVisual();
        root.AddChild(visual);
        window.Content = root;

        window.Render();

        GpuTexture? layer = visual.LayerTexture;
        Assert.NotNull(layer);
        Assert.False(layer.IsDisposed);

        visual.CacheAsLayer = false;
        window.Render();

        Assert.True(layer.IsDisposed);
        Assert.Null(visual.LayerTexture);
    }

    [Fact]
    public void TransformedEllipticalRoundedRectanglePathFallbackAppliesTransformOnce()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(80, 40);
        window.Content = new TransformedEllipticalRoundedRectangleVisual();

        try
        {
            window.Render();

            byte[] pixels = window.ReadPixels();
            RgbaPixel expected = ReadPixel(pixels, window.Width, x: 32, y: 17);
            RgbaPixel doubleTransformed = ReadPixel(pixels, window.Width, x: 52, y: 22);

            Assert.True(expected.R >= 220, $"Expected once-transformed rounded rectangle center to be red, found {expected}.");
            Assert.True(expected.G <= 35, $"Expected once-transformed rounded rectangle center to keep green low, found {expected}.");
            Assert.True(expected.B <= 35, $"Expected once-transformed rounded rectangle center to keep blue low, found {expected}.");
            Assert.Equal(255, expected.A);

            Assert.True(
                doubleTransformed.R < 80 || doubleTransformed.A < 220,
                $"Expected double-transformed location to remain outside the rounded rectangle fill, found {doubleTransformed}.");
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RoundedRectangleWithExplicitZeroRadiusYRendersAsRectangle()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(32, 24);
        window.Content = new ExplicitZeroRadiusYRoundedRectangleVisual();

        try
        {
            window.Render();

            byte[] pixels = window.ReadPixels();
            RgbaPixel corner = ReadPixel(pixels, window.Width, x: 5, y: 5);

            Assert.True(corner.R >= 220, $"Expected explicit zero RadiusY to keep the rectangle corner red, found {corner}.");
            Assert.True(corner.G <= 35, $"Expected explicit zero RadiusY to keep green low, found {corner}.");
            Assert.True(corner.B <= 35, $"Expected explicit zero RadiusY to keep blue low, found {corner}.");
            Assert.Equal(255, corner.A);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void RenderOffscreenKeepsPathAtlasBuffersAliveAfterSubmit()
    {
        using var window = new HeadlessWindow(32, 32);
        using var target = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "RenderOffscreen PathAtlas Buffer Lifetime Test");
        var visual = new DrawingVisual
        {
            Size = new Vector2(32f, 32f)
        };
        visual.Context.DrawPath(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            CreatePathAtlasPressurePath(20f, 16f),
            Matrix4x4.CreateTranslation(4f, 4f, 0f));

        window.Compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 32,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);

        Assert.NotEmpty(GetPathAtlasTempBuffers(window.Compositor));
    }

    [Fact]
    public void RenderOffscreenAdvancesPathAtlasFrameBetweenTopLevelPasses()
    {
        using var window = new HeadlessWindow(32, 32);
        using var target = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "RenderOffscreen PathAtlas Frame Lifecycle Test");
        var visual = new DrawingVisual
        {
            Size = new Vector2(32f, 32f)
        };
        visual.Context.DrawPath(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            CreatePathAtlasPressurePath(20f, 16f),
            Matrix4x4.CreateTranslation(4f, 4f, 0f));

        uint initialFrame = GetPathAtlasFrameNumber(window.Compositor);

        window.Compositor.RenderOffscreen(visual, 32, 32, target, 0f, 1f);
        window.Compositor.RenderOffscreen(visual, 32, 32, target, 0f, 1f);

        Assert.Equal(initialFrame + 2, GetPathAtlasFrameNumber(window.Compositor));
    }

    [Fact]
    public void RenderOffscreenRunsExtensionFrameScopeForTopLevelPass()
    {
        using var window = new HeadlessWindow(32, 32);
        using var target = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "RenderOffscreen Extension Frame Scope Test");
        var extension = new CountingExtension();
        window.Compositor.RegisterExtension(9001, extension);

        var visual = new DrawingVisual
        {
            Size = new Vector2(32f, 32f)
        };
        visual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            pen: null,
            new Rect(0f, 0f, 16f, 16f));

        window.Compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 32,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);

        Assert.Equal(1, extension.BeginFrameCount);
        Assert.Equal(1, extension.EndFrameCount);
    }

    [Fact]
    public async Task ConcurrentRenderOffscreenCallsKeepFrameStateIsolated()
    {
        using var window = new HeadlessWindow(16, 16);
        using var redTarget = new GpuTexture(
            window.Context,
            16,
            16,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Concurrent Red Target");
        using var greenTarget = new GpuTexture(
            window.Context,
            16,
            16,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Concurrent Green Target");
        var redVisual = new DrawingVisual { Size = new Vector2(16f, 16f) };
        var greenVisual = new DrawingVisual { Size = new Vector2(16f, 16f) };
        redVisual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            null,
            new Rect(0f, 0f, 16f, 16f));
        greenVisual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)),
            null,
            new Rect(0f, 0f, 16f, 16f));

        await Task.WhenAll(
            Task.Run(() => window.Compositor.RenderOffscreen(
                redVisual,
                16,
                16,
                redTarget,
                0f,
                1f)),
            Task.Run(() => window.Compositor.RenderOffscreen(
                greenVisual,
                16,
                16,
                greenTarget,
                0f,
                1f)));

        var red = ReadPixel(redTarget.ReadPixels(), redTarget.Width, 8, 8);
        var green = ReadPixel(greenTarget.ReadPixels(), greenTarget.Width, 8, 8);
        Assert.True(red.R >= 220 && red.G <= 35 && red.B <= 35, $"Expected red target, found {red}.");
        Assert.True(green.G >= 220 && green.R <= 35 && green.B <= 35, $"Expected green target, found {green}.");
    }

    [Fact]
    public void RenderSceneEndsExtensionFrameWhenCompilationThrows()
    {
        using var window = new HeadlessWindow(32, 32);
        var extension = new CountingExtension();
        window.Compositor.RegisterExtension(9002, extension);
        window.Content = new ThrowingVisual();

        Assert.Throws<InvalidOperationException>(() => window.Render());
        Assert.Equal(1, extension.BeginFrameCount);
        Assert.Equal(1, extension.EndFrameCount);
    }

    [Fact]
    public void RenderOffscreenEndsExtensionFrameWhenCompilationThrows()
    {
        using var window = new HeadlessWindow(32, 32);
        using var target = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "RenderOffscreen Extension Frame Exception Test");
        var extension = new CountingExtension();
        window.Compositor.RegisterExtension(9003, extension);

        Assert.Throws<InvalidOperationException>(() => window.Compositor.RenderOffscreen(
            new ThrowingVisual(),
            width: 32,
            height: 32,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f));
        Assert.Equal(1, extension.BeginFrameCount);
        Assert.Equal(1, extension.EndFrameCount);
    }

    [Fact]
    public void RenderOffscreenAllocatesOpacityMaskTextureAtPhysicalSize()
    {
        using var window = new HeadlessWindow(32, 32);
        using var target = new GpuTexture(
            window.Context,
            64,
            64,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "RenderOffscreen Physical Mask Target");
        var visual = new GradientOpacityMaskedVisual();

        window.Compositor.RenderOffscreen(
            visual,
            width: 32,
            height: 32,
            targetTexture: target,
            padding: 0f,
            dpiScale: 2f);

        var maskTexturePool = GetMaskTexturePool(window.Compositor);
        Assert.Contains(maskTexturePool, texture => texture.Width == 64 && texture.Height == 64);
    }

    [Fact]
    public void OpacityMaskBoundsTransformIsAllocationFree()
    {
        var bounds = new Rect(3f, 5f, 17f, 11f);
        Matrix4x4 transform =
            Matrix4x4.CreateScale(1.5f, 0.75f, 1f) *
            Matrix4x4.CreateRotationZ(0.35f) *
            Matrix4x4.CreateTranslation(9f, -4f, 0f);
        Rect expected = new GeneralTransform(transform).TransformBounds(bounds);
        Rect actual = Compositor.TransformMaskBounds(bounds, transform);
        Assert.Equal(expected, actual);

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0; index < 10_000; index++)
        {
            actual = Compositor.TransformMaskBounds(bounds, transform);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void PbgraTextureUploadBumpsGenerationForWpfShaderEffectCache()
    {
        using var window = new HeadlessWindow(1, 1);
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Bgra8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "PBgra Generation Texture");
        var parameters = new WpfShaderEffectParams
        {
            Texture = texture
        };
        var effect = new WpfShaderEffect(parameters);
        var initialGeneration = texture.Generation;
        var initialCacheKey = GetRenderCacheKey(effect);

        texture.WritePbgra32SubRect(
            new Pbgra32PixelBuffer(
                width: 1,
                height: 1,
                stride: 4,
                pixels: new byte[] { 0, 0, 255, 255 }),
            x: 0,
            y: 0);

        Assert.True(texture.Generation > initialGeneration);
        Assert.NotEqual(initialCacheKey, GetRenderCacheKey(effect));
    }

    [Fact]
    public void TextureContentVersionTracksSuccessfulTextureMutations()
    {
        using var window = new HeadlessWindow(1, 1);
        long beforeAllocation = window.Context.TextureContentVersion;
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Content Version Texture");

        long afterAllocation = window.Context.TextureContentVersion;
        Assert.Equal(beforeAllocation + 1, afterAllocation);

        texture.WritePixels(new byte[] { 1, 2, 3, 255 });
        Assert.Equal(afterAllocation + 1, window.Context.TextureContentVersion);

        texture.NotifyExternalContentChanged();
        Assert.Equal(afterAllocation + 2, window.Context.TextureContentVersion);

        texture.MarkContentsDirty();
        Assert.Equal(afterAllocation + 3, window.Context.TextureContentVersion);
    }

    [Fact]
    public void TextureAlphaModeMutationTracksContentExactlyOnce()
    {
        using var window = new HeadlessWindow(1, 1);
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Alpha Mode Content Version Texture");
        var textureGeneration = texture.Generation;
        var contentVersion = window.Context.TextureContentVersion;

        texture.AlphaMode = GpuTextureAlphaMode.Premultiplied;

        Assert.Equal(textureGeneration + 1, texture.Generation);
        Assert.Equal(contentVersion + 1, window.Context.TextureContentVersion);

        texture.AlphaMode = GpuTextureAlphaMode.Premultiplied;

        Assert.Equal(textureGeneration + 1, texture.Generation);
        Assert.Equal(contentVersion + 1, window.Context.TextureContentVersion);
    }

    [Fact]
    public void RejectedTextureMutationDoesNotAdvanceContentVersion()
    {
        using var window = new HeadlessWindow(1, 1);
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Rejected Content Version Texture");
        long contentVersion = window.Context.TextureContentVersion;

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            texture.WritePixelsSubRect(
                new byte[4],
                x: 1,
                y: 0,
                subWidth: 1,
                subHeight: 1));

        Assert.Equal(contentVersion, window.Context.TextureContentVersion);
    }

    [Fact]
    public void TextureContentVersionIsContextScoped()
    {
        using var firstWindow = new HeadlessWindow(1, 1);
        using var secondWindow = new HeadlessWindow(1, 1);
        using var texture = new GpuTexture(
            firstWindow.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Scoped Content Version Texture");
        long firstVersion = firstWindow.Context.TextureContentVersion;
        long secondVersion = secondWindow.Context.TextureContentVersion;

        texture.MarkContentsDirty();

        Assert.Equal(firstVersion + 1, firstWindow.Context.TextureContentVersion);
        Assert.Equal(secondVersion, secondWindow.Context.TextureContentVersion);
    }

    [Fact]
    public void GpuTextureReadPixelsRejectsTextureWithoutCopySrcUsage()
    {
        using var window = new HeadlessWindow(1, 1);
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "ReadPixels Missing CopySrc Texture");

        var exception = Assert.Throws<System.InvalidOperationException>(() => texture.ReadPixels());
        Assert.Equal("Texture was not created with CopySrc usage.", exception.Message);
    }

    [Fact]
    public void GpuTextureReadPixelsReusesCallerOwnedReadbackBuffer()
    {
        using var window = new HeadlessWindow(2, 1);
        using var texture = new GpuTexture(
            window.Context,
            2,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.CopySrc | TextureUsage.CopyDst,
            "Reusable Readback Texture");
        using var readbackBuffer = new GpuTextureReadbackBuffer(window.Context);
        var first = new byte[8];
        var second = new byte[8];

        texture.WritePixels(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 });
        texture.ReadPixels(first, readbackBuffer);
        var allocatedSize = readbackBuffer.BufferSize;
        texture.WritePixels(new byte[] { 0, 0, 255, 255, 255, 255, 255, 255 });
        texture.ReadPixels(second, readbackBuffer);

        Assert.Equal(new byte[] { 255, 0, 0, 255, 0, 255, 0, 255 }, first);
        Assert.Equal(new byte[] { 0, 0, 255, 255, 255, 255, 255, 255 }, second);
        Assert.Equal(allocatedSize, readbackBuffer.BufferSize);
    }

    [Fact]
    public void GpuTextureClearRenderTargetClearsWithoutCpuUpload()
    {
        using var window = new HeadlessWindow(2, 2);
        using var texture = new GpuTexture(
            window.Context,
            2,
            2,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc | TextureUsage.CopyDst,
            "GPU Clear Texture");
        texture.WritePixels(Enumerable.Repeat((byte)255, 16).ToArray());
        var generationBeforeClear = texture.Generation;

        texture.ClearRenderTarget();

        Assert.Equal(new byte[16], texture.ReadPixels());
        Assert.Equal(generationBeforeClear + 1, texture.Generation);
    }

    [Fact]
    public void GpuTextureClearRenderTargetRequiresRenderAttachmentUsage()
    {
        using var window = new HeadlessWindow(1, 1);
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.CopyDst,
            "GPU Clear Missing RenderAttachment Texture");

        var exception = Assert.Throws<InvalidOperationException>(() => texture.ClearRenderTarget());

        Assert.Equal("GPU texture clear requires RenderAttachment usage.", exception.Message);
    }

    [Fact]
    public unsafe void GpuTextureBlitterPreservesPixelOrientationAndChannels()
    {
        using var window = new HeadlessWindow(2, 2);
        using var source = new GpuTexture(
            window.Context,
            2,
            2,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "GPU Blit Source");
        using var destination = new GpuTexture(
            window.Context,
            2,
            2,
            TextureFormat.Bgra8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "GPU Blit Destination");
        byte[] sourcePixels =
        [
            255, 0, 0, 255, 0, 255, 0, 255,
            0, 0, 255, 255, 255, 255, 255, 255
        ];
        source.WritePixels(sourcePixels);

        GpuTextureBlitter.Blit(source, destination.ViewPtr, destination.Format);

        Assert.Equal(
            new byte[]
            {
                0, 0, 255, 255, 0, 255, 0, 255,
                255, 0, 0, 255, 255, 255, 255, 255
            },
            destination.ReadPixels());
    }

    [Fact]
    public unsafe void GpuTextureBlitterBoundsFractionalViewportWithoutClippingEdgePixels()
    {
        using var window = new HeadlessWindow(5, 5);
        using var source = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "GPU bounded-blit source");
        using var destination = new GpuTexture(
            window.Context,
            5,
            5,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "GPU bounded-blit destination");
        source.WritePixels<byte>([255, 0, 0, 255]);

        GpuTextureBlitter.Blit(
            source,
            destination.ViewPtr,
            destination.Format,
            new GpuTextureBlitViewport(1.25f, 1.25f, 2.5f, 2.5f),
            new Silk.NET.WebGPU.Color { B = 1f, A = 1f });

        byte[] pixels = destination.ReadPixels();
        Assert.Equal(new RgbaPixel(255, 0, 0, 255), ReadPixel(pixels, 5, 1, 1));
        Assert.Equal(new RgbaPixel(255, 0, 0, 255), ReadPixel(pixels, 5, 3, 3));
        Assert.Equal(new RgbaPixel(0, 0, 255, 255), ReadPixel(pixels, 5, 0, 0));
        Assert.Equal(new RgbaPixel(0, 0, 255, 255), ReadPixel(pixels, 5, 4, 4));
    }

    [Fact]
    public unsafe void GpuTextureBlitterFusesMediaColorEffectsOnGpu()
    {
        using var window = new HeadlessWindow(1, 1);
        using var source = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "GPU media-effect blit source");
        using var destination = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "GPU media-effect blit destination");
        source.WritePixels(new byte[] { 255, 0, 0, 255 });

        GpuTextureBlitter.Blit(
            source,
            destination.ViewPtr,
            destination.Format,
            saturation: 1f,
            grayscale: 1f);

        byte[] pixel = destination.ReadPixels();
        Assert.InRange(pixel[0], 52, 56);
        Assert.InRange(pixel[1], 52, 56);
        Assert.InRange(pixel[2], 52, 56);
        Assert.Equal(255, pixel[3]);
    }

    [Fact]
    public unsafe void
        GpuTextureBlitterExecutesAffineVideoEffectInOnePass()
    {
        using var window = new HeadlessWindow(1, 1);
        using var source = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "GPU affine media-effect source");
        using var destination = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "GPU affine media-effect destination");
        source.WritePixels(
            new byte[] { 255, 0, 0, 128 });
        MediaVideoColorTransform effect =
            MediaVideoColorEffectFactory
                .CreateTransform(
                    brightness: 0.1f,
                    sepia: 1f);
        var backendEffect =
            new GpuTextureColorTransform(
                effect.Red,
                effect.Green,
                effect.Blue);

        GpuTextureBlitter.Blit(
            source,
            destination.ViewPtr,
            destination.Format,
            backendEffect);

        Vector3 expected =
            effect.Transform(
                new Vector3(1f, 0f, 0f));
        byte[] pixel = destination.ReadPixels();
        Assert.InRange(
            pixel[0],
            ToByte(expected.X) - 1,
            ToByte(expected.X) + 1);
        Assert.InRange(
            pixel[1],
            ToByte(expected.Y) - 1,
            ToByte(expected.Y) + 1);
        Assert.InRange(
            pixel[2],
            ToByte(expected.Z) - 1,
            ToByte(expected.Z) + 1);
        Assert.Equal(128, pixel[3]);

        static int ToByte(float value) =>
            (int)MathF.Round(
                Math.Clamp(value, 0f, 1f) *
                byte.MaxValue);
    }

    [Fact]
    public unsafe void
        GpuTextureLayerCompositorPlacesAndBlendsRetainedSource()
    {
        using var window =
            new HeadlessWindow(4, 2);
        using var source =
            new GpuTexture(
                window.Context,
                1,
                1,
                TextureFormat.Rgba8Unorm,
                TextureUsage.TextureBinding |
                    TextureUsage.CopyDst,
                "GPU texture-layer source",
                alphaMode:
                    GpuTextureAlphaMode.Straight);
        using var destination =
            new GpuTexture(
                window.Context,
                4,
                2,
                TextureFormat.Rgba8Unorm,
                TextureUsage.RenderAttachment |
                    TextureUsage.CopySrc,
                "GPU texture-layer destination");
        using var compositor =
            new GpuTextureLayerCompositor(
                window.Context,
                destination.Format);
        source.WritePixels(
            new byte[]
            {
                255, 0, 0, 255
            });
        destination.ClearRenderTarget(
            new Silk.NET.WebGPU.Color
            {
                B = 1d,
                A = 1d
            });

        var placement =
            new GpuTextureLayerPlacement(
                0.5f,
                0f,
                0.5f,
                1f,
                0.5f);
        compositor.Composite(
            source,
            destination.ViewPtr,
            placement,
            GpuTextureColorTransform.Identity);
        long before =
            GC.GetAllocatedBytesForCurrentThread();
        for (int index = 0;
             index < 16;
             index++)
        {
            compositor.Composite(
                source,
                destination.ViewPtr,
                placement,
                GpuTextureColorTransform.Identity);
        }
        long allocated =
            GC.GetAllocatedBytesForCurrentThread() -
            before;
        Assert.Equal(0, allocated);

        destination.ClearRenderTarget(
            new Silk.NET.WebGPU.Color
            {
                B = 1d,
                A = 1d
            });
        compositor.Composite(
            source,
            destination.ViewPtr,
            placement,
            GpuTextureColorTransform.Identity);

        byte[] pixels =
            destination.ReadPixels();
        for (int y = 0; y < 2; y++)
        {
            for (int x = 0; x < 4; x++)
            {
                int offset =
                    (y * 4 + x) * 4;
                if (x < 2)
                {
                    Assert.Equal(
                        new byte[]
                        {
                            0, 0, 255, 255
                        },
                        pixels.AsSpan(
                                offset,
                                4)
                            .ToArray());
                }
                else
                {
                    Assert.InRange(
                        pixels[offset],
                        127,
                        129);
                    Assert.Equal(
                        0,
                        pixels[offset + 1]);
                    Assert.InRange(
                        pixels[offset + 2],
                        126,
                        128);
                    Assert.Equal(
                        255,
                        pixels[offset + 3]);
                }
            }
        }
    }

    [Fact]
    public unsafe void
        GpuTextureGaussianBlurIsSymmetricAndGpuResident()
    {
        using var window = new HeadlessWindow(5, 1);
        using var source = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "GPU Gaussian source");
        using var intermediate = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.RenderAttachment,
            "GPU Gaussian intermediate");
        using var destination = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "GPU Gaussian destination");
        source.WritePixels(
            new byte[]
            {
                0, 0, 0, 255,
                0, 0, 0, 255,
                255, 255, 255, 255,
                0, 0, 0, 255,
                0, 0, 0, 255
            });

        GpuTextureGaussianBlur.Blur(
            source,
            intermediate,
            destination.ViewPtr,
            destination.Format,
            standardDeviation: 1f,
            GpuTextureColorTransform.Identity);

        byte[] pixels = destination.ReadPixels();
        Assert.InRange(
            Math.Abs(pixels[0] - pixels[16]),
            0,
            1);
        Assert.InRange(
            Math.Abs(pixels[4] - pixels[12]),
            0,
            1);
        Assert.True(pixels[0] < pixels[4]);
        Assert.True(pixels[4] < pixels[8]);
        Assert.InRange(pixels[8], 100, 104);
        for (int index = 0;
             index < pixels.Length;
             index += 4)
        {
            Assert.Equal(pixels[index], pixels[index + 1]);
            Assert.Equal(pixels[index], pixels[index + 2]);
            Assert.Equal(255, pixels[index + 3]);
        }
    }

    [Fact]
    public unsafe void
        GpuTextureGaussianBlurDecodesPlanarYuvPerHorizontalTap()
    {
        using var window = new HeadlessWindow(5, 1);
        using var luma = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.R8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "Planar Gaussian luma");
        using var chroma = new GpuTexture(
            window.Context,
            3,
            1,
            TextureFormat.RG8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "Planar Gaussian chroma");
        using var intermediate = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.RenderAttachment,
            "Planar Gaussian intermediate");
        using var destination = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "Planar Gaussian destination");
        luma.WritePixels(
            new byte[] { 0, 0, 255, 0, 0 });
        chroma.WritePixels(
            new byte[]
            {
                128, 128,
                128, 128,
                128, 128
            });
        var conversion = new GpuPlanarYuvConversion(
            new Vector4(
                0f,
                1f,
                128f / 255f,
                1f),
            new Vector4(1f, 0f, 1.5748f, 0f),
            new Vector4(
                1f,
                -0.187324f,
                -0.468124f,
                0f),
            new Vector4(1f, 1.8556f, 0f, 0f));

        GpuTextureGaussianBlur.BlurPlanar(
            luma,
            chroma,
            intermediate,
            destination.ViewPtr,
            destination.Format,
            standardDeviation: 1f,
            in conversion,
            GpuTextureColorTransform.Identity);

        byte[] pixels = destination.ReadPixels();
        Assert.InRange(
            Math.Abs(pixels[0] - pixels[16]),
            0,
            1);
        Assert.InRange(
            Math.Abs(pixels[4] - pixels[12]),
            0,
            1);
        Assert.True(pixels[0] < pixels[4]);
        Assert.True(pixels[4] < pixels[8]);
        Assert.InRange(pixels[8], 100, 104);
        for (int index = 0;
             index < pixels.Length;
             index += 4)
        {
            Assert.Equal(
                pixels[index],
                pixels[index + 1]);
            Assert.Equal(
                pixels[index],
                pixels[index + 2]);
            Assert.Equal(255, pixels[index + 3]);
        }
    }

    [Fact]
    public void
        ImageEffectLiveGaussianReusesGpuResourcesAndRestoresRetainedDrawCalls()
    {
        using var window = new HeadlessWindow(10, 1);
        using var source = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "Live image Gaussian source");
        source.WritePixels(
            new byte[]
            {
                0, 0, 0, 255,
                0, 0, 0, 255,
                255, 255, 255, 255,
                0, 0, 0, 255,
                0, 0, 0, 255
            });
        var visual =
            new RepeatedLiveBlurImageVisual(source);
        window.Content = visual;
        using var offscreenTarget = new GpuTexture(
            window.Context,
            10,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "Live image Gaussian offscreen target");

        try
        {
            window.Render();

            var extension =
                Assert.IsType<ImageEffectExtensionPipeline>(
                    window.Compositor.GetExtension(
                        CompositorBuiltInExtensions
                            .ImageEffect));
            Assert.Equal(1, extension.LiveBlurResourceCount);
            Assert.Equal(
                2,
                extension.PreparedLiveBlurDrawCallCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);

            Compositor.CompositorDrawCall[] drawCalls =
                GetDrawCalls(window.Compositor);
            Assert.Equal(2, drawCalls.Length);
            foreach (Compositor.CompositorDrawCall drawCall
                     in drawCalls)
            {
                Assert.Same(source, drawCall.Texture);
                Assert.True(drawCall.HasImageEffect);
                Assert.Equal(
                    1f,
                    drawCall.ImageEffect.BlurSigma);
            }

            byte[] firstFrame = window.ReadPixels();
            for (int pixel = 0; pixel < 5; pixel++)
            {
                int left = pixel * 4;
                int right = (pixel + 5) * 4;
                Assert.Equal(
                    firstFrame[left],
                    firstFrame[right]);
                Assert.Equal(
                    firstFrame[left + 1],
                    firstFrame[right + 1]);
                Assert.Equal(
                    firstFrame[left + 2],
                    firstFrame[right + 2]);
                Assert.Equal(
                    firstFrame[left + 3],
                    firstFrame[right + 3]);
            }
            Assert.InRange(
                Math.Abs(firstFrame[0] - firstFrame[16]),
                0,
                1);
            Assert.InRange(
                Math.Abs(firstFrame[4] - firstFrame[12]),
                0,
                1);
            Assert.True(firstFrame[0] < firstFrame[4]);
            Assert.True(firstFrame[4] < firstFrame[8]);

            window.Render();

            Assert.True(window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal(1, extension.LiveBlurResourceCount);
            Assert.Equal(
                2,
                extension.PreparedLiveBlurDrawCallCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);
            foreach (Compositor.CompositorDrawCall drawCall
                     in GetDrawCalls(window.Compositor))
            {
                Assert.Same(source, drawCall.Texture);
                Assert.Equal(
                    1f,
                    drawCall.ImageEffect.BlurSigma);
            }

            window.Compositor.RenderOffscreen(
                visual,
                width: 10,
                height: 1,
                targetTexture: offscreenTarget,
                padding: 0f,
                dpiScale: 1f);

            Assert.Equal(1, extension.LiveBlurResourceCount);
            Assert.Equal(
                2,
                extension.PreparedLiveBlurDrawCallCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);
            byte[] offscreenPixels =
                offscreenTarget.ReadPixels();
            for (int pixel = 0; pixel < 5; pixel++)
            {
                Assert.Equal(
                    offscreenPixels[pixel * 4],
                    offscreenPixels[(pixel + 5) * 4]);
            }
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void
        PlanarImageEffectLiveGaussianReusesGpuResourcesAndRestoresRetainedPlanes()
    {
        using var window = new HeadlessWindow(10, 1);
        using var luma = new GpuTexture(
            window.Context,
            5,
            1,
            TextureFormat.R8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "Live planar Gaussian luma");
        using var chroma = new GpuTexture(
            window.Context,
            3,
            1,
            TextureFormat.RG8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "Live planar Gaussian chroma");
        luma.WritePixels(
            new byte[] { 0, 0, 255, 0, 0 });
        chroma.WritePixels(
            new byte[]
            {
                128, 128,
                128, 128,
                128, 128
            });
        var visual =
            new RepeatedLiveBlurPlanarVisual(
                luma,
                chroma);
        window.Content = visual;
        using var offscreenTarget = new GpuTexture(
            window.Context,
            10,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "Live planar Gaussian offscreen target");

        try
        {
            window.Render();

            var extension =
                Assert.IsType<ImageEffectExtensionPipeline>(
                    window.Compositor.GetExtension(
                        CompositorBuiltInExtensions
                            .ImageEffect));
            Assert.Equal(
                1,
                extension.LiveBlurResourceCount);
            Assert.Equal(
                2,
                extension.PreparedLiveBlurDrawCallCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);

            Compositor.CompositorDrawCall[] drawCalls =
                GetDrawCalls(window.Compositor);
            Assert.Equal(2, drawCalls.Length);
            foreach (Compositor.CompositorDrawCall drawCall
                     in drawCalls)
            {
                Assert.Same(luma, drawCall.Texture);
                Assert.Same(
                    chroma,
                    drawCall.ImageEffect.ChromaTexture);
                Assert.True(
                    drawCall.ImageEffect
                        .YuvConversion.HasValue);
                Assert.Equal(
                    1f,
                    drawCall.ImageEffect.BlurSigma);
            }

            byte[] firstFrame = window.ReadPixels();
            for (int pixel = 0; pixel < 5; pixel++)
            {
                int left = pixel * 4;
                int right = (pixel + 5) * 4;
                Assert.Equal(
                    firstFrame[left],
                    firstFrame[right]);
                Assert.Equal(
                    firstFrame[left + 1],
                    firstFrame[right + 1]);
                Assert.Equal(
                    firstFrame[left + 2],
                    firstFrame[right + 2]);
                Assert.Equal(
                    firstFrame[left + 3],
                    firstFrame[right + 3]);
            }
            Assert.InRange(
                Math.Abs(
                    firstFrame[0] -
                    firstFrame[16]),
                0,
                1);
            Assert.True(
                firstFrame[0] <
                firstFrame[4]);
            Assert.True(
                firstFrame[4] <
                firstFrame[8]);

            window.Render();

            Assert.True(
                window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal(
                1,
                extension.LiveBlurResourceCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);
            foreach (Compositor.CompositorDrawCall drawCall
                     in GetDrawCalls(window.Compositor))
            {
                Assert.Same(luma, drawCall.Texture);
                Assert.Same(
                    chroma,
                    drawCall.ImageEffect.ChromaTexture);
                Assert.Equal(
                    1f,
                    drawCall.ImageEffect.BlurSigma);
            }

            window.Compositor.RenderOffscreen(
                visual,
                width: 10,
                height: 1,
                targetTexture: offscreenTarget,
                padding: 0f,
                dpiScale: 1f);

            Assert.Equal(
                1,
                extension.LiveBlurResourceCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);
            byte[] offscreenPixels =
                offscreenTarget.ReadPixels();
            for (int pixel = 0; pixel < 5; pixel++)
            {
                Assert.Equal(
                    offscreenPixels[pixel * 4],
                    offscreenPixels[
                        (pixel + 5) * 4]);
            }
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public unsafe void
        P010ImageEffectLiveGaussianUsesTier1PlanesAcrossRetainedAndOffscreenPasses()
    {
        if (!OperatingSystem.IsMacOS())
        {
            return;
        }

        using var dawn =
            DawnGpuContext.CreateMetalPresentation();
        Assert.True(
            dawn.Context
                .SupportsTextureFormatsTier1);

        using var compositor = new Compositor(
            dawn.Context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with
            {
                EnableGpuHitTesting = false
            });
        using var luma = new GpuTexture(
            dawn.Context,
            5,
            1,
            ProGpuTextureFormats.R16Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "P010 retained Gaussian luma");
        using var chroma = new GpuTexture(
            dawn.Context,
            3,
            1,
            ProGpuTextureFormats.RG16Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "P010 retained Gaussian chroma");
        using var primaryTarget = new GpuTexture(
            dawn.Context,
            10,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "P010 retained Gaussian primary");
        using var offscreenTarget = new GpuTexture(
            dawn.Context,
            10,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "P010 retained Gaussian offscreen");
        luma.WritePixels<ushort>(
            [
                0,
                0,
                1023 << 6,
                0,
                0
            ]);
        chroma.WritePixels<ushort>(
            [
                512 << 6,
                512 << 6,
                512 << 6,
                512 << 6,
                512 << 6,
                512 << 6
            ]);
        var conversion =
            CreateP010FullRangeConversion();
        var visual =
            new RepeatedLiveBlurP010Visual(
                luma,
                chroma,
                conversion);
        visual.Arrange(
            new Rect(0f, 0f, 10f, 1f));

        compositor.RenderScene(
            visual,
            10,
            1,
            primaryTarget.ViewPtr);

        var extension =
            Assert.IsType<ImageEffectExtensionPipeline>(
                compositor.GetExtension(
                    CompositorBuiltInExtensions
                        .ImageEffect));
        Assert.Equal(1, extension.LiveBlurResourceCount);
        Assert.Equal(
            2,
            extension.PreparedLiveBlurDrawCallCount);
        Assert.Equal(
            1,
            extension.LiveBlurSubmissionCount);
        AssertRetainedP010DrawCalls(
            compositor,
            luma,
            chroma);
        AssertRepeatedGaussianImpulse(
            primaryTarget.ReadPixels());

        compositor.RenderScene(
            visual,
            10,
            1,
            primaryTarget.ViewPtr);

        Assert.True(compositor.Metrics.SceneCacheHit);
        Assert.Equal(1, extension.LiveBlurResourceCount);
        Assert.Equal(
            1,
            extension.LiveBlurSubmissionCount);
        AssertRetainedP010DrawCalls(
            compositor,
            luma,
            chroma);

        compositor.RenderOffscreen(
            visual,
            width: 10,
            height: 1,
            targetTexture: offscreenTarget,
            padding: 0f,
            dpiScale: 1f);

        Assert.Equal(1, extension.LiveBlurResourceCount);
        Assert.Equal(
            1,
            extension.LiveBlurSubmissionCount);
        AssertRetainedP010DrawCalls(
            compositor,
            luma,
            chroma);
        AssertRepeatedGaussianImpulse(
            offscreenTarget.ReadPixels());
    }

    private static ImageEffectYuvConversion
        CreateP010FullRangeConversion()
    {
        const float denominator = 65535f;
        const float validMaximum = 1023f * 64f;
        return new ImageEffectYuvConversion(
            new Vector4(
                0f,
                denominator / validMaximum,
                (512f * 64f) / denominator,
                denominator / validMaximum),
            new Vector4(1f, 0f, 1.5748f, 0f),
            new Vector4(
                1f,
                -0.187324f,
                -0.468124f,
                0f),
            new Vector4(1f, 1.8556f, 0f, 0f));
    }

    private static void AssertRetainedP010DrawCalls(
        Compositor compositor,
        GpuTexture luma,
        GpuTexture chroma)
    {
        Compositor.CompositorDrawCall[] drawCalls =
            GetDrawCalls(compositor);
        Assert.Equal(2, drawCalls.Length);
        foreach (Compositor.CompositorDrawCall drawCall
                 in drawCalls)
        {
            Assert.Same(luma, drawCall.Texture);
            Assert.Same(
                chroma,
                drawCall.ImageEffect.ChromaTexture);
            Assert.True(
                drawCall.ImageEffect
                    .YuvConversion.HasValue);
            Assert.Equal(
                1f,
                drawCall.ImageEffect.BlurSigma);
        }
    }

    private static void AssertRepeatedGaussianImpulse(
        byte[] pixels)
    {
        Assert.Equal(40, pixels.Length);
        for (int pixel = 0; pixel < 5; pixel++)
        {
            int left = pixel * 4;
            int right = (pixel + 5) * 4;
            Assert.Equal(
                pixels[left],
                pixels[right]);
            Assert.Equal(
                pixels[left + 1],
                pixels[right + 1]);
            Assert.Equal(
                pixels[left + 2],
                pixels[right + 2]);
            Assert.Equal(
                pixels[left + 3],
                pixels[right + 3]);
        }
        Assert.InRange(
            Math.Abs(pixels[0] - pixels[16]),
            0,
            1);
        Assert.InRange(
            Math.Abs(pixels[4] - pixels[12]),
            0,
            1);
        Assert.True(pixels[0] < pixels[4]);
        Assert.True(pixels[4] < pixels[8]);
        Assert.InRange(pixels[8], 100, 104);
        for (int pixel = 0;
             pixel < pixels.Length;
             pixel += 4)
        {
            Assert.InRange(
                Math.Abs(
                    pixels[pixel] -
                    pixels[pixel + 1]),
                0,
                1);
            Assert.InRange(
                Math.Abs(
                    pixels[pixel] -
                    pixels[pixel + 2]),
                0,
                1);
            Assert.Equal(255, pixels[pixel + 3]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void
        SphericalImageEffectLiveGaussianPreservesProjectionAndSharesSourceBlur(
            bool usePlanarSource)
    {
        using var window = new HeadlessWindow(16, 4);
        using var source = new GpuTexture(
            window.Context,
            8,
            2,
            usePlanarSource
                ? TextureFormat.R8Unorm
                : TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding |
                TextureUsage.CopyDst,
            "Spherical Gaussian source");
        using var chroma = usePlanarSource
            ? new GpuTexture(
                window.Context,
                4,
                1,
                TextureFormat.RG8Unorm,
                TextureUsage.TextureBinding |
                    TextureUsage.CopyDst,
                "Spherical Gaussian chroma")
            : null;
        if (usePlanarSource)
        {
            source.WritePixels(
                new byte[]
                {
                    32, 32, 220, 220,
                    80, 80, 140, 140,
                    32, 32, 220, 220,
                    80, 80, 140, 140
                });
            chroma!.WritePixels(
                new byte[]
                {
                    128, 128,
                    128, 128,
                    128, 128,
                    128, 128
                });
        }
        else
        {
            source.WritePixels(
                new byte[]
                {
                    255, 0, 255, 255,
                    255, 0, 255, 255,
                    255, 0, 0, 255,
                    255, 0, 0, 255,
                    0, 255, 0, 255,
                    0, 255, 0, 255,
                    0, 0, 255, 255,
                    0, 0, 255, 255,
                    255, 0, 255, 255,
                    255, 0, 255, 255,
                    255, 0, 0, 255,
                    255, 0, 0, 255,
                    0, 255, 0, 255,
                    0, 255, 0, 255,
                    0, 0, 255, 255,
                    0, 0, 255, 255
                });
        }

        var visual =
            new RepeatedLiveBlurSphericalVisual(
                source,
                chroma);
        window.Content = visual;
        using var offscreenTarget = new GpuTexture(
            window.Context,
            16,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
                TextureUsage.CopySrc,
            "Spherical Gaussian offscreen target");

        try
        {
            window.Render();

            var extension =
                Assert.IsType<ImageEffectExtensionPipeline>(
                    window.Compositor.GetExtension(
                        CompositorBuiltInExtensions
                            .ImageEffect));
            Assert.Equal(
                1,
                extension.LiveBlurResourceCount);
            Assert.Equal(
                2,
                extension.PreparedLiveBlurDrawCallCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);

            foreach (Compositor.CompositorDrawCall drawCall
                     in GetDrawCalls(window.Compositor))
            {
                Assert.Same(source, drawCall.Texture);
                Assert.Equal(
                    1f,
                    drawCall.ImageEffect.BlurSigma);
                Assert.True(
                    drawCall.ImageEffect
                        .SphericalProjection.HasValue);
                if (usePlanarSource)
                {
                    Assert.Same(
                        chroma,
                        drawCall.ImageEffect
                            .ChromaTexture);
                    Assert.True(
                        drawCall.ImageEffect
                            .YuvConversion.HasValue);
                }
            }

            byte[] firstFrame = window.ReadPixels();
            AssertSphericalPixels(
                firstFrame,
                usePlanarSource);

            window.Render();

            Assert.True(
                window.Compositor.Metrics.SceneCacheHit);
            Assert.Equal(
                1,
                extension.LiveBlurResourceCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);
            foreach (Compositor.CompositorDrawCall drawCall
                     in GetDrawCalls(window.Compositor))
            {
                Assert.Same(source, drawCall.Texture);
                Assert.True(
                    drawCall.ImageEffect
                        .SphericalProjection.HasValue);
            }

            window.Compositor.RenderOffscreen(
                visual,
                width: 16,
                height: 4,
                targetTexture: offscreenTarget,
                padding: 0f,
                dpiScale: 1f);

            Assert.Equal(
                1,
                extension.LiveBlurResourceCount);
            Assert.Equal(
                1,
                extension.LiveBlurSubmissionCount);
            AssertSphericalPixels(
                offscreenTarget.ReadPixels(),
                usePlanarSource);
        }
        finally
        {
            window.Content = null;
        }

        static void AssertSphericalPixels(
            byte[] pixels,
            bool isPlanar)
        {
            int left = ((2 * 16) + 4) * 4;
            int right = ((2 * 16) + 12) * 4;
            for (int channel = 0;
                 channel < 4;
                 channel++)
            {
                Assert.InRange(
                    Math.Abs(
                        pixels[left + channel] -
                        pixels[right + channel]),
                    0,
                    1);
            }

            if (isPlanar)
            {
                Assert.True(
                    pixels[left] >= 120,
                    $"Expected the rotated view to preserve the bright luma longitude, found {pixels[left]}.");
                Assert.InRange(
                    Math.Abs(
                        pixels[left] -
                        pixels[left + 1]),
                    0,
                    1);
                Assert.InRange(
                    Math.Abs(
                        pixels[left] -
                        pixels[left + 2]),
                    0,
                    1);
            }
            else
            {
                Assert.True(
                    pixels[left] >
                        pixels[left + 1] + 40,
                    $"Expected the rotated view to remain red-dominant instead of sampling the green center longitude; RGB=({pixels[left]}, {pixels[left + 1]}, {pixels[left + 2]}).");
            }
        }
    }

    [Theory]
    [InlineData(2.9f, 2u)]
    [InlineData(-1f, 0u)]
    [InlineData(200f, 128u)]
    public void BoxBlurParamsUseBoundedIntegerRadius(
        float radius,
        uint expectedRadius)
    {
        ComputeAccelerator.GaussianBlurParams parameters =
            ComputeAccelerator.GaussianBlurParams.Box(radius);

        Assert.Equal(0f, parameters.Sigma);
        Assert.Equal(expectedRadius, parameters.Radius);
        Assert.Equal(1u, parameters.KernelType);
        Assert.Equal(16, Marshal.SizeOf<ComputeAccelerator.GaussianBlurParams>());
    }

    [Fact]
    public void ComputeAcceleratorCreatesOnlyTheRequestedEffectFamilyAndReusesIt()
    {
        using var window = new HeadlessWindow(4, 4);
        const TextureUsage usage =
            TextureUsage.TextureBinding |
            TextureUsage.StorageBinding |
            TextureUsage.CopySrc |
            TextureUsage.CopyDst;
        using var source = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            usage,
            "Lazy compute source");
        using var temporary = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            usage,
            "Lazy compute temporary");
        using var destination = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            usage,
            "Lazy compute destination");
        using var accelerator = new ComputeAccelerator(window.Context);

        Assert.Equal(0, accelerator.CachedEffectShaderCount);
        Assert.Equal(0, accelerator.CachedEffectPipelineCount);
        Assert.Equal(0UL, accelerator.PersistentEffectParameterBufferBytes);

        byte[] pixels = new byte[4 * 4 * 4];
        for (int offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 64;
            pixels[offset + 1] = 128;
            pixels[offset + 2] = 192;
            pixels[offset + 3] = 255;
        }
        source.WritePixels(pixels);

        accelerator.ApplyGaussianBlur(source, temporary, destination, 1f);
        byte[] firstResult = destination.ReadPixels();

        Assert.Equal(2, accelerator.CachedEffectShaderCount);
        Assert.Equal(2, accelerator.CachedEffectPipelineCount);
        Assert.Equal(32UL, accelerator.PersistentEffectParameterBufferBytes);
        Assert.Contains(firstResult, static value => value != 0);

        accelerator.ApplyGaussianBlur(source, temporary, destination, 1f);

        Assert.Equal(2, accelerator.CachedEffectShaderCount);
        Assert.Equal(2, accelerator.CachedEffectPipelineCount);
        Assert.Equal(32UL, accelerator.PersistentEffectParameterBufferBytes);
        Assert.Equal(firstResult, destination.ReadPixels());

        accelerator.ApplyBoxBlur(source, temporary, destination, 1f);
        byte[] boxResult = destination.ReadPixels();

        Assert.Equal(2, accelerator.CachedEffectShaderCount);
        Assert.Equal(2, accelerator.CachedEffectPipelineCount);
        Assert.Equal(32UL, accelerator.PersistentEffectParameterBufferBytes);
        Assert.Contains(boxResult, static value => value != 0);
        Assert.NotEqual(firstResult, boxResult);
    }

    [Fact]
    public void ComputeAcceleratorLazilyCreatesEveryEffectFamilyOnFirstUse()
    {
        using var window = new HeadlessWindow(4, 4);
        const TextureUsage usage =
            TextureUsage.TextureBinding |
            TextureUsage.StorageBinding |
            TextureUsage.CopySrc |
            TextureUsage.CopyDst;
        using var source = new GpuTexture(
            window.Context, 4, 4, TextureFormat.Rgba8Unorm, usage, "Lazy effect source");
        using var secondary = new GpuTexture(
            window.Context, 4, 4, TextureFormat.Rgba8Unorm, usage, "Lazy effect secondary");
        using var temporary = new GpuTexture(
            window.Context, 4, 4, TextureFormat.Rgba8Unorm, usage, "Lazy effect temporary");
        using var destination = new GpuTexture(
            window.Context, 4, 4, TextureFormat.Rgba8Unorm, usage, "Lazy effect destination");
        using var accelerator = new ComputeAccelerator(window.Context);
        var opaquePixels = new byte[4 * 4 * 4];
        for (int offset = 0; offset < opaquePixels.Length; offset += 4)
        {
            opaquePixels[offset] = 32;
            opaquePixels[offset + 1] = 64;
            opaquePixels[offset + 2] = 96;
            opaquePixels[offset + 3] = 255;
        }
        source.WritePixels(opaquePixels);
        secondary.WritePixels(opaquePixels);

        accelerator.ApplyMorphology(source, temporary, destination, 1f, 1f, dilate: true);
        Assert.Equal(1, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyImageLighting(
            source,
            destination,
            new Vector3(2f, 2f, 4f),
            lightType: 0,
            lightTarget: Vector3.Zero,
            spotExponent: 1f,
            lightColor: Vector4.One,
            surfaceScale: 1f,
            lightingConstant: 1f,
            shininess: 8f,
            cutoffAngle: 45f,
            specular: false);
        Assert.Equal(2, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyMatrixConvolution(
            source,
            destination,
            kernelWidth: 1,
            kernelHeight: 1,
            [1f],
            gain: 1f,
            bias: 0f,
            kernelOffsetX: 0,
            kernelOffsetY: 0,
            tileMode: 0,
            convolveAlpha: true,
            tileOriginX: 0,
            tileOriginY: 0,
            tileWidth: 4,
            tileHeight: 4);
        Assert.Equal(3, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyDisplacementMap(
            source,
            secondary,
            destination,
            scale: 1f,
            xChannel: 0,
            yChannel: 1);
        Assert.Equal(4, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyArithmeticComposite(
            source,
            secondary,
            destination,
            k1: 0f,
            k2: 1f,
            k3: 0f,
            k4: 0f,
            enforcePremultipliedColor: true);
        Assert.Equal(5, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyImageBlend(
            source,
            secondary,
            destination,
            GpuBlendMode.SrcOver,
            linearRgb: true);
        Assert.Equal(6, accelerator.CachedEffectPipelineCount);

        byte[] identityTable = Enumerable.Range(0, 256).Select(static value => (byte)value).ToArray();
        accelerator.ApplyColorTable(
            source,
            destination,
            identityTable,
            identityTable,
            identityTable,
            identityTable);
        Assert.Equal(7, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyNonlinearColorFilter(
            source,
            destination,
            ReadOnlySpan<float>.Empty,
            hsla: false,
            grayscale: false,
            invertStyle: 0,
            contrast: 0f);
        Assert.Equal(8, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyMagnifier(
            source,
            destination,
            new Vector4(0f, 0f, 4f, 4f),
            new Vector4(0f, 0f, 4f, 4f),
            new Vector4(1f, 1f, 0f, 0f),
            Vector2.Zero,
            samplingMode: 0,
            cubic: Vector2.Zero);
        Assert.Equal(9, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyDropShadow(
            source,
            temporary,
            destination,
            Vector2.Zero,
            Vector4.One,
            blurRadius: 0f);
        Assert.Equal(10, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyDropShadow(
            source,
            temporary,
            destination,
            Vector2.Zero,
            Vector4.One,
            blurRadius: 2f);
        Assert.Equal(12, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyGaussianBlur(source, temporary, destination, sigma: 1f);
        Assert.Equal(14, accelerator.CachedEffectPipelineCount);

        accelerator.ApplyDropShadowAndGaussianBlur(
            source,
            temporary,
            secondary,
            destination,
            Vector2.Zero,
            Vector4.One,
            shadowBlurRadius: 1f,
            gaussianSigma: 1f);
        Assert.Equal(16, accelerator.CachedEffectPipelineCount);
        Assert.Equal(16, accelerator.CachedEffectShaderCount);

        int retainedPipelineCount = accelerator.CachedEffectPipelineCount;
        accelerator.ApplyMorphology(source, temporary, destination, 1f, 1f, dilate: true);
        Assert.Equal(retainedPipelineCount, accelerator.CachedEffectPipelineCount);
    }

    [Fact]
    public void CompositorOptionsControlEagerGpuReservations()
    {
        using var window = new HeadlessWindow(1, 1);
        var options = new CompositorOptions
        {
            GlyphAtlasSize = 256,
            InitialGlyphAtlasSize = 128,
            PathAtlasSize = 512,
            PathAtlasCpuCacheBudgetBytes = 2048,
            InitialColorGlyphAtlasSize = 32,
            GlyphUniformStagingBytes = 8 * 1024,
            GlyphCoverageStagingBytes = 16 * 1024,
            InitialVertexCount = 1024,
            InitialIndexCount = 1536,
            InitialBrushCount = 8,
            InitialTextStyleCount = 8,
            InitialGradientStopCount = 16,
            PrecompileBasePipelines = true
        };
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm, options);

        Assert.Same(options, compositor.Options);
        Assert.Equal(128u, compositor.Atlas.AtlasSize);
        Assert.Equal(32u, compositor.Atlas.ColorAtlasSize);
        Assert.Equal(8UL * 1024UL, compositor.Atlas.UniformStagingBytes);
        Assert.Equal(8UL * 1024UL, compositor.Atlas.UniformUploadBytes);
        Assert.Equal(16UL * 1024UL, compositor.Atlas.CoverageStagingBytes);
        Assert.Equal(512u, compositor.PathAtlas.AtlasSize);
        Assert.Equal(2048, compositor.PathAtlas.CompiledPathCacheBudgetBytes);
        Assert.Equal(
            options.InitialVertexCount * (uint)Marshal.SizeOf<VectorVertex>(),
            GetCompositorField<GpuBuffer>(compositor, "_vectorVertexBuffer").Size);
        Assert.Equal(
            options.InitialIndexCount * sizeof(uint),
            GetCompositorField<GpuBuffer>(compositor, "_vectorIndexBuffer").Size);
        Assert.Equal(
            options.InitialBrushCount * (uint)Marshal.SizeOf<GpuBrush>(),
            GetCompositorField<GpuBuffer>(compositor, "_brushesStorageBuffer").Size);
        Assert.Equal(
            options.InitialTextStyleCount * (uint)Marshal.SizeOf<GpuTextStyle>(),
            GetCompositorField<GpuBuffer>(compositor, "_textStylesStorageBuffer").Size);
        Assert.Equal(
            options.InitialGradientStopCount * (uint)Marshal.SizeOf<GpuGradientStop>(),
            GetCompositorField<GpuBuffer>(compositor, "_gradientStopsStorageBuffer").Size);
        Assert.Equal(
            GetCompositorField<GpuBuffer>(compositor, "_uniformBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_brushesStorageBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_textStylesStorageBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_gradientStopsStorageBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_vectorVertexBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_vectorIndexBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_textVertexBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_textureVertexBuffer").AllocatedSize +
            GetCompositorField<GpuBuffer>(compositor, "_textureIndexBuffer").AllocatedSize,
            compositor.PersistentSceneBufferBytes);
        RenderPipelineCache pipelineCache =
            GetPrivateField<RenderPipelineCache>(compositor, "_pipelineCache");
        Assert.Equal(4, pipelineCache.ShaderCount);
        Assert.Equal(8, pipelineCache.RenderPipelineCount);
    }

    [Fact]
    public void CompactColorGlyphMaximumClampsTheDefaultInitialReservation()
    {
        using var window = new HeadlessWindow(1, 1);
        var options = CompositorOptions.Default with
        {
            ColorGlyphAtlasSize = 32
        };
        using var compositor = new Compositor(
            window.Context,
            TextureFormat.Rgba8Unorm,
            options);

        Assert.Equal(32u, compositor.Atlas.ColorAtlasSize);
        Assert.Equal(32u, compositor.Atlas.MaxColorAtlasSize);
    }

    [Fact]
    public unsafe void CompactSceneBuffersGrowOnceForLargerRetainedWorkloads()
    {
        using var window = new HeadlessWindow(64, 64);
        using var target = new GpuTexture(
            window.Context,
            64,
            64,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "Compact scene-buffer growth target");
        var options = CompositorOptions.Default with
        {
            InitialVertexCount = 16,
            InitialIndexCount = 24,
            InitialBrushCount = 4,
            InitialGradientStopCount = 4,
            EnableGpuHitTesting = false
        };
        using var compositor = new Compositor(
            window.Context,
            TextureFormat.Rgba8Unorm,
            options);
        var visual = new DrawingVisual();
        for (int index = 0; index < 300; index++)
        {
            float phase = index / 300f;
            visual.Context.DrawRectangle(
                new LinearGradientBrush(
                    Vector2.Zero,
                    Vector2.One,
                    [
                        new GradientStop(new Vector4(phase, 0.4f, 0.8f, 1f), 0f),
                        new GradientStop(new Vector4(0.2f, phase, 0.6f, 1f), 1f)
                    ]),
                null,
                new Rect(index % 60, index / 60, 4, 4));
        }

        compositor.RenderScene(visual, 64, 64, target.ViewPtr);
        byte[] pixels = target.ReadPixels();
        bool hasVisiblePixel = false;
        for (int offset = 3; offset < pixels.Length; offset += 4)
        {
            if (pixels[offset] == 0)
            {
                continue;
            }

            hasVisiblePixel = true;
            break;
        }
        Assert.True(hasVisiblePixel);

        GpuBuffer vectorBuffer =
            GetCompositorField<GpuBuffer>(compositor, "_vectorVertexBuffer");
        uint grownSize = vectorBuffer.Size;
        Assert.True(grownSize > options.InitialVertexCount * (uint)Marshal.SizeOf<VectorVertex>());
        Assert.True(
            grownSize >=
            (uint)compositor.Metrics.VectorVerticesCount * (uint)Marshal.SizeOf<VectorVertex>());
        GpuBuffer brushBuffer =
            GetCompositorField<GpuBuffer>(compositor, "_brushesStorageBuffer");
        GpuBuffer gradientBuffer =
            GetCompositorField<GpuBuffer>(compositor, "_gradientStopsStorageBuffer");
        uint grownBrushSize = brushBuffer.Size;
        uint grownGradientSize = gradientBuffer.Size;
        Assert.True(grownBrushSize >= 300u * (uint)Marshal.SizeOf<GpuBrush>());
        Assert.True(grownGradientSize >= 600u * (uint)Marshal.SizeOf<GpuGradientStop>());
        Assert.Equal((ulong)grownBrushSize, compositor.Metrics.BrushStorageBufferBytes);
        Assert.Equal((ulong)grownGradientSize, compositor.Metrics.GradientStopStorageBufferBytes);
        Assert.Equal(300, compositor.Metrics.ActiveBrushCount);
        Assert.Equal(600, compositor.Metrics.ActiveGradientStopCount);
        Assert.Equal(0UL, compositor.Metrics.EffectParameterBufferBytes);
        Assert.Equal(0, compositor.Metrics.EffectShaderCount);
        Assert.Equal(0, compositor.Metrics.EffectPipelineCount);
        Assert.Equal(1, compositor.Metrics.SceneShaderCount);
        Assert.Equal(1, compositor.Metrics.SceneRenderPipelineCount);
        Assert.Equal(0, compositor.Metrics.SceneComputePipelineCount);
        Assert.Null(compositor.LastHitTestIndex);

        compositor.RenderScene(visual, 64, 64, target.ViewPtr);

        Assert.Equal(grownSize, vectorBuffer.Size);
        Assert.Equal(grownSize, GetCompositorField<GpuBuffer>(compositor, "_vectorVertexBuffer").Size);
        Assert.Equal(grownBrushSize, brushBuffer.Size);
        Assert.Equal(grownGradientSize, gradientBuffer.Size);
    }

    [Fact]
    public unsafe void CompositorPublishesTheLastIndexAgainForTheSameHitContent()
    {
        using var window = new HeadlessWindow(40, 40);
        using var target = new GpuTexture(
            window.Context,
            40,
            40,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "GPU Hit Test Reuse Target");
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm);
        var visual = new DrawingVisual();
        visual.Context.DrawRectangle(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, new Rect(0f, 0f, 20f, 20f));

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        var index = compositor.LastHitTestIndex;
        var deviceIndex = compositor.LastHitTestDeviceIndex;
        Assert.NotNull(index);
        Assert.NotNull(deviceIndex);

        // A new size compiles the scene again; its hit-test content is the same.
        compositor.RenderScene(visual, 36, 36, target.ViewPtr);
        Assert.Same(index, compositor.LastHitTestIndex);
        Assert.Same(deviceIndex, compositor.LastHitTestDeviceIndex);
        Assert.True(compositor.TryHitTestPoint(new Vector2(10f, 10f), out var hit) && hit.HasHit);

        visual.Context.Clear();
        visual.Context.DrawRectangle(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, new Rect(0f, 0f, 30f, 30f));
        compositor.RenderScene(visual, 40, 40, target.ViewPtr);
        Assert.NotNull(compositor.LastHitTestIndex);
        Assert.NotSame(index, compositor.LastHitTestIndex);
        Assert.NotSame(deviceIndex, compositor.LastHitTestDeviceIndex);
        Assert.True(compositor.TryHitTestPoint(new Vector2(25f, 25f), out hit) && hit.HasHit);
    }

    [Fact]
    public unsafe void CompositorSharesTheUnchangedArraysOfTheLastIndexWhenHitContentChanges()
    {
        using var window = new HeadlessWindow(60, 60);
        using var target = new GpuTexture(window.Context, 60, 60, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "GPU Hit Test Share Target");
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm);
        var brush = new SolidColorBrush(Vector4.One);
        var visual = new DrawingVisual();
        void Draw(bool otherHalf, float rectangleSize)
        {
            visual.Context.Clear();
            visual.Context.DrawPath(brush, null, otherHalf
                ? HitTestTriangle(new(20f, 20f), new(0f, 20f), new(20f, 0f))
                : HitTestTriangle(new(0f, 0f), new(20f, 0f), new(0f, 20f)));
            visual.Context.DrawRectangle(brush, null, new Rect(30f, 30f, rectangleSize, rectangleSize));
        }

        Draw(otherHalf: false, rectangleSize: 10f);
        compositor.RenderScene(visual, 60, 60, target.ViewPtr);
        var first = compositor.LastHitTestIndex!;
        Assert.NotEqual(0, first.PathSegmentSpan.Length);

        // Only the rectangle changed: other primitives, the same path segments.
        Draw(otherHalf: false, rectangleSize: 20f);
        compositor.RenderScene(visual, 60, 60, target.ViewPtr);
        var second = compositor.LastHitTestIndex!;
        Assert.NotSame(first, second);
        Assert.False(first.PrimitiveSpan == second.PrimitiveSpan);
        Assert.True(first.PathSegmentSpan == second.PathSegmentSpan);
        Assert.True(HitsAt(compositor, 3f, 3f));
        Assert.False(HitsAt(compositor, 17f, 17f));
        Assert.True(HitsAt(compositor, 45f, 45f));

        // Only the triangle's edges changed: the same primitives and tree, other path segments.
        Draw(otherHalf: true, rectangleSize: 20f);
        compositor.RenderScene(visual, 60, 60, target.ViewPtr);
        var third = compositor.LastHitTestIndex!;
        Assert.NotSame(second, third);
        Assert.True(second.PrimitiveSpan == third.PrimitiveSpan);
        Assert.True(second.NodeSpan == third.NodeSpan);
        Assert.True(second.PrimitiveIndexSpan == third.PrimitiveIndexSpan);
        Assert.False(second.PathSegmentSpan == third.PathSegmentSpan);
        Assert.False(HitsAt(compositor, 3f, 3f));
        Assert.True(HitsAt(compositor, 17f, 17f));
        Assert.True(HitsAt(compositor, 45f, 45f));

        // Both changed: nothing to take.
        Draw(otherHalf: false, rectangleSize: 10f);
        compositor.RenderScene(visual, 60, 60, target.ViewPtr);
        var fourth = compositor.LastHitTestIndex!;
        Assert.False(third.PrimitiveSpan == fourth.PrimitiveSpan);
        Assert.False(third.PathSegmentSpan == fourth.PathSegmentSpan);
        Assert.True(HitsAt(compositor, 3f, 3f));
        Assert.False(HitsAt(compositor, 45f, 45f));
    }

    private static PathGeometry HitTestTriangle(Vector2 a, Vector2 b, Vector2 c)
    {
        var path = new PathGeometry();
        var figure = new PathFigure(a, isClosed: true);
        figure.Segments.Add(new LineSegment(b));
        figure.Segments.Add(new LineSegment(c));
        path.Figures.Add(figure);
        return path;
    }

    private static bool HitsAt(Compositor compositor, float x, float y) =>
        compositor.TryHitTestPoint(new Vector2(x, y), out var hit) && hit.HasHit;

    [Fact]
    public unsafe void CompositorBuildsANewIndexWhenOnlyThePathSegmentsDiffer()
    {
        using var window = new HeadlessWindow(40, 40);
        using var target = new GpuTexture(window.Context, 40, 40, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "GPU Hit Test Reuse Target");
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm);
        var visual = new DrawingVisual();
        // Two halves of one square: the same bounds, segment count and fill rule, different edges.
        visual.Context.DrawPath(new SolidColorBrush(Vector4.One), null, HitTestTriangle(new(0f, 0f), new(20f, 0f), new(0f, 20f)));
        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        var first = compositor.LastHitTestIndex!;
        Assert.True(HitsAt(compositor, 3f, 3f));
        Assert.False(HitsAt(compositor, 17f, 17f));

        visual.Context.Clear();
        visual.Context.DrawPath(new SolidColorBrush(Vector4.One), null, HitTestTriangle(new(20f, 20f), new(0f, 20f), new(20f, 0f)));
        compositor.RenderScene(visual, 36, 36, target.ViewPtr);
        var second = compositor.LastHitTestIndex!;

        Assert.True(MemoryMarshal.AsBytes(first.PrimitiveSpan).SequenceEqual(MemoryMarshal.AsBytes(second.PrimitiveSpan)));
        Assert.NotSame(first, second);
        Assert.True(HitsAt(compositor, 17f, 17f));
        Assert.False(HitsAt(compositor, 3f, 3f));
    }

    [Fact]
    public unsafe void CompositorDoesNotPublishAnOlderIndexAfterTheContentChangedAndChangedBack()
    {
        using var window = new HeadlessWindow(40, 40);
        using var target = new GpuTexture(window.Context, 40, 40, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "GPU Hit Test Reuse Target");
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm);
        var visual = new DrawingVisual();
        void Draw(float size)
        {
            visual.Context.Clear();
            visual.Context.DrawRectangle(new SolidColorBrush(Vector4.One), null, new Rect(0f, 0f, size, size));
        }

        Draw(10f);
        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        Assert.False(HitsAt(compositor, 20f, 20f));

        Draw(30f);
        compositor.RenderScene(visual, 36, 36, target.ViewPtr);
        var large = compositor.LastHitTestIndex;
        Assert.True(HitsAt(compositor, 20f, 20f));

        Draw(10f);
        compositor.RenderScene(visual, 40, 40, target.ViewPtr);
        Assert.NotSame(large, compositor.LastHitTestIndex);
        Assert.True(HitsAt(compositor, 5f, 5f));
        Assert.False(HitsAt(compositor, 20f, 20f));
    }

    private sealed class SquareOrFailureVisual : Visual
    {
        public bool Fail;

        public override void OnRender(DrawingContext context)
        {
            if (Fail)
                throw new InvalidOperationException("The visual failed to render.");
            context.DrawRectangle(new SolidColorBrush(Vector4.One), null, new Rect(0f, 0f, 20f, 20f));
        }
    }

    [Fact]
    public unsafe void CompositorPublishesNothingAfterAFrameThatFailedToCompileAndTheLastIndexAfterIt()
    {
        using var window = new HeadlessWindow(40, 40);
        using var target = new GpuTexture(window.Context, 40, 40, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "GPU Hit Test Reuse Target");
        using var compositor = new Compositor(window.Context, TextureFormat.Rgba8Unorm);
        var visual = new SquareOrFailureVisual();

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);
        var index = compositor.LastHitTestIndex;
        var deviceIndex = compositor.LastHitTestDeviceIndex;
        Assert.NotNull(index);
        Assert.NotNull(deviceIndex);

        // Two failed frames in a row: the second starts with nothing published.
        visual.Fail = true;
        for (uint size = 34; size <= 36; size += 2)
        {
            visual.Invalidate();
            Assert.IsType<InvalidOperationException>(
                Record.Exception(() => compositor.RenderScene(visual, size, size, target.ViewPtr)));
            Assert.Null(compositor.LastHitTestIndex);
            Assert.Null(compositor.LastHitTestDeviceIndex);
            Assert.False(compositor.TryHitTestPoint(new Vector2(10f, 10f), out _));
        }

        visual.Fail = false;
        visual.Invalidate();
        compositor.RenderScene(visual, 38, 38, target.ViewPtr);
        Assert.Same(index, compositor.LastHitTestIndex);
        Assert.Same(deviceIndex, compositor.LastHitTestDeviceIndex);
        Assert.True(HitsAt(compositor, 10f, 10f));
        Assert.False(HitsAt(compositor, 30f, 30f));
    }

    [Fact]
    public unsafe void CompositorPublishesARightIndexAfterAFrameThatFailedAfterCompiling()
    {
        using var window = new HeadlessWindow(96, 96);
        using var target = new GpuTexture(window.Context, 96, 96, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc, "GPU Hit Test Reuse Target");
        using var compositor = new Compositor(
            window.Context, TextureFormat.Rgba8Unorm, CompositorOptions.Default with { PathAtlasSize = 64 });
        var visual = new DrawingVisual();
        void DrawSquare()
        {
            visual.Context.Clear();
            visual.Context.DrawRectangle(new SolidColorBrush(Vector4.One), null, new Rect(0f, 0f, 20f, 20f));
        }

        DrawSquare();
        compositor.RenderScene(visual, 90, 90, target.ViewPtr);
        var index = compositor.LastHitTestIndex;

        // A path larger than the path atlas fails the frame after its index was published.
        visual.Context.DrawPath(new SolidColorBrush(Vector4.One), null, HitTestTriangle(new(0f, 0f), new(80f, 0f), new(40f, 80f)));
        Assert.IsAssignableFrom<InvalidOperationException>(
            Record.Exception(() => compositor.RenderScene(visual, 92, 92, target.ViewPtr)));
        Assert.NotNull(compositor.LastHitTestIndex);
        Assert.NotSame(index, compositor.LastHitTestIndex);

        DrawSquare();
        compositor.RenderScene(visual, 94, 94, target.ViewPtr);
        Assert.NotNull(compositor.LastHitTestDeviceIndex);
        Assert.True(HitsAt(compositor, 10f, 10f));
        Assert.False(HitsAt(compositor, 40f, 30f));
    }

    [Fact]
    public unsafe void CompositorCanDisableGpuHitTestIndexCompilation()
    {
        using var window = new HeadlessWindow(32, 32);
        using var target = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc,
            "GPU Hit Test Disabled Target");
        using var compositor = new Compositor(
            window.Context,
            TextureFormat.Rgba8Unorm,
            CompositorOptions.Default with { EnableGpuHitTesting = false });
        var visual = new DrawingVisual();
        visual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            null,
            new Rect(0f, 0f, 32f, 32f));

        compositor.RenderScene(visual, 32, 32, target.ViewPtr);

        Assert.Null(compositor.LastHitTestIndex);
        Assert.Null(compositor.LastHitTestDeviceIndex);
    }

    [Fact]
    public void RichTextBlockReusesCommandsUntilContentIsInvalidated()
    {
        var font = new TtfFont(BuildMissingGlyphOutlineFont());
        var block = new RichTextBlock
        {
            Font = font,
            FontSize = 14f,
            Foreground = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f))
        };
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run("abc"));
        block.Measure(new Vector2(200f, 50f));
        block.Arrange(new Rect(0f, 0f, 200f, 50f));

        var first = new DrawingContext();
        block.OnRender(first);
        var firstText = Assert.Single(first.Commands, command => command.Type == RenderCommandType.DrawText).Text;

        var second = new DrawingContext();
        block.OnRender(second);
        var secondText = Assert.Single(second.Commands, command => command.Type == RenderCommandType.DrawText).Text;
        Assert.Same(firstText, secondText);

        var green = new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f));
        block.Foreground = green;
        block.Measure(new Vector2(200f, 50f));
        block.Arrange(new Rect(0f, 0f, 200f, 50f));
        var updated = new DrawingContext();
        block.OnRender(updated);

        Assert.Same(
            green,
            Assert.Single(updated.Commands, command => command.Type == RenderCommandType.DrawText).Brush);
    }

    [Fact]
    public void OwnedRichTextCommandCacheRendersThroughCompositor()
    {
        var font = InterFontFamily.Regular;
        using var window = new HeadlessWindow(320, 64);
        var block = new RichTextBlock
        {
            Font = font,
            FontSize = 20f,
            Foreground = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f))
        };
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Bold(
            new Microsoft.UI.Xaml.Documents.Run("WebGPU 3D Mesh Viewer")));
        window.Content = block;

        window.Render();
        window.Render();

        Assert.Contains(
            GetDrawCalls(window.Compositor),
            drawCall => drawCall.Type == Compositor.DrawCallType.Text && drawCall.IndexCount > 0);
        byte[] pixels = window.ReadPixels();
        Assert.Contains(
            Enumerable.Range(0, pixels.Length / 4),
            pixel => pixels[pixel * 4] > 160 && pixels[pixel * 4 + 1] < 80);
    }

    [Fact]
    public void RichTextSelectionOverlayReusesRetainedTextCommands()
    {
        var block = new RichTextBlock
        {
            Font = InterFontFamily.Regular,
            FontSize = 20f,
            Foreground = new SolidColorBrush(Vector4.One)
        };
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run("Retained selection text"));
        block.Measure(new Vector2(320f, 64f));
        block.Arrange(new Rect(0f, 0f, 320f, 64f));

        DrawingContext first = ((IOwnedRenderCommandCache)block).GetOrUpdateRenderCommandCache();
        string[] firstText = first.Commands
            .Where(static command => command.Type == RenderCommandType.DrawText)
            .Select(static command => command.Text!)
            .ToArray();
        Assert.NotEmpty(firstText);
        FieldInfo selectionCacheField = typeof(RichTextBlock).GetField(
            "_selectionRenderCommandCache",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        Assert.Null(selectionCacheField.GetValue(block));

        block.SelectionStart = 0;
        block.SelectionLength = 8;
        block.InvalidateSelectionRendering();
        DrawingContext selected = ((IOwnedRenderCommandCache)block).GetOrUpdateRenderCommandCache();
        string[] selectedText = selected.Commands
            .Where(static command => command.Type == RenderCommandType.DrawText)
            .Select(static command => command.Text!)
            .ToArray();
        int selectionIndex = selected.Commands.FindIndex(
            static command => command.Type == RenderCommandType.DrawRect && command.Brush is not null);
        int textIndex = selected.Commands.FindIndex(
            static command => command.Type == RenderCommandType.DrawText);

        Assert.Equal(firstText.Length, selectedText.Length);
        for (int index = 0; index < firstText.Length; index++)
            Assert.Same(firstText[index], selectedText[index]);
        Assert.InRange(selectionIndex, 0, textIndex - 1);
        Assert.NotNull(selectionCacheField.GetValue(block));
    }

    [Fact]
    public void NestedOwnedRichTextCommandCacheRendersThroughCompositor()
    {
        var block = new RichTextBlock
        {
            Font = InterFontFamily.Regular,
            FontSize = 20f,
            Foreground = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f))
        };
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Bold(
            new Microsoft.UI.Xaml.Documents.Run("Nested rich text")));
        var stack = new StackPanel { Padding = new Thickness(12f) };
        stack.AddChild(block);
        var scrollViewer = new ScrollViewer { Content = stack };
        using var window = new HeadlessWindow(320, 64);
        window.Content = scrollViewer;

        window.Render();
        window.Render();

        DrawingContext ownedCommands = ((IOwnedRenderCommandCache)block).GetOrUpdateRenderCommandCache();
        Assert.Contains(ownedCommands.Commands, command => command.Type == RenderCommandType.DrawText);
        Assert.Contains(
            GetDrawCalls(window.Compositor),
            drawCall => drawCall.Type == Compositor.DrawCallType.Text && drawCall.IndexCount > 0);
        byte[] pixels = window.ReadPixels();
        Assert.Contains(
            Enumerable.Range(0, pixels.Length / 4),
            pixel => pixels[pixel * 4] > 160 && pixels[pixel * 4 + 1] < 80);
    }

    [Fact]
    public void CompatibilityShimsReuseIsolatedCompositorScopes()
    {
        var previous = WgpuContext.Current;
        using var context = new WgpuContext();
        context.Initialize(null);
        try
        {
            WgpuContext.Current = context;
            using var surface = SKSurface.Create(
                new SKImageInfo(2, 2, SKColorType.Rgba8888, SKAlphaType.Premul));
            using var bitmap = new GdiBitmap(2, 2);

            var surfaceCompositor = GetSkiaSurfaceCompositor(context);
            var gdiCompositor = GetGdiBitmapCompositor(bitmap);
            var wpfCompositor = GetWpfCompositor();

            Assert.Same(gdiCompositor, GetGdiBitmapCompositor(bitmap));
            Assert.Same(wpfCompositor, GetWpfCompositor());
            Assert.NotSame(surfaceCompositor, gdiCompositor);
            Assert.NotSame(surfaceCompositor, wpfCompositor);
            Assert.NotSame(gdiCompositor, wpfCompositor);
        }
        finally
        {
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void GpuTextureWritePixelsSubRectRejectsOutOfBoundsRectBeforeUpload()
    {
        using var window = new HeadlessWindow(2, 2);
        using var texture = new GpuTexture(
            window.Context,
            2,
            2,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "SubRect Bounds Texture");

        var pixels = new byte[2 * 2 * 4];
        var exception = Assert.Throws<System.ArgumentOutOfRangeException>(
            () => texture.WritePixelsSubRect(pixels, x: 1, y: 1, subWidth: 2, subHeight: 2));

        Assert.Equal("pixels", exception.ParamName);
        Assert.Equal(1u, texture.Generation);
    }

    [Fact]
    public void GpuTextureWritePixelsSubRectTargetsRequestedArrayLayer()
    {
        using var window = new HeadlessWindow(2, 2);
        using var texture = new GpuTexture(
            window.Context,
            2,
            2,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst | TextureUsage.CopySrc,
            "SubRect Array Layer Texture",
            depthOrArrayLayers: 2);
        byte[] layer0Pixels =
        [
            10, 20, 30, 255, 40, 50, 60, 255,
            70, 80, 90, 255, 100, 110, 120, 255
        ];
        byte[] layer1Pixels =
        [
            200, 10, 20, 255, 20, 200, 10, 255,
            10, 20, 200, 255, 240, 240, 240, 255
        ];

        texture.WritePixelsSubRect(layer0Pixels, x: 0, y: 0, subWidth: 2, subHeight: 2, arrayLayer: 0);
        texture.WritePixelsSubRect(layer1Pixels, x: 0, y: 0, subWidth: 2, subHeight: 2, arrayLayer: 1);

        var pixels = texture.ReadPixels();
        Assert.Equal(layer0Pixels, pixels[..16]);
        Assert.Equal(layer1Pixels, pixels[16..32]);

        var exception = Assert.Throws<System.ArgumentOutOfRangeException>(
            () => texture.WritePixelsSubRect(layer1Pixels, x: 0, y: 0, subWidth: 2, subHeight: 2, arrayLayer: 2));
        Assert.Equal("arrayLayer", exception.ParamName);
    }

    [Fact]
    public void GpuTextureWritePixelsSubRectTargetsRequestedMipLevel()
    {
        using var window = new HeadlessWindow(4, 4);
        using var texture = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst | TextureUsage.CopySrc,
            "SubRect Mip Texture",
            mipLevelCount: 2);
        byte[] mipPixels =
        [
            255, 0, 0, 255, 0, 255, 0, 255,
            0, 0, 255, 255, 255, 255, 255, 255
        ];

        texture.WritePixelsSubRect(mipPixels, x: 0, y: 0, subWidth: 2, subHeight: 2, mipLevel: 1);

        Assert.Equal(2u, texture.MipLevelCount);
        Assert.Equal(mipPixels, texture.ReadPixels(mipLevel: 1));

        var exception = Assert.Throws<System.ArgumentOutOfRangeException>(
            () => texture.WritePixelsSubRect(mipPixels, x: 0, y: 0, subWidth: 2, subHeight: 2, mipLevel: 2));
        Assert.Equal("mipLevel", exception.ParamName);
    }

    [Fact]
    public void GpuTextureCopyFromCopiesAllMipLevels()
    {
        using var window = new HeadlessWindow(4, 4);
        using var source = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.CopySrc | TextureUsage.CopyDst,
            "Mipped Copy Source",
            mipLevelCount: 2);
        using var destination = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.CopySrc | TextureUsage.CopyDst,
            "Mipped Copy Destination",
            mipLevelCount: 2);
        byte[] mip0Pixels =
        [
            1, 2, 3, 255, 4, 5, 6, 255, 7, 8, 9, 255, 10, 11, 12, 255,
            13, 14, 15, 255, 16, 17, 18, 255, 19, 20, 21, 255, 22, 23, 24, 255,
            25, 26, 27, 255, 28, 29, 30, 255, 31, 32, 33, 255, 34, 35, 36, 255,
            37, 38, 39, 255, 40, 41, 42, 255, 43, 44, 45, 255, 46, 47, 48, 255
        ];
        byte[] mip1Pixels =
        [
            100, 0, 0, 255, 0, 100, 0, 255,
            0, 0, 100, 255, 100, 100, 100, 255
        ];

        source.WritePixels(mip0Pixels);
        source.WritePixels(mip1Pixels, mipLevel: 1);
        destination.CopyFrom(source);

        Assert.Equal(mip0Pixels, destination.ReadPixels());
        Assert.Equal(mip1Pixels, destination.ReadPixels(mipLevel: 1));
    }

    [Fact]
    public void GpuTextureCopyBaseLevelFromPreservesDestinationMipLevels()
    {
        using var window = new HeadlessWindow(4, 4);
        using var source = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.CopySrc | TextureUsage.CopyDst,
            "Base-Level Copy Source");
        using var destination = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.CopySrc | TextureUsage.CopyDst,
            "Base-Level Copy Destination",
            mipLevelCount: 2);
        var sourcePixels = Enumerable.Range(0, 4 * 4)
            .SelectMany(index => new byte[] { (byte)index, 20, 30, 255 })
            .ToArray();
        byte[] preservedMip =
        [
            100, 0, 0, 255, 0, 100, 0, 255,
            0, 0, 100, 255, 100, 100, 100, 255
        ];

        source.WritePixels(sourcePixels);
        destination.WritePixels(preservedMip, mipLevel: 1);
        destination.CopyBaseLevelFrom(source);

        Assert.Equal(sourcePixels, destination.ReadPixels());
        Assert.Equal(preservedMip, destination.ReadPixels(mipLevel: 1));
    }

    [Fact]
    public void GpuTextureGenerateMipmaps2DLinearDownsamplesEachLevel()
    {
        using var window = new HeadlessWindow(4, 4);
        using var texture = new GpuTexture(
            window.Context,
            4,
            4,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.RenderAttachment |
                TextureUsage.CopySrc | TextureUsage.CopyDst,
            "Linear Mipmap Texture",
            mipLevelCount: 3);
        byte[] basePixels =
        [
            255, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255,
            255, 0, 0, 255, 255, 0, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255,
            0, 0, 255, 255, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255,
            0, 0, 255, 255, 0, 0, 255, 255, 255, 255, 255, 255, 255, 255, 255, 255
        ];

        texture.WritePixels(basePixels);
        texture.GenerateMipmaps2DLinear();

        Assert.Equal(
            new byte[]
            {
                255, 0, 0, 255, 0, 255, 0, 255,
                0, 0, 255, 255, 255, 255, 255, 255
            },
            texture.ReadPixels(mipLevel: 1));
        var finalMip = texture.ReadPixels(mipLevel: 2);
        Assert.InRange(finalMip[0], (byte)127, (byte)128);
        Assert.InRange(finalMip[1], (byte)127, (byte)128);
        Assert.InRange(finalMip[2], (byte)127, (byte)128);
        Assert.Equal(255, finalMip[3]);
    }

    [Fact]
    public void GpuTextureWritePixelsAndReadPixelsUseNativeFormatStride()
    {
        using var window = new HeadlessWindow(2, 1);
        using var texture = new GpuTexture(
            window.Context,
            2,
            1,
            TextureFormat.Rgba32float,
            TextureUsage.CopyDst | TextureUsage.CopySrc,
            "Wide Format Texture");
        byte[] pixels =
        [
            0, 0, 128, 63, 0, 0, 0, 64, 0, 0, 64, 64, 0, 0, 128, 64,
            0, 0, 160, 64, 0, 0, 192, 64, 0, 0, 224, 64, 0, 0, 0, 65
        ];

        texture.WritePixels(pixels);

        Assert.Equal(pixels, texture.ReadPixels());
    }

    [Fact]
    public void DrawCallScissorPreservesNonEmptySubpixelClips()
    {
        var subpixel = InvokeTryComputeScissorRect(
            new Rect(0.2f, 0.2f, 0.4f, 0.4f),
            dpiScale: 1f,
            viewportX: 0,
            viewportY: 0,
            targetWidth: 16,
            targetHeight: 16);

        Assert.True(subpixel.Result);
        Assert.Equal(0u, subpixel.X);
        Assert.Equal(0u, subpixel.Y);
        Assert.Equal(1u, subpixel.Width);
        Assert.Equal(1u, subpixel.Height);

        var offsetAndScaled = InvokeTryComputeScissorRect(
            new Rect(3.2f, 4.25f, 0.4f, 0.4f),
            dpiScale: 2f,
            viewportX: 5,
            viewportY: 7,
            targetWidth: 32,
            targetHeight: 32);

        Assert.True(offsetAndScaled.Result);
        Assert.Equal(11u, offsetAndScaled.X);
        Assert.Equal(15u, offsetAndScaled.Y);
        Assert.Equal(2u, offsetAndScaled.Width);
        Assert.Equal(2u, offsetAndScaled.Height);

        Assert.False(InvokeTryComputeScissorRect(
            new Rect(20f, 0f, 1f, 1f),
            dpiScale: 1f,
            viewportX: 0,
            viewportY: 0,
            targetWidth: 16,
            targetHeight: 16).Result);
        Assert.False(InvokeTryComputeScissorRect(
            new Rect(1f, 1f, 0f, 4f),
            dpiScale: 1f,
            viewportX: 0,
            viewportY: 0,
            targetWidth: 16,
            targetHeight: 16).Result);
    }

    [Fact]
    public void RenderOffscreenBumpsTargetGenerationForWpfShaderEffectCache()
    {
        using var window = new HeadlessWindow(16, 16);
        using var target = new GpuTexture(
            window.Context,
            16,
            16,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.TextureBinding,
            "Offscreen Generation Texture");
        var visual = new DrawingVisual();
        visual.Context.DrawRectangle(
            new SolidColorBrush(new Vector4(0.2f, 0.4f, 0.8f, 1f)),
            pen: null,
            new Rect(0f, 0f, 16f, 16f));
        var parameters = new WpfShaderEffectParams
        {
            Samplers = new[]
            {
                new WpfShaderEffectSampler(1, target, TextureSamplingMode.Nearest)
            }
        };
        var effect = new WpfShaderEffect(parameters);
        var initialGeneration = target.Generation;
        var initialCacheKey = GetRenderCacheKey(effect);

        window.Compositor.RenderOffscreen(
            visual,
            width: 16,
            height: 16,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);

        Assert.True(target.Generation > initialGeneration);
        Assert.NotEqual(initialCacheKey, GetRenderCacheKey(effect));
    }

    [Fact]
    public void MaskTexturePoolSkipsDisposedTextures()
    {
        using var window = new HeadlessWindow(32, 32);
        var maskTexturePool = GetMaskTexturePool(window.Compositor);
        var disposedTexture = new GpuTexture(
            window.Context,
            32,
            32,
            TextureFormat.R8Unorm,
            TextureUsage.TextureBinding | TextureUsage.RenderAttachment | TextureUsage.CopyDst,
            "Disposed Mask Pool Entry");
        disposedTexture.Dispose();
        maskTexturePool.Add(disposedTexture);

        var texture = InvokeGetMaskTexture(window.Compositor, 32, 32);
        try
        {
            Assert.NotSame(disposedTexture, texture);
            Assert.False(texture.IsDisposed);
            Assert.DoesNotContain(maskTexturePool, candidate => candidate.Id == disposedTexture.Id);
        }
        finally
        {
            texture.Dispose();
        }
    }

    [Fact]
    public void MaskTexturePoolReleasesSurplusReturnedTextures()
    {
        using var window = new HeadlessWindow(
            128,
            48,
            CompositorOptions.Default with { MaximumPooledMaskTextures = 2 });
        window.Content = new TextureOpacityMaskDemandVisual();

        window.Render();

        Assert.Equal(2, GetMaskTexturePool(window.Compositor).Count);
        Assert.Equal(2, window.Compositor.Metrics.MaskBindGroupCount);
        Assert.Equal(2, window.Compositor.Metrics.MaskRenderBindGroupCount);
        Assert.True(window.Compositor.Metrics.MaskTexturePeakDemand >= 2);
    }

    [Fact]
    public void MaskTexturePoolDropsHistoricalSizeVariantsToRecentDemand()
    {
        using var window = new HeadlessWindow(
            64,
            64,
            CompositorOptions.Default with { MaximumPooledMaskTextures = 128 });
        var maskTexturePool = GetMaskTexturePool(window.Compositor);
        var historicalTextures = new List<GpuTexture>();
        for (uint size = 1; size <= 40; size++)
        {
            var texture = new GpuTexture(
                window.Context,
                size,
                size,
                TextureFormat.R8Unorm,
                TextureUsage.TextureBinding | TextureUsage.RenderAttachment | TextureUsage.CopyDst,
                $"Historical Mask Pool Entry {size}");
            historicalTextures.Add(texture);
            maskTexturePool.Add(texture);
        }

        InvokeTrimMaskTexturePool(window.Compositor, currentDemand: 1);

        Assert.Equal(3, maskTexturePool.Count);
        Assert.Equal(37, historicalTextures.Count(static texture => texture.IsDisposed));
        Assert.All(maskTexturePool, static texture => Assert.False(texture.IsDisposed));
    }

    [Fact]
    public void AffineRectangleClipUsesAnalyticMaskWithoutTexturePass()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new AffineRectangleClipVisual();

        window.Render();
        window.Render();

        CompositorMetrics metrics = window.Compositor.Metrics;
        Assert.Equal(0, metrics.MaskTexturePeakDemand);
        Assert.True(metrics.AffineRectangleMaskPeakDemand >= 1);
        Assert.Equal(1, metrics.AnalyticMaskBindGroupCount);
        Assert.Equal(0, metrics.MaskRenderPassCount);
        Assert.Empty(GetMaskTexturePool(window.Compositor));

        byte[] pixels = window.ReadPixels();
        var center = ReadPixel(pixels, window.Width, x: 32, y: 32);
        var clippedCorner = ReadPixel(
            pixels,
            window.Width,
            x: 16,
            y: 16);
        Assert.True(
            center.B >= 220 && center.R <= 35 && center.G <= 35,
            $"Expected blue inside affine clip, found {center}.");
        Assert.True(
            clippedCorner.R <= 35 &&
            clippedCorner.G <= 35 &&
            clippedCorner.B <= 35,
            $"Expected transformed clip to reject corner, found {clippedCorner}.");
    }

    [Fact]
    public void OutermostOffscreenAffineRectangleClipUsesAnalyticMask()
    {
        using var window = new HeadlessWindow(64, 64);
        using var target = new GpuTexture(
            window.Context,
            64,
            64,
            TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment |
            TextureUsage.TextureBinding |
            TextureUsage.CopySrc,
            "Outermost Offscreen Analytic Mask Target");
        var visual = new AffineRectangleClipVisual();

        window.Compositor.RenderOffscreen(
            visual,
            width: 64,
            height: 64,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);
        window.Compositor.RenderOffscreen(
            visual,
            width: 64,
            height: 64,
            targetTexture: target,
            padding: 0f,
            dpiScale: 1f);

        CompositorMetrics metrics = window.Compositor.Metrics;
        Assert.Equal(0, metrics.MaskTexturePeakDemand);
        Assert.True(metrics.AffineRectangleMaskPeakDemand >= 1);
        Assert.Equal(1, metrics.AnalyticMaskBindGroupCount);
        Assert.Equal(0, metrics.MaskRenderPassCount);
        Assert.Empty(GetMaskTexturePool(window.Compositor));

        byte[] pixels = target.ReadPixels();
        var center = ReadPixel(pixels, 64, x: 32, y: 32);
        var clippedCorner = ReadPixel(pixels, 64, x: 16, y: 16);
        Assert.True(
            center.B >= 220 && center.R <= 35 && center.G <= 35,
            $"Expected blue inside offscreen affine clip, found {center}.");
        Assert.True(
            clippedCorner.R <= 35 &&
            clippedCorner.G <= 35 &&
            clippedCorner.B <= 35,
            $"Expected offscreen affine clip to reject corner, found {clippedCorner}.");
    }

    [Fact]
    public void AffineRoundedClipUsesAnalyticMaskWithoutTexturePass()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new AffineRoundedClipVisual();

        window.Render();

        CompositorMetrics metrics = window.Compositor.Metrics;
        Assert.Equal(0, metrics.MaskTexturePeakDemand);
        Assert.True(metrics.RoundedGeometryMaskPeakDemand >= 1);
        Assert.Equal(1, metrics.AnalyticMaskBindGroupCount);
        Assert.Equal(0, metrics.MaskRenderPassCount);

        byte[] pixels = window.ReadPixels();
        var center = ReadPixel(pixels, window.Width, x: 32, y: 32);
        var roundedCorner = ReadPixel(
            pixels,
            window.Width,
            x: 24,
            y: 12);
        Assert.True(
            center.G >= 220 && center.R <= 35 && center.B <= 35,
            $"Expected green inside affine rounded clip, found {center}.");
        Assert.True(
            roundedCorner.R <= 35 &&
            roundedCorner.G <= 35 &&
            roundedCorner.B <= 35,
            $"Expected rounded corner to reject coverage, found {roundedCorner}.");
    }

    [Fact]
    public void UniformRoundedRingClipUsesAnalyticMaskWithoutTexturePass()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new UniformRoundedRingClipVisual();

        window.Render();

        CompositorMetrics metrics = window.Compositor.Metrics;
        Assert.Equal(0, metrics.MaskTexturePeakDemand);
        Assert.Equal(1, metrics.AnalyticMaskBindGroupCount);
        Assert.Equal(0, metrics.MaskRenderPassCount);

        byte[] pixels = window.ReadPixels();
        var ring = ReadPixel(pixels, window.Width, x: 6, y: 32);
        var hole = ReadPixel(pixels, window.Width, x: 32, y: 32);
        var outerCorner = ReadPixel(pixels, window.Width, x: 4, y: 4);
        Assert.True(
            ring.G >= 220 && ring.R <= 35 && ring.B <= 35,
            $"Expected green rounded-ring coverage, found {ring}.");
        Assert.True(
            hole.R <= 35 && hole.G <= 35 && hole.B <= 35,
            $"Expected the analytic rounded-ring hole to stay clear, found {hole}.");
        Assert.True(
            outerCorner.R <= 35 && outerCorner.G <= 35 && outerCorner.B <= 35,
            $"Expected the rounded-ring outer corner to stay clear, found {outerCorner}.");
    }

    [Fact]
    public void RoundedRingMatchingAnalyticParentAvoidsTexturePass()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new UniformRoundedRingClipVisual(nestedInMatchingOuter: true);

        window.Render();

        CompositorMetrics metrics = window.Compositor.Metrics;
        Assert.Equal(0, metrics.MaskTexturePeakDemand);
        Assert.Equal(2, metrics.AnalyticMaskBindGroupCount);
        Assert.Equal(0, metrics.MaskRenderPassCount);

        byte[] pixels = window.ReadPixels();
        var ring = ReadPixel(pixels, window.Width, x: 6, y: 32);
        var hole = ReadPixel(pixels, window.Width, x: 32, y: 32);
        Assert.True(
            ring.G >= 220 && ring.R <= 35 && ring.B <= 35,
            $"Expected nested green rounded-ring coverage, found {ring}.");
        Assert.True(
            hole.R <= 35 && hole.G <= 35 && hole.B <= 35,
            $"Expected the nested analytic rounded-ring hole to stay clear, found {hole}.");
    }

    [Fact]
    public void RoundedParentWithRectangularHoleAvoidsTexturePass()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new RoundedParentRectangularHoleClipVisual();

        window.Render();
        window.Render();

        CompositorMetrics metrics = window.Compositor.Metrics;
        Assert.Equal(0, metrics.MaskTexturePeakDemand);
        Assert.Equal(2, metrics.AnalyticMaskBindGroupCount);
        Assert.Equal(0, metrics.MaskRenderPassCount);
        Assert.True(metrics.SceneCacheHit);

        byte[] pixels = window.ReadPixels();
        var border = ReadPixel(pixels, window.Width, x: 8, y: 32);
        var hole = ReadPixel(pixels, window.Width, x: 32, y: 32);
        var outerCorner = ReadPixel(pixels, window.Width, x: 4, y: 4);
        Assert.True(
            border.G >= 220 && border.R <= 35 && border.B <= 35,
            $"Expected green coverage between the rounded edge and rectangular hole, found {border}.");
        Assert.True(
            hole.R <= 35 && hole.G <= 35 && hole.B <= 35,
            $"Expected the rectangular analytic hole to stay clear, found {hole}.");
        Assert.True(
            outerCorner.R <= 35 && outerCorner.G <= 35 && outerCorner.B <= 35,
            $"Expected the rounded parent corner to stay clear, found {outerCorner}.");
    }

    [Fact]
    public void RoundedRectangularHoleRingUsesOneAnalyticMask()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new RoundedRectangularHoleClipVisual();

        window.Render();
        window.Render();

        CompositorMetrics metrics = window.Compositor.Metrics;
        Assert.Equal(0, metrics.MaskTexturePeakDemand);
        Assert.Equal(1, metrics.AnalyticMaskBindGroupCount);
        Assert.Equal(0, metrics.MaskRenderPassCount);
        Assert.True(metrics.SceneCacheHit);

        byte[] pixels = window.ReadPixels();
        var border = ReadPixel(pixels, window.Width, x: 8, y: 32);
        var hole = ReadPixel(pixels, window.Width, x: 32, y: 32);
        var outerCorner = ReadPixel(pixels, window.Width, x: 4, y: 4);
        Assert.True(
            border.G >= 220 && border.R <= 35 && border.B <= 35,
            $"Expected green rounded-ring coverage, found {border}.");
        Assert.True(
            hole.R <= 35 && hole.G <= 35 && hole.B <= 35,
            $"Expected the rectangular hole to stay clear, found {hole}.");
        Assert.True(
            outerCorner.R <= 35 && outerCorner.G <= 35 && outerCorner.B <= 35,
            $"Expected the rounded-ring corner to stay clear, found {outerCorner}.");
    }

    [Fact]
    public void AnalyticClipDoesNotMaskPendingPrecedingDraws()
    {
        using var window = new HeadlessWindow(64, 64);
        window.Content = new AnalyticClipBatchBoundaryVisual();

        window.Render();

        byte[] pixels = window.ReadPixels();
        var preceding = ReadPixel(pixels, window.Width, x: 12, y: 28);
        var clipped = ReadPixel(pixels, window.Width, x: 48, y: 28);
        Assert.True(
            preceding.R >= 220 && preceding.G <= 35 && preceding.B <= 35,
            $"Expected the draw preceding the analytic clip to remain red, found {preceding}.");
        Assert.True(
            clipped.G >= 220 && clipped.R <= 35 && clipped.B <= 35,
            $"Expected the draw inside the analytic clip to remain green, found {clipped}.");
    }

    [Fact]
    public void OpacityMaskWritesComputedAlphaIntoMaskTarget()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(120, 40);
        window.Content = new OpacityMaskAlphaVisual();

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            var blackMask = ReadPixel(pixels, window.Width, x: 16, y: 16);
            var blueMask = ReadPixel(pixels, window.Width, x: 56, y: 16);
            var halfOpacityMask = ReadPixel(pixels, window.Width, x: 96, y: 16);

            Assert.True(blackMask.R >= 220, $"Expected opaque black mask to preserve red draw, found {blackMask}.");
            Assert.True(blackMask.G <= 35, $"Expected opaque black mask green channel to stay low, found {blackMask}.");
            Assert.True(blackMask.B <= 35, $"Expected opaque black mask blue channel to stay low, found {blackMask}.");
            Assert.Equal(255, blackMask.A);

            Assert.True(blueMask.R >= 220, $"Expected opaque blue mask to preserve red draw, found {blueMask}.");
            Assert.True(blueMask.G <= 35, $"Expected opaque blue mask green channel to stay low, found {blueMask}.");
            Assert.True(blueMask.B <= 35, $"Expected opaque blue mask blue channel to stay low, found {blueMask}.");
            Assert.Equal(255, blueMask.A);

            Assert.InRange(halfOpacityMask.R, 110, 150);
            Assert.InRange(halfOpacityMask.G, 0, 16);
            Assert.InRange(halfOpacityMask.B, 0, 16);
            Assert.Equal(255, halfOpacityMask.A);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void PictureOpacityMaskPreservesTransparentGap()
    {
        var recorder = new GpuPictureRecorder();
        var maskContext = recorder.BeginRecording(new Rect(0f, 0f, 64f, 32f));
        var opaque = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f));
        maskContext.DrawRectangle(opaque, null, new Rect(0f, 0f, 24f, 32f));
        maskContext.DrawRectangle(opaque, null, new Rect(40f, 0f, 24f, 32f));
        using var picture = recorder.EndRecording();

        var window = HeadlessWindow.Shared;
        window.Resize(64, 32);
        window.Content = new PictureOpacityMaskVisual(picture);

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            var left = ReadPixel(pixels, window.Width, x: 12, y: 16);
            var gap = ReadPixel(pixels, window.Width, x: 32, y: 16);
            var right = ReadPixel(pixels, window.Width, x: 52, y: 16);

            Assert.True(left.R >= 220 && left.G <= 35 && left.B <= 35, $"Expected red at left, found {left}.");
            Assert.True(gap.R <= 35 && gap.G <= 35 && gap.B <= 35, $"Expected transparent mask gap, found {gap}.");
            Assert.True(right.R >= 220 && right.G <= 35 && right.B <= 35, $"Expected red at right, found {right}.");
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void AppendTranslatesOpacityMaskBounds()
    {
        var source = new DrawingContext();
        var maskBrush = new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f));
        source.PushOpacityMask(maskBrush, new Rect(2f, 3f, 10f, 11f));
        source.PopOpacityMask();

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(2, target.Commands.Count);
        Assert.Equal(RenderCommandType.PushOpacityMask, target.Commands[0].Type);
        Assert.Equal(new Rect(22f, 33f, 10f, 11f), target.Commands[0].Rect);
        Assert.Same(maskBrush, target.Commands[0].Brush);
        Assert.Equal(RenderCommandType.PopOpacityMask, target.Commands[1].Type);
    }

    [Fact]
    public void AppendComposesTranslationForOpaqueAndNestedPayloadCommands()
    {
        var translation = new Vector2(20f, 30f);
        var expectedTransform = Matrix4x4.CreateTranslation(20f, 30f, 0f);
        var path = RenderCommandGeometryCache.CreateLinePath(
            new Vector2(2f, 3f),
            new Vector2(12f, 3f));
        var brush = new SolidColorBrush(Vector4.One);
        var pen = new Pen(brush, 2f);
        var visual = new Visual();
        var staticBuffer = new object();
        using var picture = new GpuPicture([], [], [], [], []);
        var source = new DrawingContext();
        source.DrawPicture(picture);
        source.DrawVisual(visual);
        source.DrawHatch(brush, path);
        source.DrawDotGrid(brush, new Rect(1f, 2f, 10f, 12f), 4f, 1f, new Vector2(0.5f));
        source.DrawLine3D(pen, new Vector3(1f, 2f, 3f), new Vector3(4f, 5f, 6f));
        Line3D[] acisEdges =
        [
            new(new Vector3(2f, 4f, 6f), new Vector3(8f, 10f, 12f))
        ];
        source.DrawAcisSolid(
            pen,
            acisEdges.AsSpan(),
            Matrix4x4.Identity);
        source.DrawStaticDxf(staticBuffer);

        var target = new DrawingContext();
        target.Append(source, translation);

        Assert.Equal(7, target.Commands.Count);
        Assert.All(target.Commands, command =>
            Assert.Equal(expectedTransform, command.Transform));
        Assert.Same(picture, target.Commands[0].Picture);
        Assert.Same(visual, target.Commands[1].Visual);
        Assert.Same(path, target.Commands[2].Path);
        Assert.Equal(new Rect(1f, 2f, 10f, 12f), target.Commands[3].Rect);
        Assert.Equal(new Vector2(0.5f), target.Commands[3].Position2);
        Assert.Equal(source.FloatBuffer, target.FloatBuffer);
        Assert.Equal(source.Line3DBuffer, target.Line3DBuffer);
        Assert.Same(staticBuffer, target.Commands[6].DataParam);
    }

    [Theory]
    [InlineData(RenderCommandType.DrawHatch)]
    [InlineData(RenderCommandType.DrawLine3D)]
    [InlineData(RenderCommandType.DrawAcisSolid)]
    [InlineData(RenderCommandType.DrawStaticDxf)]
    public void AppendComposesTranslationForLegacyOpaquePayloadCommands(
        RenderCommandType commandType)
    {
        var source = new DrawingContext();
        source.Commands.Add(new RenderCommand { Type = commandType });

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(
            Matrix4x4.CreateTranslation(20f, 30f, 0f),
            Assert.Single(target.Commands).Transform);
    }

    [Fact]
    public void AppendTranslatesPictureOpacityMaskContent()
    {
        var recorder = new GpuPictureRecorder();
        var pictureContext = recorder.BeginRecording(new Rect(0f, 0f, 10f, 10f));
        pictureContext.DrawRectangle(
            new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
            null,
            new Rect(0f, 0f, 10f, 10f));
        using var picture = recorder.EndRecording();

        var source = new DrawingContext();
        source.PushOpacityMask(picture, new Rect(2f, 3f, 10f, 11f));
        source.PopOpacityMask();

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(2, target.Commands.Count);
        Assert.Same(picture, target.Commands[0].Picture);
        Assert.Equal(20f, target.Commands[0].Transform.M41);
        Assert.Equal(30f, target.Commands[0].Transform.M42);
        Assert.Equal(RenderCommandType.PopOpacityMask, target.Commands[1].Type);
    }

    [Fact]
    public void AppendTranslatesPathOpacityMaskByComposingItsTransform()
    {
        var source = new DrawingContext();
        var path = RenderCommandGeometryCache.CreateLinePath(
            new Vector2(2f, 3f),
            new Vector2(12f, 3f));
        var pen = new Pen(
            new SolidColorBrush(Vector4.One),
            thickness: 2f,
            startLineCap: PenLineCap.Round,
            endLineCap: PenLineCap.Triangle);
        var bounds = new Rect(0f, 0f, 16f, 8f);
        source.PushOpacityMask(path, pen, bounds, Matrix4x4.Identity);
        source.PopOpacityMask();
        var sourceCache = source.Commands[0].GeometryCache;

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(2, target.Commands.Count);
        var command = target.Commands[0];
        Assert.Same(path, command.Path);
        Assert.Same(pen, command.Pen);
        Assert.Same(sourceCache, command.GeometryCache);
        Assert.Equal(bounds, command.Rect);
        Assert.True(command.IsPenThicknessLocal);
        Assert.Equal(
            Matrix4x4.CreateTranslation(20f, 30f, 0f),
            command.Transform);
        Assert.Equal(RenderCommandType.PopOpacityMask, target.Commands[1].Type);
    }

    [Fact]
    public void AppendTranslatesRectangularClipBounds()
    {
        var source = new DrawingContext();
        source.PushClip(new Rect(2f, 3f, 10f, 11f));
        source.PopClip();

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(2, target.Commands.Count);
        Assert.Equal(RenderCommandType.PushClip, target.Commands[0].Type);
        Assert.Equal(new Rect(22f, 33f, 10f, 11f), target.Commands[0].Rect);
        Assert.Equal(RenderCommandType.PopClip, target.Commands[1].Type);
    }

    [Fact]
    public void AppendTranslatesGeometryClipTransform()
    {
        var source = new DrawingContext();
        var clip = PrimitivePathGeometry.CreateRectangle(2f, 3f, 10f, 11f);
        source.PushGeometryClip(clip);
        source.PopGeometryClip();

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(2, target.Commands.Count);
        Assert.Equal(RenderCommandType.PushGeometryClip, target.Commands[0].Type);
        Assert.Same(clip, target.Commands[0].Path);
        Assert.Equal(Matrix4x4.CreateTranslation(20f, 30f, 0f), target.Commands[0].Transform);
        Assert.Equal(RenderCommandType.PopGeometryClip, target.Commands[1].Type);
    }

    [Fact]
    public void AppendTranslatesIdentityDrawPathByComposingTransform()
    {
        var source = new DrawingContext();
        var path = PrimitivePathGeometry.CreateRectangle(2f, 3f, 10f, 11f);
        var brush = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f));
        var pen = new Pen(new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f)), 2f);
        source.DrawPath(brush, pen, path);

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Single(target.Commands);
        Assert.Equal(RenderCommandType.DrawPath, target.Commands[0].Type);
        Assert.Same(path, target.Commands[0].Path);
        Assert.Same(brush, target.Commands[0].Brush);
        Assert.Same(pen, target.Commands[0].Pen);
        Assert.Same(source.Commands[0].GeometryCache, target.Commands[0].GeometryCache);
        Assert.Equal(Matrix4x4.CreateTranslation(20f, 30f, 0f), target.Commands[0].Transform);
    }

    [Fact]
    public void AppendComposesGeometryClipTransformBeforeTranslation()
    {
        var source = new DrawingContext();
        var clip = PrimitivePathGeometry.CreateRectangle(2f, 3f, 10f, 11f);
        var clipTransform = Matrix4x4.CreateScale(2f, 3f, 1f);
        source.PushGeometryClip(clip, clipTransform);
        source.PopGeometryClip();

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(2, target.Commands.Count);
        Assert.Equal(RenderCommandType.PushGeometryClip, target.Commands[0].Type);
        Assert.Same(clip, target.Commands[0].Path);
        Assert.Equal(clipTransform * Matrix4x4.CreateTranslation(20f, 30f, 0f), target.Commands[0].Transform);
        Assert.Equal(RenderCommandType.PopGeometryClip, target.Commands[1].Type);
    }

    [Fact]
    public void AppendComposesTransformedTextureRectAfterCommandTransform()
    {
        var source = new DrawingContext();
        var textureTransform = Matrix4x4.CreateScale(2f, 3f, 1f);
        source.Commands.Add(new RenderCommand
        {
            Type = RenderCommandType.DrawTexture,
            Rect = new Rect(2f, 3f, 10f, 11f),
            Transform = textureTransform
        });

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var command = Assert.Single(target.Commands);
        Assert.Equal(RenderCommandType.DrawTexture, command.Type);
        Assert.Equal(new Rect(2f, 3f, 10f, 11f), command.Rect);
        Assert.Equal(textureTransform * Matrix4x4.CreateTranslation(20f, 30f, 0f), command.Transform);
    }

    [Fact]
    public void AppendComposesTransformedExtensionRectAfterCommandTransform()
    {
        var source = new DrawingContext();
        var effectTransform = Matrix4x4.CreateScale(2f, 3f, 1f);
        var parameters = new ImageEffectParams
        {
            Texture = null!,
            Rect = new Rect(2f, 3f, 10f, 11f)
        };
        source.Commands.Add(new RenderCommand
        {
            Type = RenderCommandType.DrawExtension,
            ExtensionId = CompositorBuiltInExtensions.ImageEffect,
            DataParam = parameters,
            Transform = effectTransform
        });

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var command = Assert.Single(target.Commands);
        var appended = Assert.IsType<ImageEffectParams>(command.DataParam);
        Assert.Same(parameters, appended);
        Assert.Equal(new Rect(2f, 3f, 10f, 11f), appended.Rect);
        Assert.Equal(effectTransform * Matrix4x4.CreateTranslation(20f, 30f, 0f), command.Transform);
    }

    [Fact]
    public void AppendComposesTransformedPointCommandAfterCommandTransform()
    {
        var source = new DrawingContext();
        var lineTransform = Matrix4x4.CreateScale(2f, 3f, 1f);
        source.Commands.Add(new RenderCommand
        {
            Type = RenderCommandType.DrawLine,
            Position = new Vector2(2f, 3f),
            Position2 = new Vector2(10f, 11f),
            Transform = lineTransform
        });

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var command = Assert.Single(target.Commands);
        Assert.Equal(RenderCommandType.DrawLine, command.Type);
        Assert.Equal(new Vector2(2f, 3f), command.Position);
        Assert.Equal(new Vector2(10f, 11f), command.Position2);
        Assert.Equal(lineTransform * Matrix4x4.CreateTranslation(20f, 30f, 0f), command.Transform);
    }

    [Fact]
    public void AppendComposesTransformedPointBufferAfterCommandTransform()
    {
        var source = new DrawingContext();
        source.DrawPolyline(
            new Pen(new SolidColorBrush(0xFFFFFFFF), 1f),
            new[] { new Vector2(2f, 3f), new Vector2(10f, 11f) });
        var lineTransform = Matrix4x4.CreateScale(2f, 3f, 1f);
        var sourceCommand = source.Commands[0];
        sourceCommand.Transform = lineTransform;
        source.Commands[0] = sourceCommand;

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var command = Assert.Single(target.Commands);
        Assert.Equal(RenderCommandType.DrawPolyline, command.Type);
        Assert.Equal(lineTransform * Matrix4x4.CreateTranslation(20f, 30f, 0f), command.Transform);
        Assert.Equal(new Vector2(2f, 3f), target.PointBuffer[command.PointBufferOffset]);
        Assert.Equal(new Vector2(10f, 11f), target.PointBuffer[command.PointBufferOffset + 1]);
    }

    [Fact]
    public void AppendTranslatesUntransformedPointBuffer()
    {
        var source = new DrawingContext();
        source.DrawPolyline(
            new Pen(new SolidColorBrush(0xFFFFFFFF), 1f),
            new[] { new Vector2(2f, 3f), new Vector2(10f, 11f) });

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var command = Assert.Single(target.Commands);
        Assert.Equal(RenderCommandType.DrawPolyline, command.Type);
        Assert.Equal(new Vector2(22f, 33f), target.PointBuffer[command.PointBufferOffset]);
        Assert.Equal(new Vector2(30f, 41f), target.PointBuffer[command.PointBufferOffset + 1]);
    }

    [Fact]
    public void AppendTranslatesGpuSeriesUniformTranslate()
    {
        var lineBuffer = new object();
        var scatterBuffer = new object();
        var source = new DrawingContext();
        source.DrawGpuLineSeries(
            lineBuffer,
            2f,
            new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
            new Vector2(2f, 3f),
            new Vector2(5f, 7f));
        source.DrawGpuScatterSeries(
            scatterBuffer,
            4f,
            new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)),
            new Vector2(3f, 4f),
            new Vector2(11f, 13f));

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        Assert.Equal(2, target.Commands.Count);
        Assert.Equal(RenderCommandType.DrawExtension, target.Commands[0].Type);
        Assert.Equal(CompositorBuiltInExtensions.GpuLineSeries, target.Commands[0].ExtensionId);
        Assert.Same(lineBuffer, target.Commands[0].StaticBuffer);
        Assert.Equal(new Vector2(25f, 37f), target.Commands[0].Translate);
        Assert.Equal(new Vector2(2f, 3f), target.Commands[0].Scale);

        Assert.Equal(RenderCommandType.DrawExtension, target.Commands[1].Type);
        Assert.Equal(CompositorBuiltInExtensions.GpuScatterSeries, target.Commands[1].ExtensionId);
        Assert.Same(scatterBuffer, target.Commands[1].StaticBuffer);
        Assert.Equal(new Vector2(31f, 43f), target.Commands[1].Translate);
        Assert.Equal(new Vector2(3f, 4f), target.Commands[1].Scale);
    }

    [Fact]
    public void AppendTranslatesImageEffectPayloadRect()
    {
        var source = new DrawingContext();
        var parameters = new ImageEffectParams
        {
            Texture = null!,
            Rect = new Rect(2f, 3f, 10f, 11f),
            Brightness = 0.25f,
            Contrast = 1.25f,
            Saturation = 0.75f,
            Grayscale = 0.5f,
            Sepia = 0.2f,
            Invert = 1f,
            BlurSigma = 4f,
            LastError = "preserve"
        };
        source.DrawExtension(CompositorBuiltInExtensions.ImageEffect, dataParam: parameters);

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var appended = Assert.IsType<ImageEffectParams>(Assert.Single(target.Commands).DataParam);
        Assert.NotSame(parameters, appended);
        Assert.Equal(new Rect(22f, 33f, 10f, 11f), appended.Rect);
        Assert.Equal(new Rect(2f, 3f, 10f, 11f), parameters.Rect);
        Assert.Equal(parameters.Brightness, appended.Brightness);
        Assert.Equal(parameters.Contrast, appended.Contrast);
        Assert.Equal(parameters.Saturation, appended.Saturation);
        Assert.Equal(parameters.Grayscale, appended.Grayscale);
        Assert.Equal(parameters.Sepia, appended.Sepia);
        Assert.Equal(parameters.Invert, appended.Invert);
        Assert.Equal(parameters.BlurSigma, appended.BlurSigma);
        Assert.Equal(parameters.LastError, appended.LastError);
    }

    [Fact]
    public void AppendTranslatesWpfShaderEffectPayloadRect()
    {
        var source = new DrawingContext();
        var constants = new[] { 1f, 2f, 3f, 4f };
        var samplers = new[]
        {
            new WpfShaderEffectSampler(1, null, TextureSamplingMode.Nearest)
        };
        var parameters = new WpfShaderEffectParams
        {
            Texture = null,
            Rect = new Rect(2f, 3f, 10f, 11f),
            ShaderSource = "fn custom() -> f32 { return 1.0; }",
            ShaderKey = "effect-key",
            Constants = constants,
            Samplers = samplers,
            SamplingMode = TextureSamplingMode.Nearest,
            IsFailed = true,
            LastError = "preserve",
            SourceTextureRegisterIndex = 1
        };
        source.DrawExtension(CompositorBuiltInExtensions.WpfShaderEffect, dataParam: parameters);

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var appended = Assert.IsType<WpfShaderEffectParams>(Assert.Single(target.Commands).DataParam);
        Assert.NotSame(parameters, appended);
        Assert.Equal(new Rect(22f, 33f, 10f, 11f), appended.Rect);
        Assert.Equal(new Rect(2f, 3f, 10f, 11f), parameters.Rect);
        Assert.Equal(parameters.ShaderSource, appended.ShaderSource);
        Assert.Equal(parameters.ShaderKey, appended.ShaderKey);
        Assert.Same(constants, appended.Constants);
        Assert.Same(samplers, appended.Samplers);
        Assert.Equal(parameters.SamplingMode, appended.SamplingMode);
        Assert.Equal(parameters.IsFailed, appended.IsFailed);
        Assert.Equal(parameters.LastError, appended.LastError);
        Assert.Equal(parameters.SourceTextureRegisterIndex, appended.SourceTextureRegisterIndex);
    }

    [Fact]
    public void AppendTranslatesShaderToyPayloadRect()
    {
        var source = new DrawingContext();
        var parameters = new ShaderToyParams
        {
            Rect = new Rect(2f, 3f, 10f, 11f),
            ShaderSource = SolidShaderToySource,
            ShaderKey = "toy-key",
            OldShaderKey = "old-toy-key",
            IsFailed = true,
            Resolution = new Vector3(10f, 11f, 1f),
            Time = 3f,
            TimeDelta = 0.5f,
            Frame = 12f,
            FrameRate = 60f,
            Mouse = new Vector4(1f, 2f, 3f, 4f),
            Date = new Vector4(2026f, 6f, 24f, 12f)
        };
        source.DrawExtension(CompositorBuiltInExtensions.ShaderToy, dataParam: parameters);

        var target = new DrawingContext();
        target.Append(source, new Vector2(20f, 30f));

        var appended = Assert.IsType<ShaderToyParams>(Assert.Single(target.Commands).DataParam);
        Assert.NotSame(parameters, appended);
        Assert.Equal(new Rect(22f, 33f, 10f, 11f), appended.Rect);
        Assert.Equal(new Rect(2f, 3f, 10f, 11f), parameters.Rect);
        Assert.Equal(parameters.ShaderSource, appended.ShaderSource);
        Assert.Equal(parameters.ShaderKey, appended.ShaderKey);
        Assert.Equal(parameters.OldShaderKey, appended.OldShaderKey);
        Assert.Equal(parameters.IsFailed, appended.IsFailed);
        Assert.Equal(parameters.Resolution, appended.Resolution);
        Assert.Equal(parameters.Time, appended.Time);
        Assert.Equal(parameters.TimeDelta, appended.TimeDelta);
        Assert.Equal(parameters.Frame, appended.Frame);
        Assert.Equal(parameters.FrameRate, appended.FrameRate);
        Assert.Equal(parameters.Mouse, appended.Mouse);
        Assert.Equal(parameters.Date, appended.Date);
    }

    [Fact]
    public void OpacityMaskCompilationDoesNotInheritActiveBlendMode()
    {
        var window = HeadlessWindow.Shared;
        window.Resize(96, 48);
        window.Content = new OpacityMaskUnderClearBlendVisual();

        try
        {
            window.Render();

            var pixels = window.ReadPixels();
            var maskedContent = ReadPixel(pixels, window.Width, x: 24, y: 24);

            Assert.True(maskedContent.R >= 220, $"Expected opacity-masked content to remain red, found {maskedContent}.");
            Assert.True(maskedContent.G <= 35, $"Expected opacity-masked content green channel to stay low, found {maskedContent}.");
            Assert.True(maskedContent.B <= 35, $"Expected opacity-masked content blue channel to stay low, found {maskedContent}.");
            Assert.Equal(255, maskedContent.A);
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void CachedTextureBindGroupsAreQueuedWhenSourceTextureIsDisposed()
    {
        using var window = new HeadlessWindow(16, 16);
        using var texture = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Texture BindGroup Disposal Queue Test");
        texture.WritePixels<byte>(new byte[] { 255, 0, 0, 255 });
        window.Content = new TextureCacheVisual(texture);

        window.Render();

        var textureId = texture.Id;
        var textureBindGroups = GetPersistentTextureBindGroups(window.Compositor);
        Assert.Contains(textureBindGroups.Keys, key => key.TextureId == textureId);
        Assert.Empty(window.Context.PendingBindGroups);

        texture.Dispose();
        window.Content = null;

        Assert.DoesNotContain(textureBindGroups.Keys, key => key.TextureId == textureId);
        lock (window.Context.DisposalLock)
        {
            Assert.Contains(window.Context.PendingBindGroups, ptr => ptr != IntPtr.Zero);
        }

        window.Context.CleanupPendingResources();
    }

    [Fact]
    public void GpuSeriesBufferReleaseBindGroupsQueuesCachedChartBindGroups()
    {
        using var window = new HeadlessWindow(16, 16);
        var previous = WgpuContext.Current;
        WgpuContext.Current = window.Context;

        using var seriesBuffer = new GpuSeriesBuffer();
        var lineBindGroup = (nint)0x1010;
        var scatterBindGroup = (nint)0x2020;
        var lineOffscreenBindGroup = (nint)0x3030;
        var scatterOffscreenBindGroup = (nint)0x4040;

        try
        {
            seriesBuffer.Upload(Array.Empty<float>(), pointsCount: 0);
            seriesBuffer.LineBindGroup = lineBindGroup;
            seriesBuffer.ScatterBindGroup = scatterBindGroup;
            seriesBuffer.LineBindGroupOffscreen = lineOffscreenBindGroup;
            seriesBuffer.ScatterBindGroupOffscreen = scatterOffscreenBindGroup;

            Assert.Empty(window.Context.PendingBindGroups);

            seriesBuffer.ReleaseBindGroups();

            Assert.Equal(0, seriesBuffer.LineBindGroup);
            Assert.Equal(0, seriesBuffer.ScatterBindGroup);
            Assert.Equal(0, seriesBuffer.LineBindGroupOffscreen);
            Assert.Equal(0, seriesBuffer.ScatterBindGroupOffscreen);

            lock (window.Context.DisposalLock)
            {
                Assert.Contains((IntPtr)lineBindGroup, window.Context.PendingBindGroups);
                Assert.Contains((IntPtr)scatterBindGroup, window.Context.PendingBindGroups);
                Assert.Contains((IntPtr)lineOffscreenBindGroup, window.Context.PendingBindGroups);
                Assert.Contains((IntPtr)scatterOffscreenBindGroup, window.Context.PendingBindGroups);
            }
        }
        finally
        {
            lock (window.Context.DisposalLock)
            {
                window.Context.PendingBindGroups.RemoveAll(ptr =>
                    ptr == (IntPtr)lineBindGroup ||
                    ptr == (IntPtr)scatterBindGroup ||
                    ptr == (IntPtr)lineOffscreenBindGroup ||
                    ptr == (IntPtr)scatterOffscreenBindGroup);
            }
            WgpuContext.Current = previous;
        }
    }

    [Fact]
    public void ImageEffectPipelineDisposeQueuesGpuHandles()
    {
        using var window = new HeadlessWindow(16, 16);
        using var source = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Image Effect Disposal Queue Source");
        source.WritePixels(new byte[] { 255, 0, 0, 255 });
        window.Content = new ImageEffectCacheVisual(source);

        try
        {
            window.Render();

            var extension = Assert.IsAssignableFrom<IDisposable>(
                window.Compositor.GetExtension(CompositorBuiltInExtensions.ImageEffect));

            lock (window.Context.DisposalLock)
            {
                Assert.Empty(window.Context.PendingBindGroups);
            }

            extension.Dispose();

            lock (window.Context.DisposalLock)
            {
                Assert.NotEmpty(window.Context.PendingBindGroups);
                Assert.NotEmpty(window.Context.PendingBindGroupLayouts);
                Assert.NotEmpty(window.Context.PendingPipelineLayouts);
            }

            window.Context.CleanupPendingResources();
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void ShaderToyPipelineDisposeQueuesGpuHandles()
    {
        using var window = new HeadlessWindow(16, 16);
        var shader = new ShaderToyParams
        {
            Rect = new Rect(0f, 0f, 16f, 16f),
            ShaderKey = $"review_shadertoy_disposal_{System.Guid.NewGuid():N}",
            ShaderSource = SolidShaderToySource,
            Resolution = new Vector3(16f, 16f, 1f),
            Time = 0f,
            TimeDelta = 0f,
            Frame = 0f,
            FrameRate = 60f,
            Mouse = Vector4.Zero,
            Date = Vector4.Zero
        };
        window.Content = new ShaderToyDisposalVisual(shader);

        try
        {
            window.Render();

            Assert.False(shader.IsFailed);
            var extension = Assert.IsAssignableFrom<IDisposable>(
                window.Compositor.GetExtension(CompositorBuiltInExtensions.ShaderToy));

            lock (window.Context.DisposalLock)
            {
                Assert.Empty(window.Context.PendingBindGroups);
            }

            extension.Dispose();

            lock (window.Context.DisposalLock)
            {
                Assert.NotEmpty(window.Context.PendingBindGroups);
                Assert.NotEmpty(window.Context.PendingBindGroupLayouts);
                Assert.NotEmpty(window.Context.PendingPipelineLayouts);
            }

            window.Context.CleanupPendingResources();
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public void WpfShaderEffectPipelineDisposeQueuesGpuHandles()
    {
        using var window = new HeadlessWindow(16, 16);
        using var source = new GpuTexture(
            window.Context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "WPF Shader Effect Disposal Queue Source");
        source.WritePixels(new byte[] { 255, 0, 0, 255 });
        var effect = new WpfShaderEffectParams
        {
            Texture = source,
            Rect = new Rect(0f, 0f, 16f, 16f),
            ShaderKey = $"review_wpf_shader_effect_disposal_{System.Guid.NewGuid():N}"
        };
        window.Content = new WpfShaderEffectDisposalVisual(effect);

        try
        {
            window.Render();

            Assert.False(effect.IsFailed, effect.LastError);
            var extension = Assert.IsAssignableFrom<IDisposable>(
                window.Compositor.GetExtension(CompositorBuiltInExtensions.WpfShaderEffect));

            lock (window.Context.DisposalLock)
            {
                Assert.Empty(window.Context.PendingBindGroups);
            }

            extension.Dispose();

            lock (window.Context.DisposalLock)
            {
                Assert.NotEmpty(window.Context.PendingBindGroups);
                Assert.NotEmpty(window.Context.PendingBindGroupLayouts);
                Assert.NotEmpty(window.Context.PendingPipelineLayouts);
            }

            window.Context.CleanupPendingResources();
        }
        finally
        {
            window.Content = null;
        }
    }

    [Fact]
    public unsafe void GpuBufferDisposeQueuesNativeBufferDisposal()
    {
        using var window = new HeadlessWindow(16, 16);
        using var buffer = new GpuBuffer(
            window.Context,
            16,
            BufferUsage.Vertex | BufferUsage.CopyDst,
            "Explicit Buffer Disposal Queue Test");
        var bufferPtr = (IntPtr)buffer.BufferPtr;

        Assert.NotEqual(IntPtr.Zero, bufferPtr);
        Assert.Empty(window.Context.PendingBuffers);

        buffer.Dispose();

        Assert.True(buffer.BufferPtr == null);
        lock (window.Context.DisposalLock)
        {
            Assert.Contains(bufferPtr, window.Context.PendingBuffers);
        }

        window.Context.CleanupPendingResources();
    }

    private static void AssertMixedColorGlyphDrawCalls(Compositor compositor)
    {
        Compositor.CompositorDrawCall[] drawCalls = GetDrawCalls(compositor);
        Assert.Contains(drawCalls, drawCall => drawCall.Type == Compositor.DrawCallType.Vector);

        Compositor.CompositorDrawCall textDraw = Assert.Single(
            drawCalls,
            drawCall => drawCall.Type == Compositor.DrawCallType.Text && drawCall.IndexCount > 0);
        Assert.Equal(1u, textDraw.IndexCount);
    }

    private static Compositor.CompositorDrawCall[] GetDrawCalls(Compositor compositor)
    {
        var field = typeof(Compositor).GetField("_drawCalls", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var drawCalls = Assert.IsAssignableFrom<IEnumerable<Compositor.CompositorDrawCall>>(field.GetValue(compositor));
        return drawCalls.ToArray();
    }

    private static Compositor CreateUninitializedCompositorForExtensionCompile()
    {
        var compositor = (Compositor)RuntimeHelpers.GetUninitializedObject(typeof(Compositor));
        SetCompositorField(compositor, "_vectorVerticesList", new List<VectorVertex>());
        SetCompositorField(compositor, "_vectorIndicesList", new List<uint>());
        SetCompositorField(compositor, "_activeBrushes", new List<GpuBrush>());
        SetCompositorField(compositor, "_activeGradientStops", new List<GpuGradientStop>());
        SetCompositorField(compositor, "_activeOpacity", 1.0f);
        return compositor;
    }

    private static Compositor GetGdiBitmapCompositor(GdiBitmap bitmap)
    {
        var providerType = typeof(GdiBitmap).Assembly.GetType("System.Drawing.GpuProvider", throwOnError: true)!;
        var method = providerType.GetMethod(
            "GetCompositor",
            BindingFlags.Static | BindingFlags.Public)
            ?? throw new MissingMethodException(providerType.FullName, "GetCompositor");
        return (Compositor)method.Invoke(null, [bitmap.GpuTexture.Context])!;
    }

    private static Compositor GetSkiaSurfaceCompositor(WgpuContext context)
    {
        var method = typeof(SKSurface).GetMethod(
            "GetCompositorForContext",
            BindingFlags.Static | BindingFlags.NonPublic)!;
        return (Compositor)method.Invoke(null, [context, TextureFormat.Rgba8Unorm])!;
    }

    private static Compositor GetWpfCompositor()
    {
        var providerType = typeof(WpfDrawingContext).Assembly.GetType(
            "System.Windows.Media.GpuProvider",
            throwOnError: true)!;
        var property = providerType.GetProperty(
            "Compositor",
            BindingFlags.Static | BindingFlags.Public)
            ?? throw new MissingMemberException(providerType.FullName, "Compositor");
        return (Compositor)property.GetValue(null)!;
    }

    private static void InvokeGdiBitmapDispose(GdiBitmap bitmap, bool disposing)
    {
        var method = typeof(GdiBitmap).GetMethod(
            "Dispose",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            types: [typeof(bool)],
            modifiers: null)
            ?? throw new MissingMethodException(typeof(GdiBitmap).FullName, "Dispose(bool)");
        method.Invoke(bitmap, [disposing]);
    }

    private static T GetCompositorField<T>(Compositor compositor, string fieldName)
    {
        var field = typeof(Compositor).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<T>(field.GetValue(compositor));
    }

    private static T GetPrivateField<T>(object target, string fieldName)
    {
        var field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<T>(field.GetValue(target));
    }

    private static int GetPrivateCollectionCount(object target, string fieldName)
    {
        var field = target.GetType().GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var collection = Assert.IsAssignableFrom<System.Collections.ICollection>(field.GetValue(target));
        return collection.Count;
    }

    private static unsafe nint GetPrivatePointerField(object target, string fieldName)
    {
        var field = target.GetType().GetField(
            fieldName,
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        object? value = field.GetValue(target);
        Assert.NotNull(value);
        return (nint)Pointer.Unbox(value);
    }

    private static void InvokePrivateMethod(object target, string methodName)
    {
        var method = target.GetType().GetMethod(
            methodName,
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(target, parameters: null);
    }

    private static unsafe nint InvokePrivatePointerMethod(
        object target,
        string methodName,
        params object[] parameters)
    {
        var method = target.GetType().GetMethod(
            methodName,
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        object? value = method.Invoke(target, parameters);
        Assert.NotNull(value);
        return (nint)Pointer.Unbox(value);
    }

    private static unsafe void AssertSharedTargetBindingObjects(Compositor compositor)
    {
        string[] primaryFields =
        [
            "_vectorUniformBindGroupLayout",
            "_textUniformBindGroupLayout",
            "_textureUniformBindGroupLayout",
            "_pathAtlasBindGroupLayout",
            "_atlasBindGroupLayout",
            "_textureBindGroupLayout",
            "_maskBindGroupLayout",
            "_vectorPipelineLayout",
            "_textPipelineLayout",
            "_texturePipelineLayout",
            "_retainedGlyphPipelineLayout",
            "_vectorUniformBindGroup",
            "_textUniformBindGroup",
            "_textureUniformBindGroup",
            "_pathAtlasBindGroup",
            "_atlasBindGroup",
            "_dummyMaskBindGroup"
        ];
        string[] offscreenFields =
        [
            "_vectorUniformBindGroupLayoutOffscreen",
            "_textUniformBindGroupLayoutOffscreen",
            "_textureUniformBindGroupLayoutOffscreen",
            "_pathAtlasBindGroupLayoutOffscreen",
            "_atlasBindGroupLayoutOffscreen",
            "_textureBindGroupLayoutOffscreen",
            "_maskBindGroupLayoutOffscreen",
            "_vectorPipelineLayoutOffscreen",
            "_textPipelineLayoutOffscreen",
            "_texturePipelineLayoutOffscreen",
            "_retainedGlyphPipelineLayoutOffscreen",
            "_vectorUniformBindGroupOffscreen",
            "_textUniformBindGroupOffscreen",
            "_textureUniformBindGroupOffscreen",
            "_pathAtlasBindGroupOffscreen",
            "_atlasBindGroupOffscreen",
            "_dummyMaskBindGroupOffscreen"
        ];

        for (int i = 0; i < primaryFields.Length; i++)
        {
            Assert.Equal(
                GetPrivatePointerField(compositor, primaryFields[i]),
                GetPrivatePointerField(compositor, offscreenFields[i]));
        }
    }

    private static object? GetRawCompositorField(Compositor compositor, string fieldName)
    {
        var field = typeof(Compositor).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return field.GetValue(compositor);
    }

    private static void SetCompositorField(Compositor compositor, string fieldName, object? value)
    {
        var field = typeof(Compositor).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        field.SetValue(compositor, value);
    }

    private static (bool Result, uint X, uint Y, uint Width, uint Height) InvokeTryComputeScissorRect(
        Rect rect,
        float dpiScale,
        uint viewportX,
        uint viewportY,
        uint targetWidth,
        uint targetHeight)
    {
        var method = typeof(Compositor).GetMethod(
            "TryComputeScissorRect",
            BindingFlags.Static | BindingFlags.NonPublic)
            ?? throw new MissingMethodException(typeof(Compositor).FullName, "TryComputeScissorRect");
        object?[] args =
        [
            rect,
            dpiScale,
            viewportX,
            viewportY,
            targetWidth,
            targetHeight,
            0u,
            0u,
            0u,
            0u
        ];
        bool result = (bool)method.Invoke(null, args)!;
        return (result, (uint)args[6]!, (uint)args[7]!, (uint)args[8]!, (uint)args[9]!);
    }

    private static IList GetPathAtlasTempBuffers(Compositor compositor)
    {
        var pathAtlasField = typeof(Compositor).GetField("_pathAtlas", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(pathAtlasField);
        var pathAtlas = pathAtlasField.GetValue(compositor);
        Assert.NotNull(pathAtlas);

        var tempBuffersField = pathAtlas.GetType().GetField("_tempBuffers", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(tempBuffersField);
        return Assert.IsAssignableFrom<IList>(tempBuffersField.GetValue(pathAtlas));
    }

    private static uint GetPathAtlasFrameNumber(Compositor compositor)
    {
        var pathAtlasField = typeof(Compositor).GetField("_pathAtlas", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(pathAtlasField);
        var pathAtlas = pathAtlasField.GetValue(compositor);
        Assert.NotNull(pathAtlas);

        var frameNumberField = pathAtlas.GetType().GetField("_frameNumber", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(frameNumberField);
        return Assert.IsType<uint>(frameNumberField.GetValue(pathAtlas));
    }

    private static Dictionary<Compositor.TextureCacheKey, Compositor.CachedBindGroup> GetPersistentTextureBindGroups(Compositor compositor)
    {
        var field = typeof(Compositor).GetField("_persistentTextureBindGroups", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<Dictionary<Compositor.TextureCacheKey, Compositor.CachedBindGroup>>(field.GetValue(compositor));
    }

    private static List<GpuTexture> GetMaskTexturePool(Compositor compositor)
    {
        var field = typeof(Compositor).GetField("_maskTexturePool", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        return Assert.IsType<List<GpuTexture>>(field.GetValue(compositor));
    }

    private static GpuTexture InvokeGetMaskTexture(Compositor compositor, uint width, uint height)
    {
        var method = typeof(Compositor).GetMethod("GetMaskTexture", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return Assert.IsType<GpuTexture>(method.Invoke(compositor, [width, height]));
    }

    private static void InvokeTrimMaskTexturePool(Compositor compositor, int currentDemand)
    {
        var method = typeof(Compositor).GetMethod(
            "TrimMaskTexturePool",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.Invoke(compositor, [currentDemand]);
    }

    private static GpuTexture CreateSolidTexture(WgpuContext context, byte[] rgba, string label)
    {
        var texture = new GpuTexture(
            context,
            1,
            1,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            label);
        texture.WritePixels(rgba);
        return texture;
    }

    private static int GetRenderCacheKey(WpfShaderEffect effect)
    {
        var method = typeof(WpfShaderEffect).GetMethod(
            "GetRenderCacheKey",
            BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        return (int)method.Invoke(effect, null)!;
    }

    private static RgbaPixel ReadPixel(byte[] pixels, uint width, int x, int y)
    {
        var index = ((y * (int)width) + x) * 4;
        return new RgbaPixel(
            pixels[index + 0],
            pixels[index + 1],
            pixels[index + 2],
            pixels[index + 3]);
    }

    internal static byte[] BuildColorLayerFont()
    {
        byte[][] glyphs =
        {
            Array.Empty<byte>(),
            Array.Empty<byte>(),
            BuildRectangleGlyph(0, 0, 500, 500),
            BuildRectangleGlyph(120, 120, 620, 620),
        };

        byte[] glyf = BuildGlyfTable(glyphs, out uint[] glyphOffsets);
        return BuildSfntWithTables(
            ("head", BuildHeadTable()),
            ("hhea", BuildHheaTable(glyphs.Length)),
            ("maxp", BuildMaxpTable(glyphs.Length)),
            ("hmtx", BuildHmtxTable(glyphs.Length)),
            ("cmap", BuildCmapFormat12Table()),
            ("loca", BuildLongLoca(glyphOffsets)),
            ("glyf", glyf),
            ("COLR", BuildColrTable()),
            ("CPAL", BuildCpalTable()));
    }

    private static byte[] BuildComplexColorLayerFont(int pointCount)
    {
        byte[][] glyphs =
        {
            Array.Empty<byte>(),
            Array.Empty<byte>(),
            BuildZigZagGlyph(pointCount, xOffset: 0),
            BuildZigZagGlyph(pointCount, xOffset: 100),
        };

        byte[] glyf = BuildGlyfTable(glyphs, out uint[] glyphOffsets);
        return BuildSfntWithTables(
            ("head", BuildHeadTable()),
            ("hhea", BuildHheaTable(glyphs.Length)),
            ("maxp", BuildMaxpTable(glyphs.Length)),
            ("hmtx", BuildHmtxTable(glyphs.Length)),
            ("cmap", BuildCmapFormat12Table()),
            ("loca", BuildLongLoca(glyphOffsets)),
            ("glyf", glyf),
            ("COLR", BuildColrTable()),
            ("CPAL", BuildCpalTable()));
    }

    private static byte[] BuildMissingGlyphOutlineFont()
    {
        byte[][] glyphs =
        {
            BuildRectangleGlyph(0, 0, 500, 500),
            BuildRectangleGlyph(100, 100, 500, 500),
        };

        byte[] glyf = BuildGlyfTable(glyphs, out uint[] glyphOffsets);
        return BuildSfntWithTables(
            ("head", BuildHeadTable()),
            ("hhea", BuildHheaTable(glyphs.Length)),
            ("maxp", BuildMaxpTable(glyphs.Length)),
            ("hmtx", BuildHmtxTable(glyphs.Length)),
            ("cmap", BuildSingleMappedGlyphCmapFormat12Table()),
            ("loca", BuildLongLoca(glyphOffsets)),
            ("glyf", glyf));
    }

    private static byte[] BuildSingleMappedGlyphCmapFormat12Table()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteUShort(writer, 0);
        WriteUShort(writer, 1);
        WriteUShort(writer, 3);
        WriteUShort(writer, 10);
        WriteUInt(writer, 12);
        WriteUShort(writer, 12);
        WriteUShort(writer, 0);
        WriteUInt(writer, 28);
        WriteUInt(writer, 0);
        WriteUInt(writer, 1);
        WriteUInt(writer, (uint)'A');
        WriteUInt(writer, (uint)'A');
        WriteUInt(writer, 1);
        return stream.ToArray();
    }

    private sealed class TextureCacheVisual : FrameworkElement
    {
        private readonly GpuTexture _texture;

        public TextureCacheVisual(GpuTexture texture)
        {
            _texture = texture;
            Width = 16f;
            Height = 16f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawTexture(_texture, new Rect(0f, 0f, 16f, 16f));
        }
    }

    private sealed class ImageEffectCacheVisual : FrameworkElement
    {
        private readonly GpuTexture _texture;

        public ImageEffectCacheVisual(GpuTexture texture)
        {
            _texture = texture;
            Width = 16f;
            Height = 16f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawImageWithEffect(
                _texture,
                new Rect(0f, 0f, 16f, 16f),
                blurSigma: 1f);
        }
    }

    private sealed class RepeatedLiveBlurImageVisual :
        FrameworkElement
    {
        private readonly GpuTexture _texture;

        public RepeatedLiveBlurImageVisual(
            GpuTexture texture)
        {
            _texture = texture;
            Width = 10f;
            Height = 1f;
        }

        public override void OnRender(
            DrawingContext context)
        {
            context.DrawImageWithEffect(
                _texture,
                new Rect(0f, 0f, 5f, 1f),
                blurSigma: 1f,
                samplingMode:
                    TextureSamplingMode.Nearest);
            context.DrawImageWithEffect(
                _texture,
                new Rect(5f, 0f, 5f, 1f),
                blurSigma: 1f,
                samplingMode:
                    TextureSamplingMode.Nearest);
        }
    }

    private sealed class RepeatedLiveBlurPlanarVisual :
        FrameworkElement
    {
        private static readonly
            ImageEffectYuvConversion s_conversion =
                new(
                    new Vector4(
                        0f,
                        1f,
                        128f / 255f,
                        1f),
                    new Vector4(
                        1f,
                        0f,
                        1.5748f,
                        0f),
                    new Vector4(
                        1f,
                        -0.187324f,
                        -0.468124f,
                        0f),
                    new Vector4(
                        1f,
                        1.8556f,
                        0f,
                        0f));

        private readonly GpuTexture _luma;
        private readonly GpuTexture _chroma;

        public RepeatedLiveBlurPlanarVisual(
            GpuTexture luma,
            GpuTexture chroma)
        {
            _luma = luma;
            _chroma = chroma;
            Width = 10f;
            Height = 1f;
        }

        public override void OnRender(
            DrawingContext context)
        {
            context.DrawPlanarImageWithEffect(
                _luma,
                _chroma,
                new Rect(0f, 0f, 5f, 1f),
                in s_conversion,
                blurSigma: 1f,
                samplingMode:
                    TextureSamplingMode.Nearest);
            context.DrawPlanarImageWithEffect(
                _luma,
                _chroma,
                new Rect(5f, 0f, 5f, 1f),
                in s_conversion,
                blurSigma: 1f,
                samplingMode:
                    TextureSamplingMode.Nearest);
        }
    }

    private sealed class RepeatedLiveBlurP010Visual :
        FrameworkElement
    {
        private readonly GpuTexture _luma;
        private readonly GpuTexture _chroma;
        private readonly ImageEffectYuvConversion
            _conversion;

        public RepeatedLiveBlurP010Visual(
            GpuTexture luma,
            GpuTexture chroma,
            ImageEffectYuvConversion conversion)
        {
            _luma = luma;
            _chroma = chroma;
            _conversion = conversion;
            Width = 10f;
            Height = 1f;
        }

        public override void OnRender(
            DrawingContext context)
        {
            context.DrawPlanarImageWithEffect(
                _luma,
                _chroma,
                new Rect(0f, 0f, 5f, 1f),
                in _conversion,
                blurSigma: 1f,
                samplingMode:
                    TextureSamplingMode.Nearest);
            context.DrawPlanarImageWithEffect(
                _luma,
                _chroma,
                new Rect(5f, 0f, 5f, 1f),
                in _conversion,
                blurSigma: 1f,
                samplingMode:
                    TextureSamplingMode.Nearest);
        }
    }

    private sealed class RepeatedLiveBlurSphericalVisual :
        FrameworkElement
    {
        private static readonly
            ImageEffectYuvConversion s_conversion =
                new(
                    new Vector4(
                        0f,
                        1f,
                        128f / 255f,
                        1f),
                    new Vector4(
                        1f,
                        0f,
                        1.5748f,
                        0f),
                    new Vector4(
                        1f,
                        -0.187324f,
                        -0.468124f,
                        0f),
                    new Vector4(
                        1f,
                        1.8556f,
                        0f,
                        0f));
        private static readonly
            ImageEffectSphericalProjection
                s_projection =
                    new(
                        new Vector4(
                            0f,
                            0f,
                            1f,
                            1f),
                        Quaternion
                            .CreateFromAxisAngle(
                                Vector3.UnitY,
                                MathF.PI * 0.5f),
                        MathF.PI * 0.5f,
                        2f);

        private readonly GpuTexture _source;
        private readonly GpuTexture? _chroma;

        public RepeatedLiveBlurSphericalVisual(
            GpuTexture source,
            GpuTexture? chroma)
        {
            _source = source;
            _chroma = chroma;
            Width = 16f;
            Height = 4f;
        }

        public override void OnRender(
            DrawingContext context)
        {
            Draw(context, new Rect(0f, 0f, 8f, 4f));
            Draw(context, new Rect(8f, 0f, 8f, 4f));
        }

        private void Draw(
            DrawingContext context,
            Rect destination)
        {
            if (_chroma is not null)
            {
                context.DrawPlanarImageWithEffect(
                    _source,
                    _chroma,
                    destination,
                    in s_conversion,
                    blurSigma: 1f,
                    samplingMode:
                        TextureSamplingMode.Nearest,
                    sphericalProjection:
                        s_projection);
                return;
            }

            context.DrawImageWithEffect(
                _source,
                destination,
                blurSigma: 1f,
                samplingMode:
                    TextureSamplingMode.Nearest,
                sphericalProjection:
                    s_projection);
        }
    }

    private sealed class ImageEffectParamsVisual : FrameworkElement
    {
        private readonly ImageEffectParams _parameters;

        public ImageEffectParamsVisual(ImageEffectParams parameters)
        {
            _parameters = parameters;
            Width = parameters.Rect.Width;
            Height = parameters.Rect.Height;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawExtension(
                CompositorBuiltInExtensions.ImageEffect,
                dataParam: _parameters);
        }
    }

    private static byte[] BuildRectangleGlyph(short xMin, short yMin, short xMax, short yMax)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteShort(writer, 1);
        WriteShort(writer, xMin);
        WriteShort(writer, yMin);
        WriteShort(writer, xMax);
        WriteShort(writer, yMax);
        WriteUShort(writer, 3);
        WriteUShort(writer, 0);
        writer.Write(new byte[] { 1, 1, 1, 1 });
        WriteShort(writer, xMin);
        WriteShort(writer, (short)(xMax - xMin));
        WriteShort(writer, 0);
        WriteShort(writer, (short)(xMin - xMax));
        WriteShort(writer, yMin);
        WriteShort(writer, 0);
        WriteShort(writer, (short)(yMax - yMin));
        WriteShort(writer, 0);
        return stream.ToArray();
    }

    private static byte[] BuildZigZagGlyph(int pointCount, short xOffset)
    {
        Assert.InRange(pointCount, 2, 1024);
        const short width = 700;
        const short yStep = 6;
        short yMax = checked((short)((pointCount - 1) * yStep));
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteShort(writer, 1);
        WriteShort(writer, xOffset);
        WriteShort(writer, 0);
        WriteShort(writer, checked((short)(xOffset + width)));
        WriteShort(writer, yMax);
        WriteUShort(writer, checked((ushort)(pointCount - 1)));
        WriteUShort(writer, 0);
        for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
        {
            writer.Write((byte)1);
        }

        short previousX = 0;
        for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
        {
            short x = checked((short)(xOffset + (pointIndex % 2 == 0 ? 0 : width)));
            WriteShort(writer, checked((short)(x - previousX)));
            previousX = x;
        }

        short previousY = 0;
        for (int pointIndex = 0; pointIndex < pointCount; pointIndex++)
        {
            short y = checked((short)(pointIndex * yStep));
            WriteShort(writer, checked((short)(y - previousY)));
            previousY = y;
        }

        return stream.ToArray();
    }

    private static byte[] BuildGlyfTable(byte[][] glyphs, out uint[] glyphOffsets)
    {
        glyphOffsets = new uint[glyphs.Length + 1];
        using var stream = new MemoryStream();

        for (int i = 0; i < glyphs.Length; i++)
        {
            glyphOffsets[i] = checked((uint)stream.Position);
            stream.Write(glyphs[i]);
            WritePadding(stream);
        }

        glyphOffsets[^1] = checked((uint)stream.Position);
        return stream.ToArray();
    }

    private static byte[] BuildHeadTable()
    {
        byte[] table = new byte[54];
        using var stream = new MemoryStream(table);
        using var writer = new BinaryWriter(stream);

        WriteUInt(writer, 0x00010000);
        WriteUInt(writer, 0x00010000);
        stream.Position = 18;
        WriteUShort(writer, 1000);
        stream.Position = 50;
        WriteShort(writer, 1);
        return table;
    }

    private static byte[] BuildHheaTable(int glyphCount)
    {
        byte[] table = new byte[36];
        using var stream = new MemoryStream(table);
        using var writer = new BinaryWriter(stream);

        stream.Position = 4;
        WriteShort(writer, 800);
        WriteShort(writer, -200);
        WriteShort(writer, 0);
        stream.Position = 34;
        WriteUShort(writer, checked((ushort)glyphCount));
        return table;
    }

    private static byte[] BuildMaxpTable(int glyphCount)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteUInt(writer, 0x00010000);
        WriteUShort(writer, checked((ushort)glyphCount));
        return stream.ToArray();
    }

    private static byte[] BuildHmtxTable(int glyphCount)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        for (int i = 0; i < glyphCount; i++)
        {
            WriteUShort(writer, 600);
            WriteShort(writer, 0);
        }

        return stream.ToArray();
    }

    private static byte[] BuildCmapFormat12Table()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteUShort(writer, 0);
        WriteUShort(writer, 1);
        WriteUShort(writer, 3);
        WriteUShort(writer, 10);
        WriteUInt(writer, 12);
        WriteUShort(writer, 12);
        WriteUShort(writer, 0);
        WriteUInt(writer, 28);
        WriteUInt(writer, 0);
        WriteUInt(writer, 1);
        WriteUInt(writer, (uint)'A');
        WriteUInt(writer, (uint)'B');
        WriteUInt(writer, 1);
        return stream.ToArray();
    }

    private static byte[] BuildLongLoca(uint[] glyphOffsets)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        foreach (uint offset in glyphOffsets)
        {
            WriteUInt(writer, offset);
        }

        return stream.ToArray();
    }

    private static byte[] BuildColrTable()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteUShort(writer, 0);
        WriteUShort(writer, 1);
        WriteUInt(writer, 14);
        WriteUInt(writer, 20);
        WriteUShort(writer, 2);
        WriteUShort(writer, 1);
        WriteUShort(writer, 0);
        WriteUShort(writer, 2);
        WriteUShort(writer, 2);
        WriteUShort(writer, 0);
        WriteUShort(writer, 3);
        WriteUShort(writer, 1);
        return stream.ToArray();
    }

    private static byte[] BuildCpalTable()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteUShort(writer, 0);
        WriteUShort(writer, 2);
        WriteUShort(writer, 1);
        WriteUShort(writer, 2);
        WriteUInt(writer, 14);
        WriteUShort(writer, 0);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)255);
        writer.Write((byte)0);
        writer.Write((byte)0);
        writer.Write((byte)255);
        return stream.ToArray();
    }

    private static byte[] BuildSfntWithTables(params (string Tag, byte[] Data)[] tables)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);

        WriteUInt(writer, 0x00010000);
        WriteUShort(writer, checked((ushort)tables.Length));
        WriteUShort(writer, 0);
        WriteUShort(writer, 0);
        WriteUShort(writer, 0);

        uint tableOffset = (uint)(12 + tables.Length * 16);
        foreach ((string tag, byte[] data) in tables)
        {
            WriteTag(writer, tag);
            WriteUInt(writer, 0);
            WriteUInt(writer, tableOffset);
            WriteUInt(writer, (uint)data.Length);
            tableOffset += (uint)data.Length;
        }

        foreach ((_, byte[] data) in tables)
        {
            writer.Write(data);
        }

        return stream.ToArray();
    }

    private static void WritePadding(Stream stream)
    {
        while ((stream.Position & 3) != 0)
        {
            stream.WriteByte(0);
        }
    }

    private static void WriteTag(BinaryWriter writer, string tag)
    {
        byte[] bytes = System.Text.Encoding.ASCII.GetBytes(tag);
        Assert.Equal(4, bytes.Length);
        writer.Write(bytes);
    }

    private static void WriteShort(BinaryWriter writer, short value)
    {
        WriteUShort(writer, unchecked((ushort)value));
    }

    private static void WriteUShort(BinaryWriter writer, ushort value)
    {
        writer.Write((byte)(value >> 8));
        writer.Write((byte)value);
    }

    private static void WriteUInt(BinaryWriter writer, uint value)
    {
        writer.Write((byte)(value >> 24));
        writer.Write((byte)(value >> 16));
        writer.Write((byte)(value >> 8));
        writer.Write((byte)value);
    }

    private readonly record struct RgbaPixel(byte R, byte G, byte B, byte A);

    private sealed class CountingExtension : ICompositorExtension
    {
        public int BeginFrameCount { get; private set; }

        public int EndFrameCount { get; private set; }

        public void Compile(
            Compositor compositor,
            IRenderDataProvider? provider,
            Matrix4x4 transform,
            ref RenderCommand cmd)
        {
        }

        public unsafe void Render(
            Compositor compositor,
            void* renderPassEncoder,
            bool isOffscreen,
            in Compositor.CompositorDrawCall dc)
        {
        }

        public void BeginFrame(Compositor compositor)
        {
            BeginFrameCount++;
        }

        public void EndFrame(Compositor compositor)
        {
            EndFrameCount++;
        }
    }

    private sealed class ThrowingCompileExtension(string message) : ICompositorExtension
    {
        public void Compile(
            Compositor compositor,
            IRenderDataProvider? provider,
            Matrix4x4 transform,
            ref RenderCommand cmd)
        {
            throw new System.InvalidOperationException(message);
        }

        public unsafe void Render(
            Compositor compositor,
            void* renderPassEncoder,
            bool isOffscreen,
            in Compositor.CompositorDrawCall dc)
        {
        }
    }

    private sealed class CanvasSizeRecordingExtension : ICompositorExtension
    {
        private static readonly PropertyInfo s_canvasPixelXProperty =
            typeof(Compositor).GetProperty("CurrentCanvasPixelX", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(typeof(Compositor).FullName, "CurrentCanvasPixelX");

        private static readonly PropertyInfo s_canvasPixelYProperty =
            typeof(Compositor).GetProperty("CurrentCanvasPixelY", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(typeof(Compositor).FullName, "CurrentCanvasPixelY");

        private static readonly PropertyInfo s_canvasPixelWidthProperty =
            typeof(Compositor).GetProperty("CurrentCanvasPixelWidth", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(typeof(Compositor).FullName, "CurrentCanvasPixelWidth");

        private static readonly PropertyInfo s_canvasPixelHeightProperty =
            typeof(Compositor).GetProperty("CurrentCanvasPixelHeight", BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(typeof(Compositor).FullName, "CurrentCanvasPixelHeight");

        public int RenderCount { get; private set; }

        public float CanvasPixelX { get; private set; }

        public float CanvasPixelY { get; private set; }

        public float CanvasPixelWidth { get; private set; }

        public float CanvasPixelHeight { get; private set; }

        public void Compile(
            Compositor compositor,
            IRenderDataProvider? provider,
            Matrix4x4 transform,
            ref RenderCommand cmd)
        {
        }

        public unsafe void Render(
            Compositor compositor,
            void* renderPassEncoder,
            bool isOffscreen,
            in Compositor.CompositorDrawCall dc)
        {
            RenderCount++;
            CanvasPixelX = (float)s_canvasPixelXProperty.GetValue(compositor)!;
            CanvasPixelY = (float)s_canvasPixelYProperty.GetValue(compositor)!;
            CanvasPixelWidth = (float)s_canvasPixelWidthProperty.GetValue(compositor)!;
            CanvasPixelHeight = (float)s_canvasPixelHeightProperty.GetValue(compositor)!;
        }
    }

    private sealed class ThrowingVisual : FrameworkElement
    {
        public ThrowingVisual()
        {
            Width = 32f;
            Height = 32f;
        }

        public override void OnRender(DrawingContext context)
        {
            throw new InvalidOperationException("Synthetic render failure.");
        }
    }

    private sealed class OpacityMaskedVisual : FrameworkElement
    {
        public OpacityMaskedVisual()
        {
            Width = 32f;
            Height = 32f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.PushOpacityMask(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                new Rect(0f, 0f, 32f, 32f));
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                pen: null,
                new Rect(0f, 0f, 32f, 32f));
            context.PopOpacityMask();
        }
    }

    private sealed class GradientOpacityMaskedVisual : FrameworkElement
    {
        public GradientOpacityMaskedVisual()
        {
            Width = 32f;
            Height = 32f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.PushOpacityMask(
                new LinearGradientBrush(
                    Vector2.Zero,
                    new Vector2(32f, 0f),
                    new[]
                    {
                        new GradientStop(Vector4.One, 0f),
                        new GradientStop(Vector4.One, 1f)
                    }),
                new Rect(0f, 0f, 32f, 32f));
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                pen: null,
                new Rect(0f, 0f, 32f, 32f));
            context.PopOpacityMask();
        }
    }

    private sealed class OffsetViewportOpacityMaskVisual : FrameworkElement
    {
        public OffsetViewportOpacityMaskVisual()
        {
            Width = 8f;
            Height = 8f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.PushOpacityMask(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                new Rect(0f, 0f, 2f, 8f));
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                pen: null,
                new Rect(0f, 0f, 8f, 8f));
            context.PopOpacityMask();
        }
    }

    private sealed class OffsetViewportImageEffectMaskVisual : FrameworkElement
    {
        private readonly GpuTexture _source;

        public OffsetViewportImageEffectMaskVisual(GpuTexture source)
        {
            _source = source;
            Width = 8f;
            Height = 8f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.PushOpacityMask(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                new Rect(0f, 0f, 2f, 8f));
            context.DrawExtension(
                CompositorBuiltInExtensions.ImageEffect,
                dataParam: new ImageEffectParams
                {
                    Texture = _source,
                    Rect = new Rect(0f, 0f, 8f, 8f)
                });
            context.PopOpacityMask();
        }
    }

    private sealed class OffsetViewportWpfShaderEffectMaskVisual : FrameworkElement
    {
        private readonly GpuTexture _source;

        public OffsetViewportWpfShaderEffectMaskVisual(GpuTexture source)
        {
            _source = source;
            Width = 8f;
            Height = 8f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.PushOpacityMask(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                new Rect(0f, 0f, 2f, 8f));
            context.DrawWpfShaderEffect(new WpfShaderEffectParams
            {
                Texture = _source,
                Rect = new Rect(0f, 0f, 8f, 8f),
                ShaderKey = "offset_viewport_masked_wpf_shader_effect",
                SamplingMode = TextureSamplingMode.Nearest
            });
            context.PopOpacityMask();
        }
    }

    private sealed class OpacityMaskAlphaVisual : FrameworkElement
    {
        private readonly SolidColorBrush _background = new(new Vector4(0f, 0f, 0f, 1f));
        private readonly SolidColorBrush _red = new(new Vector4(1f, 0f, 0f, 1f));

        public OpacityMaskAlphaVisual()
        {
            Width = 120f;
            Height = 40f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(_background, null, new Rect(0f, 0f, 120f, 40f));

            context.PushOpacityMask(
                new SolidColorBrush(new Vector4(0f, 0f, 0f, 1f)),
                new Rect(0f, 0f, 32f, 32f));
            context.DrawRectangle(_red, null, new Rect(0f, 0f, 32f, 32f));
            context.PopOpacityMask();

            context.PushOpacityMask(
                new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f)),
                new Rect(40f, 0f, 32f, 32f));
            context.DrawRectangle(_red, null, new Rect(40f, 0f, 32f, 32f));
            context.PopOpacityMask();

            context.PushOpacityMask(
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)) { Opacity = 0.5f },
                new Rect(80f, 0f, 32f, 32f));
            context.DrawRectangle(_red, null, new Rect(80f, 0f, 32f, 32f));
            context.PopOpacityMask();
        }
    }

    private sealed class TextureOpacityMaskDemandVisual : FrameworkElement
    {
        private readonly SolidColorBrush _red =
            new(new Vector4(1f, 0f, 0f, 1f));

        public TextureOpacityMaskDemandVisual()
        {
            Width = 120f;
            Height = 40f;
        }

        public override void OnRender(DrawingContext context)
        {
            for (int index = 0; index < 3; index++)
            {
                var bounds = new Rect(index * 40f, 0f, 32f, 32f);
                context.PushOpacityMask(
                    new LinearGradientBrush(
                        bounds.Position,
                        bounds.Position + new Vector2(bounds.Width, 0f),
                        new[]
                        {
                            new GradientStop(Vector4.One, 0f),
                            new GradientStop(Vector4.One, 1f)
                        }),
                    bounds);
                context.DrawRectangle(_red, null, bounds);
                context.PopOpacityMask();
            }
        }
    }

    private sealed class PictureOpacityMaskVisual : FrameworkElement
    {
        private readonly GpuPicture _picture;
        private readonly SolidColorBrush _background = new(new Vector4(0f, 0f, 0f, 1f));
        private readonly SolidColorBrush _red = new(new Vector4(1f, 0f, 0f, 1f));

        public PictureOpacityMaskVisual(GpuPicture picture)
        {
            _picture = picture;
            Width = 64f;
            Height = 32f;
        }

        public override void OnRender(DrawingContext context)
        {
            var bounds = new Rect(0f, 0f, 64f, 32f);
            context.DrawRectangle(_background, null, bounds);
            context.PushOpacityMask(_picture, bounds);
            context.DrawRectangle(_red, null, bounds);
            context.PopOpacityMask();
        }
    }

    private sealed class OpacityMaskUnderClearBlendVisual : FrameworkElement
    {
        private readonly SolidColorBrush _background = new(new Vector4(0f, 0f, 0f, 1f));
        private readonly SolidColorBrush _mask = new(new Vector4(1f, 1f, 1f, 1f));
        private readonly SolidColorBrush _red = new(new Vector4(1f, 0f, 0f, 1f));

        public OpacityMaskUnderClearBlendVisual()
        {
            Width = 96f;
            Height = 48f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(_background, null, new Rect(0f, 0f, 96f, 48f));
            context.PushBlendMode(GpuBlendMode.Clear);
            context.PushOpacityMask(_mask, new Rect(8f, 8f, 32f, 32f));
            context.PopBlendMode();
            context.DrawRectangle(_red, null, new Rect(8f, 8f, 32f, 32f));
            context.PopOpacityMask();
        }
    }

    private sealed class GpuSeriesOpacityVisual : FrameworkElement
    {
        public GpuSeriesOpacityVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            int lineOffset = context.FloatBuffer.Count;
            context.FloatBuffer.AddRange(new[] { 0f, 0f, 20f, 20f });
            int scatterOffset = context.FloatBuffer.Count;
            context.FloatBuffer.AddRange(new[] { 4f, 4f, 6f, 24f, 24f, 6f });

            context.PushOpacity(0.5f);
            context.Commands.Add(new RenderCommand
            {
                Type = RenderCommandType.DrawGpuLineSeries,
                FloatBufferOffset = lineOffset,
                FloatBufferCount = 4,
                GpuPointsCount = 2,
                RadiusX = 2f,
                Brush = new SolidColorBrush(new Vector4(0.2f, 0.3f, 0.4f, 0.6f)) { Opacity = 0.5f },
                Scale = Vector2.One
            });
            context.Commands.Add(new RenderCommand
            {
                Type = RenderCommandType.DrawGpuScatterSeries,
                FloatBufferOffset = scatterOffset,
                FloatBufferCount = 6,
                GpuPointsCount = 2,
                RadiusX = 6f,
                Brush = new SolidColorBrush(new Vector4(0.8f, 0.7f, 0.6f, 0.8f)) { Opacity = 0.25f },
                Scale = Vector2.One
            });
            context.PopOpacity();
        }
    }

    private sealed class ShaderToyDisposalVisual : FrameworkElement
    {
        private readonly ShaderToyParams _shader;

        public ShaderToyDisposalVisual(ShaderToyParams shader)
        {
            _shader = shader;
            Width = 16f;
            Height = 16f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawExtension(
                CompositorBuiltInExtensions.ShaderToy,
                dataParam: _shader);
        }
    }

    private sealed class WpfShaderEffectDisposalVisual : FrameworkElement
    {
        private readonly WpfShaderEffectParams _effect;

        public WpfShaderEffectDisposalVisual(WpfShaderEffectParams effect)
        {
            _effect = effect;
            Width = 16f;
            Height = 16f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawWpfShaderEffect(_effect);
        }
    }

    private sealed class CachedLayerResizeVisual : DrawingVisual
    {
        public CachedLayerResizeVisual()
            : this(new Vector2(32f, 16f))
        {
        }

        public CachedLayerResizeVisual(Vector2 size)
        {
            Size = size;
            CacheAsLayer = true;
            Context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                pen: null,
                new Rect(Vector2.Zero, size));
        }
    }

    private sealed class SolidLogicalSceneVisual : DrawingVisual
    {
        public SolidLogicalSceneVisual()
            : this(new Vector2(10f, 10f))
        {
        }

        public SolidLogicalSceneVisual(Vector2 size)
        {
            Size = size;
            Context.DrawRectangle(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                pen: null,
                new Rect(Vector2.Zero, size));
        }
    }

    private sealed class ThrowingRenderVisual : FrameworkElement
    {
        public ThrowingRenderVisual()
        {
            Width = 16f;
            Height = 16f;
        }

        public override void OnRender(DrawingContext context)
        {
            throw new System.InvalidOperationException("Synthetic offscreen render failure.");
        }
    }

    private sealed class MixedColorGlyphRunVisual : FrameworkElement
    {
        private readonly TtfFont _font;

        public MixedColorGlyphRunVisual(TtfFont font)
        {
            _font = font;
            Width = 96f;
            Height = 48f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawGlyphRun(
                new ushort[] { 1, 2 },
                new[] { new Vector2(6f, 30f), new Vector2(36f, 30f) },
                _font,
                24f,
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                Vector2.Zero);
        }
    }

    private sealed class RepeatedVectorGlyphVisual : FrameworkElement
    {
        private readonly TtfFont _font;
        private readonly int _glyphCount;

        public RepeatedVectorGlyphVisual(TtfFont font, int glyphCount)
        {
            _font = font;
            _glyphCount = glyphCount;
            Width = 1024f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            var glyphIndex = _font.GetGlyphIndex('A');
            for (var index = 0; index < _glyphCount; index++)
            {
                context.DrawGlyphRun(
                    new[] { glyphIndex },
                    new[] { new Vector2(index * 10f, 40f) },
                    _font,
                    24f,
                    new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                    Vector2.Zero,
                    useVectorGlyphRendering: true);
            }
        }
    }

    private sealed class RepeatedColorGlyphVisual : FrameworkElement
    {
        private readonly TtfFont _font;
        private readonly int _glyphCount;

        public RepeatedColorGlyphVisual(TtfFont font, int glyphCount)
        {
            _font = font;
            _glyphCount = glyphCount;
            Width = 1024f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            var glyphIndices = new ushort[_glyphCount];
            var positions = new Vector2[_glyphCount];
            Array.Fill(glyphIndices, (ushort)1);
            for (var index = 0; index < _glyphCount; index++)
            {
                positions[index] = new Vector2(index * 20f, 42f);
            }

            context.DrawGlyphRun(
                glyphIndices,
                positions,
                _font,
                24f,
                new SolidColorBrush(Vector4.One),
                Vector2.Zero);
        }
    }

    private sealed class RepeatedComplexColorGlyphVisual : FrameworkElement
    {
        private readonly TtfFont _font;
        private readonly int _glyphCount;

        public RepeatedComplexColorGlyphVisual(TtfFont font, int glyphCount)
        {
            _font = font;
            _glyphCount = glyphCount;
            Width = 1024f;
            Height = 1024f;
        }

        public override void OnRender(DrawingContext context)
        {
            var glyphIndices = new ushort[_glyphCount];
            var positions = new Vector2[_glyphCount];
            Array.Fill(glyphIndices, (ushort)1);
            for (int index = 0; index < _glyphCount; index++)
            {
                positions[index] = new Vector2(
                    8f + index % 16 * 62f,
                    50f + index / 16 * 62f);
            }

            context.DrawGlyphRun(
                glyphIndices,
                positions,
                _font,
                40f,
                new SolidColorBrush(Vector4.One),
                Vector2.Zero);
        }
    }

    private sealed class FractionalVectorGlyphVisual : FrameworkElement
    {
        private readonly TtfFont _font;
        private readonly int _glyphCount;

        public FractionalVectorGlyphVisual(TtfFont font, int glyphCount)
        {
            _font = font;
            _glyphCount = glyphCount;
            Width = 1024f;
            Height = 384f;
        }

        public override void OnRender(DrawingContext context)
        {
            var glyphIndex = _font.GetGlyphIndex('A');
            var glyphIndices = new[] { glyphIndex };
            var brush = new SolidColorBrush(Vector4.One);
            for (var index = 0; index < _glyphCount; index++)
            {
                var fractionalPosition = new Vector2(
                    (index * 37 % 4093) / 4093f,
                    0.25f);
                var transform = Matrix4x4.CreateRotationZ(index * 0.017f) *
                    Matrix4x4.CreateTranslation(
                        index % 64 * 14f + 8f,
                        index / 64 * 44f + 36f,
                        0f);
                context.DrawGlyphRun(
                    glyphIndices,
                    new[] { fractionalPosition },
                    _font,
                    24f,
                    brush,
                    Vector2.Zero,
                    transform,
                    useVectorGlyphRendering: true);
            }
        }
    }

    private sealed class PathAtlasPressureVisual : FrameworkElement
    {
        private readonly int _pathCount;
        private readonly int _variant;

        public PathAtlasPressureVisual(int pathCount, int variant)
        {
            _pathCount = pathCount;
            _variant = variant;
            Width = 640f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            var brush = new SolidColorBrush(Vector4.One);
            for (var pathIndex = 0; pathIndex < _pathCount; pathIndex++)
            {
                var variantOffset = _variant * 0.25f;
                var path = CreatePathAtlasPressurePath(
                    8f + pathIndex % 4 + variantOffset,
                    8f + pathIndex / 4 + variantOffset);
                context.DrawPath(
                    brush,
                    null,
                    path,
                    Matrix4x4.CreateTranslation(pathIndex * 24f + 4f, 24f, 0f));
            }
        }
    }

    private sealed class PartialRoundedBorderVisual : FrameworkElement
    {
        public PartialRoundedBorderVisual()
        {
            Width = 128f;
            Height = 96f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f)),
                null,
                new Rect(0f, 0f, 128f, 96f));
            context.DrawPath(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                null,
                CreatePartialRoundedBorderPath());
        }

        private static PathGeometry CreatePartialRoundedBorderPath()
        {
            var path = new PathGeometry { FillRule = FillRule.EvenOdd };
            path.Figures.Add(CreateContour(8f, 8f, 120f, 88f, 9f, 9f));
            path.Figures.Add(CreateContour(9f, 9f, 119f, 88f, 8f, 8f));
            return path;
        }

        private static PathFigure CreateContour(
            float left,
            float top,
            float right,
            float bottom,
            float topLeftRadius,
            float topRightRadius)
        {
            var figure = new PathFigure(new Vector2(left + topLeftRadius, top), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(right - topRightRadius, top)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(right, top + topRightRadius),
                new Vector2(topRightRadius),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            figure.Segments.Add(new LineSegment(new Vector2(right, bottom)));
            figure.Segments.Add(new LineSegment(new Vector2(left, bottom)));
            figure.Segments.Add(new LineSegment(new Vector2(left, top + topLeftRadius)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(left + topLeftRadius, top),
                new Vector2(topLeftRadius),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            return figure;
        }
    }

    private sealed class CombinedPartialRoundedBorderVisual : FrameworkElement
    {
        public CombinedPartialRoundedBorderVisual()
        {
            Width = 128f;
            Height = 96f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f)),
                null,
                new Rect(0f, 0f, 128f, 96f));
            context.DrawPath(
                new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                null,
                new PathGeometry
                {
                    IsCombined = true,
                    Op = 0,
                    PathA = CreateContourPath(8f, 8f, 120f, 88f, 9f, 9f),
                    PathB = CreateContourPath(9f, 9f, 119f, 88f, 8f, 8f)
                });
        }

        private static PathGeometry CreateContourPath(
            float left,
            float top,
            float right,
            float bottom,
            float topLeftRadius,
            float topRightRadius)
        {
            var path = new PathGeometry();
            var figure = new PathFigure(new Vector2(left + topLeftRadius, top), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(right - topRightRadius, top)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(right, top + topRightRadius),
                new Vector2(topRightRadius),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            figure.Segments.Add(new LineSegment(new Vector2(right, bottom)));
            figure.Segments.Add(new LineSegment(new Vector2(left, bottom)));
            figure.Segments.Add(new LineSegment(new Vector2(left, top + topLeftRadius)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(left + topLeftRadius, top),
                new Vector2(topLeftRadius),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            path.Figures.Add(figure);
            return path;
        }
    }

    private sealed class NonCanonicalRoundedPathVisual : FrameworkElement
    {
        public override void OnRender(DrawingContext context)
        {
            var figure = new PathFigure(new Vector2(10f, 0f), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(100f, 0f)));
            figure.Segments.Add(new LineSegment(new Vector2(10f, 0f)));
            figure.Segments.Add(new LineSegment(new Vector2(0f, 0f)));
            figure.Segments.Add(new LineSegment(new Vector2(0f, 10f)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(10f, 0f),
                new Vector2(10f),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            var path = new PathGeometry();
            path.Figures.Add(figure);
            context.DrawPath(new SolidColorBrush(Vector4.One), null, path);
        }
    }

    private sealed class LargeScaledPartialRoundedPathVisual : FrameworkElement
    {
        public override void OnRender(DrawingContext context)
        {
            var figure = new PathFigure(new Vector2(500f, 0f), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(500f, 0f)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(1_000f, 500f),
                new Vector2(500f),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            figure.Segments.Add(new LineSegment(new Vector2(1_000f, 500f)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(500f, 1_000f),
                new Vector2(500f),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            figure.Segments.Add(new LineSegment(new Vector2(0f, 1_000f)));
            figure.Segments.Add(new LineSegment(new Vector2(0f, 500f)));
            figure.Segments.Add(new ArcSegment(
                new Vector2(500f, 0f),
                new Vector2(500f),
                rotationAngle: 0f,
                isLargeArc: false,
                SweepDirection.Clockwise));
            var path = new PathGeometry();
            path.Figures.Add(figure);
            context.DrawPath(
                new SolidColorBrush(Vector4.One),
                null,
                path,
                Matrix4x4.CreateScale(2f) * Matrix4x4.CreateTranslation(-900f, -900f, 0f));
        }
    }

    private sealed class CrossingRoundedRingVisual : FrameworkElement
    {
        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f)),
                null,
                new Rect(0f, 0f, 112f, 112f));
            var path = new PathGeometry { FillRule = FillRule.EvenOdd };
            path.Figures.Add(CreateContour(6f, 6f, 106f, 106f, 40f));
            path.Figures.Add(CreateContour(7f, 7f, 95f, 95f, 0f));
            context.DrawPath(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, path);
        }

        private static PathFigure CreateContour(
            float left,
            float top,
            float right,
            float bottom,
            float topLeftRadius)
        {
            var figure = new PathFigure(new Vector2(left + topLeftRadius, top), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(right, top)));
            figure.Segments.Add(new LineSegment(new Vector2(right, bottom)));
            figure.Segments.Add(new LineSegment(new Vector2(left, bottom)));
            figure.Segments.Add(new LineSegment(new Vector2(left, top + topLeftRadius)));
            if (topLeftRadius > 0f)
            {
                figure.Segments.Add(new ArcSegment(
                    new Vector2(left + topLeftRadius, top),
                    new Vector2(topLeftRadius),
                    rotationAngle: 0f,
                    isLargeArc: false,
                    SweepDirection.Clockwise));
            }

            return figure;
        }
    }

    private sealed class ParentPhaseVectorGlyphVisual : FrameworkElement
    {
        private readonly TtfFont _font;
        private readonly int _phaseCount;

        public ParentPhaseVectorGlyphVisual(TtfFont font, int phaseCount)
        {
            _font = font;
            _phaseCount = phaseCount;
            Width = 640f;
            Height = 576f;
        }

        public override void OnRender(DrawingContext context)
        {
            var glyphIndices = new[] { _font.GetGlyphIndex('A') };
            var glyphPositions = new[] { Vector2.Zero };
            var brush = new SolidColorBrush(Vector4.One);
            for (var yPhase = 0; yPhase < _phaseCount; yPhase++)
            {
                for (var xPhase = 0; xPhase < _phaseCount; xPhase++)
                {
                    var transform = Matrix4x4.CreateTranslation(
                        xPhase * 40f + xPhase / (float)_phaseCount + 8f,
                        yPhase * 34f + yPhase / (float)_phaseCount + 30f,
                        0f);
                    context.DrawGlyphRun(
                        glyphIndices,
                        glyphPositions,
                        _font,
                        24f,
                        brush,
                        Vector2.Zero,
                        transform,
                        useVectorGlyphRendering: true);
                }
            }
        }
    }

    private sealed class CanonicalRectanglePathVisual : FrameworkElement
    {
        private readonly float _width;
        private readonly float _height;

        public CanonicalRectanglePathVisual(float size)
            : this(size, size, 96f, 96f)
        {
        }

        public CanonicalRectanglePathVisual(
            float width,
            float height,
            float visualWidth,
            float visualHeight)
        {
            _width = width;
            _height = height;
            Width = visualWidth;
            Height = visualHeight;
        }

        public override void OnRender(DrawingContext context)
        {
            var path = new PathGeometry();
            var figure = new PathFigure(new Vector2(0f, 0f), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(_width, 0f)));
            figure.Segments.Add(new LineSegment(new Vector2(_width, _height)));
            figure.Segments.Add(new LineSegment(new Vector2(0f, _height)));
            path.Figures.Add(figure);
            context.DrawPath(
                new SolidColorBrush(Vector4.One),
                null,
                path,
                Matrix4x4.Identity);
        }
    }

    private sealed class RotatedCanonicalRectanglePathVisual : FrameworkElement
    {
        public RotatedCanonicalRectanglePathVisual()
        {
            Width = 128f;
            Height = 96f;
        }

        public override void OnRender(DrawingContext context)
        {
            var transform =
                Matrix4x4.CreateRotationZ(MathF.PI / 9f) *
                Matrix4x4.CreateTranslation(24f, 16f, 0f);
            context.DrawPath(
                new SolidColorBrush(Vector4.One),
                null,
                PrimitivePathGeometry.CreateRectangle(0f, 0f, 80f, 24f),
                transform);
        }
    }

    private sealed class OversizedArbitraryPathVisual : FrameworkElement
    {
        public OversizedArbitraryPathVisual()
        {
            Width = 96f;
            Height = 96f;
        }

        public override void OnRender(DrawingContext context)
        {
            var path = new PathGeometry();
            var figure = new PathFigure(new Vector2(0f, 0f), isClosed: true);
            figure.Segments.Add(new LineSegment(new Vector2(80f, 0f)));
            figure.Segments.Add(new LineSegment(new Vector2(40f, 80f)));
            path.Figures.Add(figure);
            context.DrawPath(
                new SolidColorBrush(Vector4.One),
                null,
                path,
                Matrix4x4.Identity);
        }
    }

    private sealed class ScaledStrokeVisual : FrameworkElement
    {
        private readonly float _scale;

        public ScaledStrokeVisual(float scale)
        {
            _scale = scale;
            Width = 64f;
            Height = 64f;
            // Scale about the window centre so the stroke stays in view at every scale factor.
            Transform =
                Matrix4x4.CreateTranslation(-32f, -32f, 0f) *
                Matrix4x4.CreateScale(scale, scale, 1f) *
                Matrix4x4.CreateTranslation(32f, 32f, 0f);
        }

        public override void OnRender(DrawingContext context)
        {
            var stroke = new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f));
            context.DrawLine(new Pen(stroke, 12f), new Vector2(0f, 32f), new Vector2(64f, 32f));
        }
    }

    private sealed class SolidRectangleFastPathVisual : FrameworkElement
    {
        public SolidRectangleFastPathVisual()
        {
            Width = 48f;
            Height = 32f;
        }

        public override void OnRender(DrawingContext context)
        {
            var fill = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)) { Opacity = 0.5f };
            var stroke = new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)) { Opacity = 0.5f };
            context.PushOpacity(0.5f);
            context.DrawRectangle(
                fill,
                new Pen(stroke, 2f),
                new Rect(8f, 8f, 24f, 16f));
            context.PopOpacity();
        }
    }

    private sealed class DenseSolidRoundedRectangleVisual : FrameworkElement
    {
        private readonly SolidColorBrush _brush = new(new Vector4(0.2f, 0.55f, 0.9f, 1f))
        {
            Opacity = 0.75f
        };

        public DenseSolidRoundedRectangleVisual()
        {
            Width = 160f;
            Height = 96f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.PushOpacity(0.8f);
            for (var index = 0; index < 32; index++)
            {
                var column = index % 8;
                var row = index / 8;
                context.DrawRoundedRectangle(
                    _brush,
                    null,
                    new Rect(2f + column * 19f, 2f + row * 22f, 16f, 18f),
                    4f);
            }
            context.PopOpacity();
        }
    }

    private sealed class SparseSolidRoundedRectangleVisual : FrameworkElement
    {
        private readonly SolidColorBrush _brush = new(Vector4.One);

        public SparseSolidRoundedRectangleVisual()
        {
            Width = 48f;
            Height = 32f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRoundedRectangle(
                _brush,
                null,
                new Rect(8f, 6f, 28f, 20f),
                5f);
        }
    }

    private sealed class DistinctTextRowsVisual : FrameworkElement
    {
        private readonly TtfFont _font;
        private readonly int _visibleRowCount;
        private readonly SolidColorBrush _brush = new(Vector4.One);
        private int _firstRow;

        public DistinctTextRowsVisual(TtfFont font, int visibleRowCount)
        {
            _font = font;
            _visibleRowCount = visibleRowCount;
            Width = 640f;
            Height = 64f;
        }

        public int FirstRow
        {
            get => _firstRow;
            set
            {
                if (_firstRow == value)
                {
                    return;
                }

                _firstRow = value;
                Invalidate();
            }
        }

        public override void OnRender(DrawingContext context)
        {
            int endRow = _firstRow + _visibleRowCount;
            for (var row = _firstRow; row < endRow; row++)
            {
                context.DrawText($"virtualized row {row}", _font, 13f, _brush, new Vector2(2f, 16f));
            }
        }
    }

    private sealed class GradientRectangleVisual : FrameworkElement
    {
        public GradientRectangleVisual()
        {
            Width = 48f;
            Height = 32f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                new LinearGradientBrush(
                    new Vector2(4f, 4f),
                    new Vector2(36f, 4f),
                    [
                        new GradientStop(new Vector4(1f, 0f, 0f, 1f), 0f),
                        new GradientStop(new Vector4(0f, 0f, 1f, 1f), 1f)
                    ]),
                null,
                new Rect(4f, 4f, 32f, 20f));
        }
    }

    private sealed class AffineRectangleClipVisual : FrameworkElement
    {
        public AffineRectangleClipVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            Matrix4x4 transform =
                Matrix4x4.CreateTranslation(-32f, -32f, 0f) *
                Matrix4x4.CreateRotationZ(MathF.PI / 4f) *
                Matrix4x4.CreateTranslation(32f, 32f, 0f);
            context.PushClip(
                new Rect(16f, 16f, 32f, 32f),
                transform);
            context.DrawRectangle(
                new SolidColorBrush(
                    new Vector4(0f, 0f, 1f, 1f)),
                null,
                new Rect(0f, 0f, 64f, 64f));
            context.PopClip();
        }
    }

    private sealed class AffineRoundedClipVisual : FrameworkElement
    {
        public AffineRoundedClipVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            Matrix4x4 transform =
                Matrix4x4.CreateTranslation(-32f, -32f, 0f) *
                Matrix4x4.CreateRotationZ(MathF.PI / 8f) *
                Matrix4x4.CreateTranslation(32f, 32f, 0f);
            context.PushGeometryClip(
                PrimitivePathGeometry.CreateRoundedRectangle(
                    16f,
                    16f,
                    32f,
                    32f,
                    8f,
                    5f),
                transform);
            context.DrawRectangle(
                new SolidColorBrush(
                    new Vector4(0f, 1f, 0f, 1f)),
                null,
                new Rect(0f, 0f, 64f, 64f));
            context.PopGeometryClip();
        }
    }

    private sealed class UniformRoundedRingClipVisual : FrameworkElement
    {
        private readonly bool _nestedInMatchingOuter;

        public UniformRoundedRingClipVisual(bool nestedInMatchingOuter = false)
        {
            _nestedInMatchingOuter = nestedInMatchingOuter;
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            if (_nestedInMatchingOuter)
            {
                context.PushGeometryClip(
                    PrimitivePathGeometry.CreateRoundedRectangle(
                        4f,
                        4f,
                        56f,
                        56f,
                        10f,
                        10f));
            }

            PathGeometry ring = PrimitivePathGeometry.CreateRoundedRectangle(
                4f,
                4f,
                56f,
                56f,
                10f,
                10f);
            ring.FillRule = FillRule.EvenOdd;
            PathGeometry inner = PrimitivePathGeometry.CreateRoundedRectangle(
                8f,
                8f,
                48f,
                48f,
                6f,
                6f);
            foreach (PathFigure figure in inner.Figures)
            {
                ring.Figures.Add(figure);
            }

            context.PushGeometryClip(ring);
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)),
                null,
                new Rect(0f, 0f, 64f, 64f));
            context.PopGeometryClip();
            if (_nestedInMatchingOuter)
            {
                context.PopGeometryClip();
            }
        }
    }

    private sealed class RoundedParentRectangularHoleClipVisual : FrameworkElement
    {
        public RoundedParentRectangularHoleClipVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.PushGeometryClip(
                PrimitivePathGeometry.CreateRoundedRectangle(
                    4f,
                    4f,
                    56f,
                    56f,
                    10f,
                    10f));

            PathGeometry rectangularRing =
                PrimitivePathGeometry.CreateRectangle(
                    4f,
                    4f,
                    56f,
                    56f);
            rectangularRing.FillRule = FillRule.EvenOdd;
            PathGeometry hole = PrimitivePathGeometry.CreateRectangle(
                18f,
                14f,
                26f,
                32f);
            foreach (PathFigure figure in hole.Figures)
            {
                rectangularRing.Figures.Add(figure);
            }

            context.PushGeometryClip(rectangularRing);
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)),
                null,
                new Rect(0f, 0f, 64f, 64f));
            context.PopGeometryClip();
            context.PopGeometryClip();
        }
    }

    private sealed class RoundedRectangularHoleClipVisual : FrameworkElement
    {
        public RoundedRectangularHoleClipVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            PathGeometry ring =
                PrimitivePathGeometry.CreateRoundedRectangle(
                    4f,
                    4f,
                    56f,
                    56f,
                    10f,
                    10f);
            ring.FillRule = FillRule.EvenOdd;
            PathGeometry hole = PrimitivePathGeometry.CreateRectangle(
                18f,
                14f,
                26f,
                32f);
            foreach (PathFigure figure in hole.Figures)
            {
                ring.Figures.Add(figure);
            }

            context.PushGeometryClip(ring);
            context.DrawRectangle(
                new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)),
                null,
                new Rect(0f, 0f, 64f, 64f));
            context.PopGeometryClip();
        }
    }

    private sealed class AnalyticClipBatchBoundaryVisual : FrameworkElement
    {
        private static readonly SolidColorBrush Red =
            new(new Vector4(1f, 0f, 0f, 1f));
        private static readonly SolidColorBrush Green =
            new(new Vector4(0f, 1f, 0f, 1f));

        public AnalyticClipBatchBoundaryVisual()
        {
            Width = 64f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(
                Red,
                null,
                new Rect(4f, 20f, 16f, 16f));
            context.PushGeometryClip(
                PrimitivePathGeometry.CreateRoundedRectangle(
                    36f,
                    8f,
                    24f,
                    48f,
                    6f,
                    6f));
            context.DrawRectangle(
                Green,
                null,
                new Rect(36f, 8f, 24f, 48f));
            context.PopGeometryClip();
        }
    }

    private sealed class AtlasOverflowGlyphRunVisual : FrameworkElement
    {
        private readonly TtfFont _font;

        public AtlasOverflowGlyphRunVisual(TtfFont font)
        {
            _font = font;
            Width = 96f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            ushort glyphIndex = _font.GetGlyphIndex('A');
            context.DrawGlyphRun(
                new[] { glyphIndex, glyphIndex, glyphIndex, glyphIndex },
                new[]
                {
                    new Vector2(0f, 40f),
                    new Vector2(20.25f, 40f),
                    new Vector2(40.5f, 40f),
                    new Vector2(60.75f, 40f)
                },
                _font,
                24f,
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                Vector2.Zero);
        }
    }

    private sealed class PreferredDrawTextVisual : FrameworkElement
    {
        private readonly TtfFont _font;

        public PreferredDrawTextVisual(TtfFont font)
        {
            _font = font;
            Width = 96f;
            Height = 64f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawText(
                "A",
                _font,
                24f,
                new SolidColorBrush(Vector4.One),
                new Vector2(0.25f, 40f));
        }
    }

    private sealed class ClippedGlyphRunVisual : FrameworkElement
    {
        private readonly TtfFont _font;
        private readonly bool _useVectorGlyphRendering;

        public ClippedGlyphRunVisual(TtfFont font, bool useVectorGlyphRendering = false)
        {
            _font = font;
            _useVectorGlyphRendering = useVectorGlyphRendering;
            Width = 64f;
            Height = 48f;
        }

        public override void OnRender(DrawingContext context)
        {
            ushort glyphIndex = _font.GetGlyphIndex('A');
            context.PushClip(new Rect(0f, 0f, 64f, 48f));
            context.DrawGlyphRun(
                new[] { glyphIndex, glyphIndex },
                new[]
                {
                    new Vector2(4f, 36f),
                    new Vector2(400.25f, 36f)
                },
                _font,
                24f,
                new SolidColorBrush(Vector4.One),
                Vector2.Zero,
                useVectorGlyphRendering: _useVectorGlyphRendering);
            context.PopClip();
        }
    }

    private sealed class GlyphBrushOpacityVisual : FrameworkElement
    {
        private readonly TtfFont _font;

        public GlyphBrushOpacityVisual(TtfFont font)
        {
            _font = font;
            Width = 64f;
            Height = 48f;
        }

        public override void OnRender(DrawingContext context)
        {
            ushort glyphIndex = _font.GetGlyphIndex('A');
            var opaque = new SolidColorBrush(Vector4.One);
            var translucent = new SolidColorBrush(Vector4.One) { Opacity = 0.5f };
            context.DrawGlyphRun(
                new[] { glyphIndex },
                new[] { new Vector2(0f, 40f) },
                _font,
                24f,
                opaque,
                Vector2.Zero);
            context.PushOpacity(0.5f);
            context.DrawGlyphRun(
                new[] { glyphIndex },
                new[] { new Vector2(24f, 40f) },
                _font,
                24f,
                translucent,
                Vector2.Zero);
            context.PopOpacity();
        }
    }

    private sealed class CachedLayerGlyphVisual : FrameworkElement
    {
        private readonly TtfFont _font;

        public CachedLayerGlyphVisual(TtfFont font)
        {
            _font = font;
            Width = 48f;
            Height = 48f;
            CacheAsLayer = true;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawGlyphRun(
                new[] { _font.GetGlyphIndex('A') },
                new[] { new Vector2(8f, 40f) },
                _font,
                24f,
                new SolidColorBrush(Vector4.One),
                Vector2.Zero);
        }
    }

    private sealed class MixedColorTextVisual : FrameworkElement
    {
        private readonly TtfFont _font;

        public MixedColorTextVisual(TtfFont font)
        {
            _font = font;
            Width = 96f;
            Height = 48f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.DrawText(
                "AB",
                _font,
                24f,
                new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)),
                new Vector2(6f, 30f));
        }
    }

    private sealed class TransformedEllipticalRoundedRectangleVisual : FrameworkElement
    {
        public TransformedEllipticalRoundedRectangleVisual()
        {
            Width = 80f;
            Height = 40f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.Commands.Add(new RenderCommand
            {
                Type = RenderCommandType.DrawRoundedRect,
                Brush = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                Rect = new Rect(0f, 0f, 24f, 24f),
                RadiusX = 4f,
                RadiusY = 8f,
                Transform = Matrix4x4.CreateTranslation(20f, 5f, 0f)
            });
        }
    }

    private sealed class ExplicitZeroRadiusYRoundedRectangleVisual : FrameworkElement
    {
        public ExplicitZeroRadiusYRoundedRectangleVisual()
        {
            Width = 32f;
            Height = 24f;
        }

        public override void OnRender(DrawingContext context)
        {
            context.Commands.Add(new RenderCommand
            {
                Type = RenderCommandType.DrawRoundedRect,
                Brush = new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)),
                Rect = new Rect(4f, 4f, 20f, 12f),
                RadiusX = 8f,
                RadiusY = 0f
            });
        }
    }

    private sealed class CountingDisposable : IDisposable
    {
        public int DisposeCount { get; private set; }

        public void Dispose()
        {
            DisposeCount++;
        }
    }
}
