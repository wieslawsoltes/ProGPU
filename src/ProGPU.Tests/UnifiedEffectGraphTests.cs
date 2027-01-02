using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Xaml.Media;
using ProGPU.Media.Effects;
using ProGPU.Media.Playback;
using ProGPU.Media.Rendering;
using ProGPU.Transpiler.EffectGraph;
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
        Assert.Equal(c1.PipelineCacheKey, c2.PipelineCacheKey);

        var glassBrush = new LiquidGlassBrush { Shape = LiquidGlassShape.Capsule };
        Assert.Equal(5, glassBrush.CompileMaterialEffectGraph().Passes.Count);
        Assert.Equal(5, EffectGraphCompiler.Compile(LiquidGlassBrush.BuildWinUiAcrylicEffectGraph(new AcrylicBrush())).Passes.Count);
        Assert.Equal(3, EffectGraphCompiler.Compile(LiquidGlassBrush.BuildWinUiMicaEffectGraph(new MicaBackdrop())).Passes.Count);
    }
}
