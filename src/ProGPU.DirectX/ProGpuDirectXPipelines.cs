using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using ProGPU.Backend;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace ProGPU.DirectX;

public sealed unsafe class ProGpuDirectXShader : IDisposable
{
    private readonly ProGpuDirectXDevice _device;
    private readonly IntPtr _backendShaderModule;
    private bool _isDisposed;

    internal ProGpuDirectXShader(ProGpuDirectXDevice device, DxShaderDescriptor descriptor)
    {
        _device = device;
        EffectiveBindingLayoutMode = descriptor.BindingLayoutMode ?? device.Capabilities.PreferredBindingLayoutMode;
        Descriptor = descriptor with
        {
            EntryPoint = ResolveEntryPoint(descriptor),
            BindingLayoutMode = EffectiveBindingLayoutMode
        };
        ValidateDescriptor(Descriptor);
        SourceHash = ComputeSourceHash(Descriptor);
        BytecodeInfo = Descriptor.SourceKind == DxShaderSourceKind.HlslBytecode
            ? ProGpuDirectXShaderBytecodeParser.Parse(Descriptor.Bytecode.Span)
            : null;
        ReflectedBindingRequirements = ResolveReflectedBindingRequirements(
            Descriptor,
            BytecodeInfo,
            out var reflectedBindingRequirementsSupported,
            out var reflectedBindingRequirementsFailureReason);
        ReflectedBindingRequirementsSupported = reflectedBindingRequirementsSupported;
        ReflectedBindingRequirementsFailureReason = reflectedBindingRequirementsFailureReason;
        BackendSource = ResolveBackendSource(Descriptor, BytecodeInfo);
        DeclaredNativeBindings = ExtractDeclaredNativeBindings(BackendSource);

        if (device.Context is { } context &&
            device.IsGpuBacked &&
            BackendSource is not null)
        {
            _backendShaderModule = (IntPtr)CreateWgslShaderModule(context, Descriptor, BackendSource);
        }
    }

    public DxShaderDescriptor Descriptor { get; }

    public DxBindingLayoutMode EffectiveBindingLayoutMode { get; }

    public string EntryPoint => Descriptor.EntryPoint!;

    public string SourceHash { get; }

    public ProGpuDirectXShaderBytecodeInfo? BytecodeInfo { get; }

    public IReadOnlyList<DxReflectedShaderBindingRequirement> ReflectedBindingRequirements { get; }

    public bool HasReflectedBindingRequirements => ReflectedBindingRequirements.Count > 0;

    public bool ReflectedBindingRequirementsSupported { get; }

    public string? ReflectedBindingRequirementsFailureReason { get; }

    public string? BackendSource { get; }

    internal IReadOnlySet<uint> DeclaredNativeBindings { get; }

    internal bool UsesRwByteAddressBufferInterlockedCompareExchange =>
        BackendSource?.Contains("atomicCompareExchangeWeak(", StringComparison.Ordinal) == true;

    internal bool UsesFragmentFrontFacingBuiltin =>
        Descriptor.Stage == DxShaderStage.Pixel &&
        BackendSource?.Contains("@builtin(front_facing)", StringComparison.Ordinal) == true;

    public bool HasBackendShaderModule => _backendShaderModule != IntPtr.Zero;

    public IntPtr BackendShaderModuleHandle => _backendShaderModule;

    internal ShaderModule* BackendShaderModule => (ShaderModule*)_backendShaderModule;

    private static IReadOnlySet<uint> ExtractDeclaredNativeBindings(string? backendSource)
    {
        if (string.IsNullOrEmpty(backendSource))
        {
            return Array.Empty<uint>().ToHashSet();
        }

        var result = new HashSet<uint>();
        var i = 0;
        var len = backendSource.Length;
        while (i < len)
        {
            if (backendSource[i] == '/' && i + 1 < len && backendSource[i + 1] == '/')
            {
                var nl = backendSource.IndexOf('\n', i + 2);
                if (nl < 0)
                {
                    break;
                }

                i = nl + 1;
                continue;
            }

            if (backendSource[i] == '/' && i + 1 < len && backendSource[i + 1] == '*')
            {
                var close = backendSource.IndexOf("*/", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    break;
                }

                i = close + 2;
                continue;
            }

            if (backendSource[i] == '@' &&
                i + 8 <= len &&
                backendSource.AsSpan(i, 8).SequenceEqual("@binding"))
            {
                var cursor = i + 8;
                while (cursor < len && char.IsWhiteSpace(backendSource[cursor]))
                {
                    cursor++;
                }

                if (cursor < len && backendSource[cursor] == '(')
                {
                    var end = backendSource.IndexOf(')', cursor + 1);
                    if (end > cursor &&
                        uint.TryParse(backendSource.AsSpan(cursor + 1, end - cursor - 1).Trim(), out var binding))
                    {
                        result.Add(binding);
                        i = end + 1;
                        continue;
                    }
                }
            }

            i++;
        }

        return result;
    }

    internal static ShaderModule* CreateWgslShaderModule(
        WgpuContext context,
        DxShaderDescriptor descriptor,
        string source)
    {
        var sourcePtr = SilkMarshal.StringToPtr(source);
        var labelPtr = SilkMarshal.StringToPtr(descriptor.Label);
        try
        {
            var wgslDesc = new ShaderModuleWGSLDescriptor
            {
                Chain = new ChainedStruct
                {
                    Next = null,
                    SType = SType.ShaderModuleWgslDescriptor
                },
                Code = (byte*)sourcePtr
            };

            var moduleDesc = new ShaderModuleDescriptor
            {
                NextInChain = (ChainedStruct*)&wgslDesc,
                Label = (byte*)labelPtr
            };

            var module = context.Api.DeviceCreateShaderModule(context.Device, &moduleDesc);
            if (module == null)
            {
                throw new InvalidOperationException($"Failed to create DirectX shader module '{descriptor.Label}'.");
            }

            return module;
        }
        finally
        {
            SilkMarshal.Free(sourcePtr);
            SilkMarshal.Free(labelPtr);
        }
    }

    private static void ValidateDescriptor(DxShaderDescriptor descriptor)
    {
        if (descriptor.SourceKind is DxShaderSourceKind.Wgsl or DxShaderSourceKind.HlslText &&
            string.IsNullOrWhiteSpace(descriptor.Source))
        {
            throw new ArgumentException("Text shader descriptors must provide shader source.", nameof(descriptor));
        }

        if (descriptor.SourceKind == DxShaderSourceKind.HlslBytecode &&
            descriptor.Bytecode.IsEmpty)
        {
            throw new ArgumentException("Bytecode shader descriptors must provide shader bytecode.", nameof(descriptor));
        }
    }

    private static string ResolveEntryPoint(DxShaderDescriptor descriptor)
    {
        if (!string.IsNullOrWhiteSpace(descriptor.EntryPoint))
        {
            return descriptor.EntryPoint!;
        }

        return descriptor.Stage switch
        {
            DxShaderStage.Vertex => "vs_main",
            DxShaderStage.Pixel => "fs_main",
            DxShaderStage.Compute => "cs_main",
            _ => "main"
        };
    }

