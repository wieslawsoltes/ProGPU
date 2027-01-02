using System.Reflection;
using System.Text.RegularExpressions;
using ProGPU.Backend;
using ProGPU.Browser;
using ProGPU.Compute;
using ProGPU.DirectX;
using ProGPU.Samples;
using ProGPU.Scene;
using ProGPU.Scene.Extensions;
using ProGPU.Vector;
using Xunit;

namespace ProGPU.Tests;

public class ShaderResourceTests
{
    [Fact]
    public void RgbGlyphProgramsRetainIndependentOriginalOutlineCoverage()
    {
        string scalar = Shaders.GlyphRasterizerShader;
        string extension = ShaderResource.Load(typeof(Shaders), "GlyphRgbRasterizer.wgsl");
        string rgb = Shaders.GlyphRgbRasterizerShader;
        Assert.StartsWith(scalar + "\n", rgb);
        Assert.EndsWith(extension, rgb);
        Assert.Single(Regex.Matches(rgb, "fn accumulate_winding_row\\("));
        Assert.Contains("fn cs_main(", rgb, StringComparison.Ordinal);
        Assert.Contains("fn fs_raster_fallback(", rgb, StringComparison.Ordinal);
        Assert.Contains("fn cs_rgb(", extension, StringComparison.Ordinal);
        Assert.Contains("fn fs_rgb(", extension, StringComparison.Ordinal);
        Assert.Contains("glyph_sample_row(px - 1.0 / 3.0)", extension, StringComparison.Ordinal);
        Assert.Contains("glyph_sample_row(px + 1.0 / 3.0)", extension, StringComparison.Ordinal);
        Assert.Contains("glyph_sample_row(px - 2.0 / 3.0)", extension, StringComparison.Ordinal);
        Assert.Contains("glyph_sample_row(px + 2.0 / 3.0)", extension, StringComparison.Ordinal);
        Assert.Contains("(208u * center + 24u * before + 24u * after + 128u) / 256u", extension, StringComparison.Ordinal);
        Assert.Contains("if (rgbGlyphPolicy.filterModel == 2u)", extension, StringComparison.Ordinal);
        Assert.Contains("red = select(first, last, rgbGlyphPolicy.pixelGeometry == 2u)", extension, StringComparison.Ordinal);
        Assert.Contains("blue = select(last, first, rgbGlyphPolicy.pixelGeometry == 2u)", extension, StringComparison.Ordinal);
        Assert.DoesNotContain("textureLoad", extension, StringComparison.Ordinal);
        Assert.DoesNotContain("textureSample", extension, StringComparison.Ordinal);
        Assert.DoesNotContain("pow(", extension, StringComparison.Ordinal);
    }

