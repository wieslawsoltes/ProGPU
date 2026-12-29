using System;
using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using ProGPU.Backend;
using ProGPU.Backend.Native;
using ProGPU.Fonts.Inter;
using ProGPU.Fonts.Noto;
using ProGPU.Scene;
using ProGPU.Scene.Native;
using ProGPU.Tests.Headless;
using ProGPU.Text;
using ProGPU.Text.Shaping;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

/// <summary>
/// Verifies three-way parity (C++ / Rust / C#) for shared canonical WGSL fast-path shaders,
/// OpenType shaping fast paths and fixes (PR #517, 9ed6738f3, 318c2f8e7),
/// pure-C# GPU renderer optimizations (PathAtlas instanced scatter, unmasked SolidRect fast shader,
/// PreserveTarget + DamageRect partial redraw, layer texture pool),
/// and native scene wire contract additions (12B compact glyphs, engine flags).
/// </summary>
public sealed class DotNetThreeWayParityTests
{
    public static TheoryData<string, string, string[]> CanonicalNativeFastShaders => new()
    {
        { "NativeSolidBox", Shaders.NativeSolidBoxShader, new[] { "fn vs_main(", "fn fs_main(", "fn fs_opaque(" } },
        { "NativeStroke", Shaders.NativeStrokeShader, new[] { "fn vs_main(", "fn fs_main(" } },
        { "NativeMonotoneArea", Shaders.NativeMonotoneAreaShader, new[] { "fn vs_main(", "fn fs_main(" } },
        { "NativeTextClip", Shaders.NativeTextClipShader, new[] { "fn vs_main(", "fn fs_main(", "fn fs_main_premultiplied(" } },
        { "TextUpright", Shaders.TextUprightShader, new[] { "fn vs_main(", "fn fs_main(" } },
        { "NativeVectorSolidRect", Shaders.NativeVectorSolidRectShader, new[] { "fn vs_solid_rect(", "fn fs_solid_rect_main_unmasked(" } },
        { "NativeVectorSolidBoxFamily", Shaders.NativeVectorSolidBoxFamilyShader, new[] { "fn vs_solid_box_family(", "fn fs_solid_box_unmasked(", "fn fs_opaque_fill(" } },
        { "NativeTextureRetainedUnmasked", Shaders.NativeTextureRetainedUnmaskedShader, new[] { "fn vs_main(", "fn fs_retained_image_unmasked(" } },
        { "NativeTextureRetainedClip", Shaders.NativeTextureRetainedClipShader, new[] { "fn vs_main(", "fn fs_retained_image_inline_clipped(" } },
        { "NativePathScatter", Shaders.NativePathScatterShader, new[] { "fn vs_scatter(", "fn fs_scatter(" } },
        { "HitTestReadback", Shaders.HitTestReadbackShader, new[] { "fn cs_main(" } },
        { "NativeLayerEffectColorMatrix", Shaders.NativeLayerEffectColorMatrixShader, new[] { "fn vs_layer_effect(", "fn fs_color_matrix(" } },
        { "NativeLayerEffectConvolution", Shaders.NativeLayerEffectConvolutionShader, new[] { "fn vs_layer_effect(", "fn fs_convolution(" } },
        { "NativeLayerEffectComposite", Shaders.NativeLayerEffectCompositeShader, new[] { "fn vs_layer_effect(", "fn fs_composite(" } },
        { "NativeLayerEffectLighting", Shaders.NativeLayerEffectLightingShader, new[] { "fn vs_layer_effect(", "fn fs_lighting(" } },
        { "NativeLayerEffectFactorMultiply", Shaders.NativeLayerEffectFactorMultiplyShader, new[] { "fn vs_layer_effect(", "fn fs_factor_multiply(" } },
        { "NativeLayerEffectMaterialNoise", Shaders.NativeLayerEffectMaterialNoiseShader, new[] { "fn vs_layer_effect(", "fn fs_material_noise(" } },
    };

    [Theory]
    [MemberData(nameof(CanonicalNativeFastShaders))]
    public unsafe void CanonicalNativeShaderCompilesOnLiveWebGpuDevice(
        string key,
        string wgslSource,
        string[] expectedEntryPoints)
    {
        Assert.False(string.IsNullOrWhiteSpace(wgslSource));
        foreach (string entryPoint in expectedEntryPoints)
        {
            Assert.Contains(entryPoint, wgslSource, StringComparison.Ordinal);
        }

        WgpuContext context = HeadlessWindow.Shared.Context;
        using var cache = new RenderPipelineCache(context);
        ShaderModule* module = cache.GetOrCreateShader($"Parity.{key}", wgslSource, $"Parity.{key}");
        Assert.True(module != null, $"WebGPU shader module compilation failed for canonical shader '{key}'.");
    }

