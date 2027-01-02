extern alias WindowsMediaProvider;

using System.Numerics;
using ProGPU.Backend;
using ProGPU.Browser;
using ProGPU.Linux.Media;
using ProGPU.Media.Audio;
using ProGPU.Media.Editing;
using ProGPU.Media.Effects;
using ProGPU.Tests.Headless;
using ProGPU.Vector;
using Silk.NET.WebGPU;
using Windows.Media.Editing;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Xunit;
using Color = Windows.UI.Color;

namespace ProGPU.Tests;

public sealed class MediaComputeTimelineTests
{
    private static readonly object GpuTestGate = new();

    // =========================================================================
    // 1. DAG Compiler, Cycle Detection, Port Validation & Texture Slot Reuse
    // =========================================================================

    [Fact]
    public void CompilerDetectsCyclesRejectsInvalidConnectionsAndPrunesDeadNodes()
    {
        var graph = new MediaComputeGraph();
        var src = new MediaVideoSourceNode("src") { SolidArgbColor = 0xFF336699u };
        var gradeA = new MediaColorGradeNode("gradeA");
        var gradeB = new MediaColorGradeNode("gradeB");
        var deadGrade = new MediaColorGradeNode("dead");
        var output = new MediaTimelineOutputNode("out") { Width = 64, Height = 64, Duration = TimeSpan.FromSeconds(1) };

        graph.AddNode(src)
             .AddNode(gradeA)
             .AddNode(gradeB)
             .AddNode(deadGrade)
             .AddNode(output);

        // Self-connection rejected immediately
        Assert.Throws<InvalidOperationException>(() =>
            graph.ConnectVideo("gradeA", "gradeA"));

        // Port kind mismatch rejected immediately
        var audioSrc = new MediaAudioSourceNode("audio");
        graph.AddNode(audioSrc);
        Assert.Throws<InvalidOperationException>(() =>
            graph.Connect("audio", MediaAudioSourceNode.AudioOutputPort, "gradeA", MediaColorGradeNode.VideoInputPort));

        // Missing required input fails compilation
        Assert.Throws<InvalidOperationException>(() => graph.Compile());

        // Cycle between gradeA <-> gradeB fails compilation
        graph.ConnectVideo("gradeA", "gradeB")
             .ConnectVideo("gradeB", "gradeA")
             .ConnectVideo("gradeB", "out");
        Assert.Throws<InvalidOperationException>(() => graph.Compile());

        // Rewire into a valid DAG with an unreachable dead branch
        graph.ConnectVideo("src", "gradeA")
             .ConnectVideo("gradeA", "gradeB")
             .ConnectVideo("gradeB", "out")
             .ConnectVideo("src", "dead");

        CompiledMediaComputeGraph compiled = graph.Compile();
        Assert.Equal(4, compiled.Steps.Count);
        Assert.DoesNotContain(compiled.Steps, s => s.Node.Id == "dead");
        Assert.DoesNotContain(compiled.Steps, s => s.Node.Id == "audio");
        Assert.Equal("src", compiled.Steps[0].Node.Id);
        Assert.Equal("gradeA", compiled.Steps[1].Node.Id);
        Assert.Equal("gradeB", compiled.Steps[2].Node.Id);
        Assert.Equal("out", compiled.Steps[3].Node.Id);
    }

    [Fact]
    public void CompilerAllocatesMinimalNonAliasingGpuTextureSlotsForChainAndDiamond()
    {
        // 6-stage linear chain must reuse at most 2 ping-pong video slots
        var chain = new MediaComputeGraph();
        chain.AddNode(new MediaVideoSourceNode("src") { SolidArgbColor = 0xFF112233u });
        string prev = "src";
        for (int i = 0; i < 6; i++)
        {
            string id = $"g{i}";
            chain.AddNode(new MediaColorGradeNode(id));
            chain.ConnectVideo(prev, id);
            prev = id;
        }
        chain.AddNode(new MediaTimelineOutputNode("out") { Width = 64, Height = 64, Duration = TimeSpan.FromSeconds(1) });
        chain.ConnectVideo(prev, "out");

        CompiledMediaComputeGraph compiledChain = chain.Compile();
        Assert.True(compiledChain.RequiredVideoTextureSlots <= 2,
            $"Expected <= 2 ping-pong slots for linear chain, got {compiledChain.RequiredVideoTextureSlots}.");
        VerifyNoInputOutputSlotAliasing(compiledChain);

        // Diamond DAG: src -> (branchA, branchB) -> composite -> out
        var diamond = new MediaComputeGraph();
        diamond.AddNode(new MediaVideoSourceNode("src") { SolidArgbColor = 0xFF112233u })
               .AddNode(new MediaColorGradeNode("branchA"))
               .AddNode(new MediaBlurNode("branchB"))
               .AddNode(new MediaCompositeNode("comp"))
               .AddNode(new MediaTimelineOutputNode("out") { Width = 64, Height = 64, Duration = TimeSpan.FromSeconds(1) });

        diamond.ConnectVideo("src", "branchA")
               .ConnectVideo("src", "branchB")
               .Connect("branchA", MediaColorGradeNode.VideoOutputPort, "comp", MediaCompositeNode.BackgroundInputPort)
               .Connect("branchB", MediaBlurNode.VideoOutputPort, "comp", MediaCompositeNode.ForegroundInputPort)
               .ConnectVideo("comp", "out");

        CompiledMediaComputeGraph compiledDiamond = diamond.Compile();
        Assert.True(compiledDiamond.RequiredVideoTextureSlots <= 3,
            $"Expected <= 3 slots for diamond DAG, got {compiledDiamond.RequiredVideoTextureSlots}.");
        VerifyNoInputOutputSlotAliasing(compiledDiamond);
    }

    private static void VerifyNoInputOutputSlotAliasing(CompiledMediaComputeGraph compiled)
    {
        foreach (CompiledMediaComputeStep step in compiled.Steps)
        {
            if (step.VideoOutputSlot < 0)
            {
                continue;
            }
            foreach (int inputStepIndex in step.InputStepByPort.Values)
            {
                int inSlot = compiled.Steps[inputStepIndex].VideoOutputSlot;
                Assert.NotEqual(step.VideoOutputSlot, inSlot);
            }
        }
    }

    // =========================================================================
    // 2. Keyframe Tracks & Analytic Retiming Curves
    // =========================================================================

    [Fact]
    public void KeyframeTrackEvaluatesAllEasingModesAndVectorTypes()
    {
        var track = new KeyframeTrack<float>(10f);
        Assert.Equal(10f, track.Evaluate(TimeSpan.FromSeconds(1)));

        track.SetKeyframe(TimeSpan.Zero, 0f, KeyframeInterpolation.Linear);
        track.SetKeyframe(TimeSpan.FromSeconds(1), 100f, KeyframeInterpolation.Hold);
        track.SetKeyframe(TimeSpan.FromSeconds(2), 200f, KeyframeInterpolation.EaseIn);
        track.SetKeyframe(TimeSpan.FromSeconds(3), 300f, KeyframeInterpolation.EaseOut);
        track.SetKeyframe(TimeSpan.FromSeconds(4), 400f, KeyframeInterpolation.EaseInOut);
        track.SetKeyframe(
            new Keyframe<float>(
                TimeSpan.FromSeconds(5),
                500f,
                KeyframeInterpolation.CubicBezier,
                new Vector2(0.25f, 0.1f),
                new Vector2(0.25f, 1.0f)));
        track.SetKeyframe(TimeSpan.FromSeconds(6), 600f, KeyframeInterpolation.Linear);

        // Linear midpoint
        Assert.Equal(50f, track.Evaluate(TimeSpan.FromSeconds(0.5)), 4);
        // Hold stays at 100 until t=2
        Assert.Equal(100f, track.Evaluate(TimeSpan.FromSeconds(1.99)), 4);
        Assert.Equal(200f, track.Evaluate(TimeSpan.FromSeconds(2.0)), 4);
        // EaseIn (u^3): at u=0.5 => 0.125 => 212.5
        Assert.Equal(212.5f, track.Evaluate(TimeSpan.FromSeconds(2.5)), 4);
        // EaseOut (1-(1-u)^3): at u=0.5 => 0.875 => 387.5
        Assert.Equal(387.5f, track.Evaluate(TimeSpan.FromSeconds(3.5)), 4);
        // EaseInOut (smoothstep): at u=0.5 => 0.5 => 450
        Assert.Equal(450f, track.Evaluate(TimeSpan.FromSeconds(4.5)), 4);
        // CubicBezier (CSS ease): at u=0.5, y > 0.75 (fast start, slow end)
        float bezierMid = track.Evaluate(TimeSpan.FromSeconds(5.5));
        Assert.InRange(bezierMid, 575f, 590f);
        // Clamping beyond last keyframe
        Assert.Equal(600f, track.Evaluate(TimeSpan.FromSeconds(10)), 4);

        // Vector2 / Vector4 interpolation
        var v2Track = new KeyframeTrack<Vector2>(Vector2.Zero);
        v2Track.SetKeyframe(TimeSpan.Zero, new Vector2(10f, 20f));
        v2Track.SetKeyframe(TimeSpan.FromSeconds(2), new Vector2(50f, 100f));
        Vector2 midV2 = v2Track.Evaluate(TimeSpan.FromSeconds(1));
        Assert.Equal(30f, midV2.X, 4);
        Assert.Equal(60f, midV2.Y, 4);
    }

    [Fact]
    public void RetimingCurveIntegratesSpeedRampsDirectRemapFreezeAndReverseAccurately()
    {
        // Linear speed ramp from 1.0x at t=0 to 2.0x at t=2s:
        // Exact integral = int_0^2 (1 + 0.5*t) dt = [t + 0.25*t^2]_0^2 = 3.0s
        var ramp = new RetimingCurve(1d, RetimingCurveMode.SpeedRamp);
        ramp.SpeedTrack.SetKeyframe(TimeSpan.Zero, 1d, KeyframeInterpolation.Linear);
        ramp.SpeedTrack.SetKeyframe(TimeSpan.FromSeconds(2), 2d, KeyframeInterpolation.Linear);

        TimeSpan at1s = ramp.EvaluateSourceTime(TimeSpan.FromSeconds(1));
        TimeSpan at2s = ramp.EvaluateSourceTime(TimeSpan.FromSeconds(2));
        Assert.InRange(at1s.TotalSeconds, 1.249, 1.251); // 1 + 0.25 = 1.25s
        Assert.InRange(at2s.TotalSeconds, 2.999, 3.001); // 3.0s

        // Slow-motion 0.25x bracketing check at 10 fps (0.1s per frame):
        // At timeline t=0.2s -> source time = 0.05s -> FrameIndexA=0, FrameIndexB=1, BlendAlpha=0.5
        var slowMo = new RetimingCurve(0.25d, RetimingCurveMode.SpeedRamp);
        RetimingSample sample = slowMo.SampleFrames(
            TimeSpan.FromSeconds(0.2),
            sourceFrameRateNumerator: 10,
            sourceFrameRateDenominator: 1);
        Assert.Equal(0L, sample.FrameIndexA);
        Assert.Equal(1L, sample.FrameIndexB);
        Assert.InRange(sample.BlendAlpha, 0.499f, 0.501f);
        Assert.False(sample.IsReversed);

        // Freeze frame (speed 0) holds SourceStartOffset
        var freeze = new RetimingCurve(0d, RetimingCurveMode.SpeedRamp)
        {
            SourceStartOffset = TimeSpan.FromSeconds(1.5)
        };
        Assert.InRange(freeze.EvaluateSourceTime(TimeSpan.FromSeconds(4)).TotalSeconds, 1.499, 1.501);

        // Reverse direct time remap
        var reverse = new RetimingCurve(1d, RetimingCurveMode.DirectTimeRemap);
        reverse.SourceTimeSecondsTrack.SetKeyframe(TimeSpan.Zero, 2.0, KeyframeInterpolation.Linear);
        reverse.SourceTimeSecondsTrack.SetKeyframe(TimeSpan.FromSeconds(2), 0.0, KeyframeInterpolation.Linear);
        RetimingSample revSample = reverse.SampleFrames(TimeSpan.FromSeconds(1), 30, 1);
        Assert.InRange(revSample.SourceTime.TotalSeconds, 0.999, 1.001);
        Assert.True(revSample.IsReversed);
    }

    // =========================================================================
    // 3. 3D LUT & .cube Parser + Live WebGPU Differential Verification
    // =========================================================================