    private static string ComputeSourceHash(DxShaderDescriptor descriptor)
    {
        return descriptor.SourceKind == DxShaderSourceKind.HlslBytecode
            ? Convert.ToHexString(SHA256.HashData(descriptor.Bytecode.Span))
            : Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(descriptor.Source ?? string.Empty)));
    }

    private static string? ResolveBackendSource(
        DxShaderDescriptor descriptor,
        ProGpuDirectXShaderBytecodeInfo? bytecodeInfo)
    {
        if (descriptor.SourceKind == DxShaderSourceKind.Wgsl)
        {
            return descriptor.Source;
        }

        if (descriptor.SourceKind == DxShaderSourceKind.HlslBytecode)
        {
            return ProGpuDirectXBytecodeTranslator.TryTranslate(descriptor, bytecodeInfo, out var bytecodeWgsl)
                ? bytecodeWgsl
                : null;
        }

        return ProGpuDirectXHlslTranslator.TryTranslate(descriptor, out var wgsl)
            ? wgsl
            : null;
    }

    private static IReadOnlyList<DxReflectedShaderBindingRequirement> ResolveReflectedBindingRequirements(
        DxShaderDescriptor descriptor,
        ProGpuDirectXShaderBytecodeInfo? bytecodeInfo,
        out bool supported,
        out string? failureReason)
    {
        supported = true;
        failureReason = null;

        if (descriptor.SourceKind != DxShaderSourceKind.HlslBytecode || bytecodeInfo is null)
        {
            return Array.Empty<DxReflectedShaderBindingRequirement>();
        }

        if (!bytecodeInfo.IsValid)
        {
            supported = false;
            failureReason = bytecodeInfo.FailureReason;
            return Array.Empty<DxReflectedShaderBindingRequirement>();
        }

        var layoutMode = descriptor.BindingLayoutMode ?? DxBindingLayoutMode.Flat512;
        if (!bytecodeInfo.TryCreateBindingRequirements(descriptor.Stage, layoutMode, out var requirements))
        {
            supported = false;
            failureReason = "Shader bytecode contains unsupported resource binding types.";
            return Array.Empty<DxReflectedShaderBindingRequirement>();
        }

        return requirements;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        if (_backendShaderModule != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } context)
        {
            context.QueueShaderModuleDisposal(_backendShaderModule);
        }

        _isDisposed = true;
    }
}

public sealed class ProGpuDirectXInputLayout
{
    internal ProGpuDirectXInputLayout(DxInputLayoutDescriptor descriptor)
    {
        var elements = CopyInputElements(descriptor.Elements);
        ValidateElements(elements);
        Descriptor = descriptor with { Elements = elements };
        Elements = elements;
        LayoutKey = CreateLayoutKey(elements);
    }

    public DxInputLayoutDescriptor Descriptor { get; }

    public IReadOnlyList<DxInputElementDescriptor> Elements { get; }

    public string LayoutKey { get; }

    public uint GetInferredStride(uint inputSlot)
    {
        uint stride = 0;
        for (var i = 0; i < Elements.Count; i++)
        {
            var element = Elements[i];
            if (element.InputSlot != inputSlot)
            {
                continue;
            }

            stride = Math.Max(
                stride,
                element.AlignedByteOffset + ProGpuDirectXFormatConverter.GetVertexFormatSizeInBytes(element.Format));
        }

        return stride;
    }

    private static DxInputElementDescriptor[] CopyInputElements(IReadOnlyList<DxInputElementDescriptor> source)
    {
        var count = source.Count;
        var elements = new DxInputElementDescriptor[count];
        for (var i = 0; i < count; i++)
        {
            elements[i] = source[i];
        }

        return elements;
    }

    private static void ValidateElements(IReadOnlyList<DxInputElementDescriptor> elements)
    {
        var usedLocations = new HashSet<uint>();
        for (var i = 0; i < elements.Count; i++)
        {
            var element = elements[i];
            if (string.IsNullOrWhiteSpace(element.SemanticName))
            {
                throw new ArgumentException("Input elements must provide a semantic name.", nameof(elements));
            }

            if (element.ShaderLocation is not { } shaderLocation)
            {
                throw new ArgumentException("Input elements must provide a shader location derived from shader signature reflection or an explicit adapter mapping.", nameof(elements));
            }

            if (!usedLocations.Add(shaderLocation))
            {
                throw new ArgumentException($"Input elements map more than one semantic to shader location {shaderLocation}.", nameof(elements));
            }

            if (!ProGpuDirectXFormatConverter.IsSupportedVertexFormat(element.Format))
            {
                throw new ArgumentException($"Input element '{element.SemanticName}{element.SemanticIndex}' uses DirectX format {element.Format}, which has no compatible WebGPU vertex format.", nameof(elements));
            }
        }
    }

    private static string CreateLayoutKey(IReadOnlyList<DxInputElementDescriptor> elements)
    {
        var builder = new StringBuilder(elements.Count * 64);
        for (var index = 0; index < elements.Count; index++)
        {
            if (index != 0)
            {
                builder.Append('|');
            }

            var element = elements[index];
            builder
                .Append(index)
                .Append(':')
                .Append(element.SemanticName)
                .Append(element.SemanticIndex)
                .Append(':')
                .Append(element.Format)
                .Append(':')
                .Append(element.InputSlot)
                .Append(':')
                .Append(element.AlignedByteOffset)
                .Append(':')
                .Append(element.InputSlotClass)
                .Append(':')
                .Append(element.InstanceDataStepRate)
                .Append(':')
                .Append(element.ShaderLocation);
        }

        return builder.ToString();
    }
}

public sealed unsafe class ProGpuDirectXGraphicsPipeline : IDisposable
{
    private const int BackendInputSlotStackLimit = 16;
    private readonly ProGpuDirectXDevice _device;
    private readonly IntPtr _backendPipeline;
    private readonly IntPtr _frontFacingFrontPipeline;
    private readonly IntPtr _frontFacingBackPipeline;
    private readonly IntPtr _frontFacingTrueShaderModule;
    private readonly IntPtr _frontFacingFalseShaderModule;
    private readonly IntPtr _interfaceMatchedPixelShaderModule;
    private readonly string? _frontFacingEmulationFailureReason;
    private bool _isDisposed;