    [Theory]
    [InlineData("")]
    [InlineData("Hello, ProGPU!")]
    [InlineData("AVATAR To Wa Yo V. T. F. P.")]
    [InlineData("0123456789 !\"#$%&'()*+,-./:;<=>?@[\\]^_`{|}~")]
    [InlineData("The quick brown fox jumps over the lazy dog 1234567890.")]
    [InlineData("ff ffi ffl fi fl -> --> =>")]
    public void PlainAsciiFastPathMatchesFullOpenTypeShapingBitForBit(string text)
    {
        foreach (TtfFont font in new[] { InterFontFamily.Regular, InterFontFamily.Bold, NotoFontFamily.Japanese })
        {
            var face = new TtfShapingFontFace(font);
            using var fastBuffer = new ShapingBuffer();
            using var fullBuffer = new ShapingBuffer();

            var fastRequest = new ShapingRequest(ShapingDirection.LeftToRight, new OpenTypeTag("latn"));
            var fullRequest = new ShapingRequest(
                ShapingDirection.LeftToRight,
                new OpenTypeTag("latn"),
                flags: ShapingBufferFlags.Verify);

            // Warm cache once, then assert exact equality on both warm and verified paths.
            CpuOpenTypeShaper.Instance.Shape(text, face, fastRequest, fastBuffer);
            CpuOpenTypeShaper.Instance.Shape(text, face, fullRequest, fullBuffer);

            Assert.Equal(fullBuffer.Count, fastBuffer.Count);
            for (int i = 0; i < fullBuffer.Count; i++)
            {
                Assert.Equal(fullBuffer[i].GlyphId, fastBuffer[i].GlyphId);
                Assert.Equal(fullBuffer[i].Cluster, fastBuffer[i].Cluster);
                Assert.Equal(fullBuffer[i].AdvanceX, fastBuffer[i].AdvanceX);
                Assert.Equal(fullBuffer[i].AdvanceY, fastBuffer[i].AdvanceY);
                Assert.Equal(fullBuffer[i].OffsetX, fastBuffer[i].OffsetX);
                Assert.Equal(fullBuffer[i].OffsetY, fastBuffer[i].OffsetY);
                Assert.Equal(fullBuffer[i].CodePoint, fastBuffer[i].CodePoint);
            }
        }
    }

    [Fact]
    public void PlainAsciiFastPathWarmCallIsZeroAllocation()
    {
        var face = new TtfShapingFontFace(InterFontFamily.Regular);
        var request = new ShapingRequest(ShapingDirection.LeftToRight, new OpenTypeTag("latn"));
        using var buffer = new ShapingBuffer();
        const string sample = "AVATAR WAVE 123.45";

        // Warm table + pair kerning slots + buffer capacity.
        CpuOpenTypeShaper.Instance.Shape(sample, face, request, buffer);
        CpuOpenTypeShaper.Instance.Shape(sample, face, request, buffer);

        long before = GC.GetAllocatedBytesForCurrentThread();
        CpuOpenTypeShaper.Instance.Shape(sample, face, request, buffer);
        long after = GC.GetAllocatedBytesForCurrentThread();

        Assert.Equal(sample.Length, buffer.Count);
        Assert.Equal(0L, after - before);
    }

    [Fact]
    public void ProduceUnsafeToConcatMarksExaminedPairAndContextualEditJunctions()
    {
        var face = new TtfShapingFontFace(InterFontFamily.Regular);
        using var buffer = new ShapingBuffer();

        // Inter has contextual substitution rules around '-'/'->' and pair kerning on "AV".
        CpuOpenTypeShaper.Instance.Shape(
            "AV->B",
            face,
            new ShapingRequest(
                ShapingDirection.LeftToRight,
                new OpenTypeTag("latn"),
                flags: ShapingBufferFlags.ProduceUnsafeToConcat),
            buffer);

        Assert.True(buffer.Count > 0);
        bool anyUnsafeToConcat = false;
        for (int i = 0; i < buffer.Count; i++)
        {
            if ((buffer[i].Flags & ShapingGlyphFlags.UnsafeToConcat) != 0)
            {
                anyUnsafeToConcat = true;
                break;
            }
        }
        Assert.True(anyUnsafeToConcat, "Expected ProduceUnsafeToConcat to mark kerned/contextual junctions.");
    }