    [Fact]
    public void CubeLutParserParses3DAnd1DCubesRoundTripsAndRejectsMalformedInput()
    {
        ColorLut3D original = ColorLut3D.CreateWarmFilmic(size: 9, title: "Warm Filmic Test");
        string serialized = CubeLutParser.Serialize(original);
        ColorLut3D reparsed = CubeLutParser.Parse(serialized);

        Assert.Equal(original.Size, reparsed.Size);
        Assert.Equal("Warm Filmic Test", reparsed.Title);
        Assert.Equal(original.DomainMin, reparsed.DomainMin);
        Assert.Equal(original.DomainMax, reparsed.DomainMax);

        for (int i = 0; i < original.Entries.Length; i++)
        {
            Assert.InRange(Vector3.Distance(original.Entries[i], reparsed.Entries[i]), 0f, 1e-4f);
        }

        // 1D .cube LUT promoted cleanly to 3D cube
        const string cube1D = """
            TITLE "Gamma 2x"
            LUT_1D_SIZE 3
            DOMAIN_MIN 0.0 0.0 0.0
            DOMAIN_MAX 1.0 1.0 1.0
            0.0 0.0 0.0
            0.25 0.5 0.75
            1.0 1.0 1.0
            """;
        ColorLut3D promoted = CubeLutParser.Parse(cube1D);
        Assert.Equal(3, promoted.Size);
        Vector3 mid = promoted.Evaluate(new Vector3(0.5f, 0.5f, 0.5f), ColorLutInterpolationMode.Trilinear);
        Assert.InRange(mid.X, 0.24f, 0.26f);
        Assert.InRange(mid.Y, 0.49f, 0.51f);
        Assert.InRange(mid.Z, 0.74f, 0.76f);

        // Malformed .cube files throw InvalidDataException
        Assert.Throws<InvalidDataException>(() => CubeLutParser.Parse("LUT_3D_SIZE 3\n0 0 0\n"));
        Assert.Throws<InvalidDataException>(() => CubeLutParser.Parse("LUT_3D_SIZE 1\n0 0 0\n"));
    }

    [Fact]
    public void LiveWebGpuLutGradeMatchesCpuTrilinearAndTetrahedralReference()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            const uint width = 16;
            const uint height = 16;

            // Build a strongly non-linear 3D LUT so trilinear vs tetrahedral differences are real and testable
            ColorLut3D customLut = ColorLut3D.CreateFromTransform(
                size: 9,
                static rgb => new Vector3(
                    MathF.Pow(rgb.X, 0.75f) * 0.85f + rgb.Y * 0.15f,
                    MathF.Sin(rgb.Y * MathF.PI * 0.5f) * 0.9f + rgb.Z * 0.1f,
                    Math.Clamp(rgb.Z * rgb.Z + 0.1f * (1f - rgb.X), 0f, 1f)),
                title: "NonlinearOracle");

