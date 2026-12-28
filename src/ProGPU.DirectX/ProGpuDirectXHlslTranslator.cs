using System.Text;
using System.Text.RegularExpressions;

namespace ProGPU.DirectX;

internal static class ProGpuDirectXHlslTranslator
{
    private static readonly Regex s_structRegex = new(
        @"\bstruct\s+(?<name>[A-Za-z_]\w*)\s*\{(?<body>.*?)\}\s*;",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex s_fieldRegex = new(
        @"(?:(?<interp>nointerpolation|noperspective|linear|centroid|sample)\s+)*\b(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*(?<semantic>[A-Za-z_]\w*))?\s*;",
        RegexOptions.Compiled);

    private static readonly Regex s_cbufferRegex = new(
        @"\bcbuffer\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*b(?<slot>\d+)\s*\))?\s*\{(?<body>.*?)\}\s*;",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.IgnoreCase);

    private static readonly Regex s_cbufferFieldRegex = new(
        @"\b(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*;",
        RegexOptions.Compiled);

    private static readonly Regex s_groupsharedRegex = new(
        @"\bgroupshared\s+(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)(?:\s*\[\s*(?<count>\d+)\s*\])?\s*;",
        RegexOptions.Compiled);

    private static readonly Regex s_texture1DResourceRegex = new(
        @"\bTexture1D(?:\s*<\s*(?<type>[A-Za-z_]\w*)\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_texture2DResourceRegex = new(
        @"\bTexture2D(?:\s*<\s*(?<type>[A-Za-z_]\w*)\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_texture2DArrayResourceRegex = new(
        @"\bTexture2DArray(?:\s*<\s*(?<type>[A-Za-z_]\w*)\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_texture2DMSResourceRegex = new(
        @"\bTexture2DMS(?:\s*<\s*(?<type>[A-Za-z_]\w*)(?:\s*,\s*\d+)?\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_textureCubeResourceRegex = new(
        @"\bTextureCube(?:\s*<\s*(?<type>[A-Za-z_]\w*)\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_textureCubeArrayResourceRegex = new(
        @"\bTextureCubeArray(?:\s*<\s*(?<type>[A-Za-z_]\w*)\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_texture3DResourceRegex = new(
        @"\bTexture3D(?:\s*<\s*(?<type>[A-Za-z_]\w*)\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_structuredBufferResourceRegex = new(
        @"\bStructuredBuffer\s*<\s*(?<type>[A-Za-z_]\w*)\s*>\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_typedBufferResourceRegex = new(
        @"\bBuffer\s*<\s*(?<type>[A-Za-z_]\w*)\s*>\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_rwStructuredBufferResourceRegex = new(
        @"\bRWStructuredBuffer\s*<\s*(?<type>[A-Za-z_]\w*)\s*>\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*u(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_rwTypedBufferResourceRegex = new(
        @"\bRWBuffer\s*<\s*(?<type>[A-Za-z_]\w*)\s*>\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*u(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_rwTexture2DResourceRegex = new(
        @"\bRWTexture2D(?:\s*<\s*(?<type>[A-Za-z_]\w*)\s*>)?\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*u(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_byteAddressBufferResourceRegex = new(
        @"\bByteAddressBuffer\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*t(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_rwByteAddressBufferResourceRegex = new(
        @"\bRWByteAddressBuffer\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*u(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_samplerStateResourceRegex = new(
        @"\bSamplerState\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*s(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_samplerComparisonStateResourceRegex = new(
        @"\bSamplerComparisonState\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*register\s*\(\s*s(?<slot>\d+)\s*\))?\s*;",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_textureMethodCallStartRegex = new(
        @"(?<texture>[A-Za-z_]\w*)\.(?<method>SampleCmpLevelZero|SampleCmp|SampleLevel|SampleBias|SampleGrad|Sample|Load)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex s_byteAddressBufferMethodCallStartRegex = new(
        @"(?<buffer>[A-Za-z_]\w*)\.(?<method>Load4|Load3|Load2|Load)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex s_byteAddressBufferStoreStatementRegex = new(
        @"^(?<buffer>[A-Za-z_]\w*)\.(?<method>Store4|Store3|Store2|Store)\s*\((?<arguments>.*)\)$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex s_byteAddressBufferInterlockedStatementRegex = new(
        @"^(?<buffer>[A-Za-z_]\w*)\.(?<method>Interlocked(?:Add|And|Or|Xor|Min|Max|Exchange|CompareExchange))\s*\((?<arguments>.*)\)$",
        RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex s_hlslIntrinsicCallStartRegex = new(
        @"(?<!\.)\b(?<name>abs|acos|all|any|asfloat|asin|asint|asuint|atan|atan2|ceil|clamp|cos|countbits|cross|ddx|ddy|degrees|determinant|distance|dot|exp|exp2|firstbithigh|firstbitlow|floor|frac|fwidth|isinf|isnan|length|lerp|log|log2|mad|max|min|mul|normalize|pow|radians|rcp|reflect|refract|reversebits|round|rsqrt|saturate|sign|sin|smoothstep|sqrt|step|tan|transpose|trunc)\s*\(",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex s_unsupportedRegex = new(
        @"\b(tbuffer|Texture(?!(?:1D|2D|2DArray|2DMS|Cube|CubeArray|3D)\b)\w*|Sampler(?!(?:State|ComparisonState)\b)\w*|RWTexture(?!(?:2D)\b)\w*)\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool TryTranslate(DxShaderDescriptor descriptor, out string wgsl)
    {
        wgsl = string.Empty;
        if (descriptor.SourceKind != DxShaderSourceKind.HlslText ||
            string.IsNullOrWhiteSpace(descriptor.Source) ||
            string.IsNullOrWhiteSpace(descriptor.EntryPoint))
        {
            return false;
        }

        var source = PreprocessHlsl(StripComments(descriptor.Source));
        if (s_unsupportedRegex.IsMatch(source))
        {
            return false;
        }

        try
        {
            var constantBuffers = ParseConstantBuffers(source);
            var structs = ParseStructs(source);
            var shaderResources = ParseShaderResources(source, structs);
            var groupsharedVars = ParseGroupSharedVariables(source, structs);
            if (!TryParseFunction(source, descriptor.EntryPoint!, out var function))
            {
                return false;
            }

            var helperFunctions = ParseHelperFunctions(source, descriptor.EntryPoint!, structs);
            var layoutMode = descriptor.BindingLayoutMode ?? DxBindingLayoutMode.Flat512;
            wgsl = descriptor.Stage switch
            {
                DxShaderStage.Vertex => TranslateVertexShader(descriptor.Stage, layoutMode, constantBuffers, shaderResources, structs, groupsharedVars, helperFunctions, function),
                DxShaderStage.Pixel => TranslatePixelShader(descriptor.Stage, layoutMode, constantBuffers, shaderResources, structs, groupsharedVars, helperFunctions, function),
                DxShaderStage.Compute => TranslateComputeShader(descriptor.Stage, layoutMode, constantBuffers, shaderResources, structs, groupsharedVars, helperFunctions, function),
                _ => string.Empty
            };

            return !string.IsNullOrWhiteSpace(wgsl);
        }
        catch (NotSupportedException)
        {
            wgsl = string.Empty;
            return false;
        }
    }

    private static string TranslateVertexShader(
        DxShaderStage stage,
        DxBindingLayoutMode layoutMode,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, HlslStruct> structs,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        HlslFunction function)
    {
        var builder = new StringBuilder();
        AppendConstantBuffers(builder, stage, layoutMode, constantBuffers);
        AppendStructs(builder, structs);
        AppendShaderResources(builder, stage, layoutMode, shaderResources, structs);
        AppendHelperFunctions(builder, constantBuffers, shaderResources, structs, groupsharedVars, helperFunctions, allowDiscard: false);
        builder.Append("@vertex\n");
        builder
            .Append("fn ")
            .Append(function.Name)
            .Append('(')
            .Append(TranslateParameters(function.Parameters, structs))
            .Append(") -> ");

        if (structs.ContainsKey(function.ReturnType))
        {
            builder.Append(function.ReturnType);
        }
        else if (IsSystemSemantic(function.ReturnSemantic, "SV_Position"))
        {
            builder.Append("@builtin(position) ").Append(MapType(function.ReturnType));
        }
        else
        {
            throw new NotSupportedException("Vertex HLSL translation requires a struct return or SV_Position return semantic.");
        }

        AppendTranslatedBody(
            builder,
            function,
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            allowReturnValue: true,
            allowDiscard: false);
        return builder.ToString();
    }

    private static string TranslatePixelShader(
        DxShaderStage stage,
        DxBindingLayoutMode layoutMode,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, HlslStruct> structs,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        HlslFunction function)
    {
        var builder = new StringBuilder();
        AppendConstantBuffers(builder, stage, layoutMode, constantBuffers);
        AppendStructs(builder, structs);
        AppendShaderResources(builder, stage, layoutMode, shaderResources, structs);
        AppendHelperFunctions(builder, constantBuffers, shaderResources, structs, groupsharedVars, helperFunctions, allowDiscard: true);
        builder.Append("@fragment\n");
        builder
            .Append("fn ")
            .Append(function.Name)
            .Append('(')
            .Append(TranslateParameters(function.Parameters, structs))
            .Append(") -> ");

        if (structs.ContainsKey(function.ReturnType))
        {
            builder.Append(function.ReturnType);
        }
        else if (IsSystemSemantic(function.ReturnSemantic, "SV_Target"))
        {
            builder.Append("@location(").Append(GetSemanticIndex(function.ReturnSemantic)).Append(") ").Append(MapType(function.ReturnType));
        }
        else
        {
            throw new NotSupportedException("Pixel HLSL translation requires a struct return or SV_Target return semantic.");
        }

        AppendTranslatedBody(
            builder,
            function,
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            allowReturnValue: true,
            allowDiscard: true);
        return builder.ToString();
    }

    private static string TranslateComputeShader(
        DxShaderStage stage,
        DxBindingLayoutMode layoutMode,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, HlslStruct> structs,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        HlslFunction function)
    {
        if (!string.Equals(function.ReturnType, "void", StringComparison.Ordinal))
        {
            throw new NotSupportedException("Compute HLSL translation requires a void return.");
        }

        var (x, y, z) = function.NumThreads ?? (1u, 1u, 1u);
        var builder = new StringBuilder();
        AppendConstantBuffers(builder, stage, layoutMode, constantBuffers);
        AppendStructs(builder, structs);
        AppendShaderResources(builder, stage, layoutMode, shaderResources, structs);
        AppendGroupSharedVariables(builder, groupsharedVars);
        AppendHelperFunctions(builder, constantBuffers, shaderResources, structs, groupsharedVars, helperFunctions, allowDiscard: false);
        builder
            .Append("@compute @workgroup_size(")
            .Append(x)
            .Append(", ")
            .Append(y)
            .Append(", ")
            .Append(z)
            .Append(")\nfn ")
            .Append(function.Name)
            .Append('(')
            .Append(TranslateParameters(function.Parameters, new Dictionary<string, HlslStruct>()))
            .Append(')');

        AppendTranslatedBody(
            builder,
            function,
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            allowReturnValue: false,
            allowDiscard: false);
        return builder.ToString();
    }

    private static void AppendConstantBuffers(
        StringBuilder builder,
        DxShaderStage stage,
        DxBindingLayoutMode layoutMode,
        IReadOnlyList<HlslConstantBuffer> constantBuffers)
    {
        for (var constantBufferIndex = 0; constantBufferIndex < constantBuffers.Count; constantBufferIndex++)
        {
            var constantBuffer = constantBuffers[constantBufferIndex];
            builder.Append("struct ").Append(constantBuffer.Name).Append(" {\n");
            if (constantBuffer.UsesPackedRegisterLayout)
            {
                for (var registerIndex = 0u; registerIndex < constantBuffer.RegisterCount; registerIndex++)
                {
                    builder
                        .Append("    _r")
                        .Append(registerIndex)
                        .Append(": vec4<u32>,\n");
                }
            }
            else
            {
                for (var fieldIndex = 0; fieldIndex < constantBuffer.Fields.Count; fieldIndex++)
                {
                    var field = constantBuffer.Fields[fieldIndex];
                    builder
                        .Append("    ")
                        .Append(field.Name)
                        .Append(": ")
                        .Append(MapType(field.Type))
                        .Append(",\n");
                }
            }

            builder
                .Append("}\n")
                .Append("@group(0) @binding(")
                .Append(ProGpuDirectXNativeBindingMap.GetConstantBufferBindingForLayout(stage, constantBuffer.Register, layoutMode))
                .Append(") var<uniform> ")
                .Append(constantBuffer.VariableName)
                .Append(": ")
                .Append(constantBuffer.Name)
                .Append(";\n\n");
        }
    }

    private static void AppendShaderResources(
        StringBuilder builder,
        DxShaderStage stage,
        DxBindingLayoutMode layoutMode,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, HlslStruct> structs)
    {
        for (var resourceIndex = 0; resourceIndex < shaderResources.Count; resourceIndex++)
        {
            var resource = shaderResources[resourceIndex];
            var sampleScalar = GetTextureSampleScalarWgslType(resource.ElementType);
            switch (resource.Kind)
            {
                case HlslShaderResourceKind.Texture1D:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(": texture_1d<")
                        .Append(sampleScalar)
                        .Append(">;\n");
                    break;
                case HlslShaderResourceKind.Texture2D:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(resource.UsesComparisonSampling ? ": texture_depth_2d;\n" : $": texture_2d<{sampleScalar}>;\n");
                    break;
                case HlslShaderResourceKind.Texture2DArray:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(resource.UsesComparisonSampling ? ": texture_depth_2d_array;\n" : $": texture_2d_array<{sampleScalar}>;\n");
                    break;
                case HlslShaderResourceKind.Texture2DMS:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(": texture_multisampled_2d<")
                        .Append(sampleScalar)
                        .Append(">;\n");
                    break;
                case HlslShaderResourceKind.TextureCube:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(resource.UsesComparisonSampling ? ": texture_depth_cube;\n" : $": texture_cube<{sampleScalar}>;\n");
                    break;
                case HlslShaderResourceKind.TextureCubeArray:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(resource.UsesComparisonSampling ? ": texture_depth_cube_array;\n" : $": texture_cube_array<{sampleScalar}>;\n");
                    break;
                case HlslShaderResourceKind.Texture3D:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(": texture_3d<")
                        .Append(sampleScalar)
                        .Append(">;\n");
                    break;
                case HlslShaderResourceKind.StructuredBuffer:
                case HlslShaderResourceKind.Buffer:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var<storage, read> ")
                        .Append(resource.Name)
                        .Append(": array<")
                        .Append(MapResourceElementType(resource.ElementType!, structs))
                        .Append(">;\n");
                    break;
                case HlslShaderResourceKind.ByteAddressBuffer:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetShaderResourceBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var<storage, read> ")
                        .Append(resource.Name)
                        .Append(": array<u32>;\n");
                    break;
                case HlslShaderResourceKind.RWStructuredBuffer:
                case HlslShaderResourceKind.RWBuffer:
                    if (stage is not (DxShaderStage.Compute or DxShaderStage.Pixel))
                    {
                        throw new NotSupportedException($"HLSL {resource.Kind} resources are supported for compute and pixel shaders.");
                    }

                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetNativeBinding(
                            stage,
                            ProGpuDirectXBindingKind.UnorderedAccessView,
                            resource.Register,
                            layoutMode))
                        .Append(") var<storage, read_write> ")
                        .Append(resource.Name)
                        .Append(": array<")
                        .Append(MapResourceElementType(resource.ElementType!, structs))
                        .Append(">;\n");
                    break;
                case HlslShaderResourceKind.RWTexture2D:
                    if (stage is not (DxShaderStage.Compute or DxShaderStage.Pixel))
                    {
                        throw new NotSupportedException($"HLSL {resource.Kind} resources are supported for compute and pixel shaders.");
                    }

                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetNativeBinding(
                            stage,
                            ProGpuDirectXBindingKind.UnorderedAccessView,
                            resource.Register,
                            layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(": texture_storage_2d<")
                        .Append(MapStorageTextureFormat(resource.ElementType!))
                        .Append(resource.UsesStorageTextureRead ? ", read_write>;\n" : ", write>;\n");
                    break;
                case HlslShaderResourceKind.RWByteAddressBuffer:
                    if (stage is not (DxShaderStage.Compute or DxShaderStage.Pixel))
                    {
                        throw new NotSupportedException($"HLSL {resource.Kind} resources are supported for compute and pixel shaders.");
                    }

                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetNativeBinding(
                            stage,
                            ProGpuDirectXBindingKind.UnorderedAccessView,
                            resource.Register,
                            layoutMode))
                        .Append(") var<storage, read_write> ")
                        .Append(resource.Name)
                        .Append(": array<atomic<u32>>;\n");
                    break;
                case HlslShaderResourceKind.SamplerState:
                case HlslShaderResourceKind.SamplerComparisonState:
                    builder
                        .Append("@group(0) @binding(")
                        .Append(ProGpuDirectXNativeBindingMap.GetSamplerBindingForLayout(stage, resource.Register, layoutMode))
                        .Append(") var ")
                        .Append(resource.Name)
                        .Append(resource.Kind == HlslShaderResourceKind.SamplerComparisonState
                            ? ": sampler_comparison;\n"
                            : ": sampler;\n");
                    break;
                default:
                    throw new NotSupportedException($"Unsupported HLSL shader resource '{resource.Kind}'.");
            }
        }

        if (shaderResources.Count > 0)
        {
            builder.Append('\n');
        }
    }

    private static void AppendGroupSharedVariables(
        StringBuilder builder,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars)
    {
        if (groupsharedVars.Count == 0)
        {
            return;
        }

        for (var i = 0; i < groupsharedVars.Count; i++)
        {
            var variable = groupsharedVars[i];
            var wgslElemType = variable.IsAtomic
                ? (variable.Type is "int" ? "atomic<i32>" : "atomic<u32>")
                : MapTypeOrIdentifier(variable.Type);
            builder.Append("var<workgroup> ").Append(variable.Name).Append(": ");
            if (variable.ArrayCount.HasValue)
            {
                builder.Append("array<").Append(wgslElemType).Append(", ").Append(variable.ArrayCount.Value).Append(">;\n");
            }
            else
            {
                builder.Append(wgslElemType).Append(";\n");
            }
        }

        builder.Append('\n');
    }

    private static void AppendHelperFunctions(
        StringBuilder builder,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, HlslStruct> structs,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        bool allowDiscard)
    {
        for (var i = 0; i < helperFunctions.Count; i++)
        {
            var helper = helperFunctions[i];
            builder.Append("fn ").Append(helper.Name).Append('(');
            for (var p = 0; p < helper.Parameters.Count; p++)
            {
                if (p != 0)
                {
                    builder.Append(", ");
                }

                var param = helper.Parameters[p];
                var wgslType = MapTypeOrIdentifier(param.Type);
                builder.Append(param.Name).Append(": ");
                if (param.Modifier is "out" or "inout")
                {
                    builder.Append("ptr<function, ").Append(wgslType).Append('>');
                }
                else
                {
                    builder.Append(wgslType);
                }
            }

            builder.Append(')');
            var isVoid = string.Equals(helper.ReturnType, "void", StringComparison.Ordinal);
            if (!isVoid)
            {
                builder.Append(" -> ").Append(MapTypeOrIdentifier(helper.ReturnType));
            }

            AppendTranslatedBody(
                builder,
                helper,
                constantBuffers,
                shaderResources,
                groupsharedVars,
                helperFunctions,
                allowReturnValue: !isVoid,
                allowDiscard: allowDiscard);
            builder.Append('\n');
        }
    }

    private static void AppendStructs(StringBuilder builder, IReadOnlyDictionary<string, HlslStruct> structs)
    {
        foreach (var hlslStruct in structs.Values)
        {
            var semanticLocations = CreateUserSemanticLocationMap(hlslStruct.Fields);
            builder.Append("struct ").Append(hlslStruct.Name).Append(" {\n");
            foreach (var field in hlslStruct.Fields)
            {
                builder.Append("    ");
                if (!string.IsNullOrWhiteSpace(field.Semantic))
                {
                    builder
                        .Append(GetFieldAttribute(field.Semantic, semanticLocations))
                        .Append(' ');
                    var interpAttr = GetInterpolationAttribute(field.InterpolationModifier, field.Type, field.Semantic);
                    if (!string.IsNullOrEmpty(interpAttr))
                    {
                        builder.Append(interpAttr).Append(' ');
                    }
                }

                builder
                    .Append(field.Name)
                    .Append(": ")
                    .Append(MapTypeOrIdentifier(field.Type))
                    .Append(",\n");
            }

            builder.Append("}\n\n");
        }
    }

    private static string GetInterpolationAttribute(string? modifier, string hlslType, string? semantic)
    {
        if (string.IsNullOrWhiteSpace(semantic) || IsBuiltinSemantic(semantic))
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(modifier))
        {
            var m = modifier.Trim().ToLowerInvariant();
            if (m.Contains("nointerpolation", StringComparison.Ordinal))
            {
                return "@interpolate(flat)";
            }

            if (m.Contains("noperspective", StringComparison.Ordinal))
            {
                if (m.Contains("centroid", StringComparison.Ordinal))
                {
                    return "@interpolate(linear, centroid)";
                }

                if (m.Contains("sample", StringComparison.Ordinal))
                {
                    return "@interpolate(linear, sample)";
                }

                return "@interpolate(linear)";
            }

            if (m.Contains("centroid", StringComparison.Ordinal))
            {
                return "@interpolate(perspective, centroid)";
            }

            if (m.Contains("sample", StringComparison.Ordinal))
            {
                return "@interpolate(perspective, sample)";
            }
        }

        return string.Empty;
    }

    private static string TranslateParameters(
        IReadOnlyList<HlslParameter> parameters,
        IReadOnlyDictionary<string, HlslStruct> structs)
    {
        var semanticLocations = CreateParameterSemanticLocationMap(parameters);
        var builder = new StringBuilder();
        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            if (parameterIndex != 0)
            {
                builder.Append(", ");
            }

            var parameter = parameters[parameterIndex];
            if (structs.ContainsKey(parameter.Type))
            {
                builder.Append(parameter.Name).Append(": ").Append(parameter.Type);
                continue;
            }

            if (!string.IsNullOrWhiteSpace(parameter.Semantic))
            {
                builder.Append(GetParameterAttribute(parameter.Semantic, semanticLocations)).Append(' ');
                var interpAttr = GetInterpolationAttribute(parameter.InterpolationModifier, parameter.Type, parameter.Semantic);
                if (!string.IsNullOrEmpty(interpAttr))
                {
                    builder.Append(interpAttr).Append(' ');
                }
            }

            builder
                .Append(parameter.Name)
                .Append(": ")
                .Append(MapType(parameter.Type));
        }

        return builder.ToString();
    }

    private static void AppendTranslatedBody(
        StringBuilder builder,
        HlslFunction function,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        bool allowReturnValue,
        bool allowDiscard)
    {
        var localTypes = new Dictionary<string, string>(StringComparer.Ordinal);
        var outParams = new HashSet<string>(StringComparer.Ordinal);
        for (var parameterIndex = 0; parameterIndex < function.Parameters.Count; parameterIndex++)
        {
            var parameter = function.Parameters[parameterIndex];
            localTypes[parameter.Name] = parameter.Type;
            if (parameter.Modifier is "out" or "inout")
            {
                outParams.Add(parameter.Name);
            }
        }

        for (var i = 0; i < groupsharedVars.Count; i++)
        {
            localTypes[groupsharedVars[i].Name] = groupsharedVars[i].Type;
        }

        builder.Append(" {\n");
        AppendTranslatedStatements(
            builder,
            function.Body,
            indent: "    ",
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            localTypes,
            outParams,
            allowReturnValue,
            allowDiscard,
            inSwitchCase: false);
        builder.Append("}\n");
    }

    private static void AppendTranslatedStatements(
        StringBuilder builder,
        string blockText,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard,
        bool inSwitchCase)
    {
        var pos = 0;
        var len = blockText.Length;
        while (pos < len)
        {
            SkipWhitespace(blockText, ref pos);
            if (pos >= len)
            {
                break;
            }

            if (blockText[pos] == ';')
            {
                pos++;
                continue;
            }

            if (blockText[pos] == '{')
            {
                var closeBrace = FindMatchingBrace(blockText, pos);
                if (closeBrace < 0)
                {
                    throw new NotSupportedException("HLSL block is missing a closing brace.");
                }

                builder.Append(indent).Append("{\n");
                AppendTranslatedStatements(
                    builder,
                    blockText[(pos + 1)..closeBrace],
                    indent + "    ",
                    constantBuffers,
                    shaderResources,
                    groupsharedVars,
                    helperFunctions,
                    localTypes,
                    outParams,
                    allowReturnValue,
                    allowDiscard,
                    inSwitchCase: false);
                builder.Append(indent).Append("}\n");
                pos = closeBrace + 1;
                continue;
            }

            if (MatchesKeywordAt(blockText, pos, "if"))
            {
                pos = TranslateIfChain(
                    builder,
                    blockText,
                    pos,
                    indent,
                    constantBuffers,
                    shaderResources,
                    groupsharedVars,
                    helperFunctions,
                    localTypes,
                    outParams,
                    allowReturnValue,
                    allowDiscard);
                continue;
            }

            if (MatchesKeywordAt(blockText, pos, "for"))
            {
                pos = TranslateForLoop(
                    builder,
                    blockText,
                    pos,
                    indent,
                    constantBuffers,
                    shaderResources,
                    groupsharedVars,
                    helperFunctions,
                    localTypes,
                    outParams,
                    allowReturnValue,
                    allowDiscard);
                continue;
            }

            if (MatchesKeywordAt(blockText, pos, "while"))
            {
                pos = TranslateWhileLoop(
                    builder,
                    blockText,
                    pos,
                    indent,
                    constantBuffers,
                    shaderResources,
                    groupsharedVars,
                    helperFunctions,
                    localTypes,
                    outParams,
                    allowReturnValue,
                    allowDiscard);
                continue;
            }

            if (MatchesKeywordAt(blockText, pos, "do"))
            {
                pos = TranslateDoWhileLoop(
                    builder,
                    blockText,
                    pos,
                    indent,
                    constantBuffers,
                    shaderResources,
                    groupsharedVars,
                    helperFunctions,
                    localTypes,
                    outParams,
                    allowReturnValue,
                    allowDiscard);
                continue;
            }

            if (MatchesKeywordAt(blockText, pos, "switch"))
            {
                pos = TranslateSwitchStatement(
                    builder,
                    blockText,
                    pos,
                    indent,
                    constantBuffers,
                    shaderResources,
                    groupsharedVars,
                    helperFunctions,
                    localTypes,
                    outParams,
                    allowReturnValue,
                    allowDiscard);
                continue;
            }

            var semi = FindTopLevelSemicolon(blockText, pos);
            string statement;
            if (semi < 0)
            {
                statement = blockText[pos..].Trim();
                pos = len;
            }
            else
            {
                statement = blockText[pos..semi].Trim();
                pos = semi + 1;
            }

            if (statement.Length == 0)
            {
                continue;
            }

            TranslateSimpleStatement(
                builder,
                statement,
                indent,
                constantBuffers,
                shaderResources,
                groupsharedVars,
                helperFunctions,
                localTypes,
                outParams,
                allowReturnValue,
                allowDiscard,
                inSwitchCase);
        }
    }

    private static int TranslateIfChain(
        StringBuilder builder,
        string text,
        int pos,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard)
    {
        pos += 2; // "if"
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length || text[pos] != '(')
        {
            throw new NotSupportedException("HLSL if statement requires parenthesized condition.");
        }

        var closeParen = FindMatchingParen(text, pos);
        if (closeParen < 0)
        {
            throw new NotSupportedException("HLSL if condition is missing closing parenthesis.");
        }

        var condition = TranslateExpressionWithContext(
            text[(pos + 1)..closeParen].Trim(),
            constantBuffers,
            shaderResources,
            helperFunctions,
            localTypes,
            outParams);
        pos = closeParen + 1;
        builder.Append(indent).Append("if (").Append(condition).Append(") {\n");
        pos = TranslateBranchBody(
            builder,
            text,
            pos,
            indent + "    ",
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            localTypes,
            outParams,
            allowReturnValue,
            allowDiscard);
        builder.Append(indent).Append("}");

        while (true)
        {
            var save = pos;
            SkipWhitespace(text, ref pos);
            if (!MatchesKeywordAt(text, pos, "else"))
            {
                pos = save;
                break;
            }

            pos += 4;
            SkipWhitespace(text, ref pos);
            if (MatchesKeywordAt(text, pos, "if"))
            {
                pos += 2;
                SkipWhitespace(text, ref pos);
                if (pos >= text.Length || text[pos] != '(')
                {
                    throw new NotSupportedException("HLSL else if statement requires parenthesized condition.");
                }

                var elseIfClose = FindMatchingParen(text, pos);
                if (elseIfClose < 0)
                {
                    throw new NotSupportedException("HLSL else if condition is missing closing parenthesis.");
                }

                var elseIfCond = TranslateExpressionWithContext(
                    text[(pos + 1)..elseIfClose].Trim(),
                    constantBuffers,
                    shaderResources,
                    helperFunctions,
                    localTypes,
                    outParams);
                pos = elseIfClose + 1;
                builder.Append(" else if (").Append(elseIfCond).Append(") {\n");
                pos = TranslateBranchBody(
                    builder,
                    text,
                    pos,
                    indent + "    ",
                    constantBuffers,
                    shaderResources,
                    groupsharedVars,
                    helperFunctions,
                    localTypes,
                    outParams,
                    allowReturnValue,
                    allowDiscard);
                builder.Append(indent).Append("}");
                continue;
            }

            builder.Append(" else {\n");
            pos = TranslateBranchBody(
                builder,
                text,
                pos,
                indent + "    ",
                constantBuffers,
                shaderResources,
                groupsharedVars,
                helperFunctions,
                localTypes,
                outParams,
                allowReturnValue,
                allowDiscard);
            builder.Append(indent).Append("}");
            break;
        }

        builder.Append('\n');
        return pos;
    }

    private static int TranslateForLoop(
        StringBuilder builder,
        string text,
        int pos,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard)
    {
        pos += 3; // "for"
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length || text[pos] != '(')
        {
            throw new NotSupportedException("HLSL for statement requires parenthesized header.");
        }

        var closeParen = FindMatchingParen(text, pos);
        if (closeParen < 0)
        {
            throw new NotSupportedException("HLSL for header is missing closing parenthesis.");
        }

        var header = text[(pos + 1)..closeParen];
        var parts = SplitTopLevelByChar(header, ';');
        if (parts.Count != 3)
        {
            throw new NotSupportedException($"HLSL for header '{header}' must contain init; condition; update.");
        }

        var initPart = TranslateForClause(parts[0].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams);
        var condPart = parts[1].Trim().Length == 0
            ? string.Empty
            : TranslateExpressionWithContext(parts[1].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams);
        var stepPart = TranslateForClause(parts[2].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams);

        pos = closeParen + 1;
        builder.Append(indent).Append("for (").Append(initPart).Append("; ").Append(condPart).Append("; ").Append(stepPart).Append(") {\n");
        pos = TranslateBranchBody(
            builder,
            text,
            pos,
            indent + "    ",
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            localTypes,
            outParams,
            allowReturnValue,
            allowDiscard);
        builder.Append(indent).Append("}\n");
        return pos;
    }