    internal ProGpuDirectXGraphicsPipeline(ProGpuDirectXDevice device, DxGraphicsPipelineDescriptor descriptor)
    {
        _device = device;
        Descriptor = descriptor;
        ValidateDescriptor(descriptor);
        EffectiveInputLayout = ResolveEffectiveInputLayout(
            descriptor,
            out var usesReflectedInputLayout,
            out var reflectedInputLayoutSupported,
            out var reflectedInputLayoutFailureReason);
        UsesReflectedInputLayout = usesReflectedInputLayout;
        ReflectedInputLayoutSupported = reflectedInputLayoutSupported;
        ReflectedInputLayoutFailureReason = reflectedInputLayoutFailureReason;
        InputSlotToBackendSlot = CreateBackendInputSlotMap(EffectiveInputLayout);
        PipelineKey = CreatePipelineKey(descriptor, EffectiveInputLayout);
        ReflectedBindingRequirements = CombineReflectedBindingRequirements(
            descriptor.VertexShader,
            descriptor.PixelShader);
        RequiredNativeBindings = CombineDeclaredNativeBindings(
            descriptor.VertexShader,
            descriptor.PixelShader);
        ReflectedBindingRequirementsSupported = AreReflectedBindingRequirementsSupported(
            descriptor.VertexShader,
            descriptor.PixelShader);
        ReflectedBindingRequirementsFailureReason = GetReflectedBindingRequirementsFailureReason(
            descriptor.VertexShader,
            descriptor.PixelShader);

        if (device.Context is { } context && device.IsGpuBacked)
        {
            string? effectivePixelSource = descriptor.PixelShader?.BackendSource;
            if (descriptor.VertexShader.BackendSource is { } vsSource &&
                effectivePixelSource is not null &&
                TryCreateInterfaceMatchedPixelShaderSource(
                    vsSource,
                    descriptor.VertexShader.EntryPoint,
                    effectivePixelSource,
                    descriptor.PixelShader!.EntryPoint,
                    out var matchedPixelSource))
            {
                effectivePixelSource = matchedPixelSource;
                _interfaceMatchedPixelShaderModule = (IntPtr)ProGpuDirectXShader.CreateWgslShaderModule(
                    context,
                    descriptor.PixelShader.Descriptor with { Label = $"{descriptor.PixelShader.Descriptor.Label} InterfaceMatched" },
                    matchedPixelSource);
            }

            if (descriptor.PixelShader is { UsesFragmentFrontFacingBuiltin: true } &&
                !device.Capabilities.SupportsFragmentFrontFacingBuiltin)
            {
                var frontFacingEmulationSupported = TryCreateFrontFacingEmulationPipelines(
                    context,
                    descriptor,
                    EffectiveInputLayout,
                    PipelineKey,
                    effectivePixelSource,
                    out _frontFacingFrontPipeline,
                    out _frontFacingBackPipeline,
                    out _frontFacingTrueShaderModule,
                    out _frontFacingFalseShaderModule,
                    out var frontFacingEmulationFailureReason);
                if (!frontFacingEmulationSupported)
                {
                    _frontFacingEmulationFailureReason = frontFacingEmulationFailureReason;
                }

                return;
            }

            _backendPipeline = (IntPtr)CreateBackendPipeline(
                context,
                descriptor,
                EffectiveInputLayout,
                PipelineKey,
                pixelShaderModuleOverride: _interfaceMatchedPixelShaderModule != IntPtr.Zero
                    ? (ShaderModule*)_interfaceMatchedPixelShaderModule
                    : null);
        }
    }

    public DxGraphicsPipelineDescriptor Descriptor { get; }

    public ProGpuDirectXInputLayout? EffectiveInputLayout { get; }

    public bool UsesReflectedInputLayout { get; }

    public bool ReflectedInputLayoutSupported { get; }

    public string? ReflectedInputLayoutFailureReason { get; }

    public string PipelineKey { get; }

    internal IReadOnlyDictionary<uint, uint> InputSlotToBackendSlot { get; }

    public IReadOnlyList<DxReflectedShaderBindingRequirement> ReflectedBindingRequirements { get; }

    internal IReadOnlySet<uint> RequiredNativeBindings { get; }

    public bool HasReflectedBindingRequirements => ReflectedBindingRequirements.Count > 0;

    public bool ReflectedBindingRequirementsSupported { get; }

    public string? ReflectedBindingRequirementsFailureReason { get; }

    public bool HasBackendPipeline => _backendPipeline != IntPtr.Zero || UsesFragmentFrontFacingEmulation;

    public bool UsesFragmentFrontFacingEmulation =>
        _frontFacingFrontPipeline != IntPtr.Zero ||
        _frontFacingBackPipeline != IntPtr.Zero;

    public string? FrontFacingEmulationFailureReason => _frontFacingEmulationFailureReason;

    public IntPtr BackendPipelineHandle => _backendPipeline;

    internal RenderPipeline* BackendPipeline => (RenderPipeline*)_backendPipeline;

    internal RenderPipeline* FrontFacingFrontPipeline => (RenderPipeline*)_frontFacingFrontPipeline;

    internal RenderPipeline* FrontFacingBackPipeline => (RenderPipeline*)_frontFacingBackPipeline;

    internal bool TryGetBackendVertexBufferSlot(uint directXInputSlot, out uint backendInputSlot)
    {
        return InputSlotToBackendSlot.TryGetValue(directXInputSlot, out backendInputSlot);
    }

    private static IReadOnlySet<uint> CombineDeclaredNativeBindings(
        ProGpuDirectXShader vertexShader,
        ProGpuDirectXShader? pixelShader)
    {
        var result = new HashSet<uint>(vertexShader.DeclaredNativeBindings);
        if (pixelShader is not null)
        {
            result.UnionWith(pixelShader.DeclaredNativeBindings);
        }

        return result;
    }

