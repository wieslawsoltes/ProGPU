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
}