    [Fact]
    public void RgbGlyphCompositionKeepsEachCoverageChannelAndTargetAlphaIndependent()
    {
        string source = ShaderResource.Load(typeof(Shaders), "GlyphRgbComposite.wgsl");
        string sharedMasks = ShaderResource.Load(typeof(Shaders), "TextMaskCommon.wgsl");
        Assert.Equal(string.Concat(sharedMasks, "\n", source), Shaders.GlyphRgbCompositeShader);
        Assert.Contains("coverage * glyph.foreground.a", source, StringComparison.Ordinal);
        Assert.Contains("textureLoad(rgbCoverage, pixel, 0)[channel]", source, StringComparison.Ordinal);
        Assert.Contains("textureLoad(rgbBackdrop, backdropPixel, 0)[channel]", source, StringComparison.Ordinal);
        Assert.Contains("destination = floor(value + 0.5)", source, StringComparison.Ordinal);
        Assert.Contains("rgb_channel_output(input, 0u, 1.0, 1.0)", source, StringComparison.Ordinal);
        Assert.Contains("rgb_channel_output(input, 1u, 1.0, 1.0)", source, StringComparison.Ordinal);
        Assert.Contains("rgb_channel_output(input, 2u, 1.0, 1.0)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("textureSample", source, StringComparison.Ordinal);
        // The only power is the coverage transfer of grey text, and only when a draw asks for it.
        Assert.Single(Regex.Matches(source, "pow\\("));
        Assert.Contains("if (uniforms.coverageTransfer.x != 0u)", source, StringComparison.Ordinal);
        Assert.Contains("pow(clamp(1.0 - coverage, 0.0, 1.0), exponent)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("max(", source, StringComparison.Ordinal);
        Assert.Contains("let primary = sample_mask_alpha(input.position.xy)", source, StringComparison.Ordinal);
        Assert.Contains("let chain = sample_mask_chain_alpha(input.position.xy)", source, StringComparison.Ordinal);
        Assert.Contains("renderOrigin: vec2<f32>", source, StringComparison.Ordinal);
        foreach (string channel in new[] { "red", "green", "blue" })
        {
            Assert.Contains($"fn fs_rgb_{channel}_masked(", source, StringComparison.Ordinal);
            Assert.Contains($"fn fs_rgb_{channel}_chain(", source, StringComparison.Ordinal);
        }

        string root = FindRepositoryRoot().FullName;
        string execution = File.ReadAllText(Path.Combine(root, "src", "ProGPU.Native", "src", "Backend",
            "progpu_native_rgb_glyph_execution.cpp"));
        Assert.Contains("WGPUColorWriteMask_Red, WGPUColorWriteMask_Green, WGPUColorWriteMask_Blue", execution, StringComparison.Ordinal);
        Assert.Contains("target.blend = nullptr", execution, StringComparison.Ordinal);
        Assert.Contains("source.texture = target_texture", execution, StringComparison.Ordinal);
        Assert.Contains("progpu_native_engine::raster_resource_lease lease(engine, true)", execution, StringComparison.Ordinal);
        Assert.Contains("engine.dispatch_compute(pass, engine.rgb_glyph_pipelines.compute", execution, StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuQueueSubmit", execution, StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuBufferMap", execution, StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuDevicePoll", execution, StringComparison.Ordinal);
        string cmake = File.ReadAllText(Path.Combine(root, "src", "ProGPU.Native", "CMakeLists.txt"));
        Assert.Contains("-DPREFIX_INPUT=${PROGPU_NATIVE_GLYPH_RASTERIZER_SHADER}", cmake, StringComparison.Ordinal);
        Assert.Contains("src/Backend/progpu_native_rgb_glyph_execution.cpp", cmake, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("RegisteredMaterialCommon.wgsl", "linear_to_srgb_component", false)]
    [InlineData("Hatch.wgsl", "linear_to_srgb_component", true)]
    [InlineData("Native3D.wgsl", "material_linear_to_srgb_component", true)]
    [InlineData("Mesh3DSolid.wgsl", "LinearToSrgbMaterialComponent", true)]
    public void GradientConversionPreservesOnlyExactNormalizedEndpoints(string resource, string function, bool scene)
    {
        string source = ShaderResource.Load(scene ? typeof(Mesh3DExtensionPipeline) : typeof(Shaders), resource);
        var match = Regex.Match(source, $@"fn {Regex.Escape(function)}\(value: f32\) -> f32 \{{(?<body>.*?)\n\}}",
            RegexOptions.Singleline);
        Assert.True(match.Success);
        string body = Regex.Replace(match.Groups["body"].Value, @"//[^\r\n]*", "");
        body = Regex.Replace(body, @"\s+", " ").Trim();
        string expression = resource is "RegisteredMaterialCommon.wgsl" or "Hatch.wgsl"
            ? "(1.055 * pow(clamped, 1.0 / 2.4)) - 0.055"
            : "1.055 * pow(clamped, 1.0 / 2.4) - 0.055";
        // Exact equality is the whole added admission: no near-endpoint snap,
        // upper clamp, altered HDR expression or changed old negative policy.
        Assert.Equal("if (value == 0.0 || value == 1.0) { return value; } " +
            "let clamped = max(value, 0.0); if (clamped <= 0.0031308) { return clamped * 12.92; } " +
            $"return {expression};", body);
    }

    [Fact]
    public void RegisteredGradientConsumersIncludeUnitIntervalPad()
    {
        string common = ShaderResource.Load(typeof(Shaders), "RegisteredMaterialCommon.wgsl");
        Assert.Contains("if (spreadMethod == 4u)", common, StringComparison.Ordinal);
        Assert.Contains("return clamp(t, 0.0, 1.0);", common, StringComparison.Ordinal);
        foreach (string shader in new[] { Shaders.VectorShader, Shaders.HintedGlyphPaintShader })
        {
            Assert.Contains(common, shader, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(shader, "fn apply_gradient_spread\\("));
        }

        string cmake = File.ReadAllText(Path.Combine(FindRepositoryRoot().FullName,
            "src", "ProGPU.Native", "CMakeLists.txt"));
        Assert.Contains("-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl",
            cmake, StringComparison.Ordinal);
        Assert.Contains("-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl",
            cmake, StringComparison.Ordinal);
    }

    [Fact]
    public void TextureAndNativeMaskCompositionShareSampledMaskContract()
    {
        string common = ShaderResource.Load(typeof(Shaders), "SampledMaskCommon.wgsl");
        string compose = ShaderResource.Load(typeof(Shaders), "ClipCompose.wgsl");
        Assert.StartsWith(common, Shaders.TextureShader);
        Assert.Single(Regex.Matches(Shaders.TextureShader, "struct MaskSamplingUniforms"));
        Assert.Contains("sample_texture_mask_alpha(targetPosition, maskSampling, maskTexture, maskSampler)",
            Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains("sample_texture_mask_alpha(position.xy, childSampling, childTexture, childSampler)",
            compose, StringComparison.Ordinal);
        Assert.Contains("fn fs_compose_sampled", compose, StringComparison.Ordinal);
        Assert.Contains("sampling.options.w > 1.5", common, StringComparison.Ordinal);
        Assert.Contains("sampled * textureOpacity", common, StringComparison.Ordinal);
        Assert.Contains("dot(vec3<f32>(position, 1.0), sampling.coordinate0.xyz)", common, StringComparison.Ordinal);

        string cmake = File.ReadAllText(Path.Combine(FindRepositoryRoot().FullName,
            "src", "ProGPU.Native", "CMakeLists.txt"));
        Assert.Equal(2, Regex.Matches(cmake,
            "-DPREFIX_INPUT=\\$\\{CMAKE_CURRENT_SOURCE_DIR\\}/../ProGPU.Backend/Shaders/SampledMaskCommon.wgsl").Count);
    }

    [Fact]
    public void TextureShaderKeepsAddressFallbackOnGpu()
    {
        Assert.Contains(
            "fn address_texture_coordinate(value: f32, mode: f32)",
            Shaders.TextureShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "fn address_texture_index(coordinate: i32, size: i32, mode: f32)",
            Shaders.TextureShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "let addressedTexCoord = address_texture_coordinates(",
            Shaders.TextureShader,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0.02f)]
    [InlineData(0.25f)]
    [InlineData(1f)]
    [InlineData(6f)]
    [InlineData(42.666f)]
    public void GaussianWeightRecurrenceMatchesNormalizedKernel(float sigma)
    {
        int radius = Math.Min(128, (int)MathF.Ceiling(3f * sigma));
        float inverseVariance = 0.5f / (sigma * sigma);
        float weight = MathF.Exp(-inverseVariance);
        float ratioStep = MathF.Exp(-2f * inverseVariance);
        float weightRatio = weight * ratioStep;
        float recurrenceSum = 1f;
        float exactSum = 1f;
        var recurrenceWeights = new float[radius + 1];
        var exactWeights = new float[radius + 1];
        recurrenceWeights[0] = 1f;
        exactWeights[0] = 1f;

        for (int offset = 1; offset <= radius; offset++)
        {
            float exactWeight = MathF.Exp(
                -(offset * offset) * inverseVariance);
            recurrenceWeights[offset] = weight;
            exactWeights[offset] = exactWeight;
            recurrenceSum += 2f * weight;
            exactSum += 2f * exactWeight;
            weight *= weightRatio;
            weightRatio *= ratioStep;
        }

        for (int offset = 0; offset <= radius; offset++)
        {
            Assert.InRange(
                MathF.Abs(
                    recurrenceWeights[offset] / recurrenceSum -
                    exactWeights[offset] / exactSum),
                0f,
                0.000001f);
        }
    }

    [Fact]
    public void ShadowBlurShadersUseBoundedGaussianWeightRecurrence()
    {
        Assert.Contains("let ratioStep = exp(-2.0 * inverseVariance);", ComputeShaders.ShadowBlurHorizontal, StringComparison.Ordinal);
        Assert.Contains("weightRatio = weightRatio * ratioStep;", ComputeShaders.ShadowBlurHorizontal, StringComparison.Ordinal);
        Assert.Contains("let ratioStep = exp(-2.0 * inverseVariance);", ComputeShaders.ShadowBlurVertical, StringComparison.Ordinal);
        Assert.Contains("weightRatio = weightRatio * ratioStep;", ComputeShaders.ShadowBlurVertical, StringComparison.Ordinal);
    }

    [Fact]
    public void ShaderResourceCachesDecodedSourceByReference()
    {
        string first = ShaderResource.Load(typeof(Shaders), "Vector.wgsl");
        string second = ShaderResource.Load(typeof(Shaders), "Vector.wgsl");

        Assert.Same(first, second);
        string helper = ShaderResource.Load(typeof(Shaders), "PathAtlasSampling.wgsl");
        Assert.Same(helper, ShaderResource.Load(typeof(Shaders), "PathAtlasSampling.wgsl"));
        Assert.StartsWith(helper, Shaders.VectorShader);
        Assert.EndsWith(first, Shaders.VectorShader);
        Assert.Single(Regex.Matches(Shaders.VectorShader, "fn load_aligned_path_coverage"));
    }

    [Fact]
    public void NativeAndManagedPathsShareExactPixelLoadAndRetainFilteredSampling()
    {
        string helper = ShaderResource.Load(typeof(Shaders), "PathAtlasSampling.wgsl");
        Assert.Contains("textureLoad(atlas", helper, StringComparison.Ordinal);
        Assert.Contains("!useGpuTransforms && !isStatic", Shaders.VectorShader, StringComparison.Ordinal);
        Assert.Contains("input.position.xy + uniforms.renderOrigin", Shaders.VectorShader, StringComparison.Ordinal);
        foreach (string source in new[] { Shaders.VectorShader, ShaderResource.Load(typeof(Shaders), "ClipCompose.wgsl") })
        {
            Assert.Contains("load_aligned_path_coverage(", source, StringComparison.Ordinal);
            Assert.Contains("textureSampleGrad(", source, StringComparison.Ordinal);
        }
        string cmake = File.ReadAllText(Path.Combine(FindRepositoryRoot().FullName,
            "src", "ProGPU.Native", "CMakeLists.txt"));
        Assert.Equal(2, Regex.Matches(cmake,
            "-D(?:SECOND_)?PREFIX_INPUT=\\$\\{CMAKE_CURRENT_SOURCE_DIR\\}/../ProGPU.Backend/Shaders/PathAtlasSampling.wgsl").Count);
    }

    [Fact]
    public void Native3DMaterialSamplingUsesExplicitLevelInsideMaterialBranches()
    {
        string source = ShaderResource.Load(
            typeof(Mesh3DExtensionPipeline),
            "Native3D.wgsl");

        Assert.Contains(
            "textureSampleLevel(\n                material_texture",
            source,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "textureSample(\n                material_texture",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void VectorShaderRetainsBoundedMultiFamilyHatchGrammar()
    {
        Assert.Contains("fn hatch_pattern_set_coverage(", Shaders.VectorShader, StringComparison.Ordinal);
        Assert.Contains("familyIndex * 4u", Shaders.VectorShader, StringComparison.Ordinal);
        Assert.Contains("dashIndex >= 6u", Shaders.VectorShader, StringComparison.Ordinal);
        Assert.Contains("brush.brushType == 8u", Shaders.VectorShader, StringComparison.Ordinal);
        Assert.Contains("row * record1.color.x", Shaders.VectorShader, StringComparison.Ordinal);
    }

    [Fact]
    public void PathRasterizerKeepsManagedCompatibilityAndNativeStagesEmbedded()
    {
        string common = ShaderResource.Load(
            typeof(Shaders),
            "PathRasterizerCommon.wgsl");

        Assert.StartsWith(common, Shaders.PathRasterizerShader);
        Assert.Contains(
            "fn signed_winding_program_row_coverage_mask(",
            Shaders.PathRasterizerShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "fn cs_main(@builtin(global_invocation_id)",
            Shaders.PathRasterizerShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "fn cs_main_ordinary(@builtin(global_invocation_id)",
            Shaders.PathRasterizerShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "fn cs_main_single_path(@builtin(global_invocation_id)",
            Shaders.PathRasterizerShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "fn ordinary_path_coverage_byte(",
            Shaders.PathRasterizerShader,
            StringComparison.Ordinal);

        Assert.Contains(
            "fn cs_main(",
            ShaderResource.Load(typeof(Shaders), "PathSignedWindingLeaf.wgsl"),
            StringComparison.Ordinal);
        Assert.Contains(
            "fn split_signed_program_row_winding(",
            ShaderResource.Load(
                typeof(Shaders),
                "PathSignedWindingEvaluate.wgsl"),
            StringComparison.Ordinal);
        Assert.Contains(
            "fn split_signed_program_coverage(",
            ShaderResource.Load(
                typeof(Shaders),
                "PathSignedWindingCoverage.wgsl"),
            StringComparison.Ordinal);
    }

    [Fact]
    public void TextureShaderSupportsBatchedFixedColorLatticeCells()
    {
        Assert.Contains("@location(3) patchKind: f32", Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains("@interpolate(flat) patchKind", Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains(
            "if (input.patchKind > 0.5 && input.patchKind < 2.5)",
            Shaders.TextureShader,
            StringComparison.Ordinal);
        Assert.Contains("if (input.patchKind > 1.5)", Shaders.TextureShader, StringComparison.Ordinal);
    }

    [Fact]
    public void TextureShaderSupportsBatchedAtlasTransformsAndColorBlending()
    {
        Assert.Contains("@location(5) colorBlendMode: f32", Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains("@location(6) patchOpacity: f32", Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains("fn blend_atlas_color(", Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains("Sprite is the blend source", Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains("if (input.patchKind > 2.5)", Shaders.TextureShader, StringComparison.Ordinal);
        Assert.Contains("u32(round(input.colorBlendMode))", Shaders.TextureShader, StringComparison.Ordinal);
    }

    [Fact]
    public void MagnifierShaderPreservesSkiaLensWeightingAndSamplingQuality()
    {
        Assert.Contains(
            "2.0 - length(vec2<f32>(2.0) - edgeInset)",
            ComputeShaders.Magnifier,
            StringComparison.Ordinal);
        Assert.Contains("weight *= weight", ComputeShaders.Magnifier, StringComparison.Ordinal);
        Assert.Contains("let outputBounds = params.outputBounds", ComputeShaders.Magnifier, StringComparison.Ordinal);
        Assert.Contains("fn sample_linear", ComputeShaders.Magnifier, StringComparison.Ordinal);
        Assert.Contains("fn sample_cubic", ComputeShaders.Magnifier, StringComparison.Ordinal);
        Assert.Contains("for (var y = -1; y <= 2", ComputeShaders.Magnifier, StringComparison.Ordinal);
        Assert.Contains("for (var x = -1; x <= 2", ComputeShaders.Magnifier, StringComparison.Ordinal);
    }

    [Fact]
    public void NonlinearColorFilterShaderPreservesSkiaColorDomains()
    {
        Assert.Contains("fn rgb_to_hsl", ComputeShaders.NonlinearColorFilter, StringComparison.Ordinal);
        Assert.Contains("fn hsl_to_rgb", ComputeShaders.NonlinearColorFilter, StringComparison.Ordinal);
        Assert.Contains("srgb_to_linear_component", ComputeShaders.NonlinearColorFilter, StringComparison.Ordinal);
        Assert.Contains("linear_to_srgb_component", ComputeShaders.NonlinearColorFilter, StringComparison.Ordinal);
        Assert.Contains("filtered.rgb * filtered.a", ComputeShaders.NonlinearColorFilter, StringComparison.Ordinal);
    }

    [Fact]
    public void OpenTypeShapingKeepsContextTasksInPrivateStorageAndDefersSafetyScans()
    {
        string source = ShaderResource.Load(typeof(ComputeShaders), "OpenTypeShaping.wgsl");

        Assert.Contains("var<private> lookup_tasks: array<LookupTask, 64>;", source, StringComparison.Ordinal);
        Assert.Contains("var<private> lookup_task_count: u32;", source, StringComparison.Ordinal);
        Assert.Contains("fn match_backtrack_glyphs", source, StringComparison.Ordinal);
        Assert.DoesNotContain("pending_unsafe_to_break", source, StringComparison.Ordinal);
        Assert.DoesNotContain("fn mark_unsafe_to_break", source, StringComparison.Ordinal);
        Assert.DoesNotContain("fn mark_unsafe_to_concat", source, StringComparison.Ordinal);
        Assert.DoesNotContain("fn mark_safe_to_insert_tatweel", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ptr<function, array<LookupTask", source, StringComparison.Ordinal);
    }

    [Fact]
    public void VectorShaderMapsSkiaSweepAngleRangesBeforeTiling()
    {
        Assert.Contains(
            "let angleDegrees = angleTurns * 360.0",
            Shaders.VectorShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "brush.gradientStart.y - brush.gradientStart.x",
            Shaders.VectorShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "t = (angleDegrees - brush.gradientStart.x) / angleSpan",
            Shaders.VectorShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "This is O(1) time and O(1) local storage.",
            Shaders.VectorShader,
            StringComparison.Ordinal);
    }

    [Fact]
    public void VectorPathAtlasDerivativesExecuteBeforeShapeControlFlow()
    {
        Assert.Contains(
            "let atlasCoordDx = dpdx(input.texCoord);",
            Shaders.VectorShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "let pathAtlasCoordDx = atlasCoordDx / pathAtlasSize;",
            Shaders.VectorShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "let pathAtlasCoordDy = atlasCoordDy / pathAtlasSize;",
            Shaders.VectorShader,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "dpdx(pathAtlasCoord)",
            Shaders.VectorShader,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "dpdy(pathAtlasCoord)",
            Shaders.VectorShader,
            StringComparison.Ordinal);
    }

    [Fact]
    public void TextShaderKeepsLinearSamplingInsideEachGlyphTile()
    {
        Assert.Contains(
            "@location(5) @interpolate(flat) texelBounds: vec4<f32>",
            Shaders.TextShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "texCoordMin + vec2<f32>(0.5)",
            Shaders.TextShader,
            StringComparison.Ordinal);
        Assert.Contains(
            "texCoordMax - vec2<f32>(0.5)",
            Shaders.TextShader,
            StringComparison.Ordinal);
        Assert.Equal(
            1,
            CountOccurrences(
                Shaders.TextShader,
                "texelBounds.zw) / selectedSize"));
        Assert.Equal(
            2,
            CountOccurrences(
                Shaders.TextShader,
                "clamp(atlasCoord "));
        Assert.Contains("text_glyph_color_with_mask_alpha(input.color, texCoord, input.texelBounds",
            Shaders.TextShader, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(Shaders.TextShader, "fn text_glyph_color_with_mask_alpha\\("));
    }

    [Fact]
    public void TextAndPaintShareCertifiedPhysicalCoverageAddress()
    {
        string common = ShaderResource.Load(typeof(Shaders), "TextGlyphGeometryCommon.wgsl");
        Assert.Contains("uniforms.pad0 == -1.0 && useMvp == 0.0", common, StringComparison.Ordinal);
        Assert.Contains("(fragmentPosition - physicalFrame.xy) * (atlasSpan / physicalFrame.zw)",
            common, StringComparison.Ordinal);
        foreach (string source in new[] { Shaders.TextShader, Shaders.HintedGlyphPaintShader })
        {
            Assert.Contains(common, source, StringComparison.Ordinal);
            Assert.Single(Regex.Matches(source, "fn text_glyph_coverage_tex_coord\\("));
            Assert.Contains("input.position.xy", source, StringComparison.Ordinal);
            Assert.Contains("@interpolate(flat) physicalGlyphFrame", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void HintedPaintSharesOriginalMaterialSamplingAndGlyphCoverage()
    {
        string paint = Shaders.HintedGlyphPaintShader;
        Assert.Same(paint, Shaders.HintedGlyphPaintShader);
        foreach (string resource in new[]
        {
            "RegisteredMaterialCommon.wgsl", "TextGlyphGeometryCommon.wgsl",
            "TextGlyphCoverageCommon.wgsl", "TextureImageSamplingCommon.wgsl",
        })
        {
            string common = ShaderResource.Load(typeof(Shaders), resource);
            Assert.Contains(common, paint, StringComparison.Ordinal);
            string original = resource.StartsWith("Registered", StringComparison.Ordinal)
                ? Shaders.VectorShader
                : resource.StartsWith("Texture", StringComparison.Ordinal)
                    ? Shaders.TextureShader : Shaders.TextShader;
            Assert.Contains(common, original, StringComparison.Ordinal);
        }
        Assert.Single(Regex.Matches(paint, "fn sample_registered_material\\("));
        Assert.Single(Regex.Matches(paint, "fn text_glyph_vertex\\("));
        Assert.Single(Regex.Matches(paint, "fn text_glyph_color_with_mask_alpha\\("));
        Assert.Single(Regex.Matches(paint, "fn sample_image\\("));
        Assert.Contains("@location(8) paintIndex: u32", paint, StringComparison.Ordinal);
        Assert.Contains("@group(0) @binding(3)", paint, StringComparison.Ordinal);
        Assert.Contains("world = paint.textureQuad01.zw", paint, StringComparison.Ordinal);
        Assert.Contains("world = paint.textureQuad23.zw", paint, StringComparison.Ordinal);
        Assert.Contains("(boundedTexture && outsideGlyph)", paint, StringComparison.Ordinal);
        Assert.Contains("paintExtent != vec2<f32>(0.0)", paint, StringComparison.Ordinal);
        Assert.Contains("liveFrame = liveFrame && all(livePaintAxes)", paint, StringComparison.Ordinal);
        Assert.Contains("color.rgb * opacity * coverage * maskAlpha", paint, StringComparison.Ordinal);
        Assert.DoesNotContain("textureStore(", paint, StringComparison.Ordinal);
    }

    [Fact]
    public void VectorShapeBranchesReuseUniformlyEvaluatedDerivatives()
    {
        const string shapeControlStart = "if (sType == 0u && input.strokeThickness <= 0.0)";
        int shapeControlIndex = Shaders.VectorShader.IndexOf(shapeControlStart, StringComparison.Ordinal);
        Assert.True(shapeControlIndex >= 0);

        int vectorMainEndIndex = Shaders.VectorShader.IndexOf(
            "\nfn analytic_solid_box_fs",
            shapeControlIndex,
            StringComparison.Ordinal);
        if (vectorMainEndIndex < 0)
        {
            vectorMainEndIndex = Shaders.VectorShader.IndexOf(
                "\n@fragment",
                shapeControlIndex,
                StringComparison.Ordinal);
        }

        Assert.True(vectorMainEndIndex > shapeControlIndex);

        string shapeControlFlow = Shaders.VectorShader[shapeControlIndex..vectorMainEndIndex];
        Assert.DoesNotContain("dpdx(", shapeControlFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("dpdy(", shapeControlFlow, StringComparison.Ordinal);
        Assert.DoesNotContain("fwidth(", shapeControlFlow, StringComparison.Ordinal);
        Assert.Contains(
            "length(vec2<f32>(atlasCoordDx.x, atlasCoordDy.x))",
            shapeControlFlow,
            StringComparison.Ordinal);
        Assert.Contains(
            "abs(dot(dotGradient, atlasCoordDx))",
            shapeControlFlow,
            StringComparison.Ordinal);
        Assert.Contains(
            "abs(dot(dotGradient, atlasCoordDy))",
            shapeControlFlow,
            StringComparison.Ordinal);
    }

    [Fact]
    public void EveryShaderSourceIsEmbeddedAndDocumentsItsCostModel()
    {
        DirectoryInfo root = FindRepositoryRoot();
        var projects = new (string Project, Type Anchor)[]
        {
            ("ProGPU.Backend", typeof(Shaders)),
            ("ProGPU.Browser", typeof(BrowserSmokeScene)),
            ("ProGPU.Compute", typeof(ComputeShaders)),
            ("ProGPU.DirectX", typeof(ProGpuDirectXSciChartRenderContext2D)),
            ("ProGPU.Media.Editing", typeof(ProGPU.Media.Editing.MediaComputeShaders)),
            ("ProGPU.Native", typeof(Shaders)),
            ("ProGPU.Samples", typeof(ShaderToyPlaygroundPageGrid)),
            ("ProGPU.Scene", typeof(Compositor)),
            ("ProGPU.Vector", typeof(GpuHitTestEngine))
        };

        foreach ((string project, Type anchor) in projects)
        {
            string shaderDirectory = Path.Combine(root.FullName, "src", project, "Shaders");
            string[] files = Directory.GetFiles(shaderDirectory)
                .Where(IsShaderFile)
                .OrderBy(static path => path, StringComparer.Ordinal)
                .ToArray();
            Assert.NotEmpty(files);

            string assemblyName = anchor.Assembly.GetName().Name!;
            string[] embeddedNames = anchor.Assembly.GetManifestResourceNames();
            foreach (string file in files)
            {
                string fileName = Path.GetFileName(file);
                string logicalName = $"{assemblyName}.Shaders.{fileName}";
                Assert.Contains(logicalName, embeddedNames);

                string source = ShaderResource.Load(anchor, fileName);
                Assert.Contains("// Algorithm:", source, StringComparison.Ordinal);
                Assert.Contains("// Time complexity:", source, StringComparison.Ordinal);
                Assert.Contains("// Space complexity:", source, StringComparison.Ordinal);
                Assert.Equal(
                    File.ReadAllText(file).Replace("\r\n", "\n", StringComparison.Ordinal),
                    source.Replace("\r\n", "\n", StringComparison.Ordinal));
            }
        }
    }

    [Fact]
    public void ProductionStageModulesAreNotEmbeddedInCSharpLiterals()
    {
        DirectoryInfo root = FindRepositoryRoot();
        string sourceRoot = Path.Combine(root.FullName, "src");

        foreach (string file in Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            string relativePath = Path.GetRelativePath(root.FullName, file).Replace('\\', '/');
            if (relativePath.Contains("/ProGPU.Tests/", StringComparison.Ordinal) ||
                relativePath.Contains("/ProGPU.Tests.Headless/", StringComparison.Ordinal) ||
                relativePath.Contains("/obj/", StringComparison.Ordinal) ||
                relativePath.Contains("/bin/", StringComparison.Ordinal) ||
                relativePath.EndsWith("/ProGpuDirectXHlslTranslator.cs", StringComparison.Ordinal) ||
                relativePath.EndsWith("/ProGpuDirectXBytecodeTranslator.cs", StringComparison.Ordinal))
            {
                continue;
            }

            string source = File.ReadAllText(file);
            Assert.DoesNotContain("@vertex", source, StringComparison.Ordinal);
            Assert.DoesNotContain("@fragment", source, StringComparison.Ordinal);
            Assert.DoesNotContain("@compute", source, StringComparison.Ordinal);

            MatchCollection literals = Regex.Matches(
                source,
                "(?s)@\"(?<verbatim>(?:\"\"|[^\"])*)\"|\"\"\"(?<raw>.*?)\"\"\"");
            foreach (Match literal in literals)
            {
                string body = literal.Groups["verbatim"].Success
                    ? literal.Groups["verbatim"].Value
                    : literal.Groups["raw"].Value;
                bool looksLikeShader =
                    body.Contains("@group(", StringComparison.Ordinal) ||
                    body.Contains("void mainImage", StringComparison.Ordinal) ||
                    (body.Contains("fn ", StringComparison.Ordinal) &&
                     (body.Contains("vec2<", StringComparison.Ordinal) ||
                      body.Contains("vec3<", StringComparison.Ordinal) ||
                      body.Contains("vec4<", StringComparison.Ordinal) ||
                      body.Contains("texture_", StringComparison.Ordinal)));
                Assert.False(
                    looksLikeShader,
                    $"Production shader source must be an embedded resource, not a C# literal: {relativePath}");
            }
        }
    }

    [Fact]
    public void DirectXSciChartResourcesTrackNativeBindingMap()
    {
        Assembly assembly = typeof(ProGpuDirectXSciChartRenderContext2D).Assembly;
        Type bindingMap = assembly.GetType("ProGPU.DirectX.ProGpuDirectXNativeBindingMap", throwOnError: true)!;
        string texture = ShaderResource.Load(typeof(ProGpuDirectXSciChartRenderContext2D), "TexturePixel.wgsl");
        string heatmap = ShaderResource.Load(typeof(ProGpuDirectXSciChartRenderContext2D), "ShapedHeatmapPixel.wgsl");

        uint constantBuffer0 = InvokeBinding(bindingMap, "GetConstantBufferBinding", DxShaderStage.Pixel, 0);
        uint shaderResource0 = InvokeBinding(bindingMap, "GetShaderResourceBinding", DxShaderStage.Pixel, 0);
        uint shaderResource1 = InvokeBinding(bindingMap, "GetShaderResourceBinding", DxShaderStage.Pixel, 1);
        uint sampler0 = InvokeBinding(bindingMap, "GetSamplerBinding", DxShaderStage.Pixel, 0);

        Assert.Contains($"@binding({shaderResource0})", texture, StringComparison.Ordinal);
        Assert.Contains($"@binding({sampler0})", texture, StringComparison.Ordinal);
        Assert.Contains($"@binding({constantBuffer0})", heatmap, StringComparison.Ordinal);
        Assert.Contains($"@binding({shaderResource0})", heatmap, StringComparison.Ordinal);
        Assert.Contains($"@binding({shaderResource1})", heatmap, StringComparison.Ordinal);
        Assert.Contains($"@binding({sampler0})", heatmap, StringComparison.Ordinal);
    }

    private static uint InvokeBinding(Type bindingMap, string methodName, DxShaderStage stage, uint slot)
    {
        MethodInfo method = bindingMap.GetMethod(
            methodName,
            BindingFlags.Public | BindingFlags.Static)
            ?? throw new MissingMethodException(bindingMap.FullName, methodName);
        return (uint)method.Invoke(null, new object[] { stage, slot })!;
    }

    private static bool IsShaderFile(string path)
    {
        string extension = Path.GetExtension(path);
        return extension is ".wgsl" or ".glsl" or ".hlsl";
    }

    private static int CountOccurrences(string source, string value)
    {
        int count = 0;
        int offset = 0;
        while ((offset = source.IndexOf(value, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset += value.Length;
        }

        return count;
    }

    private static DirectoryInfo FindRepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Directory.Build.props")) &&
                Directory.Exists(Path.Combine(directory.FullName, "src", "ProGPU.Backend")))
            {
                return directory;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the ProGPU repository root.");
    }
}