    private static RenderPipeline* CreateBackendPipeline(
        WgpuContext context,
        DxGraphicsPipelineDescriptor descriptor,
        ProGpuDirectXInputLayout? effectiveInputLayout,
        string pipelineKey,
        ShaderModule* pixelShaderModuleOverride = null,
        DxRasterizerStateDescriptor? rasterizerStateOverride = null)
    {
        if (!descriptor.VertexShader.HasBackendShaderModule)
        {
            throw new InvalidOperationException("A GPU-backed DirectX graphics pipeline requires a WGSL-backed vertex shader.");
        }

        if (descriptor.PixelShader is { HasBackendShaderModule: false })
        {
            throw new InvalidOperationException("A GPU-backed DirectX graphics pipeline requires a WGSL-backed pixel shader when a pixel shader is supplied.");
        }

        var labelPtr = SilkMarshal.StringToPtr(descriptor.Label);
        var vsEntryPtr = SilkMarshal.StringToPtr(descriptor.VertexShader.EntryPoint);
        var fsEntryPtr = descriptor.PixelShader is null
            ? IntPtr.Zero
            : SilkMarshal.StringToPtr(descriptor.PixelShader.EntryPoint);

        try
        {
            var vertexElements = effectiveInputLayout?.Elements ?? Array.Empty<DxInputElementDescriptor>();
            var inputSlots = CreateBackendInputSlots(effectiveInputLayout);
            var bufferLayoutCount = (uint)inputSlots.Length;

            var attributes = stackalloc VertexAttribute[vertexElements.Count];
            var layouts = stackalloc VertexBufferLayout[(int)bufferLayoutCount];
            var attributeIndex = 0;

            for (var slotIndex = 0u; slotIndex < bufferLayoutCount; slotIndex++)
            {
                var directXInputSlot = inputSlots[(int)slotIndex];
                var firstAttributeIndex = attributeIndex;
                uint stride = 0;
                DxInputClassification classification = DxInputClassification.PerVertexData;
                uint stepRate = 0;

                for (var elementIndex = 0; elementIndex < vertexElements.Count; elementIndex++)
                {
                    var element = vertexElements[elementIndex];
                    if (element.InputSlot != directXInputSlot)
                    {
                        continue;
                    }

                    attributes[attributeIndex] = new VertexAttribute
                    {
                        Format = ProGpuDirectXFormatConverter.ToVertexFormat(element.Format),
                        Offset = element.AlignedByteOffset,
                        ShaderLocation = element.ShaderLocation!.Value
                    };
                    attributeIndex++;

                    stride = Math.Max(
                        stride,
                        element.AlignedByteOffset + ProGpuDirectXFormatConverter.GetVertexFormatSizeInBytes(element.Format));
                    classification = element.InputSlotClass;
                    stepRate = element.InstanceDataStepRate;
                }

                var slotAttributeCount = (uint)(attributeIndex - firstAttributeIndex);
                layouts[slotIndex] = new VertexBufferLayout
                {
                    ArrayStride = stride,
                    StepMode = ProGpuDirectXFormatConverter.ToVertexStepMode(classification),
                    AttributeCount = slotAttributeCount,
                    Attributes = &attributes[firstAttributeIndex]
                };

                if (classification == DxInputClassification.PerInstanceData && stepRate > 1)
                {
                    throw new NotSupportedException("WebGPU supports per-instance step mode but not Direct3D-style instance step rates greater than one.");
                }
            }

            var vertexState = new VertexState
            {
                Module = descriptor.VertexShader.BackendShaderModule,
                EntryPoint = (byte*)vsEntryPtr,
                BufferCount = bufferLayoutCount,
                Buffers = bufferLayoutCount == 0 ? null : layouts
            };

            FragmentState fragmentState = default;
            var targetCount = descriptor.PixelShader is null
                ? 0
                : descriptor.RenderTargetFormats is { Count: > 0 } mrtFormats
                    ? Math.Min(8, mrtFormats.Count)
                    : 1;
            var blendStates = stackalloc BlendState[Math.Max(1, targetCount)];
            var colorTargets = stackalloc ColorTargetState[Math.Max(1, targetCount)];
            if (descriptor.PixelShader is not null)
            {
                for (var t = 0; t < targetCount; t++)
                {
                    var rtFormat = descriptor.RenderTargetFormats is { Count: > 0 } mrt
                        ? mrt[t]
                        : descriptor.RenderTargetFormat;
                    var rtBlend = descriptor.BlendState.IndependentBlendEnable &&
                        descriptor.BlendState.RenderTargetBlendStates is { Count: > 0 } rtBlends &&
                        t < rtBlends.Count
                        ? rtBlends[t]
                        : descriptor.BlendState;

                    blendStates[t] = new BlendState
                    {
                        Color = new BlendComponent
                        {
                            SrcFactor = ProGpuDirectXFormatConverter.ToBlendFactor(rtBlend.SourceColor),
                            DstFactor = ProGpuDirectXFormatConverter.ToBlendFactor(rtBlend.DestinationColor),
                            Operation = ProGpuDirectXFormatConverter.ToBlendOperation(rtBlend.ColorOperation)
                        },
                        Alpha = new BlendComponent
                        {
                            SrcFactor = ProGpuDirectXFormatConverter.ToBlendFactor(rtBlend.SourceAlpha),
                            DstFactor = ProGpuDirectXFormatConverter.ToBlendFactor(rtBlend.DestinationAlpha),
                            Operation = ProGpuDirectXFormatConverter.ToBlendOperation(rtBlend.AlphaOperation)
                        }
                    };
                    colorTargets[t] = new ColorTargetState
                    {
                        Format = ProGpuDirectXFormatConverter.ToTextureFormat(rtFormat),
                        Blend = rtBlend.EnableBlend ? &blendStates[t] : null,
                        WriteMask = ProGpuDirectXFormatConverter.ToColorWriteMask(rtBlend.WriteMask)
                    };
                }

                fragmentState = new FragmentState
                {
                    Module = pixelShaderModuleOverride != null
                        ? pixelShaderModuleOverride
                        : descriptor.PixelShader.BackendShaderModule,
                    EntryPoint = (byte*)fsEntryPtr,
                    TargetCount = (uint)targetCount,
                    Targets = colorTargets
                };
            }

            var rasterizerState = rasterizerStateOverride ?? descriptor.RasterizerState;
            var depthStencilEnabled = descriptor.DepthStencilFormat != DxResourceFormat.Unknown &&
                (descriptor.DepthStencilState.DepthEnable || descriptor.DepthStencilState.StencilEnable);
            DepthStencilState depthStencilState = default;
            if (depthStencilEnabled)
            {
                depthStencilState = new DepthStencilState
                {
                    Format = ProGpuDirectXFormatConverter.ToTextureFormat(descriptor.DepthStencilFormat),
                    DepthWriteEnabled = descriptor.DepthStencilState.DepthEnable &&
                        descriptor.DepthStencilState.DepthWriteMask == DxDepthWriteMask.All,
                    DepthCompare = descriptor.DepthStencilState.DepthEnable
                        ? ProGpuDirectXFormatConverter.ToCompareFunction(descriptor.DepthStencilState.DepthFunction)
                        : CompareFunction.Always,
                    StencilFront = CreateStencilFaceState(descriptor.DepthStencilState.FrontFace),
                    StencilBack = CreateStencilFaceState(descriptor.DepthStencilState.BackFace),
                    StencilReadMask = descriptor.DepthStencilState.StencilReadMask,
                    StencilWriteMask = descriptor.DepthStencilState.StencilWriteMask,
                    DepthBias = rasterizerState.DepthBias,
                    DepthBiasClamp = rasterizerState.DepthBiasClamp,
                    DepthBiasSlopeScale = rasterizerState.SlopeScaledDepthBias
                };
            }

            var backendTopology = GetBackendPrimitiveTopology(descriptor);
            var stripIndexFormat = backendTopology is PrimitiveTopology.LineStrip or PrimitiveTopology.TriangleStrip &&
                descriptor.StripIndexFormat.HasValue
                ? ProGpuDirectXFormatConverter.ToIndexFormat(descriptor.StripIndexFormat.Value)
                : IndexFormat.Undefined;

            var pipelineDesc = new RenderPipelineDescriptor
            {
                Label = (byte*)labelPtr,
                Layout = null,
                Vertex = vertexState,
                Primitive = new PrimitiveState
                {
                    Topology = backendTopology,
                    StripIndexFormat = stripIndexFormat,
                    FrontFace = ProGpuDirectXFormatConverter.ToFrontFace(rasterizerState.FrontFace),
                    CullMode = ProGpuDirectXFormatConverter.ToCullMode(rasterizerState.CullMode)
                },
                DepthStencil = depthStencilEnabled ? &depthStencilState : null,
                Multisample = new MultisampleState
                {
                    Count = descriptor.SampleCount,
                    Mask = descriptor.SampleMask,
                    AlphaToCoverageEnabled = descriptor.BlendState.AlphaToCoverageEnable
                },
                Fragment = descriptor.PixelShader is null ? null : &fragmentState
            };

            var pipeline = context.Api.DeviceCreateRenderPipeline(context.Device, &pipelineDesc);
            if (pipeline == null)
            {
                throw new InvalidOperationException($"Failed to create DirectX graphics pipeline '{pipelineKey}'.");
            }

            return pipeline;
        }
        finally
        {
            SilkMarshal.Free(labelPtr);
            SilkMarshal.Free(vsEntryPtr);
            if (fsEntryPtr != IntPtr.Zero)
            {
                SilkMarshal.Free(fsEntryPtr);
            }
        }
    }