    private static string TranslateForClause(
        string clause,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams)
    {
        if (clause.Length == 0)
        {
            return string.Empty;
        }

        var initDecl = Regex.Match(clause, @"^(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*=\s*(?<right>.+)$", RegexOptions.Singleline);
        if (initDecl.Success)
        {
            var type = initDecl.Groups["type"].Value;
            var name = initDecl.Groups["name"].Value;
            localTypes[name] = type;
            var rhs = TranslateExpressionWithContext(initDecl.Groups["right"].Value.Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams);
            return $"var {name}: {MapTypeOrIdentifier(type)} = {rhs}";
        }

        var incDec = Regex.Match(clause, @"^(?:(?<pre>\+\+|--)\s*(?<lhs1>[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*)|(?<lhs2>[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*)\s*(?<post>\+\+|--))$");
        if (incDec.Success)
        {
            var target = incDec.Groups["lhs1"].Success ? incDec.Groups["lhs1"].Value : incDec.Groups["lhs2"].Value;
            var op = incDec.Groups["pre"].Success ? incDec.Groups["pre"].Value : incDec.Groups["post"].Value;
            return $"{RewriteOutParamTarget(target, outParams)}{op}";
        }

        var compound = Regex.Match(clause, @"^(?<left>[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*)\s*(?<op>\+=|-=|\*=|/=|%=|&=|\|=|\^=|<<=|>>=|=)\s*(?<right>.+)$", RegexOptions.Singleline);
        if (compound.Success)
        {
            var lhs = RewriteOutParamTarget(compound.Groups["left"].Value, outParams);
            var rhs = TranslateExpressionWithContext(compound.Groups["right"].Value.Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams);
            return $"{lhs} {compound.Groups["op"].Value} {rhs}";
        }

        throw new NotSupportedException($"Unsupported HLSL for-loop clause '{clause}'.");
    }

    private static int TranslateWhileLoop(
        StringBuilder builder,
        string text,
        int pos,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard)
    {
        pos += 5; // "while"
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length || text[pos] != '(')
        {
            throw new NotSupportedException("HLSL while statement requires parenthesized condition.");
        }

        var closeParen = FindMatchingParen(text, pos);
        if (closeParen < 0)
        {
            throw new NotSupportedException("HLSL while condition is missing closing parenthesis.");
        }