    [Fact]
    public void PathAtlasMultiPathScatterRendersDistinctFilledPathsInSingleBatch()
    {
        using var window = new HeadlessWindow(96, 64);
        window.Content = new MultiPathBatchVisual();
        window.Render();
        byte[] pixels = window.ReadPixels();

        // First triangle centered near (20, 32) is red; second diamond centered near (72, 32) is blue;
        // gap at (46, 32) remains white.
        AssertPixelApprox(pixels, window.Width, 20, 36, 255, 0, 0, 255);
        AssertPixelApprox(pixels, window.Width, 72, 32, 0, 0, 255, 255);
        AssertPixelApprox(pixels, window.Width, 46, 32, 255, 255, 255, 255);
    }

    [Fact]
    public void PathsOfDifferentSizesKeepTheirPlacesInTheAtlas()
    {
        // Every size is a dispatch with more than one path, and each dispatch scatters its own rasters.
        using var window = new HeadlessWindow(256, 256);
        window.Content = new PathSizesVisual();
        window.Render();
        byte[] pixels = window.ReadPixels();

        foreach ((float x, float y, float size, int color) in PathSizesVisual.Diamonds)
        {
            AssertPixelApprox(pixels, window.Width, (int)(x + size / 2), (int)(y + size / 2),
                color == 0 ? (byte)255 : (byte)0, color == 1 ? (byte)255 : (byte)0, color == 2 ? (byte)255 : (byte)0, 255);
            AssertPixelApprox(pixels, window.Width, (int)x + 1, (int)y + 1, 255, 255, 255, 255);
        }
    }

    [Fact]
    public void CompositorPreserveTargetAndDamageRectUpdatesOnlyDamagedRegion()
    {
        using var window = new HeadlessWindow(
            64,
            64,
            compositorOptions: new CompositorOptions { PrimarySampleCount = 1 });

        // Frame 1: Full red background.
        window.Compositor.PreserveTarget = false;
        window.Compositor.DamageRect = null;
        window.Content = new SolidFillVisual(new Vector4(1f, 0f, 0f, 1f));
        window.Render();

        byte[] frame1 = window.ReadPixels();
        AssertPixelApprox(frame1, window.Width, 8, 8, 255, 0, 0, 255);
        AssertPixelApprox(frame1, window.Width, 48, 48, 255, 0, 0, 255);

        // Frame 2: PreserveTarget=true + DamageRect covering [32..64, 32..64] drawing blue full-screen rect.
        // Pixels outside DamageRect must stay red; pixels inside DamageRect must turn blue.
        window.Compositor.PreserveTarget = true;
        window.Compositor.DamageRect = new Rect(32, 32, 32, 32);
        window.Content = new SolidFillVisual(new Vector4(0f, 0f, 1f, 1f));
        window.Render();

        byte[] frame2 = window.ReadPixels();
        AssertPixelApprox(frame2, window.Width, 8, 8, 255, 0, 0, 255);
        AssertPixelApprox(frame2, window.Width, 8, 48, 255, 0, 0, 255);
        AssertPixelApprox(frame2, window.Width, 48, 8, 255, 0, 0, 255);
        AssertPixelApprox(frame2, window.Width, 48, 48, 0, 0, 255, 255);
    }