    private static bool TryCreateInterfaceMatchedPixelShaderSource(
        string vertexSource,
        string vertexEntryPoint,
        string pixelSource,
        string pixelEntryPoint,
        out string matchedPixelSource)
    {
        matchedPixelSource = pixelSource;
        var vertexOutputs = ExtractVertexOutputLocations(vertexSource, vertexEntryPoint);
        if (vertexOutputs.Count == 0)
        {
            return false;
        }

        if (!TryFindFunctionSignature(pixelSource, pixelEntryPoint, out var openParenIndex, out var closeParenIndex))
        {
            return false;
        }

        var paramsText = pixelSource.Substring(openParenIndex + 1, closeParenIndex - openParenIndex - 1);
        var consumedLocations = ExtractFragmentInputLocations(pixelSource, paramsText);

        var missing = new List<(uint Location, string Type, bool IsFlat)>();
        foreach (var pair in vertexOutputs)
        {
            if (!consumedLocations.Contains(pair.Key))
            {
                missing.Add((pair.Key, pair.Value.Type, pair.Value.IsFlat));
            }
        }

        if (missing.Count == 0)
        {
            return false;
        }

        missing.Sort(static (left, right) => left.Location.CompareTo(right.Location));
        var injection = new StringBuilder();
        var hasExistingParams = !string.IsNullOrWhiteSpace(paramsText);
        var needsComma = hasExistingParams && !paramsText.TrimEnd().EndsWith(',');
        for (var i = 0; i < missing.Count; i++)
        {
            var item = missing[i];
            if (needsComma || i > 0)
            {
                injection.Append(", ");
            }

            injection.Append("@location(").Append(item.Location).Append(") ");
            if (item.IsFlat || IsIntegerWgslType(item.Type))
            {
                injection.Append("@interpolate(flat) ");
            }

            injection.Append("_progpu_unused_loc").Append(item.Location).Append(": ").Append(item.Type);
        }

        matchedPixelSource = pixelSource.Insert(closeParenIndex, injection.ToString());
        return true;
    }

    private static Dictionary<uint, (string Type, bool IsFlat)> ExtractVertexOutputLocations(
        string vertexSource,
        string vertexEntryPoint)
    {
        var result = new Dictionary<uint, (string Type, bool IsFlat)>();
        if (!TryFindFunctionSignature(vertexSource, vertexEntryPoint, out _, out var closeParenIndex))
        {
            return result;
        }

        var braceIndex = vertexSource.IndexOf('{', closeParenIndex);
        if (braceIndex < 0)
        {
            return result;
        }

        var returnClause = vertexSource.Substring(closeParenIndex + 1, braceIndex - closeParenIndex - 1);
        var arrowIndex = returnClause.IndexOf("->", StringComparison.Ordinal);
        if (arrowIndex < 0)
        {
            return result;
        }

        var returnType = returnClause[(arrowIndex + 2)..].Trim();
        if (returnType.Contains("@location", StringComparison.Ordinal))
        {
            ParseLocationDeclarations(returnType, result);
            return result;
        }

        var structName = ExtractLeadingIdentifier(returnType);
        if (!string.IsNullOrEmpty(structName) &&
            TryExtractStructBody(vertexSource, structName, out var structBody))
        {
            ParseLocationDeclarations(structBody, result);
        }

        return result;
    }

    private static HashSet<uint> ExtractFragmentInputLocations(string pixelSource, string paramsText)
    {
        var consumed = new HashSet<uint>();
        var direct = new Dictionary<uint, (string Type, bool IsFlat)>();
        ParseLocationDeclarations(paramsText, direct);
        foreach (var loc in direct.Keys)
        {
            consumed.Add(loc);
        }

        // Also inspect any struct-typed parameter (`input: PixelInput`).
        var segments = paramsText.Split(',', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (seg.Contains("@location", StringComparison.Ordinal) ||
                seg.Contains("@builtin", StringComparison.Ordinal))
            {
                continue;
            }

            var colon = seg.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }

            var typeName = ExtractLeadingIdentifier(seg[(colon + 1)..].Trim());
            if (!string.IsNullOrEmpty(typeName) &&
                TryExtractStructBody(pixelSource, typeName, out var structBody))
            {
                var fields = new Dictionary<uint, (string Type, bool IsFlat)>();
                ParseLocationDeclarations(structBody, fields);
                foreach (var loc in fields.Keys)
                {
                    consumed.Add(loc);
                }
            }
        }