        var condition = TranslateExpressionWithContext(
            text[(pos + 1)..closeParen].Trim(),
            constantBuffers,
            shaderResources,
            helperFunctions,
            localTypes,
            outParams);
        pos = closeParen + 1;
        builder.Append(indent).Append("while (").Append(condition).Append(") {\n");
        pos = TranslateBranchBody(
            builder,
            text,
            pos,
            indent + "    ",
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            localTypes,
            outParams,
            allowReturnValue,
            allowDiscard);
        builder.Append(indent).Append("}\n");
        return pos;
    }

    private static int TranslateDoWhileLoop(
        StringBuilder builder,
        string text,
        int pos,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard)
    {
        pos += 2; // "do"
        builder.Append(indent).Append("loop {\n");
        pos = TranslateBranchBody(
            builder,
            text,
            pos,
            indent + "    ",
            constantBuffers,
            shaderResources,
            groupsharedVars,
            helperFunctions,
            localTypes,
            outParams,
            allowReturnValue,
            allowDiscard);
        SkipWhitespace(text, ref pos);
        if (!MatchesKeywordAt(text, pos, "while"))
        {
            throw new NotSupportedException("HLSL do-while statement is missing trailing while clause.");
        }

        pos += 5;
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length || text[pos] != '(')
        {
            throw new NotSupportedException("HLSL do-while statement requires parenthesized condition.");
        }

        var closeParen = FindMatchingParen(text, pos);
        if (closeParen < 0)
        {
            throw new NotSupportedException("HLSL do-while condition is missing closing parenthesis.");
        }

        var condition = TranslateExpressionWithContext(
            text[(pos + 1)..closeParen].Trim(),
            constantBuffers,
            shaderResources,
            helperFunctions,
            localTypes,
            outParams);
        pos = closeParen + 1;
        SkipWhitespace(text, ref pos);
        if (pos < text.Length && text[pos] == ';')
        {
            pos++;
        }

        builder.Append(indent).Append("    if (!(").Append(condition).Append(")) { break; }\n");
        builder.Append(indent).Append("}\n");
        return pos;
    }

    private static int TranslateSwitchStatement(
        StringBuilder builder,
        string text,
        int pos,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard)
    {
        pos += 6; // "switch"
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length || text[pos] != '(')
        {
            throw new NotSupportedException("HLSL switch statement requires parenthesized selector.");
        }

        var closeParen = FindMatchingParen(text, pos);
        if (closeParen < 0)
        {
            throw new NotSupportedException("HLSL switch selector is missing closing parenthesis.");
        }

        var selector = TranslateExpressionWithContext(
            text[(pos + 1)..closeParen].Trim(),
            constantBuffers,
            shaderResources,
            helperFunctions,
            localTypes,
            outParams);
        pos = closeParen + 1;
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length || text[pos] != '{')
        {
            throw new NotSupportedException("HLSL switch statement requires a braced body.");
        }

        var closeBrace = FindMatchingBrace(text, pos);
        if (closeBrace < 0)
        {
            throw new NotSupportedException("HLSL switch body is missing closing brace.");
        }

        var switchBody = text[(pos + 1)..closeBrace];
        builder.Append(indent).Append("switch (").Append(selector).Append(") {\n");
        var caseMatches = Regex.Matches(switchBody, @"(?<label>\bcase\s+[^:]+|\bdefault)\s*:");
        var hasDefault = false;
        for (var i = 0; i < caseMatches.Count; i++)
        {
            var labelText = caseMatches[i].Groups["label"].Value.Trim();
            var bodyStart = caseMatches[i].Index + caseMatches[i].Length;
            var bodyEnd = i + 1 < caseMatches.Count ? caseMatches[i + 1].Index : switchBody.Length;
            var caseBody = switchBody[bodyStart..bodyEnd].Trim();

            if (labelText.Equals("default", StringComparison.Ordinal))
            {
                hasDefault = true;
                builder.Append(indent).Append("    default: {\n");
            }
            else
            {
                var caseExpr = TranslateExpressionWithContext(
                    labelText["case".Length..].Trim(),
                    constantBuffers,
                    shaderResources,
                    helperFunctions,
                    localTypes,
                    outParams);
                builder.Append(indent).Append("    case ").Append(caseExpr).Append(": {\n");
            }

            AppendTranslatedStatements(
                builder,
                caseBody,
                indent + "        ",
                constantBuffers,
                shaderResources,
                groupsharedVars,
                helperFunctions,
                localTypes,
                outParams,
                allowReturnValue,
                allowDiscard,
                inSwitchCase: true);
            builder.Append(indent).Append("    }\n");
        }

        if (!hasDefault)
        {
            builder.Append(indent).Append("    default: {}\n");
        }

        builder.Append(indent).Append("}\n");
        return closeBrace + 1;
    }

    private static int TranslateBranchBody(
        StringBuilder builder,
        string text,
        int pos,
        string bodyIndent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard)
    {
        SkipWhitespace(text, ref pos);
        if (pos >= text.Length)
        {
            return pos;
        }

        if (text[pos] == '{')
        {
            var closeBrace = FindMatchingBrace(text, pos);
            if (closeBrace < 0)
            {
                throw new NotSupportedException("HLSL control-flow block is missing closing brace.");
            }

            AppendTranslatedStatements(
                builder,
                text[(pos + 1)..closeBrace],
                bodyIndent,
                constantBuffers,
                shaderResources,
                groupsharedVars,
                helperFunctions,
                localTypes,
                outParams,
                allowReturnValue,
                allowDiscard,
                inSwitchCase: false);
            return closeBrace + 1;
        }

        if (MatchesKeywordAt(text, pos, "if"))
        {
            return TranslateIfChain(builder, text, pos, bodyIndent, constantBuffers, shaderResources, groupsharedVars, helperFunctions, localTypes, outParams, allowReturnValue, allowDiscard);
        }

        if (MatchesKeywordAt(text, pos, "for"))
        {
            return TranslateForLoop(builder, text, pos, bodyIndent, constantBuffers, shaderResources, groupsharedVars, helperFunctions, localTypes, outParams, allowReturnValue, allowDiscard);
        }

        if (MatchesKeywordAt(text, pos, "while"))
        {
            return TranslateWhileLoop(builder, text, pos, bodyIndent, constantBuffers, shaderResources, groupsharedVars, helperFunctions, localTypes, outParams, allowReturnValue, allowDiscard);
        }

        var semi = FindTopLevelSemicolon(text, pos);
        if (semi < 0)
        {
            var single = text[pos..].Trim();
            if (single.Length > 0)
            {
                TranslateSimpleStatement(builder, single, bodyIndent, constantBuffers, shaderResources, groupsharedVars, helperFunctions, localTypes, outParams, allowReturnValue, allowDiscard, inSwitchCase: false);
            }

            return text.Length;
        }

        var stmt = text[pos..semi].Trim();
        if (stmt.Length > 0)
        {
            TranslateSimpleStatement(builder, stmt, bodyIndent, constantBuffers, shaderResources, groupsharedVars, helperFunctions, localTypes, outParams, allowReturnValue, allowDiscard, inSwitchCase: false);
        }

        return semi + 1;
    }

    private static void TranslateSimpleStatement(
        StringBuilder builder,
        string statement,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        bool allowReturnValue,
        bool allowDiscard,
        bool inSwitchCase)
    {
        if (string.Equals(statement, "break", StringComparison.Ordinal))
        {
            if (!inSwitchCase)
            {
                builder.Append(indent).Append("break;\n");
            }

            return;
        }

        if (string.Equals(statement, "continue", StringComparison.Ordinal))
        {
            builder.Append(indent).Append("continue;\n");
            return;
        }

        if (string.Equals(statement, "return", StringComparison.Ordinal))
        {
            builder.Append(indent).Append("return;\n");
            return;
        }

        if (statement.StartsWith("return ", StringComparison.Ordinal))
        {
            if (!allowReturnValue)
            {
                throw new NotSupportedException("Compute shader returns cannot return values.");
            }

            builder
                .Append(indent)
                .Append("return ")
                .Append(TranslateExpressionWithContext(statement["return ".Length..].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars))
                .Append(";\n");
            return;
        }

        if (Regex.IsMatch(statement, @"^GroupMemoryBarrierWithGroupSync\s*\(\s*\)$"))
        {
            builder.Append(indent).Append("workgroupBarrier();\n");
            return;
        }

        if (Regex.IsMatch(statement, @"^(?:AllMemoryBarrierWithGroupSync|DeviceMemoryBarrierWithGroupSync)\s*\(\s*\)$"))
        {
            builder.Append(indent).Append("storageBarrier();\n").Append(indent).Append("workgroupBarrier();\n");
            return;
        }

        if (TryTranslateGroupSharedInterlockedStatement(builder, statement, indent, constantBuffers, shaderResources, groupsharedVars, helperFunctions, localTypes, outParams) ||
            TryTranslateGetDimensionsStatement(builder, statement, indent, shaderResources) ||
            TryTranslateByteAddressBufferStoreStatement(builder, statement, constantBuffers, shaderResources, localTypes) ||
            TryTranslateRwTexture2DWriteStatement(builder, statement, constantBuffers, shaderResources, localTypes) ||
            TryTranslateClipStatement(builder, statement, constantBuffers, shaderResources, localTypes, allowDiscard) ||
            TryTranslateByteAddressBufferInterlockedStatement(builder, statement, constantBuffers, shaderResources, localTypes))
        {
            return;
        }

        var arrayDeclInit = Regex.Match(
            statement,
            @"^(?:(?:static\s+)?const\s+)?(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*\[\s*(?<count>\d+)\s*\]\s*=\s*\{(?<init>.*)\}$",
            RegexOptions.Singleline);
        if (arrayDeclInit.Success)
        {
            var elemType = arrayDeclInit.Groups["type"].Value;
            var arrName = arrayDeclInit.Groups["name"].Value;
            var count = arrayDeclInit.Groups["count"].Value;
            var wgslElem = MapTypeOrIdentifier(elemType);
            var initItems = SplitTopLevelArguments(arrayDeclInit.Groups["init"].Value);
            var translatedItems = new string[initItems.Count];
            for (var k = 0; k < initItems.Count; k++)
            {
                translatedItems[k] = TranslateExpressionWithContext(initItems[k].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
            }

            builder
                .Append(indent)
                .Append("var ")
                .Append(arrName)
                .Append(": array<")
                .Append(wgslElem)
                .Append(", ")
                .Append(count)
                .Append("> = array<")
                .Append(wgslElem)
                .Append(", ")
                .Append(count)
                .Append(">(")
                .Append(string.Join(", ", translatedItems))
                .Append(");\n");
            localTypes[arrName] = elemType;
            return;
        }

        var arrayDecl = Regex.Match(
            statement,
            @"^(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*\[\s*(?<count>\d+)\s*\]$");
        if (arrayDecl.Success)
        {
            var elemType = arrayDecl.Groups["type"].Value;
            var arrName = arrayDecl.Groups["name"].Value;
            var count = arrayDecl.Groups["count"].Value;
            builder
                .Append(indent)
                .Append("var ")
                .Append(arrName)
                .Append(": array<")
                .Append(MapTypeOrIdentifier(elemType))
                .Append(", ")
                .Append(count)
                .Append(">;\n");
            localTypes[arrName] = elemType;
            return;
        }

        var declaration = Regex.Match(
            statement,
            @"^(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)$");
        if (declaration.Success)
        {
            builder
                .Append(indent)
                .Append("var ")
                .Append(declaration.Groups["name"].Value)
                .Append(": ")
                .Append(MapTypeOrIdentifier(declaration.Groups["type"].Value))
                .Append(";\n");
            localTypes[declaration.Groups["name"].Value] = declaration.Groups["type"].Value;
            return;
        }

        var initializedDeclaration = Regex.Match(
            statement,
            @"^(?<const>(?:static\s+)?const\s+)?(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*=\s*(?<right>.+)$",
            RegexOptions.Singleline);
        if (initializedDeclaration.Success)
        {
            var keyword = initializedDeclaration.Groups["const"].Success ? "let" : "var";
            builder
                .Append(indent)
                .Append(keyword)
                .Append(' ')
                .Append(initializedDeclaration.Groups["name"].Value)
                .Append(": ")
                .Append(MapTypeOrIdentifier(initializedDeclaration.Groups["type"].Value))
                .Append(" = ")
                .Append(TranslateExpressionWithContext(initializedDeclaration.Groups["right"].Value.Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars))
                .Append(";\n");
            localTypes[initializedDeclaration.Groups["name"].Value] = initializedDeclaration.Groups["type"].Value;
            return;
        }

        var incDec = Regex.Match(
            statement,
            @"^(?:(?<pre>\+\+|--)\s*(?<lhs1>[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*)|(?<lhs2>[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*)\s*(?<post>\+\+|--))$");
        if (incDec.Success)
        {
            var target = incDec.Groups["lhs1"].Success ? incDec.Groups["lhs1"].Value : incDec.Groups["lhs2"].Value;
            var op = incDec.Groups["pre"].Success ? incDec.Groups["pre"].Value : incDec.Groups["post"].Value;
            builder
                .Append(indent)
                .Append(RewriteOutParamTarget(target, outParams))
                .Append(op)
                .Append(";\n");
            return;
        }

        var assignment = Regex.Match(
            statement,
            @"^(?<left>[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*)\s*(?<op>\+=|-=|\*=|/=|%=|&=|\|=|\^=|<<=|>>=|=)\s*(?<right>.+)$",
            RegexOptions.Singleline);
        if (assignment.Success)
        {
            var rawLeft = assignment.Groups["left"].Value;
            var op = assignment.Groups["op"].Value;
            var rhs = TranslateExpressionWithContext(assignment.Groups["right"].Value.Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
            if (string.Equals(op, "=", StringComparison.Ordinal) &&
                IsAtomicGroupSharedTarget(rawLeft, groupsharedVars))
            {
                var translatedTarget = TranslateGroupSharedIndexedTarget(rawLeft, constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
                builder
                    .Append(indent)
                    .Append("atomicStore(&")
                    .Append(translatedTarget)
                    .Append(", ")
                    .Append(rhs)
                    .Append(");\n");
                return;
            }

            var lhs = RewriteOutParamTarget(rawLeft, outParams);
            builder
                .Append(indent)
                .Append(lhs)
                .Append(' ')
                .Append(op)
                .Append(' ')
                .Append(rhs)
                .Append(";\n");
            return;
        }

        var callStatement = Regex.Match(statement, @"^(?<fn>[A-Za-z_]\w*)\s*\((?<args>.*)\)$", RegexOptions.Singleline);
        if (callStatement.Success)
        {
            var translatedCall = TranslateExpressionWithContext(statement, constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
            builder.Append(indent).Append(translatedCall).Append(";\n");
            return;
        }

        throw new NotSupportedException($"Unsupported HLSL statement '{statement}'.");
    }

    private static bool TryTranslateGroupSharedInterlockedStatement(
        StringBuilder builder,
        string statement,
        string indent,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams)
    {
        var match = Regex.Match(
            statement,
            @"^(?<method>Interlocked(?:Add|And|Or|Xor|Min|Max|Exchange|CompareExchange))\s*\((?<args>.*)\)$",
            RegexOptions.Singleline);
        if (!match.Success)
        {
            return false;
        }

        var method = match.Groups["method"].Value;
        var args = SplitTopLevelArguments(match.Groups["args"].Value);
        if (string.Equals(method, "InterlockedCompareExchange", StringComparison.Ordinal))
        {
            if (args.Count != 4)
            {
                return false;
            }
        }
        else if (args.Count is not (2 or 3))
        {
            return false;
        }

        var dest = args[0].Trim();
        if (!IsAtomicGroupSharedTarget(dest, groupsharedVars))
        {
            return false;
        }

        var translatedDest = TranslateGroupSharedIndexedTarget(dest, constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
        if (string.Equals(method, "InterlockedCompareExchange", StringComparison.Ordinal))
        {
            var compare = TranslateExpressionWithContext(args[1].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
            var val = TranslateExpressionWithContext(args[2].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
            var orig = RewriteOutParamTarget(args[3].Trim(), outParams);
            builder
                .Append(indent)
                .Append(orig)
                .Append(" = atomicCompareExchangeWeak(&")
                .Append(translatedDest)
                .Append(", ")
                .Append(compare)
                .Append(", ")
                .Append(val)
                .Append(").old_value;\n");
            return true;
        }

        var op = TranslateByteAddressBufferInterlockedOperation(method);
        var rhs = TranslateExpressionWithContext(args[1].Trim(), constantBuffers, shaderResources, helperFunctions, localTypes, outParams, groupsharedVars);
        builder.Append(indent);
        if (args.Count == 3)
        {
            builder.Append(RewriteOutParamTarget(args[2].Trim(), outParams)).Append(" = ");
        }

        builder.Append(op).Append("(&").Append(translatedDest).Append(", ").Append(rhs).Append(");\n");
        return true;
    }

    private static bool IsAtomicGroupSharedTarget(string target, IReadOnlyList<HlslGroupSharedVariable> groupsharedVars)
    {
        var rootName = Regex.Match(target, @"^[A-Za-z_]\w*").Value;
        if (rootName.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < groupsharedVars.Count; i++)
        {
            if (groupsharedVars[i].IsAtomic &&
                string.Equals(groupsharedVars[i].Name, rootName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static string TranslateGroupSharedIndexedTarget(
        string target,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslFunction> helperFunctions,
        Dictionary<string, string> localTypes,
        HashSet<string> outParams,
        IReadOnlyList<HlslGroupSharedVariable> groupsharedVars)
    {
        var openBracket = target.IndexOf('[');
        if (openBracket < 0)
        {
            return target;
        }

        var closeBracket = FindMatchingBracket(target, openBracket);
        if (closeBracket < 0)
        {
            return target;
        }

        var name = target[..openBracket].Trim();
        var indexExpr = TranslateExpressionWithContext(
            target[(openBracket + 1)..closeBracket].Trim(),
            constantBuffers,
            shaderResources,
            helperFunctions,
            localTypes,
            outParams,
            groupsharedVars);
        return $"{name}[{indexExpr}]{target[(closeBracket + 1)..]}";
    }

    private static bool TryTranslateGetDimensionsStatement(
        StringBuilder builder,
        string statement,
        string indent,
        IReadOnlyList<HlslShaderResource> shaderResources)
    {
        var match = Regex.Match(statement, @"^(?<tex>[A-Za-z_]\w*)\.GetDimensions\s*\((?<args>.*)\)$", RegexOptions.Singleline);
        if (!match.Success)
        {
            return false;
        }

        var texName = match.Groups["tex"].Value;
        var resource = FindTextureResource(texName, shaderResources) ?? FindRwTexture2DResource(texName, shaderResources);
        if (resource is null)
        {
            return false;
        }

        var args = SplitTopLevelArguments(match.Groups["args"].Value);
        if (args.Count == 1 && resource.Kind == HlslShaderResourceKind.Texture1D)
        {
            builder.Append(indent).Append(args[0].Trim()).Append(" = textureDimensions(").Append(texName).Append(");\n");
            return true;
        }

        if (args.Count == 2)
        {
            builder.Append(indent).Append(args[0].Trim()).Append(" = textureDimensions(").Append(texName).Append(").x;\n");
            builder.Append(indent).Append(args[1].Trim()).Append(" = textureDimensions(").Append(texName).Append(").y;\n");
            return true;
        }

        if (args.Count == 3)
        {
            builder.Append(indent).Append(args[0].Trim()).Append(" = textureDimensions(").Append(texName).Append(").x;\n");
            builder.Append(indent).Append(args[1].Trim()).Append(" = textureDimensions(").Append(texName).Append(").y;\n");
            if (resource.Kind is HlslShaderResourceKind.Texture2DArray or HlslShaderResourceKind.TextureCubeArray)
            {
                builder.Append(indent).Append(args[2].Trim()).Append(" = textureNumLayers(").Append(texName).Append(");\n");
            }
            else if (resource.Kind == HlslShaderResourceKind.Texture2DMS)
            {
                builder.Append(indent).Append(args[2].Trim()).Append(" = textureNumSamples(").Append(texName).Append(");\n");
            }
            else
            {
                builder.Append(indent).Append(args[2].Trim()).Append(" = textureDimensions(").Append(texName).Append(").z;\n");
            }

            return true;
        }

        return false;
    }

    private static string PreprocessHlsl(string source)
    {
        if (!source.Contains('#'))
        {
            return source;
        }

        var objectMacros = new Dictionary<string, string>(StringComparer.Ordinal);
        var functionMacros = new Dictionary<string, (string[] Parameters, string Body)>(StringComparer.Ordinal);
        var conditionStack = new List<(bool ParentActive, bool BranchTaken, bool CurrentActive)>();
        var output = new StringBuilder(source.Length);
        var lines = source.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');

        for (var lineIndex = 0; lineIndex < lines.Length; lineIndex++)
        {
            var rawLine = lines[lineIndex];
            while (rawLine.EndsWith('\\') && lineIndex + 1 < lines.Length)
            {
                rawLine = rawLine[..^1] + lines[++lineIndex];
            }

            var trimmed = rawLine.Trim();
            var isActive = conditionStack.Count == 0 || conditionStack[^1].CurrentActive;
            if (trimmed.StartsWith('#'))
            {
                var directiveMatch = Regex.Match(trimmed, @"^#\s*(?<dir>[A-Za-z_]\w*)(?:\s+(?<rest>.*))?$");
                if (!directiveMatch.Success)
                {
                    continue;
                }

                var directive = directiveMatch.Groups["dir"].Value;
                var rest = directiveMatch.Groups["rest"].Value.Trim();
                switch (directive)
                {
                    case "ifdef":
                    {
                        var macroName = ExtractFirstWord(rest);
                        var defined = objectMacros.ContainsKey(macroName) || functionMacros.ContainsKey(macroName);
                        var active = isActive && defined;
                        conditionStack.Add((isActive, active, active));
                        break;
                    }
                    case "ifndef":
                    {
                        var macroName = ExtractFirstWord(rest);
                        var defined = objectMacros.ContainsKey(macroName) || functionMacros.ContainsKey(macroName);
                        var active = isActive && !defined;
                        conditionStack.Add((isActive, active, active));
                        break;
                    }
                    case "if":
                    {
                        var cond = isActive && EvaluatePreprocessorCondition(rest, objectMacros, functionMacros);
                        conditionStack.Add((isActive, cond, cond));
                        break;
                    }
                    case "elif":
                    {
                        if (conditionStack.Count > 0)
                        {
                            var top = conditionStack[^1];
                            var cond = top.ParentActive && !top.BranchTaken &&
                                EvaluatePreprocessorCondition(rest, objectMacros, functionMacros);
                            conditionStack[^1] = (top.ParentActive, top.BranchTaken || cond, cond);
                        }

                        break;
                    }
                    case "else":
                    {
                        if (conditionStack.Count > 0)
                        {
                            var top = conditionStack[^1];
                            var active = top.ParentActive && !top.BranchTaken;
                            conditionStack[^1] = (top.ParentActive, true, active);
                        }

                        break;
                    }
                    case "endif":
                    {
                        if (conditionStack.Count > 0)
                        {
                            conditionStack.RemoveAt(conditionStack.Count - 1);
                        }

                        break;
                    }
                    case "define":
                    {
                        if (!isActive)
                        {
                            break;
                        }

                        var funcMacroMatch = Regex.Match(rest, @"^(?<name>[A-Za-z_]\w*)\((?<params>[^)]*)\)(?:\s+(?<body>.*))?$");
                        if (funcMacroMatch.Success)
                        {
                            var name = funcMacroMatch.Groups["name"].Value;
                            var parameters = funcMacroMatch.Groups["params"].Value
                                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            var body = funcMacroMatch.Groups["body"].Value.Trim();
                            functionMacros[name] = (parameters, body);
                            objectMacros.Remove(name);
                            break;
                        }

                        var objMacroMatch = Regex.Match(rest, @"^(?<name>[A-Za-z_]\w*)(?:\s+(?<value>.*))?$");
                        if (objMacroMatch.Success)
                        {
                            var name = objMacroMatch.Groups["name"].Value;
                            var value = objMacroMatch.Groups["value"].Value.Trim();
                            objectMacros[name] = value;
                            functionMacros.Remove(name);
                        }

                        break;
                    }
                    case "undef":
                    {
                        if (!isActive)
                        {
                            break;
                        }

                        var macroName = ExtractFirstWord(rest);
                        objectMacros.Remove(macroName);
                        functionMacros.Remove(macroName);
                        break;
                    }
                    case "pragma":
                    case "line":
                        break;
                }

                continue;
            }

            if (!isActive)
            {
                continue;
            }

            var expanded = ExpandPreprocessorMacros(rawLine, objectMacros, functionMacros);
            output.Append(expanded).Append('\n');
        }

        return output.ToString();
    }

    private static string ExtractFirstWord(string text)
    {
        var pos = 0;
        SkipWhitespace(text, ref pos);
        var start = pos;
        while (pos < text.Length && !char.IsWhiteSpace(text[pos]))
        {
            pos++;
        }

        return pos > start ? text[start..pos] : string.Empty;
    }

    private static string ExpandPreprocessorMacros(
        string line,
        Dictionary<string, string> objectMacros,
        Dictionary<string, (string[] Parameters, string Body)> functionMacros)
    {
        if (objectMacros.Count == 0 && functionMacros.Count == 0)
        {
            return line;
        }

        var current = line;
        for (var pass = 0; pass < 8; pass++)
        {
            var next = current;
            foreach (var (name, macro) in functionMacros)
            {
                next = ExpandFunctionMacro(next, name, macro.Parameters, macro.Body);
            }

            foreach (var (name, value) in objectMacros)
            {
                next = Regex.Replace(next, $@"\b{Regex.Escape(name)}\b", value.Replace("$", "$$", StringComparison.Ordinal));
            }

            if (string.Equals(next, current, StringComparison.Ordinal))
            {
                break;
            }

            current = next;
        }

        return current;
    }

    private static string ExpandFunctionMacro(string text, string macroName, string[] parameters, string body)
    {
        var pattern = new Regex($@"\b{Regex.Escape(macroName)}\s*\(");
        var builder = new StringBuilder();
        var searchIndex = 0;
        while (searchIndex < text.Length)
        {
            var match = pattern.Match(text, searchIndex);
            if (!match.Success)
            {
                builder.Append(text, searchIndex, text.Length - searchIndex);
                break;
            }

            var openParen = match.Index + match.Length - 1;
            var closeParen = FindMatchingParen(text, openParen);
            if (closeParen < 0)
            {
                builder.Append(text, searchIndex, text.Length - searchIndex);
                break;
            }

            var args = SplitTopLevelArguments(text[(openParen + 1)..closeParen]);
            if (args.Count != parameters.Length && !(parameters.Length == 0 && args.Count == 1 && string.IsNullOrWhiteSpace(args[0])))
            {
                builder.Append(text, searchIndex, closeParen + 1 - searchIndex);
                searchIndex = closeParen + 1;
                continue;
            }

            builder.Append(text, searchIndex, match.Index - searchIndex);
            var expandedBody = body;
            for (var i = 0; i < parameters.Length; i++)
            {
                var argValue = args[i].Trim();
                expandedBody = Regex.Replace(
                    expandedBody,
                    $@"\b{Regex.Escape(parameters[i])}\b",
                    argValue.Replace("$", "$$", StringComparison.Ordinal));
            }

            builder.Append(expandedBody);
            searchIndex = closeParen + 1;
        }

        return builder.ToString();
    }

    private static bool EvaluatePreprocessorCondition(
        string expr,
        Dictionary<string, string> objectMacros,
        Dictionary<string, (string[] Parameters, string Body)> functionMacros)
    {
        var resolved = Regex.Replace(
            expr,
            @"\bdefined\s*(?:\(\s*(?<id>[A-Za-z_]\w*)\s*\)|(?<id>[A-Za-z_]\w*))",
            match =>
            {
                var id = match.Groups["id"].Value;
                return objectMacros.ContainsKey(id) || functionMacros.ContainsKey(id) ? "1" : "0";
            });
        resolved = ExpandPreprocessorMacros(resolved, objectMacros, functionMacros);
        resolved = Regex.Replace(resolved, @"\b[A-Za-z_]\w*\b", "0");
        var pos = 0;
        return EvaluatePreprocessorOr(resolved, ref pos) != 0;
    }

    private static long EvaluatePreprocessorOr(string expr, ref int pos)
    {
        var left = EvaluatePreprocessorAnd(expr, ref pos);
        while (true)
        {
            SkipWhitespace(expr, ref pos);
            if (pos + 1 < expr.Length && expr[pos] == '|' && expr[pos + 1] == '|')
            {
                pos += 2;
                var right = EvaluatePreprocessorAnd(expr, ref pos);
                left = (left != 0 || right != 0) ? 1 : 0;
            }
            else
            {
                return left;
            }
        }
    }

    private static long EvaluatePreprocessorAnd(string expr, ref int pos)
    {
        var left = EvaluatePreprocessorComparison(expr, ref pos);
        while (true)
        {
            SkipWhitespace(expr, ref pos);
            if (pos + 1 < expr.Length && expr[pos] == '&' && expr[pos + 1] == '&')
            {
                pos += 2;
                var right = EvaluatePreprocessorComparison(expr, ref pos);
                left = (left != 0 && right != 0) ? 1 : 0;
            }
            else
            {
                return left;
            }
        }
    }

    private static long EvaluatePreprocessorComparison(string expr, ref int pos)
    {
        var left = EvaluatePreprocessorAdditive(expr, ref pos);
        while (true)
        {
            SkipWhitespace(expr, ref pos);
            if (pos + 1 < expr.Length && expr[pos] == '=' && expr[pos + 1] == '=')
            {
                pos += 2;
                left = left == EvaluatePreprocessorAdditive(expr, ref pos) ? 1 : 0;
            }
            else if (pos + 1 < expr.Length && expr[pos] == '!' && expr[pos + 1] == '=')
            {
                pos += 2;
                left = left != EvaluatePreprocessorAdditive(expr, ref pos) ? 1 : 0;
            }
            else if (pos + 1 < expr.Length && expr[pos] == '<' && expr[pos + 1] == '=')
            {
                pos += 2;
                left = left <= EvaluatePreprocessorAdditive(expr, ref pos) ? 1 : 0;
            }
            else if (pos + 1 < expr.Length && expr[pos] == '>' && expr[pos + 1] == '=')
            {
                pos += 2;
                left = left >= EvaluatePreprocessorAdditive(expr, ref pos) ? 1 : 0;
            }
            else if (pos < expr.Length && expr[pos] == '<')
            {
                pos++;
                left = left < EvaluatePreprocessorAdditive(expr, ref pos) ? 1 : 0;
            }
            else if (pos < expr.Length && expr[pos] == '>')
            {
                pos++;
                left = left > EvaluatePreprocessorAdditive(expr, ref pos) ? 1 : 0;
            }
            else
            {
                return left;
            }
        }
    }

    private static long EvaluatePreprocessorAdditive(string expr, ref int pos)
    {
        var left = EvaluatePreprocessorMultiplicative(expr, ref pos);
        while (true)
        {
            SkipWhitespace(expr, ref pos);
            if (pos < expr.Length && expr[pos] == '+')
            {
                pos++;
                left += EvaluatePreprocessorMultiplicative(expr, ref pos);
            }
            else if (pos < expr.Length && expr[pos] == '-')
            {
                pos++;
                left -= EvaluatePreprocessorMultiplicative(expr, ref pos);
            }
            else
            {
                return left;
            }
        }
    }

    private static long EvaluatePreprocessorMultiplicative(string expr, ref int pos)
    {
        var left = EvaluatePreprocessorUnary(expr, ref pos);
        while (true)
        {
            SkipWhitespace(expr, ref pos);
            if (pos < expr.Length && expr[pos] == '*')
            {
                pos++;
                left *= EvaluatePreprocessorUnary(expr, ref pos);
            }
            else if (pos < expr.Length && expr[pos] == '/')
            {
                pos++;
                var right = EvaluatePreprocessorUnary(expr, ref pos);
                left = right != 0 ? left / right : 0;
            }
            else
            {
                return left;
            }
        }
    }

    private static long EvaluatePreprocessorUnary(string expr, ref int pos)
    {
        SkipWhitespace(expr, ref pos);
        if (pos >= expr.Length)
        {
            return 0;
        }

        if (expr[pos] == '!')
        {
            pos++;
            return EvaluatePreprocessorUnary(expr, ref pos) == 0 ? 1 : 0;
        }

        if (expr[pos] == '-')
        {
            pos++;
            return -EvaluatePreprocessorUnary(expr, ref pos);
        }

        if (expr[pos] == '+')
        {
            pos++;
            return EvaluatePreprocessorUnary(expr, ref pos);
        }

        if (expr[pos] == '(')
        {
            pos++;
            var val = EvaluatePreprocessorOr(expr, ref pos);
            SkipWhitespace(expr, ref pos);
            if (pos < expr.Length && expr[pos] == ')')
            {
                pos++;
            }

            return val;
        }

        var start = pos;
        if (pos + 1 < expr.Length && expr[pos] == '0' && (expr[pos + 1] == 'x' || expr[pos + 1] == 'X'))
        {
            pos += 2;
            while (pos < expr.Length && Uri.IsHexDigit(expr[pos]))
            {
                pos++;
            }

            var hex = expr[(start + 2)..pos];
            while (pos < expr.Length && (expr[pos] is 'u' or 'U' or 'l' or 'L'))
            {
                pos++;
            }

            return hex.Length > 0 ? Convert.ToInt64(hex, 16) : 0;
        }

        while (pos < expr.Length && char.IsDigit(expr[pos]))
        {
            pos++;
        }

        var digits = expr[start..pos];
        while (pos < expr.Length && (expr[pos] is 'u' or 'U' or 'l' or 'L'))
        {
            pos++;
        }

        return long.TryParse(digits, out var parsed) ? parsed : 0;
    }

    private static List<HlslGroupSharedVariable> ParseGroupSharedVariables(
        string source,
        IReadOnlyDictionary<string, HlslStruct> structs)
    {
        var result = new List<HlslGroupSharedVariable>();
        var matches = s_groupsharedRegex.Matches(source);
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            var type = match.Groups["type"].Value;
            var name = match.Groups["name"].Value;
            if (!IsKnownScalarOrVectorType(type) && !structs.ContainsKey(type))
            {
                throw new NotSupportedException($"Unsupported HLSL groupshared variable type '{type}'.");
            }

            uint? arrayCount = match.Groups["count"].Success ? uint.Parse(match.Groups["count"].Value) : null;
            var isAtomic = Regex.IsMatch(
                source,
                $@"\bInterlocked(?:Add|And|Or|Xor|Min|Max|Exchange|CompareExchange)\s*\(\s*{Regex.Escape(name)}\b");
            if (isAtomic && type is not ("uint" or "int"))
            {
                throw new NotSupportedException($"HLSL atomic groupshared variable '{name}' must have type uint or int.");
            }

            result.Add(new HlslGroupSharedVariable(type, name, arrayCount, isAtomic));
        }

        return result;
    }

    private static List<HlslFunction> ParseHelperFunctions(
        string source,
        string entryPoint,
        IReadOnlyDictionary<string, HlslStruct> structs)
    {
        var allHelpers = new List<HlslFunction>();
        var pos = 0;
        var len = source.Length;
        while (pos < len)
        {
            SkipWhitespace(source, ref pos);
            if (pos >= len)
            {
                break;
            }

            if (MatchesKeywordAt(source, pos, "struct") || MatchesKeywordAt(source, pos, "cbuffer"))
            {
                var brace = source.IndexOf('{', pos);
                if (brace < 0)
                {
                    break;
                }

                var close = FindMatchingBrace(source, brace);
                if (close < 0)
                {
                    break;
                }

                pos = close + 1;
                SkipWhitespace(source, ref pos);
                if (pos < len && source[pos] == ';')
                {
                    pos++;
                }

                continue;
            }

            var funcMatch = Regex.Match(
                source[pos..],
                @"^(?<attributes>(?:\[[^\]]+\]\s*)*)(?:(?:static|inline)\s+)*(?<return>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*\((?<parameters>[^)]*)\)\s*(?::\s*(?<semantic>[A-Za-z_]\w*))?\s*\{",
                RegexOptions.Singleline);
            if (funcMatch.Success)
            {
                var openBrace = pos + funcMatch.Length - 1;
                var closeBrace = FindMatchingBrace(source, openBrace);
                if (closeBrace < 0)
                {
                    break;
                }

                var fnName = funcMatch.Groups["name"].Value;
                var returnType = funcMatch.Groups["return"].Value;
                var attributes = funcMatch.Groups["attributes"].Value;
                var returnSemantic = funcMatch.Groups["semantic"].Success ? funcMatch.Groups["semantic"].Value : null;
                var body = source[(openBrace + 1)..closeBrace];
                pos = closeBrace + 1;

                if (string.Equals(fnName, entryPoint, StringComparison.Ordinal) ||
                    returnType is "if" or "for" or "while" or "switch" or "struct" or "cbuffer" or "else" ||
                    !string.IsNullOrWhiteSpace(returnSemantic) ||
                    ParseNumThreads(attributes).HasValue)
                {
                    continue;
                }

                if (!string.Equals(returnType, "void", StringComparison.Ordinal) &&
                    !IsKnownScalarOrVectorType(returnType) &&
                    !structs.ContainsKey(returnType))
                {
                    continue;
                }

                IReadOnlyList<HlslParameter> parameters;
                try
                {
                    parameters = ParseParameters(funcMatch.Groups["parameters"].Value);
                }
                catch (NotSupportedException)
                {
                    continue;
                }

                if (parameters.Any(p => !string.IsNullOrWhiteSpace(p.Semantic)))
                {
                    continue;
                }

                allHelpers.Add(new HlslFunction(fnName, returnType, null, parameters, body, null));
                continue;
            }

            var semi = FindTopLevelSemicolon(source, pos);
            if (semi < 0)
            {
                break;
            }

            pos = semi + 1;
        }

        if (allHelpers.Count == 0 || !TryParseFunction(source, entryPoint, out var entryFn))
        {
            return new List<HlslFunction>();
        }

        var reachable = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        queue.Enqueue(entryFn.Body);
        while (queue.Count > 0)
        {
            var bodyText = queue.Dequeue();
            for (var i = 0; i < allHelpers.Count; i++)
            {
                var candidate = allHelpers[i];
                if (!reachable.Contains(candidate.Name) &&
                    Regex.IsMatch(bodyText, $@"(?<!\.)\b{Regex.Escape(candidate.Name)}\s*\("))
                {
                    reachable.Add(candidate.Name);
                    queue.Enqueue(candidate.Body);
                }
            }
        }

        var result = new List<HlslFunction>();
        for (var i = 0; i < allHelpers.Count; i++)
        {
            if (reachable.Contains(allHelpers[i].Name))
            {
                result.Add(allHelpers[i]);
            }
        }

        return result;
    }

    private static string GetTextureSampleScalarWgslType(string? elementType)
    {
        if (string.IsNullOrWhiteSpace(elementType))
        {
            return "f32";
        }

        if (elementType.StartsWith("uint", StringComparison.Ordinal))
        {
            return "u32";
        }

        if (elementType.StartsWith("int", StringComparison.Ordinal))
        {
            return "i32";
        }

        return "f32";
    }

    private static void SkipWhitespace(string text, ref int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
        {
            pos++;
        }
    }

    private static bool MatchesKeywordAt(string text, int pos, string keyword)
    {
        if (pos < 0 || pos + keyword.Length > text.Length)
        {
            return false;
        }

        if (!text.AsSpan(pos, keyword.Length).Equals(keyword.AsSpan(), StringComparison.Ordinal))
        {
            return false;
        }

        var after = pos + keyword.Length;
        return after >= text.Length || !(char.IsLetterOrDigit(text[after]) || text[after] == '_');
    }

    private static int FindMatchingBrace(string text, int openBrace)
    {
        var depth = 0;
        for (var i = openBrace; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                depth++;
            }
            else if (text[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static int FindTopLevelSemicolon(string text, int start)
    {
        var parenDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '{':
                    braceDepth++;
                    break;
                case '}':
                    braceDepth--;
                    break;
                case ';' when parenDepth == 0 && bracketDepth == 0 && braceDepth == 0:
                    return i;
            }
        }

        return -1;
    }

    private static List<string> SplitTopLevelByChar(string text, char separator)
    {
        var parts = new List<string>();
        var start = 0;
        var parenDepth = 0;
        var bracketDepth = 0;
        var braceDepth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '{':
                    braceDepth++;
                    break;
                case '}':
                    braceDepth--;
                    break;
                default:
                    if (text[i] == separator && parenDepth == 0 && bracketDepth == 0 && braceDepth == 0)
                    {
                        parts.Add(text[start..i]);
                        start = i + 1;
                    }

                    break;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    private static string RewriteOutParamTarget(string target, HashSet<string> outParams)
    {
        if (outParams.Count == 0)
        {
            return target;
        }

        var rootMatch = Regex.Match(target, @"^(?<name>[A-Za-z_]\w*)(?<rest>.*)$", RegexOptions.Singleline);
        if (rootMatch.Success && outParams.Contains(rootMatch.Groups["name"].Value))
        {
            return $"(*{rootMatch.Groups["name"].Value}){rootMatch.Groups["rest"].Value}";
        }

        return target;
    }

    private static List<HlslConstantBuffer> ParseConstantBuffers(string source)
    {
        var constantBuffers = new List<HlslConstantBuffer>();
        var matches = s_cbufferRegex.Matches(source);
        var usedRegisters = CreateExplicitRegisterSet(matches);
        uint nextRegister = 0;
        for (var matchIndex = 0; matchIndex < matches.Count; matchIndex++)
        {
            var match = matches[matchIndex];
            var name = match.Groups["name"].Value;
            var register = ResolveRegister(match, usedRegisters, ref nextRegister);
            var parsedFields = new List<(string Type, string Name)>();

            var fieldMatches = s_cbufferFieldRegex.Matches(match.Groups["body"].Value);
            for (var fieldIndex = 0; fieldIndex < fieldMatches.Count; fieldIndex++)
            {
                var fieldMatch = fieldMatches[fieldIndex];
                parsedFields.Add((
                    fieldMatch.Groups["type"].Value,
                    fieldMatch.Groups["name"].Value));
            }

            if (parsedFields.Count == 0)
            {
                throw new NotSupportedException($"HLSL cbuffer '{name}' has no translatable fields.");
            }

            var fields = CreateConstantBufferFields(parsedFields);
            constantBuffers.Add(new HlslConstantBuffer(
                name,
                ToVariableName(name),
                register,
                fields,
                RequiresPackedConstantBufferLayout(fields),
                GetConstantBufferRegisterCount(fields)));
        }

        return constantBuffers;
    }

    private static IReadOnlyList<HlslConstantBufferField> CreateConstantBufferFields(IReadOnlyList<(string Type, string Name)> fields)
    {
        var result = new List<HlslConstantBufferField>(fields.Count);
        uint registerIndex = 0;
        uint componentIndex = 0;
        for (var fieldIndex = 0; fieldIndex < fields.Count; fieldIndex++)
        {
            var (type, name) = fields[fieldIndex];
            var registerSpan = GetCBufferRegisterSpan(type);
            if (registerSpan > 1)
            {
                if (componentIndex != 0)
                {
                    registerIndex++;
                    componentIndex = 0;
                }

                result.Add(new HlslConstantBufferField(type, name, registerIndex, componentIndex));
                registerIndex += registerSpan;
                componentIndex = 0;
                continue;
            }

            var componentCount = GetCBufferComponentCount(type);
            if (componentIndex + componentCount > 4)
            {
                registerIndex++;
                componentIndex = 0;
            }

            result.Add(new HlslConstantBufferField(type, name, registerIndex, componentIndex));
            componentIndex += componentCount;
            if (componentIndex == 4)
            {
                registerIndex++;
                componentIndex = 0;
            }
        }

        return result;
    }

    private static bool RequiresPackedConstantBufferLayout(IReadOnlyList<HlslConstantBufferField> fields)
    {
        uint wgslOffset = 0;
        for (var fieldIndex = 0; fieldIndex < fields.Count; fieldIndex++)
        {
            var field = fields[fieldIndex];
            wgslOffset = AlignTo(wgslOffset, GetWgslUniformAlignment(field.Type));
            var hlslOffset = field.RegisterIndex * 16 + field.ComponentIndex * 4;
            if (wgslOffset != hlslOffset)
            {
                return true;
            }

            wgslOffset += GetWgslUniformSize(field.Type);
        }

        return false;
    }

    private static uint GetConstantBufferRegisterCount(IReadOnlyList<HlslConstantBufferField> fields)
    {
        if (fields.Count == 0)
        {
            return 0;
        }

        uint registerCount = 0;
        for (var fieldIndex = 0; fieldIndex < fields.Count; fieldIndex++)
        {
            var field = fields[fieldIndex];
            registerCount = Math.Max(registerCount, field.RegisterIndex + GetCBufferRegisterSpan(field.Type));
        }

        return registerCount;
    }

    private static List<HlslShaderResource> ParseShaderResources(
        string source,
        IReadOnlyDictionary<string, HlslStruct> structs)
    {
        var resources = new List<HlslShaderResource>();
        var pendingResources = CreatePendingShaderResources(source);
        var usedSrvRegisters = CreateExplicitRegisterSet(pendingResources, HlslResourceRegisterGroup.ShaderResource);
        var usedUavRegisters = CreateExplicitRegisterSet(pendingResources, HlslResourceRegisterGroup.UnorderedAccess);
        var usedSamplerRegisters = CreateExplicitRegisterSet(pendingResources, HlslResourceRegisterGroup.Sampler);
        uint nextSrvRegister = 0;
        uint nextUavRegister = 0;
        uint nextSamplerRegister = 0;

        pendingResources.Sort(static (left, right) => left.Match.Index.CompareTo(right.Match.Index));
        for (var pendingIndex = 0; pendingIndex < pendingResources.Count; pendingIndex++)
        {
            var pendingResource = pendingResources[pendingIndex];
            var match = pendingResource.Match;
            var register = pendingResource.Kind switch
            {
                HlslShaderResourceKind.SamplerState or
                HlslShaderResourceKind.SamplerComparisonState => ResolveRegister(match, usedSamplerRegisters, ref nextSamplerRegister),
                HlslShaderResourceKind.RWStructuredBuffer or
                HlslShaderResourceKind.RWBuffer or
                HlslShaderResourceKind.RWTexture2D or
                HlslShaderResourceKind.RWByteAddressBuffer => ResolveRegister(match, usedUavRegisters, ref nextUavRegister),
                _ => ResolveRegister(match, usedSrvRegisters, ref nextSrvRegister)
            };

            switch (pendingResource.Kind)
            {
                case HlslShaderResourceKind.Texture1D:
                case HlslShaderResourceKind.Texture2D:
                case HlslShaderResourceKind.Texture2DArray:
                case HlslShaderResourceKind.Texture2DMS:
                case HlslShaderResourceKind.TextureCube:
                case HlslShaderResourceKind.TextureCubeArray:
                case HlslShaderResourceKind.Texture3D:
                    var resourceType = match.Groups["type"].Success ? match.Groups["type"].Value : "float4";
                    if (!IsSupportedTextureElementType(resourceType))
                    {
                        throw new NotSupportedException($"HLSL {pendingResource.Kind} resource type '{resourceType}' is not supported.");
                    }

                    resources.Add(new HlslShaderResource(
                        pendingResource.Kind,
                        match.Groups["name"].Value,
                        register,
                        ElementType: resourceType,
                        UsesComparisonSampling: UsesComparisonSampling(source, match.Groups["name"].Value)));
                    break;

                case HlslShaderResourceKind.StructuredBuffer:
                case HlslShaderResourceKind.Buffer:
                case HlslShaderResourceKind.RWStructuredBuffer:
                case HlslShaderResourceKind.RWBuffer:
                case HlslShaderResourceKind.RWTexture2D:
                    var elementType = match.Groups["type"].Value;
                    if (pendingResource.Kind == HlslShaderResourceKind.RWTexture2D &&
                        string.IsNullOrWhiteSpace(elementType))
                    {
                        elementType = "float4";
                    }

                    _ = MapResourceElementType(elementType, structs);
                    if (pendingResource.Kind == HlslShaderResourceKind.RWTexture2D)
                    {
                        _ = MapStorageTextureFormat(elementType);
                    }

                    resources.Add(new HlslShaderResource(
                        pendingResource.Kind,
                        match.Groups["name"].Value,
                        register,
                        elementType,
                        UsesStorageTextureRead: pendingResource.Kind == HlslShaderResourceKind.RWTexture2D &&
                            UsesRwTexture2DRead(source, match.Groups["name"].Value)));
                    break;

                case HlslShaderResourceKind.ByteAddressBuffer:
                case HlslShaderResourceKind.RWByteAddressBuffer:
                case HlslShaderResourceKind.SamplerState:
                case HlslShaderResourceKind.SamplerComparisonState:
                    resources.Add(new HlslShaderResource(
                        pendingResource.Kind,
                        match.Groups["name"].Value,
                        register,
                        UsesComparisonSampling: pendingResource.Kind == HlslShaderResourceKind.SamplerComparisonState ||
                            UsesComparisonSampling(source, match.Groups["name"].Value)));
                    break;

                default:
                    throw new NotSupportedException($"Unsupported HLSL resource kind '{pendingResource.Kind}'.");
            }
        }

        resources.Sort(static (left, right) =>
        {
            var comparison = left.Kind.CompareTo(right.Kind);
            return comparison != 0 ? comparison : left.Register.CompareTo(right.Register);
        });
        return resources;
    }

    private static bool IsSupportedTextureElementType(string type)
    {
        return type is "float" or "float2" or "float3" or "float4" or
            "half" or "half2" or "half3" or "half4" or
            "uint" or "uint2" or "uint3" or "uint4" or
            "int" or "int2" or "int3" or "int4";
    }

    private static List<PendingHlslShaderResource> CreatePendingShaderResources(string source)
    {
        var resources = new List<PendingHlslShaderResource>();
        AddPendingResources(resources, HlslShaderResourceKind.Texture1D, s_texture1DResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.Texture2D, s_texture2DResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.Texture2DArray, s_texture2DArrayResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.Texture2DMS, s_texture2DMSResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.TextureCube, s_textureCubeResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.TextureCubeArray, s_textureCubeArrayResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.Texture3D, s_texture3DResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.StructuredBuffer, s_structuredBufferResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.Buffer, s_typedBufferResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.RWStructuredBuffer, s_rwStructuredBufferResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.RWBuffer, s_rwTypedBufferResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.RWTexture2D, s_rwTexture2DResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.ByteAddressBuffer, s_byteAddressBufferResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.RWByteAddressBuffer, s_rwByteAddressBufferResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.SamplerState, s_samplerStateResourceRegex.Matches(source));
        AddPendingResources(resources, HlslShaderResourceKind.SamplerComparisonState, s_samplerComparisonStateResourceRegex.Matches(source));
        return resources;
    }

    private static void AddPendingResources(
        List<PendingHlslShaderResource> resources,
        HlslShaderResourceKind kind,
        MatchCollection matches)
    {
        for (var matchIndex = 0; matchIndex < matches.Count; matchIndex++)
        {
            var match = matches[matchIndex];
            resources.Add(new PendingHlslShaderResource(kind, match));
        }
    }

    private static HashSet<uint> CreateExplicitRegisterSet(MatchCollection matches)
    {
        var registers = new HashSet<uint>();
        for (var matchIndex = 0; matchIndex < matches.Count; matchIndex++)
        {
            var match = matches[matchIndex];
            if (match.Groups["slot"].Success)
            {
                registers.Add(uint.Parse(match.Groups["slot"].Value));
            }
        }

        return registers;
    }

    private static HashSet<uint> CreateExplicitRegisterSet(
        IReadOnlyList<PendingHlslShaderResource> resources,
        HlslResourceRegisterGroup group)
    {
        var registers = new HashSet<uint>();
        for (var resourceIndex = 0; resourceIndex < resources.Count; resourceIndex++)
        {
            var resource = resources[resourceIndex];
            if (!IsResourceRegisterGroup(resource.Kind, group))
            {
                continue;
            }

            var match = resource.Match;
            if (match.Groups["slot"].Success)
            {
                registers.Add(uint.Parse(match.Groups["slot"].Value));
            }
        }

        return registers;
    }

    private static bool IsResourceRegisterGroup(HlslShaderResourceKind kind, HlslResourceRegisterGroup group)
    {
        return group switch
        {
            HlslResourceRegisterGroup.ShaderResource => IsShaderResourceSlotKind(kind),
            HlslResourceRegisterGroup.UnorderedAccess => IsUnorderedAccessSlotKind(kind),
            HlslResourceRegisterGroup.Sampler => IsSamplerSlotKind(kind),
            _ => false
        };
    }

    private static uint ResolveRegister(Match match, HashSet<uint> usedRegisters, ref uint nextRegister)
    {
        if (match.Groups["slot"].Success)
        {
            return uint.Parse(match.Groups["slot"].Value);
        }

        while (usedRegisters.Contains(nextRegister))
        {
            nextRegister++;
        }

        var register = nextRegister++;
        usedRegisters.Add(register);
        return register;
    }

    private static bool IsShaderResourceSlotKind(HlslShaderResourceKind kind)
    {
        return kind is HlslShaderResourceKind.Texture1D or
            HlslShaderResourceKind.Texture2D or
            HlslShaderResourceKind.Texture2DArray or
            HlslShaderResourceKind.Texture2DMS or
            HlslShaderResourceKind.TextureCube or
            HlslShaderResourceKind.TextureCubeArray or
            HlslShaderResourceKind.Texture3D or
            HlslShaderResourceKind.StructuredBuffer or
            HlslShaderResourceKind.Buffer or
            HlslShaderResourceKind.ByteAddressBuffer;
    }

    private static bool IsUnorderedAccessSlotKind(HlslShaderResourceKind kind)
    {
        return kind is HlslShaderResourceKind.RWStructuredBuffer or
            HlslShaderResourceKind.RWBuffer or
            HlslShaderResourceKind.RWTexture2D or
            HlslShaderResourceKind.RWByteAddressBuffer;
    }

    private static bool IsSamplerSlotKind(HlslShaderResourceKind kind)
    {
        return kind is HlslShaderResourceKind.SamplerState or
            HlslShaderResourceKind.SamplerComparisonState;
    }

    private static bool UsesComparisonSampling(string source, string resourceName)
    {
        return Regex.IsMatch(
            source,
            $@"\b{Regex.Escape(resourceName)}\s*\.\s*SampleCmp(?:LevelZero)?\s*\(",
            RegexOptions.IgnoreCase);
    }

    private static Dictionary<string, HlslStruct> ParseStructs(string source)
    {
        var structs = new Dictionary<string, HlslStruct>(StringComparer.Ordinal);
        foreach (Match match in s_structRegex.Matches(source))
        {
            var name = match.Groups["name"].Value;
            var fields = new List<HlslField>();
            foreach (Match fieldMatch in s_fieldRegex.Matches(match.Groups["body"].Value))
            {
                string? interp = null;
                if (fieldMatch.Groups["interp"].Captures.Count > 0)
                {
                    interp = string.Join(" ", fieldMatch.Groups["interp"].Captures.Select(c => c.Value));
                }

                fields.Add(new HlslField(
                    fieldMatch.Groups["type"].Value,
                    fieldMatch.Groups["name"].Value,
                    fieldMatch.Groups["semantic"].Success ? fieldMatch.Groups["semantic"].Value : null,
                    interp));
            }

            if (fields.Count == 0)
            {
                throw new NotSupportedException($"HLSL struct '{name}' has no translatable fields.");
            }

            structs[name] = new HlslStruct(name, fields);
        }

        return structs;
    }

    private static bool TryParseFunction(string source, string entryPoint, out HlslFunction function)
    {
        function = default;
        var match = Regex.Match(
            source,
            $@"(?<attributes>(?:\[[^\]]+\]\s*)*)\b(?<return>[A-Za-z_]\w*)\s+{Regex.Escape(entryPoint)}\s*\((?<parameters>[^)]*)\)\s*(?::\s*(?<semantic>[A-Za-z_]\w*))?\s*\{{",
            RegexOptions.Singleline);
        if (!match.Success)
        {
            return false;
        }

        var bodyStart = match.Index + match.Length - 1;
        if (!TryExtractBody(source, bodyStart, out var body))
        {
            return false;
        }

        function = new HlslFunction(
            entryPoint,
            match.Groups["return"].Value,
            match.Groups["semantic"].Success ? match.Groups["semantic"].Value : null,
            ParseParameters(match.Groups["parameters"].Value),
            body,
            ParseNumThreads(match.Groups["attributes"].Value));
        return true;
    }

    private static IReadOnlyList<HlslParameter> ParseParameters(string parameters)
    {
        var result = new List<HlslParameter>();
        foreach (var rawParameter in parameters.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var match = Regex.Match(
                rawParameter,
                @"^(?:(?<interp>nointerpolation|noperspective|linear|centroid|sample)\s+)*(?:(?<mod>in|out|inout)\s+)?(?:const\s+)?(?<type>[A-Za-z_]\w*)\s+(?<name>[A-Za-z_]\w*)\s*(?::\s*(?<semantic>[A-Za-z_]\w*))?$");
            if (!match.Success)
            {
                throw new NotSupportedException($"Unsupported HLSL parameter '{rawParameter}'.");
            }

            string? interp = null;
            if (match.Groups["interp"].Captures.Count > 0)
            {
                interp = string.Join(" ", match.Groups["interp"].Captures.Select(c => c.Value));
            }

            result.Add(new HlslParameter(
                match.Groups["type"].Value,
                match.Groups["name"].Value,
                match.Groups["semantic"].Success ? match.Groups["semantic"].Value : null,
                match.Groups["mod"].Success ? match.Groups["mod"].Value : null,
                interp));
        }

        return result;
    }

    private static bool TryExtractBody(string source, int openBraceIndex, out string body)
    {
        body = string.Empty;
        var depth = 0;
        for (var index = openBraceIndex; index < source.Length; index++)
        {
            if (source[index] == '{')
            {
                depth++;
            }
            else if (source[index] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    body = source[(openBraceIndex + 1)..index];
                    return true;
                }
            }
        }

        return false;
    }

    private static (uint X, uint Y, uint Z)? ParseNumThreads(string attributes)
    {
        var match = Regex.Match(
            attributes,
            @"\[numthreads\s*\(\s*(?<x>\d+)\s*,\s*(?<y>\d+)\s*,\s*(?<z>\d+)\s*\)\s*\]",
            RegexOptions.IgnoreCase);
        if (!match.Success)
        {
            return null;
        }

        return (
            uint.Parse(match.Groups["x"].Value),
            uint.Parse(match.Groups["y"].Value),
            uint.Parse(match.Groups["z"].Value));
    }

    private static string StripComments(string source)
    {
        var noBlockComments = Regex.Replace(source, @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        return Regex.Replace(noBlockComments, @"//.*?$", string.Empty, RegexOptions.Multiline);
    }

    private static string TranslateExpressionWithContext(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyList<HlslFunction>? helperFunctions,
        IReadOnlyDictionary<string, string>? localTypes,
        IReadOnlySet<string>? outParams,
        IReadOnlyList<HlslGroupSharedVariable>? groupsharedVars = null)
    {
        return TranslateExpression(expression, constantBuffers, shaderResources, localTypes, helperFunctions, outParams, groupsharedVars);
    }

    private static string TranslateExpression(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes = null,
        IReadOnlyList<HlslFunction>? helperFunctions = null,
        IReadOnlySet<string>? outParams = null,
        IReadOnlyList<HlslGroupSharedVariable>? groupsharedVars = null)
    {
        var trimmed = expression.Trim();
        if (TryTranslateConditionalExpression(trimmed, constantBuffers, shaderResources, localTypes, helperFunctions, outParams, groupsharedVars, out var conditional))
        {
            return conditional;
        }

        var translated = TranslateCStyleCasts(trimmed);
        translated = TranslateByteAddressBufferReadMethodCalls(translated, constantBuffers, shaderResources, localTypes);
        translated = TranslateRwTexture2DReadIndexers(translated, constantBuffers, shaderResources, localTypes);
        translated = TranslateTextureMethodCalls(translated, constantBuffers, shaderResources, localTypes);
        translated = TranslateHlslIntrinsicCalls(translated, constantBuffers, shaderResources, localTypes);
        if (helperFunctions is { Count: > 0 })
        {
            translated = TranslateHelperFunctionCalls(translated, constantBuffers, shaderResources, localTypes, helperFunctions, outParams, groupsharedVars);
        }

        translated = Regex.Replace(
            translated,
            @"\b(?<type>bool|half|half2|half3|half4|matrix|float|float2|float3|float4|float2x2|float2x3|float2x4|float3x2|float3x3|float3x4|float4x2|float4x3|float4x4|uint|uint2|uint3|uint4|int|int2|int3|int4)\s*\(",
            match => $"{MapType(match.Groups["type"].Value)}(");

        if (outParams is { Count: > 0 })
        {
            foreach (var outParam in outParams)
            {
                translated = Regex.Replace(
                    translated,
                    $@"(?<![\.\*&])\b{Regex.Escape(outParam)}\b",
                    $"(*{outParam})");
            }
        }

        if (groupsharedVars is { Count: > 0 })
        {
            for (var i = 0; i < groupsharedVars.Count; i++)
            {
                var gv = groupsharedVars[i];
                if (!gv.IsAtomic)
                {
                    continue;
                }

                translated = TranslateAtomicGroupSharedReads(translated, gv.Name, gv.ArrayCount.HasValue);
            }
        }

        for (var constantBufferIndex = 0; constantBufferIndex < constantBuffers.Count; constantBufferIndex++)
        {
            var constantBuffer = constantBuffers[constantBufferIndex];
            for (var fieldIndex = 0; fieldIndex < constantBuffer.Fields.Count; fieldIndex++)
            {
                var field = constantBuffer.Fields[fieldIndex];
                if (localTypes?.ContainsKey(field.Name) == true)
                {
                    continue;
                }

                var fieldAccess = GetConstantBufferFieldAccess(constantBuffer, field);
                translated = Regex.Replace(
                    translated,
                    $@"(?<!\.)\b{Regex.Escape(field.Name)}\b",
                    fieldAccess);
            }
        }

        return translated;
    }

    private static string TranslateAtomicGroupSharedReads(string expression, string varName, bool isArray)
    {
        if (isArray)
        {
            var pattern = new Regex($@"(?<![\.\&])\b{Regex.Escape(varName)}\s*\[");
            var builder = new StringBuilder();
            var searchIndex = 0;
            while (searchIndex < expression.Length)
            {
                var match = pattern.Match(expression, searchIndex);
                if (!match.Success)
                {
                    builder.Append(expression, searchIndex, expression.Length - searchIndex);
                    break;
                }

                var openBracket = match.Index + match.Length - 1;
                var closeBracket = FindMatchingBracket(expression, openBracket);
                if (closeBracket < 0)
                {
                    builder.Append(expression, searchIndex, expression.Length - searchIndex);
                    break;
                }

                builder.Append(expression, searchIndex, match.Index - searchIndex);
                builder.Append("atomicLoad(&").Append(expression, match.Index, closeBracket + 1 - match.Index).Append(')');
                searchIndex = closeBracket + 1;
            }

            return builder.ToString();
        }

        return Regex.Replace(expression, $@"(?<![\.\&])\b{Regex.Escape(varName)}\b", $"atomicLoad(&{varName})");
    }

    private static string TranslateCStyleCasts(string expression)
    {
        var castRegex = new Regex(@"\(\s*(?<type>bool|half|half2|half3|half4|float|float2|float3|float4|uint|uint2|uint3|uint4|int|int2|int3|int4)\s*\)");
        var current = expression;
        for (var pass = 0; pass < 8; pass++)
        {
            var match = castRegex.Match(current);
            var changed = false;
            var builder = new StringBuilder();
            var searchIndex = 0;
            while (match.Success)
            {
                if (match.Index > 0 && (char.IsLetterOrDigit(current[match.Index - 1]) || current[match.Index - 1] == '_'))
                {
                    match = castRegex.Match(current, match.Index + 1);
                    continue;
                }

                var operandStart = match.Index + match.Length;
                SkipWhitespace(current, ref operandStart);
                if (operandStart >= current.Length)
                {
                    break;
                }

                var operandEnd = FindCStyleCastOperandEnd(current, operandStart);
                if (operandEnd <= operandStart)
                {
                    match = castRegex.Match(current, match.Index + 1);
                    continue;
                }

                builder.Append(current, searchIndex, match.Index - searchIndex);
                builder
                    .Append(MapType(match.Groups["type"].Value))
                    .Append('(')
                    .Append(current, operandStart, operandEnd - operandStart)
                    .Append(')');
                searchIndex = operandEnd;
                changed = true;
                match = castRegex.Match(current, searchIndex);
            }

            if (!changed)
            {
                break;
            }

            builder.Append(current, searchIndex, current.Length - searchIndex);
            current = builder.ToString();
        }

        return current;
    }

    private static int FindCStyleCastOperandEnd(string text, int start)
    {
        var pos = start;
        while (pos < text.Length && text[pos] is '+' or '-' or '!' or '~')
        {
            pos++;
            SkipWhitespace(text, ref pos);
        }

        if (pos >= text.Length)
        {
            return start;
        }

        if (text[pos] == '(')
        {
            var closeParen = FindMatchingParen(text, pos);
            if (closeParen < 0)
            {
                return start;
            }

            pos = closeParen + 1;
        }
        else if (char.IsLetterOrDigit(text[pos]) || text[pos] == '_')
        {
            while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] is '_' or '.'))
            {
                pos++;
            }
        }
        else
        {
            return start;
        }

        while (pos < text.Length)
        {
            if (text[pos] == '(')
            {
                var close = FindMatchingParen(text, pos);
                if (close < 0)
                {
                    break;
                }

                pos = close + 1;
            }
            else if (text[pos] == '[')
            {
                var close = FindMatchingBracket(text, pos);
                if (close < 0)
                {
                    break;
                }

                pos = close + 1;
            }
            else if (text[pos] == '.')
            {
                pos++;
                while (pos < text.Length && (char.IsLetterOrDigit(text[pos]) || text[pos] == '_'))
                {
                    pos++;
                }
            }
            else
            {
                break;
            }
        }

        return pos;
    }

    private static string TranslateHelperFunctionCalls(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes,
        IReadOnlyList<HlslFunction> helperFunctions,
        IReadOnlySet<string>? outParams,
        IReadOnlyList<HlslGroupSharedVariable>? groupsharedVars)
    {
        var helperMap = new Dictionary<string, HlslFunction>(StringComparer.Ordinal);
        for (var i = 0; i < helperFunctions.Count; i++)
        {
            helperMap[helperFunctions[i].Name] = helperFunctions[i];
        }

        var builder = new StringBuilder();
        var searchIndex = 0;
        var callRegex = new Regex(@"(?<!\.)\b(?<name>[A-Za-z_]\w*)\s*\(");
        while (searchIndex < expression.Length)
        {
            var match = callRegex.Match(expression, searchIndex);
            if (!match.Success)
            {
                builder.Append(expression, searchIndex, expression.Length - searchIndex);
                break;
            }

            var fnName = match.Groups["name"].Value;
            var openParen = match.Index + match.Length - 1;
            var closeParen = FindMatchingParen(expression, openParen);
            if (closeParen < 0 || !helperMap.TryGetValue(fnName, out var helper))
            {
                builder.Append(expression, searchIndex, match.Index + match.Length - searchIndex);
                searchIndex = match.Index + match.Length;
                continue;
            }

            builder.Append(expression, searchIndex, match.Index - searchIndex);
            var rawArgsText = expression[(openParen + 1)..closeParen];
            var rawArgs = string.IsNullOrWhiteSpace(rawArgsText)
                ? new List<string>()
                : SplitTopLevelArguments(rawArgsText);
            var translatedArgs = new string[rawArgs.Count];
            for (var i = 0; i < rawArgs.Count; i++)
            {
                var arg = rawArgs[i].Trim();
                if (i < helper.Parameters.Count && helper.Parameters[i].Modifier is "out" or "inout")
                {
                    if (outParams is not null && outParams.Contains(arg))
                    {
                        translatedArgs[i] = arg;
                    }
                    else
                    {
                        translatedArgs[i] = $"&{arg}";
                    }
                }
                else
                {
                    translatedArgs[i] = TranslateExpression(arg, constantBuffers, shaderResources, localTypes, helperFunctions, outParams, groupsharedVars);
                }
            }

            builder.Append(fnName).Append('(').Append(string.Join(", ", translatedArgs)).Append(')');
            searchIndex = closeParen + 1;
        }

        return builder.ToString();
    }

    private static string GetConstantBufferFieldAccess(HlslConstantBuffer constantBuffer, HlslConstantBufferField field)
    {
        if (!constantBuffer.UsesPackedRegisterLayout)
        {
            return $"{constantBuffer.VariableName}.{field.Name}";
        }

        if (TryGetMatrixDimensions(field.Type, out var columns, out var rows))
        {
            var columnValues = new List<string>(columns);
            for (var column = 0; column < columns; column++)
            {
                var components = new List<string>(rows);
                for (var row = 0; row < rows; row++)
                {
                    components.Add(GetPackedRegisterComponent(
                        constantBuffer.VariableName,
                        field.RegisterIndex + (uint)column,
                        (uint)row,
                        "float"));
                }

                columnValues.Add($"vec{rows}<f32>({string.Join(", ", components)})");
            }

            return $"{MapType(field.Type)}({string.Join(", ", columnValues)})";
        }

        var componentCount = GetCBufferComponentCount(field.Type);
        if (componentCount == 1)
        {
            return GetPackedRegisterComponent(constantBuffer.VariableName, field.RegisterIndex, field.ComponentIndex, field.Type);
        }

        var scalarType = GetScalarType(field.Type);
        var wgslScalarType = MapType(scalarType);
        var vectorComponents = new List<string>((int)componentCount);
        for (uint component = 0; component < componentCount; component++)
        {
            vectorComponents.Add(GetPackedRegisterComponent(
                constantBuffer.VariableName,
                field.RegisterIndex,
                field.ComponentIndex + component,
                scalarType));
        }

        return $"vec{componentCount}<{wgslScalarType}>({string.Join(", ", vectorComponents)})";
    }

    private static string GetPackedRegisterComponent(string bufferVariableName, uint registerIndex, uint componentIndex, string scalarType)
    {
        var component = "xyzw"[(int)componentIndex];
        var source = $"{bufferVariableName}._r{registerIndex}.{component}";
        return scalarType switch
        {
            "float" => $"bitcast<f32>({source})",
            "int" => $"bitcast<i32>({source})",
            "uint" => source,
            "bool" => $"({source} != 0u)",
            _ => throw new NotSupportedException($"Packed cbuffer field type '{scalarType}' is not supported.")
        };
    }

    private static bool TryTranslateConditionalExpression(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes,
        IReadOnlyList<HlslFunction>? helperFunctions,
        IReadOnlySet<string>? outParams,
        IReadOnlyList<HlslGroupSharedVariable>? groupsharedVars,
        out string translated)
    {
        translated = string.Empty;
        if (!TrySplitConditionalExpression(expression, out var condition, out var trueValue, out var falseValue))
        {
            return false;
        }

        var translatedTrueValue = TranslateExpression(trueValue, constantBuffers, shaderResources, localTypes, helperFunctions, outParams, groupsharedVars);
        var translatedFalseValue = TranslateExpression(falseValue, constantBuffers, shaderResources, localTypes, helperFunctions, outParams, groupsharedVars);
        var translatedCondition = TranslateExpression(condition, constantBuffers, shaderResources, localTypes, helperFunctions, outParams, groupsharedVars);
        if (TryGetMatchingWgslVectorSelectSize(translatedTrueValue, translatedFalseValue, out var vectorSize))
        {
            translatedCondition = $"vec{vectorSize}<bool>({CreateRepeatedExpressionList(translatedCondition, vectorSize)})";
        }

        translated = string.Concat(
            "select(",
            translatedFalseValue,
            ", ",
            translatedTrueValue,
            ", ",
            translatedCondition,
            ")");
        return true;
    }

    private static bool TryGetMatchingWgslVectorSelectSize(
        string trueValue,
        string falseValue,
        out int vectorSize)
    {
        vectorSize = 0;
        var trueSize = GetWgslVectorConstructorSize(trueValue);
        if (trueSize == 0 || trueSize != GetWgslVectorConstructorSize(falseValue))
        {
            return false;
        }

        vectorSize = trueSize;
        return true;
    }

    private static int GetWgslVectorConstructorSize(string expression)
    {
        var match = Regex.Match(expression.TrimStart(), @"^vec(?<size>[234])<");
        return match.Success ? int.Parse(match.Groups["size"].Value) : 0;
    }

    private static bool TrySplitConditionalExpression(
        string expression,
        out string condition,
        out string trueValue,
        out string falseValue)
    {
        condition = string.Empty;
        trueValue = string.Empty;
        falseValue = string.Empty;

        var questionIndex = FindTopLevelConditionalQuestion(expression);
        if (questionIndex < 0)
        {
            return false;
        }

        var colonIndex = FindMatchingConditionalColon(expression, questionIndex);
        if (colonIndex < 0)
        {
            throw new NotSupportedException("HLSL conditional expression is missing a matching ':' arm.");
        }

        condition = expression[..questionIndex].Trim();
        trueValue = expression[(questionIndex + 1)..colonIndex].Trim();
        falseValue = expression[(colonIndex + 1)..].Trim();
        if (condition.Length == 0 || trueValue.Length == 0 || falseValue.Length == 0)
        {
            throw new NotSupportedException("HLSL conditional expression requires condition, true arm, and false arm.");
        }

        return true;
    }

    private static int FindTopLevelConditionalQuestion(string expression)
    {
        var parenDepth = 0;
        var bracketDepth = 0;
        for (var i = 0; i < expression.Length; i++)
        {
            switch (expression[i])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '?' when parenDepth == 0 && bracketDepth == 0:
                    return i;
            }
        }

        return -1;
    }

    private static int FindMatchingConditionalColon(string expression, int questionIndex)
    {
        var parenDepth = 0;
        var bracketDepth = 0;
        var nestedConditionalDepth = 0;
        for (var i = questionIndex + 1; i < expression.Length; i++)
        {
            switch (expression[i])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '?' when parenDepth == 0 && bracketDepth == 0:
                    nestedConditionalDepth++;
                    break;
                case ':' when parenDepth == 0 && bracketDepth == 0:
                    if (nestedConditionalDepth == 0)
                    {
                        return i;
                    }

                    nestedConditionalDepth--;
                    break;
            }
        }

        return -1;
    }

    private static string TranslateHlslIntrinsicCalls(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        var builder = new StringBuilder();
        var searchIndex = 0;
        while (searchIndex < expression.Length)
        {
            var match = s_hlslIntrinsicCallStartRegex.Match(expression, searchIndex);
            if (!match.Success)
            {
                builder.Append(expression, searchIndex, expression.Length - searchIndex);
                break;
            }

            builder.Append(expression, searchIndex, match.Index - searchIndex);
            var name = match.Groups["name"].Value;
            var openParen = match.Index + match.Length - 1;
            var closeParen = FindMatchingParen(expression, openParen);
            if (closeParen < 0)
            {
                throw new NotSupportedException($"HLSL intrinsic '{name}' call is missing a closing parenthesis.");
            }

            var rawArguments = SplitTopLevelArguments(expression[(openParen + 1)..closeParen]);
            var arguments = new string[rawArguments.Count];
            for (var argumentIndex = 0; argumentIndex < rawArguments.Count; argumentIndex++)
            {
                arguments[argumentIndex] = TranslateExpression(rawArguments[argumentIndex], constantBuffers, shaderResources, localTypes);
            }

            builder.Append(TranslateIntrinsic(name, rawArguments, arguments, constantBuffers, localTypes));
            searchIndex = closeParen + 1;
        }

        return builder.ToString();
    }

    private static string TranslateIntrinsic(
        string name,
        IReadOnlyList<string> rawArguments,
        IReadOnlyList<string> arguments,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        switch (name.ToLowerInvariant())
        {
            case "saturate":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                if (TryGetExpressionVectorWidth(rawArguments[0], arguments[0], localTypes, constantBuffers, out var vectorWidth))
                {
                    return $"clamp({arguments[0]}, vec{vectorWidth}<f32>(0.0), vec{vectorWidth}<f32>(1.0))";
                }

                return $"clamp({arguments[0]}, 0.0, 1.0)";

            case "lerp":
                ValidateIntrinsicArgumentCount(name, arguments, 3);
                return $"mix({arguments[0]}, {arguments[1]}, {arguments[2]})";

            case "frac":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"fract({arguments[0]})";

            case "rsqrt":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"inverseSqrt({arguments[0]})";

            case "ddx":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"dpdx({arguments[0]})";

            case "ddy":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"dpdy({arguments[0]})";

            case "fwidth":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"fwidth({arguments[0]})";

            case "mad":
                ValidateIntrinsicArgumentCount(name, arguments, 3);
                return $"(({arguments[0]}) * ({arguments[1]}) + ({arguments[2]}))";

            case "mul":
                ValidateIntrinsicArgumentCount(name, arguments, 2);
                return $"({arguments[0]} * {arguments[1]})";

            case "rcp":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"(1.0 / ({arguments[0]}))";

            case "asuint":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"bitcast<u32>({arguments[0]})";

            case "asint":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"bitcast<i32>({arguments[0]})";

            case "asfloat":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"bitcast<f32>({arguments[0]})";

            case "countbits":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"countOneBits({arguments[0]})";

            case "reversebits":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"reverseBits({arguments[0]})";

            case "firstbitlow":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"firstTrailingBit({arguments[0]})";

            case "firstbithigh":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"firstLeadingBit({arguments[0]})";

            case "isnan":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"(({arguments[0]}) != ({arguments[0]}))";

            case "isinf":
                ValidateIntrinsicArgumentCount(name, arguments, 1);
                return $"(abs({arguments[0]}) > 3.402823466e+38)";

            case "abs":
            case "acos":
            case "all":
            case "any":
            case "asin":
            case "atan":
            case "ceil":
            case "cos":
            case "degrees":
            case "determinant":
            case "exp":
            case "exp2":
            case "floor":
            case "length":
            case "log":
            case "log2":
            case "normalize":
            case "radians":
            case "round":
            case "sign":
            case "sin":
            case "sqrt":
            case "tan":
            case "transpose":
            case "trunc":
                return TranslateSameNameIntrinsic(name, arguments, 1);

            case "atan2":
            case "cross":
            case "distance":
            case "dot":
            case "max":
            case "min":
            case "pow":
            case "reflect":
            case "step":
                return TranslateSameNameIntrinsic(name, arguments, 2);

            case "clamp":
            case "refract":
            case "smoothstep":
                return TranslateSameNameIntrinsic(name, arguments, 3);

            default:
                throw new NotSupportedException($"HLSL intrinsic '{name}' is not supported.");
        }
    }

    private static string TranslateSameNameIntrinsic(string name, IReadOnlyList<string> arguments, int expectedCount)
    {
        ValidateIntrinsicArgumentCount(name, arguments, expectedCount);
        return $"{name.ToLowerInvariant()}({string.Join(", ", arguments)})";
    }

    private static void ValidateIntrinsicArgumentCount(
        string name,
        IReadOnlyCollection<string> arguments,
        int expectedCount)
    {
        if (arguments.Count != expectedCount)
        {
            throw new NotSupportedException($"HLSL intrinsic '{name}' requires {expectedCount} argument(s).");
        }
    }

    private static string TranslateTextureMethodCalls(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        var builder = new StringBuilder();
        var searchIndex = 0;
        while (searchIndex < expression.Length)
        {
            var match = s_textureMethodCallStartRegex.Match(expression, searchIndex);
            if (!match.Success)
            {
                builder.Append(expression, searchIndex, expression.Length - searchIndex);
                break;
            }

            builder.Append(expression, searchIndex, match.Index - searchIndex);
            var texture = match.Groups["texture"].Value;
            var method = match.Groups["method"].Value;
            var openParen = match.Index + match.Length - 1;
            var closeParen = FindMatchingParen(expression, openParen);
            if (closeParen < 0)
            {
                throw new NotSupportedException($"HLSL Texture.{method} call is missing a closing parenthesis.");
            }

            var arguments = SplitTopLevelArguments(expression[(openParen + 1)..closeParen]);
            if (string.Equals(method, "Sample", StringComparison.Ordinal))
            {
                if (arguments.Count != 2)
                {
                    throw new NotSupportedException("HLSL Texture.Sample requires sampler and coordinate arguments.");
                }

                var sampler = arguments[0].Trim();
                var textureResource = ValidateTextureSampleResources(texture, sampler, shaderResources);
                var coordinates = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
                AppendTextureSampleCall(builder, textureResource, "textureSample", texture, sampler, coordinates);
            }
            else if (string.Equals(method, "SampleLevel", StringComparison.Ordinal))
            {
                if (arguments.Count != 3)
                {
                    throw new NotSupportedException("HLSL Texture.SampleLevel requires sampler, coordinate, and LOD arguments.");
                }

                var sampler = arguments[0].Trim();
                var textureResource = ValidateTextureSampleResources(texture, sampler, shaderResources);
                var coordinates = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
                AppendTextureSampleCall(
                    builder,
                    textureResource,
                    "textureSampleLevel",
                    texture,
                    sampler,
                    coordinates,
                    TranslateExpression(arguments[2], constantBuffers, shaderResources, localTypes));
            }
            else if (string.Equals(method, "SampleBias", StringComparison.Ordinal))
            {
                if (arguments.Count != 3)
                {
                    throw new NotSupportedException("HLSL Texture.SampleBias requires sampler, coordinate, and bias arguments.");
                }

                var sampler = arguments[0].Trim();
                var textureResource = ValidateTextureSampleResources(texture, sampler, shaderResources);
                var coordinates = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
                AppendTextureSampleCall(
                    builder,
                    textureResource,
                    "textureSampleBias",
                    texture,
                    sampler,
                    coordinates,
                    TranslateExpression(arguments[2], constantBuffers, shaderResources, localTypes));
            }
            else if (string.Equals(method, "SampleGrad", StringComparison.Ordinal))
            {
                if (arguments.Count != 4)
                {
                    throw new NotSupportedException("HLSL Texture.SampleGrad requires sampler, coordinate, ddx, and ddy arguments.");
                }

                var sampler = arguments[0].Trim();
                var textureResource = ValidateTextureSampleResources(texture, sampler, shaderResources);
                var coordinates = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
                var ddx = TranslateExpression(arguments[2], constantBuffers, shaderResources, localTypes);
                var ddy = TranslateExpression(arguments[3], constantBuffers, shaderResources, localTypes);
                if (textureResource.Kind == HlslShaderResourceKind.Texture2DArray)
                {
                    ddx = AppendVectorMemberAccess(ddx, "xy");
                    ddy = AppendVectorMemberAccess(ddy, "xy");
                }

                AppendTextureSampleCall(
                    builder,
                    textureResource,
                    "textureSampleGrad",
                    texture,
                    sampler,
                    coordinates,
                    ddx,
                    ddy);
            }
            else if (string.Equals(method, "SampleCmp", StringComparison.Ordinal) ||
                string.Equals(method, "SampleCmpLevelZero", StringComparison.Ordinal))
            {
                if (arguments.Count != 3)
                {
                    throw new NotSupportedException($"HLSL Texture.{method} requires sampler, coordinate, and compare-value arguments.");
                }

                var sampler = arguments[0].Trim();
                var textureResource = ValidateTextureComparisonSampleResources(texture, sampler, shaderResources);
                var coordinates = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
                var wgslFn = string.Equals(method, "SampleCmpLevelZero", StringComparison.Ordinal)
                    ? "textureSampleCompareLevel"
                    : "textureSampleCompare";
                AppendTextureSampleCall(
                    builder,
                    textureResource,
                    wgslFn,
                    texture,
                    sampler,
                    coordinates,
                    TranslateExpression(arguments[2], constantBuffers, shaderResources, localTypes));
            }
            else
            {
                var textureResource = ValidateTextureResource(texture, shaderResources);
                if (textureResource.Kind == HlslShaderResourceKind.Texture2DMS)
                {
                    if (arguments.Count is not (2 or 3))
                    {
                        throw new NotSupportedException("HLSL Texture2DMS.Load requires coordinate and sample-index arguments.");
                    }

                    var coord = TranslateExpression(arguments[0], constantBuffers, shaderResources, localTypes);
                    var sampleIndex = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
                    if (arguments.Count == 3)
                    {
                        coord = $"({coord} + {TranslateExpression(arguments[2], constantBuffers, shaderResources, localTypes)})";
                    }

                    builder
                        .Append("textureLoad(")
                        .Append(texture)
                        .Append(", ")
                        .Append(coord)
                        .Append(", ")
                        .Append(sampleIndex)
                        .Append(')');
                }
                else if (textureResource.Kind == HlslShaderResourceKind.Texture1D)
                {
                    if (arguments.Count is not (1 or 2))
                    {
                        throw new NotSupportedException("HLSL Texture1D.Load requires a location argument and optional texel offset.");
                    }

                    var location = TranslateExpression(arguments[0], constantBuffers, shaderResources, localTypes);
                    var coordX = AppendVectorMemberAccess(location, "x");
                    if (arguments.Count == 2)
                    {
                        coordX = $"({coordX} + {TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes)})";
                    }

                    builder
                        .Append("textureLoad(")
                        .Append(texture)
                        .Append(", ")
                        .Append(coordX)
                        .Append(", ")
                        .Append(AppendVectorMemberAccess(location, "y"))
                        .Append(')');
                }
                else
                {
                    if (arguments.Count is not (1 or 2))
                    {
                        throw new NotSupportedException("HLSL Texture.Load requires a location argument and optional texel offset.");
                    }

                    var location = TranslateExpression(arguments[0], constantBuffers, shaderResources, localTypes);
                    var coordinates = textureResource.Kind == HlslShaderResourceKind.Texture3D
                        ? AppendVectorMemberAccess(location, "xyz")
                        : AppendVectorMemberAccess(location, "xy");
                    if (arguments.Count == 2)
                    {
                        coordinates = $"({coordinates} + {TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes)})";
                    }

                    builder
                        .Append("textureLoad(")
                        .Append(texture)
                        .Append(", ")
                        .Append(coordinates)
                        .Append(", ");
                    if (textureResource.Kind == HlslShaderResourceKind.Texture2DArray)
                    {
                        builder
                            .Append("i32(")
                            .Append(AppendVectorMemberAccess(location, "z"))
                            .Append("), ")
                            .Append(AppendVectorMemberAccess(location, "w"));
                    }
                    else if (textureResource.Kind == HlslShaderResourceKind.Texture3D)
                    {
                        builder.Append(AppendVectorMemberAccess(location, "w"));
                    }
                    else
                    {
                        builder.Append(AppendVectorMemberAccess(location, "z"));
                    }

                    builder.Append(')');
                }
            }

            searchIndex = closeParen + 1;
        }

        return builder.ToString();
    }

    private static string TranslateRwTexture2DReadIndexers(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        var builder = new StringBuilder();
        var searchIndex = 0;
        while (searchIndex < expression.Length)
        {
            var match = Regex.Match(expression[searchIndex..], @"\b(?<texture>[A-Za-z_]\w*)\s*\[");
            if (!match.Success)
            {
                builder.Append(expression, searchIndex, expression.Length - searchIndex);
                break;
            }

            var matchIndex = searchIndex + match.Index;
            var texture = match.Groups["texture"].Value;
            var openBracket = matchIndex + match.Length - 1;
            var closeBracket = FindMatchingBracket(expression, openBracket);
            if (closeBracket < 0)
            {
                throw new NotSupportedException($"HLSL RWTexture2D indexer '{texture}' is missing a closing bracket.");
            }

            if (FindRwTexture2DResource(texture, shaderResources) is null)
            {
                builder.Append(expression, searchIndex, closeBracket + 1 - searchIndex);
                searchIndex = closeBracket + 1;
                continue;
            }

            builder.Append(expression, searchIndex, matchIndex - searchIndex);
            builder
                .Append("textureLoad(")
                .Append(texture)
                .Append(", ")
                .Append(TranslateExpression(expression[(openBracket + 1)..closeBracket], constantBuffers, shaderResources, localTypes))
                .Append(')');
            searchIndex = closeBracket + 1;
        }

        return builder.ToString();
    }

    private static void AppendTextureSampleCall(
        StringBuilder builder,
        HlslShaderResource textureResource,
        string wgslFunction,
        string texture,
        string sampler,
        string coordinates,
        params string[] additionalArguments)
    {
        builder
            .Append(wgslFunction)
            .Append('(')
            .Append(texture)
            .Append(", ")
            .Append(sampler)
            .Append(", ");

        if (textureResource.Kind == HlslShaderResourceKind.Texture2DArray)
        {
            builder
                .Append(AppendVectorMemberAccess(coordinates, "xy"))
                .Append(", i32(")
                .Append(AppendVectorMemberAccess(coordinates, "z"))
                .Append(')');
        }
        else if (textureResource.Kind == HlslShaderResourceKind.TextureCubeArray)
        {
            builder
                .Append(AppendVectorMemberAccess(coordinates, "xyz"))
                .Append(", i32(")
                .Append(AppendVectorMemberAccess(coordinates, "w"))
                .Append(')');
        }
        else
        {
            builder.Append(coordinates);
        }

        foreach (var argument in additionalArguments)
        {
            builder
                .Append(", ")
                .Append(argument);
        }

        builder.Append(')');
    }

    private static string TranslateByteAddressBufferReadMethodCalls(
        string expression,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        var builder = new StringBuilder();
        var searchIndex = 0;
        while (searchIndex < expression.Length)
        {
            var match = s_byteAddressBufferMethodCallStartRegex.Match(expression, searchIndex);
            if (!match.Success)
            {
                builder.Append(expression, searchIndex, expression.Length - searchIndex);
                break;
            }

            builder.Append(expression, searchIndex, match.Index - searchIndex);
            var buffer = match.Groups["buffer"].Value;
            var method = match.Groups["method"].Value;
            var openParen = match.Index + match.Length - 1;
            var closeParen = FindMatchingParen(expression, openParen);
            if (closeParen < 0)
            {
                throw new NotSupportedException($"HLSL ByteAddressBuffer.{method} call is missing a closing parenthesis.");
            }

            var resource = FindByteAddressBufferResource(buffer, shaderResources);
            if (resource is null)
            {
                if (string.Equals(method, "Load", StringComparison.Ordinal))
                {
                    builder.Append(expression, match.Index, closeParen + 1 - match.Index);
                    searchIndex = closeParen + 1;
                    continue;
                }

                throw new NotSupportedException("HLSL ByteAddressBuffer load methods require a declared ByteAddressBuffer or RWByteAddressBuffer resource.");
            }

            var arguments = SplitTopLevelArguments(expression[(openParen + 1)..closeParen]);
            if (arguments.Count != 1)
            {
                throw new NotSupportedException($"HLSL ByteAddressBuffer.{method} requires one byte-offset argument.");
            }

            var baseIndex = TranslateByteAddressBufferIndex(arguments[0], constantBuffers, shaderResources, localTypes);
            var componentCount = GetByteAddressBufferComponentCount(method);
            if (componentCount == 1)
            {
                builder.Append(TranslateByteAddressBufferRead(buffer, baseIndex, resource.Kind));
            }
            else
            {
                builder
                    .Append("vec")
                    .Append(componentCount)
                    .Append("<u32>(");

                for (var component = 0; component < componentCount; component++)
                {
                    if (component > 0)
                    {
                        builder.Append(", ");
                    }

                    builder.Append(TranslateByteAddressBufferRead(
                        buffer,
                        AddByteAddressBufferComponentOffset(baseIndex, component),
                        resource.Kind));
                }

                builder.Append(')');
            }

            searchIndex = closeParen + 1;
        }

        return builder.ToString();
    }

    private static bool TryTranslateByteAddressBufferStoreStatement(
        StringBuilder builder,
        string statement,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        var match = s_byteAddressBufferStoreStatementRegex.Match(statement);
        if (!match.Success)
        {
            return false;
        }

        var buffer = match.Groups["buffer"].Value;
        var method = match.Groups["method"].Value;
        ValidateByteAddressBufferResource(buffer, shaderResources, requireWritable: true);

        var arguments = SplitTopLevelArguments(match.Groups["arguments"].Value);
        if (arguments.Count != 2)
        {
            throw new NotSupportedException($"HLSL RWByteAddressBuffer.{method} requires byte-offset and value arguments.");
        }

        var baseIndex = TranslateByteAddressBufferIndex(arguments[0], constantBuffers, shaderResources, localTypes);
        var value = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
        var componentCount = GetByteAddressBufferComponentCount(method);
        for (var component = 0; component < componentCount; component++)
        {
            builder
                .Append("    ")
                .Append("atomicStore(&")
                .Append(buffer)
                .Append('[')
                .Append(AddByteAddressBufferComponentOffset(baseIndex, component))
                .Append("], ");

            if (componentCount == 1)
            {
                builder.Append(value);
            }
            else
            {
                builder.Append(AppendVectorMemberAccess(value, GetVectorComponentName(component)));
            }

            builder.Append(");\n");
        }

        return true;
    }

    private static bool TryTranslateRwTexture2DWriteStatement(
        StringBuilder builder,
        string statement,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        var match = Regex.Match(
            statement,
            @"^(?<texture>[A-Za-z_]\w*)\s*\[\s*(?<coordinates>.+)\s*\]\s*=\s*(?<value>.+)$",
            RegexOptions.Singleline);
        if (!match.Success)
        {
            return false;
        }

        var texture = match.Groups["texture"].Value;
        if (FindRwTexture2DResource(texture, shaderResources) is null)
        {
            return false;
        }

        var coordinates = TranslateExpression(match.Groups["coordinates"].Value, constantBuffers, shaderResources, localTypes);
        var value = TranslateExpression(match.Groups["value"].Value, constantBuffers, shaderResources, localTypes);
        builder
            .Append("    textureStore(")
            .Append(texture)
            .Append(", ")
            .Append(coordinates)
            .Append(", ")
            .Append(value)
            .Append(");\n");
        return true;
    }

    private static bool TryTranslateClipStatement(
        StringBuilder builder,
        string statement,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes,
        bool allowDiscard)
    {
        var match = Regex.Match(
            statement,
            @"^clip\s*\((?<argument>.*)\)$",
            RegexOptions.Singleline);
        if (!match.Success)
        {
            return false;
        }

        if (!allowDiscard)
        {
            throw new NotSupportedException("HLSL clip(...) is currently supported only in pixel shaders.");
        }

        var argument = match.Groups["argument"].Value.Trim();
        if (argument.Length == 0)
        {
            throw new NotSupportedException("HLSL clip(...) requires one argument.");
        }

        var value = TranslateExpression(argument, constantBuffers, shaderResources, localTypes);
        var hasVectorWidth = TryGetExpressionVectorWidth(argument, value, localTypes, constantBuffers, out var vectorWidth);
        builder.Append("    if (");
        if (!hasVectorWidth)
        {
            builder
                .Append('(')
                .Append(value)
                .Append(") < 0.0");
        }
        else
        {
            builder
                .Append("any((")
                .Append(value)
                .Append(") < vec")
                .Append(vectorWidth)
                .Append("<f32>(0.0))");
        }

        builder.Append(") {\n        discard;\n    }\n");
        return true;
    }

    private static bool TryGetExpressionVectorWidth(
        string hlslArgument,
        string wgslValue,
        IReadOnlyDictionary<string, string>? localTypes,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        out int vectorWidth)
    {
        vectorWidth = 0;
        var vectorConstructor = Regex.Match(
            wgslValue,
            @"^\s*vec(?<width>[234])<",
            RegexOptions.Singleline);
        if (vectorConstructor.Success)
        {
            vectorWidth = int.Parse(vectorConstructor.Groups["width"].Value);
            return true;
        }

        var hlslConstructor = Regex.Match(
            hlslArgument,
            @"^\s*(?:float|half|double|int|uint|bool)(?<width>[234])\s*\(",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (hlslConstructor.Success)
        {
            vectorWidth = int.Parse(hlslConstructor.Groups["width"].Value);
            return true;
        }

        var swizzle = Regex.Match(
            hlslArgument,
            @"\.(?<swizzle>[xyzwrgba]{2,4})\s*$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (swizzle.Success)
        {
            vectorWidth = swizzle.Groups["swizzle"].Value.Length;
            return true;
        }

        if (TryGetExpressionType(hlslArgument, wgslValue, localTypes, constantBuffers, out var type) &&
            TryGetHlslVectorWidth(type, out vectorWidth))
        {
            return true;
        }

        return false;
    }

    private static bool TryGetExpressionType(
        string hlslArgument,
        string wgslValue,
        IReadOnlyDictionary<string, string>? localTypes,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        out string type)
    {
        type = string.Empty;
        var hlslIdentifier = Regex.Match(
            hlslArgument.Trim(),
            @"^(?<name>[A-Za-z_]\w*)$",
            RegexOptions.Singleline);
        if (hlslIdentifier.Success &&
            localTypes is not null &&
            localTypes.TryGetValue(hlslIdentifier.Groups["name"].Value, out var localType))
        {
            type = localType;
            return true;
        }

        if (hlslIdentifier.Success)
        {
            var fieldName = hlslIdentifier.Groups["name"].Value;
            for (var constantBufferIndex = 0; constantBufferIndex < constantBuffers.Count; constantBufferIndex++)
            {
                var constantBuffer = constantBuffers[constantBufferIndex];
                if (TryGetConstantBufferField(constantBuffer.Fields, fieldName, out var matchingField))
                {
                    type = matchingField.Type;
                    return true;
                }
            }
        }

        var cbufferField = Regex.Match(
            wgslValue.Trim(),
            @"^(?<buffer>[A-Za-z_]\w*)\.(?<field>[A-Za-z_]\w*)$",
            RegexOptions.Singleline);
        if (cbufferField.Success)
        {
            var buffer = cbufferField.Groups["buffer"].Value;
            var field = cbufferField.Groups["field"].Value;
            for (var constantBufferIndex = 0; constantBufferIndex < constantBuffers.Count; constantBufferIndex++)
            {
                var constantBuffer = constantBuffers[constantBufferIndex];
                if (!string.Equals(constantBuffer.VariableName, buffer, StringComparison.Ordinal))
                {
                    continue;
                }

                if (TryGetConstantBufferField(constantBuffer.Fields, field, out var matchingField))
                {
                    type = matchingField.Type;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetConstantBufferField(
        IReadOnlyList<HlslConstantBufferField> fields,
        string fieldName,
        out HlslConstantBufferField field)
    {
        for (var fieldIndex = 0; fieldIndex < fields.Count; fieldIndex++)
        {
            var candidate = fields[fieldIndex];
            if (string.Equals(candidate.Name, fieldName, StringComparison.Ordinal))
            {
                field = candidate;
                return true;
            }
        }

        field = default!;
        return false;
    }

    private static bool TryGetHlslVectorWidth(string type, out int vectorWidth)
    {
        vectorWidth = 0;
        var match = Regex.Match(type, @"^(?:float|half|double|int|uint|bool)(?<width>[234])$");
        if (!match.Success)
        {
            return false;
        }

        vectorWidth = int.Parse(match.Groups["width"].Value);
        return true;
    }

    private static bool TryTranslateByteAddressBufferInterlockedStatement(
        StringBuilder builder,
        string statement,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        var match = s_byteAddressBufferInterlockedStatementRegex.Match(statement);
        if (!match.Success)
        {
            return false;
        }

        var buffer = match.Groups["buffer"].Value;
        var method = match.Groups["method"].Value;
        ValidateByteAddressBufferResource(buffer, shaderResources, requireWritable: true);

        var arguments = SplitTopLevelArguments(match.Groups["arguments"].Value);
        if (string.Equals(method, "InterlockedCompareExchange", StringComparison.Ordinal))
        {
            return TryTranslateByteAddressBufferCompareExchangeStatement(
                builder,
                buffer,
                arguments,
                constantBuffers,
                shaderResources,
                localTypes);
        }

        if (arguments.Count is not (2 or 3))
        {
            throw new NotSupportedException($"HLSL RWByteAddressBuffer.{method} requires byte-offset, value, and optional original-value arguments.");
        }

        var baseIndex = TranslateByteAddressBufferIndex(arguments[0], constantBuffers, shaderResources, localTypes);
        var value = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
        var operation = TranslateByteAddressBufferInterlockedOperation(method);

        builder.Append("    ");
        if (arguments.Count == 3)
        {
            var original = arguments[2].Trim();
            if (!Regex.IsMatch(original, @"^[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*$"))
            {
                throw new NotSupportedException($"HLSL RWByteAddressBuffer.{method} original-value argument must be assignable.");
            }

            builder
                .Append(original)
                .Append(" = ");
        }

        builder
            .Append(operation)
            .Append("(&")
            .Append(buffer)
            .Append('[')
            .Append(baseIndex)
            .Append("], ")
            .Append(value)
            .Append(");\n");

        return true;
    }

    private static bool TryTranslateByteAddressBufferCompareExchangeStatement(
        StringBuilder builder,
        string buffer,
        IReadOnlyList<string> arguments,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        if (arguments.Count != 4)
        {
            throw new NotSupportedException("HLSL RWByteAddressBuffer.InterlockedCompareExchange requires byte-offset, compare-value, value, and original-value arguments.");
        }

        var original = ValidateAssignableByteAddressBufferInterlockedOriginal("InterlockedCompareExchange", arguments[3]);
        var baseIndex = TranslateByteAddressBufferIndex(arguments[0], constantBuffers, shaderResources, localTypes);
        var compare = TranslateExpression(arguments[1], constantBuffers, shaderResources, localTypes);
        var value = TranslateExpression(arguments[2], constantBuffers, shaderResources, localTypes);
        builder
            .Append("    ")
            .Append(original)
            .Append(" = atomicCompareExchangeWeak(&")
            .Append(buffer)
            .Append('[')
            .Append(baseIndex)
            .Append("], ")
            .Append(compare)
            .Append(", ")
            .Append(value)
            .Append(").old_value;\n");

        return true;
    }

    private static string TranslateByteAddressBufferRead(
        string buffer,
        string index,
        HlslShaderResourceKind resourceKind)
    {
        return resourceKind == HlslShaderResourceKind.RWByteAddressBuffer
            ? $"atomicLoad(&{buffer}[{index}])"
            : $"{buffer}[{index}]";
    }

    private static string TranslateByteAddressBufferInterlockedOperation(string method)
    {
        return method switch
        {
            "InterlockedAdd" => "atomicAdd",
            "InterlockedAnd" => "atomicAnd",
            "InterlockedOr" => "atomicOr",
            "InterlockedXor" => "atomicXor",
            "InterlockedMin" => "atomicMin",
            "InterlockedMax" => "atomicMax",
            "InterlockedExchange" => "atomicExchange",
            _ => throw new NotSupportedException($"HLSL RWByteAddressBuffer method '{method}' is not supported.")
        };
    }

    private static string ValidateAssignableByteAddressBufferInterlockedOriginal(string method, string argument)
    {
        var original = argument.Trim();
        if (!Regex.IsMatch(original, @"^[A-Za-z_]\w*(?:(?:\[[^\]]+\])|(?:\.[A-Za-z_]\w*))*$"))
        {
            throw new NotSupportedException($"HLSL RWByteAddressBuffer.{method} original-value argument must be assignable.");
        }

        return original;
    }

    private static string TranslateByteAddressBufferIndex(
        string byteOffset,
        IReadOnlyList<HlslConstantBuffer> constantBuffers,
        IReadOnlyList<HlslShaderResource> shaderResources,
        IReadOnlyDictionary<string, string>? localTypes)
    {
        return $"(({TranslateExpression(byteOffset, constantBuffers, shaderResources, localTypes)}) / 4u)";
    }

    private static string AddByteAddressBufferComponentOffset(string baseIndex, int component)
    {
        return component == 0 ? baseIndex : $"({baseIndex} + {component}u)";
    }

    private static int GetByteAddressBufferComponentCount(string method)
    {
        return method switch
        {
            "Load" or "Store" => 1,
            "Load2" or "Store2" => 2,
            "Load3" or "Store3" => 3,
            "Load4" or "Store4" => 4,
            _ => throw new NotSupportedException($"HLSL ByteAddressBuffer method '{method}' is not supported.")
        };
    }

    private static string GetVectorComponentName(int component)
    {
        return component switch
        {
            0 => "x",
            1 => "y",
            2 => "z",
            3 => "w",
            _ => throw new ArgumentOutOfRangeException(nameof(component), component, null)
        };
    }

    private static int FindMatchingParen(string expression, int openParen)
    {
        var depth = 0;
        for (var i = openParen; i < expression.Length; i++)
        {
            if (expression[i] == '(')
            {
                depth++;
            }
            else if (expression[i] == ')')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static int FindMatchingBracket(string expression, int openBracket)
    {
        var depth = 0;
        for (var i = openBracket; i < expression.Length; i++)
        {
            if (expression[i] == '[')
            {
                depth++;
            }
            else if (expression[i] == ']')
            {
                depth--;
                if (depth == 0)
                {
                    return i;
                }
            }
        }

        return -1;
    }

    private static bool UsesRwTexture2DRead(string source, string texture)
    {
        var pattern = $@"\b{Regex.Escape(texture)}\s*\[";
        foreach (Match match in Regex.Matches(source, pattern))
        {
            var lineStart = source.LastIndexOfAny(new[] { ';', '{', '}' }, Math.Max(0, match.Index - 1));
            var statementStart = lineStart < 0 ? 0 : lineStart + 1;
            var statementEnd = source.IndexOf(';', match.Index);
            if (statementEnd < 0)
            {
                statementEnd = source.Length;
            }

            var assignment = FindAssignmentOperator(source, statementStart, statementEnd);
            if (assignment >= 0 && (statementEnd < 0 || assignment < statementEnd))
            {
                var beforeAssignment = source[statementStart..assignment];
                if (beforeAssignment.Contains(match.Value, StringComparison.Ordinal))
                {
                    continue;
                }
            }

            return true;
        }

        return false;
    }

    private static int FindAssignmentOperator(string source, int start, int end)
    {
        var parenDepth = 0;
        var bracketDepth = 0;
        for (var i = start; i < end; i++)
        {
            switch (source[i])
            {
                case '(':
                    parenDepth++;
                    break;
                case ')':
                    parenDepth--;
                    break;
                case '[':
                    bracketDepth++;
                    break;
                case ']':
                    bracketDepth--;
                    break;
                case '=' when parenDepth == 0 && bracketDepth == 0:
                    var previous = i > start ? source[i - 1] : '\0';
                    var next = i + 1 < end ? source[i + 1] : '\0';
                    if (previous is '=' or '!' or '<' or '>' or '+' or '-' or '*' or '/' or '%' or '&' or '|' or '^' ||
                        next is '=' or '>')
                    {
                        continue;
                    }

                    return i;
            }
        }

        return -1;
    }

    private static List<string> SplitTopLevelArguments(string argumentText)
    {
        var arguments = new List<string>();
        var start = 0;
        var depth = 0;
        for (var i = 0; i < argumentText.Length; i++)
        {
            var current = argumentText[i];
            if (current == '(')
            {
                depth++;
            }
            else if (current == ')')
            {
                depth--;
            }
            else if (current == ',' && depth == 0)
            {
                arguments.Add(argumentText[start..i]);
                start = i + 1;
            }
        }

        arguments.Add(argumentText[start..]);
        return arguments;
    }

    private static HlslShaderResource ValidateTextureSampleResources(
        string texture,
        string sampler,
        IReadOnlyList<HlslShaderResource> shaderResources)
    {
        var textureResource = FindTextureResource(texture, shaderResources);
        if (textureResource is null ||
            textureResource.Kind == HlslShaderResourceKind.Texture2DMS ||
            !shaderResources.Any(resource =>
                resource.Kind == HlslShaderResourceKind.SamplerState &&
                string.Equals(resource.Name, sampler, StringComparison.Ordinal)))
        {
            throw new NotSupportedException("HLSL texture sampling requires declared Texture1D/2D/2DArray/Cube/CubeArray/3D and SamplerState resources.");
        }

        return textureResource;
    }

    private static HlslShaderResource ValidateTextureComparisonSampleResources(
        string texture,
        string sampler,
        IReadOnlyList<HlslShaderResource> shaderResources)
    {
        var textureResource = FindTextureResource(texture, shaderResources);
        if (textureResource is null ||
            textureResource.Kind is not (HlslShaderResourceKind.Texture2D or HlslShaderResourceKind.Texture2DArray or HlslShaderResourceKind.TextureCube or HlslShaderResourceKind.TextureCubeArray) ||
            !textureResource.UsesComparisonSampling ||
            !shaderResources.Any(resource =>
                resource.Kind == HlslShaderResourceKind.SamplerComparisonState &&
                string.Equals(resource.Name, sampler, StringComparison.Ordinal)))
        {
            throw new NotSupportedException("HLSL texture comparison sampling requires declared Texture2D, Texture2DArray, TextureCube, or TextureCubeArray and SamplerComparisonState resources.");
        }

        return textureResource;
    }

    private static HlslShaderResource ValidateTextureResource(
        string texture,
        IReadOnlyList<HlslShaderResource> shaderResources)
    {
        var textureResource = FindTextureResource(texture, shaderResources);
        if (textureResource is null)
        {
            throw new NotSupportedException("HLSL texture Load requires a declared Texture1D, Texture2D, Texture2DArray, Texture2DMS, or Texture3D resource.");
        }

        return textureResource;
    }

    private static void ValidateByteAddressBufferResource(
        string buffer,
        IReadOnlyList<HlslShaderResource> shaderResources,
        bool requireWritable)
    {
        var resource = FindByteAddressBufferResource(buffer, shaderResources);
        if (resource is null)
        {
            throw new NotSupportedException("HLSL ByteAddressBuffer methods require a declared ByteAddressBuffer or RWByteAddressBuffer resource.");
        }

        if (requireWritable && resource.Kind != HlslShaderResourceKind.RWByteAddressBuffer)
        {
            throw new NotSupportedException("HLSL RWByteAddressBuffer.Store methods require a declared RWByteAddressBuffer resource.");
        }
    }

    private static HlslShaderResource? FindByteAddressBufferResource(
        string buffer,
        IReadOnlyList<HlslShaderResource> shaderResources)
    {
        for (var resourceIndex = 0; resourceIndex < shaderResources.Count; resourceIndex++)
        {
            var resource = shaderResources[resourceIndex];
            if (string.Equals(resource.Name, buffer, StringComparison.Ordinal) &&
                resource.Kind is HlslShaderResourceKind.ByteAddressBuffer or HlslShaderResourceKind.RWByteAddressBuffer)
            {
                return resource;
            }
        }

        return null;
    }

    private static HlslShaderResource? FindRwTexture2DResource(
        string texture,
        IReadOnlyList<HlslShaderResource> shaderResources)
    {
        for (var resourceIndex = 0; resourceIndex < shaderResources.Count; resourceIndex++)
        {
            var resource = shaderResources[resourceIndex];
            if (resource.Kind == HlslShaderResourceKind.RWTexture2D &&
                string.Equals(resource.Name, texture, StringComparison.Ordinal))
            {
                return resource;
            }
        }

        return null;
    }

    private static HlslShaderResource? FindTextureResource(
        string texture,
        IReadOnlyList<HlslShaderResource> shaderResources)
    {
        for (var resourceIndex = 0; resourceIndex < shaderResources.Count; resourceIndex++)
        {
            var resource = shaderResources[resourceIndex];
            if ((resource.Kind is HlslShaderResourceKind.Texture1D or
                    HlslShaderResourceKind.Texture2D or
                    HlslShaderResourceKind.Texture2DArray or
                    HlslShaderResourceKind.Texture2DMS or
                    HlslShaderResourceKind.TextureCube or
                    HlslShaderResourceKind.TextureCubeArray or
                    HlslShaderResourceKind.Texture3D) &&
                string.Equals(resource.Name, texture, StringComparison.Ordinal))
            {
                return resource;
            }
        }

        return null;
    }

    private static string CreateRepeatedExpressionList(string expression, int count)
    {
        var builder = new StringBuilder(expression.Length * count + Math.Max(0, (count - 1) * 2));
        for (var index = 0; index < count; index++)
        {
            if (index != 0)
            {
                builder.Append(", ");
            }

            builder.Append(expression);
        }

        return builder.ToString();
    }

    private static string AppendVectorMemberAccess(string expression, string member)
    {
        return Regex.IsMatch(expression, @"^[A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*$")
            ? $"{expression}.{member}"
            : $"({expression}).{member}";
    }

    private static Dictionary<string, uint> CreateUserSemanticLocationMap(IReadOnlyList<HlslField> fields)
    {
        var locations = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var baseOffsets = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var nextLocation = 0u;
        for (var fieldIndex = 0; fieldIndex < fields.Count; fieldIndex++)
        {
            AddUserSemanticLocation(fields[fieldIndex].Semantic, locations, baseOffsets, ref nextLocation);
        }

        return locations;
    }

    private static Dictionary<string, uint> CreateParameterSemanticLocationMap(IReadOnlyList<HlslParameter> parameters)
    {
        var locations = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var baseOffsets = new Dictionary<string, uint>(StringComparer.OrdinalIgnoreCase);
        var nextLocation = 0u;
        for (var parameterIndex = 0; parameterIndex < parameters.Count; parameterIndex++)
        {
            AddUserSemanticLocation(parameters[parameterIndex].Semantic, locations, baseOffsets, ref nextLocation);
        }

        return locations;
    }

    private static void AddUserSemanticLocation(
        string? semantic,
        Dictionary<string, uint> locations,
        Dictionary<string, uint> baseOffsets,
        ref uint nextLocation)
    {
        if (string.IsNullOrWhiteSpace(semantic) || IsBuiltinSemantic(semantic))
        {
            return;
        }

        var baseName = GetUserSemanticBaseName(semantic);
        if (!baseOffsets.TryGetValue(baseName, out var baseOffset))
        {
            baseOffset = nextLocation;
            baseOffsets[baseName] = baseOffset;
        }

        var location = baseOffset + GetSemanticIndex(semantic);
        locations[GetUserSemanticKey(semantic)] = location;
        nextLocation = Math.Max(nextLocation, location + 1);
    }

    private static string GetFieldAttribute(string semantic, IReadOnlyDictionary<string, uint> semanticLocations)
    {
        if (IsSystemSemantic(semantic, "SV_Position"))
        {
            return "@builtin(position)";
        }

        if (IsSystemSemantic(semantic, "SV_VertexID"))
        {
            return "@builtin(vertex_index)";
        }

        if (IsSystemSemantic(semantic, "SV_InstanceID"))
        {
            return "@builtin(instance_index)";
        }

        if (IsSystemSemantic(semantic, "SV_IsFrontFace"))
        {
            return "@builtin(front_facing)";
        }

        if (IsSystemSemantic(semantic, "SV_DispatchThreadID"))
        {
            return "@builtin(global_invocation_id)";
        }

        if (IsSystemSemantic(semantic, "SV_GroupID"))
        {
            return "@builtin(workgroup_id)";
        }

        if (IsSystemSemantic(semantic, "SV_GroupThreadID"))
        {
            return "@builtin(local_invocation_id)";
        }

        if (IsSystemSemantic(semantic, "SV_GroupIndex"))
        {
            return "@builtin(local_invocation_index)";
        }

        if (IsSystemSemantic(semantic, "SV_Target"))
        {
            return $"@location({GetSemanticIndex(semantic)})";
        }

        if (IsSystemSemantic(semantic, "SV_Depth"))
        {
            return "@builtin(frag_depth)";
        }

        if (IsBuiltinSemantic(semantic))
        {
            throw new NotSupportedException($"Unsupported HLSL system-value semantic '{semantic}'.");
        }

        if (!semanticLocations.TryGetValue(GetUserSemanticKey(semantic), out var location))
        {
            throw new NotSupportedException($"HLSL semantic '{semantic}' was not assigned a WGSL location.");
        }

        return $"@location({location})";
    }

    private static string GetParameterAttribute(string semantic, IReadOnlyDictionary<string, uint> semanticLocations)
    {
        if (IsSystemSemantic(semantic, "SV_Position"))
        {
            return "@builtin(position)";
        }

        if (IsSystemSemantic(semantic, "SV_VertexID"))
        {
            return "@builtin(vertex_index)";
        }

        if (IsSystemSemantic(semantic, "SV_InstanceID"))
        {
            return "@builtin(instance_index)";
        }

        if (IsSystemSemantic(semantic, "SV_IsFrontFace"))
        {
            return "@builtin(front_facing)";
        }

        if (IsSystemSemantic(semantic, "SV_DispatchThreadID"))
        {
            return "@builtin(global_invocation_id)";
        }

        if (IsSystemSemantic(semantic, "SV_GroupID"))
        {
            return "@builtin(workgroup_id)";
        }

        if (IsSystemSemantic(semantic, "SV_GroupThreadID"))
        {
            return "@builtin(local_invocation_id)";
        }

        if (IsSystemSemantic(semantic, "SV_GroupIndex"))
        {
            return "@builtin(local_invocation_index)";
        }

        if (!semanticLocations.TryGetValue(GetUserSemanticKey(semantic), out var location))
        {
            throw new NotSupportedException($"HLSL semantic '{semantic}' was not assigned a WGSL location.");
        }

        return $"@location({location})";
    }

    private static bool IsBuiltinSemantic(string semantic)
    {
        return semantic.StartsWith("SV_", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSystemSemantic(string? semantic, string expected)
    {
        if (string.IsNullOrWhiteSpace(semantic))
        {
            return false;
        }

        return semantic.StartsWith(expected, StringComparison.OrdinalIgnoreCase);
    }

    private static uint GetSemanticIndex(string? semantic)
    {
        if (string.IsNullOrWhiteSpace(semantic))
        {
            return 0;
        }

        var match = Regex.Match(semantic, @"(?<index>\d+)$");
        return match.Success ? uint.Parse(match.Groups["index"].Value) : 0u;
    }

    private static string GetUserSemanticKey(string semantic)
    {
        return $"{GetUserSemanticBaseName(semantic)}{GetSemanticIndex(semantic)}";
    }

    private static string GetUserSemanticBaseName(string semantic)
    {
        return Regex.Replace(semantic, @"\d+$", string.Empty).ToUpperInvariant();
    }

    private static string MapTypeOrIdentifier(string type)
    {
        return IsKnownScalarOrVectorType(type) ? MapType(type) : type;
    }

    private static string MapResourceElementType(
        string type,
        IReadOnlyDictionary<string, HlslStruct> structs)
    {
        return IsKnownScalarOrVectorType(type)
            ? MapType(type)
            : structs.ContainsKey(type)
                ? type
                : throw new NotSupportedException($"Unsupported HLSL buffer resource element type '{type}'.");
    }

    private static string MapStorageTextureFormat(string type)
    {
        return type switch
        {
            "float" => "r32float",
            "float4" => "rgba8unorm",
            "uint" => "r32uint",
            "uint4" => "rgba32uint",
            "int" => "r32sint",
            "int4" => "rgba32sint",
            _ => throw new NotSupportedException($"Unsupported HLSL RWTexture2D element type '{type}'.")
        };
    }

    private static string MapType(string type)
    {
        return type switch
        {
            "bool" => "bool",
            "float" or "half" => "f32",
            "float2" or "half2" => "vec2<f32>",
            "float3" or "half3" => "vec3<f32>",
            "float4" or "half4" => "vec4<f32>",
            "float2x2" => "mat2x2<f32>",
            "float2x3" => "mat2x3<f32>",
            "float2x4" => "mat2x4<f32>",
            "float3x2" => "mat3x2<f32>",
            "float3x3" => "mat3x3<f32>",
            "float3x4" => "mat3x4<f32>",
            "float4x2" => "mat4x2<f32>",
            "float4x3" => "mat4x3<f32>",
            "float4x4" or "matrix" => "mat4x4<f32>",
            "uint" => "u32",
            "uint2" => "vec2<u32>",
            "uint3" => "vec3<u32>",
            "uint4" => "vec4<u32>",
            "int" => "i32",
            "int2" => "vec2<i32>",
            "int3" => "vec3<i32>",
            "int4" => "vec4<i32>",
            _ => throw new NotSupportedException($"Unsupported HLSL type '{type}'.")
        };
    }

    private static bool IsKnownScalarOrVectorType(string type)
    {
        return type is "bool" or "float" or "float2" or "float3" or "float4" or
            "half" or "half2" or "half3" or "half4" or "matrix" or
            "float2x2" or "float2x3" or "float2x4" or
            "float3x2" or "float3x3" or "float3x4" or
            "float4x2" or "float4x3" or "float4x4" or
            "uint" or "uint2" or "uint3" or "uint4" or
            "int" or "int2" or "int3" or "int4";
    }

    private static uint GetCBufferComponentCount(string type)
    {
        if (TryGetMatrixDimensions(type, out _, out _))
        {
            return 4;
        }

        var match = Regex.Match(type, @"^(?:float|half|int|uint|bool)(?<width>[234])$");
        return match.Success ? uint.Parse(match.Groups["width"].Value) : 1u;
    }

    private static uint GetCBufferRegisterSpan(string type)
    {
        if (TryGetMatrixDimensions(type, out var columns, out _))
        {
            return (uint)columns;
        }

        return 1u;
    }

    private static uint GetWgslUniformAlignment(string type)
    {
        if (TryGetMatrixDimensions(type, out _, out var rows))
        {
            return GetVectorAlignment((uint)rows);
        }

        return GetVectorAlignment(GetCBufferComponentCount(type));
    }

    private static uint GetWgslUniformSize(string type)
    {
        if (TryGetMatrixDimensions(type, out var columns, out var rows))
        {
            var columnSize = GetVectorSize((uint)rows);
            var columnStride = AlignTo(columnSize, GetVectorAlignment((uint)rows));
            return columnStride * (uint)(columns - 1) + columnSize;
        }

        return GetVectorSize(GetCBufferComponentCount(type));
    }

    private static uint GetVectorAlignment(uint componentCount)
    {
        return componentCount switch
        {
            1 => 4,
            2 => 8,
            3 or 4 => 16,
            _ => throw new NotSupportedException($"Unsupported vector component count '{componentCount}'.")
        };
    }

    private static uint GetVectorSize(uint componentCount)
    {
        return componentCount switch
        {
            >= 1 and <= 4 => componentCount * 4,
            _ => throw new NotSupportedException($"Unsupported vector component count '{componentCount}'.")
        };
    }

    private static uint AlignTo(uint value, uint alignment)
    {
        return ((value + alignment - 1) / alignment) * alignment;
    }

    private static string GetScalarType(string type)
    {
        if (type.StartsWith("float", StringComparison.Ordinal) || type.StartsWith("half", StringComparison.Ordinal))
        {
            return "float";
        }

        if (type.StartsWith("int", StringComparison.Ordinal))
        {
            return "int";
        }

        if (type.StartsWith("uint", StringComparison.Ordinal))
        {
            return "uint";
        }

        if (type.StartsWith("bool", StringComparison.Ordinal))
        {
            return "bool";
        }

        throw new NotSupportedException($"Unsupported HLSL scalar type '{type}'.");
    }

    private static bool TryGetMatrixDimensions(string type, out int columns, out int rows)
    {
        if (string.Equals(type, "matrix", StringComparison.Ordinal))
        {
            columns = 4;
            rows = 4;
            return true;
        }

        var match = Regex.Match(type, @"^float(?<columns>[234])x(?<rows>[234])$");
        if (match.Success)
        {
            columns = int.Parse(match.Groups["columns"].Value);
            rows = int.Parse(match.Groups["rows"].Value);
            return true;
        }

        columns = 0;
        rows = 0;
        return false;
    }

    private static string ToVariableName(string name)
    {
        return name.Length == 0
            ? name
            : char.ToLowerInvariant(name[0]) + name[1..];
    }

    private sealed record HlslStruct(string Name, IReadOnlyList<HlslField> Fields);

    private sealed record HlslField(string Type, string Name, string? Semantic, string? InterpolationModifier = null);

    private sealed record HlslConstantBuffer(
        string Name,
        string VariableName,
        uint Register,
        IReadOnlyList<HlslConstantBufferField> Fields,
        bool UsesPackedRegisterLayout,
        uint RegisterCount);

    private sealed record HlslConstantBufferField(
        string Type,
        string Name,
        uint RegisterIndex,
        uint ComponentIndex);

    private sealed record HlslShaderResource(
        HlslShaderResourceKind Kind,
        string Name,
        uint Register,
        string? ElementType = null,
        bool UsesComparisonSampling = false,
        bool UsesStorageTextureRead = false);

    private sealed record HlslGroupSharedVariable(
        string Type,
        string Name,
        uint? ArrayCount,
        bool IsAtomic);

    private sealed record PendingHlslShaderResource(HlslShaderResourceKind Kind, Match Match);

    private enum HlslResourceRegisterGroup
    {
        ShaderResource,
        UnorderedAccess,
        Sampler
    }

    private enum HlslShaderResourceKind
    {
        Texture1D,
        Texture2D,
        Texture2DArray,
        Texture2DMS,
        TextureCube,
        TextureCubeArray,
        Texture3D,
        StructuredBuffer,
        Buffer,
        ByteAddressBuffer,
        RWStructuredBuffer,
        RWBuffer,
        RWTexture2D,
        RWByteAddressBuffer,
        SamplerState,
        SamplerComparisonState
    }

    private readonly record struct HlslFunction(
        string Name,
        string ReturnType,
        string? ReturnSemantic,
        IReadOnlyList<HlslParameter> Parameters,
        string Body,
        (uint X, uint Y, uint Z)? NumThreads);

    private sealed record HlslParameter(
        string Type,
        string Name,
        string? Semantic,
        string? Modifier = null,
        string? InterpolationModifier = null);
}
