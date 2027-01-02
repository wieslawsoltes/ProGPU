using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Xaml.Media;
using ProGPU.Media.Effects;
using ProGPU.Media.Playback;
using ProGPU.Media.Rendering;
using ProGPU.Scene;
using ProGPU.Transpiler.EffectGraph;
using Xunit;

namespace ProGPU.FerroUI.Tests;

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
        Assert.Contains("@group(0) @binding(0)", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
        Assert.Contains("@group(0) @binding(1)", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
        Assert.Contains("@group(0) @binding(2)", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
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
            OutputScRgb = false,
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
        Assert.Equal(EffectPixelFormat.Rgba16Float, compiled.OutputFormat);
        Assert.Equal(2, compiled.Passes[0].Inputs.Count);
        Assert.Equal(CompiledInputSourceKind.PlanarLuma, compiled.Passes[0].Inputs[0].SourceKind);
        Assert.Equal(CompiledInputSourceKind.PlanarChroma, compiled.Passes[0].Inputs[1].SourceKind);
        Assert.Contains("eg_ycbcr_to_rgb", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
        Assert.Contains("eg_pq_tonemap", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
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
        Assert.True(compiled.TotalHaloPixels >= 16);

        // Verify no pass reads and writes the same intermediate slot simultaneously.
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
    public void SequentialSpatialBarriers_ReusePingPongSlotsAndAccumulateHalo()
    {
        var builder = new EffectGraphBuilder("SpatialChain");
        int src = builder.Add(id => EffectNode.Content(id));
        int g = builder.Add(id => EffectNode.GaussianBlur(id, src, 2.0f));
        int bx = builder.Add(id => EffectNode.BoxBlur(id, g, 3.0f));
        var kernel = new float[25];
        kernel[12] = 1f;
        int conv = builder.Add(id => EffectNode.ConvolveMatrix(id, bx, kernel));
        int ds = builder.Add(id => EffectNode.DropShadow(id, conv, 2.5f, new Vector2(3f, 4f), new Vector4(0f, 0f, 0f, 0.5f)));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(ds));

        Assert.Equal(8, compiled.Passes.Count); // 2 + 2 + 1 + 3
        Assert.True(compiled.IntermediateSlotCount <= 3, $"Expected <= 3 pooled slots, got {compiled.IntermediateSlotCount}.");
        Assert.True(compiled.TotalHaloPixels >= 6 + 3 + 2 + 12);
    }

    [Fact]
    public void PipelineCacheKey_StableAcrossUniformAnimation_AndSensitiveToStructure()
    {
        // Transition progress animation must NOT change pipeline cache key.
        CompiledEffectGraph tr0 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateTransition(new TransitionOptions
        {
            Kind = EffectTransitionKind.Wipe,
            Progress = 0.0f,
            Smoothness = 0.05f,
            WipeAngleRadians = 0.0f
        }));
        CompiledEffectGraph tr1 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateTransition(new TransitionOptions
        {
            Kind = EffectTransitionKind.Wipe,
            Progress = 0.78f,
            Smoothness = 0.14f,
            WipeAngleRadians = 1.57f
        }));
        Assert.Equal(tr0.PipelineCacheKey, tr1.PipelineCacheKey);
        Assert.Equal(tr0.StructuralHash, tr1.StructuralHash);

        // Changing transition kind changes the structural key.
        CompiledEffectGraph trDissolve = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateTransition(new TransitionOptions
        {
            Kind = EffectTransitionKind.Dissolve,
            Progress = 0.78f
        }));
        Assert.NotEqual(tr0.PipelineCacheKey, trDissolve.PipelineCacheKey);

        // Acrylic dynamic tint/opacity/fallback animation keeps exact same pipeline key.
        CompiledEffectGraph acr0 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateWinUiAcrylic(new WinUiAcrylicOptions
        {
            TintColor = new Vector4(0.9f, 0.9f, 0.95f, 0.5f),
            UseFallback = false,
            NoiseOpacity = 0.02f
        }));
        CompiledEffectGraph acr1 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateWinUiAcrylic(new WinUiAcrylicOptions
        {
            TintColor = new Vector4(0.2f, 0.3f, 0.5f, 0.8f),
            UseFallback = true,
            NoiseOpacity = 0.04f
        }));
        Assert.Equal(acr0.PipelineCacheKey, acr1.PipelineCacheKey);

        // Liquid Glass animated optics & reduce-transparency toggle keep identical pipeline key.
        CompiledEffectGraph lg0 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateMacOs26LiquidGlass(new LiquidGlassOptions
        {
            RefractionStrength = 0.5f,
            SpecularAngleRadians = -1.2f,
            ReduceTransparency = false
        }));
        CompiledEffectGraph lg1 = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateMacOs26LiquidGlass(new LiquidGlassOptions
        {
            RefractionStrength = 1.0f,
            SpecularAngleRadians = 0.9f,
            ReduceTransparency = true,
            IncreaseContrast = true
        }));
        Assert.Equal(lg0.PipelineCacheKey, lg1.PipelineCacheKey);

        // Verify in-place uniform mutation works without recompilation.
        float[][] buffers = tr0.CreateMutableUniformBuffers();
        int transitionNodeId = tr0.Passes[0].FusedNodeIds[0];
        Assert.True(tr0.TryUpdateNodeUniforms(buffers, transitionNodeId, [2f, 0.625f]));
        Assert.Equal(0.625f, buffers[0][5]);
    }

    [Fact]
    public void Validator_RejectsCyclesExcessDepthExcessNodesAndNonFiniteParameters()
    {
        // Cycle
        var cycNodes = new[]
        {
            new EffectNode(1, EffectNodeKind.Opacity, inputs: [2], parameters: [1f]),
            new EffectNode(2, EffectNodeKind.Opacity, inputs: [1], parameters: [1f])
        };
        var cycErrors = EffectGraphCompiler.Validate(new EffectGraphDefinition(cycNodes, 2));
        Assert.Contains(cycErrors, e => e.Code == "CYCLE_DETECTED");

        // Excess depth (> 32)
        var deepBuilder = new EffectGraphBuilder("TooDeep");
        int cur = deepBuilder.Add(id => EffectNode.Content(id));
        for (int i = 0; i < EffectGraphLimits.MaxDepth; i++)
        {
            int prev = cur;
            cur = deepBuilder.Add(id => EffectNode.Opacity(id, prev, 0.99f));
        }

        var depthErrors = EffectGraphCompiler.Validate(deepBuilder.Build(cur));
        Assert.Contains(depthErrors, e => e.Code == "MAX_DEPTH_EXCEEDED");

        // Excess nodes (> 256)
        var manyNodes = new List<EffectNode>(EffectGraphLimits.MaxNodes + 1)
        {
            EffectNode.Content(1)
        };
        for (int i = 2; i <= EffectGraphLimits.MaxNodes + 1; i++)
        {
            manyNodes.Add(EffectNode.Opacity(i, 1, 1f));
        }

        var countErrors = EffectGraphCompiler.Validate(new EffectGraphDefinition(manyNodes, 2));
        Assert.Contains(countErrors, e => e.Code == "MAX_NODES_EXCEEDED");

        // NaN parameter
        var nanBuilder = new EffectGraphBuilder("NaN");
        int src = nanBuilder.Add(id => EffectNode.Content(id));
        int bad = nanBuilder.Add(id => EffectNode.Saturation(id, src, float.NaN));
        Assert.Throws<EffectGraphValidationException>(() => EffectGraphCompiler.Compile(nanBuilder.Build(bad)));
    }

    [Fact]
    public void CanonicalMaterialsAndTransitions_CompileWithExpectedPassFusion()
    {
        // WinUI Acrylic: 4 DualKawase passes + 1 fused post-blur pass = 5 passes
        CompiledEffectGraph acrylic = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateWinUiAcrylic());
        Assert.Equal(5, acrylic.Passes.Count);
        Assert.Equal(3, acrylic.IntermediateSlotCount);
        Assert.True(acrylic.Passes[4].FusedNodeIds.Count >= 6);
        Assert.Contains("eg_rounded_rect_coverage", acrylic.Passes[4].WgslSource, StringComparison.Ordinal);
        Assert.Contains("eg_blend", acrylic.Passes[4].WgslSource, StringComparison.Ordinal);

        // WinUI Mica & MicaAlt: 2 subtle DualKawase passes + 1 fused Mica pass = 3 passes
        CompiledEffectGraph mica = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateWinUiMica());
        CompiledEffectGraph micaAlt = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateWinUiMicaAlt(new WinUiMicaOptions { DarkTheme = true }));
        Assert.Equal(3, mica.Passes.Count);
        Assert.Equal(3, micaAlt.Passes.Count);
        Assert.Equal(mica.PipelineCacheKey, micaAlt.PipelineCacheKey);

        // macOS 26 Liquid Glass: 4 DualKawase passes + 1 LiquidGlassRefraction pass = 5 passes
        CompiledEffectGraph glass = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateMacOs26LiquidGlass(new LiquidGlassOptions
        {
            ShapeKind = EffectGlassShapeKind.MergedSdf,
            SecondaryGlassRects = [new Vector4(0.3f, 0.5f, 0.15f, 0.25f), new Vector4(0.7f, 0.5f, 0.15f, 0.25f)],
            ReduceTransparency = true,
            IncreaseContrast = true
        }));
        Assert.Equal(5, glass.Passes.Count);
        Assert.Contains("eg_smin_poly", glass.Passes[4].WgslSource, StringComparison.Ordinal);
        Assert.Contains("refract(", glass.Passes[4].WgslSource, StringComparison.Ordinal);

        // All transition modes
        foreach (EffectTransitionKind kind in new[]
        {
            EffectTransitionKind.Dissolve,
            EffectTransitionKind.Mask,
            EffectTransitionKind.Wipe,
            EffectTransitionKind.BlurCrossFade
        })
        {
            CompiledEffectGraph tr = EffectGraphCompiler.Compile(MaterialEffectGraphs.CreateTransition(new TransitionOptions
            {
                Kind = kind,
                Progress = 0.4f,
                HasMaskImage = kind == EffectTransitionKind.Mask
            }));
            Assert.Single(tr.Passes);
            Assert.Equal(kind == EffectTransitionKind.Mask ? 3 : 2, tr.Passes[0].Inputs.Count);
        }
    }

    [Fact]
    public void ShaderToyGlslNode_LowersViaShaderToyTranspilerAndFusesDownstreamPointwiseOps()
    {
        const string glsl = """
void mainImage(out vec4 fragColor, in vec2 fragCoord) {
    vec2 uv = fragCoord / iResolution.xy;
    float pulse = 0.5 + 0.5 * sin(iTime + uv.x * 6.28318);
    fragColor = vec4(uv.x, uv.y, pulse, 1.0);
}
""";
        var builder = new EffectGraphBuilder("ShaderToyFused");
        int toy = builder.Add(id => EffectNode.ShaderToyGlsl(id, glsl, time: 1.5f));
        int sat = builder.Add(id => EffectNode.Saturation(id, toy, 1.2f));
        int op = builder.Add(id => EffectNode.Opacity(id, sat, 0.9f));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(op));

        Assert.Single(compiled.Passes);
        Assert.Equal(3, compiled.Passes[0].FusedNodeIds.Count);
        Assert.Contains("fn mainImage(", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
        Assert.Contains("struct ShaderToyInputs", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
    }

    [Fact]
    public void CustomWgslPass_SupportsPrimaryPlusEightChildTextures()
    {
        var builder = new EffectGraphBuilder("Custom8Images");
        int content = builder.Add(id => EffectNode.Content(id));
        var extraIds = new List<int>(8);
        for (int slot = 0; slot < 8; slot++)
        {
            int capturedSlot = slot;
            extraIds.Add(builder.Add(id => EffectNode.Image(id, capturedSlot, EffectSamplerMode.LinearRepeat)));
        }

        int passNode = builder.Add(id => EffectNode.CustomWgslPass(
            id,
            content,
            "fn effect_main(uv: vec2<f32>) -> vec4<f32> { return textureSampleLevel(u_tex0, u_sampler, uv, 0.0) * 0.5 + textureSampleLevel(u_tex8, u_sampler, uv, 0.0) * 0.5; }",
            extraInputs: extraIds,
            uniformFloats: [1f, 0f, 0f, 0f],
            sampler: EffectSamplerMode.LinearRepeat));

        CompiledEffectGraph compiled = EffectGraphCompiler.Compile(builder.Build(passNode));

        Assert.Single(compiled.Passes);
        Assert.Equal(9, compiled.Passes[0].Inputs.Count);
        Assert.Equal(EffectSamplerMode.LinearRepeat, compiled.Passes[0].SamplerMode);
        Assert.Contains("@group(0) @binding(10) var u_tex8: texture_2d<f32>;", compiled.Passes[0].WgslSource, StringComparison.Ordinal);
    }

    [Fact]
    public void MediaEffectGraph_BridgesLegacyVideoEffectsAndCachesByStructuralHash()
    {
        var colorFactory = new MediaVideoColorEffectFactory("test.video.color");
        var blurFactory = new MediaVideoGaussianBlurEffectFactory("test.video.blur");
        var wgslFactory = new MediaVideoWgslEffectFactory("test.video.wgsl");

        using IMediaEffect colorEffect = colorFactory.Create(new MediaEffectDescriptor(
            colorFactory.ActivatableClassId,
            MediaEffectKind.Video,
            new Dictionary<string, object?> { ["Brightness"] = 0.1f, ["Contrast"] = 1.2f, ["Saturation"] = 1.15f }));
        using IMediaEffect wgslEffect = wgslFactory.Create(new MediaEffectDescriptor(
            wgslFactory.ActivatableClassId,
            MediaEffectKind.Video,
            new Dictionary<string, object?>
            {
                [MediaVideoWgslEffectFactory.WgslExpressionPropertyName] = "vec4<f32>(src.rgb * p0.rgb, src.a)",
                [MediaVideoWgslEffectFactory.Param0PropertyName] = new Vector4(1.0f, 0.95f, 0.9f, 1.0f)
            }));

        var frameDesc = new MediaGpuFrameDescriptor(
            Sequence: 1,
            PresentationTime: TimeSpan.Zero,
            Duration: TimeSpan.FromMilliseconds(16.6),
            Width: 1920,
            Height: 1080,
            PixelFormat: MediaVideoPixelFormat.Nv12,
            TransferMode: MediaTransferMode.NativeZeroCopy,
            ColorInfo: new MediaColorInfo(
                MediaColorPrimaries.Bt709,
                MediaTransferFunction.Bt709,
                MediaMatrixCoefficients.Bt709,
                FullRange: false));

        EffectGraphDefinition graphA = MediaVideoEffectGraphBridge.ToEffectGraphDefinition(
            [colorEffect, wgslEffect],
            frameDesc);
        var cache = new MediaVideoEffectGraphCache(16);
        CompiledEffectGraph compiledA = cache.GetOrCompile(graphA, out bool hitA);
        Assert.False(hitA);
        Assert.Single(compiledA.Passes); // Planar NV12 + ColorMatrix + CustomWgslExpr fused into 1 pass!

        // Animate color brightness/contrast -> structural cache HIT (0 recompilation!).
        using IMediaEffect colorEffectFrame2 = colorFactory.Create(new MediaEffectDescriptor(
            colorFactory.ActivatableClassId,
            MediaEffectKind.Video,
            new Dictionary<string, object?> { ["Brightness"] = -0.05f, ["Contrast"] = 1.35f, ["Saturation"] = 0.8f }));
        EffectGraphDefinition graphB = MediaVideoEffectGraphBridge.ToEffectGraphDefinition(
            [colorEffectFrame2, wgslEffect],
            frameDesc);
        CompiledEffectGraph compiledB = cache.GetOrCompile(graphB, out bool hitB);
        Assert.True(hitB);
        Assert.Equal(compiledA.PipelineCacheKey, compiledB.PipelineCacheKey);
        Assert.Equal(1, cache.HitCount);
        Assert.Equal(1, cache.MissCount);

        // Adding a spatial Gaussian blur creates a multi-pass graph (new cache entry).
        using IMediaEffect blurEffect = blurFactory.Create(new MediaEffectDescriptor(
            blurFactory.ActivatableClassId,
            MediaEffectKind.Video,
            new Dictionary<string, object?> { [MediaVideoGaussianBlurEffectFactory.StandardDeviationPropertyName] = 4.0f }));
        EffectGraphDefinition graphWithBlur = MediaVideoEffectGraphBridge.ToEffectGraphDefinition(
            [colorEffect, blurEffect],
            frameDesc);
        CompiledEffectGraph compiledBlur = cache.GetOrCompile(graphWithBlur, out bool hitBlur);
        Assert.False(hitBlur);
        Assert.Equal(3, compiledBlur.Passes.Count); // 1 fused YUV+Color + 2 Gaussian H/V
    }

    [Fact]
    public void LiquidGlassBrush_BuildsValidMaterialEffectGraphsForLiquidGlassAcrylicAndMica()
    {
        var glassBrush = new LiquidGlassBrush
        {
            BlurRadius = 18f,
            BlurIterations = 2,
            RefractionStrength = 0.72f,
            ChromaticDispersion = 0.25f,
            SpecularIntensity = 0.95f,
            Vibrancy = 1.3f,
            Shape = LiquidGlassShape.MergedSdf,
            MergedSdfSmoothness = 20f,
            SecondaryGlassRects = [new Vector4(0.4f, 0.5f, 0.18f, 0.28f)],
            ReduceTransparency = false,
            IncreaseContrast = true
        };
        glassBrush.SetUniformCornerRadius(24f);

        CompiledEffectGraph compiledGlass = glassBrush.CompileMaterialEffectGraph();
        Assert.Equal(5, compiledGlass.Passes.Count);
        Assert.Contains("eg_eval_glass_sdf", compiledGlass.Passes[4].WgslSource, StringComparison.Ordinal);

        var acrylicBrush = new AcrylicBrush
        {
            BlurRadius = 30f,
            TintOpacity = 0.8f,
            NoiseOpacity = 0.02f
        };
        CompiledEffectGraph compiledAcrylic = EffectGraphCompiler.Compile(
            LiquidGlassBrush.BuildWinUiAcrylicEffectGraph(acrylicBrush, new Vector4(10f)));
        Assert.Equal(5, compiledAcrylic.Passes.Count);

        var micaBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt, DarkTheme = true };
        CompiledEffectGraph compiledMica = EffectGraphCompiler.Compile(
            LiquidGlassBrush.BuildWinUiMicaEffectGraph(micaBackdrop));
        Assert.Equal(3, compiledMica.Passes.Count);
    }
}