    [Fact]
    public void NativeContractAndCompactGlyphWireMatchCppAndRustAbi()
    {
        Assert.Equal(64UL, NativeMethods.EngineGroupsBeforeRootPass);
        Assert.Equal(128UL, NativeMethods.EngineTrustedSceneStream);
        Assert.Equal(256UL, NativeMethods.EngineMemoryProfileBrowser);
        Assert.Equal(512UL, NativeMethods.EngineNoComputeRasterFallback);

        Assert.Equal(19U, (uint)NativeSceneResourceKind.WpfShaderEffect);
        Assert.Equal(20U, (uint)NativeSceneResourceKind.PerspectiveComposite);
        Assert.Equal(1U << 5, (uint)NativeSceneRecordFlags.R8Image);
        Assert.Equal(1U << 6, (uint)NativeSceneRecordFlags.PictureImage);
        Assert.Equal(1U << 7, (uint)NativeSceneRecordFlags.GlyphOutlineKeys);
        Assert.Equal(1U << 8, (uint)NativeSceneRecordFlags.CompactGlyphs);
        Assert.Equal(1U << 14, (uint)NativeSceneLayerFlags.Perspective);

        Assert.Equal(12, Unsafe.SizeOf<NativeCompactGlyph>());

        byte[] buffer = new byte[4096];
        var builder = new NativeSceneStreamBuilder(
            buffer,
            sceneId: 1,
            generation: 1,
            commandCapacity: 4,
            resourceCapacity: 4);

        var style = new NativeSceneTextStyle(
            Vector4.One,
            NativeSceneTextRenderingMode.Grayscale);
        Assert.True(builder.TryAddTextStyleResource(
            resourceId: 1,
            generation: 1,
            MemoryMarshal.CreateReadOnlySpan(ref style, 1),
            out uint styleRes));

        var glyphAtlasDummy = new byte[16];
        Assert.True(builder.TryAddResource(
            NativeSceneResourceKind.GlyphRun,
            resourceId: 2,
            generation: 1,
            glyphAtlasDummy,
            out uint glyphRes));

        NativeCompactGlyph[] compactGlyphs =
        [
            new NativeCompactGlyph(0u, 10.5f, 20.25f),
            new NativeCompactGlyph(3u, 18.0f, 20.25f),
        ];

        // Reject invalid scales or non-finite coordinates.
        Assert.False(builder.TryDrawCompactGlyphRun(
            1, glyphRes, new NativeImageRect(0, 0, 128, 64), compactGlyphs, styleRes, 0, 0f));
        Assert.False(builder.TryDrawCompactGlyphRun(
            1, glyphRes, new NativeImageRect(0, 0, 128, 64), compactGlyphs, styleRes, 0, float.NaN));
        NativeCompactGlyph[] nanGlyph = [new NativeCompactGlyph(0u, float.NaN, 1f)];
        Assert.False(builder.TryDrawCompactGlyphRun(
            1, glyphRes, new NativeImageRect(0, 0, 128, 64), nanGlyph, styleRes, 0, 0.5f));

        const float scale = 0.5f;
        Assert.True(builder.TryDrawCompactGlyphRun(
            commandId: 10,
            resourceIndex: glyphRes,
            bounds: new NativeImageRect(10f, 12f, 40f, 24f),
            glyphs: compactGlyphs,
            styleResourceIndex: styleRes,
            styleIndex: 0u,
            atlasToLogicalScale: scale));

        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));
        Assert.True(stream.Length > 0);

        // Verify the command flags and 24B GlyphDraw header + 2 * 12B CompactGlyph payload.
        NativeMethods.SceneHeader header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        Assert.Equal(1u, header.CommandCount);
        NativeMethods.SceneCommand cmd = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream.Slice((int)header.CommandOffset));
        Assert.Equal(
            NativeSceneRecordFlags.Required |
            NativeSceneRecordFlags.StyledGlyphs |
            NativeSceneRecordFlags.CompactGlyphs,
            cmd.Flags);

        Assert.Equal(24u + 2u * 12u, cmd.PayloadSize);
        NativeSceneGlyphDraw glyphDraw = MemoryMarshal.Read<NativeSceneGlyphDraw>(
            stream.Slice((int)cmd.PayloadOffset));
        Assert.Equal(24u, glyphDraw.StructSize);
        Assert.Equal(styleRes, glyphDraw.StyleResourceIndex);
        Assert.Equal(0u, glyphDraw.StyleIndex);
        Assert.Equal(2u, glyphDraw.GlyphCount);
        Assert.Equal(BitConverter.SingleToUInt32Bits(scale), glyphDraw.Reserved0);

        ReadOnlySpan<NativeCompactGlyph> decoded = MemoryMarshal.Cast<byte, NativeCompactGlyph>(
            stream.Slice((int)cmd.PayloadOffset + Unsafe.SizeOf<NativeSceneGlyphDraw>(), 2 * 12));
        Assert.Equal(0u, decoded[0].OutlineIndex);
        Assert.Equal(10.5f, decoded[0].X);
        Assert.Equal(20.25f, decoded[0].Y);
        Assert.Equal(3u, decoded[1].OutlineIndex);
        Assert.Equal(18.0f, decoded[1].X);
        Assert.Equal(20.25f, decoded[1].Y);
    }

    [Theory]
    [InlineData("12345")]
    [InlineData("A1")]
    [InlineData("1A")]
    [InlineData("AVATAR WAVE 123.45")]
    [InlineData("0123456789 !@#$%^&*()")]
    public void OpenTypeTextShaperShapeAndDesignUnitsUseFastPathWithExactScriptParity(string text)
    {
        var font = InterFontFamily.Regular;
        var verifyOptions = new TextShapingOptions { BufferFlags = ShapingBufferFlags.Verify };

        IReadOnlyList<ShapedGlyph> fastScaled = OpenTypeTextShaper.Shape(text, font, 24f);
        IReadOnlyList<ShapedGlyph> fullScaled = OpenTypeTextShaper.Shape(text, font, 24f, verifyOptions);

        Assert.Equal(fullScaled.Count, fastScaled.Count);
        for (int i = 0; i < fullScaled.Count; i++)
        {
            Assert.Equal(fullScaled[i].GlyphIndex, fastScaled[i].GlyphIndex);
            Assert.Equal(fullScaled[i].Cluster, fastScaled[i].Cluster);
            Assert.Equal(fullScaled[i].CodePoint, fastScaled[i].CodePoint);
            Assert.Equal(fullScaled[i].AdvanceX, fastScaled[i].AdvanceX);
            Assert.Equal(fullScaled[i].AdvanceY, fastScaled[i].AdvanceY);
            Assert.Equal(fullScaled[i].OffsetX, fastScaled[i].OffsetX);
            Assert.Equal(fullScaled[i].OffsetY, fastScaled[i].OffsetY);
            Assert.Equal(fullScaled[i].Flags, fastScaled[i].Flags);
        }

        using var fastBuf = new ShapingBuffer();
        using var fullBuf = new ShapingBuffer();
        OpenTypeTextShaper.ShapeDesignUnits(text, font, TextShapingOptions.Default, fastBuf);
        OpenTypeTextShaper.ShapeDesignUnits(text, font, verifyOptions, fullBuf);

        Assert.Equal(fullBuf.Count, fastBuf.Count);
        for (int i = 0; i < fullBuf.Count; i++)
        {
            Assert.Equal(fullBuf[i].GlyphId, fastBuf[i].GlyphId);
            Assert.Equal(fullBuf[i].AdvanceX, fastBuf[i].AdvanceX);
            Assert.Equal(fullBuf[i].OffsetX, fastBuf[i].OffsetX);
            Assert.Equal(fullBuf[i].OffsetY, fastBuf[i].OffsetY);
            Assert.Equal(fullBuf[i].Flags, fastBuf[i].Flags);
        }
    }

    [Fact]
    public void GlyphCoverageTransferDirectExponentsAndRgbFir5MatchCppAbi()
    {
        Assert.Equal(14u, GlyphCoverageTransfer.DirectBackgroundExponent(0.5f).Encoding);
        Assert.Equal(30u, GlyphCoverageTransfer.DirectBackgroundExponent(1.0f).Encoding);
        Assert.Equal(78u, GlyphCoverageTransfer.DirectBackgroundExponent(2.5f).Encoding);
        Assert.True(GlyphCoverageTransfer.DirectBackgroundExponentStep(0).IsDirectBackgroundExponent);
        Assert.True(GlyphCoverageTransfer.DirectBackgroundExponentStep(64).IsDirectBackgroundExponent);
        Assert.False(GlyphCoverageTransfer.GdiPlusGrayscale(12).IsDirectBackgroundExponent);

        Assert.Throws<ArgumentOutOfRangeException>(() => GlyphCoverageTransfer.DirectBackgroundExponentStep(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => GlyphCoverageTransfer.DirectBackgroundExponentStep(65));
        Assert.Throws<ArgumentOutOfRangeException>(() => GlyphCoverageTransfer.DirectBackgroundExponent(0.25f));
        Assert.Throws<ArgumentOutOfRangeException>(() => GlyphCoverageTransfer.DirectBackgroundExponent(3.0f));

        Assert.Equal(2u, (uint)NativeRgbGlyphFilter.Fir5_8X8);
        var fir5WithTransfer = new NativeSceneRgbGlyphDraw(
            2u,
            NativeRgbGlyphFilter.Fir5_8X8,
            1u,
            1f,
            0f,
            1f,
            1f,
            GlyphCoverageTransfer.DirectBackgroundExponent(1.25f));
        Assert.True(fir5WithTransfer.IsCanonical);

        var invalidGdiOnRgb = new NativeSceneRgbGlyphDraw(
            2u,
            NativeRgbGlyphFilter.Fir5_8X8,
            1u,
            1f,
            0f,
            1f,
            1f,
            GlyphCoverageTransfer.GdiPlusGrayscale(4));
        Assert.False(invalidGdiOnRgb.IsCanonical);
    }

    [Fact]
    public void GpuLayerEffectsExecutesAllSixCanonicalSplitShadersOnLiveWebGpuDevice()
    {
        WgpuContext context = HeadlessWindow.Shared.Context;
        const uint w = 16;
        const uint h = 16;

        byte[] redPixels = new byte[w * h * 4];
        byte[] halfPixels = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            redPixels[i * 4 + 0] = 255;
            redPixels[i * 4 + 1] = 0;
            redPixels[i * 4 + 2] = 0;
            redPixels[i * 4 + 3] = 255;

            halfPixels[i * 4 + 0] = 128;
            halfPixels[i * 4 + 1] = 128;
            halfPixels[i * 4 + 2] = 128;
            halfPixels[i * 4 + 3] = 255;
        }

        using var source = new GpuTexture(
            context, w, h, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "LayerEffects Test Source");
        source.WritePixels<byte>(redPixels);

        using var factor = new GpuTexture(
            context, w, h, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "LayerEffects Test Factor");
        factor.WritePixels<byte>(halfPixels);

        using var dest = new GpuTexture(
            context, w, h, TextureFormat.Rgba8Unorm,
            TextureUsage.RenderAttachment | TextureUsage.CopySrc | TextureUsage.TextureBinding,
            "LayerEffects Test Dest");

        using var effects = new GpuLayerEffects(context);

        // 1. ColorMatrix: invert RGB (red -> cyan).
        effects.ApplyColorMatrix(
            source,
            dest,
            new Vector4(-1f, 0f, 0f, 0f),
            new Vector4(0f, -1f, 0f, 0f),
            new Vector4(0f, 0f, -1f, 0f),
            new Vector4(0f, 0f, 0f, 1f),
            new Vector4(1f, 1f, 1f, 0f));
        byte[] inverted = dest.ReadPixels();
        AssertPixelApprox(inverted, w, 8, 8, 0, 255, 255, 255);

        // 2. FactorMultiply: red * 0.5 -> ~(128, 0, 0, 255).
        effects.ApplyFactorMultiply(source, factor, dest, scale: 1f);
        byte[] modulated = dest.ReadPixels();
        AssertPixelApprox(modulated, w, 8, 8, 128, 0, 0, 255);

        // 3. Smoke-execute the other 4 canonical split shaders on live GPU.
        Span<Vector4> block = stackalloc Vector4[8];
        block[0] = new Vector4(w, h, 0f, 0f);
        effects.Apply(GpuLayerEffectKind.Composite, block, source, factor, dest);
        effects.Apply(GpuLayerEffectKind.Convolution, block, source, null, dest);
        effects.Apply(GpuLayerEffectKind.Lighting, block, source, null, dest);
        effects.Apply(GpuLayerEffectKind.MaterialNoise, block, source, null, dest);
    }

    [Fact]
    public void NativeTextureRetainedUnmaskedRendersStraightAndPremultipliedTextures()
    {
        using var window = new HeadlessWindow(64, 32);
        byte[] straightHalfRed = new byte[16 * 16 * 4];
        byte[] premulHalfBlue = new byte[16 * 16 * 4];
        for (int i = 0; i < 16 * 16; i++)
        {
            straightHalfRed[i * 4 + 0] = 255;
            straightHalfRed[i * 4 + 3] = 128;

            premulHalfBlue[i * 4 + 2] = 128;
            premulHalfBlue[i * 4 + 3] = 128;
        }

        using var texStraight = new GpuTexture(
            window.Context, 16, 16, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Straight Half Red",
            alphaMode: GpuTextureAlphaMode.Straight);
        texStraight.WritePixels<byte>(straightHalfRed);

        using var texPremul = new GpuTexture(
            window.Context, 16, 16, TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst,
            "Premul Half Blue",
            alphaMode: GpuTextureAlphaMode.Premultiplied);
        texPremul.WritePixels<byte>(premulHalfBlue);

        window.Content = new DualTextureVisual(texStraight, texPremul);
        window.Render();
        byte[] pixels = window.ReadPixels();

        // White background + 50% red straight => ~(255, 127, 127, 255).
        AssertPixelApprox(pixels, window.Width, 8, 8, 255, 127, 127, 255);
        // White background + 50% blue premul => ~(127, 127, 255, 255).
        AssertPixelApprox(pixels, window.Width, 40, 8, 127, 127, 255, 255);
    }

    [Fact]
    public void NativeRound2WireAndCAbiStructSizesMatchCppAndRust()
    {
        Assert.Equal(3u, (uint)NativeAnalyticPrimitiveKind.Shadow);
        Assert.Equal(4u, (uint)NativeGroupEffectKind.WpfShader);
        Assert.Equal(64UL, (ulong)NativeEngineOptionsFlags.GroupsBeforeRootPass);
        Assert.Equal(128UL, (ulong)NativeEngineOptionsFlags.TrustedSceneStream);
        Assert.Equal(256UL, (ulong)NativeEngineOptionsFlags.MemoryProfileBrowser);

        Assert.Equal(16, Unsafe.SizeOf<NativeGlyphOutlineKey>());
        Assert.Equal(48, Unsafe.SizeOf<NativeRegisteredGlyphOutline>());
        Assert.Equal(24, Unsafe.SizeOf<NativeSceneGlyphKey>());
        Assert.Equal(56, Unsafe.SizeOf<NativeScenePerspectiveComposite>());
        Assert.Equal(16, Unsafe.SizeOf<NativeSceneDeltaRange>());
        Assert.Equal(56, Unsafe.SizeOf<NativeSceneDelta>());
        Assert.Equal(24, Unsafe.SizeOf<NativeSceneStoreMetrics>());
        Assert.Equal(56, Unsafe.SizeOf<NativeUploadCounters>());
        Assert.Equal(448, Unsafe.SizeOf<NativeMemoryCensus>());
        Assert.Equal(256, Unsafe.SizeOf<NativeFrameCounters>());
        Assert.Equal(40, Unsafe.SizeOf<NativePipelineRecordInfo>());
        Assert.Equal(40, Unsafe.SizeOf<NativePrewarmStatus>());

        byte[] destination = new byte[8192];
        var builder = new NativeSceneStreamBuilder(destination, sceneId: 500, generation: 1, commandCapacity: 8, resourceCapacity: 8);

        byte[] bgra = new byte[16];
        byte[] r8 = new byte[4];
        byte[] nested = new byte[32];
        Assert.True(builder.TryAddBgra8ImageResource(1, 1, bgra, out _));
        Assert.True(builder.TryAddR8ImageResource(2, 1, r8, out _));
        Assert.True(builder.TryAddPictureImageResource(3, 1, 8, 8, nested, out _));

        NativeSceneGlyphKey[] glyphKeys = [new NativeSceneGlyphKey(new NativeGlyphOutlineKey(7UL, 42u), 16f, 0.25f)];
        Assert.True(builder.TryAddGlyphOutlineKeysResource(4, 1, glyphKeys, out _));

        var perspective = new NativeScenePerspectiveComposite(
            sampling: 1u,
            1f, 0f, 0f,
            0f, 1f, 0f,
            0f, 0f, 1f);
        Assert.True(builder.TryAddPerspectiveCompositeResource(5, 1, in perspective, out uint perspRes));

        var perspLayer = new NativeSceneLayer(
            opacity: 1f,
            blendMode: GpuBlendMode.SrcOver,
            flags: NativeSceneLayerFlags.Bounds | NativeSceneLayerFlags.Perspective,
            bounds: new NativeImageRect(0f, 0f, 64f, 64f),
            tileCompositeResourceIndex: perspRes);
        Assert.True(builder.TryPushLayer(1, in perspLayer));
        Assert.True(builder.TryPopLayer(2));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));
        Assert.True(stream.Length > 0);
    }

    [Fact]
    public void GpuPictureNativeSceneCompilerOptInCompactGlyphsReducesWireSize()
    {
        using var picture = new GpuPicture(
            [
                new RenderCommand
                {
                    Type = RenderCommandType.DrawText,
                    Text = "Hello ProGPU Compact Glyphs!",
                    Font = InterFontFamily.Regular,
                    FontSize = 18f,
                    Brush = new SolidColorBrush(Vector4.One),
                    Position = new Vector2(10f, 24f),
                    PreferGlyphAtlas = true
                }
            ],
            Array.Empty<Vector2>(),
            Array.Empty<double>(),
            Array.Empty<Line3D>(),
            Array.Empty<float>());

        Assert.True(GpuPictureNativeSceneCompiler.TryCompile(
            picture,
            sceneId: 700,
            generation: 1,
            NativePictureCompileOptions.Default,
            out NativeCompiledPicture? standard,
            out _));
        Assert.True(GpuPictureNativeSceneCompiler.TryCompile(
            picture,
            sceneId: 701,
            generation: 1,
            NativePictureCompileOptions.Default with { UseCompactGlyphs = true },
            out NativeCompiledPicture? compact,
            out _));

        Assert.NotNull(standard);
        Assert.NotNull(compact);
        Assert.True(
            compact!.Stream.Length < standard!.Stream.Length,
            $"Expected compact glyph stream ({compact.Stream.Length}B) to be smaller than 64B positioned stream ({standard.Stream.Length}B).");
    }

    private sealed class DualTextureVisual(GpuTexture left, GpuTexture right) : FrameworkElement
    {
        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(new SolidColorBrush(Vector4.One), null, new Rect(0, 0, 64, 32));
            context.DrawTexture(left, new Rect(0, 0, 16, 16));
            context.DrawTexture(right, new Rect(32, 0, 16, 16));
        }
    }

    private static void AssertPixelApprox(byte[] pixels, uint width, int x, int y, byte r, byte g, byte b, byte a)
    {
        int offset = (y * (int)width + x) * 4;
        Assert.True(
            Math.Abs(pixels[offset] - r) <= 2 &&
            Math.Abs(pixels[offset + 1] - g) <= 2 &&
            Math.Abs(pixels[offset + 2] - b) <= 2 &&
            Math.Abs(pixels[offset + 3] - a) <= 2,
            $"Pixel ({x},{y}) expected ({r},{g},{b},{a}) but got ({pixels[offset]},{pixels[offset + 1]},{pixels[offset + 2]},{pixels[offset + 3]}).");
    }

    private sealed class SolidFillVisual(Vector4 color) : FrameworkElement
    {
        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 64, 64));
        }
    }

    private sealed class MultiPathBatchVisual : FrameworkElement
    {
        private readonly PathGeometry _triangle = PathGeometry.Parse("M 20 8 L 36 52 L 4 52 Z");
        private readonly PathGeometry _diamond = PathGeometry.Parse("M 72 8 L 90 32 L 72 56 L 54 32 Z");

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(new SolidColorBrush(Vector4.One), null, new Rect(0, 0, 96, 64));
            context.DrawPath(new SolidColorBrush(new Vector4(1f, 0f, 0f, 1f)), null, _triangle);
            context.DrawPath(new SolidColorBrush(new Vector4(0f, 0f, 1f, 1f)), null, _diamond);
        }
    }

    private sealed class PathSizesVisual : FrameworkElement
    {
        internal static readonly (float X, float Y, float Size, int Color)[] Diamonds =
        [
            (0, 0, 14, 0), (20, 0, 14, 1), (40, 0, 14, 2),
            (0, 20, 28, 0), (40, 20, 28, 1), (80, 20, 28, 2),
            (0, 60, 60, 0), (70, 60, 60, 1), (140, 60, 60, 2),
            (0, 130, 100, 0), (120, 130, 100, 1)
        ];

        public override void OnRender(DrawingContext context)
        {
            context.DrawRectangle(new SolidColorBrush(Vector4.One), null, new Rect(0, 0, 256, 256));
            foreach ((float x, float y, float size, int color) in Diamonds)
            {
                // The sizes differ a little, so that every path is a raster of its own.
                float right = size - color, half = size / 2;
                context.DrawPath(
                    new SolidColorBrush(new Vector4(color == 0 ? 1f : 0f, color == 1 ? 1f : 0f, color == 2 ? 1f : 0f, 1f)),
                    null,
                    PathGeometry.Parse(FormattableString.Invariant(
                        $"M {x + half} {y} L {x + right} {y + half} L {x + half} {y + size} L {x} {y + half} Z")));
            }
        }
    }
}