        return consumed;
    }

    private static void ParseLocationDeclarations(
        string text,
        Dictionary<uint, (string Type, bool IsFlat)> output)
    {
        var matches = System.Text.RegularExpressions.Regex.Matches(
            text,
            @"@location\s*\(\s*(\d+)\s*\)([^,;\)]*)");
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            if (!uint.TryParse(match.Groups[1].Value, out var loc))
            {
                continue;
            }

            var tail = match.Groups[2].Value;
            var isFlat = tail.Contains("@interpolate", StringComparison.Ordinal) &&
                tail.Contains("flat", StringComparison.Ordinal);
            var colon = tail.IndexOf(':');
            var rawType = colon >= 0 ? tail[(colon + 1)..] : tail;
            // Strip any leading attributes before bare return type (e.g. `@location(0) @interpolate(flat) vec4<f32>`).
            rawType = System.Text.RegularExpressions.Regex.Replace(rawType, @"@\w+\s*(?:\([^)]*\))?", string.Empty).Trim();
            if (!string.IsNullOrEmpty(rawType))
            {
                output[loc] = (rawType, isFlat);
            }
        }
    }

    private static bool TryFindFunctionSignature(
        string source,
        string entryPoint,
        out int openParenIndex,
        out int closeParenIndex)
    {
        openParenIndex = -1;
        closeParenIndex = -1;
        var pattern = $@"\bfn\s+{System.Text.RegularExpressions.Regex.Escape(entryPoint)}\s*\(";
        var match = System.Text.RegularExpressions.Regex.Match(source, pattern);
        if (!match.Success)
        {
            return false;
        }

        openParenIndex = match.Index + match.Length - 1;
        var depth = 0;
        for (var i = openParenIndex; i < source.Length; i++)
        {
            if (source[i] == '(')
            {
                depth++;
            }
            else if (source[i] == ')')
            {
                depth--;
                if (depth == 0)
                {
                    closeParenIndex = i;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryExtractStructBody(string source, string structName, out string body)
    {
        body = string.Empty;
        var pattern = $@"\bstruct\s+{System.Text.RegularExpressions.Regex.Escape(structName)}\s*\{{";
        var match = System.Text.RegularExpressions.Regex.Match(source, pattern);
        if (!match.Success)
        {
            return false;
        }

        var openBrace = match.Index + match.Length - 1;
        var depth = 0;
        for (var i = openBrace; i < source.Length; i++)
        {
            if (source[i] == '{')
            {
                depth++;
            }
            else if (source[i] == '}')
            {
                depth--;
                if (depth == 0)
                {
                    body = source.Substring(openBrace + 1, i - openBrace - 1);
                    return true;
                }
            }
        }

        return false;
    }

    private static string ExtractLeadingIdentifier(string text)
    {
        var i = 0;
        while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'))
        {
            i++;
        }

        return i == 0 ? string.Empty : text[..i];
    }

    private static bool IsIntegerWgslType(string wgslType)
    {
        return wgslType.Contains("i32", StringComparison.Ordinal) ||
            wgslType.Contains("u32", StringComparison.Ordinal);
    }

    private static bool TryCreateFrontFacingEmulationPipelines(
        WgpuContext context,
        DxGraphicsPipelineDescriptor descriptor,
        ProGpuDirectXInputLayout? effectiveInputLayout,
        string pipelineKey,
        string? effectivePixelSource,
        out IntPtr frontPipeline,
        out IntPtr backPipeline,
        out IntPtr trueShaderModule,
        out IntPtr falseShaderModule,
        out string? failureReason)
    {
        frontPipeline = IntPtr.Zero;
        backPipeline = IntPtr.Zero;
        trueShaderModule = IntPtr.Zero;
        falseShaderModule = IntPtr.Zero;
        failureReason = null;

        if ((effectivePixelSource ?? descriptor.PixelShader?.BackendSource) is not { } pixelSource)
        {
            failureReason = "Fragment front-facing emulation requires a translated WGSL pixel shader source.";
            return false;
        }

        if (descriptor.Topology is not (DxPrimitiveTopology.TriangleList or DxPrimitiveTopology.TriangleStrip) ||
            descriptor.RasterizerState.FillMode != DxFillMode.Solid)
        {
            failureReason = "Fragment front-facing emulation currently supports solid triangle-list or triangle-strip pipelines.";
            return false;
        }

        if (descriptor.RasterizerState.CullMode == DxCullMode.None &&
            descriptor.BlendState.EnableBlend)
        {
            failureReason = "Order-preserving fragment front-facing emulation for no-cull blended pipelines is not supported.";
            return false;
        }

        if ((descriptor.RasterizerState.CullMode is DxCullMode.None or DxCullMode.Back) &&
            ProGpuDirectXFrontFacingEmulation.TryCreateOverrideSource(pixelSource, isFrontFacing: true, out var trueSource))
        {
            trueShaderModule = (IntPtr)ProGpuDirectXShader.CreateWgslShaderModule(
                context,
                descriptor.PixelShader!.Descriptor with { Label = $"{descriptor.PixelShader.Descriptor.Label} FrontFacingTrue" },
                trueSource);
            if (trueShaderModule != IntPtr.Zero)
            {
                frontPipeline = (IntPtr)CreateBackendPipeline(
                    context,
                    descriptor,
                    effectiveInputLayout,
                    $"{pipelineKey}|front-facing-true",
                    (ShaderModule*)trueShaderModule,
                    descriptor.RasterizerState with { CullMode = DxCullMode.Back });
            }
        }

        if ((descriptor.RasterizerState.CullMode is DxCullMode.None or DxCullMode.Front) &&
            ProGpuDirectXFrontFacingEmulation.TryCreateOverrideSource(pixelSource, isFrontFacing: false, out var falseSource))
        {
            falseShaderModule = (IntPtr)ProGpuDirectXShader.CreateWgslShaderModule(
                context,
                descriptor.PixelShader!.Descriptor with { Label = $"{descriptor.PixelShader.Descriptor.Label} FrontFacingFalse" },
                falseSource);
            if (falseShaderModule != IntPtr.Zero)
            {
                backPipeline = (IntPtr)CreateBackendPipeline(
                    context,
                    descriptor,
                    effectiveInputLayout,
                    $"{pipelineKey}|front-facing-false",
                    (ShaderModule*)falseShaderModule,
                    descriptor.RasterizerState with { CullMode = DxCullMode.Front });
            }
        }

        if (frontPipeline != IntPtr.Zero || backPipeline != IntPtr.Zero)
        {
            return true;
        }

        failureReason = "Fragment front-facing shader variants could not be created.";
        return false;
    }

    private static uint[] CreateBackendInputSlots(ProGpuDirectXInputLayout? effectiveInputLayout)
    {
        var elements = effectiveInputLayout?.Elements;
        if (elements is null || elements.Count == 0)
        {
            return Array.Empty<uint>();
        }

        var elementCount = elements.Count;
        uint[]? rentedSlots = null;
        Span<uint> inputSlots = elementCount <= BackendInputSlotStackLimit
            ? stackalloc uint[elementCount]
            : (rentedSlots = ArrayPool<uint>.Shared.Rent(elementCount)).AsSpan(0, elementCount);

        try
        {
            var inputSlotCount = 0;
            for (var i = 0; i < elements.Count; i++)
            {
                InsertSortedUniqueInputSlot(inputSlots, ref inputSlotCount, elements[i].InputSlot);
            }

            if (inputSlotCount == 0)
            {
                return Array.Empty<uint>();
            }

            var result = new uint[inputSlotCount];
            inputSlots[..inputSlotCount].CopyTo(result);
            return result;
        }
        finally
        {
            if (rentedSlots != null)
            {
                ArrayPool<uint>.Shared.Return(rentedSlots);
            }
        }
    }

    private static void InsertSortedUniqueInputSlot(Span<uint> slots, ref int slotCount, uint inputSlot)
    {
        for (var i = 0; i < slotCount; i++)
        {
            var existing = slots[i];
            if (existing == inputSlot)
            {
                return;
            }

            if (inputSlot < existing)
            {
                for (var shift = slotCount; shift > i; shift--)
                {
                    slots[shift] = slots[shift - 1];
                }

                slots[i] = inputSlot;
                slotCount++;
                return;
            }
        }

        slots[slotCount++] = inputSlot;
    }

    private static IReadOnlyDictionary<uint, uint> CreateBackendInputSlotMap(ProGpuDirectXInputLayout? effectiveInputLayout)
    {
        var inputSlots = CreateBackendInputSlots(effectiveInputLayout);
        var inputSlotMap = new Dictionary<uint, uint>(inputSlots.Length);
        for (var index = 0; index < inputSlots.Length; index++)
        {
            inputSlotMap[inputSlots[index]] = (uint)index;
        }

        return inputSlotMap;
    }

    private static PrimitiveTopology GetBackendPrimitiveTopology(DxGraphicsPipelineDescriptor descriptor)
    {
        if (descriptor.RasterizerState.FillMode == DxFillMode.Wireframe &&
            descriptor.Topology is DxPrimitiveTopology.TriangleList or DxPrimitiveTopology.TriangleStrip)
        {
            return PrimitiveTopology.LineList;
        }

        return ProGpuDirectXFormatConverter.ToPrimitiveTopology(descriptor.Topology);
    }

    private static StencilFaceState CreateStencilFaceState(DxStencilFaceDescriptor descriptor)
    {
        return new StencilFaceState
        {
            Compare = ProGpuDirectXFormatConverter.ToCompareFunction(descriptor.Function),
            FailOp = ProGpuDirectXFormatConverter.ToStencilOperation(descriptor.FailOperation),
            DepthFailOp = ProGpuDirectXFormatConverter.ToStencilOperation(descriptor.DepthFailOperation),
            PassOp = ProGpuDirectXFormatConverter.ToStencilOperation(descriptor.PassOperation)
        };
    }

    private static void ValidateDescriptor(DxGraphicsPipelineDescriptor descriptor)
    {
        if (descriptor.VertexShader.Descriptor.Stage != DxShaderStage.Vertex)
        {
            throw new ArgumentException("Graphics pipelines require a vertex shader.", nameof(descriptor));
        }

        if (descriptor.PixelShader is not null &&
            descriptor.PixelShader.Descriptor.Stage != DxShaderStage.Pixel)
        {
            throw new ArgumentException("Graphics pipeline pixel shader must use the pixel shader stage.", nameof(descriptor));
        }

        var hasMrtFormats = descriptor.RenderTargetFormats is { Count: > 0 };
        if (descriptor.PixelShader is not null &&
            descriptor.RenderTargetFormat == DxResourceFormat.Unknown &&
            !hasMrtFormats)
        {
            throw new ArgumentException("Graphics pipelines with a pixel shader require a render-target format.", nameof(descriptor));
        }

        if (descriptor.RenderTargetFormats is { Count: > 8 })
        {
            throw new ArgumentOutOfRangeException(nameof(descriptor), "Graphics pipelines support at most 8 color render-target formats.");
        }

        if (descriptor.SampleCount == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(descriptor), "Graphics pipelines must use at least one sample.");
        }

        if (descriptor.DepthStencilState.StencilEnable &&
            descriptor.DepthStencilFormat == DxResourceFormat.Unknown)
        {
            throw new ArgumentException("Stencil enabled pipelines require a depth-stencil format.", nameof(descriptor));
        }

        if (descriptor.DepthStencilState.StencilEnable &&
            !ProGpuDirectXFormatConverter.HasStencilAspect(descriptor.DepthStencilFormat))
        {
            throw new ArgumentException("Stencil enabled pipelines require a stencil-capable depth-stencil format.", nameof(descriptor));
        }
    }

    private static ProGpuDirectXInputLayout? ResolveEffectiveInputLayout(
        DxGraphicsPipelineDescriptor descriptor,
        out bool usesReflectedInputLayout,
        out bool reflectedInputLayoutSupported,
        out string? reflectedInputLayoutFailureReason)
    {
        usesReflectedInputLayout = false;
        reflectedInputLayoutSupported = true;
        reflectedInputLayoutFailureReason = null;

        if (descriptor.InputLayout is not null)
        {
            return descriptor.InputLayout;
        }

        var bytecodeInfo = descriptor.VertexShader.BytecodeInfo;
        if (bytecodeInfo is null)
        {
            return null;
        }

        if (!bytecodeInfo.IsValid)
        {
            reflectedInputLayoutSupported = false;
            reflectedInputLayoutFailureReason = bytecodeInfo.FailureReason;
            return null;
        }

        if (!bytecodeInfo.HasInputSignature)
        {
            return null;
        }

        if (!bytecodeInfo.TryCreateInputLayoutDescriptor(out var inputLayoutDescriptor) ||
            inputLayoutDescriptor is null)
        {
            reflectedInputLayoutSupported = false;
            reflectedInputLayoutFailureReason = "Vertex shader bytecode input signature contains unsupported input-layout metadata.";
            return null;
        }

        usesReflectedInputLayout = true;
        return new ProGpuDirectXInputLayout(inputLayoutDescriptor);
    }

    private static string CreatePipelineKey(
        DxGraphicsPipelineDescriptor descriptor,
        ProGpuDirectXInputLayout? effectiveInputLayout)
    {
        var rtFormatsKey = descriptor.RenderTargetFormats is { Count: > 0 } mrtFormats
            ? string.Join(",", mrtFormats)
            : descriptor.RenderTargetFormat.ToString();
        return string.Join(
            "|",
            descriptor.VertexShader.SourceHash,
            descriptor.VertexShader.EntryPoint,
            descriptor.PixelShader?.SourceHash ?? "no-ps",
            descriptor.PixelShader?.EntryPoint ?? "no-ps",
            effectiveInputLayout?.LayoutKey ?? "no-layout",
            descriptor.Topology,
            descriptor.StripIndexFormat?.ToString() ?? "no-strip",
            rtFormatsKey,
            descriptor.DepthStencilFormat,
            descriptor.SampleCount,
            descriptor.SampleMask,
            descriptor.RasterizerState,
            descriptor.BlendState,
            descriptor.DepthStencilState);
    }

    private static IReadOnlyList<DxReflectedShaderBindingRequirement> CombineReflectedBindingRequirements(
        ProGpuDirectXShader vertexShader,
        ProGpuDirectXShader? pixelShader)
    {
        var vertexRequirements = vertexShader.ReflectedBindingRequirements;
        var pixelRequirements = pixelShader?.ReflectedBindingRequirements;
        var requirementCount = vertexRequirements.Count + (pixelRequirements?.Count ?? 0);
        if (requirementCount == 0)
        {
            return Array.Empty<DxReflectedShaderBindingRequirement>();
        }

        var requirements = new DxReflectedShaderBindingRequirement[requirementCount];
        var write = 0;
        CopyReflectedBindingRequirements(vertexRequirements, requirements, ref write);
        if (pixelRequirements is not null)
        {
            CopyReflectedBindingRequirements(pixelRequirements, requirements, ref write);
        }

        Array.Sort(requirements, CompareReflectedBindingRequirements);
        return requirements;
    }

    private static void CopyReflectedBindingRequirements(
        IReadOnlyList<DxReflectedShaderBindingRequirement> source,
        DxReflectedShaderBindingRequirement[] destination,
        ref int write)
    {
        for (var i = 0; i < source.Count; i++)
        {
            destination[write++] = source[i];
        }
    }

    private static int CompareReflectedBindingRequirements(
        DxReflectedShaderBindingRequirement left,
        DxReflectedShaderBindingRequirement right)
    {
        var nativeBindingComparison = left.NativeBinding.CompareTo(right.NativeBinding);
        if (nativeBindingComparison != 0)
        {
            return nativeBindingComparison;
        }

        var stageComparison = left.Stage.CompareTo(right.Stage);
        if (stageComparison != 0)
        {
            return stageComparison;
        }

        var kindComparison = left.Kind.CompareTo(right.Kind);
        return kindComparison != 0
            ? kindComparison
            : left.Slot.CompareTo(right.Slot);
    }

    private static bool AreReflectedBindingRequirementsSupported(
        ProGpuDirectXShader vertexShader,
        ProGpuDirectXShader? pixelShader)
    {
        return vertexShader.ReflectedBindingRequirementsSupported &&
            (pixelShader is null || pixelShader.ReflectedBindingRequirementsSupported);
    }

    private static string? GetReflectedBindingRequirementsFailureReason(
        ProGpuDirectXShader vertexShader,
        ProGpuDirectXShader? pixelShader)
    {
        if (!vertexShader.ReflectedBindingRequirementsSupported &&
            !string.IsNullOrWhiteSpace(vertexShader.ReflectedBindingRequirementsFailureReason))
        {
            return vertexShader.ReflectedBindingRequirementsFailureReason;
        }

        if (pixelShader is { ReflectedBindingRequirementsSupported: false } &&
            !string.IsNullOrWhiteSpace(pixelShader.ReflectedBindingRequirementsFailureReason))
        {
            return pixelShader.ReflectedBindingRequirementsFailureReason;
        }

        return null;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        if (_backendPipeline != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } context)
        {
            context.QueueRenderPipelineDisposal(_backendPipeline);
        }

        if (_frontFacingFrontPipeline != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } frontContext)
        {
            frontContext.QueueRenderPipelineDisposal(_frontFacingFrontPipeline);
        }

        if (_frontFacingBackPipeline != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } backContext)
        {
            backContext.QueueRenderPipelineDisposal(_frontFacingBackPipeline);
        }

        if (_frontFacingTrueShaderModule != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } trueContext)
        {
            trueContext.QueueShaderModuleDisposal(_frontFacingTrueShaderModule);
        }

        if (_frontFacingFalseShaderModule != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } falseContext)
        {
            falseContext.QueueShaderModuleDisposal(_frontFacingFalseShaderModule);
        }

        if (_interfaceMatchedPixelShaderModule != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } interfaceContext)
        {
            interfaceContext.QueueShaderModuleDisposal(_interfaceMatchedPixelShaderModule);
        }

        _isDisposed = true;
    }
}

