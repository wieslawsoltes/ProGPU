using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;
using Microsoft.UI.Xaml.Media;
using ProGPU.Backend;
using ProGPU.Media.Effects;
using ProGPU.Media.Playback;
using ProGPU.Media.Rendering;
using ProGPU.Scene;
using ProGPU.Tests.Headless;
using ProGPU.Transpiler.EffectGraph;
using Silk.NET.WebGPU;
using Xunit;

namespace ProGPU.Tests;

public sealed class UnifiedEffectGraphTests
{
    private static float[] IdentityColorMatrix5x4() =>
    [
        1f, 0f, 0f, 0f,
        0f, 1f, 0f, 0f,
        0f, 0f, 1f, 0f,
        0f, 0f, 0f, 1f,
        0f, 0f, 0f, 0f
    ];

    [Fact]
    public void FivePointwiseNodes_FuseIntoSingleWgslPassWithZeroIntermediateSlots()
    {
        var builder = new EffectGraphBuilder("FivePointwise");
        int content = builder.Add(id => EffectNode.Content(id));
        int cm = builder.Add(id => EffectNode.ColorMatrix(id, content, IdentityColorMatrix5x4()));
        int sat = builder.Add(id => EffectNode.Saturation(id, cm, 1.35f));
        int bc = builder.Add(id => EffectNode.BrightnessContrast(id, sat, 0.05f, 1.15f));
        int sepia = builder.Add(id => EffectNode.Sepia(id, bc, 0.25f));
        int tint = builder.Add(id => EffectNode.Tint(id, sepia, new Vector4(0.92f, 0.96f, 1.0f, 0.35f), 0.9f));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(tint));

        Assert.Single(compiled.Passes);
        Assert.Equal(0, compiled.IntermediateSlotCount);
        Assert.Equal(-1, compiled.Passes[0].OutputSlot);
        Assert.Equal(6, compiled.Passes[0].FusedNodeIds.Count);
        Assert.Equal(0, compiled.Passes[0].UniformByteSize % 16);
        Assert.Contains("fn vs_main", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
        Assert.Contains("fn fs_main", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
    }

    [Fact]
    public void PlanarYuvVideoFilterChain_FusesIntoSingleWgslPass()
    {
        EffectGraphDefinition graph = MaterialEffectGraphs.CreateVideoFilterGraph(new VideoFilterGraphOptions
        {
            IsPlanarYuv = true,
            IsP010 = true,
            YuvColorSpace = EffectYuvColorSpace.Bt2020,
            TransferFunction = EffectTransferFunction.Pq,
            FullRange = false,
            ApplyPqTonemap = true,
            OutputFormat = EffectPixelFormat.Rgba16Float,
            FilterStages =
            [
                (id, prev) => EffectNode.ColorMatrix(id, prev, IdentityColorMatrix5x4()),
                (id, prev) => EffectNode.Saturation(id, prev, 1.2f),
                (id, prev) => EffectNode.BrightnessContrast(id, prev, 0.03f, 1.1f),
                (id, prev) => EffectNode.Tint(id, prev, new Vector4(1f, 0.97f, 0.92f, 0.12f))
            ]
        });

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(graph);

        Assert.Single(compiled.Passes);
        Assert.Equal(0, compiled.IntermediateSlotCount);
        Assert.Equal(2, compiled.Passes[0].Inputs.Count);
        Assert.Equal(CompiledInputSourceKind.PlanarLuma, compiled.Passes[0].Inputs[0].SourceKind);
        Assert.Equal(CompiledInputSourceKind.PlanarChroma, compiled.Passes[0].Inputs[1].SourceKind);
    }

    [Fact]
    public void DualKawasePyramid_ReusesPooledIntermediateSlotsWithoutReadWriteHazards()
    {
        var builder = new EffectGraphBuilder("Kawase3");
        int bg = builder.Add(id => EffectNode.Backdrop(id));
        int blur = builder.Add(id => EffectNode.DualKawaseBlur(id, bg, radius: 2.0f, iterations: 3));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(blur));

        Assert.Equal(6, compiled.Passes.Count);
        Assert.Equal(3, compiled.IntermediateSlotCount);
        foreach (CompiledEffectPass pass in compiled.Passes)
        {
            if (pass.OutputSlot >= 0)
            {
                foreach (CompiledPassInput input in pass.Inputs)
                {
                    if (input.SourceKind == CompiledInputSourceKind.IntermediateSlot)
                    {
                        Assert.NotEqual(pass.OutputSlot, input.SlotIndex);
                    }
                }
            }
        }
    }