            byte[] inputPixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int idx = (y * (int)width + x) * 4;
                    inputPixels[idx] = (byte)((x * 255) / (width - 1));
                    inputPixels[idx + 1] = (byte)((y * 255) / (height - 1));
                    inputPixels[idx + 2] = (byte)(((x + y) * 255) / (width + height - 2));
                    inputPixels[idx + 3] = 255;
                }
            }

            using var inputTex = CreateRgbaTexture(context, width, height, inputPixels, "LUT Test Input");
            using var outputTex = new GpuTexture(
                context,
                width,
                height,
                TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "LUT Test Output");
            using var readback = new GpuTextureReadbackBuffer(context);
            using var executor = new MediaLutGradeGpuExecutor(context);

            byte[] gpuOut = new byte[width * height * 4];

            foreach (ColorLutInterpolationMode mode in new[]
                     {
                         ColorLutInterpolationMode.Trilinear,
                         ColorLutInterpolationMode.Tetrahedral
                     })
            {
                var node = new MediaColorGradeNode("grade")
                {
                    Lut = customLut,
                    InterpolationMode = mode,
                    ColorSpaceMode = ColorLutColorSpaceMode.Direct
                };
                node.LutIntensityTrack.DefaultValue = 1f;

                executor.Execute(inputTex, outputTex, node, TimeSpan.Zero);
                outputTex.ReadPixels(gpuOut, readback);

                int maxDiff = 0;
                for (int i = 0; i < width * height; i++)
                {
                    int off = i * 4;
                    var srcRgb = new Vector3(
                        inputPixels[off] / 255f,
                        inputPixels[off + 1] / 255f,
                        inputPixels[off + 2] / 255f);
                    Vector3 expected = Vector3.Clamp(customLut.Evaluate(srcRgb, mode), Vector3.Zero, Vector3.One);

                    int dr = Math.Abs(gpuOut[off] - (int)MathF.Round(expected.X * 255f));
                    int dg = Math.Abs(gpuOut[off + 1] - (int)MathF.Round(expected.Y * 255f));
                    int db = Math.Abs(gpuOut[off + 2] - (int)MathF.Round(expected.Z * 255f));
                    maxDiff = Math.Max(maxDiff, Math.Max(dr, Math.Max(dg, db)));
                    Assert.Equal(255, gpuOut[off + 3]);
                }

                // Half-float 3D LUT texture precision + 8-bit quantization must stay within <= 2/255
                Assert.True(maxDiff <= 2, $"GPU vs CPU {mode} LUT max channel error was {maxDiff}/255.");
            }

            // Second execution with same LUT must hit the 3D texture cache without extra uploads
            Assert.Equal(1, executor.CachedLutCount);

            // Keyframed LutIntensityTrack at 0.0 must pass input pixels through unchanged
            var animatedNode = new MediaColorGradeNode("anim-grade")
            {
                Lut = ColorLut3D.CreateInverse(5)
            };
            animatedNode.LutIntensityTrack.SetKeyframe(TimeSpan.Zero, 0f);
            animatedNode.LutIntensityTrack.SetKeyframe(TimeSpan.FromSeconds(1), 1f);

            executor.Execute(inputTex, outputTex, animatedNode, TimeSpan.Zero);
            outputTex.ReadPixels(gpuOut, readback);
            Assert.Equal(inputPixels[0], gpuOut[0]);
            Assert.Equal(inputPixels[inputPixels.Length - 4], gpuOut[gpuOut.Length - 4]);

            executor.Execute(inputTex, outputTex, animatedNode, TimeSpan.FromSeconds(1));
            outputTex.ReadPixels(gpuOut, readback);
            Assert.InRange(Math.Abs(gpuOut[0] - (255 - inputPixels[0])), 0, 2);
            Assert.InRange(Math.Abs(gpuOut[gpuOut.Length - 4] - (255 - inputPixels[inputPixels.Length - 4])), 0, 2);
        }
    }

    // =========================================================================
    // 4. Live WebGPU Multi-Scale Optical-Flow Retiming & Flow Caching
    // =========================================================================

    [Fact]
    public void LiveWebGpuOpticalFlowSynthesizesSharperMidpointThanFrameBlendAndCachesFlow()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            const uint width = 64;
            const uint height = 64;

            // Textured high-contrast square moving +8px horizontally from x=16 to x=24.
            // True midpoint at alpha=0.5 is at x=20.
            byte[] frame0Bytes = RenderMovingTexturedSquare(width, height, boxX: 16, boxY: 20, boxSize: 20);
            byte[] frameMidTruth = RenderMovingTexturedSquare(width, height, boxX: 20, boxY: 20, boxSize: 20);
            byte[] frame1Bytes = RenderMovingTexturedSquare(width, height, boxX: 24, boxY: 20, boxSize: 20);

            using var tex0 = CreateRgbaTexture(context, width, height, frame0Bytes, "OpticalFlow Frame0");
            using var tex1 = CreateRgbaTexture(context, width, height, frame1Bytes, "OpticalFlow Frame1");
            using var outFlow = new GpuTexture(
                context, width, height, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "OpticalFlow Output");
            using var outBlend = new GpuTexture(
                context, width, height, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "FrameBlend Output");
            using var readback = new GpuTextureReadbackBuffer(context);
            using var flowExec = new MediaOpticalFlowGpuExecutor(context);

            var quality = OpticalFlowQualitySettings.Balanced;
            flowExec.SynthesizeFrame(tex0, tex1, outFlow, blendAlpha: 0.5f, OpticalFlowRetimeMode.OpticalFlowBidirectional, quality);
            flowExec.SynthesizeFrame(tex0, tex1, outBlend, blendAlpha: 0.5f, OpticalFlowRetimeMode.FrameBlend, quality);

            byte[] flowPixels = new byte[width * height * 4];
            byte[] blendPixels = new byte[width * height * 4];
            outFlow.ReadPixels(flowPixels, readback);
            outBlend.ReadPixels(blendPixels, readback);

            double flowMse = ComputeRgbMse(flowPixels, frameMidTruth);
            double blendMse = ComputeRgbMse(blendPixels, frameMidTruth);

            // Optical flow must dramatically outperform ghosted frame-blending on translating objects
            Assert.True(flowMse < blendMse * 0.6,
                $"Expected optical flow MSE ({flowMse:F2}) to be significantly lower than frame blend MSE ({blendMse:F2}).");

            // Consecutive sub-frames for the same (tex0, tex1) pair must hit the GPU flow cache
            Assert.Equal(1, flowExec.FlowEstimationCount);
            int hitsBefore = flowExec.FlowCacheHitCount;
            flowExec.SynthesizeFrame(tex0, tex1, outFlow, blendAlpha: 0.25f, OpticalFlowRetimeMode.OpticalFlowBidirectional, quality);
            flowExec.SynthesizeFrame(tex0, tex1, outFlow, blendAlpha: 0.75f, OpticalFlowRetimeMode.OpticalFlowLinear, quality);
            flowExec.SynthesizeFrame(tex0, tex1, outFlow, blendAlpha: 0.5f, OpticalFlowRetimeMode.VisualizeFlow, quality);
            Assert.Equal(1, flowExec.FlowEstimationCount);
            Assert.Equal(hitsBefore + 3, flowExec.FlowCacheHitCount);

            // Flow visualization around the moving patch center should have non-zero hue energy
            outFlow.ReadPixels(flowPixels, readback);
            int centerOff = (30 * (int)width + 26) * 4;
            int visEnergy = flowPixels[centerOff] + flowPixels[centerOff + 1] + flowPixels[centerOff + 2];
            Assert.True(visEnergy > 30, $"Expected visible flow wheel energy at moving object center, got {visEnergy}.");
        }
    }

    // =========================================================================
    // 5. Live WebGPU Keyframed Vector Overlays Sharing ProGPU.Vector
    // =========================================================================

    [Fact]
    public void LiveWebGpuKeyframedVectorOverlayRendersPathGeometryBrushesPenAndArcLengthTrim()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            const uint width = 128;
            const uint height = 96;

            // Dark blue background
            byte[] bgBytes = FillSolidRgba(width, height, 10, 20, 40, 255);
            using var bgTex = CreateRgbaTexture(context, width, height, bgBytes, "VectorOverlay BG");
            using var outTex = new GpuTexture(
                context, width, height, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "VectorOverlay Out");
            using var readback = new GpuTextureReadbackBuffer(context);

            // Share a caller-owned ProGPU.Vector.PathAtlas explicitly
            using var sharedAtlas = new PathAtlas(context);
            using var renderer = new MediaVectorOverlayGpuRenderer(context, sharedAtlas);

            // 1. Keyframed moving rectangle with LinearGradientBrush (Red -> Green)
            PathGeometry rectPath = PathGeometry.Parse("M 0 0 L 40 0 L 40 30 L 0 30 Z");
            var gradBrush = new LinearGradientBrush(
                new Vector2(0f, 0f),
                new Vector2(40f, 0f),
                [
                    new GradientStop(new Vector4(1f, 0f, 0f, 1f), 0f),
                    new GradientStop(new Vector4(0f, 1f, 0f, 1f), 1f)
                ]);
            var movingRect = new KeyframedVectorOverlayElement("rect-grad", rectPath, fillBrush: gradBrush)
            {
                ZOrder = 1
            };
            movingRect.PositionTrack.SetKeyframe(TimeSpan.Zero, new Vector2(8f, 12f));
            movingRect.PositionTrack.SetKeyframe(TimeSpan.FromSeconds(1), new Vector2(68f, 12f));

            // 2. Boolean-combined ProGPU.Vector path (outer rect minus inner hole) with SolidColorBrush
            PathGeometry outer = PathGeometry.Parse("M 0 0 L 32 0 L 32 32 L 0 32 Z");
            PathGeometry hole = PathGeometry.Parse("M 10 10 L 22 10 L 22 22 L 10 22 Z");
            PathGeometry donut = PathGeometry.CombineDeferred(outer, hole, PathBooleanOperation.Difference);
            var donutElem = new KeyframedVectorOverlayElement(
                "boolean-donut",
                donut,
                fillBrush: new SolidColorBrush(new Vector4(0.1f, 0.4f, 1f, 1f)))
            {
                ZOrder = 2
            };
            donutElem.PositionTrack.DefaultValue = new Vector2(8f, 54f);

            // 3. Stroked line with keyframed TrimEndTrack (0.5 at t=0 -> 1.0 at t=1)
            PathGeometry progressBar = PathGeometry.Parse("M 0 0 L 80 0");
            var strokeElem = new KeyframedVectorOverlayElement(
                "trim-stroke",
                progressBar,
                fillBrush: null,
                strokePen: new Pen(new SolidColorBrush(new Vector4(1f, 1f, 0f, 1f)), thickness: 6f))
            {
                ZOrder = 3
            };
            strokeElem.PositionTrack.DefaultValue = new Vector2(44f, 76f);
            strokeElem.TrimEndTrack.SetKeyframe(TimeSpan.Zero, 0.5f);
            strokeElem.TrimEndTrack.SetKeyframe(TimeSpan.FromSeconds(1), 1.0f);

            var overlayNode = new MediaVectorOverlayNode("vec");
            overlayNode.Elements.Add(movingRect);
            overlayNode.Elements.Add(donutElem);
            overlayNode.Elements.Add(strokeElem);

            byte[] pixelsT0 = new byte[width * height * 4];
            byte[] pixelsT1 = new byte[width * height * 4];

            int drawsT0 = renderer.Render(bgTex, outTex, overlayNode, TimeSpan.Zero);
            Assert.Equal(3, drawsT0);
            outTex.ReadPixels(pixelsT0, readback);

            int drawsT1 = renderer.Render(bgTex, outTex, overlayNode, TimeSpan.FromSeconds(1));
            Assert.Equal(3, drawsT1);
            outTex.ReadPixels(pixelsT1, readback);

            // At t=0: left edge of movingRect (~x=12, y=25) is red; right edge (~x=44, y=25) is green
            (byte rL, byte gL, byte bL, _) = SamplePixel(pixelsT0, width, 12, 25);
            (byte rR, byte gR, byte bR, _) = SamplePixel(pixelsT0, width, 44, 25);
            Assert.True(rL > 180 && gL < 80, $"Expected red gradient start at t=0, got ({rL},{gL},{bL}).");
            Assert.True(gR > 180 && rR < 80, $"Expected green gradient end at t=0, got ({rR},{gR},{bR}).");

            // At t=1: movingRect shifted right to x=68..108, so x=12 is back to background and x=72 is red
            (byte rOld, byte gOld, byte bOld, _) = SamplePixel(pixelsT1, width, 12, 25);
            (byte rNew, byte gNew, byte bNew, _) = SamplePixel(pixelsT1, width, 72, 25);
            Assert.True(rOld < 30 && bOld > 30, $"Expected background at old rect pos at t=1, got ({rOld},{gOld},{bOld}).");
            Assert.True(rNew > 180 && gNew < 80, $"Expected moved red gradient start at t=1, got ({rNew},{gNew},{bNew}).");

            // Boolean donut at (8, 54): rim pixel (12, 70) is blue, inner hole pixel (24, 70) is background!
            (byte drRim, byte dgRim, byte dbRim, _) = SamplePixel(pixelsT0, width, 12, 70);
            (byte drHole, byte dgHole, byte dbHole, _) = SamplePixel(pixelsT0, width, 24, 70);
            Assert.True(dbRim > 200 && drRim < 60, $"Expected blue boolean donut rim, got ({drRim},{dgRim},{dbRim}).");
            Assert.True(dbHole < 60, $"Expected background inside boolean donut hole, got ({drHole},{dgHole},{dbHole}).");

            // Arc-length trim stroke at y=76, x=44..124:
            // At t=0 (TrimEnd=0.5 => x=44..84): x=64 is yellow, x=110 is NOT drawn yet (background)
            (byte sr0Mid, byte sg0Mid, byte sb0Mid, _) = SamplePixel(pixelsT0, width, 64, 76);
            (byte sr0End, byte sg0End, byte sb0End, _) = SamplePixel(pixelsT0, width, 110, 76);
            Assert.True(sr0Mid > 200 && sg0Mid > 200 && sb0Mid < 40, $"Expected yellow stroke at x=64,t=0, got ({sr0Mid},{sg0Mid},{sb0Mid}).");
            Assert.True(sr0End < 30 && sg0End < 40, $"Expected untrimmed region empty at x=110,t=0, got ({sr0End},{sg0End},{sb0End}).");

            // At t=1 (TrimEnd=1.0 => x=44..124): x=110 is now yellow!
            (byte sr1End, byte sg1End, byte sb1End, _) = SamplePixel(pixelsT1, width, 110, 76);
            Assert.True(sr1End > 200 && sg1End > 200 && sb1End < 40, $"Expected revealed yellow stroke at x=110,t=1, got ({sr1End},{sg1End},{sb1End}).");
        }
    }

    // =========================================================================
    // 6. Synchronized Audio Retiming, Mixing, Envelopes & Processor Chains
    // =========================================================================

    [Fact]
    public void AudioPipelineSupportsRetimingResamplingKeyframedGainBalanceFadesAndProcessors()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            var format = new MediaAudioFormat(48_000, 2);

            // Generate 1 second of 440 Hz sine wave (left = +sine, right = +sine)
            int totalFrames = format.SampleRate;
            float[] sineStereo = new float[totalFrames * 2];
            for (int f = 0; f < totalFrames; f++)
            {
                float s = MathF.Sin(2f * MathF.PI * 440f * f / format.SampleRate) * 0.5f;
                sineStereo[f * 2] = s;
                sineStereo[f * 2 + 1] = s;
            }

            var graph = new MediaComputeGraph();
            var videoSrc = new MediaVideoSourceNode("v") { SolidArgbColor = 0xFF000000u };
            var audioSrc = new MediaAudioSourceNode("a0")
            {
                RetimingCurve = new RetimingCurve(2.0d, RetimingCurveMode.SpeedRamp),
                PreservePitch = false
            };
            audioSrc.GainTrack.SetKeyframe(TimeSpan.Zero, 1.0f);
            audioSrc.BalanceTrack.DefaultValue = -1.0f; // Pan hard left

            var mix = new MediaAudioMixNode("mix")
            {
                FadeInDuration = TimeSpan.FromMilliseconds(10),
                TotalDuration = TimeSpan.FromSeconds(1)
            };
            mix.Processors.Add(new GainDoubleProcessor(2.0f));

            var output = new MediaTimelineOutputNode("out")
            {
                Width = 32,
                Height = 32,
                Duration = TimeSpan.FromSeconds(1)
            };

            graph.AddNode(videoSrc)
                 .AddNode(audioSrc)
                 .AddNode(mix)
                 .AddNode(output)
                 .ConnectVideo("v", "out")
                 .ConnectAudio("a0", "mix", MediaAudioMixNode.InputPortName(0))
                 .ConnectAudio("mix", "out");

            CompiledMediaComputeGraph compiled = graph.Compile();
            Assert.True(compiled.HasAudioPipeline);

            var audioResolver = new MemoryComputeAudioSourceResolver()
                .RegisterAudio("a0", sineStereo, format);

            using var engine = new MediaComputeTimelineEngine(context);
            float[] block = new float[1024 * 2];

            // After fade-in (t = 100ms): verify hard-left panning + 2x frequency from 2.0x retiming + 2x DSP gain
            bool rendered = engine.RenderAudioBlock(compiled, TimeSpan.FromMilliseconds(100), block, format, audioResolver);
            Assert.True(rendered);

            float maxLeft = 0f;
            float maxRight = 0f;
            int zeroCrossings = 0;
            for (int f = 0; f < 1024; f++)
            {
                float l = block[f * 2];
                float r = block[f * 2 + 1];
                maxLeft = MathF.Max(maxLeft, MathF.Abs(l));
                maxRight = MathF.Max(maxRight, MathF.Abs(r));
                if (f > 0 && block[(f - 1) * 2] <= 0f && l > 0f)
                {
                    zeroCrossings++;
                }
            }

            // Input 0.5 amplitude * 2.0 DSP processor => ~1.0 on left channel; hard left => right == 0
            Assert.InRange(maxLeft, 0.90f, 1.05f);
            Assert.InRange(maxRight, 0f, 1e-4f);
            // 440 Hz * 2x speed = 880 Hz => over 1024/48000 = 21.333ms => ~18.77 rising zero crossings
            Assert.InRange(zeroCrossings, 17, 20);

            // At t = 0: fade-in envelope starts at 0
            engine.RenderAudioBlock(compiled, TimeSpan.Zero, block, format, audioResolver);
            Assert.InRange(MathF.Abs(block[0]), 0f, 1e-4f);
        }
    }

    // =========================================================================
    // 7. Full End-to-End Multi-Node Graph, JSON Round-Trip, Hardware Export,
    //    NV12 Output, Thumbnails, Effects, and Fail-Closed Provider Guards
    // =========================================================================

    [Fact]
    public async Task EndToEndComputeTimelinePersistsExportsToHardwareSinkAndGeneratesThumbnails()
    {
        WgpuContext context;
        lock (GpuTestGate)
        {
            context = HeadlessWindow.Shared.Context;
        }

        const uint width = 64;
        const uint height = 48;

        // Build full multi-stage DAG:
        // VideoSource -> OpticalFlowRetime -> ColorGrade (3D LUT) -> VectorOverlay (ProGPU.Vector) -> Blur -> Output
        // AudioSource -> AudioMix -> Output
        var graph = new MediaComputeGraph();
        var vSrc = new MediaVideoSourceNode("v-src")
        {
            SourceKey = "moving-clip",
            Duration = TimeSpan.FromSeconds(1),
            SourceFrameRateNumerator = 10,
            SourceFrameRateDenominator = 1
        };
        var retime = new MediaOpticalFlowRetimeNode("retime", new RetimingCurve(0.5d))
        {
            Mode = OpticalFlowRetimeMode.OpticalFlowBidirectional,
            Quality = OpticalFlowQualitySettings.Fast
        };
        var grade = new MediaColorGradeNode("grade")
        {
            Lut = ColorLut3D.CreateWarmFilmic(size: 5, title: "ExportWarm"),
            InterpolationMode = ColorLutInterpolationMode.Tetrahedral
        };
        grade.LutIntensityTrack.SetKeyframe(TimeSpan.Zero, 0.8f);

        var badgePath = PathGeometry.Parse("M 0 0 L 20 0 L 20 12 L 0 12 Z");
        var badge = new KeyframedVectorOverlayElement(
            "badge",
            badgePath,
            fillBrush: new SolidColorBrush(new Vector4(0.1f, 0.9f, 0.2f, 1f)),
            strokePen: new Pen(new SolidColorBrush(new Vector4(1f, 1f, 1f, 1f)), 2f));
        badge.PositionTrack.SetKeyframe(TimeSpan.Zero, new Vector2(4f, 4f));
        badge.PositionTrack.SetKeyframe(TimeSpan.FromMilliseconds(500), new Vector2(36f, 24f));

        var vecNode = new MediaVectorOverlayNode("vec");
        vecNode.Elements.Add(badge);

        var blur = new MediaBlurNode("blur");
        blur.SigmaTrack.DefaultValue = 0.5f;

        var aSrc = new MediaAudioSourceNode("a-src") { SourceKey = "tone" };
        var aMix = new MediaAudioMixNode("a-mix") { TotalDuration = TimeSpan.FromMilliseconds(200) };

        var output = new MediaTimelineOutputNode("out")
        {
            Width = width,
            Height = height,
            FrameRateNumerator = 30000,
            FrameRateDenominator = 1001,
            Duration = TimeSpan.FromMilliseconds(200) // ~6 NTSC frames
        };

        graph.AddNode(vSrc)
             .AddNode(retime)
             .AddNode(grade)
             .AddNode(vecNode)
             .AddNode(blur)
             .AddNode(aSrc)
             .AddNode(aMix)
             .AddNode(output)
             .ConnectVideo("v-src", "retime")
             .ConnectVideo("retime", "grade")
             .ConnectVideo("grade", "vec")
             .ConnectVideo("vec", "blur")
             .ConnectVideo("blur", "out")
             .ConnectAudio("a-src", "a-mix", MediaAudioMixNode.InputPortName(0))
             .ConnectAudio("a-mix", "out");

        // Attach to MediaComposition, verify Clone() and SaveAsync / LoadAsync JSON round-trip
        var composition = new MediaComposition { ProGpuComputeGraph = graph };
        Assert.Equal(TimeSpan.FromMilliseconds(200), composition.Duration);

        MediaComposition cloned = composition.Clone();
        Assert.NotNull(cloned.ProGpuComputeGraph);
        Assert.NotSame(composition.ProGpuComputeGraph, cloned.ProGpuComputeGraph);

        string tempDir = Path.Combine(Path.GetTempPath(), $"progpu-ct-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string projectPath = Path.Combine(tempDir, "timeline.progpu.json");
            var projectFile = new StorageFile(projectPath);
            await composition.SaveAsync(projectFile);

            MediaComposition reloaded = await MediaComposition.LoadAsync(projectFile);
            Assert.NotNull(reloaded.ProGpuComputeGraph);
            Assert.Equal(graph.Nodes.Count, reloaded.ProGpuComputeGraph!.Nodes.Count);
            Assert.Equal(graph.Connections.Count, reloaded.ProGpuComputeGraph.Connections.Count);
            var reloadedGrade = reloaded.ProGpuComputeGraph.GetNode<MediaColorGradeNode>("grade");
            Assert.NotNull(reloadedGrade.Lut);
            Assert.Equal(grade.Lut.ContentHash, reloadedGrade.Lut!.ContentHash);
            var reloadedVec = reloaded.ProGpuComputeGraph.GetNode<MediaVectorOverlayNode>("vec");
            Assert.Single(reloadedVec.Elements);
            Assert.Equal("badge", reloadedVec.Elements[0].Id);

            // Transactional LoadProjectAsync rejects malformed computeGraph without corrupting state
            string badProjectPath = Path.Combine(tempDir, "bad.progpu.json");
            await File.WriteAllTextAsync(badProjectPath, """{"version":1,"clips":[],"computeGraph":42}""");
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                reloaded.LoadProjectAsync(new StorageFile(badProjectPath)));
            Assert.NotNull(reloaded.ProGpuComputeGraph);

            // Prepare live GPU video frames & PCM audio for hardware-encoded export
            byte[] f0 = RenderMovingTexturedSquare(width, height, 10, 14, 16);
            byte[] f1 = RenderMovingTexturedSquare(width, height, 18, 14, 16);
            float[] tone = new float[48_000 * 2];
            for (int i = 0; i < 48_000; i++)
            {
                float s = MathF.Sin(2f * MathF.PI * 220f * i / 48_000f) * 0.25f;
                tone[i * 2] = s;
                tone[i * 2 + 1] = s;
            }

            GpuTexture tex0;
            GpuTexture tex1;
            lock (GpuTestGate)
            {
                tex0 = CreateRgbaTexture(context, width, height, f0, "Export Src0");
                tex1 = CreateRgbaTexture(context, width, height, f1, "Export Src1");
            }

            using (tex0)
            using (tex1)
            {
                var videoResolver = new MemoryComputeVideoSourceResolver()
                    .RegisterFrames("moving-clip", [tex0, tex1]);
                var audioResolver = new MemoryComputeAudioSourceResolver()
                    .RegisterAudio("tone", tone, new MediaAudioFormat(48_000, 2));

                var mockFactory = new MockHardwareEncoderSessionFactory(context, maxFramesInFlight: 2);
                var exportProvider = new MediaComputeTimelineExportProvider(
                    mockFactory,
                    priority: 500,
                    videoResolverFactory: _ => videoResolver,
                    audioResolverFactory: _ => audioResolver);
                var thumbProvider = new MediaComputeTimelineThumbnailProvider(
                    () => context,
                    priority: 500,
                    videoResolverFactory: _ => videoResolver);

                using IDisposable exportReg = MediaCompositionExportRegistry.Default.Register(exportProvider);
                using IDisposable thumbReg = MediaCompositionThumbnailRegistry.Default.Register(thumbProvider);

                var profile = MediaEncodingProfile.CreateMp4(VideoEncodingQuality.HD720p);
                profile.Width = width;
                profile.Height = height;
                profile.FrameRateNumerator = 30000;
                profile.FrameRateDenominator = 1001;
                profile.AudioSampleRate = 48_000;
                profile.AudioChannelCount = 2;

                string outMp4 = Path.Combine(tempDir, "out.mp4");
                var destFile = new StorageFile(outMp4);

                Assert.True(reloaded.TryGetProGpuExportCapabilities(
                    destFile,
                    MediaTrimmingPreference.Precise,
                    profile,
                    out MediaCompositionExportCapabilities caps));
                Assert.Equal(MediaCompositionExportVideoPath.NativeGpuSurface, caps.VideoPath);
                Assert.True(caps.EffectsBakedOnGpu);
                Assert.True(caps.HardwareVideoEncoderGuaranteed);

                var progressValues = new List<double>();
                var progress = new SynchronousProgress<double>(progressValues.Add);

                TranscodeFailureReason result = await reloaded.RenderToFileAsync(
                    destFile,
                    MediaTrimmingPreference.Precise,
                    profile,
                    progress,
                    CancellationToken.None);

                Assert.Equal(TranscodeFailureReason.None, result);
                Assert.NotNull(exportProvider.LastReport);
                MediaComputeExportReport report = exportProvider.LastReport!.Value;
                Assert.Equal(6L, report.VideoFramesRendered); // 200ms @ 29.97fps => 6 frames
                Assert.True(report.AudioFramesEncoded >= 9_600); // 200ms @ 48kHz
                Assert.True(report.BackpressureDrainCount > 0, "Bounded 2-slot sink must exercise backpressure DrainAsync.");
                Assert.Equal(6, report.TotalLutGradePasses);
                Assert.Equal(12, report.TotalVectorOverlayDraws); // 6 frames * (fill + stroke)
                Assert.True(mockFactory.LastSession!.Finalized);
                Assert.Equal(6, mockFactory.LastSession.CompletedFrameTimestamps.Count);
                // Verify NTSC rational PTS precision: frame 3 at 30000/1001 fps = 100.1ms = 1_001_000 ticks
                Assert.Equal(1_001_000L, mockFactory.LastSession.CompletedFrameTimestamps[3].Ticks);
                Assert.Equal(100d, progressValues[^1]);

                // Verify rendered pixels actually reached the hardware encoder GPU texture!
                Assert.True(mockFactory.LastSession.LastFrameGreenBadgeEnergy > 150,
                    "Expected green vector overlay badge rendered into hardware encoder GPU surface.");

                // Verify NV12 direct GPU encoder plane rendering (R8 luma + RG8 chroma)
                lock (GpuTestGate)
                {
                    using var engine = new MediaComputeTimelineEngine(context);
                    using var lumaTex = new GpuTexture(
                        context, width, height, TextureFormat.R8Unorm,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                        "NV12 Luma Test");
                    using var chromaTex = new GpuTexture(
                        context, width / 2, height / 2, TextureFormat.RG8Unorm,
                        TextureUsage.RenderAttachment | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                        "NV12 Chroma Test");
                    using var rb = new GpuTextureReadbackBuffer(context);

                    CompiledMediaComputeGraph compiled = reloaded.ProGpuComputeGraph!.Compile();
                    engine.RenderToNv12EncoderPlanes(compiled, TimeSpan.Zero, lumaTex, chromaTex, 0, videoResolver);

                    byte[] lumaBytes = new byte[width * height];
                    lumaTex.ReadPixels(lumaBytes, rb);
                    int nonZeroLuma = 0;
                    for (int i = 0; i < lumaBytes.Length; i++)
                    {
                        if (lumaBytes[i] > 20)
                        {
                            nonZeroLuma++;
                        }
                    }
                    Assert.True(nonZeroLuma > 100, "Expected valid non-zero BT.709 NV12 luma plane.");
                }

                // Verify thumbnail rendering for compute-graph-only composition (0 clips!)
                IReadOnlyList<Windows.Graphics.Imaging.ImageStream> thumbs = await reloaded.GetThumbnailsAsync(
                    [TimeSpan.Zero, TimeSpan.FromMilliseconds(100)],
                    scaledWidth: 0,
                    scaledHeight: 0,
                    VideoFramePrecision.NearestFrame);

                Assert.Equal(2, thumbs.Count);
                Assert.Equal("image/png", thumbs[0].ContentType);
                byte[] png0 = new byte[checked((int)thumbs[0].Size)];
                thumbs[0].AsStream().ReadExactly(png0);
                Assert.True(png0.Length > 32);
                // PNG magic header
                Assert.Equal((byte)0x89, png0[0]);
                Assert.Equal((byte)'P', png0[1]);
                Assert.Equal((byte)'N', png0[2]);
                Assert.Equal((byte)'G', png0[3]);
            }
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void LegacyPlatformExportersDeclineComputeGraphFailClosedAndLinuxV4l2FactoryGatesCapabilities()
    {
        var graph = new MediaComputeGraph();
        graph.AddNode(new MediaVideoSourceNode("src") { SolidArgbColor = 0xFF224466u })
             .AddNode(new MediaTimelineOutputNode("out") { Width = 128, Height = 96, Duration = TimeSpan.FromSeconds(1) })
             .ConnectVideo("src", "out");
        CompiledMediaComputeGraph compiled = graph.Compile();

        var profile = new MediaCompositionEncodingProfile(
            "MPEG4", "H264", null, 128, 96, 1_000_000, 30, 1, 0, 0, 0);
        var clip = new MediaCompositionExportClip(
            SourceUri: null,
            OriginalDuration: TimeSpan.FromSeconds(1),
            TrimTimeFromStart: TimeSpan.Zero,
            TrimTimeFromEnd: TimeSpan.Zero,
            Volume: 1d,
            ArgbColor: 0xFF224466u,
            UserData: new Dictionary<string, string>());

        var request = new MediaCompositionExportRequest(
            "/tmp/out.mp4",
            [clip],
            MediaCompositionTrimmingMode.Precise,
            profile,
            new Dictionary<string, string>())
        {
            ComputeGraphSnapshot = compiled
        };

        Assert.True(request.HasComputeGraph);

        // All legacy platform exporters MUST reject compute graphs fail-closed
        Assert.False(new IsoBmffFastMediaCompositionExportProvider().CanRender(request));
        Assert.False(LinuxV4l2PreciseMediaCompositionExportProvider.CanRenderRequest(
            request, isLinux: true, hasNativeH264Path: true, hasNativeTwoPlaneH264EncoderPath: true, gpuAvailable: true));
        Assert.False(WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationCompositionExportProvider.IsRequestSupported(
            request, isWindows: true));
        Assert.False(new BrowserWebGpuMediaCompositionExportProvider().CanRender(request));

        // Verify mobile platform providers also contain fail-closed HasComputeGraph guards
        string repoRoot = FindRepositoryRoot();
        Assert.Contains("request.HasComputeGraph",
            File.ReadAllText(Path.Combine(repoRoot, "src", "ProGPU.Android.Media", "AndroidMediaCodecCompositionExportProvider.cs")));
        Assert.Contains("request.HasComputeGraph",
            File.ReadAllText(Path.Combine(repoRoot, "src", "ProGPU.Apple.Media", "AppleMediaCompositionExportProvider.cs")));

        // LinuxV4l2ComputeEncoderSessionFactory accepts valid even-dimension H.264/MPEG4 + Vulkan/GBM
        Assert.True(LinuxV4l2ComputeEncoderSessionFactory.CanCreateSessionCore(
            request, compiled, isLinux: true, hasTwoPlaneH264Encoder: true, hasVulkanGbmGpu: true, audioEncoderFactory: null));
        // Rejects missing hardware encoder or odd dimensions or audio without AAC factory
        Assert.False(LinuxV4l2ComputeEncoderSessionFactory.CanCreateSessionCore(
            request, compiled, isLinux: true, hasTwoPlaneH264Encoder: false, hasVulkanGbmGpu: true, audioEncoderFactory: null));
        var oddRequest = request with { EncodingProfile = profile with { Width = 127 } };
        Assert.False(LinuxV4l2ComputeEncoderSessionFactory.CanCreateSessionCore(
            oddRequest, compiled, isLinux: true, hasTwoPlaneH264Encoder: true, hasVulkanGbmGpu: true, audioEncoderFactory: null));
        var audioRequest = request with
        {
            EncodingProfile = profile with { AudioSubtype = "AAC", AudioBitrate = 128_000, AudioSampleRate = 48_000, AudioChannelCount = 2 }
        };
        Assert.False(LinuxV4l2ComputeEncoderSessionFactory.CanCreateSessionCore(
            audioRequest, compiled, isLinux: true, hasTwoPlaneH264Encoder: true, hasVulkanGbmGpu: true, audioEncoderFactory: null));
    }

    [Fact]
    public void EffectFactoriesAndCompositionGraphBuilderWorkWithoutReflection()
    {
        var registry = new MediaEffectRegistry();
        using var r1 = registry.Register(new MediaVideoLut3DEffectFactory());
        using var r2 = registry.Register(new MediaVideoOpticalFlowRetimeEffectFactory());
        using var r3 = registry.Register(new MediaVideoVectorOverlayEffectFactory());

        var lutDesc = new MediaEffectDescriptor(
            "ProGPU.Media.Editing.Lut3D",
            MediaEffectKind.Video,
            new Dictionary<string, object?>
            {
                [MediaVideoLut3DEffectFactory.PresetPropertyName] = "teal-orange",
                [MediaVideoLut3DEffectFactory.IntensityPropertyName] = 0.75f
            });
        Assert.True(registry.TryCreate(lutDesc, out IMediaEffect? lutEffect));
        using (lutEffect)
        {
            var typedLut = Assert.IsType<MediaVideoLut3DEffectFactory.MediaVideoLut3DEffect>(lutEffect);
            Assert.Equal(0.75f, typedLut.Intensity);
            Assert.Equal(17, typedLut.Lut.Size);
        }

        var flowDesc = new MediaEffectDescriptor(
            "ProGPU.Media.Editing.OpticalFlowRetime",
            MediaEffectKind.Video,
            new Dictionary<string, object?>
            {
                [MediaVideoOpticalFlowRetimeEffectFactory.SpeedPropertyName] = 0.25,
                [MediaVideoOpticalFlowRetimeEffectFactory.ModePropertyName] = "OpticalFlowBidirectional"
            });
        Assert.True(registry.TryCreate(flowDesc, out IMediaEffect? flowEffect));
        using (flowEffect)
        {
            var typedFlow = Assert.IsType<MediaVideoOpticalFlowRetimeEffectFactory.MediaVideoOpticalFlowRetimeEffect>(flowEffect);
            Assert.Equal(0.25, typedFlow.Speed);
            Assert.Equal(OpticalFlowRetimeMode.OpticalFlowBidirectional, typedFlow.Mode);
        }

        var vecDesc = new MediaEffectDescriptor(
            "ProGPU.Media.Editing.VectorOverlay",
            MediaEffectKind.Video,
            new Dictionary<string, object?>
            {
                [MediaVideoVectorOverlayEffectFactory.SvgPathDataPropertyName] = "M 0 0 L 20 0 L 20 20 Z",
                [MediaVideoVectorOverlayEffectFactory.OpacityPropertyName] = 0.8f
            });
        Assert.True(registry.TryCreate(vecDesc, out IMediaEffect? vecEffect));
        using (vecEffect)
        {
            var typedVec = Assert.IsType<MediaVideoVectorOverlayEffectFactory.MediaVideoVectorOverlayEffect>(vecEffect);
            Assert.Single(typedVec.Element.Geometry.Figures);
            Assert.Equal(0.8f, typedVec.Element.OpacityTrack.DefaultValue);
        }

        // Build graph from a classic MediaComposition with clip + overlay + background audio
        var comp = new MediaComposition();
        comp.Clips.Add(MediaClip.CreateFromColor(Color.FromArgb(255, 20, 40, 80), TimeSpan.FromSeconds(2)));
        var overlayLayer = new MediaOverlayLayer();
        overlayLayer.Overlays.Add(new MediaOverlay(
            MediaClip.CreateFromColor(Color.FromArgb(255, 255, 100, 0), TimeSpan.FromSeconds(1)),
            new Windows.Foundation.Rect(100, 50, 320, 180),
            opacity: 0.75));
        comp.OverlayLayers.Add(overlayLayer);

        MediaComputeGraph built = MediaComputeGraphBuilder.FromComposition(comp, 640, 360);
        CompiledMediaComputeGraph compiled = built.Compile();
        Assert.Equal(640u, compiled.OutputNode.Width);
        Assert.Equal(360u, compiled.OutputNode.Height);
        Assert.Equal(TimeSpan.FromSeconds(2), compiled.OutputNode.Duration);
    }

    [Fact]
    public void LiveWebGpuCompositeMaskBlendModesAndRadialGradientOverlay()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            const uint width = 64;
            const uint height = 64;

            // Left half of mask opaque (alpha=255), right half transparent (alpha=0)
            byte[] maskBytes = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int off = (y * (int)width + x) * 4;
                    byte a = (byte)(x < 32 ? 255 : 0);
                    maskBytes[off] = a;
                    maskBytes[off + 1] = a;
                    maskBytes[off + 2] = a;
                    maskBytes[off + 3] = a;
                }
            }

            using var maskTex = CreateRgbaTexture(context, width, height, maskBytes, "Composite Mask");
            using var outTex = new GpuTexture(
                context, width, height, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "Composite Mask Output");
            using var readback = new GpuTextureReadbackBuffer(context);

            var graph = new MediaComputeGraph();
            // Background: dark blue (0, 0, 128), Foreground: bright red (200, 0, 0), Add blend masked to left half
            var bg = new MediaVideoSourceNode("bg") { SolidArgbColor = 0xFF000080u };
            var fg = new MediaVideoSourceNode("fg") { SolidArgbColor = 0xFFC80000u };
            var mask = new MediaVideoSourceNode("mask") { SourceKey = "split-mask" };
            var comp = new MediaCompositeNode("comp") { BlendMode = MediaComputeBlendMode.Add };

            // RadialGradientBrush vector circle centered at (48, 32) with white center fading to transparent
            PathGeometry circle = PathGeometry.Parse("M 0 0 L 24 0 L 24 24 L 0 24 Z");
            var radial = new RadialGradientBrush(
                new Vector2(12f, 12f),
                12f,
                [
                    new GradientStop(new Vector4(0f, 1f, 0f, 1f), 0f),
                    new GradientStop(new Vector4(0f, 0f, 0f, 0f), 1f)
                ]);
            var spot = new KeyframedVectorOverlayElement("radial-spot", circle, fillBrush: radial)
            {
                BlendMode = MediaComputeBlendMode.Add
            };
            spot.PositionTrack.DefaultValue = new Vector2(36f, 20f);

            var vec = new MediaVectorOverlayNode("vec");
            vec.Elements.Add(spot);

            var output = new MediaTimelineOutputNode("out")
            {
                Width = width,
                Height = height,
                Duration = TimeSpan.FromSeconds(1)
            };

            graph.AddNode(bg).AddNode(fg).AddNode(mask).AddNode(comp).AddNode(vec).AddNode(output)
                 .Connect("bg", MediaVideoSourceNode.VideoOutputPort, "comp", MediaCompositeNode.BackgroundInputPort)
                 .Connect("fg", MediaVideoSourceNode.VideoOutputPort, "comp", MediaCompositeNode.ForegroundInputPort)
                 .Connect("mask", MediaVideoSourceNode.VideoOutputPort, "comp", MediaCompositeNode.MaskInputPort)
                 .ConnectVideo("comp", "vec")
                 .ConnectVideo("vec", "out");

            CompiledMediaComputeGraph compiled = graph.Compile();
            var resolver = new MemoryComputeVideoSourceResolver().RegisterFrames("split-mask", [maskTex]);

            using var engine = new MediaComputeTimelineEngine(context);
            MediaComputeFrameMetrics metrics = engine.RenderFrame(compiled, TimeSpan.Zero, outTex, resolver);
            Assert.Equal(1, metrics.CompositePasses);
            Assert.Equal(1, metrics.VectorOverlayDraws);

            byte[] pixels = new byte[width * height * 4];
            outTex.ReadPixels(pixels, readback);

            // Left half (x=10, y=32): Add(bg=(0,0,128), fg=(200,0,0)) => R~200, B~128
            (byte lR, byte lG, byte lB, _) = SamplePixel(pixels, width, 10, 32);
            Assert.InRange(lR, 195, 205);
            Assert.InRange(lG, 0, 5);
            Assert.InRange(lB, 123, 133);

            // Right half outside radial spot (x=60, y=4): masked fg is invisible => bg (0, 0, 128)
            (byte rR, byte rG, byte rB, _) = SamplePixel(pixels, width, 60, 4);
            Assert.InRange(rR, 0, 5);
            Assert.InRange(rG, 0, 5);
            Assert.InRange(rB, 123, 133);

            // Center of radial green spot (x=48, y=32): Add(bg=(0,0,128), green=(0,255,0)) => G>220, B~128
            (byte cR, byte cG, byte cB, _) = SamplePixel(pixels, width, 48, 32);
            Assert.InRange(cR, 0, 5);
            Assert.True(cG > 220, $"Expected bright green center of radial gradient, got ({cR},{cG},{cB}).");
            Assert.InRange(cB, 123, 133);
        }
    }

    [Fact]
    public async Task ExportPipelineAbortsIncompleteEncoderFrameAndSkipsFinalizeOnFailure()
    {
        WgpuContext context;
        lock (GpuTestGate)
        {
            context = HeadlessWindow.Shared.Context;
        }

        var graph = new MediaComputeGraph();
        graph.AddNode(new MediaVideoSourceNode("src")
             {
                 SourceKey = "boom",
                 SourceFrameRateNumerator = 10,
                 SourceFrameRateDenominator = 1
             })
             .AddNode(new MediaTimelineOutputNode("out") { Width = 32, Height = 32, Duration = TimeSpan.FromSeconds(1) })
             .ConnectVideo("src", "out");
        CompiledMediaComputeGraph compiled = graph.Compile();

        var profile = new MediaCompositionEncodingProfile(
            "MPEG4", "H264", null, 32, 32, 1_000_000, 10, 1, 0, 0, 0);
        var failingResolver = new MemoryComputeVideoSourceResolver()
            .RegisterProvider("boom", (_, frameIndex, _, _, _) =>
            {
                if (frameIndex >= 2)
                {
                    throw new InvalidOperationException("Simulated decode failure at frame 2.");
                }
                return null;
            });

        var factory = new MockHardwareEncoderSessionFactory(context, maxFramesInFlight: 2);
        var req = new MediaCompositionExportRequest(
            "/tmp/abort-test.mp4", [], MediaCompositionTrimmingMode.Precise, profile, new Dictionary<string, string>())
        {
            ComputeGraphSnapshot = compiled
        };

        using var session = (MockHardwareEncoderSession)factory.CreateSession(req, compiled);
        using var engine = new MediaComputeTimelineEngine(context);

        InvalidOperationException ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await MediaComputeExportPipeline.ExportAsync(
                engine,
                compiled,
                session,
                profile,
                TimeSpan.FromSeconds(1),
                videoResolver: failingResolver));

        Assert.Contains("Simulated decode failure", ex.Message);
        Assert.Equal(2, session.CompletedFrameTimestamps.Count);
        Assert.Equal(1, session.AbortedFrameCount);
        Assert.False(session.Finalized);
    }

    // =========================================================================
    // Test Helpers & Mock Hardware Encoder Session
    // =========================================================================

    private static GpuTexture CreateRgbaTexture(
        WgpuContext context,
        uint width,
        uint height,
        byte[] rgbaPixels,
        string label)
    {
        var tex = new GpuTexture(
            context,
            width,
            height,
            TextureFormat.Rgba8Unorm,
            TextureUsage.TextureBinding | TextureUsage.CopyDst | TextureUsage.CopySrc,
            label);
        tex.WritePixels(rgbaPixels);
        return tex;
    }

    private static byte[] FillSolidRgba(uint width, uint height, byte r, byte g, byte b, byte a)
    {
        byte[] data = new byte[width * height * 4];
        for (int i = 0; i < data.Length; i += 4)
        {
            data[i] = r;
            data[i + 1] = g;
            data[i + 2] = b;
            data[i + 3] = a;
        }
        return data;
    }

    private static byte[] RenderMovingTexturedSquare(uint width, uint height, int boxX, int boxY, int boxSize)
    {
        byte[] data = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int idx = (y * (int)width + x) * 4;
                if (x >= boxX && x < boxX + boxSize && y >= boxY && y < boxY + boxSize)
                {
                    int lx = x - boxX;
                    int ly = y - boxY;
                    bool checker = (((lx / 4) + (ly / 4)) & 1) == 0;
                    data[idx] = (byte)(checker ? 240 : 120 + lx * 5);
                    data[idx + 1] = (byte)(80 + ly * 7);
                    data[idx + 2] = (byte)(checker ? 40 : 220);
                    data[idx + 3] = 255;
                }
                else
                {
                    data[idx] = 16;
                    data[idx + 1] = 24;
                    data[idx + 2] = 32;
                    data[idx + 3] = 255;
                }
            }
        }
        return data;
    }

    private static double ComputeRgbMse(byte[] a, byte[] b)
    {
        double sum = 0d;
        int pixelCount = a.Length / 4;
        for (int i = 0; i < a.Length; i += 4)
        {
            double dr = a[i] - b[i];
            double dg = a[i + 1] - b[i + 1];
            double db = a[i + 2] - b[i + 2];
            sum += (dr * dr + dg * dg + db * db) / 3d;
        }
        return sum / pixelCount;
    }

    private static (byte R, byte G, byte B, byte A) SamplePixel(byte[] data, uint width, int x, int y)
    {
        int idx = (y * (int)width + x) * 4;
        return (data[idx], data[idx + 1], data[idx + 2], data[idx + 3]);
    }

    private sealed class GainDoubleProcessor(float factor) : IMediaAudioProcessor
    {
        public void Process(Span<float> interleavedSamples, in MediaAudioProcessContext context)
        {
            for (int i = 0; i < interleavedSamples.Length; i++)
            {
                interleavedSamples[i] *= factor;
            }
        }
    }

    private sealed class SynchronousProgress<T>(Action<T> onReport) : IProgress<T>
    {
        public void Report(T value) => onReport(value);
    }

    private sealed class MockHardwareEncoderSessionFactory(WgpuContext context, int maxFramesInFlight)
        : IMediaHardwareEncoderSessionFactory
    {
        public string Id => "test.mock-hw-encoder";
        public int Priority => 500;
        public MockHardwareEncoderSession? LastSession { get; private set; }

        public bool CanCreateSession(MediaCompositionExportRequest request, CompiledMediaComputeGraph graph) =>
            request.HasComputeGraph;

        public MediaCompositionExportCapabilities DescribeCapabilities(
            MediaCompositionExportRequest request,
            CompiledMediaComputeGraph graph) =>
            new(
                ProviderId: Id,
                VideoPath: MediaCompositionExportVideoPath.NativeGpuSurface,
                AudioPath: request.EncodingProfile.AudioSubtype is null
                    ? MediaCompositionExportAudioPath.None
                    : MediaCompositionExportAudioPath.CpuBuffer,
                HardwareVideoEncoderRequested: true,
                HardwareVideoEncoderGuaranteed: true,
                EffectsBakedOnGpu: true,
                Limitation: null);

        public IMediaHardwareEncoderSession CreateSession(
            MediaCompositionExportRequest request,
            CompiledMediaComputeGraph graph)
        {
            var session = new MockHardwareEncoderSession(
                context,
                request.EncodingProfile.Width,
                request.EncodingProfile.Height,
                request.EncodingProfile.AudioSubtype is not null
                    ? new MediaAudioFormat(
                        (int)request.EncodingProfile.AudioSampleRate,
                        (int)request.EncodingProfile.AudioChannelCount)
                    : null,
                DescribeCapabilities(request, graph),
                maxFramesInFlight);
            LastSession = session;
            return session;
        }
    }

    private sealed class MockHardwareEncoderSession : IMediaHardwareEncoderSession
    {
        private readonly MockGpuEncoderFrameSink _videoSink;
        private readonly MockAudioEncoderSink? _audioSink;

        public MockHardwareEncoderSession(
            WgpuContext context,
            uint width,
            uint height,
            MediaAudioFormat? audioFormat,
            MediaCompositionExportCapabilities capabilities,
            int maxFramesInFlight)
        {
            Capabilities = capabilities;
            _videoSink = new MockGpuEncoderFrameSink(context, width, height, maxFramesInFlight);
            _audioSink = audioFormat is { } fmt ? new MockAudioEncoderSink(fmt) : null;
        }

        public IMediaGpuEncoderFrameSink VideoFrameSink => _videoSink;
        public IMediaAudioEncoderSink? AudioSink => _audioSink;
        public MediaCompositionExportCapabilities Capabilities { get; }
        public bool Finalized { get; private set; }
        public List<TimeSpan> CompletedFrameTimestamps => _videoSink.CompletedTimestamps;
        public int AbortedFrameCount => _videoSink.AbortedFrameCount;
        public int LastFrameGreenBadgeEnergy => _videoSink.LastGreenBadgeEnergy;

        public ValueTask FinalizeAsync(CancellationToken cancellationToken)
        {
            Finalized = true;
            return ValueTask.CompletedTask;
        }

        public void Dispose()
        {
            _videoSink.Dispose();
            _audioSink?.Dispose();
        }
    }

    [Fact]
    public void WindowsComputeEncoderSessionFactoryGatesCapabilitiesFailClosed()
    {
        var graph = new MediaComputeGraph();
        var src = new MediaVideoSourceNode("src") { SolidArgbColor = 0xFF112233u, Duration = TimeSpan.FromSeconds(2) };
        var output = new MediaTimelineOutputNode("out") { Width = 128, Height = 72, Duration = TimeSpan.FromSeconds(2) };
        graph.AddNode(src).AddNode(output).ConnectVideo("src", "out");
        CompiledMediaComputeGraph compiled = graph.Compile();

        var profile = new MediaCompositionEncodingProfile(
            ContainerSubtype: "MPEG4",
            VideoSubtype: "H264",
            AudioSubtype: "AAC",
            Width: 128,
            Height: 72,
            VideoBitrate: 1_000_000,
            FrameRateNumerator: 30,
            FrameRateDenominator: 1,
            AudioBitrate: 128_000,
            AudioSampleRate: 48_000,
            AudioChannelCount: 2);

        var clip = new MediaCompositionExportClip(
            SourceUri: null,
            OriginalDuration: TimeSpan.FromSeconds(2),
            TrimTimeFromStart: TimeSpan.Zero,
            TrimTimeFromEnd: TimeSpan.Zero,
            Volume: 1d,
            ArgbColor: 0xFF112233u,
            UserData: new Dictionary<string, string>());

        var request = new MediaCompositionExportRequest(
            "/tmp/win-out.mp4",
            [clip],
            MediaCompositionTrimmingMode.Precise,
            profile,
            new Dictionary<string, string>())
        {
            ComputeGraphSnapshot = compiled
        };

        // Valid Windows + D3D12 Dawn + even H.264/MPEG4 + supported AAC
        Assert.True(WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationComputeEncoderSessionFactory.CanCreateSessionCore(
            request, compiled, isWindows: true, hasD3D12DawnContext: true));

        // Fail-closed rejections: non-Windows, missing D3D12 Dawn, odd dimensions, unsupported AAC sample rate, missing compute graph
        Assert.False(WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationComputeEncoderSessionFactory.CanCreateSessionCore(
            request, compiled, isWindows: false, hasD3D12DawnContext: true));
        Assert.False(WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationComputeEncoderSessionFactory.CanCreateSessionCore(
            request, compiled, isWindows: true, hasD3D12DawnContext: false));
        Assert.False(WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationComputeEncoderSessionFactory.CanCreateSessionCore(
            request with { EncodingProfile = profile with { Width = 127 } }, compiled, isWindows: true, hasD3D12DawnContext: true));
        Assert.False(WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationComputeEncoderSessionFactory.CanCreateSessionCore(
            request with { EncodingProfile = profile with { AudioSampleRate = 22_050 } }, compiled, isWindows: true, hasD3D12DawnContext: true));
        Assert.False(WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationComputeEncoderSessionFactory.CanCreateSessionCore(
            request with { ComputeGraphSnapshot = null }, compiled, isWindows: true, hasD3D12DawnContext: true));

        var factory = new WindowsMediaProvider::ProGPU.Windows.Media.WindowsMediaFoundationComputeEncoderSessionFactory();
        MediaCompositionExportCapabilities caps = factory.DescribeCapabilities(request, compiled);
        Assert.Equal(MediaCompositionExportVideoPath.NativeGpuSurface, caps.VideoPath);
        Assert.Equal(MediaCompositionExportAudioPath.CpuBuffer, caps.AudioPath);
        Assert.True(caps.EffectsBakedOnGpu);
        Assert.True(caps.HardwareVideoEncoderRequested);
        Assert.NotNull(factory.CreateExportProvider());
    }

    [Fact]
    public void WsolaPitchPreservingAudioRetimingPreservesPitchAndNestedMixWorks()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            using var engine = new MediaComputeTimelineEngine(context);
            const int sampleRate = 48_000;
            const double toneHz = 440d;
            const int sourceFrames = sampleRate * 2;
            var format = new MediaAudioFormat(sampleRate, 2);
            float[] sine = new float[sourceFrames * 2];
            for (int i = 0; i < sourceFrames; i++)
            {
                float s = MathF.Sin((float)(2d * Math.PI * toneHz * i / sampleRate)) * 0.8f;
                sine[i * 2] = s;
                sine[i * 2 + 1] = s;
            }

            static float[] RenderRetimedAudio(
                MediaComputeTimelineEngine eng,
                float[] pcm,
                MediaAudioFormat fmt,
                double speed,
                bool preservePitch,
                int totalFrames)
            {
                var g = new MediaComputeGraph();
                var v = new MediaVideoSourceNode("v") { SolidArgbColor = 0xFF000000u, Duration = TimeSpan.FromSeconds(2) };
                var a = new MediaAudioSourceNode("a")
                {
                    SourceKey = "tone",
                    RetimingCurve = new RetimingCurve(speed),
                    PreservePitch = preservePitch
                };
                var mix = new MediaAudioMixNode("mix") { TotalDuration = TimeSpan.FromSeconds(2) };
                var o = new MediaTimelineOutputNode("o") { Width = 16, Height = 16, Duration = TimeSpan.FromSeconds(2) };
                g.AddNode(v).AddNode(a).AddNode(mix).AddNode(o)
                 .ConnectVideo("v", "o")
                 .ConnectAudio("a", "mix", "input0")
                 .ConnectAudio("mix", "o");
                CompiledMediaComputeGraph compiled = g.Compile();
                var resolver = new MemoryComputeAudioSourceResolver().RegisterAudio("tone", pcm, fmt);
                eng.InvalidateCaches();

                float[] output = new float[totalFrames * fmt.ChannelCount];
                const int block = 1024;
                for (int offset = 0; offset < totalFrames; offset += block)
                {
                    int n = Math.Min(block, totalFrames - offset);
                    TimeSpan pts = TimeSpan.FromSeconds((double)offset / fmt.SampleRate);
                    eng.RenderAudioBlock(compiled, pts, output.AsSpan(offset * 2, n * 2), fmt, resolver);
                }
                return output;
            }

            static double EstimateMonoFrequencyHz(float[] stereo, int sampleRateHz)
            {
                int frames = stereo.Length / 2;
                int start = frames / 6;
                int end = frames - frames / 6;
                int crossings = 0;
                for (int i = start + 1; i < end; i++)
                {
                    float prev = stereo[(i - 1) * 2];
                    float curr = stereo[i * 2];
                    if (prev <= 0f && curr > 0f)
                    {
                        crossings++;
                    }
                }
                double durationSec = (end - start) / (double)sampleRateHz;
                return crossings / durationSec;
            }

            static double ComputeRms(float[] stereo)
            {
                double sumSq = 0d;
                int frames = stereo.Length / 2;
                for (int i = 0; i < frames; i++)
                {
                    double s = stereo[i * 2];
                    Assert.True(double.IsFinite(s));
                    sumSq += s * s;
                }
                return Math.Sqrt(sumSq / frames);
            }

            // 1. Varispeed (PreservePitch = false) shifts pitch proportionally to speed
            float[] varispeed2x = RenderRetimedAudio(engine, sine, format, speed: 2.0, preservePitch: false, totalFrames: 24_000);
            double freqVari2x = EstimateMonoFrequencyHz(varispeed2x, sampleRate);
            Assert.InRange(freqVari2x, 860d, 900d);

            // 2. WSOLA (PreservePitch = true) preserves ~440 Hz pitch at BOTH 0.5x slow-mo AND 2.0x speed-up
            float[] wsolaHalf = RenderRetimedAudio(engine, sine, format, speed: 0.5, preservePitch: true, totalFrames: 24_000);
            double freqWsolaHalf = EstimateMonoFrequencyHz(wsolaHalf, sampleRate);
            Assert.InRange(freqWsolaHalf, 415d, 465d);
            Assert.True(ComputeRms(wsolaHalf) > 0.45d, $"Expected strong RMS energy on 0.5x WSOLA, got {ComputeRms(wsolaHalf)}");

            float[] wsolaDouble = RenderRetimedAudio(engine, sine, format, speed: 2.0, preservePitch: true, totalFrames: 24_000);
            double freqWsolaDouble = EstimateMonoFrequencyHz(wsolaDouble, sampleRate);
            Assert.InRange(freqWsolaDouble, 415d, 465d);
            Assert.True(ComputeRms(wsolaDouble) > 0.45d, $"Expected strong RMS energy on 2.0x WSOLA, got {ComputeRms(wsolaDouble)}");

            // 3. Nested MediaAudioMixNode (submix -> master) sums cleanly without scratch buffer clobbering
            float[] dcA = Enumerable.Repeat(0.25f, 512 * 2).ToArray();
            float[] dcB = Enumerable.Repeat(0.35f, 512 * 2).ToArray();
            var nestedGraph = new MediaComputeGraph();
            var nv = new MediaVideoSourceNode("nv") { SolidArgbColor = 0xFF000000u, Duration = TimeSpan.FromSeconds(1) };
            var na = new MediaAudioSourceNode("na") { SourceKey = "dcA" };
            var nb = new MediaAudioSourceNode("nb") { SourceKey = "dcB" };
            var subMix = new MediaAudioMixNode("sub");
            var masterMix = new MediaAudioMixNode("master");
            var no = new MediaTimelineOutputNode("no") { Width = 16, Height = 16, Duration = TimeSpan.FromSeconds(1) };
            nestedGraph.AddNode(nv).AddNode(na).AddNode(nb).AddNode(subMix).AddNode(masterMix).AddNode(no)
                .ConnectVideo("nv", "no")
                .ConnectAudio("na", "sub", "input0")
                .ConnectAudio("sub", "master", "input0")
                .ConnectAudio("nb", "master", "input1")
                .ConnectAudio("master", "no");
            var nestedResolver = new MemoryComputeAudioSourceResolver()
                .RegisterAudio("dcA", dcA, format)
                .RegisterAudio("dcB", dcB, format);
            float[] nestedOut = new float[256 * 2];
            Assert.True(engine.RenderAudioBlock(nestedGraph.Compile(), TimeSpan.Zero, nestedOut, format, nestedResolver));
            Assert.InRange(nestedOut[100], 0.58f, 0.62f);
        }
    }

    [Fact]
    public void OpticalFlowCacheInvalidatesAcrossConsecutiveFramePairsAndSupportsUpstreamVectorOverlay()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            using var engine = new MediaComputeTimelineEngine(context);
            using var output = new GpuTexture(
                context, 64, 32, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "FlowInvalidation Out");
            using var readback = new GpuTextureReadbackBuffer(context);

            using GpuTexture f0 = CreateRgbaTexture(context, 64, 32, RenderMovingTexturedSquare(64, 32, 12, 8, 12), "F0");
            using GpuTexture f1 = CreateRgbaTexture(context, 64, 32, RenderMovingTexturedSquare(64, 32, 24, 8, 12), "F1");
            using GpuTexture f2 = CreateRgbaTexture(context, 64, 32, RenderMovingTexturedSquare(64, 32, 12, 8, 12), "F2");

            var graph = new MediaComputeGraph();
            var src = new MediaVideoSourceNode("src")
            {
                SourceKey = "seq",
                Duration = TimeSpan.FromSeconds(1),
                SourceFrameRateNumerator = 10,
                SourceFrameRateDenominator = 1
            };
            var retime = new MediaOpticalFlowRetimeNode("retime", new RetimingCurve(1.0))
            {
                Mode = OpticalFlowRetimeMode.OpticalFlowBidirectional,
                Quality = OpticalFlowQualitySettings.Balanced
            };
            var outNode = new MediaTimelineOutputNode("out")
            {
                Width = 64,
                Height = 32,
                FrameRateNumerator = 20,
                FrameRateDenominator = 1,
                Duration = TimeSpan.FromSeconds(1)
            };
            graph.AddNode(src).AddNode(retime).AddNode(outNode)
                 .ConnectVideo("src", "retime")
                 .ConnectVideo("retime", "out");
            CompiledMediaComputeGraph compiled = graph.Compile();
            var resolver = new MemoryComputeVideoSourceResolver().RegisterFrames("seq", [f0, f1, f2]);

            // Pair (0, 1): two fractional samples -> 1 estimation + 1 cache hit
            MediaComputeFrameMetrics m01a = engine.RenderFrame(compiled, TimeSpan.FromMilliseconds(25), output, resolver);
            MediaComputeFrameMetrics m01b = engine.RenderFrame(compiled, TimeSpan.FromMilliseconds(75), output, resolver);
            Assert.Equal(1, m01a.OpticalFlowEstimations);
            Assert.Equal(0, m01b.OpticalFlowEstimations);
            Assert.Equal(1, m01b.OpticalFlowCacheHits);
            Assert.NotNull(engine.LastOpticalFlowTexture);

            // Pair (1, 2): MUST re-estimate (NOT hit stale cache from pair (0,1)) because scratch pixels changed
            MediaComputeFrameMetrics m12 = engine.RenderFrame(compiled, TimeSpan.FromMilliseconds(150), output, resolver);
            Assert.Equal(1, m12.OpticalFlowEstimations);
            Assert.Equal(0, m12.OpticalFlowCacheHits);

            // Verify upstream MediaVectorOverlayNode before MediaOpticalFlowRetimeNode renders non-black
            var vecUpstreamGraph = new MediaComputeGraph();
            var vSrc = new MediaVideoSourceNode("vsrc")
            {
                SolidArgbColor = 0xFF101010u,
                Duration = TimeSpan.FromSeconds(2),
                SourceFrameRateNumerator = 10,
                SourceFrameRateDenominator = 1
            };
            var vecNode = new MediaVectorOverlayNode("vec");
            var rectEl = new KeyframedVectorOverlayElement(
                "moving-rect",
                PathGeometry.Parse("M 0 0 L 16 0 L 16 16 L 0 16 Z"),
                new SolidColorBrush(new Vector4(0f, 1f, 0f, 1f)));
            rectEl.PositionTrack.SetKeyframe(TimeSpan.Zero, new Vector2(8f, 8f));
            rectEl.PositionTrack.SetKeyframe(TimeSpan.FromMilliseconds(500), new Vector2(40f, 8f));
            vecNode.Elements.Add(rectEl);
            var vecRetime = new MediaOpticalFlowRetimeNode("vretime", new RetimingCurve(0.5))
            {
                Mode = OpticalFlowRetimeMode.OpticalFlowBidirectional
            };
            var vecOut = new MediaTimelineOutputNode("vout") { Width = 64, Height = 32, Duration = TimeSpan.FromSeconds(2) };
            vecUpstreamGraph.AddNode(vSrc).AddNode(vecNode).AddNode(vecRetime).AddNode(vecOut)
                .ConnectVideo("vsrc", "vec")
                .ConnectVideo("vec", "vretime")
                .ConnectVideo("vretime", "vout");

            engine.RenderFrame(vecUpstreamGraph.Compile(), TimeSpan.FromMilliseconds(150), output);
            byte[] pixels = new byte[64 * 32 * 4];
            output.ReadPixels(pixels, readback);
            int brightGreenPixels = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                if (pixels[i + 1] > 180 && pixels[i] < 60)
                {
                    brightGreenPixels++;
                }
            }
            Assert.True(brightGreenPixels >= 100, $"Expected upstream vector overlay through optical-flow retime to preserve green box, found {brightGreenPixels} green pixels.");
        }
    }

    [Fact]
    public void GpuFocalRadialGradientCoordinateTransformAndStraightAlphaPlusBlendWork()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            using var engine = new MediaComputeTimelineEngine(context);
            using var output = new GpuTexture(
                context, 64, 64, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "FocalGrad Out");
            using var readback = new GpuTextureReadbackBuffer(context);

            // 1. Focal RadialGradientBrush: center=(32,32), radius=30, focal origin shifted right to (50,32)
            var focalBrush = new RadialGradientBrush(
                center: new Vector2(32f, 32f),
                gradientOrigin: new Vector2(50f, 32f),
                radiusX: 30f,
                radiusY: 30f,
                stops:
                [
                    new GradientStop(new Vector4(1f, 1f, 1f, 1f), 0f),
                    new GradientStop(new Vector4(0f, 0f, 0f, 1f), 1f)
                ]);
            var focalGraph = new MediaComputeGraph();
            var bg = new MediaVideoSourceNode("bg") { SolidArgbColor = 0xFF000000u, Duration = TimeSpan.FromSeconds(1) };
            var vec = new MediaVectorOverlayNode("vec");
            vec.Elements.Add(new KeyframedVectorOverlayElement(
                "disc",
                PathGeometry.Parse("M 0 0 L 64 0 L 64 64 L 0 64 Z"),
                focalBrush));
            var outNode = new MediaTimelineOutputNode("out") { Width = 64, Height = 64, Duration = TimeSpan.FromSeconds(1) };
            focalGraph.AddNode(bg).AddNode(vec).AddNode(outNode).ConnectVideo("bg", "vec").ConnectVideo("vec", "out");

            engine.RenderFrame(focalGraph.Compile(), TimeSpan.Zero, output);
            byte[] focalPixels = new byte[64 * 64 * 4];
            output.ReadPixels(focalPixels, readback);
            (byte rFocal, _, _, _) = SamplePixel(focalPixels, 64, 50, 32);
            (byte rOpposite, _, _, _) = SamplePixel(focalPixels, 64, 14, 32);
            Assert.True(rFocal > 230, $"Expected bright peak at focal origin (50,32), got {rFocal}");
            Assert.True(rFocal > rOpposite + 80, $"Expected focal origin ({rFocal}) much brighter than symmetric opposite point ({rOpposite})");

            // 2. LinearGradientBrush with CoordinateTransform shifting local X by -32 so red starts at x=32
            var shiftedLinear = new LinearGradientBrush(
                startPoint: new Vector2(0f, 0f),
                endPoint: new Vector2(32f, 0f),
                stops:
                [
                    new GradientStop(new Vector4(1f, 0f, 0f, 1f), 0f),
                    new GradientStop(new Vector4(0f, 0f, 1f, 1f), 1f)
                ])
            {
                CoordinateTransform = Matrix4x4.CreateTranslation(-32f, 0f, 0f)
            };
            vec.Elements.Clear();
            vec.Elements.Add(new KeyframedVectorOverlayElement(
                "grad-rect",
                PathGeometry.Parse("M 0 0 L 64 0 L 64 64 L 0 64 Z"),
                shiftedLinear));
            engine.RenderFrame(focalGraph.Compile(), TimeSpan.Zero, output);
            byte[] linPixels = new byte[64 * 64 * 4];
            output.ReadPixels(linPixels, readback);
            (byte lrMid, _, byte lbMid, _) = SamplePixel(linPixels, 64, 32, 32);
            (byte lrRight, _, byte lbRight, _) = SamplePixel(linPixels, 64, 62, 32);
            Assert.True(lrMid > 230 && lbMid < 25, $"Expected red at x=32 due to CoordinateTransform, got R={lrMid}, B={lbMid}");
            Assert.True(lbRight > 220 && lrRight < 35, $"Expected blue at x=62 due to CoordinateTransform, got R={lrRight}, B={lbRight}");

            // 3. Straight-alpha Add (Plus) blend over transparent destination preserves full red RGB=255 at alpha=128
            var plusGraph = new MediaComputeGraph();
            var clearBg = new MediaVideoSourceNode("clear") { SolidArgbColor = 0x00000000u, Duration = TimeSpan.FromSeconds(1) };
            var redFg = new MediaVideoSourceNode("fg") { SolidArgbColor = 0x80FF0000u, Duration = TimeSpan.FromSeconds(1) };
            var comp = new MediaCompositeNode("comp") { BlendMode = MediaComputeBlendMode.Add };
            var outPlus = new MediaTimelineOutputNode("out") { Width = 64, Height = 64, Duration = TimeSpan.FromSeconds(1) };
            plusGraph.AddNode(clearBg).AddNode(redFg).AddNode(comp).AddNode(outPlus)
                .Connect("clear", "video", "comp", "background")
                .Connect("fg", "video", "comp", "foreground")
                .ConnectVideo("comp", "out");
            engine.RenderFrame(plusGraph.Compile(), TimeSpan.Zero, output);
            byte[] plusPixels = new byte[64 * 64 * 4];
            output.ReadPixels(plusPixels, readback);
            (byte pr, byte pg, byte pb, byte pa) = SamplePixel(plusPixels, 64, 32, 32);
            Assert.InRange(pr, 245, 255);
            Assert.InRange(pg, 0, 5);
            Assert.InRange(pb, 0, 5);
            Assert.InRange(pa, 120, 136);
        }
    }

    [Fact]
    public void MultiClipFromCompositionLowersEffectsOverlaysAndAudioWindowsAccurately()
    {
        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            using var engine = new MediaComputeTimelineEngine(context);
            using var output = new GpuTexture(
                context, 64, 64, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "MultiClip Out");
            using var readback = new GpuTextureReadbackBuffer(context);

            var registry = new MediaEffectRegistry();
            using var rLut = registry.Register(new MediaVideoLut3DEffectFactory());
            using var rBlur = registry.Register(new MediaVideoGaussianBlurEffectFactory("ProGPU.Blur"));

            var composition = new MediaComposition();
            var clip0 = MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 220, 20, 20), TimeSpan.FromSeconds(1));
            clip0.VideoEffectDefinitions.Add(new Windows.Media.Effects.VideoEffectDefinition("ProGPU.Blur"));

            var clip1 = MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 0, 0, 255), TimeSpan.FromSeconds(1));
            var lutProps = new Windows.Foundation.Collections.PropertySet
            {
                [MediaVideoLut3DEffectFactory.PresetPropertyName] = "invert"
            };
            clip1.VideoEffectDefinitions.Add(new Windows.Media.Effects.VideoEffectDefinition("ProGPU.Media.Editing.Lut3D", lutProps));
            composition.Clips.Add(clip0);
            composition.Clips.Add(clip1);

            var overlayLayer = new MediaOverlayLayer();
            var overlayClip = MediaClip.CreateFromColor(Windows.UI.Color.FromArgb(255, 0, 240, 0), TimeSpan.FromSeconds(1));
            overlayLayer.Overlays.Add(new MediaOverlay(overlayClip)
            {
                Delay = TimeSpan.FromMilliseconds(500),
                Position = new Windows.Foundation.Rect(0, 0, 64, 64),
                Opacity = 1.0
            });
            composition.OverlayLayers.Add(overlayLayer);

            MediaComputeGraph graph = MediaComputeGraphBuilder.FromComposition(composition, 64, 64, registry);
            CompiledMediaComputeGraph compiled = graph.Compile();
            Assert.True(compiled.HasLutGradingNodes);

            byte[] pixels = new byte[64 * 64 * 4];

            // t = 0.25s: clip0 (red), overlay NOT yet active (transparent out-of-range)
            engine.RenderFrame(compiled, TimeSpan.FromMilliseconds(250), output);
            output.ReadPixels(pixels, readback);
            (byte r0, byte g0, byte b0, _) = SamplePixel(pixels, 64, 32, 32);
            Assert.True(r0 > 200 && g0 < 40 && b0 < 40, $"Expected red clip0 at 0.25s, got ({r0},{g0},{b0})");

            // t = 0.75s: green overlay active on top of clip0
            engine.RenderFrame(compiled, TimeSpan.FromMilliseconds(750), output);
            output.ReadPixels(pixels, readback);
            (byte r1, byte g1, byte b1, _) = SamplePixel(pixels, 64, 32, 32);
            Assert.True(g1 > 220 && r1 < 20 && b1 < 20, $"Expected green overlay at 0.75s, got ({r1},{g1},{b1})");

            // t = 1.75s: clip1 (blue inverted by LUT -> yellow), overlay has ended (transparent)
            engine.RenderFrame(compiled, TimeSpan.FromMilliseconds(1750), output);
            output.ReadPixels(pixels, readback);
            (byte r2, byte g2, byte b2, _) = SamplePixel(pixels, 64, 32, 32);
            Assert.True(r2 > 220 && g2 > 220 && b2 < 25, $"Expected yellow inverted clip1 at 1.75s, got ({r2},{g2},{b2})");
        }
    }

    [Fact]
    public void LutCachePromotesHitsForTrueLruAndSerializerValidatesMalformedInputs()
    {
        var g = new MediaComputeGraph();
        var src = new MediaVideoSourceNode("src")
        {
            SolidArgbColor = 0xFF445566u,
            OutOfRangeBehavior = MediaVideoOutOfRangeBehavior.Transparent,
            Duration = TimeSpan.FromSeconds(2)
        };
        var grad = new LinearGradientBrush(
            new Vector2(0f, 0f),
            new Vector2(10f, 0f),
            [new GradientStop(new Vector4(1f, 0f, 0f, 1f), 0f), new GradientStop(new Vector4(0f, 0f, 1f, 1f), 1f)])
        {
            CoordinateTransform = Matrix4x4.CreateTranslation(5f, -3f, 0f)
        };
        var pen = new Pen(grad, 3f, PenLineJoin.Miter, 4f, PenLineCap.Round, PenLineCap.Square, PenLineCap.Flat, [2.0, 1.0], 0.5, PenStrokeTransformMode.Fixed)
        {
            ClipMiterAtLimit = true,
            UseWpfJoinSemantics = true
        };
        var vec = new MediaVectorOverlayNode("vec");
        vec.Elements.Add(new KeyframedVectorOverlayElement("el", PathGeometry.Parse("M 0 0 L 10 10 Z"), grad, pen));
        var o = new MediaTimelineOutputNode("out") { Width = 64, Height = 64, Duration = TimeSpan.FromSeconds(2) };
        g.AddNode(src).AddNode(vec).AddNode(o).ConnectVideo("src", "vec").ConnectVideo("vec", "out");

        string json = MediaComputeGraphSerializer.Serialize(g);
        MediaComputeGraph roundTripped = MediaComputeGraphSerializer.Deserialize(json);
        Assert.Equal(MediaVideoOutOfRangeBehavior.Transparent, roundTripped.GetNode<MediaVideoSourceNode>("src").OutOfRangeBehavior);
        var rtEl = roundTripped.GetNode<MediaVectorOverlayNode>("vec").Elements[0];
        var rtGrad = Assert.IsType<LinearGradientBrush>(rtEl.FillBrush);
        Assert.Equal(5f, rtGrad.CoordinateTransform.M41, 4);
        Assert.Equal(-3f, rtGrad.CoordinateTransform.M42, 4);
        Assert.NotNull(rtEl.StrokePen);
        Assert.True(rtEl.StrokePen!.ClipMiterAtLimit);
        Assert.True(rtEl.StrokePen.UseWpfJoinSemantics);
        Assert.Equal(PenStrokeTransformMode.Fixed, rtEl.StrokePen.StrokeTransformMode);

        // Malformed enum value must throw InvalidDataException
        string badEnumJson = json.Replace("\"outOfRangeBehavior\":1", "\"outOfRangeBehavior\":99");
        Assert.Throws<InvalidDataException>(() => MediaComputeGraphSerializer.Deserialize(badEnumJson));

        lock (GpuTestGate)
        {
            WgpuContext context = HeadlessWindow.Shared.Context;
            using var lutExec = new MediaLutGradeGpuExecutor(context);
            using var srcTex = CreateRgbaTexture(context, 16, 16, FillSolidRgba(16, 16, 128, 128, 128, 255), "LruSrc");
            using var dstTex = new GpuTexture(
                context, 16, 16, TextureFormat.Rgba8Unorm,
                TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                "LruDst");

            var luts = new ColorLut3D[17];
            for (int i = 0; i < luts.Length; i++)
            {
                var table = new Vector3[8];
                float bias = i * 0.02f;
                int k = 0;
                for (int b = 0; b < 2; b++)
                {
                    for (int gIdx = 0; gIdx < 2; gIdx++)
                    {
                        for (int r = 0; r < 2; r++)
                        {
                            table[k++] = new Vector3(Math.Clamp(r + bias, 0f, 1f), gIdx, b);
                        }
                    }
                }
                luts[i] = new ColorLut3D(2, table, title: $"Lut{i}");
            }
            for (int i = 0; i < 16; i++)
            {
                lutExec.ExecuteLut(srcTex, dstTex, luts[i]);
            }
            Assert.Equal(16, lutExec.CachedLutCount);

            // Re-access LUT #0 so it becomes MRU; LUT #1 becomes LRU
            lutExec.ExecuteLut(srcTex, dstTex, luts[0]);
            lutExec.ExecuteLut(srcTex, dstTex, luts[16]);

            Assert.Equal(16, lutExec.CachedLutCount);
            Assert.True(lutExec.ContainsCachedLut(luts[0].ContentHash), "MRU-promoted LUT #0 should NOT have been evicted.");
            Assert.False(lutExec.ContainsCachedLut(luts[1].ContentHash), "Oldest untouched LUT #1 should have been evicted.");
            Assert.True(lutExec.ContainsCachedLut(luts[16].ContentHash));
        }
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Directory.Build.props")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src", "ProGPU.Backend")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            $"Unable to locate repository root above '{AppContext.BaseDirectory}'.");
    }

    private sealed class MockGpuEncoderFrameSink : IMediaGpuEncoderFrameSink
    {
        private readonly GpuTexture[] _slots;
        private readonly Queue<int> _available = new();
        private readonly Queue<int> _inCodec = new();
        private readonly GpuTextureReadbackBuffer _readback;

        public MockGpuEncoderFrameSink(WgpuContext context, uint width, uint height, int slotCount)
        {
            Context = context;
            Width = width;
            Height = height;
            Capabilities = new MediaGpuEncoderFrameSinkCapabilities(
                "test.mock-hw-sink",
                MediaCompositionExportVideoPath.NativeGpuSurface,
                TextureFormat.Rgba8Unorm,
                hardwareEncoderSurface: true,
                supportsExplicitPresentationTime: true,
                supportsGpuEffects: true,
                maximumFramesInFlight: slotCount);

            _slots = new GpuTexture[slotCount];
            for (int i = 0; i < slotCount; i++)
            {
                _slots[i] = new GpuTexture(
                    context,
                    width,
                    height,
                    TextureFormat.Rgba8Unorm,
                    TextureUsage.StorageBinding | TextureUsage.TextureBinding | TextureUsage.CopySrc,
                    $"MockHW Slot {i}");
                _available.Enqueue(i);
            }
            _readback = new GpuTextureReadbackBuffer(context);
        }

        public WgpuContext Context { get; }
        public uint Width { get; }
        public uint Height { get; }
        public MediaGpuEncoderFrameSinkCapabilities Capabilities { get; }
        public List<TimeSpan> CompletedTimestamps { get; } = [];
        public int AbortedFrameCount { get; private set; }
        public int LastGreenBadgeEnergy { get; private set; }

        public bool TryAcquireFrame(TimeSpan presentationTime, out IMediaGpuEncoderFrame frame)
        {
            if (_available.Count == 0)
            {
                frame = null!;
                return false;
            }
            int slot = _available.Dequeue();
            frame = new MockFrame(this, slot, _slots[slot], presentationTime);
            return true;
        }

        public ValueTask DrainAsync(CancellationToken cancellationToken)
        {
            while (_inCodec.Count > 0)
            {
                _available.Enqueue(_inCodec.Dequeue());
            }
            return ValueTask.CompletedTask;
        }

        private void CompleteSlot(int slot, TimeSpan pts, bool succeeded)
        {
            if (succeeded)
            {
                CompletedTimestamps.Add(pts);
                if (CompletedTimestamps.Count == 1)
                {
                    // Sample the green badge region (around x=14, y=10) on the first encoded frame
                    byte[] pixels = new byte[Width * Height * 4];
                    _slots[slot].ReadPixels(pixels, _readback);
                    (_, byte g, _, _) = SamplePixel(pixels, Width, 14, 10);
                    LastGreenBadgeEnergy = g;
                }
                _inCodec.Enqueue(slot);
            }
            else
            {
                AbortedFrameCount++;
                _available.Enqueue(slot);
            }
        }

        public void Dispose()
        {
            _readback.Dispose();
            for (int i = 0; i < _slots.Length; i++)
            {
                _slots[i].Dispose();
            }
        }

        private sealed class MockFrame(
            MockGpuEncoderFrameSink owner,
            int slot,
            GpuTexture texture,
            TimeSpan pts) : MediaGpuEncoderFrame(texture, pts)
        {
            protected override void CompleteCore(bool renderSucceeded) =>
                owner.CompleteSlot(slot, PresentationTime, renderSucceeded);
        }
    }

    private sealed class MockAudioEncoderSink(MediaAudioFormat format) : IMediaAudioEncoderSink
    {
        public MediaAudioFormat Format { get; } = format;
        public long FramesWritten { get; private set; }
        public void WriteAudioBlock(ReadOnlySpan<float> interleavedSamples, int frameCount, TimeSpan presentationTime) =>
            FramesWritten += frameCount;
        public ValueTask FlushAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public void Dispose() { }
    }
}