public sealed unsafe class ProGpuDirectXComputePipeline : IDisposable
{
    private readonly ProGpuDirectXDevice _device;
    private readonly IntPtr _backendPipeline;
    private bool _isDisposed;

    internal ProGpuDirectXComputePipeline(ProGpuDirectXDevice device, DxComputePipelineDescriptor descriptor)
    {
        _device = device;
        Descriptor = descriptor;
        if (descriptor.ComputeShader.Descriptor.Stage != DxShaderStage.Compute)
        {
            throw new ArgumentException("Compute pipelines require a compute shader.", nameof(descriptor));
        }

        PipelineKey = $"{descriptor.ComputeShader.SourceHash}|{descriptor.ComputeShader.EntryPoint}";
        ReflectedBindingRequirements = descriptor.ComputeShader.ReflectedBindingRequirements;
        RequiredNativeBindings = descriptor.ComputeShader.DeclaredNativeBindings;
        ReflectedBindingRequirementsSupported = descriptor.ComputeShader.ReflectedBindingRequirementsSupported;
        ReflectedBindingRequirementsFailureReason = descriptor.ComputeShader.ReflectedBindingRequirementsFailureReason;
        if (device.Context is { } context && device.IsGpuBacked)
        {
            if (descriptor.ComputeShader.UsesRwByteAddressBufferInterlockedCompareExchange &&
                !device.Capabilities.SupportsRwByteAddressBufferInterlockedCompareExchange)
            {
                return;
            }

            if (!descriptor.ComputeShader.HasBackendShaderModule)
            {
                throw new InvalidOperationException("A GPU-backed DirectX compute pipeline requires a WGSL-backed compute shader.");
            }

            _backendPipeline = (IntPtr)CreateBackendPipeline(context, descriptor);
        }
    }