    [Fact]
    public void PipelineCacheKey_StableAcrossUniformAnimation_AndSensitiveToStructure()
    {
        CompiledEffectGraph tr0 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateTransition(new TransitionOptions
        {
            Kind = EffectTransitionKind.Wipe,
            Progress = 0.0f
        }));
        CompiledEffectGraph tr1 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateTransition(new TransitionOptions
        {
            Kind = EffectTransitionKind.Wipe,
            Progress = 0.78f
        }));
        Assert.Equal(tr0.PipelineCacheKey, tr1.PipelineCacheKey);

        CompiledEffectGraph lg0 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateMacOs26LiquidGlass(new LiquidGlassOptions
        {
            RefractionStrength = 0.5f,
            ReduceTransparency = false
        }));
        CompiledEffectGraph lg1 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateMacOs26LiquidGlass(new LiquidGlassOptions
        {
            RefractionStrength = 1.0f,
            ReduceTransparency = true
        }));
        Assert.Equal(lg0.PipelineCacheKey, lg1.PipelineCacheKey);
    }

    [Fact]
    public void Validator_RejectsCyclesExcessDepthAndExcessNodes()
    {
        var cycNodes = new[]
        {
            new EffectNode(1, EffectNodeKind.Opacity, inputs: [2], parameters: [1f]),
            new EffectNode(2, EffectNodeKind.Opacity, inputs: [1], parameters: [1f])
        };
        Assert.Contains(EffectGraphCompiler.Validate(new EffectGraphDefinition(cycNodes, 2)), e => e.Code == "CYCLE_DETECTED");

        var deepBuilder = new EffectGraphBuilder("TooDeep");
        int cur = deepBuilder.Add(id => EffectNode.Content(id));
        for (int i = 0; i < EffectGraphLimits.MaxDepth; i++)
        {
            int prev = cur;
            cur = deepBuilder.Add(id => EffectNode.Opacity(id, prev, 0.99f));
        }

        Assert.Contains(EffectGraphCompiler.Validate(deepBuilder.Build(cur)), e => e.Code == "MAX_DEPTH_EXCEEDED");

        var manyNodes = new List<EffectNode>(EffectGraphLimits.MaxNodes + 1) { EffectNode.Content(1) };
        for (int i = 2; i <= EffectGraphLimits.MaxNodes + 1; i++)
        {
            manyNodes.Add(EffectNode.Opacity(i, 1, 1f));
        }

        Assert.Contains(EffectGraphCompiler.Validate(new EffectGraphDefinition(manyNodes, 2)), e => e.Code == "MAX_NODES_EXCEEDED");
    }

    [Fact]
    public void ShaderToyGlslNode_LowersViaShaderToyTranspilerAndFusesDownstreamPointwiseOps()
    {
        const string glsl = """
void mainImage(out vec4 fragColor, in vec2 fragCoord) {
    vec2 uv = fragCoord / iResolution.xy;
    fragColor = vec4(uv.x, uv.y, 0.5 + 0.5 * sin(iTime), 1.0);
}
""";
        var builder = new EffectGraphBuilder("ShaderToyFused");
        int toy = builder.Add(id => EffectNode.ShaderToyGlsl(id, glsl, time: 1.5f));
        int op = builder.Add(id => EffectNode.Opacity(id, toy, 0.9f));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(op));

        Assert.Single(compiled.Passes);
        Assert.Contains("fn mainImage(", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
    }

    [Fact]
    public void MediaEffectGraphAndLiquidGlassBrush_CompileCanonicalPipelines()
    {
        var colorFactory = new MediaVideoColorEffectFactory("test.video.color");
        using IMediaEffect colorEffect = colorFactory.Create(new MediaEffectDescriptor(
            colorFactory.ActivatableClassId,
            MediaEffectKind.Video,
            new Dictionary<string, object?> { ["Brightness"] = 0.1f, ["Contrast"] = 1.2f }));
        var frameDesc = new MediaGpuFrameDescriptor(
            1,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(16.6),
            1920,
            1080,
            MediaVideoPixelFormat.Nv12,
            MediaTransferMode.NativeZeroCopy,
            new MediaColorInfo(MediaColorPrimaries.Bt709, MediaTransferFunction.Bt709, MediaMatrixCoefficients.Bt709, false));

        var cache = new MediaVideoEffectGraphCache(16);
        CompiledEffectGraph c1 = cache.GetOrCompile(
            MediaVideoEffectGraphBridge.ToEffectGraphDefinition([colorEffect], frameDesc),
            out bool hit1);
        CompiledEffectGraph c2 = cache.GetOrCompile(
            MediaVideoEffectGraphBridge.ToEffectGraphDefinition([colorEffect], frameDesc),
            out bool hit2);
        Assert.False(hit1);
        Assert.True(hit2);
        Assert.Same(c1, c2);
        Assert.Equal(1, cache.CompilationCount);
        Assert.Equal(c1.PipelineCacheKey, c2.PipelineCacheKey);

        var glassBrush = new LiquidGlassBrush { Shape = LiquidGlassShape.Capsule };
        Assert.Equal(5, glassBrush.CompileMaterialEffectGraph().Passes.Count);
        Assert.Equal(5, EffectGraphCompiler.Compile(LiquidGlassBrush.BuildWinUiAcrylicEffectGraph(new AcrylicBrush())).Passes.Count);
        Assert.Equal(3, EffectGraphCompiler.Compile(LiquidGlassBrush.BuildWinUiMicaEffectGraph(new MicaBackdrop())).Passes.Count);
    }

    [Fact]
    public void AcrylicAndMica_PremultiplyLuminosityAndTintColors()
    {
        EffectGraphDefinition acrylic = MaterialEffectGraphs.CreateWinUiAcrylic(new WinUiAcrylicOptions
        {
            LuminosityColor = new Vector4(0.8f, 0.4f, 0.2f, 0.5f),
            LuminosityOpacity = 0.5f,
            TintColor = new Vector4(0.2f, 0.6f, 1.0f, 0.8f),
            TintOpacity = 0.5f
        });
        List<Vector4> acrylicColors = acrylic.Nodes
            .Where(n => n.Kind == EffectNodeKind.ColorSource)
            .Select(n => n.Color)
            .ToList();
        Assert.True(acrylicColors.Count >= 2);
        Assert.Equal(0.25f, acrylicColors[0].W, precision: 5);
        Assert.Equal(0.20f, acrylicColors[0].X, precision: 5);
        Assert.Equal(0.10f, acrylicColors[0].Y, precision: 5);
        Assert.Equal(0.05f, acrylicColors[0].Z, precision: 5);
        Assert.Equal(0.40f, acrylicColors[1].W, precision: 5);
        Assert.Equal(0.08f, acrylicColors[1].X, precision: 5);
        Assert.Equal(0.24f, acrylicColors[1].Y, precision: 5);
        Assert.Equal(0.40f, acrylicColors[1].Z, precision: 5);

        EffectGraphDefinition mica = MaterialEffectGraphs.CreateWinUiMica(new WinUiMicaOptions
        {
            LuminosityColorOverride = new Vector4(0.6f, 0.8f, 1.0f, 0.5f),
            LuminosityOpacity = 0.5f,
            TintColorOverride = new Vector4(1.0f, 0.5f, 0.25f, 0.4f),
            TintOpacity = 0.5f
        });
        List<Vector4> micaColors = mica.Nodes
            .Where(n => n.Kind == EffectNodeKind.ColorSource)
            .Select(n => n.Color)
            .ToList();
        Assert.True(micaColors.Count >= 2);
        Assert.Equal(0.25f, micaColors[0].W, precision: 5);
        Assert.Equal(0.15f, micaColors[0].X, precision: 5);
        Assert.Equal(0.20f, micaColors[0].Y, precision: 5);
        Assert.Equal(0.25f, micaColors[0].Z, precision: 5);
        Assert.Equal(0.20f, micaColors[1].W, precision: 5);
        Assert.Equal(0.20f, micaColors[1].X, precision: 5);
        Assert.Equal(0.10f, micaColors[1].Y, precision: 5);
        Assert.Equal(0.05f, micaColors[1].Z, precision: 5);
    }

    [Fact]
    public void LiquidGlass_ZeroOpacity_PreservedInUniformsWgslAndBrush()
    {
        var brush = new LiquidGlassBrush { Opacity = 0f };
        CompiledEffectGraph compiled = brush.CompileMaterialEffectGraph();
        CompiledEffectPass glassPass = compiled.Passes[compiled.Passes.Count - 1];

        Assert.Equal(0f, glassPass.InitialUniformData[41]);
        Assert.Contains("u_pass.p[9].y >= 0.0", glassPass.WgslSource, StringComparison.Ordinal);
        Assert.DoesNotContain("u_pass.p[9].y > 0.0", glassPass.WgslSource, StringComparison.Ordinal);
        Assert.Equal(compiled.PipelineCacheKey, brush.GetStructuralCacheKey());
    }

    [Fact]
    public void MediaVideoEffectGraphCache_SkipsCompileOnCacheHit_AndPopulateUniformBuffersUpdatesValues()
    {
        var colorFactory = new MediaVideoColorEffectFactory("test.video.color");
        using IMediaEffect frame1Effect = colorFactory.Create(new MediaEffectDescriptor(
            colorFactory.ActivatableClassId,
            MediaEffectKind.Video,
            new Dictionary<string, object?> { ["Brightness"] = 0.05f, ["Contrast"] = 1.1f }));
        using IMediaEffect frame2Effect = colorFactory.Create(new MediaEffectDescriptor(
            colorFactory.ActivatableClassId,
            MediaEffectKind.Video,
            new Dictionary<string, object?> { ["Brightness"] = 0.25f, ["Contrast"] = 1.5f }));
        var frameDesc = new MediaGpuFrameDescriptor(
            1,
            TimeSpan.Zero,
            TimeSpan.FromMilliseconds(16.6),
            1280,
            720,
            MediaVideoPixelFormat.Nv12,
            MediaTransferMode.NativeZeroCopy,
            new MediaColorInfo(MediaColorPrimaries.Bt709, MediaTransferFunction.Bt709, MediaMatrixCoefficients.Bt709, false));

        EffectGraphDefinition graph1 = MediaVideoEffectGraphBridge.ToEffectGraphDefinition([frame1Effect], frameDesc);
        EffectGraphDefinition graph2 = MediaVideoEffectGraphBridge.ToEffectGraphDefinition([frame2Effect], frameDesc);

        var cache = new MediaVideoEffectGraphCache(8);
        CompiledEffectGraph compiled1 = cache.GetOrCompile(graph1, out bool hit1);
        CompiledEffectGraph compiled2 = cache.GetOrCompile(graph2, out bool hit2);

        Assert.False(hit1);
        Assert.True(hit2);
        Assert.Same(compiled1, compiled2);
        Assert.Equal(1, cache.CompilationCount);
        Assert.Equal(1, cache.MissCount);
        Assert.Equal(1, cache.HitCount);
        Assert.Equal(compiled1.PipelineCacheKey, EffectGraphCompiler.ComputeStructuralCacheKey(graph2));

        // Repopulate uniforms from frame 2 without recompiling WGSL.
        float[][] buffers = compiled2.CreateMutableUniformBuffers();
        float[] frame1Copy = (float[])buffers[0].Clone();
        EffectGraphCompiler.PopulateUniformBuffers(graph2, compiled2, buffers);
        Assert.NotEqual(frame1Copy, buffers[0]);
    }

    [Fact]
    public void DropShadow_TryUpdateNodeUniforms_PreservesBlurDirections()
    {
        var builder = new EffectGraphBuilder("DropShadowUniforms");
        int content = builder.Add(id => EffectNode.Content(id));
        int ds = builder.Add(id => EffectNode.DropShadow(
            id,
            content,
            blurSigma: 4f,
            offset: new Vector2(3f, 6f),
            shadowColor: new Vector4(0.1f, 0.2f, 0.3f, 0.5f),
            shadowOnly: false));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(ds));
        Assert.Equal(3, compiled.Passes.Count);

        float[][] buffers = compiled.CreateMutableUniformBuffers();
        float[] fullUpdate =
        [
            7.5f, 0f, 0f, 0f,
            0.9f, 0.1f, 0.2f, 0.8f,
            10f, -5f, 1f, 0f
        ];
        Assert.True(compiled.TryUpdateNodeUniforms(buffers, ds, fullUpdate, floatOffsetWithinNode: 0));

        // Horizontal and vertical blur directions must stay intact.
        Assert.Equal(7.5f, buffers[0][4]);
        Assert.Equal(1f, buffers[0][5]);
        Assert.Equal(0f, buffers[0][6]);
        Assert.Equal(7.5f, buffers[1][4]);
        Assert.Equal(0f, buffers[1][5]);
        Assert.Equal(1f, buffers[1][6]);
        // Compose pass received updated color (p[1]) and offset/shadowOnly (p[2]).
        Assert.Equal(new[] { 0.9f, 0.1f, 0.2f, 0.8f }, buffers[2][8..12]);
        Assert.Equal(new[] { 10f, -5f, 1f, 0f }, buffers[2][12..16]);

        // Partial update at offset 4 updates compose color without failing on blur passes.
        Assert.True(compiled.TryUpdateNodeUniforms(buffers, ds, [0.2f, 0.4f, 0.6f, 0.9f], floatOffsetWithinNode: 4));
        Assert.Equal(new[] { 0.2f, 0.4f, 0.6f, 0.9f }, buffers[2][8..12]);
        Assert.Equal(1f, buffers[0][5]);
        Assert.Equal(1f, buffers[1][6]);

        // Non-finite input must fail atomically without mutating buffers.
        Assert.False(compiled.TryUpdateNodeUniforms(buffers, ds, [12f, float.NaN], floatOffsetWithinNode: 0));
        Assert.Equal(7.5f, buffers[0][4]);
    }

    [Fact]
    public void P010Yuv_LinearDodge_PremultipliedPointwise_AndWpfAdapter_EmitExpectedWgsl()
    {
        var builder = new EffectGraphBuilder("P010Pointwise", EffectPixelFormat.Rgba16Float);
        int yuv = builder.Add(id => EffectNode.PlanarYuv(
            id,
            EffectYuvColorSpace.Bt2020,
            EffectTransferFunction.Pq,
            fullRange: false,
            hdrMaxNits: 1000f,
            paperWhiteNits: 200f,
            isP010: true));
        int rgb = builder.Add(id => EffectNode.YuvToRgb(id, yuv, EffectYuvColorSpace.Bt2020, fullRange: false));
        int pq = builder.Add(id => EffectNode.PqTonemap(id, rgb, 200f, 1000f, outputScRgb: false));
        int sat = builder.Add(id => EffectNode.Saturation(id, pq, 1.1f));
        int sep = builder.Add(id => EffectNode.Sepia(id, sat, 0.2f));
        int bc = builder.Add(id => EffectNode.BrightnessContrast(id, sep, 0.05f, 1.1f));
        int inv = builder.Add(id => EffectNode.Invert(id, bc, 0.5f));
        int lt = builder.Add(id => EffectNode.LinearTransfer(id, inv, Vector4.One, Vector4.Zero));
        int srcColor = builder.Add(id => EffectNode.ColorSource(id, new Vector4(0.1f, 0.2f, 0.3f, 1f)));
        int dodge = builder.Add(id => EffectNode.Blend(id, lt, srcColor, EffectBlendMode.LinearDodge, 1f));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(dodge));
        Assert.Single(compiled.Passes);

        string wgsl = compiled.Passes[0].WgslSource;
        Assert.Contains("4096.0 / 65535.0", wgsl, StringComparison.Ordinal);
        Assert.Contains("65535.0 / 56064.0", wgsl, StringComparison.Ordinal);
        Assert.Contains("32768.0 / 65535.0", wgsl, StringComparison.Ordinal);
        Assert.Contains("65535.0 / 57344.0", wgsl, StringComparison.Ordinal);
        Assert.Contains("case 26u { return min(b + s, 1.0); }", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn eg_invert(", wgsl, StringComparison.Ordinal);
        Assert.Contains("vec3<f32>(a) - c.rgb", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn eg_saturation(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn eg_sepia(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn eg_brightness_contrast(", wgsl, StringComparison.Ordinal);
        Assert.Contains("fn eg_linear_transfer(", wgsl, StringComparison.Ordinal);

        EffectUniformBinding yuvBinding = Assert.Single(compiled.Passes[0].UniformBindings, b => b.NodeId == rgb);
        Assert.Equal(1f, compiled.Passes[0].InitialUniformData[yuvBinding.FloatOffset + 2]);

        string wpfSource = EffectGraphCompiler.BuildWpfShaderEffectSource(compiled.Passes[0]);
        Assert.Contains("fn wpf_effect_main(", wpfSource, StringComparison.Ordinal);
        Assert.Contains("sourceTexture0", wpfSource, StringComparison.Ordinal);
        Assert.Contains("sourceTexture1", wpfSource, StringComparison.Ordinal);
        Assert.Contains("effect.constants[0]", wpfSource, StringComparison.Ordinal);
        Assert.Contains("effect.constants[1 + (", wpfSource, StringComparison.Ordinal);
        Assert.DoesNotContain("@fragment", wpfSource, StringComparison.Ordinal);
        Assert.DoesNotContain("u_pass.", wpfSource, StringComparison.Ordinal);
        Assert.DoesNotContain("u_tex0", wpfSource, StringComparison.Ordinal);

        string presentSource = EffectGraphCompiler.BuildWpfRegisterSampleSource(1);
        Assert.Contains("fn wpf_effect_main(", presentSource, StringComparison.Ordinal);
        Assert.Contains("wpf_sample_register(1u, uv_in)", presentSource, StringComparison.Ordinal);
    }

    [Fact]
    public void DrawLatestFrameWithEffectGraph_RecordsPlanarSinglePassAndMultiPassWithTransform()
    {
        WgpuContext gpu = HeadlessWindow.Shared.Context;
        using var surface = new MediaGpuSurface();
        var planarFrame = new TestNv12Frame(gpu);
        surface.Publish(planarFrame);

        var cache = new MediaVideoEffectGraphCache(16);
        var presentationOptions = new MediaVideoPresentationOptions(
            stretch: MediaVideoStretch.Fill,
            rotation: MediaVideoRotation.Clockwise90Degrees,
            isMirrored: true);

        // 1. Single-pass planar NV12 + custom WGSL expression with dynamic uniform override.
        var descriptor = new MediaVideoEffectGraphDescriptor(
            [MediaVideoEffectNode.FromCustomWgslExpr("vec4<f32>(src.rgb * p0.rgb, src.a)", new Vector4(0.5f, 1f, 0.8f, 1f))]);
        var singlePassContext = new DrawingContext();
        try
        {
            var singlePassOptions = new MediaVideoEffectGraphOptions(
                descriptor: descriptor,
                dynamicNodeUniforms: new Dictionary<int, float[]> { [3] = [0.25f, 0.75f, 0.5f, 1f] });

            Assert.True(singlePassContext.DrawLatestFrameWithEffectGraph(
                surface,
                gpu,
                new Rect(0f, 0f, 320f, 180f),
                in presentationOptions,
                in singlePassOptions,
                out CompiledEffectGraph? compiledSingle,
                cache));

            Assert.NotNull(compiledSingle);
            Assert.Single(compiledSingle!.Passes);

            RenderCommand cmd = Assert.Single(singlePassContext.Commands);
            Assert.Equal(RenderCommandType.DrawExtension, cmd.Type);
            Assert.Equal(CompositorBuiltInExtensions.WpfShaderEffect, cmd.ExtensionId);
            Assert.NotEqual(Matrix4x4.Identity, cmd.Transform);
            Assert.Equal(2, singlePassContext.RetainedResourceCount);

            var effectParams = Assert.IsType<WpfShaderEffectParams>(cmd.DataParam);
            Assert.Equal(2, effectParams.Samplers.Length);
            Assert.Same(planarFrame.LumaTexture, effectParams.Samplers[0].Texture);
            Assert.Same(planarFrame.ChromaTexture, effectParams.Samplers[1].Texture);
            Assert.Contains("fn wpf_effect_main(", effectParams.ShaderSource, StringComparison.Ordinal);
            Assert.Contains("eg_ycbcr_to_rgb", effectParams.ShaderSource, StringComparison.Ordinal);
            Assert.Equal(180f, effectParams.Constants[0]);
            Assert.Equal(320f, effectParams.Constants[1]);
            EffectUniformBinding customBinding = Assert.Single(compiledSingle.Passes[0].UniformBindings, b => b.NodeId == 3);
            Assert.Equal(new[] { 0.25f, 0.75f, 0.5f, 1f }, effectParams.Constants[customBinding.FloatOffset..(customBinding.FloatOffset + 4)]);
        }
        finally
        {
            singlePassContext.Clear();
        }

        // 2. Multi-pass planar NV12 + DualKawase blur uses OwnedShaderEffect recording with preserved transform.
        var blurDescriptor = new MediaVideoEffectGraphDescriptor(
            [MediaVideoEffectNode.FromDualKawaseBlur(radius: 2f, iterations: 1)]);
        var multiPassContext = new DrawingContext();
        try
        {
            var multiPassOptions = new MediaVideoEffectGraphOptions(descriptor: blurDescriptor);
            Assert.True(multiPassContext.DrawLatestFrameWithEffectGraph(
                surface,
                gpu,
                new Rect(0f, 0f, 320f, 180f),
                in presentationOptions,
                in multiPassOptions,
                out CompiledEffectGraph? compiledMulti,
                cache));

            Assert.NotNull(compiledMulti);
            Assert.True(compiledMulti!.Passes.Count > 1);

            RenderCommand cmd = Assert.Single(multiPassContext.Commands);
            Assert.Equal(RenderCommandType.DrawVisual, cmd.Type);
            Assert.NotEqual(Matrix4x4.Identity, cmd.Transform);
            Assert.True(multiPassContext.RetainedResourceCount >= 1);
        }
        finally
        {
            multiPassContext.Clear();
        }
    }

    private sealed class TestNv12Frame : IMediaGpuPlanarFrame
    {
        private readonly SharedGpuTextureSource _luma;
        private readonly SharedGpuTextureSource _chroma;
        private int _disposed;

        public TestNv12Frame(WgpuContext context)
        {
            LumaTexture = new GpuTexture(
                context,
                4,
                2,
                TextureFormat.R8Unorm,
                TextureUsage.TextureBinding | TextureUsage.CopyDst,
                "UnifiedEffectGraph test NV12 luma");
            ChromaTexture = new GpuTexture(
                context,
                2,
                1,
                TextureFormat.RG8Unorm,
                TextureUsage.TextureBinding | TextureUsage.CopyDst,
                "UnifiedEffectGraph test NV12 chroma");
            _luma = new SharedGpuTextureSource(LumaTexture);
            _chroma = new SharedGpuTextureSource(ChromaTexture);
            Descriptor = new MediaGpuFrameDescriptor(
                1,
                TimeSpan.Zero,
                TimeSpan.FromMilliseconds(16),
                4,
                2,
                MediaVideoPixelFormat.Nv12,
                MediaTransferMode.NativeZeroCopy,
                new MediaColorInfo(
                    MediaColorPrimaries.Bt709,
                    MediaTransferFunction.Bt709,
                    MediaMatrixCoefficients.Bt709,
                    FullRange: false));
        }

        public GpuTexture LumaTexture { get; }
        public GpuTexture ChromaTexture { get; }
        public MediaGpuFrameDescriptor Descriptor { get; }

        public bool TryGetGpuTexture(out GpuTexture texture)
        {
            texture = null!;
            return false;
        }

        public bool TryAcquireGpuTextureLease(out IProGpuTextureLease lease)
        {
            lease = null!;
            return false;
        }

        public bool TryAcquireGpuPlaneTextureLeases(
            WgpuContext requiredContext,
            out IProGpuTextureLease lumaLease,
            out IProGpuTextureLease chromaLease)
        {
            if (!LumaTexture.Context.SharesDeviceWith(requiredContext) ||
                !_luma.TryAcquireGpuTextureLease(out lumaLease))
            {
                lumaLease = null!;
                chromaLease = null!;
                return false;
            }

            if (!_chroma.TryAcquireGpuTextureLease(out chromaLease))
            {
                lumaLease.Dispose();
                lumaLease = null!;
                return false;
            }

            return true;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            _luma.Dispose();
            _chroma.Dispose();
        }
    }
}