    public DxComputePipelineDescriptor Descriptor { get; }

    public string PipelineKey { get; }

    public IReadOnlyList<DxReflectedShaderBindingRequirement> ReflectedBindingRequirements { get; }

    internal IReadOnlySet<uint> RequiredNativeBindings { get; }

    public bool HasReflectedBindingRequirements => ReflectedBindingRequirements.Count > 0;

    public bool ReflectedBindingRequirementsSupported { get; }

    public string? ReflectedBindingRequirementsFailureReason { get; }

    public bool HasBackendPipeline => _backendPipeline != IntPtr.Zero;

    public IntPtr BackendPipelineHandle => _backendPipeline;

    internal ComputePipeline* BackendPipeline => (ComputePipeline*)_backendPipeline;

    private static ComputePipeline* CreateBackendPipeline(WgpuContext context, DxComputePipelineDescriptor descriptor)
    {
        var labelPtr = SilkMarshal.StringToPtr(descriptor.Label);
        var entryPtr = SilkMarshal.StringToPtr(descriptor.ComputeShader.EntryPoint);
        try
        {
            var pipelineDesc = new ComputePipelineDescriptor
            {
                Label = (byte*)labelPtr,
                Layout = null,
                Compute = new ProgrammableStageDescriptor
                {
                    Module = descriptor.ComputeShader.BackendShaderModule,
                    EntryPoint = (byte*)entryPtr
                }
            };

            var pipeline = context.Api.DeviceCreateComputePipeline(context.Device, &pipelineDesc);
            if (pipeline == null)
            {
                throw new InvalidOperationException($"Failed to create DirectX compute pipeline '{descriptor.Label}'.");
            }

            return pipeline;
        }
        finally
        {
            SilkMarshal.Free(labelPtr);
            SilkMarshal.Free(entryPtr);
        }
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        if (_backendPipeline != IntPtr.Zero &&
            _device.Context is { IsDisposed: false } context)
        {
            context.QueueComputePipelineDisposal(_backendPipeline);
        }

        _isDisposed = true;
    }
}
